"""本地智能体会话扫描与增量导入引擎（只读扫描 Codex / Claude Code / DeepSeek Harness / Antigravity）。

设计要点：
1. 全程只读外部存储，绝不修改原客户端文件，绝不读取或暴露任何认证凭据。
2. 支持异步并发扫描四家存储并实时汇报各家扫描计数，UI 可逐项实时刷新。
3. 导入采用确定性会话 ID（imp_<source>_<hash>），重复导入同一外部会话时自动增量追加新回合（已导入会话顺带刷新）。
4. 完整支持 DeepSeek Harness 多帧 Zstandard 压缩的 `.jsonl.zstd`（优先使用 Python zstandard，其次使用 Node 22+ 内置 zlib.zstdDecompressSync 批处理）。
"""

from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from hashlib import sha1
import json
import os
from pathlib import Path
import re
import shutil
import sqlite3
import subprocess
import threading
import time
from uuid import uuid4

from machine import atomic_write


SESSION_SOURCES = (
    {'id': 'codex', 'name': 'Codex', 'color': '#E2E8F0'},
    {'id': 'claude_code', 'name': 'Claude Code', 'color': '#F97316'},
    {'id': 'deepseek', 'name': 'DeepSeek', 'color': '#60A5FA'},
    {'id': 'antigravity', 'name': 'Antigravity', 'color': '#A78BFA'},
)
_SOURCE_IDS = {s['id'] for s in SESSION_SOURCES}

_NOISE_PREFIXES = (
    '<environment_context>',
    '<permissions instructions>',
    '<collaboration_mode>',
    '<turn_aborted>',
    '# agents.md',
    '<instructions>',
    '<local-command-caveat>',
    '<command-name>',
    '<system-reminder>',
    '<context_summary>',
)

_ZSTD_MAGIC = b'\x28\xb5\x2f\xfd'


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat(timespec='seconds')


def _ts_to_iso(val, fallback_mtime: float = 0.0) -> str:
    if isinstance(val, (int, float)) and val > 0:
        sec = val / 1000.0 if val > 1e12 else float(val)
        try:
            return datetime.fromtimestamp(sec, tz=timezone.utc).isoformat(timespec='seconds')
        except (OSError, OverflowError, ValueError):
            pass
    if isinstance(val, str) and val.strip():
        s = val.strip()
        if s.endswith('Z'):
            return s[:-1] + '+00:00'
        return s[:32]
    if fallback_mtime > 0:
        try:
            return datetime.fromtimestamp(fallback_mtime, tz=timezone.utc).isoformat(timespec='seconds')
        except (OSError, OverflowError, ValueError):
            pass
    return _now_iso()


def _clean_user_text(raw: str) -> str:
    if not isinstance(raw, str):
        return ''
    text = raw.strip()
    if not text:
        return ''
    # 剥离 Antigravity 的 <USER_REQUEST> 包装层
    m = re.search(r'<USER_REQUEST>\s*(.*?)\s*</USER_REQUEST>', text, re.DOTALL)
    if m:
        text = m.group(1).strip()
    # 移除尾部附带元数据块
    text = re.sub(r'\n*<ADDITIONAL_METADATA>.*?</ADDITIONAL_METADATA>\s*$', '', text, flags=re.DOTALL).strip()
    low = text.lower()
    if any(low.startswith(prefix) for prefix in _NOISE_PREFIXES):
        return ''
    if low.startswith('[system_message]') or low.startswith('the following is a <system_message>'):
        return ''
    return text


def _extract_content_text(content, *, include_thinking: bool = False) -> tuple[str, str]:
    """统一抽取字符串或 content-block 列表中的正文与思考文本。"""
    if isinstance(content, str):
        return content.strip(), ''
    if not isinstance(content, list):
        return '', ''
    texts = []
    thoughts = []
    for item in content:
        if isinstance(item, str):
            if item.strip():
                texts.append(item.strip())
            continue
        if not isinstance(item, dict):
            continue
        itype = str(item.get('type') or '').lower()
        if itype in ('text', 'input_text', 'output_text'):
            t = item.get('text')
            if isinstance(t, str) and t.strip():
                texts.append(t.strip())
        elif itype == 'thinking' and include_thinking:
            th = item.get('thinking') or item.get('text')
            if isinstance(th, str) and th.strip():
                thoughts.append(th.strip())
    return '\n'.join(texts).strip(), '\n'.join(thoughts).strip()


