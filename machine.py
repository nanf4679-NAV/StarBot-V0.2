"""Desktop workspace tools and one-time approval for changes or execution."""

from base64 import b64encode
from codecs import getincrementaldecoder
from dataclasses import dataclass, field
from itertools import islice
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import threading
from uuid import uuid4


TOOL_NAMES = {'list': '查看目录', 'read': '读取文本', 'write': '写入文本',
              'open': '打开文件或目录', 'powershell': '执行 PowerShell'}
MUTATING = {'write', 'open', 'powershell'}
TEXT_LIMIT = 1_048_576
RESULT_LIMIT = 24_000
WIN_DEVICE = re.compile(r'^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|$)', re.IGNORECASE)


class ToolError(ValueError):
    pass


@dataclass(frozen=True)
class Action:
    request: dict
    target: Path

    @property
    def label(self):
        return TOOL_NAMES[self.request['op']]

    def preview(self):
        return {'label': self.label, 'target': str(self.target), 'tool': self.request.copy()}


class Workspace:
    def __init__(self, root):
        try:
            self.root = Path(root).resolve(strict=True)
        except (ValueError, OSError, RuntimeError) as exc:
            raise ToolError('工作目录不存在或无法访问。') from exc
        if not self.root.is_dir() or str(self.root).startswith('\\\\'):
            raise ToolError('请选择本机磁盘上的工作目录。')

    def resolve(self, name, exists):
        if not isinstance(name, str) or not name or len(name) > 450:
            raise ToolError('请提供工作目录内的相对路径。')
        pieces = name.replace('\\', '/').split('/')
        if name != '.' and any(not part or part in ('.', '..') or part.endswith(('.', ' '))
                               or WIN_DEVICE.match(part) or any(c in ':*?"<>|' or ord(c) < 32 for c in part)
                               for part in pieces):
            raise ToolError('只允许工作目录内的相对路径。')
        try:
            candidate = (self.root / Path(*pieces)).resolve(strict=exists)
        except (OSError, RuntimeError, ValueError) as exc:
            raise ToolError('工作目录里找不到该路径。') from exc
        if not candidate.is_relative_to(self.root):
            raise ToolError('目标超出了选定的工作目录。')
        return candidate

    def prepare(self, request):
        if not isinstance(request, dict) or not isinstance(request.get('op'), str) or request['op'] not in TOOL_NAMES:
            raise ToolError('未知的本机工具。')
        op = request['op']
        schema = {'list': {'path'}, 'read': {'path'}, 'write': {'path', 'text', 'overwrite'},
                  'open': {'path'}, 'powershell': {'script'}}
        if set(request) - {'op'} - schema[op]:
            raise ToolError('本机工具收到未知参数。')
        data = {'op': op}
        if op == 'powershell':
            script = request.get('script')
            if not isinstance(script, str) or not script.strip() or len(script) > 4000 or '\0' in script:
                raise ToolError('PowerShell 命令需有 1–4000 字符。')
            return Action({**data, 'script': script}, self.root)
        name = request.get('path', '.' if op == 'list' else None)
        target = self.resolve(name, exists=op != 'write')
        data['path'] = name
        if op == 'write':
            value = request.get('text')
            overwrite = request.get('overwrite', False)
            if not isinstance(value, str) or len(value.encode('utf-8')) > TEXT_LIMIT or type(overwrite) is not bool:
                raise ToolError('写入需提供 UTF-8 文本（最多 1 MB）和有效的覆盖选项。')
            if not target.parent.is_dir() or (target.exists() and (not overwrite or not target.is_file())):
                raise ToolError('父目录必须存在。覆盖已有普通文件需明确选择覆盖。')
            data.update(text=value, overwrite=overwrite)
        if op == 'read' and not target.is_file():
            raise ToolError('读取目标必须是普通文件。')
        if op == 'list' and not target.is_dir():
            raise ToolError('请指定目录。')
        return Action(data, target)

    def execute(self, action, *, output=None):
        op = action.request['op']
        checked = self.prepare(action.request)
        if checked.target != action.target:
            raise ToolError('批准后目标路径发生变化，请重新提交。')
        target = checked.target
        try:
            if op == 'list':
                entries = sorted(islice(target.iterdir(), 201), key=lambda entry: entry.name.casefold())
                lines = [entry.name + ('/' if entry.is_dir() else '') for entry in entries[:200]]
                if len(entries) > 200:
                    lines.append('（仅显示前 200 项）')
                return '\n'.join(lines) or '目录为空。'
            if op == 'read':
                with target.open('rb') as source:
                    data = source.read(TEXT_LIMIT + 1)
                if len(data) > TEXT_LIMIT:
                    raise ToolError('文件超过 1 MB 文本读取上限，请改用 start_line / end_line 分段读取。')
                encoding = 'utf-16' if data.startswith((b'\xff\xfe', b'\xfe\xff')) else 'utf-8-sig'
                text = data.decode(encoding)
                if '\0' in text:
                    raise ToolError('该文件看起来不是普通文本。')
                return text or '文件为空。'
            if op == 'write':
                atomic_write(target, action.request['text'], action.request['overwrite'])
                return f'已写入 {target.relative_to(self.root)}。'
            if op == 'open':
                if not hasattr(os, 'startfile'):
                    raise ToolError('打开本机文件需要 Windows。')
                os.startfile(target)
                return f'已交给 Windows 打开 {target.relative_to(self.root)}。'
            return powershell(target, action.request['script'], output=output)
        except UnicodeError as exc:
            raise ToolError('文件不是支持的 UTF-8 或 UTF-16 文本。') from exc
        except OSError as exc:
            raise ToolError(f'本机操作失败（{exc.strerror or exc.__class__.__name__}）。') from exc


