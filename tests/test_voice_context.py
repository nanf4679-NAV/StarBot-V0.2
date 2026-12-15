"""Fast voice privacy and session lifetime with a real Store and no audio or network."""
import json
from pathlib import Path
import tempfile
import threading
import unittest
from unittest.mock import Mock, patch

from engine import Store, Workbench, read_roles
from voice import VoiceService


class VoiceContextTests(unittest.TestCase):
    room = 'role:writer'

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.store = Store(root / 'test.db')
        self.wb = Workbench(self.store, read_roles(Path(__file__).parents[1] / 'roles.json'), Mock())
        self.voice = VoiceService(root)
        self.voice._read_prefs = Mock(return_value={'fast_llm_enabled': True})
        self.config = {'provider': 'opencode', 'model': 'test', 'api_key': '', 'endpoint': 'https://fixture.invalid'}
        self.voice._resolve_fast_llm = Mock(return_value=self.config)
        self.conn = Mock()
        self.voice._open_conn = Mock(return_value=(self.conn, '/v1'))
        self.response = self.conn.getresponse.return_value
        self.response.status = 200
        content = json.dumps({'route': 'direct', 'reply': '你好，今天过得怎么样？'})
        self.response.read.return_value = json.dumps({'choices': [{'message': {'content': content}}]}).encode()

    def call(self, **updates):
        values = dict(room=self.room, role='writer', session='main', text='你好，聊两句')
        values.update(updates)
        return self.voice.fast_voice_turn(values, workbench=self.wb)

    def seed(self, text, *, room=None, session='main', local=False, tools=False, epoch=0):
        room = room or self.room
        run = self.store.create('chat', text, 'configured', local, [room[5:]], None, tools, room, session, epoch)
        self.store.finish(run, 'done', '答复' + text)
        return run

    def sent(self):
        return json.loads(self.conn.request.call_args.args[2])['messages'][-1]['content']

    def assert_skipped(self, result):
        self.assertFalse(result['available'])
        self.assertEqual(result['reply'], '')
        self.assertFalse(result.get('run_id'))
        self.conn.request.assert_not_called()

    def test_direct_chat_uses_only_current_room_session_and_topic_without_global_memory(self):
        other = self.store.new_session(self.room)['session']
        self.seed('其他会话', session=other)
        self.seed('其他角色', room='role:lead')
        self.seed('旧话题')
        self.store.reset_context(self.room, 'main', 0)
        self.seed('当前话题', epoch=1)
        self.store.save_memory('不应外发的长期偏好', pinned=True)
        self.store.save_memory('临时内容', scope='short_term', room=self.room)
        res = self.call(epoch=1)
        self.assertEqual(res['route'], 'direct')
        self.assertIn('当前话题', self.sent())
        for phrase in ('其他角色', '其他会话', '旧话题', '不应外发', '临时内容'):
            self.assertNotIn(phrase, self.sent())
        saved = self.store.get(res['run_id'])
        self.assertEqual((saved['room'], saved['session'], saved['epoch']), (self.room, 'main', 1))
        self.assertEqual(saved['result'], res['reply'])

    def test_private_request_flags_bypass_model_lookup(self):
        for flag in ('local', 'local_only', 'cloud_tools'):
            with self.subTest(flag=flag):
                self.assert_skipped(self.call(**{flag: True}))
        self.voice._resolve_fast_llm.assert_not_called()

    def test_call_without_selected_topic_skips_fast_route_without_stale_warning(self):
        self.seed('另一个视图的历史')
        result = self.call(epoch=None)
        self.assert_skipped(result)
        self.assertNotEqual(result['reason'], 'stale_context')
        self.voice._resolve_fast_llm.assert_not_called()

    def test_named_chat_is_not_affected_by_private_main_and_can_explicitly_remember(self):
        self.store.set_session_local(self.room, 'main', True)
        sid = self.store.new_session(self.room)['session']
        self.seed('单独的新会话', session=sid)
        result = self.call(session=sid, epoch=0, text='记住我叫阿云')
        self.assertEqual(result['route'], 'direct')
        self.assertIn('单独的新会话', self.sent())
        self.assertEqual(self.store.get(result['run_id'])['session'], sid)
        self.assertEqual([row['content'] for row in self.store.list_memories()], ['我叫阿云'])

    def test_local_only_session_with_plain_history_never_sends_text(self):
        self.seed('不能传出去')
        self.store.set_session_local(self.room, 'main', True)
        self.assert_skipped(self.call(text='请记住我叫阿云'))
        self.assertEqual(self.store.list_memories(), [])

    def test_stored_local_turn_protects_the_session_even_outside_the_latest_four(self):
        self.seed('离线记录', local=True)
        for n in range(5):
            self.seed(f'后来对话{n}')
        self.assert_skipped(self.call())

    def test_tool_context_is_not_replayed_to_fast_model(self):
        self.seed('文件摘要', tools=True)
        self.assert_skipped(self.call())

    def test_fresh_topic_can_chat_after_tools_without_inheriting_files_or_summaries(self):
        self.seed('上一话题的工具内容', tools=True)
        self.store.reset_context(self.room, 'main', 0)
        self.seed('【上下文压缩纪要】过往工作', epoch=1)
        self.assertEqual(self.call(epoch=1, save_to_history=False)['route'], 'direct')
        self.assertNotIn('过往工作', self.sent())
        document = self.store.create('chat', '附件提问', 'configured', False, ['writer'], None,
                                     room=self.room, epoch=1, attachments=[{'name': 'doc.txt'}])
        self.store.finish(document, 'done', '文件内容')
        self.seed('新话题', epoch=1)
        self.assertEqual(self.call(epoch=1)['route'], 'direct')
        self.assertIn('新话题', self.sent())
        for hidden in ('工具内容', '过往工作', '文件内容', '附件提问'):
            self.assertNotIn(hidden, self.sent())

    def test_deleted_foreign_and_mismatched_contexts_cannot_fall_back_to_lead(self):
        deleted = self.store.new_session(self.room)['session']
        self.store.delete_session(self.room, deleted)
        foreign = self.store.new_session('role:lead')['session']
        for updates in (dict(session=deleted), dict(session=foreign), dict(room='role:missing'),
                        dict(role='lead'), dict(epoch=10)):
            with self.subTest(updates=updates):
                self.assert_skipped(self.call(**updates))
        self.assertEqual(self.store.recent('role:lead'), [])
        self.assertEqual(self.store.recent(self.room), [])

    def test_store_error_does_not_fall_through_to_global_memories(self):
        with patch.object(self.store, 'connect', side_effect=OSError('busy')):
            self.assert_skipped(self.call())

    def test_context_change_before_send_prevents_dispatch(self):
        def resolve(*args, **kwargs):
            self.store.set_session_local(self.room, 'main', True)
            return self.config
        self.voice._resolve_fast_llm.side_effect = resolve
        self.assert_skipped(self.call())

    def test_late_reply_does_not_recreate_a_deleted_main_session_or_capture_memory(self):
        self.seed('原话题')
        self.conn.request.side_effect = lambda *a: self.store.delete_session(self.room, 'main')
        result = self.call(text='请记住我叫阿云')
        self.assertEqual(result.get('reason'), 'stale_context')
        self.assertEqual(result['reply'], '')
        self.assertEqual(self.store.recent(self.room), [])
        self.assertEqual(self.store.list_memories(), [])
        self.conn.request.reset_mock(side_effect=True)
        self.assert_skipped(self.call())

    def test_late_reply_cannot_enter_a_new_topic_or_changed_privacy_scope(self):
        for operation in ('reset', 'local', 'newer'):
            with self.subTest(operation=operation):
                sid = self.store.new_session(self.room)['session']
                def update(*args):
                    if operation == 'reset':
                        self.store.reset_context(self.room, sid, 0)
                    elif operation == 'local':
                        self.store.set_session_local(self.room, sid, True)
                    else:
                        self.seed('较新的消息', session=sid)
                self.conn.request.side_effect = update
                result = self.call(session=sid, epoch=0)
                self.assertEqual(result.get('reason'), 'stale_context')
                self.assertFalse(result['reply'])
                self.assertFalse(result.get('run_id'))
                self.assertFalse(any(r['user'] == '你好，聊两句' for r in self.store.recent_turns(self.room, sid)))

    def test_reset_during_a_failed_request_cancels_escalation_for_the_old_topic(self):
        for failure in ('timeout', 'http'):
            with self.subTest(failure=failure):
                sid = self.store.new_session(self.room)['session']
                def fail(*args):
                    self.store.reset_context(self.room, sid, 0)
                    if failure == 'timeout':
                        raise TimeoutError('mock timeout')
                    self.response.status = 503
                self.conn.request.side_effect = fail
                result = self.call(session=sid, epoch=0)
                self.assertEqual(result.get('reason'), 'stale_context')
                self.assertFalse(result['available'])

    def test_concurrent_turn_commits_once_without_locking_while_waiting(self):
        waiting, resume = threading.Event(), threading.Event()
        delayed = []

        def pause_first(*args):
            if not waiting.is_set():
                waiting.set()
                if not resume.wait(4):
                    raise TimeoutError('model held the workbench lock')

        self.conn.request.side_effect = pause_first
        worker = threading.Thread(target=lambda: delayed.append(self.call(text='第一句')))
        worker.start()
        try:
            self.assertTrue(waiting.wait(4))
            fresh = self.call(text='第二句')
        finally:
            resume.set()
            worker.join(5)
        self.assertFalse(worker.is_alive())
        self.assertEqual(fresh['route'], 'direct')
        self.assertEqual(delayed[0].get('reason'), 'stale_context')
        turns = self.store.recent_turns(self.room)
        self.assertEqual([t['user'] for t in turns], ['第二句'])

    def test_conversations_do_not_share_a_remote_session_key(self):
        sid = self.store.new_session(self.room)['session']
        self.call(save_to_history=False)
        first = self.conn.request.call_args.args[3]['x-opencode-session']
        self.call(session=sid, save_to_history=False)
        self.assertNotEqual(first, self.conn.request.call_args.args[3]['x-opencode-session'])
        self.assertEqual(self.store.recent(self.room), [])


if __name__ == '__main__':
    unittest.main()
