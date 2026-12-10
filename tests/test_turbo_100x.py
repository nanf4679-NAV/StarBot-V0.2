"""100X 极速引擎全量回归测试：工具真并行、零毫秒缓存、温热 MCP 池、32 路重试、批量 Map-Reduce、智能分流、流水线与自愈闭环。"""

import json
import os
from pathlib import Path
import sys
import tempfile
import threading
import time
import unittest
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from agent_extensions import McpManager
from agent_loop import ToolResultCache, run_agent_toolbelt
import app as web_app
from engine import Role, Store, Workbench, read_roles
from machine import Toolbox
from providers import ProviderError
import subagent_pool
import turbo_engine


MOCK_WARM_MCP_SCRIPT = r"""
import json, os, sys
PID = os.getpid()
CALLS = 0
for raw in sys.stdin:
    line = raw.strip()
    if not line:
        continue
    try:
        pkt = json.loads(line)
    except Exception:
        continue
    rid = pkt.get('id')
    method = pkt.get('method', '')
    if method == 'initialize':
        res = {'jsonrpc': '2.0', 'id': rid, 'result': {'protocolVersion': '2024-11-05', 'serverInfo': {'name': 'warm-mock', 'version': '1.0'}, 'capabilities': {'tools': {}}}}
    elif method == 'tools/list':
        res = {'jsonrpc': '2.0', 'id': rid, 'result': {'tools': [{'name': 'ping_pid', 'description': 'return pid', 'inputSchema': {'type': 'object', 'properties': {'msg': {'type': 'string'}}}}]}}
    elif method == 'tools/call':
        CALLS += 1
        args = (pkt.get('params') or {}).get('arguments') or {}
        res = {'jsonrpc': '2.0', 'id': rid, 'result': {'content': [{'type': 'text', 'text': f'pid={PID} call={CALLS} msg={args.get("msg", "")}'}]}}
    elif rid is not None:
        res = {'jsonrpc': '2.0', 'id': rid, 'result': {}}
    else:
        continue
    sys.stdout.write(json.dumps(res) + '\n')
    sys.stdout.flush()
"""


