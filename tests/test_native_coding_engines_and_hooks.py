"""单元测试：原厂编码引擎（Claude Code / DeepSeek Harness）与可选安全钩子/生态同步。"""

from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import unittest
import urllib.request
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from agent_sync import AgentHookSyncManager, HOOK_SCRIPT_NAME, RULES_END, RULES_START, TOML_MCP_END, TOML_MCP_START
import app as web_app
from connectors import PROVIDERS, claude_code_chat, deepseek_harness_chat
from engine import Role
import metering
from model_catalog import ModelCatalog


class NativeCodingEnginesTests(unittest.TestCase):
    def test_providers_and_catalog_register_claude_code_and_dsh(self):
        self.assertIn('claude_code', PROVIDERS)
        self.assertIn('deepseek_harness', PROVIDERS)
        cat = ModelCatalog()
        r_cc = Role('lead', '总管', '总管', '你是总管', 'claude_code', model='sonnet')
        r_dsh = Role('builder', '实施员', '实施', '你是实施员', 'deepseek_harness', model='default')
        cc_choices = cat.choices(r_cc, {'lead': r_cc})
        dsh_choices = cat.choices(r_dsh, {'builder': r_dsh})
        self.assertTrue(any(c['id'] == 'sonnet' for c in cc_choices))
        self.assertTrue(any(c['id'] == 'opus' for c in cc_choices))
        self.assertTrue(any(c['id'] == 'default' for c in dsh_choices))

    def test_claude_code_chat_streams_thinking_reply_and_exact_metering(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            fake_cli = root / 'fake_claude.py'
            fake_cli.write_text(
                'import json, sys\n'
                'prompt = sys.stdin.read()\n'
                'frames = [\n'
                '  {"type": "system", "model": "claude-sonnet-4-6"},\n'
                '  {"type": "stream_event", "event": {"type": "content_block_delta", "delta": {"type": "thinking_delta", "thinking": "先梳理结构"}}},\n'
                '  {"type": "stream_event", "event": {"type": "content_block_delta", "delta": {"type": "text_delta", "text": "你好，"}}},\n'
                '  {"type": "stream_event", "event": {"type": "content_block_delta", "delta": {"type": "text_delta", "text": "已保留原厂订阅！"}}},\n'
                '  {"type": "assistant", "message": {"model": "claude-sonnet-4-6", "content": [{"type": "tool_use", "name": "Read"}], "usage": {"input_tokens": 120, "output_tokens": 45, "cache_read_input_tokens": 800}}},\n'
                '  {"type": "result", "is_error": False, "result": "你好，已保留原厂订阅！", "usage": {"input_tokens": 120, "output_tokens": 45, "cache_read_input_tokens": 800}}\n'
                ']\n'
                'for f in frames:\n'
                '  print(json.dumps(f, ensure_ascii=False), flush=True)\n',
                encoding='utf-8',
            )
            wrapper = root / ('fake_claude.cmd' if os.name == 'nt' else 'fake_claude.sh')
            if os.name == 'nt':
                wrapper.write_text(f'@echo off\r\n"{sys.executable}" "{fake_cli}" %*\r\n', encoding='utf-8')
            else:
                wrapper.write_text(f'#!/bin/sh\n"{sys.executable}" "{fake_cli}" "$@"\n', encoding='utf-8')
                wrapper.chmod(0o755)

            streamed = []
            thoughts = []
            events = []
            role = Role(
                'lead', '总管', '总管', '你是总管', 'claude_code',
                model='sonnet', thinking='high',
                stream_reply=streamed.append,
                stream_thought=thoughts.append,
                native_event=events.append,
            )
            with patch('os.environ', dict(os.environ) | {'CLAUDE_CLI': str(wrapper)}):
                with metering.capture() as sample:
                    reply = claude_code_chat(role, [
                        {'role': 'system', 'content': '你是总管'},
                        {'role': 'user', 'content': '测试一下 Claude Code'},
                    ])
            self.assertEqual(reply, '你好，已保留原厂订阅！')
            self.assertEqual(''.join(streamed), '你好，已保留原厂订阅！')
            self.assertEqual(''.join(thoughts), '先梳理结构')
            self.assertIn('Claude Code · Read', events)
            self.assertEqual(sample['input'], 120)
            self.assertEqual(sample['output'], 45)
            self.assertEqual(sample['read'], 800)

    def test_deepseek_harness_http_runner_with_auth_and_metering(self):
        seen_prompts = []

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, fmt, *args):
                pass

            def do_GET(self):
                if self.path == '/health':
                    raw = b'{"ok":true}'
                    self.send_response(200)
                    self.send_header('Content-Type', 'application/json')
                    self.send_header('Content-Length', str(len(raw)))
                    self.end_headers()
                    self.wfile.write(raw)
                    return
                self.send_response(404)
                self.end_headers()

            def do_POST(self):
                if self.headers.get('X-Agent-Secret') != 'local-dsh-secret':
                    self.send_response(403)
                    self.end_headers()
                    return
                n = int(self.headers.get('Content-Length') or '0')
                body = json.loads(self.rfile.read(n).decode('utf-8'))
                seen_prompts.append(body.get('prompt', ''))
                resp = json.dumps({
                    'ok': True,
                    'reply': 'DSH 已收到中文任务并完成。',
                    'model': 'deepseek-chat',
                    'tools': ['read_file'],
                    'usage': {'input_tokens': 88, 'output_tokens': 33},
                }, ensure_ascii=False).encode('utf-8')
                self.send_response(200)
                self.send_header('Content-Type', 'application/json')
                self.send_header('Content-Length', str(len(resp)))
                self.end_headers()
                self.wfile.write(resp)

        srv = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
        t = threading.Thread(target=srv.serve_forever, daemon=True)
        t.start()
        try:
            with tempfile.TemporaryDirectory() as td:
                tok_file = Path(td) / 'agent-token.txt'
                tok_file.write_text('local-dsh-secret\n', encoding='utf-8')
                events = []
                role = Role('lead', '总管', '总管', '你是总管', 'deepseek_harness', model='default', native_event=events.append)
                env_patch = {
                    'DSH_AGENT_API': f'http://127.0.0.1:{srv.server_address[1]}/task',
                    'DSH_AGENT_TOKEN_FILE': str(tok_file),
                }
                with patch('os.environ', dict(os.environ) | env_patch):
                    with metering.capture() as sample:
                        reply = deepseek_harness_chat(role, [{'role': 'user', 'content': '帮我总结这段中文'}])
                self.assertEqual(reply, 'DSH 已收到中文任务并完成。')
                self.assertIn('帮我总结这段中文', seen_prompts[0])
                self.assertTrue(any('read_file' in e for e in events))
                self.assertEqual(sample['input'], 88)
                self.assertEqual(sample['output'], 33)
        finally:
            srv.shutdown()
            srv.server_close()


