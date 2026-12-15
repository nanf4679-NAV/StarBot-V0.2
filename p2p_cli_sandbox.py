"""StarBot P2P 双向 CLI 共享执行层与双模式安全沙箱引擎。

双模式自动切换（仅影响 origin='remote'，本机 origin='local' 保持原有完整能力不变）：
- 模式 A：Docker 完整沙箱（检测到 `docker info` 可用且沙箱镜像就绪时自动启用）
  1. 每次远端任务拉起独立容器，严格限制内存/CPU/进程数与超时，结束自动 `--rm` 销毁；
  2. 仅挂载本机单任务临时产出目录 `sandbox/jobs/<jobId>/out` -> `/workspace/out`；
  3. 自动读写挂载宿主机本机 CLI 认证配置目录（如 `~/.gemini` -> `/home/sandbox/.gemini`）避免容器内重复登录；
  4. 自动透传 `SANDBOX_PROXY_URL`（支持自动将宿主机 `127.0.0.1/localhost` 代理改写为 `host.docker.internal:<port>`）；
  5. 任务结束后自动扫描 `/workspace/out` 新增产出文件（`.pptx/.mp4/.png/.svg/.html` 等）供 P2P 分块回传。
- 模式 B：轻量只读模式（未检测到 Docker 或镜像未构建时自动降级）
  1. 锁定空目录 `<data_dir>/sandbox/` 作为子进程 `cwd`；
  2. 清空默认环境变量，不继承宿主机 `os.environ`，仅按极简白名单传入 `PATH` 与该 CLI 运行必需的极少数变量；
  3. 强制附加只读/禁用文件写入与 Shell 执行的 `remoteArgs`，且 Prompt 仅通过 `stdin` 传入。
"""

from __future__ import annotations

from dataclasses import dataclass, field
import hashlib
import json
import mimetypes
import os
from pathlib import Path
import queue
import re
import shlex
import shutil
import subprocess
import threading
import time
from typing import Any, Callable, Literal
from urllib.parse import urlsplit, urlunsplit
import uuid

from connectors import _resolve_cli_binary, _terminate_proc_tree


OriginType = Literal['local', 'remote']
SandboxModeType = Literal['docker', 'lightweight']

_CREATE_NO_WINDOW = getattr(subprocess, 'CREATE_NO_WINDOW', 0) if os.name == 'nt' else 0
_NPM_JS_RE = re.compile(r'"%dp0%\\([^"]+\.js)"', re.IGNORECASE)

DEFAULT_DOCKER_IMAGE = 'starbot-sandbox:latest'
DEFAULT_MAX_ARTIFACT_BYTES = 100 * 1024 * 1024  # 单文件回传上限 100 MiB（支持高清图片/视频/演示文稿）
DEFAULT_MAX_ARTIFACT_COUNT = 8

# 模式 B（轻量只读模式）严格极简环境白名单：清空默认环境，仅保留 PATH 及操作系统/代理/认证极少数必需键
_LIGHTWEIGHT_MIN_ENV_KEYS = frozenset({
    'PATH', 'PATHEXT', 'SYSTEMROOT', 'WINDIR', 'COMSPEC',
    'TEMP', 'TMP', 'TMPDIR',
    'HOME', 'USERPROFILE', 'HOMEDRIVE', 'HOMEPATH', 'APPDATA', 'LOCALAPPDATA', 'XDG_CONFIG_HOME',
    'LANG', 'LC_ALL',
    'HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'NO_PROXY',
    'http_proxy', 'https_proxy', 'all_proxy', 'no_proxy',
    'SSL_CERT_FILE', 'NODE_EXTRA_CA_CERTS',
})

# 各 CLI 自身认证所必需的最小前缀（严格隔离跨厂商密钥与宿主机业务密钥）
_CLI_ALLOWED_ENV_PREFIXES: dict[str, tuple[str, ...]] = {
    'gemini': ('GEMINI_', 'GOOGLE_'),
    'claude': ('ANTHROPIC_', 'CLAUDE_'),
    'codex': ('OPENAI_', 'CODEX_'),
    'dsh': ('DEEPSEEK_', 'DSH_'),
}

_SENSITIVE_ENV_PATTERNS = (
    'AWS_', 'AZURE_', 'GITHUB_', 'GH_TOKEN', 'GITLAB_', 'NPM_TOKEN', 'PYPI_',
    'SSH_', 'DOCKER_', 'KUBE', 'STRIPE_', 'SLACK_', 'DISCORD_', 'TELEGRAM_',
    'STARBOT_', 'AGY_', 'RELAY_', 'CLOUD_PC_',
)


@dataclass(frozen=True)
class CliDescriptor:
    id: str
    name: str
    env_var: str
    bin_names: tuple[str, ...]
    default_remote_args: str
    default_docker_args: str
    default_local_args: str
    output_format: str  # 'gemini-stream-json' | 'claude-stream-json' | 'text'
    sandbox_note: str
    auth_subdir: str          # 宿主机认证配置相对主目录名（如 '.gemini'）
    auth_env_override: str    # 环境变量覆盖宿主机认证目录（如 'GEMINI_AUTH_DIR'）


