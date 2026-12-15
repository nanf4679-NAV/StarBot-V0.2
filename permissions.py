"""分级权限白名单策略与完整本机/外部工具操作审计日志。"""

from datetime import datetime, timezone
import json
from pathlib import Path
import re
import threading

from machine import atomic_write


PRESETS = {
    'strict': {
        'label': '严格审批',
        'description': '所有写入文件、执行命令、浏览器交互与桌面操控均先弹窗确认（默认最安全）。',
        'auto_workspace_write': False,
        'auto_safe_shell': False,
        'auto_browser_interact': False,
        'auto_mcp_tools': False,
        'auto_desktop_input': False,
    },
    'balanced': {
        'label': '平衡模式（推荐）',
        'description': '只读、工作区写文件（自动留存 Diff 快照可一键撤销）与只读/测试类命令自动放行；高危命令与桌面操控强制确认。',
        'auto_workspace_write': True,
        'auto_safe_shell': True,
        'auto_browser_interact': True,
        'auto_mcp_tools': False,
        'auto_desktop_input': False,
    },
    'workspace_auto': {
        'label': '工作区自治',
        'description': '工作区读写、安全白名单命令、浏览器操作与 MCP 工具自动放行；仅拦截系统级高危破坏命令与桌面操控。',
        'auto_workspace_write': True,
        'auto_safe_shell': True,
        'auto_browser_interact': True,
        'auto_mcp_tools': True,
        'auto_desktop_input': False,
    },
}

DEFAULT_SAFE_SHELL_PREFIXES = (
    'git status',
    'git diff',
    'git log',
    'git branch',
    'git show',
    'dir',
    'ls',
    'get-childitem',
    'get-content',
    'select-string',
    'pwd',
    'get-location',
    'python -m unittest',
    'python -b -m unittest',
    'pytest',
    'npm test',
    'npm run build',
    'npm run lint',
    'dotnet build',
    'dotnet test',
    'cargo test',
    'cargo check',
    'go test',
    'where.exe',
    'node -v',
    'python --version',
)

# 任何模式下都不允许自动放行的高危模式（必须强制人工审批）
DANGEROUS_SHELL_RE = re.compile(
    r'(?:\bremove-item\b|\brm\s+-[^\n]*r|\bdel\s+/|\brd\s+/s|\bformat-volume\b|\bdiskpart\b|'
    r'\bshutdown\b|\brestart-computer\b|\breg\s+(?:delete|add)\b|\bnet\s+user\b|'
    r'\bset-executionpolicy\b|\binvoke-expression\b|\biex\b|\bcurl\b[^|\n]*\|\s*(?:sh|bash|iex)|'
    r'\birm\b[^|\n]*\|\s*iex|\bgit\s+push\s+--force|\bgit\s+reset\s+--hard)',
    re.IGNORECASE,
)

SHELL_CHAIN_RE = re.compile(r'(?:&&|\|\||\||`|\$\(|>|<)')


def _now_iso():
    return datetime.now(timezone.utc).astimezone().isoformat(timespec='seconds')


def acp_once_option(options):
    """A grant is scoped to this request, never to the lifetime of an ACP session."""
    if not isinstance(options, list):
        return None
    return next((opt['optionId'] for opt in options
                 if isinstance(opt, dict) and opt.get('kind') == 'allow_once'
                 and isinstance(opt.get('optionId'), str) and opt['optionId'].strip()), None)


