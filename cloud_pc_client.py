"""统一云电脑客户端：复用 Windows DPAPI 加密凭据，让主页面全部 Bot 原生操控 7×24 云电脑。"""

from base64 import b64encode
import ctypes
import json
import os
from pathlib import Path
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

from machine import ToolError, atomic_write

if os.name == 'nt':
    from ctypes import wintypes

    class _DataBlob(ctypes.Structure):
        _fields_ = [('cbData', wintypes.DWORD), ('pbData', ctypes.POINTER(ctypes.c_ubyte))]


def _dpapi_unprotect(cipher: bytes) -> bytes:
    if os.name != 'nt':
        raise OSError('读取 DPAPI 加密凭据需要 Windows 系统。')
    if not cipher:
        return b''
    buf = (ctypes.c_ubyte * len(cipher)).from_buffer_copy(cipher)
    in_blob = _DataBlob(len(cipher), buf)
    out_blob = _DataBlob()
    crypt32 = ctypes.WinDLL('crypt32', use_last_error=True)
    kernel32 = ctypes.WinDLL('kernel32', use_last_error=True)
    crypt32.CryptUnprotectData.argtypes = (
        ctypes.POINTER(_DataBlob), ctypes.c_void_p, ctypes.c_void_p,
        ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(_DataBlob),
    )
    crypt32.CryptUnprotectData.restype = wintypes.BOOL
    kernel32.LocalFree.argtypes = (ctypes.c_void_p,)
    if not crypt32.CryptUnprotectData(ctypes.byref(in_blob), None, None, None, None, 1, ctypes.byref(out_blob)):
        raise OSError('Windows DPAPI 解密云电脑凭据失败。')
    try:
        return ctypes.string_at(out_blob.pbData, out_blob.cbData)
    finally:
        kernel32.LocalFree(out_blob.pbData)


def _dpapi_protect(plain: bytes) -> bytes:
    if os.name != 'nt':
        raise OSError('保存 DPAPI 加密凭据需要 Windows 系统。')
    buf = (ctypes.c_ubyte * len(plain)).from_buffer_copy(plain)
    in_blob = _DataBlob(len(plain), buf)
    out_blob = _DataBlob()
    crypt32 = ctypes.WinDLL('crypt32', use_last_error=True)
    kernel32 = ctypes.WinDLL('kernel32', use_last_error=True)
    crypt32.CryptProtectData.argtypes = (
        ctypes.POINTER(_DataBlob), ctypes.c_wchar_p, ctypes.c_void_p,
        ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(_DataBlob),
    )
    crypt32.CryptProtectData.restype = wintypes.BOOL
    kernel32.LocalFree.argtypes = (ctypes.c_void_p,)
    if not crypt32.CryptProtectData(ctypes.byref(in_blob), 'StarBotCloudPC', None, None, None, 1, ctypes.byref(out_blob)):
        raise OSError('Windows DPAPI 加密云电脑凭据失败。')
    try:
        return ctypes.string_at(out_blob.pbData, out_blob.cbData)
    finally:
        kernel32.LocalFree(out_blob.pbData)


CLOUD_PC_TOOL_NAMES = (
    'cloud_pc_screen',
    'cloud_pc_action',
    'cloud_pc_open_url',
    'cloud_pc_launch_app',
    'cloud_pc_run_task',
)


