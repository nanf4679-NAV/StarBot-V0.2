"""验证全模型深度思考流（ACP / DeepSeek SSE / <think> 标签 / Grok / Codex / Engine 持久化）的单元测试。"""

import io
import json
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

import connectors
import engine
import providers


class _FakeSSEReply:
    def __init__(self, lines):
        self._stream = io.BytesIO(('\n'.join(lines) + '\n').encode('utf-8'))

    def readline(self, limit=-1):
        return self._stream.readline(limit)


class ThinkingStreamTests(unittest.TestCase):
    def test_think_tag_splitter_across_chunk_boundaries(self):
        texts, thoughts = [], []
        splitter = providers.ThinkTagSplitter(on_text=texts.append, on_thought=thoughts.append)
        # 故意把 <think> 和 </think> 切碎跨 chunk
        for piece in ['<th', 'ink>第一步分析需求\n', '第二步检查边界</thi', 'nk>\n\n最终结论：OK']:
            splitter.feed(piece)
        full_text, full_thought = splitter.flush()
        self.assertEqual(full_thought, '第一步分析需求\n第二步检查边界')
        self.assertEqual(full_text, '最终结论：OK')
        self.assertEqual(''.join(thoughts), full_thought)
        self.assertEqual(''.join(texts), full_text)

    def test_openai_sse_reasoning_content_and_content(self):
        reply = _FakeSSEReply([
            'data: ' + json.dumps({'choices': [{'delta': {'reasoning_content': '先理清架构'}}]}),
            'data: ' + json.dumps({'choices': [{'delta': {'reasoning_content': '，再给方案。'}}]}),
            'data: ' + json.dumps({'choices': [{'delta': {'content': '方案如下：'}}]}),
            'data: ' + json.dumps({'choices': [{'delta': {'content': '启用并行工具池。'}}]}),
            'data: [DONE]',
        ])
        got_text, got_thought = [], []
        full = connectors._consume_sse_stream(reply, grok=False, on_delta=got_text.append, on_thought=got_thought.append)
        self.assertEqual(full, '方案如下：启用并行工具池。')
        self.assertEqual(''.join(got_text), '方案如下：启用并行工具池。')
        self.assertEqual(''.join(got_thought), '先理清架构，再给方案。')

    def test_openai_sse_inline_think_tags_separated(self):
        reply = _FakeSSEReply([
            'data: ' + json.dumps({'choices': [{'delta': {'content': '<think>拆解步骤'}}]}),
            'data: ' + json.dumps({'choices': [{'delta': {'content': ' A -> B</think>\n回答正文'}}]}),
            'data: [DONE]',
        ])
        got_text, got_thought = [], []
        full = connectors._consume_sse_stream(reply, grok=False, on_delta=got_text.append, on_thought=got_thought.append)
        self.assertEqual(full, '回答正文')
        self.assertEqual(''.join(got_thought), '拆解步骤 A -> B')
        self.assertNotIn('<think>', full)

    def test_grok_sse_reasoning_summary_delta(self):
        reply = _FakeSSEReply([
            'data: ' + json.dumps({'type': 'response.reasoning_summary_text.delta', 'delta': '核对多源数据...'}),
            'data: ' + json.dumps({'type': 'response.output_text.delta', 'delta': '对比结论已完成。'}),
            'data: [DONE]',
        ])
        got_text, got_thought = [], []
        full = connectors._consume_sse_stream(reply, grok=True, on_delta=got_text.append, on_thought=got_thought.append)
        self.assertEqual(full, '对比结论已完成。')
        self.assertEqual(''.join(got_thought), '核对多源数据...')

    def test_acp_agent_thought_chunk_forwarded(self):
        class _DummyClient:
            def __init__(self):
                self.permission_handler = None
                self.cancel_check = None
                self.permission_requested = False
                self.permission_denied = False
                self.last_permission_title = ''

            def request(self, method, params, on_update=None, **kwargs):
                assert method == 'session/prompt'
                on_update({
                    'sessionId': 'sid-1',
                    'update': {'sessionUpdate': 'agent_thought_chunk', 'content': {'type': 'text', 'text': '思考中：先读文件'}},
                })
                on_update({
                    'sessionId': 'sid-1',
                    'update': {'sessionUpdate': 'agent_message_chunk', 'content': {'type': 'text', 'text': '已完成修改。'}},
                })
                return {'stopReason': 'end_turn'}

        got_reply, got_thought = [], []
        role = engine.Role(
            id='lead', name='总管', description='d', system='s', provider='acp',
            stream_reply=got_reply.append, stream_thought=got_thought.append,
        )
        with tempfile.TemporaryDirectory() as td:
            res = providers._run_acp_prompt_turn(
                _DummyClient(), 'sid-1', Path(td) / 'deliv', role,
                [{'role': 'user', 'content': 'hello'}],
                allow_cu=False, perm_handler=None, cancel_check=None,
            )
        self.assertEqual(res, '已完成修改。')
        self.assertEqual(''.join(got_thought), '思考中：先读文件')
        self.assertEqual(''.join(got_reply), '已完成修改。')

    def test_engine_streams_and_persists_thought_event(self):
        live_snapshots = []

        def fake_provider(role, phase, messages, local_only, route):
            if role.stream_thought:
                role.stream_thought('分析目标需求 -> ')
                role.stream_thought('规划实现路径')
            if current_run.get('id'):
                live_snapshots.append(eng.output(current_run['id']))
            if role.stream_reply:
                role.stream_reply('最终交付方案已就绪。')
            return '最终交付方案已就绪。'

        current_run = {}
        with tempfile.TemporaryDirectory() as td:
            store = engine.Store(Path(td) / 'test.db')
            roles = engine.read_roles(ROOT / 'roles.json')
            roles['lead'] = engine.Role(**{**roles['lead'].__dict__, 'provider': 'openai', 'model': 'mock-think'})
            eng = engine.Workbench(store, roles, provider=fake_provider)
            orig_finish = store.finish

            def spy_finish(run_id, *args, **kwargs):
                live_snapshots.append(eng.output(run_id))
                return orig_finish(run_id, *args, **kwargs)

            store.finish = spy_finish
            run_id = eng.start({
                'room': 'role:lead', 'role': 'lead', 'prompt': '测试深度思考流',
                'mode': 'chat', 'runtime': 'configured', 'local': False,
            })
            current_run['id'] = run_id
            import time
            deadline = time.time() + 10.0
            run_data = None
            while time.time() < deadline:
                run_data = store.get(run_id)
                if run_data and run_data['status'] in ('done', 'failed'):
                    break
                time.sleep(0.05)
            self.assertIsNotNone(run_data)
            self.assertEqual(run_data['status'], 'done')
            self.assertEqual(run_data['result'], '最终交付方案已就绪。')
            # 检查流式期间 live_output 含 kind='thought'
            self.assertTrue(any(
                item['kind'] == 'thought' and '分析目标需求' in item['text']
                for snap in live_snapshots for item in snap
            ))
            # 检查落库 events 含 phase='thought'
            thought_events = [e for e in run_data['events'] if e['phase'] == 'thought']
            self.assertEqual(len(thought_events), 1)
            payload = json.loads(thought_events[0]['text'])
            self.assertEqual(payload['text'], '分析目标需求 -> 规划实现路径')
            self.assertIsInstance(payload['ms'], int)

    def test_acp_long_task_timeout_window_and_unbounded_burst_inbox(self):
        captured = {}

        class _SpyClient:
            def __init__(self):
                self.permission_handler = None
                self.cancel_check = None
                self.permission_requested = False
                self.permission_denied = False
                self.last_permission_title = ''

            def request(self, method, params, on_update=None, timeout=20, *, idle_timeout=None):
                captured['method'] = method
                captured['timeout'] = timeout
                captured['idle_timeout'] = idle_timeout
                on_update({
                    'sessionId': params['sessionId'],
                    'update': {'sessionUpdate': 'agent_message_chunk', 'content': {'type': 'text', 'text': '长任务顺利完成'}},
                })
                return {'stopReason': 'end_turn'}

        role = engine.Role(id='lead', name='总管', description='d', system='s', provider='acp')
        with tempfile.TemporaryDirectory() as td:
            res = providers._run_acp_prompt_turn(
                _SpyClient(), 'sid-long', Path(td) / 'deliv', role,
                [{'role': 'user', 'content': '生成超长动画'}],
                allow_cu=False, perm_handler=None, cancel_check=None,
            )
        self.assertEqual(res, '长任务顺利完成')
        self.assertEqual(captured['method'], 'session/prompt')
        self.assertGreaterEqual(captured['timeout'], 3600)
        self.assertGreaterEqual(captured['idle_timeout'], 900)

        # 验证 ACP.request 支持 350+ 突发流式包不丢包且空闲窗口随更新自动续期
        import queue as _q
        import threading as _th
        import time as _t

        client = object.__new__(providers.ACP)
        client.name = 'Antigravity CLI'
        client.permission_handler = None
        client.cancel_check = None
        client.inbox = _q.Queue()
        client.counter = 0
        client.close = lambda: None
        client.send = lambda pkt: None

        seen = []

        def _producer():
            # 突发压入 320 个包（超过旧版 maxsize=256），且总跨度超过 idle_timeout=0.35s
            for i in range(320):
                client.inbox.put({'method': 'session/update', 'params': {'n': i}})
            _t.sleep(0.22)
            client.inbox.put({'method': 'session/update', 'params': {'n': 320}})
            _t.sleep(0.22)
            client.inbox.put({'id': 1, 'result': {'stopReason': 'end_turn'}})

        t = _th.Thread(target=_producer, daemon=True)
        t.start()
        out = client.request('session/prompt', {}, on_update=seen.append, timeout=3.0, idle_timeout=0.35)
        t.join(timeout=3.0)
        self.assertEqual(out.get('stopReason'), 'end_turn')
        self.assertEqual(len(seen), 321)

        # 验证真静默超过 idle_timeout 时给出明确的静默超时提示
        with self.assertRaises(providers.ProviderError) as ctx:
            client.request('session/prompt', {}, on_update=None, timeout=5.0, idle_timeout=0.15)
        self.assertIn('连续静默超过', str(ctx.exception))


if __name__ == '__main__':
    unittest.main()
