"""验证全模型链路即时停止与底层 HTTP 流中断释放。"""

import http.server
import socketserver
import tempfile
import threading
import time
import unittest
from pathlib import Path
from urllib.parse import urlsplit

import connectors
import machine
import providers


class _SlowStreamHandler(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()
        try:
            self.wfile.write(b'data: {"choices":[{"delta":{"content":"\xe6\xad\xa3\xe5\x9c\xa8\xe5\x86\x99"}}]}\n\n')
            self.wfile.flush()
            # 模拟慢速服务端长时间阻塞不发后续字节
            time.sleep(8.0)
        except OSError:
            pass

    def log_message(self, fmt, *args):
        return


class _ThreadingServer(socketserver.ThreadingMixIn, http.server.HTTPServer):
    daemon_threads = True


class CancelInterruptTests(unittest.TestCase):
    def test_toolbox_cancel_hook_fires_and_unregisters(self):
        with tempfile.TemporaryDirectory() as td:
            tb = machine.Toolbox(Path(td) / 'ws.json', default=Path(td))
            fired = []
            unhook = tb.register_cancel_hook('r1', lambda: fired.append('a'))
            unhook()
            tb.register_cancel_hook('r1', lambda: fired.append('b'))
            tb.cancel_run('r1')
            self.assertEqual(fired, ['b'])
            # 已取消的任务再注册回调会立刻触发
            tb.register_cancel_hook('r1', lambda: fired.append('late'))
            self.assertEqual(fired, ['b', 'late'])

    def test_consume_sse_stream_stops_on_cancel_check(self):
        class _FakeReply:
            def __init__(self):
                self.n = 0

            def readline(self, _limit=0):
                self.n += 1
                return b'data: {"choices":[{"delta":{"content":"hi"}}]}\n'

        flag = {'stop': False}
        chunks = []

        def on_delta(c):
            chunks.append(c)
            flag['stop'] = True

        with self.assertRaises(providers.ProviderError) as ctx:
            connectors._consume_sse_stream(
                _FakeReply(),
                on_delta=on_delta,
                cancel_check=lambda: flag['stop'],
            )
        self.assertIn('手动停止', str(ctx.exception))
        self.assertEqual(chunks, ['hi'])

    def test_local_post_stream_aborts_blocking_socket_immediately(self):
        srv = _ThreadingServer(('127.0.0.1', 0), _SlowStreamHandler)
        port = srv.server_address[1]
        t = threading.Thread(target=srv.serve_forever, daemon=True)
        t.start()
        try:
            with tempfile.TemporaryDirectory() as td:
                tb = machine.Toolbox(Path(td) / 'ws.json', default=Path(td))
                run_id = 'run_hang_01'
                got_first = threading.Event()

                def on_delta(_c):
                    got_first.set()

                def killer():
                    got_first.wait(timeout=3.0)
                    # 故意等待 0.25s 确保工作线程已再次阻塞在 response.readline() 内部，验证绝不会死锁
                    time.sleep(0.25)
                    tb.cancel_run(run_id)

                kt = threading.Thread(target=killer, daemon=True)
                kt.start()
                t0 = time.monotonic()
                with self.assertRaises(providers.ProviderError) as ctx:
                    providers.local_post_stream(
                        urlsplit(f'http://127.0.0.1:{port}'),
                        '/v1/chat/completions',
                        {'model': 'demo', 'messages': [], 'stream': True},
                        {'Content-Type': 'application/json'},
                        timeout=15,
                        on_delta=on_delta,
                        cancel_check=lambda: tb.is_cancelled(run_id),
                        on_cancel_hook=lambda fn: tb.register_cancel_hook(run_id, fn),
                    )
                dt = time.monotonic() - t0
                self.assertIn('手动停止', str(ctx.exception))
                self.assertLess(dt, 1.5, f'取消在途阻塞流耗时过长: {dt:.2f}s')
        finally:
            srv.shutdown()
            srv.server_close()


if __name__ == '__main__':
    unittest.main()