def cloud_pc_mcp_tool_schemas() -> list[dict]:
    """返回供本地 MCP 桥（Antigravity ACP）暴露的 5 个云电脑原生工具定义。"""
    return [
        {
            'name': 'cloud_pc_screen',
            'description': '截取用户的 7×24 云电脑（Windows 远程桌面）实时画面，返回当前活动窗口标题、全部已打开窗口列表与屏幕分辨率。操作云电脑前请先调用此工具查看当前画面。',
            'inputSchema': {
                'type': 'object',
                'properties': {
                    'fresh': {'type': 'boolean', 'description': '是否强制触发云电脑立即重新截一帧最新画面（默认 true）'},
                },
            },
        },
        {
            'name': 'cloud_pc_action',
            'description': '在用户的 7×24 云电脑桌面上执行鼠标点击、双击、右键、拖拽、滚轮、键盘输入（含中文）、快捷键或窗口聚焦。坐标采用 0..1000 归一化坐标（0=左/顶，1000=右/底）。',
            'inputSchema': {
                'type': 'object',
                'properties': {
                    'action': {
                        'type': 'string',
                        'enum': ['click', 'double_click', 'right_click', 'move', 'drag', 'scroll', 'type', 'hotkey', 'focus_window'],
                        'description': '操作类型',
                    },
                    'x': {'type': 'integer', 'minimum': 0, 'maximum': 1000, 'description': '归一化 X 坐标（0-1000）'},
                    'y': {'type': 'integer', 'minimum': 0, 'maximum': 1000, 'description': '归一化 Y 坐标（0-1000）'},
                    'from_x': {'type': 'integer', 'minimum': 0, 'maximum': 1000, 'description': 'drag 起点 X'},
                    'from_y': {'type': 'integer', 'minimum': 0, 'maximum': 1000, 'description': 'drag 起点 Y'},
                    'to_x': {'type': 'integer', 'minimum': 0, 'maximum': 1000, 'description': 'drag 终点 X'},
                    'to_y': {'type': 'integer', 'minimum': 0, 'maximum': 1000, 'description': 'drag 终点 Y'},
                    'delta': {'type': 'integer', 'description': 'scroll 滚轮格数（负数向下，正数向上，如 -4）'},
                    'text': {'type': 'string', 'description': 'type 要输入的文本（支持中文）'},
                    'press_enter': {'type': 'boolean', 'description': 'type 输入后是否自动按回车'},
                    'keys': {'type': 'string', 'description': 'hotkey 组合键，如 ctrl+l、alt+f4、enter、win+r'},
                    'title': {'type': 'string', 'description': 'focus_window 目标窗口标题关键字'},
                },
                'required': ['action'],
            },
        },
        {
            'name': 'cloud_pc_open_url',
            'description': '在云电脑的浏览器中打开指定网页并自动将浏览器窗口置前，适合后台查动态网页、交互操作或保持登录态浏览（绝不打扰用户本机桌面）。',
            'inputSchema': {
                'type': 'object',
                'properties': {
                    'url': {'type': 'string', 'description': '要打开的 https:// 或 http:// 网址'},
                },
                'required': ['url'],
            },
        },
        {
            'name': 'cloud_pc_launch_app',
            'description': '在云电脑上启动指定桌面应用（如 chrome、edge、notepad、explorer、powershell 等）。',
            'inputSchema': {
                'type': 'object',
                'properties': {
                    'app': {'type': 'string', 'description': '应用名称或路径'},
                    'args': {'type': 'string', 'description': '可选启动参数'},
                },
                'required': ['app'],
            },
        },
        {
            'name': 'cloud_pc_run_task',
            'description': '在云电脑上直接委派执行需要云端文件系统、命令行或云端 OpenCode 协同完成的任务，并等待取回执行结果。',
            'inputSchema': {
                'type': 'object',
                'properties': {
                    'prompt': {'type': 'string', 'description': '清晰完整的任务指令（如检查云端磁盘/内存、读写云端文件、运行脚本或检索信息）'},
                    'role_id': {'type': 'string', 'description': '可选云端角色 ID（默认 lead）'},
                },
                'required': ['prompt'],
            },
        },
    ]


def cloud_pc_openai_tool_schemas() -> list[dict]:
    """返回 OpenAI function-calling 格式的 5 个云电脑工具定义（供全部 API/本地模型 Bot 原生使用）。"""
    out = []
    for item in cloud_pc_mcp_tool_schemas():
        out.append({
            'type': 'function',
            'function': {
                'name': item['name'],
                'description': item['description'],
                'parameters': item['inputSchema'],
            },
        })
    return out


