"""Native Codex and hosted API adapters used alongside Antigravity ACP."""

import http.client
import json
import os
from pathlib import Path
import queue
import shutil
import socket
import tempfile
import time
from urllib.parse import urlsplit

import metering
from providers import ACP, ProviderError, ThinkTagSplitter, run_cancellable_call, split_think_tags


PROVIDERS = {
    'acp': {'name': 'Antigravity ACP', 'cloud': True, 'model': 'gemini-4-hydrogen', 'thinking': 'low'},
    'codex': {'name': 'Codex App Server', 'cloud': True},
    'grok': {'name': 'Grok API', 'cloud': True, 'model': 'grok-4.7', 'key_env': 'XAI_API_KEY'},
    'opencode': {'name': 'OpenCode Go', 'cloud': True, 'model': 'deepseek-v4.1-flash', 'key_env': 'OPENCODE_API_KEY'},
    'openai': {'name': '兼容 API', 'cloud': True},
    'ollama': {'name': 'Ollama', 'cloud': False, 'endpoint': 'http://127.0.0.1:11434'},
    'lmstudio': {'name': 'LM Studio', 'cloud': False, 'endpoint': 'http://127.0.0.1:1234'},
    'llamacpp': {'name': 'llama.cpp', 'cloud': False},
    'opencode_serve': {'name': 'OpenCode Serve (本机)', 'cloud': False, 'endpoint': 'http://127.0.0.1:4096'},
    'bundled': {'name': '工作台本机模型', 'cloud': False},
    'demo': {'name': '演示', 'cloud': False},
}

# 主流模型厂商官方 API 预设（自动对齐官方接口地址 + 内置当前常用型号，并支持点「获取模型」实时拉取 /models）
OFFICIAL_API_PRESETS = [
    {
        'id': 'deepseek',
        'name': 'DeepSeek 官方',
        'region': 'cn',
        'provider': 'openai',
        'endpoint': 'https://api.deepseek.com/v1',
        'default_model': 'deepseek-chat',
        'models': ['deepseek-chat', 'deepseek-reasoner'],
        'key_env': 'DEEPSEEK_API_KEY',
        'key_hint': 'sk-...',
    },
    {
        'id': 'bailian',
        'name': '阿里云百炼（通义千问）',
        'region': 'cn',
        'provider': 'openai',
        'endpoint': 'https://dashscope.aliyuncs.com/compatible-mode/v1',
        'default_model': 'qwen-plus',
        'models': ['qwen-plus', 'qwen-max', 'qwen-turbo', 'qwen3-max', 'qwq-plus', 'qwen-vl-max', 'qwen-long'],
        'key_env': 'DASHSCOPE_API_KEY',
        'key_hint': 'sk-...',
    },
    {
        'id': 'moonshot',
        'name': '月之暗面（Kimi）',
        'region': 'cn',
        'provider': 'openai',
        'endpoint': 'https://api.moonshot.cn/v1',
        'default_model': 'kimi-k2-0905-preview',
        'models': ['kimi-k2-0905-preview', 'kimi-k2-turbo-preview', 'moonshot-v1-32k', 'moonshot-v1-8k', 'moonshot-v1-128k'],
        'key_env': 'MOONSHOT_API_KEY',
        'key_hint': 'sk-...',
    },
    {
        'id': 'zhipu',
        'name': '智谱 AI（GLM）',
        'region': 'cn',
        'provider': 'openai',
        'endpoint': 'https://open.bigmodel.cn/api/paas/v4',
        'default_model': 'glm-4.5',
        'models': ['glm-4.5', 'glm-4.5-air', 'glm-4-plus', 'glm-4-air', 'glm-4-flash', 'glm-4v-plus'],
        'key_env': 'ZHIPUAI_API_KEY',
        'key_hint': 'xxxx.xxxx',
    },
    {
        'id': 'volcengine',
        'name': '火山方舟（豆包）',
        'region': 'cn',
        'provider': 'openai',
        'endpoint': 'https://ark.cn-beijing.volces.com/api/v3',
        'default_model': 'doubao-1-5-pro-32k-250115',
        'models': ['doubao-seed-1-6-250615', 'doubao-1-5-pro-32k-250115', 'doubao-1-5-thinking-pro-250415', 'deepseek-v3-250324', 'deepseek-r1-250528'],
        'key_env': 'ARK_API_KEY',
        'key_hint': '填写火山方舟 API Key',
    },
    {
        'id': 'siliconflow',
        'name': '硅基流动（SiliconFlow）',
        'region': 'cn',
        'provider': 'openai',
        'endpoint': 'https://api.siliconflow.cn/v1',
        'default_model': 'deepseek-ai/DeepSeek-V3',
        'models': ['deepseek-ai/DeepSeek-V3', 'deepseek-ai/DeepSeek-R1', 'Qwen/Qwen3-235B-A22B', 'Qwen/Qwen2.5-72B-Instruct', 'THUDM/GLM-4-32B-0414'],
        'key_env': 'SILICONFLOW_API_KEY',
        'key_hint': 'sk-...',
    },
    {
        'id': 'minimax',
        'name': 'MiniMax 开放平台',
        'region': 'cn',
        'provider': 'openai',
        'endpoint': 'https://api.minimaxi.com/v1',
        'default_model': 'MiniMax-M1',
        'models': ['MiniMax-M1', 'MiniMax-Text-01'],
        'key_env': 'MINIMAX_API_KEY',
        'key_hint': '填写 MiniMax API Key',
    },
    {
        'id': 'stepfun',
        'name': '阶跃星辰（StepFun）',
        'region': 'cn',
        'provider': 'openai',
        'endpoint': 'https://api.stepfun.com/v1',
        'default_model': 'step-2-16k',
        'models': ['step-2-16k', 'step-1-32k', 'step-1v-32k', 'step-r1-v-mini'],
        'key_env': 'STEPFUN_API_KEY',
        'key_hint': '填写 StepFun API Key',
    },
    {
        'id': 'openai_official',
        'name': 'OpenAI 官方',
        'region': 'global',
        'provider': 'openai',
        'endpoint': 'https://api.openai.com/v1',
        'default_model': 'gpt-4.1',
        'models': ['gpt-4.1', 'gpt-4.1-mini', 'gpt-4o', 'gpt-4o-mini', 'o3', 'o4-mini'],
        'key_env': 'OPENAI_API_KEY',
        'key_hint': 'sk-proj-...',
    },
    {
        'id': 'gemini_official',
        'name': 'Google Gemini 官方',
        'region': 'global',
        'provider': 'openai',
        'endpoint': 'https://generativelanguage.googleapis.com/v1beta/openai',
        'default_model': 'gemini-2.5-flash',
        'models': ['gemini-2.5-pro', 'gemini-2.5-flash', 'gemini-2.5-flash-lite', 'gemini-2.0-flash'],
        'key_env': 'GEMINI_API_KEY',
        'key_hint': 'AIza...',
    },
    {
        'id': 'grok_official',
        'name': 'xAI Grok 官方',
        'region': 'global',
        'provider': 'grok',
        'endpoint': 'https://api.x.ai/v1',
        'default_model': 'grok-4.7',
        'models': ['grok-4.7', 'grok-4', 'grok-3', 'grok-3-mini'],
        'key_env': 'XAI_API_KEY',
        'key_hint': 'xai-...',
    },
    {
        'id': 'openrouter',
        'name': 'OpenRouter 聚合',
        'region': 'global',
        'provider': 'openai',
        'endpoint': 'https://openrouter.ai/api/v1',
        'default_model': 'anthropic/claude-sonnet-4',
        'models': ['anthropic/claude-sonnet-4', 'openai/gpt-4.1', 'google/gemini-2.5-pro', 'deepseek/deepseek-chat-v3-0324'],
        'key_env': 'OPENROUTER_API_KEY',
        'key_hint': 'sk-or-...',
    },
    {
        'id': 'opencode_go',
        'name': 'OpenCode Go 订阅',
        'region': 'global',
        'provider': 'opencode',
        'endpoint': 'https://opencode.ai/inference/go/openai/v1',
        'default_model': 'deepseek-v4.1-flash',
        'models': [
            'deepseek-v4.1-flash', 'deepseek-v4-pro', 'qwen4-max', 'kimi-k3.1-pro',
            'glm-5.4', 'minimax-m4', 'grok-4.7', 'claude-haiku-5-5',
            'gemini-4-argon', 'gpt-6-luna', 'qwen3.8-max', 'step-5', 'hy4',
        ],
        'key_env': 'OPENCODE_API_KEY',
        'key_hint': '填写 OpenCode Go API Key',
    },
    {
        'id': 'custom_openai',
        'name': '自定义兼容接口（中转 / 私有地址）',
        'region': 'custom',
        'provider': 'openai',
        'endpoint': '',
        'default_model': '',
        'models': [],
        'key_env': '',
        'key_hint': '填写该中转或私有服务的 API Key',
    },
]