def atomic_write(target, content, overwrite):
    with tempfile.NamedTemporaryFile(dir=target.parent, mode='w', encoding='utf-8', newline='', delete=False) as stream:
        scratch = Path(stream.name)
    try:
        scratch.write_bytes(content.encode('utf-8'))
        if overwrite:
            os.replace(scratch, target)
        elif os.name == 'nt':
            scratch.rename(target)
        else:
            os.link(scratch, target)
    finally:
        scratch.unlink(missing_ok=True)


def read_file_lines(workspace: Workspace, rel_path: str, start_line: int | None = None,
                    end_line: int | None = None, *, with_line_numbers: bool = True,
                    max_chars: int = 28_000) -> str:
    """Claude Code 级精准按行读取文件，支持超大文件（无 64KB 限制）并附带行号。"""
    target = workspace.resolve(rel_path, exists=True)
    if not target.is_file():
        raise ToolError('读取目标必须是普通文件。')
    try:
        raw = target.read_bytes()
    except OSError as exc:
        raise ToolError(f'无法读取文件：{exc}') from exc
    if len(raw) > 8_000_000:
        raise ToolError('文件大于 8 MB，请用 grep 搜索定位后再读取。')
    if b'\0' in raw[:8192] and not raw.startswith((b'\xff\xfe', b'\xfe\xff')):
        raise ToolError('该文件看起来是二进制文件，不支持按文本读取。')
    encoding = 'utf-16' if raw.startswith((b'\xff\xfe', b'\xfe\xff')) else 'utf-8-sig'
    try:
        text = raw.decode(encoding)
    except UnicodeError:
        text = raw.decode('utf-8', errors='replace')
    lines = text.splitlines()
    total = len(lines)
    if total == 0:
        return f'[{rel_path}] 文件为空（0 行）。'
    s = max(1, int(start_line or 1))
    e = min(total, int(end_line or min(total, s + 399)))
    if s > total:
        return f'[{rel_path}] 共 {total} 行，请求的起始行 {s} 超出范围。'
    if e < s:
        e = s
    out = [f'[{rel_path}] 显示第 {s}-{e} 行（共 {total} 行）：']
    used = len(out[0])
    clipped = False
    for idx in range(s, e + 1):
        row = f'{idx:>5}: {lines[idx - 1]}' if with_line_numbers else lines[idx - 1]
        if used + len(row) + 1 > max_chars:
            clipped = True
            out.append(f'…（已达单次显示上限，可继续调用 read_file(path={rel_path!r}, start_line={idx}, end_line={min(total, idx + 300)})）')
            break
        out.append(row)
        used += len(row) + 1
    if not clipped and e < total:
        out.append(f'…（文件还有 {total - e} 行，可传 start_line={e + 1} 继续查看）')
    return '\n'.join(out)


