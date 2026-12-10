"""StarBot 100X 极速引擎：批量百路 Map-Reduce、智能极速分流、多角色流水线、自愈验证闭环与剪贴板闪电处理。"""

from concurrent.futures import ThreadPoolExecutor, as_completed
import csv
from datetime import datetime, timezone
import fnmatch
import io
import json
import os
from pathlib import Path
import random
import re
import threading
import time
from uuid import uuid4

from attachments import AttachmentError, extract_document_text
from computer_use import fetch_public_url
from machine import atomic_write
from providers import ProviderError
from subagent_pool import MAX_SUBAGENT_CONCURRENCY, _is_transient_error


def _now_iso():
    return datetime.now(timezone.utc).astimezone().isoformat(timespec='seconds')


# ============================================================================
# 1. Turbo 全局极速配置（智能分流 + 自愈验证闭环 + 批量默认并发）
# ============================================================================

DEFAULT_TURBO_CONFIG = {
    'auto_router_enabled': False,
    'default_batch_concurrency': 16,
    'verify_enabled': False,
    'verify_cmd': '',
    'verify_max_rounds': 3,
}


class TurboConfigStore:
    """持久化读写 100X 极速引擎配置（<data_dir>/turbo-config.json）。"""

    def __init__(self, data_dir):
        self.path = Path(data_dir) / 'turbo-config.json'
        self.lock = threading.Lock()

    def read(self):
        cfg = dict(DEFAULT_TURBO_CONFIG)
        if not self.path.is_file():
            return cfg
        try:
            raw = json.loads(self.path.read_text(encoding='utf-8'))
            if isinstance(raw, dict):
                if isinstance(raw.get('auto_router_enabled'), bool):
                    cfg['auto_router_enabled'] = raw['auto_router_enabled']
                if isinstance(raw.get('default_batch_concurrency'), int):
                    cfg['default_batch_concurrency'] = max(1, min(MAX_SUBAGENT_CONCURRENCY, raw['default_batch_concurrency']))
                if isinstance(raw.get('verify_enabled'), bool):
                    cfg['verify_enabled'] = raw['verify_enabled']
                if isinstance(raw.get('verify_cmd'), str):
                    cfg['verify_cmd'] = raw['verify_cmd'].strip()[:300]
                if isinstance(raw.get('verify_max_rounds'), int):
                    cfg['verify_max_rounds'] = max(1, min(5, raw['verify_max_rounds']))
        except (OSError, ValueError):
            pass
        return cfg

    def update(self, patch):
        if not isinstance(patch, dict):
            raise ValueError('极速引擎配置格式无效。')
        with self.lock:
            cfg = self.read()
            if 'auto_router_enabled' in patch:
                cfg['auto_router_enabled'] = bool(patch['auto_router_enabled'])
            if 'default_batch_concurrency' in patch:
                try:
                    n = int(patch['default_batch_concurrency'])
                except (TypeError, ValueError) as exc:
                    raise ValueError(f'批量并发数需为 1–{MAX_SUBAGENT_CONCURRENCY} 的整数。') from exc
                cfg['default_batch_concurrency'] = max(1, min(MAX_SUBAGENT_CONCURRENCY, n))
            if 'verify_enabled' in patch:
                cfg['verify_enabled'] = bool(patch['verify_enabled'])
            if 'verify_cmd' in patch:
                cfg['verify_cmd'] = str(patch['verify_cmd'] or '').strip()[:300]
            if 'verify_max_rounds' in patch:
                try:
                    r = int(patch['verify_max_rounds'])
                except (TypeError, ValueError) as exc:
                    raise ValueError('自愈最大轮数需为 1–5 的整数。') from exc
                cfg['verify_max_rounds'] = max(1, min(5, r))
            self.path.parent.mkdir(parents=True, exist_ok=True)
            atomic_write(self.path, json.dumps(cfg, ensure_ascii=False, indent=2) + '\n', True)
            return cfg


# ============================================================================
# 2. 智能极速分流器（Auto-Router：<1ms 零额外 LLM 调用）
# ============================================================================

_HEAVY_KEYWORDS = (
    '架构', '重构', '深度审查', '代码审查', '排查', '根因', '调试', 'debug', 'refactor',
    '修改文件', '改代码', '写一个完整', '从零实现', '帮我写整个', '多文件', '全仓', '整个项目',
    '编译', '测试', '部署', '安全审计', '性能分析', '浏览器', '打开网页', '点击', '截图',
    '建群', '组队', '让调研员', '让实施员', '让验证员', '让撰稿员', '让拆解员', '/code-review', '/bug-hunt',
)
_FANOUT_KEYWORDS = (
    '并发调研', '多源对比', '并行分析', '横向对比', '同时查', '多角度调研', '全面对比',
    '对比分析这几个', '分别调研', '并行对比', '/research-brief',
)
_FAST_KEYWORDS = (
    '翻译', '润色', '改写', '总结', '概括', '提炼', '正则', 'regex', '解释一下', '什么意思',
    '怎么写', '报错', '错误原因', '转成json', '转成表格', '起个名', '取个名', '简短', '一句话',
    '帮我写封', '回复一下', 'translate', 'summarize', 'polish', 'explain',
)