OFFICIAL_API_PRESET_MAP = {item['id']: item for item in OFFICIAL_API_PRESETS}


def match_api_preset(provider, endpoint):
    """根据 provider 与接口地址反推对应的官方厂商预设。"""
    norm_ep = (endpoint or '').strip().rstrip('/').lower()
    if provider == 'grok':
        return OFFICIAL_API_PRESET_MAP['grok_official']
    if provider == 'opencode':
        return OFFICIAL_API_PRESET_MAP['opencode_go']
    if provider == 'openai' and norm_ep:
        for item in OFFICIAL_API_PRESETS:
            ep = (item.get('endpoint') or '').strip().rstrip('/').lower()
            if ep and ep == norm_ep:
                return item
        return OFFICIAL_API_PRESET_MAP['custom_openai']
    return None


_NON_CHAT_MODEL_TOKENS = (
    'embedding', 'whisper', 'tts-', 'dall-e', 'moderation',
    'babbage', 'davinci', 'rerank', 'imagen', 'veo-', 'aqa',
    'transcribe', 'realtime-preview', 'audio-preview', 'speech',
)


def fetch_remote_models(endpoint, api_key='', *, provider='openai', allow_loopback=False):
    """实时调用厂商官方 /models（或 Ollama /api/tags）拉取当前账号可用的模型型号列表。"""
    from providers import local_endpoint

    raw_ep = (endpoint or '').strip().rstrip('/')
    if provider == 'grok' and not raw_ep:
        raw_ep = 'https://api.x.ai/v1'
    elif provider == 'opencode' and not raw_ep:
        raw_ep = 'https://opencode.ai/inference/go/openai/v1'
    elif provider in ('ollama', 'lmstudio') and not raw_ep:
        raw_ep = PROVIDERS[provider]['endpoint']

    is_local = provider in ('ollama', 'lmstudio', 'llamacpp')
    if is_local:
        base_local = raw_ep[:-3] if raw_ep.lower().endswith('/v1') else raw_ep
        addr = urlsplit(local_endpoint(base_local))
        conn = http.client.HTTPConnection(addr.hostname, addr.port, timeout=12)
        path = '/api/tags' if provider == 'ollama' else '/v1/models'
    else:
        parsed = urlsplit(raw_ep)
        if allow_loopback and parsed.scheme == 'http' and parsed.hostname in ('127.0.0.1', 'localhost'):
            addr = parsed
            conn = http.client.HTTPConnection(addr.hostname, addr.port or 80, timeout=15)
        else:
            addr = https_endpoint(raw_ep)
            conn = http.client.HTTPSConnection(addr.hostname, addr.port or 443, timeout=15)
        path = (addr.path.rstrip('/') + '/models') if not addr.path.rstrip('/').endswith('/models') else addr.path.rstrip('/')

    headers = {'Accept': 'application/json', 'User-Agent': 'StarryCompanion/1.0'}
    clean_key = (api_key or '').strip()
    if clean_key:
        headers['Authorization'] = f'Bearer {clean_key}'
    elif not is_local:
        raise ProviderError('请先填写 API Key（或使用已保存该厂商密钥的角色），再点击获取最新模型。')

    try:
        conn.request('GET', path, headers=headers)
        resp = conn.getresponse()
        if 300 <= resp.status < 400:
            raise ProviderError('接口返回重定向，请确认官方 API 基础地址填写正确。')
        if resp.status in (401, 403):
            raise ProviderError(f'API Key 鉴权失败（HTTP {resp.status}），请检查密钥是否正确或额度是否可用。')
        if resp.status == 404:
            raise ProviderError('该接口暂不支持自动枚举 /models，请直接从内置推荐列表选择或手动输入模型名。')
        if resp.status != 200:
            raise ProviderError(f'获取模型列表失败（HTTP {resp.status}），请稍后重试。')
        raw = resp.read(4_000_000)
        data = json.loads(raw)
    except ProviderError:
        raise
    except (OSError, http.client.HTTPException) as exc:
        raise ProviderError(f'连接接口获取模型超时或失败：{exc}') from exc
    except ValueError as exc:
        raise ProviderError('接口返回的模型列表不是有效的 JSON 格式。') from exc
    finally:
        conn.close()

    extracted = []
    if isinstance(data, dict):
        items = data.get('data') if isinstance(data.get('data'), list) else data.get('models')
        if isinstance(items, list):
            for entry in items:
                if isinstance(entry, str):
                    mid = entry.strip()
                elif isinstance(entry, dict):
                    mid = str(entry.get('id') or entry.get('name') or entry.get('model') or '').strip()
                else:
                    mid = ''
                if not mid:
                    continue
                if mid.startswith('models/'):
                    mid = mid[7:]
                if mid and len(mid) <= 160 and not any(c.isspace() for c in mid):
                    extracted.append(mid)
    elif isinstance(data, list):
        for entry in data:
            mid = entry.strip() if isinstance(entry, str) else str((entry or {}).get('id', '')).strip() if isinstance(entry, dict) else ''
            if mid.startswith('models/'):
                mid = mid[7:]
            if mid and len(mid) <= 160:
                extracted.append(mid)

    deduped = list(dict.fromkeys(extracted))
    if not deduped:
        raise ProviderError('接口已连通，但未返回可用模型列表；你可以直接选用内置推荐型号或手动输入。')

    # 若同时包含对话模型与纯语音/向量模型，过滤掉纯非对话噪声模型让下拉框更清爽
    chat_like = [m for m in deduped if not any(tok in m.lower() for tok in _NON_CHAT_MODEL_TOKENS)]
    final_list = chat_like if chat_like else deduped
    return final_list[:160]


