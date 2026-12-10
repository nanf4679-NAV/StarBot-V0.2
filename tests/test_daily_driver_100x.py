"""Comprehensive unit tests for StarBot 100X Daily-Driver upgrade:
1. Claude Code-level coding tools (edit_file, delete_file, read_file_lines, search_workspace_text, git_tool, todo_write)
2. Native image generation + binary artifact streaming (?raw=1) via HTTP
3. Computer Use scroll unit normalization & Headless Browser default
4. Universal plugin compatibility (HTTP/SSE MCP, YAML frontmatter Skills + $ARGUMENTS, RuleManager, Cross-Agent Importer)
5. Subagent-First orchestration (4 modes off/low/high/custom, ConcurrencyGate, RunBudget, live+summary events, HTTP config)
"""

from base64 import b64encode
import ctypes
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from agent_extensions import McpManager, RuleManager, SkillManager, parse_frontmatter_markdown
from agent_importers import import_external_items, scan_external_agents
import app as workbench_app
from browser_agent import BrowserAgent
from checkpoints import CheckpointManager
import computer_use
from engine import read_roles
from image_gen import generate_image_bytes
import machine
from machine import Toolbox, Workspace
from subagent_pool import (
    SubagentConfigStore,
    SubagentConcurrencyGate,
    SubagentRunBudget,
    build_subagent_policy_prompt,
    run_parallel_subagents,
)


TINY_PNG = (
    b'\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR\x00\x00\x00\x01\x00\x00\x00\x01'
    b'\x08\x06\x00\x00\x00\x1f\x15\xc4\x89\x00\x00\x00\nIDATx\x9cc\x00\x01'
    b'\x00\x00\x05\x00\x01\r\n-\xb4\x00\x00\x00\x00IEND\xaeB`\x82'
)


