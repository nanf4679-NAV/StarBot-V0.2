"""Exchange an audio-only WebRTC offer, speech-to-text transcription, and streaming TTS synthesis."""
import asyncio
import base64
from contextlib import nullcontext
import http.client
import io
import json
import os
from pathlib import Path
import re
import threading
import time
from urllib.parse import urlsplit
import uuid
import wave

from configuration import protect
from machine import atomic_write

try:
    import edge_tts as _edge_tts_mod  # 可选：免费微软神经网络语音兜底
except ImportError:
    _edge_tts_mod = None

MODEL = 'qwen3.8-omni-flash-realtime'
REGIONS = ('cn-beijing', 'ap-southeast-1')
ENGINE_MODES = ('native_agent', 'omni_realtime')
VOICES = (
    ('Tina', 'Tina · 温柔自然女声'),
    ('Chelsie', 'Chelsie · 活力甜美女声'),
    ('Cherry', 'Cherry · 清甜元气女声'),
    ('Serena', 'Serena · 知性温和女声'),
    ('Ethan', 'Ethan · 阳光清爽少年'),
    ('Dylan', 'Dylan · 沉稳温暖男声'),
)
VOICE_IDS = {vid for vid, _ in VOICES}

# 各 TTS 引擎音色映射（百炼 Qwen3-TTS / OpenAI TTS / 微软 Edge 神经语音）
QWEN_TTS_VOICE_MAP = {
    'Tina': 'Serena',
    'Chelsie': 'Chelsie',
    'Cherry': 'Cherry',
    'Serena': 'Serena',
    'Ethan': 'Ethan',
    'Dylan': 'Dylan',
}
OPENAI_TTS_VOICE_MAP = {
    'Tina': 'nova',
    'Chelsie': 'shimmer',
    'Cherry': 'coral',
    'Serena': 'sage',
    'Ethan': 'echo',
    'Dylan': 'onyx',
}
EDGE_TTS_VOICE_MAP = {
    'Tina': 'zh-CN-XiaoxiaoNeural',
    'Chelsie': 'zh-CN-XiaoyiNeural',
    'Cherry': 'zh-CN-XiaoxiaoNeural',
    'Serena': 'zh-CN-XiaochenNeural',
    'Ethan': 'zh-CN-YunxiNeural',
    'Dylan': 'zh-CN-YunjianNeural',
}

LABEL = r'[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?'
HOST = re.compile(rf'({LABEL})\.(cn-beijing|ap-southeast-1)\.maas\.aliyuncs\.com')


def strip_markdown_for_speech(text: str) -> str:
    """将模型回复清洗为自然口语朗读文本：跳过代码块/URL/表格线/Markdown 符号，避免念出乱码。"""
    if not isinstance(text, str) or not text.strip():
        return ''
    s = text.replace('\r\n', '\n').replace('\r', '\n')
    # 思考标签若残留直接剔除
    s = re.sub(r'<think>[\s\S]*?</think>', '', s, flags=re.IGNORECASE)
    # 围栏代码块替换为简短口语提示（若包含较长代码）
    def _fence_sub(m):
        code_body = (m.group(1) or '').strip()
        return '，相关代码已贴在对话里，' if len(code_body) >= 24 else ' '
    s = re.sub(r'```[^\n]*\n([\s\S]*?)```', _fence_sub, s)
    s = re.sub(r'```[\s\S]*?```', ' ', s)
    # Markdown 图片与链接：保留可读文字，去掉 URL
    s = re.sub(r'!\[([^\]]*)\]\([^)]+\)', lambda m: f'，图片{m.group(1)}，' if m.group(1).strip() else '，图片已发在对话里，', s)
    s = re.sub(r'\[([^\]]+)\]\((https?://[^)]+|file://[^)]+)\)', r'\1', s)
    # 裸 URL 替换为简短提示或省略
    s = re.sub(r'https?://[^\s)\]>]+', '', s)
    # 表格分隔行与边框竖线
    s = re.sub(r'^\s*\|?[\s:|-]+\|[\s:|-]*$', '', s, flags=re.MULTILINE)
    s = re.sub(r'\|', '，', s)
    # 标题井号、引用符、无序列表前缀
    s = re.sub(r'^\s{0,3}#{1,6}\s+', '', s, flags=re.MULTILINE)
    s = re.sub(r'^\s*>\s?', '', s, flags=re.MULTILINE)
    s = re.sub(r'^\s*[-*+]\s+', '', s, flags=re.MULTILINE)
    # 粗体/斜体/删除线/行内反引号
    s = re.sub(r'(\*\*|__|~~)(.*?)\1', r'\2', s)
    s = re.sub(r'`([^`]+)`', r'\1', s)
    s = re.sub(r'[*_~#]+', '', s)
    # 水平分隔线
    s = re.sub(r'^\s*[-=]{3,}\s*$', '', s, flags=re.MULTILINE)
    # 压缩多余标点与空白
    s = re.sub(r'\n+', '。', s)
    s = re.sub(r'[，,]{2,}', '，', s)
    s = re.sub(r'[。\.]{2,}', '。', s)
    s = re.sub(r'^[，,。\.；;：:\s]+', '', s)
    s = re.sub(r'\s{2,}', ' ', s).strip()
    return s


def _normalize_http_base(url: str) -> str:
    raw = str(url or '').strip().rstrip('/')
    if not raw:
        return ''
    parsed = urlsplit(raw)
    if parsed.scheme not in ('http', 'https') or not parsed.netloc:
        raise VoiceError('自定义语音服务地址需以 http:// 或 https:// 开头。')
    return raw


def _wrap_pcm16_as_wav(pcm_bytes: bytes, sample_rate: int = 24000, channels: int = 1) -> bytes:
    """将裸 PCM16（或带流式占位 RIFF 头的 PCM16）重新封装为标准精确长度 WAV。"""
    raw = pcm_bytes
    if len(raw) >= 44 and raw[:4] == b'RIFF' and raw[8:12] == b'WAVE':
        # 寻找 data 子块起点（通常在偏移 36）
        idx = raw.find(b'data', 12, min(len(raw), 128))
        if idx >= 12 and idx + 8 <= len(raw):
            raw = raw[idx + 8:]
        else:
            raw = raw[44:]
    # 对齐偶数采样字节
    if len(raw) % 2 == 1:
        raw = raw[:-1]
    buf = io.BytesIO()
    with wave.open(buf, 'wb') as wf:
        wf.setnchannels(channels)
        wf.setsampwidth(2)
        wf.setframerate(sample_rate)
        wf.writeframes(raw)
    return buf.getvalue()


class VoiceError(ValueError):
    pass


