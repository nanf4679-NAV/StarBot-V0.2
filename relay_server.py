"""Standalone standby & relay server for Agy Workbench when the user's PC is offline."""

import argparse
import base64
from dataclasses import replace
from hashlib import sha256
import hmac
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import logging
import os
from pathlib import Path
import re
import secrets
import ssl
import sys
import threading
import time
from urllib.parse import parse_qs, urlsplit

import metering
from connectors import PROVIDERS, fetch_remote_models, https_endpoint
from engine import (
    COORDINATOR,
    FINISHED,
    RequestError,
    Role,
    Store,
    Workbench,
    pc_only_reason,
    read_roles,
)
from machine import ToolError, atomic_write
from providers import ProviderError


ROOT = Path(__file__).resolve().parent
WEB = ROOT / 'web'
STATIC = {
    '/': ('workstation.html', 'text/html'),
    '/index.html': ('workstation.html', 'text/html'),
    '/classic': ('index.html', 'text/html'),
    '/workstation.css': ('workstation.css', 'text/css'),
    '/workstation.js': ('workstation.js', 'text/javascript'),
    '/avatars.js': ('avatars.js', 'text/javascript'),
    '/shell.js': ('shell.js', 'text/javascript'),
    '/voice.js': ('voice.js', 'text/javascript'),
    '/app.js': ('app.js', 'text/javascript'),
    '/inspector.js': ('inspector.js', 'text/javascript'),
    '/styles.css': ('styles.css', 'text/css'),
}

DOMESTIC_PROVIDERS = {
    'deepseek': {
        'name': 'DeepSeek 官方',
        'endpoint': 'https://api.deepseek.com/v1',
        'model': 'deepseek-chat',
        'models': ['deepseek-chat', 'deepseek-reasoner'],
        'key_env': 'DEEPSEEK_API_KEY',
    },
    'bailian': {
        'name': '阿里云百炼（通义千问）',
        'endpoint': 'https://dashscope.aliyuncs.com/compatible-mode/v1',
        'model': 'qwen-plus',
        'models': ['qwen-plus', 'qwen-max', 'qwen-turbo', 'qwen3-max', 'qwq-plus', 'qwen-vl-max', 'qwen-long'],
        'key_env': 'DASHSCOPE_API_KEY',
    },
    'moonshot': {
        'name': '月之暗面（Kimi）',
        'endpoint': 'https://api.moonshot.cn/v1',
        'model': 'kimi-k2-0905-preview',
        'models': ['kimi-k2-0905-preview', 'kimi-k2-turbo-preview', 'moonshot-v1-32k', 'moonshot-v1-8k', 'moonshot-v1-128k'],
        'key_env': 'MOONSHOT_API_KEY',
    },
    'zhipu': {
        'name': '智谱 AI（GLM）',
        'endpoint': 'https://open.bigmodel.cn/api/paas/v4',
        'model': 'glm-4.5',
        'models': ['glm-4.5', 'glm-4.5-air', 'glm-4-plus', 'glm-4-air', 'glm-4-flash', 'glm-4v-plus'],
        'key_env': 'ZHIPUAI_API_KEY',
    },
    'volcengine': {
        'name': '火山方舟（豆包）',
        'endpoint': 'https://ark.cn-beijing.volces.com/api/v3',
        'model': 'doubao-1-5-pro-32k-250115',
        'models': ['doubao-seed-1-6-250615', 'doubao-1-5-pro-32k-250115', 'doubao-1-5-thinking-pro-250415', 'deepseek-v3-250324', 'deepseek-r1-250528'],
        'key_env': 'ARK_API_KEY',
    },
    'siliconflow': {
        'name': '硅基流动',
        'endpoint': 'https://api.siliconflow.cn/v1',
        'model': 'deepseek-ai/DeepSeek-V3',
        'models': ['deepseek-ai/DeepSeek-V3', 'deepseek-ai/DeepSeek-R1', 'Qwen/Qwen3-235B-A22B', 'Qwen/Qwen2.5-72B-Instruct', 'THUDM/GLM-4-32B-0414'],
        'key_env': 'SILICONFLOW_API_KEY',
    },
    'minimax': {
        'name': 'MiniMax 开放平台',
        'endpoint': 'https://api.minimaxi.com/v1',
        'model': 'MiniMax-M1',
        'models': ['MiniMax-M1', 'MiniMax-Text-01'],
        'key_env': 'MINIMAX_API_KEY',
    },
    'stepfun': {
        'name': '阶跃星辰（StepFun）',
        'endpoint': 'https://api.stepfun.com/v1',
        'model': 'step-2-16k',
        'models': ['step-2-16k', 'step-1-32k', 'step-1v-32k', 'step-r1-v-mini'],
        'key_env': 'STEPFUN_API_KEY',
    },
    'openai_official': {
        'name': 'OpenAI 官方',
        'endpoint': 'https://api.openai.com/v1',
        'model': 'gpt-4.1',
        'models': ['gpt-4.1', 'gpt-4.1-mini', 'gpt-4o', 'gpt-4o-mini', 'o3', 'o4-mini'],
        'key_env': 'OPENAI_API_KEY',
    },
    'gemini_official': {
        'name': 'Google Gemini 官方',
        'endpoint': 'https://generativelanguage.googleapis.com/v1beta/openai',
        'model': 'gemini-2.5-flash',
        'models': ['gemini-2.5-pro', 'gemini-2.5-flash', 'gemini-2.5-flash-lite', 'gemini-2.0-flash'],
        'key_env': 'GEMINI_API_KEY',
    },
    'openrouter': {
        'name': 'OpenRouter 聚合',
        'endpoint': 'https://openrouter.ai/api/v1',
        'model': 'anthropic/claude-sonnet-4',
        'models': ['anthropic/claude-sonnet-4', 'openai/gpt-4.1', 'google/gemini-2.5-pro', 'deepseek/deepseek-chat-v3-0324'],
        'key_env': 'OPENROUTER_API_KEY',
    },
    'custom': {
        'name': '自定义兼容 API',
        'endpoint': '',
        'model': '',
        'models': [],
        'key_env': 'AGY_SERVER_API_KEY',
    },
}


def _restrict_permissions(path: Path):
    if os.name != 'nt':
        try:
            os.chmod(path, 0o600)
        except OSError:
            pass


