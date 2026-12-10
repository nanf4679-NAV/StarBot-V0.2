import io
import json
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import connectors
import metering
import providers
from engine import Role


class Reply(io.BytesIO):
    def __init__(self, status, body, content_type='application/json'):
        super().__init__(body.encode('utf-8'))
        self.status = status
        self.content_type = content_type

    def getheader(self, name):
        return self.content_type if name == 'Content-Type' else None


def event_stream(*events):
    parts = [f'data: {json.dumps(event)}\n\n' for event in events]
    return Reply(200, ''.join(parts) + 'data: [DONE]\n\n', 'text/event-stream')


class MeteringFullTests(unittest.TestCase):
    messages = [{'role': 'user', 'content': 'Count 这些 tokens'}]

    def test_acp_cache_denominators_and_aliases(self):
        cases = (
            ({'inputTokens': 3216, 'outputTokens': 1623, 'cachedReadTokens': 12561,
              'cachedWriteTokens': 0}, 15777, 12561),
            ({'input_tokens': 100, 'output_tokens': 20, 'cached_read_tokens': 30,
              'cached_write_tokens': 0, 'total_tokens': 120}, 100, 30),
            ({'promptTokens': 100, 'completionTokens': 20, 'cacheReadInputTokens': 30,
              'cacheWriteInputTokens': 7, 'thoughtTokens': 8}, 130, 30),
            ({'inputTokens': 50, 'cachedReadTokens': 0, 'reasoningTokens': 5}, 50, 0),
            ({'inputTokens': 8, 'outputTokens': 2, 'cachedReadTokens': 10, 'totalTokens': 10}, 18, 10),
        )
        for usage, base, reads in cases:
            with self.subTest(usage=usage), metering.capture() as sample:
                metering.acp_report(usage)
                summary = metering.summarize([sample])
                self.assertEqual(sample['rate_base'], base)
                self.assertEqual(summary['hit_rate'], 100 * reads / base)
                self.assertEqual(summary['cache_hit_rate'], reads / base)
                self.assertEqual(summary['totals']['thought_tokens'],
                                 usage.get('thoughtTokens', usage.get('reasoningTokens')))

    def test_explicit_acp_cache_writes_keep_legacy_hit_rate(self):
        with metering.capture() as sample:
            metering.acp_report({'inputTokens': 40, 'outputTokens': 8, 'cachedReadTokens': 100,
                                 'cachedWriteTokens': 10, 'totalTokens': 158})
        summary = metering.summarize([sample])
        self.assertIsNone(summary['hit_rate'])
        self.assertAlmostEqual(summary['cache_hit_rate'], 100 / 140)

    def test_summary_uses_weighted_cache_hits_and_groups_role_models(self):
        rows = [
            dict(role='lead', model='m1', input=10, output=5, read=2, write=0, rate_base=10, thought=2),
            dict(role='lead', model='m2', input=30, output=6, read=60, write=3, rate_base=90, thought=4),
            dict(role='builder', model='m1', input=100, output=10, read=50, write=0, rate_base=100),
        ]
        summary = metering.summarize(rows)
        self.assertEqual(summary['totals'], dict(input_tokens=140, output_tokens=21, total_tokens=161,
                                                cache_read_tokens=112, cache_write_tokens=3, thought_tokens=6))
        self.assertAlmostEqual(summary['cache_hit_rate'], 112 / 200)
        lead = summary['per_role']['lead']
        self.assertAlmostEqual(lead['cache_hit_rate'], 62 / 100)
        self.assertEqual(lead['calls'], 2)
        self.assertEqual(lead['models'], [dict(role='lead', model='m1'), dict(role='lead', model='m2')])
        self.assertEqual(summary['per_role']['builder']['totals']['total_tokens'], 110)
        self.assertFalse(summary['estimated'])
        self.assertEqual(summary['metrics']['thought'], {'value': 6, 'partial': True})

        missing = metering.summarize(rows + [dict(role='writer', model='m2')])
        self.assertIsNone(missing['cache_hit_rate'])
        self.assertIsNone(missing['per_role']['writer']['totals']['total_tokens'])
        self.assertEqual(metering.summarize([])['per_role'], {})

    def test_estimation_is_context_local_and_respects_partial_real_counts(self):
        self.assertEqual(metering.estimate_tokens(''), 0)
        self.assertEqual(metering.estimate_tokens('编程abcd'), 5)
        self.assertEqual(metering.estimate_tokens('𠮷字'), 3)
        self.assertEqual(metering.estimate_tokens('   '), 1)
        metering.record_estimated_if_missing('outside', 'outside')
        with metering.capture() as actual:
            metering.record(output=0, thought=4)
            metering.record_estimated_if_missing('input', 'output', 'analysis')
            self.assertEqual(actual, {'output': 0, 'thought': 4})
            with metering.capture() as estimate:
                metering.reported_model('gemini-4-neon')
                metering.record(thought=12)
                metering.record_estimated_if_missing('编程abcd', '结果', '分析')
                self.assertEqual(estimate, {'model': 'gemini-4-neon', 'input': 5, 'output': 3,
                                            'thought': 12, 'estimated': True})
            self.assertNotIn('estimated', actual)
        self.assertFalse(metering.has_counts())
        summary = metering.summarize([dict(estimate, role='lead'), dict(actual, role='builder')])
        self.assertTrue(summary['estimated'])
        self.assertTrue(summary['per_role']['lead']['estimated'])
        self.assertFalse(summary['per_role']['builder']['estimated'])
        self.assertIsNone(summary['cache_hit_rate'])

    def test_chat_completions_stream_uses_provider_counts(self):
        for adapter, provider in ((connectors.api_chat, 'openai'), (connectors.api_chat_step, 'opencode')):
            with self.subTest(provider=provider), patch('connectors.http.client.HTTPSConnection') as factory:
                delta = []
                role = self.api_role(provider, delta.append, cancel_check=lambda: False)
                connection = factory.return_value
                connection.getresponse.return_value = event_stream(
                    {'model': 'server-model', 'choices': [{'delta': {'content': '完毕'}}]},
                    {'choices': [], 'usage': {'prompt_tokens': 60, 'completion_tokens': 8,
                                              'prompt_tokens_details': {'cached_tokens': 15},
                                              'completion_tokens_details': {'reasoning_tokens': 4}}},
                )
                with metering.capture() as sample:
                    adapter(role, self.messages, lambda _: 'mock-key')
                request = json.loads(connection.request.call_args.args[2])
                self.assertEqual(request['stream_options'], {'include_usage': True})
                self.assertEqual(delta, ['完毕'])
                self.assertEqual(sample, dict(model='server-model', input=60, output=8, read=15,
                                              rate_base=60, thought=4))

    def test_stream_options_retry_preserves_tools_and_estimates_tool_only_output(self):
        tools = [{'type': 'function', 'function': {'name': 'lookup'}}]
        bad = Reply(400, '{"error":{"message":"Unsupported parameter: stream_options"}}')
        good = event_stream(
            {'model': 'server-model', 'choices': [{'delta': {'reasoning_content': '分析'}}]},
            {'choices': [{'delta': {'tool_calls': [{'index': 0, 'id': 'call_1',
                                                   'function': {'name': 'lookup', 'arguments': '{}'}}]}}]},
        )
        role = self.api_role('opencode', lambda _: None)
        with patch('connectors.http.client.HTTPSConnection') as factory, metering.capture() as sample:
            connection = factory.return_value
            connection.getresponse.side_effect = [bad, good]
            result = connectors.api_chat_step(role, self.messages, lambda _: 'mock-key', tools)
            requests = [json.loads(call.args[2]) for call in connection.request.call_args_list]
        self.assertTrue(bad.closed)
        self.assertEqual(requests[0].pop('stream_options'), {'include_usage': True})
        self.assertEqual(len(requests), 2)
        self.assertEqual(requests[0], requests[1])
        self.assertEqual(requests[1]['tools'], tools)
        self.assertEqual(result['tool_calls'][0]['name'], 'lookup')
        self.assertTrue(sample['estimated'])
        self.assertGreater(sample['output'], 0)
        self.assertEqual(sample['thought'], 3)

    def test_unrelated_400_is_not_retried_and_stream_options_retry_is_bounded(self):
        role = self.api_role('openai', lambda _: None)
        for error, requests in (('bad model', 1), ('Unknown field include_usage', 2)):
            with self.subTest(error=error), patch('connectors.http.client.HTTPSConnection') as factory:
                connection = factory.return_value
                connection.getresponse.side_effect = [Reply(400, error) for _ in range(requests)]
                with metering.capture() as sample, self.assertRaisesRegex(providers.ProviderError, 'HTTP 400'):
                    connectors.api_chat(role, self.messages, lambda _: 'mock-key')
                self.assertEqual(connection.request.call_count, requests)
                self.assertEqual(sample, {})

    def test_grok_estimates_from_responses_stream_without_thought_callback(self):
        role = self.api_role('grok', lambda _: None)
        with patch('connectors.http.client.HTTPSConnection') as factory, metering.capture() as sample:
            connection = factory.return_value
            connection.getresponse.return_value = event_stream({
                'type': 'response.completed',
                'response': {'model': 'grok-mock', 'output': [
                    {'type': 'reasoning', 'summary': [{'text': '分析'}]},
                    {'type': 'message', 'content': [{'type': 'output_text', 'text': '结果'}]},
                ]},
            })
            self.assertEqual(connectors.api_chat(role, self.messages, lambda _: 'mock-key'), '结果')
            self.assertNotIn('stream_options', json.loads(connection.request.call_args.args[2]))
        self.assertEqual(sample, dict(model='grok-mock', input=metering.estimate_tokens(self.messages[0]['content']),
                                      output=3, thought=3, estimated=True))

    def test_acp_updates_and_final_usage_are_captured(self):
        for usage_field in ('usage', 'tokenUsage'):
            with self.subTest(usage_field=usage_field), metering.capture() as sample:
                def request(_method, _params, on_update, **_kwargs):
                    on_update({'sessionId': 'other', 'update': {'usage': {'cachedWriteTokens': 500}}})
                    on_update({'sessionId': 'sid', 'update': {usage_field: {
                        'inputTokens': 20, 'outputTokens': 4, 'cachedReadTokens': 30,
                    }}})
                    self.assertEqual(sample, dict(input=20, output=4, read=30, rate_base=50))
                    on_update({'sessionId': 'sid', 'update': {'sessionUpdate': 'agent_message_chunk',
                                                             'content': {'type': 'text', 'text': '结果'}}})
                    return {'stopReason': 'end_turn', 'usage': {'inputTokens': 50, 'outputTokens': 8,
                                                                'cachedReadTokens': 40, 'thoughtTokens': 7}}

                self.assertEqual(self.acp_turn(request), '结果')
                self.assertEqual(sample, dict(input=50, output=8, read=40, rate_base=90, thought=7))

    def test_acp_model_only_turn_estimates_thought_without_callback(self):
        def request(_method, _params, on_update, **_kwargs):
            on_update({'sessionId': 'sid', 'update': {'sessionUpdate': 'agent_thought_chunk',
                                                     'content': {'type': 'text', 'text': '分析'}}})
            on_update({'sessionId': 'sid', 'update': {'sessionUpdate': 'agent_message_chunk',
                                                     'content': {'type': 'text', 'text': '结果'}}})
            return {'stopReason': 'end_turn', 'usage': {'size': 2000, 'used': 300}}

        with metering.capture() as sample:
            metering.reported_model('gemini-4-neon')
            self.assertEqual(self.acp_turn(request), '结果')
        self.assertEqual(sample, dict(model='gemini-4-neon',
                                      input=metering.estimate_tokens('[user]\n' + self.messages[0]['content']),
                                      output=3, thought=3, estimated=True))

    def test_codex_estimates_thought_and_reply_without_usage(self):
        role = Role(id='lead', name='Lead', description='', system='', provider='codex')

        def request(method, _params, **kwargs):
            if method == 'thread/start':
                return {'thread': {'id': 't'}, 'model': 'codex-mock'}
            watch = kwargs['on_update']
            watch({'method': 'item/reasoning/textDelta', 'params': {'threadId': 't', 'delta': '分析'}})
            watch({'method': 'item/completed', 'params': {'threadId': 't',
                                                          'item': {'type': 'agentMessage', 'text': '结果'}}})
            watch({'method': 'turn/completed', 'params': {'threadId': 't', 'turn': {'status': 'completed'}}})
            return {}

        with patch('connectors.CodexServer') as factory, metering.capture() as sample:
            factory.return_value.request.side_effect = request
            self.assertEqual(connectors.codex_chat(role, self.messages), '结果')
        self.assertEqual(sample['model'], 'codex-mock')
        self.assertTrue(sample['estimated'])
        self.assertGreater(sample['input'], 0)
        self.assertEqual((sample['output'], sample['thought']), (3, 3))

    def test_opencode_serve_uses_final_tokens_or_estimates_missing_usage(self):
        role = Role(id='lead', name='Lead', description='', system='', provider='opencode_serve')
        placeholder = {'type': 'assistant', 'id': 'a', 'tokens': {'input': 0, 'output': 0}}
        assistant = {'type': 'assistant', 'id': 'a', 'model': {'modelID': 'serve-mock'},
                     'finish': 'stop', 'time': {'completed': 1}, 'content': [
            {'type': 'reasoning', 'text': '分析'},
            {'type': 'text', 'text': '结果'},
        ]}
        for actual in (False, True):
            with self.subTest(actual=actual), metering.capture() as sample, patch.multiple(
                providers, _OC_SERVE_SESSIONS={},
            ), patch('providers._read_opencode_serve_password', return_value='mock'), patch(
                'providers._oc_serve_http',
            ) as request, patch('providers.time.sleep'):
                ready = dict(assistant, tokens={'input': 100, 'output': 7, 'reasoning': 4}) if actual else assistant
                responses = [(201, {'id': 's'}, {}), (202, {}, {})]
                if actual:
                    responses.append((200, {'data': [placeholder]}, {}))
                responses.append((200, {'data': [ready]}, {}))
                request.side_effect = responses
                self.assertEqual(providers.opencode_serve_chat(role, self.messages), '结果')
                if actual:
                    self.assertEqual(sample, dict(model='serve-mock', input=100, output=7, thought=4))
                else:
                    self.assertEqual(sample['model'], 'serve-mock')
                    self.assertTrue(sample['estimated'])
                    self.assertEqual((sample['output'], sample['thought']), (3, 3))

    @staticmethod
    def api_role(provider, stream_reply, **overrides):
        return SimpleNamespace(provider=provider, model='configured-model', endpoint='https://example.com/v1',
                               api_key_env=None, thinking=None, session_id='sid', stream_reply=stream_reply,
                               **overrides)

    def acp_turn(self, request):
        role = Role(id='lead', name='Lead', description='', system='', provider='acp')
        return providers._run_acp_prompt_turn(
            SimpleNamespace(request=request), 'sid', Path('deliveries'), role, self.messages,
            allow_cu=False, perm_handler=None, cancel_check=None,
        )