def _pair_messages_to_turns(messages: list[dict]) -> list[dict]:
    """将按时间排序的 user/assistant 消息流规整为 (prompt, reply, thinking, created, model) 回合列表。"""
    turns: list[dict] = []
    cur_user = ''
    cur_created = ''
    cur_replies: list[str] = []
    cur_thoughts: list[str] = []
    cur_model = ''

    def flush():
        nonlocal cur_user, cur_created, cur_replies, cur_thoughts, cur_model
        if cur_user or cur_replies:
            prompt = cur_user or '（续接上文）'
            reply = '\n\n'.join(r for r in cur_replies if r).strip()
            thinking = '\n\n'.join(t for t in cur_thoughts if t).strip()
            if prompt.strip() and (reply or cur_user):
                turns.append({
                    'prompt': prompt[:16000],
                    'reply': (reply or '（该回合无文本输出）')[:32000],
                    'thinking': thinking[:16000],
                    'created': cur_created or _now_iso(),
                    'model': cur_model[:120],
                })
        cur_user = ''
        cur_created = ''
        cur_replies = []
        cur_thoughts = []
        cur_model = ''

    for m in messages:
        role = m.get('role')
        text = str(m.get('text') or '').strip()
        thought = str(m.get('thinking') or '').strip()
        ts = str(m.get('ts') or '')
        mdl = str(m.get('model') or '')
        if role == 'user':
            if not text:
                continue
            if cur_user and cur_replies:
                flush()
                cur_user = text
                cur_created = ts
            elif cur_user and not cur_replies:
                cur_user = cur_user + '\n\n' + text
            else:
                cur_user = text
                cur_created = ts
        elif role == 'assistant':
            if mdl:
                cur_model = mdl
            if thought:
                cur_thoughts.append(thought)
            if text:
                cur_replies.append(text)
            if not cur_created and ts:
                cur_created = ts
    flush()
    return turns


def _make_session_title(explicit_title: str, turns: list[dict], fallback: str) -> str:
    title = re.sub(r'\s+', ' ', str(explicit_title or '')).strip()
    if not title and turns:
        title = re.sub(r'\s+', ' ', str(turns[0].get('prompt') or '')).strip()
    title = title or fallback
    return title[:44] + ('…' if len(title) > 44 else '')


def _make_starbot_session_id(source: str, external_id: str) -> str:
    digest = sha1(f'{source}:{external_id}'.encode('utf-8')).hexdigest()[:10]
    return f'imp_{source}_{digest}'


# ---------------------------------------------------------------------------
# 1. Codex 本地会话解析器（~/.codex/sessions & archived_sessions）
# ---------------------------------------------------------------------------

def _parse_codex_file(path: Path) -> dict | None:
    try:
        st = path.stat()
    except OSError:
        return None
    session_id = path.stem
    cwd = ''
    model = ''
    msgs: list[dict] = []
    try:
        with path.open('r', encoding='utf-8', errors='replace') as fh:
            for raw in fh:
                line = raw.strip()
                if not line:
                    continue
                try:
                    obj = json.loads(line)
                except ValueError:
                    continue
                if not isinstance(obj, dict):
                    continue
                t = obj.get('type')
                pl = obj.get('payload')
                ts = _ts_to_iso(obj.get('timestamp'), st.st_mtime)
                if not isinstance(pl, dict):
                    continue
                if t == 'session_meta':
                    if pl.get('id'):
                        session_id = str(pl['id'])
                    if pl.get('cwd'):
                        cwd = str(pl['cwd'])
                elif t == 'turn_context':
                    if pl.get('model'):
                        model = str(pl['model'])
                    if not cwd and pl.get('cwd'):
                        cwd = str(pl['cwd'])
                elif t == 'response_item' and pl.get('type') == 'message':
                    role = str(pl.get('role') or '').lower()
                    if role not in ('user', 'assistant'):
                        continue
                    txt, th = _extract_content_text(pl.get('content'), include_thinking=True)
                    if role == 'user':
                        txt = _clean_user_text(txt)
                    if txt or th:
                        msgs.append({'role': role, 'text': txt, 'thinking': th, 'ts': ts, 'model': model})
    except OSError:
        return None

    turns = _pair_messages_to_turns(msgs)
    if not turns:
        return None
    title = _make_session_title('', turns, path.stem)
    return {
        'source': 'codex',
        'source_name': 'Codex',
        'external_id': session_id,
        'title': title,
        'preview': (turns[-1]['prompt'] or turns[0]['prompt'])[:120],
        'workspace': Path(cwd).name if cwd else '',
        'model': model or turns[-1].get('model', ''),
        'turn_count': len(turns),
        'updated': _ts_to_iso(turns[-1].get('created'), st.st_mtime),
        'mtime': st.st_mtime,
        'path': str(path),
        'turns': turns,
    }


def _scan_codex(home: Path, limit: int, on_count) -> list[dict]:
    files = []
    for sub in ('sessions', 'archived_sessions'):
        d = home / '.codex' / sub
        if d.is_dir():
            for p in d.rglob('*.jsonl'):
                if p.is_file():
                    try:
                        files.append((p.stat().st_mtime, p))
                    except OSError:
                        pass
    files.sort(key=lambda x: x[0], reverse=True)
    out = []
    seen_ids = set()
    for _, p in files[:max(limit * 2, 100)]:
        item = _parse_codex_file(p)
        if not item or item['external_id'] in seen_ids:
            continue
        seen_ids.add(item['external_id'])
        out.append(item)
        on_count(len(out))
        if len(out) >= limit:
            break
    on_count(len(out))
    return out


