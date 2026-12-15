"""Text model adapters. Local HTTP requests only connect to numeric loopback."""

import atexit
import base64
import contextvars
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
import verification
from artifact_types import IMAGE_TYPES, PREVIEW_LIMIT, TEXT_SUFFIXES, VIDEO_PREVIEW_LIMIT, VIDEO_TYPES

if os.name == 'nt':
    import ctypes
    from ctypes import wintypes

    _kernel = ctypes.WinDLL('kernel32')
    _kernel.CreateJobObjectW.argtypes = (wintypes.LPVOID, wintypes.LPCWSTR)
    _kernel.CreateJobObjectW.restype = wintypes.HANDLE
    _kernel.AssignProcessToJobObject.argtypes = (wintypes.HANDLE, wintypes.HANDLE)
    _kernel.TerminateJobObject.argtypes = (wintypes.HANDLE, wintypes.UINT)
    _kernel.CloseHandle.argtypes = (wintypes.HANDLE,)


class ProviderError(RuntimeError):
    pass


class VerificationRequired(ProviderError):
    cli_pid = None

    def __init__(self):
        super().__init__(verification.NOTICE)


class ThinkTagSplitter:
    """流式分离模型正文中的 <think>...</think> 思考块，避免半截标签泄漏到最终答复。"""

    OPEN_TAG = '<think>'
    CLOSE_TAG = '</think>'

    def __init__(self, on_text=None, on_thought=None):
        self._on_text = on_text
        self._on_thought = on_thought
        self._in_think = False
        self._buf = ''
        self._after_close = False
        self.text_parts = []
        self.thought_parts = []

    def _emit_text(self, chunk):
        if not chunk:
            return
        if self._after_close:
            chunk = chunk.lstrip('\r\n')
            if not chunk:
                return
            self._after_close = False
        self.text_parts.append(chunk)
        if self._on_text:
            self._on_text(chunk)

    def _emit_thought(self, chunk):
        if not chunk:
            return
        self.thought_parts.append(chunk)
        if self._on_thought:
            self._on_thought(chunk)

    def feed(self, chunk):
        if not isinstance(chunk, str) or not chunk:
            return
        self._buf += chunk
        while self._buf:
            tag = self.CLOSE_TAG if self._in_think else self.OPEN_TAG
            low = self._buf.lower()
            idx = low.find(tag)
            if idx != -1:
                head = self._buf[:idx]
                if self._in_think:
                    self._emit_thought(head)
                    self._in_think = False
                    self._after_close = True
                else:
                    self._emit_text(head)
                    self._in_think = True
                self._buf = self._buf[idx + len(tag):]
                continue
            # 检查尾部是否存在不完整的标签前缀（如 '<thi' 或 '</th'），暂存等下一片
            keep = 0
            max_check = min(len(tag) - 1, len(low))
            for k in range(max_check, 0, -1):
                if low.endswith(tag[:k]):
                    keep = k
                    break
            emit_len = len(self._buf) - keep
            if emit_len > 0:
                piece = self._buf[:emit_len]
                self._buf = self._buf[emit_len:]
                if self._in_think:
                    self._emit_thought(piece)
                else:
                    self._emit_text(piece)
            break

    def flush(self):
        if self._buf:
            rem = self._buf
            self._buf = ''
            if self._in_think:
                self._emit_thought(rem)
            else:
                self._emit_text(rem)
        return ''.join(self.text_parts), ''.join(self.thought_parts)


def split_think_tags(text):
    """一次性分离整段文本中的 <think>...</think> 思考块与干净正文。"""
    if not isinstance(text, str) or not text:
        return '', ''
    splitter = ThinkTagSplitter()
    splitter.feed(text)
    return splitter.flush()


def local_endpoint(url):
    if not isinstance(url, str):
        raise ProviderError('请配置本地模型服务的 HTTP 地址。')
    try:
        address = urlsplit(url)
        port = address.port or 80
    except ValueError as exc:
        raise ProviderError('本地模型服务地址无效。') from exc
    if (address.scheme != 'http' or address.hostname not in ('localhost', '127.0.0.1', '::1')
            or address.username is not None or address.path not in ('', '/')
            or address.query or address.fragment or address.port == 0):
        raise ProviderError('本地模型地址只接受无路径的 HTTP 回环地址。')
    host = '[::1]' if address.hostname == '::1' else '127.0.0.1'
    return f'http://{host}:{port}'


def _format_local_messages(messages, *, ollama=False):
    formatted = []
    has_images = False
    for m in messages:
        imgs = m.get('_images') or ()
        if imgs:
            has_images = True
            if ollama:
                formatted.append({'role': m['role'], 'content': m['content'], 'images': [img['b64'] for img in imgs]})
            else:
                parts = [{'type': 'text', 'text': m['content']}]
                for img in imgs:
                    parts.append({'type': 'image_url', 'image_url': {'url': f'data:{img["mime"]};base64,{img["b64"]}'}})
                formatted.append({'role': m['role'], 'content': parts})
        else:
            formatted.append({'role': m['role'], 'content': m['content']})
    return formatted, has_images


def local_chat(role, messages, schema=None):
    address = urlsplit(local_endpoint(role.endpoint))
    endpoint = '/api/chat' if role.provider == 'ollama' else '/v1/chat/completions'
    stream_cb = getattr(role, 'stream_reply', None)
    thought_cb = getattr(role, 'stream_thought', None)
    want_stream = stream_cb is not None and schema is None
    outbound, has_images = _format_local_messages(messages, ollama=(role.provider == 'ollama'))
    body = {'model': role.model, 'messages': outbound, 'stream': want_stream}
    if role.provider == 'llamacpp':
        body.update(temperature=0 if schema else 0.24, max_tokens=920,
                    chat_template_kwargs={'enable_thinking': bool(role.thinking) and schema is None})
        if schema is not None:
            body['response_format'] = {'type': 'json_schema', 'schema': schema}
    headers = {'Content-Type': 'application/json'}
    if want_stream:
        headers['Accept'] = 'text/event-stream, application/x-ndjson, application/json'
    if role.provider == 'ollama' and role.thinking is not None:
        body['think'] = role.thinking
    if role.api_key_env:
        secret = os.environ.get(role.api_key_env)
        if not secret:
            raise ProviderError(f'角色 {role.id} 缺少模型服务的凭据环境变量。')
        headers['Authorization'] = f'Bearer {secret}'
    if role.provider == 'ollama':
        tag = role.model.lower().rsplit('/', 1)[-1].partition(':')[2]
        if tag == 'cloud' or tag.endswith('-cloud'):
            raise ProviderError('本地模型配置不能使用 Ollama 云端标签。')
        metadata = local_post(address, '/api/show', {'model': role.model}, headers, timeout=10)
        if metadata.get('remote_host') or metadata.get('remote_model'):
            raise ProviderError('该 Ollama 模型指向远程服务，任务内容尚未发送。')
    cancel_check = getattr(role, 'cancel_check', None)
    on_cancel_hook = getattr(role, 'on_cancel_hook', None)
    if cancel_check and cancel_check():
        raise ProviderError('任务已被用户手动停止。')
    if want_stream:
        try:
            return local_post_stream(address, endpoint, body, headers, timeout=100,
                                     ollama=(role.provider == 'ollama'), on_delta=stream_cb, on_thought=thought_cb,
                                     cancel_check=cancel_check, on_cancel_hook=on_cancel_hook)
        except ProviderError as exc:
            if has_images and 'HTTP 4' in str(exc):
                raise ProviderError('当前本地模型暂不支持直接识图。请点下方「✦ 智能引擎」切换支持视觉的模型，或改发文字/文档。') from exc
            raise
    try:
        data = local_post(address, endpoint, body, headers, timeout=100,
                          cancel_check=cancel_check, on_cancel_hook=on_cancel_hook)
    except ProviderError as exc:
        if has_images and 'HTTP 4' in str(exc):
            raise ProviderError('当前本地模型暂不支持直接识图。请点下方「✦ 智能引擎」切换支持视觉的模型，或改发文字/文档。') from exc
        raise
    if role.provider == 'ollama':
        metering.reported_model(data.get('model'))
        metering.record(input=data.get('prompt_eval_count'), output=data.get('eval_count'))
    else:
        metering.api_report(data)
    try:
        message = data['message'] if role.provider == 'ollama' else data['choices'][0]['message']
        raw_thought = message.get('thinking') or message.get('reasoning_content') or message.get('reasoning') or ''
        clean_text, tag_thought = split_think_tags(message['content'])
        full_thought = '\n'.join(p for p in (raw_thought if isinstance(raw_thought, str) else '', tag_thought) if p.strip())
        if thought_cb and full_thought:
            thought_cb(full_thought)
        return clean_text or message['content']
    except (IndexError, KeyError, TypeError) as exc:
        raise ProviderError('本地模型返回了无法解析的响应。') from exc


