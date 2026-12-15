"""Ensure delayed local memory extraction respects the state the user can see."""
import json
from contextlib import nullcontext
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

from engine import Store, Workbench, read_roles
import memory_intelligence as memory
from memory_intelligence import apply_extracted_memories, predict_next_user_turn


class ComparisonTests(unittest.TestCase):
    def test_different_version_numbers_skip_costly_fuzzy_matching(self):
        prefix = '常用文档处理工具' * 26
        with patch.object(memory, 'SequenceMatcher', wraps=memory.SequenceMatcher) as compare:
            self.assertFalse(memory._similar(prefix + '3.11', prefix + '3.12'))
            compare.assert_not_called()

    def test_filler_screen_alone_cannot_merge_distinct_text(self):
        self.assertTrue(memory._similar('平时使用最近版本的编辑器', '使用最近版本的编辑器'))
        self.assertFalse(memory._similar('长期维护开发文档一', '长期维护开发文档'))


class DelayedExtractionTests(unittest.TestCase):
    room = 'role:writer'

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.store = Store(Path(tmp.name) / 'memory.db')
        self.wb = Workbench(self.store, read_roles(Path(__file__).parents[1] / 'roles.json'), Mock())
        self.run = self.store.create('chat', '帮我整理项目。', 'configured', False, ['writer'],
                                     None, room=self.room)
        self.store.finish(self.run, 'done', '任务已完成。')
        self.fact = self.store.save_memory('称呼我小星', category='称呼与身份')

    def delayed(self, operation, change=None):
        def extract(_system, context):
            if 'existing_long' not in json.loads(context):
                return ''
            operation()
            return json.dumps(dict(long_term=[
                change or dict(content='称呼我阿云', category='称呼与身份', replaces_id=self.fact['id']),
                dict(content='常用简体中文', category='工作偏好与规则'),
            ], short_term=[]))
        self.wb._run_post_turn_intelligence(self.run, self.room, 'main', 0,
                                           '叫我阿云，以后都用简体中文。', '任务已完成。',
                                           fast_llm=extract)
        return {m['content']: m for m in self.store.list_memories()}

    def test_deleting_while_extracting_does_not_resurrect_old_fact(self):
        rows = self.delayed(lambda: self.store.delete_memory(self.fact['id']))
        self.assertEqual(set(rows), {'常用简体中文'})

    def test_stale_duplicate_without_replaces_id_is_not_reinserted(self):
        rows = self.delayed(lambda: self.store.delete_memory(self.fact['id']),
                            dict(content='称呼我小星。', category='称呼与身份'))
        self.assertEqual(set(rows), {'常用简体中文'})

    def test_editing_while_extracting_does_not_lose_manual_update(self):
        rows = self.delayed(lambda: self.store.save_memory(
            '称呼我小月', mem_id=self.fact['id'], category='称呼与身份', pinned=True))
        self.assertEqual(set(rows), {'称呼我小月', '常用简体中文'})
        self.assertTrue(rows['称呼我小月']['pinned'])

    def test_delayed_merge_cannot_erase_a_new_manual_record(self):
        rows = self.delayed(lambda: self.store.save_memory('称呼我阿云', category='称呼与身份', pinned=True))
        self.assertEqual(rows['称呼我阿云']['source'], '手动记录')
        self.assertTrue(rows['称呼我阿云']['pinned'])
        self.assertIn('常用简体中文', rows)

    def test_unchanged_target_can_still_be_corrected(self):
        rows = self.delayed(lambda: None)
        self.assertEqual(set(rows), {'称呼我阿云', '常用简体中文'})
        self.assertEqual(rows['称呼我阿云']['id'], self.fact['id'])

    def test_short_term_delete_during_extraction_keeps_new_work_only(self):
        fact = self.store.save_memory('提交项目文档', category='正在做的事', scope='short_term', room=self.room)

        def extract(_system, context):
            if 'existing_short' not in json.loads(context):
                return ''
            self.store.delete_memory(fact['id'])
            return json.dumps(dict(long_term=[], short_term=[
                dict(content='提交项目文档。'), dict(content='准备演示材料')]))

        self.wb._run_post_turn_intelligence(self.run, self.room, 'main', 0,
                                            '帮我整理项目。', '任务已完成。', fast_llm=extract)
        rows = self.store.list_memories(scope='short_term', room=self.room)
        self.assertEqual([r['content'] for r in rows], ['准备演示材料'])

    def test_prediction_never_reuses_facts_deleted_while_extracting(self):
        prompt, reply = '称呼我小星，提交项目文档', '需要我帮你整理项目文档吗？'
        rid = self.store.create('chat', prompt, 'configured', False, ['writer'], None, room=self.room)
        self.store.finish(rid, 'done', reply)
        predictions = []

        def extract(_system, context):
            data = json.loads(context)
            if 'existing_long' in data:
                self.store.delete_memory(self.fact['id'])
                return json.dumps(dict(long_term=[], short_term=[]))
            predictions.append(data['long_memories'])
            return ''

        self.wb._run_post_turn_intelligence(rid, self.room, 'main', 0, prompt, reply, fast_llm=extract)
        self.assertEqual(predictions, [[]])

    def test_local_prediction_includes_the_just_completed_turn(self):
        prompt, reply = '帮我做份文案', '需要我帮你整理项目文档吗？'
        rid = self.store.create('chat', prompt, 'configured', False, ['writer'], None, room=self.room)
        self.wb._run_post_turn_intelligence(rid, self.room, 'main', 0, prompt, reply, include_current_turn=True)
        self.store.finish(rid, 'done', reply)
        prediction = self.wb.predict_next_prompt(self.room)
        self.assertEqual(prediction['run_id'], rid)
        self.assertEqual(prediction['text'], '可以，整理项目文档。')

    def test_explicit_stop_preempts_model_prediction(self):
        for user in ('算了', '先不弄了。', '先不用了', '取消', '到此为止'):
            with self.subTest(user=user):
                remote = Mock(return_value='可以，继续执行。')
                answer = predict_next_user_turn([dict(user=user, assistant='好的。')], llm_call=remote)
                self.assertEqual(answer, '')
                remote.assert_not_called()

    def test_finished_turn_without_a_question_does_not_offer_duplicate_work(self):
        remote = Mock(return_value='继续执行。')
        result = predict_next_user_turn([dict(user='整理文档', assistant='任务已完成。')], llm_call=remote)
        self.assertEqual(result, '')
        remote.assert_not_called()

    def test_read_access_and_empty_extraction_do_not_take_the_write_lock(self):
        with self.store.connect() as writer, self.store.connect() as reader:
            reader.execute('PRAGMA busy_timeout=0')
            writer.execute('BEGIN IMMEDIATE')
            writer.execute('UPDATE memories SET content=? WHERE id=?', ('pending', self.fact['id']))
            with patch.object(self.store, 'connect', lambda: nullcontext(reader)):
                rows = self.store.list_memories()
                self.assertEqual(rows[0]['content'], '称呼我小星')
                empty = apply_extracted_memories(self.store, {}, room=self.room, source_turn=(self.run, 0))
                self.assertFalse(any(empty.values()))
                stale = apply_extracted_memories(self.store, {}, room=self.room, source_turn=(self.run, 1))
                self.assertTrue(stale['stale'])
            writer.rollback()


if __name__ == '__main__':
    unittest.main()
