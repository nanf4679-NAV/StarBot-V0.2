"""端到端验证本机 OpenCode Serve 适配器与星穹中转截屏产物同步。"""

import base64
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import sys
import tempfile
import threading
import unittest

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

import engine
import providers
import relay_server
import relay_sync


class _MockOpenCodeHandler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        return

    def _check_auth(self):
        expected = 'Basic ' + base64.b64encode(b'opencode:test-local-pw-999').decode('ascii')
        return self.headers.get('Authorization') == expected

    def _json(self, code, obj):
        raw = json.dumps(obj, ensure_ascii=False).encode('utf-8')
        self.send_response(code)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def do_POST(self):
        if not self._check_auth():
            return self._json(401, {'error': 'unauthorized'})
        size = int(self.headers.get('Content-Length', '0'))
        body = json.loads(self.rfile.read(size) or b'{}')
        if self.path == '/api/session':
            sid = f'ses_mock_{len(self.server.sessions) + 1}'
            self.server.sessions[sid] = []
            return self._json(200, {'id': sid})
        if self.path.startswith('/api/session/') and self.path.endswith('/prompt'):
            sid = self.path.split('/')[3]
            text = body.get('text', '')
            msgs = self.server.sessions.setdefault(sid, [])
            turn = len(msgs) // 3 + 1
            msgs.insert(0, {'id': f'm_u_{turn}', 'type': 'user', 'text': text})
            msgs.insert(0, {
                'id': f'm_a_{turn}',
                'type': 'assistant',
                'finish': 'stop',
                'time': {'created': 1, 'completed': 2},
                'model': {'modelID': 'deepseek-v4.1-flash'},
                'tokens': {'input': 10, 'output': 20},
                'content': [
                    {'type': 'reasoning', 'text': '正在检查服务器状态'},
                    {'type': 'text', 'text': f'收到：{text[-20:]}'},
                ],
            })
            msgs.insert(0, {'id': f'm_i_{turn}', 'type': 'idle', 'outcome': 'ok'})
            return self._json(200, {'ok': True})
        return self._json(404, {'error': 'not found'})

    def do_GET(self):
        if not self._check_auth():
            return self._json(401, {'error': 'unauthorized'})
        if self.path.startswith('/api/session/') and self.path.endswith('/message'):
            sid = self.path.split('/')[3]
            if sid not in self.server.sessions:
                return self._json(404, {'error': 'missing'})
            return self._json(200, {'data': self.server.sessions[sid]})
        return self._json(404, {'error': 'not found'})


