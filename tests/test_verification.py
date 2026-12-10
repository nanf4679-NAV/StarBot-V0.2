from contextlib import closing
from dataclasses import replace
from datetime import datetime, timezone
import json
import os
from pathlib import Path
from tempfile import TemporaryDirectory
import time
import unittest
from unittest.mock import patch

from engine import Store, Workbench, read_roles
from providers import VerificationRequired, acp_chat, acp_result
from verification import NOTICE, challenge_for_turn, google_challenge


class VerificationTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.roles = read_roles(Path(__file__).resolve().parents[1]/'roles.json')
        self.store = Store(self.root/'work.sqlite3')

    def test_acp_split_notice_does_not_stream_as_reply(self):
        streamed = []
        role = replace(self.roles['lead'], stream_reply=streamed.append, model=None, thinking=None)
        def request(method, params, on_update=None, **kwargs):
            if method == 'initialize': return {'protocolVersion':1}
            if method == 'session/new': return {'sessionId':'test'}
            for chunk in ('⚠', '️ Veri','fication Required'):
                on_update({'sessionId':'test','update':{'sessionUpdate':'agent_message_chunk','content':{'type':'text','text':chunk}}})
            return {'stopReason':'end_turn'}
        with patch('providers.ACP') as client:
            client.return_value.request.side_effect = request
            with self.assertRaises(VerificationRequired):
                acp_chat(role, [{'role':'user','content':'test'}])
        self.assertEqual(streamed, [])
        self.assertEqual(acp_result(['Verification Required means a check is needed.']), 'Verification Required means a check is needed.')

    def test_group_attempts_once_then_continues_other_backends(self):
        calls = []
        def provider(role, phase, msgs, *_):
            calls.append((role.id, msgs))
            if role.provider=='acp':
                raise VerificationRequired()
            return role.id + ' answered'
        app = Workbench(self.store,self.roles,provider)
        def send(**extra):
            job = app.start(dict(mode='group',runtime='configured',local=False,room='group:team',**extra))
            for _ in range(300):
                run = self.store.get(job)
                if run['status']!='running': return run
                time.sleep(.01)
            self.fail('group did not finish')
        run = send(prompt='hi')
        self.assertEqual(run['status'],'partial')
        self.assertEqual([x[0] for x in calls],['lead','builder','companion','companion2'])
        self.assertEqual(sum(e['phase']=='verification_skipped' for e in run['events']),4)
        self.assertNotIn(NOTICE,run['result'])
        self.assertTrue(all(NOTICE not in m['content'] for _,msgs in calls for m in msgs))
        self.assertEqual(send(prompt='@builder hi again',previous=run['id'])['status'],'done')
        self.assertIn('companion2 answered',calls[-1][1][2]['content'])
        self.assertEqual(send(prompt='@research hello')['error'],NOTICE)
        self.assertEqual(calls[-1][0],'research')

    def test_history_repair_is_targeted_and_idempotent(self):
        marker = '⚠ Verification Required'
        run = self.store.create('group','hi','configured',False,['lead','builder'],None,room='group:team')
        for who,source in [('lead','Antigravity ACP'),('builder','Codex App Server')]:
            self.store.event(run,who,'active','group · '+source+' · model')
            self.store.event(run,who,'group',marker)
        self.store.finish(run,'done','## 总管\n\n'+marker+'\n\n## 实施员\n\n'+marker)
        for _ in range(2): self.store.repair_verification_notices()
        fixed=self.store.get(run)
        self.assertEqual(fixed['status'],'partial')
        self.assertEqual(fixed['result'],'## 实施员\n\n'+marker)
        self.assertEqual([e['phase'] for e in fixed['events']],['active','verification_required','active','group'])

    def test_challenge_comes_from_correlated_structured_google_error(self):
        url='https://accounts.google.com/v3/signin/continue?plt=test&continue=https%3A%2F%2Fdevelopers.google.com%2F'
        def error(address):
            return json.dumps({'@type':'type.googleapis.com/google.rpc.ErrorInfo','reason':'VALIDATION_REQUIRED',
                'domain':'cloudcode-pa.googleapis.com','metadata':{'validation_url':address}})
        log=self.root/'acp-server-test.log'
        log.write_text(error(url),'utf8')
        stamp=datetime.now(timezone.utc).timestamp()
        os.utime(log,(stamp,stamp))
        def events(at): return [{'phase':'verification_required','time':datetime.fromtimestamp(at,timezone.utc).isoformat()}]
        self.assertEqual(challenge_for_turn(events(stamp),self.root),url)
        self.assertIsNone(challenge_for_turn(events(stamp-90),self.root))
        self.assertIsNone(google_challenge(url))
        for bad in [url.replace('accounts.google.com','other.example'),url.replace('developers.google.com','other.example'),
                    url.replace('/v3/signin/continue','/redirect'), url.replace('https:','http:',1)]:
            self.assertIsNone(google_challenge(error(bad)))