def edit_file_text(workspace: Workspace, rel_path: str, old_text: str, new_text: str,
                   *, replace_all: bool = False) -> tuple[Path, str, str, int, int]:
    """Claude Code 级精准局部替换：保留原有换行风格，多处歧义自动保护，返回 (target, before, after, count, first_line)。"""
    if not isinstance(old_text, str) or not old_text:
        raise ToolError('edit_file 需要非空的 old_text（要替换的原始代码片段）。')
    if not isinstance(new_text, str):
        raise ToolError('edit_file 需要字符串类型的 new_text。')
    if old_text == new_text:
        raise ToolError('old_text 与 new_text 完全相同，无需修改。')
    target = workspace.resolve(rel_path, exists=True)
    if not target.is_file():
        raise ToolError('edit_file 目标必须是已存在的普通文件。')
    raw = target.read_bytes()
    if len(raw) > 4_000_000:
        raise ToolError('目标文件大于 4 MB，拒绝直接编辑。')
    has_bom = raw.startswith(b'\xef\xbb\xbf')
    before = raw.decode('utf-8-sig')
    uses_crlf = '\r\n' in before
    norm_before = before.replace('\r\n', '\n')
    norm_old = old_text.replace('\r\n', '\n')
    norm_new = new_text.replace('\r\n', '\n')

    count = norm_before.count(norm_old)
    if count == 0:
        raise ToolError(
            f'在 {rel_path} 中未找到完全匹配的 old_text。请先用 read_file 查看准确行号和缩进后再重试。'
        )
    if count > 1 and not replace_all:
        # 报出所有匹配所在行号，帮助模型补充上下文或传 replace_all=true
        match_lines = []
        pos = 0
        while True:
            idx = norm_before.find(norm_old, pos)
            if idx < 0:
                break
            match_lines.append(norm_before.count('\n', 0, idx) + 1)
            pos = idx + max(1, len(norm_old))
            if len(match_lines) >= 12:
                break
        raise ToolError(
            f'old_text 在 {rel_path} 中匹配了 {count} 处（行号：{", ".join(map(str, match_lines))}）。'
            '请补充前后上下文使其唯一，或传 replace_all=true 全部替换。'
        )
    first_idx = norm_before.find(norm_old)
    first_line = norm_before.count('\n', 0, first_idx) + 1
    norm_after = norm_before.replace(norm_old, norm_new) if replace_all else norm_before.replace(norm_old, norm_new, 1)
    after = norm_after.replace('\n', '\r\n') if uses_crlf else norm_after
    final_bytes = (b'\xef\xbb\xbf' + after.encode('utf-8')) if has_bom else after.encode('utf-8')
    with tempfile.NamedTemporaryFile(dir=target.parent, mode='wb', delete=False) as stream:
        scratch = Path(stream.name)
    try:
        scratch.write_bytes(final_bytes)
        os.replace(scratch, target)
    finally:
        scratch.unlink(missing_ok=True)
    return target, before, after, (count if replace_all else 1), first_line


def run_git_command(workspace: Workspace, action: str, args: str = '') -> str:
    """在工作区内执行受控 Git 诊断或版本控制操作。"""
    act = str(action or '').strip().lower()
    allowed_read = {'status', 'diff', 'log', 'branch', 'show', 'rev-parse'}
    allowed_write = {'add', 'commit', 'restore', 'checkout', 'stash'}
    if act not in allowed_read and act not in allowed_write:
        raise ToolError(f'不支持的 git 子命令：{act}（可用：{", ".join(sorted(allowed_read | allowed_write))}）')
    import shlex
    extra = shlex.split(args, posix=(os.name != 'nt')) if args else []
    if act == 'log' and not extra:
        extra = ['--oneline', '-n', '20']
    if act == 'status' and not extra:
        extra = ['-sb']
    if act == 'diff' and not extra:
        extra = ['--stat']
    cmd = ['git', act, *extra]
    try:
        res = subprocess.run(
            cmd, cwd=workspace.root, stdin=subprocess.DEVNULL,
            capture_output=True, text=True, encoding='utf-8', errors='replace',
            timeout=25, creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0),
        )
    except FileNotFoundError as exc:
        raise ToolError('本机未安装 git 或不在 PATH 中。') from exc
    except subprocess.TimeoutExpired as exc:
        raise ToolError('git 命令执行超时。') from exc
    out = ((res.stdout or '') + ('\n' + res.stderr if res.stderr else '')).strip()
    if res.returncode != 0:
        raise ToolError(f'git {act} 失败（退出码 {res.returncode}）：\n{out[:4000]}')
    return out[:18_000] or f'git {act} 执行完成（无输出）。'


