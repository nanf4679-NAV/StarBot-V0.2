"""官方 API 厂商预设自动对齐、实时拉取 /models 列表与全队一键应用测试。"""

import http.client
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
from pathlib import Path
import shutil
import tempfile
import threading
import unittest

import app as web_app
import connectors
from engine import read_roles
from providers import ProviderError


class ApiPresetsAndModelFetchTests(unittest.TestCase):
    def test_official_presets_catalog_and_matcher(self):
        self.assertGreaterEqual(len(connectors.OFFICIAL_API_PRESETS), 12)
        ids = {p['id'] for p in connectors.OFFICIAL_API_PRESETS}
        for required in ('deepseek', 'bailian', 'moonshot', 'zhipu', 'volcengine', 'siliconflow',
                         'openai_official', 'gemini_official', 'grok_official', 'openrouter', 'custom_openai'):
            self.assertIn(required, ids)
        for p in connectors.OFFICIAL_API_PRESETS:
            if p['id'] != 'custom_openai':
                self.assertTrue(p['endpoint'].startswith('https://'), p['id'])
                self.assertTrue(p['default_model'], p['id'])
                self.assertIn(p['default_model'], p['models'], p['id'])

        self.assertEqual(connectors.match_api_preset('openai', 'https://api.deepseek.com/v1')['id'], 'deepseek')
        self.assertEqual(connectors.match_api_preset('openai', 'https://dashscope.aliyuncs.com/compatible-mode/v1/')['id'], 'bailian')
        self.assertEqual(connectors.match_api_preset('grok', None)['id'], 'grok_official')
        self.assertEqual(connectors.match_api_preset('opencode', None)['id'], 'opencode_go')
        self.assertEqual(connectors.match_api_preset('openai', 'https://my-proxy.example.com/v1')['id'], 'custom_openai')

    def test_fetch_remote_models_openai_gemini_ollama_and_401(self):
        class MockModelApi(BaseHTTPRequestHandler):
            def log_message(self, *args):
                return

            def do_GET(self):
                auth = self.headers.get('Authorization', '')
                if self.path == '/api/tags':
                    body = json.dumps({'models': [{'name': 'qwen3:8b'}, {'name': 'deepseek-r1:14b'}]}).encode()
                    self.send_response(200)
                    self.send_header('Content-Type', 'application/json')
                    self.send_header('Content-Length', str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                    return
                if auth != 'Bearer sk-valid-key':
                    body = b'{"error":"invalid key"}'
                    self.send_response(401)
                    self.send_header('Content-Type', 'application/json')
                    self.send_header('Content-Length', str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                    return
                if self.path == '/v1/models':
                    body = json.dumps({
                        'data': [
                            {'id': 'models/gemini-2.5-pro'},
                            {'id': 'deepseek-chat'},
                            {'id': 'deepseek-reasoner'},
                            {'id': 'text-embedding-3-small'},
                            {'id': 'tts-1'},
                        ]
                    }).encode()
                    self.send_response(200)
                    self.send_header('Content-Type', 'application/json')
                    self.send_header('Content-Length', str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                    return
                self.send_response(404)
                self.end_headers()

        srv = HTTPServer(('127.0.0.1', 0), MockModelApi)
        port = srv.server_port
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        try:
            # OpenAI / Gemini 兼容枚举：去掉 models/ 前缀并过滤非对话噪声模型
            got = connectors.fetch_remote_models(
                f'http://127.0.0.1:{port}/v1', 'sk-valid-key', provider='openai', allow_loopback=True
            )
            self.assertEqual(got, ['gemini-2.5-pro', 'deepseek-chat', 'deepseek-reasoner'])

            # Ollama 本地枚举无需 API Key
            ol = connectors.fetch_remote_models(f'http://127.0.0.1:{port}', '', provider='ollama')
            self.assertEqual(ol, ['qwen3:8b', 'deepseek-r1:14b'])

            # 错误 Key 给出清晰中文鉴权提示
            with self.assertRaises(ProviderError) as ctx:
                connectors.fetch_remote_models(
                    f'http://127.0.0.1:{port}/v1', 'sk-wrong', provider='openai', allow_loopback=True
                )
            self.assertIn('401', str(ctx.exception))
        finally:
            srv.shutdown()
            srv.server_close()

    def test_http_settings_apply_all_and_provider_models_endpoint(self):
        root = Path(__file__).resolve().parent.parent
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            cfg_path = tmp_path / 'roles.json'
            shutil.copyfile(root / 'roles.json', cfg_path)
            roles = read_roles(cfg_path)
            server = web_app.create_server(roles, tmp_path, port=0, config=cfg_path)
            threading.Thread(target=server.serve_forever, daemon=True).start()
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

                st, settings = req('GET', '/api/settings')
                self.assertEqual(st, 200)
                self.assertIn('api_presets', settings)
                self.assertTrue(any(p['id'] == 'deepseek' for p in settings['api_presets']))

                # 一键应用到全部成员，验证全部成员对齐到 DeepSeek 官方地址且保留各自人设
                orig_names = {r['id']: r['name'] for r in settings['roles']}
                st, upd = req('POST', '/api/connections', {
                    'id': 'lead',
                    'create': False,
                    'apply_to_all': True,
                    'provider': 'openai',
                    'endpoint': 'https://api.deepseek.com/v1',
                    'model': 'deepseek-chat',
                    'thinking': None,
                    'key': 'sk-test-deepseek-123456',
                })
                self.assertEqual(st, 200)
                self.assertTrue(upd['applied_all'])
                for r in upd['roles']:
                    self.assertEqual(r['provider'], 'openai')
                    self.assertEqual(r['endpoint'], 'https://api.deepseek.com/v1')
                    self.assertEqual(r['model'], 'deepseek-chat')
                    self.assertEqual(r['preset_id'], 'deepseek')
                    self.assertTrue(r['key_configured'])
                    self.assertEqual(r['name'], orig_names[r['id']])

                # /api/models 快速切换面板也自动带出该厂商的内置型号列表
                st, m_info = req('GET', '/api/models?role=lead')
                self.assertEqual(st, 200)
                choice_ids = [c['id'] for c in m_info['choices']]
                self.assertIn('deepseek-chat', choice_ids)
                self.assertIn('deepseek-reasoner', choice_ids)
            finally:
                server.shutdown()
                server.server_close()


if __name__ == '__main__':
    unittest.main()
