"""Tests for native-agent direct voice call mode, streaming TTS cascade, custom OSS STT/TTS, and speech text cleaning."""

import base64
import io
import json
from pathlib import Path
import tempfile
import threading
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.request import Request, urlopen
import wave

from app import ROOT, create_server
from engine import Store, Workbench, read_roles
from machine import Toolbox
from voice import VoiceError, VoiceService, _wrap_pcm16_as_wav, strip_markdown_for_speech


def _make_sample_wav(duration_sec=0.5, sample_rate=16000) -> bytes:
    buf = io.BytesIO()
    with wave.open(buf, 'wb') as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(sample_rate)
        wf.writeframes(b'\x00\x04' * int(sample_rate * duration_sec))
    return buf.getvalue()


class NativeAgentVoiceTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.path = Path(self.temp.name)
        self.service = VoiceService(self.path)

    def tearDown(self):
        self.temp.cleanup()

    def test_strip_markdown_for_speech_cleans_code_urls_and_tables(self):
        raw = (
            '<think>内部思考内容不应该被念出来</think>\n'
            '## 排查结论\n'
            '我查了 `app.py`，详见 [文档](https://example.com/doc) 和 https://example.org/raw 。\n'
            '```python\n'
            'def very_long_function_name_for_testing():\n'
            '    return 1234567890\n'
            '```\n'
            '| 模块 | 状态 |\n'
            '|---|---|\n'
            '| 语音 | 正常 |\n'
        )
        cleaned = strip_markdown_for_speech(raw)
        self.assertNotIn('内部思考', cleaned)
        self.assertNotIn('https://', cleaned)
        self.assertNotIn('```', cleaned)
        self.assertNotIn('|---|', cleaned)
        self.assertNotIn('##', cleaned)
        self.assertIn('排查结论', cleaned)
        self.assertIn('代码已贴在对话里', cleaned)
        self.assertIn('正常', cleaned)

    def test_wrap_pcm16_as_wav_strips_streaming_placeholder_header(self):
        # 构造模拟百炼 SSE 流式占位 RIFF 头（大小位 0x7fffffbf）+ 真实 PCM
        pcm = b'\x10\x00\x20\x00' * 120
        streaming_wav = b'RIFF\xbf\xff\xff\x7fWAVEfmt \x10\x00\x00\x00\x01\x00\x01\x00\xc0\x5d\x00\x00\x80\xbb\x00\x00\x02\x00\x10\x00data\x9b\xff\xff\x7f' + pcm
        fixed = _wrap_pcm16_as_wav(streaming_wav, sample_rate=24000, channels=1)
        with wave.open(io.BytesIO(fixed), 'rb') as wf:
            self.assertEqual(wf.getnchannels(), 1)
            self.assertEqual(wf.getsampwidth(), 2)
            self.assertEqual(wf.getframerate(), 24000)
            self.assertEqual(wf.getnframes(), len(pcm) // 2)

    def test_default_engine_mode_is_native_agent_and_persists_custom_oss_endpoints(self):
        st0 = self.service.settings()
        self.assertEqual(st0['engine_mode'], 'native_agent')
        self.assertFalse(st0['omni_ready'])

        # 配置本地开源 STT / TTS 端点，无需百炼密钥即可 native_ready=True
        saved = self.service.configure({
            'engine_mode': 'native_agent',
            'voice_name': 'Ethan',
            'ptt_mode': True,
            'custom_stt_url': 'http://127.0.0.1:8000/v1/',
            'custom_stt_model': 'SenseVoiceSmall',
            'custom_tts_url': 'http://127.0.0.1:8880/v1',
            'custom_tts_model': 'kokoro',
            'custom_tts_voice': 'zm_yunxi',
            'custom_stt_key': 'sk-test-local-stt',
            'custom_tts_key': 'sk-test-local-tts',
        })
        self.assertTrue(saved['native_ready'])
        self.assertEqual(saved['engine_mode'], 'native_agent')
        self.assertEqual(saved['voice_name'], 'Ethan')
        self.assertTrue(saved['ptt_mode'])
        self.assertEqual(saved['custom_stt_url'], 'http://127.0.0.1:8000/v1')
        self.assertEqual(saved['custom_tts_url'], 'http://127.0.0.1:8880/v1')
        self.assertTrue(saved['has_custom_stt_key'])
        self.assertTrue(saved['has_custom_tts_key'])
        # 绝不泄露密钥明文
        self.assertNotIn('sk-test-local-stt', json.dumps(saved))
        self.assertNotIn('sk-test-local-tts', json.dumps(saved))

        # 非法协议必须拦截
        with self.assertRaises(VoiceError):
            self.service.configure({'custom_tts_url': 'file:///etc/passwd'})

    def test_synthesize_custom_oss_bailian_and_sapi_fallback(self):
        # 1) 自定义开源 TTS 端点优先命中
        self.service.configure({
            'custom_tts_url': 'http://127.0.0.1:8880/v1',
            'custom_tts_model': 'kokoro',
            'custom_tts_voice': 'zf_xiaoxiao',
        })
        fake_wav = _make_sample_wav(0.3, 24000)
        with patch.object(
            VoiceService,
            '_post_openai_compatible_tts',
            return_value=(200, fake_wav, 'audio/wav'),
        ) as mock_tts:
            res = self.service.synthesize({'text': '**你好**，现在开始检查代码。', 'voice': 'Tina'})
            self.assertFalse(res['empty'])
            self.assertEqual(res['format'], 'wav')
            self.assertIn('开源 TTS', res['engine'])
            self.assertEqual(base64.b64decode(res['audio_b64']), fake_wav)
            mock_tts.assert_called_once()

        # 2) 自定义清除后，配置百炼密钥走 qwen3-tts-flash SSE 内联音频并把 Tina 自动映射到 Serena
        self.service.configure({'custom_tts_url': '', 'workspace': 'ws-example', 'key': 'sk-test-bailian-key'})
        pcm = b'\x01\x02' * 200
        sse_payload = (
            'data:' + json.dumps({'output': {'audio': {'data': base64.b64encode(pcm).decode('ascii')}}}) + '\n'
            'data:' + json.dumps({'output': {'finish_reason': 'stop', 'audio': {'data': ''}}}) + '\n'
        ).encode('utf-8')
        with patch('voice.http.client.HTTPSConnection') as mock_https:
            resp = mock_https.return_value.getresponse.return_value
            resp.status = 200
            resp.read.return_value = sse_payload
            res = self.service.synthesize({'text': '收到，马上查云电脑。', 'voice': 'Tina'})
            self.assertEqual(res['format'], 'wav')
            self.assertIn('Serena', res['engine'])
            decoded = base64.b64decode(res['audio_b64'])
            self.assertTrue(decoded.startswith(b'RIFF'))
            with wave.open(io.BytesIO(decoded), 'rb') as wf:
                self.assertEqual(wf.getframerate(), 24000)
                self.assertEqual(wf.getnframes(), len(pcm) // 2)

        # 3) 当所有云端与 Edge 均不可用时优雅返回 SAPI 离线兜底而非抛错崩溃
        self.service.configure({'custom_tts_url': ''})
        with patch.object(VoiceService, '_resolve_provider_keys', return_value={
            'bailian_workspace': '', 'bailian_region': 'cn-beijing', 'bailian_key': '',
            'opencode_key': '', 'gemini_key': '', 'openai_key': '',
        }), patch('voice._edge_tts_mod', None):
            res = self.service.synthesize({'text': '断网也要能说话。'})
            self.assertEqual(res.get('fallback'), 'sapi')
            self.assertEqual(res.get('format'), 'sapi')
            self.assertEqual(res.get('text'), '断网也要能说话。')

    def test_custom_oss_stt_priority_and_http_tts_route(self):
        self.service.configure({
            'custom_stt_url': 'http://127.0.0.1:8000/v1',
            'custom_stt_model': 'SenseVoiceSmall',
        })
        sample_wav = _make_sample_wav(0.5, 16000)
        with patch.object(
            VoiceService,
            '_post_openai_compatible_stt',
            return_value=(200, json.dumps({'text': '总管帮我看看云电脑。'}).encode('utf-8')),
        ):
            tr = self.service.transcribe({'audio_b64': base64.b64encode(sample_wav).decode('ascii')})
            self.assertEqual(tr['text'], '总管帮我看看云电脑。')
            self.assertIn('开源 STT', tr['engine'])

        # 验证 /api/voice/tts HTTP 路由鉴权和返回
        tools = Toolbox(self.path / 'ws.json', default=self.path / 'ws')
        with create_server(read_roles(ROOT / 'roles.json'), self.path, toolbox=tools) as server:
            worker = threading.Thread(target=server.serve_forever, daemon=True)
            worker.start()
            url = f'http://127.0.0.1:{server.server_port}/api/voice/tts'
            try:
                with self.assertRaises(HTTPError) as err:
                    urlopen(Request(url, data=b'{"text":"hi"}', headers={'Content-Type': 'application/json'}), timeout=2)
                self.assertEqual(err.exception.code, 403)

                headers = {'Content-Type': 'application/json', 'X-Workbench-Token': server.token}
                with patch.object(VoiceService, 'synthesize', return_value={
                    'empty': False, 'audio_b64': base64.b64encode(sample_wav).decode('ascii'),
                    'format': 'wav', 'engine': 'mock-tts', 'text': '你好',
                }):
                    with urlopen(Request(url, data=json.dumps({'text': '你好'}).encode(), headers=headers), timeout=3) as resp:
                        self.assertEqual(resp.status, 200)
                        body = json.load(resp)
                        self.assertEqual(body['format'], 'wav')
                        self.assertEqual(body['engine'], 'mock-tts')
            finally:
                server.shutdown()
                worker.join()

    def test_engine_voice_mode_injects_native_direct_prompt_into_real_lead_session(self):
        captured_systems = []

        def fake_provider(role, phase, text, previous, local, **kwargs):
            captured_systems.append((role.id, phase, role.system))
            return '收到，我刚直接看完了，服务运行正常。'

        roles = read_roles(ROOT / 'roles.json')
        wb = Workbench(Store(self.path / 'wb.sqlite3'), roles, provider=fake_provider)
        run_id = wb.start_with_config({
            'mode': 'chat',
            'role': 'lead',
            'room': 'role:lead',
            'session': 'main',
            'runtime': 'configured',
            'local': False,
            'lead_routing': True,
            'voice_mode': True,
            'prompt': '帮我看看现在系统状态怎么样',
        })
        # 等待回合结束
        import time
        deadline = time.monotonic() + 5.0
        run = None
        while time.monotonic() < deadline:
            run = wb.store.get(run_id)
            if run and run['status'] in ('done', 'partial', 'failed'):
                break
            time.sleep(0.05)

        self.assertIsNotNone(run)
        self.assertEqual(run['status'], 'done')
        self.assertIn('服务运行正常', run['result'])
        self.assertTrue(captured_systems)
        self.assertEqual(captured_systems[0][0], 'lead')
        self.assertIn('实时语音通话直连模式', captured_systems[0][2])
        self.assertIn('不要推迟到“稍后再做”', captured_systems[0][2])

    def test_readonly_semicolon_shell_whitelist_and_acp_perm_no_false_reject(self):
        from permissions import is_safe_shell_command

        # 1. 纯只读分号拼接命令（如 Get-Location; Get-ChildItem -Force）安全放行
        self.assertTrue(is_safe_shell_command('Get-Location; Get-ChildItem -Force'))
        self.assertTrue(is_safe_shell_command('pwd; git status; git branch'))
        # 2. 夹带任何写/删/管道/重定向命令绝对拒绝自动放行
        self.assertFalse(is_safe_shell_command('Get-Location; Remove-Item -Recurse foo'))
        self.assertFalse(is_safe_shell_command('Get-ChildItem > out.txt'))
        self.assertFalse(is_safe_shell_command('Get-ChildItem | Select-Object Name'))
        self.assertFalse(is_safe_shell_command('Get-Location && whoami'))

        # 3. 即使未开启 computer_use，桌面端 ACP 的 permission_handler 也会安全放行只读探测，不再静默假拒绝
        tools = Toolbox(self.path / 'ws_perm.json', default=self.path / 'ws_perm')
        roles = read_roles(ROOT / 'roles.json')
        seen_results = []

        def fake_acp_provider(role, phase, text, previous, local, **kwargs):
            handler = getattr(role, 'permission_handler', None)
            self.assertIsNotNone(handler)
            res = handler({
                'toolCall': {'title': 'Get-Location; Get-ChildItem -Force', 'kind': 'execute'},
                'options': [
                    {'optionId': 'opt_allow_once', 'kind': 'allow_once'},
                    {'optionId': 'opt_reject_once', 'kind': 'reject_once'},
                ],
            })
            seen_results.append(res)
            return '目录结构已看完，这是一键部署方案。'

        wb = Workbench(Store(self.path / 'wb_perm.sqlite3'), roles, provider=fake_acp_provider, toolbox=tools)
        rid = wb.start_with_config({
            'mode': 'chat',
            'role': 'lead',
            'room': 'role:lead',
            'session': 'main',
            'runtime': 'configured',
            'local': False,
            'computer_use': False,
            'voice_mode': True,
            'lead_routing': True,
            'prompt': '帮我总结一键部署方案',
        })
        import time
        deadline = time.monotonic() + 5.0
        run = None
        while time.monotonic() < deadline:
            run = wb.store.get(rid)
            if run and run['status'] in ('done', 'partial', 'failed'):
                break
            time.sleep(0.05)
        self.assertEqual(run['status'], 'done', run.get('error'))
        self.assertEqual(seen_results, ['opt_allow_once'])


if __name__ == '__main__':
    unittest.main()
