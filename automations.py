"""定时自动化任务（每日定时 / 间隔轮询 / 5段 Cron）与本地文件夹监听后台值守引擎。"""

from datetime import datetime, timezone
import fnmatch
import json
from pathlib import Path
import threading
import time
from uuid import uuid4

from machine import atomic_write


def _now_local():
    return datetime.now(timezone.utc).astimezone()


def _now_iso():
    return _now_local().isoformat(timespec='seconds')


def normalize_daily_time(value: str) -> str:
    """校验并规范化每日定时时间为标准 HH:MM（兼容 8:30 -> 08:30）。"""
    raw = str(value or '').strip()
    parts = raw.split(':')
    if len(parts) != 2 or not (parts[0].isdigit() and parts[1].isdigit()):
        raise ValueError('每日定时请填写 HH:MM 格式（如 08:30）。')
    if not (1 <= len(parts[0]) <= 2 and len(parts[1]) == 2):
        raise ValueError('每日定时请填写 HH:MM 格式（如 08:30）。')
    hour, minute = int(parts[0]), int(parts[1])
    if not (0 <= hour <= 23 and 0 <= minute <= 59):
        raise ValueError('每日定时范围须在 00:00–23:59 之间。')
    return f'{hour:02d}:{minute:02d}'


def validate_cron_expr(cron_expr: str) -> str:
    """严格校验标准 5 段 Cron 表达式（分 时 日 月 周）的语法与数值范围。"""
    clean = ' '.join(str(cron_expr or '').strip().split())
    fields = clean.split(' ')
    if len(fields) != 5:
        raise ValueError('Cron 表达式需为标准 5 段格式（分 时 日 月 周），如：30 8 * * 1-5。')
    specs = (
        ('分钟', 0, 59),
        ('小时', 0, 23),
        ('日期', 1, 31),
        ('月份', 1, 12),
        ('星期', 0, 7),
    )
    for field, (label, min_v, max_v) in zip(fields, specs):
        parts = field.split(',')
        if not parts or any(not p.strip() for p in parts):
            raise ValueError(f'Cron 表达式「{label}」格式无效：{field}')
        for part in parts:
            p = part.strip()
            if '/' in p:
                sub = p.split('/')
                if len(sub) != 2 or not sub[1].isdigit() or int(sub[1]) <= 0:
                    raise ValueError(f'Cron 表达式「{label}」步长无效：{p}')
                base = sub[0]
            else:
                base = p
            if base == '*':
                continue
            if '-' in base:
                rng = base.split('-')
                if len(rng) != 2 or not (rng[0].isdigit() and rng[1].isdigit()):
                    raise ValueError(f'Cron 表达式「{label}」区间无效：{p}')
                lo, hi = int(rng[0]), int(rng[1])
                if lo > hi or lo < min_v or hi > max_v:
                    raise ValueError(f'Cron 表达式「{label}」超出允许范围 {min_v}–{max_v}：{p}')
            else:
                if not base.isdigit():
                    raise ValueError(f'Cron 表达式「{label}」数值无效：{p}')
                val = int(base)
                if val < min_v or val > max_v:
                    raise ValueError(f'Cron 表达式「{label}」超出允许范围 {min_v}–{max_v}：{p}')
    return clean


def _cron_field_matches(expr, value, min_v, max_v):
    expr = str(expr or '*').strip()
    if expr == '*':
        return True
    for part in expr.split(','):
        part = part.strip()
        if not part:
            continue
        step = 1
        if '/' in part:
            base, step_s = part.split('/', 1)
            step = max(1, int(step_s))
        else:
            base = part
        if base == '*':
            lo, hi = min_v, max_v
        elif '-' in base:
            lo_s, hi_s = base.split('-', 1)
            lo, hi = int(lo_s), int(hi_s)
        else:
            lo = hi = int(base)
        if lo <= value <= hi and ((value - lo) % step == 0):
            return True
    return False


def cron_matches(cron_expr, dt):
    """标准 5 字段 Cron 匹配：分 时 日 月 周（0/7=周日, 1=周一...6=周六）。"""
    fields = str(cron_expr or '').strip().split()
    if len(fields) != 5:
        return False
    # Python weekday(): Monday=0..Sunday=6 -> Cron dow: Sunday=0, Monday=1..Saturday=6
    dow = (dt.weekday() + 1) % 7
    try:
        return (
            _cron_field_matches(fields[0], dt.minute, 0, 59)
            and _cron_field_matches(fields[1], dt.hour, 0, 23)
            and _cron_field_matches(fields[2], dt.day, 1, 31)
            and _cron_field_matches(fields[3], dt.month, 1, 12)
            and (_cron_field_matches(fields[4], dow, 0, 7) or (dow == 0 and _cron_field_matches(fields[4], 7, 0, 7)))
        )
    except ValueError:
        return False


