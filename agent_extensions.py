"""外部 MCP Server 管理与客户端、Skills SOP 技能系统、本地 SQLite FTS5 知识库（RAG）。"""

import atexit
from contextlib import contextmanager
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import queue
import re
import shlex
import shutil
import sqlite3
import subprocess
import threading
import time
import urllib.error
import urllib.request
from uuid import uuid4

from attachments import AttachmentError, extract_document_text
from machine import atomic_write


_ENV_TOKEN_RE = re.compile(r'\$\{([A-Za-z_][A-Za-z0-9_]*)\}|%([A-Za-z_][A-Za-z0-9_]*)%')


def _expand_placeholders(value: str, workspace_root: str = '') -> str:
    s = str(value or '')
    if workspace_root:
        s = s.replace('${workspaceFolder}', workspace_root).replace('${WORKSPACE}', workspace_root)
    if s.startswith('~/') or s.startswith('~\\'):
        s = str(Path.home() / s[2:])
    def _rep(m):
        k = m.group(1) or m.group(2)
        return os.environ.get(k, m.group(0))
    return _ENV_TOKEN_RE.sub(_rep, s)


def parse_frontmatter_markdown(raw_text: str) -> tuple[dict, str]:
    """解析标准 Agent Skills / Cursor .mdc / Claude Code 的 YAML Frontmatter 与正文。"""
    text = str(raw_text or '').replace('\r\n', '\n').lstrip('\ufeff')
    if not text.startswith('---\n'):
        return {}, text.strip()
    end_idx = text.find('\n---', 4)
    if end_idx < 0:
        return {}, text.strip()
    fm_raw = text[4:end_idx]
    body = text[end_idx + 4:].lstrip('\n').strip()
    meta = {}
    last_key = ''
    for line in fm_raw.splitlines():
        if not line.strip() or line.lstrip().startswith('#'):
            continue
        if line.startswith((' ', '\t')) and last_key:
            val_part = line.strip()
            if val_part.startswith('- '):
                prev = meta.get(last_key)
                if not isinstance(prev, list):
                    prev = [prev] if prev else []
                prev.append(val_part[2:].strip().strip('"\''))
                meta[last_key] = prev
            elif isinstance(meta.get(last_key), str):
                meta[last_key] = (meta[last_key] + ' ' + val_part).strip()
            continue
        if ':' in line:
            k, v = line.split(':', 1)
            key = k.strip().lower()
            val = v.strip()
            if val in ('>', '>-', '>+', '|', '|-', '|+'):
                val = ''
            elif (val.startswith('"') and val.endswith('"')) or (val.startswith("'") and val.endswith("'")):
                val = val[1:-1]
            elif val.lower() in ('true', 'false'):
                val = val.lower() == 'true'
            elif val.startswith('[') and val.endswith(']'):
                val = [x.strip().strip('"\'') for x in val[1:-1].split(',') if x.strip()]
            meta[key] = val
            last_key = key
    return meta, body


def _parse_http_mcp_body(raw_bytes: bytes, content_type: str) -> dict:
    text = raw_bytes.decode('utf-8', errors='replace').strip()
    if not text:
        return {}
    if 'text/event-stream' in (content_type or '').lower() or text.startswith('event:') or text.startswith('data:'):
        last_obj = {}
        for line in text.splitlines():
            line = line.strip()
            if line.startswith('data:'):
                payload = line[5:].strip()
                if not payload or payload == '[DONE]':
                    continue
                try:
                    obj = json.loads(payload)
                    if isinstance(obj, dict):
                        last_obj = obj
                except ValueError:
                    continue
        return last_obj
    try:
        obj = json.loads(text)
        return obj if isinstance(obj, dict) else {}
    except ValueError as exc:
        raise ValueError(f'远程 MCP 返回非 JSON 内容：{text[:200]}') from exc


def _http_mcp_rpc(url: str, headers: dict, method: str, params: dict | None = None, timeout: int = 22) -> dict:
    """支持 Streamable HTTP 与 SSE 响应的远程 MCP JSON-RPC 2.0 客户端。"""
    clean_url = str(url or '').strip()
    if not clean_url.startswith(('https://', 'http://127.0.0.1', 'http://localhost')):
        raise ValueError('远程 MCP 地址必须以 https:// 或本机地址开头。')
    base_headers = {
        'Content-Type': 'application/json',
        'Accept': 'application/json, text/event-stream',
        'User-Agent': 'StarBot-MCP/2.0',
    }
    for k, v in (headers or {}).items():
        ks = str(k).strip()
        if ks and v is not None:
            base_headers[ks] = _expand_placeholders(str(v))

    def _post(body_obj: dict, extra_headers: dict | None = None) -> tuple[dict, str]:
        hdrs = dict(base_headers)
        if extra_headers:
            hdrs.update(extra_headers)
        req = urllib.request.Request(
            clean_url,
            data=json.dumps(body_obj).encode('utf-8'),
            headers=hdrs,
            method='POST',
        )
        try:
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                ct = resp.headers.get('Content-Type', '')
                sid = resp.headers.get('Mcp-Session-Id') or resp.headers.get('mcp-session-id') or ''
                return _parse_http_mcp_body(resp.read(4_000_000), ct), sid
        except urllib.error.HTTPError as exc:
            err_txt = exc.read(800).decode('utf-8', errors='replace')
            raise ValueError(f'远程 MCP HTTP {exc.code}：{err_txt[:240]}') from exc
        except OSError as exc:
            raise ValueError(f'无法连接远程 MCP 服务器：{exc}') from exc

    init_body = {
        'jsonrpc': '2.0',
        'id': 1,
        'method': 'initialize',
        'params': {
            'protocolVersion': '2025-03-26',
            'capabilities': {},
            'clientInfo': {'name': 'starbot-workbench', 'version': '2.0'},
        },
    }
    session_hdr = {}
    try:
        _, sess_id = _post(init_body)
        if sess_id:
            session_hdr['Mcp-Session-Id'] = sess_id
    except ValueError:
        # 部分无状态 HTTP MCP 允许跳过 initialize 直接调用
        pass

    pkt, _ = _post({'jsonrpc': '2.0', 'id': 2, 'method': method, 'params': params or {}}, session_hdr)
    return pkt


def _now_iso():
    return datetime.now(timezone.utc).astimezone().isoformat(timespec='seconds')


# ============================================================================
# 1. 外部 MCP Server 注册表与真实 Stdio JSON-RPC 2.0 客户端
# ============================================================================

MCP_TEMPLATES = (
    {
        'id': 'tpl_filesystem',
        'name': 'Filesystem（文件系统 MCP）',
        'description': '官方 Node.js 文件系统 MCP，开放指定目录的高级文件操作。',
        'command': 'npx',
        'args': ['-y', '@modelcontextprotocol/server-filesystem', '.'],
        'env': {},
    },
    {
        'id': 'tpl_github',
        'name': 'GitHub（仓库与 Issue / PR）',
        'description': '读取仓库代码、检索 Issue、查看与评论 Pull Request（需配置 GITHUB_PERSONAL_ACCESS_TOKEN）。',
        'command': 'npx',
        'args': ['-y', '@modelcontextprotocol/server-github'],
        'env': {'GITHUB_PERSONAL_ACCESS_TOKEN': ''},
    },
    {
        'id': 'tpl_sqlite',
        'name': 'SQLite（本地数据库查询）',
        'description': '安全查询本地 SQLite 数据库表结构与 SQL 报表分析。',
        'command': 'uvx',
        'args': ['mcp-server-sqlite', '--db-path', 'data.db'],
        'env': {},
    },
    {
        'id': 'tpl_fetch',
        'name': 'Fetch（网页抓取与转 Markdown）',
        'description': '将网页内容干净抽取为 Markdown 供 Agent 深度阅读。',
        'command': 'uvx',
        'args': ['mcp-server-fetch'],
        'env': {},
    },
)

MCP_ID_RE = re.compile(r'[^a-zA-Z0-9_-]+')
SKILL_ID_RE = re.compile(r'[^\w\u4e00-\u9fff-]+')


def _safe_mcp_id(raw_name):
    cleaned = MCP_ID_RE.sub('_', (raw_name or '').strip().lower()).strip('_')
    return (cleaned or f'mcp_{uuid4().hex[:6]}')[:32]