def local_chat_step(role, messages, tool_schemas=None):
    """本地模型（Ollama / LM Studio / llama.cpp）原生 Function Calling 单步调用。"""
    if not role.model:
        raise ProviderError(f'角色 {role.id} 没有配置模型名称。')
    endpoint = '/api/chat' if role.provider == 'ollama' else '/v1/chat/completions'
    address = urlsplit(local_endpoint(role.endpoint))
    outbound = []
    has_images = False
    for m in messages:
        if m['role'] == 'tool':
            outbound.append({'role': 'tool', 'content': str(m.get('content', '')),
                             **({'tool_call_id': m.get('tool_call_id', '')} if role.provider != 'ollama' else {})})
        elif m['role'] == 'assistant' and m.get('tool_calls'):
            outbound.append({'role': 'assistant', 'content': m.get('content') or '', 'tool_calls': m['tool_calls']})
        else:
            imgs = m.get('_images') or ()
            if imgs:
                has_images = True
                if role.provider == 'ollama':
                    outbound.append({'role': m['role'], 'content': m['content'], 'images': [img['b64'] for img in imgs]})
                else:
                    parts = [{'type': 'text', 'text': m['content']}]
                    for img in imgs:
                        parts.append({'type': 'image_url', 'image_url': {'url': f'data:{img["mime"]};base64,{img["b64"]}'}})
                    outbound.append({'role': m['role'], 'content': parts})
            else:
                outbound.append({'role': m['role'], 'content': m['content']})
    body = {'model': role.model, 'messages': outbound, 'stream': False}
    if tool_schemas:
        body['tools'] = tool_schemas
    headers = {'Content-Type': 'application/json'}
    if role.api_key_env:
        secret = os.environ.get(role.api_key_env)
        if not secret:
            raise ProviderError(f'角色 {role.id} 缺少模型服务的凭据环境变量。')
        headers['Authorization'] = f'Bearer {secret}'
    if role.provider == 'ollama':
        tag = role.model.lower().rsplit('/', 1)[-1].partition(':')[2]
        if tag == 'cloud' or tag.endswith('-cloud'):
            raise ProviderError('本地模型配置不能使用 Ollama 云端标签。')
        metadata = local_post(address, '/api/show', {'model': role.model}, headers, timeout=10)
        if metadata.get('remote_host') or metadata.get('remote_model'):
            raise ProviderError('该 Ollama 模型指向远程服务，任务内容尚未发送。')
    cancel_check = getattr(role, 'cancel_check', None)
    on_cancel_hook = getattr(role, 'on_cancel_hook', None)
    if cancel_check and cancel_check():
        raise ProviderError('任务已被用户手动停止。')
    try:
        data = local_post(address, endpoint, body, headers, timeout=120,
                          cancel_check=cancel_check, on_cancel_hook=on_cancel_hook)
    except ProviderError as exc:
        if has_images and 'HTTP 4' in str(exc):
            from connectors import VisionNotSupportedError
            raise VisionNotSupportedError('当前本地模型暂不支持直接识图。') from exc
        if tool_schemas and 'HTTP 4' in str(exc):
            from connectors import ToolsNotSupportedError
            raise ToolsNotSupportedError('当前本地模型暂不支持原生工具调用。') from exc
        raise
    if role.provider == 'ollama':
        metering.reported_model(data.get('model'))
        metering.record(input=data.get('prompt_eval_count'), output=data.get('eval_count'))
        msg = data.get('message') or {}
    else:
        metering.api_report(data)
        msg = (data.get('choices') or [{}])[0].get('message') or {}
    raw_text = msg.get('content') or ''
    raw_thought = msg.get('thinking') or msg.get('reasoning_content') or msg.get('reasoning') or ''
    clean_text, tag_thought = split_think_tags(raw_text) if isinstance(raw_text, str) else ('', '')
    text = clean_text if clean_text or not raw_text else raw_text
    full_thought = '\n'.join(p for p in (raw_thought if isinstance(raw_thought, str) else '', tag_thought) if p.strip())
    thought_cb = getattr(role, 'stream_thought', None)
    if thought_cb and full_thought:
        thought_cb(full_thought)
    calls = []
    for idx, tc in enumerate(msg.get('tool_calls') or ()):
        fn = (tc or {}).get('function') or {}
        name = str(fn.get('name') or '')
        if not name:
            continue
        raw_args = fn.get('arguments')
        if isinstance(raw_args, dict):
            parsed, raw_str = raw_args, json.dumps(raw_args, ensure_ascii=False)
        else:
            raw_str = str(raw_args or '{}')
            try:
                parsed = json.loads(raw_str)
                if not isinstance(parsed, dict):
                    parsed = {}
            except ValueError:
                parsed = {}
        calls.append({'id': tc.get('id') or f'call_{idx}', 'name': name, 'arguments': parsed, 'raw_arguments': raw_str})
    stream_cb = getattr(role, 'stream_reply', None)
    if stream_cb and isinstance(text, str) and text and not calls:
        stream_cb(text)
    return {'text': text if isinstance(text, str) else '', 'tool_calls': calls}


def _abort_local_conn(conn, resp_ref=None):
    """非阻塞中止在途本地 HTTP Socket（不跨线程调用会抢占 BufferedReader 锁的 response.close）。"""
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


