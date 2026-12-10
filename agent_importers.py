"""跨 Agent 插件生态兼容中心：一键只读扫描并安全导入 Claude Code / Claude Desktop / Cursor / Codex / Antigravity / OpenCode / OpenClaw 的 MCP、Skills 与 Rules。"""

import json
import os
from pathlib import Path
try:
    import tomllib
except ImportError:
    tomllib = None

from agent_extensions import _safe_mcp_id, _safe_skill_id, parse_frontmatter_markdown


SOURCE_LABELS = {
    'claude-code': 'Claude Code',
    'claude-desktop': 'Claude Desktop',
    'cursor': 'Cursor',
    'codex': 'OpenAI Codex',
    'antigravity': 'Antigravity',
    'opencode': 'OpenCode',
    'openclaw': 'OpenClaw / Agent Skills',
}


def _read_json_safe(path: Path):
    try:
        if path.is_file():
            return json.loads(path.read_text(encoding='utf-8-sig'))
    except (OSError, ValueError):
        pass
    return None


def _read_toml_safe(path: Path):
    if tomllib is None:
        return None
    try:
        if path.is_file():
            return tomllib.loads(path.read_text(encoding='utf-8-sig'))
    except (OSError, ValueError):
        pass
    return None


def _normalize_mcp_entry(source: str, raw_id: str, cfg: dict, origin_path: str) -> dict | None:
    if not isinstance(cfg, dict):
        return None
    if cfg.get('disabled') is True or cfg.get('enabled') is False:
        enabled_default = False
    else:
        enabled_default = True
    # 兼容 OpenCode 风格: {"type": "local", "command": ["npx", "-y", "..."], "environment": {...}}
    raw_cmd = cfg.get('command')
    args = list(cfg.get('args') or ())
    if isinstance(raw_cmd, list) and raw_cmd:
        cmd = str(raw_cmd[0])
        args = [str(x) for x in raw_cmd[1:]] + [str(x) for x in args]
    else:
        cmd = str(raw_cmd or '').strip()
        args = [str(x) for x in args]

    url = str(cfg.get('url') or cfg.get('serverUrl') or cfg.get('endpoint') or '').strip()
    raw_type = str(cfg.get('type') or cfg.get('transport') or '').strip().lower()
    if raw_type in ('http', 'streamable-http', 'streamable_http', 'remote'):
        transport = 'http'
    elif raw_type == 'sse':
        transport = 'sse'
    elif url and not cmd:
        transport = 'sse' if url.rstrip('/').endswith('/sse') else 'http'
    else:
        transport = 'stdio'

    if transport == 'stdio' and not cmd:
        return None
    if transport in ('http', 'sse') and not url.startswith(('https://', 'http://127.0.0.1', 'http://localhost')):
        return None

    env = {}
    for k, v in (cfg.get('env') or cfg.get('environment') or {}).items():
        if str(k).strip():
            env[str(k).strip()] = str(v if v is not None else '')

    headers = {}
    for k, v in (cfg.get('headers') or cfg.get('http_headers') or {}).items():
        if str(k).strip():
            headers[str(k).strip()] = str(v if v is not None else '')
    bearer_env = str(cfg.get('bearer_token_env_var') or '').strip()
    if bearer_env and 'Authorization' not in headers:
        headers['Authorization'] = f'Bearer ${{{bearer_env}}}'

    sid = _safe_mcp_id(raw_id)
    summary = f'{cmd} {" ".join(args[:3])}'.strip() if transport == 'stdio' else url
    return {
        'item_key': f'mcp:{source}:{sid}',
        'kind': 'mcp',
        'source': source,
        'source_label': SOURCE_LABELS.get(source, source),
        'id': sid,
        'name': str(raw_id or sid)[:80],
        'description': f'来自 {SOURCE_LABELS.get(source, source)}（{transport.upper()} · {summary[:80]}）',
        'transport': transport,
        'command': cmd,
        'args': args,
        'cwd': str(cfg.get('cwd') or '').strip(),
        'url': url,
        'env': env,
        'headers': headers,
        'enabled': enabled_default,
        'origin_path': origin_path,
    }


