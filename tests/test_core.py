import json
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import tempfile
import threading
import time
import unittest
from dataclasses import replace
from pathlib import Path

import engine
from providers import local_chat, local_endpoint, ProviderError, acp_options


class RoutingTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.store = engine.Store(Path(self.temp.name) / 'board.sqlite3')
        self.roles = engine.read_roles(Path(engine.__file__).with_name('roles.json'))

    def run_job(self, app, **settings):
        job = app.start({'mode': 'swarm', 'prompt': '设计离线工作台', 'runtime': 'demo',
                         'local': True, **settings})
        for _ in range(200):
            view = self.store.get(job)
            if view['status'] in engine.FINISHED:
                return view
            time.sleep(0.01)
        self.fail('run did not finish')

    def test_swarm_parallel_workers_handoff_verifier_and_export(self):
        barrier = threading.Barrier(2)

        def provider(role, phase, messages, local, runtime):
            if phase == 'plan':
                return '{"research":"查约束","builder":"写方案"}'
            if phase == 'work':
                barrier.wait(timeout=1)
                return {'research': '@builder 核对离线限制', 'builder': '方案'}[role.id]
            return {'handoff': '已写入方案', 'verify': '验证完成', 'finish': '交付文档'}[phase]

        view = self.run_job(engine.Workbench(self.store, self.roles, provider))
        self.assertEqual(view['status'], 'done')
        self.assertEqual(view['result'], '交付文档')
        self.assertEqual([e['role'] for e in view['events'] if e['phase'] == 'handoff'], ['builder'])
        self.assertEqual([e['role'] for e in view['events'] if e['phase'] == 'verify'], ['verifier'])

    def test_block_cloud_in_entire_swarm_before_provider_calls(self):
        self.roles['verifier'] = replace(self.roles['verifier'], provider='acp')
        app = engine.Workbench(self.store, self.roles, lambda *args: self.fail('provider was called'))
        with self.assertRaisesRegex(engine.RequestError, '云端'):
            app.start({'mode': 'swarm', 'prompt': '敏感内容', 'runtime': 'configured', 'local': True})
        self.assertEqual(self.store.recent(), [])

    def test_group_only_calls_explicit_mentions(self):
        calls = []

        def provider(role, phase, messages, local, runtime):
            calls.append(role.id)
            return '收到'

        view = self.run_job(engine.Workbench(self.store, self.roles, provider),
                            mode='group', prompt='@builder @builder 审查设计')
        self.assertEqual(view['status'], 'done')
        self.assertEqual(calls, ['builder'])

    def test_single_chat_history_rejects_privacy_change(self):
        calls = []

        def provider(role, phase, messages, local, runtime):
            calls.append(messages)
            return '回复'

        app = engine.Workbench(self.store, self.roles, provider)
        first = self.run_job(app, mode='chat', role='research', prompt='原文')
        second = self.run_job(app, mode='chat', role='research', prompt='继续', previous=first['id'])
        self.assertEqual(second['status'], 'done')
        self.assertIn({'role': 'user', 'content': '原文'}, calls[-1])
        self.assertIn({'role': 'assistant', 'content': '回复'}, calls[-1])
        with self.assertRaisesRegex(engine.RequestError, '续聊'):
            app.start({'mode': 'chat', 'role': 'research', 'prompt': '继续', 'runtime': 'demo',
                       'local': False, 'previous': first['id']})

    def test_failed_worker_leaves_partial_result(self):
        def provider(role, phase, messages, local, runtime):
            if phase == 'plan':
                return '{"research":"调研","builder":"方案"}'
            if phase == 'work' and role.id == 'builder':
                raise ProviderError('模型超时')
            return '仍可用的结果'

        view = self.run_job(engine.Workbench(self.store, self.roles, provider))
        self.assertEqual(view['status'], 'partial')
        self.assertTrue(any('模型超时' in e['text'] for e in view['events']))

    def test_demo_dispatches_to_the_selected_role(self):
        view = self.run_job(engine.Workbench(self.store, self.roles), mode='dispatch',
                            role='verifier', prompt='请为并行任务编写验收清单')
        self.assertEqual(view['status'], 'done')
        self.assertEqual([e['role'] for e in view['events'] if e['phase'] == 'work'], ['verifier'])


class ProviderTests(unittest.TestCase):
    def test_local_endpoint_rejects_external_destination(self):
        for url in ('http://example.net:1234', 'http://127.0.0.1.example.net',
                    'http://127.0.0.1@host.invalid', 'https://127.0.0.1:1234/path'):
            with self.subTest(url=url), self.assertRaises(ProviderError):
                local_endpoint(url)
        self.assertEqual(local_endpoint('http://localhost:11434'), 'http://127.0.0.1:11434')

    def test_acp_model_and_thought_level_selection(self):
        options = [
            {'id': 'model', 'category': 'model', 'currentValue': 'a', 'options': [{'value': 'b'}]},
            {'id': 'thought_level', 'category': 'thought_level', 'currentValue': 'low',
             'options': [{'value': 'high'}]},
        ]
        calls = []
        acp_options(lambda key, val: calls.append((key, val)) or options, options, 'b', 'high')
        self.assertEqual(calls, [('model', 'b'), ('thought_level', 'high')])
        with self.assertRaises(ProviderError):
            acp_options(lambda *args: options, options, 'unknown', None)

    def test_loopback_model_protocols_and_no_redirect(self):
        posts = []

        class Stub(BaseHTTPRequestHandler):
            def do_POST(self):
                body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
                posts.append((self.path, body))
                if body['model'] == 'redirect' and self.path == '/api/chat':
                    self.send_response(307)
                    self.send_header('Location', '/do-not-follow')
                    self.end_headers()
                    return
                if self.path == '/api/show':
                    data = {'remote_host': 'https://example.net'} if body['model'] == 'remote-alias' else {}
                elif self.path == '/api/chat':
                    data = {'message': {'content': 'Ollama OK'}}
                else:
                    data = {'choices': [{'message': {'content': 'LM Studio OK'}}]}
                self.send_response(200)
                self.end_headers()
                self.wfile.write(json.dumps(data).encode())

            def log_message(self, *args):
                pass

        with ThreadingHTTPServer(('127.0.0.1', 0), Stub) as stub:
            thread = threading.Thread(target=stub.serve_forever, daemon=True)
            thread.start()
            self.addCleanup(thread.join, 2)
            try:
                addr = f'http://localhost:{stub.server_port}'
                role = engine.Role('local', '角色', '描述', '提示词', 'ollama', 'fixture', False, addr)
                messages = [{'role': 'user', 'content': '测试回环协议'}]
                self.assertEqual(local_chat(role, messages), 'Ollama OK')
                self.assertFalse(posts[-1][1]['think'])
                self.assertEqual(local_chat(replace(role, provider='lmstudio', thinking=None), messages), 'LM Studio OK')
                with self.assertRaisesRegex(ProviderError, '重定向'):
                    local_chat(replace(role, model='redirect'), messages)
                with self.assertRaisesRegex(ProviderError, '远程服务'):
                    local_chat(replace(role, model='remote-alias'), messages)
                with self.assertRaisesRegex(ProviderError, '云端标签'):
                    local_chat(replace(role, model='example:cloud'), messages)
                self.assertEqual([path for path, _ in posts],
                                 ['/api/show', '/api/chat', '/v1/chat/completions',
                                  '/api/show', '/api/chat', '/api/show'])
                self.assertNotIn('messages', posts[-1][1])
            finally:
                stub.shutdown()


if __name__ == '__main__':
    unittest.main()
