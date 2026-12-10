"""Contract tests. All storage is in-memory and all provider calls are local doubles."""

import json
import sqlite3
import unittest
from contextlib import nullcontext
from unittest.mock import Mock, patch
from uuid import uuid4

import memory_intelligence as memory


def fact(content, category='其他', **fields):
    return {'category': category, 'content': content, **fields}


class ExtractionTests(unittest.TestCase):
    def test_implicit_long_term_signals(self):
        for category, examples in {
            '称呼与身份': ['叫我阿星', '称呼我为小林', '我是独立开发者', '我的名字叫林星'],
            '喜好与习惯': ['我喜欢简体中文', '我不喜欢营销腔', '我习惯先看测试',
                       '我平时让 Codex 写代码，自己做总控验收'],
            '工作偏好与规则': ['以后都用中文回复', '别给我加表情', '不要写得太夸张',
                         '你可以交给 Codex 去做', '回复不要夸张营销腔，用简洁正式的简体中文'],
            '正在做的事': ['我在做开源项目', '我正在开发开源项目 StarBot', '我的项目叫 StarBot',
                       '我的服务器是 Debian', '我本地有 ComfyUI'],
        }.items():
            for prompt in examples:
                with self.subTest(prompt=prompt):
                    items = memory.extract_memories_for_turn(prompt, '')['long_term']
                    self.assertEqual(items, [fact(prompt, category, replaces_id='', confidence=0.9)])

    def test_explicit_memory_and_unambiguous_name_change(self):
        for verb in ('记住', '记一下'):
            result = memory.extract_memories_for_turn(verb + '：以后叫我小林', '',
                        existing_long=[{'id': 'old', 'content': '叫我阿星'}])
            self.assertEqual(result['long_term'][0]['replaces_id'], 'old')
            self.assertEqual(result['long_term'][0]['content'], '以后叫我小林')

    def test_separate_task_from_stable_fact_in_same_message(self):
        result = memory.extract_memories_for_turn('我喜欢简洁的文案，这次帮我做一个宣传片，不要太长。', '没问题')
        self.assertEqual(result['long_term'][0]['content'], '我喜欢简洁的文案')
        self.assertEqual(result['short_term'], [fact('这次帮我做一个宣传片，不要太长', '正在做的事', confidence=0.85)])

    def test_noise_questions_examples_and_temporary_reminders(self):
        for prompt in ('早上好！', '我的名字叫什么？', '我是想问怎么安装？', '例如，叫我小张。',
                       '我今天喜欢这个方案', '记住今天的错误码是 503', '假如我是开发者', '帮我升级'):
            with self.subTest(prompt=prompt):
                result = memory.extract_memories_for_turn(prompt, '我猜用户叫小李，正在开发 StarBot。')
                self.assertEqual(result['long_term'], [])
        self.assertEqual(memory.extract_memories_for_turn('帮我升级', '')['short_term'], [])

    def test_task_length_bound(self):
        result = memory.extract_memories_for_turn('下一步帮我排查并修复' + '连接错误' * 50, '')
        self.assertEqual(len(result['short_term']), 1)
        self.assertEqual(len(result['short_term'][0]['content']), 85)
        self.assertEqual(result['long_term'], [])

    def test_long_task_keeps_trailing_constraint(self):
        result = memory.extract_memories_for_turn('帮我做一个' + '宣传片' * 40 + '，不要太长。', '')
        focus = result['short_term'][0]['content']
        self.assertLessEqual(len(focus), 85)
        self.assertTrue(focus.startswith('帮我做一个'))
        self.assertTrue(focus.endswith('不要太长'))

    def test_personal_fact_before_a_question(self):
        result = memory.extract_memories_for_turn('我正在开发 StarBot，你能帮我设计一个方案吗？', '')
        self.assertEqual(result['long_term'][0]['content'], '我正在开发 StarBot')
        self.assertEqual(len(result['short_term']), 1)

    def test_llm_fence_context_scope_limits_and_replacement(self):
        payload = {
            'long_term': [fact('称呼改为小星', '称呼与身份', replaces_id='m1'),
                          fact('用户喜欢黑咖啡', '喜好与习惯', replaces_id='short-id')],
            'short_term': [fact('写' * 100), fact('先发预览'), fact('额外任务')],
        }
        llm = Mock(return_value='```json\n' + json.dumps(payload) + '\n```')
        result = memory.extract_memories_for_turn('称呼改为小星。', '好的。',
                    existing_long=[dict(id='m1', content='原称呼')],
                    existing_short=[dict(id='short-id', content='写稿')], llm_call=llm)
        system, context = llm.call_args.args
        self.assertIn('一次性问答', system)
        self.assertEqual(json.loads(context)['assistant'], '好的。')
        self.assertEqual(json.loads(context)['existing_long'][0]['id'], 'm1')
        self.assertEqual([r['replaces_id'] for r in result['long_term']], ['m1', ''])
        self.assertEqual(len(result['short_term']), 2)
        self.assertEqual(len(result['short_term'][0]['content']), 90)

    def test_failed_provider_or_invalid_structure_falls_back(self):
        for llm in (Mock(side_effect=TimeoutError), Mock(return_value='broken'), Mock(return_value='{}'),
                    Mock(return_value='{"long_term":"bad","short_term":[]}'),
                    Mock(return_value='{"long_term":[{}],"short_term":[]}')):
            with self.subTest(llm=llm):
                result = memory.extract_memories_for_turn('叫我小林', '', llm_call=llm)
                self.assertEqual(result['long_term'][0]['content'], '叫我小林')

    def test_valid_empty_model_response_is_authoritative(self):
        empty = {'long_term': [], 'short_term': []}
        self.assertEqual(memory.extract_memories_for_turn('叫我小林', '',
                         llm_call=Mock(return_value=json.dumps(empty))), empty)