def _scan_skill_dir(source: str, base_dir: Path, out: list, seen_keys: set, max_items: int = 40):
    if not base_dir.is_dir():
        return
    count = 0
    for md in sorted(base_dir.glob('*/SKILL.md')):
        if count >= max_items:
            break
        if md.parent.name.startswith('.'):
            continue
        try:
            raw = md.read_text(encoding='utf-8-sig', errors='replace')[:14000]
        except OSError:
            continue
        meta, body = parse_frontmatter_markdown(raw)
        if not body and not raw.strip():
            continue
        slug = _safe_skill_id(str(meta.get('name') or md.parent.name))
        key = f'skill:{source}:{slug}'
        if key in seen_keys:
            continue
        seen_keys.add(key)
        scripts = [p.name for p in sorted((md.parent / 'scripts').glob('*'))[:12] if p.is_file()] if (md.parent / 'scripts').is_dir() else []
        refs = [p.name for p in sorted((md.parent / 'references').glob('*'))[:12] if p.is_file()] if (md.parent / 'references').is_dir() else []
        out.append({
            'item_key': key,
            'kind': 'skill',
            'source': source,
            'source_label': SOURCE_LABELS.get(source, source),
            'id': slug,
            'name': str(meta.get('name') or md.parent.name)[:80],
            'description': str(meta.get('description') or f'来自 {SOURCE_LABELS.get(source, source)} 技能目录')[:200],
            'prompt': body or raw.strip(),
            'always_on': bool(meta.get('alwaysapply', False)),
            'source_dir': str(md.parent),
            'scripts': scripts,
            'references': refs,
            'origin_path': str(md),
        })
        count += 1


def _scan_commands_dir(source: str, cmd_dir: Path, out: list, seen_keys: set, max_items: int = 30):
    if not cmd_dir.is_dir():
        return
    count = 0
    for md in sorted(cmd_dir.rglob('*.md')):
        if count >= max_items:
            break
        try:
            raw = md.read_text(encoding='utf-8-sig', errors='replace')[:10000]
        except OSError:
            continue
        meta, body = parse_frontmatter_markdown(raw)
        if not body:
            continue
        rel_stem = md.relative_to(cmd_dir).with_suffix('').as_posix().replace('/', '-')
        slug = _safe_skill_id(str(meta.get('name') or rel_stem))
        key = f'skill:{source}:cmd-{slug}'
        if key in seen_keys:
            continue
        seen_keys.add(key)
        out.append({
            'item_key': key,
            'kind': 'skill',
            'source': source,
            'source_label': SOURCE_LABELS.get(source, source),
            'id': slug,
            'name': f'/{slug}',
            'description': str(meta.get('description') or f'来自 {SOURCE_LABELS.get(source, source)} 斜杠命令')[:200],
            'prompt': body,
            'always_on': False,
            'source_dir': str(md.parent),
            'scripts': [],
            'references': [],
            'origin_path': str(md),
        })
        count += 1


def _scan_rule_file(source: str, path: Path, out: list, seen_keys: set, fallback_name: str = ''):
    if not path.is_file():
        return
    try:
        raw = path.read_text(encoding='utf-8-sig', errors='replace')[:10000]
    except OSError:
        return
    meta, body = parse_frontmatter_markdown(raw)
    content = body or raw.strip()
    if not content:
        return
    name = str(meta.get('name') or fallback_name or path.stem)[:80]
    rid = _safe_skill_id(f'{source}-{name}')
    key = f'rule:{source}:{rid}'
    if key in seen_keys:
        return
    seen_keys.add(key)
    globs = meta.get('globs') or meta.get('paths') or []
    if isinstance(globs, str):
        globs = [g.strip() for g in globs.split(',') if g.strip()]
    out.append({
        'item_key': key,
        'kind': 'rule',
        'source': source,
        'source_label': SOURCE_LABELS.get(source, source),
        'id': rid,
        'name': name,
        'description': str(meta.get('description') or f'来自 {SOURCE_LABELS.get(source, source)} ({path.name})')[:200],
        'content': content,
        'always_apply': bool(meta.get('alwaysapply', not globs)),
        'globs': list(globs),
        'origin_path': str(path),
    })