class ServerModelConfig:
    """Manage domestic API provider, model name, and server-held API key."""

    def __init__(self, data_dir: Path, *, allow_loopback=False):
        self.path = Path(data_dir) / 'server_model.json'
        self.allow_loopback = allow_loopback
        self.lock = threading.RLock()
        self._data = self._load()

    @staticmethod
    def _scope_key(provider: str, endpoint: str) -> str:
        return f'{provider}|{(endpoint or "").strip().rstrip("/").lower()}'

    def _load(self):
        saved = {}
        if self.path.is_file():
            try:
                saved = json.loads(self.path.read_text('utf-8'))
            except (OSError, ValueError):
                saved = {}
        raw_prov = os.environ.get('AGY_SERVER_PROVIDER') or saved.get('provider') or 'deepseek'
        provider = raw_prov if raw_prov in DOMESTIC_PROVIDERS else 'custom'
        preset = DOMESTIC_PROVIDERS[provider]
        endpoint = (os.environ.get('AGY_SERVER_ENDPOINT') or saved.get('endpoint') or preset['endpoint']).strip().rstrip('/')
        model = os.environ.get('AGY_SERVER_MODEL') or saved.get('model') or preset['model']
        keys = {}
        if isinstance(saved.get('keys'), dict):
            for k, v in saved['keys'].items():
                if isinstance(k, str) and isinstance(v, str) and v:
                    keys[k] = v
        # Migrate legacy flat 'key' strictly to its original saved (provider, endpoint) scope
        legacy_key = saved.get('key')
        if isinstance(legacy_key, str) and legacy_key:
            orig_prov = saved.get('provider') if saved.get('provider') in DOMESTIC_PROVIDERS else provider
            orig_ep = (saved.get('endpoint') or DOMESTIC_PROVIDERS[orig_prov]['endpoint']).strip().rstrip('/')
            keys.setdefault(self._scope_key(orig_prov, orig_ep), legacy_key)
        return {'provider': provider, 'endpoint': endpoint, 'model': model, 'keys': keys}

    def _effective_key(self):
        with self.lock:
            scope = self._scope_key(self._data['provider'], self._data['endpoint'])
            scoped_key = self._data.get('keys', {}).get(scope, '')
            if scoped_key:
                return scoped_key
            preset = DOMESTIC_PROVIDERS.get(self._data['provider'], DOMESTIC_PROVIDERS['custom'])
            # Only fall back to env var if endpoint matches preset or env override
            env_ep = (os.environ.get('AGY_SERVER_ENDPOINT') or preset['endpoint']).strip().rstrip('/').lower()
            if self._data['endpoint'].strip().rstrip('/').lower() == env_ep:
                return os.environ.get('AGY_SERVER_API_KEY') or os.environ.get(preset['key_env']) or ''
            return os.environ.get('AGY_SERVER_API_KEY') if os.environ.get('AGY_SERVER_ENDPOINT') else ''

    def public(self):
        with self.lock:
            provider = self._data['provider']
            preset = DOMESTIC_PROVIDERS.get(provider, DOMESTIC_PROVIDERS['custom'])
            key_ok = bool(self._effective_key())
            endpoint = self._data['endpoint']
            model = self._data['model']
            return {
                'provider': provider,
                'provider_name': preset['name'],
                'endpoint': endpoint,
                'model': model,
                'key_configured': key_ok,
                'ready': bool(endpoint and model and key_ok),
                'providers': {
                    k: {'name': v['name'], 'endpoint': v['endpoint'], 'model': v['model'], 'models': list(v.get('models') or ())}
                    for k, v in DOMESTIC_PROVIDERS.items()
                },
            }

    def route_label(self):
        info = self.public()
        return f'{info["provider_name"]} · {info["model"] or "未设模型"}'

    def update(self, payload: dict):
        if not isinstance(payload, dict):
            raise RequestError('服务器模型配置格式无效。')
        with self.lock:
            provider = payload.get('provider', self._data['provider'])
            if not isinstance(provider, str) or provider not in DOMESTIC_PROVIDERS:
                raise RequestError('请选择有效的国产模型服务商。')
            preset = DOMESTIC_PROVIDERS[provider]
            raw_endpoint = payload.get('endpoint')
            endpoint = (raw_endpoint.strip() if isinstance(raw_endpoint, str) and raw_endpoint.strip() else preset['endpoint']).rstrip('/')
            if endpoint:
                self._validate_endpoint(endpoint)
            raw_model = payload.get('model')
            model = raw_model.strip() if isinstance(raw_model, str) and raw_model.strip() else preset['model']
            if not model or len(model) > 160 or any(c.isspace() for c in model):
                raise RequestError('请填写有效的模型名称（例如 deepseek-chat 或 qwen-plus）。')
            key = payload.get('key', '')
            if key is not None:
                if not isinstance(key, str) or len(key) > 4000 or any(ord(c) < 33 or ord(c) > 126 for c in key):
                    raise RequestError('API Key 格式无效。')
            keys = dict(self._data.get('keys') or {})
            scope = self._scope_key(provider, endpoint)
            if key:
                keys[scope] = key
            elif payload.get('clear_key') is True:
                keys.pop(scope, None)
            self._data = {'provider': provider, 'endpoint': endpoint, 'model': model, 'keys': keys}
            self.path.parent.mkdir(parents=True, exist_ok=True)
            atomic_write(self.path, json.dumps(self._data, ensure_ascii=False, indent=2) + '\n', True)
            _restrict_permissions(self.path)
            return self.public()

    def fetch_models(self, payload: dict):
        if not isinstance(payload, dict):
            raise RequestError('获取模型列表的请求格式无效。')
        with self.lock:
            provider = str(payload.get('provider') or self._data['provider']).strip()
            preset = DOMESTIC_PROVIDERS.get(provider, DOMESTIC_PROVIDERS['custom'])
            raw_ep = str(payload.get('endpoint') or '').strip()
            endpoint = (raw_ep or preset['endpoint']).rstrip('/')
            explicit_key = str(payload.get('key') or '').strip()
            scope = self._scope_key(provider, endpoint)
            saved_key = self._data.get('keys', {}).get(scope, '')
            if not saved_key and provider == self._data['provider'] and endpoint == self._data['endpoint'].rstrip('/'):
                saved_key = self._effective_key()
            key = explicit_key or saved_key or os.environ.get(preset.get('key_env', ''), '')
        models = fetch_remote_models(endpoint, key, provider='openai', allow_loopback=self.allow_loopback)
        return {'provider': provider, 'endpoint': endpoint, 'models': models, 'count': len(models), 'source': 'live'}

    def _validate_endpoint(self, endpoint: str):
        parsed = urlsplit(endpoint)
        if self.allow_loopback and parsed.scheme == 'http' and parsed.hostname in ('127.0.0.1', 'localhost'):
            return parsed
        return https_endpoint(endpoint)

    def chat(self, role: Role, phase: str, messages: list):
        with self.lock:
            provider = self._data['provider']
            preset = DOMESTIC_PROVIDERS.get(provider, DOMESTIC_PROVIDERS['custom'])
            endpoint = self._data['endpoint']
            model = self._data['model']
            key = self._effective_key()
        if not endpoint or not model or not key:
            raise ProviderError('云端接力服务器尚未配置国产模型 API Key，请在连接设置或服务器端补全配置。')
        parsed = self._validate_endpoint(endpoint)
        path = parsed.path.rstrip('/') + '/chat/completions'
        body = {'model': model, 'messages': messages, 'stream': False}
        headers = {'Authorization': f'Bearer {key}', 'Content-Type': 'application/json'}
        conn_cls = http.client.HTTPConnection if parsed.scheme == 'http' else http.client.HTTPSConnection
        default_port = 80 if parsed.scheme == 'http' else 443
        conn = conn_cls(parsed.hostname, parsed.port or default_port, timeout=180)
        try:
            conn.request('POST', path, json.dumps(body, ensure_ascii=False).encode('utf-8'), headers)
            reply = conn.getresponse()
            if 300 <= reply.status < 400:
                raise ProviderError('国产模型接口返回了重定向，服务器已中止请求。')
            if reply.status != 200:
                raise ProviderError(f'{preset["name"]} 返回 HTTP {reply.status}，请检查服务器端 API Key、模型名与额度。')
            data = json.loads(reply.read(4_000_000))
            metering.api_report(data)
            if not data.get('model'):
                metering.reported_model(model)
            content = data['choices'][0]['message'].get('content')
            if not isinstance(content, str) or not content.strip():
                raise ProviderError(f'{preset["name"]} 未返回有效文本。')
            return content
        except ProviderError:
            raise
        except (ValueError, KeyError, TypeError, IndexError) as exc:
            raise ProviderError('服务器模型响应格式无法解析。') from exc
        except (OSError, http.client.HTTPException) as exc:
            raise ProviderError(f'服务器连接 {preset["name"]} 失败或超时。') from exc
        finally:
            conn.close()