def run_cancellable_call(fn, *, cancel_check=None, on_cancel_hook=None, abort_fn=None):
    """在可即时中断的上下文中执行阻塞网络调用；收到取消信号时毫秒级唤醒返回并清理底层连接。"""
    if not cancel_check:
        return fn()
    if cancel_check():
        raise ProviderError('任务已被用户手动停止。')
    done = threading.Event()
    box = {}
    ctx = contextvars.copy_context()

    def _on_abort():
        done.set()
        if callable(abort_fn):
            try:
                abort_fn()
            except Exception:
                pass

    unhook = on_cancel_hook(_on_abort) if callable(on_cancel_hook) else None

    def _worker():
        try:
            box['val'] = ctx.run(fn)
        except BaseException as exc:
            box['err'] = exc
        finally:
            done.set()

    worker = threading.Thread(target=_worker, name='starbot-http-call', daemon=True)
    worker.start()
    try:
        while not done.wait(0.12):
            if cancel_check():
                _on_abort()
                raise ProviderError('任务已被用户手动停止。')
        if cancel_check() and 'val' not in box:
            _on_abort()
            raise ProviderError('任务已被用户手动停止。')
        if 'err' in box:
            raise box['err']
        if cancel_check():
            raise ProviderError('任务已被用户手动停止。')
        return box.get('val')
    finally:
        if unhook:
            unhook()


def local_post_stream(address, endpoint, body, headers, timeout, *, ollama=False, on_delta=None, on_thought=None,
                      cancel_check=None, on_cancel_hook=None):
    """本地模型（Ollama / LM Studio / llama.cpp）流式读取，兼容思考流、非流式 JSON 回退与即时取消。"""
    if cancel_check and cancel_check():
        raise ProviderError('任务已被用户手动停止。')
    conn = http.client.HTTPConnection(address.hostname, address.port, timeout=timeout)
    resp_ref = [None]
    safe_delta = (lambda c: None if (cancel_check and cancel_check()) else on_delta(c)) if on_delta else None
    safe_thought = (lambda c: None if (cancel_check and cancel_check()) else on_thought(c)) if on_thought else None

    def _exec():
        try:
            conn.request('POST', endpoint, json.dumps(body, ensure_ascii=False).encode('utf-8'), headers)
            response = conn.getresponse()
            resp_ref[0] = response
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。')
            if 300 <= response.status < 400:
                raise ProviderError('本地模型请求遇到重定向，连接已停止。')
            if response.status != 200:
                raise ProviderError(f'本地模型返回 HTTP {response.status}。请检查模型名称、加载状态和鉴权。')
            ctype = (response.getheader('Content-Type') or '').lower()
            splitter = ThinkTagSplitter(on_text=safe_delta, on_thought=safe_thought)
            last_meta = None
            if ollama:
                total = 0
                while True:
                    if cancel_check and cancel_check():
                        raise ProviderError('任务已被用户手动停止。')
                    raw_line = response.readline(131_072)
                    if cancel_check and cancel_check():
                        raise ProviderError('任务已被用户手动停止。')
                    if not raw_line:
                        break
                    total += len(raw_line)
                    if total > 4_000_000:
                        break
                    line = raw_line.decode('utf-8', errors='replace').strip()
                    if not line:
                        continue
                    obj = json.loads(line)
                    if not isinstance(obj, dict):
                        continue
                    msg = obj.get('message') or {}
                    th_delta = msg.get('thinking') or msg.get('reasoning_content') or msg.get('reasoning')
                    if isinstance(th_delta, str) and th_delta and safe_thought:
                        safe_thought(th_delta)
                    delta = msg.get('content')
                    if isinstance(delta, str) and delta:
                        splitter.feed(delta)
                    if obj.get('done'):
                        metering.reported_model(obj.get('model'))
                        metering.record(input=obj.get('prompt_eval_count'), output=obj.get('eval_count'))
                        break
                full_text, _ = splitter.flush()
                return full_text
            if 'text/event-stream' in ctype:
                total = 0
                while True:
                    if cancel_check and cancel_check():
                        raise ProviderError('任务已被用户手动停止。')
                    raw_line = response.readline(131_072)
                    if cancel_check and cancel_check():
                        raise ProviderError('任务已被用户手动停止。')
                    if not raw_line:
                        break
                    total += len(raw_line)
                    if total > 4_000_000:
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
                    if evt.get('usage') or evt.get('model'):
                        last_meta = {**(last_meta or {}), **{k: v for k, v in evt.items() if k in ('model', 'usage') and v}}
                    choices = evt.get('choices') or []
                    if choices and isinstance(choices[0], dict):
                        delta_obj = choices[0].get('delta') or {}
                        th_delta = delta_obj.get('reasoning_content') or delta_obj.get('reasoning') or delta_obj.get('thought')
                        if isinstance(th_delta, str) and th_delta and safe_thought:
                            safe_thought(th_delta)
                        delta = delta_obj.get('content')
                        if isinstance(delta, str) and delta:
                            splitter.feed(delta)
                if last_meta:
                    metering.api_report(last_meta)
                full_text, _ = splitter.flush()
                return full_text
            data = json.loads(response.read(2_000_001))
            if not isinstance(data, dict):
                raise ValueError('expected a JSON object')
            metering.api_report(data)
            msg = data['choices'][0]['message']
            raw_thought = msg.get('reasoning_content') or msg.get('reasoning') or msg.get('thinking') or ''
            clean_text, tag_thought = split_think_tags(msg['content'])
            full_thought = '\n'.join(p for p in (raw_thought if isinstance(raw_thought, str) else '', tag_thought) if p.strip())
            if safe_thought and full_thought:
                safe_thought(full_thought)
            final_text = clean_text or msg['content']
            if safe_delta and isinstance(final_text, str) and final_text:
                safe_delta(final_text)
            return final_text
        except ProviderError:
            raise
        except (OSError, http.client.HTTPException) as exc:
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。') from exc
            raise ProviderError(f'无法连接本地模型 {address.netloc} 或等待响应超时。') from exc
        except (ValueError, KeyError, IndexError, TypeError) as exc:
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。') from exc
            raise ProviderError('本地模型返回了无法解析的响应。') from exc
        finally:
            conn.close()

    return run_cancellable_call(
        _exec,
        cancel_check=cancel_check,
        on_cancel_hook=on_cancel_hook,
        abort_fn=lambda: _abort_local_conn(conn, resp_ref),
    )