def _collect_all_raw(workspace_root: str = '', *, home_dir: Path | None = None, appdata_dir: Path | None = None) -> list[dict]:
    home = home_dir or Path.home()
    appdata = appdata_dir or Path(os.environ.get('APPDATA') or (home / 'AppData' / 'Roaming'))
    ws = Path(workspace_root) if workspace_root else None
    items: list[dict] = []
    seen: set[str] = set()

    def _add_mcp_map(source: str, mapping: dict, origin: Path):
        if not isinstance(mapping, dict):
            return
        for raw_id, cfg in mapping.items():
            rec = _normalize_mcp_entry(source, str(raw_id), cfg, str(origin))
            if rec and rec['item_key'] not in seen:
                seen.add(rec['item_key'])
                items.append(rec)

    # 1. Claude Desktop
    cd_cfg = appdata / 'Claude' / 'claude_desktop_config.json'
    d = _read_json_safe(cd_cfg)
    if isinstance(d, dict):
        _add_mcp_map('claude-desktop', d.get('mcpServers') or {}, cd_cfg)

    # 2. Claude Code（全局 + 工作区）
    cc_json = home / '.claude.json'
    d = _read_json_safe(cc_json)
    if isinstance(d, dict):
        _add_mcp_map('claude-code', d.get('mcpServers') or {}, cc_json)
        if ws and isinstance(d.get('projects'), dict):
            for proj_path, pcfg in d['projects'].items():
                if isinstance(pcfg, dict) and Path(proj_path).resolve().as_posix().lower() == ws.resolve().as_posix().lower():
                    _add_mcp_map('claude-code', pcfg.get('mcpServers') or {}, cc_json)
    if ws:
        ws_mcp = ws / '.mcp.json'
        d = _read_json_safe(ws_mcp)
        if isinstance(d, dict):
            _add_mcp_map('claude-code', d.get('mcpServers') or {}, ws_mcp)
    _scan_skill_dir('claude-code', home / '.claude' / 'skills', items, seen)
    _scan_commands_dir('claude-code', home / '.claude' / 'commands', items, seen)
    _scan_rule_file('claude-code', home / '.claude' / 'CLAUDE.md', items, seen, '全局 CLAUDE.md')
    if (home / '.claude' / 'rules').is_dir():
        for rp in sorted((home / '.claude' / 'rules').glob('*.md'))[:20]:
            _scan_rule_file('claude-code', rp, items, seen)
    if ws:
        _scan_skill_dir('claude-code', ws / '.claude' / 'skills', items, seen)
        _scan_commands_dir('claude-code', ws / '.claude' / 'commands', items, seen)
        _scan_rule_file('claude-code', ws / 'CLAUDE.md', items, seen, '工作区 CLAUDE.md')

    # 3. Cursor（全局 + 工作区）
    for c_mcp in ([home / '.cursor' / 'mcp.json'] + ([ws / '.cursor' / 'mcp.json'] if ws else [])):
        d = _read_json_safe(c_mcp)
        if isinstance(d, dict):
            _add_mcp_map('cursor', d.get('mcpServers') or {}, c_mcp)
    _scan_skill_dir('cursor', home / '.cursor' / 'skills', items, seen)
    if (home / '.cursor' / 'rules').is_dir():
        for rp in sorted((home / '.cursor' / 'rules').glob('*.mdc'))[:20]:
            _scan_rule_file('cursor', rp, items, seen)
    if ws:
        _scan_skill_dir('cursor', ws / '.cursor' / 'skills', items, seen)
        _scan_rule_file('cursor', ws / '.cursorrules', items, seen, '工作区 .cursorrules')
        if (ws / '.cursor' / 'rules').is_dir():
            for rp in sorted((ws / '.cursor' / 'rules').glob('*.mdc'))[:20]:
                _scan_rule_file('cursor', rp, items, seen)

    # 4. OpenAI Codex（config.toml + skills + AGENTS.md）
    for cx_toml in ([home / '.codex' / 'config.toml'] + ([ws / '.codex' / 'config.toml'] if ws else [])):
        t = _read_toml_safe(cx_toml)
        if isinstance(t, dict):
            _add_mcp_map('codex', t.get('mcp_servers') or {}, cx_toml)
    _scan_skill_dir('codex', home / '.codex' / 'skills', items, seen)
    _scan_rule_file('codex', home / '.codex' / 'AGENTS.md', items, seen, 'Codex 全局 AGENTS.md')
    if ws:
        _scan_rule_file('codex', ws / 'AGENTS.md', items, seen, '工作区 AGENTS.md')

    # 5. Antigravity（mcp_config.json + config/skills + config/plugins）
    for agy_mcp in (home / '.gemini' / 'antigravity' / 'mcp_config.json', home / '.gemini' / 'settings.json'):
        d = _read_json_safe(agy_mcp)
        if isinstance(d, dict):
            _add_mcp_map('antigravity', d.get('mcpServers') or {}, agy_mcp)
    _scan_skill_dir('antigravity', home / '.gemini' / 'config' / 'skills', items, seen)
    plugins_dir = home / '.gemini' / 'config' / 'plugins'
    if plugins_dir.is_dir():
        for pdir in sorted(plugins_dir.iterdir())[:20]:
            if not pdir.is_dir():
                continue
            _scan_skill_dir('antigravity', pdir / 'skills', items, seen)
            if (pdir / 'rules').is_dir():
                for rp in sorted((pdir / 'rules').glob('*.md'))[:10]:
                    _scan_rule_file('antigravity', rp, items, seen, f'{pdir.name}-{rp.stem}')

    # 6. OpenCode
    for oc_json in ([home / '.config' / 'opencode' / 'opencode.json'] + ([ws / 'opencode.json'] if ws else [])):
        d = _read_json_safe(oc_json)
        if isinstance(d, dict):
            _add_mcp_map('opencode', d.get('mcp') or d.get('mcpServers') or {}, oc_json)

    # 7. OpenClaw 与通用 ~/.agents/skills 标准目录
    _scan_skill_dir('openclaw', home / '.agents' / 'skills', items, seen)
    _scan_skill_dir('openclaw', home / '.openclaw' / 'workspace' / 'skills', items, seen)
    oclaw_json = home / '.openclaw' / 'openclaw.json'
    d = _read_json_safe(oclaw_json)
    if isinstance(d, dict):
        _add_mcp_map('openclaw', d.get('mcpServers') or {}, oclaw_json)

    return items


