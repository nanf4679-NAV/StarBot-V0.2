"""零第三方依赖的真实浏览器操控引擎（基于本机 Edge / Chrome DevTools Protocol WebSocket）。"""

import base64
import hashlib
import http.client
import json
import os
from pathlib import Path
import shutil
import socket
import struct
import subprocess
import threading
import time
from urllib.parse import urlsplit


BROWSER_CANDIDATES = (
    r'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe',
    r'C:\Program Files\Microsoft\Edge\Application\msedge.exe',
    r'C:\Program Files\Google\Chrome\Application\chrome.exe',
    r'C:\Program Files (x86)\Google\Chrome\Application\chrome.exe',
)

DOM_SNAPSHOT_JS = r"""
(() => {
  const MAX_EL = 85;
  const vh = window.innerHeight || 820;
  const nodes = Array.from(document.querySelectorAll(
    'a[href], button, input, textarea, select, [role="button"], [role="link"], [role="tab"], [role="textbox"], [contenteditable="true"]'
  ));
  const visibleFirst = [];
  const offscreen = [];
  for (const el of nodes) {
    const rect = el.getBoundingClientRect();
    if (rect.width < 4 || rect.height < 4) continue;
    const style = window.getComputedStyle(el);
    if (style.visibility === 'hidden' || style.display === 'none' || Number(style.opacity) === 0) continue;
    if (rect.bottom >= 0 && rect.top <= vh + 240) visibleFirst.push(el);
    else offscreen.push(el);
  }
  const ordered = visibleFirst.concat(offscreen);
  const elements = [];
  let idx = 0;
  for (const el of ordered) {
    if (elements.length >= MAX_EL) break;
    idx += 1;
    el.setAttribute('data-starry-idx', String(idx));
    const tag = el.tagName.toLowerCase();
    const label = (
      el.innerText || el.value || el.getAttribute('aria-label') ||
      el.getAttribute('placeholder') || el.getAttribute('title') || ''
    ).replace(/\s+/g, ' ').trim().slice(0, 80);
    elements.push({
      index: idx,
      tag,
      type: (el.getAttribute('type') || '').slice(0, 24),
      text: label,
      href: tag === 'a' ? (el.getAttribute('href') || '').slice(0, 140) : '',
    });
  }
  const bodyText = (document.body ? document.body.innerText : '')
    .replace(/\r/g, '')
    .replace(/\n{3,}/g, '\n\n')
    .trim()
    .slice(0, 8500);
  return {
    url: location.href,
    title: document.title || '',
    text: bodyText,
    elements,
  };
})()
"""


def find_system_browser():
    """查找本机已安装的 Microsoft Edge 或 Google Chrome 浏览器路径。"""
    for env_key in ('STARRY_BROWSER_EXE', 'CHROME_PATH', 'EDGE_PATH'):
        custom = os.environ.get(env_key, '').strip()
        if custom and Path(custom).is_file():
            return custom
    for p in BROWSER_CANDIDATES:
        if Path(p).is_file():
            return p
    for name in ('msedge', 'chrome', 'google-chrome', 'chromium'):
        hit = shutil.which(name)
        if hit:
            return hit
    return ''


def _validate_http_url(url):
    if not isinstance(url, str) or not url.strip():
        raise ValueError('请提供有效的 http:// 或 https:// 网址。')
    clean = url.strip()
    if '://' not in clean:
        clean = 'https://' + clean
    parts = urlsplit(clean)
    if parts.scheme not in ('http', 'https') or not parts.hostname:
        raise ValueError('浏览器工具仅支持访问 http:// 或 https:// 网页（已拦截本地文件或内部协议）。')
    return clean