def https_endpoint(value):
    try:
        segments = urlsplit(value or '')
        port = segments.port
    except (TypeError, ValueError) as exc:
        raise ProviderError('API 地址无效。') from exc
    if (segments.scheme != 'https' or not segments.hostname or segments.username is not None
            or segments.query or segments.fragment or port == 0 or any(c.isspace() for c in (value or ''))):
        raise ProviderError('兼容 API 需要 HTTPS 基础地址，例如 https://api.openai.com/v1。')
    return segments


def api_base(role):
    if role.provider == 'opencode':
        return 'https://opencode.ai/inference/go/openai/v1'
    return 'https://api.x.ai/v1' if role.provider == 'grok' else role.endpoint


def responses_text(data):
    return '\n'.join(part['text'] for row in data.get('output', []) if row.get('type') == 'message'
                     for part in row.get('content', []) if part.get('type') == 'output_text' and isinstance(part.get('text'), str))


def _extract_reasoning_items(items):
    parts = []
    for row in items or ():
        if not isinstance(row, dict) or row.get('type') != 'reasoning':
            continue
        for field in ('summary', 'content'):
            val = row.get(field)
            if isinstance(val, str) and val.strip():
                parts.append(val.strip())
            elif isinstance(val, list):
                for seg in val:
                    if isinstance(seg, str) and seg.strip():
                        parts.append(seg.strip())
                    elif isinstance(seg, dict):
                        txt = seg.get('text') or seg.get('summary_text') or ''
                        if isinstance(txt, str) and txt.strip():
                            parts.append(txt.strip())
    return '\n'.join(parts)


def _format_api_messages(messages, *, grok=False):
    formatted = []
    has_images = False
    for m in messages:
        role = m['role']
        if not grok and role == 'tool':
            formatted.append({
                'role': 'tool',
                'tool_call_id': m.get('tool_call_id', ''),
                'content': str(m.get('content', '')),
            })
            continue
        if not grok and role == 'assistant' and m.get('tool_calls'):
            entry = {'role': 'assistant', 'content': m.get('content') or '', 'tool_calls': m['tool_calls']}
            formatted.append(entry)
            continue
        imgs = m.get('_images') or ()
        if imgs:
            has_images = True
            if grok:
                parts = [{'type': 'input_text', 'text': m['content']}]
                for img in imgs:
                    parts.append({'type': 'input_image', 'image_url': f'data:{img["mime"]};base64,{img["b64"]}'})
            else:
                parts = [{'type': 'text', 'text': m['content']}]
                for img in imgs:
                    parts.append({'type': 'image_url', 'image_url': {'url': f'data:{img["mime"]};base64,{img["b64"]}'}})
            formatted.append({'role': role, 'content': parts})
        else:
            formatted.append({'role': role, 'content': m['content']})
    return formatted, has_images