class _AuthRateLimiter:
    """按来源 IP 统计鉴权失败次数，触发阈值自动临时封禁（防扫描与防爆破）。"""

    def __init__(self, *, max_failures=8, window_sec=300.0, ban_sec=900.0, max_ips=4096):
        self.max_failures = max_failures
        self.window_sec = window_sec
        self.ban_sec = ban_sec
        self.max_ips = max_ips
        self._lock = threading.Lock()
        self._fails: dict[str, list[float]] = {}
        self._banned_until: dict[str, float] = {}

    def is_banned(self, ip: str) -> float:
        now_m = time.monotonic()
        with self._lock:
            until = self._banned_until.get(ip, 0.0)
            if until > now_m:
                return until - now_m
            if until:
                self._banned_until.pop(ip, None)
            return 0.0

    def record_failure(self, ip: str) -> bool:
        now_m = time.monotonic()
        cutoff = now_m - self.window_sec
        with self._lock:
            if len(self._fails) >= self.max_ips and ip not in self._fails:
                self._fails.clear()
            arr = [t for t in self._fails.get(ip, ()) if t >= cutoff]
            arr.append(now_m)
            self._fails[ip] = arr
            if len(arr) >= self.max_failures:
                self._banned_until[ip] = now_m + self.ban_sec
                self._fails.pop(ip, None)
                return True
            return False

    def clear(self, ip: str):
        with self._lock:
            self._fails.pop(ip, None)