def local_post(address, endpoint, body, headers, timeout, *, cancel_check=None, on_cancel_hook=None):
    if cancel_check and cancel_check():
        raise ProviderError('任务已被用户手动停止。')
    conn = http.client.HTTPConnection(address.hostname, address.port, timeout=timeout)
    resp_ref = [None]

    def _exec():
        try:
            conn.request('POST', endpoint, json.dumps(body, ensure_ascii=False).encode('utf-8'), headers)
            response = conn.getresponse()
            resp_ref[0] = response
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。')
            if 300 <= response.status < 400:
                raise ProviderError('本地模型请求遇到重定向，连接已停止。')
            if response.status != 200:
                raise ProviderError(f'本地模型返回 HTTP {response.status}。请检查模型名称、加载状态和鉴权。')
            data = json.loads(response.read(2_000_001))
            if not isinstance(data, dict):
                raise ValueError('expected a JSON object')
            return data
        except ProviderError:
            raise
        except (OSError, http.client.HTTPException) as exc:
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。') from exc
            raise ProviderError(f'无法连接本地模型 {address.netloc} 或等待响应超时。') from exc
        except ValueError as exc:
            if cancel_check and cancel_check():
                raise ProviderError('任务已被用户手动停止。') from exc
            raise ProviderError('本地模型返回了无法解析的响应。') from exc
        finally:
            conn.close()

    return run_cancellable_call(
        _exec,
        cancel_check=cancel_check,
        on_cancel_hook=on_cancel_hook,
        abort_fn=lambda: _abort_local_conn(conn, resp_ref),
    )


def cli_setting(name):
    return os.environ.get(name, '').strip().strip('"')


def acp_command():
    return cli_setting('AGY_CLI') or 'agy'


def resolve_cli_command(command, *, extra_dirs=()):
    """Match the Windows welcome screen without starting a process or searching the current project."""
    if not command:
        return None
    if os.name != 'nt':
        return shutil.which(command)
    path = Path(command)
    if path.is_absolute():
        directories = (path.parent,)
    elif path.name == command and command not in ('.', '..'):
        directories = [Path(p.strip().strip('"')) for p in os.environ.get('PATH', '').split(os.pathsep)]
        directories.extend(extra_dirs)
    else:
        return None
    extensions = ('.exe', '.cmd', '.bat', '.com')
    if not path.name or (path.suffix and path.suffix.lower() not in extensions):
        return None
    for folder in directories:
        if not folder.is_absolute() or folder.drive.startswith('\\\\'):
            continue
        for ext in (('',) if path.suffix else extensions):
            candidate = folder / (path.name + ext)
            try:
                if candidate.is_file():
                    return str(candidate)
            except OSError:
                continue
    return None


def _spawn_cli(*args, **kwargs):
    """Keep an independent job per Windows launcher, including its .cmd descendants."""
    if os.name != 'nt':
        return subprocess.Popen(*args, **kwargs)
    job = _kernel.CreateJobObjectW(None, None)
    try:
        proc = subprocess.Popen(*args, **kwargs)
        # Reuse the process handle returned by CreateProcess, never search by name or PID.
        handle = getattr(proc, '_handle', None)
        if job and isinstance(handle, int) and _kernel.AssignProcessToJobObject(job, handle):
            proc._starbot_job = job
            job = None
        return proc
    finally:
        # Some managed hosts disallow nested jobs. Keep normal Popen semantics there.
        if job:
            _kernel.CloseHandle(job)


def _finish_cli_job(proc, *, stop):
    """Release our job once, even if the launcher exited before its child closed stdout."""
    job = vars(proc).pop('_starbot_job', None) if os.name == 'nt' else None
    if not job:
        return False
    try:
        return stop and bool(_kernel.TerminateJobObject(job, 1))
    finally:
        _kernel.CloseHandle(job)


class ACP:
    def __init__(self, command, cwd, *, arguments=None, name='Antigravity CLI',
                 permission_handler=None, cancel_check=None):
        executable = resolve_cli_command(command)
        if not executable:
            raise ProviderError(f'找不到 {name}。请安装并检查 PATH。')
        self.name = name
        self.permission_handler = permission_handler
        self.cancel_check = cancel_check
        self.permission_requested = False
        self.permission_denied = False
        self.last_permission_title = ''
        try:
            self.proc = _spawn_cli(
                [executable, *(arguments or ['acp', '--sandbox', '--disable-telemetry'])], cwd=cwd,
                stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                text=True, encoding='utf-8', errors='replace',
                creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0),
            )
        except OSError as exc:
            raise ProviderError(f'无法启动 {name}。') from exc
        self.inbox = queue.Queue()
        self.counter = 0
        self.reader = threading.Thread(target=self.read_stdout, daemon=True)
        try:
            self.reader.start()
        except BaseException:
            self.close()
            raise

    def read_stdout(self):
        try:
            for line in self.proc.stdout:
                try:
                    packet = json.loads(line)
                    if isinstance(packet, dict):
                        self.inbox.put(packet)
                except ValueError:
                    continue
        except OSError:
            pass
        finally:
            try:
                self.inbox.put_nowait(None)
            except queue.Full:
                pass

    def send(self, packet):
        try:
            self.proc.stdin.write(json.dumps({'jsonrpc': '2.0', **packet}, ensure_ascii=False) + '\n')
            self.proc.stdin.flush()
        except (OSError, ValueError) as exc:
            raise ProviderError(f'{self.name} 提前退出。') from exc

    def request(self, method, params, on_update=None, timeout=20, *, idle_timeout=None):
        self.counter += 1
        request_id = self.counter
        self.send({'id': request_id, 'method': method, 'params': params})
        now = time.monotonic()
        idle_span = float(idle_timeout if idle_timeout is not None else timeout)
        max_deadline = now + float(timeout)
        idle_deadline = now + idle_span
        while True:
            if self.cancel_check and self.cancel_check():
                self.close()
                raise ProviderError('你已主动停止本次任务。')
            now = time.monotonic()
            rem_max = max_deadline - now
            rem_idle = idle_deadline - now
            remaining = min(rem_max, rem_idle)
            if remaining <= 0:
                self.close()
                if rem_idle <= 0 and rem_max > 0:
                    raise ProviderError(f'{self.name} 长时间无进展已超时（{method}，连续静默超过 {int(idle_span)} 秒）。')
                raise ProviderError(f'{self.name} 单轮总耗时已达上限（{method}，超过 {int(timeout)} 秒）。')
            try:
                packet = self.inbox.get(timeout=min(remaining, 0.2))
            except queue.Empty:
                continue
            if packet is None:
                if self.cancel_check and self.cancel_check():
                    raise ProviderError('你已主动停止本次任务。')
                raise ProviderError(f'{self.name} 提前退出。')
            if 'method' in packet:
                t0 = time.monotonic()
                self.answer_agent(packet, on_update)
                wait_dt = max(0.0, time.monotonic() - t0)
                # 收到流式/工具进展重置空闲超时，且用户点击审批弹窗的等待耗时不计入总超时
                max_deadline += wait_dt
                idle_deadline = time.monotonic() + idle_span
                continue
            if packet.get('id') != request_id:
                continue
            if 'error' in packet:
                error = packet['error']
                if self.name == 'Antigravity CLI' and (verification.marker(str(error.get('message',''))) == verification.HEADER
                        or verification.has_validation_reason(error.get('data'))):
                    raise VerificationRequired()
                if self.name == 'Antigravity CLI' and 'auth' in str(error.get('message', '')).lower():
                    raise ProviderError('Antigravity 需要登录。请先运行 agy acp --login。')
                reason = str(error.get('message', '')).split('\n', 1)[0][:160]
                raise ProviderError(f'{self.name} 返回错误（{method}）：{reason or error.get("code", "未知")}。')
            return packet.get('result') or {}

    def answer_agent(self, packet, on_update):
        method = packet['method']
        if method == 'session/update' and on_update:
            on_update(packet['params'])
        if 'id' not in packet:
            return
        if method == 'session/request_permission':
            params = packet.get('params') or {}
            self.permission_requested = True
            tc = params.get('toolCall') or {}
            self.last_permission_title = str(tc.get('title') or tc.get('kind') or '本机操作')[:140]
            chosen = None
            if self.permission_handler:
                try:
                    chosen = self.permission_handler(params)
                except Exception:
                    chosen = None
            if chosen:
                self.send({'id': packet['id'], 'result': {'outcome': {'outcome': 'selected', 'optionId': chosen}}})
            else:
                self.permission_denied = True
                options = params.get('options') or []
                reject_opt = next(
                    (o.get('optionId') for o in options
                     if isinstance(o, dict) and str(o.get('kind', '')).startswith('reject') and o.get('optionId')),
                    None,
                )
                if reject_opt:
                    self.send({'id': packet['id'], 'result': {'outcome': {'outcome': 'selected', 'optionId': reject_opt}}})
                else:
                    self.send({'id': packet['id'], 'result': {'outcome': {'outcome': 'cancelled'}}})
        else:
            self.send({'id': packet['id'], 'error': {'code': -32601, 'message': 'Method not supported'}})

    def close(self):
        proc = getattr(self, 'proc', None)
        if proc is None:
            return
        reader = getattr(self, 'reader', None)
        stopped = _finish_cli_job(proc, stop=proc.poll() is None or bool(reader and reader.is_alive()))
        if proc.poll() is None:
            if not stopped:
                proc.terminate()
            try:
                proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()
        if reader is not None and reader.ident is not None:
            reader.join(timeout=2)
        for stream in (getattr(proc, 'stdin', None), getattr(proc, 'stdout', None)):
            # A descendant outside the job may still own a pipe. Closing a TextIOWrapper
            # locked by a blocking read would defeat the bounded join above.
            if reader and reader.is_alive() and stream is proc.stdout:
                continue
            if stream is not None:
                try:
                    stream.close()
                except OSError:
                    pass