def classify_smart_route(
    prompt: str,
    *,
    auto_router_enabled: bool,
    subagent_ready: bool,
    force_flagship: bool = False,
    local: bool = False,
    mode: str = 'chat',
    computer_use: bool = False,
    allow_edits: bool = False,
    web_search: bool = False,
    has_images: bool = False,
    has_attachments: bool = False,
    role_provider: str = 'acp',
    role_model: str = '',
    subagent_model: str = 'deepseek-v4.1-flash',
) -> dict:
    """零延迟决定本轮走「极速直出 dsv4.1 / 高并发扇出 / 原配旗舰模型」。"""
    if force_flagship:
        return {'tier': 'flagship', 'reason': '已按你的指令强制启用旗舰大脑深度作答'}
    if not auto_router_enabled or not subagent_ready or local or mode != 'chat':
        return {'tier': 'flagship', 'reason': '沿用角色原配模型'}
    if role_provider == 'demo' or (role_model and role_model.lower() == (subagent_model or '').lower()):
        return {'tier': 'flagship', 'reason': '当前角色已是高速模型'}
    if computer_use or allow_edits or has_images:
        return {'tier': 'flagship', 'reason': '涉及桌面操控/文件修改/识图，使用旗舰模型'}

    text = (prompt or '').strip()
    low = text.lower()
    if any(k in low for k in _FANOUT_KEYWORDS):
        return {'tier': 'fanout', 'reason': '识别为多源对比/并行调研任务，自动升档为旗舰×并发子代理'}
    if any(k in low for k in _HEAVY_KEYWORDS) or len(text) > 1800:
        return {'tier': 'flagship', 'reason': '识别为深度工程/复杂长任务，保留旗舰模型'}
    if not web_search and not has_attachments and (len(text) <= 420 or any(k in low for k in _FAST_KEYWORDS)):
        return {'tier': 'fast', 'reason': f'识别为轻量即时问答/文本处理，自动秒切 {subagent_model} 极速直出'}
    if len(text) <= 900 and any(k in low for k in _FAST_KEYWORDS):
        return {'tier': 'fast', 'reason': f'识别为轻量文本/总结任务，自动秒切 {subagent_model} 极速直出'}
    return {'tier': 'flagship', 'reason': '沿用角色原配模型'}


# ============================================================================
# 3. 批量百路 Map-Reduce 引擎（支持整个文件夹 / 多文件 / 多 URL / 文本清单）
# ============================================================================

BATCH_SKIP_DIRS = frozenset({
    '.git', '.svn', '.hg', 'node_modules', '__pycache__', '.venv', 'venv', 'env',
    'bin', 'obj', 'build', 'dist', '.idea', '.vscode', '.vs', 'EmbeddedEngine',
    'credentials', 'browser-profile', 'checkpoints',
})

BATCH_ALLOWED_SUFFIXES = frozenset({
    '.txt', '.md', '.markdown', '.rst', '.csv', '.tsv', '.json', '.jsonl', '.yaml', '.yml', '.toml', '.ini', '.xml', '.html', '.htm',
    '.py', '.cs', '.java', '.js', '.jsx', '.ts', '.tsx', '.go', '.rs', '.cpp', '.cc', '.c', '.h', '.hpp', '.php', '.rb', '.swift', '.kt', '.sql', '.sh', '.ps1', '.bat', '.cmd', '.css', '.scss', '.vue', '.svelte',
    '.pdf', '.docx', '.xlsx', '.pptx', '.log',
})

BATCH_PRESETS = (
    {
        'id': 'doc_extract',
        'name': '📄 批量文档关键信息提取',
        'description': '一次吞几十份 PDF/Word/Excel/合同/报告，抽取核心实体、日期、金额、风险与行动项。',
        'map_prompt': (
            '请从下面这份资料中提取高信息密度的结构化要点：\n'
            '1) 核心主题与一句话结论；\n'
            '2) 关键实体/数值/金额/日期（如有）；\n'
            '3) 潜在风险、异常点或待办行动项。\n'
            '直接输出紧凑要点，不要写客套话（简体中文）。'
        ),
        'reduce_prompt': (
            '请基于全部并行提取结果，交付一份可直接用于汇报决策的综合总结报告：\n'
            '1) 全局总览与核心结论；\n'
            '2) 横向对比 Markdown 表格（覆盖每个条目关键字段）；\n'
            '3) 高优先级风险预警与下一步行动清单。'
        ),
    },
    {
        'id': 'code_audit',
        'name': '🔍 全仓代码缺陷与安全并行审计',
        'description': '并行扫描整个代码目录，逐文件定位真实 Bug、并发竞态、性能瓶颈与安全隐患。',
        'map_prompt': (
            '你是资深代码安全与性能审计工程师。请审查下面这份源码，只列出真实存在的高价值问题：\n'
            '- 标注级别 [P0/P1/P2]、具体函数/逻辑位置、根因与最小修复建议；\n'
            '- 若该文件干净无明显缺陷，直接回复「无明显缺陷」加一句职责摘要。'
        ),
        'reduce_prompt': (
            '请把全仓并行审计结果汇总成一份《代码质量与安全体检报告》：\n'
            '1) 按严重级别（P0 → P1 → P2）去重排序列出核心问题与对应文件名；\n'
            '2) 给出可立即执行的优先修复路线图。'
        ),
    },
    {
        'id': 'url_research',
        'name': '🌐 多网页并发深度调研对比',
        'description': '粘贴几十个竞品/文档/资讯 URL，并行抓取并生成多源横向对比简报。',
        'map_prompt': (
            '请快速阅读下面抓回的网页正文，提炼：\n'
            '1) 页面核心观点/产品定位/关键数据；\n'
            '2) 显著亮点与明显局限；\n'
            '3) 最值得引用的一句原文事实。'
        ),
        'reduce_prompt': (
            '请综合全部网页并行调研结果，输出《多源横向对比调研简报》：\n'
            '1) 结论先行（3~5 条核心洞察）；\n'
            '2) 全维度 Markdown 对比表；\n'
            '3) 选型/策略建议与信息盲区提示。'
        ),
    },
    {
        'id': 'batch_translate',
        'name': '✨ 批量专业翻译与术语精修',
        'description': '数十段文案、文档或条目标题并行翻译成地道专业中文/英文，保持结构与术语一致。',
        'map_prompt': (
            '请将下面内容高质量翻译为地道流畅的目标语言（英文→简体中文；中文→地道英文），'
            '保留原有 Markdown/代码/数字格式与专业术语准确性，直接输出译文，不附额外解释。'
        ),
        'reduce_prompt': '请核对各条目的关键术语译法是否统一，并汇总一份简短的术语对照表与一致性检查结论。',
    },
)