def acp_action(tool):
    """Keep the full action for policy checks. A display title is not a tool identity."""
    kind = str(tool.get('kind') or '').strip().lower()
    raw = tool.get('rawInput')
    if raw is None:
        # Some ACP versions omit rawInput for simple location/listing queries.
        title = str(tool.get('title') or '').strip()
        if kind == 'execute' and re.fullmatch(
                r'(?i)(?:Get-Location|Get-ChildItem(?: -Force)?)(?:;\s*(?:Get-Location|Get-ChildItem(?: -Force)?))*', title):
            return title, False
        return '', False
    if isinstance(raw, str):
        return (raw, False) if kind == 'execute' else ('', False)
    if not isinstance(raw, dict):
        return '', False
    if kind in ('read', 'search', 'list'):
        return '', bool(raw) and set(raw) <= {'path', 'TargetFile', 'AbsolutePath', 'query', 'pattern', 'offset', 'limit'}
    if kind not in ('', 'execute'):
        return '', False
    keys = set(raw) & {'command', 'CommandLine'}
    if len(keys) != 1 or set(raw) - keys - {'cwd', 'Cwd', 'timeout', 'WaitMsBeforeAsync', 'SafeToAutoRun'}:
        return '', False
    script = raw[next(iter(keys))]
    return (script if isinstance(script, str) else ''), False


def is_safe_shell_command(script, extra_prefixes=()):
    """判断 PowerShell / 命令行脚本是否属于纯只读或测试白名单命令（支持分号拼接的最多 4 条纯安全命令）。"""
    if not isinstance(script, str):
        return False
    clean = script.strip()
    if not clean or '\n' in clean or '\r' in clean:
        return False
    if DANGEROUS_SHELL_RE.search(clean) or SHELL_CHAIN_RE.search(clean):
        return False
    allowed = tuple(p.lower() for p in (*DEFAULT_SAFE_SHELL_PREFIXES, *(extra_prefixes or ())) if isinstance(p, str) and p.strip())
    segments = [seg.strip() for seg in clean.split(';') if seg.strip()]
    if not segments or len(segments) > 4:
        return False
    for seg in segments:
        low = re.sub(r'\s+', ' ', seg).lower()
        if not any(low == p or low.startswith(p + ' ') for p in allowed):
            return False
    return True


