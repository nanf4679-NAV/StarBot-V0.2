"""Offline checks for recovery, retries, stale responses and desktop live updates."""
from concurrent.futures import ThreadPoolExecutor
from dataclasses import replace
from pathlib import Path
from tempfile import TemporaryDirectory
import http.client
import json
import threading
import time
import unittest
from unittest.mock import patch

import app
import engine
from agent_loop import Artifacts
from configuration import ConnectionSettings
from engine import Store, Workbench, RequestError, read_roles


class ContinuityTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name)
        self.roles = read_roles(app.ROOT / 'roles.json')
        self.store = Store(self.base / 'test.db')
        self.calls = []

        def provider(role, phase, messages, local, runtime):
            self.calls.append((role.id, messages))
            return 'reviewed'

        self.wb = Workbench(self.store, self.roles, provider)
        self.room = 'group:team'
        self.members = ['research', 'builder']

    def interrupted(self, **opts):
        rid = self.store.create('group', '@research @builder 复核', 'configured', False,
                                self.members, None, room=self.room, **opts)
        self.store.event(rid, 'research', 'group', '请保留表格末行。')
        return rid

    def wait(self, rid):
        for _ in range(300):
            if rid not in self.wb.running_ids:
                return self.store.get(rid)
            time.sleep(.01)
        self.fail('worker did not release run')

    def retry(self, rid, **updates):
        payload = dict(mode='group', room=self.room, session='main', epoch=0,
                       runtime='configured', local=False, retry_of=rid, retry_member='builder',
                       request_id='test-retry-' + rid)
        return self.wb.start({**payload, **updates})

    def test_recovery_is_idempotent_local_and_keeps_delivered_group_replies(self):
        rid = self.interrupted()
        other = self.interrupted(execution_host='server')
        waiting = self.interrupted(status='waiting_pc')
        original = self.store.get(rid)
        self.assertEqual(self.store.recover('desktop', self.roles), 1)
        self.assertEqual(self.store.recover('desktop', self.roles), 0)
        recovered = self.store.get(rid)
        self.assertEqual(recovered['status'], 'partial')
        self.assertIn('\n\n请保留表格末行。', recovered['result'])
        self.assertEqual(recovered['events'][0], original['events'][0])
        self.assertEqual(recovered['events'][-1]['phase'], 'interrupted')
        self.assertGreater(recovered['sync_rev'], original['sync_rev'])
        self.assertEqual(self.store.get(other)['status'], 'running')
        self.assertEqual(self.store.get(waiting)['status'], 'waiting_pc')
        self.assertEqual(self.calls, [])

    def test_retry_only_one_member_with_real_original_context(self):
        rid = self.interrupted()
        self.store.recover('desktop', self.roles)
        new_id = self.retry(rid, prompt='@lead 应忽略', auto_approve=True, previous='invalid')
        result = self.wait(new_id)
        self.assertEqual(result['status'], 'done')
        self.assertEqual(result['roles'], ['builder'])
        self.assertEqual(self.retry(rid), new_id)
        self.assertEqual(len(self.calls), 1)
        self.assertEqual(self.calls[0][0], 'builder')
        messages = str(self.calls[0][1])
        self.assertIn('请保留表格末行。', messages)
        self.assertNotIn('应忽略', messages)
        self.assertIn('@research @builder 复核', messages)
        self.assertEqual(result['previous'], rid)
        self.assertFalse(result['deferred_payload']['auto_approve'])
        self.assertEqual(self.store.get(rid)['status'], 'partial')

    def test_completed_retry_clears_attention_without_changing_original_answer(self):
        source = self.interrupted()
        self.store.recover('desktop', self.roles)
        snapshot = self.store.get(source)
        self.assertEqual(len(self.store.task_page('attention')['items']), 1)
        retry = self.retry(source)
        self.assertEqual(self.wait(retry)['status'], 'done')
        after = self.store.get(source)
        self.assertEqual(after['status'], 'partial')
        self.assertEqual(snapshot['result'], after['result'])
        self.assertEqual(after['events'][-1]['phase'], 'member_recovered')
        self.assertEqual(after['events'][-1]['text'], retry)
        self.assertEqual(self.store.task_page('attention')['items'], [])
        repaired = next(i for i in self.store.task_page()['items'] if i['id']==source)
        self.assertTrue(repaired['resolved'])
        self.assertEqual(repaired['replies'], 2)
        with self.assertRaises(RequestError):
            self.retry(source, request_id='new-attempt-' + source)

    def test_failed_retry_can_recover_and_keep_another_missing_role_visible(self):
        rid = self.store.create('group', '进度', 'configured', False, self.members, None, room=self.room)
        self.store.finish(rid, 'failed', error='offline')
        nested = self.store.create('group', '进度', 'configured', False, ['builder'], None, room=self.room,
                                   deferred_payload={'retry_of': rid, 'retry_member': 'builder'})
        self.store.finish(nested, 'failed', error='offline')
        final = self.retry(nested)
        self.assertEqual(self.wait(final)['status'], 'done')
        pending = self.store.task_page('attention')['items']
        self.assertEqual([i['id'] for i in pending], [rid])
        self.assertEqual(pending[0]['replies'], 1)
        self.assertFalse(pending[0]['resolved'])
        extra = self.retry(rid, retry_member='research', request_id='another-' + rid)
        self.assertEqual(self.wait(extra)['status'], 'done')
        self.assertEqual(self.store.task_page('attention')['items'], [])

    def test_all_failed_retry_only_explicit_member(self):
        rid = self.store.create('group', '再试一次', 'configured', False, self.members, None, room=self.room)
        self.store.finish(rid, 'failed', error='offline')
        result = self.wait(self.retry(rid))
        self.assertEqual(result['roles'], ['builder'])
        self.assertIsNone(result['previous'])
        self.assertEqual(len(self.calls), 1)

    def test_reject_cross_scope_stale_unknown_and_successful_member(self):
        rid = self.interrupted()
        with self.assertRaises(RequestError):
            self.retry(rid)
        self.store.recover()
        for other in [dict(retry_member='research'), dict(retry_member='lead'), dict(retry_member=[]),
                      dict(room='role:builder'), dict(session='other'), dict(mode='chat'), dict(epoch=1),
                      dict(runtime='demo'), dict(local=True), dict(retry_of='bad')]:
            with self.subTest(other=other), self.assertRaises(RequestError):
                self.retry(rid, **other)
        self.wb.change_session(dict(action='reset', room=self.room, session='main', epoch=0))
        with self.assertRaises(RequestError):
            self.retry(rid, epoch=1)
        self.assertEqual(self.calls, [])

    def test_pending_group_reply_never_bypasses_cloud_permission(self):
        rid = self.interrupted(cloud_tools=True)
        self.store.recover()
        with self.assertRaisesRegex(RequestError, '本机工具'):
            self.retry(rid)
        result = self.wait(self.retry(rid, allow_cloud_tools=True, computer_use=True, allow_workspace_edits=True))
        self.assertFalse(result['deferred_payload']['allow_edits'])
        self.assertFalse(result['deferred_payload']['computer_use'])

    def test_user_cancel_is_not_a_failed_member_in_the_inbox(self):
        stopped = self.interrupted()
        self.store.finish(stopped, 'failed', error='你已主动停止本次任务。')
        failed = self.interrupted()
        self.store.finish(failed, 'failed', error='本轮被点名的角色均未返回结果。')
        self.assertEqual([i['id'] for i in self.store.task_page('attention')['items']], [failed])
        statuses = {i['id']: i['status'] for i in self.store.task_page()['items']}
        self.assertEqual(statuses[stopped], 'cancelled')
        self.assertEqual(statuses[failed], 'failed')

    def test_inbox_filters_pagination_and_minimal_data(self):
        first = self.interrupted()
        self.store.recover()
        active = self.interrupted()
        for _ in range(41):
            rid = self.store.create('chat', 'data', 'demo', False, ['lead'], None)
            self.store.finish(rid, 'done', 'ok')
        page = self.store.task_page()
        self.assertTrue(page['more'])
        self.assertEqual(len(page['items']), 40)
        self.assertNotIn('deferred_payload', page['items'][0])
        self.assertNotIn('events', page['items'][0])
        self.assertEqual(self.store.task_page('active')['items'][0]['id'], active)
        attention = self.store.task_page('attention')['items']
        self.assertEqual(len(attention), 1)
        self.assertTrue(attention[0]['interrupted'])
        self.assertEqual(attention[0]['replies'], 1)
        tail = self.store.task_page(before=page['items'][-1]['id'])
        self.assertEqual(tail['items'][-1]['id'], first)
        self.assertFalse(tail['more'])
        for opts in [dict(before='invalid'), dict(view='bad')]:
            with self.assertRaises(RequestError):
                self.store.task_page(**opts)

    def test_prediction_cleanup_slow_result_and_recreation(self):
        session = self.wb.change_session(dict(action='new', room=self.room))['session']
        rid = self.interrupted(session=session)
        self.store.finish(rid, 'done', 'ok')
        self.assertTrue(self.wb._remember_prediction(self.room, session, 0, rid, 'abc'))
        self.wb.change_session(dict(action='reset', room=self.room, session=session, epoch=0))
        self.assertFalse(self.wb._remember_prediction(self.room, session, 0, rid, 'stale'))
        self.wb.change_session(dict(action='delete', room=self.room, session=session))
        self.wb._run_post_turn_intelligence(rid, self.room, session, 0, '叫我测试员', 'test', include_current_turn=True)
        self.assertFalse(self.wb._next_predictions)
        self.assertEqual(self.store.list_memories(), [])

    def test_async_late_prediction_does_not_replace_newer(self):
        first = self.interrupted()
        self.store.finish(first, 'done', 'ok')
        last = self.interrupted()
        self.store.finish(last, 'done', 'ok')
        self.assertTrue(self.wb._remember_prediction(self.room, 'main', 0, last, 'good'))
        self.assertFalse(self.wb._remember_prediction(self.room, 'main', 0, first, 'stale'))
        self.assertEqual(self.wb.predict_next_prompt(self.room)['text'], 'good')

    def test_two_writers_use_distinct_staging_files(self):
        payloads = [bytes([index + 1]) * 51000 for index in range(12)]
        def publish(data):
            return Artifacts(self.base, 'a' * 32).write_bytes('capture.png', data)
        with ThreadPoolExecutor(max_workers=4) as pool:
            self.assertEqual(list(pool.map(publish, payloads)), ['capture.png'] * len(payloads))
        dest = self.base / ('a' * 32)
        self.assertIn((dest / 'capture.png').read_bytes(), payloads)
        self.assertEqual(list(dest.glob('*.tmp')), [])

    def test_update_lead_does_not_overwrite_teammates_or_carry_credentials(self):
        cfg = self.base / 'roles.json'
        cfg.write_bytes((app.ROOT / 'roles.json').read_bytes())
        self.roles['lead'] = replace(self.roles['lead'], api_key_env='OLD_KEY')
        old = self.roles['builder']
        service = ConnectionSettings(cfg, self.base)
        for name in ('codex', 'acp', 'claude_code', 'deepseek_harness'):
            res = service.update(self.wb, dict(id='lead', provider=name, endpoint=None, model='',
                                              api_key_env=None, thinking=None, key='', apply_scope='single'))
            self.assertEqual(res['applied_roles'], ['lead'])
            saved = read_roles(cfg)
            self.assertEqual(saved['lead'].provider, name)
            self.assertIsNone(saved['lead'].api_key_env)
            self.assertEqual(saved['builder'].provider, old.provider)
            self.assertNotIn('on_cancel_hook', cfg.read_text('utf8'))


class LivePollTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.server = app.create_server(read_roles(app.ROOT / 'roles.json'), Path(tmp.name))
        self.addCleanup(self.server.server_close)
        self.wb = self.server.workbench
        threading.Thread(target=self.server.serve_forever, args=(.02,), daemon=True).start()
        self.addCleanup(self.server.shutdown)

    def get(self, uri, status=200):
        conn = http.client.HTTPConnection('127.0.0.1', self.server.server_port, timeout=4)
        try:
            conn.request('GET', '/api/' + uri)
            res = conn.getresponse()
            self.assertEqual(res.status, status)
            return json.loads(res.read())
        finally:
            conn.close()

    def test_unchanged_revision_sends_live_only_then_full_on_commit(self):
        store = self.wb.store
        rid = store.create('chat', 'ok', 'demo', False, ['lead'], None)
        self.wb.live_output[rid] = {}
        url = 'run?id=' + rid
        turn = self.get(url)
        poll = url + '&if_running_rev=' + str(turn['sync_rev']) + '&markers_since=0'
        with patch.object(store, 'session_usage', wraps=store.session_usage) as usage:
            self.wb.set_output(rid, 'lead', 'reply', '一')
            first = self.get(poll)
            self.assertTrue(first['tick'])
            self.assertIn('pointer_markers', first)
            self.assertEqual(first['live'][0]['text'], '一')
            self.assertNotIn('events', first)
            self.assertFalse(usage.called)
            self.wb.set_output(rid, 'lead', 'reply', '二')
            self.assertEqual(self.get(poll)['live'][0]['text'], '二')
            store.event(rid, 'lead', 'native_tool', 'event')
            updated = self.get(poll)
            self.assertNotIn('tick', updated)
            self.assertEqual(updated['events'][0]['text'], 'event')
            self.assertEqual(usage.call_count, 1)
        store.finish(rid, 'done', 'finished')
        self.assertEqual(self.get(url + '&if_running_rev=' + str(updated['sync_rev']))['result'], 'finished')
        self.assertEqual(self.get('task-list?view=active')['items'], [])
        self.get('task-list?view=unknown', 400)
        self.get('task-list?before=broken', 400)