def scan_folder_for_batch(folder_path: str, *, glob_pattern: str = '*', max_items: int = 100) -> list[dict]:
    """安全递归扫描本机文件夹，筛选可读文档/代码文件用于批量百路处理。"""
    root = Path(str(folder_path or '').strip()).expanduser()
    if not root.is_dir():
        raise ValueError(f'找不到目标文件夹：{folder_path}')
    root = root.resolve()
    raw_globs = [g.strip() for g in re.split(r'[;,\s]+', str(glob_pattern or '*').strip()) if g.strip()]
    if not raw_globs:
        raw_globs = ['*']
    limit = max(1, min(100, int(max_items or 100)))

    found = []
    for cur, dirs, names in os.walk(root):
        parent = Path(cur)
        dirs[:] = sorted(
            d for d in dirs
            if d not in BATCH_SKIP_DIRS and not d.startswith('.') and not (parent / d).is_symlink()
        )
        for name in sorted(names):
            p = parent / name
            if p.is_symlink():
                continue
            suf = p.suffix.lower()
            if suf and suf not in BATCH_ALLOWED_SUFFIXES:
                continue
            rel = p.relative_to(root).as_posix()
            if not any(fnmatch.fnmatch(name.lower(), g.lower()) or fnmatch.fnmatch(rel.lower(), g.lower()) for g in raw_globs):
                continue
            try:
                sz = p.stat().st_size
            except OSError:
                continue
            if sz <= 0 or sz > 12_000_000:
                continue
            found.append({
                'title': rel,
                'path': str(p),
                'size': sz,
                'suffix': suf,
            })
            if len(found) >= limit:
                return found
    return found


def _extract_batch_file_text(file_path: str, max_chars: int = 24000) -> str:
    p = Path(str(file_path or '').strip()).expanduser().resolve()
    if not p.is_file():
        raise ValueError(f'文件不存在：{file_path}')
    raw = p.read_bytes()
    if len(raw) > 12_000_000:
        raise ValueError('单文件超过 12 MB 上限。')
    ext = p.suffix.lower()
    if ext in ('.pdf', '.docx', '.xlsx', '.pptx'):
        extracted = extract_document_text(p.name, raw)
        if isinstance(extracted, tuple):
            txt, note = str(extracted[0] or ''), str(extracted[1] or '') if len(extracted) > 1 else ''
        else:
            txt, note = str(extracted or ''), ''
    else:
        txt, note = raw.decode('utf-8', errors='replace'), ''
    txt = txt.strip()
    if not txt:
        raise ValueError(note or '未能从文件中提取到有效文本内容。')
    return txt[:max_chars]