class RelayState:
    """Coordinate PC online lease, auth tokens, role snapshots, and fallback takeover."""

    def __init__(self, data_dir: Path, store: Store, default_roles: dict, model_cfg: ServerModelConfig, *, lease_ttl=10.0):
        self.data_dir = Path(data_dir)
        self.store = store
        self.model_cfg = model_cfg
        self.lease_ttl = lease_ttl
        self.lock = threading.RLock()
        self.rate_limiter = _AuthRateLimiter()
        self.pc_until = 0.0
        self.pc_roles_meta = {}
        self.pc_live: dict[str, list] = {}
        self.screen_watch_until = 0.0
        self.screen_frame = {
            'seq': 0, 'bytes': b'', 'mime': 'image/jpeg',
            'w': 0, 'h': 0, 'screen_w': 0, 'screen_h': 0,
            'active_window': '', 'windows': [], 'ts': 0.0,
        }
        self.screen_inputs: list[dict] = []
        self.takeover_state = {
            'active': False, 'requested_by_bot': False,
            'run_id': '', 'reason': '', 'note': '', 'ts': 0.0,
        }
        self.takeover_cmds: list[dict] = []
        self.automations: list[dict] = []
        self.automations_ver = 0
        self.routine_cmds: list[dict] = []
        self.automations_cond = threading.Condition(self.lock)
        self.auth_path = self.data_dir / 'relay_auth.json'
        self.auth = self._load_auth()
        self.workbench = Workbench(
            store,
            default_roles,
            provider=self._invoke_server_model,
            toolbox=None,
            artifact_root=self.data_dir / 'artifacts',
            host_kind='server',
            host_label='云端服务器',
            route_formatter=lambda _role, _rt: self.model_cfg.route_label(),
            defer_online_to_pc=self.pc_online,
        )
        self.workbench.on_slot_released = lambda: threading.Thread(
            target=self.reconcile_unclaimed, daemon=True
        ).start()

    def _load_auth(self):
        if self.auth_path.is_file():
            try:
                saved = json.loads(self.auth_path.read_text('utf-8'))
                if all(isinstance(saved.get(k), str) and len(saved[k]) >= 24 for k in ('sync_token', 'tablet_token')):
                    saved.setdefault('devices', {})
                    return saved
            except (OSError, ValueError):
                pass
        created = {
            'sync_token': secrets.token_urlsafe(32),
            'tablet_token': secrets.token_urlsafe(32),
            'devices': {},
        }
        self.data_dir.mkdir(parents=True, exist_ok=True)
        atomic_write(self.auth_path, json.dumps(created, ensure_ascii=False, indent=2) + '\n', True)
        _restrict_permissions(self.auth_path)
        return created

    def check_sync_token(self, token: str) -> bool:
        return bool(token) and hmac.compare_digest(token.encode('utf-8'), self.auth['sync_token'].encode('utf-8'))

    def check_client_token(self, token: str) -> bool:
        if not token:
            return False
        if hmac.compare_digest(token.encode('utf-8'), self.auth['tablet_token'].encode('utf-8')):
            return True
        if hmac.compare_digest(token.encode('utf-8'), self.auth['sync_token'].encode('utf-8')):
            return True
        digest = sha256(token.encode('utf-8')).hexdigest()
        with self.lock:
            return digest in self.auth.get('devices', {})

    def register_tablet_hashes(self, devices: dict):
        if not isinstance(devices, dict):
            return
        with self.lock:
            changed = False
            table = self.auth.setdefault('devices', {})
            for digest, name in devices.items():
                if isinstance(digest, str) and re.fullmatch(r'[0-9a-f]{64}', digest) and isinstance(name, str):
                    if table.get(digest) != name[:60]:
                        table[digest] = name[:60]
                        changed = True
            if changed:
                atomic_write(self.auth_path, json.dumps(self.auth, ensure_ascii=False, indent=2) + '\n', True)
                _restrict_permissions(self.auth_path)

    def _invoke_server_model(self, role, phase, messages, local, runtime):
        if runtime == 'demo':
            from engine import demo_reply
            return demo_reply(role, phase, messages)
        return self.model_cfg.chat(role, phase, messages)

    def pc_online(self) -> bool:
        with self.lock:
            return time.monotonic() < self.pc_until

    def heartbeat(self, payload: dict):
        with self.lock:
            self.pc_until = time.monotonic() + self.lease_ttl
            if isinstance(payload.get('devices'), dict):
                self.register_tablet_hashes(payload['devices'])
            incoming_roles = payload.get('roles')
            if isinstance(incoming_roles, list):
                self._apply_pc_roles(incoming_roles)
            incoming_live = payload.get('live')
            if isinstance(incoming_live, dict):
                self.pc_live = {
                    str(k): v for k, v in list(incoming_live.items())[:12]
                    if isinstance(k, str) and isinstance(v, list)
                }
            else:
                self.pc_live = {}
            incoming_autos = payload.get('automations')
            if isinstance(incoming_autos, list):
                trimmed = incoming_autos[:60]
                changed = (trimmed != self.automations)
                self.automations = trimmed
                if changed and not self.routine_cmds:
                    self.automations_ver += 1
                    self.automations_cond.notify_all()
            incoming_tk = payload.get('takeover')
            if isinstance(incoming_tk, dict) and not self.takeover_cmds:
                self.takeover_state.update({
                    'active': bool(incoming_tk.get('active')),
                    'requested_by_bot': bool(incoming_tk.get('requested_by_bot')),
                    'run_id': str(incoming_tk.get('run_id') or ''),
                    'reason': str(incoming_tk.get('reason') or '')[:260],
                    'note': str(incoming_tk.get('note') or '')[:300],
                    'ts': float(incoming_tk.get('ts') or 0.0),
                })
            now_mono = time.monotonic()
            screen_watch = now_mono < self.screen_watch_until
            has_screen_cmds = bool(self.screen_inputs or self.takeover_cmds)
            has_routine_cmds = bool(self.routine_cmds)
        with self.store.connect() as db:
            rev = db.execute("SELECT value FROM meta WHERE key='rev'").fetchone()[0]
            has_pending = bool(db.execute(
                "SELECT 1 FROM runs WHERE status IN ('waiting_pc', 'running') AND execution_host IS NULL LIMIT 1"
            ).fetchone())
        return {
            'ok': True,
            'rev': rev,
            'has_pending': has_pending,
            'screen_watch': screen_watch,
            'has_screen_cmds': has_screen_cmds,
            'has_routine_cmds': has_routine_cmds,
            'tablet_token': self.auth['tablet_token'],
            'server_model': self.model_cfg.public(),
        }

    def mark_screen_watch(self, seconds: float = 8.0):
        with self.lock:
            self.screen_watch_until = max(self.screen_watch_until, time.monotonic() + max(2.0, float(seconds)))

    def push_screen_frame(self, payload: dict):
        b64 = str(payload.get('b64') or '')
        if not b64:
            raise RequestError('画面帧数据为空。')
        raw = base64.b64decode(b64, validate=True)
        if not raw or len(raw) > 2_500_000:
            raise RequestError('画面帧大小超限。')
        mime = str(payload.get('mime') or 'image/jpeg')
        if mime not in ('image/jpeg', 'image/png', 'image/webp'):
            mime = 'image/jpeg'
        with self.lock:
            self.pc_until = max(self.pc_until, time.monotonic() + self.lease_ttl)
            seq = int(self.screen_frame['seq']) + 1
            self.screen_frame = {
                'seq': seq,
                'bytes': raw,
                'mime': mime,
                'w': int(payload.get('w') or 0),
                'h': int(payload.get('h') or 0),
                'screen_w': int(payload.get('screen_w') or 0),
                'screen_h': int(payload.get('screen_h') or 0),
                'active_window': str(payload.get('active_window') or '')[:140],
                'windows': [str(w)[:80] for w in (payload.get('windows') or ())[:12]],
                'ts': time.time(),
            }
            tk = payload.get('takeover')
            if isinstance(tk, dict) and not self.takeover_cmds:
                self.takeover_state.update({
                    'active': bool(tk.get('active')),
                    'requested_by_bot': bool(tk.get('requested_by_bot')),
                    'run_id': str(tk.get('run_id') or ''),
                    'reason': str(tk.get('reason') or '')[:260],
                    'ts': float(tk.get('ts') or 0.0),
                })
        return {'ok': True, 'seq': seq}

    def poll_screen_for_pc(self):
        with self.lock:
            self.pc_until = max(self.pc_until, time.monotonic() + self.lease_ttl)
            watch = time.monotonic() < self.screen_watch_until
            inputs = list(self.screen_inputs)
            self.screen_inputs.clear()
            takeover_cmds = list(self.takeover_cmds)
            self.takeover_cmds.clear()
            routine_cmds = list(self.routine_cmds)
            self.routine_cmds.clear()
        return {
            'ok': True,
            'watch': watch,
            'inputs': inputs,
            'takeover_cmds': takeover_cmds,
            'routine_cmds': routine_cmds,
        }

    def queue_screen_input(self, payload: dict):
        act = str(payload.get('action') or '').strip().lower()
        allowed = {'click', 'double_click', 'right_click', 'move', 'drag', 'scroll', 'type', 'hotkey', 'open_url', 'focus_window', 'launch_app', 'capture'}
        if act not in allowed:
            raise RequestError('不支持的云电脑操控动作。')
        cmd = dict(payload)
        cmd['action'] = act
        with self.lock:
            self.screen_watch_until = max(self.screen_watch_until, time.monotonic() + 10.0)
            if len(self.screen_inputs) >= 32:
                self.screen_inputs.pop(0)
            self.screen_inputs.append(cmd)
        return {'ok': True, 'queued': act, 'pc_online': self.pc_online()}

    def queue_takeover_cmd(self, payload: dict):
        act = str(payload.get('action') or '').strip().lower()
        if act not in ('take', 'release'):
            raise RequestError('接管操作仅支持 take 或 release。')
        note = str(payload.get('note') or '')[:300]
        reason = str(payload.get('reason') or '')[:240]
        with self.lock:
            self.screen_watch_until = max(self.screen_watch_until, time.monotonic() + 12.0)
            if act == 'take':
                self.takeover_state['active'] = True
                if reason:
                    self.takeover_state['reason'] = reason
                elif not self.takeover_state.get('reason'):
                    self.takeover_state['reason'] = '你已接管云电脑屏幕'
                self.takeover_state['ts'] = time.time()
            else:
                self.takeover_state['active'] = False
                self.takeover_state['requested_by_bot'] = False
                self.takeover_state['note'] = note
                self.takeover_state['ts'] = time.time()
            if len(self.takeover_cmds) >= 8:
                self.takeover_cmds.pop(0)
            self.takeover_cmds.append({'action': act, 'note': note, 'reason': reason})
            state_copy = dict(self.takeover_state)
        return {'ok': True, 'takeover': state_copy}

    def queue_routine_cmd(self, payload: dict):
        act = str(payload.get('action') or '').strip().lower()
        if act not in ('upsert', 'toggle', 'delete', 'run_now'):
            raise RequestError('定时任务操作仅支持 upsert / toggle / delete / run_now。')
        with self.lock:
            before_ver = self.automations_ver
            self.screen_watch_until = max(self.screen_watch_until, time.monotonic() + 4.0)
            if len(self.routine_cmds) >= 16:
                self.routine_cmds.pop(0)
            self.routine_cmds.append(dict(payload))
            if self.pc_online():
                deadline = time.monotonic() + 3.5
                while self.automations_ver == before_ver and time.monotonic() < deadline:
                    self.automations_cond.wait(timeout=max(0.05, deadline - time.monotonic()))
            jobs = list(self.automations)
        return {'ok': True, 'jobs': jobs, 'synced': self.automations_ver != before_ver}

    def cloud_screen_state(self):
        self.mark_screen_watch(8.0)
        with self.lock:
            f = self.screen_frame
            return {
                'pc_online': time.monotonic() < self.pc_until,
                'seq': f['seq'],
                'w': f['w'],
                'h': f['h'],
                'screen_w': f['screen_w'],
                'screen_h': f['screen_h'],
                'mime': f['mime'],
                'active_window': f['active_window'],
                'windows': list(f['windows']),
                'ts': f['ts'],
                'takeover': dict(self.takeover_state),
            }

    def cloud_screen_frame(self):
        self.mark_screen_watch(8.0)
        with self.lock:
            return dict(self.screen_frame)

    def goodbye(self):
        with self.lock:
            self.pc_until = 0.0
            self.pc_live = {}
        self.reconcile_unclaimed()
        return {'ok': True}

    def _apply_pc_roles(self, entries: list):
        updated = {}
        meta = {}
        for item in entries:
            if not isinstance(item, dict) or not isinstance(item.get('id'), str):
                continue
            rid = item['id']
            old = self.workbench.roles.get(rid)
            name = str(item.get('name') or (old.name if old else rid))[:28]
            desc = str(item.get('description') or (old.description if old else name))[:200]
            sys_prompt = str(item.get('system') or (old.system if old else f'你是{name}。使用简体中文。'))[:5000]
            avatar = item.get('avatar') if item.get('avatar') else (old.avatar if old else None)
            tools = tuple(t for t in (item.get('tools') or (old.tools if old else ())) if isinstance(t, str))
            updated[rid] = Role(
                id=rid,
                name=name,
                description=desc,
                system=sys_prompt,
                provider='openai',
                model=self.model_cfg.public()['model'] or 'deepseek-chat',
                thinking=None,
                tools=tools,
                avatar=avatar,
            )
            meta[rid] = {
                'provider': item.get('provider') or (old.provider if old else 'acp'),
                'model': item.get('model'),
                'thinking': item.get('thinking'),
            }
        if {COORDINATOR, 'research', 'builder', 'verifier'}.issubset(updated):
            with self.workbench.config_lock:
                self.workbench.roles = updated
            self.pc_roles_meta = meta

    def public_roles(self):
        pc_live = self.pc_online()
        srv = self.model_cfg.public()
        result = []
        for role in self.workbench.roles.values():
            row = role.public()
            for field in ('system', 'key_configured', 'api_key_env', 'endpoint', 'skills'):
                row.pop(field, None)
            if pc_live and role.id in self.pc_roles_meta:
                row.update(self.pc_roles_meta[role.id])
                row['execution_target'] = 'desktop'
            else:
                row['provider'] = srv['provider_name']
                row['model'] = srv['model'] or '待配置国产模型'
                row['thinking'] = None
                row['execution_target'] = 'server'
            result.append(row)
        return result

    def host_state(self):
        pc_live = self.pc_online()
        srv = self.model_cfg.public()
        with self.lock:
            tk = dict(self.takeover_state)
        return {
            'connected_via': 'server',
            'pc_online': pc_live,
            'standby_active': not pc_live,
            'active_host_label': '7×24 云电脑（在线）' if pc_live else f'云端中转 · {srv["provider_name"]}',
            'server_model': srv,
            'takeover': tk,
        }

    def reconcile_unclaimed(self):
        """If PC went offline before claiming a queued run, let Server take over or park as waiting_pc."""
        if self.pc_online():
            return
        with self.store.connect() as db:
            rows = db.execute(
                "SELECT id, mode, prompt, runtime, roles, previous, cloud_tools, room, session, epoch, deferred_payload "
                "FROM runs WHERE status='running' AND execution_host IS NULL ORDER BY rowid ASC"
            ).fetchall()
        for row in rows:
            meta = json.loads(row['deferred_payload']) if row['deferred_payload'] else {}
            reason = pc_only_reason(
                row['prompt'], row['mode'], bool(meta.get('allow_edits')),
                bool(meta.get('allow_cloud_tools') or row['cloud_tools']), bool(meta.get('computer_use'))
            )
            roles = json.loads(row['roles'])
            if reason:
                self.store.park_for_pc(row['id'], roles[0] if roles else COORDINATOR, reason, meta)
                continue
            with self.workbench.execution_lock:
                if row['id'] in self.workbench.running_ids:
                    continue
                # Acquire a concurrency slot BEFORE marking execution_host='server' so unstarted runs stay queued cleanly!
                if not self.workbench.slots.acquire(blocking=False):
                    break
                try:
                    with self.store.connect() as db:
                        db.execute('BEGIN IMMEDIATE')
                        rev = self.store._bump_rev(db)
                        claimed = db.execute(
                            "UPDATE runs SET execution_host='server', execution_label=?, sync_rev=? "
                            "WHERE id=? AND status='running' AND execution_host IS NULL",
                            (f'云端服务器 · {self.model_cfg.route_label()}', rev, row['id']),
                        )
                        if claimed.rowcount != 1:
                            self.workbench.slots.release()
                            continue
                    self.workbench.running_ids.add(row['id'])
                except Exception:
                    self.workbench.slots.release()
                    raise
            history = []
            if row['previous'] and row['mode'] in ('chat', 'group'):
                try:
                    history = self.workbench.chat_history(
                        row['previous'], row['mode'], roles, row['runtime'], False, False,
                        row['room'], row['session'] or 'main', row['epoch'] or 0,
                    )
                except RequestError:
                    history = []
            lead_routing = bool(meta.get('lead_routing') or (row['mode'] == 'chat' and row['room'] == 'role:lead'))
            with self.workbench.output_lock:
                self.workbench.live_output[row['id']] = {}
            threading.Thread(
                target=self.workbench.execute,
                args=(row['id'], row['mode'], row['prompt'], roles, False, row['runtime'], history,
                      None, None, False, False, lead_routing, row['room'], self.workbench.roles,
                      row['session'] or 'main', row['epoch'] or 0),
                kwargs={'skip_user_event': True},
                daemon=True,
            ).start()