class _MinimalWebSocket:
    """纯标准库 RFC 6455 客户端 WebSocket（仅用于连接本机 127.0.0.1 CDP 调试端口）。"""

    def __init__(self, ws_url, timeout=15):
        parts = urlsplit(ws_url)
        if parts.scheme != 'ws' or parts.hostname not in ('127.0.0.1', 'localhost'):
            raise ValueError('仅允许连接本机 CDP WebSocket 调试接口。')
        self.sock = socket.create_connection((parts.hostname, parts.port or 80), timeout=timeout)
        self.sock.settimeout(timeout)
        key = base64.b64encode(os.urandom(16)).decode('ascii')
        path = parts.path + (f'?{parts.query}' if parts.query else '')
        handshake = (
            f'GET {path or "/"} HTTP/1.1\r\n'
            f'Host: {parts.hostname}:{parts.port or 80}\r\n'
            'Upgrade: websocket\r\n'
            'Connection: Upgrade\r\n'
            f'Sec-WebSocket-Key: {key}\r\n'
            'Sec-WebSocket-Version: 13\r\n\r\n'
        ).encode('ascii')
        self.sock.sendall(handshake)
        buf = b''
        while b'\r\n\r\n' not in buf:
            chunk = self.sock.recv(4096)
            if not chunk:
                raise ConnectionError('CDP WebSocket 握手意外断开。')
            buf += chunk
            if len(buf) > 32768:
                raise ConnectionError('CDP 握手响应头过长。')
        header_raw, self._extra = buf.split(b'\r\n\r\n', 1)
        status_line = header_raw.splitlines()[0].decode('ascii', errors='replace')
        if '101' not in status_line:
            raise ConnectionError(f'CDP WebSocket 握手失败：{status_line}')
        # 校验 Sec-WebSocket-Accept
        expected = base64.b64encode(
            hashlib.sha1((key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').encode('ascii')).digest()
        ).decode('ascii')
        if expected.encode('ascii') not in header_raw:
            raise ConnectionError('CDP WebSocket Accept 校验失败。')

    def _read_exact(self, n):
        out = bytearray()
        if self._extra:
            take = min(n, len(self._extra))
            out.extend(self._extra[:take])
            self._extra = self._extra[take:]
        while len(out) < n:
            chunk = self.sock.recv(n - len(out))
            if not chunk:
                raise ConnectionError('CDP WebSocket 连接已关闭。')
            out.extend(chunk)
        return bytes(out)

    def send_text(self, text):
        payload = text.encode('utf-8')
        mask = os.urandom(4)
        length = len(payload)
        header = bytearray([0x81])  # FIN + text frame
        if length < 126:
            header.append(0x80 | length)
        elif length < 65536:
            header.append(0x80 | 126)
            header.extend(struct.pack('!H', length))
        else:
            header.append(0x80 | 127)
            header.extend(struct.pack('!Q', length))
        header.extend(mask)
        masked = bytes(b ^ mask[i & 3] for i, b in enumerate(payload))
        self.sock.sendall(bytes(header) + masked)

    def recv_text(self, timeout=15):
        self.sock.settimeout(timeout)
        fragments = []
        while True:
            b1, b2 = self._read_exact(2)
            fin = bool(b1 & 0x80)
            opcode = b1 & 0x0F
            masked = bool(b2 & 0x80)
            length = b2 & 0x7F
            if length == 126:
                length = struct.unpack('!H', self._read_exact(2))[0]
            elif length == 127:
                length = struct.unpack('!Q', self._read_exact(8))[0]
            mask = self._read_exact(4) if masked else None
            data = self._read_exact(length) if length else b''
            if mask:
                data = bytes(b ^ mask[i & 3] for i, b in enumerate(data))
            if opcode == 0x8:  # close
                raise ConnectionError('CDP 浏览器标签页已关闭。')
            if opcode == 0x9:  # ping -> pong
                self._send_pong(data)
                continue
            if opcode == 0xA:  # pong
                continue
            fragments.append(data)
            if fin:
                return b''.join(fragments).decode('utf-8', errors='replace')

    def _send_pong(self, payload):
        mask = os.urandom(4)
        length = len(payload)
        header = bytes([0x8A, 0x80 | min(length, 125)]) + mask
        masked = bytes(b ^ mask[i & 3] for i, b in enumerate(payload[:125]))
        self.sock.sendall(header + masked)

    def close(self):
        try:
            self.sock.close()
        except OSError:
            pass


class BrowserAgent:
    """持久化管理一个可控的真实 Edge / Chrome 实例，提供 DOM 级浏览、点击、填表与截图能力。"""

    def __init__(self, data_dir):
        self.profile_dir = Path(data_dir) / 'browser-profile'
        self.lock = threading.Lock()
        self.proc = None
        self.port = 0
        self.visible = False
        self.browser_exe = find_system_browser()
        self._ws = None
        self._ws_url = ''
        self._msg_id = 0
        self.last_url = ''
        self.last_title = ''

    def _pick_port(self):
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
            s.bind(('127.0.0.1', 0))
            return s.getsockname()[1]

    def _http_get_json(self, path, timeout=5):
        conn = http.client.HTTPConnection('127.0.0.1', self.port, timeout=timeout)
        try:
            conn.request('GET', path)
            resp = conn.getresponse()
            raw = resp.read(512_000).decode('utf-8', errors='replace')
            return json.loads(raw)
        finally:
            conn.close()

    def is_running(self):
        if self.port <= 0:
            return False
        if self.proc is not None and self.proc.poll() is not None:
            return False
        try:
            self._http_get_json('/json/version', timeout=1.5)
            return True
        except Exception:
            return False

    def status(self):
        with self.lock:
            running = self.is_running()
            exe = self.browser_exe or find_system_browser()
            self.browser_exe = exe
            return {
                'available': bool(exe),
                'browser_name': Path(exe).stem if exe else '',
                'browser_path': exe,
                'running': running,
                'visible': self.visible,
                'port': self.port if running else 0,
                'url': self.last_url if running else '',
                'title': self.last_title if running else '',
                'profile_dir': str(self.profile_dir),
            }

    def _close_unlocked(self):
        if self._ws:
            self._ws.close()
            self._ws = None
        if self.proc is not None:
            try:
                self.proc.terminate()
                self.proc.wait(timeout=3)
            except (OSError, subprocess.TimeoutExpired):
                try:
                    self.proc.kill()
                except OSError:
                    pass
            self.proc = None
        self.port = 0
        self.last_url = ''
        self.last_title = ''

    def _ensure_started(self, visible=False):
        if self.is_running():
            # 支持后台无头模式与前台可视窗口双向平滑切换
            if bool(visible) != self.visible:
                self._close_unlocked()
            else:
                if self._ws is None:
                    self._connect_page_ws()
                return
        else:
            # 进程已被用户手动关闭时清理残留句柄，确保无缝重启
            self._close_unlocked()
        exe = self.browser_exe or find_system_browser()
        if not exe:
            raise ValueError('本机未检测到 Microsoft Edge 或 Google Chrome，无法启动真实浏览器操控。')
        self.browser_exe = exe
        self.profile_dir.mkdir(parents=True, exist_ok=True)
        self.port = self._pick_port()
        self.visible = bool(visible)
        args = [
            exe,
            f'--remote-debugging-port={self.port}',
            f'--user-data-dir={self.profile_dir}',
            '--no-first-run',
            '--no-default-browser-check',
            '--disable-background-networking',
            '--disable-popup-blocking',
            '--window-size=1280,820',
        ]
        if not visible:
            args.append('--headless=new')
            args.append('--disable-gpu')
        args.append('about:blank')
        creationflags = getattr(subprocess, 'CREATE_NO_WINDOW', 0) if not visible else 0
        self.proc = subprocess.Popen(
            args,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            creationflags=creationflags,
        )
        deadline = time.monotonic() + 14.0
        while time.monotonic() < deadline:
            if self.proc.poll() is not None:
                raise ValueError('浏览器进程启动后提前退出，请确认未被安全软件拦截。')
            try:
                pages = self._http_get_json('/json/list', timeout=1.5)
                if isinstance(pages, list) and any(p.get('type') == 'page' for p in pages):
                    self._connect_page_ws()
                    return
            except Exception:
                time.sleep(0.2)
        raise ValueError('等待本机浏览器开放 CDP 调试端口超时。')

    def _connect_page_ws(self):
        if self._ws:
            self._ws.close()
            self._ws = None
        pages = self._http_get_json('/json/list', timeout=4)
        page = next((p for p in pages if p.get('type') == 'page' and p.get('webSocketDebuggerUrl')), None)
        if not page:
            # 新建一个标签页
            conn = http.client.HTTPConnection('127.0.0.1', self.port, timeout=4)
            try:
                conn.request('PUT', '/json/new?about:blank')
                page = json.loads(conn.getresponse().read(100_000).decode('utf-8', errors='replace'))
            finally:
                conn.close()
        ws_url = page.get('webSocketDebuggerUrl')
        if not ws_url:
            raise ValueError('未能获取浏览器标签页调试通道。')
        self._ws = _MinimalWebSocket(ws_url, timeout=18)
        self._ws_url = ws_url
        self._cdp_raw('Page.enable', {})
        self._cdp_raw('Runtime.enable', {})

    def _cdp_raw(self, method, params=None, timeout=18):
        self._msg_id += 1
        mid = self._msg_id
        self._ws.send_text(json.dumps({'id': mid, 'method': method, 'params': params or {}}))
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            rem = max(0.5, deadline - time.monotonic())
            pkt = json.loads(self._ws.recv_text(timeout=rem))
            # 自动关闭网页 alert/confirm/prompt 弹窗，避免 CDP 阻塞卡死
            if pkt.get('method') == 'Page.javascriptDialogOpening':
                try:
                    self._msg_id += 1
                    self._ws.send_text(json.dumps({
                        'id': self._msg_id,
                        'method': 'Page.handleJavaScriptDialog',
                        'params': {'accept': True},
                    }))
                except Exception:
                    pass
                continue
            if pkt.get('id') == mid:
                if 'error' in pkt:
                    raise ValueError(f'CDP {method} 错误：{pkt["error"].get("message", pkt["error"])}')
                return pkt.get('result') or {}
        raise TimeoutError(f'CDP {method} 执行超时。')

    def _cdp(self, method, params=None, timeout=18):
        try:
            return self._cdp_raw(method, params, timeout=timeout)
        except ConnectionError:
            self._ensure_started(visible=self.visible)
            return self._cdp_raw(method, params, timeout=timeout)

    def _eval(self, expr, timeout=15):
        res = self._cdp('Runtime.evaluate', {
            'expression': expr,
            'returnByValue': True,
            'awaitPromise': True,
        }, timeout=timeout)
        if 'exceptionDetails' in res:
            desc = res['exceptionDetails'].get('exception', {}).get('description') or res['exceptionDetails'].get('text', 'JS 执行异常')
            raise ValueError(str(desc)[:300])
        return (res.get('result') or {}).get('value')

    def _snapshot_unlocked(self):
        snap = self._eval(DOM_SNAPSHOT_JS) or {}
        self.last_url = str(snap.get('url') or self.last_url)
        self.last_title = str(snap.get('title') or self.last_title)
        return snap

    def format_snapshot(self, snap):
        lines = [
            f'网页标题：{snap.get("title") or "（无标题）"}',
            f'当前网址：{snap.get("url") or ""}',
        ]
        elems = snap.get('elements') or ()
        if elems:
            lines.append('\n可交互元素（可直接传编号给 browser_click / browser_type）：')
            for e in elems[:40]:
                tag = e.get('tag', '')
                typ = f'[{e["type"]}]' if e.get('type') else ''
                txt = e.get('text') or e.get('href') or '(无文字)'
                lines.append(f'  [{e["index"]}] <{tag}{typ}> {txt}')
        body = (snap.get('text') or '').strip()
        if body:
            lines.append('\n页面可见正文：\n' + body[:5500])
        return '\n'.join(lines)[:12000]

    def open_url(self, url, visible=False):
        clean = _validate_http_url(url)
        with self.lock:
            self._ensure_started(visible=visible)
            self._cdp('Page.navigate', {'url': clean}, timeout=20)
            # 等待页面 readyState 变成 interactive/complete
            deadline = time.monotonic() + 10.0
            while time.monotonic() < deadline:
                time.sleep(0.3)
                try:
                    ready = self._eval('document.readyState', timeout=4)
                    if ready == 'complete':
                        break
                except Exception:
                    pass
            time.sleep(0.3)
            snap = self._snapshot_unlocked()
            mode_tag = '前台可视窗口' if self.visible else '后台无头模式（不抢焦点）'
            return {'snapshot': snap, 'formatted': f'[{mode_tag}]\n' + self.format_snapshot(snap)}

    def snapshot(self):
        with self.lock:
            self._ensure_started(visible=self.visible)
            snap = self._snapshot_unlocked()
            return {'snapshot': snap, 'formatted': self.format_snapshot(snap)}

    def _resolve_selector_js(self, target):
        s = str(target or '').strip()
        if not s:
            raise ValueError('请提供元素编号（如 3）或 CSS 选择器。')
        if s.startswith('#'):
            num = s[1:]
            if num.isdigit():
                return f'document.querySelector(\'[data-starry-idx="{num}"]\')'
        if s.isdigit():
            return f'document.querySelector(\'[data-starry-idx="{s}"]\')'
        return f'document.querySelector({json.dumps(s)})'

    def click(self, target):
        with self.lock:
            self._ensure_started(visible=self.visible)
            sel_js = self._resolve_selector_js(target)
            pos = self._eval(f"""(() => {{
                const el = {sel_js};
                if (!el) return null;
                el.scrollIntoView({{block: 'center', inline: 'center'}});
                const r = el.getBoundingClientRect();
                el.focus && el.focus();
                return {{x: r.left + r.width / 2, y: r.top + r.height / 2, tag: el.tagName, text: (el.innerText || el.value || '').slice(0, 60)}};
            }})()""")
            if not pos:
                raise ValueError(f'页面中找不到目标元素：{target}（请先调用 browser_snapshot 获取最新编号）。')
            x, y = float(pos['x']), float(pos['y'])
            for evt in ('mousePressed', 'mouseReleased'):
                self._cdp('Input.dispatchMouseEvent', {
                    'type': evt, 'x': x, 'y': y, 'button': 'left', 'clickCount': 1,
                })
            time.sleep(0.55)
            # 若点击触发了整页跳转，稍候文档就绪再提取快照，避免上下文销毁报错
            for _ in range(8):
                try:
                    if self._eval('document.readyState', timeout=3) in ('interactive', 'complete'):
                        break
                except Exception:
                    pass
                time.sleep(0.25)
            snap = self._snapshot_unlocked()
            return {
                'clicked': pos,
                'snapshot': snap,
                'formatted': f'已点击元素 [{target}] <{pos["tag"]}> {pos["text"]}\n\n' + self.format_snapshot(snap),
            }

    def type_text(self, target, text, press_enter=False):
        with self.lock:
            self._ensure_started(visible=self.visible)
            sel_js = self._resolve_selector_js(target)
            val_js = json.dumps(str(text or ''))
            kind = self._eval(f"""(() => {{
                const el = {sel_js};
                if (!el) return 'missing';
                el.scrollIntoView({{block: 'center'}});
                el.focus();
                if (el.isContentEditable) {{
                    const range = document.createRange();
                    range.selectNodeContents(el);
                    const sel = window.getSelection();
                    sel.removeAllRanges();
                    sel.addRange(range);
                    return 'rich';
                }}
                const proto = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                const setter = Object.getOwnPropertyDescriptor(proto, 'value')?.set;
                if (setter && ('value' in el)) setter.call(el, {val_js});
                else if ('value' in el) el.value = {val_js};
                else el.textContent = {val_js};
                el.dispatchEvent(new Event('input', {{bubbles: true}}));
                el.dispatchEvent(new Event('change', {{bubbles: true}}));
                return 'input';
            }})()""")
            if kind == 'missing':
                raise ValueError(f'找不到可输入的目标元素：{target}')
            if kind == 'rich':
                self._cdp('Input.insertText', {'text': str(text or '')})
            if press_enter:
                for evt in ('keyDown', 'keyUp'):
                    self._cdp('Input.dispatchKeyEvent', {
                        'type': evt, 'key': 'Enter', 'code': 'Enter', 'windowsVirtualKeyCode': 13,
                    })
                time.sleep(0.8)
            else:
                time.sleep(0.25)
            snap = self._snapshot_unlocked()
            return {
                'snapshot': snap,
                'formatted': f'已在元素 [{target}] 输入文本{"并按回车" if press_enter else ""}。\n\n' + self.format_snapshot(snap),
            }

    def scroll(self, direction='down', pixels=650):
        dy = abs(int(pixels or 650))
        if str(direction).lower() == 'up':
            dy = -dy
        with self.lock:
            self._ensure_started(visible=self.visible)
            self._eval(f'window.scrollBy(0, {dy})')
            time.sleep(0.3)
            snap = self._snapshot_unlocked()
            return {'snapshot': snap, 'formatted': self.format_snapshot(snap)}

    def eval_js(self, expression):
        if not isinstance(expression, str) or not expression.strip() or len(expression) > 4000:
            raise ValueError('请提供 1–4000 字符的 JavaScript 表达式。')
        with self.lock:
            self._ensure_started(visible=self.visible)
            val = self._eval(expression, timeout=12)
            return json.dumps(val, ensure_ascii=False, indent=2)[:10000] if not isinstance(val, str) else val[:10000]

    def screenshot_png(self):
        with self.lock:
            self._ensure_started(visible=self.visible)
            res = self._cdp('Page.captureScreenshot', {'format': 'png'}, timeout=15)
            b64 = res.get('data') or ''
            return base64.b64decode(b64) if b64 else b''

    def list_tabs(self):
        with self.lock:
            if not self.is_running():
                return {'tabs': [], 'formatted': '后台浏览器当前未启动。'}
            pages = [p for p in self._http_get_json('/json/list', timeout=4) if p.get('type') == 'page']
            tabs = []
            lines = [f'共打开 {len(pages)} 个标签页（{"前台窗口" if self.visible else "后台无头"}）：']
            for i, p in enumerate(pages, 1):
                active = p.get('webSocketDebuggerUrl') == self._ws_url
                t = {'index': i, 'id': p.get('id', ''), 'title': p.get('title', ''), 'url': p.get('url', ''), 'active': active}
                tabs.append(t)
                mark = ' [当前]' if active else ''
                lines.append(f'  [{i}]{mark} {t["title"] or "(无标题)"} — {t["url"]}')
            return {'tabs': tabs, 'formatted': '\n'.join(lines)}

    def switch_tab(self, target):
        with self.lock:
            if not self.is_running():
                raise ValueError('后台浏览器尚未启动。')
            pages = [p for p in self._http_get_json('/json/list', timeout=4) if p.get('type') == 'page' and p.get('webSocketDebuggerUrl')]
            if not pages:
                raise ValueError('当前没有可切换的标签页。')
            chosen = None
            s = str(target or '').strip()
            if s.isdigit():
                idx = int(s) - 1
                if 0 <= idx < len(pages):
                    chosen = pages[idx]
            else:
                for p in pages:
                    if p.get('id') == s or s.lower() in (p.get('title', '') + ' ' + p.get('url', '')).lower():
                        chosen = p
                        break
            if not chosen:
                raise ValueError(f'找不到目标标签页：{target}')
            if self._ws:
                self._ws.close()
            self._ws = _MinimalWebSocket(chosen['webSocketDebuggerUrl'], timeout=18)
            self._ws_url = chosen['webSocketDebuggerUrl']
            self._cdp_raw('Page.enable', {})
            self._cdp_raw('Runtime.enable', {})
            snap = self._snapshot_unlocked()
            return {'snapshot': snap, 'formatted': f'已切换至标签页：{chosen.get("title") or chosen.get("url")}\n\n' + self.format_snapshot(snap)}

    def go_back(self):
        with self.lock:
            self._ensure_started(visible=self.visible)
            self._eval('window.history.back()')
            time.sleep(0.7)
            snap = self._snapshot_unlocked()
            return {'snapshot': snap, 'formatted': '已返回上一页。\n\n' + self.format_snapshot(snap)}

    def wait_for(self, selector='', text='', timeout_s=8.0):
        wait_limit = max(0.5, min(20.0, float(timeout_s or 8.0)))
        sel = str(selector or '').strip()
        txt = str(text or '').strip()
        with self.lock:
            self._ensure_started(visible=self.visible)
            deadline = time.monotonic() + wait_limit
            matched = False
            while time.monotonic() < deadline:
                if sel:
                    found = self._eval(f'Boolean(document.querySelector({json.dumps(sel)}))', timeout=4)
                    if found:
                        matched = True
                        break
                elif txt:
                    found = self._eval(f'Boolean(document.body && document.body.innerText.includes({json.dumps(txt)}))', timeout=4)
                    if found:
                        matched = True
                        break
                else:
                    time.sleep(min(wait_limit, 2.0))
                    matched = True
                    break
                time.sleep(0.35)
            snap = self._snapshot_unlocked()
            prefix = '等待条件已满足。\n\n' if matched else f'等待 {wait_limit:.1f} 秒后仍未检测到目标元素/文字，返回当前页面状态：\n\n'
            return {'matched': matched, 'snapshot': snap, 'formatted': prefix + self.format_snapshot(snap)}

    def close(self):
        with self.lock:
            self._close_unlocked()
        return {'ok': True}
