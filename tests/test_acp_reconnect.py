"""Exercise ACP reconnects with isolated clients and no installed CLI."""

import os
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

import providers


class ACPReconnectTests(unittest.TestCase):
    def setUp(self):
        self.pool = providers._ACPSessionPool()
        self.clients = []
        self.prompts = []
        self.reply, self.thought, self.progress = [], [], []
        self.role = SimpleNamespace(
            id='lead', session_id='chat', workspace=None, output_dir=None,
            model=None, thinking=None, stream_reply=self.reply.append,
            stream_thought=self.thought.append, native_event=self.progress.append,
        )
        self.history = [{'role': 'user', 'content': '第一轮'}]
        for p in (patch('os.environ', dict(os.environ) | {'AGY_ACP_POOL': '1'}),
                  patch.object(providers, '_ACP_POOL', self.pool),
                  patch.object(providers, 'ACP', self.new_client)):
            p.start()
            self.addCleanup(p.stop)
        self.addCleanup(self.pool.close_all)
        self.assertEqual(providers.acp_chat(self.role, self.history), '完成')
        self.reply.clear()
        self.history.extend([{'role': 'assistant', 'content': '完成'},
                             {'role': 'user', 'content': '第二轮'}])

    def new_client(self, *args, **kwargs):
        client = Mock()
        client.proc.poll.return_value = None
        self.clients.append(client)

        def request(method, params, on_update=None, **opts):
            if method == 'initialize':
                return {'protocolVersion': 1}
            if method == 'session/new':
                return {'sessionId': 'sid'}
            self.assertEqual(method, 'session/prompt')
            self.prompts.append(params['prompt'][0]['text'])
            return self.respond(on_update)

        client.request.side_effect = request
        client.close.side_effect = lambda: setattr(client.proc.poll, 'return_value', 0)
        return client

    @staticmethod
    def respond(update):
        update({'sessionId': 'sid', 'update': {'sessionUpdate': 'agent_message_chunk',
                'content': {'type': 'text', 'text': '完成'}}})
        return {'stopReason': 'end_turn'}

    def test_lost_ack_never_resends_a_submitted_prompt(self):
        self.respond = Mock(side_effect=providers.ProviderError('Antigravity CLI 提前退出。'))
        with self.assertRaises(providers.ProviderError):
            providers.acp_chat(self.role, self.history)
        self.assertEqual(len(self.prompts), 2)
        self.assertEqual(len(self.clients), 1)
        self.clients[0].close.assert_called_once()

    def test_disconnect_after_tool_and_stream_preserves_progress_without_replay(self):
        def disconnect(update):
            for kind, text in [('agent_thought_chunk', '准备'), ('agent_message_chunk', '处理中')]:
                update({'sessionId': 'sid', 'update': {'sessionUpdate': kind,
                        'content': {'type': 'text', 'text': text}}})
            update({'sessionId': 'sid', 'update': {'sessionUpdate': 'tool_call', 'title': '执行工具'}})
            raise providers.ProviderError('会话已断开')

        with patch.object(self, 'respond', disconnect), self.assertRaises(providers.ProviderError):
            providers.acp_chat(self.role, self.history)
        self.assertEqual(self.reply, ['处理中'])
        self.assertEqual(self.thought, ['准备'])
        self.assertEqual(self.progress, ['Antigravity · 执行工具'])
        self.assertNotIn('第一轮', self.prompts[-1])
        # A deliberate new request starts a fresh session with full history.
        self.assertEqual(providers.acp_chat(self.role, self.history), '完成')
        self.assertEqual(len(self.clients), 2)
        self.assertIn('第一轮', self.prompts[-1])

    def test_idle_process_dies_after_checkout_before_prompt(self):
        client = self.clients[0]
        original = self.pool.get

        def stale(key):
            entry = original(key)
            client.proc.poll.return_value = 1
            return entry

        with patch.object(self.pool, 'get', stale):
            self.assertEqual(providers.acp_chat(self.role, self.history), '完成')
        self.assertEqual(len(self.clients), 2)
        self.assertEqual(len(self.prompts), 2)
        self.assertIn('第一轮', self.prompts[-1])
        self.assertIn('第二轮', self.prompts[-1])

    def test_stop_while_discarding_stale_process_skips_reconnect(self):
        client = self.clients[0]
        client.proc.poll.return_value = 1
        self.role.cancel_check = lambda: client.close.called
        with self.assertRaisesRegex(providers.ProviderError, '停止'):
            providers.acp_chat(self.role, self.history)
        self.assertEqual(len(self.clients), 1)
        self.assertEqual(len(self.prompts), 1)