def _safe_skill_id(raw_name):
    cleaned = SKILL_ID_RE.sub('-', (raw_name or '').strip().lower()).strip('-_')
    return (cleaned or f'skill-{uuid4().hex[:6]}')[:32]


def _parse_cli_args(raw_args):
    """兼容 Windows 带空格引号路径（如 "C:\\Program Files\\tool.py"）的命令行参数解析。"""
    if isinstance(raw_args, list):
        return [str(x)[:300] for x in raw_args if str(x).strip()]
    if not isinstance(raw_args, str) or not raw_args.strip():
        return []
    try:
        tokens = shlex.split(raw_args, posix=False)
    except ValueError:
        tokens = raw_args.split()
    out = []
    for tok in tokens:
        if len(tok) >= 2 and ((tok[0] == '"' and tok[-1] == '"') or (tok[0] == "'" and tok[-1] == "'")):
            tok = tok[1:-1]
        if tok:
            out.append(tok[:300])
    return out


def _resolve_mcp_command(command, args):
    """在 Windows 下自动解析 PATH 中的 .cmd/.bat/.exe（解决 npx 报 WinError 2 的问题）。"""
    cmd_str = str(command or '').strip()
    resolved = shutil.which(cmd_str) if not Path(cmd_str).is_file() else cmd_str
    actual = resolved or cmd_str
    clean_args = [str(a) for a in (args or ()) if str(a) != '']
    if os.name == 'nt' and actual.lower().endswith(('.cmd', '.bat')):
        for a in clean_args:
            if any(ch in a for ch in ('\r', '\n', '&', '|', '>', '<')):
                raise ValueError('安全拦截：批处理 MCP 参数包含非法控制字符。')
        return ['cmd.exe', '/d', '/c', actual, *clean_args]
    return [actual, *clean_args]


def _stdio_rpc_exchange(command, args, env_map, requests_list, timeout=18):
    """启动一次 stdio MCP 子进程并完成 JSON-RPC 2.0 对话（带严格非阻塞超时与资源清理）。"""
    if not command or not isinstance(command, str):
        raise ValueError('MCP 启动命令不能为空。')
    cmd_list = _resolve_mcp_command(command, args)
    proc_env = dict(os.environ)
    for k, v in (env_map or {}).items():
        if isinstance(k, str) and k.strip() and v is not None:
            proc_env[k.strip()] = str(v)
    flags = subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0
    try:
        proc = subprocess.Popen(
            cmd_list,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            env=proc_env,
            creationflags=flags,
        )
    except OSError as exc:
        raise ValueError(f'无法启动 MCP 命令「{command}」：{exc.strerror or exc}') from exc

    responses = {}
    err_lines = []
    out_q: queue.Queue = queue.Queue()

    def _drain_stdout():
        try:
            for raw in proc.stdout:
                out_q.put(raw)
        except (OSError, ValueError):
            pass
        finally:
            out_q.put(None)

    def _drain_stderr():
        try:
            for raw in proc.stderr:
                if len(err_lines) < 30:
                    err_lines.append(raw.decode('utf-8', errors='replace').rstrip())
        except (OSError, ValueError):
            pass

    t_out = threading.Thread(target=_drain_stdout, daemon=True)
    t_err = threading.Thread(target=_drain_stderr, daemon=True)
    t_out.start()
    t_err.start()

    try:
        def _send(obj):
            line = (json.dumps(obj, ensure_ascii=True) + '\n').encode('utf-8')
            proc.stdin.write(line)
            proc.stdin.flush()

        def _read_until_id(target_id, deadline):
            while True:
                rem = deadline - time.monotonic()
                if rem <= 0:
                    raise TimeoutError(f'等待 MCP 响应超时（超过 {timeout}s）。')
                try:
                    raw = out_q.get(timeout=min(0.5, rem))
                except queue.Empty:
                    if proc.poll() is not None and out_q.empty():
                        raise ValueError('MCP 进程已提前退出，未返回 JSON-RPC 响应。')
                    continue
                if raw is None:
                    raise ValueError('MCP 标准输出流已关闭，未收到目标响应。')
                text = raw.decode('utf-8', errors='replace').strip()
                if not text or not text.startswith('{'):
                    continue
                try:
                    pkt = json.loads(text)
                except ValueError:
                    continue
                if isinstance(pkt, dict) and pkt.get('id') == target_id:
                    return pkt

        deadline = time.monotonic() + timeout
        _send({
            'jsonrpc': '2.0',
            'id': 1,
            'method': 'initialize',
            'params': {
                'protocolVersion': '2024-11-05',
                'capabilities': {},
                'clientInfo': {'name': 'starry-agent-workbench', 'version': '2.0.0'},
            },
        })
        init_res = _read_until_id(1, deadline)
        if 'error' in init_res:
            raise ValueError(f'MCP initialize 失败：{init_res["error"]}')
        _send({'jsonrpc': '2.0', 'method': 'notifications/initialized'})

        next_id = 2
        for req in requests_list:
            rid = next_id
            next_id += 1
            _send({'jsonrpc': '2.0', 'id': rid, 'method': req['method'], 'params': req.get('params') or {}})
            pkt = _read_until_id(rid, deadline)
            responses[req['key']] = pkt
        return responses
    except Exception as exc:
        tail = (' | stderr: ' + ' ; '.join(err_lines[-3:])) if err_lines else ''
        raise ValueError(f'{exc}{tail}') from exc
    finally:
        # 必须先关闭 stdin 并终止子进程，让读取管道的守护线程立即退出并释放流锁，再关闭 stdout/stderr
        try:
            if proc.stdin:
                proc.stdin.close()
        except OSError:
            pass
        try:
            proc.terminate()
            proc.wait(timeout=1.5)
        except (OSError, subprocess.TimeoutExpired):
            try:
                proc.kill()
                proc.wait(timeout=1.5)
            except (OSError, subprocess.TimeoutExpired):
                pass
        t_out.join(timeout=0.5)
        t_err.join(timeout=0.5)
        for stream in (proc.stdout, proc.stderr):
            try:
                if stream:
                    stream.close()
            except OSError:
                pass