CLI_CATALOG: dict[str, CliDescriptor] = {
    'gemini': CliDescriptor(
        id='gemini',
        name='Gemini CLI',
        env_var='GEMINI_CLI',
        bin_names=('gemini',),
        default_remote_args='--approval-mode plan -p "" -o stream-json',
        # Docker 完整容器内允许在隔离的 /workspace/out 中生成文件（--yolo 仅在一次性隔离容器内使用）
        default_docker_args='--yolo -p "" -o stream-json',
        default_local_args='-p "" -o stream-json',
        output_format='gemini-stream-json',
        sandbox_note='轻量模式：只读规划模式；Docker 模式：容器隔离产出到 /workspace/out',
        auth_subdir='.gemini',
        auth_env_override='GEMINI_AUTH_DIR',
    ),
    'claude': CliDescriptor(
        id='claude',
        name='Claude Code CLI',
        env_var='CLAUDE_CLI',
        bin_names=('claude',),
        default_remote_args='-p --output-format stream-json --verbose --include-partial-messages --no-session-persistence --tools ""',
        default_docker_args='-p --output-format stream-json --verbose --include-partial-messages --no-session-persistence',
        default_local_args='-p --output-format stream-json --verbose --include-partial-messages --no-session-persistence',
        output_format='claude-stream-json',
        sandbox_note='轻量模式：禁用全部本地工具；Docker 模式：容器隔离运行',
        auth_subdir='.claude',
        auth_env_override='CLAUDE_AUTH_DIR',
    ),
    'codex': CliDescriptor(
        id='codex',
        name='Codex CLI',
        env_var='AGY_CODEX_CLI',
        bin_names=('codex',),
        default_remote_args='exec --sandbox read-only --skip-git-repo-check -',
        default_docker_args='exec --sandbox workspace-write --skip-git-repo-check -',
        default_local_args='exec --skip-git-repo-check -',
        output_format='text',
        sandbox_note='轻量模式：强制只读沙盒；Docker 模式：容器内仅可写 /workspace/out',
        auth_subdir='.codex',
        auth_env_override='CODEX_AUTH_DIR',
    ),
    'dsh': CliDescriptor(
        id='dsh',
        name='DeepSeek Harness CLI',
        env_var='DSH_CLI',
        bin_names=('dsh',),
        default_remote_args='--read-only',
        default_docker_args='',
        default_local_args='',
        output_format='text',
        sandbox_note='只读约束参数（可在设置中按本机 DSH 版本微调 remoteArgs）',
        auth_subdir='.dsh',
        auth_env_override='DSH_AUTH_DIR',
    ),
}


@dataclass
class GeneratedArtifact:
    path: Path
    name: str
    size_bytes: int
    mime_type: str
    sha256: str


@dataclass
class CliExecutionResult:
    text: str
    sandbox_mode: str  # 'docker' | 'lightweight' | 'local'
    job_id: str = ''
    artifacts: list[GeneratedArtifact] = field(default_factory=list)


class P2pCliError(Exception):
    def __init__(self, code: str, message: str):
        super().__init__(message)
        self.code = code
        self.message = message


def split_cli_args(raw: str) -> list[str]:
    text = (raw or '').strip()
    if not text:
        return []
    try:
        return shlex.split(text, posix=True)
    except ValueError:
        return text.split()


def _read_dotenv_file(path: Path) -> dict[str, str]:
    out: dict[str, str] = {}
    if not path.is_file():
        return out
    try:
        for line in path.read_text(encoding='utf-8', errors='ignore').splitlines():
            s = line.strip()
            if not s or s.startswith('#') or '=' not in s:
                continue
            k, v = s.split('=', 1)
            k = k.strip()
            v = v.strip().strip('"').strip("'")
            if k:
                out[k] = v
    except OSError:
        pass
    return out


def _detect_windows_system_proxy() -> str:
    """在 Windows 下自动探测系统代理设置（如 Clash/Mihomo 系统代理）。"""
    if os.name != 'nt':
        return ''
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r'Software\Microsoft\Windows\CurrentVersion\Internet Settings') as key:
            enabled, _ = winreg.QueryValueEx(key, 'ProxyEnable')
            if not enabled:
                return ''
            server, _ = winreg.QueryValueEx(key, 'ProxyServer')
            raw = str(server or '').strip()
            if not raw:
                return ''
            # 可能为 "http=127.0.0.1:7890;https=127.0.0.1:7890" 或 "127.0.0.1:7890"
            if '=' in raw:
                for part in raw.split(';'):
                    if part.lower().startswith('https=') or part.lower().startswith('http='):
                        raw = part.split('=', 1)[1].strip()
                        break
            if '://' not in raw:
                raw = 'http://' + raw
            return raw
    except Exception:
        return ''


