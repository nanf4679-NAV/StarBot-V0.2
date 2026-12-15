"""PC-side background sync, heartbeat lease, and offline-queued task claimer."""

import base64
from hashlib import sha256
import http.client
import json
import logging
import os
from pathlib import Path
import ssl
import threading
import time
from urllib.parse import urlsplit

from configuration import protect
from connectors import https_endpoint
from engine import RequestError
from machine import atomic_write
from relay_server import DOMESTIC_PROVIDERS


def _seal(secret: str) -> str:
    if not secret:
        return ''
    raw = secret.encode('utf-8')
    if os.name == 'nt':
        return 'dpapi:' + base64.b64encode(protect(raw)).decode('ascii')
    return 'b64:' + base64.b64encode(raw).decode('ascii')


def _unseal(stored: str) -> str:
    if not stored:
        return ''
    if stored.startswith('dpapi:'):
        return protect(base64.b64decode(stored[6:]), decrypt=True).decode('utf-8')
    if stored.startswith('b64:'):
        return base64.b64decode(stored[4:]).decode('utf-8')
    return ''


class RelaySync:
    """Keep a remote standby server synchronized with non-local conversations and claim PC tasks."""

    def __init__(self, workbench, data_dir: Path, *, tablets=None, allow_http=False, interval=0.9):
        self.workbench = workbench
        self.data_dir = Path(data_dir)
        self.tablets = tablets
        self.allow_http = allow_http
        self.interval = interval
        self.path = self.data_dir / 'relay_client.json'
        self.lock = threading.RLock()
        self.stop_event = threading.Event()
        self.wake_event = threading.Event()
        self.pushed_rev = 0
        self.pulled_rev = 0
        self.connected = False
        self.last_error = ''
        self.server_model = None
        self.tablet_token = ''
        self.config = self._load()
        self.pushed_rev = int(self.config.get('pushed_rev') or 0)
        self.pulled_rev = int(self.config.get('pulled_rev') or 0)
        self._pushed_artifacts: set[tuple[str, str]] = set()
        self._thread = None
        self._screen_thread = None
        self._screen_wake = threading.Event()
        self._screen_watch_until = 0.0
        self._last_frame_hash = ''
        self._last_frame_ts = 0.0

    def _load(self):
        if self.path.is_file():
            try:
                saved = json.loads(self.path.read_text('utf-8'))
                return {
                    'enabled': bool(saved.get('enabled')),
                    'server_url': str(saved.get('server_url') or ''),
                    'server_pin': str(saved.get('server_pin') or '').lower(),
                    'sync_token': _unseal(str(saved.get('sync_token') or '')),
                    'tablet_token': _unseal(str(saved.get('tablet_token') or '')),
                    'pushed_rev': int(saved.get('pushed_rev') or 0) if isinstance(saved.get('pushed_rev'), int) else 0,
                    'pulled_rev': int(saved.get('pulled_rev') or 0) if isinstance(saved.get('pulled_rev'), int) else 0,
                }
            except (OSError, ValueError):
                pass
        return {'enabled': False, 'server_url': '', 'server_pin': '', 'sync_token': '', 'tablet_token': '', 'pushed_rev': 0, 'pulled_rev': 0}

    def _save(self):
        with self.lock:
            payload = {
                'enabled': self.config['enabled'],
                'server_url': self.config['server_url'],
                'server_pin': self.config['server_pin'],
                'sync_token': _seal(self.config['sync_token']),
                'tablet_token': _seal(self.tablet_token or self.config.get('tablet_token', '')),
                'pushed_rev': int(self.pushed_rev),
                'pulled_rev': int(self.pulled_rev),
            }
            self.data_dir.mkdir(parents=True, exist_ok=True)
            atomic_write(self.path, json.dumps(payload, ensure_ascii=False, indent=2) + '\n', True)

    def start(self):
        with self.lock:
            if not (self._thread and self._thread.is_alive()):
                self.stop_event.clear()
                self._thread = threading.Thread(target=self._loop, name='agy-relay-sync', daemon=True)
                self._thread.start()
            if not (self._screen_thread and self._screen_thread.is_alive()):
                self._screen_thread = threading.Thread(target=self._screen_loop, name='agy-cloud-screen', daemon=True)
                self._screen_thread.start()

    def close(self):
        self.stop_event.set()
        self.wake_event.set()
        self._screen_wake.set()
        with self.lock:
            enabled = self.config.get('enabled') and self.config.get('server_url') and self.config.get('sync_token')
        if enabled:
            try:
                self._request('POST', '/api/sync/goodbye', {}, timeout=1.8)
            except Exception:
                pass
        if self._thread:
            self._thread.join(timeout=2.0)
        if self._screen_thread:
            self._screen_thread.join(timeout=2.0)

    def nudge(self):
        self.wake_event.set()

    def _parse_url(self, url: str):
        clean = (url or '').strip().rstrip('/')
        parsed = urlsplit(clean)
        if parsed.scheme == 'http' and (self.allow_http or parsed.hostname in ('127.0.0.1', 'localhost')):
            if not parsed.hostname or parsed.username is not None or parsed.query or parsed.fragment:
                raise RequestError('服务器地址无效。')
            return clean, parsed
        https_endpoint(clean)
        return clean, parsed

    def _request(self, method: str, path: str, payload=None, *, url_override=None, token_override=None, pin_override=None, timeout=10.0):
        with self.lock:
            base_url = url_override if url_override is not None else self.config['server_url']
            token = token_override if token_override is not None else self.config['sync_token']
            pin = (pin_override if pin_override is not None else self.config['server_pin']).strip().lower()
        clean, parsed = self._parse_url(base_url)
        full_path = (parsed.path.rstrip('/') + path) if parsed.path else path
        headers = {'X-Relay-Token': token, 'Accept': 'application/json'}
        raw_body = None
        if payload is not None:
            raw_body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
            headers['Content-Type'] = 'application/json'

        if parsed.scheme == 'http':
            conn = http.client.HTTPConnection(parsed.hostname, parsed.port or 80, timeout=timeout)
        else:
            if pin:
                ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
                ctx.minimum_version = ssl.TLSVersion.TLSv1_2
                ctx.check_hostname = False
                ctx.verify_mode = ssl.CERT_NONE
            else:
                ctx = ssl.create_default_context()
            conn = http.client.HTTPSConnection(parsed.hostname, parsed.port or 443, timeout=timeout, context=ctx)
        try:
            # Verify pinned TLS certificate right after TLS handshake BEFORE transmitting any auth header or body!
            if parsed.scheme == 'https':
                conn.connect()
                if pin:
                    der = conn.sock.getpeercert(binary_form=True) if conn.sock else None
                    actual = sha256(der).hexdigest() if der else ''
                    if actual != pin:
                        raise RequestError('服务器 TLS 证书指纹不匹配。')
            conn.request(method, full_path, raw_body, headers)
            resp = conn.getresponse()
            body = resp.read(5_000_000)
            data = json.loads(body) if body else {}
            if resp.status >= 400:
                raise RequestError(data.get('error') or f'服务器返回 HTTP {resp.status}。')
            return data
        except RequestError:
            raise
        except (OSError, http.client.HTTPException, ValueError) as exc:
            raise RequestError(f'无法连接接力服务器：{exc}') from exc
        finally:
            conn.close()

    def tablet_fallback(self):
        with self.lock:
            if not (self.config['enabled'] and self.config['server_url']):
                return None
            token = self.tablet_token or self.config.get('tablet_token', '')
            return {
                'url': self.config['server_url'],
                'pin': self.config['server_pin'],
                'tablet_token': token,
                'connected': self.connected,
            }

    def status(self):
        with self.lock:
            return {
                'enabled': self.config['enabled'],
                'server_url': self.config['server_url'],
                'server_pin': self.config['server_pin'],
                'has_token': bool(self.config['sync_token']),
                'connected': self.connected,
                'error': self.last_error,
                'tablet_token': self.tablet_token or self.config.get('tablet_token', ''),
                'server_model': self.server_model,
                'domestic_providers': {
                    k: {'name': v['name'], 'endpoint': v['endpoint'], 'model': v['model'], 'models': list(v.get('models') or ())}
                    for k, v in DOMESTIC_PROVIDERS.items()
                },
            }

    def control(self, action='status', payload=None):
        payload = payload if isinstance(payload, dict) else {}
        if action == 'status':
            return self.status()
        if action == 'disable':
            try:
                if self.config.get('enabled') and self.config.get('server_url') and self.config.get('sync_token'):
                    self._request('POST', '/api/sync/goodbye', {}, timeout=2.0)
            except RequestError:
                pass
            with self.lock:
                self.config['enabled'] = False
                self.connected = False
                self.last_error = ''
                self._save()
            return self.status()
        if action == 'connect':
            url = str(payload.get('server_url') or '').strip()
            clean, _ = self._parse_url(url)
            pin = str(payload.get('server_pin') or '').strip().lower().replace(':', '')
            if pin and (len(pin) != 64 or any(c not in '0123456789abcdef' for c in pin)):
                raise RequestError('证书指纹需为 64 位十六进制 SHA-256（使用域名正规 HTTPS 证书时留空即可）。')
            with self.lock:
                token = str(payload.get('sync_token') or '').strip() or self.config.get('sync_token', '')
            if not token:
                raise RequestError('请填写服务器打印的同步密钥 (Sync Token)。')
            probe = self._request('GET', '/api/sync/status', url_override=clean, token_override=token, pin_override=pin, timeout=6.0)
            with self.lock:
                if clean != self.config.get('server_url'):
                    self.pushed_rev = 0
                    self.pulled_rev = 0
                self.config.update(enabled=True, server_url=clean, server_pin=pin, sync_token=token)
                self.tablet_token = str(probe.get('tablet_token') or '')
                self.config['tablet_token'] = self.tablet_token
                self.server_model = probe.get('server_model')
                self.connected = True
                self.last_error = ''
                self._save()
            self.start()
            self.sync_once()
            return self.status()
        if action == 'server_model':
            with self.lock:
                if not (self.config['enabled'] and self.config['server_url'] and self.config['sync_token']):
                    raise RequestError('请先连接接力服务器，再保存服务器端模型配置。')
            updated = self._request('POST', '/api/sync/server-model', {
                'provider': payload.get('provider'),
                'endpoint': payload.get('endpoint'),
                'model': payload.get('model'),
                'key': payload.get('key', ''),
            }, timeout=8.0)
            with self.lock:
                self.server_model = updated
            return self.status()
        if action == 'fetch_models':
            with self.lock:
                if not (self.config['enabled'] and self.config['server_url'] and self.config['sync_token']):
                    raise RequestError('请先连接接力服务器，再拉取可用模型列表。')
            return self._request('POST', '/api/sync/fetch-models', {
                'provider': payload.get('provider'),
                'endpoint': payload.get('endpoint'),
                'key': payload.get('key', ''),
            }, timeout=16.0)
        raise RequestError('未知的接力设置操作。')

    def _roles_snapshot(self):
        return [
            {
                'id': r.id,
                'name': r.name,
                'description': r.description,
                'system': r.system,
                'avatar': r.avatar,
                'tools': list(r.tools),
                'provider': r.provider,
                **{key: value for key, value in r.public().items() if key in ('model', 'thinking')},
            }
            for r in self.workbench.roles.values()
        ]

    def sync_once(self):
        with self.lock:
            if not (self.config['enabled'] and self.config['server_url'] and self.config['sync_token']):
                return
            pushed = self.pushed_rev
            pulled = self.pulled_rev

        # 1. Renew PC online heartbeat lease FIRST so large history catch-up never blocks heartbeat!
        devices = {}
        if self.tablets is not None:
            with self.tablets.lock:
                devices = dict(self.tablets.devices)
        live_map = {}
        with self.workbench.output_lock:
            for lrid, entries in list(self.workbench.live_output.items())[:8]:
                items = [{'role': r, 'kind': k, 'text': t} for (r, k), t in entries.items() if t]
                if items:
                    live_map[lrid] = items
        automations_list = []
        try:
            if hasattr(self.workbench, 'automations') and self.workbench.automations is not None:
                automations_list = self.workbench.automations.list_jobs()
        except Exception:
            automations_list = []
        takeover_state = {}
        try:
            if hasattr(self.workbench, 'get_takeover_state'):
                takeover_state = self.workbench.get_takeover_state()
        except Exception:
            takeover_state = {}
        beat = self._request('POST', '/api/sync/heartbeat', {
            'roles': self._roles_snapshot(),
            'devices': devices,
            'live': live_map,
            'automations': automations_list,
            'takeover': takeover_state,
        }, timeout=6.0)
        if beat.get('screen_watch') or beat.get('has_screen_cmds') or beat.get('has_routine_cmds'):
            self._screen_watch_until = max(self._screen_watch_until, time.monotonic() + (8.0 if beat.get('screen_watch') else 2.5))
            self._screen_wake.set()
        server_rev = int(beat.get('rev') or 0)
        with self.lock:
            if beat.get('tablet_token'):
                self.tablet_token = beat['tablet_token']
            if beat.get('server_model'):
                self.server_model = beat['server_model']
            # If server database was wiped/recreated (rev == 0), reset cursors so full state re-syncs
            if server_rev == 0 and (self.pushed_rev > 0 or self.pulled_rev > 0):
                self.pushed_rev = 0
                self.pulled_rev = 0
                self._pushed_artifacts.clear()
                pushed = 0
                pulled = 0
            self.connected = True
            self.last_error = ''

        # 2. Push local deltas in bounded chunks (<= 1.2 MB each, well under server's 4 MB cap)
        batches = self.workbench.store.export_sync_batches(pushed, for_server=True, max_bytes=1_200_000)
        progress_changed = False
        pushed_run_ids = []
        for batch in batches:
            if batch['groups'] or batch['sessions'] or batch['runs'] or batch.get('tombstones'):
                self._request('POST', '/api/sync/push', batch, timeout=15.0)
                for r_item in batch.get('runs') or ():
                    if isinstance(r_item, dict) and r_item.get('id'):
                        pushed_run_ids.append(r_item['id'])
            with self.lock:
                if batch['rev'] > self.pushed_rev:
                    self.pushed_rev = batch['rev']
                    progress_changed = True
        if progress_changed:
            self._save()

        # 2b. 同步新产生的截屏/浏览器/交付产物文件到中转服务器（单文件去重上传，不阻塞文本同步）
        self._push_artifacts(pushed_run_ids)

        # 3. Pull server deltas (and apply tombstones/runs)
        if server_rev > pulled:
            remote = self._request('GET', f'/api/sync/pull?after={pulled}', timeout=12.0)
            self.workbench.store.import_sync(remote, local_host='desktop', artifact_root=self.workbench.artifact_root)
            with self.lock:
                new_pulled = max(self.pulled_rev, int(remote.get('rev') or 0))
                if new_pulled != self.pulled_rev:
                    self.pulled_rev = new_pulled
                    self._save()

        # 4. Claim PC-only deferred tasks atomically
        if beat.get('has_pending'):
            claimed = self._request('POST', '/api/sync/claim', {}, timeout=6.0).get('runs') or []
            if claimed:
                self.workbench.store.import_sync({'runs': claimed}, local_host='desktop', artifact_root=self.workbench.artifact_root)
                for item in claimed:
                    if isinstance(item, dict) and item.get('id'):
                        self.workbench.resume_for_pc(item['id'])

    def _push_artifacts(self, candidate_run_ids):
        root = self.workbench.artifact_root
        if not root or not Path(root).is_dir():
            return
        targets = []
        seen = set()
        for rid in candidate_run_ids or ():
            if rid not in seen:
                seen.add(rid)
                targets.append(rid)
        # 同时巡检最近更新的 8 个产物目录，防止运行中途写入截屏但 delta 已推过
        try:
            recent_dirs = sorted(
                (p for p in Path(root).iterdir() if p.is_dir() and len(p.name) == 32),
                key=lambda p: p.stat().st_mtime,
                reverse=True,
            )[:8]
            for d in recent_dirs:
                if d.name not in seen:
                    seen.add(d.name)
                    targets.append(d.name)
        except OSError:
            pass
        for rid in targets:
            try:
                art = self.workbench.artifacts(rid)
                if art is None:
                    continue
                for fname in art.names()[:8]:
                    key = (rid, fname)
                    if key in self._pushed_artifacts:
                        continue
                    fpath = art.file(fname, True)
                    raw = fpath.read_bytes()
                    if not raw or len(raw) > 5_500_000:
                        self._pushed_artifacts.add(key)
                        continue
                    self._request('POST', '/api/sync/artifact', {
                        'run_id': rid,
                        'name': fname,
                        'b64': base64.b64encode(raw).decode('ascii'),
                    }, timeout=20.0)
                    self._pushed_artifacts.add(key)
            except Exception:
                continue

    def _apply_routine_cmd(self, cmd):
        if not isinstance(cmd, dict) or not hasattr(self.workbench, 'automations'):
            return
        mgr = self.workbench.automations
        action = str(cmd.get('action') or '').strip().lower()
        if action == 'upsert':
            mgr.upsert_job(cmd.get('job') if isinstance(cmd.get('job'), dict) else cmd)
        elif action == 'toggle':
            mgr.toggle_job(str(cmd.get('id') or ''), bool(cmd.get('enabled', True)))
        elif action == 'delete':
            mgr.delete_job(str(cmd.get('id') or ''))
        elif action == 'run_now':
            mgr.run_now(str(cmd.get('id') or ''))

    def _screen_step(self):
        """处理中转端下发的云电脑远控输入、接管状态切换与定时任务命令，并在有人观看时高速推 JPEG 帧。"""
        with self.lock:
            if not (self.config['enabled'] and self.config['server_url'] and self.config['sync_token']):
                return False
        poll = self._request('POST', '/api/sync/screen-poll', {}, timeout=5.0)
        watch = bool(poll.get('watch'))
        if watch:
            self._screen_watch_until = max(self._screen_watch_until, time.monotonic() + 6.0)

        # 1. 处理人工接管状态切换指令（Take Over / Release）
        force_frame = False
        takeover_cmds = poll.get('takeover_cmds') or []
        for tcmd in takeover_cmds:
            if isinstance(tcmd, dict) and hasattr(self.workbench, 'set_takeover'):
                try:
                    self.workbench.set_takeover(
                        tcmd.get('action', ''),
                        note=str(tcmd.get('note') or ''),
                        reason=str(tcmd.get('reason') or ''),
                    )
                    force_frame = True
                except Exception:
                    pass

        # 2. 处理定时任务（Routines）增删改/立即运行命令
        routine_cmds = poll.get('routine_cmds') or []
        if routine_cmds:
            for rcmd in routine_cmds:
                try:
                    self._apply_routine_cmd(rcmd)
                except Exception:
                    logging.debug('Apply routine command failed', exc_info=True)
            self.nudge()

        # 3. 处理实时云电脑鼠标/键盘/网址输入
        inputs = poll.get('inputs') or []
        if inputs and hasattr(self.workbench, 'execute_remote_input'):
            for icmd in inputs[:16]:
                try:
                    self.workbench.execute_remote_input(icmd)
                    force_frame = True
                except Exception:
                    logging.debug('Remote screen input error', exc_info=True)
            time.sleep(0.08)

        # 4. 仅在有客户端观看或刚刚触发操作时推送低带宽 JPEG 实时画面（空闲零流量零 CPU）
        if watch or force_frame:
            try:
                import computer_use as cu
                shot = cu.capture_screen_jpeg(max_width=1080, quality=72)
                raw_bytes = shot['bytes']
                digest = sha256(raw_bytes).hexdigest()
                now = time.monotonic()
                if force_frame or digest != self._last_frame_hash or (now - self._last_frame_ts) >= 2.5:
                    active_win = cu.get_foreground_window_title()
                    wins = []
                    try:
                        wins = [w['title'][:80] for w in cu.list_desktop_windows(limit=10)]
                    except Exception:
                        wins = []
                    tk_state = self.workbench.get_takeover_state() if hasattr(self.workbench, 'get_takeover_state') else {}
                    self._request('POST', '/api/sync/screen-frame', {
                        'b64': shot['b64'],
                        'mime': shot['mime'],
                        'w': shot['img_w'],
                        'h': shot['img_h'],
                        'screen_w': shot['screen_w'],
                        'screen_h': shot['screen_h'],
                        'active_window': active_win,
                        'windows': wins,
                        'takeover': tk_state,
                    }, timeout=8.0)
                    self._last_frame_hash = digest
                    self._last_frame_ts = now
            except Exception:
                logging.debug('Live screen capture/push error', exc_info=True)
        return watch or bool(inputs) or bool(routine_cmds) or bool(takeover_cmds)

    def _screen_loop(self):
        while not self.stop_event.is_set():
            now = time.monotonic()
            if now >= self._screen_watch_until:
                self._screen_wake.wait(timeout=1.5)
                self._screen_wake.clear()
                if self.stop_event.is_set():
                    break
                if time.monotonic() >= self._screen_watch_until:
                    continue
            try:
                active = self._screen_step()
                wait_s = 0.24 if active else 0.6
            except Exception:
                logging.debug('Cloud screen loop error', exc_info=True)
                wait_s = 1.0
            self._screen_wake.wait(timeout=wait_s)
            self._screen_wake.clear()

    def _loop(self):
        while not self.stop_event.is_set():
            try:
                self.sync_once()
            except Exception as exc:
                logging.debug('Relay sync cycle error', exc_info=True)
                with self.lock:
                    self.connected = False
                    self.last_error = str(exc)
            self.wake_event.wait(timeout=self.interval)
            self.wake_event.clear()