# ---------------------------------------------------------------------------
# 2. Claude Code 本地会话解析器（~/.claude/projects/**/*.jsonl）
# ---------------------------------------------------------------------------

def _parse_claude_code_file(path: Path) -> dict | None:
    try:
        st = path.stat()
    except OSError:
        return None
    session_id = path.stem
    cwd = ''
    model = ''
    last_prompt = ''
    msgs: list[dict] = []
    try:
        with path.open('r', encoding='utf-8', errors='replace') as fh:
            for raw in fh:
                line = raw.strip()
                if not line:
                    continue
                try:
                    obj = json.loads(line)
                except ValueError:
                    continue
                if not isinstance(obj, dict):
                    continue
                if obj.get('isSidechain') is True:
                    continue
                if obj.get('sessionId'):
                    session_id = str(obj['sessionId'])
                if not cwd and obj.get('cwd'):
                    cwd = str(obj['cwd'])
                t = str(obj.get('type') or '').lower()
                ts = _ts_to_iso(obj.get('timestamp'), st.st_mtime)
                if t == 'last-prompt' and isinstance(obj.get('lastPrompt'), str):
                    last_prompt = obj['lastPrompt'].strip()
                elif t == 'user':
                    if obj.get('isMeta') is True:
                        continue
                    msg = obj.get('message')
                    content = msg.get('content') if isinstance(msg, dict) else obj.get('content')
                    txt, _ = _extract_content_text(content, include_thinking=False)
                    txt = _clean_user_text(txt)
                    if txt:
                        msgs.append({'role': 'user', 'text': txt, 'thinking': '', 'ts': ts, 'model': ''})
                elif t == 'assistant':
                    msg = obj.get('message')
                    if isinstance(msg, dict):
                        if msg.get('model'):
                            model = str(msg['model'])
                        txt, th = _extract_content_text(msg.get('content'), include_thinking=True)
                        if txt or th:
                            msgs.append({'role': 'assistant', 'text': txt, 'thinking': th, 'ts': ts, 'model': model})
    except OSError:
        return None

    turns = _pair_messages_to_turns(msgs)
    if not turns:
        return None
    title = _make_session_title('', turns, last_prompt or path.stem)
    return {
        'source': 'claude_code',
        'source_name': 'Claude Code',
        'external_id': session_id,
        'title': title,
        'preview': (last_prompt or turns[-1]['prompt'])[:120],
        'workspace': Path(cwd).name if cwd else path.parent.name,
        'model': model or turns[-1].get('model', ''),
        'turn_count': len(turns),
        'updated': _ts_to_iso(turns[-1].get('created'), st.st_mtime),
        'mtime': st.st_mtime,
        'path': str(path),
        'turns': turns,
    }


def _scan_claude_code(home: Path, limit: int, on_count) -> list[dict]:
    proj_dir = home / '.claude' / 'projects'
    files = []
    if proj_dir.is_dir():
        for p in proj_dir.rglob('*.jsonl'):
            if p.is_file() and 'subagents' not in p.parts:
                try:
                    files.append((p.stat().st_mtime, p))
                except OSError:
                    pass
    files.sort(key=lambda x: x[0], reverse=True)
    out = []
    seen_ids = set()
    for _, p in files[:max(limit * 2, 100)]:
        item = _parse_claude_code_file(p)
        if not item or item['external_id'] in seen_ids:
            continue
        seen_ids.add(item['external_id'])
        out.append(item)
        on_count(len(out))
        if len(out) >= limit:
            break
    on_count(len(out))
    return out


# ---------------------------------------------------------------------------
# 3. DeepSeek Harness 本地会话解析器（~/.dsh/sessions/**/*.jsonl[.zstd]）
# ---------------------------------------------------------------------------