def rewrite_proxy_for_docker(proxy_url: str) -> str:
    """将宿主机回环代理（127.0.0.1 / localhost）自动改写为 host.docker.internal 供容器内透传。"""
    raw = (proxy_url or '').strip()
    if not raw:
        return ''
    if '://' not in raw:
        raw = 'http://' + raw
    try:
        sp = urlsplit(raw)
        host = (sp.hostname or '').lower()
        if host in ('127.0.0.1', 'localhost', '::1', '0.0.0.0'):
            auth = ''
            if sp.username:
                auth = sp.username
                if sp.password:
                    auth += ':' + sp.password
                auth += '@'
            port_part = f':{sp.port}' if sp.port else ''
            netloc = f'{auth}host.docker.internal{port_part}'
            return urlunsplit((sp.scheme, netloc, sp.path, sp.query, sp.fragment))
    except Exception:
        pass
    return raw


def resolve_sandbox_proxy_url(explicit_proxy: str = '', data_dir: Path | None = None) -> str:
    """解析 Docker 容器代理：优先配置值 -> SANDBOX_PROXY_URL / .env -> 宿主机环境变量/系统代理（自动转 host.docker.internal）。"""
    if explicit_proxy and explicit_proxy.strip():
        return rewrite_proxy_for_docker(explicit_proxy)
    env_val = os.environ.get('SANDBOX_PROXY_URL', '').strip()
    if env_val:
        return rewrite_proxy_for_docker(env_val)
    for cand in filter(None, [
        (Path(data_dir) / '.env') if data_dir else None,
        Path(__file__).resolve().parent / '.env',
    ]):
        loaded = _read_dotenv_file(cand)
        if loaded.get('SANDBOX_PROXY_URL'):
            return rewrite_proxy_for_docker(loaded['SANDBOX_PROXY_URL'])
    for k in ('HTTPS_PROXY', 'https_proxy', 'HTTP_PROXY', 'http_proxy', 'ALL_PROXY', 'all_proxy'):
        v = os.environ.get(k, '').strip()
        if v:
            return rewrite_proxy_for_docker(v)
    sys_proxy = _detect_windows_system_proxy()
    return rewrite_proxy_for_docker(sys_proxy) if sys_proxy else ''


def resolve_host_auth_dir(cli_id: str, custom_auth_dirs: dict[str, str] | None = None) -> Path | None:
    """定位宿主机本机 CLI 的认证配置目录（例如 ~/.gemini），用于免重登读写挂载进容器。"""
    desc = CLI_CATALOG.get(cli_id)
    if not desc:
        return None
    override = str((custom_auth_dirs or {}).get(cli_id) or '').strip()
    if not override:
        override = os.environ.get(desc.auth_env_override, '').strip()
    if override:
        p = Path(override).expanduser().resolve()
        p.mkdir(parents=True, exist_ok=True)
        return p
    default_dir = (Path.home() / desc.auth_subdir).resolve()
    if default_dir.is_dir():
        return default_dir
    if cli_id == 'gemini':
        # 即使首次尚未登录也预创建目录，确保容器内如产生配置可持久化
        default_dir.mkdir(parents=True, exist_ok=True)
        return default_dir
    return None


# Docker 检测缓存（避免每次状态轮询反复启动子进程）
_DOCKER_CACHE_LOCK = threading.Lock()
_DOCKER_CACHE: dict[str, tuple[float, dict[str, Any]]] = {}


