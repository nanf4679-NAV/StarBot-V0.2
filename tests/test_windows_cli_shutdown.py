"""Windows-only CLI lifecycle tests using temporary .cmd files and this Python only."""

import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import sys
import tempfile
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import connectors
import providers
from providers import ACP, ProviderError


WORKER = r"""
import json, os, subprocess, sys, time
from pathlib import Path

mode = sys.argv[1]
if mode == 'detach':
    subprocess.Popen([sys.executable, '-I', '-B', '-S', __file__, 'child'],
                     stdin=sys.stdin, stdout=sys.stdout, stderr=subprocess.DEVNULL,
                     creationflags=subprocess.CREATE_NO_WINDOW)
    sys.exit(0)
print(json.dumps({'pid': os.getpid(), 'mode': mode}), flush=True)
if mode == 'echo':
    req = json.loads(sys.stdin.readline())
    print(json.dumps({'id': req['id'], 'result': req['params']}), flush=True)
else:
    # Bounded lifetime even when testing a broken shutdown implementation.
    deadline = time.monotonic() + 4.5
    while not Path('release').exists() and time.monotonic() < deadline:
        time.sleep(.025)
"""


@unittest.skipUnless(os.name == 'nt', 'Windows .cmd and process handles')
class WindowsCliShutdownTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())) / 'local stub'
        self.root.mkdir()
        self.wrapper = self.root / 'test launcher.cmd'
        self.wrapper.write_text('@echo off\n"%TEST_CLI_PY%" -I -S -B -X utf8 "%~dp0worker.py" %*\n', encoding='ascii')
        (self.root / 'worker.py').write_text(WORKER, encoding='ascii')
        env = {key: os.environ[key] for key in ('SystemRoot', 'WinDir', 'ComSpec') if key in os.environ}
        self.enterContext(patch.dict(os.environ, dict(env, TEST_CLI_PY=sys.executable), clear=True))
        self.kernel = ctypes.WinDLL('kernel32', use_last_error=True)
        self.kernel.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
        self.kernel.OpenProcess.restype = wintypes.HANDLE
        self.kernel.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
        self.kernel.CloseHandle.argtypes = (wintypes.HANDLE,)

    def watch(self, ready):
        # SYNCHRONIZE only, no permissions to modify or terminate a process by PID.
        handle = self.kernel.OpenProcess(0x00100000, False, ready['pid'])
        self.assertTrue(handle)
        self.addCleanup(self.kernel.CloseHandle, handle)
        self.assertEqual(self.kernel.WaitForSingleObject(handle, 0), 258)
        return handle

    def start(self, mode):
        client = ACP(str(self.wrapper), str(self.root), arguments=[mode], name='local stub')
        self.addCleanup(client.close)
        self.addCleanup((self.root / 'release').touch)
        ready = client.inbox.get(timeout=5)
        self.assertIsNotNone(ready)
        self.assertEqual(ready['mode'], 'child' if mode == 'detach' else mode)
        return client, self.watch(ready)

    def assert_stopped(self, client, handle, start):
        self.assertEqual(self.kernel.WaitForSingleObject(handle, 1000), 0)
        self.assertFalse(client.reader.is_alive())
        self.assertLess(time.monotonic() - start, 2.5)
        client.close()  # cancellation and caller cleanup can both close the client

    def test_cancel_stops_only_owned_launcher_and_child(self):
        other, _ = self.start('echo')
        client, handle = self.start('hold')
        client.cancel_check = lambda: True
        start = time.monotonic()
        with self.assertRaisesRegex(ProviderError, '停止'):
            client.request('test/cancel', {})
        self.assert_stopped(client, handle, start)
        self.assertEqual(other.request('test/echo', {'alive': True}), {'alive': True})

    def test_close_after_launcher_exits_does_not_wait_on_inherited_pipe(self):
        client, handle = self.start('detach')
        client.proc.wait(timeout=3)
        start = time.monotonic()
        client.close()
        self.assert_stopped(client, handle, start)

    def test_stream_adapter_cancel_stops_its_child_without_an_external_command(self):
        role = SimpleNamespace(cancel_check=lambda: False)
        self.addCleanup((self.root / 'release').touch)
        with patch('subprocess.run', side_effect=AssertionError('unexpected process utility')):
            with self.assertRaisesRegex(ProviderError, '停止'):
                with connectors._cli_output(role, 'stub', [str(self.wrapper), 'hold'], str(self.root)) as lines:
                    handle = self.watch(json.loads(next(lines)))
                    role.cancel_check = lambda: True
                    next(lines)
        self.assertEqual(self.kernel.WaitForSingleObject(handle, 1000), 0)

    def test_explicit_script_still_works_if_nested_jobs_are_unavailable(self):
        with patch.object(providers._kernel, 'AssignProcessToJobObject', return_value=0), \
                patch.object(providers._kernel, 'CloseHandle', wraps=providers._kernel.CloseHandle) as close:
            client, _ = self.start('echo')
            self.assertEqual(client.request('test/echo', {'text': '确认'}), {'text': '确认'})
            client.proc.wait(timeout=3)
            client.close()
            close.assert_called_once()

    def test_normal_stream_completion_releases_job_without_forcing_termination(self):
        role = SimpleNamespace(cancel_check=lambda: False)
        with patch.object(providers._kernel, 'TerminateJobObject', wraps=providers._kernel.TerminateJobObject) as stop:
            with connectors._cli_output(role, 'stub', [str(self.wrapper), 'echo'], str(self.root),
                                        json.dumps({'id': 12, 'params': {'text': '成功'}}) + '\n') as lines:
                result = [json.loads(line) for line in lines]
            self.assertEqual(result[-1], {'id': 12, 'result': {'text': '成功'}})
            stop.assert_not_called()
