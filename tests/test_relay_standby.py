"""Tests for PC-offline tablet continuation, local-only privacy, waiting_pc handoff, and single execution."""

from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import http.client
import json
from pathlib import Path
import tempfile
import threading
import time
import unittest

from app import create_server
from engine import read_roles
from machine import Toolbox
from relay_server import create_relay_server
from relay_sync import RelaySync


class MockDomesticAPIHandler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        return

    def do_POST(self):
        size = int(self.headers.get('Content-Length', '0'))
        body = json.loads(self.rfile.read(size))
        auth = self.headers.get('Authorization', '')
        if auth != 'Bearer sk-domestic-test-key':
            self.send_response(401)
            self.end_headers()
            self.wfile.write(b'{"error":"bad key"}')
            return
        messages = body.get('messages') or []
        last = messages[-1]['content'] if messages else ''
        full_text = '\n'.join(m.get('content', '') for m in messages)
        sys_text = messages[0]['content'] if messages else ''

        if getattr(self.server, 'slow_delay', 0):
            time.sleep(self.server.slow_delay)
        self.server.call_count += 1

        if '只返回 JSON 对象，键必须为' in last:
            reply = json.dumps({'writer': '整理三条杭州周末轻装出行贴士。'}, ensure_ascii=False)
        elif '把最终总结放在 JSON 的 summary 字段' in last:
            reply = json.dumps({'summary': '撰稿员已在云端服务器完成杭州周末出行贴士整理。'}, ensure_ascii=False)
        elif '私聊时直接用普通文字答复' in sys_text and ('撰稿员' in last or '贴士' in last):
            reply = json.dumps({'delegate': 'writer', 'task': '写三条简短实用的杭州周末轻装出行贴士。'}, ensure_ascii=False)
        elif '你的分工：' in last:
            reply = '1. 带一把晴雨两用伞；2. 穿舒适步行鞋逛西湖；3. 提前预约热门博物馆。'
        elif '刚才说的是哪儿' in last or '哪儿' in last:
            place = '杭州' if '杭州' in full_text else '未知地点'
            reply = f'你刚才在电脑上说的是周末想去{place}！'
        else:
            reply = f'服务器国产模型已收到：{last[:60]}'

        payload = json.dumps({
            'id': 'chatcmpl-test',
            'model': body.get('model') or 'deepseek-chat',
            'choices': [{'index': 0, 'message': {'role': 'assistant', 'content': reply}}],
            'usage': {'prompt_tokens': 120, 'completion_tokens': 36, 'prompt_cache_hit_tokens': 60},
        }, ensure_ascii=False).encode('utf-8')
        self.send_response(200)
        self.send_header('Content-Type', 'application/json; charset=utf-8')
        self.send_header('Content-Length', str(len(payload)))
        self.end_headers()
        self.wfile.write(payload)


def _http_json(port, method, path, payload=None, headers=None):
    conn = http.client.HTTPConnection('127.0.0.1', port, timeout=10)
    try:
        hdrs = dict(headers or {})
        raw = None
        if payload is not None:
            raw = json.dumps(payload, ensure_ascii=False).encode('utf-8')
            hdrs['Content-Type'] = 'application/json'
        conn.request(method, path, raw, hdrs)
        resp = conn.getresponse()
        data = json.loads(resp.read())
        return resp.status, data
    finally:
        conn.close()


class RelayStandbyTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.base = Path(self.tmp.name)

        # 1. Mock domestic OpenAI-compatible API server
        self.domestic_api = ThreadingHTTPServer(('127.0.0.1', 0), MockDomesticAPIHandler)
        self.domestic_api.call_count = 0
        self.domestic_api.slow_delay = 0.0
        self.api_thread = threading.Thread(target=self.domestic_api.serve_forever, daemon=True)
        self.api_thread.start()
        self.addCleanup(self.domestic_api.server_close)
        self.addCleanup(self.domestic_api.shutdown)

        # 2. Standby Relay Server
        self.relay_dir = self.base / 'relay-server'
        self.relay_httpd = create_relay_server(
            self.relay_dir, host='127.0.0.1', port=0, lease_ttl=2.0, allow_loopback_api=True
        )
        self.relay_port = self.relay_httpd.server_port
        self.sync_token = self.relay_httpd.relay.auth['sync_token']
        self.tablet_token = self.relay_httpd.relay.auth['tablet_token']
        self.relay_thread = threading.Thread(target=self.relay_httpd.serve_forever, daemon=True)
        self.relay_thread.start()
        self.addCleanup(self.relay_httpd.server_close)
        self.addCleanup(self.relay_httpd.shutdown)

    def _start_pc(self, pc_dir: Path):
        pc_dir.mkdir(parents=True, exist_ok=True)
        roles_file = pc_dir / 'roles.json'
        if not roles_file.exists():
            roles_file.write_bytes((Path(__file__).parents[1] / 'roles.json').read_bytes())
        toolbox = Toolbox(pc_dir / 'machine.json', default=pc_dir / 'workspace')
        (pc_dir / 'workspace').mkdir(parents=True, exist_ok=True)
        toolbox.choose(pc_dir / 'workspace')
        pc_calls = []

        def pc_provider(role, phase, messages, local, runtime):
            pc_calls.append((role.id, phase, messages[-1]['content']))
            if local and role.tools:
                return json.dumps({'reply': f'电脑端 {role.name} 已处理：{messages[-1]["content"][:60]}'}, ensure_ascii=False)
            if '杭州' in messages[-1]['content']:
                return '杭州周末很舒服，可以第一天逛西湖，第二天去龙井村喝茶。'
            if phase == 'plan':
                return json.dumps({'builder': '执行桌面任务'}, ensure_ascii=False)
            if phase == 'finish':
                return json.dumps({'summary': '电脑已按原角色配置完成任务。'}, ensure_ascii=False)
            return f'电脑端 {role.name} ({role.model}) 已处理：{messages[-1]["content"][:60]}'

        server = create_server(read_roles(roles_file), pc_dir, port=0, toolbox=toolbox, config=roles_file)
        if getattr(server, 'relay', None):
            server.relay.close()
        server.workbench.provider = pc_provider
        server.relay = RelaySync(server.workbench, pc_dir, allow_http=True, interval=0.25)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        return server, thread, pc_calls

    def _wait_until(self, predicate, timeout=8.0):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            val = predicate()
            if val:
                return val
            time.sleep(0.08)
        self.fail('Condition did not become true within timeout')

    def test_hangzhou_offline_continuation_dispatch_and_local_privacy(self):
        pc_dir = self.base / 'pc-data'
        pc_srv, pc_thread, pc_calls = self._start_pc(pc_dir)
        pc_headers = {'X-Workbench-Token': pc_srv.token}
        tablet_headers = {'X-Device-Token': self.tablet_token}

        try:
            # Configure relay + server domestic model from PC
            status, cfg = _http_json(pc_srv.server_port, 'POST', '/api/relay', {
                'action': 'connect',
                'server_url': f'http://127.0.0.1:{self.relay_port}',
                'sync_token': self.sync_token,
            }, pc_headers)
            self.assertEqual(status, 200)
            self.assertTrue(cfg['connected'])

            status, mcfg = _http_json(pc_srv.server_port, 'POST', '/api/relay', {
                'action': 'server_model',
                'provider': 'deepseek',
                'endpoint': f'http://127.0.0.1:{self.domestic_api.server_port}/v1',
                'model': 'deepseek-chat',
                'key': 'sk-domestic-test-key',
            }, pc_headers)
            self.assertEqual(status, 200)
            self.assertTrue(mcfg['server_model']['ready'])
            # Ensure server API key is NOT saved on PC disk
            self.assertNotIn('sk-domestic-test-key', (pc_dir / 'relay_client.json').read_text('utf-8'))

            # 1. Local-only conversation on PC (must NEVER sync to server!)
            local_roles = pc_srv.workbench.roles
            from dataclasses import replace
            pc_srv.workbench.roles['research'] = replace(local_roles['research'], provider='ollama', endpoint='http://127.0.0.1:11434')
            _, started_local = _http_json(pc_srv.server_port, 'POST', '/api/runs', {
                'mode': 'chat', 'room': 'role:research', 'role': 'research', 'session': 'main', 'epoch': 0,
                'runtime': 'configured', 'local': True, 'prompt': '这份本地私密笔记只留在电脑上',
            }, pc_headers)
            self._wait_until(lambda: pc_srv.workbench.store.get(started_local['id'])['status'] == 'done')

            # 2. Normal cloud chat on PC: "周末想去杭州"
            _, started_hz = _http_json(pc_srv.server_port, 'POST', '/api/runs', {
                'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': 'main', 'epoch': 0,
                'runtime': 'configured', 'local': False, 'lead_routing': True, 'prompt': '周末想去杭州',
            }, pc_headers)
            hz_id = started_hz['id']
            hz_run = self._wait_until(lambda: (r := pc_srv.workbench.store.get(hz_id)) and r['status'] == 'done' and r)
            self.assertEqual(hz_run['execution_host'], 'desktop')
            pc_srv.relay.sync_once()

            # Shut down PC Workbench completely!
            pc_srv.relay.close()
            pc_srv.shutdown()
            pc_srv.server_close()
            pc_thread.join(timeout=2)
        finally:
            if getattr(pc_srv, 'relay', None):
                pc_srv.relay.stop_event.set()

        # Verify PC is offline on Relay Server & local-only session NEVER reached Relay Server
        _, settings = _http_json(self.relay_port, 'GET', '/api/settings', headers=tablet_headers)
        self.assertTrue(settings['host_state']['standby_active'])
        self.assertFalse(settings['host_state']['pc_online'])
        _, research_room = _http_json(self.relay_port, 'GET', '/api/runs?room=role:research&session=main', headers=tablet_headers)
        self.assertEqual(research_room['runs'], [])

        # 3. Tablet opens role:lead session, sees "周末想去杭州", asks follow-up "刚才说的是哪儿"
        _, lead_room = _http_json(self.relay_port, 'GET', '/api/runs?room=role:lead&session=main', headers=tablet_headers)
        self.assertEqual(len(lead_room['runs']), 1)
        self.assertEqual(lead_room['runs'][0]['id'], hz_id)

        status, followup = _http_json(self.relay_port, 'POST', '/api/runs', {
            'request_id': 'req_followup_hangzhou_01',
            'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': 'main', 'epoch': 0,
            'runtime': 'configured', 'local': False, 'lead_routing': True,
            'previous': hz_id, 'prompt': '刚才说的是哪儿？',
        }, tablet_headers)
        self.assertEqual(status, 202)
        # Idempotent retry with same request_id returns exact same run id
        _, dup = _http_json(self.relay_port, 'POST', '/api/runs', {
            'request_id': 'req_followup_hangzhou_01',
            'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': 'main', 'epoch': 0,
            'runtime': 'configured', 'local': False, 'lead_routing': True,
            'previous': hz_id, 'prompt': '刚才说的是哪儿？',
        }, tablet_headers)
        self.assertEqual(followup['id'], dup['id'])

        ans = self._wait_until(lambda: (r := _http_json(self.relay_port, 'GET', f'/api/run?id={followup["id"]}', headers=tablet_headers)[1]) and r['status'] == 'done' and r)
        self.assertIn('杭州', ans['result'])
        self.assertEqual(ans['execution_host'], 'server')
        self.assertIn('云端服务器', ans['execution_label'])

        # 4. Tablet dispatches a cloud-capable task while PC is still off
        _, task_start = _http_json(self.relay_port, 'POST', '/api/runs', {
            'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': 'main', 'epoch': 0,
            'runtime': 'configured', 'local': False, 'lead_routing': True,
            'previous': followup['id'], 'prompt': '请让撰稿员写三条杭州周末出行贴士',
        }, tablet_headers)
        task_done = self._wait_until(lambda: (r := _http_json(self.relay_port, 'GET', f'/api/run?id={task_start["id"]}', headers=tablet_headers)[1]) and r['status'] == 'done' and r)
        self.assertEqual(task_done['execution_host'], 'server')
        self.assertTrue(any(e['role'] == 'writer' and e['phase'] == 'work' for e in task_done['events']))

    def test_waiting_pc_single_execution_and_server_inflight_completion(self):
        # Configure domestic model directly on server
        self.relay_httpd.relay.model_cfg.update({
            'provider': 'deepseek',
            'endpoint': f'http://127.0.0.1:{self.domestic_api.server_port}/v1',
            'model': 'deepseek-chat',
            'key': 'sk-domestic-test-key',
        })
        tablet_headers = {'X-Device-Token': self.tablet_token}

        # 1. While PC is offline, submit a task needing PC files -> must enter waiting_pc!
        _, wait_resp = _http_json(self.relay_port, 'POST', '/api/runs', {
            'mode': 'chat', 'room': 'role:builder', 'role': 'builder', 'session': 'main', 'epoch': 0,
            'runtime': 'configured', 'local': False,
            'prompt': '帮我读取电脑桌面上的预算表格并检查格式',
        }, tablet_headers)
        wait_run = _http_json(self.relay_port, 'GET', f'/api/run?id={wait_resp["id"]}', headers=tablet_headers)[1]
        self.assertEqual(wait_run['status'], 'waiting_pc')
        self.assertEqual(wait_run['execution_label'], '等待电脑上线')

        # 2. Start an in-flight slow server task right before PC comes back online
        self.domestic_api.slow_delay = 0.7
        _, srv_inflight = _http_json(self.relay_port, 'POST', '/api/runs', {
            'mode': 'chat', 'room': 'role:companion', 'role': 'companion', 'session': 'main', 'epoch': 0,
            'runtime': 'configured', 'local': False,
            'prompt': '给我讲一句冷笑话',
        }, tablet_headers)

        # 3. PC comes back online!
        pc_dir = self.base / 'pc-reconnect'
        pc_srv, pc_thread, pc_calls = self._start_pc(pc_dir)
        try:
            pc_srv.relay.control('connect', {
                'server_url': f'http://127.0.0.1:{self.relay_port}',
                'sync_token': self.sync_token,
            })
            # Simulate repeated sync cycles (disconnect/reconnect jitter)
            pc_srv.relay.sync_once()
            pc_srv.relay.sync_once()

            # Server's already-accepted task finishes on SERVER without PC touching it!
            inflight_done = self._wait_until(
                lambda: (r := _http_json(self.relay_port, 'GET', f'/api/run?id={srv_inflight["id"]}', headers=tablet_headers)[1])
                and r['status'] == 'done' and r
            )
            self.assertEqual(inflight_done['execution_host'], 'server')
            self.assertFalse(any('冷笑话' in c[2] for c in pc_calls))

            # Waiting_pc task is claimed and executed EXACTLY ONCE by PC, then synced back to Server!
            resumed_done = self._wait_until(lambda: (
                pc_srv.relay.sync_once() or True
            ) and (r := _http_json(self.relay_port, 'GET', f'/api/run?id={wait_resp["id"]}', headers=tablet_headers)[1]) and r['status'] == 'done' and r)
            self.assertEqual(resumed_done['execution_host'], 'desktop')
            budget_executions = [c for c in pc_calls if '预算表格' in c[2]]
            self.assertEqual(len(budget_executions), 1)

            # 4. New task sent via Server while PC is online routes to PC's original role config!
            self.domestic_api.slow_delay = 0.0
            _, online_new = _http_json(self.relay_port, 'POST', '/api/runs', {
                'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': 'main', 'epoch': 0,
                'runtime': 'configured', 'local': False,
                'prompt': '现在电脑开机了，确认一下你在哪儿运行',
            }, tablet_headers)
            online_done = self._wait_until(lambda: (
                pc_srv.relay.sync_once() or True
            ) and (r := _http_json(self.relay_port, 'GET', f'/api/run?id={online_new["id"]}', headers=tablet_headers)[1]) and r['status'] == 'done' and r)
            self.assertEqual(online_done['execution_host'], 'desktop')
            self.assertIn('gemini-4-neon', online_done['result'])
        finally:
            pc_srv.relay.close()
            pc_srv.shutdown()
            pc_srv.server_close()
            pc_thread.join(timeout=2)

    def test_unclaimed_task_failover_when_pc_lease_expires_abruptly(self):
        self.relay_httpd.relay.model_cfg.update({
            'provider': 'deepseek',
            'endpoint': f'http://127.0.0.1:{self.domestic_api.server_port}/v1',
            'model': 'deepseek-chat',
            'key': 'sk-domestic-test-key',
        })
        sync_headers = {'X-Relay-Token': self.sync_token}
        tablet_headers = {'X-Device-Token': self.tablet_token}

        # Simulate PC heartbeat followed by sudden power loss (no goodbye!)
        _http_json(self.relay_port, 'POST', '/api/sync/heartbeat', {'device': 'desktop'}, sync_headers)
        self.assertTrue(self.relay_httpd.relay.pc_online())

        # Tablet submits a chat while server still thinks PC is online (within lease TTL)
        _, submitted = _http_json(self.relay_port, 'POST', '/api/runs', {
            'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': 'main', 'epoch': 0,
            'runtime': 'configured', 'local': False, 'prompt': '停电断网时服务器能自动兜底吗？',
        }, tablet_headers)

        # Wait for the 2.0s lease TTL to expire and reconcile_unclaimed() to take over on server!
        done = self._wait_until(
            lambda: (r := _http_json(self.relay_port, 'GET', f'/api/run?id={submitted["id"]}', headers=tablet_headers)[1])
            and r['status'] == 'done' and r,
            timeout=6.0,
        )
        self.assertEqual(done['execution_host'], 'server')
        self.assertIn('云端服务器', done['execution_label'])

    def test_deleted_and_local_only_sessions_purged_and_not_resurrected(self):
        pc_dir = self.base / 'pc-tombstone'
        pc_dir.mkdir()
        pc_srv, pc_thread, _ = self._start_pc(pc_dir)
        pc_headers = {'X-Workbench-Token': pc_srv.token}
        tablet_headers = {'X-Device-Token': self.tablet_token}
        try:
            pc_srv.relay.control('connect', {
                'server_url': f'http://127.0.0.1:{self.relay_port}',
                'sync_token': self.sync_token,
            })
            # Create and sync two sessions S1 and S2
            _, s1_res = _http_json(pc_srv.server_port, 'POST', '/api/sessions', {'room': 'role:lead', 'action': 'new'}, pc_headers)
            _, s2_res = _http_json(pc_srv.server_port, 'POST', '/api/sessions', {'room': 'role:lead', 'action': 'new'}, pc_headers)
            s1, s2 = s1_res['session'], s2_res['session']

            for sid, msg in ((s1, '第一条待删除会话'), (s2, '第二条转仅本地会话')):
                _, started = _http_json(pc_srv.server_port, 'POST', '/api/runs', {
                    'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'session': sid, 'epoch': 0,
                    'runtime': 'demo', 'local': False, 'prompt': msg,
                }, pc_headers)
                self._wait_until(lambda: _http_json(pc_srv.server_port, 'GET', f'/api/run?id={started["id"]}', headers=pc_headers)[1]['status'] == 'done')

            pc_srv.relay.sync_once()
            # Confirm both initially synced to server
            self.assertEqual(len(_http_json(self.relay_port, 'GET', f'/api/runs?room=role:lead&session={s1}', headers=tablet_headers)[1]['runs']), 1)
            self.assertEqual(len(_http_json(self.relay_port, 'GET', f'/api/runs?room=role:lead&session={s2}', headers=tablet_headers)[1]['runs']), 1)

            # Delete S1 on PC, and mark S2 local_only=True on PC
            _http_json(pc_srv.server_port, 'POST', '/api/sessions', {'room': 'role:lead', 'action': 'delete', 'session': s1}, pc_headers)
            _http_json(pc_srv.server_port, 'POST', '/api/sessions', {'room': 'role:lead', 'action': 'local_only', 'session': s2, 'local_only': True}, pc_headers)
            pc_srv.relay.sync_once()

            # Server must purge BOTH S1 and S2 old copies!
            srv_sessions = {x['id'] for x in _http_json(self.relay_port, 'GET', '/api/runs?room=role:lead&session=main', headers=tablet_headers)[1]['sessions']}
            self.assertNotIn(s1, srv_sessions)
            self.assertNotIn(s2, srv_sessions)
            self.assertEqual(self.relay_httpd.relay.store.recent('role:lead', session=s1), [])
            self.assertEqual(self.relay_httpd.relay.store.recent('role:lead', session=s2), [])

            # Simulate PC restart (reset pulled_rev to 0) -> S1 must NOT come back!
            pc_srv.relay.pulled_rev = 0
            pc_srv.relay.sync_once()
            pc_sessions = {x['id'] for x in _http_json(pc_srv.server_port, 'GET', '/api/runs?room=role:lead&session=main', headers=pc_headers)[1]['sessions']}
            self.assertNotIn(s1, pc_sessions)
            self.assertIn(s2, pc_sessions)
        finally:
            pc_srv.relay.close()
            pc_srv.shutdown()
            pc_srv.server_close()
            pc_thread.join(timeout=2)

    def test_three_concurrent_takeover_runs_all_complete(self):
        self.domestic_api.slow_delay = 0.35
        self.relay_httpd.relay.model_cfg.update({
            'provider': 'deepseek',
            'endpoint': f'http://127.0.0.1:{self.domestic_api.server_port}/v1',
            'model': 'deepseek-chat',
            'key': 'sk-domestic-test-key',
        })
        sync_headers = {'X-Relay-Token': self.sync_token}
        tablet_headers = {'X-Device-Token': self.tablet_token}
        try:
            _http_json(self.relay_port, 'POST', '/api/sync/heartbeat', {'device': 'desktop'}, sync_headers)
            run_ids = []
            for room_role in ('companion', 'companion2', 'writer'):
                _, sub = _http_json(self.relay_port, 'POST', '/api/runs', {
                    'mode': 'chat', 'room': f'role:{room_role}', 'role': room_role, 'session': 'main', 'epoch': 0,
                    'runtime': 'configured', 'local': False, 'prompt': f'测试三并发离线接管-{room_role}',
                }, tablet_headers)
                run_ids.append(sub['id'])

            # Simulate PC going offline immediately -> 2 slots fill first, 3rd must queue & complete!
            _http_json(self.relay_port, 'POST', '/api/sync/goodbye', {}, sync_headers)
            all_done = self._wait_until(
                lambda: all(
                    _http_json(self.relay_port, 'GET', f'/api/run?id={rid}', headers=tablet_headers)[1]['status'] == 'done'
                    for rid in run_ids
                ),
                timeout=8.0,
            )
            self.assertTrue(all_done)
        finally:
            self.domestic_api.slow_delay = 0.0

    def test_server_model_key_scoped_to_provider_and_endpoint(self):
        cfg = self.relay_httpd.relay.model_cfg
        res1 = cfg.update({
            'provider': 'deepseek',
            'endpoint': f'http://127.0.0.1:{self.domestic_api.server_port}/v1',
            'model': 'deepseek-chat',
            'key': 'sk-domestic-test-key',
        })
        self.assertTrue(res1['key_configured'])

        # Switching endpoint with empty key must NOT inherit previous endpoint's secret key
        res2 = cfg.update({
            'provider': 'custom',
            'endpoint': 'https://new-vendor.example.com/v1',
            'model': 'other-model',
            'key': '',
        })
        self.assertFalse(res2['key_configured'])
        self.assertFalse(res2['ready'])

        # Switching back to original provider+endpoint still remembers its own bound key
        res3 = cfg.update({
            'provider': 'deepseek',
            'endpoint': f'http://127.0.0.1:{self.domestic_api.server_port}/v1',
            'model': 'deepseek-chat',
            'key': '',
        })
        self.assertTrue(res3['key_configured'])

    def test_tls_pin_mismatch_sends_zero_http_bytes(self):
        import socket
        from tablet import tls_identity
        from engine import RequestError

        cert_dir = self.base / 'tls-pin-test'
        cert_dir.mkdir()
        ctx, real_pin = tls_identity(cert_dir)

        received_bytes = bytearray()
        ready = threading.Event()

        def tls_listener():
            with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as raw_srv:
                raw_srv.bind(('127.0.0.1', 0))
                raw_srv.listen(1)
                self._tls_test_port = raw_srv.getsockname()[1]
                ready.set()
                raw_srv.settimeout(4.0)
                conn, _ = raw_srv.accept()
                try:
                    with ctx.wrap_socket(conn, server_side=True) as tls_conn:
                        tls_conn.settimeout(1.5)
                        data = tls_conn.recv(4096)
                        if data:
                            received_bytes.extend(data)
                except Exception:
                    pass

        t = threading.Thread(target=tls_listener, daemon=True)
        t.start()
        ready.wait(timeout=3.0)

        pc_dir = self.base / 'pc-pin-client'
        pc_dir.mkdir()
        pc_srv, pc_thread, _ = self._start_pc(pc_dir)
        try:
            wrong_pin = ('0' if real_pin[0] != '0' else '1') + real_pin[1:]
            with self.assertRaises(RequestError):
                pc_srv.relay.control('connect', {
                    'server_url': f'https://127.0.0.1:{self._tls_test_port}',
                    'server_pin': wrong_pin,
                    'sync_token': 'secret-sync-token-must-never-leak',
                })
            t.join(timeout=2.0)
            self.assertEqual(bytes(received_bytes), b'')
        finally:
            pc_srv.relay.close()
            pc_srv.shutdown()
            pc_srv.server_close()
            pc_thread.join(timeout=2)

    def test_large_history_chunked_sync_over_4mb(self):
        pc_dir = self.base / 'pc-large-sync'
        pc_dir.mkdir()
        pc_srv, pc_thread, _ = self._start_pc(pc_dir)
        try:
            store = pc_srv.workbench.store
            big_q = '问' * 4650
            big_a = '答' * 3650
            for i in range(92):
                rid = store.create('chat', f'{i}-{big_q}', 'demo', False, ['companion'], None, room='role:companion', session='main')
                store.event(rid, 'user', 'task', f'{i}-{big_q}')
                store.event(rid, 'companion', 'chat', f'{i}-{big_a}')
                store.finish(rid, 'done', f'{i}-{big_a}', execution_host='desktop', execution_label='本机电脑 · demo')

            batches = store.export_sync_batches(0, for_server=True, max_bytes=1_200_000)
            self.assertGreaterEqual(len(batches), 4)
            for b in batches:
                raw_len = len(json.dumps(b, ensure_ascii=False).encode('utf-8'))
                self.assertLessEqual(raw_len, 1_300_000)

            pc_srv.relay.control('connect', {
                'server_url': f'http://127.0.0.1:{self.relay_port}',
                'sync_token': self.sync_token,
            })
            with self.relay_httpd.relay.store.connect() as db:
                synced_count = db.execute("SELECT COUNT(*) FROM runs WHERE room='role:companion'").fetchone()[0]
            self.assertEqual(synced_count, 92)
        finally:
            pc_srv.relay.close()
            pc_srv.shutdown()
            pc_srv.server_close()
            pc_thread.join(timeout=2)


if __name__ == '__main__':
    unittest.main()