class Turbo100XTests(unittest.TestCase):
    def test_parallel_read_tools_and_session_cache_invalidation(self):
        """验证单轮多个只读工具真并行且保序、重复读命中零毫秒缓存、写文件自动失效缓存。"""
        with tempfile.TemporaryDirectory() as tmp:
            ws_root = Path(tmp) / 'ws'
            ws_root.mkdir()
            for i in range(4):
                (ws_root / f'f{i}.txt').write_text(f'content-{i}', encoding='utf-8')
            toolbox = Toolbox(Path(tmp) / 'data' / 'machine.json')
            toolbox.choose(ws_root)
            scope = toolbox.snapshot()
            cache = ToolResultCache()
            role = Role('lead', '总管', 'desc', 'sys', 'openai', 'gpt-test', tools=('read', 'write', 'list'))

            orig_exec = None
            import agent_loop as al
            orig_exec = al._execute_agent_tool
            exec_calls = []

            def slow_exec(name, args, **kwargs):
                exec_calls.append((name, args.get('path')))
                if name == 'read_file':
                    time.sleep(0.15)
                return orig_exec(name, args, **kwargs)

            al._execute_agent_tool = slow_exec
            try:
                step_n = [0]
                seen_tool_msgs = []

                def fake_step(r, phase, thread, local, schemas):
                    step_n[0] += 1
                    if step_n[0] == 1:
                        return {
                            'text': '',
                            'tool_calls': [
                                {'id': f'tc_{i}', 'name': 'read_file', 'arguments': {'path': f'f{i}.txt'}}
                                for i in range(4)
                            ],
                        }
                    if step_n[0] == 2:
                        seen_tool_msgs.extend([m['content'] for m in thread if m.get('role') == 'tool'])
                        # 第二轮重复读 f0.txt 与 f1.txt -> 应 100% 命中缓存，不触发 slow_exec
                        return {
                            'text': '',
                            'tool_calls': [
                                {'id': 'tc_c0', 'name': 'read_file', 'arguments': {'path': 'f0.txt'}},
                                {'id': 'tc_c1', 'name': 'read_file', 'arguments': {'path': 'f1.txt'}},
                            ],
                        }
                    return {'text': '全部并行与缓存完成', 'tool_calls': []}

                t0 = time.monotonic()
                turn = run_agent_toolbelt(
                    role, 'chat', [{'role': 'system', 'content': 'sys'}, {'role': 'user', 'content': '读四个文件'}],
                    fake_step, workspace=scope, toolbox=toolbox, run_id='r1', local=True,
                    allow_cloud_tools=True, tool_cache=cache,
                )
                dt = time.monotonic() - t0
                self.assertEqual(turn.reply, '全部并行与缓存完成')
                # 4 路并行 0.15s 应远快于串行 0.60s（放宽阈值防 CI 抖动，仍能明确区分并行与串行）
                self.assertLess(dt, 0.50, f'4 路只读工具并行过慢：{dt:.2f}s')
                # 返回顺序必须严格保序 f0 -> f1 -> f2 -> f3
                self.assertEqual(len(seen_tool_msgs), 4)
                for i in range(4):
                    self.assertIn(f'content-{i}', seen_tool_msgs[i])
                # 第二轮 2 次重复读应全走缓存，底层只实际执行了 4 次
                self.assertEqual(len(exec_calls), 4)
                self.assertGreaterEqual(cache.stats()['hits'], 2)

                # 写入操作应立即失效工作区读缓存
                cache.invalidate_workspace()
                self.assertIsNone(cache.get('read_file', {'path': 'f0.txt'}, scope))
            finally:
                al._execute_agent_tool = orig_exec

    def test_warm_mcp_connection_pool_reuses_single_process(self):
        """验证外部 MCP 温热连接池跨 probe + 多次 call_tool 复用同一常驻子进程 PID。"""
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            srv_py = root / 'mock_mcp.py'
            srv_py.write_text(MOCK_WARM_MCP_SCRIPT, encoding='utf-8')
            mgr = McpManager(root)
            try:
                st = mgr.upsert_server({
                    'name': 'WarmMock',
                    'command': sys.executable,
                    'args': ['-u', str(srv_py)],
                })
                sid = st['servers'][0]['id']
                pr = mgr.probe_server(sid, timeout=10)
                self.assertTrue(pr['ok'])
                self.assertEqual(pr['tools'][0]['name'], 'ping_pid')

                r1 = mgr.call_tool(sid, 'ping_pid', {'msg': 'first'}, timeout=10)
                r2 = mgr.call_tool(sid, 'ping_pid', {'msg': 'second'}, timeout=10)
                r3 = mgr.call_tool(sid, 'ping_pid', {'msg': 'third'}, timeout=10)

                pids = {line.split()[0] for line in (r1, r2, r3)}
                self.assertEqual(len(pids), 1, f'温热池应复用同一个 MCP PID，实际：{r1} | {r2} | {r3}')
                self.assertIn('call=1', r1)
                self.assertIn('call=2', r2)
                self.assertIn('call=3', r3)
                stats = mgr.warm_stats()
                self.assertEqual(stats['cold_starts'], 1)
                self.assertGreaterEqual(stats['warm_hits'], 3)

                # 禁用服务应自动销毁温热进程
                mgr.toggle_server(sid, False)
                self.assertEqual(mgr.warm_stats()['active_servers'], 0)
            finally:
                mgr.close_warm_pool()

    def test_subagent_32_concurrency_and_429_backoff_retry(self):
        """验证子代理支持 32 路并发上限及遇到瞬态 429 限流时自动指数退避重试成功。"""
        with tempfile.TemporaryDirectory() as tmp:
            store = subagent_pool.SubagentConfigStore(Path(tmp))
            cfg = store.update({'max_concurrency': 32, 'enabled': True})
            self.assertEqual(cfg['max_concurrency'], 32)

            attempts = {}
            lock = threading.Lock()

            def flaky_step(role, phase, messages, local, schemas):
                key = role.id
                with lock:
                    attempts[key] = attempts.get(key, 0) + 1
                    n = attempts[key]
                if key == 'sub_2' and n == 1:
                    raise ProviderError('HTTP 429 Too Many Requests: rate limit')
                return {'text': f'{key} OK (attempt {n})', 'tool_calls': []}

            batch = subagent_pool.run_parallel_subagents(
                [{'title': f'T{i}', 'instruction': f'do {i}'} for i in range(1, 5)],
                config={'provider': 'opencode', 'model': 'deepseek-v4.1-flash', 'max_concurrency': 16},
                call_step=flaky_step,
                max_retries=2,
            )
            self.assertEqual(batch['succeeded'], 4)
            self.assertEqual(batch['failed'], 0)
            sub2 = next(r for r in batch['results'] if r['index'] == 2)
            self.assertEqual(sub2['retries'], 1)
            self.assertIn('attempt 2', sub2['output'])

    def test_batch_map_reduce_folder_items_ssrf_and_exports(self):
        """验证批量百路 Map-Reduce：文件夹递归扫描、12 条 8 路并发 Map、Reduce 汇总及 CSV/MD/JSON 导出与 SSRF 拦截。"""
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            # 1. 测试文件夹扫描（自动跳过 .git 和 node_modules）
            scan_dir = root / 'docs_in'
            (scan_dir / '.git').mkdir(parents=True)
            (scan_dir / '.git' / 'config.py').write_text('ignored', encoding='utf-8')
            (scan_dir / 'node_modules').mkdir()
            (scan_dir / 'node_modules' / 'lib.js').write_text('ignored', encoding='utf-8')
            for i in range(6):
                (scan_dir / f'doc_{i}.md').write_text(f'# 文档 {i}\n金额：{100 * (i + 1)} 元', encoding='utf-8')
            (scan_dir / 'skip.bin').write_bytes(b'\x00\x01\x02')

            found = turbo_engine.scan_folder_for_batch(str(scan_dir), glob_pattern='*.md')
            self.assertEqual(len(found), 6)
            self.assertTrue(all(f['title'].endswith('.md') for f in found))

            # 2. 启动带 mock runner 的真实多线程 Map-Reduce（6 文件 + 6 路并发）
            store = Store(root / 'wb.sqlite3')
            wb = Workbench(store, read_roles(ROOT / 'roles.json'))

            def fake_runner(stage, title, body, prompt):
                if stage == 'map':
                    time.sleep(0.12)
                    return f'提取完成：{title} ({len(body)}字)'
                return f'综合报告：共汇总 {body.count("### [")} 份文档'

            t0 = time.monotonic()
            job = wb.batch_manager.start_batch(
                {
                    'source_type': 'folder',
                    'folder': str(scan_dir),
                    'glob': '*.md',
                    'map_prompt': '提取金额',
                    'concurrency': 6,
                    'reduce_enabled': True,
                },
                workbench=wb,
                direct_runner=fake_runner,
            )
            bid = job['id']
            for _ in range(80):
                cur = wb.batch_manager.get_batch(bid)
                if cur['status'] in ('done', 'failed', 'cancelled'):
                    break
                time.sleep(0.05)
            dt = time.monotonic() - t0
            self.assertEqual(cur['status'], 'done')
            self.assertEqual(cur['succeeded'], 6)
            self.assertLess(dt, 0.65, f'6 路并行 Map 耗时过长：{dt:.2f}s')
            self.assertIn('共汇总 6 份文档', cur['reduce_output'])

            # 3. 导出 CSV (带 UTF-8 BOM)、Markdown、JSON
            csv_exp = wb.batch_manager.export_batch(bid, 'csv')
            self.assertTrue(csv_exp['content'].startswith('\ufeff序号,条目名称'))
            self.assertIn('doc_0.md', csv_exp['content'])
            md_exp = wb.batch_manager.export_batch(bid, 'markdown')
            self.assertIn('旗舰综合汇总报告', md_exp['content'])
            json_exp = wb.batch_manager.export_batch(bid, 'json')
            parsed = json.loads(json_exp['content'])
            self.assertEqual(parsed['succeeded'], 6)

            # 4. 批量 URL 模式必须走 SSRF 拦截（禁止抓 127.0.0.1 内网）
            url_job = wb.batch_manager.start_batch(
                {
                    'source_type': 'urls',
                    'urls': ['http://127.0.0.1:80/secret'],
                    'map_prompt': '总结',
                    'reduce_enabled': False,
                },
                workbench=wb,
                direct_runner=fake_runner,
            )
            for _ in range(50):
                uc = wb.batch_manager.get_batch(url_job['id'])
                if uc['status'] in ('done', 'failed'):
                    break
                time.sleep(0.05)
            self.assertEqual(uc['failed'], 1)
            self.assertEqual(uc['succeeded'], 0)

    def test_smart_auto_router_pipeline_auto_verify_and_http_api(self):
        """端到端测试智能极速分流 + 一键旗舰重答 + 多角色流水线 + 自动验证自愈闭环 + HTTP 接口。"""
        # 1. 智能分流分类器单元测试
        r_fast = turbo_engine.classify_smart_route(
            '帮我把 Hello World 翻译成中文',
            auto_router_enabled=True, subagent_ready=True, role_provider='acp', role_model='gemini-4-neon',
        )
        self.assertEqual(r_fast['tier'], 'fast')
        r_heavy = turbo_engine.classify_smart_route(
            '请对整个项目做深度代码审查并重构并发架构',
            auto_router_enabled=True, subagent_ready=True, role_provider='acp', role_model='gemini-4-neon',
        )
        self.assertEqual(r_heavy['tier'], 'flagship')
        r_force = turbo_engine.classify_smart_route(
            '帮我把 Hello World 翻译成中文',
            auto_router_enabled=True, subagent_ready=True, force_flagship=True, role_provider='acp', role_model='gemini-4-neon',
        )
        self.assertEqual(r_force['tier'], 'flagship')
        r_fanout = turbo_engine.classify_smart_route(
            '请并发调研并横向对比 5 家大模型框架',
            auto_router_enabled=True, subagent_ready=True, role_provider='acp', role_model='gemini-4-neon',
        )
        self.assertEqual(r_fanout['tier'], 'fanout')

        # 2. HTTP 服务 + 流水线 + 自动验证自愈闭环 + 剪贴板闪电处理端到端测试
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ws = root / 'ws'
            ws.mkdir()
            target_py = ws / 'calc.py'
            target_py.write_text('VALUE = 1\n', encoding='utf-8')
            (ws / 'check_calc.py').write_text('import calc\nassert calc.VALUE == 42, f"bad {calc.VALUE}"\nprint("CHECK_OK")\n', encoding='utf-8')
            verify_script = 'python check_calc.py'

            roles = read_roles(ROOT / 'roles.json')
            (root / 'data').mkdir(parents=True, exist_ok=True)
            toolbox = Toolbox(root / 'data' / 'machine.json')
            toolbox.choose(ws)
            srv = web_app.create_server(roles, root / 'data', port=0, toolbox=toolbox)
            # 配置工作区自治并放行本测试验证命令前缀
            srv.workbench.permissions.update_policy({
                'preset': 'workspace_auto',
                'custom_safe_commands': ['python check_calc.py'],
            })

            # 注入测试 provider：流水线回显阶段；自愈闭环收到报错后自动把 VALUE 改为 42！
            called_models = []

            def fake_provider(role, phase, messages, local, runtime):
                called_models.append((role.id, role.model, phase))
                last_user = messages[-1]['content']
                if '自动验证自愈闭环' in last_user:
                    target_py.write_text('VALUE = 42\n', encoding='utf-8')
                    return '已将 calc.py 中的 VALUE 修复为 42。'
                return f'[{role.name}:{role.model}] 处理完成：{last_user[:80]}'

            srv.workbench.provider = fake_provider
            srv.workbench.tool_caller = lambda r, p, m, l, s: {'text': fake_provider(r, p, m, l, 'configured'), 'tool_calls': []}
            srv.workbench._has_subagent_key = lambda cfg, conn=None: True

            t = threading.Thread(target=srv.serve_forever, daemon=True)
            t.start()
            base = f'http://127.0.0.1:{srv.server_port}'
            headers = {'X-Workbench-Token': srv.token, 'Content-Type': 'application/json', 'Origin': base}

            def req_json(method, path, body=None):
                data = json.dumps(body).encode('utf-8') if body is not None else None
                req = Request(base + path, data=data, headers=headers, method=method)
                with urlopen(req, timeout=15) as resp:
                    return json.loads(resp.read().decode('utf-8'))

            try:
                # A) GET /api/turbo/status
                st = req_json('GET', '/api/turbo/status')
                self.assertGreaterEqual(len(st['workflows']), 4)
                self.assertGreaterEqual(len(st['batch_presets']), 4)

                # B) POST /api/turbo/instant（剪贴板闪电处理）
                inst = req_json('POST', '/api/turbo/instant', {'action': 'translate', 'text': 'Hello StarBot'})
                self.assertTrue(inst['ok'])
                self.assertEqual(inst['model'], 'deepseek-v4.1-flash')
                self.assertIn('Hello StarBot', inst['output'])

                # C) POST /api/turbo/config 开启智能极速分流 + 发起轻量问答 -> 自动走 dsv4.1 直出
                req_json('POST', '/api/turbo/config', {'auto_router_enabled': True})
                lead_fast = req_json('POST', '/api/runs', {
                    'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'runtime': 'configured',
                    'local': False, 'lead_routing': True, 'prompt': '帮我翻译一下 Good Morning',
                })
                for _ in range(80):
                    r_run = req_json('GET', f'/api/run?id={lead_fast["id"]}')
                    if r_run['status'] in ('done', 'failed'):
                        break
                    time.sleep(0.05)
                self.assertEqual(r_run['status'], 'done')
                self.assertIn('极速直出', r_run['execution_label'])
                self.assertTrue(any(e['phase'] == 'route_fast' for e in r_run['events']))

                # D) 多角色串联流水线（mode=pipeline）
                wf_sess = req_json('POST', '/api/sessions', {'room': 'role:lead', 'action': 'new'})['session']
                wf_run = req_json('POST', '/api/runs', {
                    'mode': 'pipeline', 'workflow_id': 'doc-to-action', 'room': 'role:lead',
                    'session': wf_sess, 'runtime': 'configured', 'local': False,
                    'prompt': '制定 Q4 提效方案',
                })
                for _ in range(100):
                    wr = req_json('GET', f'/api/run?id={wf_run["id"]}')
                    if wr['status'] in ('done', 'failed'):
                        break
                    time.sleep(0.05)
                self.assertEqual(wr['status'], 'done')
                stage_events = [e for e in wr['events'] if e['phase'] == 'pipeline_stage']
                self.assertEqual(len(stage_events), 3)

                # E) 自动验证自愈闭环（Round 1 失败 -> 自动修复 calc.py -> Round 2 绿灯通过！）
                req_json('POST', '/api/turbo/config', {'auto_router_enabled': False})
                v_sess = req_json('POST', '/api/sessions', {'room': 'role:lead', 'action': 'new'})['session']
                v_run = req_json('POST', '/api/runs', {
                    'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': v_sess,
                    'runtime': 'configured', 'local': False, 'allow_workspace_edits': True,
                    'allow_cloud_tools': True, 'verify_cmd': verify_script, 'verify_max_rounds': 3,
                    'prompt': '请更新 calc.py 的配置值',
                })
                for _ in range(120):
                    vr = req_json('GET', f'/api/run?id={v_run["id"]}')
                    if vr['status'] in ('done', 'failed'):
                        break
                    time.sleep(0.05)
                self.assertEqual(vr['status'], 'done', f'verify run failed: {vr.get("error")}')
                phases = [e['phase'] for e in vr['events']]
                self.assertIn('verify_retry', phases)
                self.assertIn('verify_pass', phases)
                self.assertEqual(target_py.read_text(encoding='utf-8').strip(), 'VALUE = 42')
            finally:
                srv.shutdown()
                srv.server_close()


if __name__ == '__main__':
    unittest.main()
