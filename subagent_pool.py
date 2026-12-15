"""固定高速子代理并发池（默认 opencode / deepseek-v4.1-flash）与本地 MCP 桥接协议。"""

from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import replace
import http.client
import json
import os
from pathlib import Path
import random
import sys
import threading
import time
from urllib.parse import urlsplit
from uuid import uuid4

from machine import atomic_write
from providers import ProviderError


MAX_SUBAGENT_CONCURRENCY = 32
TRANSIENT_ERR_MARKERS = ('429', 'rate limit', 'too many requests', 'timeout', 'timed out', 'temporarily', '502', '503', '504', 'connection reset', 'remotedisconnected')


def _is_transient_error(exc) -> bool:
    msg = str(exc or '').lower()
    return any(tok in msg for tok in TRANSIENT_ERR_MARKERS)


SUBAGENT_MODES = ('off', 'low', 'high', 'custom')

SUBAGENT_MODE_PRESETS = {
    'off': {
        'label': '默认不调用',
        'summary': '主模型独立完成全部任务，仅在手动切换并行模式时使用子智能体。',
        'enabled': False,
        'max_concurrency': 6,
        'max_calls_per_run': 0,
        'max_tasks_per_call': 0,
        'max_total_tasks_per_run': 0,
        'task_triggers': {'research': False, 'code': False, 'analyze': False, 'write': False, 'general': False},
    },
    'low': {
        'label': '默认少调用',
        'summary': '仅遇到明显可拆分的大型多文件/多源任务时谨慎调用少量子智能体。',
        'enabled': True,
        'max_concurrency': 4,
        'max_calls_per_run': 2,
        'max_tasks_per_call': 4,
        'max_total_tasks_per_run': 8,
        'task_triggers': {'research': True, 'code': True, 'analyze': True, 'write': False, 'general': False},
    },
    'high': {
        'label': '优先高调用（推荐）',
        'summary': '处理非寒暄任务时优先主动拆解并并发派出多个子智能体并行查资料、读代码与交叉验证。',
        'enabled': True,
        'max_concurrency': 8,
        'max_calls_per_run': 6,
        'max_tasks_per_call': 12,
        'max_total_tasks_per_run': 32,
        'task_triggers': {'research': True, 'code': True, 'analyze': True, 'write': True, 'general': True},
    },
    'custom': {
        'label': '自定义策略',
        'summary': '自由设定最大并发数、单次任务调用上限、适用任务类型与自定义调度提示词。',
        'enabled': True,
        'max_concurrency': 6,
        'max_calls_per_run': 6,
        'max_tasks_per_call': 12,
        'max_total_tasks_per_run': 32,
        'task_triggers': {'research': True, 'code': True, 'analyze': True, 'write': True, 'general': True},
    },
}

DEFAULT_SUBAGENT_CONFIG = {
    'enabled': True,
    'mode': 'high',
    'provider': 'opencode',
    'model': 'deepseek-v4.1-flash',
    'thinking': 'low',
    'endpoint': '',
    'max_concurrency': 6,
    'max_calls_per_run': 6,
    'max_tasks_per_call': 12,
    'max_total_tasks_per_run': 32,
    'task_triggers': {'research': True, 'code': True, 'analyze': True, 'write': True, 'general': True},
    'custom_prompt': '',
    'follow_parent_model': True,
}


class SubagentConcurrencyGate:
    """支持运行时热修改上限（1–32）的全局子智能体并发门控。"""

    def __init__(self, limit: int = 6):
        self._cond = threading.Condition()
        self._limit = max(1, min(MAX_SUBAGENT_CONCURRENCY, int(limit or 6)))
        self._active = 0

    def set_limit(self, limit: int):
        with self._cond:
            self._limit = max(1, min(MAX_SUBAGENT_CONCURRENCY, int(limit or 6)))
            self._cond.notify_all()

    def acquire(self, cancel_check=None) -> bool:
        with self._cond:
            while self._active >= self._limit:
                if cancel_check and cancel_check():
                    return False
                self._cond.wait(timeout=0.05 if cancel_check else 0.25)
            if cancel_check and cancel_check():
                return False
            self._active += 1
            return True

    def release(self):
        with self._cond:
            self._active = max(0, self._active - 1)
            self._cond.notify()