def _decompress_zstd_frames(path: Path) -> str:
    """解压多帧串联的 .jsonl.zstd（兼容 Python zstandard 与 Node 22+ 内置 zlib）。"""
    try:
        import zstandard as zstd  # type: ignore
        raw = path.read_bytes()
        dctx = zstd.ZstdDecompressor()
        chunks = []
        pos = 0
        while pos < len(raw):
            nxt = raw.find(_ZSTD_MAGIC, pos + 4)
            frame = raw[pos:] if nxt == -1 else raw[pos:nxt]
            try:
                chunks.append(dctx.decompress(frame, max_output_size=32 * 1024 * 1024).decode('utf-8', errors='replace'))
            except Exception:
                pass
            if nxt == -1:
                break
            pos = nxt
        return ''.join(chunks)
    except ImportError:
        pass

    node = shutil.which('node')
    if not node:
        return ''
    js = (
        'const fs=require("fs"),z=require("zlib");'
        'if(!z.zstdDecompressSync)process.exit(0);'
        'const buf=fs.readFileSync(process.argv[1]);'
        'const M=Buffer.from([0x28,0xb5,0x2f,0xfd]);'
        'let pos=0;'
        'while(pos<buf.length){'
        'const nxt=buf.indexOf(M,pos+4);'
        'const chunk=nxt===-1?buf.subarray(pos):buf.subarray(pos,nxt);'
        'try{process.stdout.write(z.zstdDecompressSync(chunk).toString("utf8"));}catch{}'
        'if(nxt===-1)break;pos=nxt;}'
    )
    flags = getattr(subprocess, 'CREATE_NO_WINDOW', 0) if os.name == 'nt' else 0
    try:
        cp = subprocess.run(
            [node, '-e', js, str(path)],
            capture_output=True, text=True, encoding='utf-8', errors='replace',
            timeout=20, creationflags=flags,
        )
        return cp.stdout if cp.returncode == 0 else ''
    except (OSError, subprocess.TimeoutExpired):
        return ''


def _parse_dsh_text(text: str, path: Path, mtime: float) -> dict | None:
    session_id = path.parent.name if path.stem.startswith('session') else path.stem
    cwd = ''
    title = ''
    model = ''
    msgs: list[dict] = []
    for raw in text.splitlines():
        line = raw.strip()
        if not line:
            continue
        try:
            obj = json.loads(line)
        except ValueError:
            continue
        if not isinstance(obj, dict):
            continue
        t = str(obj.get('type') or '').lower()
        data = obj.get('data') if isinstance(obj.get('data'), dict) else {}
        ts = _ts_to_iso(obj.get('time') or obj.get('createdAt'), mtime)
        if t == 'session':
            if obj.get('parentSession') or (isinstance(obj.get('delegationDepth'), int) and obj['delegationDepth'] > 0):
                return None
            if obj.get('id'):
                session_id = str(obj['id'])
            if obj.get('cwd'):
                cwd = str(obj['cwd'])
        elif t == 'session/title':
            if isinstance(data.get('title'), str) and data['title'].strip():
                title = data['title'].strip()
        elif t in ('request/context', 'model/selection'):
            if isinstance(data.get('model'), str) and data['model'].strip():
                model = data['model'].strip()
        elif t == 'user/message':
            txt, _ = _extract_content_text(data.get('content'), include_thinking=False)
            txt = _clean_user_text(txt)
            if txt:
                msgs.append({'role': 'user', 'text': txt, 'thinking': '', 'ts': ts, 'model': ''})
        elif t == 'assistant/message':
            msg = data.get('message')
            content = msg.get('content') if isinstance(msg, dict) else data.get('content')
            txt, th = _extract_content_text(content, include_thinking=True)
            if isinstance(msg, dict) and isinstance(msg.get('reasoning_content'), str) and msg['reasoning_content'].strip():
                th = (th + '\n' + msg['reasoning_content'].strip()).strip()
            if txt or th:
                msgs.append({'role': 'assistant', 'text': txt, 'thinking': th, 'ts': ts, 'model': model})
        elif t in ('user', 'assistant'):
            # 兼容普通 JSONL 简化测试格式
            content = obj.get('content') or (obj.get('message') or {}).get('content')
            txt, th = _extract_content_text(content, include_thinking=(t == 'assistant'))
            if t == 'user':
                txt = _clean_user_text(txt)
            if txt or th:
                msgs.append({'role': t, 'text': txt, 'thinking': th, 'ts': ts, 'model': model})

    turns = _pair_messages_to_turns(msgs)
    if not turns:
        return None
    final_title = _make_session_title(title, turns, session_id)
    return {
        'source': 'deepseek',
        'source_name': 'DeepSeek',
        'external_id': session_id,
        'title': final_title,
        'preview': turns[-1]['prompt'][:120],
        'workspace': Path(cwd).name if cwd else '',
        'model': model or turns[-1].get('model', ''),
        'turn_count': len(turns),
        'updated': _ts_to_iso(turns[-1].get('created'), mtime),
        'mtime': mtime,
        'path': str(path),
        'turns': turns,
    }


def _parse_dsh_file(path: Path) -> dict | None:
    try:
        st = path.stat()
    except OSError:
        return None
    if path.name.endswith('.jsonl.zstd'):
        raw_text = _decompress_zstd_frames(path)
    else:
        try:
            raw_text = path.read_text(encoding='utf-8', errors='replace')
        except OSError:
            return None
    if not raw_text:
        return None
    return _parse_dsh_text(raw_text, path, st.st_mtime)


