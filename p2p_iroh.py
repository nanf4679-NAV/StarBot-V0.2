"""StarBot 零账号 P2P 加密多人群聊与双向 AI 共享引擎（基于官方 Iroh 1.2.0）。

增强版核心能力：
1. 传输层：Iroh QUIC（内置自动 NAT 打洞 + 加密中继兜底 + TLS 1.3 E2EE），自定义 ALPN `starbot/p2p-chat/1`。
2. 轻量双因子配对码鉴权（免外部验证器 App）：
   - 生成匹配码（Ticket）时同步签发一次性 **6 位数字 PIN 码**（仅 3 分钟有效，绝不写进 Ticket）；
   - 新设备握手时必须同时验证房间密钥与 6 位 PIN，错误触发限流保护（`INVALID_PIN` / `RATE_LIMITED`）；
   - PIN 通过后挂起并通知本机房主手动确认对方昵称与设备指纹，点击“允许”后持久化写入信任列表（`p2p_trusted_peers.json`），后续重连自动放行。
3. 双模式远端沙箱（Docker 完整沙箱 / 轻量只读降级）与 P2P 分块文件回传（`FILE_ATTACHMENT`）：
   - Docker 模式任务结束后自动扫描 `/workspace/out` 新产出文件，分块加密回传并做 SHA-256 完整性校验与单文件大小限制。
"""

from __future__ import annotations

import asyncio
import atexit
import base64
from collections import deque
from dataclasses import dataclass, field
import hashlib
import hmac
import json
import mimetypes
import os
from pathlib import Path
import queue
import re
import secrets
import shutil
import socket
import struct
import threading
import time
import uuid
from typing import Any

from p2p_cli_sandbox import (
    CLI_CATALOG,
    DEFAULT_DOCKER_IMAGE,
    DEFAULT_MAX_ARTIFACT_BYTES,
    GeneratedArtifact,
    P2pCliError,
    RemoteCliSerialQueue,
    detect_available_clis,
    detect_docker_sandbox,
    ensure_sandbox_dir,
    execute_cli_sandboxed,
    resolve_sandbox_proxy_url,
)

try:
    import iroh  # type: ignore
except ImportError:  # pragma: no cover
    iroh = None


ALPN = b'starbot/p2p-chat/1'
TICKET_PREFIX = 'starbot-p2p:'
MAX_FRAME_BYTES = 4 * 1024 * 1024        # 单帧上限 4 MiB
ATTACHMENT_CHUNK_RAW_BYTES = 256 * 1024  # 文件分块 256 KiB（base64 后约 342 KiB，远低于单帧上限）
MAX_CONTEXT_MESSAGES = 15
PIN_TTL_SECONDS = 180.0                  # 6 位 PIN 码 3 分钟有效
PIN_RATE_WINDOW_SECONDS = 180.0
PIN_MAX_FAILURES = 5
PIN_LOCKOUT_SECONDS = 60.0
APPROVAL_TIMEOUT_SECONDS = 65.0

_SHARED_LOOP_LOCK = threading.Lock()
_SHARED_LOOP: asyncio.AbstractEventLoop | None = None
_SHARED_LOOP_THREAD: threading.Thread | None = None


def _get_shared_iroh_loop() -> asyncio.AbstractEventLoop:
    global _SHARED_LOOP, _SHARED_LOOP_THREAD
    with _SHARED_LOOP_LOCK:
        if _SHARED_LOOP is not None and _SHARED_LOOP.is_running():
            return _SHARED_LOOP
        ready = threading.Event()
        holder: dict[str, asyncio.AbstractEventLoop] = {}

        def _runner() -> None:
            loop = asyncio.new_event_loop()
            asyncio.set_event_loop(loop)
            if iroh is not None:
                iroh.iroh_ffi.uniffi_set_event_loop(loop)
            holder['loop'] = loop
            ready.set()
            loop.run_forever()

        _SHARED_LOOP_THREAD = threading.Thread(target=_runner, name='starbot-iroh-shared', daemon=True)
        _SHARED_LOOP_THREAD.start()
        ready.wait(timeout=5.0)
        _SHARED_LOOP = holder['loop']
        return _SHARED_LOOP


def format_device_fingerprint(node_id: str) -> str:
    """将 Iroh Node ID 派生为便于人工核对的 16 位设备指纹（如 A4F1-9C20-7E8B-11D3）。"""
    digest = hashlib.sha256((node_id or '').encode('utf-8')).hexdigest()[:16].upper()
    return '-'.join(digest[i:i + 4] for i in range(0, 16, 4))


_IMAGE_EXTS = frozenset({'.png', '.jpg', '.jpeg', '.webp', '.gif', '.bmp', '.ico', '.tif', '.tiff'})
_VIDEO_EXTS = frozenset({'.mp4', '.mov', '.webm', '.mkv', '.avi', '.m4v', '.wmv'})
_EXTRA_MIME_MAP = {
    '.png': 'image/png',
    '.jpg': 'image/jpeg',
    '.jpeg': 'image/jpeg',
    '.webp': 'image/webp',
    '.gif': 'image/gif',
    '.bmp': 'image/bmp',
    '.svg': 'image/svg+xml',
    '.mp4': 'video/mp4',
    '.mov': 'video/quicktime',
    '.webm': 'video/webm',
    '.mkv': 'video/x-matroska',
    '.avi': 'video/x-msvideo',
    '.m4v': 'video/x-m4v',
    '.wmv': 'video/x-ms-wmv',
    '.mp3': 'audio/mpeg',
    '.wav': 'audio/wav',
    '.pdf': 'application/pdf',
    '.pptx': 'application/vnd.openxmlformats-officedocument.presentationml.presentation',
}


def _guess_mime_type(file_name: str, explicit_mime: str = '') -> str:
    clean_mime = (explicit_mime or '').strip().lower()
    if clean_mime and clean_mime != 'application/octet-stream':
        return clean_mime
    ext = Path(file_name or '').suffix.lower()
    if ext in _EXTRA_MIME_MAP:
        return _EXTRA_MIME_MAP[ext]
    guessed, _ = mimetypes.guess_type(file_name or '')
    return guessed or 'application/octet-stream'


def _classify_media_kind(file_name: str, mime_type: str = '') -> str:
    ext = Path(file_name or '').suffix.lower()
    mime = (mime_type or '').strip().lower()
    if ext in _IMAGE_EXTS or (mime.startswith('image/') and ext != '.svg'):
        return 'image'
    if ext in _VIDEO_EXTS or mime.startswith('video/'):
        return 'video'
    return 'file'


def _sanitize_filename(name: str) -> str:
    base = Path(name or 'artifact.bin').name
    clean = re.sub(r'[^A-Za-z0-9._\-\u4e00-\u9fff ]', '_', base).strip(' .')
    return clean[:120] or 'artifact.bin'


def _b64u_encode(raw: bytes) -> str:
    return base64.urlsafe_b64encode(raw).decode('ascii').rstrip('=')


def _b64u_decode(text: str) -> bytes:
    pad = '=' * ((4 - len(text) % 4) % 4)
    return base64.urlsafe_b64decode(text + pad)


def encode_room_ticket(payload: dict[str, Any]) -> str:
    raw = json.dumps(payload, ensure_ascii=False, separators=(',', ':')).encode('utf-8')
    return TICKET_PREFIX + _b64u_encode(raw)


def decode_room_ticket(ticket_str: str) -> dict[str, Any]:
    raw = (ticket_str or '').strip()
    if not raw.startswith(TICKET_PREFIX):
        raise ValueError('匹配码格式无效（应以 starbot-p2p: 开头）。')
    try:
        data = json.loads(_b64u_decode(raw[len(TICKET_PREFIX):]).decode('utf-8'))
    except Exception as exc:
        raise ValueError(f'匹配码解析失败：{exc}') from exc
    if not isinstance(data, dict):
        raise ValueError('匹配码内容无效。')
    for required in ('roomId', 'roomKey', 'endpointTicket'):
        if not isinstance(data.get(required), str) or not data[required].strip():
            raise ValueError(f'匹配码缺少必要字段：{required}')
    return data


async def _write_frame(send_stream: Any, payload: dict[str, Any]) -> None:
    body = json.dumps(payload, ensure_ascii=False, separators=(',', ':')).encode('utf-8')
    if len(body) > MAX_FRAME_BYTES:
        raise ValueError('P2P 帧超出 4MB 上限。')
    header = struct.pack('>I', len(body))
    await send_stream.write_all(header + body)


async def _read_frame(recv_stream: Any) -> dict[str, Any] | None:
    try:
        hdr = await recv_stream.read_exact(4)
    except Exception:
        return None
    hdr_bytes = bytes(hdr)
    if len(hdr_bytes) < 4:
        return None
    length = struct.unpack('>I', hdr_bytes)[0]
    if length == 0 or length > MAX_FRAME_BYTES:
        return None
    try:
        body = await recv_stream.read_exact(length)
    except Exception:
        return None
    try:
        obj = json.loads(bytes(body).decode('utf-8'))
    except Exception:
        return None
    return obj if isinstance(obj, dict) else None


@dataclass
class _PairingPinRecord:
    pin: str
    expires_at: float
    used: bool = False


@dataclass
class _PendingApproval:
    approval_id: str
    node_id: str
    nickname: str
    fingerprint: str
    created_at: float
    expires_at: float
    future: asyncio.Future


@dataclass
class _IncomingFileBuffer:
    file_id: str
    message_id: str
    file_name: str
    mime_type: str
    size_bytes: int
    expected_sha256: str
    total_chunks: int
    sender_id: str
    sender_nickname: str
    created_at: int
    temp_path: Path
    kind: str = 'file'
    caption: str = ''
    human_only: bool = False
    received_chunks: set[int] = field(default_factory=set)
    last_progress_pct: int = -1


@dataclass
class PeerSession:
    node_id: str
    nickname: str
    endpoint_ticket: str
    conn: Any
    send_stream: Any
    recv_stream: Any
    write_lock: asyncio.Lock = field(default_factory=asyncio.Lock)
    shared_clis: list[str] = field(default_factory=list)
    sandbox_mode: str = 'lightweight'
    queue_depth: int = 0
    connected_at: float = field(default_factory=time.time)
    last_seen: float = field(default_factory=time.time)
    online: bool = True

    def public_dict(self) -> dict[str, Any]:
        rtt_ms = None
        try:
            r = self.conn.rtt()
            if isinstance(r, (int, float)):
                rtt_ms = int(r)
        except Exception:
            pass
        return {
            'node_id': self.node_id,
            'short_id': self.node_id[:10],
            'fingerprint': format_device_fingerprint(self.node_id),
            'nickname': self.nickname,
            'online': self.online,
            'shared_clis': list(self.shared_clis),
            'sandbox_mode': self.sandbox_mode,
            'queue_depth': self.queue_depth,
            'rtt_ms': rtt_ms,
            'is_self': False,
        }