class StorageTests(unittest.TestCase):
    def setUp(self):
        self.db = sqlite3.connect(':memory:')
        self.addCleanup(self.db.close)
        # Store.connect() yields a SQLite connection. Use the same contract
        # without creating a database file or closing the fixture between turns.
        self.store = Mock(connect=lambda: nullcontext(self.db))

    def apply(self, long=(), short=(), **kwargs):
        return memory.apply_extracted_memories(self.store, {'long_term': long, 'short_term': short}, **kwargs)

    def test_partial_migration_preserves_legacy_rows_and_insert_defaults(self):
        self.db.execute("""CREATE TABLE memories(id TEXT PRIMARY KEY, category TEXT, content TEXT,
                         source TEXT, pinned INTEGER, created TEXT, updated TEXT, room TEXT NOT NULL DEFAULT '')""")
        self.db.execute("INSERT INTO memories(id,content,pinned) VALUES ('legacy','旧偏好',1)")
        self.db.commit()
        for _ in range(2):
            memory.ensure_memory_schema(self.db)
        self.db.execute("INSERT INTO memories(id,content) VALUES ('manual','手动记录')")
        rows = self.db.execute('SELECT scope,room,session,confidence FROM memories').fetchall()
        self.assertEqual(rows, [('long_term', '', '', 0.85)] * 2)
        self.assertEqual(self.db.execute("SELECT content,pinned FROM memories WHERE id='legacy'").fetchone(), ('旧偏好', 1))

    def test_schema_does_not_commit_caller_transaction(self):
        self.db.execute('BEGIN')
        memory.ensure_memory_schema(self.db)
        self.db.rollback()
        self.assertIsNone(self.db.execute("SELECT name FROM sqlite_master WHERE name='memories'").fetchone())

    def test_real_store_legacy_manual_fact_and_two_automatic_turns(self):
        from engine import Store

        # Keep the real Store lifecycle and SQL. Redirect only the connection
        # destination, so independent connections share one ephemeral database.
        uri = f'file:{uuid4().hex}?mode=memory&cache=shared'
        connect = sqlite3.connect
        anchor = connect(uri, uri=True)
        self.addCleanup(anchor.close)
        with patch('engine.sqlite3.connect', side_effect=lambda path, **opts: connect(uri, uri=True, **opts)):
            store = Store(':memory:')
            manual = store.save_memory('我喜欢简洁的回答', pinned=True)
            turn1 = memory.extract_memories_for_turn('叫我小林，帮我做一个宣传片方案。', '')
            first = memory.apply_extracted_memories(store, turn1, room='role:lead')
            old_id = first['added_long'][0]['id']
            turn2 = memory.extract_memories_for_turn('以后叫我阿星', '', existing_long=first['added_long'])
            changed = memory.apply_extracted_memories(store, turn2, room='role:lead')
            self.assertEqual([r['id'] for r in changed['updated_long']], [old_id])
            self.assertEqual(len(first['added_short']), 1)
            self.assertEqual(anchor.execute('SELECT scope,pinned FROM memories WHERE id=?', (manual['id'],)).fetchone(),
                             ('long_term', 1))
            self.assertEqual(anchor.execute("SELECT count(*) FROM memories").fetchone(), (3,))

    def test_replay_and_near_duplicate_while_preserving_changed_meaning(self):
        first = self.apply([fact('我喜欢用Ｃｏｄｅｘ写代码。')])
        self.assertEqual(len(first['added_long']), 1)
        result = self.apply([fact('我平时喜欢用 codex 写代码！'), fact('我不喜欢用 Codex 写代码')])
        self.assertEqual([r['content'] for r in result['added_long']], ['我不喜欢用 Codex 写代码'])
        retry = self.apply([fact('我喜欢用Ｃｏｄｅｘ写代码。')])
        self.assertEqual(retry, {'added_long': [], 'updated_long': [], 'added_short': []})
        versions = self.apply([fact('我本地默认使用 Python 3.11'), fact('我本地默认使用 Python 3.12')])
        self.assertEqual(len(versions['added_long']), 2)

    def test_replacement_keeps_identity_pin_creation_time_and_merges_duplicate(self):
        a, b = self.apply([fact('叫我阿星'), fact('叫我小林')])['added_long']
        with self.db:
            self.db.execute('UPDATE memories SET pinned=1 WHERE id=?', (b['id'],))
        changed = self.apply([fact('叫我小林', '称呼与身份', replaces_id=a['id'], confidence=0.97)], source='对话')
        row, = changed['updated_long']
        self.assertEqual((row['id'], row['created'], row['pinned']), (a['id'], a['created'], 1))
        self.assertEqual((row['category'], row['confidence'], row['source']), ('称呼与身份', 0.97, '对话'))
        self.assertEqual(self.db.execute('SELECT id FROM memories').fetchall(), [(a['id'],)])

    def test_identical_text_is_independent_per_scope_room_and_session(self):
        item = fact('先写方案')
        first = self.apply([item], [item], room='role:lead')
        long, = first['added_long']
        short, = first['added_short']
        self.assertEqual((long['room'], long['session']), ('', ''))
        self.assertEqual((short['room'], short['session']), ('role:lead', 'main'))
        for kwargs in ({'room': 'role:lead', 'session': 'two'}, {'room': 'role:other'}):
            self.assertEqual(len(self.apply(short=[item], **kwargs)['added_short']), 1)
        self.assertEqual(self.apply(short=[item], room='role:lead')['added_short'], [])
        self.apply([fact('新的长期事实', replaces_id=short['id'])])
        self.assertEqual(self.db.execute('SELECT content FROM memories WHERE id=?', (short['id'],)).fetchone(), ('先写方案',))

    def test_caps_keep_pins_latest_rows_and_other_sessions(self):
        original = self.apply([fact('固定偏好')], [fact('固定目标')])
        self.db.execute('UPDATE memories SET pinned=1')
        self.apply(short=[fact('别处的任务')], session='other')
        changes = self.apply([fact(f'设备型号 {n}') for n in range(151)], [fact(f'任务 {n}') for n in range(10)])
        self.assertEqual(len(changes['added_long']), 150)
        self.assertEqual([r['content'] for r in changes['added_short']], [f'任务 {n}' for n in range(2, 10)])
        self.assertEqual(self.db.execute('SELECT COUNT(*) FROM memories').fetchone()[0], 161)
        self.assertIsNone(self.db.execute("SELECT id FROM memories WHERE content='设备型号 0'").fetchone())
        self.assertEqual(self.db.execute('SELECT id FROM memories WHERE pinned=1 ORDER BY rowid').fetchall(),
                         [(original['added_long'][0]['id'],), (original['added_short'][0]['id'],)])

    def test_partial_write_rolls_back_both_scopes_and_retry_succeeds(self):
        memory.ensure_memory_schema(self.db)
        self.db.execute("""CREATE TRIGGER reject_short BEFORE INSERT ON memories WHEN new.scope='short_term'
                            BEGIN SELECT RAISE(ABORT,'write failed'); END""")
        with self.assertRaises(sqlite3.IntegrityError):
            self.apply([fact('跨会话事实')], [fact('当前任务')])
        self.assertEqual(self.db.execute('SELECT COUNT(*) FROM memories').fetchone(), (0,))
        self.db.execute('DROP TRIGGER reject_short')
        self.assertEqual(len(self.apply([fact('跨会话事实')], [fact('当前任务')])['added_short']), 1)

    def test_prompt_block_is_compact_and_scoped(self):
        self.assertEqual(memory.build_memory_prompt_block([], []), '')
        block = memory.build_memory_prompt_block([fact('喜欢中文')], [fact('先写测试')])
        self.assertEqual(block, '【长期记忆 · 关于用户的稳定偏好与背景】\n- 喜欢中文\n\n'
                                '【当前会话短期工作记忆 · 近期目标与约束】\n- 先写测试')