class PermissionManager:
    """持久化读写权限策略，并记录结构化操作审计日志（audit.jsonl）。"""

    def __init__(self, data_dir):
        self.root = Path(data_dir)
        self.policy_path = self.root / 'permissions.json'
        self.audit_path = self.root / 'audit.jsonl'
        self.lock = threading.Lock()

    def read_policy(self):
        base = {
            'preset': 'strict',
            **{k: v for k, v in PRESETS['strict'].items() if k not in ('label', 'description')},
            'custom_safe_commands': [],
        }
        if not self.policy_path.is_file():
            return base
        try:
            raw = json.loads(self.policy_path.read_text(encoding='utf-8'))
            if isinstance(raw, dict):
                preset = raw.get('preset')
                if preset in PRESETS:
                    base['preset'] = preset
                    for k, v in PRESETS[preset].items():
                        if k not in ('label', 'description'):
                            base[k] = v
                for flag in ('auto_workspace_write', 'auto_safe_shell', 'auto_browser_interact', 'auto_mcp_tools', 'auto_desktop_input'):
                    if isinstance(raw.get(flag), bool):
                        base[flag] = raw[flag]
                if isinstance(raw.get('custom_safe_commands'), list):
                    base['custom_safe_commands'] = [
                        str(c).strip()[:120] for c in raw['custom_safe_commands']
                        if isinstance(c, str) and c.strip()
                    ][:40]
        except (OSError, ValueError):
            pass
        return base

    def public_state(self):
        policy = self.read_policy()
        return {
            'policy': policy,
            'presets': [
                {'id': pid, 'label': info['label'], 'description': info['description']}
                for pid, info in PRESETS.items()
            ],
            'default_safe_commands': list(DEFAULT_SAFE_SHELL_PREFIXES),
        }

    def update_policy(self, patch):
        if not isinstance(patch, dict):
            raise ValueError('权限配置格式无效。')
        with self.lock:
            cur = self.read_policy()
            preset = patch.get('preset')
            if preset is not None:
                if preset not in PRESETS:
                    raise ValueError('未知的权限预设模式。')
                cur['preset'] = preset
                for k, v in PRESETS[preset].items():
                    if k not in ('label', 'description'):
                        cur[k] = v
            for flag in ('auto_workspace_write', 'auto_safe_shell', 'auto_browser_interact', 'auto_mcp_tools', 'auto_desktop_input'):
                if flag in patch:
                    cur[flag] = bool(patch[flag])
            if 'custom_safe_commands' in patch:
                raw_cmds = patch['custom_safe_commands']
                if isinstance(raw_cmds, str):
                    raw_cmds = [x.strip() for x in raw_cmds.splitlines() if x.strip()]
                if not isinstance(raw_cmds, list):
                    raise ValueError('白名单命令格式无效。')
                cur['custom_safe_commands'] = [
                    str(c).strip()[:120] for c in raw_cmds if isinstance(c, str) and c.strip()
                ][:40]
            self.root.mkdir(parents=True, exist_ok=True)
            atomic_write(self.policy_path, json.dumps(cur, ensure_ascii=False, indent=2) + '\n', True)
            return self.public_state()

    def should_auto_allow(self, category, *, script='', target=''):
        """按策略决定某类本机/外部工具调用能否自动放行。返回 (allowed: bool, reason: str)。"""
        pol = self.read_policy()
        if category == 'read':
            return True, '只读操作默认放行'
        if category == 'workspace_write':
            if pol.get('auto_workspace_write'):
                return True, '策略已开启工作区写入自动放行（附带可回滚快照）'
            return False, '严格策略要求确认文件写入'
        if category == 'shell':
            if DANGEROUS_SHELL_RE.search(script or ''):
                return False, '命中高危命令拦截规则，必须人工确认'
            if pol.get('auto_safe_shell') and is_safe_shell_command(script, pol.get('custom_safe_commands')):
                return True, '命中安全只读/测试命令白名单'
            return False, '非常规命令需人工确认'
        if category == 'browser_interact':
            if pol.get('auto_browser_interact'):
                return True, '策略已开启浏览器交互自动放行'
            return False, '浏览器交互需人工确认'
        if category == 'mcp_tool':
            if pol.get('auto_mcp_tools'):
                return True, '策略已开启外部 MCP 工具自动放行'
            return False, '外部 MCP 工具调用需人工确认'
        if category == 'desktop_input':
            if pol.get('auto_desktop_input'):
                return True, '策略已开启桌面键鼠自动放行'
            return False, '桌面键鼠/应用操控需人工确认'
        return False, '默认需人工确认'

    def record_audit(self, *, run_id='', role='', category='', action='', target='', decision='', detail=''):
        entry = {
            'time': _now_iso(),
            'run_id': str(run_id or '')[:64],
            'role': str(role or '')[:64],
            'category': str(category or '')[:40],
            'action': str(action or '')[:120],
            'target': str(target or '')[:260],
            'decision': str(decision or '')[:40],
            'detail': str(detail or '')[:400],
        }
        line = json.dumps(entry, ensure_ascii=False) + '\n'
        with self.lock:
            self.root.mkdir(parents=True, exist_ok=True)
            with self.audit_path.open('a', encoding='utf-8') as f:
                f.write(line)
            # 防止日志文件无限增长（超过 2MB 时保留最近 1500 条）
            try:
                if self.audit_path.stat().st_size > 2_000_000:
                    lines = self.audit_path.read_text(encoding='utf-8', errors='replace').splitlines()[-1500:]
                    atomic_write(self.audit_path, '\n'.join(lines) + '\n', True)
            except OSError:
                pass
        return entry

    def list_audit(self, limit=120, category='', decision=''):
        if not self.audit_path.is_file():
            return []
        try:
            lines = self.audit_path.read_text(encoding='utf-8', errors='replace').splitlines()
        except OSError:
            return []
        items = []
        for raw in reversed(lines):
            raw = raw.strip()
            if not raw:
                continue
            try:
                obj = json.loads(raw)
            except ValueError:
                continue
            if category and obj.get('category') != category:
                continue
            if decision and obj.get('decision') != decision:
                continue
            items.append(obj)
            if len(items) >= max(1, min(500, int(limit or 120))):
                break
        return items

    def clear_audit(self):
        with self.lock:
            self.audit_path.unlink(missing_ok=True)
        return {'ok': True}