class OpenCodeServeAndRelayArtifactsTests(unittest.TestCase):
    def test_opencode_serve_chat_and_session_reuse(self):
        srv = ThreadingHTTPServer(('127.0.0.1', 0), _MockOpenCodeHandler)
        srv.sessions = {}
        t = threading.Thread(target=srv.serve_forever, daemon=True)
        t.start()
        try:
            with tempfile.TemporaryDirectory() as td:
                log_file = Path(td) / 'oc-serve.log'
                log_file.write_text('server listening on http://127.0.0.1:4096\npassword: test-local-pw-999\n', encoding='utf-8')
                old_log = os.environ.get('AGY_OPENCODE_SERVE_LOG')
                old_pw = os.environ.pop('OPENCODE_SERVE_PASSWORD', None)
                os.environ['AGY_OPENCODE_SERVE_LOG'] = str(log_file)
                try:
                    providers.close_opencode_serve_sessions()
                    replies, thoughts = [], []
                    role = engine.Role(
                        id='lead', name='总管', description='d', system='你是云电脑助手',
                        provider='opencode_serve', model='opencode-go/deepseek-v4.1-flash',
                        endpoint=f'http://127.0.0.1:{srv.server_port}', session_id='sess-oc-1',
                        stream_reply=replies.append, stream_thought=thoughts.append,
                    )
                    ans1 = providers.opencode_serve_chat(role, [
                        {'role': 'system', 'content': '你是云电脑助手'},
                        {'role': 'user', 'content': '你好 OpenCode'},
                    ])
                    ans2 = providers.opencode_serve_chat(role, [
                        {'role': 'system', 'content': '你是云电脑助手'},
                        {'role': 'user', 'content': '第二轮继续'},
                    ])
                    self.assertIn('你好 OpenCode', ans1)
                    self.assertIn('第二轮继续', ans2)
                    self.assertEqual(len(srv.sessions), 1)  # 同会话复用
                    self.assertIn('正在检查服务器状态', ''.join(thoughts))
                finally:
                    if old_log is None:
                        os.environ.pop('AGY_OPENCODE_SERVE_LOG', None)
                    else:
                        os.environ['AGY_OPENCODE_SERVE_LOG'] = old_log
                    if old_pw is not None:
                        os.environ['OPENCODE_SERVE_PASSWORD'] = old_pw
        finally:
            srv.shutdown()
            srv.server_close()

    def test_relay_artifact_sync_and_live_forward(self):
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            srv = relay_server.create_relay_server(td_path / 'relay', host='127.0.0.1', port=0, allow_loopback_api=True)
            t = threading.Thread(target=srv.serve_forever, daemon=True)
            t.start()
            try:
                pc_dir = td_path / 'pc'
                pc_store = engine.Store(pc_dir / 'wb.sqlite3')
                roles = engine.read_roles(ROOT / 'roles.json')
                wb = engine.Workbench(pc_store, roles, artifact_root=pc_dir / 'artifacts')
                rid = pc_store.create('chat', '/screen', 'configured', False, ['lead'], None, False, 'role:lead', 'main', 0, '', status='done', execution_host='desktop', execution_label='7×24 云电脑')
                pc_store.finish(rid, 'done', result='截屏成功', execution_host='desktop', execution_label='7×24 云电脑')
                fake_png = b'\x89PNG\r\n\x1a\n' + b'\x00' * 32
                wb.artifacts(rid).write_bytes('server-screen.png', fake_png)

                sync = relay_sync.RelaySync(wb, pc_dir, allow_http=True)
                sync.control('connect', {
                    'server_url': f'http://127.0.0.1:{srv.server_port}',
                    'sync_token': srv.relay.auth['sync_token'],
                })
                sync.sync_once()
                # 验证中转服务器已收到 server-screen.png 产物
                names = srv.relay.workbench.artifacts(rid).names()
                self.assertIn('server-screen.png', names)
                prev = srv.relay.workbench.artifacts(rid).preview('server-screen.png')
                self.assertEqual(base64.b64decode(prev['base64']), fake_png)
                sync.close()
            finally:
                srv.shutdown()
                srv.server_close()

    def test_grok_bot_live_screen_takeover_and_routines_sync(self):
        import urllib.request
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            srv = relay_server.create_relay_server(td_path / 'relay', host='127.0.0.1', port=0, allow_loopback_api=True)
            t = threading.Thread(target=srv.serve_forever, daemon=True)
            t.start()
            try:
                pc_dir = td_path / 'pc'
                pc_store = engine.Store(pc_dir / 'wb.sqlite3')
                roles = engine.read_roles(ROOT / 'roles.json')
                wb = engine.Workbench(pc_store, roles, artifact_root=pc_dir / 'artifacts')
                executed = []
                wb.execute_remote_input = lambda cmd: (executed.append(cmd), 'ok')[1]
                sync = relay_sync.RelaySync(wb, pc_dir, allow_http=True)
                base = f'http://127.0.0.1:{srv.server_port}'
                tab_tok = srv.relay.auth['tablet_token']
                sync.control('connect', {
                    'server_url': base,
                    'sync_token': srv.relay.auth['sync_token'],
                })

                def req_json(method, path, body=None):
                    data = json.dumps(body).encode('utf-8') if body is not None else None
                    hdr = {'X-Device-Token': tab_tok, 'Accept': 'application/json'}
                    if data is not None:
                        hdr['Content-Type'] = 'application/json'
                    req = urllib.request.Request(base + path, data=data, headers=hdr, method=method)
                    with urllib.request.urlopen(req, timeout=8) as r:
                        return r.status, json.loads(r.read().decode('utf-8'))

                # 1. 客户端查看云电脑状态 -> 触发 PC 推帧，并排队一次远程点击输入
                st, state = req_json('GET', '/api/cloud-screen/state')
                self.assertEqual(st, 200)
                self.assertTrue(state['pc_online'])
                req_json('POST', '/api/cloud-screen/input', {'action': 'click', 'x': 320, 'y': 240})

                # 2. Bot 发起人工接管等待 -> 客户端点击交还控制权 -> 立即唤醒
                tk_out = {}
                def run_tk():
                    tk_out['res'] = wb.request_takeover('a' * 32, '需要扫码登录', None, lambda *_: None, 'lead', [0], timeout=10)
                th = threading.Thread(target=run_tk, daemon=True)
                th.start()
                import time as _t
                _t.sleep(0.15)
                self.assertTrue(wb.get_takeover_state()['requested_by_bot'])
                req_json('POST', '/api/cloud-screen/takeover', {'action': 'release', 'note': '已扫码登录'})
                sync._screen_step()
                th.join(timeout=3.0)
                self.assertFalse(th.is_alive())
                self.assertIn('已扫码登录', tk_out.get('res', ''))
                self.assertTrue(any(c.get('action') == 'click' and c.get('x') == 320 for c in executed))

                # 3. 客户端通过中转创建 7x24 定时任务（Routine）并同步回列表
                st_r, res_r = req_json('POST', '/api/automations', {
                    'action': 'upsert',
                    'job': {'name': '每日早报巡检', 'trigger_type': 'daily', 'time_hhmm': '08:30', 'prompt': '汇总今日要闻'},
                })
                self.assertEqual(st_r, 200)
                self.assertTrue(any(j.get('name') == '每日早报巡检' for j in res_r.get('jobs') or []))
                sync.close()
            finally:
                srv.shutdown()
                srv.server_close()


if __name__ == '__main__':
    unittest.main()