class _WarmMcpClient:
    """常驻温热 Stdio MCP 客户端：初始化一次后复用到期前所有调用，消除 2~5s 冷启动延迟。"""

    def __init__(self, command, args, env_map, init_timeout=18):
        if not command or not isinstance(command, str):
            raise ValueError('MCP 启动命令不能为空。')
        cmd_list = _resolve_mcp_command(command, args)
        proc_env = dict(os.environ)
        for k, v in (env_map or {}).items():
            if isinstance(k, str) and k.strip() and v is not None:
                proc_env[k.strip()] = str(v)
        flags = subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0
        try:
            self.proc = subprocess.Popen(
                cmd_list,
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                env=proc_env,
                creationflags=flags,
            )
        except OSError as exc:
            raise ValueError(f'无法启动 MCP 命令「{command}」：{exc.strerror or exc}') from exc

        self._lock = threading.Lock()
        self._out_q: queue.Queue = queue.Queue()
        self._err_lines = []
        self._next_id = 2
        self._closed = False
        self.created_at = time.monotonic()
        self.last_used = self.created_at
        self.call_count = 0

        def _drain_stdout():
            try:
                for raw in self.proc.stdout:
                    self._out_q.put(raw)
            except (OSError, ValueError):
                pass
            finally:
                self._out_q.put(None)

        def _drain_stderr():
            try:
                for raw in self.proc.stderr:
                    if len(self._err_lines) < 30:
                        self._err_lines.append(raw.decode('utf-8', errors='replace').rstrip())
            except (OSError, ValueError):
                pass

        self._t_out = threading.Thread(target=_drain_stdout, daemon=True)
        self._t_err = threading.Thread(target=_drain_stderr, daemon=True)
        self._t_out.start()
        self._t_err.start()

        try:
            deadline = time.monotonic() + float(init_timeout)
            self._send({
                'jsonrpc': '2.0',
                'id': 1,
                'method': 'initialize',
                'params': {
                    'protocolVersion': '2024-11-05',
                    'capabilities': {},
                    'clientInfo': {'name': 'starbot-agent-workbench', 'version': '3.0.0'},
                },
            })
            init_res = self._read_until_id(1, deadline, init_timeout)
            if 'error' in init_res:
                raise ValueError(f'MCP initialize 失败：{init_res["error"]}')
            self._send({'jsonrpc': '2.0', 'method': 'notifications/initialized'})
        except Exception as exc:
            tail = (' | stderr: ' + ' ; '.join(self._err_lines[-3:])) if self._err_lines else ''
            self.close()
            raise ValueError(f'{exc}{tail}') from exc

    def alive(self):
        return not self._closed and self.proc.poll() is None

    def _send(self, obj):
        line = (json.dumps(obj, ensure_ascii=True) + '\n').encode('utf-8')
        self.proc.stdin.write(line)
        self.proc.stdin.flush()

    def _read_until_id(self, target_id, deadline, timeout):
        while True:
            rem = deadline - time.monotonic()
            if rem <= 0:
                raise TimeoutError(f'等待 MCP 响应超时（超过 {timeout}s）。')
            try:
                raw = self._out_q.get(timeout=min(0.5, rem))
            except queue.Empty:
                if self.proc.poll() is not None and self._out_q.empty():
                    raise BrokenPipeError('MCP 进程已提前退出，未返回 JSON-RPC 响应。')
                continue
            if raw is None:
                raise BrokenPipeError('MCP 标准输出流已关闭，未收到目标响应。')
            text = raw.decode('utf-8', errors='replace').strip()
            if not text or not text.startswith('{'):
                continue
            try:
                pkt = json.loads(text)
            except ValueError:
                continue
            if isinstance(pkt, dict) and pkt.get('id') == target_id:
                return pkt

    def request(self, method, params=None, timeout=45):
        with self._lock:
            if not self.alive():
                raise BrokenPipeError('MCP 常驻进程已退出。')
            rid = self._next_id
            self._next_id += 1
            deadline = time.monotonic() + float(timeout)
            self._send({'jsonrpc': '2.0', 'id': rid, 'method': method, 'params': params or {}})
            pkt = self._read_until_id(rid, deadline, timeout)
            self.last_used = time.monotonic()
            self.call_count += 1
            return pkt

    def close(self):
        if self._closed:
            return
        self._closed = True
        try:
            if self.proc.stdin:
                self.proc.stdin.close()
        except OSError:
            pass
        try:
            self.proc.terminate()
            self.proc.wait(timeout=1.2)
        except (OSError, subprocess.TimeoutExpired):
            try:
                self.proc.kill()
                self.proc.wait(timeout=1.2)
            except (OSError, subprocess.TimeoutExpired):
                pass
        self._t_out.join(timeout=0.5)
        self._t_err.join(timeout=0.5)
        for stream in (self.proc.stdout, self.proc.stderr):
            try:
                if stream:
                    stream.close()
            except OSError:
                pass


class _WarmMcpPool:
    """线程安全的外部 MCP 常驻温热进程池（空闲自动回收 + 断管自动拉起）。"""

    def __init__(self, idle_ttl=300.0):
        self._lock = threading.Lock()
        self._idle_ttl = float(idle_ttl)
        self._clients = {}  # server_id -> (sig, _WarmMcpClient)
        self._warm_hits = 0
        self._cold_starts = 0
        atexit.register(self.close_all)

    @staticmethod
    def _sig(command, args, env_map):
        payload = json.dumps(
            [str(command or ''), list(args or ()), sorted((str(k), str(v)) for k, v in (env_map or {}).items())],
            ensure_ascii=False,
        )
        return hashlib.sha1(payload.encode('utf-8')).hexdigest()

    def _evict_expired_locked(self):
        now = time.monotonic()
        stale = [
            sid for sid, (_sig, cli) in self._clients.items()
            if (not cli.alive()) or (now - cli.last_used > self._idle_ttl)
        ]
        for sid in stale:
            _, cli = self._clients.pop(sid)
            cli.close()

    def call(self, server_id, command, args, env_map, method, params=None, timeout=45):
        sig = self._sig(command, args, env_map)
        for attempt in range(2):
            cli = None
            reused = False
            with self._lock:
                self._evict_expired_locked()
                entry = self._clients.get(server_id)
                if entry and entry[0] == sig and entry[1].alive():
                    cli = entry[1]
                    reused = True
                elif entry:
                    _, old = self._clients.pop(server_id)
                    old.close()
            if cli is None:
                cli = _WarmMcpClient(command, args, env_map, init_timeout=min(float(timeout), 20.0))
                with self._lock:
                    old_entry = self._clients.pop(server_id, None)
                    if old_entry:
                        old_entry[1].close()
                    self._clients[server_id] = (sig, cli)
                    self._cold_starts += 1
            else:
                with self._lock:
                    self._warm_hits += 1
            try:
                return cli.request(method, params or {}, timeout=timeout)
            except TimeoutError as exc:
                # 超时不重试，立即销毁卡死进程并上报
                self.invalidate(server_id)
                tail = (' | stderr: ' + ' ; '.join(cli._err_lines[-3:])) if cli._err_lines else ''
                raise ValueError(f'{exc}{tail}') from exc
            except (BrokenPipeError, OSError) as exc:
                self.invalidate(server_id)
                if reused and attempt == 0:
                    continue
                tail = (' | stderr: ' + ' ; '.join(cli._err_lines[-3:])) if cli._err_lines else ''
                raise ValueError(f'{exc}{tail}') from exc

    def invalidate(self, server_id):
        with self._lock:
            entry = self._clients.pop(server_id, None)
        if entry:
            entry[1].close()

    def is_warm(self, server_id):
        with self._lock:
            entry = self._clients.get(server_id)
            return bool(entry and entry[1].alive())

    def stats(self):
        with self._lock:
            self._evict_expired_locked()
            return {
                'active_servers': len(self._clients),
                'warm_hits': self._warm_hits,
                'cold_starts': self._cold_starts,
            }

    def close_all(self):
        with self._lock:
            items = list(self._clients.values())
            self._clients.clear()
        for _sig, cli in items:
            cli.close()