class BatchMapReduceManager:
    """支持最高 100 条目 × 32 路真并发的批量 Map-Reduce 引擎（文件夹/多文件/多 URL/清单）。"""

    def __init__(self, data_dir):
        self.path = Path(data_dir) / 'turbo-batches.json'
        self.lock = threading.Lock()
        self._jobs = {}        # batch_id -> dict (live in-memory state)
        self._cancels = {}     # batch_id -> threading.Event
        self._load_history()

    def _load_history(self):
        if not self.path.is_file():
            return
        try:
            rows = json.loads(self.path.read_text(encoding='utf-8'))
            if isinstance(rows, list):
                for row in rows[:20]:
                    if isinstance(row, dict) and row.get('id'):
                        if row.get('status') in ('running', 'reducing'):
                            row['status'] = 'interrupted'
                        self._jobs[row['id']] = row
        except (OSError, ValueError):
            pass

    def _persist(self):
        with self.lock:
            rows = sorted(self._jobs.values(), key=lambda x: x.get('created_at', ''), reverse=True)[:20]
            # 持久化时适度裁剪单条超长输出以保持读写极速
            compact = []
            for j in rows:
                cp = dict(j)
                cp['items'] = [
                    {**it, 'output': str(it.get('output') or '')[:8000]}
                    for it in (j.get('items') or ())
                ]
                cp['reduce_output'] = str(j.get('reduce_output') or '')[:24000]
                compact.append(cp)
        self.path.parent.mkdir(parents=True, exist_ok=True)
        atomic_write(self.path, json.dumps(compact, ensure_ascii=False, indent=2) + '\n', True)

    def list_batches(self, limit=20):
        with self.lock:
            rows = sorted(self._jobs.values(), key=lambda x: x.get('created_at', ''), reverse=True)[:limit]
            return [
                {
                    'id': j['id'],
                    'name': j['name'],
                    'source_type': j['source_type'],
                    'status': j['status'],
                    'model': j['model'],
                    'concurrency': j['concurrency'],
                    'total': j['total'],
                    'completed': j['completed'],
                    'succeeded': j['succeeded'],
                    'failed': j['failed'],
                    'wall_seconds': j['wall_seconds'],
                    'created_at': j['created_at'],
                    'has_reduce': bool(j.get('reduce_output')),
                }
                for j in rows
            ]

    def get_batch(self, batch_id: str):
        with self.lock:
            job = self._jobs.get(batch_id)
            if not job:
                return None
            return json.loads(json.dumps(job, ensure_ascii=False))

    def delete_batch(self, batch_id: str):
        self.cancel_batch(batch_id)
        with self.lock:
            self._jobs.pop(batch_id, None)
            self._cancels.pop(batch_id, None)
        self._persist()
        return {'ok': True, 'batches': self.list_batches()}

    def cancel_batch(self, batch_id: str):
        with self.lock:
            ev = self._cancels.get(batch_id)
            if ev:
                ev.set()
            job = self._jobs.get(batch_id)
            if job and job.get('status') in ('running', 'reducing'):
                job['status'] = 'cancelled'
        return {'ok': True, 'id': batch_id}

    def start_batch(self, payload: dict, *, workbench, connections=None, direct_runner=None):
        """启动一个异步批量百路 Map-Reduce 任务并立即返回批次状态对象。"""
        if not isinstance(payload, dict):
            raise ValueError('批量任务参数格式无效。')

        source_type = str(payload.get('source_type') or 'items').strip().lower()
        if source_type not in ('folder', 'files', 'urls', 'items'):
            raise ValueError('source_type 仅支持 folder / files / urls / items。')

        map_prompt = str(payload.get('map_prompt') or payload.get('instruction') or '').strip()
        if not map_prompt:
            raise ValueError('请填写每个条目要执行的批量处理指令（map_prompt）。')
        reduce_enabled = bool(payload.get('reduce_enabled', True))
        reduce_prompt = str(payload.get('reduce_prompt') or '').strip() or (
            '请基于全部并行处理结果，进行去重、横向对比并交付一份结构化综合结论与行动建议（简体中文）。'
        )
        name = str(payload.get('name') or '').strip()[:80]
        concurrency = max(1, min(MAX_SUBAGENT_CONCURRENCY, int(payload.get('concurrency') or 16)))

        raw_items = []
        if source_type == 'folder':
            folder = str(payload.get('folder') or '').strip()
            glob_pat = str(payload.get('glob') or '*').strip()
            scanned = scan_folder_for_batch(folder, glob_pattern=glob_pat, max_items=int(payload.get('max_items') or 100))
            if not scanned:
                raise ValueError('该文件夹下未匹配到可处理的文档或源码文件。')
            for idx, f in enumerate(scanned, 1):
                raw_items.append({'index': idx, 'title': f['title'], 'source': f['path'], 'kind': 'file'})
            name = name or f'文件夹批量处理 · {Path(folder).name} ({len(raw_items)} 份)'
        elif source_type == 'files':
            paths = payload.get('files') or []
            if isinstance(paths, str):
                paths = [ln.strip().strip('"') for ln in paths.splitlines() if ln.strip()]
            if not isinstance(paths, list) or not paths:
                raise ValueError('请提供至少 1 个本地文件路径。')
            for idx, fp in enumerate(paths[:100], 1):
                s = str(fp or '').strip().strip('"')
                if s:
                    raw_items.append({'index': len(raw_items) + 1, 'title': Path(s).name or f'文件 {idx}', 'source': s, 'kind': 'file'})
            name = name or f'多文件批量处理 ({len(raw_items)} 份)'
        elif source_type == 'urls':
            urls = payload.get('urls') or []
            if isinstance(urls, str):
                urls = [ln.strip() for ln in urls.splitlines() if ln.strip()]
            if not isinstance(urls, list) or not urls:
                raise ValueError('请提供至少 1 个网页链接（每行一条 URL）。')
            for idx, u in enumerate(urls[:100], 1):
                s = str(u or '').strip()
                if s:
                    raw_items.append({'index': len(raw_items) + 1, 'title': s[:72], 'source': s, 'kind': 'url'})
            name = name or f'多网页批量调研 ({len(raw_items)} 页)'
        else:
            items = payload.get('items') or []
            if isinstance(items, str):
                items = [ln.strip() for ln in items.splitlines() if ln.strip()]
            if not isinstance(items, list) or not items:
                raise ValueError('请提供至少 1 条待处理内容（每行一条）。')
            for idx, it in enumerate(items[:100], 1):
                if isinstance(it, dict):
                    t = str(it.get('title') or f'条目 {idx}').strip()[:80]
                    c = str(it.get('content') or it.get('text') or '').strip()
                else:
                    c = str(it or '').strip()
                    t = c.splitlines()[0][:56] if c else f'条目 {idx}'
                if c:
                    raw_items.append({'index': len(raw_items) + 1, 'title': t, 'source': c, 'kind': 'text'})
            name = name or f'批量清单处理 ({len(raw_items)} 条)'

        if not raw_items:
            raise ValueError('未解析到任何有效待处理条目。')

        sub_cfg = workbench.subagent_store.read()
        has_sub_key = workbench._has_subagent_key(sub_cfg, connections)
        if direct_runner is None and not has_sub_key:
            # 若未配置 dsv4.1 密钥，检查是否有可用的非 demo 角色作为降级执行器
            lead = workbench.roles.get('lead')
            if not lead or lead.provider == 'demo':
                raise ValueError(
                    f'批量百路引擎默认使用高速子代理模型（{sub_cfg.get("provider")} / {sub_cfg.get("model")}），请先在「成员与模型配置」填入对应 API Key。'
                )

        use_model = sub_cfg.get('model') if (has_sub_key or direct_runner is not None) else workbench.roles['lead'].model
        use_provider = sub_cfg.get('provider') if (has_sub_key or direct_runner is not None) else workbench.roles['lead'].provider
        use_endpoint = sub_cfg.get('endpoint') or None
        use_thinking = sub_cfg.get('thinking')

        batch_id = f'batch_{uuid4().hex[:10]}'
        workers = max(1, min(concurrency, len(raw_items), MAX_SUBAGENT_CONCURRENCY))
        cancel_ev = threading.Event()

        job = {
            'id': batch_id,
            'name': name,
            'source_type': source_type,
            'status': 'running',
            'model': use_model,
            'provider': use_provider,
            'concurrency': workers,
            'map_prompt': map_prompt[:4000],
            'reduce_enabled': reduce_enabled,
            'reduce_prompt': reduce_prompt[:2000],
            'total': len(raw_items),
            'completed': 0,
            'succeeded': 0,
            'failed': 0,
            'wall_seconds': 0.0,
            'created_at': _now_iso(),
            'finished_at': '',
            'reduce_output': '',
            'reduce_model': '',
            'reduce_covered': 0,
            'reduce_groups': 0,
            'error': '',
            'items': [
                {
                    'index': it['index'],
                    'title': it['title'],
                    'source': it['source'] if it['kind'] != 'text' else it['source'][:200],
                    'kind': it['kind'],
                    'status': 'queued',
                    'duration_s': 0.0,
                    'output': '',
                    'error': '',
                    'retries': 0,
                }
                for it in raw_items
            ],
        }
        with self.lock:
            self._jobs[batch_id] = job
            self._cancels[batch_id] = cancel_ev

        def _invoke_map_llm(item_title: str, item_body: str) -> str:
            if direct_runner is not None:
                return str(direct_runner('map', item_title, item_body, map_prompt))
            from engine import Role
            role = Role(
                id=f'batch_{batch_id}',
                name=f'批量引擎 {use_model}',
                description='高并发批量 Map 执行器',
                system='你是高并发批量处理专家。严格遵守用户的批量处理要求，直接交付紧凑、高信息密度的结构化结果，绝不废话。',
                provider=use_provider,
                model=use_model,
                thinking=use_thinking,
                endpoint=use_endpoint,
                session_id=f'{batch_id}:map:{uuid4().hex[:6]}',
                cancel_check=cancel_ev.is_set,
            )
            msgs = [
                {'role': 'system', 'content': role.system},
                {'role': 'user', 'content': f'【批量处理指令】\n{map_prompt}\n\n【当前条目：{item_title}】\n{item_body}'},
            ]
            return str(workbench.provider(role, 'work', msgs, False, 'configured') or '').strip()

        def _invoke_reduce_llm(combined_text: str, custom_prompt: str | None = None) -> tuple[str, str]:
            eff_prompt = custom_prompt if custom_prompt is not None else reduce_prompt
            if direct_runner is not None:
                return str(direct_runner('reduce', name, combined_text, eff_prompt)), 'custom'
            from engine import Role
            # 优先尝试主控旗舰角色进行 Reduce；若主控不可用则退回高速模型
            lead = workbench.roles.get('lead')
            if lead and lead.provider != 'demo':
                reduce_role = Role(
                    id='lead',
                    name=lead.name,
                    description=lead.description,
                    system='你是批量百路流水线的旗舰汇总总管。擅长从大量并行处理结果中去重、横向对比、提炼规律并给出决策级综合报告（简体中文）。',
                    provider=lead.provider,
                    model=lead.model,
                    thinking=lead.thinking,
                    endpoint=lead.endpoint,
                    session_id=f'{batch_id}:reduce:{uuid4().hex[:6]}',
                    cancel_check=cancel_ev.is_set,
                )
            else:
                reduce_role = Role(
                    id='batch_reduce',
                    name=f'汇总引擎 {use_model}',
                    description='批量 Reduce 汇总器',
                    system='你是批量结果汇总专家，擅长横向对比与结论提炼（简体中文）。',
                    provider=use_provider,
                    model=use_model,
                    thinking=use_thinking,
                    endpoint=use_endpoint,
                    session_id=f'{batch_id}:reduce:{uuid4().hex[:6]}',
                    cancel_check=cancel_ev.is_set,
                )
            msgs = [
                {'role': 'system', 'content': reduce_role.system},
                {
                    'role': 'user',
                    'content': (
                        f'【批量任务名称】{name}\n'
                        f'【原批量处理要求】{map_prompt}\n'
                        f'【综合汇总要求】{eff_prompt}\n\n'
                        f'以下是并行处理完成的条目结果：\n\n{combined_text[:96000]}'
                    ),
                },
            ]
            try:
                out = str(workbench.provider(reduce_role, 'finish', msgs, False, 'configured') or '').strip()
                return out, f'{reduce_role.provider}/{reduce_role.model}'
            except Exception:
                if cancel_ev.is_set():
                    raise
                # 旗舰汇总异常（如 ACP 未登录）自动优雅降级到高速模型完成 Reduce，绝不让已跑完的 50 条白费！
                fallback_role = Role(
                    id='batch_reduce_fb',
                    name=f'汇总引擎 {use_model}',
                    description='批量 Reduce 汇总器',
                    system='你是批量结果汇总专家，擅长横向对比与结论提炼（简体中文）。',
                    provider=use_provider,
                    model=use_model,
                    thinking=use_thinking,
                    endpoint=use_endpoint,
                    session_id=f'{batch_id}:reduce_fb:{uuid4().hex[:6]}',
                    cancel_check=cancel_ev.is_set,
                )
                out = str(workbench.provider(fallback_role, 'finish', msgs, False, 'configured') or '').strip()
                return out, f'{use_provider}/{use_model}'

        def _worker_one(raw_it: dict):
            idx0 = raw_it['index'] - 1
            if cancel_ev.is_set():
                with self.lock:
                    it = job['items'][idx0]
                    it['status'] = 'cancelled'
                    it['error'] = '已取消'
                    job['completed'] += 1
                    job['failed'] += 1
                return
            t0 = time.monotonic()
            with self.lock:
                job['items'][idx0]['status'] = 'running'

            try:
                if raw_it['kind'] == 'file':
                    body = _extract_batch_file_text(raw_it['source'])
                elif raw_it['kind'] == 'url':
                    body = fetch_public_url(raw_it['source'], max_chars=18000)
                else:
                    body = str(raw_it['source'])[:24000]
            except Exception as exc:
                dt = round(time.monotonic() - t0, 2)
                with self.lock:
                    it = job['items'][idx0]
                    it['status'] = 'failed'
                    it['duration_s'] = dt
                    it['error'] = str(exc)[:260]
                    job['completed'] += 1
                    job['failed'] += 1
                return

            last_exc = None
            max_retries = 2
            for attempt in range(max_retries + 1):
                if cancel_ev.is_set():
                    with self.lock:
                        it = job['items'][idx0]
                        it['status'] = 'cancelled'
                        it['duration_s'] = round(time.monotonic() - t0, 2)
                        it['error'] = '已取消'
                        job['completed'] += 1
                        job['failed'] += 1
                    return
                try:
                    out = _invoke_map_llm(raw_it['title'], body)
                    dt = round(time.monotonic() - t0, 2)
                    with self.lock:
                        it = job['items'][idx0]
                        it['status'] = 'done'
                        it['duration_s'] = dt
                        it['output'] = out[:8000]
                        it['retries'] = attempt
                        job['completed'] += 1
                        job['succeeded'] += 1
                    return
                except Exception as exc:
                    last_exc = exc
                    if attempt < max_retries and _is_transient_error(exc) and not cancel_ev.is_set():
                        time.sleep(min(4.0, (0.6 * (2 ** attempt)) + random.uniform(0.05, 0.35)))
                        continue
                    break

            dt = round(time.monotonic() - t0, 2)
            with self.lock:
                it = job['items'][idx0]
                it['status'] = 'failed'
                it['duration_s'] = dt
                it['error'] = str(last_exc)[:260]
                job['completed'] += 1
                job['failed'] += 1

        def _orchestrate():
            t_start = time.monotonic()
            try:
                with ThreadPoolExecutor(max_workers=workers) as pool:
                    futs = [pool.submit(_worker_one, raw_it) for raw_it in raw_items]
                    for fut in as_completed(futs):
                        try:
                            fut.result()
                        except Exception:
                            pass
                        with self.lock:
                            job['wall_seconds'] = round(time.monotonic() - t_start, 2)

                if cancel_ev.is_set():
                    with self.lock:
                        job['status'] = 'cancelled'
                        job['wall_seconds'] = round(time.monotonic() - t_start, 2)
                        job['finished_at'] = _now_iso()
                    self._persist()
                    return

                if reduce_enabled and job['succeeded'] > 0:
                    should_abort = False
                    with self.lock:
                        if cancel_ev.is_set() or job.get('status') == 'cancelled':
                            job['status'] = 'cancelled'
                            job['wall_seconds'] = round(time.monotonic() - t_start, 2)
                            job['finished_at'] = _now_iso()
                            should_abort = True
                        else:
                            job['status'] = 'reducing'
                            snapshot_items = list(job['items'])
                    if should_abort:
                        return

                    parts = []
                    succeeded_cnt = 0
                    for it in snapshot_items:
                        if it['status'] == 'done':
                            succeeded_cnt += 1
                            parts.append((it['index'], f'### [{it["index"]}] {it["title"]}\n{it["output"][:2200]}'))
                        else:
                            parts.append((it['index'], f'### [{it["index"]}] {it["title"]}（失败）\n{it["error"]}'))

                    # 按字符预算自动分组归并（Hierarchical Reduce），确保全部条目编号无遗漏进入最终报告
                    chunk_budget = 36_000
                    groups = []
                    cur_group = []
                    cur_len = 0
                    for idx_no, block in parts:
                        blen = len(block) + 2
                        if cur_group and cur_len + blen > chunk_budget:
                            groups.append(cur_group)
                            cur_group = [(idx_no, block)]
                            cur_len = blen
                        else:
                            cur_group.append((idx_no, block))
                            cur_len += blen
                    if cur_group:
                        groups.append(cur_group)

                    try:
                        if len(groups) == 1:
                            combined_all = '\n\n'.join(b for _, b in groups[0])
                            red_out, red_mdl = _invoke_reduce_llm(combined_all)
                        else:
                            sub_summaries = []
                            red_mdl = ''
                            for g_idx, grp in enumerate(groups, 1):
                                if cancel_ev.is_set():
                                    break
                                id_lo, id_hi = grp[0][0], grp[-1][0]
                                grp_text = '\n\n'.join(b for _, b in grp)
                                grp_prompt = (
                                    f'这是总任务第 {g_idx}/{len(groups)} 组阶段性归并（覆盖条目 [{id_lo}] 至 [{id_hi}]，共 {len(grp)} 条）。'
                                    f'请完整保留每条核心结论与编号，供后续最终汇总使用。原综合要求：{reduce_prompt}'
                                )
                                sub_out, sub_mdl = _invoke_reduce_llm(grp_text, custom_prompt=grp_prompt)
                                red_mdl = sub_mdl
                                sub_summaries.append(f'## 第 {g_idx}/{len(groups)} 组阶段性汇总（条目 [{id_lo}]–[{id_hi}]）\n{sub_out}')
                            if cancel_ev.is_set():
                                red_out = ''
                            else:
                                meta_input = '\n\n'.join(sub_summaries)
                                meta_prompt = (
                                    f'请基于以下全部 {len(groups)} 组阶段性汇总（完整覆盖全部 {succeeded_cnt} 条成功条目、共 {len(snapshot_items)} 条）'
                                    f'产出最终统一综合报告，保留关键条目编号与横向对比结论。{reduce_prompt}'
                                )
                                red_out, red_mdl = _invoke_reduce_llm(meta_input, custom_prompt=meta_prompt)

                        with self.lock:
                            if not (cancel_ev.is_set() or job.get('status') == 'cancelled'):
                                job['reduce_covered'] = succeeded_cnt
                                job['reduce_groups'] = len(groups)
                                coverage_note = f'> 汇总覆盖：共纳入全部 {succeeded_cnt}/{len(snapshot_items)} 条成功结果（分 {len(groups)} 组归并）。\n\n'
                                job['reduce_output'] = (coverage_note + red_out) if red_out else ''
                                job['reduce_model'] = red_mdl
                    except Exception as exc:
                        with self.lock:
                            if not (cancel_ev.is_set() or job.get('status') == 'cancelled'):
                                job['reduce_output'] = f'（综合汇总阶段跳过：{exc}）'

                with self.lock:
                    job['wall_seconds'] = round(time.monotonic() - t_start, 2)
                    # 取消为不可覆盖终态，防止汇总调用返回后覆盖成 done
                    if cancel_ev.is_set() or job.get('status') == 'cancelled':
                        job['status'] = 'cancelled'
                    else:
                        job['status'] = 'done' if job['succeeded'] > 0 else 'failed'
                    job['finished_at'] = _now_iso()
            except Exception as exc:
                with self.lock:
                    if cancel_ev.is_set() or job.get('status') == 'cancelled':
                        job['status'] = 'cancelled'
                    else:
                        job['status'] = 'failed'
                        job['error'] = str(exc)[:300]
                    job['wall_seconds'] = round(time.monotonic() - t_start, 2)
                    job['finished_at'] = _now_iso()
            finally:
                self._persist()

        threading.Thread(target=_orchestrate, name=f'starbot-batch-{batch_id}', daemon=True).start()
        return self.get_batch(batch_id)

    def export_batch(self, batch_id: str, fmt: str = 'markdown') -> dict:
        job = self.get_batch(batch_id)
        if not job:
            raise ValueError('找不到指定的批量任务记录。')
        fmt_l = str(fmt or 'markdown').strip().lower()
        safe_name = re.sub(r'[\\/:*?"<>|\s]+', '_', job['name'])[:48] or batch_id

        if fmt_l == 'json':
            return {
                'format': 'json',
                'filename': f'{safe_name}.json',
                'content': json.dumps(job, ensure_ascii=False, indent=2),
            }
        if fmt_l == 'csv':
            buf = io.StringIO()
            buf.write('\ufeff')  # UTF-8 BOM：Windows Excel 双击打开零乱码
            writer = csv.writer(buf)
            writer.writerow(['序号', '条目名称', '来源', '状态', '耗时(秒)', '输出结果', '错误信息'])
            for it in job.get('items') or ():
                writer.writerow([
                    it['index'], it['title'], it.get('source', ''),
                    it['status'], it['duration_s'],
                    (it.get('output') or '').replace('\r\n', '\n'),
                    it.get('error', ''),
                ])
            return {
                'format': 'csv',
                'filename': f'{safe_name}.csv',
                'content': buf.getvalue(),
            }
        # 默认导出结构化 Markdown 报告
        lines = [
            f'# {job["name"]}',
            '',
            f'- **模型与并发**：`{job["model"]}` · **{job["concurrency"]} 路真并发**',
            f'- **处理统计**：成功 `{job["succeeded"]}/{job["total"]}` · 总耗时 `{job["wall_seconds"]:.1f}s`',
            f'- **批量指令**：{job["map_prompt"]}',
            '',
        ]
        if job.get('reduce_output'):
            lines.extend([
                '## 🧠 旗舰综合汇总报告（Reduce）',
                '',
                job['reduce_output'],
                '',
                '---',
                '',
            ])
        lines.append('## 📋 逐条并行处理明细（Map）')
        lines.append('')
        for it in job.get('items') or ():
            badge = '✅' if it['status'] == 'done' else '❌'
            lines.append(f'### {badge} {it["index"]}. {it["title"]}（{it["duration_s"]:.1f}s）')
            lines.append('')
            lines.append(it['output'] if it['status'] == 'done' else f'> 失败原因：{it.get("error", "未知错误")}')
            lines.append('')
        return {
            'format': 'markdown',
            'filename': f'{safe_name}.md',
            'content': '\n'.join(lines),
        }