class ToolsNotSupportedError(ProviderError):
    """目标模型/代理不支持原生 tools 参数时抛出，供上层平滑降级。"""


class VisionNotSupportedError(ProviderError):
    """目标纯文本模型不支持识图输入时抛出，供 Computer Use 自动切换纯文本窗口操控。"""


def _parse_tool_args(raw_args):
    if isinstance(raw_args, dict):
        return raw_args
    if not isinstance(raw_args, str) or not raw_args.strip():
        return {}
    try:
        parsed = json.loads(raw_args)
        return parsed if isinstance(parsed, dict) else {}
    except ValueError:
        return {}


def _abort_http_conn(conn, resp_ref=None):
    """非阻塞中止在途 HTTP/HTTPS Socket（不跨线程调用会抢占 BufferedReader 锁的 response.close）。"""
    sockets = []
    for obj in (conn, resp_ref[0] if resp_ref else None):
        if obj is None:
            continue
        s = getattr(obj, 'sock', None)
        if s is not None:
            sockets.append(s)
        fp = getattr(obj, 'fp', None)
        raw = getattr(fp, 'raw', None) if fp is not None else None
        rs = getattr(raw, '_sock', None) if raw is not None else None
        if rs is not None:
            sockets.append(rs)
    for sock in sockets:
        try:
            sock.shutdown(socket.SHUT_RDWR)
        except Exception:
            pass


def _post_api_request(server, path, body, headers, resp_ref, cancel_check, *, read_error=False):
    while True:
        if cancel_check and cancel_check():
            raise ProviderError('任务已被用户手动停止。')
        server.request('POST', path, json.dumps(body, ensure_ascii=False).encode('utf-8'), headers)
        reply = server.getresponse()
        resp_ref[0] = reply
        if cancel_check and cancel_check():
            raise ProviderError('任务已被用户手动停止。')
        retryable = reply.status == 400 and 'stream_options' in body
        error = ''
        if retryable or (read_error and reply.status in (400, 422)):
            try:
                error = reply.read(4096).decode('utf-8', errors='replace').lower()
            except (OSError, http.client.HTTPException):
                pass
        option_names = ('stream_options', 'streamoptions', 'stream options', 'include_usage')
        if not retryable or not any(field in error for field in option_names):
            return reply, error
        close_reply = getattr(reply, 'close', None)
        if close_reply:
            close_reply()
        server.close()
        del body['stream_options']


def _estimate_api_usage(messages, output_text, thought_text, calls=(), tool_schemas=None):
    if metering.has_counts():
        return
    input_parts = []
    for message in messages:
        content = message.get('content')
        if isinstance(content, str):
            input_parts.append(content)
        elif isinstance(content, list):
            input_parts.extend(part['text'] for part in content
                               if isinstance(part, dict) and isinstance(part.get('text'), str))
        if message.get('tool_calls'):
            input_parts.append(json.dumps(message['tool_calls'], ensure_ascii=False))
    if tool_schemas:
        input_parts.append(json.dumps(tool_schemas, ensure_ascii=False))
    output_parts = [output_text] if isinstance(output_text, str) else []
    output_parts.extend(call['name'] + '\n' + call['raw_arguments'] for call in calls)
    metering.record_estimated_if_missing('\n'.join(input_parts), '\n'.join(output_parts), thought_text)


def _consume_metered_sse(reply, messages, *, grok, on_delta, on_thought, cancel_check, capture_tools=False,
                         tool_schemas=None):
    thoughts = []

    def collect_thought(chunk):
        thoughts.append(chunk)
        if on_thought:
            on_thought(chunk)

    result = _consume_sse_stream(
        reply, grok=grok, on_delta=on_delta, on_thought=collect_thought,
        capture_tools=capture_tools, cancel_check=cancel_check,
    )
    text, calls = result if capture_tools else (result, ())
    _estimate_api_usage(messages, text, ''.join(thoughts), calls, tool_schemas)
    return result


