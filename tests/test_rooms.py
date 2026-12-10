from contextlib import closing
import json
from pathlib import Path
import sqlite3
import tempfile
import time
import unittest

from configuration import refresh_roles
from engine import RequestError, Store, Workbench, read_roles


class RoomTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        def _cleanup_dir():
            deadline = time.monotonic() + 2.0
            while getattr(self, 'app', None) and self.app.running_ids and time.monotonic() < deadline:
                time.sleep(0.01)
            directory.cleanup()
        self.addCleanup(_cleanup_dir)
        self.data = Path(directory.name)
        self.config = Path(__file__).parents[1] / 'roles.json'
        self.store = Store(self.data / 'chat.db')
        self.seen = []
        self.app = Workbench(self.store, read_roles(self.config), self.reply)

    def reply(self, role, phase, messages, *args):
        self.seen.append((role.id, role.session_id, [m['content'] for m in messages]))
        if phase == 'conversation':
            return json.dumps({'create_group': {'name':'周末聊书', 'members':['writer','companion2']}})
        return '收到'

    def send(self, room, prompt, **options):
        kind, name = room.split(':')
        data = dict(mode='chat' if kind=='role' else 'group', room=room, role=name,
                    prompt=prompt, runtime='configured', local=False, **options)
        key = self.app.start(data)
        for _ in range(200):
            run = self.store.get(key)
            if run['status'] != 'running':
                self.assertEqual(run['status'], 'done', run['error'])
                return run
            time.sleep(.01)
        self.fail('未收到测试回包')

    def test_private_and_group_thread_isolation(self):
        for room in ('role:companion', 'group:team'):
            first = self.send(room, '记住旧内容')
            first_route = self.seen[-1][1]
            thread = self.app.change_session({'room':room, 'action':'new'})['session']
            self.assertEqual(self.store.recent(room, session=thread), [])
            with self.assertRaises(RequestError):
                self.send(room, '不允许跨会话续聊', session=thread, previous=first['id'])
            self.send(room, '新的开始', session=thread)
            self.assertNotIn('记住旧内容', ''.join(self.seen[-1][2]))
            self.assertNotEqual(self.seen[-1][1], first_route)
            self.send(room, '回到旧会话', previous=first['id'])
            self.assertIn('记住旧内容', self.seen[-1][2])
            self.assertEqual(self.seen[-1][1], first_route)
            self.app.change_session(dict(room=room, action='reset', session='main', epoch=0))
            self.assertEqual(Store(self.store.database).epoch(room, 'main'), 1)
            with self.assertRaises(RequestError):
                self.send(room, '过期设备', epoch=0)
            with self.assertRaises(RequestError):
                self.send(room, '拒绝旧上下文', epoch=1, previous=first['id'])
            self.send(room, '清空后再聊', epoch=1)
            self.assertNotIn('记住旧内容', ''.join(self.seen[-1][2]))
            self.assertNotEqual(self.seen[-1][1], first_route)
            self.assertEqual(self.store.get(first['id'])['prompt'], '记住旧内容')
            self.assertEqual(self.store.epoch(room, thread), 0)

    def test_delete_sessions(self):
        room = 'role:companion'
        self.send(room, '第一条消息')
        s2 = self.app.change_session({'room': room, 'action': 'new'})['session']
        s3 = self.app.change_session({'room': room, 'action': 'new'})['session']
        self.send(room, '会话三消息', session=s3)
        self.assertEqual([s['id'] for s in self.store.sessions(room)], [s3, s2, 'main'])

        res_s2 = self.app.change_session({'room': room, 'action': 'delete', 'session': s2})
        self.assertEqual([s['id'] for s in self.store.sessions(room)], [s3, 'main'])
        self.assertEqual(res_s2['session'], s3)

        res_s3 = self.app.change_session({'room': room, 'action': 'delete', 'session': s3})
        self.assertEqual([s['id'] for s in self.store.sessions(room)], ['main'])
        self.assertEqual(res_s3['session'], 'main')
        self.assertEqual(self.store.recent(room, session=s3), [])

        res_main = self.app.change_session({'room': room, 'action': 'delete', 'session': 'main'})
        self.assertEqual(res_main['session'], 'main')
        self.assertEqual(self.store.recent(room, session='main'), [])

        # Verify deleting a session WITH artifact_root and real artifact files cleans up disk cleanly without error
        art_root = self.data / 'artifacts'
        app_with_art = Workbench(self.store, read_roles(self.config), self.reply, artifact_root=art_root)
        s_art = app_with_art.change_session({'room': room, 'action': 'new'})['session']
        run_art = app_with_art.start({'mode': 'chat', 'room': room, 'role': 'companion', 'session': s_art, 'prompt': '生成产物', 'runtime': 'configured', 'local': False})
        for _ in range(200):
            if self.store.get(run_art)['status'] != 'running':
                break
            time.sleep(0.01)
        run_art_dir = art_root / run_art
        run_art_dir.mkdir(parents=True, exist_ok=True)
        (run_art_dir / 'output.md').write_text('# 测试产物', encoding='utf-8')
        self.assertTrue((run_art_dir / 'output.md').is_file())

        del_art_res = app_with_art.change_session({'room': room, 'action': 'delete', 'session': s_art})
        self.assertEqual(del_art_res['session'], 'main')
        self.assertFalse(run_art_dir.exists())

    def test_members_and_lead_created_group(self):
        self.assertEqual(self.app.room('group:team')['members'], list(self.app.roles))
        team = self.app.add_group({'name':'聊聊天', 'members':['companion']})
        self.send('group:'+team['id'], '嗨')
        self.assertEqual([r[0] for r in self.seen], ['companion'])
        self.app.add_group(dict(team, members=['companion','companion2']))
        self.assertEqual(self.send('group:'+team['id'],'再聊聊')['roles'], ['companion','companion2'])
        full = self.app.add_group({'name':'全部', 'members':list(self.app.roles)})
        self.assertEqual(len(self.send('group:'+full['id'], '大家好')['roles']), 8)
        self.assertEqual(self.send('group:'+full['id'], '@拆解员 你好')['roles'], ['planner'])
        result = self.send('role:lead','帮我按任务选人建群', lead_routing=True)
        event = next(e for e in result['events'] if e['phase']=='group_created')
        room = 'group:'+json.loads(event['text'])['id']
        self.assertEqual(self.app.room(room)['members'], ['writer','companion2'])
        with self.assertRaises(RequestError):
            self.send(room, '@research 你好')

    def test_migrate_real_legacy_room_and_roles(self):
        old = self.data / 'old.db'
        with closing(sqlite3.connect(old)) as db, db:
            db.execute('CREATE TABLE runs (id TEXT PRIMARY KEY, created TEXT,mode TEXT,prompt TEXT,runtime TEXT,'
                       'local INTEGER,roles TEXT,previous TEXT,status TEXT,result TEXT,error TEXT)')
            db.execute("""INSERT INTO runs VALUES ('legacy','old','chat','旧消息','configured',0,
                '["lead"]',NULL,'done','旧回复','')""")
        migrated = Store(old)
        self.assertEqual(migrated.recent('role:lead')[0]['session'],'main')
        self.assertEqual(migrated.sessions('role:lead')[0]['title'],'旧消息')
        cfg = self.data/'roles.json'
        rows = json.loads(self.config.read_text('utf8'))[:-1]
        rows[1]['model'] = 'custom'
        cfg.write_text(json.dumps(rows),'utf8')
        cfg.with_name('roles-upgrade-0.8.done').touch()
        for _ in range(2):
            refresh_roles(cfg,self.config)
        migrated_roles = read_roles(cfg)
        self.assertEqual(migrated_roles['research'].model, 'custom')
        self.assertEqual(len(migrated_roles),8)
