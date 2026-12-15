"""Native Codex and hosted API adapters used alongside Antigravity ACP."""

from collections import deque
from contextlib import contextmanager, nullcontext, ExitStack
import http.client
import json
import os
from pathlib import Path
import queue
import re
import shutil
import socket
import subprocess
import tempfile
import threading
import time
from urllib.parse import urlsplit

import metering
from providers import (ACP, ProviderError, ThinkTagSplitter, _finish_cli_job, _spawn_cli,
                       cli_setting as _cli_setting, resolve_cli_command, run_cancellable_call,
                       split_think_tags)


PROVIDERS = {
    'acp': {'name': 'Antigravity ACP', 'cloud': True, 'model': 'gemini-4-hydrogen', 'thinking': 'low'},
    'codex': {'name': 'Codex App Server', 'cloud': True},
    'claude_code': {'name': 'Claude Code 原厂订阅', 'cloud': True, 'model': 'sonnet'},
    'deepseek_harness': {'name': 'DeepSeek Harness 原厂引擎', 'cloud': True, 'model': 'default'},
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
        'portal_url': 'https://cloud.siliconflow.cn/i/DeG8SDq5',
        'referral_note': '含作者邀请码，新用户注册双方均可获赠官方免费额度（完全自愿）',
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
    server = http.client.HTTPSConnection(address.hostname, address.port or 443, timeout=600)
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
    server = http.client.HTTPSConnection(address.hostname, address.port or 443, timeout=600)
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
    explicit = _cli_setting('AGY_CODEX_CLI') or _cli_setting('CODEX_CLI')
    found = resolve_cli_command(explicit or ('codex.exe' if os.name == 'nt' else 'codex'))
    if found:
        return found
    if os.name == 'nt' and not explicit and os.environ.get('LOCALAPPDATA'):
        folder = Path(os.environ['LOCALAPPDATA']) / 'OpenAI/Codex/bin'
        if folder.is_absolute() and not folder.drive.startswith('\\\\'):
            try:
                items = [p for p in folder.glob('*/codex.exe') if p.is_file()]
                if items:
                    return str(max(items, key=lambda item: item.stat().st_mtime))
            except OSError:
                pass
    if os.name == 'nt' and not explicit:
        npm = resolve_cli_command('codex.cmd', extra_dirs=(Path(os.environ.get('APPDATA', '')) / 'npm',))
        if npm:
            return npm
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
            idle_span = 900.0
            now_t = time.monotonic()
            max_deadline = now_t + 3600.0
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


def _native_cli_binary(env_var, default=''):
    """Desktop adapters launch executables directly. A configured path takes precedence."""
    explicit = _cli_setting(env_var)
    extra = ()
    if os.name == 'nt' and not explicit:
        if env_var == 'DSH_CLI' and (desktop := _dsh_desktop_binary()):
            return desktop
        extra = (Path(os.environ.get('APPDATA', '')) / 'npm', Path.home() / '.local' / 'bin',
                 Path(os.environ.get('LOCALAPPDATA', '')) / 'Programs' / 'claude-code')
    return resolve_cli_command(explicit or default, extra_dirs=extra) or ''


def _resolve_cli_binary(env_var: str, *names: str) -> str:
    """P2P 启动器也支持脚本入口。桌面聊天直接启动可执行文件，使用 _native_cli_binary。"""
    env_val = _cli_setting(env_var)
    if env_val:
        p = Path(env_val)
        if p.is_file():
            return str(p)
        found = shutil.which(env_val)
        if found:
            return found

    candidates = []
    for name in names:
        hit = shutil.which(name)
        if hit:
            candidates.append(hit)
    if os.name == 'nt':
        roaming = os.environ.get('APPDATA', '')
        local_app = os.environ.get('LOCALAPPDATA', '')
        extra_dirs = [
            Path(roaming) / 'npm',
            Path(local_app) / 'Programs' / 'claude-code',
            Path.home() / '.local' / 'bin',
        ]
        for d in extra_dirs:
            for name in names:
                for ext in ('.exe', '.cmd', '.bat'):
                    cand = d / f'{name}{ext}'
                    if cand.is_file():
                        candidates.append(str(cand))

    for hit in candidates:
        if os.name == 'nt' and hit.lower().endswith('.ps1'):
            sib = Path(hit).with_suffix('.cmd')
            if sib.is_file():
                return str(sib)
        if not hit.lower().endswith('.ps1'):
            return hit
    return candidates[0] if candidates else ''


def _terminate_proc_tree(proc):
    if proc is None or proc.poll() is not None:
        return
    try:
        if os.name == 'nt':
            subprocess.run(
                ['taskkill', '/PID', str(proc.pid), '/T', '/F'],
                capture_output=True, timeout=3, check=True,
                creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0),
            )
        else:
            proc.terminate()
        proc.wait(timeout=1)
    except (OSError, subprocess.SubprocessError):
        try:
            proc.kill()
            proc.wait(timeout=1)
        except (OSError, subprocess.SubprocessError):
            pass