class P2pChatService:
    """StarBot 原生 Iroh P2P 加密多人群聊、双因子配对与双模式沙盒总控服务。"""

    def __init__(self, data_dir: Path, *, local_workspace_getter=None):
        self.data_dir = Path(data_dir).resolve()
        self.data_dir.mkdir(parents=True, exist_ok=True)
        self.key_path = self.data_dir / 'p2p_node.key'
        self.config_path = self.data_dir / 'p2p_config.json'
        self.trusted_path = self.data_dir / 'p2p_trusted_peers.json'
        self.files_dir = (self.data_dir / 'p2p_files').resolve()
        self.files_dir.mkdir(parents=True, exist_ok=True)
        self._local_workspace_getter = local_workspace_getter

        self._lock = threading.RLock()
        self._config = self._load_or_init_config()
        self._secret_key_bytes = self._load_or_create_secret_key()
        self._trusted_peers: dict[str, dict[str, Any]] = self._load_trusted_peers()

        # 房间与双因子配对状态
        self._room_id: str = ''
        self._room_key: str = ''
        self._room_version = 0
        self._room_name: str = str(self._config.get('room_name') or '星穹 P2P 加密群聊')
        self._current_ticket: str = ''
        self._active_pin: _PairingPinRecord | None = None
        self._pin_failures: dict[str, deque[float]] = {}
        self._pin_lockout_until: dict[str, float] = {}
        self._pending_approvals: dict[str, _PendingApproval] = {}

        # 消息与文件索引
        self._messages: list[dict[str, Any]] = []
        self._messages_by_id: dict[str, dict[str, Any]] = {}
        self._files_by_id: dict[str, dict[str, Any]] = {}
        self._incoming_files: dict[str, _IncomingFileBuffer] = {}
        self._seen_ids: deque[str] = deque(maxlen=4000)
        self._seen_set: set[str] = set()

        # Iroh 端点与节点状态
        self._loop: asyncio.AbstractEventLoop | None = None
        self._endpoint: Any = None
        self._node_id: str = ''
        self._endpoint_online: bool = False
        self._accept_task: asyncio.Task | None = None
        self._closing = False
        self._last_error: str = ''

        # 已连接节点与网状自动重连状态
        self._peers: dict[str, PeerSession] = {}
        self._known_peer_tickets: dict[str, str] = {}
        self._connecting_nodes: set[str] = set()
        self._reconnect_tasks: dict[str, asyncio.Task] = {}

        self._subscribers: set[queue.Queue[dict[str, Any]]] = set()
        self._remote_queue = RemoteCliSerialQueue(on_depth_change=self._on_queue_depth_change)

        ensure_sandbox_dir(self.data_dir)
        atexit.register(self.shutdown)

    # --------------------- 持久化配置、密钥与信任设备列表 ---------------------

    def _default_config(self) -> dict[str, Any]:
        default_nick = (os.environ.get('USERNAME') or os.environ.get('USER') or socket.gethostname() or '星穹节点').strip()[:20]
        return {
            'nickname': default_nick or '星穹节点',
            'room_name': '星穹 P2P 加密群聊',
            'shared_clis': [],  # 默认全部关闭
            'remote_args': {cid: desc.default_remote_args for cid, desc in CLI_CATALOG.items()},
            'custom_bins': {},
            'custom_auth_dirs': {},
            'timeout_seconds': 120,
            # 双模式沙箱配置
            'sandbox_mode_pref': 'auto',  # 'auto' | 'lightweight'
            'docker_image': os.environ.get('SANDBOX_DOCKER_IMAGE', DEFAULT_DOCKER_IMAGE),
            'docker_bin': '',
            'sandbox_proxy_url': '',
            'max_file_mb': 100,
        }

    def _load_or_init_config(self) -> dict[str, Any]:
        cfg = self._default_config()
        if self.config_path.is_file():
            try:
                loaded = json.loads(self.config_path.read_text(encoding='utf-8'))
                if isinstance(loaded, dict):
                    cfg.update(loaded)
            except (OSError, ValueError):
                pass
        # 平滑升级旧版默认 15MB 上限至 100MB，支持高清视频与图片互传
        try:
            if int(cfg.get('max_file_mb') or 0) <= 15:
                cfg['max_file_mb'] = 100
        except (ValueError, TypeError):
            cfg['max_file_mb'] = 100
        rargs = dict(cfg.get('remote_args') or {})
        for cid, desc in CLI_CATALOG.items():
            rargs.setdefault(cid, desc.default_remote_args)
        cfg['remote_args'] = rargs
        cfg['shared_clis'] = [c for c in (cfg.get('shared_clis') or []) if c in CLI_CATALOG]
        self._save_config(cfg)
        return cfg

    def _save_config(self, cfg: dict[str, Any]) -> None:
        self.config_path.write_text(json.dumps(cfg, ensure_ascii=False, indent=2), encoding='utf-8')

    def _load_or_create_secret_key(self) -> bytes:
        if self.key_path.is_file():
            raw = self.key_path.read_bytes()
            if len(raw) == 32:
                return raw
        if iroh is not None:
            raw = bytes(iroh.SecretKey.generate().to_bytes())
        else:
            raw = secrets.token_bytes(32)
        self.key_path.write_bytes(raw)
        try:
            os.chmod(self.key_path, 0o600)
        except OSError:
            pass
        return raw

    def _load_trusted_peers(self) -> dict[str, dict[str, Any]]:
        if not self.trusted_path.is_file():
            return {}
        try:
            raw = json.loads(self.trusted_path.read_text(encoding='utf-8'))
            if isinstance(raw, dict):
                return {str(k): v for k, v in raw.items() if isinstance(v, dict)}
        except (OSError, ValueError):
            pass
        return {}

    def _save_trusted_peers(self) -> None:
        with self._lock:
            self.trusted_path.write_text(json.dumps(self._trusted_peers, ensure_ascii=False, indent=2), encoding='utf-8')

    def _add_trusted_peer(self, node_id: str, nickname: str) -> dict[str, Any]:
        rec = {
            'node_id': node_id,
            'short_id': node_id[:10],
            'nickname': nickname[:24] or node_id[:8],
            'fingerprint': format_device_fingerprint(node_id),
            'trusted_at': int(time.time() * 1000),
        }
        with self._lock:
            self._trusted_peers[node_id] = rec
            self._save_trusted_peers()
        return rec

    def revoke_trusted_peer(self, node_id: str) -> dict[str, Any]:
        nid = (node_id or '').strip()
        peer_to_close: PeerSession | None = None
        with self._lock:
            self._trusted_peers.pop(nid, None)
            self._known_peer_tickets.pop(nid, None)
            self._save_trusted_peers()
            peer_to_close = self._peers.pop(nid, None)
            rt = self._reconnect_tasks.pop(nid, None)
            if rt:
                rt.cancel()
        if peer_to_close is not None:
            try:
                peer_to_close.conn.close(4008, b'Trust revoked')
            except Exception:
                pass
        self._emit_ui('status', self.get_status())
        return self.get_status()

    # --------------------- 双因子 6 位 PIN 与防爆破限流 ---------------------

    def _mint_new_pin(self) -> _PairingPinRecord:
        pin = f'{secrets.randbelow(1_000_000):06d}'
        rec = _PairingPinRecord(pin=pin, expires_at=time.time() + PIN_TTL_SECONDS, used=False)
        with self._lock:
            self._active_pin = rec
        return rec

    def refresh_pairing_pin(self) -> dict[str, Any]:
        if not self._room_id:
            return self.create_room_ticket()
        rec = self._mint_new_pin()
        self._emit_ui('status', self.get_status())
        return {
            'ok': True,
            'pin': rec.pin,
            'pin_expires_at': int(rec.expires_at * 1000),
            'status': self.get_status(),
        }

    def _is_pin_rate_limited(self, key: str) -> float:
        now = time.monotonic()
        with self._lock:
            until = max(
                self._pin_lockout_until.get(key, 0.0),
                self._pin_lockout_until.get('__global__', 0.0),
            )
            return max(0.0, until - now)

    def _record_pin_failure(self, key: str) -> bool:
        now = time.monotonic()
        locked = False
        with self._lock:
            for bucket_key in (key, '__global__'):
                dq = self._pin_failures.setdefault(bucket_key, deque())
                while dq and (now - dq[0]) > PIN_RATE_WINDOW_SECONDS:
                    dq.popleft()
                dq.append(now)
                limit = PIN_MAX_FAILURES if bucket_key == key else (PIN_MAX_FAILURES * 2)
                if len(dq) >= limit:
                    self._pin_lockout_until[bucket_key] = now + PIN_LOCKOUT_SECONDS
                    locked = True
        return locked

    def _consume_pin_if_valid(self, candidate_pin: str) -> tuple[bool, str]:
        pin = re.sub(r'\s+', '', candidate_pin or '')
        if not pin or len(pin) != 6 or not pin.isdigit():
            return False, '请输入 6 位数字配对 PIN 码。'
        with self._lock:
            rec = self._active_pin
            if rec is None:
                return False, '当前没有有效的配对 PIN 码，请房主重新生成匹配码。'
            if rec.used:
                return False, '该 6 位配对 PIN 码已被使用（一次性有效），请房主刷新新 PIN 码。'
            if time.time() > rec.expires_at:
                return False, '该 6 位配对 PIN 码已超过 3 分钟有效期，请房主刷新新 PIN 码。'
            if not hmac.compare_digest(pin, rec.pin):
                return False, '6 位配对 PIN 码错误。'
            # 一次性立即核销
            rec.used = True
            return True, ''

    def decide_join_approval(self, approval_id: str, *, allow: bool) -> dict[str, Any]:
        """房主在本机界面点击“允许”或“拒绝”新设备的入群申请。"""
        aid = (approval_id or '').strip()
        with self._lock:
            pending = self._pending_approvals.pop(aid, None)
            if pending is None or pending.future.done() or time.time() >= pending.expires_at:
                raise ValueError('该入群确认请求不存在或已超时。')
            if allow:
                self._add_trusted_peer(pending.node_id, pending.nickname)
            self._resolve_approval(pending, bool(allow))

        self._emit_ui('status', self.get_status())
        return {'ok': True, 'allowed': bool(allow), 'node_id': pending.node_id, 'status': self.get_status()}

    def _resolve_approval(self, pending: _PendingApproval, allowed: bool) -> None:
        def finish():
            if not pending.future.done():
                pending.future.set_result(allowed)

        if self._loop and self._loop.is_running():
            self._loop.call_soon_threadsafe(finish)

    # --------------------- SSE 事件总线 ---------------------

    def subscribe(self) -> queue.Queue[dict[str, Any]]:
        q: queue.Queue[dict[str, Any]] = queue.Queue(maxsize=256)
        with self._lock:
            self._subscribers.add(q)
        return q

    def unsubscribe(self, q: queue.Queue[dict[str, Any]]) -> None:
        with self._lock:
            self._subscribers.discard(q)

    def _emit_ui(self, event_type: str, data: dict[str, Any], *, room_version: int | None = None) -> None:
        with self._lock:
            if event_type == 'status':
                room_version = data.get('room_version', room_version)
            if room_version is not None and room_version != self._room_version:
                return
            evt = {'type': event_type, 'data': data, 'ts': int(time.time() * 1000),
                   'room_id': self._room_id, 'room_version': self._room_version}
            for q in self._subscribers:
                if q.full():
                    try:
                        q.get_nowait()
                    except queue.Empty:
                        pass
                try:
                    q.put_nowait(evt)
                except queue.Full:
                    pass

    def _on_queue_depth_change(self, depth: int) -> None:
        self._emit_ui('queue', {'queue_depth': depth})
        if self._loop and self._endpoint:
            self._submit_coro(self._broadcast_capabilities())

    # --------------------- 共享后台 Iroh 事件循环与连接管理 ---------------------

    def _ensure_loop(self) -> asyncio.AbstractEventLoop:
        loop = _get_shared_iroh_loop()
        with self._lock:
            self._loop = loop
        return loop

    def _run_sync(self, coro, timeout: float = 25.0):
        loop = self._ensure_loop()
        fut = asyncio.run_coroutine_threadsafe(coro, loop)
        return fut.result(timeout=timeout)

    def _submit_coro(self, coro) -> None:
        loop = self._loop
        if loop and loop.is_running():
            asyncio.run_coroutine_threadsafe(coro, loop)

    def _current_sandbox_state(self, force_refresh: bool = False) -> dict[str, Any]:
        with self._lock:
            img = str(self._config.get('docker_image') or DEFAULT_DOCKER_IMAGE)
            dbin = str(self._config.get('docker_bin') or '')
            pref = str(self._config.get('sandbox_mode_pref') or 'auto')
        return detect_docker_sandbox(img, docker_bin=dbin, force_refresh=force_refresh, preferred_mode=pref)

    async def _ensure_endpoint_async(self) -> Any:
        if iroh is None:
            raise RuntimeError('未安装官方 iroh Python 依赖，请执行 pip install iroh 后重试。')
        if self._endpoint is not None and not self._endpoint.is_closed():
            return self._endpoint

        builder = iroh.EndpointBuilder()
        builder.apply_n0()
        builder.secret_key(self._secret_key_bytes)
        builder.alpns([ALPN])
        ep = await builder.bind()

        try:
            await asyncio.wait_for(ep.online(), timeout=4.5)
            online_ok = True
        except Exception:
            online_ok = False

        with self._lock:
            self._endpoint = ep
            self._node_id = str(ep.id())
            self._endpoint_online = online_ok
            self._last_error = ''

        self._accept_task = asyncio.create_task(self._accept_loop(ep))
        self._emit_ui('status', self.get_status())
        return ep

    def ensure_started(self) -> dict[str, Any]:
        self._run_sync(self._ensure_endpoint_async(), timeout=15.0)
        return self.get_status()

    async def _accept_loop(self, ep: Any) -> None:
        while not self._closing and not ep.is_closed():
            try:
                incoming = await ep.accept_next()
                if incoming is None:
                    break
                asyncio.create_task(self._handle_incoming(incoming, self._room_version))
            except asyncio.CancelledError:
                break
            except Exception as exc:
                if not self._closing:
                    with self._lock:
                        self._last_error = f'接受连接异常：{exc}'
                await asyncio.sleep(0.3)

    async def _handle_incoming(self, incoming: Any, room_version: int) -> None:
        try:
            accepting = await incoming.accept()
            conn = await accepting.connect()
            bi = await conn.accept_bi()
            send_stream = bi.send()
            recv_stream = bi.recv()
        except Exception:
            return

        hello = await _read_frame(recv_stream)
        if not hello or hello.get('type') != 'HELLO':
            try:
                conn.close(4000, b'Missing HELLO')
            except Exception:
                pass
            return

        with self._lock:
            cur_room_id = self._room_id
            cur_room_key = self._room_key

        incoming_room_id = str(hello.get('roomId') or '')
        incoming_room_key = str(hello.get('roomKey') or '')
        if (room_version != self._room_version or not cur_room_id or incoming_room_id != cur_room_id
                or not hmac.compare_digest(incoming_room_key, cur_room_key)):
            try:
                await _write_frame(send_stream, {'type': 'AUTH_REJECTED', 'code': 'INVALID_TICKET', 'error': '房间匹配码无效或房间已切换。'})
                conn.close(4003, b'Invalid room key')
            except Exception:
                pass
            return

        remote_node_id = str(conn.remote_id())
        remote_nick = str(hello.get('nickname') or remote_node_id[:8])[:24]

        with self._lock:
            is_trusted = remote_node_id in self._trusted_peers

        # 未信任的新设备：必须通过“6 位一次性 PIN 码校验 + 失败限流 + 房主手动确认”
        if not is_trusted:
            wait_sec = self._is_pin_rate_limited(remote_node_id)
            if wait_sec > 0:
                try:
                    await _write_frame(send_stream, {
                        'type': 'AUTH_REJECTED',
                        'code': 'RATE_LIMITED',
                        'error': f'PIN 码错误次数过多，已触发限流保护，请 {int(wait_sec) + 1} 秒后重试。',
                    })
                    conn.close(4029, b'Rate limited')
                except Exception:
                    pass
                return

            with self._lock:
                if room_version != self._room_version:
                    conn.close(0, b'Room changed')
                    return
                pin_ok, pin_err = self._consume_pin_if_valid(str(hello.get('pin') or ''))
            if not pin_ok:
                locked = self._record_pin_failure(remote_node_id)
                code = 'RATE_LIMITED' if locked else 'INVALID_PIN'
                msg = 'PIN 码连续错误已触发 60 秒限流保护。' if locked else pin_err
                try:
                    await _write_frame(send_stream, {'type': 'AUTH_REJECTED', 'code': code, 'error': msg})
                    conn.close(4003, b'Invalid PIN')
                except Exception:
                    pass
                self._emit_ui('status', self.get_status())
                return

            # PIN 校验通过（并已一次性作废），通知对端等待房主手动确认
            approval_id = uuid.uuid4().hex[:12]
            fp = format_device_fingerprint(remote_node_id)
            loop = asyncio.get_running_loop()
            fut: asyncio.Future = loop.create_future()
            now_s = time.time()
            pending = _PendingApproval(
                approval_id=approval_id,
                node_id=remote_node_id,
                nickname=remote_nick,
                fingerprint=fp,
                created_at=now_s,
                expires_at=now_s + APPROVAL_TIMEOUT_SECONDS,
                future=fut,
            )
            with self._lock:
                if room_version != self._room_version:
                    conn.close(0, b'Room changed')
                    return
                self._pending_approvals[approval_id] = pending

            try:
                await _write_frame(send_stream, {
                    'type': 'WAITING_APPROVAL',
                    'approvalId': approval_id,
                    'message': '6 位 PIN 验证通过，等待房主本机手动确认设备指纹…',
                })
            except Exception:
                with self._lock:
                    self._pending_approvals.pop(approval_id, None)
                return

            with self._lock:
                if room_version != self._room_version:
                    conn.close(0, b'Room changed')
                    return
                self._emit_ui('join_request', {
                    'approval_id': approval_id,
                    'node_id': remote_node_id,
                    'short_id': remote_node_id[:10],
                    'nickname': remote_nick,
                    'fingerprint': fp,
                    'expires_at': int(pending.expires_at * 1000),
                })
            self._emit_ui('status', self.get_status())

            try:
                approved = bool(await asyncio.wait_for(fut, timeout=APPROVAL_TIMEOUT_SECONDS))
            except asyncio.TimeoutError:
                approved = False
            finally:
                with self._lock:
                    self._pending_approvals.pop(approval_id, None)

            if not approved:
                try:
                    await _write_frame(send_stream, {
                        'type': 'AUTH_REJECTED',
                        'code': 'HOST_REJECTED',
                        'error': '房主已拒绝或确认超时，连接已断开。',
                    })
                    conn.close(4003, b'Host rejected')
                except Exception:
                    pass
                self._emit_ui('status', self.get_status())
                return

        # 鉴权与信任全部通过：回发 HELLO 并注册对等节点
        response = self._build_hello_frame(room_version)
        if response is None:
            conn.close(0, b'Room changed')
            return
        await _write_frame(send_stream, response)

        peer = PeerSession(
            node_id=remote_node_id,
            nickname=remote_nick,
            endpoint_ticket=str(hello.get('endpointTicket') or ''),
            conn=conn,
            send_stream=send_stream,
            recv_stream=recv_stream,
            shared_clis=[c for c in (hello.get('sharedClis') or []) if c in CLI_CATALOG],
            sandbox_mode=str(hello.get('sandboxMode') or 'lightweight'),
            queue_depth=int(hello.get('queueDepth') or 0),
        )
        await self._register_peer(peer, room_version, hello.get('knownPeers'))

    async def _connect_to_ticket_async(
        self,
        ep_ticket_str: str,
        *,
        room_version: int,
        expected_node_id: str = '',
        pin: str = '',
        trust_host_on_success: bool = False,
    ) -> PeerSession:
        with self._lock:
            self._check_room_locked(None, room_version)
        ep = await self._ensure_endpoint_async()
        parsed = iroh.EndpointTicket.from_string(ep_ticket_str)
        addr = parsed.endpoint_addr()
        conn = await asyncio.wait_for(ep.connect(addr, ALPN), timeout=15.0)
        remote_node_id = str(conn.remote_id())
        if expected_node_id and remote_node_id != expected_node_id:
            conn.close(4004, b'NodeId mismatch')
            raise RuntimeError('节点 ID 与匹配码不匹配。')

        bi = await conn.open_bi()
        send_stream = bi.send()
        recv_stream = bi.recv()

        hello_out = self._build_hello_frame(room_version, pin=pin)
        if hello_out is None:
            conn.close(0, b'Room changed')
            raise RuntimeError('房间已切换，连接已取消。')
        await _write_frame(send_stream, hello_out)

        # 可能先收到 WAITING_APPROVAL，再收到房主确认后的 HELLO（或 AUTH_REJECTED）
        reply = await asyncio.wait_for(_read_frame(recv_stream), timeout=12.0)
        if reply and reply.get('type') == 'WAITING_APPROVAL':
            if self._room_version != room_version:
                conn.close(0, b'Room changed')
                raise RuntimeError('房间已切换，连接已取消。')
            self._emit_ui('waiting_approval', {
                'message': str(reply.get('message') or '等待房主本机手动确认…'),
            }, room_version=room_version)
            reply = await asyncio.wait_for(_read_frame(recv_stream), timeout=APPROVAL_TIMEOUT_SECONDS + 5.0)

        if not reply:
            conn.close(4001, b'Handshake failed')
            raise RuntimeError('对端握手无响应。')
        if reply.get('type') == 'AUTH_REJECTED':
            code = str(reply.get('code') or 'AUTH_REJECTED')
            err_msg = str(reply.get('error') or '配对被对端拒绝。')
            conn.close(4003, b'Rejected')
            raise P2pCliError(code, err_msg)
        if reply.get('type') != 'HELLO':
            conn.close(4002, b'Unexpected handshake')
            raise RuntimeError('握手协议异常。')

        if reply.get('roomId') != hello_out['roomId'] or reply.get('roomKey') != hello_out['roomKey']:
            conn.close(0, b'Room changed')
            raise RuntimeError('对端房间已切换，连接已取消。')
        remote_nick = str(reply.get('nickname') or remote_node_id[:8])[:24]

        peer = PeerSession(
            node_id=remote_node_id,
            nickname=remote_nick,
            endpoint_ticket=str(reply.get('endpointTicket') or ep_ticket_str),
            conn=conn,
            send_stream=send_stream,
            recv_stream=recv_stream,
            shared_clis=[c for c in (reply.get('sharedClis') or []) if c in CLI_CATALOG],
            sandbox_mode=str(reply.get('sandboxMode') or 'lightweight'),
            queue_depth=int(reply.get('queueDepth') or 0),
        )
        if not await self._register_peer(peer, room_version, reply.get('knownPeers'), trust_host_on_success):
            raise RuntimeError('房间已切换，连接已取消。')
        return peer

    def _build_hello_frame(self, room_version: int, *, pin: str = '') -> dict[str, Any] | None:
        sbx = self._current_sandbox_state(force_refresh=False)
        with self._lock:
            if room_version != self._room_version or not self._room_id or self._closing:
                return None
            ep_ticket = str(iroh.EndpointTicket.from_addr(self._endpoint.addr())) if (iroh and self._endpoint) else ''
            known = [
                {'nodeId': nid, 'endpointTicket': tk}
                for nid, tk in self._known_peer_tickets.items()
                if tk
            ]
            frame: dict[str, Any] = {
                'type': 'HELLO',
                'roomId': self._room_id,
                'roomKey': self._room_key,
                'roomName': self._room_name,
                'nodeId': self._node_id,
                'nickname': str(self._config.get('nickname') or '星穹节点'),
                'sharedClis': list(self._config.get('shared_clis') or []),
                'sandboxMode': sbx['active_mode'],
                'queueDepth': self._remote_queue.depth,
                'endpointTicket': ep_ticket,
                'knownPeers': known,
            }
            if pin:
                frame['pin'] = pin
            return frame

    async def _register_peer(self, peer: PeerSession, room_version: int,
                             known_peers: Any = None, trust_host: bool = False) -> bool:
        old_peer: PeerSession | None = None
        with self._lock:
            if room_version != self._room_version or not self._room_id or self._closing:
                peer.conn.close(0, b'Room changed')
                return False
            if peer.node_id == self._node_id:
                try:
                    peer.conn.close(4005, b'Self connect')
                except Exception:
                    pass
                return False
            if trust_host:
                self._add_trusted_peer(peer.node_id, peer.nickname)
            old_peer = self._peers.get(peer.node_id)
            self._peers[peer.node_id] = peer
            if peer.endpoint_ticket:
                self._known_peer_tickets[peer.node_id] = peer.endpoint_ticket
            rt = self._reconnect_tasks.pop(peer.node_id, None)
            if rt and rt is not asyncio.current_task():
                rt.cancel()

        if old_peer is not None and old_peer is not peer:
            try:
                old_peer.conn.close(4009, b'Replaced')
            except Exception:
                pass

        self._emit_ui('peers', {'peers': self.list_peers(), 'available_ais': self.list_available_ais()},
                      room_version=room_version)
        asyncio.create_task(self._peer_read_loop(peer))
        asyncio.create_task(self._peer_ping_loop(peer))

        if isinstance(known_peers, list):
            for entry in known_peers:
                if not isinstance(entry, dict):
                    continue
                nid = str(entry.get('nodeId') or '')
                tk = str(entry.get('endpointTicket') or '')
                if not nid or not tk or nid == self._node_id:
                    continue
                with self._lock:
                    if self._peers.get(peer.node_id) is not peer:
                        return False
                    already = nid in self._peers or nid in self._connecting_nodes
                    is_trusted = nid in self._trusted_peers
                    if tk:
                        self._known_peer_tickets[nid] = tk
                if not already and is_trusted:
                    asyncio.create_task(self._mesh_connect_peer(nid, tk, room_version))
        return True

    async def _mesh_connect_peer(self, node_id: str, ep_ticket: str, room_version: int) -> None:
        with self._lock:
            if room_version != self._room_version or node_id in self._peers or node_id in self._connecting_nodes:
                return
            self._connecting_nodes.add(node_id)
        try:
            await self._connect_to_ticket_async(ep_ticket, expected_node_id=node_id, room_version=room_version)
        except Exception:
            pass
        finally:
            with self._lock:
                if room_version == self._room_version:
                    self._connecting_nodes.discard(node_id)

    async def _peer_ping_loop(self, peer: PeerSession) -> None:
        while not self._closing and peer.online:
            await asyncio.sleep(20.0)
            with self._lock:
                if self._peers.get(peer.node_id) is not peer:
                    return
            try:
                await self._send_to_peer(peer, {'type': 'PING', 'ts': int(time.time() * 1000)})
            except Exception:
                break

    async def _peer_read_loop(self, peer: PeerSession) -> None:
        try:
            while not self._closing and peer.online:
                msg = await _read_frame(peer.recv_stream)
                if msg is None:
                    break
                peer.last_seen = time.time()
                await self._dispatch_peer_frame(peer, msg)
        except asyncio.CancelledError:
            return
        except Exception:
            pass
        finally:
            peer.online = False
            should_reconnect = False
            ticket_for_retry = ''
            with self._lock:
                room_version = self._room_version
                was_current = self._peers.get(peer.node_id) is peer
                if was_current:
                    del self._peers[peer.node_id]
                    ticket_for_retry = self._known_peer_tickets.get(peer.node_id, '')
                    should_reconnect = bool(
                        ticket_for_retry and self._room_id and not self._closing
                        and peer.node_id in self._trusted_peers
                    )
            try:
                peer.conn.close(0, b'Disconnected')
            except Exception:
                pass
            if was_current:
                self._emit_ui('peers', {'peers': self.list_peers(), 'available_ais': self.list_available_ais()},
                              room_version=room_version)
            if should_reconnect:
                self._schedule_reconnect(peer.node_id, ticket_for_retry, room_version)

    def _schedule_reconnect(self, node_id: str, ep_ticket: str, room_version: int) -> None:
        async def _retry_loop() -> None:
            delay = 2.0
            for _ in range(10):
                await asyncio.sleep(delay)
                if self._closing or not self._room_id:
                    return
                with self._lock:
                    if room_version != self._room_version or node_id in self._peers or node_id not in self._trusted_peers:
                        return
                try:
                    await self._connect_to_ticket_async(ep_ticket, expected_node_id=node_id, room_version=room_version)
                    return
                except Exception:
                    delay = min(20.0, delay * 1.6)

        def finished(task):
            with self._lock:
                if self._reconnect_tasks.get(node_id) is task:
                    self._reconnect_tasks.pop(node_id, None)

        with self._lock:
            if (room_version != self._room_version or node_id in self._reconnect_tasks
                    or node_id in self._peers or self._closing or not self._room_id):
                return
            task = asyncio.create_task(_retry_loop())
            self._reconnect_tasks[node_id] = task
            task.add_done_callback(finished)

    async def _send_to_peer(self, peer: PeerSession, frame: dict[str, Any]) -> None:
        async with peer.write_lock:
            with self._lock:
                if self._peers.get(peer.node_id) is not peer or not peer.online:
                    return
            await _write_frame(peer.send_stream, frame)

    def _broadcast_frame(self, frame: dict[str, Any], *, exclude_node_id: str = '', room_version: int | None = None):
        # Capture recipients at enqueue time. The event loop may run after a switch.
        with self._lock:
            if ((room_version is not None and room_version != self._room_version)
                    or frame.get('roomId', self._room_id) != self._room_id):
                return self._send_snapshot([], frame)
            peers = [p for nid, p in self._peers.items() if nid != exclude_node_id and p.online]
        return self._send_snapshot(peers, frame)

    async def _send_snapshot(self, peers: list[PeerSession], frame: dict[str, Any]) -> None:
        if not peers:
            return
        await asyncio.gather(
            *(self._safe_send_to_peer(p, frame) for p in peers),
            return_exceptions=True,
        )

    async def _safe_send_to_peer(self, peer: PeerSession, frame: dict[str, Any]) -> None:
        try:
            await self._send_to_peer(peer, frame)
        except Exception:
            peer.online = False

    async def _broadcast_capabilities(self) -> None:
        sbx = self._current_sandbox_state(force_refresh=False)
        with self._lock:
            if not self._room_id:
                return
            frame = {
                'type': 'CAPABILITIES',
                'nodeId': self._node_id,
                'nickname': str(self._config.get('nickname') or '星穹节点'),
                'sharedClis': list(self._config.get('shared_clis') or []),
                'sandboxMode': sbx['active_mode'],
                'queueDepth': self._remote_queue.depth,
            }
        await self._broadcast_frame(frame)

    # --------------------- 核心对外业务 API ---------------------

    def _switch_room_locked(self, room_id: str, room_key: str) -> list[PeerSession]:
        """Invalidate all work belonging to the old room before publishing a new one."""
        self._room_version += 1
        peers = list(self._peers.values())
        for peer in peers:
            peer.online = False
        self._peers.clear()
        self._connecting_nodes.clear()
        self._known_peer_tickets.clear()
        for task in self._reconnect_tasks.values():
            if self._loop and self._loop.is_running():
                self._loop.call_soon_threadsafe(task.cancel)
        self._reconnect_tasks.clear()
        for pending in self._pending_approvals.values():
            self._resolve_approval(pending, False)
        self._pending_approvals.clear()
        self._current_ticket = ''
        self._active_pin = None
        self._messages.clear()
        self._messages_by_id.clear()
        self._seen_ids.clear()
        self._seen_set.clear()
        # Drop room-scoped handles only. Never delete downloaded files or device trust.
        self._files_by_id.clear()
        self._incoming_files.clear()
        for q in self._subscribers:
            while not q.empty():
                try:
                    q.get_nowait()
                except queue.Empty:
                    break
        self._room_id, self._room_key = room_id, room_key
        return peers

    @staticmethod
    def _close_room_peers(peers: list[PeerSession]) -> None:
        for peer in peers:
            try:
                peer.conn.close(0, b'Left room')
            except Exception:
                pass

    def _check_room_locked(self, room_id: str | None, room_version: int | None) -> None:
        if ((room_id is not None and room_id != self._room_id)
                or (room_version is not None and (type(room_version) is not int or room_version != self._room_version))):
            raise ValueError('房间已切换，请确认当前房间后重试。')

    def _outgoing_version(self, room_id: str | None, room_version: int | None) -> int:
        with self._lock:
            self._check_room_locked(room_id, room_version)
            version = self._room_version
            if self._room_id:
                return version
        return self.create_room_ticket(_expected_version=version)['room_version']

    def create_room_ticket(self, room_name: str | None = None, *, reset_room: bool = False,
                           _expected_version: int | None = None) -> dict[str, Any]:
        """创建或复用加密房间，生成不含 PIN 的匹配码 + 独立 6 位一次性 3 分钟 PIN 码。"""
        self._run_sync(self._ensure_endpoint_async(), timeout=15.0)
        old_peers = []
        with self._lock:
            self._check_room_locked(None, _expected_version)
            ep_ticket = str(iroh.EndpointTicket.from_addr(self._endpoint.addr()))
            if room_name and room_name.strip():
                self._room_name = room_name.strip()[:40]
                self._config['room_name'] = self._room_name
                self._save_config(self._config)
            if reset_room or not self._room_id or not self._room_key:
                old_peers = self._switch_room_locked(secrets.token_urlsafe(10), secrets.token_urlsafe(24))
            ticket = encode_room_ticket({
                'v': 1,
                'roomId': self._room_id,
                'roomName': self._room_name,
                'roomKey': self._room_key,
                'hostNodeId': self._node_id,
                'hostNickname': str(self._config.get('nickname') or '星穹节点'),
                'endpointTicket': ep_ticket,
            })
            self._current_ticket = ticket
            pin_rec = self._mint_new_pin()
            version, room_id, name = self._room_version, self._room_id, self._room_name
        self._close_room_peers(old_peers)
        self._emit_ui('status', self.get_status())
        return {
            'ok': True,
            'ticket': ticket,
            'pin': pin_rec.pin,
            'pin_expires_at': int(pin_rec.expires_at * 1000),
            'room_id': room_id,
            'room_version': version,
            'room_name': name,
            'node_id': self._node_id,
            'status': self.get_status(),
        }

    def join_room_by_ticket(self, ticket_str: str, *, pin: str = '') -> dict[str, Any]:
        """粘贴匹配码 + 6 位 PIN 码建立加密直连（已信任设备重连无需 PIN）。"""
        parsed = decode_room_ticket(ticket_str)
        room_id = parsed['roomId']
        room_key = parsed['roomKey']
        room_name = str(parsed.get('roomName') or '星穹 P2P 加密群聊')
        ep_ticket = parsed['endpointTicket']
        host_node_id = str(parsed.get('hostNodeId') or '')

        self._run_sync(self._ensure_endpoint_async(), timeout=15.0)
        if host_node_id and host_node_id == self._node_id:
            raise ValueError('不能加入本机自己生成的匹配码，请将其发给朋友或在另一个 StarBot 实例中输入。')

        old_peers: list[PeerSession] = []
        with self._lock:
            if (self._room_id, self._room_key) != (room_id, room_key):
                old_peers = self._switch_room_locked(room_id, room_key)
            version = self._room_version
            self._room_name = room_name
            self._current_ticket = ticket_str.strip()

        self._close_room_peers(old_peers)

        peer = self._run_sync(
            self._connect_to_ticket_async(
                ep_ticket,
                room_version=version,
                expected_node_id=host_node_id,
                pin=re.sub(r'\s+', '', pin or ''),
                trust_host_on_success=True,
            ),
            timeout=APPROVAL_TIMEOUT_SECONDS + 15.0,
        )
        with self._lock:
            self._check_room_locked(room_id, version)
        self._emit_ui('status', self.get_status())
        return {
            'ok': True,
            'room_id': room_id,
            'room_version': version,
            'room_name': room_name,
            'connected_peer': peer.public_dict(),
            'status': self.get_status(),
        }

    def leave_room(self) -> dict[str, Any]:
        with self._lock:
            peers = self._switch_room_locked('', '')
        self._close_room_peers(peers)
        self._emit_ui('status', self.get_status())
        return self.get_status()

    def clear_local_messages(self) -> dict[str, Any]:
        with self._lock:
            self._messages.clear()
            self._messages_by_id.clear()
        self._emit_ui('cleared', {})
        return {'ok': True}

    def update_config(self, payload: dict[str, Any]) -> dict[str, Any]:
        if not isinstance(payload, dict):
            raise ValueError('配置参数无效。')
        with self._lock:
            cfg = dict(self._config)
            if isinstance(payload.get('nickname'), str) and payload['nickname'].strip():
                cfg['nickname'] = payload['nickname'].strip()[:24]
            if isinstance(payload.get('room_name'), str) and payload['room_name'].strip():
                cfg['room_name'] = payload['room_name'].strip()[:40]
                self._room_name = cfg['room_name']
            if isinstance(payload.get('shared_clis'), list):
                cfg['shared_clis'] = sorted({
                    str(c).strip().lower() for c in payload['shared_clis']
                    if str(c).strip().lower() in CLI_CATALOG
                })
            if isinstance(payload.get('remote_args'), dict):
                merged = dict(cfg.get('remote_args') or {})
                for k, v in payload['remote_args'].items():
                    if k in CLI_CATALOG and isinstance(v, str):
                        merged[k] = v.strip()
                cfg['remote_args'] = merged
            if isinstance(payload.get('custom_bins'), dict):
                cb = dict(cfg.get('custom_bins') or {})
                for k, v in payload['custom_bins'].items():
                    if k in CLI_CATALOG and isinstance(v, str):
                        cb[k] = v.strip()
                cfg['custom_bins'] = cb
            if isinstance(payload.get('custom_auth_dirs'), dict):
                ca = dict(cfg.get('custom_auth_dirs') or {})
                for k, v in payload['custom_auth_dirs'].items():
                    if k in CLI_CATALOG and isinstance(v, str):
                        ca[k] = v.strip()
                cfg['custom_auth_dirs'] = ca
            if payload.get('sandbox_mode_pref') in ('auto', 'lightweight'):
                cfg['sandbox_mode_pref'] = payload['sandbox_mode_pref']
            if isinstance(payload.get('docker_image'), str) and payload['docker_image'].strip():
                cfg['docker_image'] = payload['docker_image'].strip()
            if isinstance(payload.get('docker_bin'), str):
                cfg['docker_bin'] = payload['docker_bin'].strip()
            if isinstance(payload.get('sandbox_proxy_url'), str):
                cfg['sandbox_proxy_url'] = payload['sandbox_proxy_url'].strip()
            if payload.get('timeout_seconds') is not None:
                try:
                    t = int(payload['timeout_seconds'])
                    if 10 <= t <= 600:
                        cfg['timeout_seconds'] = t
                except (ValueError, TypeError):
                    pass
            if payload.get('max_file_mb') is not None:
                try:
                    mb = int(payload['max_file_mb'])
                    if 1 <= mb <= 200:
                        cfg['max_file_mb'] = mb
                except (ValueError, TypeError):
                    pass
            self._config = cfg
            self._save_config(cfg)

        if self._loop and self._endpoint:
            self._submit_coro(self._broadcast_capabilities())
        self._emit_ui('peers', {'peers': self.list_peers(), 'available_ais': self.list_available_ais()})
        self._emit_ui('status', self.get_status(refresh_docker=True))
        return self.get_status(refresh_docker=False)

    # --------------------- 文件附件分块收发与本地下载 ---------------------

    def get_file_record(self, file_id: str) -> dict[str, Any] | None:
        with self._lock:
            rec = self._files_by_id.get((file_id or '').strip())
            return dict(rec) if rec else None

    def send_file_attachment(
        self,
        *,
        file_path: str = '',
        raw_bytes: bytes | None = None,
        file_name: str = '',
        mime_type: str = '',
        caption: str = '',
        human_only: bool = False,
        room_id: str | None = None,
        room_version: int | None = None,
    ) -> dict[str, Any]:
        """人类成员主动向 P2P 加密群发送图片、视频或任意文件（最高 100MB 分块直传 + SHA-256 校验）。"""
        version = self._outgoing_version(room_id, room_version)
        with self._lock:
            self._check_room_locked(None, version)
            max_mb = max(1, int(self._config.get('max_file_mb') or 100))
            max_bytes = max_mb * 1024 * 1024
            sender_nick = str(self._config.get('nickname') or '我')
            sender_id = self._node_id
            room_id = self._room_id

        file_id = uuid.uuid4().hex[:16]
        src_path = Path(file_path).expanduser().resolve() if file_path else None
        if src_path is not None:
            if not src_path.is_file():
                raise ValueError('选中的文件不存在或无法读取。')
            size_bytes = src_path.stat().st_size
            if size_bytes <= 0:
                raise ValueError('不能发送空文件。')
            if size_bytes > max_bytes:
                raise ValueError(f'单文件超过当前上限（{max_mb} MB），请压缩后再发或在设置中调大上限。')
            safe_name = _sanitize_filename(file_name or src_path.name)
            stored_path = (self.files_dir / f'{file_id}_{safe_name}').resolve()
            shutil.copy2(src_path, stored_path)
        elif raw_bytes is not None:
            size_bytes = len(raw_bytes)
            if size_bytes <= 0:
                raise ValueError('不能发送空文件。')
            if size_bytes > max_bytes:
                raise ValueError(f'单文件超过当前上限（{max_mb} MB），请压缩后再发或在设置中调大上限。')
            safe_name = _sanitize_filename(file_name or 'clipboard_image.png')
            stored_path = (self.files_dir / f'{file_id}_{safe_name}').resolve()
            stored_path.write_bytes(raw_bytes)
        else:
            raise ValueError('请提供有效的文件路径或文件内容。')

        # 流式计算 SHA-256，避免百兆视频占用过高内存
        h = hashlib.sha256()
        with stored_path.open('rb') as fh:
            while True:
                blk = fh.read(1024 * 1024)
                if not blk:
                    break
                h.update(blk)
        sha_hex = h.hexdigest().lower()

        resolved_mime = _guess_mime_type(safe_name, mime_type)
        kind = _classify_media_kind(safe_name, resolved_mime)
        total_chunks = max(1, (size_bytes + ATTACHMENT_CHUNK_RAW_BYTES - 1) // ATTACHMENT_CHUNK_RAW_BYTES)
        now_ms = int(time.time() * 1000)
        clean_caption = (caption or '').strip()

        meta_record = {
            'fileId': file_id,
            'messageId': '',
            'fileName': safe_name,
            'mimeType': resolved_mime,
            'kind': kind,
            'sizeBytes': size_bytes,
            'sha256': sha_hex,
            'senderId': sender_id,
            'senderNickname': sender_nick,
            'caption': clean_caption,
            'humanOnly': bool(human_only),
            'createdAt': now_ms,
            'localPath': str(stored_path),
            'downloadUrl': f'/api/p2p/files/{file_id}',
        }
        with self._lock:
            self._check_room_locked(room_id, version)
            msg = self._attach_file_to_room(meta_record)

        meta_frame = {
            'type': 'FILE_ATTACHMENT',
            'stage': 'meta',
            'fileId': file_id,
            'messageId': '',
            'roomId': room_id,
            'fileName': safe_name,
            'mimeType': resolved_mime,
            'kind': kind,
            'sizeBytes': size_bytes,
            'sha256': sha_hex,
            'totalChunks': total_chunks,
            'senderId': sender_id,
            'senderNickname': sender_nick,
            'caption': clean_caption,
            'humanOnly': bool(human_only),
            'createdAt': now_ms,
        }
        self._submit_coro(self._broadcast_file_chunks_async(stored_path, meta_frame, file_id, total_chunks, version))
        return {'ok': True, 'file': meta_record, 'message': msg, 'room_id': room_id, 'room_version': version}

    async def _broadcast_file_chunks_async(
        self,
        stored_path: Path,
        meta_frame: dict[str, Any],
        file_id: str,
        total_chunks: int,
        room_version: int,
    ) -> None:
        """按顺序流式广播文件元数据与 256KiB 分块，防止百兆视频瞬时塞爆事件循环。"""
        if room_version != self._room_version:
            return
        await self._broadcast_frame(meta_frame, room_version=room_version)
        try:
            with stored_path.open('rb') as fh:
                for idx in range(total_chunks):
                    if room_version != self._room_version:
                        return
                    chunk = fh.read(ATTACHMENT_CHUNK_RAW_BYTES)
                    if not chunk:
                        break
                    chunk_frame = {
                        'type': 'FILE_ATTACHMENT',
                        'stage': 'chunk',
                        'fileId': file_id,
                        'chunkIndex': idx,
                        'totalChunks': total_chunks,
                        'dataB64': base64.b64encode(chunk).decode('ascii'),
                    }
                    await self._broadcast_frame(chunk_frame, room_version=room_version)
                    if room_version != self._room_version:
                        return
                    if total_chunks >= 8 and (idx == total_chunks - 1 or idx % 4 == 0):
                        pct = int(((idx + 1) * 100) / total_chunks)
                        self._emit_ui('file_progress', {
                            'fileId': file_id,
                            'fileName': meta_frame.get('fileName', ''),
                            'kind': meta_frame.get('kind', 'file'),
                            'direction': 'upload',
                            'percent': pct,
                            'senderNickname': meta_frame.get('senderNickname', ''),
                        }, room_version=room_version)
        except OSError:
            pass

    def _register_and_broadcast_artifact(
        self,
        artifact: GeneratedArtifact,
        *,
        ai_message_id: str,
        sender_label: str,
        room_version: int,
    ) -> None:
        """将 Docker 沙箱新生成的产出文件归档本地并通过 FILE_ATTACHMENT 分块广播至群内所有成员。"""
        file_id = uuid.uuid4().hex[:16]
        safe_name = _sanitize_filename(artifact.name)
        stored_path = (self.files_dir / f'{file_id}_{safe_name}').resolve()
        shutil.copy2(artifact.path, stored_path)

        size_bytes = stored_path.stat().st_size
        total_chunks = max(1, (size_bytes + ATTACHMENT_CHUNK_RAW_BYTES - 1) // ATTACHMENT_CHUNK_RAW_BYTES)
        now_ms = int(time.time() * 1000)
        resolved_mime = _guess_mime_type(safe_name, artifact.mime_type)
        kind = _classify_media_kind(safe_name, resolved_mime)

        meta_record = {
            'fileId': file_id,
            'messageId': ai_message_id,
            'fileName': safe_name,
            'mimeType': resolved_mime,
            'kind': kind,
            'sizeBytes': size_bytes,
            'sha256': artifact.sha256,
            'senderId': self._node_id,
            'senderNickname': sender_label,
            'caption': '',
            'humanOnly': False,
            'createdAt': now_ms,
            'localPath': str(stored_path),
            'downloadUrl': f'/api/p2p/files/{file_id}',
        }
        with self._lock:
            if room_version != self._room_version:
                return
            self._attach_file_to_room(meta_record)

        meta_frame = {
            'type': 'FILE_ATTACHMENT',
            'stage': 'meta',
            'fileId': file_id,
            'messageId': ai_message_id,
            'fileName': safe_name,
            'mimeType': resolved_mime,
            'kind': kind,
            'sizeBytes': size_bytes,
            'sha256': artifact.sha256,
            'totalChunks': total_chunks,
            'senderId': self._node_id,
            'senderNickname': sender_label,
            'caption': '',
            'humanOnly': False,
            'createdAt': now_ms,
        }
        self._submit_coro(self._broadcast_file_chunks_async(stored_path, meta_frame, file_id, total_chunks, room_version))

    def _attach_file_to_room(self, file_rec: dict[str, Any]) -> dict[str, Any]:
        fid = file_rec['fileId']
        # 本地 UI（127.0.0.1 + CSRF）可读取 localPath 用于 WPF 视频播放器零缓冲秒开与流畅拖动进度条；
        # 远端 P2P 帧永远不携带 localPath。
        ui_file_rec = dict(file_rec)
        with self._lock:
            self._files_by_id[fid] = dict(file_rec)
            msg_id = 'file:' + fid
            existing = self._messages_by_id.get(msg_id)
            if existing is None:
                msg = {
                    'type': 'FILE_ATTACHMENT',
                    'messageId': msg_id,
                    'parentMessageId': file_rec.get('messageId', ''),
                    'roomId': self._room_id,
                    'senderId': file_rec.get('senderId', ''),
                    'senderNickname': file_rec.get('senderNickname', '沙箱产物'),
                    'role': 'file',
                    'content': str(file_rec.get('caption') or ''),
                    'file': ui_file_rec,
                    'humanOnly': bool(file_rec.get('humanOnly', False)),
                    'status': 'done',
                    'createdAt': file_rec.get('createdAt', int(time.time() * 1000)),
                }
                self._messages.append(msg)
                self._messages_by_id[msg_id] = msg
                self._emit_ui('message', msg)
                existing = msg
        self._emit_ui('file_attachment', ui_file_rec)
        return existing

    def _handle_incoming_file_frame(self, peer: PeerSession, msg: dict[str, Any]) -> None:
        stage = str(msg.get('stage') or '')
        fid = str(msg.get('fileId') or '').strip()
        if not fid:
            return
        max_bytes = max(1, int(self._config.get('max_file_mb') or 100)) * 1024 * 1024
        max_chunks = max(512, (max_bytes // ATTACHMENT_CHUNK_RAW_BYTES) + 8)

        if stage == 'meta':
            size_bytes = int(msg.get('sizeBytes') or 0)
            total_chunks = int(msg.get('totalChunks') or 0)
            if size_bytes <= 0 or size_bytes > max_bytes or total_chunks <= 0 or total_chunks > max_chunks:
                return
            safe_name = _sanitize_filename(str(msg.get('fileName') or 'file.bin'))
            mime_type = _guess_mime_type(safe_name, str(msg.get('mimeType') or ''))
            kind = str(msg.get('kind') or _classify_media_kind(safe_name, mime_type))
            if kind not in ('image', 'video', 'file'):
                kind = _classify_media_kind(safe_name, mime_type)
            temp_path = (self.files_dir / f'{fid}.part').resolve()
            if self.files_dir not in temp_path.parents:
                return
            with self._lock:
                if fid in self._files_by_id or fid in self._incoming_files:
                    return
                # 预分配临时分块文件，百兆视频按偏移随机落盘零内存暴涨
                try:
                    with temp_path.open('wb') as tf:
                        tf.truncate(size_bytes)
                except OSError:
                    return
                self._incoming_files[fid] = _IncomingFileBuffer(
                    file_id=fid,
                    message_id=str(msg.get('messageId') or ''),
                    file_name=safe_name,
                    mime_type=mime_type,
                    size_bytes=size_bytes,
                    expected_sha256=str(msg.get('sha256') or '').lower(),
                    total_chunks=total_chunks,
                    sender_id=str(msg.get('senderId') or peer.node_id),
                    sender_nickname=str(msg.get('senderNickname') or peer.nickname),
                    created_at=int(msg.get('createdAt') or time.time() * 1000),
                    temp_path=temp_path,
                    kind=kind,
                    caption=str(msg.get('caption') or ''),
                    human_only=bool(msg.get('humanOnly', False)),
                )
            self._emit_ui('file_progress', {
                'fileId': fid,
                'fileName': safe_name,
                'kind': kind,
                'direction': 'download',
                'percent': 0,
                'senderNickname': str(msg.get('senderNickname') or peer.nickname),
            })
            self._submit_coro(self._broadcast_frame(msg, exclude_node_id=peer.node_id))
            return

        if stage == 'chunk':
            idx = int(msg.get('chunkIndex', -1))
            b64 = str(msg.get('dataB64') or '')
            if idx < 0 or not b64:
                return
            try:
                raw_chunk = base64.b64decode(b64, validate=True)
            except Exception:
                return
            if len(raw_chunk) > ATTACHMENT_CHUNK_RAW_BYTES + 1024:
                return

            finished_buf: _IncomingFileBuffer | None = None
            progress_evt: dict[str, Any] | None = None
            with self._lock:
                buf = self._incoming_files.get(fid)
                if buf is None or idx >= buf.total_chunks or idx in buf.received_chunks:
                    return
                offset = idx * ATTACHMENT_CHUNK_RAW_BYTES
                if offset + len(raw_chunk) > buf.size_bytes:
                    return
                try:
                    with buf.temp_path.open('r+b') as tf:
                        tf.seek(offset)
                        tf.write(raw_chunk)
                except OSError:
                    return
                buf.received_chunks.add(idx)
                pct = int((len(buf.received_chunks) * 100) / buf.total_chunks)
                if pct >= buf.last_progress_pct + 5 or len(buf.received_chunks) == buf.total_chunks:
                    buf.last_progress_pct = pct
                    progress_evt = {
                        'fileId': fid,
                        'fileName': buf.file_name,
                        'kind': buf.kind,
                        'direction': 'download',
                        'percent': pct,
                        'senderNickname': buf.sender_nickname,
                    }
                if len(buf.received_chunks) == buf.total_chunks:
                    finished_buf = self._incoming_files.pop(fid, None)

            if progress_evt is not None:
                self._emit_ui('file_progress', progress_evt)
            self._submit_coro(self._broadcast_frame(msg, exclude_node_id=peer.node_id))

            if finished_buf is not None:
                try:
                    h = hashlib.sha256()
                    total_read = 0
                    with finished_buf.temp_path.open('rb') as tf:
                        while True:
                            blk = tf.read(1024 * 1024)
                            if not blk:
                                break
                            h.update(blk)
                            total_read += len(blk)
                    actual_sha = h.hexdigest().lower()
                    if total_read != finished_buf.size_bytes or (finished_buf.expected_sha256 and actual_sha != finished_buf.expected_sha256):
                        finished_buf.temp_path.unlink(missing_ok=True)
                        return
                    final_path = (self.files_dir / f'{finished_buf.file_id}_{finished_buf.file_name}').resolve()
                    if self.files_dir not in final_path.parents:
                        finished_buf.temp_path.unlink(missing_ok=True)
                        return
                    finished_buf.temp_path.replace(final_path)
                    self._attach_file_to_room({
                        'fileId': finished_buf.file_id,
                        'messageId': finished_buf.message_id,
                        'fileName': finished_buf.file_name,
                        'mimeType': finished_buf.mime_type,
                        'kind': finished_buf.kind,
                        'sizeBytes': total_read,
                        'sha256': actual_sha,
                        'senderId': finished_buf.sender_id,
                        'senderNickname': finished_buf.sender_nickname,
                        'caption': finished_buf.caption,
                        'humanOnly': finished_buf.human_only,
                        'createdAt': finished_buf.created_at,
                        'localPath': str(final_path),
                        'downloadUrl': f'/api/p2p/files/{finished_buf.file_id}',
                    })
                except OSError:
                    try:
                        finished_buf.temp_path.unlink(missing_ok=True)
                    except OSError:
                        pass

    # --------------------- 消息记录、上下文拼装与 @AI 路由 ---------------------

    def _mark_seen(self, msg_id: str) -> bool:
        with self._lock:
            if msg_id in self._seen_set:
                return False
            if len(self._seen_ids) == self._seen_ids.maxlen:
                oldest = self._seen_ids.popleft()
                self._seen_set.discard(oldest)
            self._seen_ids.append(msg_id)
            self._seen_set.add(msg_id)
            return True

    def _append_message(self, msg: dict[str, Any]) -> None:
        with self._lock:
            mid = msg['messageId']
            if mid in self._messages_by_id:
                return
            self._messages.append(msg)
            self._messages_by_id[mid] = msg
            if len(self._messages) > 500:
                removed = self._messages.pop(0)
                self._messages_by_id.pop(removed['messageId'], None)
        self._emit_ui('message', msg)

    def _build_recent_context(self, exclude_id: str = '') -> list[str]:
        with self._lock:
            eligible = [
                m for m in self._messages
                if not m.get('humanOnly')
                and m.get('role') in ('human', 'assistant')
                and m.get('messageId') != exclude_id
                and m.get('status') == 'done'
                and str(m.get('content') or '').strip()
            ]
        tail = eligible[-MAX_CONTEXT_MESSAGES:]
        return [f"[{m['senderNickname']}]: {m['content']}" for m in tail]

    def _format_ai_prompt(self, context_lines: list[str], caller_nick: str, question: str) -> str:
        parts = [
            '你正在参与一个端到端加密的 StarBot 多人 P2P 群聊，请结合最近群聊上下文，直接、清晰地用中文回复最新提问（支持 Markdown、HTML/SVG 代码块演示）。'
        ]
        if context_lines:
            parts.append('=== 最近群聊上下文（已自动过滤“仅人类可见”消息） ===\n' + '\n'.join(context_lines))
        parts.append(f'=== 最新提问 ===\n[{caller_nick}]: {question}')
        return '\n\n'.join(parts)

    def list_available_ais(self) -> list[dict[str, Any]]:
        with self._lock:
            my_nick = str(self._config.get('nickname') or '我')
            my_node = self._node_id or 'local'
            my_shared = set(self._config.get('shared_clis') or [])
            peers = [p for p in self._peers.values() if p.online]
            custom_bins = dict(self._config.get('custom_bins') or {})
            rargs = dict(self._config.get('remote_args') or {})

        items: list[dict[str, Any]] = []
        for p in peers:
            mode_tag = 'Docker 沙箱' if p.sandbox_mode == 'docker' else '轻量沙箱'
            for cid in p.shared_clis:
                if cid not in CLI_CATALOG:
                    continue
                cname = CLI_CATALOG[cid].name
                items.append({
                    'target_node_id': p.node_id,
                    'owner_nickname': p.nickname,
                    'cli_id': cid,
                    'cli_name': cname,
                    'is_remote': True,
                    'sandbox_mode': p.sandbox_mode,
                    'mention': f'@{p.nickname}/{cid}',
                    'label': f'{p.nickname} · {cname}（远端 · {mode_tag}）',
                })

        for info in detect_available_clis(custom_bins, rargs):
            if not info['installed']:
                continue
            cid = info['id']
            items.append({
                'target_node_id': my_node,
                'owner_nickname': my_nick,
                'cli_id': cid,
                'cli_name': info['name'],
                'is_remote': False,
                'shared_to_peers': cid in my_shared,
                'mention': f'@{my_nick}/{cid}',
                'label': f'{my_nick} · {info["name"]}（本机）',
            })
        return items

    def _resolve_mention_target(
        self,
        content: str,
        explicit_node_id: str = '',
        explicit_cli_id: str = '',
    ) -> tuple[str, str] | None:
        if explicit_cli_id and explicit_cli_id.lower() in CLI_CATALOG:
            return explicit_node_id or self._node_id, explicit_cli_id.lower()

        with self._lock:
            peers = [p for p in self._peers.values() if p.online]
            my_nick = str(self._config.get('nickname') or '')
            my_node = self._node_id

        for m in re.finditer(r'@([^\s/@·:：,，。!！?？]+)[/·](gemini|claude|codex|dsh)\b', content, re.IGNORECASE):
            owner_q = m.group(1).strip().lower()
            cli_id = m.group(2).strip().lower()
            if owner_q in (my_nick.lower(), '我', 'self', 'local'):
                return my_node, cli_id
            for p in peers:
                if p.nickname.lower() == owner_q or p.node_id.lower().startswith(owner_q):
                    return p.node_id, cli_id

        m2 = re.search(r'@(gemini|claude|codex|dsh)(?=$|[\s,，。!！?？:：、])', content, re.IGNORECASE)
        if not m2:
            m2 = re.search(r'@(gemini|claude|codex|dsh)', content, re.IGNORECASE)
        if not m2:
            return None
        cli_id = m2.group(1).strip().lower()
        for p in peers:
            if cli_id in p.shared_clis:
                return p.node_id, cli_id
        return my_node, cli_id

    def send_chat_message(
        self,
        content: str,
        *,
        human_only: bool = False,
        target_node_id: str = '',
        target_cli_id: str = '',
        room_id: str | None = None,
        room_version: int | None = None,
    ) -> dict[str, Any]:
        text = (content or '').strip()
        if not text:
            raise ValueError('消息内容不能为空。')
        version = self._outgoing_version(room_id, room_version)
        with self._lock:
            self._check_room_locked(None, version)
            sender_nick = str(self._config.get('nickname') or '我')
            sender_id = self._node_id
            room_id = self._room_id

        msg_id = uuid.uuid4().hex
        now_ms = int(time.time() * 1000)
        chat_msg = {
            'type': 'CHAT_MESSAGE',
            'messageId': msg_id,
            'roomId': room_id,
            'senderId': sender_id,
            'senderNickname': sender_nick,
            'role': 'human',
            'content': text,
            'humanOnly': bool(human_only),
            'status': 'done',
            'createdAt': now_ms,
        }
        with self._lock:
            self._check_room_locked(room_id, version)
            self._mark_seen(msg_id)
            self._append_message(chat_msg)
            self._submit_coro(self._broadcast_frame(chat_msg))

        invoked: dict[str, Any] | None = None
        if not human_only:
            resolved = self._resolve_mention_target(text, target_node_id, target_cli_id)
            if resolved:
                tgt_node, cli_id = resolved
                invoked = self.invoke_ai(
                    target_node_id=tgt_node,
                    cli_id=cli_id,
                    question=text,
                    trigger_message_id=msg_id,
                    room_version=version,
                )
        return {'ok': True, 'message': chat_msg, 'invoked': invoked, 'room_id': room_id, 'room_version': version}

    def invoke_ai(
        self,
        *,
        target_node_id: str,
        cli_id: str,
        question: str,
        trigger_message_id: str = '',
        room_id: str | None = None,
        room_version: int | None = None,
    ) -> dict[str, Any]:
        cid = (cli_id or '').strip().lower()
        if cid not in CLI_CATALOG:
            raise ValueError(f'不支持的 CLI：{cli_id}')
        version = self._outgoing_version(room_id, room_version)
        with self._lock:
            self._check_room_locked(None, version)
            caller_nick = str(self._config.get('nickname') or '我')
            caller_id = self._node_id
            room_id = self._room_id
            peer = self._peers.get(target_node_id)
            target_nick = caller_nick if target_node_id == caller_id else (peer.nickname if peer else target_node_id[:8])

        ai_msg_id = uuid.uuid4().hex
        req_id = uuid.uuid4().hex
        context_lines = self._build_recent_context(exclude_id=trigger_message_id)
        cli_label = f'{target_nick} · {CLI_CATALOG[cid].name}'

        invoke_frame = {
            'type': 'AI_INVOKE',
            'requestId': req_id,
            'messageId': ai_msg_id,
            'roomId': room_id,
            'targetNodeId': target_node_id,
            'targetNickname': target_nick,
            'cliId': cid,
            'cliLabel': cli_label,
            'callerNodeId': caller_id,
            'callerNickname': caller_nick,
            'question': question,
            'contextLines': context_lines,
            'createdAt': int(time.time() * 1000),
        }

        placeholder = {
            'type': 'AI_PLACEHOLDER',
            'messageId': ai_msg_id,
            'roomId': room_id,
            'senderId': target_node_id,
            'senderNickname': cli_label,
            'role': 'assistant',
            'cliId': cid,
            'origin': 'local' if target_node_id == caller_id else 'remote',
            'sandboxMode': 'local' if target_node_id == caller_id else (peer.sandbox_mode if peer else 'lightweight'),
            'content': '',
            'humanOnly': False,
            'status': 'streaming',
            'createdAt': invoke_frame['createdAt'],
        }
        with self._lock:
            self._check_room_locked(room_id, version)
            self._append_message(placeholder)
            self._submit_coro(self._broadcast_frame(placeholder))
            if target_node_id == caller_id:
                threading.Thread(target=self._run_ai_invoke_worker, args=(invoke_frame, 'local', version), daemon=True).start()
            elif peer is None or not peer.online:
                self._finish_ai_error(ai_msg_id, cli_label, 'PEER_OFFLINE', f'目标节点「{target_nick}」当前不在线。')
            else:
                self._submit_coro(self._safe_send_to_peer(peer, invoke_frame))

        return {'requestId': req_id, 'messageId': ai_msg_id, 'targetNodeId': target_node_id, 'cliId': cid,
                'room_id': room_id, 'room_version': version}

    # --------------------- 对端消息分发与远端沙盒执行 ---------------------

    async def _dispatch_peer_frame(self, peer: PeerSession, msg: dict[str, Any]) -> None:
        # Commit each local change and capture its recipients in one room.
        # Never await a transport operation while holding the service lock.
        with self._lock:
            if (self._peers.get(peer.node_id) is not peer or not peer.online or not self._room_id
                    or msg.get('roomId', self._room_id) != self._room_id):
                return
            outgoing = self._process_frame_locked(peer, msg)
        if outgoing is not None:
            await outgoing

    def _process_frame_locked(self, peer: PeerSession, msg: dict[str, Any]):
        mtype = str(msg.get('type') or '')

        if mtype == 'PING':
            return self._safe_send_to_peer(peer, {'type': 'PONG', 'ts': msg.get('ts')})
        if mtype == 'PONG':
            return

        if mtype == 'CAPABILITIES':
            peer.nickname = str(msg.get('nickname') or peer.nickname)[:24]
            peer.shared_clis = [c for c in (msg.get('sharedClis') or []) if c in CLI_CATALOG]
            peer.sandbox_mode = str(msg.get('sandboxMode') or peer.sandbox_mode)
            peer.queue_depth = int(msg.get('queueDepth') or 0)
            self._emit_ui('peers', {'peers': self.list_peers(), 'available_ais': self.list_available_ais()})
            return

        if mtype == 'CHAT_MESSAGE':
            mid = str(msg.get('messageId') or '')
            if not mid or not self._mark_seen(mid):
                return
            self._append_message(msg)
            return self._broadcast_frame(msg, exclude_node_id=peer.node_id)

        if mtype == 'AI_PLACEHOLDER':
            mid = str(msg.get('messageId') or '')
            if not mid or not self._mark_seen('ph:' + mid):
                return
            self._append_message(msg)
            return self._broadcast_frame(msg, exclude_node_id=peer.node_id)

        if mtype == 'AI_INVOKE':
            target_id = str(msg.get('targetNodeId') or '')
            if target_id != self._node_id:
                return
            req_id = str(msg.get('requestId') or uuid.uuid4().hex)
            if not self._mark_seen('inv:' + req_id):
                return
            self._handle_remote_ai_invoke(msg)
            return

        if mtype == 'AI_STREAM_CHUNK':
            self._apply_stream_chunk(
                str(msg.get('messageId') or ''),
                str(msg.get('chunk') or ''),
                str(msg.get('cliLabel') or 'AI'),
                relay_exclude=peer.node_id,
                chunk_seq=str(msg.get('seq') or ''),
            )
            return

        if mtype == 'AI_STREAM_DONE':
            mid = str(msg.get('messageId') or '')
            if not mid or not self._mark_seen('done:' + mid):
                return
            self._apply_stream_done(mid, str(msg.get('content') or ''), str(msg.get('cliLabel') or 'AI'))
            return self._broadcast_frame(msg, exclude_node_id=peer.node_id)

        if mtype == 'AI_ERROR':
            mid = str(msg.get('messageId') or '')
            if not mid or not self._mark_seen('err:' + mid):
                return
            self._apply_ai_error(
                mid,
                str(msg.get('cliLabel') or 'AI'),
                str(msg.get('code') or 'AI_ERROR'),
                str(msg.get('error') or '远端执行失败'),
            )
            return self._broadcast_frame(msg, exclude_node_id=peer.node_id)

        if mtype == 'FILE_ATTACHMENT':
            self._handle_incoming_file_frame(peer, msg)
            return

    def _handle_remote_ai_invoke(self, invoke_frame: dict[str, Any]) -> None:
        ai_msg_id = str(invoke_frame.get('messageId') or uuid.uuid4().hex)
        cli_id = str(invoke_frame.get('cliId') or '').strip().lower()
        cli_label = str(invoke_frame.get('cliLabel') or (CLI_CATALOG[cli_id].name if cli_id in CLI_CATALOG else 'AI'))

        if ai_msg_id not in self._messages_by_id:
            self._append_message({
                'type': 'AI_PLACEHOLDER',
                'messageId': ai_msg_id,
                'roomId': self._room_id,
                'senderId': self._node_id,
                'senderNickname': cli_label,
                'role': 'assistant',
                'cliId': cli_id,
                'origin': 'remote',
                'content': '',
                'humanOnly': False,
                'status': 'streaming',
                'createdAt': int(invoke_frame.get('createdAt') or time.time() * 1000),
            })

        with self._lock:
            allowed = set(self._config.get('shared_clis') or [])

        if cli_id not in allowed:
            self._finish_ai_error(
                ai_msg_id,
                cli_label,
                'PERMISSION_DENIED',
                f'权限被拒绝（PERMISSION_DENIED）：节点「{self._config.get("nickname")}」未在共享白名单中开放 {cli_id}。',
            )
            return

        version = self._room_version
        self._remote_queue.enqueue(lambda: self._run_ai_invoke_worker(invoke_frame, 'remote', version))

    def _run_ai_invoke_worker(self, invoke_frame: dict[str, Any], origin: str, room_version: int) -> None:
        ai_msg_id = str(invoke_frame.get('messageId') or '')
        cli_id = str(invoke_frame.get('cliId') or '').strip().lower()
        cli_label = str(invoke_frame.get('cliLabel') or 'AI')
        caller_nick = str(invoke_frame.get('callerNickname') or '好友')
        question = str(invoke_frame.get('question') or '')
        context_lines = list(invoke_frame.get('contextLines') or [])
        prompt = self._format_ai_prompt(context_lines, caller_nick, question)

        with self._lock:
            if room_version != self._room_version or self._closing:
                return
            allowed = set(self._config.get('shared_clis') or [])
            remote_args = dict(self._config.get('remote_args') or {})
            custom_bins = dict(self._config.get('custom_bins') or {})
            custom_auth = dict(self._config.get('custom_auth_dirs') or {})
            timeout_s = float(self._config.get('timeout_seconds') or 120)
            sbx_pref = str(self._config.get('sandbox_mode_pref') or 'auto')
            docker_img = str(self._config.get('docker_image') or DEFAULT_DOCKER_IMAGE)
            docker_bin = str(self._config.get('docker_bin') or '')
            proxy_url = str(self._config.get('sandbox_proxy_url') or '')
            max_file_bytes = int(self._config.get('max_file_mb') or 100) * 1024 * 1024

        local_ws = None
        if origin == 'local' and self._local_workspace_getter:
            try:
                ws = self._local_workspace_getter()
                if ws:
                    local_ws = Path(ws)
            except Exception:
                pass

        seq_counter = 0

        def _on_chunk(delta: str) -> None:
            nonlocal seq_counter
            seq_counter += 1
            seq_key = f'{ai_msg_id}:{seq_counter}'
            with self._lock:
                if room_version != self._room_version:
                    return
                self._apply_stream_chunk(ai_msg_id, delta, cli_label, chunk_seq=seq_key)
                self._submit_coro(self._broadcast_frame({
                    'type': 'AI_STREAM_CHUNK',
                    'messageId': ai_msg_id,
                    'cliLabel': cli_label,
                    'seq': seq_key,
                    'chunk': delta,
                }))

        try:
            exec_res = execute_cli_sandboxed(
                cli_id,
                prompt,
                origin='remote' if origin == 'remote' else 'local',
                data_dir=self.data_dir,
                allowed_remote_clis=allowed,
                remote_args_map=remote_args,
                custom_bins=custom_bins,
                local_workspace=local_ws,
                timeout_seconds=timeout_s,
                on_chunk=_on_chunk,
                sandbox_mode_pref=sbx_pref,
                docker_image=docker_img,
                docker_bin=docker_bin,
                sandbox_proxy_url=proxy_url,
                custom_auth_dirs=custom_auth,
                max_artifact_bytes=max_file_bytes,
            )
            with self._lock:
                if room_version != self._room_version:
                    return
                self._apply_stream_done(ai_msg_id, exec_res.text, cli_label)
                self._submit_coro(self._broadcast_frame({
                    'type': 'AI_STREAM_DONE',
                    'messageId': ai_msg_id,
                    'cliLabel': cli_label,
                    'content': exec_res.text,
                }))

            # 若 Docker 模式在 /workspace/out 产出了新文件，自动分块回传群聊
            for art in exec_res.artifacts:
                if room_version != self._room_version:
                    return
                self._register_and_broadcast_artifact(art, ai_message_id=ai_msg_id, sender_label=cli_label,
                                                      room_version=room_version)
        except P2pCliError as exc:
            with self._lock:
                if room_version == self._room_version:
                    self._finish_ai_error(ai_msg_id, cli_label, exc.code, exc.message)
        except Exception as exc:
            with self._lock:
                if room_version == self._room_version:
                    self._finish_ai_error(ai_msg_id, cli_label, 'INTERNAL_ERROR', str(exc))

    def _apply_stream_chunk(
        self,
        message_id: str,
        delta: str,
        cli_label: str,
        *,
        relay_exclude: str = '',
        chunk_seq: str = '',
    ) -> None:
        if not message_id or not delta:
            return
        if chunk_seq and not self._mark_seen('ck:' + chunk_seq):
            return
        with self._lock:
            rec = self._messages_by_id.get(message_id)
            if rec is None:
                rec = {
                    'type': 'AI_PLACEHOLDER',
                    'messageId': message_id,
                    'roomId': self._room_id,
                    'senderId': '',
                    'senderNickname': cli_label,
                    'role': 'assistant',
                    'content': '',
                    'humanOnly': False,
                    'status': 'streaming',
                    'createdAt': int(time.time() * 1000),
                }
                self._messages.append(rec)
                self._messages_by_id[message_id] = rec
            rec['content'] = str(rec.get('content') or '') + delta
            rec['status'] = 'streaming'
            full_now = rec['content']
        self._emit_ui('ai_chunk', {'messageId': message_id, 'chunk': delta, 'content': full_now})
        if relay_exclude:
            self._submit_coro(self._broadcast_frame({
                'type': 'AI_STREAM_CHUNK',
                'messageId': message_id,
                'cliLabel': cli_label,
                'seq': chunk_seq,
                'chunk': delta,
            }, exclude_node_id=relay_exclude))

    def _apply_stream_done(self, message_id: str, content: str, cli_label: str) -> None:
        with self._lock:
            rec = self._messages_by_id.get(message_id)
            if rec is None:
                rec = {
                    'type': 'AI_PLACEHOLDER',
                    'messageId': message_id,
                    'roomId': self._room_id,
                    'senderId': '',
                    'senderNickname': cli_label,
                    'role': 'assistant',
                    'content': content,
                    'humanOnly': False,
                    'status': 'done',
                    'createdAt': int(time.time() * 1000),
                }
                self._messages.append(rec)
                self._messages_by_id[message_id] = rec
            else:
                if content:
                    rec['content'] = content
                rec['status'] = 'done'
            final_text = str(rec.get('content') or '')
        self._emit_ui('ai_done', {'messageId': message_id, 'content': final_text, 'status': 'done'})

    def _apply_ai_error(self, message_id: str, cli_label: str, code: str, error_text: str) -> None:
        with self._lock:
            rec = self._messages_by_id.get(message_id)
            prefix = f'[{code}] ' if code and code not in error_text else ''
            display = f'> ⚠️ {prefix}{error_text}'
            if rec is None:
                rec = {
                    'type': 'AI_PLACEHOLDER',
                    'messageId': message_id,
                    'roomId': self._room_id,
                    'senderId': '',
                    'senderNickname': cli_label,
                    'role': 'assistant',
                    'content': display,
                    'humanOnly': False,
                    'status': 'error',
                    'errorCode': code,
                    'createdAt': int(time.time() * 1000),
                }
                self._messages.append(rec)
                self._messages_by_id[message_id] = rec
            else:
                existing = str(rec.get('content') or '').strip()
                rec['content'] = f'{existing}\n\n{display}' if existing else display
                rec['status'] = 'error'
                rec['errorCode'] = code
            final_text = rec['content']
        self._emit_ui('ai_error', {'messageId': message_id, 'code': code, 'error': error_text, 'content': final_text})

    def _finish_ai_error(self, message_id: str, cli_label: str, code: str, error_text: str) -> None:
        self._apply_ai_error(message_id, cli_label, code, error_text)
        self._submit_coro(self._broadcast_frame({
            'type': 'AI_ERROR',
            'messageId': message_id,
            'cliLabel': cli_label,
            'code': code,
            'error': error_text,
        }))

    # --------------------- 状态查询与清理 ---------------------

    def list_peers(self) -> list[dict[str, Any]]:
        sbx = self._current_sandbox_state(force_refresh=False)
        with self._lock:
            self_item = {
                'node_id': self._node_id,
                'short_id': self._node_id[:10] if self._node_id else '未启动',
                'fingerprint': format_device_fingerprint(self._node_id) if self._node_id else '',
                'nickname': str(self._config.get('nickname') or '我'),
                'online': bool(self._endpoint and not self._endpoint.is_closed()),
                'shared_clis': list(self._config.get('shared_clis') or []),
                'sandbox_mode': sbx['active_mode'],
                'queue_depth': self._remote_queue.depth,
                'rtt_ms': 0,
                'is_self': True,
            }
            others = [p.public_dict() for p in self._peers.values() if p.online]
        return [self_item, *others]

    def get_status(self, *, refresh_docker: bool = False) -> dict[str, Any]:
        sbx = self._current_sandbox_state(force_refresh=refresh_docker)
        with self._lock:
            cfg = dict(self._config)
            clis = detect_available_clis(cfg.get('custom_bins'), cfg.get('remote_args'))
            shared_set = set(cfg.get('shared_clis') or [])
            for item in clis:
                item['shared'] = item['id'] in shared_set

            pin_val = ''
            pin_exp = 0
            pin_used = False
            if self._active_pin is not None:
                pin_val = self._active_pin.pin
                pin_exp = int(self._active_pin.expires_at * 1000)
                pin_used = self._active_pin.used

            pending_list = [
                {
                    'approval_id': pa.approval_id,
                    'node_id': pa.node_id,
                    'short_id': pa.node_id[:10],
                    'nickname': pa.nickname,
                    'fingerprint': pa.fingerprint,
                    'expires_at': int(pa.expires_at * 1000),
                }
                for pa in self._pending_approvals.values()
                if time.time() < pa.expires_at
            ]
            trusted_list = list(self._trusted_peers.values())
            resolved_proxy = resolve_sandbox_proxy_url(str(cfg.get('sandbox_proxy_url') or ''), data_dir=self.data_dir)

            return {
                'iroh_available': iroh is not None,
                'alpn': ALPN.decode('ascii'),
                'started': bool(self._endpoint and not self._endpoint.is_closed()),
                'endpoint_online': self._endpoint_online,
                'node_id': self._node_id,
                'short_node_id': self._node_id[:12] if self._node_id else '',
                'fingerprint': format_device_fingerprint(self._node_id) if self._node_id else '',
                'room_id': self._room_id,
                'room_version': self._room_version,
                'room_name': self._room_name,
                'current_ticket': self._current_ticket,
                'pairing_pin': pin_val,
                'pin_expires_at': pin_exp,
                'pin_used': pin_used,
                'pending_approvals': pending_list,
                'trusted_peers': trusted_list,
                'sandbox': sbx,
                'resolved_proxy_url': resolved_proxy,
                'sandbox_dir': str(ensure_sandbox_dir(self.data_dir)),
                'queue_depth': self._remote_queue.depth,
                'last_error': self._last_error,
                'config': cfg,
                'clis': clis,
                'peers': self.list_peers(),
                'available_ais': self.list_available_ais(),
                'messages': list(self._messages),
            }

    def shutdown(self) -> None:
        if self._closing:
            return
        self._closing = True
        self._remote_queue.close()
        loop = self._loop
        if loop and loop.is_running():
            async def _close_all() -> None:
                for t in list(self._reconnect_tasks.values()):
                    t.cancel()
                self._reconnect_tasks.clear()
                for pa in list(self._pending_approvals.values()):
                    if not pa.future.done():
                        pa.future.set_result(False)
                self._pending_approvals.clear()
                if self._accept_task:
                    self._accept_task.cancel()
                for p in list(self._peers.values()):
                    try:
                        p.conn.close(0, b'Shutdown')
                    except Exception:
                        pass
                self._peers.clear()
                if self._endpoint and not self._endpoint.is_closed():
                    try:
                        await self._endpoint.close()
                    except Exception:
                        pass

            try:
                asyncio.run_coroutine_threadsafe(_close_all(), loop).result(timeout=4.0)
            except Exception:
                pass