class McpManager:
    """持久化管理用户自定义外部 MCP Server，并向 ACP 与 API 工具链统一提供工具发现与温热池执行。"""

    def __init__(self, data_dir):
        self.path = Path(data_dir) / 'mcp-servers.json'
        self.lock = threading.Lock()
        self._tool_cache = {}  # server_id -> (ts, [tool_dicts])
        self._warm_pool = _WarmMcpPool(idle_ttl=300.0)

    def list_servers(self):
        if not self.path.is_file():
            return []
        try:
            raw = json.loads(self.path.read_text(encoding='utf-8'))
            return raw if isinstance(raw, list) else []
        except (OSError, ValueError):
            return []

    def public_state(self):
        servers = []
        for s in self.list_servers():
            sid = s.get('id', '')
            cached = self._tool_cache.get(sid)
            masked_env = {k: ('••••••' if v else '') for k, v in (s.get('env') or {}).items()}
            masked_headers = {k: ('••••••' if v else '') for k, v in (s.get('headers') or {}).items()}
            transport = str(s.get('transport') or ('http' if s.get('url') and not s.get('command') else 'stdio')).lower()
            servers.append({
                'id': sid,
                'name': s.get('name', sid),
                'description': s.get('description', ''),
                'enabled': bool(s.get('enabled', True)),
                'transport': transport,
                'command': s.get('command', ''),
                'args': list(s.get('args') or ()),
                'cwd': s.get('cwd', ''),
                'url': s.get('url', ''),
                'source': s.get('source', 'custom'),
                'env_keys': list((s.get('env') or {}).keys()),
                'env_masked': masked_env,
                'header_keys': list((s.get('headers') or {}).keys()),
                'headers_masked': masked_headers,
                'cached_tools': cached[1] if cached else list(s.get('last_tools') or ()),
                'last_probe': s.get('last_probe', ''),
                'last_error': s.get('last_error', ''),
                'warm': self._warm_pool.is_warm(sid) if transport == 'stdio' else False,
            })
        return {'servers': servers, 'templates': list(MCP_TEMPLATES), 'warm_pool': self._warm_pool.stats()}

    def warm_stats(self):
        return self._warm_pool.stats()

    def close_warm_pool(self):
        self._warm_pool.close_all()

    def _save(self, servers):
        self.path.parent.mkdir(parents=True, exist_ok=True)
        atomic_write(self.path, json.dumps(servers, ensure_ascii=False, indent=2) + '\n', True)

    def upsert_server(self, payload):
        if not isinstance(payload, dict):
            raise ValueError('MCP 配置格式无效。')
        name = str(payload.get('name') or '').strip()[:80]
        transport = str(payload.get('transport') or '').strip().lower()
        command = str(payload.get('command') or '').strip()[:260]
        url = str(payload.get('url') or '').strip()[:360]
        if not transport:
            transport = 'http' if (url and not command) else 'stdio'
        if transport not in ('stdio', 'http', 'sse'):
            raise ValueError('MCP 传输协议仅支持 stdio / http / sse。')
        if not name:
            raise ValueError('请填写 MCP 名称。')
        if transport == 'stdio' and not command:
            raise ValueError('Stdio MCP 需要填写启动命令（如 npx / uvx / python / 可执行文件路径）。')
        if transport in ('http', 'sse'):
            if not url.startswith(('https://', 'http://127.0.0.1', 'http://localhost')):
                raise ValueError('远程 HTTP/SSE MCP 必须填写以 https:// 或本机地址开头的 URL。')
        args = _parse_cli_args(payload.get('args'))
        cwd = str(payload.get('cwd') or '').strip()[:260]
        source = str(payload.get('source') or 'custom').strip()[:40]
        raw_env = payload.get('env') or {}
        raw_headers = payload.get('headers') or {}
        if not isinstance(raw_env, dict) or not isinstance(raw_headers, dict):
            raise ValueError('环境变量和请求头必须为键值对。')

        def _merge_secrets(old_map, new_map):
            merged = dict(old_map or {})
            for k, v in (new_map or {}).items():
                ks = str(k).strip()
                if not ks:
                    continue
                vs = str(v) if v is not None else ''
                if vs == '••••••':
                    continue
                merged[ks] = vs
            return merged

        with self.lock:
            servers = self.list_servers()
            sid = str(payload.get('id') or '').strip()
            existing = next((s for s in servers if s.get('id') == sid), None) if sid else None
            if existing:
                existing['name'] = name
                existing['description'] = str(payload.get('description') or existing.get('description') or '')[:240]
                existing['transport'] = transport
                existing['command'] = command
                existing['args'] = args
                existing['cwd'] = cwd
                existing['url'] = url
                existing['source'] = source or existing.get('source', 'custom')
                existing['env'] = _merge_secrets(existing.get('env'), raw_env)
                existing['headers'] = _merge_secrets(existing.get('headers'), raw_headers)
                if 'enabled' in payload:
                    existing['enabled'] = bool(payload['enabled'])
                self._tool_cache.pop(existing['id'], None)
                self._warm_pool.invalidate(existing['id'])
            else:
                new_id = _safe_mcp_id(sid or name)
                while any(s.get('id') == new_id for s in servers):
                    new_id = f'{new_id[:24]}_{uuid4().hex[:4]}'
                servers.append({
                    'id': new_id,
                    'name': name,
                    'description': str(payload.get('description') or '')[:240],
                    'enabled': bool(payload.get('enabled', True)),
                    'transport': transport,
                    'command': command,
                    'args': args,
                    'cwd': cwd,
                    'url': url,
                    'source': source or 'custom',
                    'env': {str(k).strip(): str(v) for k, v in raw_env.items() if str(k).strip() and str(v) != '••••••'},
                    'headers': {str(k).strip(): str(v) for k, v in raw_headers.items() if str(k).strip() and str(v) != '••••••'},
                    'last_tools': [],
                    'last_probe': '',
                    'last_error': '',
                })
            self._save(servers)
        return self.public_state()

    def toggle_server(self, server_id, enabled):
        with self.lock:
            servers = self.list_servers()
            srv = next((s for s in servers if s.get('id') == server_id), None)
            if not srv:
                raise ValueError('找不到指定的 MCP 服务。')
            srv['enabled'] = bool(enabled)
            if not enabled:
                self._warm_pool.invalidate(server_id)
            self._save(servers)
        return self.public_state()

    def delete_server(self, server_id):
        with self.lock:
            servers = [s for s in self.list_servers() if s.get('id') != server_id]
            self._tool_cache.pop(server_id, None)
            self._warm_pool.invalidate(server_id)
            self._save(servers)
        return self.public_state()

    def _call_server_rpc(self, srv: dict, method: str, params: dict, timeout: int, workspace_root: str = '') -> dict:
        transport = str(srv.get('transport') or ('http' if srv.get('url') and not srv.get('command') else 'stdio')).lower()
        if transport in ('http', 'sse'):
            return _http_mcp_rpc(srv.get('url', ''), srv.get('headers') or {}, method, params, timeout=timeout)
        exp_args = [_expand_placeholders(a, workspace_root) for a in (srv.get('args') or ())]
        exp_env = {k: _expand_placeholders(v, workspace_root) for k, v in (srv.get('env') or {}).items()}
        return self._warm_pool.call(srv['id'], srv['command'], exp_args, exp_env, method, params, timeout=timeout)

    def probe_server(self, server_id, timeout=18, workspace_root=''):
        """探测 Stdio 或 HTTP/SSE 外部 MCP Server，拉取并缓存完整工具列表（支持分页 nextCursor）。"""
        servers = self.list_servers()
        srv = next((s for s in servers if s.get('id') == server_id), None)
        if not srv:
            raise ValueError('找不到指定的 MCP 服务。')
        try:
            tools = []
            cursor = None
            for _ in range(4):
                params = {'cursor': cursor} if cursor else {}
                pkt = self._call_server_rpc(srv, 'tools/list', params, timeout=timeout, workspace_root=workspace_root)
                if 'error' in pkt:
                    raise ValueError(str(pkt['error']))
                res = pkt.get('result') or {}
                for t in res.get('tools') or ():
                    if isinstance(t, dict) and isinstance(t.get('name'), str):
                        tools.append({
                            'name': t['name'],
                            'description': str(t.get('description') or '')[:280],
                            'inputSchema': t.get('inputSchema') if isinstance(t.get('inputSchema'), dict) else {'type': 'object', 'properties': {}},
                        })
                cursor = res.get('nextCursor')
                if not cursor:
                    break
            with self.lock:
                self._tool_cache[server_id] = (time.monotonic(), tools)
                all_s = self.list_servers()
                target = next((x for x in all_s if x.get('id') == server_id), None)
                if target:
                    target['last_tools'] = tools
                    target['last_probe'] = _now_iso()
                    target['last_error'] = ''
                    self._save(all_s)
            return {'ok': True, 'server_id': server_id, 'tools': tools}
        except Exception as exc:
            with self.lock:
                all_s = self.list_servers()
                target = next((x for x in all_s if x.get('id') == server_id), None)
                if target:
                    target['last_probe'] = _now_iso()
                    target['last_error'] = str(exc)[:300]
                    self._save(all_s)
            raise ValueError(f'探测 MCP「{srv["name"]}」失败：{exc}') from exc

    def call_tool(self, server_id, tool_name, arguments, timeout=45, workspace_root=''):
        """通过温热连接池或 HTTP/SSE 客户端执行外部 MCP Server 的单个工具并返回文本结果。"""
        servers = self.list_servers()
        srv = next((s for s in servers if s.get('id') == server_id and s.get('enabled', True)), None)
        if not srv:
            raise ValueError(f'MCP 服务 {server_id} 未启用或不存在。')
        pkt = self._call_server_rpc(
            srv, 'tools/call', {'name': tool_name, 'arguments': arguments or {}},
            timeout=timeout, workspace_root=workspace_root,
        )
        if 'error' in pkt:
            raise ValueError(f'MCP 工具错误：{pkt["error"]}')
        result = pkt.get('result') or {}
        parts = []
        for item in result.get('content') or ():
            if isinstance(item, dict):
                if item.get('type') == 'text' and isinstance(item.get('text'), str):
                    parts.append(item['text'])
                else:
                    parts.append(json.dumps(item, ensure_ascii=False)[:1500])
        text = '\n'.join(parts).strip() or json.dumps(result, ensure_ascii=False)[:4000]
        if result.get('isError'):
            raise ValueError(text[:1000])
        return text[:14000]

    def acp_specs(self):
        """生成符合 Antigravity ACP v1 规范的 mcpServers 列表（仅注入 stdio 项，Windows 自动解析绝对路径）。"""
        specs = []
        for s in self.list_servers():
            transport = str(s.get('transport') or 'stdio').lower()
            if not s.get('enabled', True) or transport != 'stdio' or not s.get('command'):
                continue
            raw_cmd = str(s['command']).strip()
            resolved = shutil.which(raw_cmd) if not Path(raw_cmd).is_file() else raw_cmd
            specs.append({
                'name': f'ext_{s["id"]}',
                'command': resolved or raw_cmd,
                'args': [_expand_placeholders(a) for a in (s.get('args') or ())],
                'env': [{'name': k, 'value': _expand_placeholders(str(v))} for k, v in (s.get('env') or {}).items() if k],
            })
        return tuple(specs)

    def openai_tool_schemas(self, *, local_only: bool = False):
        """将已启用且探测过的外部 MCP 工具转为 OpenAI Function Calling 工具定义。"""
        schemas = []
        dispatch_map = {}
        for s in self.list_servers():
            if not s.get('enabled', True):
                continue
            transport = str(s.get('transport') or ('http' if s.get('url') and not s.get('command') else 'stdio')).lower()
            if local_only and transport in ('http', 'sse'):
                continue
            sid = s['id']
            cached = self._tool_cache.get(sid)
            tools = cached[1] if cached else list(s.get('last_tools') or ())
            for t in tools[:60]:
                tname = t.get('name')
                if not tname:
                    continue
                fn_name = f'mcp__{sid}__{MCP_ID_RE.sub("_", tname)}'[:64]
                if fn_name in dispatch_map:
                    continue
                dispatch_map[fn_name] = (sid, tname, s.get('name', sid))
                schemas.append({
                    'type': 'function',
                    'function': {
                        'name': fn_name,
                        'description': f'[外部MCP:{s.get("name", sid)}] {t.get("description") or tname}',
                        'parameters': t.get('inputSchema') or {'type': 'object', 'properties': {}},
                    },
                })
        return schemas, dispatch_map