class AutomationManager:
    """管理持久化定时/文件夹监听自动化任务，并在后台线程按计划触发指定 Agent 角色执行。"""

    def __init__(self, data_dir, workbench=None):
        self.path = Path(data_dir) / 'automations.json'
        self.workbench = workbench
        self.lock = threading.Lock()
        self._stop_event = threading.Event()
        self._thread = None
        self._notifications = []  # 供桌面端拉取展示的新完成自动化通知

    def _load(self):
        if not self.path.is_file():
            return []
        try:
            raw = json.loads(self.path.read_text(encoding='utf-8'))
            return raw if isinstance(raw, list) else []
        except (OSError, ValueError):
            return []

    def _save(self, jobs):
        self.path.parent.mkdir(parents=True, exist_ok=True)
        atomic_write(self.path, json.dumps(jobs, ensure_ascii=False, indent=2) + '\n', True)

    def list_jobs(self):
        return self._load()

    def pop_notifications(self):
        with self.lock:
            out = list(self._notifications)
            self._notifications.clear()
            return out

    def _scan_folder_snapshot(self, folder, patterns):
        root = Path(folder)
        if not root.is_dir():
            return []
        pats = [p.strip() for p in (patterns or '*').split(',') if p.strip()] or ['*']
        files = []
        for entry in sorted(root.iterdir(), key=lambda x: x.name.lower()):
            if not entry.is_file():
                continue
            if any(fnmatch.fnmatch(entry.name.lower(), pat.lower()) for pat in pats):
                files.append(entry.name)
            if len(files) >= 500:
                break
        return files

    def upsert_job(self, payload):
        if not isinstance(payload, dict):
            raise ValueError('自动化任务格式无效。')
        name = str(payload.get('name') or '').strip()[:80]
        prompt = str(payload.get('prompt') or '').strip()[:4000]
        trigger_type = str(payload.get('trigger_type') or 'daily').strip()
        if not name or not prompt:
            raise ValueError('请填写任务名称和执行指令。')
        if trigger_type not in ('daily', 'interval', 'cron', 'watch_folder'):
            raise ValueError('触发方式仅支持 daily / interval / cron / watch_folder。')
        role_id = str(payload.get('role_id') or 'lead').strip() or 'lead'
        mode = str(payload.get('mode') or 'chat').strip()
        if mode not in ('chat', 'fanout'):
            mode = 'chat'

        time_hhmm = str(payload.get('time_hhmm') or '08:30').strip()[:5]
        interval_minutes = max(1, min(10080, int(payload.get('interval_minutes') or 60)))
        cron_expr = str(payload.get('cron_expr') or '30 8 * * *').strip()[:60]
        watch_folder = str(payload.get('watch_folder') or '').strip()[:300]
        watch_patterns = str(payload.get('watch_patterns') or '*.pdf,*.md,*.txt,*.xlsx,*.docx').strip()[:160]
        if trigger_type == 'watch_folder':
            if not watch_folder or not Path(watch_folder).is_dir():
                raise ValueError('文件夹监听任务需要选择一个真实存在的本机文件夹。')
        if trigger_type == 'daily':
            time_hhmm = normalize_daily_time(time_hhmm)
        if trigger_type == 'cron':
            cron_expr = validate_cron_expr(cron_expr)

        with self.lock:
            jobs = self._load()
            jid = str(payload.get('id') or '').strip()
            existing = next((j for j in jobs if j.get('id') == jid), None) if jid else None
            seen_files = (
                existing.get('seen_files', [])
                if existing and existing.get('watch_folder') == watch_folder
                else (self._scan_folder_snapshot(watch_folder, watch_patterns) if trigger_type == 'watch_folder' else [])
            )
            rec = {
                'id': existing['id'] if existing else f'auto_{uuid4().hex[:8]}',
                'name': name,
                'enabled': bool(payload.get('enabled', True)),
                'trigger_type': trigger_type,
                'time_hhmm': time_hhmm,
                'interval_minutes': interval_minutes,
                'cron_expr': cron_expr,
                'watch_folder': watch_folder,
                'watch_patterns': watch_patterns,
                'seen_files': seen_files,
                'role_id': role_id,
                'mode': mode,
                'web_search': bool(payload.get('web_search', trigger_type != 'watch_folder')),
                'allow_cloud_tools': bool(payload.get('allow_cloud_tools', True)),
                'prompt': prompt,
                'created_at': existing.get('created_at', _now_iso()) if existing else _now_iso(),
                'last_run_at': existing.get('last_run_at', '') if existing else '',
                'last_run_epoch': existing.get('last_run_epoch', 0.0) if existing else 0.0,
                'last_minute_key': existing.get('last_minute_key', '') if existing else '',
                'last_run_id': existing.get('last_run_id', '') if existing else '',
                'last_status': existing.get('last_status', 'idle') if existing else 'idle',
                'last_summary': existing.get('last_summary', '') if existing else '',
                'history': existing.get('history', []) if existing else [],
            }
            if existing:
                existing.update(rec)
            else:
                jobs.insert(0, rec)
            self._save(jobs)
            return {'ok': True, 'job': rec, 'jobs': jobs}

    def toggle_job(self, job_id, enabled):
        with self.lock:
            jobs = self._load()
            j = next((x for x in jobs if x.get('id') == job_id), None)
            if not j:
                raise ValueError('找不到指定的自动化任务。')
            j['enabled'] = bool(enabled)
            self._save(jobs)
            return {'ok': True, 'jobs': jobs}

    def delete_job(self, job_id):
        with self.lock:
            jobs = [x for x in self._load() if x.get('id') != job_id]
            self._save(jobs)
            return {'ok': True, 'jobs': jobs}

    def _trigger_job(self, job, extra_context=''):
        if self.workbench is None:
            raise ValueError('后台引擎尚未挂载工作台实例。')
        role_id = job.get('role_id') or 'lead'
        if role_id not in self.workbench.roles:
            role_id = 'lead'
        room = f'role:{role_id}'
        session_id = f'auto_{job["id"]}'
        if hasattr(self.workbench, 'store') and hasattr(self.workbench.store, 'ensure_session'):
            self.workbench.store.ensure_session(room, session_id)
        full_prompt = job['prompt']
        if extra_context:
            full_prompt = f'{full_prompt}\n\n{extra_context}'
        payload = {
            'mode': job.get('mode') or 'chat',
            'room': room,
            'role': role_id,
            'session': session_id,
            'runtime': 'configured',
            'local': False,
            'web_search': bool(job.get('web_search', job.get('trigger_type') != 'watch_folder')),
            'allow_cloud_tools': bool(job.get('allow_cloud_tools', True)),
            'lead_routing': False,
            'prompt': full_prompt,
        }
        run_id = self.workbench.start(payload)
        now_s = _now_iso()
        with self.lock:
            jobs = self._load()
            target = next((x for x in jobs if x.get('id') == job['id']), None)
            if target:
                target['last_run_at'] = now_s
                target['last_run_epoch'] = time.time()
                target['last_run_id'] = run_id
                target['last_status'] = 'running'
                target['last_summary'] = '任务已触发，正在后台执行…'
                self._save(jobs)

        # 异步监听该轮完成并回写摘要与通知
        def _watch_completion():
            deadline = time.monotonic() + 600
            while time.monotonic() < deadline and not self._stop_event.is_set():
                try:
                    r = self.workbench.store.get(run_id)
                except Exception:
                    return
                if not r:
                    return
                st = r.get('status')
                if st not in ('running', 'waiting_pc'):
                    summary = (r.get('result') or r.get('error') or '已完成').replace('\r', ' ').replace('\n', ' ').strip()[:220]
                    with self.lock:
                        all_j = self._load()
                        tj = next((x for x in all_j if x.get('id') == job['id']), None)
                        if tj:
                            tj['last_status'] = st
                            tj['last_summary'] = summary
                            hist = list(tj.get('history') or ())
                            hist.insert(0, {'time': _now_iso(), 'run_id': run_id, 'status': st, 'summary': summary})
                            tj['history'] = hist[:15]
                            self._save(all_j)
                        self._notifications.append({
                            'job_id': job['id'],
                            'name': job['name'],
                            'run_id': run_id,
                            'status': st,
                            'summary': summary,
                            'time': _now_iso(),
                        })
                        self._notifications = self._notifications[-20:]
                    return
                time.sleep(1.5)

        threading.Thread(target=_watch_completion, daemon=True).start()
        return run_id

    def run_now(self, job_id):
        jobs = self._load()
        job = next((x for x in jobs if x.get('id') == job_id), None)
        if not job:
            raise ValueError('找不到指定的自动化任务。')
        run_id = self._trigger_job(job)
        return {'ok': True, 'run_id': run_id, 'jobs': self._load()}

    def tick(self, now_dt=None):
        """单次调度检查（可被单元测试同步调用，也可由后台守护线程每 10 秒触发）。"""
        dt = now_dt or _now_local()
        minute_key = dt.strftime('%Y-%m-%d %H:%M')
        now_ts = time.time()
        fired = []

        for job in self._load():
            if not job.get('enabled'):
                continue
            ttype = job.get('trigger_type')
            try:
                if ttype == 'daily':
                    raw_t = str(job.get('time_hhmm') or '').strip()
                    try:
                        norm_t = normalize_daily_time(raw_t)
                    except ValueError:
                        norm_t = raw_t
                    if dt.strftime('%H:%M') == norm_t and job.get('last_minute_key') != minute_key:
                        rid = self._trigger_job(job)
                        self._mark_minute(job['id'], minute_key)
                        fired.append((job['id'], rid))
                elif ttype == 'cron':
                    if cron_matches(job.get('cron_expr'), dt) and job.get('last_minute_key') != minute_key:
                        rid = self._trigger_job(job)
                        self._mark_minute(job['id'], minute_key)
                        fired.append((job['id'], rid))
                elif ttype == 'interval':
                    mins = max(1, int(job.get('interval_minutes') or 60))
                    last_ep = float(job.get('last_run_epoch') or 0.0)
                    if last_ep <= 0 or (now_ts - last_ep) >= mins * 60:
                        rid = self._trigger_job(job)
                        fired.append((job['id'], rid))
                elif ttype == 'watch_folder':
                    folder = job.get('watch_folder') or ''
                    if folder and Path(folder).is_dir():
                        current = self._scan_folder_snapshot(folder, job.get('watch_patterns'))
                        seen = set(job.get('seen_files') or ())
                        new_files = [fn for fn in current if fn not in seen]
                        if new_files:
                            batch = new_files[:10]
                            remain = len(new_files) - len(batch)
                            paths_text = '\n'.join(f'- {Path(folder) / fn}' for fn in batch)
                            tail_note = f'\n（其余 {remain} 个新增文件将在下一轮巡检自动继续派发）' if remain > 0 else ''
                            rid = self._trigger_job(
                                job,
                                extra_context=f'【文件夹监听触发】目录「{folder}」检测到 {len(new_files)} 个新增文件，本次处理 {len(batch)} 个：\n{paths_text}{tail_note}',
                            )
                            # 仅把本次真正派发的 batch 标为已见；未派发的剩余文件保留至下轮巡检，绝不静默漏派
                            with self.lock:
                                all_j = self._load()
                                tj = next((x for x in all_j if x.get('id') == job['id']), None)
                                if tj:
                                    cur_set = set(current)
                                    prev_seen = set(tj.get('seen_files') or ())
                                    updated_seen = (prev_seen & cur_set) | set(batch)
                                    tj['seen_files'] = sorted(updated_seen, key=str.lower)
                                    self._save(all_j)
                            fired.append((job['id'], rid))
            except Exception as exc:
                msg = str(exc)
                # 若只是工作台并发槽位暂满（2 路均忙），留待下个 10s 自动重试，不覆盖错误状态
                if '已有两个任务在运行' in msg or '对方还在回复' in msg:
                    continue
                with self.lock:
                    all_j = self._load()
                    tj = next((x for x in all_j if x.get('id') == job['id']), None)
                    if tj:
                        tj['last_status'] = 'error'
                        tj['last_summary'] = msg[:200]
                        self._save(all_j)
        return fired

    def _mark_minute(self, job_id, minute_key):
        with self.lock:
            jobs = self._load()
            tj = next((x for x in jobs if x.get('id') == job_id), None)
            if tj:
                tj['last_minute_key'] = minute_key
                self._save(jobs)

    def start(self):
        if self._thread and self._thread.is_alive():
            return
        self._stop_event.clear()

        def _loop():
            while not self._stop_event.wait(10.0):
                try:
                    self.tick()
                except Exception:
                    pass

        self._thread = threading.Thread(target=_loop, name='starry-automations', daemon=True)
        self._thread.start()

    def stop(self):
        self._stop_event.set()