def powershell(cwd, script, *, output=None, timeout=45):
    if os.name != 'nt':
        raise ToolError('此操作需要 Windows PowerShell。')
    wait_s = max(5, min(180, int(timeout or 45)))
    system = Path(os.environ.get('SystemRoot', 'C:/Windows')) / 'System32'
    executable = system / 'WindowsPowerShell/v1.0/powershell.exe'
    init = ('[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\n'
            "$ProgressPreference = 'SilentlyContinue'\n")
    encoded = b64encode((init + script).encode('utf-16-le')).decode('ascii')
    with subprocess.Popen([str(executable), '-NoProfile', '-NonInteractive', '-EncodedCommand', encoded],
                          cwd=cwd, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW) as process:
        kept = bytearray()
        clipped = threading.Event()

        def drain():
            decode = getincrementaldecoder('utf-8')(errors='replace')
            try:
                while chunk := process.stdout.read1(4096):
                    remaining = RESULT_LIMIT - len(kept)
                    visible = chunk[:remaining]
                    kept.extend(visible)
                    if output and visible:
                        output(decode.decode(visible))
                    if len(chunk) > remaining:
                        clipped.set()
                if output:
                    output(decode.decode(b'', final=True))
            except (OSError, ValueError):
                pass

        reader = threading.Thread(target=drain, daemon=True)
        reader.start()
        try:
            code = process.wait(timeout=wait_s)
        except subprocess.TimeoutExpired as exc:
            try:
                subprocess.run([str(system / 'taskkill.exe'), '/PID', str(process.pid), '/T', '/F'],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=4,
                               creationflags=subprocess.CREATE_NO_WINDOW, check=False)
            except (OSError, subprocess.TimeoutExpired):
                pass
            if process.poll() is None:
                process.kill()
            raise ToolError(f'PowerShell 等待超过 {wait_s} 秒，已停止等待并终止命令。') from exc
        reader.join(timeout=0.7)
    output = kept.decode('utf-8', errors='replace').strip()
    if clipped.is_set():
        output += '\n（输出已截断）'
    if code:
        raise ToolError(f'PowerShell 退出代码 {code}。\n{output}')
    return output or 'PowerShell 执行成功，无文本输出。'


@dataclass
class Approval:
    id: str
    action: Action | None
    role: str
    preview_data: dict | None = None
    decision: bool | None = None
    resolved: threading.Event = field(default_factory=threading.Event)

    def preview(self):
        if self.preview_data is not None:
            return self.preview_data
        return self.action.preview() if self.action else {'label': '本机操作', 'target': '', 'tool': {}}


