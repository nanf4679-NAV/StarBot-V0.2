"""Desktop page and streaming invariants. Everything runs on loopback, with no model."""
import http.client
import json
import tempfile
import threading
import unittest
from pathlib import Path
from unittest.mock import patch

import app
import engine


class DesktopTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.server = app.create_server(engine.read_roles(app.ROOT / 'roles.json'), Path(tmp.name))
        self.addCleanup(self.server.server_close)
        self.agent = self.server.workbench
        self.store = self.agent.store
        self.room = 'role:research'
        threading.Thread(target=self.server.serve_forever, args=(0.02,), daemon=True).start()
        self.addCleanup(self.server.shutdown)

    def get(self, query, status=200):
        conn = http.client.HTTPConnection('127.0.0.1', self.server.server_port, timeout=5)
        try:
            conn.request('GET', '/api/' + query)
            resp = conn.getresponse()
            self.assertEqual(resp.status, status)
            return json.loads(resp.read())
        finally:
            conn.close()

    def add(self, n, previous=None, **opts):
        rid = self.store.create('chat', '观星' * 100, 'demo', False, ['research'], previous,
                                room=self.room, **opts)
        self.store.event(rid, 'research', 'chat', str(n))
        self.store.save_usage(rid, 'research', {'input': n, 'output': n + 1})
        self.store.finish(rid, 'done', f'回答{n}')
        return rid

    def test_page_matches_single_runs_across_epochs_and_sessions(self):
        ids = [self.add(i, epoch=i // 20) for i in range(33)]
        self.add(50, session='other')
        url = 'runs?room=role:research&session=main'
        self.assertNotIn('events', self.get(url)['runs'][0])
        with patch.object(self.store, 'session_usage', wraps=self.store.session_usage) as usage:
            page = self.get(url + '&detail=page')['runs']
            self.assertEqual(usage.call_count, 2)
        self.assertEqual([r['id'] for r in page], ids[:2:-1])
        for i in (0, 12, 13, 29):
            self.assertEqual(page[i], self.get('run?id=' + page[i]['id']))
        tail = self.get(url + '&detail=page&before=' + ids[3])['runs']
        self.assertEqual([r['id'] for r in tail], ids[2::-1])
        self.get(url + '&detail=page&before=bad', 404)
        self.get('runs?room=role:missing&detail=page', 404)

    def test_live_page_and_machine_scope(self):
        machine = self.store.create('machine', 'test', 'demo', False, ['lead'], None)
        rid = self.store.create('chat', 'test', 'demo', False, ['research'], None, room=self.room)
        self.agent.live_output[rid] = {}
        self.agent.append_output(rid, 'research', 'reply', '⌛')
        run = self.get('runs?room=role:research&detail=page')['runs'][0]
        self.assertEqual(run, self.get('run?id=' + rid))
        self.assertEqual(self.get('runs?detail=machine')['runs'], [self.get('run?id=' + machine)])
        self.assertNotIn('events', self.get('runs?detail=page')['runs'][0])
        self.assertIn('markers', self.get('run?id=' + rid + '&markers_since=0')['pointer_markers'])
        self.assertNotIn('pointer_markers', self.get('run?id=' + rid))

    def test_history_one_snapshot_and_scope_checks(self):
        prev = None
        for n in range(12):
            prev = self.add(n, prev)
        with patch.object(self.store, 'connect', wraps=self.store.connect) as db:
            hist = self.agent.chat_history(prev, 'chat', ['research'], 'demo', False, room=self.room)
            self.assertEqual(db.call_count, 1)
        self.assertEqual(hist[-1]['content'], '回答11')
        self.assertEqual(len(hist), 8)
        self.assertIn('回答2', hist[0]['content'])
        for kwargs in ({'session': 'other'}, {'room': 'role:lead'}, {'epoch': 1}):
            with self.assertRaises(engine.RequestError):
                self.agent.chat_history(prev, 'chat', ['research'], 'demo', False, **kwargs)
        with self.assertRaises(engine.RequestError):
            self.agent.chat_history('missing', 'chat', ['research'], 'demo', False)

    def test_stream_snapshot_bounds_and_reset(self):
        a = self.agent
        a.live_output['r'] = {}
        a.set_output('r', 'writer', 'reply', '初稿')
        before = a.output('r')
        a.append_output('r', 'writer', 'reply', '字' * 20000)
        a.append_output('r', 'writer', 'thought', '复核')
        self.assertEqual(before[0]['text'], '初稿')
        self.assertEqual(len(a.output('r')[0]['text']), 16000)
        a.clear_output('r', 'writer', 'reply')
        self.assertEqual(a.output('r')[0]['kind'], 'thought')
        a.clear_output('r')
        a.append_output('r', 'writer', 'reply', '延迟到达')
        self.assertEqual(a.output('r'), [])

    def test_conversation_filter_reset_and_leading_whitespace(self):
        shown = []
        gate = engine.ConversationStream(shown.append, shown.clear)
        for text in ('  ', '{"internal":', 'true}', 'hidden'):
            gate(text)
        self.assertEqual(shown, [])
        gate.clear()
        gate('   ')
        gate('你好')
        gate('，星穹')
        self.assertEqual(''.join(shown), '   你好，星穹')
        gate.clear()
        gate(' `')
        gate('more')
        self.assertEqual(shown, [])


    def test_group_keeps_every_speaker_and_complete_public_result(self):
        messages = {}
        def ask(role, phase, text, history):
            messages[role] = text
            if role == 'research':
                return '查阅记录' + '长' * 16000 + '结论是周六'
            return '时间改成晚八点' if role == 'builder' else '已核对'
        status, result = self.agent.group(['research', 'builder', 'verifier'], '请核对', ask)
        self.assertEqual(status, 'done')
        self.assertIn('长' * 16000, result)
        for text in ('查阅记录', '结论是周六', '时间改成晚八点'):
            self.assertIn(text, messages['verifier'])
        self.assertLessEqual(len(messages['verifier'].split('本轮已有发言：\n')[1]), 12000)
        self.assertEqual(engine._group_context(['甲', '乙']), '甲\n\n乙')

    def test_long_answer_keeps_conclusion_without_mutating_history(self):
        rid = self.add(1)
        answer = '正文开始' + '长' * 8000 + '结论在最后'
        self.store.finish(rid, 'done', answer)
        history = self.agent.chat_history(rid, 'chat', ['research'], 'demo', False, room=self.room)
        self.assertTrue(history[-1]['content'].startswith('正文开始'))
        self.assertTrue(history[-1]['content'].endswith('结论在最后'))
        self.assertLessEqual(len(history[-1]['content']), 4500)
        self.assertEqual(self.store.get(rid)['result'], answer)
