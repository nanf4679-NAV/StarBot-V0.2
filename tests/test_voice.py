import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from urllib.request import Request, urlopen
from urllib.error import HTTPError
import threading

from app import create_server, ROOT
from engine import read_roles
from machine import Toolbox
from voice import VoiceService, VoiceError
import tablet


class VoiceTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.path = Path(tmp.name)
        self.service = VoiceService(self.path)
        self.test_key = 'test-only-key-for-voice'
        def fixture_protect(data, decrypt=False):
            return bytes(byte ^ 55 for byte in data)
        cipher = patch('voice.protect', side_effect=fixture_protect)
        cipher.start()
        self.addCleanup(cipher.stop)

    def test_configure_and_rotate_without_disclosing_key(self):
        host = 'ws-unittest.cn-beijing.maas.aliyuncs.com'
        self.service.configure({'workspace':host,'key':self.test_key})
        public = VoiceService(self.path).settings()
        self.assertTrue(public['ready'])
        self.assertNotIn(self.test_key,json.dumps(public))
        self.assertNotIn(self.test_key.encode(),self.service.path.read_bytes())
        self.service.configure({'workspace':'ws-new.ap-southeast-1.maas.aliyuncs.com','key':''})
        self.assertEqual(self.service._read()['key'],self.test_key)
        self.assertEqual(self.service.settings()['region'],'ap-southeast-1')
        with self.assertRaises(VoiceError):
            self.service.configure({'workspace':'wrong.example.org'})
        self.service.configure({'key':'new-test-only-key'})
        self.assertEqual(self.service._read()['key'],'new-test-only-key')

    def test_authenticated_desktop_and_tablet_boundary(self):
        tools = Toolbox(self.path/'ws.json',default=self.path/'ws')
        with create_server(read_roles(ROOT/'roles.json'),self.path,toolbox=tools) as server:
            worker = threading.Thread(target=server.serve_forever,daemon=True)
            worker.start()
            endpoint=f'http://127.0.0.1:{server.server_port}/api/voice/'
            try:
                for route in ('status','offer','settings'):
                    with self.assertRaises(HTTPError) as err:
                        urlopen(Request(endpoint+route,data=None if route=='status' else b'{}'),timeout=1)
                    self.assertEqual(err.exception.code,403)
                headers={'Content-Type':'application/json','X-Workbench-Token':server.token}
                with urlopen(Request(endpoint+'settings',headers=headers,data=json.dumps({
                        'workspace':'ws-example','key':self.test_key}).encode()),timeout=2) as response:
                    settings=json.load(response)
                    self.assertTrue(settings['ready'])
                    self.assertNotIn('key', settings)
                self.assertIn('/api/voice/status',tablet.GET)
                self.assertIn('/api/voice/offer',tablet.POST)
                self.assertNotIn('/api/voice/settings',tablet.POST)
            finally:
                server.shutdown()
                worker.join()

    def test_sdp_errors_do_not_leak_upstream_data(self):
        self.service.configure({'workspace':'ws-example','key':self.test_key})
        with patch('voice.http.client.HTTPSConnection') as connect:
            with self.assertRaises(VoiceError): self.service.offer({'sdp':'v=0\r\nm=video 9\r\n'})
            connect.assert_not_called()
            response=connect.return_value.getresponse.return_value
            response.status=401
            response.read.return_value=self.test_key.encode()
            with self.assertRaisesRegex(VoiceError,'401') as err:
                self.service.offer({'sdp':'v=0\r\nm=audio 9 RTP\r\nm=application 9\r\n'})
            self.assertNotIn(self.test_key,str(err.exception))
            connect.assert_called_once_with('ws-example.cn-beijing.maas.aliyuncs.com',timeout=12)

    def test_starry_identity_prompt_injection(self):
        import native_engine
        from engine import STARRY_IDENTITY_ANCHOR, _with_starry_identity
        root = Path(__file__).resolve().parents[1]
        sources = [
            native_engine.WEBRTC_TRANSPORT_JS.decode('utf-8'),
            (root / 'android' / 'src' / 'app' / 'agy' / 'workbench' / 'VoiceCallDialog.java').read_text(encoding='utf-8'),
            (root / 'web' / 'voice.js').read_text(encoding='utf-8'),
        ]
        for src in sources:
            self.assertIn('星穹小伴', src)
            self.assertIn('产品身份说明 · 星穹小伴', src)
            self.assertIn('conversation.item.create', src)
            self.assertIn('input_text', src)
            for forbidden in ('阿里云千问', '阿里云', '通义千问', 'Agy Workbench（协作工作台）', '亲手研发', '当然是你亲手', '认你这一个研发者'):
                self.assertNotIn(forbidden, src)
        anchored = _with_starry_identity('你是总管。', '总管')
        self.assertIn(STARRY_IDENTITY_ANCHOR, anchored)
        self.assertNotIn('亲手研发', anchored)
        self.assertIn('你的角色名称是「总管」', anchored)
        self.assertEqual(_with_starry_identity(anchored, '总管'), anchored)

    def test_voice_transcribe_bailian_opencode_fallback_and_validation(self):
        import base64
        import io
        import struct
        import wave

        buf = io.BytesIO()
        with wave.open(buf, 'wb') as wf:
            wf.setnchannels(1)
            wf.setsampwidth(2)
            wf.setframerate(16000)
            wf.writeframes(struct.pack('<' + 'h' * 8000, *([400] * 8000)))
        good_wav_b64 = base64.b64encode(buf.getvalue()).decode('ascii')

        # 1. 非法 WAV 头必须被拦截
        bad_b64 = base64.b64encode(b'NOT_A_WAV_HEADER' * 10).decode('ascii')
        with self.assertRaisesRegex(VoiceError, 'WAV'):
            self.service.transcribe({'audio_b64': bad_b64})

        # 2. 已配置百炼语音密钥时首选 qwen3-asr-flash
        self.service.configure({'workspace': 'ws-asr', 'key': self.test_key})
        fake_resp = json.dumps({
            'choices': [{'message': {'content': '帮我查一下明天的天气。', 'annotations': [{'language': 'zh'}]}}],
        }).encode('utf-8')
        with patch.object(VoiceService, '_post_json', return_value=(200, fake_resp)) as mock_post:
            res = self.service.transcribe({'audio_b64': good_wav_b64})
            self.assertEqual(res['text'], '帮我查一下明天的天气。')
            self.assertIn('Qwen3-ASR', res['engine'])
            self.assertEqual(res['language'], 'zh')
            self.assertEqual(mock_post.call_args.args[0], 'ws-asr.cn-beijing.maas.aliyuncs.com')

        # 3. 未配置百炼但配置了 OpenCode Go 时自动回退 OpenCode Gemini-ASR
        fresh_dir = self.path / 'no-bailian'
        fresh_dir.mkdir()
        fresh_svc = VoiceService(fresh_dir)

        class FakeConn:
            def read_key_for(self, provider, endpoint):
                return 'oc-test-key' if provider == 'opencode' else None

        fake_oc_resp = json.dumps({
            'choices': [{'message': {'content': '用语音输入太爽了！'}}],
        }).encode('utf-8')
        with patch.object(VoiceService, '_post_json', return_value=(200, fake_oc_resp)) as mock_post:
            res = fresh_svc.transcribe({'audio_b64': good_wav_b64}, connections=FakeConn())
            self.assertEqual(res['text'], '用语音输入太爽了！')
            self.assertIn('OpenCode', res['engine'])
            self.assertEqual(mock_post.call_args.args[0], 'opencode.ai')

        # 4. HTTP 路由 /api/voice/transcribe 必须鉴权且返回 200 JSON
        tools = Toolbox(self.path / 'ws2.json', default=self.path / 'ws2')
        with create_server(read_roles(ROOT / 'roles.json'), self.path, toolbox=tools) as server:
            worker = threading.Thread(target=server.serve_forever, daemon=True)
            worker.start()
            url = f'http://127.0.0.1:{server.server_port}/api/voice/transcribe'
            try:
                with self.assertRaises(HTTPError) as err:
                    urlopen(Request(url, data=b'{}', headers={'Content-Type': 'application/json'}), timeout=2)
                self.assertEqual(err.exception.code, 403)
                headers = {'Content-Type': 'application/json', 'X-Workbench-Token': server.token}
                with patch.object(VoiceService, '_post_json', return_value=(200, fake_resp)):
                    with urlopen(Request(url, headers=headers, data=json.dumps({'audio_b64': good_wav_b64}).encode()), timeout=4) as r:
                        data = json.load(r)
                        self.assertEqual(data['text'], '帮我查一下明天的天气。')
            finally:
                server.shutdown()
                worker.join()
