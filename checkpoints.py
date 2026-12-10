"""工作区文件修改快照、Unified Diff 生成与一键回滚检查点引擎。"""

from datetime import datetime, timezone
import difflib
import hashlib
import json
import os
from pathlib import Path
import shutil
import threading
from uuid import uuid4

from machine import atomic_write


# 允许完整保存原件快照的最大单文件体积（20 MB），防止删除/改写大于 512KB 文件后无法恢复
MAX_SNAPSHOT_BYTES = 20 * 1024 * 1024
# 计算逐行文本 Unified Diff 的体积上限；超过后仍完整保留原件二进制快照用于无损回滚
MAX_DIFF_BYTES = 512_000
MAX_CHECKPOINTS = 80


class RollbackConflictError(ValueError):
    """回滚前检测到文件在 Agent 修改后又被用户手动改动时抛出，防止静默覆盖用户后续编辑。"""

    def __init__(self, conflicts, message):
        super().__init__(message)
        self.conflicts = list(conflicts or ())


def _sha256_bytes(raw: bytes | None) -> str:
    if raw is None:
        return ''
    return hashlib.sha256(raw).hexdigest()


def _now_iso():
    return datetime.now(timezone.utc).astimezone().isoformat(timespec='seconds')


def _safe_decode(raw_bytes):
    if raw_bytes is None:
        return ''
    if raw_bytes.startswith((b'\xff\xfe', b'\xfe\xff')):
        return raw_bytes.decode('utf-16', errors='replace')
    return raw_bytes.decode('utf-8-sig', errors='replace')


def build_unified_diff(rel_path, before_text, after_text, max_lines=160):
    # 统一 CRLF/CR 为 LF 后再计算 Diff，避免 Windows 换行符差异把未修改行误标为整文件重写
    norm_before = (before_text or '').replace('\r\n', '\n').replace('\r', '\n')
    norm_after = (after_text or '').replace('\r\n', '\n').replace('\r', '\n')
    before_lines = norm_before.splitlines(keepends=True)
    after_lines = norm_after.splitlines(keepends=True)
    if before_lines and not before_lines[-1].endswith('\n'):
        before_lines[-1] += '\n'
    if after_lines and not after_lines[-1].endswith('\n'):
        after_lines[-1] += '\n'
    diff_lines = list(difflib.unified_diff(
        before_lines,
        after_lines,
        fromfile=f'a/{rel_path}',
        tofile=f'b/{rel_path}',
        n=3,
    ))
    added = sum(1 for ln in diff_lines if ln.startswith('+') and not ln.startswith('+++'))
    removed = sum(1 for ln in diff_lines if ln.startswith('-') and not ln.startswith('---'))
    truncated = len(diff_lines) > max_lines
    body = ''.join(diff_lines[:max_lines])
    if truncated:
        body += f'\n...（共 {len(diff_lines)} 行变更，已截断展示前 {max_lines} 行）\n'
    return body, added, removed


