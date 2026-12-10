"""单元测试：四家本地智能体会话扫描（Codex / Claude Code / DeepSeek / Antigravity）与增量导入刷新。"""

import json
from pathlib import Path
import sqlite3
import sys
import tempfile
import threading
import unittest
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

import app as web_app
from engine import Role, Store, Workbench
from session_importers import LocalSessionImportManager


def _seed_fake_home(fake_home: Path):
    # 1. Codex 会话（含系统环境注入噪音过滤）
    codex_file = fake_home / '.codex' / 'sessions' / '2026' / '12' / '10' / 'rollout-codex-1.jsonl'
    codex_file.parent.mkdir(parents=True, exist_ok=True)
    codex_lines = [
        {'type': 'session_meta', 'timestamp': '2026-12-10T08:00:00Z', 'payload': {'id': 'codex-s1', 'cwd': '/proj/alpha'}},
        {'type': 'turn_context', 'timestamp': '2026-12-10T08:00:01Z', 'payload': {'model': 'gpt-6.2-sol'}},
        {'type': 'response_item', 'timestamp': '2026-12-10T08:00:02Z', 'payload': {'type': 'message', 'role': 'user', 'content': [{'type': 'input_text', 'text': '<environment_context>ignore me</environment_context>'}]}},
        {'type': 'response_item', 'timestamp': '2026-12-10T08:00:03Z', 'payload': {'type': 'message', 'role': 'user', 'content': [{'type': 'input_text', 'text': '帮我优化数据库索引'}]}},
        {'type': 'response_item', 'timestamp': '2026-12-10T08:00:10Z', 'payload': {'type': 'message', 'role': 'assistant', 'content': [{'type': 'output_text', 'text': '建议在 runs(room, session) 上建立复合索引。'}]}},
    ]
    codex_file.write_text('\n'.join(json.dumps(x, ensure_ascii=False) for x in codex_lines) + '\n', encoding='utf-8')

    # 2. Claude Code 会话（含 thinking 与 sidechain 过滤）
    cc_file = fake_home / '.claude' / 'projects' / 'demo-repo' / 'cc-s1.jsonl'
    cc_file.parent.mkdir(parents=True, exist_ok=True)
    cc_lines = [
        {'type': 'user', 'sessionId': 'cc-s1', 'cwd': '/proj/beta', 'timestamp': '2026-12-10T09:00:00Z', 'message': {'role': 'user', 'content': '帮我重构登录中间件'}},
        {'type': 'assistant', 'sessionId': 'cc-s1', 'timestamp': '2026-12-10T09:00:05Z', 'message': {'role': 'assistant', 'model': 'claude-sonnet-4-6', 'content': [{'type': 'thinking', 'thinking': '先检查鉴权链'}, {'type': 'text', 'text': '已把 JWT 校验拆分为独立中间层。'}]}},
        {'type': 'user', 'sessionId': 'cc-s1', 'isSidechain': True, 'timestamp': '2026-12-10T09:00:06Z', 'message': {'role': 'user', 'content': '子代理内部消息应被忽略'}},
    ]
    cc_file.write_text('\n'.join(json.dumps(x, ensure_ascii=False) for x in cc_lines) + '\n', encoding='utf-8')

    # 3. DeepSeek Harness 会话（主会话 + 子代理会话过滤）
    dsh_main = fake_home / '.dsh' / 'sessions' / 'ws-demo' / 'session-dsh-1' / 'session.v4.jsonl'
    dsh_main.parent.mkdir(parents=True, exist_ok=True)
    dsh_lines = [
        {'type': 'session', 'id': 'dsh-s1', 'cwd': '/proj/gamma', 'createdAt': '2026-12-10T10:00:00Z', 'delegationDepth': 0},
        {'type': 'session/title', 'time': '2026-12-10T10:00:02Z', 'data': {'title': 'DeepSeek 批处理翻译'}},
        {'type': 'request/context', 'time': '2026-12-10T10:00:03Z', 'data': {'model': 'deepseek-chat'}},
        {'type': 'user/message', 'time': '2026-12-10T10:00:04Z', 'data': {'content': [{'type': 'text', 'text': '把这段英文翻成简体中文'}]}},
        {'type': 'assistant/message', 'time': '2026-12-10T10:00:08Z', 'data': {'message': {'content': [{'type': 'text', 'text': '已完成翻译并核对术语。'}]}}},
    ]
    dsh_main.write_text('\n'.join(json.dumps(x, ensure_ascii=False) for x in dsh_lines) + '\n', encoding='utf-8')

    dsh_sub = fake_home / '.dsh' / 'sessions' / 'ws-demo' / 'session-dsh-sub' / 'session.v4.jsonl'
    dsh_sub.parent.mkdir(parents=True, exist_ok=True)
    dsh_sub.write_text(json.dumps({'type': 'session', 'id': 'dsh-sub', 'delegationDepth': 1, 'parentSession': 'dsh-s1'}) + '\n', encoding='utf-8')

    # 4. Antigravity 会话（含 conversation_summaries.db 标题读取与子代理过滤）
    agy_dir = fake_home / '.gemini' / 'antigravity'
    agy_log = agy_dir / 'brain' / 'agy-conv-1' / '.system_generated' / 'logs' / 'transcript.jsonl'
    agy_log.parent.mkdir(parents=True, exist_ok=True)
    agy_lines = [
        {'type': 'USER_INPUT', 'created_at': '2026-12-10T11:00:00Z', 'content': '<USER_REQUEST>\n设计一个极简图标\n</USER_REQUEST>\n<ADDITIONAL_METADATA>x</ADDITIONAL_METADATA>'},
        {'type': 'PLANNER_RESPONSE', 'created_at': '2026-12-10T11:00:05Z', 'model': 'gemini-4-neon', 'thinking': '采用纯几何线条', 'content': '已给出三套极简矢量方案。'},
    ]
    agy_log.write_text('\n'.join(json.dumps(x, ensure_ascii=False) for x in agy_lines) + '\n', encoding='utf-8')

    agy_sub = agy_dir / 'brain' / 'agy-sub-1' / '.system_generated' / 'logs' / 'transcript.jsonl'
    agy_sub.parent.mkdir(parents=True, exist_ok=True)
    agy_sub.write_text(json.dumps({'type': 'USER_INPUT', 'content': '子代理'}) + '\n', encoding='utf-8')

    con = sqlite3.connect(agy_dir / 'conversation_summaries.db')
    con.execute(
        'CREATE TABLE conversation_summaries (conversation_id text PRIMARY KEY, title text, preview text, '
        'last_modified_time text, workspace_uris text, parent_conversation_id text, nesting_depth integer)'
    )
    con.execute(
        "INSERT INTO conversation_summaries VALUES ('agy-conv-1','极简图标设计','设计一个极简图标','2026-12-10T11:00:05Z','','',0)"
    )
    con.execute(
        "INSERT INTO conversation_summaries VALUES ('agy-sub-1','子代理任务','','2026-12-10T11:00:05Z','','agy-conv-1',1)"
    )
    con.commit()
    con.close()
    return codex_file


