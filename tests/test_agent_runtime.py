from dataclasses import replace
import json
from pathlib import Path
import tempfile
import time
import unittest

from agent_loop import Artifacts, ToolError, calculate, run_turn
from engine import Workbench, Store, read_roles
from machine import Toolbox


class AgentRuntimeTests(unittest.TestCase):
    def test_calculator_evaluates_arithmetic_only(self):
        self.assertEqual(calculate('17 + 43 + 29'), '89')
        self.assertEqual(calculate('-(2.5 + 4.5) / 2'), '-3.5')
        for text in ('1 / 0', '2**100000000', '__import__("os")'):
            with self.assertRaises(ToolError):
                calculate(text)

    def test_tool_budget_preserves_a_final_response_turn(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            box = Toolbox(root / 'prefs.json', default=root / 'input')
            (root / 'input/source.txt').write_text('work', encoding='utf-8')
            roles = read_roles(Path(__file__).parents[1] / 'roles.json')
            requests = []

            def provider(role, phase, messages, local, runtime):
                requests.append(role.tools)
                return '{"op":"read","path":"source.txt"}' if role.tools else '{"reply":"已读取"}'

            run = '1' * 32
            turn = run_turn(roles['research'], 'work', [{'role': 'system', 'content': '研究'},
                            {'role': 'user', 'content': '读取'}], provider, box.snapshot(), box,
                            Artifacts(root / 'artifacts', run), run, lambda *args: None)
            self.assertEqual(turn.reply, '已读取')
            self.assertEqual(len(requests), 6)
            self.assertFalse(requests[-1])

    def test_swarm_reads_real_file_publishes_and_verifies_artifact(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            workspace = root / 'input'
            workspace.mkdir()
            (workspace / 'inventory.txt').write_text('BLUE=43', encoding='utf-8')
            box = Toolbox(root / 'prefs.json')
            box.choose(workspace)
            roles = read_roles(Path(__file__).parents[1] / 'roles.json')
            for role in roles.values():
                roles[role.id] = replace(role, provider='llamacpp')
            steps = {}

            def provider(role, phase, messages, local, runtime):
                self.assertEqual((local, runtime), (True, 'configured'))
                if phase == 'plan':
                    return '{"research":"读取库存","builder":"用库存原文生成交付"}'
                if phase == 'finish':
                    return '已完工。'
                step = steps.get(phase, 0)
                if phase == 'agent_work':
                    key = (role.id, phase)
                    step = steps.get(key, 0)
                    steps[key] = step + 1
                    if not step:
                        return '{"op":"read","path":"inventory.txt"}'
                    if role.id == 'research':
                        self.assertIn('BLUE=43', messages[-1]['content'])
                        return '{"reply":"库存为 43。"}'
                    if step == 1:
                        self.assertIn('BLUE=43', messages[-1]['content'])
                        return '{"op":"artifact_write","name":"report.txt","text":"BLUE=43"}'
                    return '{"reply":"已生成 report.txt"}'
                if phase == 'agent_verify':
                    steps[phase] = step + 1
                    if not step:
                        return '{"op":"artifact_read","name":"report.txt"}'
                    self.assertIn('BLUE=43', messages[-1]['content'])
                    return '{"reply":"已读取 report.txt，库存 43。","verdict":"pass","evidence":[{"file":"report.txt","quote":"BLUE=43"}]}'
                self.fail(f'unexpected role phase {phase}')

            store = Store(root / 'db.sqlite3')
            artifact_root = root / 'artifacts'
            app = Workbench(store, roles, provider, toolbox=box, artifact_root=artifact_root)
            run = app.start({'mode': 'swarm', 'runtime': 'configured', 'local': True, 'prompt': '读取真实库存并保存。'})
            for _ in range(300):
                result = store.get(run)
                if result['status'] != 'running':
                    break
                time.sleep(0.01)
            self.assertEqual(result['status'], 'done', result.get('error'))
            self.assertEqual((artifact_root / run / 'report.txt').read_text(encoding='utf-8'), 'BLUE=43')
            self.assertIn('检验', ''.join(item['text'] for item in result['events'] if item['phase'] == 'verification_pass'))

    def test_artifact_cannot_escape_task_directory_or_overwrite_another_role(self):
        with tempfile.TemporaryDirectory() as folder:
            collection = Artifacts(Path(folder), 'a' * 32)
            collection.write('builder', 'result.md', 'one')
            for bad in ('../out.txt', 'C:\\out.txt', 'file.exe', 'notes.txt:stream'):
                with self.subTest(bad=bad), self.assertRaises(ToolError):
                    collection.write('builder', bad, 'content')
            with self.assertRaises(ToolError):
                collection.write('research', 'result.md', 'two')
            self.assertEqual(collection.read('result.md'), 'one')
            collection.write('builder', 'result.md', 'three')
            self.assertEqual(collection.read('result.md'), 'three')


if __name__ == '__main__':
    unittest.main()