# ============================================================================
# 2. Skills / SOP 技能包管理（内置 + 用户自定义 + 工作区 SKILL.md 自动发现）
# ============================================================================

BUILTIN_SKILLS = (
    {
        'id': 'code-review',
        'name': '深度代码审查',
        'description': '按安全漏洞、并发竞态、边界条件与最小修复方案做结构化审查。',
        'always_on': False,
        'builtin': True,
        'prompt': (
            '【启用技能：/code-review 深度代码审查】\n'
            '请严格按以下 SOP 审查目标代码或改动：\n'
            '1. 先通过只读工具核实真实文件路径、符号与行号，绝不凭空臆断。\n'
            '2. 重点扫描：安全边界（注入/越权/SSRF/路径穿越）、并发与资源泄漏、空值/异常边界、性能回归。\n'
            '3. 按「严重程度（高/中/低）｜文件:行号｜问题根因｜最小修复代码」逐条列出，不写空泛夸赞。'
        ),
    },
    {
        'id': 'bug-hunt',
        'name': '根因排障 SOP',
        'description': '先查证据链与复现条件，再定位根因并给出可回归验证的最小补丁。',
        'always_on': False,
        'builtin': True,
        'prompt': (
            '【启用技能：/bug-hunt 根因排障】\n'
            '请按证据驱动流程排查故障：\n'
            '1. 先列出 2–3 个最可能的根因假设并按概率排序。\n'
            '2. 读取日志、错误栈或源码逐一证伪，明确指出「第一现场」代码位置。\n'
            '3. 给出最窄影响面的修复方案，并附带可执行的回归验证命令或测试用例。'
        ),
    },
    {
        'id': 'research-brief',
        'name': '多源调研简报',
        'description': '联网核查多个信息源，输出结论先行、带对比表与风险提示的决策简报。',
        'always_on': False,
        'builtin': True,
        'prompt': (
            '【启用技能：/research-brief 多源调研简报】\n'
            '1. 优先使用联网检索、浏览器读取或并发子代理收集多方一手信息，标注出处与时间。\n'
            '2. 明确区分「已证实事实」与「待核实推测」。\n'
            '3. 交付格式：核心结论（3 句内） → 维度对比表 → 关键风险/坑点 → 可执行建议。'
        ),
    },
    {
        'id': 'doc-extract',
        'name': '文档结构化提取',
        'description': '从合同、发票、PDF 报告或表格中抽离关键字段、金额、日期与行动项。',
        'always_on': False,
        'builtin': True,
        'prompt': (
            '【启用技能：/doc-extract 文档结构化提取】\n'
            '1. 完整通读附件或本地知识库原文，对缺失或模糊字段明确标注「未提及」，严禁杜撰数字或日期。\n'
            '2. 输出规范 Markdown 表格（字段名｜原文值｜出处定位）以及需人工复核的异常/风险条款。'
        ),
    },
    {
        'id': 'daily-digest',
        'name': '情报日报与待办汇总',
        'description': '去重压缩多条信息，生成高密度简报与优先级行动清单。',
        'always_on': False,
        'builtin': True,
        'prompt': (
            '【启用技能：/daily-digest 情报日报汇总】\n'
            '将收集到的信息按「今日必看（最多 3 条）｜分类要点｜需要你拍板或跟进的待办」压缩输出，'
            '每条不超过 2 句话，保持极高信息密度。'
        ),
    },
    {
        'id': 'ui-craft',
        'name': '极简减法高定 UI/UX 设计',
        'description': '融合 ui-ux-pro-max、taste-skill、better-interface、diagram-design 等准则：先做减法，单焦点留白，临界阻尼动效与实机截图验收。',
        'always_on': False,
        'builtin': True,
        'prompt': (
            '【启用技能：/ui-craft 极简减法高定 UI/UX 设计与审查】\n'
            '设计或修改任意界面时，必须严格遵循以下反堆砌原则：\n'
            '1. 先做减法，绝不做加法：每屏只保留 1 个明确主焦点与 1 个主操作按钮，次要功能收进指令面板、菜单或按需展开，严禁把多排大卡片、状态条和按钮一窝蜂堆在主页面。\n'
            '2. 空间与对比度：用留白而非分割线分组（组间距 >= 2× 项间距）；正文与弱文字达到 WCAG AA (>= 4.5:1) 清晰度；嵌套容器遵守同心圆角。\n'
            '3. 动效克制丝滑：采用临界阻尼零弹跳曲线（bounce=0，140–220ms），高频操作瞬时响应，把表达力留给空态焦点、状态切换与成功反馈。\n'
            '4. 文案大白话：动词开头、零自嗨术语，错误提示直接紧贴出错输入框并写明解法。\n'
            '5. 实机目检：每次改完界面必须在真实运行态截屏检查裁切、对比度与视觉呼吸感，确认无噪点后再交付。'
        ),
    },
)


