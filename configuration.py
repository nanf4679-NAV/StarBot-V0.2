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
    _dsh_token_file,
    _native_cli_binary,
    api_base,
    codex_binary,
    fetch_remote_models,
    https_endpoint,
    match_api_preset,
)
from engine import RequestError, parse_roles
from machine import atomic_write
from providers import ProviderError, acp_command, cli_setting, resolve_cli_command


if os.name == 'nt':
    class Blob(ctypes.Structure):
        _fields_ = [('size', wintypes.DWORD), ('data', ctypes.POINTER(ctypes.c_ubyte))]


def _endpoint_id(endpoint):
    # Model-list requests and the vault ignore trailing slashes. Keep paths case-sensitive.
    return endpoint.strip().rstrip('/') if isinstance(endpoint, str) else ''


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
        visible = role.public()
        return {'id': role.id, 'provider': role.provider, 'model': visible['model'], 'thinking': visible['thinking'],
                'choices': self.catalog.choices(role, app.roles)}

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
            visible = old.public()
            if (old.provider != options['provider'] or old.provider != payload.get('provider')
                    or visible['model'] != payload.get('previous_model')
                    or visible['thinking'] != payload.get('previous_thinking')):
                raise RequestError('该成员的配置刚刚变更，请重新选择。')
            if old.provider == 'deepseek_harness':
                # The only choice follows the native client. Do not rewrite legacy preferences.
                return {'id': old.id, 'model': model, 'thinking': level, 'provider': old.provider}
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

    def _model_list_key(self, app, provider, endpoint, preset, role_id):
        if provider not in ('openai', 'grok', 'opencode'):
            return ''
        base = _endpoint_id(endpoint)
        if provider in ('grok', 'opencode'):
            # Both the vault and the provider environment variable refer to a fixed destination.
            official = match_api_preset(provider, None)['endpoint']
            if base and base != official:
                return ''
            base = official
        if not base:
            return ''
        try:
            saved = self.read_key_for(provider, base)
        except OSError:
            saved = None
        if saved:
            return saved
        if (preset and preset['provider'] == provider and _endpoint_id(preset['endpoint']) == base
                and preset.get('key_env')):
            value = os.environ.get(preset['key_env'])
            if value:
                return value
        role = app.roles.get(role_id) if role_id else None
        if role and role.provider == provider and role.api_key_env and _endpoint_id(api_base(role)) == base:
            return os.environ.get(role.api_key_env, '')
        default_env = PROVIDERS[provider].get('key_env')
        return os.environ.get(default_env, '') if default_env else ''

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

        effective_key = explicit_key or self._model_list_key(
            app, provider, endpoint, preset, str(payload.get('role_id') or '').strip())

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

    def _role_is_usable(self, role):
        """Keep configured assistants during onboarding without launching clients or probing services."""
        prov = (role.provider or '').strip().lower()
        if prov in ('openai', 'grok', 'opencode'):
            return bool(self.configured(role))
        if prov == 'acp':
            return bool(resolve_cli_command(acp_command()))
        if prov == 'codex':
            try:
                return bool(codex_binary())
            except ProviderError:
                return False
        if prov == 'claude_code':
            return bool(_native_cli_binary('CLAUDE_CLI', 'claude'))
        if prov == 'deepseek_harness':
            token = _dsh_token_file()
            try:
                if token.is_file() and token.stat().st_size > 0:
                    return True
            except OSError:
                pass
            if cli_setting('DSH_HEADLESS_CLI'):
                return bool(_native_cli_binary('DSH_HEADLESS_CLI'))
            return bool(_native_cli_binary('DSH_CLI', 'dsh'))
        if prov in ('ollama', 'lmstudio', 'llamacpp', 'opencode_serve', 'bundled'):
            return True
        return False

    def _save_vault_key(self, provider, endpoint, key):
        if provider not in ('grok', 'openai', 'opencode'):
            raise RequestError('Codex、Claude Code、DeepSeek Harness 与 Antigravity 使用各自的原厂登录订阅，无需填写 API Key。')
        self.vault.mkdir(parents=True, exist_ok=True)
        path = self.key_path_for(provider, endpoint or '')
        encrypted = protect(key.encode('utf-8'))
        with NamedTemporaryFile(dir=self.vault, delete=False) as stream:
            pending = Path(stream.name)
            stream.write(encrypted)
        try:
            os.replace(pending, path)
        finally:
            pending.unlink(missing_ok=True)

    def update(self, app, payload):
        if not isinstance(payload, dict):
            raise RequestError('请求参数格式无效。')
        key = payload.get('key', '')
        if not isinstance(key, str) or len(key) > 4000 or any(ord(c) < 33 or ord(c) > 126 for c in key):
            raise RequestError('API Key 格式无效。')

        raw_scope = str(payload.get('apply_scope') or '').strip().lower()
        save_key_only = bool(payload.get('save_key_only', False)) or raw_scope == 'vault_only'

        # 仅保存凭据到模型密钥池：绝不强行改动任何现有角色！
        if save_key_only:
            provider = str(payload.get('provider') or 'openai').strip().lower()
            endpoint = str(payload.get('endpoint') or '').strip()
            if not key:
                raise RequestError('请输入要保存的 API Key。')
            with app.config_lock:
                self._save_vault_key(provider, endpoint, key)
                return {
                    'roles': self.public_roles(app),
                    'api_presets': self.public_api_presets(),
                    'applied_all': False,
                    'applied_scope': 'vault_only',
                    'applied_roles': [],
                }

        if not isinstance(payload.get('id'), str):
            raise RequestError('请选择要配置的角色。')
        role_id = payload['id']
        fields = ('name', 'description', 'system', 'tools', 'provider', 'model', 'thinking',
                  'endpoint', 'api_key_env', 'skills', 'avatar')
        conn_fields = ('provider', 'model', 'thinking', 'endpoint', 'api_key_env')
        create = payload.get('create', False)
        if type(create) is not bool:
            raise RequestError('角色操作无效。')

        if create:
            apply_scope = 'single'
        elif raw_scope in ('single', 'unconfigured', 'all'):
            apply_scope = raw_scope
        elif bool(payload.get('apply_to_all', False)):
            apply_scope = 'all'
        else:
            apply_scope = 'single'
        apply_to_all = apply_scope == 'all'
        # In the key-import dialog there is no explicitly selected assistant.
        only_unconfigured = payload.get('only_unconfigured', False)
        if type(only_unconfigured) is not bool or (only_unconfigured and apply_scope != 'unconfigured'):
            raise RequestError('请选择有效的应用范围。')
        if only_unconfigured and payload.get('provider') == 'openai':
            https_endpoint(payload.get('endpoint'))

        with app.config_lock:
            if create and role_id in app.roles:
                raise RequestError('角色 ID 已存在。')
            if not create and role_id not in app.roles:
                raise RequestError('角色不存在。')
            with app.store.connect() as db:
                if db.execute("SELECT 1 FROM runs WHERE status='running' LIMIT 1").fetchone():
                    raise RequestError('请等当前任务结束后再更改连接。')
            entries = []
            applied_roles = []
            for role in app.roles.values():
                row = asdict(role)
                for transient in (
                    'session_id', 'workspace', 'output_dir', 'native_event', 'stream_reply',
                    'stream_thought', 'permission_handler', 'cancel_check', 'on_cancel_hook', 'allow_computer_use', 'mcp_servers',
                ):
                    row.pop(transient, None)
                if role.id == role_id and not only_unconfigured:
                    row.update({field: payload[field] for field in fields if field in payload})
                    applied_roles.append(role.id)
                elif apply_to_all or (apply_scope == 'unconfigured' and not self._role_is_usable(role)):
                    row.update({field: payload[field] for field in conn_fields if field in payload})
                    applied_roles.append(role.id)
                if role.provider == row['provider'] == 'deepseek_harness':
                    # The UI round-trips the effective default, not the previous on-disk model.
                    row.update(model=role.model, thinking=role.thinking)
                if 'api_key_env' not in payload and (role.provider != row['provider']
                        or _endpoint_id(role.endpoint) != _endpoint_id(row['endpoint'])):
                    row['api_key_env'] = None
                entries.append(row)
            if create:
                if not {'name', 'description', 'system', 'provider'}.issubset(payload):
                    raise RequestError('请填写角色名、职责、系统提示词及模型后端。')
                entries.append({'id': role_id, **{field: payload[field] for field in fields if field in payload}})
                applied_roles.append(role_id)
            updated = parse_roles(entries)
            role = updated[role_id]
            if key:
                if only_unconfigured:
                    self._save_vault_key(payload.get('provider'), payload.get('endpoint') or '', key)
                else:
                    self._save_vault_key(role.provider, role.endpoint or '', key)
            if applied_roles:
                atomic_write(self.path, json.dumps(entries, ensure_ascii=False, indent=2) + '\n', True)
                app.roles = updated
            return {
                'roles': self.public_roles(app),
                'api_presets': self.public_api_presets(),
                'applied_all': apply_to_all,
                'applied_scope': apply_scope,
                'applied_roles': applied_roles,
            }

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

