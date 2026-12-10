"""Multi-backend native image generation for StarBot (OpenAI / Grok / Gemini / SiliconFlow / DashScope / Custom)."""

from base64 import b64decode
import json
import os
from pathlib import Path
import threading
import urllib.error
import urllib.request

from machine import ToolError, atomic_write


IMAGE_GEN_PRESETS = {
    'auto': {
        'name': '自动选择（优先复用已导入订阅）',
        'endpoint': '',
        'default_model': '',
        'models': [],
    },
    'openai': {
        'name': 'OpenAI Images (GPT Image / DALL-E)',
        'endpoint': 'https://api.openai.com/v1',
        'default_model': 'gpt-image-1',
        'models': ['gpt-image-1', 'dall-e-3', 'dall-e-2'],
    },
    'grok': {
        'name': 'xAI Grok Image',
        'endpoint': 'https://api.x.ai/v1',
        'default_model': 'grok-2-image',
        'models': ['grok-2-image', 'grok-2-image-1212'],
    },
    'siliconflow': {
        'name': '硅基流动 SiliconFlow (FLUX / Kolors)',
        'endpoint': 'https://api.siliconflow.cn/v1',
        'default_model': 'black-forest-labs/FLUX.1-schnell',
        'models': [
            'black-forest-labs/FLUX.1-schnell',
            'black-forest-labs/FLUX.1-dev',
            'Kwai-Kolors/Kolors',
        ],
    },
    'gemini': {
        'name': 'Google Gemini / Imagen',
        'endpoint': 'https://generativelanguage.googleapis.com/v1beta',
        'default_model': 'imagen-3.0-generate-002',
        'models': ['imagen-3.0-generate-002', 'gemini-2.0-flash-preview-image-generation'],
    },
    'dashscope': {
        'name': '阿里云百炼（兼容端点）',
        'endpoint': 'https://dashscope.aliyuncs.com/compatible-mode/v1',
        'default_model': 'wanx2.1-t2i-turbo',
        'models': ['wanx2.1-t2i-turbo', 'wanx2.1-t2i-plus'],
    },
    'custom': {
        'name': '自定义 OpenAI 兼容文生图接口',
        'endpoint': '',
        'default_model': 'flux-1-schnell',
        'models': [],
    },
}

DEFAULT_IMAGE_GEN_CONFIG = {
    'provider': 'auto',
    'model': '',
    'endpoint': '',
    'size': '1024x1024',
    'quality': 'standard',
}

VALID_SIZES = ('1024x1024', '1024x1536', '1536x1024', '1792x1024', '1024x1792', '512x512', '768x768')


class ImageGenConfigStore:
    def __init__(self, data_dir):
        self.path = Path(data_dir) / 'image-gen-config.json'
        self.lock = threading.Lock()

    def get(self) -> dict:
        with self.lock:
            cfg = dict(DEFAULT_IMAGE_GEN_CONFIG)
            try:
                if self.path.is_file():
                    raw = json.loads(self.path.read_text(encoding='utf-8-sig'))
                    if isinstance(raw, dict):
                        for k in cfg:
                            if k in raw and raw[k] is not None:
                                cfg[k] = raw[k]
            except (OSError, ValueError):
                pass
            if cfg['provider'] not in IMAGE_GEN_PRESETS:
                cfg['provider'] = 'auto'
            if cfg['size'] not in VALID_SIZES:
                cfg['size'] = '1024x1024'
            return cfg

    def update(self, patch: dict) -> dict:
        if not isinstance(patch, dict):
            raise ValueError('图片生成配置参数无效。')
        cur = self.get()
        if 'provider' in patch and patch['provider'] is not None:
            prov = str(patch['provider']).strip().lower()
            if prov not in IMAGE_GEN_PRESETS:
                raise ValueError('不支持的图片生成服务商。')
            cur['provider'] = prov
        if 'model' in patch and patch['model'] is not None:
            cur['model'] = str(patch['model']).strip()[:120]
        if 'endpoint' in patch and patch['endpoint'] is not None:
            ep = str(patch['endpoint']).strip()[:240]
            if ep and not ep.startswith(('https://', 'http://127.0.0.1', 'http://localhost')):
                raise ValueError('图片生成接口地址必须以 https:// 或本机地址开头。')
            cur['endpoint'] = ep.rstrip('/')
        if 'size' in patch and patch['size'] is not None:
            sz = str(patch['size']).strip()
            if sz in VALID_SIZES:
                cur['size'] = sz
        if 'quality' in patch and patch['quality'] is not None:
            q = str(patch['quality']).strip().lower()
            if q in ('standard', 'hd', 'low', 'medium', 'high'):
                cur['quality'] = q
        with self.lock:
            self.path.parent.mkdir(parents=True, exist_ok=True)
            atomic_write(self.path, json.dumps(cur, ensure_ascii=False, indent=2) + '\n', overwrite=True)
        return cur


