"""Exchange an audio-only WebRTC offer and speech-to-text transcription using Windows host credentials."""
import base64
import http.client
import io
import json
import os
from pathlib import Path
import re
import threading
import time
import uuid
import wave

from configuration import protect
from machine import atomic_write

MODEL = 'qwen3.8-omni-flash-realtime'
REGIONS = ('cn-beijing', 'ap-southeast-1')
VOICES = (
    ('Tina', 'Tina · 温柔自然女声'),
    ('Chelsie', 'Chelsie · 活力甜美女声'),
    ('Cherry', 'Cherry · 清甜元气女声'),
    ('Serena', 'Serena · 知性温和女声'),
    ('Ethan', 'Ethan · 阳光清爽少年'),
    ('Dylan', 'Dylan · 沉稳温暖男声'),
)
VOICE_IDS = {vid for vid, _ in VOICES}
LABEL = r'[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?'
HOST = re.compile(rf'({LABEL})\.(cn-beijing|ap-southeast-1)\.maas\.aliyuncs\.com')


class VoiceError(ValueError):
    pass


class VoiceService:
    def __init__(self, data):
        self.data = Path(data)
        self.path = self.data / 'credentials' / 'bailian-voice.dpapi'
        self.prefs_path = self.data / 'voice-prefs.json'
        self.lock = threading.Lock()

    def _read_prefs(self):
        defaults = {'voice_name': 'Tina', 'ptt_mode': False}
        if not self.prefs_path.exists():
            return defaults
        try:
            raw = json.loads(self.prefs_path.read_text(encoding='utf-8'))
            if not isinstance(raw, dict):
                return defaults
            vname = raw.get('voice_name', 'Tina')
            return {
                'voice_name': vname if vname in VOICE_IDS else 'Tina',
                'ptt_mode': bool(raw.get('ptt_mode', False)),
            }
        except (OSError, ValueError):
            return defaults

    def _save_prefs(self, voice_name, ptt_mode):
        self.prefs_path.parent.mkdir(exist_ok=True, parents=True)
        atomic_write(self.prefs_path, json.dumps({'voice_name': voice_name, 'ptt_mode': bool(ptt_mode)}, ensure_ascii=False), True)

    def _read(self):
        if not self.path.exists():
            return {'workspace':'', 'region':REGIONS[0], 'key':''}
        try:
            return json.loads(protect(base64.b64decode(self.path.read_bytes()), decrypt=True))
        except (ValueError, OSError):
            raise VoiceError('Windows 无法解锁语音密钥，请在电脑上重新配置。') from None

    def _public(self, config, prefs=None):
        p = self._read_prefs() if prefs is None else prefs
        return {'workspace':config['workspace'], 'region':config['region'], 'has_key':bool(config['key']),
                'ready':bool(config['workspace'] and config['key']), 'model':MODEL,
                'voice_name':p['voice_name'], 'ptt_mode':bool(p['ptt_mode']),
                'voices':[{'id':vid, 'label':lbl} for vid, lbl in VOICES]}

    def settings(self):
        return self._public(self._read())

    def configure(self, values):
        if not isinstance(values,dict):
            raise VoiceError('语音配置格式无效。')
        with self.lock:
            prefs = self._read_prefs()
            voice_name = values.get('voice_name', prefs['voice_name'])
            if not isinstance(voice_name, str) or voice_name not in VOICE_IDS:
                voice_name = prefs['voice_name']
            ptt_mode = bool(values['ptt_mode']) if 'ptt_mode' in values else prefs['ptt_mode']
            self._save_prefs(voice_name, ptt_mode)
            new_prefs = {'voice_name': voice_name, 'ptt_mode': ptt_mode}

            # 如果仅调整音色/按住说话偏好且未提交密钥相关字段，直接保存偏好并返回
            if not any(k in values for k in ('workspace', 'region', 'key')):
                return self._public(self._read(), new_prefs)

            config = self._read()
            region = values.get('region',config['region'])
            workspace = values.get('workspace',config['workspace'])
            if not isinstance(workspace,str) or region not in REGIONS:
                raise VoiceError('请检查业务空间 ID 和地域。')
            workspace = workspace.strip().lower().removeprefix('https://').rstrip('/')
            host = HOST.fullmatch(workspace)
            if host:
                workspace,region = host.groups()
            if workspace and not re.fullmatch(LABEL,workspace):
                raise VoiceError('请填写业务空间 ID，或粘贴百炼控制台的 API Host。')
            key = values.get('key') or config['key']
            if not isinstance(key,str) or not re.fullmatch(r'[A-Za-z0-9_.-]{8,2048}',key):
                raise VoiceError('请输入有效的百炼 API Key。')
            config = {'workspace':workspace, 'region':region, 'key':key}
            self.path.parent.mkdir(exist_ok=True, parents=True)
            encrypted = protect(json.dumps(config).encode('utf8'))
            atomic_write(self.path,base64.b64encode(encrypted).decode('ascii'),True)
            return self._public(config, new_prefs)

    def offer(self, values):
        config = self._read()
        if not config['workspace'] or not config['key']:
            raise VoiceError('请先在电脑的语音搭子里配置百炼。')
        offer = values.get('sdp') if isinstance(values,dict) else None
        if (not isinstance(offer,str) or len(offer)>45000 or not offer.isascii() or not offer.startswith('v=0')
                or not re.search(r'^m=audio ',offer,re.M) or not re.search(r'^m=application ',offer,re.M)
                or re.search(r'^m=(?!audio |application )',offer,re.M)):
            raise VoiceError('未收到有效的语音连接请求。')
        host = f"{config['workspace']}.{config['region']}.maas.aliyuncs.com"
        if not HOST.fullmatch(host):
            raise VoiceError('百炼业务空间地址无效。')
        connection = http.client.HTTPSConnection(host,timeout=12)
        try:
            connection.request('POST',f'/api/v1/webrtc/realtime?model={MODEL}',offer.encode('ascii'),
                               {'Authorization':'Bearer '+config['key'],'Content-Type':'application/sdp'})
            response = connection.getresponse()
            raw = response.read(65537)
            if response.status != 200:
                reasons = {400:'请检查业务空间、模型权限及连接参数。',401:'请核对 API Key、业务空间和地域。',
                           403:'请核对业务空间、模型权限与账号状态。',404:'请核对控制台的 API Host 和模型可用地域。',
                           429:'请求已限流，请检查额度或稍后再试。'}
                raise VoiceError(f'百炼返回 HTTP {response.status}。'+reasons.get(response.status,'请检查百炼服务状态。'))
            if len(raw)>65536 or not raw.startswith(b'v=0') or b'm=audio ' not in raw:
                raise VoiceError('百炼未返回可用的语音连接信息，请核对控制台的 API Host。')
            return {'sdp':raw.decode('ascii')}
        except (OSError,http.client.HTTPException) as exc:
            raise VoiceError('电脑未能连上百炼语音网关，请核对业务空间 API Host 和网络。') from exc
        finally:
            connection.close()

    @staticmethod
    def _post_json(host, path, headers, body, timeout=22):
        conn = http.client.HTTPSConnection(host, 443, timeout=timeout)
        try:
            conn.request('POST', path, json.dumps(body, ensure_ascii=False).encode('utf-8'), headers)
            resp = conn.getresponse()
            raw = resp.read(262_144)
            return resp.status, raw
        finally:
            conn.close()

    @staticmethod
    def _post_openai_whisper(api_key, wav_bytes, model='gpt-4o-mini-transcribe', language='zh'):
        boundary = '----StarryVoiceBoundary' + uuid.uuid4().hex
        parts = []
        for field, value in (('model', model), ('language', language or 'zh')):
            parts.append(
                f'--{boundary}\r\nContent-Disposition: form-data; name="{field}"\r\n\r\n{value}\r\n'.encode('utf-8')
            )
        parts.append(
            f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="speech.wav"\r\n'
            f'Content-Type: audio/wav\r\n\r\n'.encode('utf-8')
        )
        parts.append(wav_bytes)
        parts.append(f'\r\n--{boundary}--\r\n'.encode('utf-8'))
        payload = b''.join(parts)
        conn = http.client.HTTPSConnection('api.openai.com', 443, timeout=24)
        try:
            conn.request(
                'POST',
                '/v1/audio/transcriptions',
                payload,
                {
                    'Authorization': 'Bearer ' + api_key,
                    'Content-Type': f'multipart/form-data; boundary={boundary}',
                },
            )
            resp = conn.getresponse()
            raw = resp.read(262_144)
            return resp.status, raw
        finally:
            conn.close()

    @staticmethod
    def _extract_chat_text(raw_bytes):
        data = json.loads(raw_bytes.decode('utf-8', errors='replace'))
        choices = data.get('choices') or []
        if not choices or not isinstance(choices[0], dict):
            return '', ''
        msg = choices[0].get('message') or {}
        content = msg.get('content')
        if isinstance(content, list):
            text = ''.join(str(part.get('text', '')) for part in content if isinstance(part, dict))
        else:
            text = str(content or '')
        lang = ''
        for ann in msg.get('annotations') or ():
            if isinstance(ann, dict) and ann.get('language'):
                lang = str(ann['language'])
                break
        return text.strip(), lang

    def _transcribe_bailian(self, api_key, wav_b64, workspace='', region='cn-beijing'):
        headers = {'Authorization': 'Bearer ' + api_key, 'Content-Type': 'application/json'}
        body = {
            'model': 'qwen3-asr-flash',
            'messages': [{
                'role': 'user',
                'content': [{
                    'type': 'input_audio',
                    'input_audio': {'data': f'data:audio/wav;base64,{wav_b64}'},
                }],
            }],
            'extra_body': {'asr_options': {'enable_itn': True}},
        }
        hosts = []
        if workspace and region in REGIONS:
            ws_host = f'{workspace}.{region}.maas.aliyuncs.com'
            if HOST.fullmatch(ws_host):
                hosts.append(ws_host)
        hosts.append('dashscope.aliyuncs.com')
        last_err = ''
        for host in hosts:
            try:
                status, raw = self._post_json(host, '/compatible-mode/v1/chat/completions', headers, body, timeout=22)
                if status == 200:
                    text, lang = self._extract_chat_text(raw)
                    return text, '百炼 Qwen3-ASR', lang
                last_err = f'HTTP {status}'
            except (OSError, http.client.HTTPException, ValueError) as exc:
                last_err = str(exc)
        raise VoiceError(f'百炼语音识别暂不可用（{last_err or "连接失败"}）。')

    def _transcribe_multimodal_chat(self, host, path, api_key, model, wav_b64, extra_headers=None, engine_label=''):
        headers = {'Authorization': 'Bearer ' + api_key, 'Content-Type': 'application/json'}
        if extra_headers:
            headers.update(extra_headers)
        body = {
            'model': model,
            'messages': [{
                'role': 'user',
                'content': [
                    {
                        'type': 'text',
                        'text': '请将这段音频精准转写为带标点的自然文字（保持原语言，支持中英混说）。只输出转写文本本身，不要添加解释或引号；如果无人声或听不清请只输出空字符串。',
                    },
                    {'type': 'input_audio', 'input_audio': {'data': wav_b64, 'format': 'wav'}},
                ],
            }],
            'max_tokens': 512,
        }
        status, raw = self._post_json(host, path, headers, body, timeout=24)
        if status != 200:
            raise VoiceError(f'{engine_label or model} 返回 HTTP {status}。')
        text, lang = self._extract_chat_text(raw)
        if text in ('""', "''", '空', '（空）', '(空)', '[静音]', '静音'):
            text = ''
        return text, engine_label or model, lang

    def transcribe(self, values, connections=None):
        """将客户端录制的 WAV 音频转为带标点文本（首选百炼 qwen3-asr-flash，自动级联 OpenCode / Gemini / OpenAI）。"""
        if not isinstance(values, dict) or not isinstance(values.get('audio_b64'), str):
            raise VoiceError('未收到有效的录音数据。')
        raw_b64 = values['audio_b64'].strip()
        if raw_b64.startswith('data:') and ',' in raw_b64:
            raw_b64 = raw_b64.split(',', 1)[1].strip()
        if not raw_b64 or len(raw_b64) > 11_000_000:
            raise VoiceError('录音数据为空或超过长度上限（单次最多约 60 秒）。')
        try:
            wav_bytes = base64.b64decode(raw_b64, validate=True)
        except ValueError as exc:
            raise VoiceError('录音编码格式无效，请重试。') from exc
        if len(wav_bytes) < 44 or len(wav_bytes) > 8_000_000 or wav_bytes[:4] != b'RIFF' or wav_bytes[8:12] != b'WAVE':
            raise VoiceError('仅支持标准 WAV 音频格式进行语音输入。')
        try:
            with wave.open(io.BytesIO(wav_bytes), 'rb') as wf:
                rate = wf.getframerate() or 16000
                frames = wf.getnframes()
                duration_sec = frames / float(rate)
        except (wave.Error, ZeroDivisionError) as exc:
            raise VoiceError('音频文件头损坏，无法解析。') from exc
        if duration_sec < 0.2:
            raise VoiceError('说话时间太短了，请多说半秒再松开。')
        if duration_sec > 95.0:
            raise VoiceError('单段语音不能超过 90 秒，请分段录入。')

        clean_b64 = base64.b64encode(wav_bytes).decode('ascii')
        started = time.monotonic()
        errors = []

        # 1. 首选：百炼语音密钥或角色里已存的百炼 API Key -> qwen3-asr-flash
        b_cfg = {'workspace': '', 'region': REGIONS[0], 'key': ''}
        try:
            b_cfg = self._read()
        except VoiceError:
            pass
        bailian_key = b_cfg.get('key') or ''
        if not bailian_key and connections:
            try:
                bailian_key = connections.read_key_for('openai', 'https://dashscope.aliyuncs.com/compatible-mode/v1') or ''
            except OSError:
                bailian_key = ''
        if not bailian_key:
            bailian_key = os.environ.get('DASHSCOPE_API_KEY', '').strip()
        if bailian_key:
            try:
                text, engine, lang = self._transcribe_bailian(
                    bailian_key, clean_b64, workspace=b_cfg.get('workspace', ''), region=b_cfg.get('region', REGIONS[0])
                )
                return {
                    'text': text,
                    'engine': engine,
                    'language': lang or 'zh',
                    'audio_sec': round(duration_sec, 2),
                    'duration_ms': int((time.monotonic() - started) * 1000),
                }
            except VoiceError as exc:
                errors.append(str(exc))

        # 2. 备用：已配置 OpenCode Go 订阅 -> gemini-4-argon 多模态听写
        opencode_key = ''
        if connections:
            try:
                opencode_key = connections.read_key_for('opencode', 'https://opencode.ai/inference/go/openai/v1') or ''
            except OSError:
                opencode_key = ''
        if not opencode_key:
            opencode_key = os.environ.get('OPENCODE_API_KEY', '').strip()
        if opencode_key:
            try:
                text, engine, lang = self._transcribe_multimodal_chat(
                    'opencode.ai',
                    '/inference/go/openai/v1/chat/completions',
                    opencode_key,
                    'gemini-4-argon',
                    clean_b64,
                    extra_headers={'User-Agent': 'AgyWorkbench/0.7', 'x-opencode-session': 'starry-voice-input'},
                    engine_label='OpenCode Gemini-ASR',
                )
                return {
                    'text': text,
                    'engine': engine,
                    'language': lang or 'zh',
                    'audio_sec': round(duration_sec, 2),
                    'duration_ms': int((time.monotonic() - started) * 1000),
                }
            except (VoiceError, OSError, http.client.HTTPException, ValueError) as exc:
                errors.append(str(exc))

        # 3. 备用：Google Gemini 官方 API Key -> gemini-2.5-flash 多模态听写
        gemini_key = ''
        if connections:
            try:
                gemini_key = connections.read_key_for('openai', 'https://generativelanguage.googleapis.com/v1beta/openai') or ''
            except OSError:
                gemini_key = ''
        if not gemini_key:
            gemini_key = os.environ.get('GEMINI_API_KEY', '').strip()
        if gemini_key:
            try:
                text, engine, lang = self._transcribe_multimodal_chat(
                    'generativelanguage.googleapis.com',
                    '/v1beta/openai/chat/completions',
                    gemini_key,
                    'gemini-2.5-flash',
                    clean_b64,
                    engine_label='Gemini 2.5 Flash',
                )
                return {
                    'text': text,
                    'engine': engine,
                    'language': lang or 'zh',
                    'audio_sec': round(duration_sec, 2),
                    'duration_ms': int((time.monotonic() - started) * 1000),
                }
            except (VoiceError, OSError, http.client.HTTPException, ValueError) as exc:
                errors.append(str(exc))

        # 4. 备用：OpenAI 官方 API Key -> gpt-4o-mini-transcribe / whisper-1
        openai_key = ''
        if connections:
            try:
                openai_key = connections.read_key_for('openai', 'https://api.openai.com/v1') or ''
            except OSError:
                openai_key = ''
        if not openai_key:
            openai_key = os.environ.get('OPENAI_API_KEY', '').strip()
        if openai_key:
            for mdl in ('gpt-4o-mini-transcribe', 'whisper-1'):
                try:
                    status, raw = self._post_openai_whisper(openai_key, wav_bytes, model=mdl, language=str(values.get('lang') or 'zh'))
                    if status == 200:
                        data = json.loads(raw.decode('utf-8', errors='replace'))
                        text = str(data.get('text') or '').strip()
                        return {
                            'text': text,
                            'engine': f'OpenAI {mdl}',
                            'language': str(values.get('lang') or 'zh'),
                            'audio_sec': round(duration_sec, 2),
                            'duration_ms': int((time.monotonic() - started) * 1000),
                        }
                    errors.append(f'OpenAI {mdl} HTTP {status}')
                except (OSError, http.client.HTTPException, ValueError) as exc:
                    errors.append(str(exc))

        if errors:
            raise VoiceError('语音转文字失败：' + '；'.join(errors[:2]))
        raise VoiceError('尚未配置语音识别密钥：请在右上角「打电话 → 设置百炼」或配置官方 API（百炼 / OpenCode / Gemini / OpenAI）后即可语音输入，也可直接按 Win+H 唤起系统听写。')