def _check_stopped(role):
    check = getattr(role, 'cancel_check', None)
    if check and check():
        raise ProviderError('你已主动停止本次任务。')


def _cli_failure(name, detail=''):
    # Do not store raw stderr in conversation history: some CLIs echo their inputs.
    message = detail.lower()
    if any(s in message for s in ('unknown option', 'unknown argument', 'unrecognized option', 'unknown profile')):
        if name == 'Claude Code' and '--restricted' in message:
            return ProviderError('请将 Claude Code 更新到 2.1.248 或更高版本，或关闭工作区访问后继续聊天。')
        return ProviderError(f'{name} 不支持所需的受限调用参数，请更新官方 CLI 后重试。')
    if name == 'DeepSeek Harness':
        # A local transport failure is not proof that the desktop account signed out.
        if re.search(r'\b(?:quota|insufficient|rate limit|429|credits)\b', message) or '额度不足' in message:
            return ProviderError('DeepSeek Harness 额度不足或请求受限，请检查额度或稍后重试。')
        if any(key in message for key in ('account_sign_in_required', 'sign in to deepseek',
                                           'not logged in', 'login required', '未登录', '登录已过期')):
            return ProviderError('DeepSeek Harness 未能使用已保存的账号授权。请确认桌面端当前账号和模型可用，再重试。')
        if re.search(r'\b(?:401|403|unauthorized|forbidden)\b', message):
            return ProviderError('DeepSeek Harness 拒绝了本次授权，请检查当前连接和模型权限。')
        return ProviderError('DeepSeek Harness 调用失败，请检查本机入口与模型设置。')
    if any(s in message for s in ('login', 'log in', 'sign in', 'authenticate', 'unauthorized', '401')):
        return ProviderError(f'{name} 需要登录，请先在官方客户端登录，再重试本轮。')
    if any(s in message for s in ('insufficient', 'quota', 'credits', 'rate limit', '429')):
        return ProviderError(f'{name} 额度不足或请求受限，请在官方客户端查看可用额度。')
    return ProviderError(f'{name} 执行失败，请检查官方 CLI 版本及登录状态。')