def scan_external_agents(workspace_root: str = '', *, mcp_manager=None, skill_manager=None, rule_manager=None,
                         home_dir: Path | None = None, appdata_dir: Path | None = None) -> dict:
    """只读扫描本机全部主流 Agent 插件配置，返回完全脱敏后的结构化清单。"""
    raw_items = _collect_all_raw(workspace_root, home_dir=home_dir, appdata_dir=appdata_dir)
    existing_mcps = {s.get('id') for s in (mcp_manager.list_servers() if mcp_manager else ())}
    existing_skills = {s.get('id') for s in (skill_manager.list_skills(workspace_root) if skill_manager else ())}
    existing_rules = {r.get('id') for r in (rule_manager.list_rules(workspace_root) if rule_manager else ())}

    public_items = []
    counts_by_source = {}
    for it in raw_items:
        kind = it['kind']
        installed = (
            (kind == 'mcp' and it['id'] in existing_mcps)
            or (kind == 'skill' and it['id'] in existing_skills)
            or (kind == 'rule' and it['id'] in existing_rules)
        )
        src = it['source']
        counts_by_source[src] = counts_by_source.get(src, 0) + 1
        rec = {
            'item_key': it['item_key'],
            'kind': kind,
            'source': src,
            'source_label': it['source_label'],
            'id': it['id'],
            'name': it['name'],
            'description': it['description'],
            'installed': installed,
            'origin_path': it['origin_path'],
        }
        if kind == 'mcp':
            rec['transport'] = it['transport']
            rec['target_preview'] = (f'{it["command"]} {" ".join(it["args"][:3])}'.strip() if it['transport'] == 'stdio' else it['url'])
            rec['has_secrets'] = bool(it.get('env') or it.get('headers'))
            rec['env_keys'] = list((it.get('env') or {}).keys())
            rec['header_keys'] = list((it.get('headers') or {}).keys())
        elif kind == 'skill':
            rec['has_scripts'] = bool(it.get('scripts'))
            rec['has_references'] = bool(it.get('references'))
            rec['preview'] = (it.get('prompt') or '')[:180]
        elif kind == 'rule':
            rec['always_apply'] = bool(it.get('always_apply', True))
            rec['globs'] = list(it.get('globs') or ())
            rec['preview'] = (it.get('content') or '')[:180]
        public_items.append(rec)

    sources_summary = [
        {'id': sid, 'label': SOURCE_LABELS.get(sid, sid), 'count': cnt}
        for sid, cnt in sorted(counts_by_source.items(), key=lambda kv: -kv[1])
    ]
    return {
        'items': public_items,
        'sources': sources_summary,
        'total': len(public_items),
        'counts': {
            'mcp': sum(1 for x in public_items if x['kind'] == 'mcp'),
            'skill': sum(1 for x in public_items if x['kind'] == 'skill'),
            'rule': sum(1 for x in public_items if x['kind'] == 'rule'),
        },
    }


