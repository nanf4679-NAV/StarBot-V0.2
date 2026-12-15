"""Isolated covers for interrupted setup, PC handoff and turn-scoped consent."""
from pathlib import Path
import time
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import app
import engine
from machine import Toolbox
from permissions import acp_action, acp_once_option, is_safe_shell_command


class RunnerLifecycleTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.store = engine.Store(self.root / 'test.sqlite3')
        self.box = Toolbox(self.root / 'machine.json', default=self.root / 'work')
        self.calls = []
        self.roles = engine.read_roles(app.ROOT / 'roles.json')
        self.wb = engine.Workbench(self.store, self.roles, provider=self.provider, toolbox=self.box)

    def provider(self, role, phase, messages, local, runtime):
        self.calls.append(role.id)
        return 'sample'

    def wait(self, rid, *, pending=False):
        for _ in range(350):
            run = self.store.get(rid)
            if pending:
                if approval := self.box.pending(rid):
                    return approval
            elif run['status'] in engine.FINISHED and rid not in self.wb.running_ids:
                return run
            time.sleep(.01)
        self.fail('unresolved run ' + rid)

    def deferred(self, **options):
        return self.store.create('chat', '把笔记分组', 'configured', False, ['writer'], None, room='role:writer',
                                 origin_host='server', execution_host='desktop', deferred_payload=options)

    def test_preparation_error_does_not_leak_every_available_slot(self):
        with patch.object(self.wb.attachments, 'build_model_inputs', side_effect=ValueError('bad upload')), \
                self.assertLogs(level='ERROR'):
            for _ in range(10):
                rid = self.wb.start({'mode': 'chat', 'room': 'role:writer', 'role': 'writer',
                                     'local': False, 'runtime': 'configured', 'prompt': '检查附件'})
                self.assertEqual(self.wait(rid)['status'], 'failed')
                self.assertNotIn(rid, self.wb.live_output)
        self.assertFalse(self.calls)
        self.assertTrue(all(self.wb.slots.acquire(blocking=False) for _ in range(8)))
        self.assertFalse(self.wb.slots.acquire(blocking=False))

    def test_saturated_pc_does_not_strand_claim(self):
        rid = self.deferred()
        with patch.object(self.wb.slots, 'acquire', return_value=False):
            self.assertTrue(self.wb.resume_for_pc(rid))
            run = self.wait(rid)
        self.assertEqual(run['status'], 'failed')
        self.assertIn('没有执行', run['error'])
        self.assertFalse(self.wb.resume_for_pc(rid))
        self.assertFalse(self.calls)

    def test_relay_desktop_request_needs_local_consent(self):
        for flags in (dict(computer_use=True), dict(allow_edits=True, allow_cloud_tools=True)):
            rid = self.deferred(**flags, auto_approve=True)
            self.assertTrue(self.wb.resume_for_pc(rid))
            approval = self.wait(rid, pending=True)
            self.assertFalse(self.box.is_auto_approved(rid))
            self.assertEqual(approval['target'], str(self.box.snapshot().root))
            self.assertFalse(self.wb.resume_for_pc(rid))
            self.box.decide(rid, approval['id'], False)
            self.assertEqual(self.wait(rid)['status'], 'failed')
            self.assertFalse(self.calls)

    def test_handoff_rejects_non_boolean_permissions(self):
        rid = self.deferred(computer_use='false')
        self.assertTrue(self.wb.resume_for_pc(rid))
        self.assertEqual(self.wait(rid)['status'], 'failed')
        self.assertFalse(self.box.pending(rid))
        self.assertFalse(self.calls)

    def test_server_cannot_store_remote_auto_approval(self):
        host = engine.Workbench(self.store, self.roles, provider=self.provider,
                                host_kind='server', defer_online_to_pc=lambda: True)
        rid = host.start({'mode': 'chat', 'room': 'role:writer', 'role': 'writer', 'local': False,
                          'runtime': 'configured', 'prompt': '操作本机', 'computer_use': True,
                          'auto_approve': True})
        self.assertFalse(self.store.get(rid)['deferred_payload']['auto_approve'])

    def test_acp_single_turn_consent_never_persists(self):
        always = {'optionId': 'persistent', 'kind': 'allow_always'}
        once = {'optionId': 'single', 'kind': 'allow_once'}
        self.assertIsNone(acp_once_option([always]))
        self.assertIsNone(acp_once_option([None, {'kind': 'reject_once', 'optionId': 'deny'}]))
        self.assertEqual(acp_once_option([always, once]), 'single')

    def test_acp_policy_uses_complete_structured_input(self):
        script = 'Get-Location' + ' ' * 630 + '; custom-action'
        command, readonly = acp_action(dict(kind='execute', title='Get-Location',
                                           rawInput={'CommandLine': script}))
        self.assertFalse(readonly)
        self.assertFalse(is_safe_shell_command(command))
        self.assertEqual(command, script)
        self.assertEqual(acp_action(dict(kind='read', rawInput={'command': 'custom-action'})), ('', False))
        self.assertEqual(acp_action(dict(kind='other', title='starry-builtin-tools')), ('', False))
        self.assertEqual(acp_action(dict(kind='read', rawInput={'path': 'notes.md'})), ('', True))

