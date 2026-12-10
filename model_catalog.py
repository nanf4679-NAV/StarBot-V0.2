"""Read model choices without starting an inference request."""
import os
import re
import shutil
import subprocess
import tempfile
import threading
import time
from connectors import CodexServer, match_api_preset
from providers import ProviderError


def codex_models():
    with tempfile.TemporaryDirectory(prefix='agy-models-') as cwd:
        client = CodexServer(cwd)
        try:
            client.initialize()
            options = {}
            cursor = None
            seen = set()
            while True:
                params = {'limit':100}
                if cursor:
                    params['cursor'] = cursor
                page = client.request('model/list', params, timeout=15)
                for m in page.get('data', []):
                    key = m.get('model') or m.get('id')
                    if key and not m.get('hidden'):
                        options[key] = {'id':key, 'label':m.get('displayName') or key,
                                        'levels':[v['reasoningEffort'] for v in m.get('supportedReasoningEfforts', [])
                                                  if v.get('reasoningEffort')]}
                cursor = page.get('nextCursor')
                if not cursor or cursor in seen:
                    return list(options.values())
                seen.add(cursor)
        finally:
            client.close()


def acp_models():
    exe = shutil.which(os.environ.get('AGY_CLI', 'agy'))
    if not exe:
        raise ProviderError('找不到 Antigravity CLI。')
    try:
        cmd = subprocess.run([exe,'models'],capture_output=True, timeout=18, encoding='utf-8', errors='replace',
                             creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
    except (OSError,subprocess.TimeoutExpired) as exc:
        raise ProviderError('Antigravity 模型列表暂时不可用。') from exc
    options = {}
    for line in cmd.stdout.splitlines():
        parts = line.strip().split('\t',1)
        if len(parts) != 2 or not re.fullmatch(r'[\w.-]+',parts[0]):
            continue
        model, label = parts
        base, _, level = model.rpartition('-')
        has_level = level in ('low','medium','high','xhigh','max','ultra','minimal','none')
        key = base if has_level else model
        if has_level:
            label = re.sub(r'\s+\([^()]+\)$','',label)
        entry = options.setdefault(key, {'id':key,'label':label,'levels':[]})
        if has_level and level not in entry['levels']:
            entry['levels'].append(level)
    order = ('none','minimal','low','medium','high','xhigh','max','ultra')
    for opt in options.values():
        opt['levels'].sort(key=order.index)
    return list(options.values()) if cmd.returncode == 0 else []


class ModelCatalog:
    def __init__(self):
        self.cache = {}
        self.lock = threading.Lock()

    def choices(self, role, roles):
        if role.provider in ('acp','codex'):
            with self.lock:
                key = role.provider
                if key not in self.cache or time.monotonic() - self.cache[key][0] > 300:
                    items = (codex_models if key == 'codex' else acp_models)()
                    if not items:
                        raise ProviderError('模型服务没有返回可选型号，请检查本机登录后重试。')
                    self.cache[key] = time.monotonic(), items
                return self.cache[key][1]
        if role.provider == 'claude_code':
            curated = ['sonnet', 'opus', 'haiku', 'claude-sonnet-4-6', 'claude-opus-4-6']
            models = [role.model, *[r.model for r in roles.values() if r.provider == 'claude_code'], *curated]
            return [
                {'id': m, 'label': m or '原厂默认', 'levels': ['low', 'medium', 'high', 'max']}
                for m in dict.fromkeys(x for x in models if x is not None)
            ]
        if role.provider == 'deepseek_harness':
            curated = ['default', 'deepseek-chat', 'deepseek-reasoner']
            models = [role.model, *[r.model for r in roles.values() if r.provider == 'deepseek_harness'], *curated]
            return [
                {'id': m, 'label': ('原厂默认（跟随 DSH 登录配置）' if m in ('', 'default') else m), 'levels': ['low', 'medium', 'high']}
                for m in dict.fromkeys(x for x in models if x is not None)
            ]
        # Other connections retain configured model IDs plus curated official vendor preset models.
        levels = {'ollama':[False,True], 'openai':['low','medium','high'],
                  'grok':['low','high'], 'opencode':['low','medium','high']}.get(role.provider, [])
        models = [r.model for r in roles.values() if r.provider == role.provider and r.endpoint == role.endpoint]
        preset = match_api_preset(role.provider, role.endpoint)
        if preset and preset.get('models'):
            models.extend(preset['models'])
        return [{'id':m,'label':m or '后端默认','levels':levels} for m in dict.fromkeys(models)]