def _batch_scan_dsh_zstd_with_node(paths: list[Path]) -> list[dict]:
    """用单次 Node 批处理扫描大量 .jsonl.zstd 元信息，比逐个拉起进程快 30 倍。"""
    node = shutil.which('node')
    if not node or not paths:
        return []
    js = r"""
const fs = require('fs'), path = require('path'), z = require('zlib');
if (!z.zstdDecompressSync) { process.stdout.write('[]'); process.exit(0); }
const MAGIC = Buffer.from([0x28, 0xb5, 0x2f, 0xfd]);
const files = JSON.parse(fs.readFileSync(0, 'utf8'));
const results = [];
function extractText(c) {
  if (typeof c === 'string') return c.trim();
  if (!Array.isArray(c)) return '';
  return c.map(x => (typeof x === 'string' ? x : (x && typeof x.text === 'string' && (!x.type || x.type === 'text' || x.type === 'input_text' || x.type === 'output_text') ? x.text : ''))).filter(Boolean).join('\n').trim();
}
for (const fp of files) {
  try {
    const st = fs.statSync(fp);
    const buf = fs.readFileSync(fp);
    let pos = 0, text = '';
    while (pos < buf.length) {
      const nxt = buf.indexOf(MAGIC, pos + 4);
      const chunk = nxt === -1 ? buf.subarray(pos) : buf.subarray(pos, nxt);
      try { text += z.zstdDecompressSync(chunk).toString('utf8'); } catch {}
      if (nxt === -1) break;
      pos = nxt;
    }
    let sid = path.basename(path.dirname(fp)), cwd = '', title = '', model = '', skip = false;
    let userCount = 0, firstUser = '', lastUser = '', lastTime = '';
    for (const raw of text.split(/\r?\n/)) {
      const line = raw.trim();
      if (!line) continue;
      let o;
      try { o = JSON.parse(line); } catch { continue; }
      const t = String(o.type || '').toLowerCase();
      const d = (o.data && typeof o.data === 'object') ? o.data : {};
      if (t === 'session') {
        if (o.parentSession || (typeof o.delegationDepth === 'number' && o.delegationDepth > 0)) { skip = true; break; }
        if (o.id) sid = String(o.id);
        if (o.cwd) cwd = String(o.cwd);
      } else if (t === 'session/title' && typeof d.title === 'string' && d.title.trim()) {
        title = d.title.trim();
      } else if ((t === 'request/context' || t === 'model/selection') && typeof d.model === 'string' && d.model.trim()) {
        model = d.model.trim();
      } else if (t === 'user/message') {
        const ut = extractText(d.content);
        if (ut) {
          userCount++;
          if (!firstUser) firstUser = ut;
          lastUser = ut;
          if (o.time) lastTime = String(o.time);
        }
      }
    }
    if (skip || userCount === 0) continue;
    results.push({
      path: fp, external_id: sid, cwd, title: title || firstUser.slice(0, 44),
      preview: (lastUser || firstUser).slice(0, 120), model, turn_count: userCount,
      mtime: st.mtimeMs / 1000, updated_raw: lastTime,
    });
  } catch {}
}
process.stdout.write(JSON.stringify(results));
"""
    flags = getattr(subprocess, 'CREATE_NO_WINDOW', 0) if os.name == 'nt' else 0
    try:
        cp = subprocess.run(
            [node, '-e', js],
            input=json.dumps([str(p) for p in paths], ensure_ascii=False),
            capture_output=True, text=True, encoding='utf-8', errors='replace',
            timeout=25, creationflags=flags,
        )
        if cp.returncode == 0 and cp.stdout.strip():
            data = json.loads(cp.stdout)
            return data if isinstance(data, list) else []
    except (OSError, ValueError, subprocess.TimeoutExpired):
        pass
    return []


def _scan_deepseek(home: Path, limit: int, on_count) -> list[dict]:
    dsh_dir = home / '.dsh' / 'sessions'
    if not dsh_dir.is_dir():
        on_count(0)
        return []
    plain_files = []
    zstd_files = []
    for p in dsh_dir.rglob('*'):
        if not p.is_file():
            continue
        if p.name.endswith('.jsonl'):
            try:
                plain_files.append((p.stat().st_mtime, p))
            except OSError:
                pass
        elif p.name.endswith('.jsonl.zstd'):
            try:
                zstd_files.append((p.stat().st_mtime, p))
            except OSError:
                pass

    plain_files.sort(key=lambda x: x[0], reverse=True)
    zstd_files.sort(key=lambda x: x[0], reverse=True)
    out = []
    seen_ids = set()

    for _, p in plain_files[:limit]:
        item = _parse_dsh_file(p)
        if item and item['external_id'] not in seen_ids:
            seen_ids.add(item['external_id'])
            out.append(item)
            on_count(len(out))

    # 批量快速扫最新 zstd 会话（仅取元信息；真正勾选导入时再全量解压单文件）
    batch_candidates = [p for _, p in zstd_files[:max(limit * 2, 120)]]
    batch_rows = _batch_scan_dsh_zstd_with_node(batch_candidates)
    for row in batch_rows:
        eid = str(row.get('external_id') or '')
        if not eid or eid in seen_ids:
            continue
        seen_ids.add(eid)
        cwd = str(row.get('cwd') or '')
        mtime = float(row.get('mtime') or 0.0)
        raw_title = re.sub(r'\s+', ' ', str(row.get('title') or '')).strip()
        title = raw_title[:44] + ('…' if len(raw_title) > 44 else '')
        out.append({
            'source': 'deepseek',
            'source_name': 'DeepSeek',
            'external_id': eid,
            'title': title or eid,
            'preview': str(row.get('preview') or '')[:120],
            'workspace': Path(cwd).name if cwd else '',
            'model': str(row.get('model') or ''),
            'turn_count': int(row.get('turn_count') or 1),
            'updated': _ts_to_iso(row.get('updated_raw'), mtime),
            'mtime': mtime,
            'path': str(row.get('path') or ''),
            'turns': None,  # 延迟全量解压，导入选中项时按需解析
        })
        on_count(len(out))
        if len(out) >= limit:
            break

    out.sort(key=lambda x: x.get('mtime', 0.0), reverse=True)
    out = out[:limit]
    on_count(len(out))
    return out