@contextmanager
def _cli_output(role, name, argv, cwd, prompt=None, *, idle_seconds=900, total_seconds=3600, extra_env=None):
    """Drain both pipes while writing stdin, including when a large prompt blocks a pipe."""
    _check_stopped(role)
    env = dict(os.environ)
    if extra_env:
        env.update(extra_env)
    env.setdefault('PYTHONUTF8', '1')
    env.setdefault('NO_COLOR', '1')
    try:
        proc = _spawn_cli(
            argv, cwd=cwd, stdin=subprocess.PIPE if prompt is not None else subprocess.DEVNULL,
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding='utf-8',
            errors='replace', env=env, creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0),
        )
    except OSError as exc:
        raise ProviderError(f'无法启动 {name}，请检查程序和工作目录是否仍可用。') from exc

    lines = queue.Queue(maxsize=128)
    stopping = threading.Event()
    errors = deque(maxlen=8)
    cancelled = threading.Event()

    def on_cancel():
        # Toolbox fires hooks synchronously. Wake the reader, without blocking the caller.
        cancelled.set()
        try:
            lines.put_nowait(None)
        except queue.Full:
            pass

    def post(value):
        while not stopping.is_set():
            try:
                lines.put(value, timeout=.1)
                break
            except queue.Full:
                continue

    def pump_stdout():
        try:
            for line in proc.stdout:
                if stopping.is_set():
                    return
                post(line)
        except (OSError, ValueError):
            post(ProviderError(f'{name} 输出中断。'))
        finally:
            post(None)

    def pump_stderr():
        try:
            for line in proc.stderr:
                errors.append(line[-512:])
        except (OSError, ValueError):
            pass

    def write_input():
        try:
            with proc.stdin:
                proc.stdin.write(prompt)
        except (OSError, ValueError):
            pass  # Early rejection is reported via the child process exit code.

    def read():
        now = time.monotonic()
        deadline, idle = now + total_seconds, now + idle_seconds
        while True:
            _check_stopped(role)
            if time.monotonic() > min(deadline, idle):
                raise ProviderError(f'{name} 等待超时，请检查本机引擎状态。')
            try:
                line = lines.get(timeout=.1)
            except queue.Empty:
                continue
            _check_stopped(role)
            if cancelled.is_set():
                raise ProviderError('你已主动停止本次任务。')
            if line is None:
                break
            if isinstance(line, Exception):
                raise line
            idle = time.monotonic() + idle_seconds
            yield line

        # stdout EOF alone is not a successful exit.
        until = time.monotonic() + 5
        while proc.poll() is None:
            _check_stopped(role)
            if time.monotonic() >= until:
                raise ProviderError(f'{name} 未按时退出。')
            time.sleep(.05)
        _check_stopped(role)
        if cancelled.is_set():
            raise ProviderError('你已主动停止本次任务。')
        if proc.returncode:
            readers[1].join(timeout=.3)
            raise _cli_failure(name, ''.join(list(errors)))

    readers = [threading.Thread(target=pump_stdout, daemon=True),
               threading.Thread(target=pump_stderr, daemon=True)]
    if prompt is not None:
        readers.append(threading.Thread(target=write_input, daemon=True))
    register = getattr(role, 'on_cancel_hook', None)
    unhook = None
    completed = False
    try:
        if register:
            unhook = register(on_cancel)
        if cancelled.is_set():
            raise ProviderError('你已主动停止本次任务。')
        for thread in readers:
            thread.start()
        yield read()
        completed = True
    finally:
        if unhook:
            unhook()
        stopping.set()
        stopped = _finish_cli_job(proc, stop=not completed or proc.poll() is None)
        if stopped:
            try:
                proc.wait(timeout=1)
            except subprocess.TimeoutExpired:
                _terminate_proc_tree(proc)
        else:
            _terminate_proc_tree(proc)
        for thread, pipe in zip(readers, (proc.stdout, proc.stderr, proc.stdin)):
            if thread.ident is not None:
                thread.join(timeout=.5)
            if pipe and not thread.is_alive():
                try:
                    pipe.close()
                except (OSError, ValueError):
                    pass


def _emit_cli_tool(callback, provider, name):
    if not callback or not isinstance(name, str):
        return
    # Only a tool identifier belongs in the timeline, never its input or output.
    name = name.strip()
    if name and len(name) <= 96 and all(ch.isalnum() or ch in '._:-/' for ch in name):
        callback(f'{provider} · {name}')


def _compose_cli_prompt(messages: list[dict]) -> str:
    parts = []
    for msg in messages:
        role_tag = str(msg.get('role') or 'user').strip().lower()
        content = str(msg.get('content') or '').strip()
        if not content:
            continue
        if role_tag == 'system':
            parts.append(f'[系统角色与约束]\n{content}')
        elif role_tag == 'assistant':
            parts.append(f'[历史助手回复]\n{content}')
        else:
            parts.append(f'[用户消息]\n{content}')
    return '\n\n'.join(parts).strip()


def _extract_claude_usage(usage: dict):
    if not isinstance(usage, dict):
        return
    in_tok = usage.get('input_tokens')
    out_tok = usage.get('output_tokens')
    read_tok = usage.get('cache_read_input_tokens')
    write_tok = usage.get('cache_creation_input_tokens')
    total_in = None
    if isinstance(in_tok, int):
        total_in = in_tok + (read_tok if isinstance(read_tok, int) else 0) + (write_tok if isinstance(write_tok, int) else 0)
    metering.record(
        input=in_tok,
        rate_base=total_in,
        output=out_tok,
        read=read_tok,
        write=write_tok,
    )