def _consume_sse_stream(reply, *, grok=False, on_delta=None, on_thought=None, capture_tools=False, cancel_check=None):
    """解析 OpenAI / OpenCode / Grok SSE 流，边收边推流正文与深度思考，并汇总全文、tool_calls 与用量。"""
    splitter = ThinkTagSplitter(on_text=on_delta, on_thought=on_thought)
    thought_emitted = False
    tool_acc = {}  # index -> {'id': ..., 'name': ..., 'args': [...]}
    grok_calls = []
    completed_response = None
    total_bytes = 0

    def emit_thought(chunk):
        nonlocal thought_emitted
        if isinstance(chunk, str) and chunk:
            thought_emitted = True
            if on_thought:
                on_thought(chunk)

    while True:
        if cancel_check and cancel_check():
            raise ProviderError('任务已被用户手动停止。')
        raw_line = reply.readline(131_072)
        if cancel_check and cancel_check():
            raise ProviderError('任务已被用户手动停止。')
        if not raw_line:
            break
        total_bytes += len(raw_line)
        if total_bytes > 8_000_000:
            break
        line = raw_line.decode('utf-8', errors='replace').strip()
        if not line or line.startswith(':') or not line.startswith('data:'):
            continue
        payload = line[5:].strip()
        if payload == '[DONE]':
            break
        try:
            evt = json.loads(payload)
        except ValueError:
            continue
        if not isinstance(evt, dict):
            continue
        if grok:
            etype = evt.get('type')
            if etype in ('response.reasoning_summary_text.delta', 'response.reasoning_text.delta', 'response.reasoning.delta'):
                emit_thought(evt.get('delta'))
            elif etype == 'response.output_text.delta' and isinstance(evt.get('delta'), str) and evt['delta']:
                splitter.feed(evt['delta'])
            elif capture_tools and etype == 'response.output_item.done':
                item = evt.get('item') or {}
                if isinstance(item, dict) and item.get('type') == 'function_call':
                    grok_calls.append({
                        'id': item.get('call_id') or item.get('id') or f'call_{len(grok_calls)}',
                        'name': str(item.get('name') or ''),
                        'arguments': _parse_tool_args(item.get('arguments')),
                        'raw_arguments': str(item.get('arguments') or '{}'),
                    })
            elif etype == 'response.completed' and isinstance(evt.get('response'), dict):
                completed_response = evt['response']
        else:
            if evt.get('usage') or evt.get('model'):
                metering.api_report(evt)
            choices = evt.get('choices') or []
            if choices and isinstance(choices[0], dict):
                delta_obj = choices[0].get('delta') or {}
                reason_delta = delta_obj.get('reasoning_content') or delta_obj.get('reasoning') or delta_obj.get('thought')
                if isinstance(reason_delta, str) and reason_delta:
                    emit_thought(reason_delta)
                delta_text = delta_obj.get('content')
                if isinstance(delta_text, str) and delta_text:
                    splitter.feed(delta_text)
                if capture_tools and isinstance(delta_obj.get('tool_calls'), list):
                    for tc in delta_obj['tool_calls']:
                        if not isinstance(tc, dict):
                            continue
                        idx = tc.get('index', 0)
                        slot = tool_acc.setdefault(idx, {'id': '', 'name': '', 'args': []})
                        if tc.get('id'):
                            slot['id'] = str(tc['id'])
                        fn = tc.get('function') or {}
                        if isinstance(fn, dict):
                            if fn.get('name'):
                                slot['name'] += str(fn['name'])
                            if fn.get('arguments'):
                                slot['args'].append(str(fn['arguments']))
    full_text, _ = splitter.flush()
    if grok and completed_response:
        metering.api_report(completed_response)
        if not thought_emitted:
            extra_reason = _extract_reasoning_items(completed_response.get('output'))
            if extra_reason:
                emit_thought(extra_reason)
        if not full_text:
            clean_resp, tag_th = split_think_tags(responses_text(completed_response))
            if tag_th and not thought_emitted:
                emit_thought(tag_th)
            full_text = clean_resp or responses_text(completed_response)
        if capture_tools and not grok_calls:
            for item in completed_response.get('output', []):
                if isinstance(item, dict) and item.get('type') == 'function_call':
                    grok_calls.append({
                        'id': item.get('call_id') or item.get('id') or f'call_{len(grok_calls)}',
                        'name': str(item.get('name') or ''),
                        'arguments': _parse_tool_args(item.get('arguments')),
                        'raw_arguments': str(item.get('arguments') or '{}'),
                    })
        return (full_text, grok_calls) if capture_tools else full_text
    if not capture_tools:
        return full_text
    calls = []
    for idx in sorted(tool_acc):
        slot = tool_acc[idx]
        if slot['name']:
            raw_a = ''.join(slot['args']) or '{}'
            calls.append({
                'id': slot['id'] or f'call_{idx}',
                'name': slot['name'],
                'arguments': _parse_tool_args(raw_a),
                'raw_arguments': raw_a,
            })
    return full_text, calls