# ============================================================================
# 4. 多角色串联自动化流水线（Workflow Pipelines）
# ============================================================================

BUILTIN_WORKFLOWS = (
    {
        'id': 'deep-research-pack',
        'name': '🔍 深度调研 → 拆解 → 决策报告（三联流水线）',
        'description': '调研员并发检索核查 → 拆解员提炼关键维度与利弊 → 撰稿员交付可直接汇报的决策简报。',
        'builtin': True,
        'steps': [
            {
                'role': 'research',
                'title': '并行多源深度调研',
                'prompt': '请围绕以下目标进行全面事实与多源调研，列出核心数据、关键方案与真实依据：\n\n{goal}',
            },
            {
                'role': 'planner',
                'title': '结构化拆解与利弊分析',
                'prompt': '目标：{goal}\n\n请基于调研员收集到的素材，拆解核心维度、优缺点对比矩阵与关键决策风险：\n\n{prev_output}',
            },
            {
                'role': 'writer',
                'title': '交付最终决策简报',
                'prompt': '目标：{goal}\n\n请基于前期调研与结构化分析，撰写一份结论先行、条理清晰的最终决策报告（简体中文）：\n\n{prev_output}',
            },
        ],
    },
    {
        'id': 'code-ship-verify',
        'name': '🛠️ 架构拆解 → 实施 → 质量审查（工程交付流水线）',
        'description': '拆解员定最小改动方案 → 实施员落地代码 → 验证员对照边界条件严格审查。',
        'builtin': True,
        'steps': [
            {
                'role': 'planner',
                'title': '制定最小改动架构方案',
                'prompt': '请为以下工程需求制定清晰的最小可行实施方案、涉及模块与风险检查点：\n\n{goal}',
            },
            {
                'role': 'builder',
                'title': '编写与落地实现',
                'prompt': '工程目标：{goal}\n\n请严格按照下面架构方案给出完整、可直接落地的实现代码与关键说明：\n\n{prev_output}',
            },
            {
                'role': 'verifier',
                'title': '边界条件与安全质量审查',
                'prompt': '工程目标：{goal}\n\n请对下面实现进行严格代码审查，指出潜在 Bug、并发/安全边界并给出最终验收结论：\n\n{prev_output}',
            },
        ],
    },
    {
        'id': 'doc-to-action',
        'name': '📑 资料精读 → 风险核查 → 行动方案',
        'description': '调研员提炼要点 → 验证员挑刺找漏项与风险 → 总管统筹出执行清单。',
        'builtin': True,
        'steps': [
            {
                'role': 'research',
                'title': '提炼核心要点与事实',
                'prompt': '请精读以下主题/资料，提取核心事实、数字与关键前提：\n\n{goal}',
            },
            {
                'role': 'verifier',
                'title': '风险与漏洞核查',
                'prompt': '原目标：{goal}\n\n请找出下面要点中的隐含假设、矛盾点、风险敞口与遗漏项：\n\n{prev_output}',
            },
            {
                'role': 'lead',
                'title': '统筹可落地行动清单',
                'prompt': '原目标：{goal}\n\n请结合要点与风险清单，输出按优先级排序的具体行动方案与验收标准：\n\n{prev_output}',
            },
        ],
    },
    {
        'id': 'idea-to-prd',
        'name': '💡 创意破局 → 架构拆解 → 产品 PRD',
        'description': '灵感搭子发散方案 → 拆解员收敛 MVP 范围 → 撰稿员写出清晰可评审的产品方案。',
        'builtin': True,
        'steps': [
            {
                'role': 'companion2',
                'title': '创意发散与差异化构想',
                'prompt': '请围绕以下想法提出 3 个差异化亮点方向、核心用户价值与惊艳体验切入点：\n\n{goal}',
            },
            {
                'role': 'planner',
                'title': '收敛 MVP 范围与里程碑',
                'prompt': '原始想法：{goal}\n\n请从下面创意中收敛出最值得先做的 V1 MVP 范围、核心交互流程与里程碑：\n\n{prev_output}',
            },
            {
                'role': 'writer',
                'title': '撰写结构化 PRD 方案',
                'prompt': '原始想法：{goal}\n\n请基于下面 MVP 规划撰写一页式高可读产品方案（背景/目标/功能清单/验收指标）：\n\n{prev_output}',
            },
        ],
    },
)