class CheckpointManager:
    """按任务轮次记录文件修改前快照与 Diff，支持一键完整回滚。"""

    def __init__(self, data_dir):
        self.root = Path(data_dir) / 'checkpoints'
        self.index_path = self.root / 'index.json'
        self.lock = threading.Lock()

    def _load_index(self):
        if not self.index_path.is_file():
            return []
        try:
            raw = json.loads(self.index_path.read_text(encoding='utf-8'))
            return raw if isinstance(raw, list) else []
        except (OSError, ValueError):
            return []

    def _save_index(self, entries):
        self.root.mkdir(parents=True, exist_ok=True)
        # 超出上限时清理最旧的快照目录
        if len(entries) > MAX_CHECKPOINTS:
            drop = entries[MAX_CHECKPOINTS:]
            entries = entries[:MAX_CHECKPOINTS]
            for item in drop:
                cid = item.get('id')
                if cid:
                    shutil.rmtree(self.root / cid, ignore_errors=True)
        atomic_write(self.index_path, json.dumps(entries, ensure_ascii=False, indent=2) + '\n', True)

    def record_file_change(
        self,
        *,
        run_id,
        role_id,
        workspace_root,
        target_path,
        before_exists,
        before_bytes,
        after_text,
        summary='',
        after_exists=None,
        after_bytes=None,
        require_snapshot=False,
    ):
        """记录单次工作区文件写入/编辑/删除的前后快照与哈希，自动合并归档到该 run_id 的检查点。"""
        ws_root = Path(workspace_root).resolve()
        target = Path(target_path).resolve()
        if not target.is_relative_to(ws_root):
            raise ValueError('检查点路径越界，已拒绝记录。')
        rel = str(target.relative_to(ws_root)).replace('\\', '/')
        if require_snapshot and before_exists:
            if before_bytes is None or len(before_bytes) > MAX_SNAPSHOT_BYTES:
                sz = len(before_bytes) if before_bytes is not None else 0
                raise ValueError(
                    f'文件 {rel} 体积（{sz:,} 字节）超过自动回滚快照上限（{MAX_SNAPSHOT_BYTES:,} 字节），已拒绝执行高风险删除。'
                )

        # 确定变更后的磁盘状态与内容哈希，用于回滚前检测用户后续手改冲突
        if after_exists is None:
            after_exists = target.is_file()
        else:
            after_exists = bool(after_exists)
        if after_exists and after_bytes is None:
            try:
                after_bytes = target.read_bytes()
            except OSError:
                after_bytes = (after_text or '').encode('utf-8')
        elif not after_exists:
            after_bytes = None
        after_sha = _sha256_bytes(after_bytes) if after_exists and after_bytes is not None else ''
        before_sha = _sha256_bytes(before_bytes) if before_exists and before_bytes is not None else ''

        if before_exists and before_bytes is not None and len(before_bytes) > MAX_DIFF_BYTES:
            diff_text = f'（原文件体积 {len(before_bytes):,} 字节，已跳过逐行 Diff 计算，原件已完整归档支持回滚）'
            added, removed = 0, 0
        else:
            before_text = _safe_decode(before_bytes) if before_exists else ''
            diff_text, added, removed = build_unified_diff(rel, before_text, after_text or '')

        with self.lock:
            entries = self._load_index()
            cp = next((e for e in entries if e.get('run_id') == run_id and not e.get('rolled_back')), None)
            if cp is None:
                cp_id = f'cp_{uuid4().hex[:10]}'
                cp = {
                    'id': cp_id,
                    'run_id': str(run_id or ''),
                    'role_id': str(role_id or ''),
                    'workspace': str(ws_root),
                    'created': _now_iso(),
                    'updated': _now_iso(),
                    'rolled_back': False,
                    'rolled_back_at': '',
                    'files': [],
                }
                entries.insert(0, cp)
            else:
                cp['updated'] = _now_iso()

            cp_dir = self.root / cp['id']
            cp_dir.mkdir(parents=True, exist_ok=True)

            # 同一个 run 内多次改同一文件时，保留「本轮开始前」的原始快照，保证一键撤销能回到整轮前的干净状态
            existing_file = next((f for f in cp['files'] if f.get('rel_path') == rel), None)
            snapshot_saved = not before_exists
            if existing_file is None:
                snap_name = f'{len(cp["files"]):03d}_{uuid4().hex[:6]}.bak'
                snap_saved = False
                if before_exists and before_bytes is not None and len(before_bytes) <= MAX_SNAPSHOT_BYTES:
                    snap_file = cp_dir / snap_name
                    tmp_snap = cp_dir / f'.{snap_name}.tmp'
                    try:
                        tmp_snap.write_bytes(before_bytes)
                        os.replace(tmp_snap, snap_file)
                    finally:
                        tmp_snap.unlink(missing_ok=True)
                    # 落盘后校验文件存在且大小与原件完全一致
                    if snap_file.is_file() and snap_file.stat().st_size == len(before_bytes):
                        snap_saved = True
                file_rec = {
                    'rel_path': rel,
                    'existed_before': bool(before_exists),
                    'snapshot_file': snap_name if snap_saved else '',
                    'before_sha256': before_sha,
                    'before_size': len(before_bytes) if (before_exists and before_bytes is not None) else 0,
                    'after_exists': after_exists,
                    'after_sha256': after_sha,
                    'added': added,
                    'removed': removed,
                    'diff': diff_text,
                    'summary': summary[:160],
                }
                cp['files'].append(file_rec)
                snapshot_saved = (not before_exists) or snap_saved
            else:
                # 重新计算相对本轮最原始快照的累计 Diff，并刷新最新 after_exists / after_sha256
                orig_bytes = None
                if existing_file.get('existed_before') and existing_file.get('snapshot_file'):
                    snap_p = cp_dir / existing_file['snapshot_file']
                    if snap_p.is_file():
                        orig_bytes = snap_p.read_bytes()
                if orig_bytes is not None and len(orig_bytes) > MAX_DIFF_BYTES:
                    diff_text = f'（原文件体积 {len(orig_bytes):,} 字节，已跳过逐行 Diff 计算，原件已完整归档支持回滚）'
                    added, removed = 0, 0
                else:
                    orig_text = _safe_decode(orig_bytes) if orig_bytes is not None else ''
                    diff_text, added, removed = build_unified_diff(rel, orig_text, after_text or '')
                existing_file['after_exists'] = after_exists
                existing_file['after_sha256'] = after_sha
                existing_file['added'] = added
                existing_file['removed'] = removed
                existing_file['diff'] = diff_text
                if summary:
                    existing_file['summary'] = summary[:160]
                snapshot_saved = (not existing_file.get('existed_before')) or bool(existing_file.get('snapshot_file'))

            self._save_index(entries)
            return {
                'checkpoint_id': cp['id'],
                'rel_path': rel,
                'added': added,
                'removed': removed,
                'diff': diff_text,
                'snapshot_saved': snapshot_saved,
            }

    def list_checkpoints(self, run_id='', limit=40):
        entries = self._load_index()
        if run_id:
            entries = [e for e in entries if e.get('run_id') == run_id]
        return entries[:max(1, min(100, int(limit or 40)))]

    def get_checkpoint(self, checkpoint_id):
        return next((e for e in self._load_index() if e.get('id') == checkpoint_id), None)

    def rollback(self, checkpoint_id, *, force=False):
        """一键撤销某个检查点对应的全部文件改动（执行前完整预检快照完整性与用户后续手改冲突，绝不半途损坏）。"""
        with self.lock:
            entries = self._load_index()
            cp = next((e for e in entries if e.get('id') == checkpoint_id), None)
            if not cp:
                raise ValueError('找不到指定的文件回滚检查点。')
            if cp.get('rolled_back'):
                raise ValueError('该检查点已经撤销过，无需重复操作。')
            ws_root = Path(cp['workspace']).resolve()
            if not ws_root.is_dir():
                raise ValueError('原工作目录不存在，无法执行回滚。')
            cp_dir = self.root / cp['id']
            files_list = list(reversed(cp.get('files') or ()))

            # 第一阶段（只读原子预检）：在改动任何磁盘文件前，统一校验越界、原始快照完整性与用户后续手改冲突
            missing_backups = []
            conflicts = []
            plan = []
            for f in files_list:
                rel = f.get('rel_path', '')
                target = (ws_root / rel).resolve()
                if not target.is_relative_to(ws_root):
                    raise ValueError(f'安全拦截：拒绝回滚工作区外路径 {rel}')

                snap_raw = None
                if f.get('existed_before'):
                    snap_name = f.get('snapshot_file', '')
                    snap_path = cp_dir / snap_name if snap_name else None
                    if not snap_path or not snap_path.is_file():
                        missing_backups.append(rel)
                    else:
                        snap_raw = snap_path.read_bytes()
                        exp_before_sha = str(f.get('before_sha256') or '')
                        if exp_before_sha and _sha256_bytes(snap_raw) != exp_before_sha:
                            missing_backups.append(f'{rel}（快照哈希校验失败）')

                if not force and 'after_exists' in f:
                    exp_after_exists = bool(f.get('after_exists'))
                    exp_after_sha = str(f.get('after_sha256') or '')
                    cur_exists = target.is_file()
                    cur_raw = target.read_bytes() if cur_exists else None
                    cur_sha = _sha256_bytes(cur_raw) if cur_raw is not None else ''
                    if cur_exists != exp_after_exists:
                        reason = '文件在 Agent 操作后已被重新创建' if cur_exists else '文件在 Agent 操作后已被手动删除或移动'
                        conflicts.append({'rel_path': rel, 'reason': reason})
                    elif cur_exists and exp_after_sha and cur_sha != exp_after_sha:
                        conflicts.append({'rel_path': rel, 'reason': '文件在 Agent 修改后又被手动编辑，继续回滚将覆盖后续改动'})

                plan.append((f, rel, target, snap_raw))

            if missing_backups:
                raise ValueError(
                    '回滚已中止（未改动任何文件）：以下文件缺少有效的原始快照，无法完整恢复：'
                    + '、'.join(missing_backups)
                )
            if conflicts:
                names = '、'.join(c['rel_path'] for c in conflicts)
                raise RollbackConflictError(
                    conflicts,
                    f'回滚已暂停（未覆盖任何文件）：检测到 {names} 在 Agent 修改后又有新的手工改动。请确认后再选择强制回滚。',
                )

            # 第二阶段：全部预检通过后再统一执行回滚
            restored = []
            deleted = []
            for f, rel, target, snap_raw in plan:
                if f.get('existed_before'):
                    target.parent.mkdir(parents=True, exist_ok=True)
                    tmp_path = target.parent / f'.rollback_{uuid4().hex[:8]}.tmp'
                    try:
                        tmp_path.write_bytes(snap_raw)
                        os.replace(tmp_path, target)
                    finally:
                        tmp_path.unlink(missing_ok=True)
                    restored.append(rel)
                else:
                    if target.is_file():
                        target.unlink()
                        deleted.append(rel)

            cp['rolled_back'] = True
            cp['rolled_back_at'] = _now_iso()
            self._save_index(entries)
            return {
                'ok': True,
                'checkpoint_id': cp['id'],
                'restored': restored,
                'deleted': deleted,
                'summary': f'已撤销 {len(restored)} 个修改文件、删除 {len(deleted)} 个新建文件。',
            }
