"""Offline Windows smoke test for the native standalone app. Requires pywin32."""
import argparse
from contextlib import closing
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import time
from urllib.request import ProxyHandler, Request, build_opener


def check(result, name):
    if not result:
        raise AssertionError(name)


def seed(data_dir):
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
    from engine import Store
    store = Store(data_dir / 'workbench.sqlite3')
    last = None
    for i in range(80):
        last = store.create('chat', f'第{i+1}次记录', 'demo', False, ['research'], last, room='role:research')
        store.event(last, 'research', 'chat', '夜间观测日志。' * 10)
        store.finish(last, 'done', '观测完毕。')
    group = store.create('group', '检查清单', 'demo', False, ['writer', 'research'], None,
                         room='group:team')
    store.event(group, 'research', 'group', '已核对观测时间。')
    return group


def exercise(exe, data_dir, port, group):
    import win32api
    import win32con
    import win32event
    import win32process
    import win32service

    name = 'StarBotSmoke' + str(port)
    desktop = win32service.CreateDesktop(name, 0, win32con.GENERIC_ALL, None)
    startup = win32process.STARTUPINFO()
    startup.lpDesktop = 'winsta0\\' + name
    args = [str(exe), '--data-dir', str(data_dir), '--auto-test-port', str(port)]
    started = time.monotonic()
    handle, thread, _, _ = win32process.CreateProcess(
        str(exe), subprocess.list2cmdline(args), None, None, False, win32con.CREATE_UNICODE_ENVIRONMENT,
        dict(os.environ), str(data_dir), startup)
    thread.Close()

    def call(op='state', **kwargs):
        with socket.create_connection(('127.0.0.1', port), timeout=15) as sock:
            sock.sendall((json.dumps(dict(op=op, **kwargs)) + '\n').encode())
            with sock.makefile('rb') as stream:
                reply = json.loads(stream.readline())
        check(reply.get('ok'), op)
        return reply

    try:
        while time.monotonic() - started < 95:
            check(win32event.WaitForSingleObject(handle, 100) != 0, 'startup failed')
            try:
                state = call()
                break
            except OSError:
                continue
        else:
            raise TimeoutError('no response from isolated desktop')
        ready = time.monotonic() - started
        http = build_opener(ProxyHandler({}))
        request = Request('http://127.0.0.1:%d/api/task-list?view=attention' % state['engine_port'],
                          headers={'X-Workbench-Token': state['engine_token']})
        with closing(http.open(request, timeout=8)) as response:
            items = json.load(response)['items']
        check(len(items) == 1 and items[0]['id'] == group and items[0]['interrupted']
              and (items[0]['replies'], items[0]['members']) == (1, 2), 'interrupted group')
        time.sleep(.85)
        call('open_room', room='role:lead')
        call('draft', text='保留草稿')
        # Cross multiple encoding blocks, exercise a Unicode path, and verify the original bytes
        # in storage. A visible attachment alone does not prove the original file survived.
        from attachments import AttachmentStore
        uploads = data_dir / 'uploads'
        old = set(uploads.glob('att_*.json'))
        file = data_dir / '记录 🌟.json'
        sample = json.dumps({'text': '星星+月亮' * 8300}, ensure_ascii=False).encode()
        file.write_bytes(sample)
        check(call('attach_file', path=str(file))['attachment_count'] == 1, 'JSON attachment')
        saved = [p.stem for p in set(uploads.glob('att_*.json')) - old if not p.stem.endswith('.original')]
        check(len(saved) == 1, 'attachment metadata')
        _, raw = AttachmentStore(uploads).load_raw(saved[0])
        check(sample == raw, 'uploaded original')
        too_big = data_dir / 'oversize.txt'
        with too_big.open('wb') as output:
            output.truncate(7_500_001)
        check(call('attach_file', path=str(too_big))['attachment_count'] == 1, 'oversize rejected')
        for i in range(12):
            target = ['role:research', 'group:team', 'role:lead'][i % 3]
            actual = call('open_rooms_fast', rooms=['role:builder', 'role:writer', target])
            lead = target == 'role:lead'
            check(actual['view'] == target, 'stale switch')
            check(actual['draft'] == ('保留草稿' if lead else ''), 'cross-room draft')
            check(actual['attachment_count'] == int(lead), 'cross-room attachment')
            if target == 'role:research':
                check(actual['loaded_turns'] == 30 and 0 < actual['drawn_turns'] <= 30, 'history')
        for theme, width in [('dark', 1260), ('light', 940)]:
            call('set_theme', mode=theme)
            call('set_size', width=width, height=680)
            call('drawer', kind='inbox')
            deadline = time.monotonic() + 5
            while not call()['inbox_ready']:
                check(time.monotonic() < deadline, 'task drawer')
                time.sleep(.1)
            check(not call('drawer', kind='')['inbox_ready'], 'drawer close')
        check(call('set_shell_mode', mode='compact')['shell_mode'] == 'compact', 'compact mode')
        check(call('set_shell_mode', mode='main')['draft'] == '保留草稿', 'return to main window')
        print(f'PASS  startup {ready:.2f}s, group recovery, 12 switches, draft, attachment, history, drawer, themes, compact mode')
    finally:
        try:
            if win32event.WaitForSingleObject(handle, 0) != 0:
                call('close')
        finally:
            if win32event.WaitForSingleObject(handle, 8000) != 0:
                win32api.TerminateProcess(handle, 1)
                raise TimeoutError('isolated app did not exit')
            handle.Close()
            del desktop


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('exe', type=Path)
    exe = parser.parse_args().exe.resolve(strict=True)
    if sys.platform != 'win32' or exe.suffix.lower() != '.exe':
        parser.error('pass the Windows standalone executable')
    with tempfile.TemporaryDirectory(prefix='starbot-smoke-') as tmp:
        data_dir = Path(tmp)
        for name in ('APPDATA', 'LOCALAPPDATA', 'USERPROFILE', 'HOME', 'TEMP', 'TMP'):
            os.environ[name] = tmp
        for key in list(os.environ):
            if key.upper().endswith(('_KEY', '_TOKEN', '_SECRET', '_PASSWORD', '_CLI', '_API_URL')) or key.startswith('DSH_'):
                os.environ.pop(key, None)
        os.environ.update(AGY_DISABLE_P2P='1', DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(data_dir / 'bundle'),
                          NO_PROXY='localhost,127.0.0.1,::1')
        for key in ('AGY_CLI', 'AGY_CODEX_CLI', 'CODEX_CLI', 'CLAUDE_CLI', 'DSH_HEADLESS_CLI'):
            os.environ[key] = str(data_dir / 'disabled-for-smoke-test.exe')
        group = seed(data_dir)
        for _ in range(2):
            with socket.socket() as sock:
                sock.bind(('127.0.0.1', 0))
                port = sock.getsockname()[1]
            exercise(exe, data_dir, port, group)


if __name__ == '__main__':
    main()
