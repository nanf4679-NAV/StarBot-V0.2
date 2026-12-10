"""工作区文件修改快照、Unified Diff 生成与一键回滚检查点引擎。"""

from datetime import datetime, timezone
import difflib
import json
import os
from pathlib import Path
import shutil
import threading
from uuid import uuid4

from machine import atomic_write


MAX_SNAPSHOT_BYTES = 512_000
MAX_CHECKPOINTS = 80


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

    def record_file_change(self, *, run_id, role_id, workspace_root, target_path, before_exists, before_bytes, after_text, summary=''):
        """记录单次工作区文件写入/编辑的前后差异，自动合并归档到该 run_id 的检查点。"""
        ws_root = Path(workspace_root).resolve()
        target = Path(target_path).resolve()
        if not target.is_relative_to(ws_root):
            raise ValueError('检查点路径越界，已拒绝记录。')
        rel = str(target.relative_to(ws_root)).replace('\\', '/')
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
            if existing_file is None:
                snap_name = f'{len(cp["files"]):03d}_{uuid4().hex[:6]}.bak'
                snap_saved = False
                if before_exists and before_bytes is not None and len(before_bytes) <= MAX_SNAPSHOT_BYTES:
                    (cp_dir / snap_name).write_bytes(before_bytes)
                    snap_saved = True
                file_rec = {
                    'rel_path': rel,
                    'existed_before': bool(before_exists),
                    'snapshot_file': snap_name if snap_saved else '',
                    'added': added,
                    'removed': removed,
                    'diff': diff_text,
                    'summary': summary[:160],
                }
                cp['files'].append(file_rec)
            else:
                # 重新计算相对本轮最原始快照的累计 Diff
                orig_text = ''
                if existing_file.get('existed_before') and existing_file.get('snapshot_file'):
                    snap_p = cp_dir / existing_file['snapshot_file']
                    if snap_p.is_file():
                        orig_text = _safe_decode(snap_p.read_bytes())
                diff_text, added, removed = build_unified_diff(rel, orig_text, after_text or '')
                existing_file['added'] = added
                existing_file['removed'] = removed
                existing_file['diff'] = diff_text
                if summary:
                    existing_file['summary'] = summary[:160]

            self._save_index(entries)
            return {
                'checkpoint_id': cp['id'],
                'rel_path': rel,
                'added': added,
                'removed': removed,
                'diff': diff_text,
            }

    def list_checkpoints(self, run_id='', limit=40):
        entries = self._load_index()
        if run_id:
            entries = [e for e in entries if e.get('run_id') == run_id]
        return entries[:max(1, min(100, int(limit or 40)))]

    def get_checkpoint(self, checkpoint_id):
        return next((e for e in self._load_index() if e.get('id') == checkpoint_id), None)

    def rollback(self, checkpoint_id):
        """一键撤销某个检查点对应的全部文件改动（恢复原内容或删除新创建文件）。"""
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
            restored = []
            deleted = []
            for f in reversed(cp.get('files') or ()):
                rel = f.get('rel_path', '')
                target = (ws_root / rel).resolve()
                if not target.is_relative_to(ws_root):
                    raise ValueError(f'安全拦截：拒绝回滚工作区外路径 {rel}')
                if f.get('existed_before'):
                    snap_name = f.get('snapshot_file', '')
                    snap_path = cp_dir / snap_name if snap_name else None
                    if not snap_path or not snap_path.is_file():
                        raise ValueError(f'缺少 {rel} 的原始快照（可能超出 512KB 快照上限），无法自动回滚。')
                    target.parent.mkdir(parents=True, exist_ok=True)
                    raw = snap_path.read_bytes()
                    tmp_path = target.parent / f'.rollback_{uuid4().hex[:8]}.tmp'
                    try:
                        tmp_path.write_bytes(raw)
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