class SubagentRunBudget:
    """单次任务（Run）级子智能体调用轮次与总子任务数预算守护。"""

    def __init__(self, max_calls: int = 6, max_total_tasks: int = 32):
        self._lock = threading.Lock()
        self.max_calls = max(0, min(30, int(max_calls)))
        self.max_total_tasks = max(0, min(128, int(max_total_tasks)))
        self.calls_used = 0
        self.tasks_used = 0

    def reserve(self, requested_tasks: int) -> tuple[int, str]:
        """返回 (允许执行的任务数, 超限软提示)。"""
        with self._lock:
            if self.max_calls <= 0 or self.max_total_tasks <= 0:
                return 0, '当前子智能体调度策略为「默认不调用」，请由主模型直接完成作答。'
            if self.calls_used >= self.max_calls:
                return 0, f'已达到本次任务允许的子智能体调用轮次上限（{self.max_calls} 轮），请基于已有结果直接整合交付。'
            remaining = self.max_total_tasks - self.tasks_used
            if remaining <= 0:
                return 0, f'已达到本次任务允许的子智能体总数上限（{self.max_total_tasks} 个），请基于已有结果直接整合交付。'
            granted = min(max(1, int(requested_tasks)), remaining)
            self.calls_used += 1
            self.tasks_used += granted
            return granted, ''

    def snapshot(self) -> dict:
        with self._lock:
            return {
                'calls_used': self.calls_used,
                'max_calls': self.max_calls,
                'tasks_used': self.tasks_used,
                'max_total_tasks': self.max_total_tasks,
            }


def build_subagent_policy_prompt(cfg: dict, *, runtime_kind: str = 'toolbelt') -> str:
    """根据用户设定的 3 挡位 + 自定义策略生成子智能体调度指令。"""
    mode = str(cfg.get('mode') or ('high' if cfg.get('enabled', True) else 'off')).lower()
    if mode == 'off' or not cfg.get('enabled', True):
        return ''
    model_lbl = cfg.get('model') or '高速子模型'
    max_conc = int(cfg.get('max_concurrency') or 6)
    max_calls = int(cfg.get('max_calls_per_run') or 6)
    max_tasks = int(cfg.get('max_tasks_per_call') or 12)
    tool_hint = 'spawn_dsv41_subagents / spawn_subagents_batch / spawn_subagent' if runtime_kind == 'acp' else 'spawn_subagents_batch / spawn_subagent'

    if mode == 'low':
        return (
            f'- 【子智能体调度策略：默认少调用（并发上限 {max_conc} 路 · 单次任务最多 {max_calls} 轮）】\n'
            f'  常规问题或单文件操作请直接作答，不必派发子智能体；仅当任务明显包含多个独立模块、多文件源码分析或多源横向对比时，'
            f'才谨慎调用 {tool_hint} 派发 2–{min(max_tasks, 4)} 个 {model_lbl} 子智能体辅助处理。'
        )

    if mode == 'high':
        return (
            f'- 【子智能体调度策略：优先高调用（并发上限 {max_conc} 路 · 单批最多 {max_tasks} 项 · 单次任务最多 {max_calls} 轮）】\n'
            f'  除纯寒暄或一句常识问答外，面对代码分析/改造、深度调研、多文件阅读、方案设计、多角度审查或复杂写作任务时，'
            f'**务必优先在第一步拆解出多个互不重叠的子任务，主动调用 {tool_hint} 并发派出 {model_lbl} 子智能体并行执行**，'
            f'收集齐并行证据后由你负责深度推理、交叉核验与最终高质量交付。'
        )

    # custom 模式
    tr = cfg.get('task_triggers') or {}
    name_map = {'research': '资料调研', 'code': '代码分析', 'analyze': '对比评估', 'write': '内容起草', 'general': '通用任务'}
    on_types = [label for k, label in name_map.items() if tr.get(k, True)]
    off_types = [label for k, label in name_map.items() if not tr.get(k, True)]
    lines = [
        f'- 【子智能体调度策略：用户自定义（并发上限 {max_conc} 路 · 单批最多 {max_tasks} 项 · 单次任务最多 {max_calls} 轮）】',
        f'  可使用 {tool_hint} 调度 {model_lbl} 子智能体。',
    ]
    if on_types:
        lines.append(f'  优先启用子智能体的任务类型：{"、".join(on_types)}。')
    if off_types:
        lines.append(f'  以下类型尽量由主模型直接完成、少派子智能体：{"、".join(off_types)}。')
    cp = str(cfg.get('custom_prompt') or '').strip()
    if cp:
        lines.append(f'  用户自定义调度规则：{cp[:1500]}')
    return '\n'.join(lines)

FOCUS_PROMPTS = {
    'research': (
        '你是高并发调研子代理。专注核查资料、搜集事实与来源，明确区分已证实信息与待确认项。'
        '不要写客套寒暄，直接输出高信息密度的结构化要点与证据（简体中文）。'
    ),
    'code': (
        '你是高并发代码分析子代理。先用只读工具核实真实文件路径、符号与行号再下结论，'
        '绝不凭空猜测未读过的源码。直接返回精准定位、根因分析与可行改动建议（简体中文）。'
    ),
    'analyze': (
        '你是高并发对比与分析子代理。结论先行，用简洁要点、关键指标或对比表直击核心利弊与风险，'
        '不要铺垫废话（简体中文）。'
    ),
    'write': (
        '你是高并发内容起草子代理。严格按照子任务指定的目标、格式与语气交付可直接复用的高质量文本，'
        '不要附加多余说明（简体中文）。'
    ),
    'general': (
        '你是高并发执行子代理。聚焦分派给你的单一子任务，有工具可用时优先核查真实信息，'
        '直接交付准确、紧凑、可被主模型直接汇总的结构化结果（简体中文）。'
    ),
}