def detect_docker_sandbox(
    image: str = DEFAULT_DOCKER_IMAGE,
    *,
    docker_bin: str = '',
    force_refresh: bool = False,
    preferred_mode: str = 'auto',
) -> dict[str, Any]:
    """检测宿主机是否具备可用 Docker 守护进程及目标沙箱镜像，决定当前远端沙箱模式。"""
    img = (image or DEFAULT_DOCKER_IMAGE).strip()
    dbin = (docker_bin or os.environ.get('SANDBOX_DOCKER_BIN') or '').strip()
    cache_key = f'{dbin}|{img}|{preferred_mode}'
    now = time.monotonic()

    if not force_refresh:
        with _DOCKER_CACHE_LOCK:
            hit = _DOCKER_CACHE.get(cache_key)
            if hit and (now - hit[0]) < 15.0:
                return dict(hit[1])

    resolved_docker = ''
    if dbin:
        p = Path(dbin)
        resolved_docker = str(p) if p.is_file() else (shutil.which(dbin) or '')
    else:
        resolved_docker = shutil.which('docker') or ''
        if not resolved_docker and os.name == 'nt':
            # Windows 新装 Docker Desktop 后当前进程 PATH 可能尚未刷新，主动探测常见安装目录
            candidates = [
                Path(os.environ.get('LOCALAPPDATA', '')) / 'Programs' / 'DockerDesktop' / 'resources' / 'bin' / 'docker.exe',
                Path(os.environ.get('ProgramW6432', r'C:\Program Files')) / 'Docker' / 'Docker' / 'resources' / 'bin' / 'docker.exe',
                Path(r'C:\Program Files\Docker\Docker\resources\bin\docker.exe'),
            ]
            for cand in candidates:
                if cand.is_file():
                    resolved_docker = str(cand)
                    break

    docker_ok = False
    docker_version = ''
    image_ready = False
    reason = ''

    if not resolved_docker:
        reason = '未检测到 Docker，已自动降级为模式 B（轻量只读沙箱）。'
    else:
        try:
            argv_info = resolve_spawn_argv(resolved_docker, ['info', '--format', '{{.ServerVersion}}'])
            res = subprocess.run(
                argv_info,
                capture_output=True,
                text=True,
                encoding='utf-8',
                errors='replace',
                timeout=3.5,
                creationflags=_CREATE_NO_WINDOW,
            )
            if res.returncode == 0:
                docker_ok = True
                docker_version = (res.stdout or '').strip().splitlines()[0] if (res.stdout or '').strip() else 'ready'
            else:
                err_tail = (res.stderr or res.stdout or '').strip().splitlines()[-1:]
                reason = f'Docker 服务未启动（{err_tail[0] if err_tail else "docker info 失败"}），已自动降级为轻量只读模式。'
        except Exception as exc:
            reason = f'Docker 检测超时或失败（{exc}），已自动降级为轻量只读模式。'

    if docker_ok:
        try:
            argv_img = resolve_spawn_argv(resolved_docker, ['image', 'inspect', img])
            res_img = subprocess.run(
                argv_img,
                capture_output=True,
                text=True,
                encoding='utf-8',
                errors='replace',
                timeout=3.5,
                creationflags=_CREATE_NO_WINDOW,
            )
            image_ready = res_img.returncode == 0
            if not image_ready:
                reason = f'检测到 Docker ({docker_version})，但尚未构建镜像 {img}，当前自动降级为轻量只读模式。'
        except Exception:
            image_ready = False

    if preferred_mode == 'lightweight':
        active_mode: SandboxModeType = 'lightweight'
        reason = '已手动锁定模式 B（轻量只读沙箱）。'
    elif docker_ok and image_ready:
        active_mode = 'docker'
        reason = f'Docker {docker_version} 与镜像 {img} 已就绪，远端任务将在独立一次性容器中运行并自动回传产出文件。'
    else:
        active_mode = 'lightweight'

    result = {
        'docker_bin': resolved_docker,
        'docker_available': docker_ok,
        'docker_version': docker_version,
        'image': img,
        'image_ready': image_ready,
        'preferred_mode': preferred_mode,
        'active_mode': active_mode,
        'mode_label': '模式 A · Docker 完整沙箱' if active_mode == 'docker' else '模式 B · 轻量只读模式',
        'reason': reason,
        'build_cmd': f'docker build -f Dockerfile.sandbox -t {img} .',
    }
    with _DOCKER_CACHE_LOCK:
        _DOCKER_CACHE[cache_key] = (now, dict(result))
    return result


def detect_available_clis(
    custom_bins: dict[str, str] | None = None,
    custom_remote_args: dict[str, str] | None = None,
) -> list[dict]:
    bins = custom_bins or {}
    rargs = custom_remote_args or {}
    result: list[dict] = []
    for cid, desc in CLI_CATALOG.items():
        override = str(bins.get(cid) or '').strip()
        resolved = ''
        if override:
            p = Path(override)
            resolved = str(p) if p.is_file() else (shutil.which(override) or '')
        if not resolved:
            resolved = _resolve_cli_binary(desc.env_var, *desc.bin_names)
        result.append({
            'id': cid,
            'name': desc.name,
            'installed': bool(resolved),
            'binary': resolved,
            'remote_args': str(rargs.get(cid) if cid in rargs else desc.default_remote_args),
            'default_remote_args': desc.default_remote_args,
            'sandbox_note': desc.sandbox_note,
        })
    return result


def resolve_spawn_argv(executable: str, cli_args: list[str]) -> list[str]:
    exe_path = Path(executable)
    ext = exe_path.suffix.lower()

    if ext in ('.js', '.mjs', '.cjs'):
        node_bin = shutil.which('node') or 'node'
        return [node_bin, str(exe_path), *cli_args]

    if ext == '.py':
        py_bin = shutil.which('python') or 'python'
        return [py_bin, '-B', str(exe_path), *cli_args]

    if os.name == 'nt' and ext in ('.cmd', '.bat') and exe_path.is_file():
        try:
            body = exe_path.read_text(encoding='utf-8', errors='ignore')
            m = _NPM_JS_RE.search(body)
            if m:
                entry_js = exe_path.parent / m.group(1)
                if entry_js.is_file():
                    node_bin = shutil.which('node') or 'node'
                    return [node_bin, str(entry_js), *cli_args]
        except OSError:
            pass
        comspec = os.environ.get('ComSpec') or 'cmd.exe'
        return [comspec, '/d', '/s', '/c', str(exe_path), *cli_args]

    return [executable, *cli_args]


