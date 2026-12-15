"""端到端测试：云电脑与主页全部 Bot 一体化融合（CloudPcClient、Toolbelt、ACP MCP 桥与 HTTP API）。"""

from base64 import b64decode
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import os
from pathlib import Path
import sys
import tempfile
import threading
import unittest
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from agent_loop import Artifacts, run_agent_toolbelt
import app as web_app
from cloud_pc_client import CLOUD_PC_TOOL_NAMES, CloudPcClient
from engine import Role, Store, Workbench
from subagent_pool import run_mcp_stdio_server
from web_search import should_prefetch_web_search


# 1×1 PNG（有效最小图，用于模拟云电脑实时画面帧）
FAKE_PNG = (
    b'\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR\x00\x00\x00\x01\x00\x00\x00\x01'
    b'\x08\x02\x00\x00\x00\x90wS\xde\x00\x00\x00\x0cIDATx\x9cc\xf8\xcf\xc0'
    b'\x00\x00\x03\x01\x01\x00\x18\xdd\x8d\xb0\x00\x00\x00\x00IEND\xaeB`\x82'
) + b'\x00' * 120


def _start_mock_cloud_relay():
    state = {
        'seq': 1,
        'active_window': 'Chrome - 星穹工作台',
        'windows': ['Chrome - 星穹工作台', '记事本'],
        'actions': [],
        'prompts': [],
        'token': 'test-cloud-token-xyz',
    }

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, fmt, *args):
            pass

        def _auth(self):
            return self.headers.get('X-Device-Token') == state['token']

        def _json(self, code, obj):
            raw = json.dumps(obj, ensure_ascii=False).encode('utf-8')
            self.send_response(code)
            self.send_header('Content-Type', 'application/json')
            self.send_header('Content-Length', str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)

        def do_GET(self):
            if not self._auth():
                return self._json(403, {'error': 'forbidden'})
            if self.path.startswith('/api/cloud-screen/state'):
                return self._json(200, {
                    'pc_online': True,
                    'active_window': state['active_window'],
                    'windows': state['windows'],
                    'screen_w': 1280,
                    'screen_h': 720,
                    'seq': state['seq'],
                })
            if self.path.startswith('/api/cloud-screen/frame'):
                self.send_response(200)
                self.send_header('Content-Type', 'image/png')
                self.send_header('Content-Length', str(len(FAKE_PNG)))
                self.end_headers()
                self.wfile.write(FAKE_PNG)
                return
            if self.path.startswith('/api/runs'):
                return self._json(200, {
                    'runs': [{
                        'id': 'remote-run-1',
                        'status': 'done',
                        'result': '云电脑磁盘可用空间 86 GB，内存占用 34%。',
                    }],
                })
            return self._json(404, {'error': 'not found'})

        def do_POST(self):
            if not self._auth():
                return self._json(403, {'error': 'forbidden'})
            length = int(self.headers.get('Content-Length') or '0')
            body = json.loads(self.rfile.read(length).decode('utf-8')) if length else {}
            if self.path == '/api/cloud-screen/input':
                state['actions'].append(body)
                state['seq'] += 1
                if body.get('action') == 'open_url':
                    state['active_window'] = f'Chrome - {body.get("url")}'
                elif body.get('action') == 'launch_app':
                    state['active_window'] = str(body.get('app'))
                return self._json(200, {'ok': True})
            if self.path == '/api/sessions':
                return self._json(200, {'session': 'remote-s1'})
            if self.path == '/api/runs':
                state['prompts'].append(body.get('prompt', ''))
                return self._json(200, {'id': 'remote-run-1', 'status': 'running'})
            return self._json(404, {'error': 'not found'})

    srv = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
    t = threading.Thread(target=srv.serve_forever, daemon=True)
    t.start()
    return srv, state


class UnifiedCloudPcTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.data_dir = Path(self.tmp.name)
        self.relay, self.relay_state = _start_mock_cloud_relay()
        self.relay_url = f'http://127.0.0.1:{self.relay.server_address[1]}'
        # 通过 credentials/cloud-pc.dpapi 的 JSON 兼容测试格式写入（仅本地临时目录）
        cred = self.data_dir / 'credentials' / 'cloud-pc.dpapi'
        cred.parent.mkdir(parents=True, exist_ok=True)
        cred.write_text(
            json.dumps({'relay_url': self.relay_url, 'token': self.relay_state['token']}),
            encoding='utf-8',
        )

    def tearDown(self):
        self.relay.shutdown()
        self.relay.server_close()
        self.tmp.cleanup()

    def test_cloud_pc_client_all_five_tools_and_prefs(self):
        client = CloudPcClient(self.data_dir)
        st = client.public_status(check_online=True)
        self.assertTrue(st['configured'])
        self.assertTrue(st['online'])
        self.assertTrue(st['auto_use_cloud_pc'])
        self.assertNotIn('token', st)
        self.assertIn('cloud_pc_screen', client.build_prompt_block())

        # 1. 截屏
        r1 = client.execute_tool('cloud_pc_screen', {'fresh': True})
        self.assertIn('1280×720', r1['text'])
        self.assertEqual(r1['image']['mime'], 'image/png')

        # 2. 点击
        r2 = client.execute_tool('cloud_pc_action', {'action': 'click', 'x': 520, 'y': 310})
        self.assertIn('click', r2['text'])

        # 3. 打开网页
        r3 = client.execute_tool('cloud_pc_open_url', {'url': 'https://example.com'})
        self.assertIn('https://example.com', r3['text'])

        # 4. 启动应用
        r4 = client.execute_tool('cloud_pc_launch_app', {'app': 'notepad'})
        self.assertIn('notepad', r4['text'])

        # 5. 委派远程任务
        r5 = client.execute_tool('cloud_pc_run_task', {'prompt': '检查磁盘空间'})
        self.assertIn('86 GB', r5['text'])
        self.assertEqual(self.relay_state['prompts'], ['检查磁盘空间'])

        # 关闭自动启用开关
        st2 = client.update_prefs({'auto_use_cloud_pc': False})
        self.assertFalse(st2['auto_use_cloud_pc'])
        self.assertFalse(client.auto_enabled())
        self.assertEqual(client.build_prompt_block(), '')

    def test_main_page_bot_toolbelt_natively_uses_cloud_pc_without_local_computer_use(self):
        client = CloudPcClient(self.data_dir)
        run_hex = 'a' * 32
        artifacts = Artifacts(self.data_dir / 'artifacts', run_hex)
        role = Role('chat', '聊天搭子', '主力对话助手', 'openai', '你是一个助手', model='gpt-test')
        events = []
        seen_tool_names = []
        step_n = [0]

        def fake_step(r, phase, messages, local_only, tool_schemas):
            step_n[0] += 1
            if step_n[0] == 1:
                seen_tool_names.extend(t['function']['name'] for t in (tool_schemas or []))
                return {
                    'text': '',
                    'tool_calls': [{
                        'id': 'tc_1',
                        'name': 'cloud_pc_screen',
                        'arguments': {'fresh': True},
                    }],
                }
            # 验证视觉截图已自动随对话回传给主页面 Bot
            has_img = any(isinstance(m.get('_images'), list) and m['_images'] for m in messages if isinstance(m, dict))
            return {'text': f'已看到云电脑画面（含视觉图={has_img}）。', 'tool_calls': []}

        turn = run_agent_toolbelt(
            role, 'chat',
            [{'role': 'system', 'content': role.system}, {'role': 'user', 'content': '帮我看看云电脑屏幕'}],
            fake_step,
            artifacts=artifacts,
            run_id=run_hex,
            log=lambda rid, ph, tx: events.append((rid, ph, tx)),
            local=False,
            computer_use=False,  # 注意：完全不需要开启本机电脑操控！
            cloud_pc=client,
        )
        for tname in CLOUD_PC_TOOL_NAMES:
            self.assertIn(tname, seen_tool_names)
        self.assertIn('含视觉图=True', turn.reply)
        self.assertTrue(any(ph == 'cloud_pc_activity' for _, ph, _ in events))
        self.assertTrue(any(name.startswith('cloud-pc-') for name in artifacts.names()))

    def test_http_api_and_acp_mcp_stdio_bridge_cloud_pc_tools(self):
        srv = web_app.create_server(
            [Role('lead', '总管', '团队总管', 'acp', '你是总管')],
            self.data_dir,
            port=0,
        )
        tok = srv.token
        t = threading.Thread(target=srv.serve_forever, daemon=True)
        t.start()
        base = f'http://127.0.0.1:{srv.server_address[1]}'
        try:
            # 1. GET /api/cloud-pc/status?check_online=1
            req = urllib.request.Request(f'{base}/api/cloud-pc/status?check_online=1', headers={'X-Workbench-Token': tok})
            with urllib.request.urlopen(req, timeout=5) as resp:
                st = json.loads(resp.read().decode('utf-8'))
            self.assertTrue(st['configured'])
            self.assertTrue(st['online'])
            self.assertTrue(st['auto_use_cloud_pc'])

            # 2. ACP MCP stdio Server 暴露 5 个云电脑工具并转发 /api/cloud-pc/tool
            keys = ('STARRY_SUBAGENT_BRIDGE_URL', 'STARRY_SUBAGENT_BRIDGE_TOKEN',
                    'STARRY_SUBAGENT_SESSION_ID', 'STARRY_INCLUDE_SUBAGENTS', 'STARRY_INCLUDE_CLOUD_PC')
            old_env = {key: os.environ.get(key) for key in keys}
            try:
                os.environ['STARRY_SUBAGENT_BRIDGE_URL'] = f'{base}/api/subagents/run'
                os.environ['STARRY_SUBAGENT_BRIDGE_TOKEN'] = tok
                os.environ['STARRY_SUBAGENT_SESSION_ID'] = 's-test'
                os.environ['STARRY_INCLUDE_SUBAGENTS'] = '0'
                os.environ['STARRY_INCLUDE_CLOUD_PC'] = '1'
                inp = io.StringIO(
                    json.dumps({'jsonrpc': '2.0', 'id': 1, 'method': 'initialize'}) + '\n'
                    + json.dumps({'jsonrpc': '2.0', 'id': 2, 'method': 'tools/list'}) + '\n'
                    + json.dumps({'jsonrpc': '2.0', 'id': 3, 'method': 'tools/call', 'params': {'name': 'cloud_pc_screen', 'arguments': {'fresh': True}}}) + '\n'
                )
                out = io.StringIO()
                run_mcp_stdio_server(stdin=inp, stdout=out)
            finally:
                # Clearing the entire Windows environment loses inherited empty variables.
                for key, original in old_env.items():
                    if original is None:
                        os.environ.pop(key, None)
                    else:
                        os.environ[key] = original

            lines = [json.loads(x) for x in out.getvalue().splitlines() if x.strip()]
            self.assertEqual(len(lines), 3)
            tool_names = [x['name'] for x in lines[1]['result']['tools']]
            self.assertEqual(set(tool_names), set(CLOUD_PC_TOOL_NAMES))
            call_res = lines[2]['result']
            self.assertFalse(call_res['isError'])
            self.assertEqual(call_res['content'][0]['type'], 'text')
            self.assertIn('1280×720', call_res['content'][0]['text'])
            self.assertEqual(call_res['content'][1]['type'], 'image')
            self.assertEqual(b64decode(call_res['content'][1]['data']), FAKE_PNG)

            # 3. POST /api/cloud-pc/config 关闭再恢复
            req2 = urllib.request.Request(
                f'{base}/api/cloud-pc/config',
                data=json.dumps({'auto_use_cloud_pc': False}).encode('utf-8'),
                headers={'Content-Type': 'application/json', 'X-Workbench-Token': tok},
                method='POST',
            )
            with urllib.request.urlopen(req2, timeout=5) as resp:
                cfg_res = json.loads(resp.read().decode('utf-8'))
            self.assertFalse(cfg_res['auto_use_cloud_pc'])
        finally:
            srv.shutdown()
            srv.server_close()

    def test_smart_web_search_prefetch_filter_and_room_cancel(self):
        # 短追问、催促、生图与云电脑指令绝不白白阻塞前置联网搜索
        self.assertFalse(should_prefetch_web_search('什么情况'))
        self.assertFalse(should_prefetch_web_search('还没完事吗'))
        self.assertFalse(should_prefetch_web_search('继续'))
        self.assertFalse(should_prefetch_web_search('给我生成一张你幻想中你的形象'))
        self.assertFalse(should_prefetch_web_search('帮我看看云电脑屏幕'))
        # 明确时事/资料/对比需求正常触发快速并发前置搜索
        self.assertTrue(should_prefetch_web_search('2026年最新显卡天梯图对比'))
        self.assertTrue(should_prefetch_web_search('今天北京天气怎么样'))
        self.assertTrue(should_prefetch_web_search('帮我查一下 Python 3.13 新特性'))

        # 验证 Workbench.cancel_room_runs 按房间精确取消
        from machine import Toolbox
        tb = Toolbox(self.data_dir / 'machine.json', default=self.data_dir / 'ws')
        store = Store(self.data_dir / 'cancel_board.db')
        wb = Workbench(store, [Role('lead', '总管', '团队总管', 'acp', '你是总管')], provider=lambda *a, **kw: 'ok', toolbox=tb)
        rid = store.create('chat', '测试任务', 'configured', False, ['lead'], None, room='role:lead', session='main')
        cancelled = wb.cancel_room_runs('role:lead', 'main')
        self.assertEqual(cancelled, [rid])
        self.assertTrue(tb.is_cancelled(rid))

    def test_video_artifact_and_attachment_preview_support(self):
        from attachments import AttachmentStore
        att_store = AttachmentStore(self.data_dir / 'atts')
        fake_mp4 = b'\x00\x00\x00\x18ftypmp42\x00\x00\x00\x00mp42isom' + b'\x00' * 128
        meta = att_store.save_upload('demo.mp4', 'video/mp4', fake_mp4)
        self.assertEqual(meta['kind'], 'video')
        self.assertEqual(meta['mime'], 'video/mp4')
        self.assertTrue(Path(meta['local_path']).is_file())

        run_hex = 'c' * 32
        arts = Artifacts(self.data_dir / 'artifacts', run_hex)
        arts.path.mkdir(parents=True, exist_ok=True)
        (arts.path / 'clip.mp4').write_bytes(fake_mp4)
        self.assertIn('clip.mp4', arts.names())
        prev = arts.preview('clip.mp4')
        self.assertEqual(prev['kind'], 'video')
        self.assertEqual(prev['mime'], 'video/mp4')
        self.assertTrue(Path(prev['path']).is_file())


if __name__ == '__main__':
    unittest.main()