class Toolbox:
    def __init__(self, config, default=None):
        self.config = Path(config)
        self.lock = threading.Lock()
        self.approvals = {}
        self.auto_approved_runs = set()
        self.cancelled_runs = set()
        self.cancel_hooks = {}
        self.permissions = None
        self.checkpoints = None
        self.root = None
        try:
            if self.config.is_file():
                self.root = Workspace(json.loads(self.config.read_text(encoding='utf-8'))['workspace']).root
        except (OSError, ValueError, TypeError, KeyError):
            pass
        if self.root is None and default is not None:
            default.mkdir(parents=True, exist_ok=True)
            self.root = Workspace(default).root

    def choose(self, root):
        workspace = Workspace(root)
        with self.lock:
            self.config.parent.mkdir(parents=True, exist_ok=True)
            atomic_write(self.config, json.dumps({'workspace': str(workspace.root)}, ensure_ascii=False), True)
            self.root = workspace.root
        return str(workspace.root)

    def current(self):
        with self.lock:
            return str(self.root) if self.root else ''

    def snapshot(self):
        root = self.current()
        if not root:
            raise ToolError('请先在桌面窗口选择工作目录。')
        return Workspace(root)

    def pending(self, run_id):
        with self.lock:
            entry = next((v for v in self.approvals.get(run_id, {}).values() if v.decision is None), None)
            if entry:
                return {'id': entry.id, 'role': entry.role, **entry.preview()}
        return None

    def set_auto_approve(self, run_id, enabled=True):
        with self.lock:
            if enabled:
                self.auto_approved_runs.add(run_id)
            else:
                self.auto_approved_runs.discard(run_id)

    def is_auto_approved(self, run_id):
        with self.lock:
            return run_id in self.auto_approved_runs

    def register_cancel_hook(self, run_id, fn):
        """为指定任务注册底层即时中断回调（如关闭在途 HTTP Socket / 子进程），返回注销函数。"""
        if not callable(fn):
            return lambda: None
        run_now = False
        with self.lock:
            if run_id in self.cancelled_runs:
                run_now = True
            else:
                self.cancel_hooks.setdefault(run_id, []).append(fn)
        if run_now:
            try:
                fn()
            except Exception:
                pass
            return lambda: None

        def _unregister():
            with self.lock:
                hooks = self.cancel_hooks.get(run_id)
                if hooks and fn in hooks:
                    try:
                        hooks.remove(fn)
                    except ValueError:
                        pass
                if hooks is not None and not hooks:
                    self.cancel_hooks.pop(run_id, None)

        return _unregister

    def cancel_run(self, run_id):
        hooks_to_fire = []
        with self.lock:
            self.cancelled_runs.add(run_id)
            for entry in self.approvals.get(run_id, {}).values():
                if entry.decision is None:
                    entry.decision = False
                    entry.resolved.set()
            hooks_to_fire = list(self.cancel_hooks.pop(run_id, ()))
        for fn in hooks_to_fire:
            try:
                fn()
            except Exception:
                pass

    def is_cancelled(self, run_id):
        with self.lock:
            return run_id in self.cancelled_runs

    def clear_run_state(self, run_id):
        with self.lock:
            self.auto_approved_runs.discard(run_id)
            self.cancelled_runs.discard(run_id)
            self.cancel_hooks.pop(run_id, None)

    def decide(self, run_id, approval_id, allowed, approve_all=False):
        with self.lock:
            if not isinstance(run_id, str) or not isinstance(approval_id, str) or type(allowed) is not bool:
                raise ToolError('审批参数无效。')
            entry = self.approvals.get(run_id, {}).get(approval_id)
            if not entry or entry.decision is not None:
                raise ToolError('这条审批已处理或已过期。')
            if allowed and approve_all:
                self.auto_approved_runs.add(run_id)
            entry.decision = allowed
            entry.resolved.set()

    def require_approval(self, run_id, role_id, label, target, detail, tool_payload, log, *, category='', script=''):
        """通用审批网关：供内置工具链、浏览器交互、外部 MCP 与 Computer Use 复用，并联动分级权限策略与审计日志。"""
        if self.is_cancelled(run_id):
            raise ToolError('任务已被用户手动停止。')
        _emit = log if callable(log) else (lambda *_a: None)
        preview = {'label': label, 'target': target, 'detail': detail, 'preview': detail, 'tool': tool_payload}
        _emit(role_id, 'tool_request', json.dumps(preview, ensure_ascii=False, indent=2))
        if self.is_auto_approved(run_id):
            _emit('user', 'tool_approved', f'自动放行：{label}')
            if self.permissions:
                self.permissions.record_audit(run_id=run_id, role=role_id, category=category or 'auto', action=label, target=target, decision='auto_allowed', detail='本轮已开启全部放行')
            return
        if self.permissions and category:
            allowed_by_policy, reason = self.permissions.should_auto_allow(category, script=script, target=target)
            if allowed_by_policy:
                _emit('user', 'tool_approved', f'策略放行：{label}（{reason}）')
                self.permissions.record_audit(run_id=run_id, role=role_id, category=category, action=label, target=target, decision='policy_allowed', detail=reason)
                return
        entry = Approval(uuid4().hex, None, role_id, preview_data=preview)
        with self.lock:
            self.approvals.setdefault(run_id, {})[entry.id] = entry
        entry.resolved.wait(timeout=180)
        with self.lock:
            pending = self.approvals.get(run_id, {})
            pending.pop(entry.id, None)
            if not pending:
                self.approvals.pop(run_id, None)
        if self.is_cancelled(run_id):
            _emit('user', 'tool_denied', '任务已被用户手动停止。')
            if self.permissions:
                self.permissions.record_audit(run_id=run_id, role=role_id, category=category or 'mutating', action=label, target=target, decision='cancelled', detail='用户停止任务')
            raise ToolError('任务已被用户手动停止。')
        if not entry.decision:
            reason = '已拒绝本机操作。' if entry.decision is False else '审批等待超时。'
            _emit('user', 'tool_denied', reason)
            if self.permissions:
                self.permissions.record_audit(run_id=run_id, role=role_id, category=category or 'mutating', action=label, target=target, decision='denied', detail=reason)
            raise ToolError(reason)
        _emit('user', 'tool_approved', f'批准：{label}')
        if self.permissions:
            self.permissions.record_audit(run_id=run_id, role=role_id, category=category or 'mutating', action=label, target=target, decision='user_approved', detail=detail[:200])

    def run(self, run_id, role_id, workspace, action, log, *, output=None):
        op = action.request['op']
        log(role_id, 'tool_request', json.dumps(action.preview(), ensure_ascii=False, indent=2))
        if op in MUTATING:
            if self.is_cancelled(run_id):
                raise ToolError('任务已被用户手动停止。')
            cat = 'workspace_write' if op == 'write' else 'shell' if op == 'powershell' else 'desktop_input'
            script_txt = action.request.get('script', '') if op == 'powershell' else ''
            policy_ok, policy_reason = (
                self.permissions.should_auto_allow(cat, script=script_txt, target=str(action.target))
                if self.permissions else (False, '')
            )
            if self.is_auto_approved(run_id):
                log('user', 'tool_approved', f'自动放行：{action.label}')
                if self.permissions:
                    self.permissions.record_audit(run_id=run_id, role=role_id, category=cat, action=action.label, target=str(action.target), decision='auto_allowed', detail='本轮全部放行')
            elif policy_ok:
                log('user', 'tool_approved', f'策略放行：{action.label}（{policy_reason}）')
                if self.permissions:
                    self.permissions.record_audit(run_id=run_id, role=role_id, category=cat, action=action.label, target=str(action.target), decision='policy_allowed', detail=policy_reason)
            else:
                entry = Approval(uuid4().hex, action, role_id)
                with self.lock:
                    self.approvals.setdefault(run_id, {})[entry.id] = entry
                entry.resolved.wait(timeout=180)
                with self.lock:
                    pending = self.approvals.get(run_id, {})
                    pending.pop(entry.id, None)
                    if not pending:
                        self.approvals.pop(run_id, None)
                if not entry.decision:
                    reason = '已拒绝本机操作。' if entry.decision is False else '审批等待超时。'
                    log('user', 'tool_denied', reason)
                    if self.permissions:
                        self.permissions.record_audit(run_id=run_id, role=role_id, category=cat, action=action.label, target=str(action.target), decision='denied', detail=reason)
                    raise ToolError(reason)
                log('user', 'tool_approved', f'批准：{action.label}')
                if self.permissions:
                    self.permissions.record_audit(run_id=run_id, role=role_id, category=cat, action=action.label, target=str(action.target), decision='user_approved', detail=script_txt[:200])
        before_exists = False
        before_bytes = None
        if op == 'write' and self.checkpoints is not None:
            try:
                before_exists = action.target.is_file()
                if before_exists:
                    before_bytes = action.target.read_bytes()
            except OSError:
                before_exists = False
                before_bytes = None
        log(role_id, 'tool_running', action.label)
        result = workspace.execute(action, output=output)
        if op == 'write' and self.checkpoints is not None:
            try:
                diff_rec = self.checkpoints.record_file_change(
                    run_id=run_id, role_id=role_id, workspace_root=workspace.root,
                    target_path=action.target, before_exists=before_exists, before_bytes=before_bytes,
                    after_text=action.request.get('text', ''), summary=f'写入 {action.request.get("path", "")}',
                )
                log(role_id, 'file_diff', json.dumps(diff_rec, ensure_ascii=False))
            except Exception:
                pass
        if len(result) > RESULT_LIMIT:
            result = result[:RESULT_LIMIT] + '\n（输出已截断）'
        log(role_id, 'tool_result', result)
        return result