# ---------------------------------------------------------------------------
# 4. Antigravity 本地会话解析器（~/.gemini/antigravity/brain + summaries db）
# ---------------------------------------------------------------------------

def _load_agy_summaries(home: Path) -> dict[str, dict]:
    db_path = home / '.gemini' / 'antigravity' / 'conversation_summaries.db'
    if not db_path.is_file():
        return {}
    out: dict[str, dict] = {}
    try:
        uri = f'file:{db_path.as_posix()}?mode=ro'
        con = sqlite3.connect(uri, uri=True, timeout=2.0)
        try:
            rows = con.execute(
                'SELECT conversation_id, title, preview, last_modified_time, workspace_uris, parent_conversation_id, nesting_depth '
                'FROM conversation_summaries'
            ).fetchall()
            for r in rows:
                out[str(r[0])] = {
                    'title': str(r[1] or ''),
                    'preview': str(r[2] or ''),
                    'updated': str(r[3] or ''),
                    'workspace_uris': str(r[4] or ''),
                    'parent_id': str(r[5] or ''),
                    'nesting_depth': int(r[6] or 0),
                }
        finally:
            con.close()
    except sqlite3.Error:
        pass
    return out


def _parse_antigravity_file(path: Path, summary: dict | None = None) -> dict | None:
    try:
        st = path.stat()
    except OSError:
        return None
    conv_id = path.parents[2].name if len(path.parents) >= 3 else path.stem
    if summary and (summary.get('parent_id') or summary.get('nesting_depth', 0) > 0):
        return None
    msgs: list[dict] = []
    model = ''
    try:
        with path.open('r', encoding='utf-8', errors='replace') as fh:
            for raw in fh:
                line = raw.strip()
                if not line:
                    continue
                try:
                    obj = json.loads(line)
                except ValueError:
                    continue
                if not isinstance(obj, dict):
                    continue
                t = str(obj.get('type') or '').upper()
                ts = _ts_to_iso(obj.get('created_at'), st.st_mtime)
                if t == 'USER_INPUT':
                    txt = _clean_user_text(str(obj.get('content') or ''))
                    if txt:
                        msgs.append({'role': 'user', 'text': txt, 'thinking': '', 'ts': ts, 'model': ''})
                elif t == 'PLANNER_RESPONSE':
                    if isinstance(obj.get('model'), str) and obj['model']:
                        model = obj['model']
                    txt = str(obj.get('content') or '').strip()
                    th = str(obj.get('thinking') or '').strip()
                    if txt or th:
                        msgs.append({'role': 'assistant', 'text': txt, 'thinking': th, 'ts': ts, 'model': model})
    except OSError:
        return None

    turns = _pair_messages_to_turns(msgs)
    if not turns:
        return None
    exp_title = (summary or {}).get('title', '')
    title = _make_session_title(exp_title, turns, conv_id[:12])
    return {
        'source': 'antigravity',
        'source_name': 'Antigravity',
        'external_id': conv_id,
        'title': title,
        'preview': ((summary or {}).get('preview') or turns[-1]['prompt'])[:120],
        'workspace': '',
        'model': model or turns[-1].get('model', ''),
        'turn_count': len(turns),
        'updated': _ts_to_iso((summary or {}).get('updated') or turns[-1].get('created'), st.st_mtime),
        'mtime': st.st_mtime,
        'path': str(path),
        'turns': turns,
    }


