import tempfile
import threading
import unittest
from concurrent.futures import ThreadPoolExecutor
from dataclasses import replace
from pathlib import Path

from engine import RequestError, Store, Workbench, read_roles


class VoiceTaskTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.store = Store(Path(temp.name) / 'workbench.sqlite3')
        roles = read_roles(Path(__file__).parents[1] / 'roles.json')
        self.calls = []
        self.release = threading.Event()

        def model(role, phase, messages, local, runtime):
            self.calls.append((role.id, phase, runtime, messages[-1]['content']))
            self.release.wait(3)
            return '本周六下午见。'

        self.app = Workbench(self.store, roles, model)
        self.payload = dict(action='dispatch', key='conversation.1:call-1', worker='writer', task='写一句周末邀约。')

    def wait_done(self, run_id):
        import time
        for _ in range(150):
            result = self.app.voice_status(run_id)
            if result['status'] != 'running':
                return result
            time.sleep(.02)
        self.fail('任务没有按时结束')

    def test_repeated_call_and_status(self):
        self.assertEqual(self.app.voice_task({'action':'status'}), {'status':'empty'})
        try:
            with ThreadPoolExecutor(max_workers=3) as pool:
                receipts = list(pool.map(self.app.voice_task, [self.payload]*3))
            job = receipts[0]
            self.assertEqual({r['id'] for r in receipts}, {job['id']})
            self.assertEqual((job['status'], job['assignee']), ('running','撰稿员'))
            with self.assertRaises(RequestError):
                self.app.voice_task(dict(self.payload, task='另一项工作'))
        finally:
            self.release.set()
        result = self.wait_done(job['id'])
        self.assertEqual((result['status'], result['result']), ('done','本周六下午见。'))
        self.assertEqual(self.calls, [('writer','work','configured',self.payload['task'])])
        self.assertEqual(self.store.get(job['id'])['roles'], ['writer'])
        self.assertEqual(self.app.voice_task({'action':'status'}), result)

    def test_reject_unknown_or_demo_member_and_private_run(self):
        self.app.roles['writer'] = replace(self.app.roles['writer'], provider='demo')
        for changed in [dict(worker='unknown'), dict(worker='writer'), dict(task=' '), dict(key='*'), dict(action='machine')]:
            with self.assertRaises(RequestError):
                self.app.voice_task(dict(self.payload, **changed))
        private = self.store.create('chat','私人消息','configured',False,['lead'],None)
        with self.assertRaises(RequestError):
            self.app.voice_status(private)
        self.assertEqual(self.app.voice_status(), {'status':'empty'})
        self.assertEqual(self.calls, [])