def _detect_image_mime(data: bytes) -> tuple[str, str]:
    if data.startswith(b'\x89PNG\r\n\x1a\n'):
        return 'image/png', '.png'
    if data.startswith(b'\xff\xd8\xff'):
        return 'image/jpeg', '.jpg'
    if data.startswith(b'RIFF') and data[8:12] == b'WEBP':
        return 'image/webp', '.webp'
    if data.startswith((b'GIF87a', b'GIF89a')):
        return 'image/gif', '.gif'
    return 'image/png', '.png'


def _resolve_provider_and_key(cfg: dict, connections, role=None) -> tuple[str, str, str, str]:
    """返回 (provider, endpoint, model, api_key)。"""
    prov = (cfg.get('provider') or 'auto').strip().lower()
    ep = (cfg.get('endpoint') or '').strip().rstrip('/')
    model = (cfg.get('model') or '').strip()

    def _read_key(p_kind: str, p_ep: str, env_names: tuple[str, ...] = ()) -> str:
        if connections is not None:
            for cand_ep in (p_ep, p_ep.rstrip('/'), None):
                try:
                    k = connections.read_key_for(p_kind, cand_ep)
                    if k:
                        return k
                except Exception:
                    pass
        for ev in env_names:
            val = (os.environ.get(ev) or '').strip()
            if val:
                return val
        return ''

    if prov != 'auto':
        preset = IMAGE_GEN_PRESETS.get(prov, {})
        use_ep = ep or preset.get('endpoint', '')
        use_model = model or preset.get('default_model', '')
        if prov == 'grok':
            key = _read_key('grok', use_ep, ('XAI_API_KEY', 'GROK_API_KEY'))
        elif prov == 'gemini':
            key = _read_key('openai', 'https://generativelanguage.googleapis.com/v1beta/openai', ('GEMINI_API_KEY', 'GOOGLE_API_KEY'))
        else:
            key = _read_key('openai', use_ep, ('OPENAI_API_KEY', 'SILICONFLOW_API_KEY', 'DASHSCOPE_API_KEY'))
        if not key and prov != 'custom':
            raise ToolError(f'尚未配置「{preset.get("name", prov)}」的 API Key，请先在「设置中心 → 订阅与 API」中导入。')
        return prov, use_ep, use_model, key

    # auto 模式：按支持文生图的常见订阅优先级自动探测
    candidates = [
        ('openai', 'https://api.openai.com/v1', 'gpt-image-1', ('OPENAI_API_KEY',)),
        ('grok', 'https://api.x.ai/v1', 'grok-2-image', ('XAI_API_KEY', 'GROK_API_KEY')),
        ('siliconflow', 'https://api.siliconflow.cn/v1', 'black-forest-labs/FLUX.1-schnell', ('SILICONFLOW_API_KEY',)),
        ('gemini', 'https://generativelanguage.googleapis.com/v1beta', 'imagen-3.0-generate-002', ('GEMINI_API_KEY', 'GOOGLE_API_KEY')),
        ('dashscope', 'https://dashscope.aliyuncs.com/compatible-mode/v1', 'wanx2.1-t2i-turbo', ('DASHSCOPE_API_KEY',)),
    ]
    for p_name, p_ep, p_model, env_names in candidates:
        lookup_prov = 'grok' if p_name == 'grok' else 'openai'
        lookup_ep = 'https://generativelanguage.googleapis.com/v1beta/openai' if p_name == 'gemini' else p_ep
        k = _read_key(lookup_prov, lookup_ep, env_names)
        if k:
            return p_name, p_ep, (model or p_model), k

    # 最后尝试当前角色绑定的 OpenAI 兼容接口
    if role is not None and getattr(role, 'provider', '') in ('openai', 'grok', 'opencode'):
        r_ep = (getattr(role, 'endpoint', '') or '').strip().rstrip('/')
        if not r_ep and role.provider == 'grok':
            r_ep = 'https://api.x.ai/v1'
        if r_ep:
            k = _read_key(role.provider, r_ep, ())
            if k:
                return role.provider, r_ep, (model or 'gpt-image-1'), k

    raise ToolError(
        '当前尚未检测到支持图片生成的 API 凭据（支持 OpenAI、xAI Grok、硅基流动 FLUX、Google Imagen 或自定义兼容接口）。'
        '请前往「设置中心 → 订阅与 API」导入任一上述接口，或在「图片生成设置」中指定自定义文生图接口。'
    )


def _download_image_url(url: str, timeout: int = 45) -> bytes:
    if not isinstance(url, str) or not url.startswith(('https://', 'http://127.0.0.1', 'http://localhost')):
        raise ToolError('图片服务返回了不受支持的下载地址。')
    req = urllib.request.Request(url, headers={'User-Agent': 'StarBot/2.0'})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        data = resp.read(12_000_000)
    if len(data) < 128:
        raise ToolError('下载到的图片文件为空或损坏。')
    return data