def _scan_antigravity(home: Path, limit: int, on_count) -> list[dict]:
    brain_dir = home / '.gemini' / 'antigravity' / 'brain'
    if not brain_dir.is_dir():
        on_count(0)
        return []
    summaries = _load_agy_summaries(home)
    files = []
    for p in brain_dir.glob('*/.system_generated/logs/transcript.jsonl'):
        if p.is_file():
            conv_id = p.parents[2].name
            sm = summaries.get(conv_id)
            if sm and (sm.get('parent_id') or sm.get('nesting_depth', 0) > 0):
                continue
            try:
                files.append((p.stat().st_mtime, p, sm))
            except OSError:
                pass
    files.sort(key=lambda x: x[0], reverse=True)
    out = []
    for _, p, sm in files[:max(limit * 2, 100)]:
        item = _parse_antigravity_file(p, sm)
        if not item:
            continue
        out.append(item)
        on_count(len(out))
        if len(out) >= limit:
            break
    on_count(len(out))
    return out


# ---------------------------------------------------------------------------
# 5. 统一扫描任务管理与增量导入器
# ---------------------------------------------------------------------------

class LocalSessionImportManager:
    """线程安全的异步扫描任务管理 + 增量导入注册表。"""

    def __init__(self, data_dir, *, home_dir=None):
        self.data_dir = Path(data_dir)
        self.home_dir = Path(home_dir) if home_dir is not None else Path.home()
        self.manifest_path = self.data_dir / 'imported-sessions.json'
        self.lock = threading.Lock()
        self._jobs: dict[str, dict] = {}

    def _load_manifest(self) -> dict:
        if not self.manifest_path.is_file():
            return {}
        try:
            obj = json.loads(self.manifest_path.read_text(encoding='utf-8-sig'))
            return obj if isinstance(obj, dict) else {}
        except (OSError, ValueError):
            return {}

    def _save_manifest(self, data: dict):
        self.manifest_path.parent.mkdir(parents=True, exist_ok=True)
        atomic_write(self.manifest_path, json.dumps(data, ensure_ascii=False, indent=2) + '\n', True)

    def _public_item(self, raw: dict, manifest: dict) -> dict:
        key = f'{raw["source"]}:{raw["external_id"]}'
        prev = manifest.get(key) if isinstance(manifest.get(key), dict) else None
        prev_turns = int(prev.get('turn_count') or 0) if prev else 0
        cur_turns = int(raw.get('turn_count') or 0)
        return {
            'key': key,
            'source': raw['source'],
            'source_name': raw['source_name'],
            'external_id': raw['external_id'],
            'title': raw['title'],
            'preview': raw.get('preview', ''),
            'workspace': raw.get('workspace', ''),
            'model': raw.get('model', ''),
            'turn_count': cur_turns,
            'updated': raw.get('updated', ''),
            'mtime': raw.get('mtime', 0.0),
            'already_imported': prev is not None,
            'imported_turns': prev_turns,
            'has_updates': (prev is not None and cur_turns > prev_turns),
            'target_room': prev.get('room', '') if prev else '',
            'target_session': prev.get('session_id', '') if prev else '',
        }

    def start_scan(self, *, limit_per_source: int = 60, sync: bool = False) -> dict:
        job_id = uuid4().hex[:12]
        job = {
            'job_id': job_id,
            'status': 'scanning',
            'started_at': time.time(),
            'progress': {s['id']: {'count': 0, 'done': False} for s in SESSION_SOURCES},
            'items_by_key': {},
            'public_items': [],
            'error': '',
        }
        with self.lock:
            # 仅保留最近 4 次扫描任务，防止内存累积
            if len(self._jobs) >= 4:
                oldest = sorted(self._jobs.items(), key=lambda kv: kv[1]['started_at'])[0][0]
                self._jobs.pop(oldest, None)
            self._jobs[job_id] = job

        def _run():
            try:
                scanners = {
                    'codex': _scan_codex,
                    'claude_code': _scan_claude_code,
                    'deepseek': _scan_deepseek,
                    'antigravity': _scan_antigravity,
                }
                all_raw: list[dict] = []

                def _one(src_id: str, fn):
                    def _on_cnt(n: int):
                        with self.lock:
                            job['progress'][src_id]['count'] = n
                    found = fn(self.home_dir, limit_per_source, _on_cnt)
                    with self.lock:
                        job['progress'][src_id]['count'] = len(found)
                        job['progress'][src_id]['done'] = True
                    return found

                with ThreadPoolExecutor(max_workers=4, thread_name_prefix='sess-scan') as pool:
                    futs = [pool.submit(_one, sid, fn) for sid, fn in scanners.items()]
                    for fut in futs:
                        try:
                            all_raw.extend(fut.result())
                        except Exception:
                            pass

                all_raw.sort(key=lambda x: x.get('mtime', 0.0), reverse=True)
                manifest = self._load_manifest()
                by_key = {}
                pub = []
                for r in all_raw:
                    key = f'{r["source"]}:{r["external_id"]}'
                    by_key[key] = r
                    pub.append(self._public_item(r, manifest))
                with self.lock:
                    job['items_by_key'] = by_key
                    job['public_items'] = pub
                    job['status'] = 'done'
            except Exception as exc:
                with self.lock:
                    job['error'] = str(exc)
                    job['status'] = 'failed'

        if sync:
            _run()
        else:
            threading.Thread(target=_run, daemon=True, name=f'scan-{job_id}').start()
        return self.get_scan_status(job_id)

    def get_scan_status(self, job_id: str) -> dict:
        with self.lock:
            job = self._jobs.get(job_id)
            if not job:
                raise ValueError('扫描任务不存在或已过期，请重新扫描。')
            return {
                'job_id': job['job_id'],
                'status': job['status'],
                'sources': list(SESSION_SOURCES),
                'progress': {k: dict(v) for k, v in job['progress'].items()},
                'items': list(job['public_items']) if job['status'] == 'done' else [],
                'total': len(job['public_items']) if job['status'] == 'done' else sum(v['count'] for v in job['progress'].values()),
                'error': job['error'],
            }

    def _resolve_full_turns(self, raw: dict) -> list[dict]:
        if isinstance(raw.get('turns'), list):
            return raw['turns']
        # 延迟解压 DeepSeek .jsonl.zstd
        p = Path(str(raw.get('path') or ''))
        if raw.get('source') == 'deepseek' and p.is_file():
            parsed = _parse_dsh_file(p)
            if parsed and isinstance(parsed.get('turns'), list):
                raw['turns'] = parsed['turns']
                return parsed['turns']
        return []

    def import_sessions(
        self,
        workbench,
        *,
        job_id: str,
        keys: list[str],
        target_role: str = 'lead',
        refresh_existing: bool = True,
    ) -> dict:
        with self.lock:
            job = self._jobs.get(job_id)
            if not job or job['status'] != 'done':
                raise ValueError('请等待本地会话扫描完成后再导入。')
            items_by_key = dict(job['items_by_key'])

        role_id = target_role if target_role in workbench.roles else 'lead'
        manifest = self._load_manifest()
        selected_keys = list(dict.fromkeys(str(k) for k in (keys or ()) if str(k) in items_by_key))

        # 若开启「顺带刷新已导入会话」，把本轮扫描中发现有新增回合的已导入会话一并纳入刷新
        refresh_keys = []
        if refresh_existing:
            for k, raw in items_by_key.items():
                prev = manifest.get(k)
                if isinstance(prev, dict) and int(raw.get('turn_count') or 0) > int(prev.get('turn_count') or 0):
                    if k not in selected_keys:
                        refresh_keys.append(k)

        imported_count = 0
        refreshed_count = 0
        total_turns_added = 0
        first_room = ''
        first_session = ''

        for k in [*selected_keys, *refresh_keys]:
            raw = items_by_key[k]
            turns = self._resolve_full_turns(raw)
            if not turns:
                continue
            prev = manifest.get(k) if isinstance(manifest.get(k), dict) else None
            # 已导入过的会话沿用原来的 room & session_id，实现原位增量刷新
            room = prev['room'] if (prev and prev.get('room')) else f'role:{role_id}'
            actual_role = room.split(':', 1)[1] if room.startswith('role:') else role_id
            if actual_role not in workbench.roles:
                actual_role = role_id
                room = f'role:{role_id}'
            sess_id = prev['session_id'] if (prev and prev.get('session_id')) else _make_starbot_session_id(raw['source'], raw['external_id'])
            prev_turns = int(prev.get('turn_count') or 0) if prev else 0

            title_label = f'[{raw["source_name"]}] {raw["title"]}'
            added = workbench.store.import_external_turns(
                room=room,
                session=sess_id,
                role_id=actual_role,
                title=title_label,
                turns=turns,
                source_label=raw['source_name'],
                start_index=prev_turns,
            )
            if prev is None:
                imported_count += 1
            elif added > 0:
                refreshed_count += 1
            total_turns_added += added

            if k in selected_keys and not first_session:
                first_room = room
                first_session = sess_id

            manifest[k] = {
                'source': raw['source'],
                'source_name': raw['source_name'],
                'external_id': raw['external_id'],
                'title': raw['title'],
                'room': room,
                'session_id': sess_id,
                'turn_count': len(turns),
                'imported_at': _now_iso(),
            }

        self._save_manifest(manifest)
        # 刷新扫描缓存里的 already_imported 状态
        with self.lock:
            if job_id in self._jobs:
                self._jobs[job_id]['public_items'] = [
                    self._public_item(r, manifest)
                    for r in sorted(items_by_key.values(), key=lambda x: x.get('mtime', 0.0), reverse=True)
                ]

        return {
            'ok': True,
            'imported': imported_count,
            'refreshed': refreshed_count,
            'turns_added': total_turns_added,
            'first_room': first_room,
            'first_session': first_session,
            'message': f'已导入 {imported_count} 个会话' + (f'、顺带刷新 {refreshed_count} 个已导入会话' if refreshed_count else '') + f'（共写入 {total_turns_added} 轮对话）。',
        }