def ensure_sandbox_dir(data_dir: Path) -> Path:
    base = Path(data_dir).resolve()
    sandbox = (base / 'sandbox').resolve()
    if sandbox.parent != base:
        raise P2pCliError('SANDBOX_VIOLATION', '沙盒目录路径异常，已拒绝执行。')
    sandbox.mkdir(parents=True, exist_ok=True)
    return sandbox


def create_job_output_dir(data_dir: Path, job_id: str) -> Path:
    """为单次 Docker 沙箱任务创建独立隔离产出目录 sandbox/jobs/<jobId>/out。"""
    sandbox = ensure_sandbox_dir(data_dir)
    safe_id = re.sub(r'[^A-Za-z0-9_-]', '', job_id)[:32] or uuid.uuid4().hex[:12]
    out_dir = (sandbox / 'jobs' / safe_id / 'out').resolve()
    if sandbox not in out_dir.parents:
        raise P2pCliError('SANDBOX_VIOLATION', '任务输出目录越界，已拒绝执行。')
    out_dir.mkdir(parents=True, exist_ok=True)
    return out_dir


def scan_job_artifacts(
    out_dir: Path,
    *,
    max_file_bytes: int = DEFAULT_MAX_ARTIFACT_BYTES,
    max_files: int = DEFAULT_MAX_ARTIFACT_COUNT,
) -> list[GeneratedArtifact]:
    """扫描 Docker 任务产出目录 /workspace/out 下的新建文件并计算 SHA-256。"""
    if not out_dir.is_dir():
        return []
    artifacts: list[GeneratedArtifact] = []
    base = out_dir.resolve()
    for p in sorted(base.rglob('*')):
        if len(artifacts) >= max_files:
            break
        if p.is_symlink() or not p.is_file():
            continue
        if p.name.startswith('.') or p.name.endswith('.tmp'):
            continue
        try:
            resolved = p.resolve()
            if base not in resolved.parents:
                continue
            size = resolved.stat().st_size
            if size <= 0 or size > max_file_bytes:
                continue
            h = hashlib.sha256()
            with resolved.open('rb') as f:
                while True:
                    blk = f.read(65536)
                    if not blk:
                        break
                    h.update(blk)
            mime, _ = mimetypes.guess_type(resolved.name)
            artifacts.append(GeneratedArtifact(
                path=resolved,
                name=resolved.name,
                size_bytes=size,
                mime_type=mime or 'application/octet-stream',
                sha256=h.hexdigest(),
            ))
        except OSError:
            continue
    return artifacts


def build_sandbox_env(cli_id: str, origin: OriginType) -> dict[str, str]:
    """构建子进程环境：remote 模式彻底清空默认环境，仅按白名单透传 PATH 及该 CLI 极少数必需变量。"""
    if origin == 'local':
        env = dict(os.environ)
        env.setdefault('PYTHONUTF8', '1')
        env.setdefault('NO_COLOR', '1')
        env.setdefault('FORCE_COLOR', '0')
        return env

    allowed_prefixes = _CLI_ALLOWED_ENV_PREFIXES.get(cli_id, ())
    # 显式从空字典起步，绝不继承宿主机完整 os.environ
    clean: dict[str, str] = {}
    for k, v in os.environ.items():
        ku = k.upper()
        if any(ku.startswith(pat) for pat in _SENSITIVE_ENV_PATTERNS):
            continue
        if ku in _LIGHTWEIGHT_MIN_ENV_KEYS or any(ku.startswith(pref) for pref in allowed_prefixes):
            clean[k] = v

    clean['PYTHONUTF8'] = '1'
    clean['NO_COLOR'] = '1'
    clean['FORCE_COLOR'] = '0'
    if cli_id == 'gemini':
        clean['GEMINI_CLI_TRUST_WORKSPACE'] = 'true'
    return clean


def _parse_stream_line(output_format: str, line: str) -> tuple[str, str]:
    trimmed = line.strip()
    if not trimmed or not trimmed.startswith('{'):
        return '', ''
    try:
        obj = json.loads(trimmed)
    except ValueError:
        return '', ''
    if not isinstance(obj, dict):
        return '', ''

    ev_type = str(obj.get('type') or '').lower()
    if output_format == 'gemini-stream-json':
        if ev_type == 'message' and obj.get('role') == 'assistant' and isinstance(obj.get('content'), str):
            return obj['content'], ''
        if ev_type == 'content' and isinstance(obj.get('text'), str):
            return obj['text'], ''
        if ev_type == 'error':
            return '', str(obj.get('message') or obj.get('error') or 'Gemini CLI 返回错误')
        return '', ''

    if output_format == 'claude-stream-json':
        if ev_type == 'stream_event':
            ev = obj.get('event') if isinstance(obj.get('event'), dict) else {}
            if str(ev.get('type') or '').lower() == 'content_block_delta':
                delta = ev.get('delta') if isinstance(ev.get('delta'), dict) else {}
                if str(delta.get('type') or '').lower() == 'text_delta' and isinstance(delta.get('text'), str):
                    return delta['text'], ''
        elif ev_type == 'result' and obj.get('is_error'):
            return '', str(obj.get('result') or obj.get('error') or 'Claude Code 返回执行错误')
        return '', ''

    return '', ''