class WorkflowPipelineManager:
    """管理内置与用户自定义多角色串联流水线（<data_dir>/turbo-workflows.json）。"""

    def __init__(self, data_dir):
        self.path = Path(data_dir) / 'turbo-workflows.json'
        self.lock = threading.Lock()

    def _read_custom(self):
        if not self.path.is_file():
            return []
        try:
            raw = json.loads(self.path.read_text(encoding='utf-8'))
            return raw if isinstance(raw, list) else []
        except (OSError, ValueError):
            return []

    def list_workflows(self):
        custom = self._read_custom()
        return [dict(w) for w in BUILTIN_WORKFLOWS] + [dict(w, builtin=False) for w in custom if isinstance(w, dict)]

    def get_workflow(self, wf_id: str):
        return next((w for w in self.list_workflows() if w.get('id') == wf_id), None)

    def upsert_workflow(self, payload: dict):
        if not isinstance(payload, dict):
            raise ValueError('流水线配置无效。')
        name = str(payload.get('name') or '').strip()[:80]
        steps = payload.get('steps') or []
        if not name or not isinstance(steps, list) or not (1 <= len(steps) <= 6):
            raise ValueError('请填写流水线名称并提供 1~6 个执行阶段。')
        cleaned_steps = []
        for idx, st in enumerate(steps, 1):
            if not isinstance(st, dict):
                continue
            rid = str(st.get('role') or 'lead').strip()
            title = str(st.get('title') or f'阶段 {idx}').strip()[:60]
            prm = str(st.get('prompt') or '').strip()[:3000]
            if not prm:
                raise ValueError(f'第 {idx} 阶段指令不能为空。')
            cleaned_steps.append({'role': rid, 'title': title, 'prompt': prm})
        if not cleaned_steps:
            raise ValueError('至少需要 1 个有效流水线阶段。')

        wf_id = re.sub(r'[^a-zA-Z0-9_-]+', '-', str(payload.get('id') or name).strip().lower()).strip('-')[:36] or f'wf-{uuid4().hex[:6]}'
        if any(w['id'] == wf_id for w in BUILTIN_WORKFLOWS):
            wf_id = f'{wf_id}-custom'
        with self.lock:
            items = [x for x in self._read_custom() if x.get('id') != wf_id]
            items.append({
                'id': wf_id,
                'name': name,
                'description': str(payload.get('description') or '')[:200],
                'builtin': False,
                'steps': cleaned_steps,
            })
            self.path.parent.mkdir(parents=True, exist_ok=True)
            atomic_write(self.path, json.dumps(items, ensure_ascii=False, indent=2) + '\n', True)
        return {'ok': True, 'id': wf_id, 'workflows': self.list_workflows()}

    def delete_workflow(self, wf_id: str):
        if any(w['id'] == wf_id for w in BUILTIN_WORKFLOWS):
            raise ValueError('内置流水线不可删除。')
        with self.lock:
            items = [x for x in self._read_custom() if x.get('id') != wf_id]
            self.path.parent.mkdir(parents=True, exist_ok=True)
            atomic_write(self.path, json.dumps(items, ensure_ascii=False, indent=2) + '\n', True)
        return {'ok': True, 'workflows': self.list_workflows()}