class SkillManager:
    """管理全局与工作区 Skills，并支持在输入中以 /skill-id 触发自动注入。"""

    def __init__(self, data_dir):
        self.path = Path(data_dir) / 'skills.json'
        self.lock = threading.Lock()

    def _load_custom(self):
        if not self.path.is_file():
            return []
        try:
            raw = json.loads(self.path.read_text(encoding='utf-8'))
            return raw if isinstance(raw, list) else []
        except (OSError, ValueError):
            return []

    def _save_custom(self, items):
        self.path.parent.mkdir(parents=True, exist_ok=True)
        atomic_write(self.path, json.dumps(items, ensure_ascii=False, indent=2) + '\n', True)

    def discover_workspace_skills(self, workspace_root=''):
        if not workspace_root:
            return []
        root = Path(workspace_root)
        found = []
        seen = set()
        # 兼容 StarBot / Claude Code / Cursor / Codex / Antigravity 标准工作区目录
        skill_dirs = (
            root / '.agent' / 'skills',
            root / '.agents' / 'skills',
            root / '.claude' / 'skills',
            root / '.cursor' / 'skills',
        )
        for base in skill_dirs:
            if not base.is_dir():
                continue
            for md in sorted(base.glob('*/SKILL.md'))[:30]:
                try:
                    raw = md.read_text(encoding='utf-8', errors='replace')[:14000]
                except OSError:
                    continue
                meta, body = parse_frontmatter_markdown(raw)
                slug = _safe_skill_id(str(meta.get('name') or md.parent.name))
                if slug in seen:
                    continue
                seen.add(slug)
                scripts = [p.name for p in sorted((md.parent / 'scripts').glob('*'))[:12] if p.is_file()] if (md.parent / 'scripts').is_dir() else []
                refs = [p.name for p in sorted((md.parent / 'references').glob('*'))[:12] if p.is_file()] if (md.parent / 'references').is_dir() else []
                found.append({
                    'id': slug,
                    'name': str(meta.get('name') or md.parent.name),
                    'description': str(meta.get('description') or f'自动发现自 {md.relative_to(root)}')[:200],
                    'prompt': body or raw.strip(),
                    'always_on': bool(meta.get('alwaysapply', False)),
                    'builtin': False,
                    'workspace': True,
                    'source': 'workspace',
                    'source_dir': str(md.parent),
                    'scripts': scripts,
                    'references': refs,
                })
        # 兼容 Claude Code 工作区 .claude/commands/*.md 斜杠命令
        cmd_dir = root / '.claude' / 'commands'
        if cmd_dir.is_dir():
            for md in sorted(cmd_dir.rglob('*.md'))[:30]:
                try:
                    raw = md.read_text(encoding='utf-8', errors='replace')[:10000]
                except OSError:
                    continue
                meta, body = parse_frontmatter_markdown(raw)
                rel_stem = md.relative_to(cmd_dir).with_suffix('').as_posix().replace('/', '-')
                slug = _safe_skill_id(str(meta.get('name') or rel_stem))
                if slug in seen:
                    continue
                seen.add(slug)
                found.append({
                    'id': slug,
                    'name': f'/{slug}（工作区命令）',
                    'description': str(meta.get('description') or f'Claude Code 命令 {md.relative_to(root)}')[:200],
                    'prompt': body or raw.strip(),
                    'always_on': False,
                    'builtin': False,
                    'workspace': True,
                    'source': 'claude-command',
                    'source_dir': str(md.parent),
                    'scripts': [],
                    'references': [],
                })
        return found

    def list_skills(self, workspace_root=''):
        custom = self._load_custom()
        custom_by_id = {c['id']: c for c in custom if isinstance(c, dict) and c.get('id')}
        merged = []
        for b in BUILTIN_SKILLS:
            override = custom_by_id.pop(b['id'], None)
            if override:
                merged.append({**b, **override, 'builtin': True, 'source': 'builtin'})
            else:
                merged.append({**b, 'source': 'builtin'})
        for c in custom_by_id.values():
            merged.append({**c, 'builtin': False, 'source': c.get('source', 'custom')})
        existing_ids = {s['id'] for s in merged}
        for ws in self.discover_workspace_skills(workspace_root):
            if ws['id'] not in existing_ids:
                merged.append(ws)
        return merged

    def upsert_skill(self, payload):
        if not isinstance(payload, dict):
            raise ValueError('技能数据格式无效。')
        name = str(payload.get('name') or '').strip()[:80]
        prompt = str(payload.get('prompt') or '').strip()[:14000]
        if not name or not prompt:
            raise ValueError('请填写技能名称与执行指令（SOP）。')
        sid = _safe_skill_id(payload.get('id') or name)
        with self.lock:
            items = self._load_custom()
            existing = next((x for x in items if x.get('id') == sid), None)
            rec = {
                'id': sid,
                'name': name,
                'description': str(payload.get('description') or '')[:220],
                'prompt': prompt,
                'always_on': bool(payload.get('always_on', False)),
                'source': str(payload.get('source') or (existing.get('source') if existing else 'custom'))[:40],
                'source_dir': str(payload.get('source_dir') or (existing.get('source_dir') if existing else ''))[:300],
                'scripts': list(payload.get('scripts') or (existing.get('scripts') if existing else ())),
                'references': list(payload.get('references') or (existing.get('references') if existing else ())),
            }
            if existing:
                existing.update(rec)
            else:
                items.append(rec)
            self._save_custom(items)
        return self.list_skills()

    def toggle_skill(self, skill_id, always_on, workspace_root=''):
        with self.lock:
            items = self._load_custom()
            existing = next((x for x in items if x.get('id') == skill_id), None)
            if existing:
                existing['always_on'] = bool(always_on)
            else:
                target = next((b for b in BUILTIN_SKILLS if b['id'] == skill_id), None)
                if not target and workspace_root:
                    target = next((w for w in self.discover_workspace_skills(workspace_root) if w['id'] == skill_id), None)
                if not target:
                    raise ValueError('找不到指定技能。')
                items.append({**target, 'always_on': bool(always_on)})
            self._save_custom(items)
        return self.list_skills(workspace_root)

    def delete_skill(self, skill_id):
        if any(b['id'] == skill_id for b in BUILTIN_SKILLS):
            raise ValueError('内置核心技能不可删除，可关闭常驻状态。')
        with self.lock:
            items = [x for x in self._load_custom() if x.get('id') != skill_id]
            self._save_custom(items)
        return self.list_skills()

    def resolve_for_prompt(self, prompt, workspace_root=''):
        """解析输入中的 /skill-id（支持 $ARGUMENTS 参数替换）与常驻技能，返回 (matched_skills, injected_block)。"""
        skills = self.list_skills(workspace_root)
        by_id = {s['id'].lower(): s for s in skills}
        slash_hits = [m.lower() for m in re.findall(r'(?:^|\s)/([\w\u4e00-\u9fff-]{2,40})(?=\s|$|[，。！？,.!?:：])', prompt or '')]
        chosen = []
        seen = set()
        for slug in slash_hits:
            if slug in by_id and slug not in seen:
                chosen.append(by_id[slug])
                seen.add(slug)
        for s in skills:
            if s.get('always_on') and s['id'].lower() not in seen:
                chosen.append(s)
                seen.add(s['id'].lower())
        if not chosen:
            return [], ''
        blocks = []
        for s in chosen[:6]:
            body = s['prompt']
            # 支持 Claude Code / Cursor 命令的 $ARGUMENTS 替换
            m_args = re.search(rf'(?:^|\s)/{re.escape(s["id"])}\s+(.+)$', prompt or '', re.IGNORECASE | re.DOTALL)
            arg_val = m_args.group(1).strip() if m_args else ''
            if '$ARGUMENTS' in body:
                body = body.replace('$ARGUMENTS', arg_val)
            extra_res = ''
            if s.get('source_dir') and (s.get('scripts') or s.get('references')):
                parts = []
                if s.get('scripts'):
                    parts.append('scripts: ' + ', '.join(s['scripts'][:8]))
                if s.get('references'):
                    parts.append('references: ' + ', '.join(s['references'][:8]))
                extra_res = f'\n[技能资源目录: {s["source_dir"]} | {" ; ".join(parts)}]'
            blocks.append(f'--- 技能：{s["name"]} (/{s["id"]}) ---\n{body}{extra_res}')
        return chosen, '\n\n'.join(blocks)


# ============================================================================
# 2.5 跨 Agent 项目规则管理（CLAUDE.md / AGENTS.md / .cursorrules / .mdc）
# ============================================================================