def import_external_items(item_keys: list[str], workspace_root: str = '', *, mcp_manager, skill_manager, rule_manager,
                          home_dir: Path | None = None, appdata_dir: Path | None = None) -> dict:
    """按 item_keys 直接从本机原始文件服务端重读并导入至 StarBot（敏感凭据不经 HTTP 传输）。"""
    wanted = {str(k).strip() for k in (item_keys or ()) if str(k).strip()}
    if not wanted:
        raise ValueError('请至少勾选一项要导入的插件、技能或规则。')
    raw_items = _collect_all_raw(workspace_root, home_dir=home_dir, appdata_dir=appdata_dir)
    by_key = {it['item_key']: it for it in raw_items}
    imported = {'mcp': [], 'skill': [], 'rule': [], 'errors': []}

    for k in wanted:
        it = by_key.get(k)
        if not it:
            imported['errors'].append(f'未找到可导入项：{k}')
            continue
        try:
            if it['kind'] == 'mcp':
                mcp_manager.upsert_server({
                    'id': it['id'],
                    'name': it['name'],
                    'description': it['description'],
                    'transport': it['transport'],
                    'command': it['command'],
                    'args': it['args'],
                    'cwd': it['cwd'],
                    'url': it['url'],
                    'env': it['env'],
                    'headers': it['headers'],
                    'enabled': True,
                    'source': it['source'],
                })
                imported['mcp'].append(it['name'])
            elif it['kind'] == 'skill':
                skill_manager.upsert_skill({
                    'id': it['id'],
                    'name': it['name'],
                    'description': it['description'],
                    'prompt': it['prompt'],
                    'always_on': it['always_on'],
                    'source': it['source'],
                    'source_dir': it['source_dir'],
                    'scripts': it['scripts'],
                    'references': it['references'],
                })
                imported['skill'].append(it['name'])
            elif it['kind'] == 'rule':
                rule_manager.upsert_rule({
                    'id': it['id'],
                    'name': it['name'],
                    'description': it['description'],
                    'content': it['content'],
                    'enabled': True,
                    'always_apply': it['always_apply'],
                    'globs': it['globs'],
                    'source': it['source'],
                })
                imported['rule'].append(it['name'])
        except Exception as exc:
            imported['errors'].append(f'{it["name"]}: {exc}')

    return {
        'ok': True,
        'imported': imported,
        'total_imported': len(imported['mcp']) + len(imported['skill']) + len(imported['rule']),
    }
