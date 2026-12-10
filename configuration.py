"""Role settings and Windows-protected API credentials."""

import ctypes
from dataclasses import asdict
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
from model_catalog import ModelCatalog
from tempfile import NamedTemporaryFile

if os.name == 'nt':
    from ctypes import wintypes

from connectors import (
    OFFICIAL_API_PRESETS,
    OFFICIAL_API_PRESET_MAP,
    PROVIDERS,
    api_base,
    fetch_remote_models,
    match_api_preset,
)
from engine import RequestError, parse_roles
from machine import atomic_write


if os.name == 'nt':
    class Blob(ctypes.Structure):
        _fields_ = [('size', wintypes.DWORD), ('data', ctypes.POINTER(ctypes.c_ubyte))]


def protect(data, *, decrypt=False):
    if os.name != 'nt':
        raise OSError('保存密钥需要 Windows DPAPI。')
    source_buffer = (ctypes.c_ubyte * len(data)).from_buffer_copy(data)
    source = Blob(len(data), source_buffer)
    result = Blob()
    crypt = ctypes.WinDLL('crypt32', use_last_error=True)
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    function = crypt.CryptUnprotectData if decrypt else crypt.CryptProtectData
    function.argtypes = (ctypes.POINTER(Blob), ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p,
                         ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(Blob))
    function.restype = wintypes.BOOL
    kernel.LocalFree.argtypes = (ctypes.c_void_p,)
    if not function(ctypes.byref(source), None, None, None, None, 1, ctypes.byref(result)):
        raise OSError('Windows 无法读取或保护该密钥。')
    try:
        return ctypes.string_at(result.data, result.size)
    finally:
        kernel.LocalFree(result.data)


def refresh_roles(path, defaults_path):
    if not path.exists():
        shutil.copyfile(defaults_path, path)
    _refresh_08(path, defaults_path)
    marker = path.with_name('roles-upgrade-0.9.done')
    if not marker.exists():
        entries = json.loads(path.read_text('utf-8-sig'))
        defaults = json.loads(defaults_path.read_text('utf-8-sig'))
        companion = next((r for r in defaults if r['id']=='companion2'), None)
        if companion and all(r['id'] != 'companion2' for r in entries):
            entries.append(companion)
            atomic_write(path, json.dumps(entries, ensure_ascii=False, indent=2) + '\n', True)
        atomic_write(marker, '0.9\n', True)


def _refresh_08(path, defaults_path):
    marker = path.with_name('roles-upgrade-0.8.done')
    if marker.exists():
        return
    text = path.read_text(encoding='utf-8-sig')
    old = json.loads(text)
    defaults = {item['id']: item for item in json.loads((defaults_path).read_text(encoding='utf-8'))}
    changed = False
    for role in old:
        key = role.get('id')
        if role.get('provider') == 'bundled' and role.get('model') == 'Qwen3-4B Instruct' and key in defaults:
            role.update({field: defaults[key][field] for field in ('provider', 'model', 'thinking')})
            changed = True
        if key in ('research','verifier') and role.get('provider')=='acp' and role.get('model')=='gemini-4-carbon' and role.get('thinking')=='low':
            role['model'] = defaults[key]['model']
            changed = True
        if key=='builder' and role.get('provider')=='codex' and not role.get('model'):
            role['model'] = defaults[key]['model']
            changed = True
    existing = {r.get('id') for r in old}
    for key in ('planner','writer','companion'):
        if key not in existing and key in defaults:
            old.append(defaults[key])
            changed = True
    if changed:
        backup = path.with_name('roles.before-0.8.json')
        if not backup.exists():
            atomic_write(backup, text, False)
        atomic_write(path, json.dumps(old, ensure_ascii=False, indent=2) + '\n', True)
    atomic_write(marker, '0.8\n', True)