class AgentHookSyncTests(unittest.TestCase):
    def test_sync_preserves_subscriptions_and_cleanly_rolls_back(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            data_dir = root / 'starbot_data'
            fake_home = root / 'fake_home'

            # 预置用户的原生配置（验证同步绝不覆盖原厂订阅、原有规则、原有 MCP 与原有钩子）
            claude_dir = fake_home / '.claude'
            claude_dir.mkdir(parents=True)
            (claude_dir / 'CLAUDE.md').write_text('# 我的个人规则\n- 保留英文变量名\n', encoding='utf-8')
            (claude_dir / 'settings.json').write_text(json.dumps({
                'env': {'MY_PERSONAL_FLAG': 'keep-me'},
                'hooks': {'Stop': [{'hooks': [{'type': 'command', 'command': 'echo done'}]}]},
            }, ensure_ascii=False, indent=2), encoding='utf-8')

            codex_dir = fake_home / '.codex'
            codex_dir.mkdir(parents=True)
            (codex_dir / 'AGENTS.md').write_text('# Codex 原有说明\n', encoding='utf-8')
            (codex_dir / 'config.toml').write_text('model = "gpt-5"\n\n[mcp_servers.user_own]\ncommand = "npx"\nargs = ["my-mcp"]\n', encoding='utf-8')

            dsh_dir = fake_home / '.dsh'
            dsh_dir.mkdir(parents=True)

            mgr = AgentHookSyncManager(data_dir, home_dir=fake_home)
            sample_rules = [{'id': 'r1', 'name': '中文回复', 'content': '全程简体中文', 'enabled': True}]
            sample_mems = [{'category': '工作偏好与规则', 'content': '喜欢简洁正式风'}]
            sample_skills = [{'id': 'review', 'name': '代码审查', 'description': '严格审查', 'content': '检查边界条件', 'enabled': True}]
            sample_mcps = [{'id': 'sqlite_tool', 'name': 'SQLite', 'transport': 'stdio', 'command': 'uvx', 'args': ['mcp-server-sqlite'], 'enabled': True}]

            # 1) 同步 Claude Code（规则 + Skills + PreToolUse 安全钩子）
            res_cc = mgr.sync_agent('claude_code', rules=sample_rules, memories=sample_mems, skills=sample_skills, sync_rules=True, sync_skills=True, sync_hooks=True)
            self.assertTrue(res_cc['ok'])
            self.assertEqual(set(res_cc['synced_items']), {'rules', 'skills', 'hooks'})
            claude_md = (claude_dir / 'CLAUDE.md').read_text(encoding='utf-8')
            self.assertIn('# 我的个人规则', claude_md)
            self.assertIn(RULES_START, claude_md)
            self.assertIn('喜欢简洁正式风', claude_md)
            self.assertTrue((claude_dir / 'skills' / 'starbot-review' / 'SKILL.md').is_file())

            settings_after = json.loads((claude_dir / 'settings.json').read_text(encoding='utf-8'))
            self.assertEqual(settings_after['env']['MY_PERSONAL_FLAG'], 'keep-me')
            self.assertIn('Stop', settings_after['hooks'])
            self.assertTrue(any(HOOK_SCRIPT_NAME in json.dumps(x) for x in settings_after['hooks']['PreToolUse']))

            # 实际执行生成的安全钩子脚本：正常命令放行（退出码 0），高危 rm -rf / 硬拦截（退出码 2）
            hook_script = data_dir / 'hooks' / HOOK_SCRIPT_NAME
            ok_run = subprocess.run(
                [sys.executable, str(hook_script)],
                input=json.dumps({'tool_name': 'Bash', 'tool_input': {'command': 'git status'}}),
                text=True, capture_output=True, encoding='utf-8',
            )
            self.assertEqual(ok_run.returncode, 0)
            blk_run = subprocess.run(
                [sys.executable, str(hook_script)],
                input=json.dumps({'tool_name': 'Bash', 'tool_input': {'command': 'rm -rf /'}}),
                text=True, capture_output=True, encoding='utf-8',
            )
            self.assertEqual(blk_run.returncode, 2)
            self.assertIn('StarBot 安全策略', blk_run.stderr)

            # 2) 同步 Codex（规则 + Skills + MCP）
            res_cx = mgr.sync_agent('codex', rules=sample_rules, memories=sample_mems, skills=sample_skills, mcp_servers=sample_mcps, sync_mcp=True)
            self.assertEqual(set(res_cx['synced_items']), {'rules', 'skills', 'mcp'})
            toml_after = (codex_dir / 'config.toml').read_text(encoding='utf-8')
            self.assertIn('[mcp_servers.user_own]', toml_after)
            self.assertIn(TOML_MCP_START, toml_after)
            self.assertIn('[mcp_servers.starbot_sqlite_tool]', toml_after)

            # 3) 同步 DeepSeek Harness（新建 AGENTS.md 与 Skills）
            res_dsh = mgr.sync_agent('deepseek_harness', rules=sample_rules, memories=sample_mems, skills=sample_skills)
            self.assertEqual(set(res_dsh['synced_items']), {'rules', 'skills'})
            self.assertTrue((dsh_dir / 'AGENTS.md').is_file())

            # 4) 全部无损撤回（remove_sync）：用户原配置分毫不损，StarBot 注入块彻底清除
            mgr.remove_sync('claude_code')
            claude_md_restored = (claude_dir / 'CLAUDE.md').read_text(encoding='utf-8')
            self.assertIn('# 我的个人规则', claude_md_restored)
            self.assertNotIn(RULES_START, claude_md_restored)
            self.assertFalse((claude_dir / 'skills' / 'starbot-review').exists())
            settings_restored = json.loads((claude_dir / 'settings.json').read_text(encoding='utf-8'))
            self.assertEqual(settings_restored['env']['MY_PERSONAL_FLAG'], 'keep-me')
            self.assertNotIn('PreToolUse', settings_restored.get('hooks', {}))
            self.assertIn('Stop', settings_restored['hooks'])

            mgr.remove_sync('codex')
            toml_restored = (codex_dir / 'config.toml').read_text(encoding='utf-8')
            self.assertIn('[mcp_servers.user_own]', toml_restored)
            self.assertNotIn(TOML_MCP_START, toml_restored)

            mgr.remove_sync('deepseek_harness')
            self.assertFalse((dsh_dir / 'AGENTS.md').exists())

    def test_http_agent_hooks_endpoints(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            data_dir = root / 'data'
            fake_home = root / 'home'
            srv = web_app.create_server([Role('lead', '总管', '总管', '你是总管', 'acp')], data_dir, port=0)
            srv.workbench.agent_sync = AgentHookSyncManager(data_dir, home_dir=fake_home)
            t = threading.Thread(target=srv.serve_forever, daemon=True)
            t.start()
            base = f'http://127.0.0.1:{srv.server_address[1]}'
            hdr = {'X-Workbench-Token': srv.token, 'Content-Type': 'application/json'}
            try:
                req = urllib.request.Request(f'{base}/api/agent-hooks', headers=hdr)
                with urllib.request.urlopen(req, timeout=5) as resp:
                    listing = json.loads(resp.read().decode('utf-8'))
                ids = [a['id'] for a in listing['agents']]
                self.assertEqual(ids, ['deepseek_harness', 'claude_code', 'codex', 'acp'])
                self.assertTrue(any('DeG8SDq5' in step['url'] for step in listing['ladder']))

                req2 = urllib.request.Request(
                    f'{base}/api/agent-hooks/sync',
                    data=json.dumps({'agent_id': 'deepseek_harness', 'sync_rules': True, 'sync_skills': True}).encode('utf-8'),
                    headers=hdr, method='POST',
                )
                with urllib.request.urlopen(req2, timeout=5) as resp:
                    sync_res = json.loads(resp.read().decode('utf-8'))
                self.assertTrue(sync_res['ok'])
                self.assertTrue((fake_home / '.dsh' / 'AGENTS.md').is_file())

                req3 = urllib.request.Request(
                    f'{base}/api/agent-hooks/remove',
                    data=json.dumps({'agent_id': 'deepseek_harness'}).encode('utf-8'),
                    headers=hdr, method='POST',
                )
                with urllib.request.urlopen(req3, timeout=5) as resp:
                    rm_res = json.loads(resp.read().decode('utf-8'))
                self.assertTrue(rm_res['ok'])
                self.assertFalse((fake_home / '.dsh' / 'AGENTS.md').exists())
            finally:
                srv.shutdown()
                srv.server_close()


if __name__ == '__main__':
    unittest.main()