def acp_options(set_option, options, model, thinking):
    for categories, value, label in ((('model',), model, '模型'),
                                     (('thought_level', 'thoughtLevel', 'reasoning'), thinking, '思考级别')):
        if value is None:
            continue
        option = next((o for o in options if o.get('category') in categories or o.get('id') in categories), None)
        if not option:
            raise ProviderError(f'Antigravity 会话未提供{label}选择。')
        if option.get('currentValue') == value:
            continue
        values = [item.get('value') for group in option.get('options', [])
                  for item in group.get('options', [group])]
        if value not in values:
            allowed = '、'.join(str(v) for v in values)
            raise ProviderError(f'ACP {label} {value} 不可用。可选值为 {allowed or "空"}。')
        options = set_option(option['id'], value)
    return options


def acp_session(client, cwd, mcp_servers=None):
    init = client.request('initialize', {'protocolVersion': 1, 'clientCapabilities': {},
                                        'clientInfo': {'name': 'local-agy-workbench', 'version': '0.1.0'}}, timeout=45)
    if init.get('protocolVersion') != 1:
        raise ProviderError('当前 CLI 未协商到 ACP v1。')
    return client.request('session/new', {'cwd': cwd, 'mcpServers': list(mcp_servers or ())}, timeout=45)


def acp_result(chunks):
    text = ''.join(chunks)
    if verification.marker(text) == verification.HEADER:
        raise VerificationRequired()
    if verification.marker(text) == 'your ai credits balance is too low to continue.':
        raise ProviderError('Antigravity 返回点数余额不足。请使用本机操作或切换模型服务。')
    return text


def collect_deliveries(source, output, role_id):
    destination = Path(output)
    if source.resolve() != source or destination.resolve() != destination:
        return
    collected = 0
    for item in source.iterdir():
        if collected >= 8:
            break
        ext = item.suffix.lower()
        if (not item.is_file() or item.resolve() != item or item.is_symlink()
                or ext not in TEXT_SUFFIXES | IMAGE_TYPES.keys() | VIDEO_TYPES.keys() or len(item.name) > 130):
            continue
        cap = VIDEO_PREVIEW_LIMIT if ext in VIDEO_TYPES else PREVIEW_LIMIT
        if item.stat().st_size > cap:
            continue
        destination.mkdir(parents=True, exist_ok=True)
        for name in (item.name, f'{role_id}-{item.name}'):
            try:
                with item.open('rb') as src_s, (destination / name).open('xb') as dst_s:
                    shutil.copyfileobj(src_s, dst_s, length=1024 * 256)
                collected += 1
                break
            except FileExistsError:
                continue


class _PooledACPSession:
    """按 (会话, 角色, 工作区, 权限, 模型) 复用的长驻 ACP 会话，保留官方原生上下文与提示词缓存。"""

    def __init__(self, key, client, session_id, scratch_dir, reported_model):
        self.key = key
        self.client = client
        self.session_id = session_id
        self.scratch_dir = scratch_dir
        self.reported_model = reported_model
        self.lock = threading.Lock()
        self.turns = 0
        self.last_msg_count = 0
        self.last_used = time.monotonic()

    def alive(self) -> bool:
        return self.client.proc.poll() is None

    def close(self):
        try:
            self.client.close()
        except Exception:
            pass
        if self.scratch_dir:
            shutil.rmtree(self.scratch_dir, ignore_errors=True)
            self.scratch_dir = None


class _ACPSessionPool:
    """线程安全的 ACP 进程与会话复用池（LRU 上限 4 个，闲置 240 秒自动回收，进程退出时统一清理）。"""

    MAX_SESSIONS = 4
    IDLE_TTL = 240.0

    def __init__(self):
        self._lock = threading.Lock()
        self._entries: dict[tuple, _PooledACPSession] = {}

    def _evict_expired_locked(self):
        now = time.monotonic()
        stale = [
            k for k, e in self._entries.items()
            if not e.lock.locked() and ((now - e.last_used) > self.IDLE_TTL or not e.alive())
        ]
        for k in stale:
            entry = self._entries.pop(k, None)
            if entry and entry.lock.acquire(blocking=False):
                try:
                    entry.close()
                finally:
                    entry.lock.release()

    def get(self, key):
        with self._lock:
            self._evict_expired_locked()
            entry = self._entries.get(key)
            if entry and entry.alive():
                entry.last_used = time.monotonic()
                return entry
            if entry:
                self._entries.pop(key, None)
                entry.close()
            return None

    def put(self, key, entry: _PooledACPSession):
        evicted = []
        with self._lock:
            self._evict_expired_locked()
            old = self._entries.pop(key, None)
            if old and old is not entry:
                evicted.append(old)
            self._entries[key] = entry
            while len(self._entries) > self.MAX_SESSIONS:
                oldest_k = min(self._entries.keys(), key=lambda k: self._entries[k].last_used)
                if oldest_k == key:
                    break
                evicted.append(self._entries.pop(oldest_k))
        for item in evicted:
            if item.lock.acquire(blocking=False):
                try:
                    item.close()
                finally:
                    item.lock.release()

    def discard(self, key, expected=None):
        with self._lock:
            cur = self._entries.get(key)
            if cur is None or (expected is not None and cur is not expected):
                return
            self._entries.pop(key, None)
        cur.close()

    def close_all(self, session_id=None):
        with self._lock:
            if session_id is None:
                items = list(self._entries.values())
                self._entries.clear()
            else:
                keys = [k for k in self._entries if len(k) > 1 and k[1] == session_id]
                items = [self._entries.pop(k) for k in keys]
        for item in items:
            item.close()