def claude_code_chat(role, messages):
    """原生调用本机 Claude Code CLI（保留原厂 Claude Pro/Max 订阅登录，流式输出正文/思考/真实 Token 用量）。"""
    _check_stopped(role)
    exe = _native_cli_binary('CLAUDE_CLI', 'claude')
    if not exe:
        raise ProviderError('未找到 Claude Code，请在「设置 → 订阅与模型 → 本机 CLI」查看安装指引。')
    stream_cb = getattr(role, 'stream_reply', None)
    thought_cb = getattr(role, 'stream_thought', None)
    native_cb = getattr(role, 'native_event', None)

    prompt_text = _compose_cli_prompt(messages)
    cmd = [
        exe, '-p',
        '--output-format', 'stream-json',
        '--verbose',
        '--include-partial-messages',
        '--no-session-persistence',
        '--strict-mcp-config', '--disallowedTools', 'mcp__*',
        '--tools', 'Read,Glob,Grep' if role.workspace else '',
    ]
    if role.workspace:
        # Restricted mode also limits file reads and skips project hooks and plugins.
        cmd.extend(['--restricted', '--permission-mode', 'default'])
    mdl = (role.model or '').strip()
    if mdl and mdl.lower() not in ('default', 'auto'):
        cmd.extend(['--model', mdl])
    effort = str(role.thinking or '').strip().lower()
    if effort in ('low', 'medium', 'high', 'xhigh', 'max'):
        cmd.extend(['--effort', effort])

    scope = nullcontext(role.workspace) if role.workspace else tempfile.TemporaryDirectory(prefix='starbot-claude-')
    with scope as cwd:
        streamed_thoughts: list[str] = []
        final_result = None
        saw_stream_deltas = False
        sent_text = False
        reported_tools = set()

        def tool_started(block):
            tool_id = block.get('id')
            if isinstance(tool_id, str) and tool_id:
                if tool_id in reported_tools:
                    return
                reported_tools.add(tool_id)
            _emit_cli_tool(native_cb, 'Claude Code', block.get('name'))

        with _cli_output(role, 'Claude Code', cmd, cwd, prompt_text) as lines:
            for item in lines:
                line = item.strip()
                if not line:
                    continue
                try:
                    obj = json.loads(line)
                except ValueError:
                    raise ProviderError('Claude Code 的回复数据不完整，请检查 CLI 版本。') from None
                if not isinstance(obj, dict):
                    raise ProviderError('Claude Code 返回了无效的流式数据。')
                ev_type = str(obj.get('type') or '').lower()
                if final_result is not None and ev_type in ('stream_event', 'assistant', 'result'):
                    raise ProviderError('Claude Code 的回复顺序异常。')
                if ev_type == 'system':
                    if isinstance(obj.get('model'), str) and obj['model']:
                        metering.reported_model(obj['model'])
                elif ev_type == 'stream_event':
                    ev = obj.get('event') if isinstance(obj.get('event'), dict) else {}
                    etype = str(ev.get('type') or '').lower()
                    if etype == 'message_start':
                        msg_obj = ev.get('message') if isinstance(ev.get('message'), dict) else {}
                        if isinstance(msg_obj.get('model'), str) and msg_obj['model']:
                            metering.reported_model(msg_obj['model'])
                    elif etype == 'content_block_start':
                        block = ev.get('content_block')
                        if isinstance(block, dict) and block.get('type') == 'tool_use':
                            tool_started(block)
                    elif etype == 'content_block_delta':
                        delta = ev.get('delta') if isinstance(ev.get('delta'), dict) else {}
                        dtype = str(delta.get('type') or '').lower()
                        if dtype == 'text_delta' and isinstance(delta.get('text'), str) and delta['text']:
                            saw_stream_deltas = True
                            if stream_cb:
                                stream_cb(delta['text'])
                                sent_text = True
                        elif dtype == 'thinking_delta' and isinstance(delta.get('thinking'), str) and delta['thinking']:
                            streamed_thoughts.append(delta['thinking'])
                            if thought_cb:
                                thought_cb(delta['thinking'])
                elif ev_type == 'assistant':
                    msg_obj = obj.get('message') if isinstance(obj.get('message'), dict) else {}
                    if isinstance(msg_obj.get('model'), str) and msg_obj['model']:
                        metering.reported_model(msg_obj['model'])
                    _extract_claude_usage(msg_obj.get('usage') or {})
                    for block in (msg_obj.get('content') or ()):
                        if not isinstance(block, dict):
                            continue
                        btype = str(block.get('type') or '').lower()
                        if btype == 'text' and isinstance(block.get('text'), str) and block['text']:
                            if not saw_stream_deltas and stream_cb:
                                stream_cb(block['text'])
                                sent_text = True
                        elif btype == 'thinking' and isinstance(block.get('thinking'), str) and block['thinking']:
                            if not streamed_thoughts:
                                streamed_thoughts.append(block['thinking'])
                                if thought_cb:
                                    thought_cb(block['thinking'])
                        elif btype == 'tool_use':
                            tool_started(block)
                elif ev_type == 'result':
                    _extract_claude_usage(obj.get('usage') or {})
                    model_usage = obj.get('modelUsage')
                    if isinstance(model_usage, dict) and model_usage:
                        first_mdl = next(iter(model_usage.keys()), '')
                        if first_mdl:
                            metering.reported_model(first_mdl)
                    if obj.get('is_error', False) is not False or obj.get('subtype', 'success') != 'success':
                        raise _cli_failure('Claude Code', str(obj.get('result') or obj.get('error') or ''))
                    if not isinstance(obj.get('result'), str) or not obj['result'].strip():
                        raise ProviderError('Claude Code 未返回最终回复。')
                    final_result = obj['result'].strip()

        # An assistant message can be an intermediate tool step, even on a clean exit.
        if final_result is None:
            raise ProviderError('Claude Code 在返回最终回复前中断了。')
        if stream_cb and not sent_text:
            stream_cb(final_result)
        metering.record_estimated_if_missing(prompt_text, final_result, ''.join(streamed_thoughts))
        return final_result