class RelayHandler(BaseHTTPRequestHandler):
    server_version = 'AgyRelay/0.12'

    def setup(self):
        self.timeout = 20
        if getattr(self.server, 'tls', None) is not None:
            self.request = self.server.tls.wrap_socket(self.request, server_side=True)
        super().setup()

    def log_message(self, *args):
        return

    def send_bytes(self, status, body, kind):
        self.send_response(status)
        self.send_header('Content-Type', f'{kind}; charset=utf-8')
        self.send_header('Content-Length', str(len(body)))
        self.send_header('Cache-Control', 'no-store')
        self.send_header('X-Content-Type-Options', 'nosniff')
        self.end_headers()
        try:
            self.wfile.write(body)
        except (ConnectionResetError, BrokenPipeError):
            pass

    def send_raw_bytes(self, status, body, content_type, extra_headers=None):
        self.send_response(status)
        self.send_header('Content-Type', content_type)
        self.send_header('Content-Length', str(len(body)))
        self.send_header('Cache-Control', 'no-store')
        self.send_header('X-Content-Type-Options', 'nosniff')
        if extra_headers:
            for k, v in extra_headers.items():
                self.send_header(k, str(v))
        self.end_headers()
        if body:
            try:
                self.wfile.write(body)
            except (ConnectionResetError, BrokenPipeError):
                pass

    def json(self, status, obj):
        self.send_bytes(status, json.dumps(obj, ensure_ascii=False).encode('utf-8'), 'application/json')

    def _client_token(self):
        return (
            self.headers.get('X-Device-Token')
            or self.headers.get('X-Workbench-Token')
            or ''
        )

    def _sync_token(self):
        return self.headers.get('X-Relay-Token') or ''

    def _peer_ip(self):
        peer = self.client_address[0] if self.client_address else 'unknown'
        if peer in ('127.0.0.1', '::1'):
            xff = (self.headers.get('X-Forwarded-For') or '').split(',')[0].strip()
            if xff:
                return xff[:64]
        return str(peer)[:64]

    def _guard_auth(self, ok: bool, err_msg: str) -> bool:
        state: RelayState = self.server.relay
        ip = self._peer_ip()
        ban_left = state.rate_limiter.is_banned(ip)
        if ban_left > 0:
            self.json(429, {'error': f'鉴权失败次数过多，该 IP 已临时锁定 {int(ban_left) + 1} 秒。'})
            return False
        if ok:
            state.rate_limiter.clear(ip)
            return True
        banned = state.rate_limiter.record_failure(ip)
        time.sleep(0.35)
        if banned:
            self.json(429, {'error': '鉴权失败次数过多，该 IP 已被临时锁定 15 分钟。'})
        else:
            self.json(403, {'error': err_msg})
        return False

    def _read_json(self, limit=2_500_000):
        if self.headers.get_content_type() != 'application/json':
            raise RequestError('请求需要使用 JSON。')
        size = int(self.headers.get('Content-Length', '0'))
        if not 1 <= size <= limit:
            raise RequestError('请求体大小无效。')
        data = json.loads(self.rfile.read(size))
        if not isinstance(data, dict):
            raise RequestError('请求体须为 JSON 对象。')
        return data

    def do_GET(self):
        state: RelayState = self.server.relay
        state.reconcile_unclaimed()
        url = urlsplit(self.path)
        path = url.path

        if path == '/preload.js':
            return self.send_bytes(200, b'', 'text/javascript')
        if path in STATIC:
            filename, kind = STATIC[path]
            asset_path = WEB / filename
            if filename == 'workstation.html' and not asset_path.is_file():
                filename = 'index.html'
                asset_path = WEB / filename
            if not asset_path.is_file():
                return self.json(404, {'error': '静态资源不存在。'})
            raw_asset = asset_path.read_bytes()
            if filename in ('index.html', 'workstation.html'):
                html = raw_asset.decode('utf-8', errors='replace')
                # 兼容子路径反向代理（如 https://host/starbot/），自动重写相对静态资源与 fetch 前缀
                html = html.replace('href="/styles.css"', 'href="./styles.css"')
                html = html.replace('href="/workstation.css"', 'href="./workstation.css"')
                for js in ('preload.js', 'avatars.js', 'inspector.js', 'voice.js', 'app.js', 'shell.js', 'workstation.js'):
                    html = html.replace(f'src="/{js}"', f'src="./{js}"')
                base_shim = (
                    '<script>(function(){var p=location.pathname.replace(/\\/(index|workstation)\\.html$/,"").replace(/\\/classic$/,"").replace(/\\/$/,"");'
                    'window.__STARBOT_BASE__=p;if(!p)return;var orig=window.fetch;window.fetch=function(u,o){'
                    'if(typeof u==="string"&&u.startsWith("/")&&!u.startsWith(p+"/"))u=p+u;'
                    'return orig.call(this,u,o);};})();</script>'
                )
                if '<script src="./preload.js"></script>' in html:
                    html = html.replace('<script src="./preload.js"></script>', base_shim + '\n  <script src="./preload.js"></script>')
                elif '</head>' in html:
                    html = html.replace('</head>', '  ' + base_shim + '\n</head>', 1)
                return self.send_bytes(200, html.encode('utf-8'), kind)
            return self.send_bytes(200, raw_asset, kind)

        if path.startswith('/api/sync/'):
            if not self._guard_auth(state.check_sync_token(self._sync_token()), '服务器同步密钥不匹配。'):
                return
            if path == '/api/sync/status':
                return self.json(200, {
                    'ok': True,
                    'pc_online': state.pc_online(),
                    'tablet_token': state.auth['tablet_token'],
                    'server_model': state.model_cfg.public(),
                })
            if path == '/api/sync/pull':
                after = int(parse_qs(url.query).get('after', ['0'])[0] or '0')
                return self.json(200, state.store.export_sync(after, for_server=False))
            return self.json(404, {'error': '未知的同步接口。'})

        if not self._guard_auth(state.check_client_token(self._client_token()), '请填写有效的服务器访问令牌或先在电脑端完成配对同步。'):
            return

        app = state.workbench
        if path == '/paired':
            return self.json(200, {'paired': True, 'mode': 'server', 'pc_online': state.pc_online()})
        if path == '/api/settings':
            browser_token = '' if self.headers.get('X-Device-Token') else self._client_token()
            return self.json(200, {
                'token': browser_token,
                'voice_available': False,
                'roles': state.public_roles(),
                'providers': {},
                'connections': False,
                'desktop': True,
                'surface': 'tablet',
                'workspace': '',
                'host_state': state.host_state(),
            })
        if path == '/api/server-model':
            return self.json(200, state.model_cfg.public())
        if path == '/api/engine':
            return self.json(200, {'inference': None, 'host_state': state.host_state()})
        if path == '/api/models':
            role_id = parse_qs(url.query).get('role', [''])[0]
            role = app.roles.get(role_id)
            if not role:
                return self.json(400, {'error': '请选择一个成员。'})
            srv = state.model_cfg.public()
            model_id = srv['model'] or 'deepseek-chat'
            return self.json(200, {
                'id': role.id,
                'provider': srv['provider_name'],
                'model': model_id,
                'thinking': None,
                'choices': [{'id': model_id, 'label': f'{srv["provider_name"]} · {model_id}', 'levels': []}],
            })
        if path == '/api/runs':
            room = parse_qs(url.query).get('room', [None])[0]
            try:
                session = parse_qs(url.query).get('session', ['main'])[0]
                data = {'host_state': state.host_state()}
                if room is not None:
                    app.room(room)
                    data['sessions'] = app.store.sessions(room)
                    if session == 'latest':
                        session = data['sessions'][0]['id']
                    data.update(session=session, epoch=app.store.epoch(room, session))
                data['runs'] = app.store.recent(room, session=session, before=parse_qs(url.query).get('before', [None])[0])
                if app.artifact_root:
                    for r_item in data['runs']:
                        try:
                            r_item['artifacts'] = app.artifacts(r_item['id']).names()
                        except Exception:
                            r_item['artifacts'] = []
                if room is None:
                    data['groups'] = app.store.groups(app.roles)
                    data['directory'] = [[r.id, r.name, r.description, r.avatar] for r in app.roles.values()]
                    data['active'] = [{**item, 'awaiting_approval': False} for item in app.store.recent(running_only=True)]
                return self.json(200, data)
            except RequestError as exc:
                return self.json(404, {'error': str(exc)})
        if path == '/api/run':
            run_id = parse_qs(url.query).get('id', [''])[0]
            run = app.store.get(run_id) if re.fullmatch(r'[a-f0-9]{32}', run_id) else None
            if run and run['status'] == 'running':
                local_live = app.output(run_id)
                if not local_live and state.pc_online():
                    with state.lock:
                        local_live = list(state.pc_live.get(run_id, ()))
                run['live'] = local_live
            if run and app.artifact_root:
                run['artifacts'] = app.artifacts(run_id).names()
            return self.json(200, run) if run else self.json(404, {'error': '找不到该任务。'})
        if path == '/api/artifact':
            params = parse_qs(url.query)
            try:
                file = app.artifacts(params.get('id', [''])[0]).preview(params.get('name', [''])[0])
                return self.json(200, file)
            except (ToolError, OSError) as exc:
                return self.json(404, {'error': str(exc)})
        if path == '/api/cloud-screen/state':
            return self.json(200, state.cloud_screen_state())
        if path == '/api/cloud-screen/frame':
            params = parse_qs(url.query)
            frame = state.cloud_screen_frame()
            if params.get('format', [''])[0] == 'json':
                raw_b = frame.get('bytes') or b''
                return self.json(200, {
                    'seq': frame['seq'],
                    'mime': frame['mime'],
                    'w': frame['w'],
                    'h': frame['h'],
                    'screen_w': frame['screen_w'],
                    'screen_h': frame['screen_h'],
                    'active_window': frame['active_window'],
                    'windows': frame['windows'],
                    'ts': frame['ts'],
                    'b64': base64.b64encode(raw_b).decode('ascii') if raw_b else '',
                    'takeover': state.cloud_screen_state().get('takeover', {}),
                    'pc_online': state.pc_online(),
                })
            raw_b = frame.get('bytes') or b''
            if not raw_b:
                return self.send_raw_bytes(204, b'', 'application/octet-stream', {'X-Screen-Seq': '0'})
            return self.send_raw_bytes(200, raw_b, frame.get('mime') or 'image/jpeg', {
                'X-Screen-Seq': str(frame['seq']),
                'X-Screen-Width': str(frame['screen_w']),
                'X-Screen-Height': str(frame['screen_h']),
            })
        if path == '/api/automations':
            with state.lock:
                jobs = list(state.automations)
            return self.json(200, {'jobs': jobs, 'pc_online': state.pc_online()})
        return self.json(404, {'error': '接口不存在。'})

    def do_POST(self):
        state: RelayState = self.server.relay
        state.reconcile_unclaimed()
        path = urlsplit(self.path).path
        try:
            if path.startswith('/api/sync/'):
                if not self._guard_auth(state.check_sync_token(self._sync_token()), '服务器同步密钥不匹配。'):
                    return
                if path == '/api/sync/artifact':
                    payload = self._read_json(limit=8_500_000)
                    rid = str(payload.get('run_id') or '')
                    name = str(payload.get('name') or '')
                    b64 = str(payload.get('b64') or '')
                    if not re.fullmatch(r'[a-f0-9]{32}', rid) or not name or not b64:
                        raise RequestError('产物上传参数无效。')
                    raw = base64.b64decode(b64, validate=True)
                    state.workbench.artifacts(rid).write_bytes(name, raw)
                    return self.json(200, {'ok': True, 'name': name, 'bytes': len(raw)})
                if path == '/api/sync/screen-frame':
                    payload = self._read_json(limit=3_600_000)
                    return self.json(200, state.push_screen_frame(payload))
                if path == '/api/sync/screen-poll':
                    _ = self._read_json(limit=60_000)
                    return self.json(200, state.poll_screen_for_pc())
                payload = self._read_json(limit=4_000_000)
                if path == '/api/sync/heartbeat':
                    return self.json(200, state.heartbeat(payload))
                if path == '/api/sync/goodbye':
                    return self.json(200, state.goodbye())
                if path == '/api/sync/push':
                    state.store.import_sync(payload, local_host='server', artifact_root=state.workbench.artifact_root)
                    return self.json(200, {'ok': True})
                if path == '/api/sync/claim':
                    return self.json(200, {'runs': state.store.claim_pending_for_pc()})
                if path == '/api/sync/server-model':
                    return self.json(200, state.model_cfg.update(payload))
                if path == '/api/sync/fetch-models':
                    return self.json(200, state.model_cfg.fetch_models(payload))
                return self.json(404, {'error': '未知的同步接口。'})

            if not self._guard_auth(state.check_client_token(self._client_token()), '请填写有效的服务器访问令牌或先在电脑端完成配对同步。'):
                return
            payload = self._read_json(limit=60_000)
            app = state.workbench
            if path == '/api/sessions':
                return self.json(200, app.change_session(payload))
            if path == '/api/groups':
                return self.json(201, app.add_group(payload))
            if path == '/api/server-model':
                return self.json(200, state.model_cfg.update(payload))
            if path == '/api/provider-models':
                return self.json(200, state.model_cfg.fetch_models(payload))
            if path == '/api/tuning':
                model = payload.get('model')
                if isinstance(model, str) and model.strip():
                    updated = state.model_cfg.update({'model': model.strip()})
                    return self.json(200, {'id': payload.get('id', 'lead'), 'model': updated['model'], 'thinking': None, 'provider': updated['provider_name']})
                raise RequestError('请填写模型名称。')
            if path == '/api/runs':
                run_id = app.start(payload)
                return self.json(202, {'id': run_id})
            if path == '/api/cloud-screen/input':
                return self.json(200, state.queue_screen_input(payload))
            if path == '/api/cloud-screen/takeover':
                return self.json(200, state.queue_takeover_cmd(payload))
            if path == '/api/automations':
                return self.json(200, state.queue_routine_cmd(payload))
            return self.json(404, {'error': '此操作需要在电脑上进行。'})
        except (RequestError, ToolError, ProviderError) as exc:
            return self.json(400, {'error': str(exc)})
        except (ValueError, TimeoutError):
            return self.json(400, {'error': '请求格式无效。'})