# ============================================================================
# 5. 剪贴板 / Ctrl+K 闪电瞬时处理（直连高速模型，秒级出结果）
# ============================================================================

INSTANT_ACTIONS = {
    'translate': (
        '你是专业翻译助手。将用户输入智能互译（中文→地道自然英文；外文→精准流畅简体中文），'
        '保留原格式、代码块与数字，直接输出译文，不写任何多余开场白。'
    ),
    'fix_error': (
        '你是顶级排障专家。分析用户给出的报错日志/堆栈/代码片段，直接输出：\n'
        '1) 一句话根因；\n2) 最快修复代码或命令（可直接复制执行）；\n3) 验证方法。不要废话。'
    ),
    'summarize': (
        '请用 3~5 条极精炼要点总结下面内容的核心结论、关键数据与待办行动项，直接输出（简体中文）。'
    ),
    'polish': (
        '请将下面文本润色得更加专业、清晰、有力、逻辑流畅，保持原意不扩写废话，直接输出润色成品。'
    ),
    'extract_json': (
        '请从下面内容中提取结构化关键信息，输出干净的 Markdown 对比表或标准 JSON，不要添加多余解释。'
    ),
    'custom': '你是极速响应助手。精准高效地完成用户指令，直接交付结果（简体中文）。',
}