class ConnectionSettings:
    def __init__(self, config, data):
        self.path = Path(config)
        self.catalog = ModelCatalog()
        self.vault = Path(data) / 'credentials'

    def model_choices(self, app, role_id):
        role = app.roles.get(role_id)
        if not role:
            raise RequestError('请选择一个成员。')
        return {'id':role.id, 'provider':role.provider, 'model':role.model, 'thinking':role.thinking,
                'choices':self.catalog.choices(role,app.roles)}

    def tune(self, app, payload):
        if not isinstance(payload,dict) or not isinstance(payload.get('id'),str):
            raise RequestError('请选择一个成员。')
        options = self.model_choices(app,payload['id'])
        model, level = payload.get('model'), payload.get('thinking')
        entry = next((o for o in options['choices'] if o['id']==model),None)
        if entry is None or (level is not None and level not in entry['levels']):
            raise RequestError('所选模型或思考强度不在当前列表内。')
        with app.config_lock:
            old = app.roles[payload['id']]
            if (old.provider != options['provider'] or old.provider != payload.get('provider')
                    or old.model != payload.get('previous_model') or old.thinking != payload.get('previous_thinking')):
                raise RequestError('该成员的配置刚刚变更，请重新选择。')
            entries = json.loads(self.path.read_text('utf-8-sig'))
            for row in entries:
                if row['id']==old.id:
                    row.update(model=model, thinking=level)
            updated = parse_roles(entries)
            atomic_write(self.path, json.dumps(entries,ensure_ascii=False,indent=2)+'\n',True)
            app.roles = updated
            return {'id':old.id,'model':model,'thinking':level,'provider':old.provider}

    def key_path_for(self, provider, endpoint):
        if provider == 'opencode':
            base = 'https://opencode.ai/inference/go/openai/v1'
        elif provider == 'grok':
            base = 'https://api.x.ai/v1'
        else:
            base = (endpoint or '').strip()
        tag = f'{provider}:{base.rstrip("/")}'
        return self.vault / (sha256(tag.encode('utf-8')).hexdigest() + '.dpapi')

    def key_path(self, role):
        return self.key_path_for(role.provider, api_base(role))

    def read_key(self, role):
        path = self.key_path(role)
        return protect(path.read_bytes(), decrypt=True).decode('utf-8') if path.is_file() else None

    def read_key_for(self, provider, endpoint):
        path = self.key_path_for(provider, endpoint)
        return protect(path.read_bytes(), decrypt=True).decode('utf-8') if path.is_file() else None

    def fetch_provider_models(self, app, payload):
        if not isinstance(payload, dict):
            raise RequestError('获取模型列表的请求格式无效。')
        preset_id = str(payload.get('preset') or '').strip()
        preset = OFFICIAL_API_PRESET_MAP.get(preset_id)
        provider = str(payload.get('provider') or (preset['provider'] if preset else 'openai')).strip()
        if provider not in PROVIDERS:
            raise RequestError('不支持的模型服务后端。')
        endpoint = str(payload.get('endpoint') or (preset['endpoint'] if preset else '')).strip()
        if not endpoint and preset:
            endpoint = preset['endpoint']
        if provider in ('ollama', 'lmstudio') and not endpoint:
            endpoint = PROVIDERS[provider].get('endpoint', '')

        explicit_key = str(payload.get('key') or '').strip()
        if explicit_key and (len(explicit_key) > 4000 or any(ord(c) < 33 or ord(c) > 126 for c in explicit_key)):
            raise RequestError('API Key 格式无效。')

        effective_key = explicit_key
        if not effective_key and provider in ('openai', 'grok', 'opencode'):
            try:
                effective_key = self.read_key_for(provider, endpoint) or ''
            except OSError:
                effective_key = ''
        if not effective_key and preset and preset.get('key_env'):
            effective_key = os.environ.get(preset['key_env'], '')
        if not effective_key:
            role_id = str(payload.get('role_id') or '').strip()
            role = app.roles.get(role_id) if role_id else None
            if role and role.api_key_env:
                effective_key = os.environ.get(role.api_key_env, '')
            elif PROVIDERS[provider].get('key_env'):
                effective_key = os.environ.get(PROVIDERS[provider]['key_env'], '')

        allow_loopback = bool(payload.get('allow_loopback'))
        models = fetch_remote_models(endpoint, effective_key, provider=provider, allow_loopback=allow_loopback)
        return {
            'provider': provider,
            'preset': preset_id,
            'endpoint': endpoint,
            'models': models,
            'count': len(models),
            'source': 'live',
        }

    def configured(self, role):
        if role.provider not in ('grok', 'openai', 'opencode'):
            return None
        env_name = role.api_key_env or PROVIDERS[role.provider].get('key_env', '')
        return bool(os.environ.get(env_name)) or self.key_path(role).is_file()

    def update(self, app, payload):
        if not isinstance(payload, dict) or not isinstance(payload.get('id'), str):
            raise RequestError('请选择要配置的角色。')
        role_id = payload['id']
        fields = ('name', 'description', 'system', 'tools', 'provider', 'model', 'thinking',
                  'endpoint', 'api_key_env', 'skills', 'avatar')
        conn_fields = ('provider', 'model', 'thinking', 'endpoint', 'api_key_env')
        create = payload.get('create', False)
        apply_to_all = bool(payload.get('apply_to_all', False)) and not create
        if type(create) is not bool:
            raise RequestError('角色操作无效。')
        key = payload.get('key', '')
        if not isinstance(key, str) or len(key) > 4000 or any(ord(c) < 33 or ord(c) > 126 for c in key):
            raise RequestError('API Key 格式无效。')
        with app.config_lock:
            if create and role_id in app.roles:
                raise RequestError('角色 ID 已存在。')
            if not create and role_id not in app.roles:
                raise RequestError('角色不存在。')
            with app.store.connect() as db:
                if db.execute("SELECT 1 FROM runs WHERE status='running' LIMIT 1").fetchone():
                    raise RequestError('请等当前任务结束后再更改连接。')
            entries = []
            for role in app.roles.values():
                row = asdict(role)
                for transient in (
                    'session_id', 'workspace', 'output_dir', 'native_event', 'stream_reply',
                    'stream_thought', 'permission_handler', 'cancel_check', 'allow_computer_use', 'mcp_servers',
                ):
                    row.pop(transient, None)
                if role.id == role_id:
                    row.update({field: payload[field] for field in fields if field in payload})
                elif apply_to_all:
                    row.update({field: payload[field] for field in conn_fields if field in payload})
                entries.append(row)
            if create:
                if not {'name', 'description', 'system', 'provider'}.issubset(payload):
                    raise RequestError('请填写角色名、职责、系统提示词及模型后端。')
                entries.append({'id': role_id, **{field: payload[field] for field in fields if field in payload}})
            updated = parse_roles(entries)
            role = updated[role_id]
            if key:
                if role.provider not in ('grok', 'openai', 'opencode'):
                    raise RequestError('Codex 和 Antigravity 使用各自的本机登录。')
                self.vault.mkdir(parents=True, exist_ok=True)
                path = self.key_path(role)
                encrypted = protect(key.encode('utf-8'))
                with NamedTemporaryFile(dir=self.vault, delete=False) as stream:
                    pending = Path(stream.name)
                    stream.write(encrypted)
                try:
                    os.replace(pending, path)
                finally:
                    pending.unlink(missing_ok=True)
            atomic_write(self.path, json.dumps(entries, ensure_ascii=False, indent=2) + '\n', True)
            app.roles = updated
            return {'roles': self.public_roles(app), 'applied_all': apply_to_all}

    def public_api_presets(self):
        """返回官方订阅与 API 厂商目录，并标注哪些已通过本机 DPAPI 或环境变量导入了密钥（绝不返回明文密钥）。"""
        out = []
        for p in OFFICIAL_API_PRESETS:
            prov = p.get('provider') or 'openai'
            ep = p.get('endpoint') or ''
            env_name = p.get('key_env') or PROVIDERS.get(prov, {}).get('key_env', '')
            has_key = bool(env_name and os.environ.get(env_name))
            if not has_key and prov in ('openai', 'grok', 'opencode') and (ep or prov in ('grok', 'opencode')):
                try:
                    has_key = self.key_path_for(prov, ep).is_file()
                except OSError:
                    has_key = False
            out.append({**p, 'key_configured': has_key})
        return out

    def public_roles(self, app):
        out = []
        for role in app.roles.values():
            preset = match_api_preset(role.provider, role.endpoint)
            out.append({
                **role.public(),
                'system': role.system,
                'key_configured': self.configured(role),
                'preset_id': preset['id'] if preset else '',
            })
        return out