class RelayHTTPServer(ThreadingHTTPServer):
    def handle_error(self, request, client_address):
        if not isinstance(sys.exc_info()[1], (ssl.SSLError, ConnectionError, TimeoutError)):
            super().handle_error(request, client_address)


def create_relay_server(data_dir: Path, *, host='0.0.0.0', port=17935, roles_path=None,
                        tls_cert=None, tls_key=None, lease_ttl=10.0, allow_loopback_api=False):
    data_dir = Path(data_dir)
    data_dir.mkdir(parents=True, exist_ok=True)
    roles_file = Path(roles_path) if roles_path else ROOT / 'roles.json'
    base_roles = {
        rid: replace(r, provider='openai', model='deepseek-chat', thinking=None)
        for rid, r in read_roles(roles_file).items()
    }
    store = Store(data_dir / 'relay.sqlite3')
    store.recover('server', base_roles)
    model_cfg = ServerModelConfig(data_dir, allow_loopback=allow_loopback_api)
    relay = RelayState(data_dir, store, base_roles, model_cfg, lease_ttl=lease_ttl)
    server = RelayHTTPServer((host, port), RelayHandler)
    server.relay = relay
    server.tls = None
    if tls_cert and tls_key:
        ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        ctx.minimum_version = ssl.TLSVersion.TLSv1_2
        ctx.load_cert_chain(str(tls_cert), str(tls_key))
        server.tls = ctx
    return server