_ACP_POOL = _ACPSessionPool()
atexit.register(_ACP_POOL.close_all)


def close_acp_sessions(session_id=None):
    """释放指定会话或全部缓存中的长驻 ACP 子进程。"""
    _ACP_POOL.close_all(session_id)


def _run_acp_prompt_turn(client, session_id, deliveries, role, messages, *, allow_cu, perm_handler, cancel_check, incremental=False):
    client.permission_handler = perm_handler
    client.cancel_check = cancel_check
    client.permission_requested = False
    client.permission_denied = False
    client.last_permission_title = ''

    if incremental and messages:
        # 复用原生 ACP 会话时，仅增量发送本轮最新用户输入，由官方 CLI 自行维护多轮上下文与提示词缓存
        latest = messages[-1]
        transcript = f'[{latest["role"]}]\n{latest["content"]}'
        img_source = (latest,)
    else:
        transcript = '\n\n'.join(f'[{m["role"]}]\n{m["content"]}' for m in messages)
        img_source = messages
    if role.output_dir:
        deliveries.mkdir(parents=True, exist_ok=True)
        transcript += (f'\n\n如用户要求交付文件，可使用 Antigravity 原生工具在 {deliveries} 保存结果。'
                       '这个目录会在回合完成后收集图片和文本，其他文件按项目权限处理。')

    chunks = []
    thoughts = []
    streaming = False
    pending = []
    thought_cb = getattr(role, 'stream_thought', None)

    def on_update(packet):
        nonlocal streaming
        if packet.get('sessionId') != session_id:
            return
        update = packet.get('update') or {}
        content = update.get('content') or {}
        metering.acp_report(update.get('tokenUsage'))
        metering.acp_report(update.get('usage'))
        kind = update.get('sessionUpdate')
        if kind == 'agent_thought_chunk' and content.get('type') == 'text' and isinstance(content.get('text'), str):
            if content['text']:
                thoughts.append(content['text'])
                if thought_cb:
                    thought_cb(content['text'])
        elif kind == 'agent_message_chunk' and content.get('type') == 'text' and isinstance(content.get('text'), str):
            chunks.append(content['text'])
            if role.stream_reply:
                if streaming:
                    role.stream_reply(content['text'])
                else:
                    pending.append(content['text'])
                    prefix = ''.join(pending)
                    if not verification.HEADER.startswith(verification.marker(prefix)):
                        role.stream_reply(prefix)
                        pending.clear()
                        streaming = True
        elif kind == 'tool_call' and role.native_event:
            title = update.get('title')
            role.native_event('Antigravity · ' + (title[:300] if isinstance(title, str) else '工具调用'))
        elif kind == 'tool_call_update' and role.native_event:
            st = str(update.get('status') or '').strip()
            title = update.get('title')
            if isinstance(title, str) and title.strip():
                suffix = f'（{st}）' if st else ''
                role.native_event(f'Antigravity · {title[:260]}{suffix}')

    prompt_blocks = [{'type': 'text', 'text': transcript}]
    for msg in img_source:
        for img in (msg.get('_images') or ()):
            if img.get('b64') and img.get('mime'):
                prompt_blocks.append({'type': 'image', 'mimeType': img['mime'], 'data': img['b64']})
    response = client.request(
        'session/prompt',
        {'sessionId': session_id, 'prompt': prompt_blocks},
        on_update,
        timeout=3600,
        idle_timeout=900,
    )
    metering.acp_report(response.get('tokenUsage'))
    metering.acp_report(response.get('usage'))
    result = acp_result(chunks)
    if cancel_check and cancel_check():
        raise ProviderError('你已主动停止本次任务。')
    if not result.strip():
        if client.permission_denied:
            if perm_handler is None:
                raise ProviderError(
                    f'该任务尝试执行本机操作（{client.last_permission_title}），但当前未开启「电脑操控」授权。'
                    '请点亮输入框下方的「电脑操控」后再发一次，我会弹窗征得你同意后再执行。'
                )
            raise ProviderError(f'你已拒绝本机操作请求（{client.last_permission_title}），任务已安全中止。')
        if response.get('stopReason') not in ('end_turn', 'max_tokens'):
            raise ProviderError(f'Antigravity 未完成该回合（{response.get("stopReason", "未知")}）。')
        raise ProviderError('模型调用完工具后未生成最终答复，请点击「重试本轮」或换一种描述再试。')
    if response.get('stopReason') not in ('end_turn', 'max_tokens'):
        raise ProviderError(f'Antigravity 未完成该回合（{response.get("stopReason", "未知")}）。')
    if pending and role.stream_reply:
        role.stream_reply(''.join(pending))
    if role.output_dir and deliveries.is_dir():
        collect_deliveries(deliveries, role.output_dir, role.id)
    metering.record_estimated_if_missing(transcript, result, ''.join(thoughts))
    return result