def _dsh_health_ok(api_url: str, timeout: float = 1.5) -> bool:
    try:
        parsed = urlsplit(api_url)
        port = parsed.port
    except ValueError:
        return False
    host = (parsed.hostname or '').strip()
    if parsed.scheme != 'http' or host not in ('127.0.0.1', 'localhost') or port == 0:
        return False
    conn = http.client.HTTPConnection(host, port or 80, timeout=timeout)
    try:
        conn.request('GET', '/health')
        resp = conn.getresponse()
        resp.read(4096)
        return resp.status == 200
    except (OSError, http.client.HTTPException):
        return False
    finally:
        conn.close()


def _dsh_http_task(api_url: str, token: str, prompt_text: str, timeout_s: float = 300.0,
                   *, cancel_check=None, on_cancel_hook=None) -> dict:
    parsed = urlsplit(api_url)
    host = (parsed.hostname or '').strip()
    if parsed.scheme != 'http' or host not in ('127.0.0.1', 'localhost'):
        raise ProviderError('DeepSeek Harness 本地服务仅允许连接本机回环地址（127.0.0.1）。')
    port = parsed.port or 80
    path = parsed.path or '/task'
    body = json.dumps({'prompt': prompt_text, 'timeoutMs': int(timeout_s * 1000)}, ensure_ascii=False).encode('utf-8')
    headers = {
        'Content-Type': 'application/json; charset=utf-8',
        'X-Agent-Secret': token,
    }
    conn = http.client.HTTPConnection(host, port, timeout=timeout_s + 15.0)
    response = [None]

    def request():
        try:
            if cancel_check and cancel_check():
                raise ProviderError('你已主动停止本次任务。')
            conn.request('POST', path, body, headers)
            resp = response[0] = conn.getresponse()
            if resp.status in (401, 403):
                raise ProviderError('DeepSeek Harness 本机服务拒绝了连接，请检查本地服务的连接授权。')
            if not 200 <= resp.status < 300:
                raise ProviderError(f'DeepSeek Harness 本地服务返回 HTTP {resp.status}。')
            data = json.loads(resp.read(8_000_000))
            if not isinstance(data, dict):
                return {'ok': True, 'reply': str(data)}
            return data
        except ValueError as exc:
            raise ProviderError('DeepSeek Harness 本地服务返回了无效的数据。') from exc
        except (OSError, http.client.HTTPException) as exc:
            raise ProviderError('无法连接本机 DeepSeek Harness 服务。') from exc
        finally:
            conn.close()

    return run_cancellable_call(
        request, cancel_check=cancel_check, on_cancel_hook=on_cancel_hook,
        abort_fn=lambda: _abort_http_conn(conn, response),
    )