def generate_image_bytes(
    prompt: str,
    *,
    connections=None,
    config_store: ImageGenConfigStore | None = None,
    role=None,
    size: str = '',
    model: str = '',
    quality: str = '',
    timeout: int = 90,
) -> tuple[bytes, str, str, dict]:
    """调用配置好的图片生成后端生成真实图片字节，返回 (bytes, mime, ext, meta)。"""
    clean_prompt = str(prompt or '').strip()
    if not clean_prompt or len(clean_prompt) > 3500:
        raise ToolError('请提供 1–3500 字的画面描述提示词（prompt）。')

    cfg = config_store.get() if config_store is not None else dict(DEFAULT_IMAGE_GEN_CONFIG)
    prov, endpoint, resolved_model, api_key = _resolve_provider_and_key(cfg, connections, role=role)
    use_model = (model or '').strip() or resolved_model
    use_size = (size or '').strip() or cfg.get('size', '1024x1024')
    if use_size not in VALID_SIZES:
        use_size = '1024x1024'
    use_quality = (quality or '').strip() or cfg.get('quality', 'standard')

    if prov == 'gemini':
        # Google Imagen 3 REST :predict
        url = f'{endpoint.rstrip("/")}/models/{use_model}:predict'
        aspect = '1:1'
        if use_size in ('1536x1024', '1792x1024'):
            aspect = '16:9'
        elif use_size in ('1024x1536', '1024x1792'):
            aspect = '9:16'
        body = {
            'instances': [{'prompt': clean_prompt}],
            'parameters': {'sampleCount': 1, 'aspectRatio': aspect},
        }
        req = urllib.request.Request(
            url,
            data=json.dumps(body).encode('utf-8'),
            headers={
                'Content-Type': 'application/json',
                'x-goog-api-key': api_key,
            },
            method='POST',
        )
        try:
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                data = json.loads(resp.read(16_000_000).decode('utf-8', errors='replace'))
        except urllib.error.HTTPError as exc:
            err_body = exc.read(1200).decode('utf-8', errors='replace')
            raise ToolError(f'Imagen 图片生成失败（HTTP {exc.code}）：{err_body[:280]}') from exc
        except OSError as exc:
            raise ToolError(f'连接图片生成接口失败：{exc}') from exc
        preds = data.get('predictions') or []
        b64 = preds[0].get('bytesBase64Encoded') if preds and isinstance(preds[0], dict) else ''
        if not b64:
            raise ToolError('Imagen 接口未返回有效图片数据。')
        raw = b64decode(b64)
        mime, ext = _detect_image_mime(raw)
        return raw, mime, ext, {'provider': prov, 'model': use_model, 'size': use_size, 'revised_prompt': ''}

    # OpenAI 兼容 /images/generations（OpenAI / Grok / SiliconFlow / DashScope / Custom）
    if not endpoint:
        raise ToolError('图片生成接口地址未配置。')
    url = endpoint.rstrip('/') + '/images/generations'
    body = {
        'model': use_model,
        'prompt': clean_prompt,
        'n': 1,
    }
    if prov == 'siliconflow':
        body['image_size'] = use_size
    elif prov != 'grok':
        body['size'] = use_size
    if prov == 'openai' and use_model.startswith('dall-e'):
        body['response_format'] = 'b64_json'
        if use_quality in ('standard', 'hd'):
            body['quality'] = use_quality
    elif prov == 'grok':
        body['response_format'] = 'b64_json'

    headers = {'Content-Type': 'application/json', 'User-Agent': 'StarBot/2.0'}
    if api_key:
        headers['Authorization'] = f'Bearer {api_key}'

    req = urllib.request.Request(url, data=json.dumps(body).encode('utf-8'), headers=headers, method='POST')
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            data = json.loads(resp.read(20_000_000).decode('utf-8', errors='replace'))
    except urllib.error.HTTPError as exc:
        err_body = exc.read(1200).decode('utf-8', errors='replace')
        raise ToolError(f'图片生成接口返回错误（HTTP {exc.code}）：{err_body[:300]}') from exc
    except OSError as exc:
        raise ToolError(f'无法连接图片生成接口：{exc}') from exc

    items = data.get('data') or data.get('images') or []
    if not items or not isinstance(items[0], dict):
        raise ToolError('图片生成接口返回格式异常，未找到图片数据。')
    first = items[0]
    revised = str(first.get('revised_prompt') or '').strip()
    if first.get('b64_json'):
        raw = b64decode(first['b64_json'])
    elif first.get('url'):
        raw = _download_image_url(first['url'], timeout=timeout)
    else:
        raise ToolError('图片接口返回项缺少 b64_json 或 url。')

    mime, ext = _detect_image_mime(raw)
    return raw, mime, ext, {
        'provider': prov,
        'model': use_model,
        'size': use_size,
        'revised_prompt': revised,
    }


def image_gen_public_status(config_store: ImageGenConfigStore, connections) -> dict:
    cfg = config_store.get()
    ready = False
    active_provider = cfg.get('provider', 'auto')
    active_model = cfg.get('model', '')
    try:
        p, _, m, _ = _resolve_provider_and_key(cfg, connections)
        ready = True
        active_provider = p
        active_model = m
    except ToolError:
        ready = False
    return {
        **cfg,
        'ready': ready,
        'resolved_provider': active_provider,
        'resolved_model': active_model,
        'presets': [
            {'id': pid, **pdata}
            for pid, pdata in IMAGE_GEN_PRESETS.items()
        ],
        'sizes': list(VALID_SIZES),
    }
