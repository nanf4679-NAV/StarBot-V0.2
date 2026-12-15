"""纯标准库内置 Agent 工具链、原生 Function Calling 与 Windows Computer Use 引擎测试。"""

from dataclasses import replace
import io
import json
import os
from pathlib import Path
import tempfile
import threading
import time
import unittest
from unittest import mock

import agent_loop
import computer_use as cu
import connectors
from engine import Store, Workbench, read_roles
from machine import ToolError, Toolbox, Workspace


class _FakeStream(io.BytesIO):
    pass


class ComputerUseAndToolbeltTests(unittest.TestCase):
    @unittest.skipUnless(os.name == 'nt', 'Windows Computer Use native Win32 test')
    def test_win32_screen_capture_png_and_window_enumeration(self):
        # 1. 纯标准库 PNG 编码器与 Win32 屏幕尺寸查询（锁屏/非交互会话下同样可测）
        raw_rgb = bytes([20, 40, 90] * (8 * 6))
        png = cu._encode_png_rgb(8, 6, raw_rgb)
        self.assertTrue(png.startswith(b'\x89PNG\r\n\x1a\n'))
        self.assertIn(b'IHDR', png)
        self.assertIn(b'IEND', png)

        sw, sh = cu.get_screen_size()
        self.assertGreater(sw, 0)
        self.assertGreater(sh, 0)

        # 2. 实测 Win32 GDI 截屏（若当前处于锁屏/受保护桌面则验证明确中文错误而非 ctypes 崩溃）
        try:
            snap = cu.capture_screen_png(max_width=640)
        except ToolError as exc:
            self.assertIn('锁屏或受保护的桌面', str(exc))
        else:
            self.assertTrue(snap['png_bytes'].startswith(b'\x89PNG\r\n\x1a\n'))
            self.assertGreater(snap['screen_w'], 0)
            self.assertGreater(snap['screen_h'], 0)
            self.assertLessEqual(snap['img_w'], 640)
            self.assertGreater(len(snap['b64']), 200)

        # 3. 窗口枚举与 0-1000 归一化坐标
        wins = cu.list_desktop_windows(limit=15)
        self.assertIsInstance(wins, list)
        for w in wins:
            cx, cy = w['center_norm']
            self.assertTrue(0 <= cx <= 1000 and 0 <= cy <= 1000)

    def test_workspace_find_grep_and_fetch_url_ssrf_guard(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / 'src').mkdir()
            (root / 'src' / 'hello.py').write_text('def star():\n    return "星穹小伴ComputerUse"\n', encoding='utf-8')
            ws = Workspace(root)
            found = cu.find_workspace_files(ws, '*.py', '.')
            self.assertIn('src/hello.py', found)
            hits = cu.search_workspace_text(ws, '星穹小伴ComputerUse', '.')
            self.assertIn('src/hello.py:2:', hits)

        for bad_url in ('http://127.0.0.1:8080/secret', 'http://localhost/admin', 'ftp://example.com/a'):
            with self.subTest(url=bad_url), self.assertRaises(ToolError):
                cu.fetch_public_url(bad_url)

    def test_openai_sse_streaming_tool_calls_accumulation(self):
        sse = (
            b'data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_abc","type":"function","function":{"name":"mouse_","arguments":""}}]}}]}\n\n'
            b'data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"name":"click","arguments":"{\\"x\\": 500, "}}]}}]}\n\n'
            b'data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\\"y\\": 320}"}}]}}]}\n\n'
            b'data: [DONE]\n\n'
        )
        text, calls = connectors._consume_sse_stream(_FakeStream(sse), grok=False, capture_tools=True)
        self.assertEqual(text, '')
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0]['id'], 'call_abc')
        self.assertEqual(calls[0]['name'], 'mouse_click')
        self.assertEqual(calls[0]['arguments'], {'x': 500, 'y': 320})

    def test_pure_api_key_agent_toolbelt_computer_use_approval_and_vision_fallback(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ws_dir = root / 'ws'
            ws_dir.mkdir()
            (ws_dir / 'plan.txt').write_text('星穹目标：完成测试', encoding='utf-8')
            box = Toolbox(root / 'machine.json')
            box.choose(ws_dir)
            store = Store(root / 'wb.sqlite3')
            roles = read_roles(Path(__file__).parents[1] / 'roles.json')
            roles['lead'] = replace(
                roles['lead'],
                provider='openai',
                endpoint='https://api.deepseek.com/v1',
                model='deepseek-chat',
                thinking=None,
            )

            seen_schemas = []
            step_idx = [0]
            vision_fallback_triggered = [False]

            def fake_tool_caller(role, phase, messages, local, tool_schemas):
                seen_schemas.append([t['function']['name'] for t in (tool_schemas or [])])
                # 模拟纯文本模型遇到截屏图片时触发 VisionNotSupportedError 并自动降级继续执行！
                if any(m.get('_images') for m in messages):
                    vision_fallback_triggered[0] = True
                    raise connectors.VisionNotSupportedError('text-only model')
                idx = step_idx[0]
                step_idx[0] += 1
                if idx == 0:
                    return {
                        'text': '',
                        'tool_calls': [
                            {'id': 'c1', 'name': 'calculate', 'arguments': {'expression': '125 * 8'}, 'raw_arguments': '{"expression":"125 * 8"}'},
                            {'id': 'c2', 'name': 'read_file', 'arguments': {'path': 'plan.txt'}, 'raw_arguments': '{"path":"plan.txt"}'},
                            {'id': 'c3', 'name': 'screen_capture', 'arguments': {}, 'raw_arguments': '{}'},
                        ],
                    }
                if idx == 1:
                    return {
                        'text': '',
                        'tool_calls': [
                            {'id': 'c4', 'name': 'mouse_click', 'arguments': {'x': 500, 'y': 400}, 'raw_arguments': '{"x":500,"y":400}'},
                        ],
                    }
                if idx == 2:
                    return {
                        'text': '',
                        'tool_calls': [
                            {'id': 'c5', 'name': 'keyboard_type', 'arguments': {'text': '你好星穹'}, 'raw_arguments': '{"text":"你好星穹"}'},
                        ],
                    }
                return {'text': '已通过纯 API Key 内置工具链完成计算（1000）、文件读取与电脑操控！', 'tool_calls': []}

            fake_png = cu._encode_png_rgb(2, 2, b'\x10\x20\x30' * 4)
            fake_snap = {'png_bytes': fake_png, 'b64': 'AAAA', 'mime': 'image/png', 'screen_w': 1920, 'screen_h': 1080, 'img_w': 2, 'img_h': 2}

            with mock.patch.object(cu, 'capture_screen_png', return_value=fake_snap), \
                 mock.patch.object(cu, 'mouse_click_at', return_value='已在 (960, 432) 点击') as mock_click, \
                 mock.patch.object(cu, 'keyboard_type_text', return_value='已键入文本：「你好星穹」') as mock_type:
                wb = Workbench(store, roles, toolbox=box, artifact_root=root / 'artifacts', tool_caller=fake_tool_caller)
                run_id = wb.start({
                    'mode': 'chat',
                    'room': 'role:lead',
                    'role': 'lead',
                    'runtime': 'configured',
                    'local': False,
                    'computer_use': True,
                    'prompt': '算一下 125*8，读 plan.txt，看屏幕并点一下输入文字',
                })

                # 等待 mouse_click 弹出审批卡，测试「本次任务全部放行」approve_all=True
                pending = None
                for _ in range(120):
                    pending = box.pending(run_id)
                    if pending:
                        break
                    time.sleep(0.02)
                self.assertIsNotNone(pending)
                self.assertEqual(pending['label'], '鼠标点击')
                box.decide(run_id, pending['id'], True, approve_all=True)

                # 等待任务完成（后续 keyboard_type 应因 approve_all 自动放行，不再卡住）
                final = None
                for _ in range(150):
                    final = store.get(run_id)
                    if final['status'] != 'running':
                        break
                    time.sleep(0.02)

                self.assertEqual(final['status'], 'done', final.get('error'))
                self.assertIn('1000', final['result'])
                self.assertTrue(vision_fallback_triggered[0])
                mock_click.assert_called_once()
                mock_type.assert_called_once()
                self.assertIn('screen_capture', seen_schemas[0])
                self.assertIn('web_search', seen_schemas[0])
                self.assertTrue((root / 'artifacts' / run_id / 'screen-01.png').is_file())

    def test_emergency_cancel_unblocks_pending_computer_use_approval(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ws_dir = root / 'ws'
            ws_dir.mkdir()
            box = Toolbox(root / 'machine.json')
            box.choose(ws_dir)
            store = Store(root / 'wb.sqlite3')
            roles = read_roles(Path(__file__).parents[1] / 'roles.json')
            roles['lead'] = replace(roles['lead'], provider='openai', endpoint='https://api.deepseek.com/v1', model='deepseek-chat', thinking=None)

            def fake_tool_caller(role, phase, messages, local, tool_schemas):
                return {
                    'text': '',
                    'tool_calls': [{'id': 'c1', 'name': 'launch_app', 'arguments': {'app': 'notepad'}, 'raw_arguments': '{"app":"notepad"}'}],
                }

            wb = Workbench(store, roles, toolbox=box, artifact_root=root / 'artifacts', tool_caller=fake_tool_caller)
            run_id = wb.start({
                'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'runtime': 'configured',
                'local': False, 'computer_use': True, 'prompt': '打开记事本',
            })
            pending = None
            for _ in range(100):
                pending = box.pending(run_id)
                if pending:
                    break
                time.sleep(0.02)
            self.assertIsNotNone(pending)
            # 模拟用户点右下角「⏹ 停止」急停按钮
            box.cancel_run(run_id)

            final = None
            for _ in range(100):
                final = store.get(run_id)
                if final['status'] != 'running':
                    break
                time.sleep(0.02)
            self.assertEqual(final['status'], 'done')
            self.assertIn('停止', final['result'])

    def test_acp_permission_bridge_and_friendly_denied_error(self):
        import queue
        import providers

        sent = []
        fake = object.__new__(providers.ACP)
        fake.name = 'Antigravity CLI'
        fake.permission_requested = False
        fake.permission_denied = False
        fake.last_permission_title = ''
        fake.cancel_check = None
        fake.send = sent.append

        # 1. 有权限处理器且批准时，回复 selected + optionId
        fake.permission_handler = lambda params: 'opt_allow_once'
        fake.answer_agent({
            'id': 9,
            'method': 'session/request_permission',
            'params': {
                'toolCall': {'title': 'Get-ChildItem Desktop'},
                'options': [
                    {'optionId': 'opt_allow_once', 'kind': 'allow_once'},
                    {'optionId': 'opt_reject_once', 'kind': 'reject_once'},
                ],
            },
        }, on_update=None)
        self.assertTrue(fake.permission_requested)
        self.assertFalse(fake.permission_denied)
        self.assertEqual(sent[-1]['result']['outcome'], {'outcome': 'selected', 'optionId': 'opt_allow_once'})

        # 2. 未开启电脑操控（permission_handler=None）时，回复 reject 且记录标题
        sent.clear()
        fake.permission_handler = None
        fake.permission_denied = False
        fake.answer_agent({
            'id': 10,
            'method': 'session/request_permission',
            'params': {
                'toolCall': {'title': '整理桌面文件'},
                'options': [{'optionId': 'opt_reject_once', 'kind': 'reject_once'}],
            },
        }, on_update=None)
        self.assertTrue(fake.permission_denied)
        self.assertEqual(fake.last_permission_title, '整理桌面文件')
        self.assertEqual(sent[-1]['result']['outcome'], {'outcome': 'selected', 'optionId': 'opt_reject_once'})

        # 3. 急停信号触发时 request 立即抛出中文中止提示而非死等超时
        fake.inbox = queue.Queue()
        fake.counter = 0
        fake.cancel_check = lambda: True
        with self.assertRaises(providers.ProviderError) as ctx:
            fake.request('session/prompt', {}, timeout=30)
        self.assertIn('主动停止', str(ctx.exception))

    def test_codex_never_enters_external_run_turn_or_machine_dialog(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ws_dir = root / 'ws'
            ws_dir.mkdir()
            box = Toolbox(root / 'machine.json')
            box.choose(ws_dir)
            store = Store(root / 'wb.sqlite3')
            roles = read_roles(Path(__file__).parents[1] / 'roles.json')
            seen_phases = []

            def fake_provider(role, phase, messages, local, runtime):
                seen_phases.append((role.id, role.provider, phase, role.workspace))
                return 'Codex 已使用原生工具完成任务。'

            wb = Workbench(store, roles, fake_provider, toolbox=box, artifact_root=root / 'artifacts')
            with mock.patch('engine.run_turn', side_effect=AssertionError('codex 不应进入 run_turn')):
                # 1. chat 模式带工作目录授权
                r1 = wb.start({
                    'mode': 'chat', 'room': 'role:builder', 'role': 'builder', 'runtime': 'configured',
                    'local': False, 'allow_cloud_tools': True, 'prompt': '检查项目结构',
                })
                for _ in range(100):
                    if store.get(r1)['status'] != 'running':
                        break
                    time.sleep(0.02)
                self.assertEqual(store.get(r1)['status'], 'done', store.get(r1).get('error'))

                # 2. machine 模式直连 builder（codex）同样应走原生会话，不进 machine_dialog
                with mock.patch.object(wb, 'machine_dialog', side_effect=AssertionError('codex 不应进入 machine_dialog')):
                    r2 = wb.start({
                        'mode': 'machine', 'role': 'builder', 'runtime': 'configured',
                        'local': False, 'allow_cloud_tools': True, 'prompt': '看看目录内容',
                    })
                    for _ in range(100):
                        if store.get(r2)['status'] != 'running':
                            break
                        time.sleep(0.02)
                    self.assertEqual(store.get(r2)['status'], 'done', store.get(r2).get('error'))
            self.assertEqual(len(seen_phases), 2)
            self.assertTrue(all(p[1] == 'codex' and p[2] == 'chat' for p in seen_phases))

    def test_cli_permission_handler_end_to_end_approval_no_typeerror(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ws_dir = root / 'ws'
            ws_dir.mkdir()
            box = Toolbox(root / 'machine.json')
            box.choose(ws_dir)
            store = Store(root / 'wb.sqlite3')
            roles = read_roles(Path(__file__).parents[1] / 'roles.json')
            decisions = {}

            def fake_provider(role, phase, messages, local, runtime):
                self.assertIsNotNone(role.permission_handler, f'{role.provider} 必须注入审批回调')
                if role.provider == 'acp':
                    decisions['acp'] = role.permission_handler({
                        'toolCall': {'title': 'Get-ChildItem Desktop', 'rawInput': {'CommandLine': 'Get-ChildItem $desktop'}},
                        'options': [
                            {'optionId': 'opt_allow_once', 'kind': 'allow_once'},
                            {'optionId': 'opt_reject_once', 'kind': 'reject_once'},
                        ],
                    })
                else:
                    decisions['codex'] = role.permission_handler({
                        'method': 'item/commandExecution/requestApproval',
                        'command': 'dir',
                    })
                return f'{role.provider} 审批通过并执行完毕。'

            wb = Workbench(store, roles, fake_provider, toolbox=box, artifact_root=root / 'artifacts')

            def auto_approver(run_id, expected_op):
                for _ in range(150):
                    p = box.pending(run_id)
                    if p:
                        self.assertEqual(p['tool']['op'], expected_op)
                        box.decide(run_id, p['id'], True)
                        return
                    time.sleep(0.02)

            # 1. 验证 Antigravity ACP 端到端审批
            r_acp = wb.start({
                'mode': 'chat', 'room': 'role:lead', 'role': 'lead', 'runtime': 'configured',
                'local': False, 'computer_use': True, 'prompt': '帮我整理桌面',
            })
            t1 = threading.Thread(target=auto_approver, args=(r_acp, 'acp_tool'), daemon=True)
            t1.start()
            for _ in range(150):
                if store.get(r_acp)['status'] != 'running':
                    break
                time.sleep(0.02)
            t1.join(timeout=2)
            self.assertEqual(store.get(r_acp)['status'], 'done', store.get(r_acp).get('error'))
            self.assertEqual(decisions.get('acp'), 'opt_allow_once')

            # 2. 验证 Codex 端到端审批
            r_codex = wb.start({
                'mode': 'chat', 'room': 'role:builder', 'role': 'builder', 'runtime': 'configured',
                'local': False, 'computer_use': True, 'prompt': '列出文件',
            })
            t2 = threading.Thread(target=auto_approver, args=(r_codex, 'codex_tool'), daemon=True)
            t2.start()
            for _ in range(150):
                if store.get(r_codex)['status'] != 'running':
                    break
                time.sleep(0.02)
            t2.join(timeout=2)
            self.assertEqual(store.get(r_codex)['status'], 'done', store.get(r_codex).get('error'))
            self.assertEqual(decisions.get('codex'), 'accept')

    def test_configuration_update_strips_all_runtime_fields_from_roles_json(self):
        from configuration import ConnectionSettings

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cfg = root / 'roles.json'
            cfg.write_bytes((Path(__file__).parents[1] / 'roles.json').read_bytes())
            store = Store(root / 'wb.sqlite3')
            roles = read_roles(cfg)
            wb = Workbench(store, roles)
            settings = ConnectionSettings(cfg, root)
            settings.update(wb, {'id': 'companion', 'name': '小搭子测试'})

            saved = json.loads(cfg.read_text(encoding='utf-8'))
            forbidden = {'session_id', 'workspace', 'output_dir', 'native_event', 'stream_reply',
                         'permission_handler', 'cancel_check', 'allow_computer_use'}
            for entry in saved:
                self.assertEqual(forbidden.intersection(entry.keys()), set(), f'roles.json 混入了运行时字段: {entry.keys()}')
            reloaded = read_roles(cfg)
            self.assertEqual(reloaded['companion'].name, '小搭子测试')

    def test_acp_session_pool_reuses_process_and_sends_incremental_turn(self):
        import providers

        created_clients = []
        sent_prompts = []

        class _FakePooledACP:
            def __init__(self, command, cwd, *, arguments=None, name='Antigravity CLI',
                         permission_handler=None, cancel_check=None):
                self.permission_handler = permission_handler
                self.cancel_check = cancel_check
                self.permission_requested = False
                self.permission_denied = False
                self.last_permission_title = ''
                self.closed = False
                self.proc = mock.MagicMock()
                self.proc.pid = 42424
                self.proc.poll.side_effect = lambda: 0 if self.closed else None
                created_clients.append(self)

            def request(self, method, params, on_update=None, timeout=20, idle_timeout=None):
                if method == 'initialize':
                    return {'protocolVersion': 1}
                if method == 'session/new':
                    return {'sessionId': 'sess_warm_1', 'configOptions': []}
                if method == 'session/prompt':
                    text = params['prompt'][0]['text']
                    sent_prompts.append(text)
                    if on_update:
                        on_update({
                            'sessionId': 'sess_warm_1',
                            'update': {'sessionUpdate': 'agent_message_chunk', 'content': {'type': 'text', 'text': f'回执#{len(sent_prompts)}'}},
                        })
                    return {'stopReason': 'end_turn'}
                return {}

            def close(self):
                self.closed = True

        roles = read_roles(Path(__file__).parents[1] / 'roles.json')
        role = replace(roles['lead'], session_id='pool_test_sid', model=None, thinking=None)
        providers.close_acp_sessions()
        try:
            with mock.patch('os.environ', dict(os.environ) | {'AGY_ACP_POOL': '1'}), mock.patch.object(providers, 'ACP', _FakePooledACP):
                r1 = providers.acp_chat(role, [
                    {'role': 'system', 'content': '系统提示'},
                    {'role': 'user', 'content': '第一轮问题'},
                ])
                r2 = providers.acp_chat(role, [
                    {'role': 'system', 'content': '系统提示'},
                    {'role': 'user', 'content': '第一轮问题'},
                    {'role': 'assistant', 'content': '回执#1'},
                    {'role': 'user', 'content': '第二轮追问'},
                ])
            self.assertEqual((r1, r2), ('回执#1', '回执#2'))
            self.assertEqual(len(created_clients), 1, '同会话同角色应复用同一个 ACP 进程与 sessionId')
            self.assertIn('第一轮问题', sent_prompts[0])
            self.assertIn('第二轮追问', sent_prompts[1])
            self.assertNotIn('第一轮问题', sent_prompts[1], '复用会话第 2 轮应只增量发送最新一轮用户输入')
        finally:
            providers.close_acp_sessions()
            self.assertTrue(all(c.closed for c in created_clients))

    def test_security_launch_app_redirect_cap_and_zip_bomb_guard(self):
        import zipfile
        from attachments import AttachmentError, extract_document_text

        # 1. launch_desktop_app 严格拦截 UNC、URI 协议与脚本后缀
        if os.name == 'nt':
            for bad_app in (
                r'\\10.0.0.1\share\evil.exe',
                '//10.0.0.1/share/evil.exe',
                'ms-msdt:/id PCWDiagnostic',
                'file:///C:/Windows/System32/calc.exe',
                'C:\\temp\\payload.bat',
                'C:\\temp\\run.ps1',
                'macro.vbs',
                'drop.hta',
            ):
                with self.subTest(bad_app=bad_app), self.assertRaises(ToolError):
                    cu.launch_desktop_app(bad_app)

        # 2. fetch_public_url 无限重定向限制（超过 MAX_URL_REDIRECTS 拦截）
        fake_resp = mock.MagicMock()
        fake_resp.status = 302
        fake_resp.getheader.side_effect = lambda h: 'https://example.com/loop' if h == 'Location' else ''
        fake_conn = mock.MagicMock()
        fake_conn.getresponse.return_value = fake_resp
        with mock.patch.object(cu, '_assert_public_url', side_effect=lambda u: cu.urlsplit(u)), \
             mock.patch('http.client.HTTPSConnection', return_value=fake_conn):
            with self.assertRaises(ToolError) as ctx:
                cu.fetch_public_url('https://example.com/start')
            self.assertIn('重定向次数过多', str(ctx.exception))

        # 3. Office 文档解析拦截高压缩比 Zip Bomb
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, 'w', compression=zipfile.ZIP_DEFLATED) as zf:
            zf.writestr('word/document.xml', b'<w:document>' + (b'A' * 9_000_000) + b'</w:document>')
        bomb_bytes = buf.getvalue()
        self.assertLess(len(bomb_bytes), 50_000)
        with self.assertRaises(AttachmentError):
            extract_document_text('bomb.docx', bomb_bytes)

    def test_acp_sliding_idle_timeout_survives_progress_and_approval_wait(self):
        """验证 ACP 滑动空闲超时：持续收到工具进展与等待用户点击审批不会误报 session/prompt 超时。"""
        import queue as py_queue
        import providers

        fake_client = object.__new__(providers.ACP)
        fake_client.name = 'Antigravity CLI'
        fake_client.cancel_check = None
        fake_client.permission_requested = False
        fake_client.permission_denied = False
        fake_client.last_permission_title = ''
        fake_client.counter = 0
        fake_client.inbox = py_queue.Queue()
        sent = []
        fake_client.send = lambda pkt: sent.append(pkt)

        def slow_perm_handler(_params):
            time.sleep(0.45)  # 故意长于 idle_timeout (0.35s) 和 max timeout (0.40s)
            return 'opt_allow'

        fake_client.permission_handler = slow_perm_handler

        def producer():
            time.sleep(0.18)
            fake_client.inbox.put({'method': 'session/update', 'params': {'sessionId': 's1', 'update': {'sessionUpdate': 'tool_call', 'title': 'step1'}}})
            time.sleep(0.18)
            fake_client.inbox.put({'id': 99, 'method': 'session/request_permission', 'params': {'toolCall': {'title': 'run cmd'}, 'options': [{'optionId': 'opt_allow', 'kind': 'allow_once'}]}})
            time.sleep(0.18)
            fake_client.inbox.put({'id': 1, 'result': {'stopReason': 'end_turn'}})

        t = threading.Thread(target=producer, daemon=True)
        t.start()
        seen_updates = []
        res = fake_client.request(
            'session/prompt', {'sessionId': 's1', 'prompt': []},
            on_update=lambda p: seen_updates.append(p),
            timeout=0.75,
            idle_timeout=0.35,
        )
        t.join(timeout=2)
        self.assertEqual(res.get('stopReason'), 'end_turn')
        self.assertEqual(len(seen_updates), 1)
        self.assertTrue(fake_client.permission_requested)

    def test_subagent_pool_parallel_concurrency_config_and_toolbelt_dispatch(self):
        """验证固定 dsv4.1 高并发子代理池：真实多线程并发、禁止递归、错误隔离、配置持久化、工具链与 ACP MCP 透传。"""
        import providers
        import subagent_pool
        from agent_loop import run_agent_toolbelt

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cfg_store = subagent_pool.SubagentConfigStore(root)
            default_cfg = cfg_store.read()
            self.assertEqual(default_cfg['provider'], 'opencode')
            self.assertEqual(default_cfg['model'], 'deepseek-v4.1-flash')
            self.assertEqual(default_cfg['max_concurrency'], 6)
            updated_cfg = cfg_store.update({'max_concurrency': 99, 'enabled': False})
            self.assertEqual(updated_cfg['max_concurrency'], subagent_pool.MAX_SUBAGENT_CONCURRENCY)
            self.assertFalse(updated_cfg['enabled'])
            self.assertEqual(subagent_pool.SubagentConfigStore(root).read()['max_concurrency'], subagent_pool.MAX_SUBAGENT_CONCURRENCY)

            # 真实并发与防递归验证（4 个任务各睡 0.16s，4 并发总耗时应远小于串行 0.64s）
            seen_schema_names = []

            def fake_tool_step(role, phase, messages, local, tools):
                names = [t['function']['name'] for t in (tools or []) if isinstance(t, dict) and 'function' in t]
                seen_schema_names.append(names)
                prompt_text = messages[-1]['content']
                time.sleep(0.16)
                if '故意失败' in prompt_text:
                    raise providers.ProviderError('子代理模拟超时')
                return {'text': f'[{role.model}] 完成：{prompt_text[:18]}', 'tool_calls': []}

            tasks = [
                {'title': f'子任务{i}', 'instruction': ('故意失败任务' if i == 3 else f'分析模块 {i}')}
                for i in range(4)
            ]
            events = []
            t0 = time.monotonic()
            batch = subagent_pool.run_parallel_subagents(
                tasks,
                call_step=fake_tool_step,
                config={'provider': 'opencode', 'model': 'deepseek-v4.1-flash', 'max_concurrency': 4},
                log=lambda r, p, t: events.append((r, p, t)),
                parent_role_id='lead',
            )
            elapsed = time.monotonic() - t0
            self.assertLess(elapsed, 0.52, f'4 路并发子代理未并行运行，耗时 {elapsed:.2f}s')
            results = batch['results']
            self.assertEqual(len(results), 4)
            self.assertEqual(batch['succeeded'], 3)
            self.assertEqual(batch['failed'], 1)
            self.assertFalse(results[3]['ok'])
            self.assertIn('子代理模拟超时', results[3]['error'])
            for names in seen_schema_names:
                self.assertNotIn('spawn_subagents', names, '子代理内严禁再次暴露 spawn_subagents（防止递归爆炸）')
            self.assertTrue(any(p == 'subagent_batch' for _, p, _ in events))
            self.assertTrue(any(p == 'subagent_done' for _, p, _ in events))
            self.assertTrue(any(p == 'subagent_error' for _, p, _ in events))

            # 主模型通过原生 OpenAI Function Calling 触发 spawn_subagents
            lead_role = read_roles(Path(__file__).parents[1] / 'roles.json')['lead']
            step_calls = {'n': 0}
            dispatched = []

            def fake_parent_tool_step(role, phase, messages, local, tools):
                step_calls['n'] += 1
                if step_calls['n'] == 1:
                    tool_names = [t['function']['name'] for t in tools]
                    self.assertIn('spawn_subagents', tool_names)
                    return {
                        'text': '',
                        'tool_calls': [{
                            'id': 'call_sub_1',
                            'name': 'spawn_subagents',
                            'arguments': {
                                'tasks': [
                                    {'title': '查模块A', 'instruction': '读取并总结 A'},
                                    {'title': '查模块B', 'instruction': '读取并总结 B'},
                                ],
                                'max_concurrency': 2,
                            },
                        }],
                    }
                return {'text': '主脑已整合两路 dsv4.1 结果。', 'tool_calls': []}

            turn = run_agent_toolbelt(
                lead_role, 'chat',
                [{'role': 'system', 'content': 'sys'}, {'role': 'user', 'content': '并发查 A 和 B'}],
                fake_parent_tool_step,
                allow_subagents=True,
                subagent_runner=lambda t, mc=None: (dispatched.append((t, mc)), '并行汇总结果 OK')[1],
            )
            self.assertEqual(turn.reply, '主脑已整合两路 dsv4.1 结果。')
            self.assertEqual(len(dispatched), 1)
            self.assertEqual(len(dispatched[0][0]), 2)
            self.assertEqual(dispatched[0][1], 2)

            # ACP session/new 透传 mcpServers 检查
            captured_new = {}

            class _FakeMcpClient:
                def request(self, method, params, **_kw):
                    if method == 'session/new':
                        captured_new.update(params)
                        return {'sessionId': 'sid_mcp_1', 'configOptions': []}
                    return {'protocolVersion': 1}

            mcp_spec = {'name': 'dsv41_subagents', 'command': 'python', 'args': ['native_engine.py', '--mcp-subagent'], 'env': []}
            res = providers.acp_session(_FakeMcpClient(), str(root), mcp_servers=[mcp_spec])
            self.assertEqual(res['sessionId'], 'sid_mcp_1')
            self.assertEqual(captured_new.get('mcpServers'), [mcp_spec])

    def test_fanout_mode_http_api_and_mcp_stdio_bridge_end_to_end(self):
        """端到端验证 fanout 模式（主脑拆单 -> dsv4.1 并发 -> 主脑收口）、HTTP 配置/回调接口与 MCP stdio 服务。"""
        import urllib.request
        import app as web_app
        import subagent_pool

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cfg = root / 'roles.json'
            cfg.write_bytes((Path(__file__).parents[1] / 'roles.json').read_bytes())
            roles = read_roles(cfg)
            sub_calls = []

            def fake_provider(role, phase, messages, local, runtime):
                if phase == 'plan':
                    return json.dumps({
                        'tasks': [
                            {'title': '性能盘点', 'instruction': '梳理并发瓶颈', 'focus': 'analyze'},
                            {'title': '接口核查', 'instruction': '检查 MCP 契约', 'focus': 'code'},
                            {'title': '风控清单', 'instruction': '检查隔离与取消', 'focus': 'research'},
                        ]
                    }, ensure_ascii=False)
                return f'【旗舰汇总】已整合子代理结论（本轮提示长度 {len(messages[-1]["content"])}）。'

            def fake_tool_caller(role, phase, messages, local, tools):
                sub_calls.append(role.model)
                return {'text': f'{role.model} 子代理结论：{messages[-1]["content"][:28]}', 'tool_calls': []}

            srv = web_app.create_server(roles, root, port=0, config=cfg)
            wb = srv.workbench
            store = wb.store
            wb.provider = fake_provider
            wb.tool_caller = fake_tool_caller
            srv.connections.read_key_for = lambda provider, endpoint: 'oc-test-key' if provider == 'opencode' else None

            t = threading.Thread(target=srv.serve_forever, daemon=True)
            t.start()
            base = f'http://127.0.0.1:{srv.server_port}'
            hdr = {'X-Workbench-Token': srv.token, 'Content-Type': 'application/json'}
            try:
                # 1. GET /api/settings 返回 subagent 状态
                req = urllib.request.Request(base + '/api/settings', headers=hdr)
                with urllib.request.urlopen(req, timeout=5) as resp:
                    st = json.loads(resp.read().decode('utf-8'))
                self.assertTrue(st['subagent']['ready'])
                self.assertEqual(st['subagent']['model'], 'deepseek-v4.1-flash')
                self.assertEqual(st['subagent']['max_concurrency'], 6)

                # 2. POST /api/subagents/config 调整并发数
                req2 = urllib.request.Request(
                    base + '/api/subagents/config',
                    data=json.dumps({'max_concurrency': 8, 'enabled': True}).encode('utf-8'),
                    headers=hdr, method='POST',
                )
                with urllib.request.urlopen(req2, timeout=5) as resp:
                    upd = json.loads(resp.read().decode('utf-8'))
                self.assertEqual(upd['max_concurrency'], 8)

                # 3. 端到端运行 mode='fanout'（主脑拆 3 路 -> dsv4.1 并发 -> 主脑收口）
                run_id = wb.start({
                    'mode': 'fanout', 'room': 'role:lead', 'role': 'lead',
                    'runtime': 'configured', 'local': False,
                    'prompt': '请从性能、接口与风控三个维度评估这套并发子代理架构',
                })
                for _ in range(150):
                    r = store.get(run_id)
                    if r['status'] != 'running':
                        break
                    time.sleep(0.02)
                r = store.get(run_id)
                self.assertEqual(r['status'], 'done', r.get('error'))
                self.assertIn('旗舰汇总', r['result'])
                self.assertEqual(len(sub_calls), 3)
                self.assertTrue(all(m == 'deepseek-v4.1-flash' for m in sub_calls))
                phases = [e['phase'] for e in r['events']]
                self.assertIn('subagent_batch', phases)
                self.assertIn('subagent_done', phases)

                # 4. 续聊衔接 fanout 上下文
                run_id2 = wb.start({
                    'mode': 'chat', 'room': 'role:lead', 'role': 'lead',
                    'runtime': 'configured', 'local': False, 'previous': run_id,
                    'prompt': '再补充一句落地建议',
                })
                for _ in range(100):
                    if store.get(run_id2)['status'] != 'running':
                        break
                    time.sleep(0.02)
                self.assertEqual(store.get(run_id2)['status'], 'done', store.get(run_id2).get('error'))

                # 5. 验证 MCP stdio 服务器（initialize -> tools/list -> tools/call -> 回调本地 /api/subagents/run）
                wb._active_session_ctx['sid_mcp_live'] = {
                    'run_id': run_id,
                    'role_id': 'lead',
                    'local': False,
                    'allow_cloud_tools': False,
                    'workspace': None,
                    'artifacts': None,
                    'log': lambda *a: None,
                    'call_step': fake_tool_caller,
                    'cancel_check': lambda: False,
                }
                mcp_in = io.StringIO('\n'.join([
                    json.dumps({'jsonrpc': '2.0', 'id': 1, 'method': 'initialize', 'params': {}}),
                    json.dumps({'jsonrpc': '2.0', 'id': 2, 'method': 'tools/list', 'params': {}}),
                    json.dumps({
                        'jsonrpc': '2.0', 'id': 3, 'method': 'tools/call',
                        'params': {
                            'name': 'spawn_dsv41_subagents',
                            'arguments': {'tasks': [{'title': 'MCP并行1', 'instruction': '核验链路A'}, {'title': 'MCP并行2', 'instruction': '核验链路B'}]},
                        },
                    }),
                ]) + '\n')
                mcp_out = io.StringIO()
                env_patch = {
                    'STARRY_SUBAGENT_BRIDGE_URL': base + '/api/subagents/run',
                    'STARRY_SUBAGENT_BRIDGE_TOKEN': srv.token,
                    'STARRY_SUBAGENT_SESSION_ID': 'sid_mcp_live',
                    'STARRY_SUBAGENT_MODEL': 'deepseek-v4.1-flash',
                    'STARRY_SUBAGENT_MAX_CONC': '6',
                }
                with mock.patch('os.environ', dict(os.environ) | env_patch):
                    subagent_pool.run_mcp_stdio_server(stdin=mcp_in, stdout=mcp_out)
                lines = [json.loads(line) for line in mcp_out.getvalue().strip().splitlines() if line.strip()]
                self.assertEqual(len(lines), 3)
                self.assertEqual(lines[0]['result']['serverInfo']['name'], 'starry-dsv41-subagents')
                self.assertEqual(lines[1]['result']['tools'][0]['name'], 'spawn_dsv41_subagents')
                call_text = lines[2]['result']['content'][0]['text']
                self.assertFalse(lines[2]['result'].get('isError'), call_text)
                self.assertIn('MCP并行1', call_text)
                self.assertIn('MCP并行2', call_text)
                self.assertEqual(len(sub_calls), 5)
            finally:
                wb._active_session_ctx.pop('sid_mcp_live', None)
                srv.shutdown()
                srv.server_close()


if __name__ == '__main__':
    unittest.main()