class RuleManager:
    """统一管理项目级指令文件（CLAUDE.md / AGENTS.md / .cursorrules / .mdc）与用户导入规则。"""

    def __init__(self, data_dir):
        self.path = Path(data_dir) / 'agent-rules.json'
        self.lock = threading.Lock()

    def _load(self):
        if not self.path.is_file():
            return []
        try:
            raw = json.loads(self.path.read_text(encoding='utf-8'))
            return raw if isinstance(raw, list) else []
        except (OSError, ValueError):
            return []

    def _save(self, items):
        self.path.parent.mkdir(parents=True, exist_ok=True)
        atomic_write(self.path, json.dumps(items, ensure_ascii=False, indent=2) + '\n', True)

    def discover_workspace_rules(self, workspace_root=''):
        if not workspace_root:
            return []
        root = Path(workspace_root)
        if not root.is_dir():
            return []
        found = []
        seen = set()
        # 1. 项目根级标准指令文件（类似 Claude Code / Codex / Cursor 自动加载）
        for fname, src in (
            ('CLAUDE.md', 'claude-code'),
            ('AGENTS.md', 'codex'),
            ('.starbot.md', 'starbot'),
            ('.cursorrules', 'cursor'),
        ):
            p = root / fname
            if p.is_file():
                try:
                    txt = p.read_text(encoding='utf-8-sig', errors='replace').strip()[:8000]
                except OSError:
                    continue
                if not txt:
                    continue
                rid = _safe_skill_id(f'ws-{fname}')
                seen.add(rid)
                found.append({
                    'id': rid,
                    'name': f'{fname}（工作区规范）',
                    'description': f'自动加载自当前工作区根目录 {fname}',
                    'content': txt,
                    'enabled': True,
                    'always_apply': True,
                    'globs': [],
                    'source': src,
                    'workspace': True,
                    'file_path': str(p),
                })
        # 2. .cursor/rules/*.mdc 与 .claude/rules/*.md
        for rdir, pat, src in (
            (root / '.cursor' / 'rules', '*.mdc', 'cursor'),
            (root / '.claude' / 'rules', '*.md', 'claude-code'),
        ):
            if not rdir.is_dir():
                continue
            for rp in sorted(rdir.glob(pat))[:20]:
                try:
                    raw = rp.read_text(encoding='utf-8-sig', errors='replace')[:8000]
                except OSError:
                    continue
                meta, body = parse_frontmatter_markdown(raw)
                if not body:
                    continue
                rid = _safe_skill_id(f'ws-{src}-{rp.stem}')
                if rid in seen:
                    continue
                seen.add(rid)
                globs = meta.get('globs') or meta.get('paths') or []
                if isinstance(globs, str):
                    globs = [g.strip() for g in globs.split(',') if g.strip()]
                always_apply = bool(meta.get('alwaysapply', not globs))
                found.append({
                    'id': rid,
                    'name': str(meta.get('name') or rp.stem),
                    'description': str(meta.get('description') or f'工作区规则 {rp.relative_to(root)}')[:200],
                    'content': body,
                    'enabled': True,
                    'always_apply': always_apply,
                    'globs': list(globs),
                    'source': src,
                    'workspace': True,
                    'file_path': str(rp),
                })
        return found

    def list_rules(self, workspace_root=''):
        saved = self._load()
        by_id = {r['id']: r for r in saved if isinstance(r, dict) and r.get('id')}
        merged = []
        for ws in self.discover_workspace_rules(workspace_root):
            ov = by_id.pop(ws['id'], None)
            if ov:
                merged.append({**ws, 'enabled': bool(ov.get('enabled', True))})
            else:
                merged.append(ws)
        for r in by_id.values():
            merged.append({**r, 'workspace': False})
        return merged

    def upsert_rule(self, payload):
        if not isinstance(payload, dict):
            raise ValueError('规则数据格式无效。')
        name = str(payload.get('name') or '').strip()[:80]
        content = str(payload.get('content') or '').strip()[:10000]
        if not name or not content:
            raise ValueError('请填写规则名称与正文内容。')
        rid = _safe_skill_id(payload.get('id') or name)
        globs = payload.get('globs') or []
        if isinstance(globs, str):
            globs = [g.strip() for g in globs.split(',') if g.strip()]
        with self.lock:
            items = self._load()
            existing = next((x for x in items if x.get('id') == rid), None)
            rec = {
                'id': rid,
                'name': name,
                'description': str(payload.get('description') or '')[:200],
                'content': content,
                'enabled': bool(payload.get('enabled', True)),
                'always_apply': bool(payload.get('always_apply', True)),
                'globs': list(globs)[:12],
                'source': str(payload.get('source') or 'custom')[:40],
            }
            if existing:
                existing.update(rec)
            else:
                items.append(rec)
            self._save(items)
        return self.list_rules()

    def toggle_rule(self, rule_id, enabled, workspace_root=''):
        with self.lock:
            items = self._load()
            existing = next((x for x in items if x.get('id') == rule_id), None)
            if existing:
                existing['enabled'] = bool(enabled)
            else:
                ws = next((w for w in self.discover_workspace_rules(workspace_root) if w['id'] == rule_id), None)
                if not ws:
                    raise ValueError('找不到指定规则。')
                items.append({**ws, 'enabled': bool(enabled), 'workspace': True})
            self._save(items)
        return self.list_rules(workspace_root)

    def delete_rule(self, rule_id):
        with self.lock:
            items = [x for x in self._load() if x.get('id') != rule_id]
            self._save(items)
        return self.list_rules()

    def build_rules_prompt(self, workspace_root='', prompt_text=''):
        """构建应自动注入 System Prompt 的规则块（优先工作区 CLAUDE.md/AGENTS.md/.mdc + 启用规则），上限 10KB。"""
        rules = self.list_rules(workspace_root)
        active = []
        used = 0
        pl = (prompt_text or '').lower()
        for r in rules:
            if not r.get('enabled', True):
                continue
            globs = r.get('globs') or []
            matched = bool(r.get('always_apply', True))
            if not matched and globs and pl:
                for g in globs:
                    token = str(g).replace('*', '').replace('/', '').strip('. ').lower()
                    if token and token in pl:
                        matched = True
                        break
            if not matched:
                continue
            body = str(r.get('content') or '').strip()
            if not body:
                continue
            chunk = f'### 规则：{r["name"]}（来源：{r.get("source", "custom")}）\n{body}'
            if used + len(chunk) > 10_000:
                rem = 10_000 - used
                if rem > 300:
                    active.append((r, chunk[:rem] + '\n…（规则已截断）'))
                break
            active.append((r, chunk))
            used += len(chunk) + 2
        if not active:
            return [], ''
        names = [r['name'] for r, _ in active]
        block = '【项目规范与兼容规则（自动生效）】\n' + '\n\n'.join(c for _, c in active)
        return names, block


# ============================================================================
# 3. 本地知识库 / RAG 引擎（零依赖 SQLite FTS5 + 中英双语切词 + 增量索引）
# ============================================================================

KB_TEXT_EXTS = {
    '.md', '.txt', '.py', '.cs', '.js', '.ts', '.tsx', '.jsx', '.json', '.yaml', '.yml',
    '.toml', '.ini', '.cfg', '.csv', '.html', '.htm', '.xml', '.sql', '.sh', '.ps1', '.java', '.go', '.rs',
}
KB_DOC_EXTS = {'.pdf', '.docx', '.xlsx', '.pptx'}
KB_SKIP_DIRS = {'.git', 'node_modules', 'bin', 'obj', '__pycache__', '.venv', 'venv', 'build', 'dist', '.vs'}


def _tokenize_for_fts(text):
    """为 SQLite FTS5 生成兼容中文单字/双字与英文单词的检索索引串。"""
    if not text:
        return ''
    out = []
    # 英文/数字词元
    for tok in re.findall(r'[a-zA-Z0-9_.-]{2,40}', text):
        out.append(tok.lower())
    # 中文连续段拆成 bigram + 单字，让中文长句和短词都能高精度命中 BM25
    for seg in re.findall(r'[\u4e00-\u9fff]+', text):
        n = len(seg)
        if n == 1:
            out.append(seg)
        else:
            for i in range(n - 1):
                out.append(seg[i:i + 2])
            if n <= 6:
                out.append(seg)
    return ' '.join(out)