def api_chat_step(role, messages, read_key, tool_schemas=None):
    """支持原生 OpenAI Function Calling（tools / tool_calls）与实时流式的单步模型调用。"""
    root = api_base(role)
    address = https_endpoint(root)
    key = read_key(role) or os.environ.get(role.api_key_env or PROVIDERS[role.provider].get('key_env', ''), '')
    if not key:
        raise ProviderError(f'请在连接设置中填写 {PROVIDERS[role.provider]["name"]} 的 API Key。')
    grok = role.provider == 'grok'
    stream_cb = getattr(role, 'stream_reply', None)
    thought_cb = getattr(role, 'stream_thought', None)
    cancel_check = getattr(role, 'cancel_check', None)
    on_cancel_hook = getattr(role, 'on_cancel_hook', None)
    if cancel_check and cancel_check():
        raise ProviderError('任务已被用户手动停止。')
    want_stream = stream_cb is not None
    outbound, has_images = _format_api_messages(messages, grok=grok)
    path = address.path.rstrip('/') + ('/responses' if grok else '/chat/completions')
    if grok:
        body = {'model': role.model, 'input': outbound, 'store': False}
        if want_stream:
            body['stream'] = True
        if tool_schemas:
            body['tools'] = [
                {
                    'type': 'function',
                    'name': t['function']['name'],
                    'description': t['function'].get('description', ''),
                    'parameters': t['function'].get('parameters', {'type': 'object', 'properties': {}}),
                }
                for t in tool_schemas if t.get('type') == 'function'
            ]
    else:
        body = {'model': role.model, 'messages': outbound, 'stream': want_stream}
        if want_stream:
            body['stream_options'] = {'include_usage': True}
        if tool_schemas:
            body['tools'] = tool_schemas
            body['tool_choice'] = 'auto'
    if role.thinking:
        if grok:
            body['reasoning'] = {'effort': role.thinking}
        else:
            body['reasoning_effort'] = role.thinking
    server = http.client.HTTPSConnection(address.hostname, address.port or 443, timeout=180)
    resp_ref = [None]
    safe_delta = (lambda c: None if (cancel_check and cancel_check()) else stream_cb(c)) if stream_cb else None
    safe_thought = (lambda c: None if (cancel_check and cancel_check()) else thought_cb(c)) if thought_cb else None
    headers = {'Authorization': f'Bearer {key}', 'Content-Type': 'application/json'}
    if want_stream:
        headers['Accept'] = 'text/event-stream, application/json'
    if role.provider == 'opencode':
        if not role.session_id:
            raise ProviderError('OpenCode Go 请求缺少会话标识。')
        headers.update({'User-Agent': 'AgyWorkbench/0.7', 'x-opencode-session': role.session_id})

    def _exec():
        try:
            reply, err_body = _post_api_request(
                server, path, body, headers, resp_ref, cancel_check, read_error=bool(tool_schemas),
            )
            if 300 <= reply.status < 400:
                raise ProviderError('API 返回重定向，工作台已停止发送。')
            if reply.status != 200:
                if has_images and reply.status in (400, 415, 422):
                    raise VisionNotSupportedError(f'当前模型暂不支持直接识图（HTTP {reply.status}）。')
                if tool_schemas and reply.status in (400, 422) and ('tool' in err_body or 'function' in err_body or 'unsupported' in err_body or 'invalid' in err_body):
                    raise ToolsNotSupportedError(f'当前模型接口暂不支持原生 Function Calling（HTTP {reply.status}）。')
                raise ProviderError(f'API 返回 HTTP {reply.status}。请检查 Key、模型和账号额度。')
            if want_stream:
                get_hdr = getattr(reply, 'getheader', lambda *_: '')
                ctype = (get_hdr('Content-Type') or '').lower()
                if 'text/event-stream' in ctype:
                    text, calls = _consume_metered_sse(
                        reply, messages, grok=grok, on_delta=safe_delta, on_thought=safe_thought,
                        capture_tools=True, cancel_check=cancel_check, tool_schemas=tool_schemas,
                    )
                    return {'text': text, 'tool_calls': calls}
            data = json.loads(reply.read(4_000_000))
            metering.api_report(data)
            calls = []
            raw_thought = ''
            if grok:
                raw_text = responses_text(data)
                raw_thought = _extract_reasoning_items(data.get('output'))
                for item in data.get('output', []):
                    if isinstance(item, dict) and item.get('type') == 'function_call':
                        calls.append({
                            'id': item.get('call_id') or item.get('id') or f'call_{len(calls)}',
                            'name': str(item.get('name') or ''),
                            'arguments': _parse_tool_args(item.get('arguments')),
                            'raw_arguments': str(item.get('arguments') or '{}'),
                        })
            else:
                msg = data['choices'][0]['message']
                raw_text = msg.get('content') or ''
                r_val = msg.get('reasoning_content') or msg.get('reasoning') or msg.get('thought') or ''
                raw_thought = r_val if isinstance(r_val, str) else ''
                for idx, tc in enumerate(msg.get('tool_calls') or ()):
                    fn = (tc or {}).get('function') or {}
                    raw_a = fn.get('arguments') or '{}'
                    if fn.get('name'):
                        calls.append({
                            'id': tc.get('id') or f'call_{idx}',
                            'name': str(fn['name']),
                            'arguments': _parse_tool_args(raw_a),
                            'raw_arguments': raw_a if isinstance(raw_a, str) else json.dumps(raw_a, ensure_ascii=False),
                        })
            clean_text, tag_thought = split_think_tags(raw_text) if isinstance(raw_text, str) else ('', '')
            text = clean_text if clean_text or not raw_text else raw_text
            full_thought = '\n'.join(p for p in (raw_thought, tag_thought) if p.strip())
            if safe_thought and full_thought:
                safe_thought(full_thought)
            if want_stream and isinstance(text, str) and text and safe_delta:
                safe_delta(text)
            _estimate_api_usage(messages, clean_text, full_thought, calls, tool_schemas)
            return {'text': text if isinstance(text, str) else '', 'tool_calls': calls}
        except ProviderError:
            raise
        except (ValueError, KeyError, TypeError, IndexError, AttributeError) as exc:
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。') from exc
            raise ProviderError('API 响应缺少可用文本。') from exc
        except (OSError, http.client.HTTPException) as exc:
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。') from exc
            raise ProviderError('API 连接失败或响应超时。') from exc
        finally:
            server.close()

    return run_cancellable_call(
        _exec,
        cancel_check=cancel_check,
        on_cancel_hook=on_cancel_hook,
        abort_fn=lambda: _abort_http_conn(server, resp_ref),
    )