def acp_chat(role, messages):
    command = acp_command()
    allow_cu = bool(getattr(role, 'allow_computer_use', False))
    perm_handler = getattr(role, 'permission_handler', None)
    cancel_check = getattr(role, 'cancel_check', None)
    mcp_servers = tuple(getattr(role, 'mcp_servers', ()) or ())
    acp_args = ['acp', '--disable-telemetry'] if allow_cu else ['acp', '--sandbox', '--disable-telemetry']
    pool_flag = os.environ.get('AGY_ACP_POOL')
    use_pool = bool(
        role.session_id
        and (pool_flag == '1' or (pool_flag != '0' and 'AGY_CLI' not in os.environ))
    )

    if use_pool:
        pool_key = (
            command, role.session_id, role.id, role.workspace or '',
            allow_cu, role.model or '', str(role.thinking or ''), bool(role.output_dir),
            json.dumps(list(mcp_servers), sort_keys=True, ensure_ascii=False),
        )
        for attempt in range(2):
            entry = _ACP_POOL.get(pool_key)
            if cancel_check and cancel_check():
                raise ProviderError('你已主动停止本次任务。')
            reused = entry is not None
            if entry is None:
                scratch_dir = tempfile.mkdtemp(prefix='starry-acp-')
                cwd = role.workspace or scratch_dir
                try:
                    client = ACP(command, cwd, arguments=acp_args, permission_handler=perm_handler, cancel_check=cancel_check)
                except BaseException:
                    shutil.rmtree(scratch_dir, ignore_errors=True)
                    raise
                try:
                    state = acp_session(client, cwd, mcp_servers=mcp_servers)
                    sid = state['sessionId']

                    def set_option(config_id, value):
                        response = client.request('session/set_config_option',
                                                  {'sessionId': sid, 'configId': config_id, 'value': value})
                        return response.get('configOptions', [])

                    options = acp_options(set_option, state.get('configOptions', []), role.model, role.thinking)
                    rep_model = None
                    for option in options:
                        if 'model' in (option.get('category'), option.get('id')):
                            rep_model = option.get('currentValue')
                    entry = _PooledACPSession(pool_key, client, sid, scratch_dir, rep_model)
                    _ACP_POOL.put(pool_key, entry)
                except VerificationRequired as exc:
                    exc.cli_pid = client.proc.pid
                    client.close()
                    shutil.rmtree(scratch_dir, ignore_errors=True)
                    raise
                except BaseException:
                    client.close()
                    shutil.rmtree(scratch_dir, ignore_errors=True)
                    raise

            with entry.lock:
                # 仅在尚未提交本轮请求、确认旧进程已退出时允许重连。
                if not entry.alive():
                    _ACP_POOL.discard(pool_key, entry)
                    if attempt == 0:
                        continue
                    raise ProviderError('Antigravity CLI 会话已断开，请重试。')
                if cancel_check and cancel_check():
                    raise ProviderError('你已主动停止本次任务。')
                if entry.reported_model:
                    metering.reported_model(entry.reported_model)
                deliveries = Path(entry.scratch_dir).resolve() / 'deliveries'
                incremental = (
                    reused and entry.turns > 0
                    and len(messages) > entry.last_msg_count
                    and messages[-1].get('role') == 'user'
                )
                try:
                    result = _run_acp_prompt_turn(
                        entry.client, entry.session_id, deliveries, role, messages,
                        allow_cu=allow_cu, perm_handler=perm_handler, cancel_check=cancel_check,
                        incremental=incremental,
                    )
                    entry.turns += 1
                    entry.last_msg_count = len(messages)
                    entry.last_used = time.monotonic()
                    return result
                except VerificationRequired as exc:
                    exc.cli_pid = entry.client.proc.pid
                    _ACP_POOL.discard(pool_key, entry)
                    raise
                except ProviderError:
                    # 即使没有审批或进度回包，工具也可能已执行。丢弃失效会话，绝不重发。
                    _ACP_POOL.discard(pool_key, entry)
                    raise

    # 无会话标识或测试桩模式：单回合干净启停
    with tempfile.TemporaryDirectory(prefix='agy-workbench-') as scratch:
        cwd = role.workspace or scratch
        deliveries = Path(scratch).resolve() / 'deliveries'
        if role.output_dir:
            deliveries.mkdir()
        client = ACP(command, cwd, arguments=acp_args, permission_handler=perm_handler, cancel_check=cancel_check)
        try:
            state = acp_session(client, cwd, mcp_servers=mcp_servers)
            session_id = state['sessionId']

            def set_option(config_id, value):
                response = client.request('session/set_config_option',
                                          {'sessionId': session_id, 'configId': config_id, 'value': value})
                return response.get('configOptions', [])

            options = acp_options(set_option, state.get('configOptions', []), role.model, role.thinking)
            for option in options:
                if 'model' in (option.get('category'), option.get('id')):
                    metering.reported_model(option.get('currentValue'))
            return _run_acp_prompt_turn(
                client, session_id, deliveries, role, messages,
                allow_cu=allow_cu, perm_handler=perm_handler, cancel_check=cancel_check,
                incremental=False,
            )
        except VerificationRequired as exc:
            exc.cli_pid = client.proc.pid
            raise
        finally:
            client.close()


_OC_SERVE_LOCK = threading.Lock()
_OC_SERVE_SESSIONS: dict[tuple[str, str, str], str] = {}


def close_opencode_serve_sessions(session_id=None):
    with _OC_SERVE_LOCK:
        if session_id is None:
            _OC_SERVE_SESSIONS.clear()
        else:
            for k in [k for k in _OC_SERVE_SESSIONS if k[1] == session_id]:
                _OC_SERVE_SESSIONS.pop(k, None)


def _read_opencode_serve_password(role=None) -> str:
    """仅在内存中动态读取本机 opencode serve 的 HTTP Basic 密码，绝不打印或写入日志。"""
    env_name = getattr(role, 'api_key_env', None) or 'OPENCODE_SERVE_PASSWORD'
    env_pw = os.environ.get(env_name) or os.environ.get('OPENCODE_SERVE_PASSWORD') or ''
    if env_pw.strip():
        return env_pw.strip()
    candidates = []
    custom_log = os.environ.get('AGY_OPENCODE_SERVE_LOG') or os.environ.get('OPENCODE_SERVE_LOG')
    if custom_log:
        candidates.append(Path(custom_log))
    candidates.append(Path.home() / 'oc-serve.log')
    for log_path in candidates:
        try:
            if not log_path.is_file():
                continue
            raw = log_path.read_text(encoding='utf-8', errors='replace')
            for line in reversed(raw.splitlines()):
                m = re.search(r'(?i)password[:=\s]+(\S+)', line)
                if m and m.group(1):
                    return m.group(1).strip()
        except OSError:
            continue
    return ''


def _oc_serve_http(address, method, path, headers, body=None, timeout=30.0):
    conn = http.client.HTTPConnection(address.hostname, address.port or 4096, timeout=timeout)
    try:
        raw = json.dumps(body, ensure_ascii=False).encode('utf-8') if body is not None else None
        req_headers = dict(headers)
        if raw is not None:
            req_headers['Content-Type'] = 'application/json'
        conn.request(method, path, raw, req_headers)
        resp = conn.getresponse()
        data = resp.read(4_000_000)
        text = data.decode('utf-8', errors='replace') if data else ''
        parsed = None
        if text.strip():
            try:
                parsed = json.loads(text)
            except ValueError:
                parsed = None
        return resp.status, parsed, text
    except (OSError, http.client.HTTPException) as exc:
        raise ProviderError(f'无法连接本机 OpenCode Serve ({address.netloc})，请检查本地 OpenCode Serve 服务是否正在运行。') from exc
    finally:
        conn.close()


def _extract_oc_assistant_blocks(msg):
    """提取 OpenCode v2 assistant 消息中的思考文本与正文文本。"""
    reply_parts = []
    thought_parts = []
    content = msg.get('content')
    if isinstance(content, list):
        for blk in content:
            if isinstance(blk, str) and blk:
                reply_parts.append(blk)
            elif isinstance(blk, dict):
                btype = str(blk.get('type') or '').lower()
                btxt = blk.get('text')
                if not isinstance(btxt, str) or not btxt:
                    continue
                if btype in ('reasoning', 'thinking', 'thought'):
                    thought_parts.append(btxt)
                elif btype in ('text', 'output_text', ''):
                    reply_parts.append(btxt)
    elif isinstance(content, str) and content:
        reply_parts.append(content)
    if not reply_parts and isinstance(msg.get('text'), str) and msg['text']:
        reply_parts.append(msg['text'])
    raw_reply = ''.join(reply_parts)
    clean_reply, tag_thought = split_think_tags(raw_reply)
    full_thought = '\n'.join(p for p in (''.join(thought_parts), tag_thought) if p.strip())
    return clean_reply, full_thought