def _chunk_text(text, chunk_size=750, overlap=120):
    clean = re.sub(r'\r\n?', '\n', text or '').strip()
    if not clean:
        return []
    chunks = []
    pos = 0
    n = len(clean)
    while pos < n and len(chunks) < 60:
        end = min(n, pos + chunk_size)
        if end < n:
            cut = clean.rfind('\n', pos + chunk_size // 2, end)
            if cut > pos:
                end = cut
        piece = clean[pos:end].strip()
        if piece:
            chunks.append(piece)
        if end >= n:
            break
        pos = max(pos + 1, end - overlap)
    return chunks


class KnowledgeBase:
    """本地多目录知识库（SQLite FTS5 BM25 检索），纯标准库零外部依赖。"""

    def __init__(self, data_dir):
        self.db_path = Path(data_dir) / 'knowledge.sqlite3'
        self.lock = threading.Lock()
        self._init_db()

    @contextmanager
    def _connect(self):
        self.db_path.parent.mkdir(parents=True, exist_ok=True)
        conn = sqlite3.connect(self.db_path, timeout=20)
        conn.row_factory = sqlite3.Row
        try:
            with conn:
                yield conn
        finally:
            conn.close()

    def _init_db(self):
        with self._connect() as db:
            db.executescript("""
                CREATE TABLE IF NOT EXISTS kb_sources (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    path TEXT NOT NULL UNIQUE,
                    added_at TEXT NOT NULL,
                    indexed_at TEXT DEFAULT '',
                    file_count INTEGER DEFAULT 0,
                    chunk_count INTEGER DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS kb_files (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    source_id TEXT NOT NULL,
                    rel_path TEXT NOT NULL,
                    mtime REAL NOT NULL,
                    size INTEGER NOT NULL,
                    sha TEXT NOT NULL,
                    UNIQUE(source_id, rel_path)
                );
                CREATE VIRTUAL TABLE IF NOT EXISTS kb_chunks USING fts5(
                    source_id UNINDEXED,
                    source_name UNINDEXED,
                    rel_path UNINDEXED,
                    chunk_index UNINDEXED,
                    content UNINDEXED,
                    tokens
                );
            """)

    def list_sources(self):
        with self._connect() as db:
            rows = db.execute('SELECT * FROM kb_sources ORDER BY added_at DESC').fetchall()
        return [dict(r) for r in rows]

    def add_source(self, folder_path, name=''):
        p = Path(str(folder_path or '').strip()).resolve()
        if not p.is_dir() or str(p).startswith('\\\\'):
            raise ValueError('请选择本机磁盘上存在的文件夹作为知识库目录。')
        label = (name or p.name or str(p))[:60]
        sid = f'kb_{uuid4().hex[:8]}'
        created_new = False
        with self.lock, self._connect() as db:
            existing = db.execute('SELECT id FROM kb_sources WHERE path=?', (str(p),)).fetchone()
            if existing:
                sid = existing['id']
            else:
                db.execute(
                    'INSERT INTO kb_sources (id, name, path, added_at) VALUES (?, ?, ?, ?)',
                    (sid, label, str(p), _now_iso()),
                )
                created_new = True
        try:
            stats = self.reindex(sid)
        except Exception:
            # 新建数据源首次建索引若意外失败，自动回滚已插入记录，避免残留空壳数据源
            if created_new:
                try:
                    self.remove_source(sid)
                except Exception:
                    pass
            raise
        return {'ok': True, 'source_id': sid, 'stats': stats, 'sources': self.list_sources()}

    def remove_source(self, source_id):
        with self.lock, self._connect() as db:
            db.execute('DELETE FROM kb_chunks WHERE source_id=?', (source_id,))
            db.execute('DELETE FROM kb_files WHERE source_id=?', (source_id,))
            db.execute('DELETE FROM kb_sources WHERE id=?', (source_id,))
        return {'ok': True, 'sources': self.list_sources()}

    def _read_file_text(self, path):
        ext = path.suffix.lower()
        size = path.stat().st_size
        if size <= 0 or size > 4_000_000:
            return ''
        if ext in KB_TEXT_EXTS:
            raw = path.read_bytes()[:260_000]
            if b'\x00' in raw[:1024]:
                return ''
            return raw.decode('utf-8-sig', errors='replace')
        if ext in KB_DOC_EXTS:
            try:
                extracted = extract_document_text(path.name, path.read_bytes())
                if isinstance(extracted, tuple):
                    return str(extracted[0] or '')
                return str(extracted or '')
            except (AttachmentError, OSError, ValueError):
                return ''
        return ''

    def reindex(self, source_id=''):
        """扫描知识库目录并做增量索引更新（仅重算变更或新增文件）。"""
        with self.lock:
            with self._connect() as db:
                if source_id:
                    sources = db.execute('SELECT * FROM kb_sources WHERE id=?', (source_id,)).fetchall()
                else:
                    sources = db.execute('SELECT * FROM kb_sources').fetchall()
            total_files = 0
            total_chunks = 0
            for src in sources:
                sid = src['id']
                sname = src['name']
                root = Path(src['path'])
                if not root.is_dir():
                    continue
                seen_rels = set()
                file_count = 0
                with self._connect() as db:
                    old_map = {
                        r['rel_path']: (r['mtime'], r['size'])
                        for r in db.execute('SELECT rel_path, mtime, size FROM kb_files WHERE source_id=?', (sid,)).fetchall()
                    }
                    for dirpath, dirnames, filenames in os.walk(root):
                        dirnames[:] = [d for d in dirnames if d not in KB_SKIP_DIRS and not d.startswith('.')]
                        for fn in filenames:
                            if file_count >= 400:
                                break
                            fp = Path(dirpath) / fn
                            ext = fp.suffix.lower()
                            if ext not in KB_TEXT_EXTS and ext not in KB_DOC_EXTS:
                                continue
                            try:
                                st = fp.stat()
                            except OSError:
                                continue
                            rel = str(fp.relative_to(root)).replace('\\', '/')
                            seen_rels.add(rel)
                            file_count += 1
                            prev = old_map.get(rel)
                            if prev and abs(prev[0] - st.st_mtime) < 0.01 and prev[1] == st.st_size:
                                continue
                            text = self._read_file_text(fp)
                            chunks = _chunk_text(text)
                            db.execute('DELETE FROM kb_chunks WHERE source_id=? AND rel_path=?', (sid, rel))
                            if chunks:
                                for idx, ch in enumerate(chunks):
                                    toks = _tokenize_for_fts(f'{rel} {ch}')
                                    if toks:
                                        db.execute(
                                            'INSERT INTO kb_chunks (source_id, source_name, rel_path, chunk_index, content, tokens) VALUES (?, ?, ?, ?, ?, ?)',
                                            (sid, sname, rel, idx, ch, toks),
                                        )
                            sha = hashlib.sha1(f'{st.st_mtime}:{st.st_size}'.encode()).hexdigest()[:12]
                            db.execute(
                                'INSERT OR REPLACE INTO kb_files (source_id, rel_path, mtime, size, sha) VALUES (?, ?, ?, ?, ?)',
                                (sid, rel, st.st_mtime, st.st_size, sha),
                            )
                        if file_count >= 400:
                            break
                    # 清理已删除文件
                    stale = set(old_map) - seen_rels
                    for rel in stale:
                        db.execute('DELETE FROM kb_chunks WHERE source_id=? AND rel_path=?', (sid, rel))
                        db.execute('DELETE FROM kb_files WHERE source_id=? AND rel_path=?', (sid, rel))
                    cc = db.execute('SELECT COUNT(*) FROM kb_chunks WHERE source_id=?', (sid,)).fetchone()[0]
                    fc = db.execute('SELECT COUNT(*) FROM kb_files WHERE source_id=?', (sid,)).fetchone()[0]
                    db.execute(
                        'UPDATE kb_sources SET indexed_at=?, file_count=?, chunk_count=? WHERE id=?',
                        (_now_iso(), fc, cc, sid),
                    )
                    total_files += fc
                    total_chunks += cc
            return {'files': total_files, 'chunks': total_chunks}

    def search(self, query, top_k=6):
        """使用 SQLite FTS5 BM25 检索本地知识库相关文档片段。"""
        q_tokens = _tokenize_for_fts(query or '').split()
        if not q_tokens:
            return []
        # 去重并限制检索词个数，避免超长 FTS5 表达式
        uniq = list(dict.fromkeys(q_tokens))[:14]
        fts_expr = ' OR '.join(f'"{t.replace(chr(34), "")}"' for t in uniq if t)
        if not fts_expr:
            return []
        lim = max(1, min(15, int(top_k or 6)))
        with self._connect() as db:
            try:
                rows = db.execute(
                    'SELECT source_name, rel_path, chunk_index, content, bm25(kb_chunks) AS score '
                    'FROM kb_chunks WHERE kb_chunks MATCH ? ORDER BY score LIMIT ?',
                    (fts_expr, lim),
                ).fetchall()
            except sqlite3.OperationalError:
                return []
        return [
            {
                'source': r['source_name'],
                'rel_path': r['rel_path'],
                'chunk_index': r['chunk_index'],
                'score': round(float(r['score']), 3),
                'content': r['content'],
            }
            for r in rows
        ]

    def format_search_hits(self, query, hits):
        if not hits:
            return f'本地知识库中未检索到与「{query}」相关的片段。'
        lines = [f'【本地知识库检索命中 {len(hits)} 条｜查询：{query}】']
        for i, h in enumerate(hits, 1):
            lines.append(f'### [{i}] {h["source"]} / {h["rel_path"]}（片段 #{h["chunk_index"] + 1}）\n{h["content"]}')
        return '\n\n'.join(lines)[:14000]