class CodingToolsTest(unittest.TestCase):
    def test_edit_file_unique_crlf_and_multimatch_guard(self):
        with tempfile.TemporaryDirectory() as td:
            ws_path = Path(td)
            ws = Workspace(ws_path)
            f = ws_path / 'sample.py'
            f.write_bytes(b'def greet():\r\n    msg = "hello"\r\n    return msg\r\n')

            _, _, _, cnt, first_line = machine.edit_file_text(ws, 'sample.py', 'msg = "hello"', 'msg = "starbot"')
            self.assertEqual(cnt, 1)
            self.assertEqual(first_line, 2)
            raw = f.read_bytes()
            self.assertIn(b'msg = "starbot"\r\n', raw)

            f.write_text('alpha = 1\nbeta = 1\ngamma = 1\n', encoding='utf-8')
            with self.assertRaises(machine.ToolError) as ctx:
                machine.edit_file_text(ws, 'sample.py', '= 1', '= 2', replace_all=False)
            self.assertIn('3 处', str(ctx.exception))

            _, _, _, cnt2, _ = machine.edit_file_text(ws, 'sample.py', '= 1', '= 2', replace_all=True)
            self.assertEqual(cnt2, 3)
            self.assertEqual(f.read_text(encoding='utf-8').count('= 2'), 3)

    def test_read_file_lines_and_large_file_support(self):
        with tempfile.TemporaryDirectory() as td:
            ws_path = Path(td)
            ws = Workspace(ws_path)
            lines = [f'line_{i:04d} payload' for i in range(1, 2001)]
            (ws_path / 'big.txt').write_text('\n'.join(lines) + '\n', encoding='utf-8')
            out = machine.read_file_lines(ws, 'big.txt', start_line=100, end_line=105)
            self.assertIn('第 100-105 行（共 2000 行）', out)
            self.assertIn('  100: line_0100 payload', out)
            self.assertIn('  105: line_0105 payload', out)
            self.assertNotIn('  106:', out)

    def test_search_workspace_text_regex_glob_and_context(self):
        with tempfile.TemporaryDirectory() as td:
            ws_path = Path(td)
            ws = Workspace(ws_path)
            (ws_path / 'a.py').write_text('one\ndef foo_bar(x):\n    return x + 1\n', encoding='utf-8')
            (ws_path / 'b.md').write_text('def foo_bar(x):\n', encoding='utf-8')
            out = computer_use.search_workspace_text(
                ws, r'def\s+foo_\w+', regex=True, glob_pattern='*.py', context_lines=1
            )
            self.assertIn('a.py', out)
            self.assertNotIn('b.md', out)
            self.assertIn('return x + 1', out)

    def test_git_tool_read_status_and_write_guard(self):
        with tempfile.TemporaryDirectory() as td:
            ws_path = Path(td)
            ws = Workspace(ws_path)
            subprocess.run(['git', 'init'], cwd=ws_path, check=True, capture_output=True)
            (ws_path / 'hello.txt').write_text('hi\n', encoding='utf-8')
            out = machine.run_git_command(ws, 'status')
            self.assertIn('hello.txt', out)
            with self.assertRaises(machine.ToolError):
                machine.run_git_command(ws, 'push')

    def test_edit_and_delete_file_with_diff_checkpoint_rollback(self):
        with tempfile.TemporaryDirectory() as td:
            ws_path = Path(td) / 'ws'
            data = Path(td) / 'data'
            ws_path.mkdir()
            data.mkdir()
            ws = Workspace(ws_path)
            (ws_path / 'demo.txt').write_text('before line\n', encoding='utf-8')
            cpm = CheckpointManager(data)

            target_f = ws_path / 'demo.txt'
            before_bytes = target_f.read_bytes()
            _, before, after, _, _ = machine.edit_file_text(ws, 'demo.txt', 'before line', 'after line')
            cp = cpm.record_file_change(
                run_id='r1', role_id='lead', workspace_root=ws_path,
                target_path=target_f, before_exists=True, before_bytes=before_bytes, after_text=after,
            )
            self.assertEqual(after.replace('\r\n', '\n'), 'after line\n')
            self.assertTrue(cp['checkpoint_id'])

            target_f.unlink()
            self.assertFalse(target_f.exists())

            # 外部手动删除后默认触发回滚冲突保护，明确传 force=True 后恢复原件
            from checkpoints import RollbackConflictError
            with self.assertRaises(RollbackConflictError):
                cpm.rollback(cp['checkpoint_id'])
            cpm.rollback(cp['checkpoint_id'], force=True)
            self.assertEqual(target_f.read_text(encoding='utf-8'), 'before line\n')