class PredictionTests(unittest.TestCase):
    def predict(self, assistant, llm=None, user='帮我整理需求'):
        return memory.predict_next_user_turn([{'user': user, 'assistant': assistant}], llm_call=llm)

    def test_only_single_explicit_confirmation(self):
        for reply, action in [('要不要我现在帮你整理需求？', '整理需求'), ('需要我直接开始写草稿吗？', '开始写草稿')]:
            for llm in (None, Mock(side_effect=TimeoutError)):
                with self.subTest(reply=reply, llm=llm):
                    self.assertEqual(self.predict(reply, llm), f'可以，{action}。')

    def test_abstain_on_closure_alternatives_and_non_confirmation(self):
        for reply in ('任务已完成。', '任务已完成。要不要我现在帮你写草稿？', '你想先做文案还是分镜？',
                      '1. 文案 2. 分镜\n要不要我现在帮你写文案？', '需要我整理需求或者写文案吗？',
                      '需要我写草稿？需要我整理需求？', '需要我整理哪种方案？',
                      '整理需求时为什么要我写草稿？', '需要我了解什么？', '谢谢。', '接下来可以写文案。'):
            with self.subTest(reply=reply):
                self.assertEqual(self.predict(reply), '')
        self.assertEqual(memory.predict_next_user_turn([]), '')

    def test_context_is_chronological_compact_and_relevant(self):
        llm = Mock(return_value='建议：先整理 StarBot 的需求。')
        turns = [{'user': f'第{n}轮 StarBot 需求', 'assistant': '正在梳理需求'} for n in range(7)]
        predicted = memory.predict_next_user_turn(turns, [fact('我在做 StarBot'), fact('我喜欢绿茶')],
                                                   [fact('落实需求范围')], llm_call=llm)
        self.assertEqual(predicted, '先整理 StarBot 的需求。')
        system, ctx = llm.call_args.args
        self.assertEqual(system, memory.PREDICT_NEXT_SYSTEM_PROMPT)
        ctx = json.loads(ctx)
        self.assertEqual(ctx['recent_turns'], turns[-5:])
        self.assertEqual(ctx['long_memories'], ['我在做 StarBot'])
        self.assertEqual(ctx['short_memories'], ['落实需求范围'])

    def test_clean_reasoning_prefix_quotes_and_lines(self):
        for raw, expected in [
            ('<think>多行\n思考</think>\n“你可以说：先导出预览。”\n解释', '先导出预览。'),
            ('建议：先打开“设置”', '先打开“设置”'), ('建议：「先写草稿」', '先写草稿'),
            ('<thinking>未结束的思考', ''), ('草稿推理</analysis>\n下一句话：继续。', '继续。'),
            ('```text\n“先整理需求。”\n```', '先整理需求。'),
        ]:
            with self.subTest(raw=raw):
                self.assertEqual(memory.clean_predicted_prompt(raw), expected)

    def test_valid_abstention_and_explanations_are_not_replaced_by_fallback(self):
        for raw in ('', '空', '无', '无需追问', '任务已完成。', '""', '用户可能想继续', '解' * 141):
            with self.subTest(raw=raw):
                self.assertEqual(self.predict('需要我直接开始写草稿吗？', Mock(return_value=raw)), '')


if __name__ == '__main__':
    unittest.main()