class SubagentConfigStore:
    """持久化读写子代理池配置（<data_dir>/subagent-config.json）。"""

    def __init__(self, data_dir):
        self.path = Path(data_dir) / 'subagent-config.json'
        self.lock = threading.Lock()

    def read(self):
        cfg = {
            **DEFAULT_SUBAGENT_CONFIG,
            'task_triggers': dict(DEFAULT_SUBAGENT_CONFIG['task_triggers']),
        }
        if not self.path.is_file():
            return cfg
        try:
            raw = json.loads(self.path.read_text(encoding='utf-8'))
            if isinstance(raw, dict):
                if isinstance(raw.get('enabled'), bool):
                    cfg['enabled'] = raw['enabled']
                if isinstance(raw.get('mode'), str) and raw['mode'] in SUBAGENT_MODES:
                    cfg['mode'] = raw['mode']
                elif 'enabled' in raw and not raw['enabled']:
                    cfg['mode'] = 'off'
                if isinstance(raw.get('provider'), str) and raw['provider'] in ('opencode', 'openai', 'grok', 'ollama', 'lmstudio', 'llamacpp'):
                    cfg['provider'] = raw['provider']
                if isinstance(raw.get('model'), str) and raw['model'].strip():
                    cfg['model'] = raw['model'].strip()[:120]
                if raw.get('thinking') in (None, '', 'low', 'medium', 'high'):
                    cfg['thinking'] = raw['thinking'] or None
                if isinstance(raw.get('endpoint'), str):
                    cfg['endpoint'] = raw['endpoint'].strip()[:300]
                if isinstance(raw.get('max_concurrency'), int):
                    cfg['max_concurrency'] = max(1, min(MAX_SUBAGENT_CONCURRENCY, raw['max_concurrency']))
                if isinstance(raw.get('max_calls_per_run'), int):
                    cfg['max_calls_per_run'] = max(0, min(20, raw['max_calls_per_run']))
                if isinstance(raw.get('max_tasks_per_call'), int):
                    cfg['max_tasks_per_call'] = max(0, min(MAX_SUBAGENT_CONCURRENCY, raw['max_tasks_per_call']))
                if isinstance(raw.get('max_total_tasks_per_run'), int):
                    cfg['max_total_tasks_per_run'] = max(0, min(64, raw['max_total_tasks_per_run']))
                if isinstance(raw.get('task_triggers'), dict):
                    merged_tr = dict(cfg['task_triggers'])
                    for k in merged_tr:
                        if isinstance(raw['task_triggers'].get(k), bool):
                            merged_tr[k] = raw['task_triggers'][k]
                    cfg['task_triggers'] = merged_tr
                if isinstance(raw.get('custom_prompt'), str):
                    cfg['custom_prompt'] = raw['custom_prompt'].strip()[:1500]
                if isinstance(raw.get('follow_parent_model'), bool):
                    cfg['follow_parent_model'] = raw['follow_parent_model']
        except (OSError, ValueError):
            pass
        if cfg['mode'] == 'off':
            cfg['enabled'] = False
        return cfg

    def update(self, patch):
        if not isinstance(patch, dict):
            raise ValueError('子代理配置格式无效。')
        with self.lock:
            cfg = self.read()
            if 'mode' in patch and patch['mode'] is not None:
                m = str(patch['mode']).strip().lower()
                if m not in SUBAGENT_MODES:
                    raise ValueError('子智能体调度挡位仅支持 off / low / high / custom。')
                cfg['mode'] = m
                preset = SUBAGENT_MODE_PRESETS[m]
                if m == 'off':
                    cfg['enabled'] = False
                    cfg['max_calls_per_run'] = 0
                else:
                    cfg['enabled'] = True
                    if m in ('low', 'high'):
                        for pk in ('max_concurrency', 'max_calls_per_run', 'max_tasks_per_call', 'max_total_tasks_per_run'):
                            if pk not in patch:
                                cfg[pk] = preset[pk]
                        if 'task_triggers' not in patch:
                            cfg['task_triggers'] = dict(preset['task_triggers'])
            if 'enabled' in patch:
                en = bool(patch['enabled'])
                cfg['enabled'] = en
                if not en:
                    cfg['mode'] = 'off'
                elif cfg['mode'] == 'off' and 'mode' not in patch:
                    cfg['mode'] = 'high'
                    cfg['max_calls_per_run'] = max(1, cfg.get('max_calls_per_run') or 6)
            if 'provider' in patch:
                prov = str(patch['provider'] or '').strip()
                if prov not in ('opencode', 'openai', 'grok', 'ollama', 'lmstudio', 'llamacpp'):
                    raise ValueError('子代理仅支持高速 API 或本地模型后端。')
                cfg['provider'] = prov
            if 'model' in patch:
                mdl = str(patch['model'] or '').strip()
                if not mdl or len(mdl) > 120:
                    raise ValueError('请填写有效的子代理模型名称。')
                cfg['model'] = mdl
            if 'thinking' in patch:
                th = patch['thinking']
                if th not in (None, '', 'low', 'medium', 'high'):
                    raise ValueError('子代理思考强度仅支持留空或 low / medium / high。')
                cfg['thinking'] = th or None
            if 'endpoint' in patch:
                cfg['endpoint'] = str(patch['endpoint'] or '').strip()[:300]
            if 'max_concurrency' in patch:
                try:
                    n = int(patch['max_concurrency'])
                except (TypeError, ValueError) as exc:
                    raise ValueError(f'并发数需为 1–{MAX_SUBAGENT_CONCURRENCY} 的整数。') from exc
                cfg['max_concurrency'] = max(1, min(MAX_SUBAGENT_CONCURRENCY, n))
            if 'max_calls_per_run' in patch:
                cfg['max_calls_per_run'] = max(0, min(20, int(patch['max_calls_per_run'])))
            if 'max_tasks_per_call' in patch:
                cfg['max_tasks_per_call'] = max(1, min(MAX_SUBAGENT_CONCURRENCY, int(patch['max_tasks_per_call'])))
            if 'max_total_tasks_per_run' in patch:
                cfg['max_total_tasks_per_run'] = max(1, min(64, int(patch['max_total_tasks_per_run'])))
            if 'task_triggers' in patch and isinstance(patch['task_triggers'], dict):
                merged_tr = dict(cfg.get('task_triggers') or DEFAULT_SUBAGENT_CONFIG['task_triggers'])
                for k in merged_tr:
                    if k in patch['task_triggers']:
                        merged_tr[k] = bool(patch['task_triggers'][k])
                cfg['task_triggers'] = merged_tr
            if 'custom_prompt' in patch and patch['custom_prompt'] is not None:
                cfg['custom_prompt'] = str(patch['custom_prompt']).strip()[:1500]
            if 'follow_parent_model' in patch:
                cfg['follow_parent_model'] = bool(patch['follow_parent_model'])
            self.path.parent.mkdir(parents=True, exist_ok=True)
            atomic_write(self.path, json.dumps(cfg, ensure_ascii=False, indent=2) + '\n', True)
            return cfg


