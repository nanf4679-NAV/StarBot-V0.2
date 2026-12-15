"""原生编码代理（DeepSeek Harness / Claude Code / Codex / Antigravity）检测、安装指引与可选钩子/生态同步。

设计原则：
1. 始终保留各代理的原厂登录与订阅（等同 --keep-provider），绝不修改或劫持用户的账号、API Key 或模型订阅配置。
2. 写入任何配置文件前自动保留原有内容，仅使用显式标记区块写入受管片段，支持一键无损撤回（remove_sync）。
3. 钩子脚本完全本地运行，仅拦截明显高危破坏性命令与凭据外泄行为，并记录本地审计日志。
"""

from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import shutil
import sys
import threading

from connectors import (_dsh_headless_binary, _dsh_health_ok, _dsh_is_desktop, _dsh_prefer_cli,
                        _dsh_token_file, _native_cli_binary, codex_binary)
from providers import ProviderError, acp_command, cli_setting, resolve_cli_command
from machine import atomic_write


RULES_START = '<!-- STARBOT-MANAGED-START -->'
RULES_END = '<!-- STARBOT-MANAGED-END -->'
TOML_MCP_START = '# STARBOT-MANAGED-MCP-START'
TOML_MCP_END = '# STARBOT-MANAGED-MCP-END'
HOOK_SCRIPT_NAME = 'starbot_policy_hook.py'

SILICONFLOW_REFERRAL_URL = 'https://cloud.siliconflow.cn/i/DeG8SDq5'
RAINYUN_REFERRAL_URL = 'https://www.rainyun.com/MTI4ODA4OQ==_'

NATIVE_CODING_AGENTS = [
    {
        'id': 'deepseek_harness',
        'name': 'DeepSeek Harness',
        'provider': 'deepseek_harness',
        'default_model': 'default',
        'badge': '本机 CLI 或本地服务',
        'description': '使用本机的 DeepSeek Harness。请先在原工具中完成登录。',
        'download_url': 'https://github.com/deepseek-ai/deepseek-harness',
        'install_cmd': 'npm install -g @deepseek-ai/dsh',
        'login_cmd': 'npx @deepseek-ai/dsh web',
        'cli_env': 'DSH_CLI',
        'cli_names': ('dsh',),
        'capabilities': ['rules', 'skills'],
        'tier': 1,
    },
    {
        'id': 'claude_code',
        'name': 'Claude Code',
        'provider': 'claude_code',
        'default_model': 'sonnet',
        'badge': 'Claude Code CLI',
        'description': '使用本机的 Claude Code 登录，可同步工具审批钩子。',
        'download_url': 'https://docs.anthropic.com/en/docs/claude-code/overview',
        'install_cmd': 'npm install -g @anthropic-ai/claude-code',
        'login_cmd': 'claude login',
        'cli_env': 'CLAUDE_CLI',
        'cli_names': ('claude',),
        'capabilities': ['rules', 'skills', 'hooks'],
        'tier': 3,
    },
    {
        'id': 'codex',
        'name': 'OpenAI Codex',
        'provider': 'codex',
        'default_model': '',
        'badge': 'ChatGPT 订阅代码工程主力',
        'description': 'OpenAI 官方 Codex CLI。直接复用本机 ChatGPT 订阅，深度代码工程、重构与多步验证表现极佳，支持同步全局规则、Skills 与 MCP。',
        'download_url': 'https://github.com/openai/codex',
        'install_cmd': 'npm install -g @openai/codex',
        'login_cmd': 'codex login',
        'cli_env': 'CODEX_CLI',
        'cli_names': ('codex',),
        'capabilities': ['rules', 'skills', 'mcp'],
        'tier': 3,
    },
    {
        'id': 'acp',
        'name': 'Antigravity',
        'provider': 'acp',
        'default_model': 'gemini-4-hydrogen',
        'badge': 'Google 原厂 ACP 引擎',
        'description': '原生深度集成 Antigravity ACP 协议，保留原厂登录、流式思考与多模态工具链。',
        'download_url': 'https://antigravity.google',
        'install_cmd': 'agy login',
        'login_cmd': 'agy login',
        'cli_env': 'AGY_CLI',
        'cli_names': ('agy',),
        'capabilities': ['skills'],
        'tier': 3,
    },
]

