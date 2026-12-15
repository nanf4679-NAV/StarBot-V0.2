"""针对外部 V0.2 缺陷审计报告 11 项发现的全套端到端回归单元测试。"""

from datetime import datetime
import io
import json
from pathlib import Path
import tempfile
import threading
import time
import unittest
import zipfile

from agent_extensions import KnowledgeBase
from agent_loop import _execute_agent_tool
from attachments import AttachmentStore
from automations import AutomationManager
from checkpoints import CheckpointManager, RollbackConflictError
import engine
from machine import ToolError, Toolbox, Workspace
from turbo_engine import BatchMapReduceManager


ROOT = Path(__file__).resolve().parents[1]


def _make_sample_docx(text: str) -> bytes:
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w', zipfile.ZIP_DEFLATED) as zf:
        zf.writestr(
            'word/document.xml',
            f'<?xml version="1.0" encoding="UTF-8"?>'
            f'<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">'
            f'<w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>',
        )
    return buf.getvalue()


def _make_sample_xlsx(text: str) -> bytes:
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w', zipfile.ZIP_DEFLATED) as zf:
        zf.writestr(
            'xl/sharedStrings.xml',
            f'<?xml version="1.0" encoding="UTF-8"?>'
            f'<sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">'
            f'<si><t>{text}</t></si></sst>',
        )
        zf.writestr(
            'xl/worksheets/sheet1.xml',
            '<?xml version="1.0" encoding="UTF-8"?>'
            '<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">'
            '<sheetData><row r="1"><c r="A1" t="s"><v>0</v></c></row></sheetData></worksheet>',
        )
    return buf.getvalue()


def _make_sample_pptx(text: str) -> bytes:
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w', zipfile.ZIP_DEFLATED) as zf:
        zf.writestr(
            'ppt/slides/slide1.xml',
            f'<?xml version="1.0" encoding="UTF-8"?>'
            f'<p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" '
            f'xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">'
            f'<p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>',
        )
    return buf.getvalue()


def _make_sample_pdf(text: str) -> bytes:
    # 标准未压缩 PDF 文本流，stdlib PDF 解析器可直接提取括号内正文
    stream = f'BT /F1 12 Tf 72 720 Td ({text}) Tj ET'
    body = (
        '%PDF-1.4\n'
        '1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n'
        '2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n'
        '3 0 obj << /Type /Page /Parent 2 0 R /Contents 4 0 R >> endobj\n'
        f'4 0 obj << /Length {len(stream)} >>\nstream\n{stream}\nendstream\nendobj\n'
        '%%EOF\n'
    )
    return body.encode('latin-1')