def opencode_serve_chat(role, messages):
    """直连本机 127.0.0.1:4096 的 opencode serve（HTTP Basic 认证 + /api/session 持久化多轮会话）。"""
    ep = local_endpoint(role.endpoint or 'http://127.0.0.1:4096')
    address = urlsplit(ep)
    pw = _read_opencode_serve_password(role)
    if not pw:
        raise ProviderError('未能从本机 oc-serve.log 或环境变量读取 OpenCode Serve 认证密码。')
    auth_user = os.environ.get('OPENCODE_SERVE_USERNAME', 'opencode')
    auth_token = base64.b64encode(f'{auth_user}:{pw}'.encode('utf-8')).decode('ascii')
    headers = {
        'Authorization': f'Basic {auth_token}',
        'Accept': 'application/json',
    }
    cancel_check = getattr(role, 'cancel_check', None)
    stream_cb = getattr(role, 'stream_reply', None)
    thought_cb = getattr(role, 'stream_thought', None)

    sess_key = (ep, str(role.session_id or 'main'), str(role.id or 'lead'))
    with _OC_SERVE_LOCK:
        oc_sid = _OC_SERVE_SESSIONS.get(sess_key)

    created_new = False
    before_ids: set[str] = set()
    if oc_sid:
        st, body, _ = _oc_serve_http(address, 'GET', f'/api/session/{oc_sid}/message', headers, timeout=12.0)
        if st == 200 and isinstance(body, dict):
            for item in body.get('data') or ():
                if isinstance(item, dict) and item.get('id'):
                    before_ids.add(str(item['id']))
        else:
            oc_sid = None

    if not oc_sid:
        st, body, _ = _oc_serve_http(address, 'POST', '/api/session', headers, body={}, timeout=15.0)
        if st not in (200, 201) or not isinstance(body, dict):
            raise ProviderError(f'本机 OpenCode Serve 创建会话失败（HTTP {st}）。')
        oc_sid = str(body.get('id') or (body.get('data') or {}).get('id') or '')
        if not oc_sid:
            raise ProviderError('本机 OpenCode Serve 未返回有效的会话 ID。')
        with _OC_SERVE_LOCK:
            _OC_SERVE_SESSIONS[sess_key] = oc_sid
        created_new = True

    latest_user = ''
    system_text = ''
    for m in messages:
        if m.get('role') == 'system' and isinstance(m.get('content'), str) and not system_text:
            system_text = m['content'].strip()
        elif m.get('role') == 'user' and isinstance(m.get('content'), str):
            latest_user = m['content']
    if not latest_user and messages:
        latest_user = str(messages[-1].get('content') or '')

    if created_new and system_text:
        prompt_text = f'[工作台角色与工具说明]\n{system_text[:3000]}\n\n[用户消息]\n{latest_user}'
    else:
        prompt_text = latest_user

    st, _, _ = _oc_serve_http(
        address, 'POST', f'/api/session/{oc_sid}/prompt', headers,
        body={'text': prompt_text}, timeout=600.0,
    )
    if st not in (200, 201, 202, 204):
        if st in (401, 403):
            raise ProviderError('本机 OpenCode Serve 认证失败，请确认 OpenCode Serve 日志密码或环境变量已同步。')
        if st == 404:
            with _OC_SERVE_LOCK:
                _OC_SERVE_SESSIONS.pop(sess_key, None)
        raise ProviderError(f'本机 OpenCode Serve 发送消息失败（HTTP {st}）。')

    # 轮询 /api/session/{id}/message，边增量推流正文与深度思考，直至收到新的 idle 或完成标记
    shown_reply_len = 0
    shown_thought_len = 0
    latest_reply = ''
    latest_thought = ''
    deadline = time.monotonic() + 240.0
    idle_deadline = time.monotonic() + 180.0
    last_progress_sig = ''

    while time.monotonic() < deadline and time.monotonic() < idle_deadline:
        if cancel_check and cancel_check():
            raise ProviderError('你已主动停止本次任务。')
        st, body, _ = _oc_serve_http(address, 'GET', f'/api/session/{oc_sid}/message', headers, timeout=15.0)
        if st == 200 and isinstance(body, dict):
            rows = [r for r in (body.get('data') or ()) if isinstance(r, dict) and str(r.get('id') or '') not in before_ids]
            # OpenCode 按倒序（最新在前）返回，反转为时间正序拼接
            rows.reverse()
            saw_idle = False
            saw_completed_assistant = False
            all_replies = []
            all_thoughts = []
            reported_usage = False
            for row in rows:
                rtype = str(row.get('type') or '').lower()
                if rtype == 'idle':
                    saw_idle = True
                    continue
                if rtype == 'assistant':
                    r_txt, t_txt = _extract_oc_assistant_blocks(row)
                    if r_txt:
                        all_replies.append(r_txt)
                    if t_txt:
                        all_thoughts.append(t_txt)
                    fin = str(row.get('finish') or '').lower()
                    t_obj = row.get('time') if isinstance(row.get('time'), dict) else {}
                    if fin and fin not in ('tool-calls', 'tool_calls') and t_obj.get('completed'):
                        saw_completed_assistant = True
                    if not reported_usage:
                        model_obj = row.get('model')
                        if isinstance(model_obj, dict):
                            model_obj = model_obj.get('modelID')
                        metering.reported_model(model_obj)
                    if not reported_usage and isinstance(row.get('tokens'), dict):
                        tk = row['tokens']
                        cache = tk['cache'] if isinstance(tk.get('cache'), dict) else {}
                        metering.record(
                            input=tk.get('input'),
                            output=tk.get('output'),
                            read=cache.get('read'),
                            write=cache.get('write'),
                            thought=tk.get('reasoning'),
                        )
                        reported_usage = any(type(tk.get(key)) is int and 0 <= tk[key] < 2**53
                                             for key in ('input', 'output'))

            cur_thought = '\n\n'.join(all_thoughts)
            cur_reply = '\n\n'.join(all_replies)
            sig = f'{len(rows)}:{len(cur_thought)}:{len(cur_reply)}'
            if sig != last_progress_sig:
                last_progress_sig = sig
                idle_deadline = time.monotonic() + 180.0
            if thought_cb and len(cur_thought) > shown_thought_len:
                thought_cb(cur_thought[shown_thought_len:])
                shown_thought_len = len(cur_thought)
            if stream_cb and len(cur_reply) > shown_reply_len:
                stream_cb(cur_reply[shown_reply_len:])
                shown_reply_len = len(cur_reply)
            if cur_reply:
                latest_reply = cur_reply
            if cur_thought:
                latest_thought = cur_thought
            if saw_idle or (saw_completed_assistant and cur_reply.strip()):
                break
        time.sleep(0.35)

    if not latest_reply.strip():
        raise ProviderError('本机 OpenCode Serve 在超时前未返回回复内容，请重试。')
    result = latest_reply.strip()
    metering.record_estimated_if_missing(prompt_text, result, latest_thought)
    return result