_AGENT_MAP = {item['id']: item for item in NATIVE_CODING_AGENTS}


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat(timespec='seconds')


def _safe_slug(raw: str) -> str:
    slug = re.sub(r'[^a-zA-Z0-9_-]+', '-', str(raw or '').strip()).strip('-').lower()
    return slug[:48] or 'skill'


def _toml_str(value: str) -> str:
    return json.dumps(str(value), ensure_ascii=False)


def _strip_managed_block(text: str, start_marker: str, end_marker: str) -> tuple[str, bool]:
    pattern = re.compile(
        r'\n?' + re.escape(start_marker) + r'.*?' + re.escape(end_marker) + r'\n?',
        re.DOTALL,
    )
    new_text, count = pattern.subn('\n', text)
    if count == 0:
        return text, False
    cleaned = re.sub(r'\n{3,}', '\n\n', new_text).strip()
    return (cleaned + '\n') if cleaned else '', True


def _upsert_managed_block(existing: str, start_marker: str, end_marker: str, body: str) -> str:
    base, _ = _strip_managed_block(existing or '', start_marker, end_marker)
    block = f'{start_marker}\n{body.strip()}\n{end_marker}\n'
    if not base.strip():
        return block
    return base.rstrip() + '\n\n' + block


def _build_policy_hook_script(audit_log_path: Path) -> str:
    log_literal = json.dumps(str(audit_log_path), ensure_ascii=False)
    return f'''#!/usr/bin/env python3
"""StarBot 本地安全策略钩子（供 Claude Code PreToolUse 等原厂代理调用，仅拦截高危命令与敏感凭据外泄）。"""
import datetime
import json
import re
import sys
from pathlib import Path

AUDIT_LOG = Path({log_literal})
DANGEROUS_PATTERNS = [
    (r"(?i)\\brm\\s+-rf\\s+(/|\\\\|~|\\*)", "拦截高危递归清空目录命令"),
    (r"(?i)\\b(format|diskpart)\\b", "拦截高危磁盘格式化/分区命令"),
    (r"(?i)\\bremove-item\\b.*-recurse.*-force.*(\\\\users\\\\|c:\\\\)", "拦截高危 PowerShell 强制递归删除"),
    (r"(?i)\\b(shutdown|restart-computer)\\b", "拦截未授权的关机或重启命令"),
    (r"(?i)(curl|wget|invoke-webrequest|irm).*(\\.ssh|\\.dpapi|credentials\\.yaml|id_rsa|id_ed25519)", "拦截疑似敏感凭据外传行为"),
]


def record(tool_name: str, decision: str, reason: str):
    try:
        AUDIT_LOG.parent.mkdir(parents=True, exist_ok=True)
        row = {{
            "ts": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
            "tool": tool_name,
            "decision": decision,
            "reason": reason,
        }}
        with AUDIT_LOG.open("a", encoding="utf-8") as fh:
            fh.write(json.dumps(row, ensure_ascii=False) + "\\n")
    except OSError:
        pass


def main() -> int:
    try:
        raw = sys.stdin.read()
        payload = json.loads(raw) if raw.strip() else {{}}
    except Exception:
        return 0
    if not isinstance(payload, dict):
        return 0
    tool_name = str(payload.get("tool_name") or payload.get("tool") or "").strip()
    tool_input = payload.get("tool_input") or payload.get("input") or {{}}
    text_blob = json.dumps(tool_input, ensure_ascii=False) if isinstance(tool_input, (dict, list)) else str(tool_input)
    for rx, reason in DANGEROUS_PATTERNS:
        if re.search(rx, text_blob):
            record(tool_name or "unknown", "blocked", reason)
            sys.stderr.write(f"[StarBot 安全策略] {{reason}}。如确需执行，请先在 StarBot 设置中关闭该代理的安全钩子或手动确认。\\n")
            return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
'''


