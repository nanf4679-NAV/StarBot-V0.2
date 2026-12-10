"""真流式吐字（SSE / NDJSON）与全局聊天记录关键词搜索测试。"""

import http.client
from http.server import BaseHTTPRequestHandler, HTTPServer
import io
import json
from pathlib import Path
import tempfile
import threading
import time
import unittest

import app as web_app
import connectors
from engine import Role, read_roles
import providers


class FakeByteStream(io.BytesIO):
    pass


class StreamingAndSearchTests(unittest.TestCase):
    def test_openai_and_grok_sse_stream_consumption(self):
        openai_sse = (
            b'data: {"id":"1","model":"deepseek-v4","choices":[{"delta":{"content":"\xe4\xbd\xa0\xe5\xa5\xbd"}}]}\n\n'
            b'data: {"id":"1","choices":[{"delta":{"content":"\xef\xbc\x8c\xe6\x98\x9f\xe7\xa9\xb9\xe5\xb0\x8f\xe4\xbc\xb4\xef\xbc\x81"}}]}\n\n'
            b'data: {"id":"1","model":"deepseek-v4","choices":[],"usage":{"prompt_tokens":12,"completion_tokens":8}}\n\n'
            b'data: [DONE]\n\n'
        )
        got = []
        full = connectors._consume_sse_stream(FakeByteStream(openai_sse), grok=False, on_delta=got.append)
        self.assertEqual(full, '你好，星穹小伴！')
        self.assertEqual(got, ['你好', '，星穹小伴！'])

        grok_sse = (
            b'event: response.output_text.delta\n'
            b'data: {"type":"response.output_text.delta","delta":"\xe6\x98\x9f\xe5\x85\x89"}\n\n'
            b'data: {"type":"response.output_text.delta","delta":"\xe5\x87\xba\xe5\x8f\x91"}\n\n'
            b'data: {"type":"response.completed","response":{"model":"grok-4.7","usage":{"input_tokens":5,"output_tokens":4}}}\n\n'
        )
        got2 = []
        full2 = connectors._consume_sse_stream(FakeByteStream(grok_sse), grok=True, on_delta=got2.append)
        self.assertEqual(full2, '星光出发')
        self.assertEqual(got2, ['星光', '出发'])

    def test_local_chat_streaming_ollama_and_llamacpp(self):
        class LocalMock(BaseHTTPRequestHandler):
            def log_message(self, *args):
                return

            def do_POST(self):
                length = int(self.headers.get('Content-Length', '0'))
                req = json.loads(self.rfile.read(length))
                if self.path == '/api/show':
                    body = json.dumps({'model': req['model']}).encode()
                    self.send_response(200)
                    self.send_header('Content-Type', 'application/json')
                    self.send_header('Content-Length', str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                    return
                if self.path == '/api/chat':
                    self.send_response(200)
                    self.send_header('Content-Type', 'application/x-ndjson')
                    self.end_headers()
                    for chunk in (
                        {'model': 'qwen3', 'message': {'content': '本地'}, 'done': False},
                        {'model': 'qwen3', 'message': {'content': '秒回！'}, 'done': False},
                        {'model': 'qwen3', 'message': {'content': ''}, 'done': True, 'prompt_eval_count': 10, 'eval_count': 6},
                    ):
                        self.wfile.write((json.dumps(chunk, ensure_ascii=False) + '\n').encode('utf-8'))
                        self.wfile.flush()
                    return
                if self.path == '/v1/chat/completions':
                    self.send_response(200)
                    self.send_header('Content-Type', 'text/event-stream')
                    self.end_headers()
                    for text in ('第一段', ' + 第二段'):
                        line = 'data: ' + json.dumps({'choices': [{'delta': {'content': text}}]}, ensure_ascii=False) + '\n\n'
                        self.wfile.write(line.encode('utf-8'))
                        self.wfile.flush()
                    self.wfile.write(b'data: [DONE]\n\n')
                    return

        srv = HTTPServer(('127.0.0.1', 0), LocalMock)
        port = srv.server_port
        t = threading.Thread(target=srv.serve_forever, daemon=True)
        t.start()
        try:
            ol_chunks = []
            ol_role = Role(id='r1', name='测试', description='', system='', provider='ollama',
                           model='qwen3:8b', endpoint=f'http://127.0.0.1:{port}', stream_reply=ol_chunks.append)
            ol_res = providers.local_chat(ol_role, [{'role': 'user', 'content': 'hi'}])
            self.assertEqual(ol_res, '本地秒回！')
            self.assertEqual(ol_chunks, ['本地', '秒回！'])

            lc_chunks = []
            lc_role = Role(id='r2', name='测试', description='', system='', provider='llamacpp',
                           model='qwen-local', endpoint=f'http://127.0.0.1:{port}', stream_reply=lc_chunks.append)
            lc_res = providers.local_chat(lc_role, [{'role': 'user', 'content': 'hi'}])
            self.assertEqual(lc_res, '第一段 + 第二段')
            self.assertEqual(lc_chunks, ['第一段', ' + 第二段'])
        finally:
            srv.shutdown()
            srv.server_close()

    def test_global_history_search_api(self):
        root = Path(__file__).resolve().parent.parent
        roles = read_roles(root / 'roles.json')
        with tempfile.TemporaryDirectory() as tmp:
            server = web_app.create_server(roles, Path(tmp), port=0)
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                port = server.server_port
                headers = {'Content-Type': 'application/json', 'X-Workbench-Token': server.token}

                def req(method, path, body=None):
                    conn = http.client.HTTPConnection('127.0.0.1', port, timeout=10)
                    try:
                        conn.request(method, path, json.dumps(body).encode('utf-8') if body is not None else None, headers)
                        resp = conn.getresponse()
                        return resp.status, json.loads(resp.read())
                    finally:
                        conn.close()

                st, started = req('POST', '/api/runs', {
                    'mode': 'chat', 'room': 'role:research', 'role': 'research',
                    'runtime': 'demo', 'local': True,
                    'prompt': '请帮我整理木星大红斑100%有趣的科普要点',
                })
                self.assertEqual(st, 202)
                rid = started['id']
                for _ in range(40):
                    _, run = req('GET', f'/api/run?id={rid}')
                    if run['status'] in ('done', 'failed'):
                        break
                    time.sleep(0.05)

                # 搜索关键词（含 % 转义安全性测试）
                st, res = req('GET', '/api/search?q=%E5%A4%A7%E7%BA%A2%E6%96%91100%25')
                self.assertEqual(st, 200)
                self.assertEqual(len(res['results']), 1)
                self.assertEqual(res['results'][0]['room'], 'role:research')
                self.assertEqual(res['results'][0]['source'], '你')
                self.assertIn('大红斑100%', res['results'][0]['snippet'])

                # 单独搜 % 不应匹配任意字符
                st, res_pct = req('GET', '/api/search?q=%25%25%25')
                self.assertEqual(st, 200)
                self.assertEqual(res_pct['results'], [])
            finally:
                server.shutdown()
                server.server_close()

    def test_live_output_kept_until_finish_no_empty_gap(self):
        """验证私聊/总管流式输出在 store.finish() 落库前不会提前清空 live_output，杜绝前端闪回占位文案。"""
        from engine import Store, Workbench

        root = Path(__file__).resolve().parent.parent
        roles = read_roles(root / 'roles.json')
        roles['lead'] = Role(**{**roles['lead'].__dict__, 'provider': 'openai', 'model': 'mock-stream'})
        observed_before_finish = []

        def fake_provider(role, phase, messages, local_only, route):
            if role.stream_reply:
                role.stream_reply('星穹小伴')
                role.stream_reply('匀速吐字测试成功！')
            return '星穹小伴匀速吐字测试成功！'

        with tempfile.TemporaryDirectory() as tmp:
            store = Store(Path(tmp) / 'wb.sqlite3')
            wb = Workbench(store, roles, provider=fake_provider)
            orig_finish = store.finish

            def spy_finish(run_id, *args, **kwargs):
                # 在 store.finish() 执行前瞬间检查 live_output，确保此时仍保留流式内容（无空窗）
                observed_before_finish.append(wb.output(run_id))
                return orig_finish(run_id, *args, **kwargs)

            store.finish = spy_finish
            run_id = wb.start({
                'mode': 'chat',
                'room': 'role:lead',
                'role': 'lead',
                'runtime': 'configured',
                'local': False,
                'lead_routing': True,
                'prompt': '测试流式无空窗',
            })
            for _ in range(60):
                row = store.get(run_id)
                if row and row['status'] in ('done', 'failed'):
                    break
                time.sleep(0.03)
            self.assertEqual(len(observed_before_finish), 1)
            self.assertTrue(any('星穹小伴匀速吐字测试成功！' in x['text'] for x in observed_before_finish[0]))
            # 完成后 finally 统一清理 live_output
            self.assertEqual(wb.output(run_id), [])


if __name__ == '__main__':
    unittest.main()