def normalize_subagent_tasks(raw_tasks, max_tasks=32):
    """标准化并校验主模型提交的并发子任务清单。"""
    if not isinstance(raw_tasks, list) or not raw_tasks:
        raise ValueError('请提供至少 1 项子代理任务（tasks 非空数组）。')
    cleaned = []
    for idx, item in enumerate(raw_tasks[:max_tasks], 1):
        if isinstance(item, str):
            inst = item.strip()
            title = f'子任务 {idx}'
            focus = 'general'
        elif isinstance(item, dict):
            inst = str(item.get('instruction') or item.get('prompt') or item.get('task') or '').strip()
            title = str(item.get('title') or item.get('name') or f'子任务 {idx}').strip()[:80]
            focus = str(item.get('focus') or 'general').strip().lower()
            if focus not in FOCUS_PROMPTS:
                focus = 'general'
        else:
            continue
        if not inst:
            continue
        cleaned.append({
            'index': len(cleaned) + 1,
            'title': title or f'子任务 {len(cleaned) + 1}',
            'instruction': inst[:4500],
            'focus': focus,
        })
    if not cleaned:
        raise ValueError('子代理任务内容不能为空。')
    return cleaned


def run_parallel_subagents(
    tasks,
    *,
    config,
    call_step,
    parent_session_id='subagent',
    workspace=None,
    toolbox=None,
    artifacts=None,
    run_id='',
    parent_role_id='lead',
    log=None,
    local=False,
    allow_cloud_tools=False,
    max_concurrency=None,
    cancel_check=None,
    knowledge_base=None,
    tool_cache=None,
    max_tasks=32,
    max_retries=2,
    budget: SubagentRunBudget | None = None,
    global_gate: SubagentConcurrencyGate | None = None,
    live_cb=None,
):
    """使用高速子模型真并发执行最多 32 路只读+联网+RAG 子智能体（含全局并发门控、单次任务预算、429 重试与实时状态快照）。"""
    from agent_loop import ToolResultCache, run_agent_toolbelt
    from engine import Role

    cfg_max_tasks = int(config.get('max_tasks_per_call') or max_tasks or 12)
    effective_max_tasks = max(1, min(100, int(max_tasks), cfg_max_tasks if max_tasks <= 32 else int(max_tasks)))
    cleaned = normalize_subagent_tasks(tasks, max_tasks=effective_max_tasks)
    if budget is not None:
        granted, soft_msg = budget.reserve(len(cleaned))
        if granted <= 0:
            return {
                'model': config.get('model') or 'deepseek-v4.1-flash',
                'provider': config.get('provider') or 'opencode',
                'concurrency': 0,
                'total': 0,
                'succeeded': 0,
                'failed': 0,
                'cancelled': 0,
                'wall_seconds': 0.0,
                'budget_notice': soft_msg,
                'results': [],
            }
        cleaned = cleaned[:granted]

    provider = config.get('provider') or 'opencode'
    model = config.get('model') or 'deepseek-v4.1-flash'
    thinking = config.get('thinking')
    endpoint = config.get('endpoint') or None
    cap = int(max_concurrency or config.get('max_concurrency') or 6)
    workers = max(1, min(cap, len(cleaned), MAX_SUBAGENT_CONCURRENCY))
    shared_cache = tool_cache if tool_cache is not None else ToolResultCache()

    if local and provider in ('opencode', 'openai', 'grok'):
        raise ProviderError('当前处于「仅本地模式」，无法调用云端高速子代理（关闭仅本地后即可高并发执行）。')

    batch_id = uuid4().hex[:8]
    live_tasks = {
        t['index']: {'index': t['index'], 'title': t['title'], 'focus': t['focus'], 'status': 'queued', 'duration_s': 0.0, 'preview': ''}
        for t in cleaned
    }
    count_lock = threading.Lock()

    def _push_live():
        if not live_cb:
            return
        with count_lock:
            snap = {
                'batch_id': batch_id,
                'model': model,
                'concurrency': workers,
                'total': len(cleaned),
                'budget': budget.snapshot() if budget else None,
                'tasks': [dict(live_tasks[k]) for k in sorted(live_tasks)],
            }
        try:
            live_cb(snap)
        except Exception:
            pass

    if log:
        titles = '、'.join(t['title'][:22] for t in cleaned[:4])
        more = f' 等 {len(cleaned)} 项' if len(cleaned) > 4 else ''
        log(
            parent_role_id,
            'subagent_batch',
            f'⚡ 启动 {workers} 路并发 {model} 子智能体（共 {len(cleaned)} 项任务）：{titles}{more}',
        )
    _push_live()

    batch_started = time.monotonic()
    completed_count = 0

    def _cancelled(task, started=None):
        duration = round(time.monotonic() - started, 2) if started is not None else 0.0
        with count_lock:
            live_tasks[task['index']].update(status='cancelled', duration_s=duration)
        _push_live()
        return {
            'index': task['index'], 'title': task['title'], 'focus': task['focus'],
            'ok': False, 'cancelled': True, 'duration_s': duration,
            'output': '', 'error': '已按用户指令停止。',
        }

    def _run_one(task):
        nonlocal completed_count
        if cancel_check and cancel_check():
            return _cancelled(task)
        acquired = False
        if global_gate is not None:
            acquired = global_gate.acquire(cancel_check=cancel_check)
            if not acquired:
                return _cancelled(task)
        try:
            with count_lock:
                live_tasks[task['index']]['status'] = 'running'
            _push_live()
            t0 = time.monotonic()
            sub_sid = f'{parent_session_id}:dsv41:{task["index"]}:{uuid4().hex[:6]}'
            sub_role = Role(
                id=f'sub_{task["index"]}',
                name=f'{model} 子智能体 #{task["index"]}',
                description=task['title'],
                system=FOCUS_PROMPTS.get(task['focus'], FOCUS_PROMPTS['general']),
                provider=provider,
                model=model,
                thinking=thinking,
                endpoint=endpoint,
                session_id=sub_sid,
                cancel_check=cancel_check,
            )
            sub_messages = [
                {'role': 'system', 'content': sub_role.system},
                {'role': 'user', 'content': f'【子任务：{task["title"]}】\n{task["instruction"]}'},
            ]
            last_exc = None
            retries = max(0, int(max_retries))
            for attempt in range(retries + 1):
                if cancel_check and cancel_check():
                    return _cancelled(task, t0)
                try:
                    turn = run_agent_toolbelt(
                        sub_role,
                        'subagent',
                        sub_messages,
                        call_step,
                        workspace=workspace if allow_cloud_tools else None,
                        toolbox=toolbox,
                        artifacts=artifacts,
                        run_id=run_id,
                        log=None,
                        local=local,
                        allow_cloud_tools=allow_cloud_tools,
                        allow_workspace_edits=False,
                        computer_use=False,
                        allow_subagents=False,
                        knowledge_base=knowledge_base,
                        tool_cache=shared_cache,
                    )
                    if cancel_check and cancel_check():
                        return _cancelled(task, t0)
                    dt = round(time.monotonic() - t0, 2)
                    text = (turn.reply or '').strip()[:6000]
                    snippet = text.replace('\r', ' ').replace('\n', ' ')[:120]
                    with count_lock:
                        completed_count += 1
                        done_n = completed_count
                        live_tasks[task['index']].update({'status': 'done', 'duration_s': dt, 'preview': snippet})
                    _push_live()
                    if log:
                        retry_tag = f'（重试 {attempt} 次后成功）' if attempt > 0 else ''
                        log(
                            parent_role_id,
                            'subagent_done',
                            f'[{done_n}/{len(cleaned)}] {model} 完成「{task["title"]}」{retry_tag}（{dt:.1f}s）：{snippet[:90]}',
                        )
                    return {
                        'index': task['index'],
                        'title': task['title'],
                        'focus': task['focus'],
                        'ok': True,
                        'duration_s': dt,
                        'output': text,
                        'error': '',
                        'retries': attempt,
                    }
                except Exception as exc:
                    if cancel_check and cancel_check():
                        return _cancelled(task, t0)
                    last_exc = exc
                    if attempt < retries and _is_transient_error(exc):
                        delay = min(4.0, 0.6 * (2 ** attempt) + random.uniform(0.05, 0.35))
                        until = time.monotonic() + delay
                        while (remaining := until - time.monotonic()) > 0:
                            if cancel_check and cancel_check():
                                return _cancelled(task, t0)
                            time.sleep(min(remaining, .05) if cancel_check else remaining)
                        continue
                    break

            dt = round(time.monotonic() - t0, 2)
            err_msg = str(last_exc)[:220]
            with count_lock:
                completed_count += 1
                done_n = completed_count
                live_tasks[task['index']].update({'status': 'error', 'duration_s': dt, 'preview': err_msg})
            _push_live()
            if log:
                log(
                    parent_role_id,
                    'subagent_error',
                    f'[{done_n}/{len(cleaned)}] {model} 子任务「{task["title"]}」失败（{dt:.1f}s）：{err_msg}',
                )
            return {
                'index': task['index'],
                'title': task['title'],
                'focus': task['focus'],
                'ok': False,
                'duration_s': dt,
                'output': '',
                'error': err_msg,
            }
        finally:
            if acquired and global_gate is not None:
                global_gate.release()

    results = []
    with ThreadPoolExecutor(max_workers=workers) as pool:
        futs = [pool.submit(_run_one, task) for task in cleaned]
        for fut in as_completed(futs):
            results.append(fut.result())

    results.sort(key=lambda item: item['index'])
    wall_s = round(time.monotonic() - batch_started, 2)
    ok_n = sum(1 for r in results if r['ok'])
    cancelled_n = sum(1 for r in results if r.get('cancelled'))
    if cancelled_n:
        _push_live()
    summary_obj = {
        'batch_id': batch_id,
        'model': model,
        'provider': provider,
        'concurrency': workers,
        'total': len(results),
        'succeeded': ok_n,
        'failed': len(results) - ok_n - cancelled_n,
        'cancelled': cancelled_n,
        'wall_seconds': wall_s,
        'results': results,
    }
    if log:
        compact_summary = {
            'batch_id': batch_id,
            'model': model,
            'concurrency': workers,
            'total': len(results),
            'succeeded': ok_n,
            'failed': summary_obj['failed'],
            'cancelled': cancelled_n,
            'wall_seconds': wall_s,
            'items': [
                {
                    'index': r['index'],
                    'title': r['title'],
                    'focus': r.get('focus', 'general'),
                    'ok': r['ok'],
                    'status': 'cancelled' if r.get('cancelled') else 'done' if r['ok'] else 'error',
                    'duration_s': r['duration_s'],
                    'preview': (r['output'] if r['ok'] else r['error'])[:360],
                }
                for r in results
            ],
        }
        log(parent_role_id, 'subagent_summary', json.dumps(compact_summary, ensure_ascii=False))
    return summary_obj


