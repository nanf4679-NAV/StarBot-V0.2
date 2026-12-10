from dataclasses import replace
import os
from pathlib import Path
import tempfile
import time
import unittest

from engine import Workbench, Store, read_roles
from machine import Toolbox, Workspace, ToolError
from providers import acp_result, ProviderError


class MachineTests(unittest.TestCase):
    def setUp(self):
        base = tempfile.TemporaryDirectory()
        self.addCleanup(base.cleanup)
        self.root = Path(base.name) / 'workspace'
        self.root.mkdir()
        self.state = Path(base.name) / 'app'
        self.toolbox = Toolbox(self.state / 'machine.json')
        self.toolbox.choose(self.root)
        self.store = Store(self.state / 'test.sqlite3')
        self.roles = read_roles(Path(__file__).parents[1] / 'roles.json')

    def wait(self, condition):
        for _ in range(250):
            if result := condition():
                return result
            time.sleep(0.015)
        self.fail('condition did not become true')

    def finish(self, job):
        def completed():
            run = self.store.get(job)
            return run if run['status'] != 'running' else None
        return self.wait(completed)

    def submit(self, app, tool):
        return app.start({'mode': 'machine', 'runtime': 'manual', 'local': True, 'tool': tool})

    def test_read_stays_in_workspace_and_rejects_ads(self):
        (self.root / 'local.txt').write_text('本机数据', encoding='utf-8')
        (self.root.parent / 'private.txt').write_text('outside', encoding='utf-8')
        workspace = Workspace(self.root)
        self.assertEqual(workspace.execute(workspace.prepare({'op': 'read', 'path': 'local.txt'})), '本机数据')
        for bad in ('../private.txt', 'C:/private.txt', 'local.txt:private', '//host/share/test'):
            with self.subTest(bad=bad), self.assertRaises(ToolError):
                workspace.prepare({'op': 'read', 'path': bad})

    def test_write_waits_for_one_exact_approval_and_logs(self):
        job = self.submit(Workbench(self.store, self.roles, toolbox=self.toolbox),
                          {'op': 'write', 'path': '本机.txt', 'text': '经过批准'})
        pending = self.wait(lambda: self.toolbox.pending(job))
        self.assertFalse((self.root / '本机.txt').exists())
        self.assertEqual(pending['tool']['text'], '经过批准')
        with self.assertRaises(ToolError):
            self.toolbox.decide('different-run', pending['id'], True)
        self.toolbox.decide(job, pending['id'], True)
        self.assertEqual(self.finish(job)['status'], 'done')
        self.assertEqual((self.root / '本机.txt').read_text(encoding='utf-8'), '经过批准')
        with self.assertRaises(ToolError):
            self.toolbox.decide(job, pending['id'], True)
        self.assertIn('tool_approved', [item['phase'] for item in self.store.get(job)['events']])

    @unittest.skipUnless(os.name == 'nt', 'Windows PowerShell')
    def test_rejected_command_does_not_execute_and_approved_command_does(self):
        app = Workbench(self.store, self.roles, toolbox=self.toolbox)
        action = {'op': 'powershell', 'script': "Set-Content -LiteralPath test.txt -Value 'OK'"}
        first = self.submit(app, action)
        pending = self.wait(lambda: self.toolbox.pending(first))
        self.toolbox.decide(first, pending['id'], False)
        self.assertEqual(self.finish(first)['status'], 'failed')
        self.assertFalse((self.root / 'test.txt').exists())
        second = self.submit(app, action)
        pending = self.wait(lambda: self.toolbox.pending(second))
        self.toolbox.decide(second, pending['id'], True)
        self.assertEqual(self.finish(second)['status'], 'done')
        self.assertEqual((self.root / 'test.txt').read_text().strip(), 'OK')

    def test_cloud_role_never_gets_a_tool_result(self):
        (self.root / 'local.txt').write_text('PRIVATE_TOOL_PAYLOAD', encoding='utf-8')
        self.roles['builder'] = replace(self.roles['builder'], provider='grok', model='test-model', tools=('read',))
        calls = []

        def cloud(role, phase, messages, local, runtime):
            calls.append(messages)
            return '{"op":"read","path":"local.txt"}'

        app = Workbench(self.store, self.roles, cloud, toolbox=self.toolbox)
        job = app.start({'mode': 'machine', 'runtime': 'configured', 'role': 'builder',
                         'prompt': '读取 local.txt', 'local': False})
        self.assertEqual(self.finish(job)['result'], 'PRIVATE_TOOL_PAYLOAD')
        self.assertEqual(len(calls), 1)
        self.assertNotIn('PRIVATE_TOOL_PAYLOAD', str(calls))
        self.assertNotIn(str(self.root), str(calls))

    @unittest.skipUnless(os.name == 'nt', 'Windows PowerShell')
    def test_command_output_is_visible_while_command_is_running(self):
        app = Workbench(self.store, self.roles, toolbox=self.toolbox)
        job = self.submit(app, {'op': 'powershell',
                                'script': "[Console]::WriteLine('FIRST'); Start-Sleep -Seconds 2; [Console]::WriteLine('SECOND')"})
        approval = self.wait(lambda: self.toolbox.pending(job))
        self.toolbox.decide(job, approval['id'], True)
        live = self.wait(lambda: app.output(job))
        self.assertIn('FIRST', live[0]['text'])
        self.assertNotIn('SECOND', live[0]['text'])
        self.assertEqual(self.store.get(job)['status'], 'running')
        result = self.finish(job)['result']
        self.assertEqual(result.splitlines(), ['FIRST', 'SECOND'])
        self.assertFalse(app.output(job))

    def test_acp_receives_complete_turn_in_isolated_workspace_by_default(self):
        calls = []

        def provider(role, phase, messages, local, runtime):
            calls.append((role.workspace, phase, messages))
            return '{"op":"read","path":"local.txt"}'

        app = Workbench(self.store, self.roles, provider, toolbox=self.toolbox)
        job = app.start({'mode': 'chat', 'runtime': 'configured', 'role': 'lead', 'room': 'role:lead',
                         'prompt': '查看本机是否有 local.txt', 'local': False})
        self.assertEqual(self.finish(job)['result'], '{"op":"read","path":"local.txt"}')
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0][:2], (None, 'chat'))
        self.assertNotIn(str(self.root), str(calls))

    def test_local_role_uses_output_in_a_followup(self):
        self.roles['builder'] = replace(self.roles['builder'], provider='ollama', tools=('read',))
        (self.root / 'local.txt').write_text('LOCAL_RESULT', encoding='utf-8')
        calls = []

        def provider(role, phase, messages, local, runtime):
            calls.append(list(messages))
            if len(calls) == 1:
                return '{"op":"read","path":"local.txt"}'
            return '{"reply":"已读取并处理本机文件"}'

        app = Workbench(self.store, self.roles, provider, toolbox=self.toolbox)
        job = app.start({'mode': 'machine', 'runtime': 'configured', 'role': 'builder',
                         'prompt': '读取 local.txt', 'local': True})
        self.assertEqual(self.finish(job)['result'], '已读取并处理本机文件')
        self.assertNotIn('LOCAL_RESULT', str(calls[0]))
        self.assertIn('LOCAL_RESULT', str(calls[1]))

    def test_acp_credit_notice_is_a_failure(self):
        with self.assertRaisesRegex(ProviderError, '点数余额不足'):
            acp_result(['\n⚠ Your AI credits', ' balance is too low to continue.\n'])


if __name__ == '__main__':
    unittest.main()
