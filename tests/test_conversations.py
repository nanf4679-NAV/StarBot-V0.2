import json
from pathlib import Path
import tempfile
import time
import unittest
from unittest.mock import patch

from connectors import api_chat
from engine import Store, Workbench, read_roles


class ConversationTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.seen = []
        def model(role, phase, messages, *_):
            self.seen.append((role.id, phase, role.session_id, messages))
            if phase == 'conversation' and messages[-1]['content'] == '帮我找人整理刚聊的想法':
                return json.dumps({'delegate':'builder', 'task':'整理我们聊过的点子'})
            return '回复'
        self.app = Workbench(Store(Path(folder.name) / 'chat.db'), read_roles(Path(__file__).parents[1]/'roles.json'), model)

    def send(self, **fields):
        job = self.app.start(dict(runtime='configured', local=False, **fields))
        for _ in range(300):
            run = self.app.store.get(job)
            if run['status'] != 'running':
                self.assertEqual(run['status'], 'done', run['error'])
                return run
            time.sleep(.01)
        self.fail('会话未结束')

    def test_lead_dispatch_and_followup_share_context_and_session(self):
        base = dict(mode='chat', room='role:lead', role='lead', lead_routing=True)
        first = self.send(**base, prompt='今天有个想法')
        job = self.send(**base, prompt='帮我找人整理刚聊的想法', previous=first['id'])
        self.assertEqual(job['mode'], 'dispatch')
        self.assertEqual(job['roles'], ['lead','builder'])
        self.send(**base, prompt='他整理好了吗？', previous=job['id'])
        self.assertEqual(len(self.seen[-1][-1]), 6)
        self.assertEqual(len({call[2] for call in self.seen}), 1)
        sid = self.seen[0][2]
        self.send(mode='chat', room='role:builder', role='builder', prompt='私下聊聊')
        self.assertNotEqual(self.seen[-1][2], sid)

    def test_group_remembers_previous_turn_across_mentions(self):
        first = self.send(mode='group', room='group:team', prompt='大家聊聊')
        second = self.send(mode='group', room='group:team', prompt='@调研员 你怎么看？', previous=first['id'])
        self.assertEqual(second['roles'], ['research'])
        self.assertEqual(len(self.seen[-1][-1]), 4)
        self.assertIn('验证员',self.seen[-1][-1][2]['content'])

    def test_opencode_go_uses_subscription_route_and_room_header(self):
        from dataclasses import replace
        role = replace(self.app.roles['research'], provider='opencode', model='sample', thinking=None, session_id='test-room')
        with patch('connectors.http.client.HTTPSConnection') as conn:
            http = conn.return_value
            http.getresponse.return_value.status = 200
            http.getresponse.return_value.read.return_value = b'{"choices":[{"message":{"content":"ok"}}]}'
            self.assertEqual(api_chat(role, [{'role':'user','content':'sample'}], lambda _: 'test'), 'ok')
            conn.assert_called_once_with('opencode.ai',443,timeout=180)
            method,path,_,headers = http.request.call_args.args
            self.assertEqual((method,path), ('POST','/inference/go/openai/v1/chat/completions'))
            self.assertEqual(headers['x-opencode-session'],'test-room')
            self.assertTrue(headers['User-Agent'].startswith('AgyWorkbench/'))
