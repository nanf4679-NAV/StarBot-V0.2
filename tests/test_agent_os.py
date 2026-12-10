"""Agent OS 六大核心能力全覆盖测试：MCP / Skills / RAG / Browser CDP / 自动化值守 / Diff 回滚 / 权限审计 / 上下文压缩。"""

from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import sys
import tempfile
import threading
import time
import unittest
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

import app as web_app
from agent_extensions import KnowledgeBase, McpManager, SkillManager
from agent_loop import run_agent_toolbelt
from automations import AutomationManager, cron_matches
from browser_agent import BrowserAgent, find_system_browser
from checkpoints import CheckpointManager
from engine import read_roles
from machine import Toolbox
from permissions import PermissionManager, is_safe_shell_command


MINI_MCP_SERVER_CODE = r"""
import json, sys
for line in sys.stdin:
    line = line.strip()
    if not line:
        continue
    req = json.loads(line)
    rid = req.get('id')
    if rid is None:
        continue
    m = req.get('method', '')
    if m == 'initialize':
        res = {'protocolVersion': '2024-11-05', 'capabilities': {'tools': {}}, 'serverInfo': {'name': 'mini-echo', 'version': '1.0'}}
    elif m == 'tools/list':
        res = {'tools': [{'name': 'echo_upper', 'description': '返回大写回声', 'inputSchema': {'type': 'object', 'properties': {'msg': {'type': 'string'}}, 'required': ['msg']}}]}
    elif m == 'tools/call':
        msg = (req.get('params') or {}).get('arguments', {}).get('msg', '')
        res = {'content': [{'type': 'text', 'text': 'ECHO:' + str(msg).upper()}], 'isError': False}
    else:
        res = {}
    sys.stdout.write(json.dumps({'jsonrpc': '2.0', 'id': rid, 'result': res}, ensure_ascii=True) + '\n')
    sys.stdout.flush()
"""