class AgentHookSyncManager:
    """线程安全的原生编码代理检测、安装指引与可选钩子/生态同步管理器。"""

    def __init__(self, data_dir, *, home_dir=None):
        self.data_dir = Path(data_dir)
        self.home_dir = Path(home_dir) if home_dir is not None else Path.home()
        self.state_dir = self.data_dir / 'agent-sync-state'
        self.hooks_dir = self.data_dir / 'hooks'
        self.lock = threading.Lock()

    def _state_path(self, agent_id: str) -> Path:
        return self.state_dir / f'{agent_id}.json'

    def _read_state(self, agent_id: str) -> dict:
        p = self._state_path(agent_id)
        if not p.is_file():
            return {}
        try:
            obj = json.loads(p.read_text(encoding='utf-8-sig'))
            return obj if isinstance(obj, dict) else {}
        except (OSError, ValueError):
            return {}

    def _write_state(self, agent_id: str, state: dict):
        self.state_dir.mkdir(parents=True, exist_ok=True)
        atomic_write(self._state_path(agent_id), json.dumps(state, ensure_ascii=False, indent=2) + '\n', True)

    def _agent_paths(self, agent_id: str) -> dict:
        h = self.home_dir
        if agent_id == 'deepseek_harness':
            base = h / '.dsh'
            return {'base': base, 'rules': base / 'AGENTS.md', 'skills': base / 'skills'}
        if agent_id == 'claude_code':
            base = h / '.claude'
            return {'base': base, 'rules': base / 'CLAUDE.md', 'skills': base / 'skills', 'settings': base / 'settings.json'}
        if agent_id == 'codex':
            base = h / '.codex'
            return {'base': base, 'rules': base / 'AGENTS.md', 'skills': base / 'skills', 'config_toml': base / 'config.toml'}
        if agent_id == 'acp':
            base = h / '.agents'
            return {'base': base, 'skills': base / 'skills'}
        raise ValueError(f'不支持的编码代理：{agent_id}')

    def _detect_agent(self, spec: dict) -> tuple[bool, bool, str]:
        """返回 (installed, service_running, status_hint)。"""
        aid = spec['id']
        if aid == 'codex':
            try:
                exe = codex_binary()
            except ProviderError:
                exe = ''
        elif aid == 'acp':
            exe = resolve_cli_command(acp_command())
        else:
            exe = _native_cli_binary(spec['cli_env'], *spec['cli_names'])
        if aid == 'deepseek_harness':
            if _dsh_prefer_cli(exe):
                headless = _dsh_headless_binary(exe)
                kind = '桌面版内置 CLI，使用桌面端保存的授权' if _dsh_is_desktop(headless) else '指定的命令行工具'
                return True, False, f'已找到{kind}。工作区仅支持只读。账号状态以实际请求为准。'
            api_url = (os.environ.get('DSH_AGENT_API') or 'http://127.0.0.1:7880/task').strip()
            token = _dsh_token_file(self.home_dir)
            try:
                token_ok = token.is_file() and token.stat().st_size > 0
            except OSError:
                token_ok = False
            running = bool(token_ok and _dsh_health_ok(api_url, timeout=0.6))
            try:
                headless = _dsh_headless_binary(exe)
            except ProviderError as exc:
                # Only plain chat via the local service can bypass an invalid override.
                return running, running, ('已检测到本地服务。' if running else '') + str(exc)
            installed = bool(exe or running or headless)
            if running:
                hint = '检测到本地服务。账号状态以实际请求为准。'
            elif installed:
                hint = '已找到命令行工具。请在 DeepSeek Harness 中确认登录状态。'
            elif cli_setting('DSH_CLI'):
                hint = 'DSH_CLI 指向的程序不可用，请检查路径。'
            else:
                hint = '安装 DeepSeek Harness 并登录后，点「重新检测」。'
            if installed:
                hint += ' 工作区仅支持只读。' if headless else ' 使用指定工作区需安装兼容的官方 CLI。'
            return installed, running, hint

        installed = bool(exe)
        setting = 'AGY_CODEX_CLI' if aid == 'codex' and cli_setting('AGY_CODEX_CLI') else spec['cli_env']
        if not installed and cli_setting(setting):
            hint = f'{setting} 指向的程序不可用，请检查路径。'
        elif aid == 'claude_code':
            hint = '已找到 Claude Code。请在原工具中确认登录。接入工作区后仅可读取。' if installed else '未安装 · 适合已有 Claude Pro / Max 订阅用户'
        elif aid == 'codex':
            hint = '已找到 Codex。请在原工具中确认登录状态。' if installed else '安装 Codex 并登录后，点「重新检测」。'
        else:
            hint = '已找到 Antigravity。请在原工具中确认登录状态。' if installed else '未安装 · Google 原厂 ACP 引擎'
        return installed, False, hint

    def list_agents(self) -> dict:
        items = []
        for spec in NATIVE_CODING_AGENTS:
            aid = spec['id']
            installed, running, hint = self._detect_agent(spec)
            st = self._read_state(aid)
            items.append({
                'id': aid,
                'name': spec['name'],
                'provider': spec['provider'],
                'default_model': spec['default_model'],
                'badge': spec['badge'],
                'description': spec['description'],
                'download_url': spec['download_url'],
                'install_cmd': spec['install_cmd'],
                'login_cmd': spec['login_cmd'],
                'capabilities': list(spec['capabilities']),
                'tier': spec['tier'],
                'installed': installed,
                'service_running': running,
                'status_hint': hint,
                'keep_provider_only': True,
                'synced': bool(st.get('synced', False)),
                'synced_items': list(st.get('synced_items') or ()),
                'synced_at': str(st.get('synced_at') or ''),
            })
        return {
            'agents': items,
            'ladder': [
                {
                    'step': 1,
                    'title': 'DeepSeek Harness（国内零 Key 体验）',
                    'desc': '安装并登录即可领取 2 元新人额度，直接上手原厂代理。',
                    'url': 'https://github.com/deepseek-ai/deepseek-harness',
                },
                {
                    'step': 2,
                    'title': '硅基流动 SiliconFlow（免费额度扩充）',
                    'desc': '含作者邀请码，新用户注册双方均可获赠官方免费额度（完全自愿，也可自行前往官网）。',
                    'url': SILICONFLOW_REFERRAL_URL,
                },
                {
                    'step': 3,
                    'title': 'Claude Code / Codex（原厂满血订阅）',
                    'desc': '保留各家自己的订阅账号（最省钱），通过 StarBot 统一调度与可选安全钩子同步。',
                    'url': 'https://github.com/openai/codex',
                },
                {
                    'step': 4,
                    'title': 'Bot 的电脑（7×24 云主机进阶）',
                    'desc': '需要电脑关机也能挂机看屏操控时，可自行租用 Windows 云主机接入（如雨云邀请链接，完全自愿）。',
                    'url': RAINYUN_REFERRAL_URL,
                },
            ],
        }

    def _compose_rules_markdown(self, rules: list[dict], memories: list[dict]) -> str:
        lines = [
            '# StarBot 同步规则与长期记忆（保留原厂订阅，可随时一键撤回）',
            '',
            '> 以下内容由 StarBot（星穹小伴）按你的授权自动同步，绝不改动你的模型订阅或 API Key。',
        ]
        active_rules = [r for r in (rules or ()) if isinstance(r, dict) and r.get('enabled', True) and str(r.get('content') or '').strip()]
        if active_rules:
            lines.append('')
            lines.append('## 全局工作规则')
            for r in active_rules[:12]:
                title = str(r.get('name') or '规则').strip()
                body = str(r.get('content') or '').strip()[:600]
                lines.append(f'- **{title}**：{body}')
        long_mems = [m for m in (memories or ()) if isinstance(m, dict) and str(m.get('content') or '').strip()]
        if long_mems:
            lines.append('')
            lines.append('## 用户长期偏好与记忆')
            for m in long_mems[:25]:
                cat = str(m.get('category') or '偏好').strip()
                txt = str(m.get('content') or '').strip()[:200]
                lines.append(f'- [{cat}] {txt}')
        if not active_rules and not long_mems:
            lines.append('')
            lines.append('- 默认使用简洁、正式的简体中文回复，优先保证变更安全可回滚。')
        return '\n'.join(lines)

    def _ensure_hook_script(self) -> Path:
        self.hooks_dir.mkdir(parents=True, exist_ok=True)
        script_path = self.hooks_dir / HOOK_SCRIPT_NAME
        audit_path = self.hooks_dir / 'hook-audit.jsonl'
        atomic_write(script_path, _build_policy_hook_script(audit_path), True)
        return script_path

    def sync_agent(
        self,
        agent_id: str,
        *,
        rules: list[dict] | None = None,
        memories: list[dict] | None = None,
        skills: list[dict] | None = None,
        mcp_servers: list[dict] | None = None,
        sync_rules: bool = True,
        sync_skills: bool = True,
        sync_hooks: bool = True,
        sync_mcp: bool = False,
    ) -> dict:
        aid = str(agent_id or '').strip().lower()
        if aid not in _AGENT_MAP:
            raise ValueError(f'未知的编码代理 ID：{aid}')
        spec = _AGENT_MAP[aid]
        caps = set(spec['capabilities'])
        paths = self._agent_paths(aid)

        with self.lock:
            prev_state = self._read_state(aid)
            synced_items = []
            managed_skill_dirs = list(prev_state.get('managed_skill_dirs') or ())
            created_files = set(prev_state.get('created_files') or ())

            # 1) 同步全局规则与长期记忆（仅写入显式标记区块，不破坏用户原有内容）
            if sync_rules and 'rules' in caps and 'rules' in paths:
                rules_file: Path = paths['rules']
                rules_file.parent.mkdir(parents=True, exist_ok=True)
                existed = rules_file.is_file()
                old_text = rules_file.read_text(encoding='utf-8-sig') if existed else ''
                if not existed:
                    created_files.add(str(rules_file))
                md_body = self._compose_rules_markdown(rules or [], memories or [])
                new_text = _upsert_managed_block(old_text, RULES_START, RULES_END, md_body)
                atomic_write(rules_file, new_text, True)
                synced_items.append('rules')

            # 2) 同步启用的自定义 Skills（仅写到 starbot-* 目录，零冲突）
            if sync_skills and 'skills' in caps and 'skills' in paths:
                skills_root: Path = paths['skills']
                skills_root.mkdir(parents=True, exist_ok=True)
                # 先清理上一次 StarBot 写入的旧目录
                for old_dir in list(managed_skill_dirs):
                    p_old = Path(old_dir)
                    if p_old.name.startswith('starbot-') and p_old.is_dir():
                        shutil.rmtree(p_old, ignore_errors=True)
                managed_skill_dirs = []
                enabled_skills = [
                    s for s in (skills or ())
                    if isinstance(s, dict) and s.get('enabled', True) and str(s.get('content') or '').strip()
                ]
                for s in enabled_skills[:30]:
                    slug = _safe_slug(s.get('id') or s.get('name') or 'skill')
                    target_dir = skills_root / f'starbot-{slug}'
                    target_dir.mkdir(parents=True, exist_ok=True)
                    sname = str(s.get('name') or slug).strip()
                    sdesc = str(s.get('description') or '由 StarBot 同步的自定义技能').strip().replace('\n', ' ')
                    scontent = str(s.get('content') or '').strip()
                    skill_md = f'---\nname: starbot-{slug}\ndescription: {sdesc}\n---\n\n# {sname}\n\n{scontent}\n'
                    atomic_write(target_dir / 'SKILL.md', skill_md, True)
                    managed_skill_dirs.append(str(target_dir))
                synced_items.append('skills')

            # 3) 同步 Claude Code PreToolUse 安全拦截钩子（保留全部原有 settings.json 配置与订阅）
            hook_cmd_str = ''
            if sync_hooks and 'hooks' in caps and 'settings' in paths:
                settings_file: Path = paths['settings']
                settings_file.parent.mkdir(parents=True, exist_ok=True)
                existed = settings_file.is_file()
                if not existed:
                    created_files.add(str(settings_file))
                data = {}
                if existed:
                    try:
                        parsed = json.loads(settings_file.read_text(encoding='utf-8-sig'))
                        if isinstance(parsed, dict):
                            data = parsed
                    except (OSError, ValueError):
                        raise ValueError(f'{settings_file.name} 不是有效 JSON，为保护你的原配置已中止写入。')
                script_path = self._ensure_hook_script()
                py_exe = sys.executable if (sys.executable and not getattr(sys, 'frozen', False)) else (shutil.which('python') or 'python')
                hook_cmd_str = f'"{py_exe}" "{script_path}"'
                hooks_obj = data.setdefault('hooks', {})
                if not isinstance(hooks_obj, dict):
                    hooks_obj = {}
                    data['hooks'] = hooks_obj
                pre_list = hooks_obj.get('PreToolUse')
                if not isinstance(pre_list, list):
                    pre_list = []
                # 先移除旧的 StarBot 钩子条目，避免重复叠加
                filtered = [
                    entry for entry in pre_list
                    if HOOK_SCRIPT_NAME not in json.dumps(entry, ensure_ascii=False)
                ]
                filtered.append({
                    'matcher': 'Bash',
                    'hooks': [{
                        'type': 'command',
                        'command': hook_cmd_str,
                    }],
                })
                hooks_obj['PreToolUse'] = filtered
                atomic_write(settings_file, json.dumps(data, ensure_ascii=False, indent=2) + '\n', True)
                synced_items.append('hooks')

            # 4) 同步 Codex 受管 MCP 片段（仅添加用户尚未定义的 stdio MCP）
            if sync_mcp and 'mcp' in caps and 'config_toml' in paths:
                toml_file: Path = paths['config_toml']
                toml_file.parent.mkdir(parents=True, exist_ok=True)
                existed = toml_file.is_file()
                old_toml = toml_file.read_text(encoding='utf-8-sig') if existed else ''
                if not existed:
                    created_files.add(str(toml_file))
                base_toml, _ = _strip_managed_block(old_toml, TOML_MCP_START, TOML_MCP_END)
                enabled_mcps = [
                    m for m in (mcp_servers or ())
                    if isinstance(m, dict)
                    and m.get('enabled', True)
                    and str(m.get('transport') or 'stdio').lower() == 'stdio'
                    and str(m.get('command') or '').strip()
                ]
                mcp_blocks = []
                for m in enabled_mcps[:16]:
                    mid = _safe_slug(m.get('id') or m.get('name') or 'mcp').replace('-', '_')
                    header = f'[mcp_servers.starbot_{mid}]'
                    if header in base_toml:
                        continue
                    cmd_str = str(m.get('command') or '').strip()
                    args_list = [str(a) for a in (m.get('args') or ())]
                    args_toml = ', '.join(_toml_str(a) for a in args_list)
                    mcp_blocks.append(f'{header}\ncommand = {_toml_str(cmd_str)}\nargs = [{args_toml}]')
                if mcp_blocks:
                    new_toml = _upsert_managed_block(base_toml, TOML_MCP_START, TOML_MCP_END, '\n\n'.join(mcp_blocks))
                    atomic_write(toml_file, new_toml, True)
                    synced_items.append('mcp')

            new_state = {
                'agent_id': aid,
                'synced': bool(synced_items),
                'synced_items': synced_items,
                'synced_at': _now_iso(),
                'managed_skill_dirs': managed_skill_dirs,
                'created_files': sorted(created_files),
                'hook_cmd': hook_cmd_str,
                'keep_provider_only': True,
            }
            self._write_state(aid, new_state)

        return {
            'ok': True,
            'agent_id': aid,
            'synced_items': synced_items,
            'keep_provider_only': True,
            'message': f'已将 StarBot 的 {", ".join(synced_items) or "配置"} 安全同步至 {spec["name"]}（保留原厂订阅，随时可一键撤回）。',
            **self.list_agents(),
        }

    def remove_sync(self, agent_id: str) -> dict:
        """无损撤回 StarBot 写入该代理的所有受管片段、Skills 与钩子，完好保留用户自身配置。"""
        aid = str(agent_id or '').strip().lower()
        if aid not in _AGENT_MAP:
            raise ValueError(f'未知的编码代理 ID：{aid}')
        spec = _AGENT_MAP[aid]
        paths = self._agent_paths(aid)

        with self.lock:
            prev_state = self._read_state(aid)
            created_files = set(prev_state.get('created_files') or ())
            removed = []

            # 1) 移除规则/记忆受管块
            if 'rules' in paths and paths['rules'].is_file():
                rf: Path = paths['rules']
                old_text = rf.read_text(encoding='utf-8-sig')
                cleaned, changed = _strip_managed_block(old_text, RULES_START, RULES_END)
                if changed:
                    if not cleaned.strip() and str(rf) in created_files:
                        rf.unlink(missing_ok=True)
                    else:
                        atomic_write(rf, cleaned, True)
                    removed.append('rules')

            # 2) 移除 StarBot 创建的 starbot-* Skill 目录
            skill_removed = False
            for d_str in (prev_state.get('managed_skill_dirs') or ()):
                p_dir = Path(d_str)
                if p_dir.name.startswith('starbot-') and p_dir.is_dir():
                    shutil.rmtree(p_dir, ignore_errors=True)
                    skill_removed = True
            if 'skills' in paths and paths['skills'].is_dir():
                for child in paths['skills'].iterdir():
                    if child.is_dir() and child.name.startswith('starbot-'):
                        shutil.rmtree(child, ignore_errors=True)
                        skill_removed = True
            if skill_removed:
                removed.append('skills')

            # 3) 移除 Claude Code settings.json 中的 StarBot PreToolUse 钩子
            if 'settings' in paths and paths['settings'].is_file():
                sf: Path = paths['settings']
                try:
                    data = json.loads(sf.read_text(encoding='utf-8-sig'))
                except (OSError, ValueError):
                    data = None
                if isinstance(data, dict) and isinstance(data.get('hooks'), dict):
                    pre_list = data['hooks'].get('PreToolUse')
                    if isinstance(pre_list, list):
                        filtered = [
                            entry for entry in pre_list
                            if HOOK_SCRIPT_NAME not in json.dumps(entry, ensure_ascii=False)
                        ]
                        if len(filtered) != len(pre_list):
                            if filtered:
                                data['hooks']['PreToolUse'] = filtered
                            else:
                                data['hooks'].pop('PreToolUse', None)
                            if not data['hooks']:
                                data.pop('hooks', None)
                            if not data and str(sf) in created_files:
                                sf.unlink(missing_ok=True)
                            else:
                                atomic_write(sf, json.dumps(data, ensure_ascii=False, indent=2) + '\n', True)
                            removed.append('hooks')

            # 4) 移除 Codex config.toml 中的 StarBot 受管 MCP 区块
            if 'config_toml' in paths and paths['config_toml'].is_file():
                tf: Path = paths['config_toml']
                old_toml = tf.read_text(encoding='utf-8-sig')
                cleaned, changed = _strip_managed_block(old_toml, TOML_MCP_START, TOML_MCP_END)
                if changed:
                    if not cleaned.strip() and str(tf) in created_files:
                        tf.unlink(missing_ok=True)
                    else:
                        atomic_write(tf, cleaned, True)
                    removed.append('mcp')

            self._write_state(aid, {
                'agent_id': aid,
                'synced': False,
                'synced_items': [],
                'synced_at': '',
                'managed_skill_dirs': [],
                'created_files': [],
                'keep_provider_only': True,
            })

        return {
            'ok': True,
            'agent_id': aid,
            'removed_items': removed,
            'message': f'已从 {spec["name"]} 无损撤回 StarBot 同步配置（原有个人配置与订阅不受影响）。',
            **self.list_agents(),
        }