def main():
    parser = argparse.ArgumentParser(description='星穹小伴离线接力服务端（支持国内直连大模型 API）')
    parser.add_argument('--host', default='0.0.0.0')
    parser.add_argument('--port', type=int, default=17935)
    parser.add_argument('--data-dir', type=Path, default=ROOT / 'server-data')
    parser.add_argument('--provider', choices=list(DOMESTIC_PROVIDERS), help='预设国产大模型服务商')
    parser.add_argument('--endpoint', help='自定义兼容 API 基础地址（HTTPS）')
    parser.add_argument('--model', help='国产模型名称，如 deepseek-chat / qwen-plus / glm-4-plus')
    parser.add_argument('--tls-cert', type=Path, help='可选 TLS 证书 PEM 路径（若前置 Nginx/Caddy 反代 HTTPS 可省略）')
    parser.add_argument('--tls-key', type=Path, help='可选 TLS 私钥 PEM 路径')
    parser.add_argument('--behind-proxy', action='store_true', help='前置 Nginx/Caddy 反向代理模式（本进程监听纯 HTTP，由反代提供 HTTPS）')
    args = parser.parse_args()

    logging.basicConfig(level=logging.INFO, format='%(asctime)s %(levelname)s %(message)s')
    tls_cert = None if args.behind_proxy else args.tls_cert
    tls_key = None if args.behind_proxy else args.tls_key
    server = create_relay_server(
        args.data_dir, host=args.host, port=args.port, tls_cert=tls_cert, tls_key=tls_key,
    )
    if any((args.provider, args.endpoint, args.model, os.environ.get('AGY_SERVER_API_KEY'))):
        patch = {}
        if args.provider:
            patch['provider'] = args.provider
        if args.endpoint:
            patch['endpoint'] = args.endpoint
        if args.model:
            patch['model'] = args.model
        if os.environ.get('AGY_SERVER_API_KEY'):
            patch['key'] = os.environ['AGY_SERVER_API_KEY']
        server.relay.model_cfg.update(patch)

    scheme = 'https' if server.tls else 'http'
    auth = server.relay.auth
    cfg = server.relay.model_cfg.public()
    print(f'Agy Relay Server listening on {scheme}://{args.host}:{server.server_port}', flush=True)
    print(f'  电脑端同步密钥 (Sync Token) : {auth["sync_token"]}', flush=True)
    print(f'  平板端直连令牌 (Tablet Token): {auth["tablet_token"]}', flush=True)
    print(f'  当前国产模型配置            : {cfg["provider_name"]} · {cfg["model"]} (Key已配置={cfg["key_configured"]})', flush=True)
    with server:
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == '__main__':
    main()