class CloudPcClient:
    """线程安全的云电脑中转客户端（共享桌面端 DPAPI 加密配置与自动启用偏好）。"""

    def __init__(self, data_dir):
        self.data_dir = Path(data_dir)
        self.prefs_path = self.data_dir / 'cloud-pc-prefs.json'
        self.lock = threading.Lock()
        self._status_cache: tuple[float, dict] = (0.0, {})

    def _candidate_dpapi_paths(self) -> list[Path]:
        paths = [self.data_dir / 'credentials' / 'cloud-pc.dpapi']
        local_app = os.environ.get('LOCALAPPDATA', '').strip()
        if local_app:
            try:
                base_local = Path(local_app).resolve()
                cur_dir = self.data_dir.resolve()
                in_standard_appdata = (
                    cur_dir.parent == base_local
                    and cur_dir.name in ('Agy Workbench', 'StarryCompanion')
                )
            except OSError:
                in_standard_appdata = False
            if in_standard_appdata:
                for folder in ('Agy Workbench', 'StarryCompanion'):
                    p = base_local / folder / 'credentials' / 'cloud-pc.dpapi'
                    if p not in paths:
                        paths.append(p)
        return paths

    def load_credentials(self) -> tuple[str, str]:
        """返回 (relay_url, token)，若未配置则返回 ('', '')。绝不向日志打印 token。"""
        # 支持单元测试通过环境变量或同目录测试 JSON 注入
        env_url = os.environ.get('STARBOT_TEST_CLOUD_PC_URL', '').strip().rstrip('/')
        env_tok = os.environ.get('STARBOT_TEST_CLOUD_PC_TOKEN', '').strip()
        if env_url and env_tok:
            return env_url, env_tok

        for p in self._candidate_dpapi_paths():
            if not p.is_file():
                continue
            try:
                raw_bytes = p.read_bytes()
                if not raw_bytes:
                    continue
                if raw_bytes.lstrip().startswith(b'{'):
                    plain = raw_bytes
                else:
                    plain = _dpapi_unprotect(raw_bytes)
                obj = json.loads(plain.decode('utf-8-sig'))
                url = str(obj.get('relay_url') or '').strip().rstrip('/')
                tok = str(obj.get('token') or '').strip()
                if url and tok:
                    return url, tok
            except Exception:
                continue
        return '', ''

    def read_prefs(self) -> dict:
        prefs = {'auto_use_cloud_pc': True}
        try:
            if self.prefs_path.is_file():
                raw = json.loads(self.prefs_path.read_text(encoding='utf-8-sig'))
                if isinstance(raw, dict) and isinstance(raw.get('auto_use_cloud_pc'), bool):
                    prefs['auto_use_cloud_pc'] = raw['auto_use_cloud_pc']
        except (OSError, ValueError):
            pass
        return prefs

    def update_prefs(self, patch: dict) -> dict:
        if not isinstance(patch, dict):
            raise ValueError('云电脑配置参数无效。')
        with self.lock:
            prefs = self.read_prefs()
            if 'auto_use_cloud_pc' in patch and isinstance(patch['auto_use_cloud_pc'], bool):
                prefs['auto_use_cloud_pc'] = patch['auto_use_cloud_pc']
            self.prefs_path.parent.mkdir(parents=True, exist_ok=True)
            atomic_write(self.prefs_path, json.dumps(prefs, ensure_ascii=False, indent=2) + '\n', True)
            self._status_cache = (0.0, {})
        return self.public_status(check_online=False)

    def is_available(self) -> bool:
        url, tok = self.load_credentials()
        return bool(url and tok)

    def auto_enabled(self) -> bool:
        return self.is_available() and bool(self.read_prefs().get('auto_use_cloud_pc', True))

    def _request_raw(self, method: str, path: str, payload: dict | None = None, timeout: float = 12.0) -> tuple[bytes, str]:
        url, tok = self.load_credentials()
        if not url or not tok:
            raise ToolError('尚未连接云电脑：请点击右上角「云电脑」或前往「设置中心 → 云端与手机」完成连接配置。')
        if not url.startswith(('https://', 'http://127.0.0.1', 'http://localhost')):
            raise ToolError('云电脑工作站地址无效（仅支持 https:// 或本机测试地址）。')
        full_url = url + path
        headers = {'X-Device-Token': tok, 'User-Agent': 'StarBot-Desktop/2.0'}
        data = None
        if payload is not None:
            data = json.dumps(payload, ensure_ascii=False).encode('utf-8')
            headers['Content-Type'] = 'application/json'
        req = urllib.request.Request(full_url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                return resp.read(16_000_000), (resp.headers.get('Content-Type') or 'application/octet-stream')
        except urllib.error.HTTPError as exc:
            err_body = exc.read(1000).decode('utf-8', errors='replace')
            msg = ''
            try:
                msg = str(json.loads(err_body).get('error') or '')
            except ValueError:
                msg = err_body[:200]
            raise ToolError(f'云电脑接口返回错误（HTTP {exc.code}）：{msg or "请求被拒绝"}') from exc
        except OSError as exc:
            raise ToolError(f'无法连接云电脑中转服务：{exc}') from exc

    def _request_json(self, method: str, path: str, payload: dict | None = None, timeout: float = 12.0) -> dict:
        raw, _ = self._request_raw(method, path, payload=payload, timeout=timeout)
        if not raw.strip():
            return {}
        try:
            obj = json.loads(raw.decode('utf-8', errors='replace'))
            return obj if isinstance(obj, dict) else {'data': obj}
        except ValueError as exc:
            raise ToolError('云电脑接口返回了非 JSON 内容。') from exc

    def public_status(self, *, check_online: bool = False) -> dict:
        url, tok = self.load_credentials()
        prefs = self.read_prefs()
        configured = bool(url and tok)
        base = {
            'configured': configured,
            'relay_url': url if configured else '',
            'auto_use_cloud_pc': bool(prefs.get('auto_use_cloud_pc', True)),
            'online': False,
            'active_window': '',
            'windows': [],
            'screen_w': 0,
            'screen_h': 0,
        }
        if not configured:
            return base
        now = time.monotonic()
        with self.lock:
            cached_ts, cached_data = self._status_cache
            if (not check_online or (now - cached_ts) < 4.0) and cached_data:
                return {**base, **cached_data}
        if not check_online:
            return base
        try:
            st = self._request_json('GET', '/api/cloud-screen/state', timeout=4.5)
            extra = {
                'online': bool(st.get('pc_online', False)),
                'active_window': str(st.get('active_window') or ''),
                'windows': list(st.get('windows') or ())[:10],
                'screen_w': int(st.get('screen_w') or 0),
                'screen_h': int(st.get('screen_h') or 0),
            }
            with self.lock:
                self._status_cache = (time.monotonic(), extra)
            return {**base, **extra}
        except Exception:
            return base

    def build_prompt_block(self) -> str:
        """若云电脑已配置且开启「默认自动使用」，返回注入到主页面所有 Bot 的云电脑原生能力指引。"""
        if not self.auto_enabled():
            return ''
        st = self.public_status(check_online=False)
        online_note = '当前云电脑在线就绪' if st.get('online') else '云电脑已配置（调用工具时将自动连通）'
        win_note = f'，当前活动窗口：{st["active_window"]}' if st.get('active_window') else ''
        return (
            '\n\n【原生云电脑工作环境（与主界面一体化融合）】\n'
            f'- 你已直接接入用户的 7×24 Windows 云电脑（{online_note}{win_note}），无需让用户切换任何独立页面。\n'
            '- 你可以随时自主调用以下云电脑工具完成任务：`cloud_pc_screen`（看云桌面画面）、`cloud_pc_action`（云桌面点击/双击/右键/拖拽/滚轮/输入中文/快捷键/切窗口）、'
            '`cloud_pc_open_url`（云端浏览器打开网址）、`cloud_pc_launch_app`（启动云端软件）、`cloud_pc_run_task`（在云电脑上执行文件/脚本/OpenCode 深度任务）。\n'
            '- 默认协作原则：凡是用户提到「云电脑 / 服务器 / 远程桌面 / 帮我后台挂着打开网页或软件 / 不打扰我当前电脑操作桌面」，'
            '请直接自主调用 `cloud_pc_*` 工具在云电脑上完成；进行桌面点击前先用 `cloud_pc_screen` 确认坐标与界面状态。'
        )

    def capture_screen(self, *, fresh: bool = True) -> dict:
        st0 = self._request_json('GET', '/api/cloud-screen/state', timeout=8.0)
        if not st0.get('pc_online', False):
            raise ToolError('云电脑当前离线，请等待云端服务器上线后重试。')
        prev_seq = int(st0.get('seq') or 0)
        if fresh:
            try:
                self._request_json('POST', '/api/cloud-screen/input', {'action': 'capture'}, timeout=6.0)
            except ToolError:
                pass
            deadline = time.monotonic() + 2.4
            while time.monotonic() < deadline:
                time.sleep(0.32)
                st1 = self._request_json('GET', '/api/cloud-screen/state', timeout=6.0)
                if int(st1.get('seq') or 0) > prev_seq:
                    st0 = st1
                    break
        raw, ctype = self._request_raw('GET', f'/api/cloud-screen/frame?t={int(time.time() * 1000)}', timeout=10.0)
        if len(raw) < 120:
            raise ToolError('云电脑暂未上传画面帧，请稍后重试。')
        mime = 'image/png' if raw.startswith(b'\x89PNG') else ('image/jpeg' if 'jpeg' in ctype or raw[:2] == b'\xff\xd8' else 'image/jpeg')
        ext = '.png' if mime == 'image/png' else '.jpg'
        return {
            'bytes': raw,
            'mime': mime,
            'ext': ext,
            'b64': b64encode(raw).decode('ascii'),
            'active_window': str(st0.get('active_window') or ''),
            'windows': list(st0.get('windows') or ())[:10],
            'screen_w': int(st0.get('screen_w') or 0),
            'screen_h': int(st0.get('screen_h') or 0),
            'seq': int(st0.get('seq') or 0),
        }

    def send_action(self, args: dict) -> dict:
        if not isinstance(args, dict):
            raise ToolError('云电脑操作参数格式无效。')
        act = str(args.get('action') or '').strip().lower()
        allowed = {'click', 'double_click', 'right_click', 'move', 'drag', 'scroll', 'type', 'hotkey', 'open_url', 'focus_window', 'launch_app', 'capture'}
        if act not in allowed:
            raise ToolError(f'不支持的云电脑操作：{act}')
        cmd = {'action': act}
        for k in ('x', 'y', 'from_x', 'from_y', 'to_x', 'to_y', 'delta', 'clicks'):
            if args.get(k) is not None:
                cmd[k] = int(float(args[k]))
        for k in ('button', 'text', 'keys', 'url', 'title', 'app', 'args'):
            if args.get(k) is not None:
                cmd[k] = str(args[k])
        if 'press_enter' in args:
            cmd['press_enter'] = bool(args['press_enter'])
        self._request_json('POST', '/api/cloud-screen/input', cmd, timeout=8.0)
        # 等待云电脑端执行动作并回传最新画面与状态
        time.sleep(0.55 if act in ('open_url', 'launch_app') else 0.38)
        st = self._request_json('GET', '/api/cloud-screen/state', timeout=6.0)
        return {
            'ok': True,
            'action': act,
            'active_window': str(st.get('active_window') or ''),
            'windows': list(st.get('windows') or ())[:10],
        }

    def run_remote_task(self, prompt: str, *, role_id: str = 'lead', timeout: float = 90.0) -> str:
        clean_prompt = str(prompt or '').strip()
        if not clean_prompt:
            raise ToolError('cloud_pc_run_task 需要提供清晰的任务内容（prompt）。')
        rid = str(role_id or 'lead').strip() or 'lead'
        room = f'role:{rid}'
        sess_res = self._request_json('POST', '/api/sessions', {'action': 'new', 'room': room}, timeout=10.0)
        session = str(sess_res.get('session') or sess_res.get('id') or 'main')
        post_res = self._request_json('POST', '/api/runs', {
            'mode': 'chat',
            'room': room,
            'role': rid,
            'session': session,
            'epoch': 0,
            'runtime': 'configured',
            'local': False,
            'allow_cloud_tools': True,
            'allow_workspace_edits': False,
            'computer_use': False,
            'lead_routing': False,
            'prompt': clean_prompt[:4000],
        }, timeout=15.0)
        target_run_id = str(post_res.get('id') or '')
        deadline = time.monotonic() + max(15.0, min(180.0, float(timeout)))
        while time.monotonic() < deadline:
            time.sleep(1.1)
            q_url = f'/api/runs?room={urllib.parse.quote(room)}&session={urllib.parse.quote(session)}'
            data = self._request_json('GET', q_url, timeout=10.0)
            runs = data.get('runs') or []
            matched = next((r for r in runs if isinstance(r, dict) and (not target_run_id or r.get('id') == target_run_id)), None)
            if not matched:
                continue
            status = str(matched.get('status') or '')
            if status in ('done', 'partial'):
                text = str(matched.get('result') or '').strip()
                return text or '云电脑任务已执行完成（无额外文本输出）。'
            if status in ('failed', 'cancelled'):
                err = str(matched.get('error') or '云电脑执行中断').strip()
                raise ToolError(f'云电脑任务执行失败：{err}')
        raise ToolError('等待云电脑任务返回超时，你可以在右侧云电脑画面中继续查看实时进度。')

    def execute_tool(self, tool_name: str, args: dict) -> dict:
        """统一执行 5 个 cloud_pc_* 工具，返回 {'text': ..., 'image': {...}|None, 'activity': {...}}。"""
        args = args if isinstance(args, dict) else {}
        if tool_name == 'cloud_pc_screen':
            shot = self.capture_screen(fresh=bool(args.get('fresh', True)))
            wins = '、'.join(shot['windows'][:6]) if shot['windows'] else '（无可见窗口）'
            text = (
                f'已获取云电脑最新实时画面（分辨率 {shot["screen_w"]}×{shot["screen_h"]}）。\n'
                f'- 当前活动窗口：{shot["active_window"] or "桌面"}\n'
                f'- 打开窗口列表：{wins}'
            )
            return {
                'text': text,
                'image': shot,
                'activity': {'tool': tool_name, 'summary': f'查看云电脑画面（{shot["active_window"] or "桌面"}）'},
            }

        if tool_name == 'cloud_pc_action':
            res = self.send_action(args)
            act = res['action']
            detail = args.get('text') or args.get('keys') or args.get('title') or (
                f'({args.get("x")}, {args.get("y")})' if args.get('x') is not None else ''
            )
            text = f'已在云电脑执行操作 `{act}` {detail}。当前活动窗口：{res["active_window"] or "桌面"}。'
            return {
                'text': text,
                'image': None,
                'activity': {'tool': tool_name, 'summary': f'云电脑操作：{act} {str(detail)[:32]}'.strip()},
            }

        if tool_name == 'cloud_pc_open_url':
            url = str(args.get('url') or '').strip()
            if not url:
                raise ToolError('cloud_pc_open_url 需要提供网址 url。')
            res = self.send_action({'action': 'open_url', 'url': url})
            text = f'已在云电脑浏览器中打开网址：{url}\n当前活动窗口：{res["active_window"] or "浏览器"}'
            return {
                'text': text,
                'image': None,
                'activity': {'tool': tool_name, 'summary': f'云电脑打开网页：{url[:60]}'},
            }

        if tool_name == 'cloud_pc_launch_app':
            app_name = str(args.get('app') or '').strip()
            if not app_name:
                raise ToolError('cloud_pc_launch_app 需要提供应用名称 app。')
            res = self.send_action({'action': 'launch_app', 'app': app_name, 'args': str(args.get('args') or '')})
            text = f'已在云电脑启动应用：{app_name}。当前活动窗口：{res["active_window"] or "桌面"}。'
            return {
                'text': text,
                'image': None,
                'activity': {'tool': tool_name, 'summary': f'云电脑启动软件：{app_name}'},
            }

        if tool_name == 'cloud_pc_run_task':
            prompt = str(args.get('prompt') or '').strip()
            role_id = str(args.get('role_id') or 'lead').strip()
            out = self.run_remote_task(prompt, role_id=role_id)
            return {
                'text': f'【云电脑任务执行结果】\n{out}',
                'image': None,
                'activity': {'tool': tool_name, 'summary': f'云电脑执行任务：{prompt[:40]}'},
            }

        raise ToolError(f'未知云电脑工具：{tool_name}')