def api_chat(role, messages, read_key):
    root = api_base(role)
    address = https_endpoint(root)
    key = read_key(role) or os.environ.get(role.api_key_env or PROVIDERS[role.provider].get('key_env', ''), '')
    if not key:
        raise ProviderError(f'请在连接设置中填写 {PROVIDERS[role.provider]["name"]} 的 API Key。')
    grok = role.provider == 'grok'
    stream_cb = getattr(role, 'stream_reply', None)
    thought_cb = getattr(role, 'stream_thought', None)
    cancel_check = getattr(role, 'cancel_check', None)
    on_cancel_hook = getattr(role, 'on_cancel_hook', None)
    if cancel_check and cancel_check():
        raise ProviderError('任务已被用户手动停止。')
    want_stream = stream_cb is not None
    outbound, has_images = _format_api_messages(messages, grok=grok)
    path = address.path.rstrip('/') + ('/responses' if grok else '/chat/completions')
    body = ({'model': role.model, 'input': outbound, 'store': False} if grok
            else {'model': role.model, 'messages': outbound, 'stream': want_stream})
    if want_stream:
        if grok:
            body['stream'] = True
        else:
            body['stream_options'] = {'include_usage': True}
    if role.thinking:
        if grok:
            body['reasoning'] = {'effort': role.thinking}
        else:
            body['reasoning_effort'] = role.thinking
    server = http.client.HTTPSConnection(address.hostname, address.port or 443, timeout=180)
    resp_ref = [None]
    safe_delta = (lambda c: None if (cancel_check and cancel_check()) else stream_cb(c)) if stream_cb else None
    safe_thought = (lambda c: None if (cancel_check and cancel_check()) else thought_cb(c)) if thought_cb else None
    headers = {'Authorization': f'Bearer {key}', 'Content-Type': 'application/json'}
    if want_stream:
        headers['Accept'] = 'text/event-stream, application/json'
    if role.provider == 'opencode':
        if not role.session_id:
            raise ProviderError('OpenCode Go 请求缺少会话标识。')
        headers.update({'User-Agent': 'AgyWorkbench/0.7', 'x-opencode-session': role.session_id})

    def _exec():
        try:
            reply, _ = _post_api_request(server, path, body, headers, resp_ref, cancel_check)
            if 300 <= reply.status < 400:
                raise ProviderError('API 返回重定向，工作台已停止发送。')
            if reply.status != 200:
                if has_images and reply.status in (400, 415, 422):
                    raise ProviderError(f'当前模型暂不支持直接识图（HTTP {reply.status}）。请点下方「✦ 智能引擎」切换支持视觉的模型，或改发文字/文档。')
                raise ProviderError(f'API 返回 HTTP {reply.status}。请检查 Key、模型和账号额度。')
            if want_stream:
                get_hdr = getattr(reply, 'getheader', lambda *_: '')
                ctype = (get_hdr('Content-Type') or '').lower()
                if 'text/event-stream' in ctype:
                    return _consume_metered_sse(
                        reply, messages, grok=grok, on_delta=safe_delta, on_thought=safe_thought,
                        cancel_check=cancel_check,
                    )
            data = json.loads(reply.read(4_000_000))
            metering.api_report(data)
            if grok:
                raw_text = responses_text(data)
                raw_thought = _extract_reasoning_items(data.get('output'))
            else:
                msg = data['choices'][0]['message']
                raw_text = msg['content']
                r_val = msg.get('reasoning_content') or msg.get('reasoning') or msg.get('thought') or ''
                raw_thought = r_val if isinstance(r_val, str) else ''
            clean_text, tag_thought = split_think_tags(raw_text) if isinstance(raw_text, str) else ('', '')
            text = clean_text if clean_text or not raw_text else raw_text
            full_thought = '\n'.join(p for p in (raw_thought, tag_thought) if p.strip())
            if safe_thought and full_thought:
                safe_thought(full_thought)
            if want_stream and isinstance(text, str) and text and safe_delta:
                safe_delta(text)
            _estimate_api_usage(messages, clean_text, full_thought)
            return text
        except ProviderError:
            raise
        except (ValueError, KeyError, TypeError, IndexError, AttributeError) as exc:
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。') from exc
            raise ProviderError('API 响应缺少可用文本。') from exc
        except (OSError, http.client.HTTPException) as exc:
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。') from exc
            raise ProviderError('API 连接失败或响应超时。') from exc
        finally:
            server.close()

    return run_cancellable_call(
        _exec,
        cancel_check=cancel_check,
        on_cancel_hook=on_cancel_hook,
        abort_fn=lambda: _abort_http_conn(server, resp_ref),
    )


def codex_binary():
    explicit = os.environ.get('AGY_CODEX_CLI')
    found = shutil.which(explicit or ('codex.exe' if os.name == 'nt' else 'codex'))
    if found:
        return found
    if os.name == 'nt' and not explicit and os.environ.get('LOCALAPPDATA'):
        folder = Path(os.environ['LOCALAPPDATA']) / 'OpenAI/Codex/bin'
        items = list(folder.glob('*/codex.exe'))
        if items:
            return str(max(items, key=lambda item: item.stat().st_mtime))
    raise ProviderError('找不到 Codex CLI。安装后可用 AGY_CODEX_CLI 指定可执行文件。')


class CodexServer(ACP):
    def __init__(self, cwd, *, permission_handler=None, cancel_check=None):
        super().__init__(
            codex_binary(),
            cwd,
            arguments=['app-server', '--listen', 'stdio://'],
            name='Codex App Server',
            permission_handler=permission_handler,
            cancel_check=cancel_check,
        )

    def initialize(self):
        self.request('initialize', {'clientInfo': {'name': 'agy_workbench', 'version': '0.4.0'},
                                    'capabilities': {'experimentalApi': True}})
        self.send({'method': 'initialized'})

    def answer_agent(self, packet, on_update):
        if 'id' not in packet:
            if on_update:
                on_update(packet)
            return
        method = packet.get('method', '')
        if method in ('item/commandExecution/requestApproval', 'item/fileChange/requestApproval'):
            params = packet.get('params') or {}
            self.permission_requested = True
            decision = 'decline'
            if self.permission_handler:
                try:
                    approved = self.permission_handler({'method': method, **params})
                    if approved:
                        decision = 'accept'
                except Exception:
                    decision = 'decline'
            if decision != 'accept':
                self.permission_denied = True
            self.send({'id': packet['id'], 'result': {'decision': decision}})
        else:
            self.send({'id': packet['id'], 'error': {'code': -32601, 'message': 'Managed by Workbench approval'}})

    def next_notification(self, callback, timeout):
        deadline = time.monotonic() + timeout
        while True:
            if self.cancel_check and self.cancel_check():
                raise ProviderError('你已主动停止本次任务。')
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise ProviderError('Codex 回合等待超时。')
            try:
                frame = self.inbox.get(timeout=min(remaining, 0.25))
            except queue.Empty:
                continue
            if frame is None:
                if self.cancel_check and self.cancel_check():
                    raise ProviderError('你已主动停止本次任务。')
                raise ProviderError('Codex App Server 提前退出。')
            wait_dt = 0.0
            if 'method' in frame:
                t0 = time.monotonic()
                self.answer_agent(frame, callback)
                wait_dt = max(0.0, time.monotonic() - t0)
            return wait_dt