def _dsh_desktop_binary():
    """Locate the installed Windows desktop carrier, not a similarly named PATH forwarder."""
    if os.name != 'nt':
        return ''
    local = Path(os.environ.get('LOCALAPPDATA', ''))
    if not local.is_absolute() or local.drive.startswith('\\\\'):
        return ''
    app = local / 'Programs' / 'DeepSeek Harness'
    resources = app / 'resources'
    shim = resources / 'runtime' / 'cli' / 'bin' / 'dsh.cmd'
    try:
        if not (app / 'DeepSeek Harness.exe').is_file() or not (resources / 'app.asar').is_file():
            return ''
        with shim.open('r', encoding='utf-8-sig') as stream:
            command = stream.read(8192).replace('\\', '/').lower()
        if all(part in command for part in ('electron_run_as_node=1', 'deepseek harness.exe',
                '--expose-internals', 'app.asar/dsh/node_modules/@deepseek-ai/dsh-desktop-host/lib/cli.js')):
            return str(shim)
    except (OSError, ValueError):
        pass
    return ''


def _dsh_is_desktop(exe):
    return bool(exe and Path(exe).name.lower() == 'dsh.cmd' and Path(exe) == Path(_dsh_desktop_binary()))


def _dsh_prefer_cli(exe):
    # Explicit local service settings retain their old priority for ordinary chat.
    if _cli_setting('DSH_AGENT_API') or _cli_setting('DSH_AGENT_TOKEN_FILE'):
        return False
    if _cli_setting('DSH_HEADLESS_CLI'):
        return bool(_native_cli_binary('DSH_HEADLESS_CLI'))
    return _dsh_is_desktop(exe)


def _dsh_headless_binary(exe):
    """Only an explicit override, the desktop carrier or a matching npm package is eligible."""
    if _cli_setting('DSH_HEADLESS_CLI'):
        explicit = _native_cli_binary('DSH_HEADLESS_CLI')
        if not explicit:
            raise ProviderError('DSH_HEADLESS_CLI 指向的程序不可用，请检查路径。')
        return explicit
    if not exe:
        return ''
    if _dsh_is_desktop(exe):
        return str(exe)
    path = Path(exe).resolve()
    # npm symlinks on Unix point into the package. Windows shims sit next to node_modules.
    if path.name.lower() == 'dsh.cmd':
        package = path.parent / 'node_modules' / '@deepseek-ai' / 'dsh'
        try:
            with path.open('r', encoding='utf-8') as launcher:
                if '@deepseek-ai/dsh/' not in launcher.read(8192).replace('\\', '/'):
                    return ''
        except (OSError, ValueError):
            return ''
    else:
        package = next((p for p in path.parents if p.name == 'dsh' and p.parent.name == '@deepseek-ai'), None)
        if package is None:
            return ''
    try:
        manifest = json.loads((package / 'package.json').read_text('utf-8'))
    except (OSError, ValueError):
        return ''
    return str(path) if isinstance(manifest, dict) and manifest.get('name') == '@deepseek-ai/dsh' else ''


# The desktop distribution documents these three entries in dsh-headless/README.md.
# Let DSH's own providers use their managed account, without reading or copying secrets.
_DSH_DESKTOP_AUTH = ''.join(f'- id: {entry}\n  disabled: false\n'
                            for entry in ('credentials', 'authorization', 'deepseek-account'))