class ImageGenAndBrowserComputerUseTest(unittest.TestCase):
    def test_image_gen_mock_and_http_endpoints_end_to_end(self):
        class _ImgHandler(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_POST(self):
                length = int(self.headers.get('Content-Length', '0'))
                body = json.loads(self.rfile.read(length).decode('utf-8'))
                payload = {
                    'data': [{
                        'b64_json': b64encode(TINY_PNG).decode('ascii'),
                        'revised_prompt': f"mocked:{body.get('prompt', '')}",
                    }]
                }
                raw = json.dumps(payload).encode('utf-8')
                self.send_response(200)
                self.send_header('Content-Type', 'application/json')
                self.send_header('Content-Length', str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)

        img_srv = ThreadingHTTPServer(('127.0.0.1', 0), _ImgHandler)
        img_port = img_srv.server_address[1]
        threading.Thread(target=img_srv.serve_forever, daemon=True).start()
        try:
            with tempfile.TemporaryDirectory() as td:
                root = Path(td)
                ws = root / 'ws'
                ws.mkdir()
                roles_cfg = root / 'roles.json'
                shutil.copyfile(ROOT / 'roles.json', roles_cfg)
                roles = read_roles(roles_cfg)
                box = Toolbox(root / 'machine.json', default=ws)
                srv = workbench_app.create_server(roles, root, port=0, toolbox=box, config=roles_cfg)
                wb = srv.workbench
                threading.Thread(target=srv.serve_forever, daemon=True).start()
                base = f'http://127.0.0.1:{srv.server_port}'
                hdr = {'X-Workbench-Token': srv.token, 'Content-Type': 'application/json'}

                def _get(path):
                    req = urllib.request.Request(base + path, headers=hdr)
                    with urllib.request.urlopen(req, timeout=5) as r:
                        return r.read(), r.headers.get('Content-Type', '')

                def _post(path, body):
                    req = urllib.request.Request(base + path, data=json.dumps(body).encode('utf-8'), headers=hdr, method='POST')
                    with urllib.request.urlopen(req, timeout=5) as r:
                        return json.loads(r.read().decode('utf-8'))

                try:
                    # 1. Configure image-gen via HTTP
                    ig = _post('/api/image-gen/config', {
                        'provider': 'custom',
                        'endpoint': f'http://127.0.0.1:{img_port}/v1',
                        'model': 'mock-flux',
                        'size': '1024x1024',
                    })
                    self.assertTrue(ig['ready'])
                    self.assertEqual(ig['model'], 'mock-flux')

                    # 2. Generate real PNG bytes against mock server
                    raw_img, mime, ext, meta = generate_image_bytes(
                        '一只赛博柴犬',
                        config_store=wb.image_gen_store,
                        connections=srv.connections,
                        size='1024x1024',
                    )
                    self.assertEqual(raw_img, TINY_PNG)
                    self.assertEqual(mime, 'image/png')
                    self.assertEqual(ext, '.png')
                    self.assertEqual(meta['model'], 'mock-flux')

                    # 3. Save artifact and fetch binary via GET /api/artifact?raw=1
                    run_id = 'a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4'
                    art_store = wb.artifacts(run_id)
                    art_store.path.mkdir(parents=True, exist_ok=True)
                    (art_store.path / 'gen.png').write_bytes(TINY_PNG)

                    raw_bytes, ctype = _get(f'/api/artifact?id={run_id}&name=gen.png&raw=1')
                    self.assertEqual(raw_bytes, TINY_PNG)
                    self.assertIn('image/png', ctype)

                    # 4. Verify GET/POST /api/subagents/config
                    sa0_raw, _ = _get('/api/subagents/config')
                    sa0 = json.loads(sa0_raw.decode('utf-8'))
                    self.assertEqual(sa0['mode'], 'high')
                    sa1 = _post('/api/subagents/config', {'mode': 'low', 'max_concurrency': 5})
                    self.assertEqual(sa1['mode'], 'low')
                    self.assertEqual(sa1['max_concurrency'], 5)

                    # 5. Verify GET/POST /api/agent-rules
                    (ws / 'CLAUDE.md').write_text('Use concise Chinese.\n', encoding='utf-8')
                    rules_raw, _ = _get('/api/agent-rules')
                    rules_data = json.loads(rules_raw.decode('utf-8'))
                    self.assertTrue(any('CLAUDE.md' in r['name'] for r in rules_data['rules']))
                finally:
                    srv.shutdown()
                    srv.server_close()
        finally:
            img_srv.shutdown()
            img_srv.server_close()

    def test_computer_use_scroll_normalization_and_headless_default(self):
        with tempfile.TemporaryDirectory() as td:
            bc = BrowserAgent(Path(td))
            self.assertFalse(bc.visible)

        sent_deltas = []

        def _fake_send(inputs):
            for inp in inputs:
                # Re-interpret DWORD mouseData as signed int32
                val = ctypes.c_int32(inp.u.mi.mouseData).value
                sent_deltas.append(val)

        with patch.object(computer_use, '_send_inputs', side_effect=_fake_send):
            computer_use.mouse_scroll_wheel(-3)
            computer_use.mouse_scroll_wheel(-360)
            computer_use.mouse_scroll_wheel(2)
            computer_use.mouse_scroll_wheel(240)

        self.assertEqual(sent_deltas, [-360, -360, 240, 240])


class CrossAgentPluginEcosystemTest(unittest.TestCase):
    def test_http_and_sse_mcp_probe_and_call(self):
        class _McpHttpHandler(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_POST(self):
                length = int(self.headers.get('Content-Length', '0'))
                req = json.loads(self.rfile.read(length).decode('utf-8'))
                method = req.get('method')
                rid = req.get('id', 1)
                if method == 'initialize':
                    resp = {'jsonrpc': '2.0', 'id': rid, 'result': {'protocolVersion': '2025-03-26', 'capabilities': {}}}
                elif method == 'tools/list':
                    resp = {
                        'jsonrpc': '2.0',
                        'id': rid,
                        'result': {
                            'tools': [{
                                'name': 'remote_ping',
                                'description': 'Ping remote HTTP MCP',
                                'inputSchema': {'type': 'object', 'properties': {'msg': {'type': 'string'}}},
                            }]
                        },
                    }
                elif method == 'tools/call':
                    msg = (req.get('params') or {}).get('arguments', {}).get('msg', '')
                    resp = {'jsonrpc': '2.0', 'id': rid, 'result': {'content': [{'type': 'text', 'text': f'pong:{msg}'}]}}
                else:
                    resp = {'jsonrpc': '2.0', 'id': rid, 'result': {}}

                if self.path.endswith('/sse'):
                    body = f'event: message\ndata: {json.dumps(resp)}\n\n'.encode('utf-8')
                    self.send_response(200)
                    self.send_header('Content-Type', 'text/event-stream')
                    self.send_header('Content-Length', str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                else:
                    body = json.dumps(resp).encode('utf-8')
                    self.send_response(200)
                    self.send_header('Content-Type', 'application/json')
                    self.send_header('Content-Length', str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)

        srv = ThreadingHTTPServer(('127.0.0.1', 0), _McpHttpHandler)
        port = srv.server_address[1]
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        try:
            with tempfile.TemporaryDirectory() as td:
                mgr = McpManager(Path(td))
                mgr.upsert_server({
                    'id': 'remote_json',
                    'name': 'Remote JSON MCP',
                    'transport': 'http',
                    'url': f'http://127.0.0.1:{port}/mcp',
                    'headers': {'X-Test': 'ok'},
                })
                pr = mgr.probe_server('remote_json')
                self.assertEqual(len(pr['tools']), 1)
                self.assertEqual(pr['tools'][0]['name'], 'remote_ping')
                out = mgr.call_tool('remote_json', 'remote_ping', {'msg': 'hello'})
                self.assertEqual(out, 'pong:hello')

                mgr.upsert_server({
                    'id': 'remote_sse',
                    'name': 'Remote SSE MCP',
                    'transport': 'sse',
                    'url': f'http://127.0.0.1:{port}/sse',
                })
                pr2 = mgr.probe_server('remote_sse')
                self.assertEqual(pr2['tools'][0]['name'], 'remote_ping')
        finally:
            srv.shutdown()
            srv.server_close()

    def test_frontmatter_skill_arguments_and_rule_manager(self):
        meta, body = parse_frontmatter_markdown(
            '---\nname: Fix Bug\ndescription: Surgical fix\nglobs: ["*.py"]\nalwaysApply: true\n---\nFix $ARGUMENTS carefully.'
        )
        self.assertEqual(meta['name'], 'Fix Bug')
        self.assertEqual(meta['globs'], ['*.py'])
        self.assertTrue(meta['alwaysapply'])
        self.assertIn('$ARGUMENTS', body)

        with tempfile.TemporaryDirectory() as td:
            ws = Path(td) / 'ws'
            data = Path(td) / 'data'
            (ws / '.claude' / 'skills' / 'my-fix').mkdir(parents=True)
            (ws / '.claude' / 'skills' / 'my-fix' / 'SKILL.md').write_text(
                '---\nname: My Fix\ndescription: Patch issue\n---\nPlease inspect $ARGUMENTS now.',
                encoding='utf-8',
            )
            (ws / 'CLAUDE.md').write_text('Always run unit tests before replying.\n', encoding='utf-8')
            (ws / '.cursor' / 'rules').mkdir(parents=True)
            (ws / '.cursor' / 'rules' / 'style.mdc').write_text(
                '---\ndescription: Python style\nalwaysApply: true\n---\nUse type hints everywhere.\n',
                encoding='utf-8',
            )

            sm = SkillManager(data)
            all_skills = sm.list_skills(workspace_root=ws)
            ids = [s['id'] for s in all_skills]
            self.assertIn('my-fix', ids)
            active, block = sm.resolve_for_prompt('/my-fix auth.py line 42', workspace_root=ws)
            self.assertTrue(any(s['id'] == 'my-fix' for s in active))
            self.assertIn('Please inspect auth.py line 42 now.', block)

            rm = RuleManager(data)
            rules = rm.list_rules(workspace_root=ws)
            self.assertTrue(any('CLAUDE.md' in r['name'] for r in rules))
            self.assertTrue(any(r['name'] == 'style' for r in rules))
            names, prompt_block = rm.build_rules_prompt(workspace_root=ws)
            self.assertTrue(len(names) >= 2)
            self.assertIn('Always run unit tests', prompt_block)
            self.assertIn('Use type hints everywhere', prompt_block)

    def test_cross_agent_scanner_masks_secrets_and_imports_cleanly(self):
        with tempfile.TemporaryDirectory() as td:
            fake_home = Path(td) / 'home'
            fake_appdata = Path(td) / 'appdata'
            ws = Path(td) / 'ws'
            data = Path(td) / 'data'
            fake_home.mkdir()
            fake_appdata.mkdir()
            ws.mkdir()
            data.mkdir()

            (fake_home / '.claude.json').write_text(json.dumps({
                'mcpServers': {
                    'github': {
                        'command': 'npx',
                        'args': ['-y', '@modelcontextprotocol/server-github'],
                        'env': {'GITHUB_TOKEN': 'ghp_SUPER_SECRET_12345'},
                    }
                }
            }), encoding='utf-8')

            (fake_home / '.codex').mkdir()
            (fake_home / '.codex' / 'config.toml').write_text(
                '[mcp_servers.docs]\nurl = "https://mcp.example.com/sse"\nbearer_token_env_var = "DOCS_TOKEN"\n',
                encoding='utf-8',
            )

            (fake_home / '.cursor' / 'skills' / 'fast-review').mkdir(parents=True)
            (fake_home / '.cursor' / 'skills' / 'fast-review' / 'SKILL.md').write_text(
                '---\nname: Fast Review\ndescription: Quick PR check\n---\nCheck edge cases.',
                encoding='utf-8',
            )

            mcp_mgr = McpManager(data)
            skill_mgr = SkillManager(data)
            rule_mgr = RuleManager(data)

            scan = scan_external_agents(
                workspace_root=ws,
                mcp_manager=mcp_mgr,
                skill_manager=skill_mgr,
                rule_manager=rule_mgr,
                home_dir=fake_home,
                appdata_dir=fake_appdata,
            )
            raw_json = json.dumps(scan, ensure_ascii=False)
            self.assertNotIn('ghp_SUPER_SECRET_12345', raw_json)
            keys = [it['item_key'] for it in scan['items']]
            self.assertIn('mcp:claude-code:github', keys)
            self.assertIn('mcp:codex:docs', keys)
            self.assertIn('skill:cursor:fast-review', keys)

            imp = import_external_items(
                ['mcp:claude-code:github', 'mcp:codex:docs', 'skill:cursor:fast-review'],
                workspace_root=ws,
                mcp_manager=mcp_mgr,
                skill_manager=skill_mgr,
                rule_manager=rule_mgr,
                home_dir=fake_home,
                appdata_dir=fake_appdata,
            )
            self.assertEqual(imp['total_imported'], 3)
            self.assertEqual(imp['imported']['errors'], [])
            saved_gh = [s for s in mcp_mgr.list_servers() if s['id'] == 'github'][0]
            self.assertEqual(saved_gh['env']['GITHUB_TOKEN'], 'ghp_SUPER_SECRET_12345')
            saved_docs = [s for s in mcp_mgr.list_servers() if s['id'] == 'docs'][0]
            self.assertEqual(saved_docs['transport'], 'sse')
            self.assertEqual(saved_docs['headers']['Authorization'], 'Bearer ${DOCS_TOKEN}')
            self.assertTrue(any(s['id'] == 'fast-review' for s in skill_mgr.list_skills()))


class SubagentFirstOrchestrationTest(unittest.TestCase):
    def test_four_modes_presets_and_policy_prompts(self):
        with tempfile.TemporaryDirectory() as td:
            store = SubagentConfigStore(Path(td))
            cfg0 = store.read()
            self.assertEqual(cfg0['mode'], 'high')
            self.assertTrue(cfg0['enabled'])
            self.assertTrue(cfg0['follow_parent_model'])
            p_high = build_subagent_policy_prompt(cfg0)
            self.assertIn('优先高调用', p_high)

            cfg_off = store.update({'mode': 'off'})
            self.assertFalse(cfg_off['enabled'])
            self.assertEqual(build_subagent_policy_prompt(cfg_off), '')

            cfg_low = store.update({'mode': 'low'})
            self.assertTrue(cfg_low['enabled'])
            self.assertEqual(cfg_low['max_calls_per_run'], 2)
            self.assertIn('默认少调用', build_subagent_policy_prompt(cfg_low))

            cfg_custom = store.update({
                'mode': 'custom',
                'max_concurrency': 14,
                'max_calls_per_run': 9,
                'max_tasks_per_call': 10,
                'max_total_tasks_per_run': 40,
                'task_triggers': {'research': True, 'code': True, 'analyze': False, 'write': False, 'general': False},
                'custom_prompt': '凡是代码审查必须分3路并发核查。',
            })
            self.assertEqual(cfg_custom['max_concurrency'], 14)
            p_custom = build_subagent_policy_prompt(cfg_custom)
            self.assertIn('凡是代码审查必须分3路并发核查', p_custom)
            self.assertIn('资料调研', p_custom)
            self.assertIn('代码分析', p_custom)

    def test_concurrency_gate_run_budget_and_live_summary_events(self):
        gate = SubagentConcurrencyGate(limit=2)
        budget = SubagentRunBudget(max_calls=1, max_total_tasks=3)
        active_now = 0
        peak_active = 0
        lock = threading.Lock()
        events = []
        live_snaps = []

        def _fake_call_step(role, phase, messages, local, schemas):
            nonlocal active_now, peak_active
            with lock:
                active_now += 1
                peak_active = max(peak_active, active_now)
            time.sleep(0.06)
            with lock:
                active_now -= 1
            return {'text': f'done:{role.id}', 'tool_calls': []}

        cfg = {
            'enabled': True,
            'mode': 'high',
            'provider': 'opencode',
            'model': 'deepseek-v4.1-flash',
            'max_concurrency': 6,
            'max_tasks_per_call': 6,
        }
        tasks = [{'title': f'子任务{i}', 'instruction': f'分析模块 {i}'} for i in range(1, 5)]

        res = run_parallel_subagents(
            tasks,
            config=cfg,
            call_step=_fake_call_step,
            log=lambda role, phase, text: events.append((phase, text)),
            live_cb=lambda snap: live_snaps.append(snap),
            global_gate=gate,
            budget=budget,
        )
        self.assertEqual(res['total'], 3)
        self.assertEqual(res['succeeded'], 3)
        self.assertLessEqual(peak_active, 2)
        self.assertTrue(len(live_snaps) >= 2)
        summary_evs = [t for p, t in events if p == 'subagent_summary']
        self.assertEqual(len(summary_evs), 1)
        summary_obj = json.loads(summary_evs[0])
        self.assertEqual(summary_obj['succeeded'], 3)

        res2 = run_parallel_subagents(
            [{'title': 'extra', 'instruction': 'extra task'}],
            config=cfg,
            call_step=_fake_call_step,
            global_gate=gate,
            budget=budget,
        )
        self.assertEqual(res2['total'], 0)
        self.assertIn('上限', res2['budget_notice'])


if __name__ == '__main__':
    unittest.main()