def catalog(client, cwd):
    result = client.request('skills/list', {'cwds': [cwd]}, timeout=15)
    skills = {}
    for entry in result.get('data', []):
        for row in entry.get('skills', []):
            if row.get('enabled') is False or not row.get('path') or not row.get('name'):
                continue
            path = str(row['path'])
            skills[path] = {'name': str(row['name']), 'path': path, 'description': str(row.get('description') or '')[:350]}
    return list(skills.values())


def codex_skills(cwd):
    with tempfile.TemporaryDirectory(prefix='agy-codex-skills-') as folder:
        client = CodexServer(folder)
        try:
            client.initialize()
            return catalog(client, cwd or folder)
        finally:
            client.close()


def codex_chat(role, messages, schema=None):
    allow_cu = bool(getattr(role, 'allow_computer_use', False))
    perm_handler = getattr(role, 'permission_handler', None)
    cancel_check = getattr(role, 'cancel_check', None)
    with tempfile.TemporaryDirectory(prefix='agy-codex-') as folder:
        cwd = role.workspace or folder
        client = CodexServer(folder, permission_handler=perm_handler, cancel_check=cancel_check)
        try:
            client.initialize()
            settings = {
                'cwd': cwd,
                'approvalPolicy': 'on-request' if (allow_cu and perm_handler) else 'never',
                'sandbox': 'workspace-write' if allow_cu else 'read-only',
                'ephemeral': True,
            }
            if role.model:
                settings['model'] = role.model
            start = client.request('thread/start', settings, timeout=25)
            thread = start['thread']['id']
            metering.reported_model(start.get('model'))
            text = '\n\n'.join(f'[{m["role"]}]\n{m["content"]}' for m in messages)
            if isinstance(start.get('model'), str):
                text = ('[运行信息]\nCodex App Server 为本次会话返回的模型 ID 是 '
                        + start['model'] + '。用户询问型号时请给出此完整 ID。\n\n' + text)
            inputs = [{'type': 'text', 'text': text}]
            for msg in messages:
                for img in (msg.get('_images') or ()):
                    if img.get('path'):
                        inputs.append({'type': 'localImage', 'path': img['path']})
            if role.skills:
                available = {item['path']: item for item in catalog(client, cwd)}
                for path in role.skills:
                    if path not in available:
                        raise ProviderError('所选 Codex Skill 在当前项目不可用。请刷新技能列表。')
                    inputs.append({'type': 'skill', 'name': available[path]['name'], 'path': path})
            turn_args = {'threadId': thread, 'input': inputs}
            if role.thinking:
                turn_args['effort'] = role.thinking
            if schema:
                turn_args['outputSchema'] = schema
            completed = []
            messages_out = []
            thoughts = []
            errors = []
            thought_cb = getattr(role, 'stream_thought', None)

            def watch(frame):
                method, params = frame.get('method'), frame.get('params', {})
                if params.get('threadId') != thread:
                    return
                if method == 'thread/tokenUsage/updated':
                    counts = (params.get('tokenUsage') or {}).get('total') or {}
                    # Each adapter invocation starts a fresh ephemeral thread. Notifications are snapshots.
                    metering.record(input=counts.get('inputTokens'), rate_base=counts.get('inputTokens'),
                                    output=counts.get('outputTokens'), read=counts.get('cachedInputTokens'),
                                    write=counts.get('cacheWriteInputTokens'),
                                    thought=counts.get('reasoningOutputTokens'))
                elif method == 'model/rerouted':
                    metering.reported_model(params.get('toModel'))
                item = params.get('item', {})
                if method in ('item/reasoning/summaryTextDelta', 'item/reasoning/textDelta', 'item/reasoning/delta'):
                    delta_r = params.get('delta')
                    if isinstance(delta_r, str) and delta_r:
                        thoughts.append(delta_r)
                        if thought_cb:
                            thought_cb(delta_r)
                if method == 'item/agentMessage/delta' and role.stream_reply and isinstance(params.get('delta'), str):
                    role.stream_reply(params['delta'])
                if method == 'item/started' and role.native_event:
                    label = {'commandExecution': '执行命令', 'fileChange': '文件操作',
                             'mcpToolCall': '调用 MCP', 'webSearch': '搜索网页'}.get(item.get('type'))
                    if label:
                        role.native_event('Codex · ' + label)
                if method == 'item/completed' and item.get('type') == 'reasoning' and not thoughts:
                    extra = _extract_reasoning_items([item])
                    if extra:
                        thoughts.append(extra)
                        if thought_cb:
                            thought_cb(extra)
                if method == 'item/completed' and item.get('type') == 'agentMessage':
                    messages_out.append(item.get('text', ''))
                if method == 'error' and params.get('willRetry') is not True:
                    errors.append(params.get('error', {}).get('message', ''))
                if method == 'turn/completed':
                    completed.append(params.get('turn', {}))

            client.request('turn/start', turn_args, on_update=watch, timeout=25)
            idle_span = 300.0 if allow_cu else 180.0
            now_t = time.monotonic()
            max_deadline = now_t + 1800.0
            idle_deadline = now_t + idle_span
            while not completed:
                now_t = time.monotonic()
                pending = min(max_deadline - now_t, idle_deadline - now_t)
                if pending <= 0:
                    raise ProviderError('Codex 回合等待超时。')
                wait_dt = client.next_notification(watch, pending) or 0.0
                max_deadline += wait_dt
                idle_deadline = time.monotonic() + idle_span
            if completed[0].get('status') != 'completed':
                error = completed[0].get('error') or {}
                message = error.get('message') or (errors[-1] if errors else '回合未完成')
                raise ProviderError(f'Codex：{message[:240]}')
            result = next((part for part in reversed(messages_out) if part.strip()), '')
            metering.record_estimated_if_missing(text, '\n'.join(messages_out), ''.join(thoughts))
            return result
        finally:
            client.close()