FAST_LLM_MODES = ('auto', 'custom')
FAST_LLM_PROVIDERS = ('opencode', 'openai', 'grok', 'ollama', 'lmstudio')
FAST_LLM_DEFAULT_ENDPOINTS = {
    'opencode': 'https://opencode.ai/inference/go/openai/v1',
    'openai': 'https://api.openai.com/v1',
    'grok': 'https://api.x.ai/v1',
    'ollama': 'http://127.0.0.1:11434/v1',
    'lmstudio': 'http://127.0.0.1:1234/v1',
}


class VoiceService:
    def __init__(self, data):
        self.data = Path(data)
        self.path = self.data / 'credentials' / 'bailian-voice.dpapi'
        self.custom_keys_path = self.data / 'credentials' / 'voice-custom.dpapi'
        self.prefs_path = self.data / 'voice-prefs.json'
        self.lock = threading.Lock()

    def _read_prefs(self):
        defaults = {
            'voice_name': 'Tina',
            'ptt_mode': False,
            'engine_mode': 'native_agent',
            'custom_stt_url': '',
            'custom_stt_model': 'whisper-1',
            'custom_tts_url': '',
            'custom_tts_model': 'kokoro',
            'custom_tts_voice': 'zf_xiaoxiao',
            'fast_llm_enabled': True,
            'fast_llm_mode': 'auto',
            'fast_llm_provider': 'opencode',
            'fast_llm_endpoint': '',
            'fast_llm_model': '',
        }
        if not self.prefs_path.exists():
            return defaults
        try:
            raw = json.loads(self.prefs_path.read_text(encoding='utf-8'))
            if not isinstance(raw, dict):
                return defaults
            vname = raw.get('voice_name', 'Tina')
            emode = raw.get('engine_mode', 'native_agent')
            fmode = raw.get('fast_llm_mode', 'auto')
            fprov = str(raw.get('fast_llm_provider') or 'opencode').strip().lower()
            return {
                'voice_name': vname if vname in VOICE_IDS else 'Tina',
                'ptt_mode': bool(raw.get('ptt_mode', False)),
                'engine_mode': emode if emode in ENGINE_MODES else 'native_agent',
                'custom_stt_url': str(raw.get('custom_stt_url') or '').strip(),
                'custom_stt_model': str(raw.get('custom_stt_model') or 'whisper-1').strip() or 'whisper-1',
                'custom_tts_url': str(raw.get('custom_tts_url') or '').strip(),
                'custom_tts_model': str(raw.get('custom_tts_model') or 'kokoro').strip() or 'kokoro',
                'custom_tts_voice': str(raw.get('custom_tts_voice') or 'zf_xiaoxiao').strip() or 'zf_xiaoxiao',
                'fast_llm_enabled': bool(raw.get('fast_llm_enabled', True)),
                'fast_llm_mode': fmode if fmode in FAST_LLM_MODES else 'auto',
                'fast_llm_provider': fprov if fprov in FAST_LLM_PROVIDERS else 'opencode',
                'fast_llm_endpoint': str(raw.get('fast_llm_endpoint') or '').strip(),
                'fast_llm_model': str(raw.get('fast_llm_model') or '').strip(),
            }
        except (OSError, ValueError):
            return defaults

    def _save_prefs(self, prefs):
        self.prefs_path.parent.mkdir(exist_ok=True, parents=True)
        atomic_write(self.prefs_path, json.dumps(prefs, ensure_ascii=False), True)

    def _read_custom_keys(self):
        if not self.custom_keys_path.exists():
            return {'stt_key': '', 'tts_key': '', 'fast_llm_key': ''}
        try:
            raw = json.loads(protect(base64.b64decode(self.custom_keys_path.read_bytes()), decrypt=True))
            if isinstance(raw, dict):
                return {
                    'stt_key': str(raw.get('stt_key') or ''),
                    'tts_key': str(raw.get('tts_key') or ''),
                    'fast_llm_key': str(raw.get('fast_llm_key') or ''),
                }
        except (ValueError, OSError):
            pass
        return {'stt_key': '', 'tts_key': '', 'fast_llm_key': ''}

    def _save_custom_keys(self, stt_key, tts_key, fast_llm_key=''):
        self.custom_keys_path.parent.mkdir(exist_ok=True, parents=True)
        encrypted = protect(json.dumps({
            'stt_key': stt_key,
            'tts_key': tts_key,
            'fast_llm_key': fast_llm_key,
        }).encode('utf-8'))
        atomic_write(self.custom_keys_path, base64.b64encode(encrypted).decode('ascii'), True)

    def _read(self):
        if not self.path.exists():
            return {'workspace': '', 'region': REGIONS[0], 'key': ''}
        try:
            return json.loads(protect(base64.b64decode(self.path.read_bytes()), decrypt=True))
        except (ValueError, OSError):
            raise VoiceError('Windows 无法解锁语音密钥，请在电脑上重新配置。') from None

    def _resolve_provider_keys(self, connections=None):
        """按安全级联解析各语音相关密钥（仅内部使用，绝不对外回显）。"""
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

        opencode_key = ''
        if connections:
            try:
                opencode_key = connections.read_key_for('opencode', 'https://opencode.ai/inference/go/openai/v1') or ''
            except OSError:
                opencode_key = ''
        if not opencode_key:
            opencode_key = os.environ.get('OPENCODE_API_KEY', '').strip()

        gemini_key = ''
        if connections:
            try:
                gemini_key = connections.read_key_for('openai', 'https://generativelanguage.googleapis.com/v1beta/openai') or ''
            except OSError:
                gemini_key = ''
        if not gemini_key:
            gemini_key = os.environ.get('GEMINI_API_KEY', '').strip()

        openai_key = ''
        if connections:
            try:
                openai_key = connections.read_key_for('openai', 'https://api.openai.com/v1') or ''
            except OSError:
                openai_key = ''
        if not openai_key:
            openai_key = os.environ.get('OPENAI_API_KEY', '').strip()

        return {
            'bailian_workspace': b_cfg.get('workspace', ''),
            'bailian_region': b_cfg.get('region', REGIONS[0]),
            'bailian_key': bailian_key,
            'opencode_key': opencode_key,
            'gemini_key': gemini_key,
            'openai_key': openai_key,
        }

    def _resolve_fast_llm(self, prefs=None, connections=None, workbench=None, role_id=''):
        """解析前置极速快答语言模型（自定义配置 → 子智能体高速池 → 已导入轻量快模型 → 当前角色端点）。"""
        p = self._read_prefs() if prefs is None else prefs
        if not p.get('fast_llm_enabled', True):
            return None

        ck = self._read_custom_keys()
        keys = self._resolve_provider_keys(connections)

        def _is_local_url(url_str: str) -> bool:
            try:
                host = (urlsplit(url_str).hostname or '').lower()
                return host in ('127.0.0.1', 'localhost', '::1')
            except ValueError:
                return False

        def _read_conn_key(prov: str, endpoint: str) -> str:
            if connections is not None:
                try:
                    k = connections.read_key_for(prov, endpoint) or ''
                    if k:
                        return k
                except OSError:
                    pass
            if prov == 'opencode':
                return keys.get('opencode_key') or ''
            low_ep = (endpoint or '').lower()
            if 'dashscope.aliyuncs.com' in low_ep:
                return keys.get('bailian_key') or ''
            if 'generativelanguage.googleapis.com' in low_ep:
                return keys.get('gemini_key') or ''
            if 'api.openai.com' in low_ep:
                return keys.get('openai_key') or ''
            if 'api.deepseek.com' in low_ep:
                return os.environ.get('DEEPSEEK_API_KEY', '').strip()
            if 'api.x.ai' in low_ep or prov == 'grok':
                return os.environ.get('XAI_API_KEY', '').strip()
            return ''

        # 1) 用户自定义前置快答模型
        if p.get('fast_llm_mode') == 'custom' and p.get('fast_llm_model'):
            prov = p.get('fast_llm_provider') or 'openai'
            endpoint = (p.get('fast_llm_endpoint') or FAST_LLM_DEFAULT_ENDPOINTS.get(prov) or 'https://api.openai.com/v1').rstrip('/')
            model = p['fast_llm_model'].strip()
            api_key = ck.get('fast_llm_key') or _read_conn_key(prov, endpoint)
            if api_key or prov in ('ollama', 'lmstudio') or _is_local_url(endpoint):
                return {
                    'provider': prov,
                    'endpoint': endpoint,
                    'model': model,
                    'api_key': api_key or 'local',
                    'source': 'custom',
                    'label': model,
                }

        # 2) 自动优先：复用子智能体高速模型池（如 deepseek-v4.1-flash）
        if workbench is not None and getattr(workbench, 'subagent_store', None) is not None:
            try:
                sub_cfg = workbench.subagent_store.read() or {}
                s_prov = str(sub_cfg.get('provider') or '').strip().lower()
                s_ep = str(sub_cfg.get('endpoint') or FAST_LLM_DEFAULT_ENDPOINTS.get(s_prov) or '').strip().rstrip('/')
                s_mdl = str(sub_cfg.get('model') or '').strip()
                if s_prov in ('opencode', 'openai', 'grok', 'ollama', 'lmstudio') and s_mdl and s_ep:
                    s_key = _read_conn_key(s_prov, s_ep)
                    if s_key or s_prov in ('ollama', 'lmstudio') or _is_local_url(s_ep):
                        return {
                            'provider': s_prov,
                            'endpoint': s_ep,
                            'model': s_mdl,
                            'api_key': s_key or 'local',
                            'source': 'subagent',
                            'label': s_mdl,
                        }
            except Exception:
                pass

        # 3) 自动遍历已导入的最快非思考模型
        fast_presets = (
            ('opencode', 'https://opencode.ai/inference/go/openai/v1', 'deepseek-v4.1-flash'),
            ('openai', 'https://dashscope.aliyuncs.com/compatible-mode/v1', 'qwen-turbo'),
            ('openai', 'https://generativelanguage.googleapis.com/v1beta/openai', 'gemini-2.5-flash'),
            ('openai', 'https://api.deepseek.com/v1', 'deepseek-chat'),
            ('openai', 'https://api.siliconflow.cn/v1', 'Qwen/Qwen2.5-7B-Instruct'),
            ('openai', 'https://open.bigmodel.cn/api/paas/v4', 'glm-4-flash'),
            ('openai', 'https://api.moonshot.cn/v1', 'moonshot-v1-8k'),
            ('openai', 'https://api.openai.com/v1', 'gpt-4o-mini'),
            ('grok', 'https://api.x.ai/v1', 'grok-3-mini'),
        )
        for prov, ep, mdl in fast_presets:
            k = _read_conn_key(prov, ep)
            if k:
                return {
                    'provider': prov,
                    'endpoint': ep,
                    'model': mdl,
                    'api_key': k,
                    'source': 'auto',
                    'label': mdl,
                }

        # 4) 兜底：若只配置了某个自定义兼容角色（如火山豆包/自建反代），复用该角色接口关闭思考参数快答
        if workbench is not None and getattr(workbench, 'roles', None):
            role_candidates = []
            if role_id and role_id in workbench.roles:
                role_candidates.append(workbench.roles[role_id])
            for r in workbench.roles.values():
                if r not in role_candidates:
                    role_candidates.append(r)
            for r in role_candidates:
                r_prov = str(getattr(r, 'provider', '') or '').strip().lower()
                r_ep = str(getattr(r, 'endpoint', '') or FAST_LLM_DEFAULT_ENDPOINTS.get(r_prov) or '').strip().rstrip('/')
                r_mdl = str(getattr(r, 'model', '') or '').strip()
                if r_prov in ('openai', 'opencode', 'grok', 'ollama', 'lmstudio') and r_ep and r_mdl:
                    k = _read_conn_key(r_prov, r_ep)
                    if k or r_prov in ('ollama', 'lmstudio') or _is_local_url(r_ep):
                        return {
                            'provider': r_prov,
                            'endpoint': r_ep,
                            'model': r_mdl,
                            'api_key': k or 'local',
                            'source': 'role_fallback',
                            'label': r_mdl,
                        }
        return None

    def _public(self, config, prefs=None, connections=None, workbench=None):
        p = self._read_prefs() if prefs is None else prefs
        ck = self._read_custom_keys()
        keys = self._resolve_provider_keys(connections)
        omni_ready = bool(config['workspace'] and config['key'])
        stt_engine = (
            '自定义开源 STT' if p['custom_stt_url']
            else '百炼 Qwen3-ASR' if keys['bailian_key']
            else 'OpenCode Gemini-ASR' if keys['opencode_key']
            else 'Gemini 2.5 Flash' if keys['gemini_key']
            else 'OpenAI Whisper' if keys['openai_key']
            else ''
        )
        tts_engine = (
            '自定义开源 TTS' if p['custom_tts_url']
            else '百炼 Qwen3-TTS' if keys['bailian_key']
            else 'OpenAI TTS' if keys['openai_key']
            else '微软 Edge 神经语音' if _edge_tts_mod is not None
            else 'Windows 本机语音'
        )
        native_ready = bool(stt_engine)
        fast_resolved = self._resolve_fast_llm(p, connections=connections, workbench=workbench)
        return {
            'workspace': config['workspace'],
            'region': config['region'],
            'has_key': bool(config['key']),
            'ready': omni_ready,
            'omni_ready': omni_ready,
            'native_ready': native_ready,
            'engine_mode': p['engine_mode'],
            'stt_engine': stt_engine,
            'tts_engine': tts_engine,
            'model': MODEL,
            'voice_name': p['voice_name'],
            'ptt_mode': bool(p['ptt_mode']),
            'custom_stt_url': p['custom_stt_url'],
            'custom_stt_model': p['custom_stt_model'],
            'has_custom_stt_key': bool(ck['stt_key']),
            'custom_tts_url': p['custom_tts_url'],
            'custom_tts_model': p['custom_tts_model'],
            'custom_tts_voice': p['custom_tts_voice'],
            'has_custom_tts_key': bool(ck['tts_key']),
            'fast_llm_enabled': bool(p.get('fast_llm_enabled', True)),
            'fast_llm_mode': p.get('fast_llm_mode', 'auto'),
            'fast_llm_provider': p.get('fast_llm_provider', 'opencode'),
            'fast_llm_endpoint': p.get('fast_llm_endpoint', ''),
            'fast_llm_model': p.get('fast_llm_model', ''),
            'has_fast_llm_key': bool(ck.get('fast_llm_key')),
            'fast_llm_ready': bool(fast_resolved),
            'fast_llm_resolved': (fast_resolved['label'] if fast_resolved else ''),
            'fast_llm_source': (fast_resolved['source'] if fast_resolved else ''),
            'voices': [{'id': vid, 'label': lbl} for vid, lbl in VOICES],
        }

    def settings(self, connections=None, workbench=None):
        return self._public(self._read(), connections=connections, workbench=workbench)

    def configure(self, values, connections=None, workbench=None):
        if not isinstance(values, dict):
            raise VoiceError('语音配置格式无效。')
        with self.lock:
            prefs = self._read_prefs()
            voice_name = values.get('voice_name', prefs['voice_name'])
            if not isinstance(voice_name, str) or voice_name not in VOICE_IDS:
                voice_name = prefs['voice_name']
            ptt_mode = bool(values['ptt_mode']) if 'ptt_mode' in values else prefs['ptt_mode']
            engine_mode = values.get('engine_mode', prefs['engine_mode'])
            if not isinstance(engine_mode, str) or engine_mode not in ENGINE_MODES:
                engine_mode = prefs['engine_mode']

            custom_stt_url = _normalize_http_base(values['custom_stt_url']) if 'custom_stt_url' in values else prefs['custom_stt_url']
            custom_stt_model = (str(values.get('custom_stt_model') or '').strip() or 'whisper-1') if 'custom_stt_model' in values else prefs['custom_stt_model']
            custom_tts_url = _normalize_http_base(values['custom_tts_url']) if 'custom_tts_url' in values else prefs['custom_tts_url']
            custom_tts_model = (str(values.get('custom_tts_model') or '').strip() or 'kokoro') if 'custom_tts_model' in values else prefs['custom_tts_model']
            custom_tts_voice = (str(values.get('custom_tts_voice') or '').strip() or 'zf_xiaoxiao') if 'custom_tts_voice' in values else prefs['custom_tts_voice']

            fast_llm_enabled = bool(values['fast_llm_enabled']) if 'fast_llm_enabled' in values else prefs['fast_llm_enabled']
            fast_llm_mode = str(values.get('fast_llm_mode', prefs['fast_llm_mode']) or 'auto').strip().lower()
            if fast_llm_mode not in FAST_LLM_MODES:
                fast_llm_mode = prefs['fast_llm_mode']
            fast_llm_provider = str(values.get('fast_llm_provider', prefs['fast_llm_provider']) or 'opencode').strip().lower()
            if fast_llm_provider not in FAST_LLM_PROVIDERS:
                fast_llm_provider = prefs['fast_llm_provider']
            fast_llm_endpoint = _normalize_http_base(values['fast_llm_endpoint']) if 'fast_llm_endpoint' in values else prefs['fast_llm_endpoint']
            fast_llm_model = str(values.get('fast_llm_model') or '').strip() if 'fast_llm_model' in values else prefs['fast_llm_model']

            new_prefs = {
                'voice_name': voice_name,
                'ptt_mode': ptt_mode,
                'engine_mode': engine_mode,
                'custom_stt_url': custom_stt_url,
                'custom_stt_model': custom_stt_model,
                'custom_tts_url': custom_tts_url,
                'custom_tts_model': custom_tts_model,
                'custom_tts_voice': custom_tts_voice,
                'fast_llm_enabled': fast_llm_enabled,
                'fast_llm_mode': fast_llm_mode,
                'fast_llm_provider': fast_llm_provider,
                'fast_llm_endpoint': fast_llm_endpoint,
                'fast_llm_model': fast_llm_model,
            }
            self._save_prefs(new_prefs)

            if any(k in values for k in ('custom_stt_key', 'custom_tts_key', 'fast_llm_key')):
                ck = self._read_custom_keys()
                stt_k = str(values.get('custom_stt_key') or '').strip() if 'custom_stt_key' in values else ck['stt_key']
                tts_k = str(values.get('custom_tts_key') or '').strip() if 'custom_tts_key' in values else ck['tts_key']
                fast_k = str(values.get('fast_llm_key') or '').strip() if 'fast_llm_key' in values else ck['fast_llm_key']
                if 'custom_stt_key' in values and not stt_k and values.get('clear_custom_stt_key'):
                    stt_k = ''
                elif 'custom_stt_key' in values and not stt_k:
                    stt_k = ck['stt_key']
                if 'custom_tts_key' in values and not tts_k and values.get('clear_custom_tts_key'):
                    tts_k = ''
                elif 'custom_tts_key' in values and not tts_k:
                    tts_k = ck['tts_key']
                if 'fast_llm_key' in values and not fast_k and values.get('clear_fast_llm_key'):
                    fast_k = ''
                elif 'fast_llm_key' in values and not fast_k:
                    fast_k = ck['fast_llm_key']
                self._save_custom_keys(stt_k, tts_k, fast_k)

            # 如果仅调整模式/音色/快答模型/开源端点且未提交百炼密钥相关字段，直接返回
            if not any(k in values for k in ('workspace', 'region', 'key')):
                return self._public(self._read(), new_prefs, connections=connections, workbench=workbench)

            config = self._read()
            region = values.get('region', config['region'])
            workspace = values.get('workspace', config['workspace'])
            if not isinstance(workspace, str) or region not in REGIONS:
                raise VoiceError('请检查业务空间 ID 和地域。')
            workspace = workspace.strip().lower().removeprefix('https://').rstrip('/')
            host = HOST.fullmatch(workspace)
            if host:
                workspace, region = host.groups()
            if workspace and not re.fullmatch(LABEL, workspace):
                raise VoiceError('请填写业务空间 ID，或粘贴百炼控制台的 API Host。')
            key = values.get('key') or config['key']
            if not isinstance(key, str) or not re.fullmatch(r'[A-Za-z0-9_.-]{8,2048}', key):
                raise VoiceError('请输入有效的百炼 API Key。')
            config = {'workspace': workspace, 'region': region, 'key': key}
            self.path.parent.mkdir(exist_ok=True, parents=True)
            encrypted = protect(json.dumps(config).encode('utf8'))
            atomic_write(self.path, base64.b64encode(encrypted).decode('ascii'), True)
            return self._public(config, new_prefs, connections=connections, workbench=workbench)

    @staticmethod
    def _open_conn(base_url: str, timeout: int = 24):
        parsed = urlsplit(base_url)
        host = parsed.hostname or ''
        port = parsed.port or (443 if parsed.scheme == 'https' else 80)
        base_path = (parsed.path or '').rstrip('/')
        if parsed.scheme == 'https':
            return http.client.HTTPSConnection(host, port, timeout=timeout), base_path
        return http.client.HTTPConnection(host, port, timeout=timeout), base_path

    @classmethod
    def _post_openai_compatible_stt(cls, base_url, api_key, wav_bytes, model='whisper-1', language='zh'):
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
        conn, base_path = cls._open_conn(base_url, timeout=24)
        path = (base_path if base_path.endswith('/audio/transcriptions') else f'{base_path}/audio/transcriptions')
        headers = {'Content-Type': f'multipart/form-data; boundary={boundary}'}
        if api_key:
            headers['Authorization'] = 'Bearer ' + api_key
        try:
            conn.request('POST', path, payload, headers)
            resp = conn.getresponse()
            raw = resp.read(262_144)
            return resp.status, raw
        finally:
            conn.close()

    @classmethod
    def _post_openai_compatible_tts(cls, base_url, api_key, text, model='tts-1', voice='nova', response_format='wav'):
        conn, base_path = cls._open_conn(base_url, timeout=22)
        path = (base_path if base_path.endswith('/audio/speech') else f'{base_path}/audio/speech')
        headers = {'Content-Type': 'application/json'}
        if api_key:
            headers['Authorization'] = 'Bearer ' + api_key
        body = {
            'model': model,
            'input': text,
            'voice': voice,
            'response_format': response_format,
        }
        try:
            conn.request('POST', path, json.dumps(body, ensure_ascii=False).encode('utf-8'), headers)
            resp = conn.getresponse()
            raw = resp.read(8_000_000)
            ctype = (resp.getheader('Content-Type') or '').lower()
            return resp.status, raw, ctype
        finally:
            conn.close()

    def _synthesize_bailian(self, api_key, text, voice_id='Tina', workspace='', region='cn-beijing'):
        qwen_voice = QWEN_TTS_VOICE_MAP.get(voice_id, 'Serena')
        headers = {
            'Authorization': 'Bearer ' + api_key,
            'Content-Type': 'application/json',
            'X-DashScope-SSE': 'enable',
        }
        body = {
            'model': 'qwen3-tts-flash',
            'input': {
                'text': text,
                'voice': qwen_voice,
                'language_type': 'Chinese',
            },
        }
        hosts = []
        if workspace and region in REGIONS:
            ws_host = f'{workspace}.{region}.maas.aliyuncs.com'
            if HOST.fullmatch(ws_host):
                hosts.append(ws_host)
        hosts.append('dashscope.aliyuncs.com')
        last_err = ''
        for host in hosts:
            conn = http.client.HTTPSConnection(host, 443, timeout=18)
            try:
                conn.request(
                    'POST',
                    '/api/v1/services/aigc/multimodal-generation/generation',
                    json.dumps(body, ensure_ascii=False).encode('utf-8'),
                    headers,
                )
                resp = conn.getresponse()
                raw = resp.read(6_000_000)
                if resp.status != 200:
                    last_err = f'HTTP {resp.status}'
                    continue
                pcm = bytearray()
                fallback_url = ''
                text_body = raw.decode('utf-8', errors='replace')
                if text_body.lstrip().startswith('{'):
                    ev = json.loads(text_body)
                    au = (ev.get('output') or {}).get('audio') or {}
                    if au.get('data'):
                        pcm.extend(base64.b64decode(au['data']))
                    if au.get('url'):
                        fallback_url = str(au['url'])
                else:
                    for line in text_body.splitlines():
                        if not line.startswith('data:'):
                            continue
                        chunk_str = line[5:].strip()
                        if not chunk_str:
                            continue
                        try:
                            ev = json.loads(chunk_str)
                        except ValueError:
                            continue
                        au = (ev.get('output') or {}).get('audio') or {}
                        if au.get('data'):
                            pcm.extend(base64.b64decode(au['data']))
                        if au.get('url'):
                            fallback_url = str(au['url'])
                if pcm:
                    return _wrap_pcm16_as_wav(bytes(pcm), sample_rate=24000, channels=1), 'wav', f'百炼 Qwen3-TTS ({qwen_voice})'
                if fallback_url:
                    uconn, upath = self._open_conn(fallback_url, timeout=12)
                    try:
                        parsed = urlsplit(fallback_url)
                        qpath = parsed.path + (f'?{parsed.query}' if parsed.query else '')
                        uconn.request('GET', qpath)
                        uresp = uconn.getresponse()
                        uraw = uresp.read(6_000_000)
                        if uresp.status == 200 and uraw:
                            return _wrap_pcm16_as_wav(uraw, sample_rate=24000, channels=1), 'wav', f'百炼 Qwen3-TTS ({qwen_voice})'
                    finally:
                        uconn.close()
                last_err = '未返回有效音频块'
            except (OSError, http.client.HTTPException, ValueError) as exc:
                last_err = str(exc)
            finally:
                conn.close()
        raise VoiceError(f'百炼语音合成暂不可用（{last_err or "连接失败"}）。')

    @staticmethod
    def _synthesize_edge_tts(text: str, voice_id: str = 'Tina'):
        if _edge_tts_mod is None:
            raise VoiceError('未安装 edge-tts 语音模块。')
        edge_voice = EDGE_TTS_VOICE_MAP.get(voice_id, 'zh-CN-XiaoxiaoNeural')

        async def _collect():
            comm = _edge_tts_mod.Communicate(text, edge_voice)
            out = bytearray()
            async for ch in comm.stream():
                if ch.get('type') == 'audio' and ch.get('data'):
                    out.extend(ch['data'])
            return bytes(out)

        loop = asyncio.new_event_loop()
        try:
            mp3_bytes = loop.run_until_complete(asyncio.wait_for(_collect(), timeout=16))
        finally:
            loop.close()
        if not mp3_bytes:
            raise VoiceError('微软 Edge 神经语音未返回音频。')
        return mp3_bytes, 'mp3', f'微软 Edge 神经语音 ({edge_voice})'

    def synthesize(self, values, connections=None):
        """将主管/助手回复文本极速合成为自然语音（自定义开源 TTS → 百炼 Qwen3-TTS → OpenAI TTS → 免费 Edge 神经语音 → SAPI 兜底）。"""
        if not isinstance(values, dict) or not isinstance(values.get('text'), str):
            raise VoiceError('缺少待合成的语音文本。')
        clean = strip_markdown_for_speech(values['text'])
        if not clean:
            return {'empty': True, 'audio_b64': '', 'format': '', 'engine': '', 'text': ''}
        if len(clean) > 600:
            clean = clean[:600].rstrip('，,；; ') + '。'

        prefs = self._read_prefs()
        voice_id = str(values.get('voice') or prefs['voice_name'] or 'Tina').strip()
        if voice_id not in VOICE_IDS:
            voice_id = prefs['voice_name']
        started = time.monotonic()
        errors = []

        # 1. 自定义开源 / OpenAI 兼容 TTS 服务（如 Kokoro-FastAPI / CosyVoice2 / Fish-Speech / ChatTTS）
        if prefs['custom_tts_url']:
            ck = self._read_custom_keys()
            try:
                status, raw, ctype = self._post_openai_compatible_tts(
                    prefs['custom_tts_url'],
                    ck['tts_key'],
                    clean,
                    model=prefs['custom_tts_model'],
                    voice=prefs['custom_tts_voice'] or voice_id,
                    response_format='wav',
                )
                if status == 200 and raw:
                    fmt = 'mp3' if ('mpeg' in ctype or 'mp3' in ctype or raw[:3] == b'ID3' or raw[:2] == b'\xff\xfb') else 'wav'
                    if fmt == 'wav' and not (raw[:4] == b'RIFF' and raw[8:12] == b'WAVE'):
                        raw = _wrap_pcm16_as_wav(raw, sample_rate=24000, channels=1)
                    return {
                        'empty': False,
                        'audio_b64': base64.b64encode(raw).decode('ascii'),
                        'format': fmt,
                        'engine': f'开源 TTS ({prefs["custom_tts_model"]})',
                        'text': clean,
                        'duration_ms': int((time.monotonic() - started) * 1000),
                    }
                errors.append(f'自定义 TTS HTTP {status}')
            except (VoiceError, OSError, http.client.HTTPException, ValueError) as exc:
                errors.append(str(exc))

        keys = self._resolve_provider_keys(connections)

        # 2. 百炼 Qwen3-TTS Flash（SSE 内联 PCM -> 精确 WAV，实测 ~550ms！）
        if keys['bailian_key']:
            try:
                audio_bytes, fmt, eng = self._synthesize_bailian(
                    keys['bailian_key'],
                    clean,
                    voice_id=voice_id,
                    workspace=keys['bailian_workspace'],
                    region=keys['bailian_region'],
                )
                return {
                    'empty': False,
                    'audio_b64': base64.b64encode(audio_bytes).decode('ascii'),
                    'format': fmt,
                    'engine': eng,
                    'text': clean,
                    'duration_ms': int((time.monotonic() - started) * 1000),
                }
            except (VoiceError, OSError, http.client.HTTPException, ValueError) as exc:
                errors.append(str(exc))

        # 3. OpenAI 官方 TTS（若已配置 OpenAI Key）
        if keys['openai_key']:
            oai_voice = OPENAI_TTS_VOICE_MAP.get(voice_id, 'nova')
            for mdl in ('gpt-4o-mini-tts', 'tts-1'):
                try:
                    status, raw, _ = self._post_openai_compatible_tts(
                        'https://api.openai.com/v1',
                        keys['openai_key'],
                        clean,
                        model=mdl,
                        voice=oai_voice,
                        response_format='wav',
                    )
                    if status == 200 and raw:
                        return {
                            'empty': False,
                            'audio_b64': base64.b64encode(raw).decode('ascii'),
                            'format': 'wav',
                            'engine': f'OpenAI {mdl} ({oai_voice})',
                            'text': clean,
                            'duration_ms': int((time.monotonic() - started) * 1000),
                        }
                    errors.append(f'OpenAI {mdl} HTTP {status}')
                except (OSError, http.client.HTTPException, ValueError) as exc:
                    errors.append(str(exc))

        # 4. 免费微软 Edge 神经网络语音（零 API Key，开箱即用！）
        if _edge_tts_mod is not None:
            try:
                audio_bytes, fmt, eng = self._synthesize_edge_tts(clean, voice_id=voice_id)
                return {
                    'empty': False,
                    'audio_b64': base64.b64encode(audio_bytes).decode('ascii'),
                    'format': fmt,
                    'engine': eng,
                    'text': clean,
                    'duration_ms': int((time.monotonic() - started) * 1000),
                }
            except Exception as exc:
                errors.append(f'Edge TTS: {exc}')

        # 5. 纯离线兜底：返回 fallback=sapi 让 Windows 原生客户端使用本地 SAPI 朗读，永不哑巴
        return {
            'empty': False,
            'fallback': 'sapi',
            'audio_b64': '',
            'format': 'sapi',
            'engine': 'Windows 本机语音',
            'text': clean,
            'error_hint': '；'.join(errors[:2]),
            'duration_ms': int((time.monotonic() - started) * 1000),
        }

    def offer(self, values):
        config = self._read()
        if not config['workspace'] or not config['key']:
            raise VoiceError('请先在语音设置中配置百炼业务空间与 API Key，或切换到无需百炼专线的「原生主管直连」模式。')
        offer = values.get('sdp') if isinstance(values, dict) else None
        if (not isinstance(offer, str) or len(offer) > 45000 or not offer.isascii() or not offer.startswith('v=0')
                or not re.search(r'^m=audio ', offer, re.M) or not re.search(r'^m=application ', offer, re.M)
                or re.search(r'^m=(?!audio |application )', offer, re.M)):
            raise VoiceError('未收到有效的语音连接请求。')
        host = f"{config['workspace']}.{config['region']}.maas.aliyuncs.com"
        if not HOST.fullmatch(host):
            raise VoiceError('百炼业务空间地址无效。')
        connection = http.client.HTTPSConnection(host, timeout=12)
        try:
            connection.request('POST', f'/api/v1/webrtc/realtime?model={MODEL}', offer.encode('ascii'),
                               {'Authorization': 'Bearer ' + config['key'], 'Content-Type': 'application/sdp'})
            response = connection.getresponse()
            raw = response.read(65537)
            if response.status != 200:
                reasons = {400: '请检查业务空间、模型权限及连接参数。', 401: '请核对 API Key、业务空间和地域。',
                           403: '请核对业务空间、模型权限与账号状态。', 404: '请核对控制台的 API Host 和模型可用地域。',
                           429: '请求已限流，请检查额度或稍后再试。'}
                raise VoiceError(f'百炼返回 HTTP {response.status}。' + reasons.get(response.status, '请检查百炼服务状态。'))
            if len(raw) > 65536 or not raw.startswith(b'v=0') or b'm=audio ' not in raw:
                raise VoiceError('百炼未返回可用的语音连接信息，请核对控制台的 API Host。')
            return {'sdp': raw.decode('ascii')}
        except (OSError, http.client.HTTPException) as exc:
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
        return VoiceService._post_openai_compatible_stt(
            'https://api.openai.com/v1', api_key, wav_bytes, model=model, language=language
        )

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
        """将客户端录制的 WAV 音频转为带标点文本（自定义开源 STT → 百炼 qwen3-asr-flash → OpenCode → Gemini → OpenAI）。"""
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
        prefs = self._read_prefs()

        # 0. 首选：自定义开源 / OpenAI 兼容 STT 端点（Faster-Whisper / SenseVoice / Speaches / Whisper.cpp）
        if prefs['custom_stt_url']:
            ck = self._read_custom_keys()
            try:
                status, raw = self._post_openai_compatible_stt(
                    prefs['custom_stt_url'],
                    ck['stt_key'],
                    wav_bytes,
                    model=prefs['custom_stt_model'],
                    language=str(values.get('lang') or 'zh'),
                )
                if status == 200:
                    data = json.loads(raw.decode('utf-8', errors='replace'))
                    text = str(data.get('text') or '').strip()
                    return {
                        'text': text,
                        'engine': f'开源 STT ({prefs["custom_stt_model"]})',
                        'language': str(values.get('lang') or 'zh'),
                        'audio_sec': round(duration_sec, 2),
                        'duration_ms': int((time.monotonic() - started) * 1000),
                    }
                errors.append(f'自定义 STT HTTP {status}')
            except (VoiceError, OSError, http.client.HTTPException, ValueError) as exc:
                errors.append(str(exc))

        keys = self._resolve_provider_keys(connections)

        # 1. 百炼 qwen3-asr-flash
        if keys['bailian_key']:
            try:
                text, engine, lang = self._transcribe_bailian(
                    keys['bailian_key'],
                    clean_b64,
                    workspace=keys['bailian_workspace'],
                    region=keys['bailian_region'],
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

        # 2. OpenCode Go 订阅 -> gemini-4-argon 多模态听写
        if keys['opencode_key']:
            try:
                text, engine, lang = self._transcribe_multimodal_chat(
                    'opencode.ai',
                    '/inference/go/openai/v1/chat/completions',
                    keys['opencode_key'],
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

        # 3. Google Gemini 官方 API Key -> gemini-2.5-flash 多模态听写
        if keys['gemini_key']:
            try:
                text, engine, lang = self._transcribe_multimodal_chat(
                    'generativelanguage.googleapis.com',
                    '/v1beta/openai/chat/completions',
                    keys['gemini_key'],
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

        # 4. OpenAI 官方 API Key -> gpt-4o-mini-transcribe / whisper-1
        if keys['openai_key']:
            for mdl in ('gpt-4o-mini-transcribe', 'whisper-1'):
                try:
                    status, raw = self._post_openai_whisper(keys['openai_key'], wav_bytes, model=mdl, language=str(values.get('lang') or 'zh'))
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
        raise VoiceError('尚未配置语音识别密钥：请在右上角「语音 → 设置」填入百炼/开源 STT 地址，或先在设置里配置官方 API（OpenCode / 百炼 / Gemini / OpenAI）。')

    def fast_voice_turn(self, values, workbench=None, connections=None):
        """双脑低延迟语音前置路由：简单对话 1 秒直答并落盘，复杂/工具任务秒回过渡语并交由深度总管执行。"""
        if not isinstance(values, dict):
            return {'ok': False, 'available': False, 'route': 'escalate', 'reply': ''}
        user_text = str(values.get('text') or '').strip()
        if not user_text:
            return {'ok': False, 'available': False, 'route': 'escalate', 'reply': ''}

        def skip(reason):
            return {'ok': True, 'available': False, 'route': 'escalate', 'reply': '', 'reason': reason}

        if any(values.get(flag) for flag in ('local', 'local_only', 'cloud_tools')):
            return skip('private_context')
        # A caller launched outside a conversation has no selected topic.
        if 'epoch' in values and values['epoch'] is None:
            return skip('no_topic')
        prefs = self._read_prefs()
        if not prefs.get('fast_llm_enabled', True):
            return skip('disabled')

        if any(key in values and (not isinstance(values[key], str) or not values[key].strip())
               for key in ('room', 'role', 'session')):
            return skip('stale_context')
        room = values.get('room', 'role:lead').strip()
        role_id = values.get('role', room[5:]).strip()
        session = values.get('session', 'main').strip()
        if not role_id or room != f'role:{role_id}':
            return skip('stale_context')
        role_name = str(values.get('role_name') or '总管').strip() or '总管'
        role_desc = ''

        store = getattr(workbench, 'store', None)

        def snapshot():
            if workbench is None:
                return {'epoch': 0, 'private': False, 'turns': []}
            try:
                if role_id in workbench.roles:
                    return store.fast_voice_context(room, session)
            except Exception:
                # Do not route to an independent provider if privacy cannot be verified.
                return None

        context = snapshot()
        if context is None or ('epoch' in values and
                               (type(values['epoch']) is not int or values['epoch'] != context['epoch'])):
            return skip('stale_context')
        if context['private']:
            return skip('private_context')
        if workbench is not None:
            r_obj = workbench.roles[role_id]
            role_name = getattr(r_obj, 'name', '') or role_name
            role_desc = str(getattr(r_obj, 'description', '') or '')[:160]

        resolved = self._resolve_fast_llm(prefs, connections=connections, workbench=workbench, role_id=role_id)
        if not resolved:
            return skip('no_fast_model' if snapshot() == context else 'stale_context')

        # 前置模型可能与当前角色使用不同服务，仅附加当前话题的普通聊天。
        history_lines = []
        for question, answer in context['turns']:
            if question:
                history_lines.append('用户：' + ' '.join(question.split()))
            if answer:
                history_lines.append(f'{role_name}：' + ' '.join(answer.split()))

        sys_prompt = (
            f'你是「{role_name}」的语音极速对话入口（身份与口吻完全等同于「{role_name}」，绝不提及自己是前置模型、快答模型或系统路由）。\n'
            + (f'角色简介：{role_desc}\n' if role_desc else '')
            + '请在 1 秒内判断用户这句话是否需要调用工具或深度思考，并严格只返回一个合法 JSON 对象（严禁输出 Markdown 代码块或任何额外解释）：\n'
            + '{"route":"direct"|"escalate","reply":"自然中文口语回复"}\n'
            + '路由规则：\n'
            + '1. route="direct"：打招呼、日常闲聊、简短问答、常识概念、快速建议、情绪回应、简短追问确认（无需读改本地文件、写代码、跑终端、联网搜最新资料、操浏览器、操云电脑、生图、批量处理、或深度长推演）。\n'
            + '   此时 reply 用第一人称给出亲切、干脆、适合朗读的回答（1~3 句，最多 95 字，禁止 Markdown 符号/列表号）。\n'
            + '2. route="escalate"：需要看/改工作区文件、写或审代码、执行命令、联网检索、操作网页/电脑/云电脑、生成图片、批量处理文档、调用子智能体，或明显需要深度分析规划的复杂问题。\n'
            + '   此时 reply 立刻给出一句自然简短的过渡应答（10~28 字，例如「好嘞，我马上帮你查一下工作区文件，稍等几秒。」或「收到，我这就深入分析一下，你稍等片刻。」），绝不编造未核实的结果。'
        )
        user_sections = []
        if history_lines:
            user_sections.append('最近对话：\n' + '\n'.join(history_lines))
        user_sections.append(f'用户刚刚口头说：{user_text}')
        user_prompt = '\n\n'.join(user_sections)

        started = time.monotonic()
        endpoint = resolved['endpoint'].rstrip('/')
        prov = resolved['provider']
        model = resolved['model']
        api_key = resolved['api_key']

        def failed(error):
            if snapshot() != context:
                return skip('stale_context')
            return {
                'ok': False, 'available': True, 'route': 'escalate', 'reply': '',
                'model': model, 'error': error,
                'elapsed_ms': int((time.monotonic() - started) * 1000),
            }

        headers = {'Content-Type': 'application/json'}
        if api_key and api_key != 'local':
            headers['Authorization'] = 'Bearer ' + api_key
        if prov == 'opencode':
            headers['User-Agent'] = 'AgyWorkbench/0.7'
            headers['x-opencode-session'] = 'starry-voice-' + uuid.uuid4().hex

        body = {
            'model': model,
            'messages': [
                {'role': 'system', 'content': sys_prompt},
                {'role': 'user', 'content': user_prompt},
            ],
            'temperature': 0.25,
            'max_tokens': 240,
            'stream': False,
        }
        if 'dashscope.aliyuncs.com' in endpoint.lower():
            body['enable_thinking'] = False

        raw_reply = ''
        try:
            conn, base_path = self._open_conn(endpoint, timeout=7)
            path = base_path if base_path.endswith('/chat/completions') else f'{base_path}/chat/completions'
            try:
                if snapshot() != context:
                    return skip('stale_context')
                conn.request('POST', path, json.dumps(body, ensure_ascii=False).encode('utf-8'), headers)
                resp = conn.getresponse()
                raw = resp.read(131_072)
            finally:
                conn.close()
            if resp.status != 200:
                return failed(f'HTTP {resp.status}')
            data = json.loads(raw.decode('utf-8', errors='replace'))
            msg = ((data.get('choices') or [{}])[0]).get('message') or {}
            content = msg.get('content')
            if isinstance(content, list):
                raw_reply = ''.join(str(p.get('text', '')) for p in content if isinstance(p, dict)).strip()
            else:
                raw_reply = str(content or '').strip()
        except Exception as exc:
            return failed(str(exc)[:120])

        # 清洗思考标签与代码块，稳健解析 JSON
        cleaned = re.sub(r'<think>[\s\S]*?</think>', '', raw_reply, flags=re.IGNORECASE).strip()
        cleaned = re.sub(r'^```(?:json)?\s*', '', cleaned, flags=re.IGNORECASE)
        cleaned = re.sub(r'\s*```$', '', cleaned).strip()

        route = ''
        reply = ''
        parsed_obj = None
        l_idx = cleaned.find('{')
        r_idx = cleaned.rfind('}')
        if l_idx >= 0 and r_idx > l_idx:
            try:
                parsed_obj = json.loads(cleaned[l_idx:r_idx + 1])
            except ValueError:
                parsed_obj = None

        if isinstance(parsed_obj, dict):
            r_val = str(parsed_obj.get('route') or '').strip().lower()
            route = 'direct' if r_val == 'direct' else 'escalate'
            reply = strip_markdown_for_speech(str(parsed_obj.get('reply') or ''))[:220]
        else:
            # 容错：若模型直接说了自然口语而未包 JSON
            spoken = strip_markdown_for_speech(cleaned)[:180]
            tool_hints = ('文件', '代码', '目录', '运行', '命令', '网页', '浏览器', '搜索', '联网', '云电脑', '截图', '画图', '生图', '批量', '分析一下', '帮我改', '帮我写', '帮我查')
            if spoken and not any(k in user_text for k in tool_hints) and len(spoken) <= 120:
                route = 'direct'
                reply = spoken
            else:
                route = 'escalate'
                reply = '好嘞，我马上帮你处理，稍等几秒。'

        if route == 'escalate' and not reply:
            reply = '收到，我马上帮你处理，稍等几秒。'
        if route == 'direct' and not reply:
            route = 'escalate'
            reply = '收到，我马上帮你看一下，稍等几秒。'

        run_id = ''
        # Serialise the final check and save with Workbench.change_session, never
        # holding its lock during a model request.
        with getattr(workbench, 'config_lock', nullcontext()):
            if snapshot() != context:
                return skip('stale_context')
            if route == 'direct' and values.get('save_to_history', True) and store is not None:
                try:
                    label = f'语音快答 · {model}'
                    run_id = store.create(
                        'chat', user_text, 'configured', False, [role_id], None, False,
                        room, session, context['epoch'],
                        origin_host=workbench.host_kind, execution_host=workbench.host_kind,
                        execution_label=label, status='done',
                    )
                    store.event(run_id, 'user', 'task', user_text)
                    store.event(run_id, role_id, 'chat', reply)
                    store.finish(run_id, 'done', result=reply,
                                 execution_host=workbench.host_kind, execution_label=label)
                    store.maybe_capture_explicit_memory(user_text)
                except Exception:
                    run_id = ''

        return {
            'ok': True,
            'available': True,
            'route': route,
            'reply': reply,
            'model': model,
            'source': resolved.get('source', 'auto'),
            'run_id': run_id,
            'elapsed_ms': int((time.monotonic() - started) * 1000),
        }