class V02AuditFixesTests(unittest.TestCase):
    def test_1_delete_large_512kb_plus_file_and_atomic_rollback(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            ws_dir = root / 'ws'
            ws_dir.mkdir()
            ws = Workspace(ws_dir)
            cp = CheckpointManager(root / 'data')

            big_bytes = b'A' * 512_001
            big_file = ws_dir / 'large_asset.bin'
            big_file.write_bytes(big_bytes)

            tb = Toolbox(root / 'machine.json', default=ws_dir)
            tb.set_auto_approve('run_big_1', True)

            # 同一轮先删除 512,001 字节文件，再创建一个小文件
            out_del, _ = _execute_agent_tool(
                'delete_file', {'path': 'large_asset.bin'},
                workspace=ws, toolbox=tb, artifacts=None, log=None,
                run_id='run_big_1', role_id='builder', checkpoints=cp,
            )
            self.assertFalse(big_file.exists())
            self.assertIn('支持一键回滚恢复', out_del)

            _execute_agent_tool(
                'write_file', {'path': 'small_new.txt', 'text': 'hello', 'overwrite': True},
                workspace=ws, toolbox=tb, artifacts=None, log=None,
                run_id='run_big_1', role_id='builder', checkpoints=cp,
            )
            self.assertTrue((ws_dir / 'small_new.txt').is_file())

            cps = cp.list_checkpoints(run_id='run_big_1')
            self.assertEqual(len(cps), 1)
            res = cp.rollback(cps[0]['id'])
            self.assertTrue(res['ok'])
            # 大文件完整无损恢复，新建小文件被清理
            self.assertEqual(big_file.read_bytes(), big_bytes)
            self.assertFalse((ws_dir / 'small_new.txt').exists())

    def test_1b_missing_snapshot_aborts_atomically_without_touching_other_files(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            ws_dir = root / 'ws'
            ws_dir.mkdir()
            cp = CheckpointManager(root / 'data')

            a = ws_dir / 'orig.txt'
            a.write_text('original', encoding='utf-8')
            rec = cp.record_file_change(
                run_id='run_atom', role_id='builder', workspace_root=ws_dir,
                target_path=a, before_exists=True, before_bytes=b'original',
                after_text='', after_exists=False, after_bytes=None,
            )
            a.unlink()
            b = ws_dir / 'new_small.txt'
            b.write_text('keep me if rollback aborts', encoding='utf-8')
            cp.record_file_change(
                run_id='run_atom', role_id='builder', workspace_root=ws_dir,
                target_path=b, before_exists=False, before_bytes=None,
                after_text='keep me if rollback aborts',
            )
            # 模拟原始快照意外缺失
            for bak in (root / 'data' / 'checkpoints' / rec['checkpoint_id']).glob('*.bak'):
                bak.unlink()
            with self.assertRaises(ValueError) as ctx:
                cp.rollback(rec['checkpoint_id'])
            self.assertIn('未改动任何文件', str(ctx.exception))
            # 原子预检中止：新建小文件绝不能被误删
            self.assertTrue(b.is_file())

    def test_2_rollback_blocks_overwriting_subsequent_manual_edit(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            ws_dir = root / 'ws'
            ws_dir.mkdir()
            ws = Workspace(ws_dir)
            cp = CheckpointManager(root / 'data')

            tb = Toolbox(root / 'machine.json', default=ws_dir)
            tb.set_auto_approve('run_conf', True)
            f = ws_dir / 'doc.txt'
            f.write_text('v0 original', encoding='utf-8')
            _execute_agent_tool(
                'write_file', {'path': 'doc.txt', 'text': 'v1 agent edit', 'overwrite': True},
                workspace=ws, toolbox=tb, artifacts=None, log=None,
                run_id='run_conf', role_id='builder', checkpoints=cp,
            )
            # 用户随后手工再次编辑
            f.write_text('v2 user manual edit', encoding='utf-8')
            cid = cp.list_checkpoints(run_id='run_conf')[0]['id']

            with self.assertRaises(RollbackConflictError) as ctx:
                cp.rollback(cid)
            self.assertEqual(len(ctx.exception.conflicts), 1)
            self.assertEqual(ctx.exception.conflicts[0]['rel_path'], 'doc.txt')
            # 用户的手工编辑必须完好无损
            self.assertEqual(f.read_text(encoding='utf-8'), 'v2 user manual edit')

            # 用户明确确认后允许 force=True 强制回滚
            res = cp.rollback(cid, force=True)
            self.assertTrue(res['ok'])
            self.assertEqual(f.read_text(encoding='utf-8'), 'v0 original')

    def test_3_office_and_pdf_work_across_attachments_batch_and_kb(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            samples_dir = root / 'docs'
            samples_dir.mkdir()
            files = {
                'sample.docx': (_make_sample_docx('StarBot Docx Alpha Keyword 9911'), 'StarBot Docx Alpha Keyword 9911'),
                'sample.xlsx': (_make_sample_xlsx('StarBot Xlsx Beta Keyword 9922'), 'StarBot Xlsx Beta Keyword 9922'),
                'sample.pptx': (_make_sample_pptx('StarBot Pptx Gamma Keyword 9933'), 'StarBot Pptx Gamma Keyword 9933'),
                'sample.pdf': (_make_sample_pdf('StarBot Pdf Delta Keyword 9944 End'), 'StarBot Pdf Delta Keyword 9944 End'),
            }
            paths = []
            att_store = AttachmentStore(root / 'uploads')
            for fname, (blob, needle) in files.items():
                p = samples_dir / fname
                p.write_bytes(blob)
                paths.append(str(p))
                # 1) 附件解析入口
                meta = att_store.save_upload(fname, 'application/octet-stream', blob)
                rec = att_store.get_record(meta['id'])
                self.assertIn(needle.split()[1], rec['text'])

            # 2) 知识库入口（不再触发 TypeError）
            kb = KnowledgeBase(root / 'data')
            kb_res = kb.add_source(str(samples_dir), name='office_pack')
            self.assertTrue(kb_res['ok'])
            self.assertEqual(kb_res['stats']['files'], 4)
            for _fname, (_blob, needle) in files.items():
                hits = kb.search(needle.split()[3], top_k=3)
                self.assertTrue(hits, f'知识库未检索到 {needle}')

            # 3) 批量处理入口
            store = engine.Store(root / 'data' / 'wb.sqlite3')
            wb = engine.Workbench(store, engine.read_roles(ROOT / 'roles.json'))
            mgr = BatchMapReduceManager(root / 'data')
            seen_bodies = {}

            def runner(stage, title, body, _prompt):
                if stage == 'map':
                    seen_bodies[title] = body
                    return f'OK:{title}'
                return f'REDUCED:{len(seen_bodies)}'

            job = mgr.start_batch(
                {'source_type': 'files', 'files': paths, 'map_prompt': '提取关键词', 'reduce_enabled': True, 'concurrency': 4},
                workbench=wb,
                direct_runner=runner,
            )
            for _ in range(100):
                cur = mgr.get_batch(job['id'])
                if cur['status'] in ('done', 'failed', 'cancelled'):
                    break
                time.sleep(0.05)
            cur = mgr.get_batch(job['id'])
            self.assertEqual(cur['status'], 'done')
            self.assertEqual(cur['succeeded'], 4)
            self.assertEqual(cur['failed'], 0)
            self.assertEqual(len(seen_bodies), 4)
            self.assertIn('9911', seen_bodies['sample.docx'])
            self.assertIn('9922', seen_bodies['sample.xlsx'])
            self.assertIn('9933', seen_bodies['sample.pptx'])
            self.assertIn('9944', seen_bodies['sample.pdf'])

    def test_4_batch_reduce_hierarchical_covers_all_30_items(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            store = engine.Store(root / 'wb.sqlite3')
            wb = engine.Workbench(store, engine.read_roles(ROOT / 'roles.json'))
            mgr = BatchMapReduceManager(root / 'batch_data')

            items = [{'title': f'ITEM_TITLE_{i:02d}', 'content': f'input {i}'} for i in range(1, 31)]
            reduce_inputs = []

            def runner(stage, title, body, _prompt):
                if stage == 'map':
                    # 每条输出 2,190 字符，30 条合计 ~66,000 字符（超过旧版 48,000 硬截断线）
                    prefix = f'RESULT_FOR_{title}:'
                    return prefix + ('X' * (2190 - len(prefix)))
                reduce_inputs.append(body)
                return f'SUMMARY_CHUNK_{len(reduce_inputs)}'

            job = mgr.start_batch(
                {'source_type': 'items', 'items': items, 'map_prompt': '分析', 'reduce_enabled': True, 'concurrency': 8},
                workbench=wb,
                direct_runner=runner,
            )
            for _ in range(150):
                cur = mgr.get_batch(job['id'])
                if cur['status'] in ('done', 'failed', 'cancelled'):
                    break
                time.sleep(0.05)
            cur = mgr.get_batch(job['id'])
            self.assertEqual(cur['status'], 'done')
            self.assertEqual(cur['succeeded'], 30)
            self.assertEqual(cur['reduce_covered'], 30)
            self.assertGreaterEqual(cur['reduce_groups'], 2)
            # 确认全部 30 条（包括第 23–30 条）均真实进入了汇总模型输入！
            all_reduce_text = '\n'.join(reduce_inputs)
            for i in range(1, 31):
                self.assertIn(f'ITEM_TITLE_{i:02d}', all_reduce_text, f'遗漏条目 {i}')
            self.assertIn('30/30', cur['reduce_output'])

    def test_5_cancel_during_reduce_stays_cancelled_forever(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            store = engine.Store(root / 'wb.sqlite3')
            wb = engine.Workbench(store, engine.read_roles(ROOT / 'roles.json'))
            mgr = BatchMapReduceManager(root / 'batch_data')

            entered_reduce = threading.Event()
            release_reduce = threading.Event()

            def runner(stage, title, body, _prompt):
                if stage == 'map':
                    return f'mapped {title}'
                entered_reduce.set()
                release_reduce.wait(timeout=5.0)
                return 'late reduce output'

            job = mgr.start_batch(
                {'source_type': 'items', 'items': ['a', 'b'], 'map_prompt': '分析', 'reduce_enabled': True, 'concurrency': 2},
                workbench=wb,
                direct_runner=runner,
            )
            self.assertTrue(entered_reduce.wait(timeout=5.0))
            mgr.cancel_batch(job['id'])
            self.assertEqual(mgr.get_batch(job['id'])['status'], 'cancelled')
            release_reduce.set()
            time.sleep(0.25)
            final = mgr.get_batch(job['id'])
            self.assertEqual(final['status'], 'cancelled')
            self.assertEqual(final['reduce_output'], '')

    def test_6_delete_session_purges_orphan_attachments_and_keeps_shared(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            store = engine.Store(root / 'wb.sqlite3')
            wb = engine.Workbench(store, engine.read_roles(ROOT / 'roles.json'), provider=lambda *a: '收到')

            a_priv = wb.attachments.save_upload('secret.txt', 'text/plain', b'confidential notes only in session A')
            a_shared = wb.attachments.save_upload('shared.txt', 'text/plain', b'shared notes in A and B')

            s1 = wb.change_session({'room': 'role:lead', 'action': 'new'})['session']
            s2 = wb.change_session({'room': 'role:lead', 'action': 'new'})['session']

            rid1 = wb.start({
                'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': s1,
                'runtime': 'demo', 'local': True, 'prompt': '读附件', 'attachments': [a_priv['id'], a_shared['id']],
            })
            rid2 = wb.start({
                'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': s2,
                'runtime': 'demo', 'local': True, 'prompt': '读共享附件', 'attachments': [a_shared['id']],
            })
            for rid in (rid1, rid2):
                for _ in range(80):
                    if wb.store.get(rid)['status'] == 'done':
                        break
                    time.sleep(0.03)

            priv_blob = Path(a_priv['local_path'])
            priv_meta = wb.attachments._meta_path(a_priv['id'])
            shared_blob = Path(a_shared['local_path'])
            shared_meta = wb.attachments._meta_path(a_shared['id'])
            self.assertTrue(priv_blob.is_file() and priv_meta.is_file())

            # 删除会话 s1：独占附件原件和元数据被彻底删除，共享附件保留
            wb.change_session({'room': 'role:lead', 'action': 'delete', 'session': s1})
            self.assertFalse(priv_blob.exists())
            self.assertFalse(priv_meta.exists())
            self.assertTrue(shared_blob.is_file() and shared_meta.is_file())

            # 删除会话 s2 后，共享附件的最后一个引用也解除，随之物理删除
            wb.change_session({'room': 'role:lead', 'action': 'delete', 'session': s2})
            self.assertFalse(shared_blob.exists())
            self.assertFalse(shared_meta.exists())

    def test_7_watch_folder_12_files_dispatches_remaining_2_next_tick(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            watch_dir = root / 'inbox'
            watch_dir.mkdir()
            store = engine.Store(root / 'wb.sqlite3')
            wb = engine.Workbench(store, engine.read_roles(ROOT / 'roles.json'), provider=lambda *a: '已处理')
            mgr = AutomationManager(root / 'data', workbench=wb)
            res = mgr.upsert_job({
                'name': '目录值守', 'trigger_type': 'watch_folder',
                'watch_folder': str(watch_dir), 'watch_patterns': '*.txt',
                'role_id': 'lead', 'prompt': '汇总新增文档', 'enabled': True,
            })
            jid = res['job']['id']

            for i in range(1, 13):
                (watch_dir / f'doc_{i:02d}.txt').write_text(f'content {i}', encoding='utf-8')

            # 第一轮只派发前 10 份，并保留后 2 份未标已见
            fired1 = mgr.tick()
            self.assertEqual(len(fired1), 1)
            rid1 = fired1[0][1]
            for _ in range(120):
                if wb.store.get(rid1)['status'] == 'done' and rid1 not in wb.running_ids:
                    break
                time.sleep(0.03)
            job_after_1 = next(j for j in mgr.list_jobs() if j['id'] == jid)
            self.assertEqual(len(job_after_1['seen_files']), 10)

            # 第二轮自动派发剩余 2 份，全部 12 份无一遗漏
            fired2 = mgr.tick()
            self.assertEqual(len(fired2), 1)
            rid2 = fired2[0][1]
            p2 = wb.store.get(rid2)['prompt']
            self.assertIn('doc_11.txt', p2)
            self.assertIn('doc_12.txt', p2)
            for _ in range(120):
                if wb.store.get(rid2)['status'] == 'done' and rid2 not in wb.running_ids:
                    break
                time.sleep(0.03)
            job_after_2 = next(j for j in mgr.list_jobs() if j['id'] == jid)
            self.assertEqual(len(job_after_2['seen_files']), 12)

    def test_8_daily_8_30_normalized_and_invalid_cron_rejected(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            store = engine.Store(root / 'wb.sqlite3')
            wb = engine.Workbench(store, engine.read_roles(ROOT / 'roles.json'), provider=lambda *a: '早报完成')
            mgr = AutomationManager(root / 'data', workbench=wb)

            saved = mgr.upsert_job({
                'name': '早报', 'trigger_type': 'daily', 'time_hhmm': '8:30',
                'role_id': 'lead', 'prompt': '输出早报', 'enabled': True, 'web_search': False,
            })
            self.assertEqual(saved['job']['time_hhmm'], '08:30')
            fired = mgr.tick(now_dt=datetime(2026, 12, 10, 8, 30, 0))
            self.assertEqual(len(fired), 1)
            rid = fired[0][1]
            for _ in range(80):
                if wb.store.get(rid)['status'] == 'done':
                    break
                time.sleep(0.03)

            # 非法 Cron 分钟 90 / 小时 25 必须被保存拦截
            for bad_cron in ('90 8 * * *', '0 25 * * *', '*/0 * * * *', '50-10 * * * *', 'abc * * * *'):
                with self.assertRaises(ValueError):
                    mgr.upsert_job({
                        'name': '非法Cron', 'trigger_type': 'cron', 'cron_expr': bad_cron,
                        'role_id': 'lead', 'prompt': '测试',
                    })

    def test_9_compact_13_turns_preserves_turn_1_unique_decision(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            store = engine.Store(root / 'wb.sqlite3')
            wb = engine.Workbench(store, engine.read_roles(ROOT / 'roles.json'))

            for i in range(1, 14):
                p = '唯一早期决策：DECISION_ALPHA_TURN_1 必须保留' if i == 1 else f'第 {i} 轮常规讨论'
                a = '已确认采用 DECISION_ALPHA_TURN_1 架构方案' if i == 1 else f'第 {i} 轮常规回复'
                rid = store.create('chat', p, 'demo', True, ['lead'], None, False, 'role:lead', 'main', 0)
                store.finish(rid, 'done', result=a)

            res = wb.change_session({'room': 'role:lead', 'session': 'main', 'action': 'compact'})
            self.assertEqual(res['archived_turns'], 13)
            self.assertEqual(res['covered_turns'], 13)
            comp_run = store.get(res['compacted_run_id'])
            self.assertIn('DECISION_ALPHA_TURN_1', comp_run['result'])

    def test_10_version_alignment_across_components(self):
        manifest = (ROOT / 'android' / 'AndroidManifest.xml').read_text(encoding='utf-8')
        plugin = json.loads((ROOT / '.antigravity-plugin' / 'plugin.json').read_text(encoding='utf-8'))
        csproj = (ROOT / 'windows_native' / 'AgyWorkbench.csproj').read_text(encoding='utf-8')
        # Windows allows a hotfix number or a preview label. File versions stay numeric.
        import re
        from xml.etree import ElementTree as ET
        project = ET.fromstring(csproj)
        version = project.findtext('.//Version')
        self.assertRegex(version, r'^\d+\.\d+\.\d+(?:\.\d+|-preview\.[1-9]\d*)?$')
        numeric = version.partition('-')[0]
        file_version = numeric if numeric.count('.') == 3 else numeric + '.0'
        for field in ('AssemblyVersion', 'FileVersion'):
            self.assertEqual(project.findtext('.//' + field), file_version)
        build = (ROOT / 'build-desktop.ps1').read_text(encoding='utf-8-sig')
        self.assertRegex(build, r"\$Version\s*=\s*'" + re.escape(version) + "'")
        self.assertRegex(plugin['version'], r'^\d+\.\d+\.\d+$')
        self.assertIn(f'android:versionName="{plugin["version"]}"', manifest)


if __name__ == '__main__':
    unittest.main()