class AgentOsTests(unittest.TestCase):
    def test_permissions_presets_whitelist_danger_blocker_and_audit_log(self):
        with tempfile.TemporaryDirectory() as tmp:
            pm = PermissionManager(tmp)
            # 默认 strict 模式
            self.assertEqual(pm.read_policy()['preset'], 'strict')
            self.assertFalse(pm.should_auto_allow('workspace_write')[0])
            self.assertFalse(pm.should_auto_allow('shell', script='git status')[0])
            self.assertTrue(pm.should_auto_allow('read')[0])

            # 切换 balanced 模式
            pm.update_policy({'preset': 'balanced', 'custom_safe_commands': ['npm run typecheck']})
            self.assertTrue(pm.should_auto_allow('workspace_write')[0])
            self.assertTrue(pm.should_auto_allow('shell', script='git status')[0])
            self.assertTrue(pm.should_auto_allow('shell', script='npm run typecheck')[0])
            self.assertTrue(pm.should_auto_allow('browser_interact')[0])
            self.assertFalse(pm.should_auto_allow('mcp_tool')[0])

            # 管道拼接、换行注入与高危破坏命令在任何模式下绝对拦截
            pm.update_policy({'preset': 'workspace_auto'})
            self.assertTrue(pm.should_auto_allow('mcp_tool')[0])
            for bad in (
                'git status && Remove-Item -Recurse -Force .',
                'rm -rf /tmp/test',
                'Remove-Item C:\\temp -Recurse -Force',
                'git push --force origin main',
                'reg delete HKCU\\Test',
                'git status | out-file x.txt',
            ):
                self.assertFalse(is_safe_shell_command(bad), f'应拦截命令：{bad}')
                self.assertFalse(pm.should_auto_allow('shell', script=bad)[0], f'策略不应放行高危命令：{bad}')

            # 审计日志记录、筛选与清空
            pm.record_audit(run_id='r1', role='builder', category='shell', action='执行命令', target='git status', decision='policy_allowed')
            pm.record_audit(run_id='r1', role='builder', category='workspace_write', action='写入文件', target='a.py', decision='user_approved')
            self.assertEqual(len(pm.list_audit()), 2)
            self.assertEqual(len(pm.list_audit(decision='policy_allowed')), 1)
            pm.clear_audit()
            self.assertEqual(pm.list_audit(), [])

    def test_checkpoints_diff_and_one_click_rollback(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ws = root / 'ws'
            ws.mkdir()
            old_file = ws / 'demo.txt'
            old_file.write_text('line1\nline2\n', encoding='utf-8')
            new_file = ws / 'added.txt'

            cm = CheckpointManager(root / 'data')
            # 修改已有文件两次（同 run 应保留原始快照）
            before = old_file.read_bytes()
            old_file.write_text('line1\nline2-v1\nline3\n', encoding='utf-8')
            rec1 = cm.record_file_change(
                run_id='run_cp_1', role_id='builder', workspace_root=ws,
                target_path=old_file, before_exists=True, before_bytes=before,
                after_text='line1\nline2-v1\nline3\n',
            )
            old_file.write_text('line1\nline2-final\nline3\n', encoding='utf-8')
            rec2 = cm.record_file_change(
                run_id='run_cp_1', role_id='builder', workspace_root=ws,
                target_path=old_file, before_exists=True, before_bytes=b'intermediate',
                after_text='line1\nline2-final\nline3\n',
            )
            self.assertEqual(rec1['checkpoint_id'], rec2['checkpoint_id'])
            self.assertIn('-line2', rec2['diff'])
            self.assertIn('+line2-final', rec2['diff'])

            # 新建文件
            new_file.write_text('brand new\n', encoding='utf-8')
            cm.record_file_change(
                run_id='run_cp_1', role_id='builder', workspace_root=ws,
                target_path=new_file, before_exists=False, before_bytes=None,
                after_text='brand new\n',
            )

            # 一键撤销整个检查点：原文件复原，新建文件删除
            res = cm.rollback(rec1['checkpoint_id'])
            self.assertTrue(res['ok'])
            self.assertEqual(old_file.read_text(encoding='utf-8'), 'line1\nline2\n')
            self.assertFalse(new_file.exists())
            with self.assertRaises(ValueError):
                cm.rollback(rec1['checkpoint_id'])

    def test_external_mcp_probe_call_and_toolbelt_integration(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            script = root / 'mini_mcp.py'
            script.write_text(MINI_MCP_SERVER_CODE, encoding='utf-8')

            mm = McpManager(root / 'data')
            mm.upsert_server({
                'id': 'mini_echo',
                'name': 'Mini Echo MCP',
                'command': sys.executable,
                'args': ['-B', str(script)],
                'enabled': True,
            })
            probed = mm.probe_server('mini_echo')
            self.assertTrue(probed['ok'])
            self.assertEqual(probed['tools'][0]['name'], 'echo_upper')

            out = mm.call_tool('mini_echo', 'echo_upper', {'msg': 'starry agent'})
            self.assertEqual(out, 'ECHO:STARRY AGENT')

            # ACP specs 与 OpenAI Function Calling 透传
            specs = mm.acp_specs()
            self.assertEqual(len(specs), 1)
            self.assertEqual(specs[0]['name'], 'ext_mini_echo')
            schemas, dispatch = mm.openai_tool_schemas()
            fn_name = next(iter(dispatch.keys()))
            self.assertTrue(fn_name.startswith('mcp__mini_echo__'))

            # 在 run_agent_toolbelt 中由模型调用外部 MCP 工具（策略放行）
            ws_dir = root / 'ws'
            ws_dir.mkdir()
            box = Toolbox(root / 'data' / 'machine.json', default=ws_dir)
            pm = PermissionManager(root / 'data')
            pm.update_policy({'preset': 'workspace_auto'})
            box.permissions = pm

            role = read_roles(ROOT / 'roles.json')['builder']
            step_n = {'i': 0}

            def fake_step(_role, _phase, _msgs, _local, tools):
                step_n['i'] += 1
                if step_n['i'] == 1:
                    self.assertTrue(any(t['function']['name'] == fn_name for t in tools))
                    return {'text': '', 'tool_calls': [{'id': 'c1', 'name': fn_name, 'arguments': {'msg': 'hello mcp'}}]}
                self.assertIn('ECHO:HELLO MCP', _msgs[-1]['content'])
                return {'text': '外部 MCP 调用成功：ECHO:HELLO MCP', 'tool_calls': []}

            turn = run_agent_toolbelt(
                role, 'chat',
                [{'role': 'system', 'content': 'sys'}, {'role': 'user', 'content': '测试外部 MCP'}],
                fake_step, toolbox=box, mcp_manager=mm,
            )
            self.assertIn('ECHO:HELLO MCP', turn.reply)

    def test_skills_sop_workspace_discovery_and_rag_knowledge_base(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ws = root / 'project'
            (ws / '.agent' / 'skills' / 'deploy-check').mkdir(parents=True)
            (ws / '.agent' / 'skills' / 'deploy-check' / 'SKILL.md').write_text('上线前必须核对回滚预案与健康探针。', encoding='utf-8')

            sm = SkillManager(root / 'data')
            sm.upsert_skill({'id': 'my-sop', 'name': '我的自定义流程', 'prompt': '输出三点结论。', 'always_on': True})
            matched, block = sm.resolve_for_prompt('/code-review /deploy-check 检查一下代码', str(ws))
            ids = {s['id'] for s in matched}
            self.assertTrue({'code-review', 'deploy-check', 'my-sop'}.issubset(ids))
            self.assertIn('回滚预案', block)

            # SQLite FTS5 本地知识库（中英文混合检索 + 增量更新）
            docs = root / 'docs'
            docs.mkdir()
            (docs / 'architecture.md').write_text('星穹工作台采用本地回环令牌鉴权，并通过 SQLite FTS5 实现零依赖离线知识库检索。', encoding='utf-8')
            (docs / 'api_guide.py').write_text('# Retry policy: exponential backoff for HTTP 429 rate limits\ndef retry_call(): pass\n', encoding='utf-8')

            kb = KnowledgeBase(root / 'data')
            added = kb.add_source(docs, name='内部文档库')
            self.assertEqual(added['stats']['files'], 2)
            self.assertGreaterEqual(added['stats']['chunks'], 2)

            zh_hits = kb.search('离线知识库检索')
            self.assertTrue(any('architecture.md' in h['rel_path'] for h in zh_hits))
            en_hits = kb.search('exponential backoff')
            self.assertTrue(any('api_guide.py' in h['rel_path'] for h in en_hits))

    def test_automations_cron_and_folder_watcher(self):
        self.assertTrue(cron_matches('30 8 * * 1-5', datetime(2026, 12, 7, 8, 30)))  # 周一
        self.assertFalse(cron_matches('30 8 * * 1-5', datetime(2026, 12, 6, 8, 30)))  # 周日
        self.assertTrue(cron_matches('*/15 * * * *', datetime(2026, 12, 6, 10, 45)))

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            watch_dir = root / 'inbox_docs'
            watch_dir.mkdir()
            (watch_dir / 'existing.md').write_text('old', encoding='utf-8')

            started_payloads = []

            class _FakeStore:
                def get(self, rid):
                    return {'id': rid, 'status': 'done', 'result': '已整理新增合同摘要。'}

            class _FakeWb:
                roles = {'lead': object()}
                store = _FakeStore()

                def start(self, payload):
                    started_payloads.append(payload)
                    return 'run_auto_001'

            am = AutomationManager(root / 'data', workbench=_FakeWb())
            am.upsert_job({
                'name': '监听新合同',
                'trigger_type': 'watch_folder',
                'watch_folder': str(watch_dir),
                'watch_patterns': '*.md,*.pdf',
                'role_id': 'lead',
                'prompt': '提取新增文件要点',
            })
            # 初始文件不触发
            self.assertEqual(am.tick(), [])
            # 放入新文件 -> 触发一次
            (watch_dir / 'contract_2026.md').write_text('合同金额 100 万', encoding='utf-8')
            fired = am.tick()
            self.assertEqual(len(fired), 1)
            self.assertIn('contract_2026.md', started_payloads[0]['prompt'])
            # 等后台完成监视线程回写通知
            time.sleep(0.2)
            notifs = am.pop_notifications()
            self.assertEqual(len(notifs), 1)
            self.assertIn('监听新合同', notifs[0]['name'])

    def test_agent_os_http_api_context_refs_and_compaction_end_to_end(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ws = root / 'ws'
            ws.mkdir()
            (ws / 'spec.md').write_text('核心指标：并发数 6，超时阈值 180 秒。', encoding='utf-8')
            roles = read_roles(ROOT / 'roles.json')
            box = Toolbox(root / 'machine.json', default=ws)
            srv = web_app.create_server(roles, root, port=0, toolbox=box)
            wb = srv.workbench
            seen_prompts = []

            def fake_provider(role, phase, messages, local, runtime):
                seen_prompts.append(messages[-1]['content'])
                return '收到并处理完毕。'

            wb.provider = fake_provider
            t = threading.Thread(target=srv.serve_forever, daemon=True)
            t.start()
            base = f'http://127.0.0.1:{srv.server_port}'
            hdr = {'X-Workbench-Token': srv.token, 'Content-Type': 'application/json'}

            def get_json(path):
                req = urllib.request.Request(base + path, headers=hdr)
                with urllib.request.urlopen(req, timeout=5) as r:
                    return json.loads(r.read().decode('utf-8'))

            def post_json(path, body):
                req = urllib.request.Request(base + path, data=json.dumps(body).encode('utf-8'), headers=hdr, method='POST')
                with urllib.request.urlopen(req, timeout=5) as r:
                    return json.loads(r.read().decode('utf-8'))

            try:
                self.assertIn('servers', get_json('/api/mcp'))
                self.assertGreaterEqual(len(get_json('/api/agent-skills')['skills']), 5)
                self.assertIn('spec.md', get_json('/api/workspace-files')['files'])
                self.assertEqual(get_json('/api/permissions')['policy']['preset'], 'strict')
                self.assertEqual(post_json('/api/permissions', {'action': 'update', 'preset': 'balanced'})['policy']['preset'], 'balanced')

                # 建知识库并测试 @spec.md + /code-review + @kb: 注入
                post_json('/api/knowledge', {'action': 'add', 'path': str(ws), 'name': '工作区文档'})
                run_id = wb.start({
                    'mode': 'chat', 'room': 'role:lead', 'role': 'lead',
                    'runtime': 'configured', 'local': False, 'allow_cloud_tools': True,
                    'prompt': '/code-review 请查看 @spec.md 并结合 @kb:并发数 给出评价',
                })
                for _ in range(100):
                    if wb.store.get(run_id)['status'] != 'running':
                        break
                    time.sleep(0.02)
                r = wb.store.get(run_id)
                self.assertEqual(r['status'], 'done', r.get('error'))
                self.assertIn('核心指标：并发数 6', seen_prompts[-1])
                phases = [e['phase'] for e in r['events']]
                self.assertIn('skill_active', phases)
                self.assertIn('context_ref', phases)

                # 测试一键压缩上下文（/api/sessions action='compact'）
                comp = post_json('/api/sessions', {'room': 'role:lead', 'session': 'main', 'action': 'compact'})
                self.assertEqual(comp['archived_turns'], 1)
                self.assertTrue(comp['compacted_run_id'])
            finally:
                srv.shutdown()
                srv.server_close()

    def test_browser_agent_url_guard_and_live_cdp_headless_smoke(self):
        with tempfile.TemporaryDirectory() as tmp:
            ba = BrowserAgent(tmp)
            for bad in ('file:///C:/Windows/win.ini', 'chrome://settings', 'edge://version', 'javascript:alert(1)'):
                with self.assertRaises(ValueError):
                    ba.open_url(bad, visible=False)

            if not find_system_browser():
                self.skipTest('未安装 Edge/Chrome，跳过实机 CDP 测试')

            # 启动本地测试页验证真实无头 Edge/Chrome CDP 导航、DOM 快照、填表、点击与真实 PNG 截屏
            html_page = b"""<!doctype html><html><head><meta charset="utf-8"><title>Starry CDP Test</title></head>
            <body>
              <h1>Starry Browser Agent</h1>
              <input id="q" placeholder="Enter keyword" />
              <button id="go" onclick="document.getElementById('out').innerText='RESULT:' + document.getElementById('q').value">RunQuery</button>
              <div id="out">IDLE</div>
            </body></html>"""

            class _H(BaseHTTPRequestHandler):
                def do_GET(self):
                    self.send_response(200)
                    self.send_header('Content-Type', 'text/html; charset=utf-8')
                    self.end_headers()
                    self.wfile.write(html_page)

                def log_message(self, *a):
                    return

            http_srv = ThreadingHTTPServer(('127.0.0.1', 0), _H)
            t = threading.Thread(target=http_srv.serve_forever, daemon=True)
            t.start()
            try:
                res = ba.open_url(f'http://127.0.0.1:{http_srv.server_port}/', visible=False)
                self.assertEqual(res['snapshot']['title'], 'Starry CDP Test')
                self.assertGreaterEqual(len(res['snapshot']['elements']), 2)
                ba.type_text('#q', 'CDP_OK', press_enter=False)
                clicked = ba.click('#go')
                self.assertIn('RESULT:CDP_OK', clicked['snapshot']['text'])
                png = ba.screenshot_png()
                self.assertTrue(png.startswith(b'\x89PNG\r\n\x1a\n'), 'CDP 应返回合法 PNG 字节流')
            finally:
                ba.close()
                http_srv.shutdown()
                http_srv.server_close()

    def test_deep_bughunt_regressions_all_fixed(self):
        """回归验证深度体验查出的核心 Bug：自动化真实会话登记、槽位满重试、单/群聊压缩保真续聊、错误透传、引号路径、中文技能/@文件、CRLF Diff、挂起超时。"""
        import urllib.error

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ws = root / 'ws'
            ws.mkdir()
            (ws / '中文方案.md').write_text('中文文档核心要点：零丢失。', encoding='utf-8')
            (ws / 'sub dir').mkdir()
            (ws / 'sub dir' / 'note with space.md').write_text('空格路径文档内容 OK。', encoding='utf-8')
            # CRLF 规范化 Diff 验证：仅改第 2 行，第 1 行不应被误标为删除再新增
            crlf_file = ws / 'crlf.py'
            crlf_file.write_bytes(b'x = 1\r\ny = 2\r\n')
            cm = CheckpointManager(root / 'cp_data')
            rec = cm.record_file_change(
                run_id='r_crlf', role_id='builder', workspace_root=ws,
                target_path=crlf_file, before_exists=True, before_bytes=crlf_file.read_bytes(),
                after_text='x = 1\ny = 42\nz = 99\n',
            )
            self.assertEqual((rec['added'], rec['removed']), (2, 1))
            self.assertNotIn('-x = 1', rec['diff'])

            # MCP 引号路径与卡死进程严格超时验证
            mm = McpManager(root / 'mcp_data')
            mm.upsert_server({
                'id': 'quoted_test', 'name': 'Quoted Path',
                'command': sys.executable,
                'args': r'-B "C:\Program Files\My Tool\srv.py" --msg "hello world"',
            })
            saved_srv = mm.list_servers()[0]
            self.assertEqual(saved_srv['args'], ['-B', r'C:\Program Files\My Tool\srv.py', '--msg', 'hello world'])

            # 故意配置一个卡死不输出的 Python 进程，确认 timeout=1.5s 精准中断不永久挂起
            mm.upsert_server({
                'id': 'hung_mcp', 'name': 'Hung MCP',
                'command': sys.executable, 'args': ['-c', 'import time; time.sleep(30)'],
            })
            t0 = time.monotonic()
            with self.assertRaises(ValueError) as ctx:
                mm.probe_server('hung_mcp', timeout=1.2)
            self.assertLess(time.monotonic() - t0, 5.0)
            self.assertIn('超时', str(ctx.exception))

            # 中文技能 ID 不带 mcp_ 前缀且支持 /中文技能 匹配
            sm = SkillManager(root / 'sk_data')
            sm.upsert_skill({'id': '', 'name': '合同审查', 'prompt': '逐条核对违约金。'})
            matched, block = sm.resolve_for_prompt('/合同审查 看看这份条款')
            self.assertTrue(any(s['id'] == '合同审查' for s in matched))
            self.assertIn('违约金', block)

            # 真实 Workbench + HTTP Server 端到端回归：错误透传、中文/空格 @file、自动化实机运行、群聊/demo 压缩续聊
            roles = read_roles(ROOT / 'roles.json')
            box = Toolbox(root / 'machine.json', default=ws)
            srv = web_app.create_server(roles, root, port=0, toolbox=box)
            wb = srv.workbench
            captured_prompts = []

            def fake_provider(role, phase, messages, local, runtime):
                captured_prompts.append(messages[-1]['content'])
                return f'核心结论回复#{len(captured_prompts)}'

            wb.provider = fake_provider
            t = threading.Thread(target=srv.serve_forever, daemon=True)
            t.start()
            base = f'http://127.0.0.1:{srv.server_port}'
            hdr = {'X-Workbench-Token': srv.token, 'Content-Type': 'application/json'}

            def post_raw(path, body):
                req = urllib.request.Request(base + path, data=json.dumps(body, ensure_ascii=False).encode('utf-8'), headers=hdr, method='POST')
                try:
                    with urllib.request.urlopen(req, timeout=8) as r:
                        return r.status, json.loads(r.read().decode('utf-8'))
                except urllib.error.HTTPError as e:
                    return e.code, json.loads(e.read().decode('utf-8'))

            try:
                # 1. 错误文案精确透传（不再被吞成 "请求格式无效。"）
                c1, d1 = post_raw('/api/mcp', {'action': 'upsert', 'name': '', 'command': ''})
                self.assertEqual(c1, 400)
                self.assertIn('请填写 MCP 名称', d1['error'])
                c2, d2 = post_raw('/api/browser', {'action': 'open', 'url': 'file:///C:/Windows/win.ini'})
                self.assertEqual(c2, 400)
                self.assertIn('http://', d2['error'])

                # 2. 中文文件名 & 带空格引号路径 @引用（无需先勾 allow_cloud_tools 也能准确注入）
                c3, r_ctx = post_raw('/api/runs', {
                    'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'runtime': 'configured',
                    'local': False, 'allow_cloud_tools': False,
                    'prompt': '请结合 @中文方案.md 和 @"sub dir/note with space.md" 总结',
                })
                self.assertEqual(c3, 202)
                for _ in range(100):
                    if wb.store.get(r_ctx['id'])['status'] != 'running':
                        break
                    time.sleep(0.02)
                self.assertIn('中文文档核心要点：零丢失', captured_prompts[-1])
                self.assertIn('空格路径文档内容 OK', captured_prompts[-1])

                # 3. 自动化任务针对真实 Workbench 立即运行（不再报 "这个会话不属于当前聊天"）
                c4, j_res = post_raw('/api/automations', {
                    'action': 'upsert', 'name': '真机自动化验证', 'trigger_type': 'daily',
                    'time_hhmm': '08:30', 'role_id': 'lead', 'web_search': False, 'prompt': '执行巡检',
                })
                self.assertEqual(c4, 200)
                jid = j_res['job']['id']
                c5, run_now_res = post_raw('/api/automations', {'action': 'run_now', 'id': jid})
                self.assertEqual(c5, 200, run_now_res)
                auto_rid = run_now_res['run_id']
                for _ in range(100):
                    if wb.store.get(auto_rid)['status'] != 'running':
                        break
                    time.sleep(0.02)
                self.assertEqual(wb.store.get(auto_rid)['status'], 'done', wb.store.get(auto_rid).get('error'))

                # 4. 群聊压缩上下文保真（含真实结论内容）且可无缝续聊
                _, grp = post_raw('/api/groups', {'name': '压缩测试群', 'members': ['lead', 'builder']})
                gid = grp['id']
                _, gr1 = post_raw('/api/runs', {
                    'mode': 'group', 'room': f'group:{gid}', 'session': 'main',
                    'runtime': 'configured', 'local': False, 'prompt': '群里第一轮讨论',
                })
                for _ in range(100):
                    if wb.store.get(gr1['id'])['status'] != 'running':
                        break
                    time.sleep(0.02)
                c6, gcomp = post_raw('/api/sessions', {'room': f'group:{gid}', 'session': 'main', 'action': 'compact'})
                self.assertEqual(c6, 200)
                comp_turn = wb.store.get(gcomp['compacted_run_id'])
                self.assertIn('核心结论回复#', comp_turn['result'])
                c7, gnext = post_raw('/api/runs', {
                    'mode': 'group', 'room': f'group:{gid}', 'session': 'main',
                    'epoch': gcomp['epoch'], 'previous': gcomp['compacted_run_id'],
                    'runtime': 'configured', 'local': False, 'prompt': '压缩后继续群聊',
                })
                self.assertEqual(c7, 202, gnext)
            finally:
                srv.shutdown()
                srv.server_close()


if __name__ == '__main__':
    unittest.main()