@contextmanager
def _dsh_output(role, prompt, exe, cwd):
    with ExitStack() as scope:
        env = None
        argv = [exe, '--profile', 'headless']
        if _dsh_is_desktop(exe):
            # Match the vendor's launcher directly so cmd.exe never parses the temporary path.
            app = Path(exe).parents[4]
            entry = app / 'resources' / 'app.asar' / 'dsh' / 'node_modules' / '@deepseek-ai' / 'dsh-desktop-host' / 'lib' / 'cli.js'
            directory = scope.enter_context(tempfile.TemporaryDirectory(prefix='starbot-profile-'))
            overlay = Path(directory).absolute() / 'desktop.yml'
            overlay.write_text(_DSH_DESKTOP_AUTH, encoding='utf-8')
            argv = [str(app / 'DeepSeek Harness.exe'), '--expose-internals', str(entry),
                    '--profile', 'headless', '--patch', str(overlay)]
            env = {'ELECTRON_RUN_AS_NODE': '1'}
        # Global profile options precede the headless mode's own options. No shell or task in argv.
        argv.extend(['--json', '--permission-mode', 'read-only', '--approval-policy', 'never', '-'])
        with _cli_output(role, 'DeepSeek Harness', argv, cwd, prompt, extra_env=env) as lines:
            yield lines


def _dsh_headless(role, prompt, exe, cwd):
    stream = getattr(role, 'stream_reply', None)
    thought = getattr(role, 'stream_thought', None)
    progress = getattr(role, 'native_event', None)
    session_id, final = None, None
    sent = False
    steps = []
    with _dsh_output(role, prompt, exe, cwd) as lines:
        for raw in lines:
            try:
                event = json.loads(raw)
            except ValueError as exc:
                raise ProviderError('DeepSeek Harness 未返回有效的 headless 事件，请检查 DSH_HEADLESS_CLI。') from exc
            if not isinstance(event, dict) or final is not None:
                raise ProviderError('DeepSeek Harness 事件顺序异常。')
            kind = event.get('type')
            if kind == 'error':
                raise _cli_failure('DeepSeek Harness', f"{event.get('code', '')} {event.get('message', '')}")
            if session_id is None:
                session_id = event.get('sessionId')
                if kind != 'session' or not isinstance(session_id, str) or not session_id:
                    raise ProviderError('DeepSeek Harness 未建立有效的 headless 会话，请检查 DSH_HEADLESS_CLI。')
                reported = event.get('cwd')
                if not isinstance(reported, str) or Path(reported) != Path(cwd):
                    raise ProviderError('DeepSeek Harness 工作目录与本次任务不一致，已停止。')
            elif kind == 'session':
                raise ProviderError('DeepSeek Harness 意外切换了会话，已停止。')
            elif kind == 'tool_call':
                _emit_cli_tool(progress, 'DeepSeek Harness', event.get('tool'))
            elif kind == 'status' and event.get('phase') == 'step_end':
                steps.append(event.get('usage'))
            elif kind == 'text' and stream and isinstance(event.get('text'), str) and event['text']:
                stream(event['text'])
                sent = True
            elif kind == 'thinking' and thought and isinstance(event.get('text'), str) and event['text']:
                thought(event['text'])
            elif kind == 'final':
                final = event

    reason = final.get('reason') if final else None
    if (not isinstance(reason, dict) or reason.get('kind') != 'completed'
            or final.get('sessionId') != session_id):
        raise ProviderError('DeepSeek Harness 本轮未正常结束，请检查任务状态后重试。')
    reply = final.get('text')
    if not isinstance(reply, str) or not reply.strip():
        raise ProviderError('DeepSeek Harness 未返回文本回复。')
    if not sent and stream:
        stream(reply)
    metering.reported_model(final.get('model'))
    # Ignore incomplete step totals rather than reporting partial counts as exact.
    if steps and all(isinstance(step, dict) for step in steps):
        counts = {k: sum(step[k] for step in steps)
                  for k in ('inputTokens', 'outputTokens', 'cacheReadTokens', 'cacheWriteTokens',
                            'reasoningTokens', 'totalTokens')
                  if all(type(step.get(k)) is int and step[k] >= 0 for step in steps)}
        if 'inputTokens' in counts and 'outputTokens' in counts:
            metering.acp_report(counts)
    metering.record_estimated_if_missing(prompt, reply)
    return reply.strip()