def _stream_subprocess(
    argv: list[str],
    *,
    cwd: Path,
    env: dict[str, str],
    prompt: str,
    out_fmt: str,
    desc: CliDescriptor,
    timeout_seconds: float,
    on_chunk: Callable[[str], None] | None,
    cancel_event: threading.Event | None,
    on_abort: Callable[[], None] | None = None,
) -> str:
    try:
        proc = subprocess.Popen(
            argv,
            cwd=str(cwd),
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding='utf-8',
            errors='replace',
            env=env,
            shell=False,
            creationflags=_CREATE_NO_WINDOW,
        )
    except OSError as exc:
        raise P2pCliError('SPAWN_FAILED', f'无法启动 {desc.name}：{exc}') from exc

    # Prompt 一律经由 stdin 管道传入，绝不拼入命令行参数
    try:
        if proc.stdin is not None:
            proc.stdin.write(prompt)
            proc.stdin.close()
    except OSError:
        pass

    lines_q: queue.Queue[str | None] = queue.Queue()
    stderr_chunks: list[str] = []

    def _pump_stdout() -> None:
        try:
            assert proc.stdout is not None
            if out_fmt == 'text':
                while True:
                    chunk = proc.stdout.read(256)
                    if not chunk:
                        break
                    lines_q.put(chunk)
            else:
                for raw_line in proc.stdout:
                    lines_q.put(raw_line)
        except Exception:
            pass
        finally:
            lines_q.put(None)

    def _pump_stderr() -> None:
        try:
            assert proc.stderr is not None
            for raw_err in proc.stderr:
                if len(stderr_chunks) < 80:
                    stderr_chunks.append(raw_err)
        except Exception:
            pass

    t_out = threading.Thread(target=_pump_stdout, daemon=True)
    t_err = threading.Thread(target=_pump_stderr, daemon=True)
    t_out.start()
    t_err.start()

    emitted: list[str] = []
    parsed_errors: list[str] = []
    deadline = time.monotonic() + max(5.0, float(timeout_seconds))

    try:
        while True:
            if cancel_event and cancel_event.is_set():
                _terminate_proc_tree(proc)
                if on_abort:
                    on_abort()
                raise P2pCliError('CANCELLED', '任务已取消。')
            if time.monotonic() > deadline:
                _terminate_proc_tree(proc)
                if on_abort:
                    on_abort()
                raise P2pCliError('TIMEOUT', f'{desc.name} 执行超过 {int(timeout_seconds)} 秒，已自动熔断终止。')
            try:
                item = lines_q.get(timeout=0.12)
            except queue.Empty:
                if proc.poll() is not None and not t_out.is_alive():
                    break
                continue
            if item is None:
                break

            if out_fmt == 'text':
                if item:
                    emitted.append(item)
                    if on_chunk:
                        on_chunk(item)
            else:
                delta, err = _parse_stream_line(out_fmt, item)
                if delta:
                    emitted.append(delta)
                    if on_chunk:
                        on_chunk(delta)
                if err:
                    parsed_errors.append(err)

        try:
            proc.wait(timeout=5.0)
        except subprocess.TimeoutExpired:
            _terminate_proc_tree(proc)
            if on_abort:
                on_abort()
    finally:
        _terminate_proc_tree(proc)
        t_out.join(timeout=1.5)
        t_err.join(timeout=1.5)
        for pipe in (proc.stdout, proc.stderr, proc.stdin):
            try:
                if pipe:
                    pipe.close()
            except Exception:
                pass

    full_reply = ''.join(emitted).strip()
    stderr_text = ''.join(stderr_chunks).strip()

    if parsed_errors and not full_reply:
        raise P2pCliError('CLI_ERROR', parsed_errors[-1][:320])

    if proc.returncode != 0 and not full_reply:
        if 'Error authenticating' in stderr_text or 'Opening authentication page' in stderr_text:
            raise P2pCliError(
                'CLI_AUTH_REQUIRED',
                f'目标节点的 {desc.name} 尚未完成首次登录认证，请节点主人在本机终端运行一次 `{desc.bin_names[0]}` 完成登录。',
            )
        tail = ' | '.join(
            s.strip() for s in stderr_text.splitlines()
            if s.strip() and not s.strip().startswith('Loaded cached credentials')
        )[-320:]
        raise P2pCliError('CLI_EXIT_ERROR', tail or f'{desc.name} 异常退出（退出码 {proc.returncode}）')

    if not full_reply:
        raise P2pCliError('EMPTY_REPLY', f'{desc.name} 未输出有效回复内容。')

    return full_reply