class LocalSessionImporterTests(unittest.TestCase):
    def test_scan_all_four_agents_import_and_incremental_refresh(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            fake_home = root / 'home'
            data_dir = root / 'data'
            codex_file = _seed_fake_home(fake_home)

            store = Store(data_dir / 'wb.sqlite3')
            wb = Workbench(store, [Role('lead', '总管', '总管', '你是总管', 'acp')], provider=lambda *a: '续聊回复')
            mgr = LocalSessionImportManager(data_dir, home_dir=fake_home)

            # 1) 首次扫描四家各命中 1 条主会话（过滤掉噪音与子代理）
            scan1 = mgr.start_scan(sync=True)
            self.assertEqual(scan1['status'], 'done')
            self.assertEqual(scan1['total'], 4)
            for sid in ('codex', 'claude_code', 'deepseek', 'antigravity'):
                self.assertEqual(scan1['progress'][sid]['count'], 1)
                self.assertTrue(scan1['progress'][sid]['done'])

            by_src = {it['source']: it for it in scan1['items']}
            self.assertEqual(by_src['deepseek']['title'], 'DeepSeek 批处理翻译')
            self.assertEqual(by_src['antigravity']['title'], '极简图标设计')
            self.assertIn('优化数据库索引', by_src['codex']['title'])

            # 2) 导入 Codex 与 Claude Code 两个会话到 lead
            imp1 = mgr.import_sessions(
                wb,
                job_id=scan1['job_id'],
                keys=[by_src['codex']['key'], by_src['claude_code']['key']],
                target_role='lead',
            )
            self.assertTrue(imp1['ok'])
            self.assertEqual(imp1['imported'], 2)
            self.assertEqual(imp1['turns_added'], 2)
            self.assertEqual(imp1['first_room'], 'role:lead')

            codex_sess = imp1['first_session']
            runs_before = store.recent('role:lead', session=codex_sess)
            self.assertEqual(len(runs_before), 1)
            full_run_0 = store.get(runs_before[0]['id'])
            self.assertEqual(full_run_0['prompt'], '帮我优化数据库索引')
            self.assertIn('复合索引', full_run_0['result'])

            # 3) 外部 Codex 会话新增第 2 轮对话 -> 重新扫描应标记 has_updates=True，导入别会话时顺带增量刷新
            extra_lines = [
                {'type': 'response_item', 'timestamp': '2026-12-10T08:05:00Z', 'payload': {'type': 'message', 'role': 'user', 'content': [{'type': 'input_text', 'text': '再帮我写一下迁移 SQL'}]}},
                {'type': 'response_item', 'timestamp': '2026-12-10T08:05:10Z', 'payload': {'type': 'message', 'role': 'assistant', 'content': [{'type': 'output_text', 'text': 'CREATE INDEX IF NOT EXISTS ...'}]}},
            ]
            with codex_file.open('a', encoding='utf-8') as fh:
                for row in extra_lines:
                    fh.write(json.dumps(row, ensure_ascii=False) + '\n')

            scan2 = mgr.start_scan(sync=True)
            by_src2 = {it['source']: it for it in scan2['items']}
            self.assertTrue(by_src2['codex']['already_imported'])
            self.assertTrue(by_src2['codex']['has_updates'])
            self.assertEqual(by_src2['codex']['turn_count'], 2)

            # 导入 DeepSeek 并开启 refresh_existing=True -> Codex 自动顺带增量追加第 2 轮且不重复第 1 轮
            imp2 = mgr.import_sessions(
                wb,
                job_id=scan2['job_id'],
                keys=[by_src2['deepseek']['key']],
                target_role='lead',
                refresh_existing=True,
            )
            self.assertEqual(imp2['imported'], 1)
            self.assertEqual(imp2['refreshed'], 1)
            runs_after = store.recent('role:lead', session=codex_sess)
            self.assertEqual(len(runs_after), 2)
            # recent() 按最新倒序返回，runs_after[0] 为新追加的第 2 轮
            full_newest = store.get(runs_after[0]['id'])
            self.assertEqual(full_newest['prompt'], '再帮我写一下迁移 SQL')
            self.assertEqual(full_newest['previous'], full_run_0['id'])

    def test_http_session_import_endpoints(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            fake_home = root / 'home'
            data_dir = root / 'data'
            _seed_fake_home(fake_home)

            srv = web_app.create_server([Role('lead', '总管', '总管', '你是总管', 'acp')], data_dir, port=0)
            srv.workbench.session_importer = LocalSessionImportManager(data_dir, home_dir=fake_home)
            t = threading.Thread(target=srv.serve_forever, daemon=True)
            t.start()
            base = f'http://127.0.0.1:{srv.server_address[1]}'
            hdr = {'X-Workbench-Token': srv.token, 'Content-Type': 'application/json'}
            try:
                req = urllib.request.Request(
                    f'{base}/api/sessions/import/scan',
                    data=json.dumps({'sync': True}).encode('utf-8'),
                    headers=hdr, method='POST',
                )
                with urllib.request.urlopen(req, timeout=8) as resp:
                    scan = json.loads(resp.read().decode('utf-8'))
                self.assertEqual(scan['status'], 'done')
                self.assertEqual(scan['total'], 4)

                # GET 轮询接口可用
                req_get = urllib.request.Request(f'{base}/api/sessions/import/scan?job_id={scan["job_id"]}', headers=hdr)
                with urllib.request.urlopen(req_get, timeout=5) as resp:
                    polled = json.loads(resp.read().decode('utf-8'))
                self.assertEqual(polled['total'], 4)

                # POST 导入所选 Antigravity 会话
                agy_item = next(x for x in scan['items'] if x['source'] == 'antigravity')
                req_imp = urllib.request.Request(
                    f'{base}/api/sessions/import/apply',
                    data=json.dumps({'job_id': scan['job_id'], 'keys': [agy_item['key']], 'target_role': 'lead'}).encode('utf-8'),
                    headers=hdr, method='POST',
                )
                with urllib.request.urlopen(req_imp, timeout=8) as resp:
                    imp = json.loads(resp.read().decode('utf-8'))
                self.assertTrue(imp['ok'])
                self.assertEqual(imp['imported'], 1)
                sess_list = srv.workbench.store.sessions('role:lead')
                self.assertTrue(any('极简图标设计' in s['title'] for s in sess_list))
            finally:
                srv.shutdown()
                srv.server_close()


if __name__ == '__main__':
    unittest.main()