def format_subagent_report(batch_result):
    """将并发子代理集群的汇总结果格式化为供主模型快速吸收的紧凑 Markdown。"""
    if batch_result.get('budget_notice'):
        return batch_result['budget_notice']
    header = (
        f'【高并发子智能体汇总｜模型：{batch_result["model"]}｜并发：{batch_result["concurrency"]} 路｜'
        f'成功：{batch_result["succeeded"]}/{batch_result["total"]}｜总耗时：{batch_result["wall_seconds"]:.1f}s】'
    )
    sections = [header]
    for item in batch_result.get('results') or ():
        if item.get('ok'):
            sections.append(
                f'### [{item["index"]}] {item["title"]}（{item["duration_s"]:.1f}s）\n{item["output"]}'
            )
        elif item.get('cancelled'):
            sections.append(f'### [{item["index"]}] {item["title"]}（已停止）')
        else:
            sections.append(
                f'### [{item["index"]}] {item["title"]}（失败 · {item["duration_s"]:.1f}s）\n错误：{item["error"]}'
            )
    return '\n\n'.join(sections)[:28000]


def run_mcp_stdio_server(stdin=None, stdout=None):
    """
    面向 Antigravity ACP 等原生客户端的本地 stdio MCP Server。
    不接触任何明文 API Key，仅通过本机回环令牌桥接回调 agy-engine 的 /api/subagents/run。
    """
    if stdin is None and sys.stdin is not None and hasattr(sys.stdin, 'reconfigure'):
        try:
            sys.stdin.reconfigure(encoding='utf-8', errors='replace')
        except (OSError, ValueError):
            pass
    if stdout is None and sys.stdout is not None and hasattr(sys.stdout, 'reconfigure'):
        try:
            sys.stdout.reconfigure(encoding='utf-8', errors='replace')
        except (OSError, ValueError):
            pass
    in_stream = stdin if stdin is not None else sys.stdin
    out_stream = stdout if stdout is not None else sys.stdout
    if in_stream is None or out_stream is None:
        return
    engine_url = os.environ.get('STARRY_SUBAGENT_BRIDGE_URL', '').strip()
    token = os.environ.get('STARRY_SUBAGENT_BRIDGE_TOKEN', '').strip()
    session_id = os.environ.get('STARRY_SUBAGENT_SESSION_ID', '').strip()
    model_label = os.environ.get('STARRY_SUBAGENT_MODEL', 'deepseek-v4.1-flash').strip() or 'deepseek-v4.1-flash'
    max_conc = int(os.environ.get('STARRY_SUBAGENT_MAX_CONC', '6') or '6')
    include_subagents = os.environ.get('STARRY_INCLUDE_SUBAGENTS', '1').strip() != '0'
    include_cloud_pc = os.environ.get('STARRY_INCLUDE_CLOUD_PC', '0').strip() == '1'
    from cloud_pc_client import CLOUD_PC_TOOL_NAMES, cloud_pc_mcp_tool_schemas

    tool_schema = {
        'name': 'spawn_dsv41_subagents',
        'description': (
            f'高并发派发 1~10 个固定 {model_label} 子代理并行执行子任务（最高 {max_conc} 路真并发）。'
            '每个子代理内置联网搜索、网页抓取、计算器与工作区只读检索工具，互不干扰。'
            '适合多文件并行代码分析、多维度资料调研、多方案对比与批量草稿生成；汇总结果后由你进行最终判断与整合。'
        ),
        'inputSchema': {
            'type': 'object',
            'properties': {
                'tasks': {
                    'type': 'array',
                    'minItems': 1,
                    'maxItems': 10,
                    'description': '需要并发执行的独立子任务列表（每项互相独立、说明清晰）。',
                    'items': {
                        'type': 'object',
                        'properties': {
                            'title': {'type': 'string', 'description': '简短任务标题（如：分析 engine.py 并发锁）'},
                            'instruction': {'type': 'string', 'description': '完整自包含的执行要求（含目标路径/问题/输出格式）'},
                            'focus': {
                                'type': 'string',
                                'enum': ['research', 'code', 'analyze', 'write', 'general'],
                                'description': '子代理专长侧重方向',
                            },
                        },
                        'required': ['title', 'instruction'],
                    },
                },
                'max_concurrency': {
                    'type': 'integer',
                    'minimum': 1,
                    'maximum': 12,
                    'description': f'可选并发数（默认 {max_conc}）',
                },
            },
            'required': ['tasks'],
        },
    }

    single_tool_schema = {
        'name': 'spawn_subagent',
        'description': f'快速派发 1 个独立 {model_label} 子智能体负责单一专项子任务（只读代码/联网调研/对比分析/草稿起草）。',
        'inputSchema': {
            'type': 'object',
            'properties': {
                'title': {'type': 'string', 'description': '简短任务标题'},
                'instruction': {'type': 'string', 'description': '清晰自包含的执行要求'},
                'focus': {'type': 'string', 'enum': ['research', 'code', 'analyze', 'write', 'general']},
            },
            'required': ['title', 'instruction'],
        },
    }
    batch_tool_schema = {
        **tool_schema,
        'name': 'spawn_subagents_batch',
        'inputSchema': {
            **tool_schema['inputSchema'],
            'properties': {
                **tool_schema['inputSchema']['properties'],
                'tasks': {**tool_schema['inputSchema']['properties']['tasks'], 'maxItems': 32},
                'max_concurrency': {**tool_schema['inputSchema']['properties']['max_concurrency'], 'maximum': MAX_SUBAGENT_CONCURRENCY},
            },
        },
    }

    def _emit(obj):
        out_stream.write(json.dumps(obj, ensure_ascii=True) + '\n')
        out_stream.flush()

    def _call_bridge(arguments):
        if not engine_url or not token:
            raise ValueError('本地子代理桥接地址未配置。')
        addr = urlsplit(engine_url)
        if addr.hostname not in ('127.0.0.1', 'localhost'):
            raise ValueError('仅允许连接本机回环引擎。')
        body = {
            'session_id': session_id,
            'tasks': arguments.get('tasks') if isinstance(arguments, dict) else [],
            'max_concurrency': arguments.get('max_concurrency') if isinstance(arguments, dict) else None,
        }
        conn = http.client.HTTPConnection(addr.hostname, addr.port or 80, timeout=300)
        try:
            conn.request(
                'POST',
                addr.path or '/api/subagents/run',
                json.dumps(body, ensure_ascii=False).encode('utf-8'),
                {'Content-Type': 'application/json', 'X-Workbench-Token': token},
            )
            resp = conn.getresponse()
            raw = resp.read(2_000_000).decode('utf-8', errors='replace')
            data = json.loads(raw)
            if resp.status != 200:
                raise ValueError(data.get('error') or f'HTTP {resp.status}')
            return data.get('report') or format_subagent_report(data)
        finally:
            conn.close()

    def _call_cloud_pc_bridge(tool_name, arguments):
        if not engine_url or not token:
            raise ValueError('本地云电脑桥接地址未配置。')
        addr = urlsplit(engine_url)
        if addr.hostname not in ('127.0.0.1', 'localhost'):
            raise ValueError('仅允许连接本机回环引擎。')
        body = {
            'session_id': session_id,
            'tool': tool_name,
            'arguments': arguments if isinstance(arguments, dict) else {},
        }
        conn = http.client.HTTPConnection(addr.hostname, addr.port or 80, timeout=180)
        try:
            conn.request(
                'POST',
                '/api/cloud-pc/tool',
                json.dumps(body, ensure_ascii=False).encode('utf-8'),
                {'Content-Type': 'application/json', 'X-Workbench-Token': token},
            )
            resp = conn.getresponse()
            raw = resp.read(8_000_000).decode('utf-8', errors='replace')
            data = json.loads(raw)
            if resp.status != 200:
                raise ValueError(data.get('error') or f'HTTP {resp.status}')
            return data
        finally:
            conn.close()

    exposed_tools = []
    if include_subagents:
        exposed_tools.extend([tool_schema, single_tool_schema, batch_tool_schema])
    if include_cloud_pc:
        exposed_tools.extend(cloud_pc_mcp_tool_schemas())

    for line in in_stream:
        line = line.strip()
        if not line:
            continue
        try:
            req = json.loads(line)
        except ValueError:
            continue
        if not isinstance(req, dict):
            continue
        req_id = req.get('id')
        method = req.get('method', '')
        if req_id is None:
            continue
        if method == 'initialize':
            _emit({
                'jsonrpc': '2.0',
                'id': req_id,
                'result': {
                    'protocolVersion': '2024-11-05',
                    'capabilities': {'tools': {}},
                    'serverInfo': {'name': 'starry-dsv41-subagents', 'version': '2.0.0'},
                },
            })
        elif method == 'ping':
            _emit({'jsonrpc': '2.0', 'id': req_id, 'result': {}})
        elif method == 'tools/list':
            _emit({'jsonrpc': '2.0', 'id': req_id, 'result': {'tools': exposed_tools}})
        elif method == 'tools/call':
            params = req.get('params') or {}
            name = params.get('name')
            args = params.get('arguments') or {}
            if include_cloud_pc and name in CLOUD_PC_TOOL_NAMES:
                try:
                    res = _call_cloud_pc_bridge(name, args)
                    content_items = [{'type': 'text', 'text': str(res.get('report') or '云电脑操作已完成。')}]
                    if res.get('image_b64'):
                        content_items.append({
                            'type': 'image',
                            'data': str(res['image_b64']),
                            'mimeType': str(res.get('image_mime') or 'image/jpeg'),
                        })
                    _emit({
                        'jsonrpc': '2.0',
                        'id': req_id,
                        'result': {'content': content_items, 'isError': False},
                    })
                except Exception as exc:
                    _emit({
                        'jsonrpc': '2.0',
                        'id': req_id,
                        'result': {
                            'content': [{'type': 'text', 'text': f'云电脑工具调用失败：{exc}'}],
                            'isError': True,
                        },
                    })
                continue
            if not include_subagents or name not in ('spawn_dsv41_subagents', 'spawn_subagents_batch', 'spawn_subagent'):
                _emit({
                    'jsonrpc': '2.0',
                    'id': req_id,
                    'error': {'code': -32601, 'message': f'Unknown tool: {name}'},
                })
                continue
            try:
                call_args = args
                if name == 'spawn_subagent':
                    call_args = {
                        'tasks': [{
                            'title': str(args.get('title') or '子任务'),
                            'instruction': str(args.get('instruction') or ''),
                            'focus': str(args.get('focus') or 'general'),
                        }],
                        'max_concurrency': 1,
                    }
                report = _call_bridge(call_args)
                _emit({
                    'jsonrpc': '2.0',
                    'id': req_id,
                    'result': {
                        'content': [{'type': 'text', 'text': report}],
                        'isError': False,
                    },
                })
            except Exception as exc:
                _emit({
                    'jsonrpc': '2.0',
                    'id': req_id,
                    'result': {
                        'content': [{'type': 'text', 'text': f'子代理并发调用失败：{exc}'}],
                        'isError': True,
                    },
                })
        else:
            _emit({
                'jsonrpc': '2.0',
                'id': req_id,
                'error': {'code': -32601, 'message': f'Method not supported: {method}'},
            })


if __name__ == '__main__':
    run_mcp_stdio_server()