def _dsh_token_file(home=None):
    configured = _cli_setting('DSH_AGENT_TOKEN_FILE')
    return Path(configured) if configured else (home or Path.home()) / '.dsh' / 'agent-token.txt'


def deepseek_harness_chat(role, messages):
    """Use official headless mode for project tasks. Keep legacy transports for plain chat."""
    _check_stopped(role)
    cancel_check = getattr(role, 'cancel_check', None)
    stream_cb = getattr(role, 'stream_reply', None)
    native_cb = getattr(role, 'native_event', None)
    prompt_text = _compose_cli_prompt(messages)

    exe = _native_cli_binary('DSH_CLI', 'dsh')
    token = ''
    if not role.workspace and not _dsh_prefer_cli(exe):
        api_url = (os.environ.get('DSH_AGENT_API') or 'http://127.0.0.1:7880/task').strip()
        token_file = _dsh_token_file()
        try:
            if token_file.is_file():
                token = token_file.read_text(encoding='utf-8', errors='ignore').strip()
        except OSError:
            pass

    if not role.workspace and token and _dsh_health_ok(api_url):
        data = _dsh_http_task(api_url, token, prompt_text, cancel_check=cancel_check,
                              on_cancel_hook=getattr(role, 'on_cancel_hook', None))
        _check_stopped(role)
        if data.get('ok') is False:
            err = str(data.get('error') or data.get('message') or '任务执行失败')
            raise _cli_failure('DeepSeek Harness', err)
        tools_used = data.get('tools') or data.get('toolCalls')
        if isinstance(tools_used, list) and native_cb:
            for tool in tools_used[:4]:
                _emit_cli_tool(native_cb, 'DeepSeek Harness', tool.get('name') if isinstance(tool, dict) else tool)
        metering.reported_model(data.get('model'))
        usage = data.get('usage') or data.get('tokens')
        if isinstance(usage, dict):
            metering.record(
                input=usage.get('prompt_tokens') or usage.get('input_tokens') or usage.get('input'),
                output=usage.get('completion_tokens') or usage.get('output_tokens') or usage.get('output'),
                read=usage.get('cache_read_tokens') or usage.get('cached_tokens'),
                thought=usage.get('reasoning_tokens') or usage.get('thought'),
            )
        reply = str(data.get('reply') or data.get('result') or data.get('text') or data.get('output') or '').strip()
        if not reply:
            raise ProviderError('DeepSeek Harness 本机服务没有返回回复。')
        if stream_cb:
            stream_cb(reply)
        metering.record_estimated_if_missing(prompt_text, reply, '')
        return reply

    _check_stopped(role)
    headless = _dsh_headless_binary(exe)
    if role.workspace:
        if not headless:
            raise ProviderError(
                'DeepSeek Harness 未找到可指定工作区的入口。请更新桌面版，或将 DSH_HEADLESS_CLI 指向兼容的'
                '官方 CLI。仅聊天可先关闭工作区访问和电脑操控。'
            )
        return _dsh_headless(role, prompt_text, headless, role.workspace)
    if not exe and not headless:
        raise ProviderError('未检测到本机 DeepSeek Harness，请在「设置 → 订阅与模型 → 本机 CLI」查看安装指引。')

    with tempfile.TemporaryDirectory(prefix='starbot-dsh-') as folder:
        if headless:
            return _dsh_headless(role, prompt_text, headless, folder)
        prompt_file = Path(folder) / 'prompt.txt'
        prompt_file.write_text(prompt_text, encoding='utf-8')
        with _cli_output(role, 'DeepSeek Harness', [exe, str(prompt_file)], folder,
                         idle_seconds=300, total_seconds=300) as lines:
            reply = ''.join(lines).strip()
        if not reply:
            raise ProviderError('DeepSeek Harness 当前入口没有返回回复。')
        if stream_cb:
            stream_cb(reply)
        metering.record_estimated_if_missing(prompt_text, reply)
        return reply