def run_instant_action(payload: dict, *, workbench, connections=None) -> dict:
    """为 Ctrl+K 剪贴板闪电处理提供毫秒~秒级直出响应。"""
    if not isinstance(payload, dict):
        raise ValueError('瞬时处理参数无效。')
    action = str(payload.get('action') or 'summarize').strip().lower()
    if action not in INSTANT_ACTIONS:
        action = 'custom'
    text = str(payload.get('text') or '').strip()
    custom_prompt = str(payload.get('prompt') or '').strip()
    if not text and not custom_prompt:
        raise ValueError('剪贴板或输入内容为空，无法处理。')

    sub_cfg = workbench.subagent_store.read()
    has_sub_key = workbench._has_subagent_key(sub_cfg, connections)
    from engine import Role
    if has_sub_key:
        role = Role(
            id='instant_fast',
            name=f'闪电引擎 {sub_cfg.get("model")}',
            description='极速剪贴板瞬时处理',
            system=INSTANT_ACTIONS[action],
            provider=sub_cfg.get('provider') or 'opencode',
            model=sub_cfg.get('model') or 'deepseek-v4.1-flash',
            thinking=sub_cfg.get('thinking'),
            endpoint=sub_cfg.get('endpoint') or None,
            session_id=f'instant:{uuid4().hex[:8]}',
        )
    else:
        lead = workbench.roles.get('lead') or next(iter(workbench.roles.values()))
        role = Role(
            id=lead.id,
            name=lead.name,
            description=lead.description,
            system=INSTANT_ACTIONS[action],
            provider=lead.provider,
            model=lead.model,
            thinking=lead.thinking,
            endpoint=lead.endpoint,
            session_id=f'instant:{uuid4().hex[:8]}',
        )

    user_msg = f'{custom_prompt}\n\n{text}'.strip() if custom_prompt else text
    t0 = time.monotonic()
    reply = str(workbench.provider(role, 'chat', [
        {'role': 'system', 'content': role.system},
        {'role': 'user', 'content': user_msg[:18000]},
    ], False, 'configured') or '').strip()
    dt = round(time.monotonic() - t0, 2)
    return {
        'ok': True,
        'action': action,
        'model': role.model,
        'provider': role.provider,
        'duration_s': dt,
        'output': reply,
    }