def build_docker_run_args(
    *,
    cli_id: str,
    image: str,
    container_name: str,
    job_out_dir: Path,
    host_auth_dir: Path | None,
    proxy_url: str,
    cli_args: list[str],
    memory_limit: str = '1g',
    cpu_limit: str = '1.5',
) -> list[str]:
    """构造严格隔离的 `docker run` 参数列表（独立函数便于单测与审计）。"""
    desc = CLI_CATALOG[cli_id]
    args = [
        'run',
        '--rm',
        '--init',
        '-i',
        '--name', container_name,
        '--memory', memory_limit,
        '--memory-swap', memory_limit,
        '--cpus', cpu_limit,
        '--pids-limit', '256',
        '--cap-drop=ALL',
        '--security-opt=no-new-privileges:true',
        '--add-host=host.docker.internal:host-gateway',
        '-w', '/workspace/out',
        '-v', f'{job_out_dir}:/workspace/out:rw',
    ]

    # 免重登：仅读写挂载宿主机对应 CLI 的登录认证配置目录（绝不挂载其他业务或系统目录）
    if host_auth_dir is not None:
        args.extend(['-v', f'{host_auth_dir}:/home/sandbox/{desc.auth_subdir}:rw'])

    # 代理透传（确保容器内可正常访问外部大模型 API）
    if proxy_url:
        for k in ('HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'http_proxy', 'https_proxy', 'all_proxy'):
            args.extend(['-e', f'{k}={proxy_url}'])
        args.extend(['-e', 'NO_PROXY=localhost,127.0.0.1,host.docker.internal'])

    args.extend(['-e', 'NO_COLOR=1', '-e', 'FORCE_COLOR=0', '-e', 'PYTHONUTF8=1'])
    if cli_id == 'gemini':
        args.extend(['-e', 'GEMINI_CLI_TRUST_WORKSPACE=true'])
        if os.environ.get('GEMINI_API_KEY'):
            args.extend(['-e', f"GEMINI_API_KEY={os.environ['GEMINI_API_KEY']}"])

    args.append(image)
    args.append(desc.bin_names[0])
    args.extend(cli_args)
    return args


def execute_cli_sandboxed(
    cli_id: str,
    prompt: str,
    *,
    origin: OriginType,
    data_dir: Path,
    allowed_remote_clis: set[str] | None = None,
    remote_args_map: dict[str, str] | None = None,
    custom_bins: dict[str, str] | None = None,
    local_workspace: Path | None = None,
    timeout_seconds: float = 120.0,
    on_chunk: Callable[[str], None] | None = None,
    cancel_event: threading.Event | None = None,
    sandbox_mode_pref: str = 'auto',
    docker_image: str = DEFAULT_DOCKER_IMAGE,
    docker_bin: str = '',
    sandbox_proxy_url: str = '',
    custom_auth_dirs: dict[str, str] | None = None,
    max_artifact_bytes: int = DEFAULT_MAX_ARTIFACT_BYTES,
) -> CliExecutionResult:
    """统一 CLI 执行入口：origin='remote' 自动在模式 A（Docker 完整沙箱）与模式 B（轻量只读）间切换。"""
    cid = (cli_id or '').strip().lower()
    if cid not in CLI_CATALOG:
        raise P2pCliError('CLI_NOT_SUPPORTED', f'不支持的 CLI 标识：{cli_id}')

    if origin == 'remote':
        allowed = allowed_remote_clis or set()
        if cid not in allowed:
            raise P2pCliError(
                'PERMISSION_DENIED',
                f'远端节点未开放「{CLI_CATALOG[cid].name}」共享权限（未在白名单中）。',
            )

    desc = CLI_CATALOG[cid]

    # ---------- 模式 A：Docker 完整沙箱（仅 remote 且检测到 Docker + 镜像就绪） ----------
    if origin == 'remote':
        docker_state = detect_docker_sandbox(
            docker_image,
            docker_bin=docker_bin,
            preferred_mode=sandbox_mode_pref,
        )
        if docker_state['active_mode'] == 'docker':
            job_id = uuid.uuid4().hex[:12]
            container_name = f'starbot-sbx-{job_id}'
            job_out = create_job_output_dir(data_dir, job_id)
            host_auth = resolve_host_auth_dir(cid, custom_auth_dirs)
            proxy_url = resolve_sandbox_proxy_url(sandbox_proxy_url, data_dir=data_dir)

            docker_cli_args = split_cli_args(desc.default_docker_args)
            docker_run_args = build_docker_run_args(
                cli_id=cid,
                image=docker_state['image'],
                container_name=container_name,
                job_out_dir=job_out,
                host_auth_dir=host_auth,
                proxy_url=proxy_url,
                cli_args=docker_cli_args,
                memory_limit=os.environ.get('SANDBOX_DOCKER_MEMORY', '1g'),
                cpu_limit=os.environ.get('SANDBOX_DOCKER_CPUS', '1.5'),
            )
            argv = resolve_spawn_argv(docker_state['docker_bin'], docker_run_args)
            out_fmt = desc.output_format
            if out_fmt.endswith('stream-json') and not any('stream-json' in a for a in docker_cli_args):
                out_fmt = 'text'

            # 告知模型产出文件应保存至 /workspace/out 以便群聊自动回传
            docker_prompt = (
                prompt
                + '\n\n[沙箱产出约定] 若本次任务需要生成文件（如 .pptx / .png / .mp4 / .pdf / .svg / .html 等），'
                + '请直接保存到当前工作目录 `/workspace/out`，任务完成后系统会自动回传到群聊。'
            )

            def _cleanup_container() -> None:
                try:
                    rm_argv = resolve_spawn_argv(docker_state['docker_bin'], ['rm', '-f', container_name])
                    subprocess.run(rm_argv, capture_output=True, timeout=5, creationflags=_CREATE_NO_WINDOW)
                except Exception:
                    pass

            text = _stream_subprocess(
                argv,
                cwd=job_out,
                env=build_sandbox_env(cid, 'remote'),
                prompt=docker_prompt,
                out_fmt=out_fmt,
                desc=desc,
                timeout_seconds=timeout_seconds,
                on_chunk=on_chunk,
                cancel_event=cancel_event,
                on_abort=_cleanup_container,
            )
            artifacts = scan_job_artifacts(job_out, max_file_bytes=max_artifact_bytes)
            return CliExecutionResult(text=text, sandbox_mode='docker', job_id=job_id, artifacts=artifacts)

    # ---------- 模式 B（轻量只读模式）或本机 local 模式 ----------
    override_bin = str((custom_bins or {}).get(cid) or '').strip()
    executable = ''
    if override_bin:
        p = Path(override_bin)
        executable = str(p) if p.is_file() else (shutil.which(override_bin) or '')
    if not executable:
        executable = _resolve_cli_binary(desc.env_var, *desc.bin_names)
    if not executable:
        raise P2pCliError('CLI_NOT_INSTALLED', f'节点未安装本机 {desc.name}（{desc.bin_names[0]}）。')

    if origin == 'remote':
        cwd = ensure_sandbox_dir(data_dir)
        raw_args = (remote_args_map or {}).get(cid)
        args_str = desc.default_remote_args if raw_args is None else str(raw_args)
    else:
        cwd = Path(local_workspace).resolve() if local_workspace and Path(local_workspace).is_dir() else ensure_sandbox_dir(data_dir)
        args_str = desc.default_local_args

    cli_args = split_cli_args(args_str)
    argv = resolve_spawn_argv(executable, cli_args)
    env = build_sandbox_env(cid, origin)

    out_fmt = desc.output_format
    if out_fmt.endswith('stream-json') and not any('stream-json' in a for a in cli_args):
        out_fmt = 'text'

    text = _stream_subprocess(
        argv,
        cwd=cwd,
        env=env,
        prompt=prompt,
        out_fmt=out_fmt,
        desc=desc,
        timeout_seconds=timeout_seconds,
        on_chunk=on_chunk,
        cancel_event=cancel_event,
    )
    return CliExecutionResult(text=text, sandbox_mode='lightweight' if origin == 'remote' else 'local')


@dataclass
class _QueuedTask:
    fn: Callable[[], None]
    enqueued_at: float = field(default_factory=time.monotonic)


class RemoteCliSerialQueue:
    """严格 FIFO 串行执行队列（并发数固定为 1），供远端 AI_INVOKE 请求使用。"""

    def __init__(self, on_depth_change: Callable[[int], None] | None = None):
        self._q: queue.Queue[_QueuedTask | None] = queue.Queue()
        self._lock = threading.Lock()
        self._pending = 0
        self._on_depth_change = on_depth_change
        self._closed = False
        self._worker = threading.Thread(target=self._run_loop, name='starbot-p2p-cli-fifo', daemon=True)
        self._worker.start()

    @property
    def depth(self) -> int:
        with self._lock:
            return self._pending

    def enqueue(self, fn: Callable[[], None]) -> int:
        with self._lock:
            if self._closed:
                return 0
            self._pending += 1
            cur = self._pending
        if self._on_depth_change:
            self._on_depth_change(cur)
        self._q.put(_QueuedTask(fn=fn))
        return cur

    def _run_loop(self) -> None:
        while True:
            item = self._q.get()
            if item is None:
                break
            try:
                item.fn()
            except Exception:
                pass
            finally:
                with self._lock:
                    self._pending = max(0, self._pending - 1)
                    cur = self._pending
                if self._on_depth_change:
                    self._on_depth_change(cur)

    def close(self) -> None:
        with self._lock:
            if self._closed:
                return
            self._closed = True
        self._q.put(None)
