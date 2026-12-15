"""Exercise the real attachment POST handler without opening a socket."""
import base64
from email.message import Message
import io
import json
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock

from app import Handler
from attachments import AttachmentStore


class UploadHandlerTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.files = AttachmentStore(Path(tmp.name))

    def post(self, body, *, length=None):
        handler = Handler.__new__(Handler)
        handler.server = SimpleNamespace(server_port=12345, token='local-test',
                                         workbench=SimpleNamespace(attachments=self.files))
        handler.path = '/api/attachments'
        handler.headers = Message()
        handler.headers['Host'] = '127.0.0.1:12345'
        handler.headers['X-Workbench-Token'] = 'local-test'
        handler.headers['Content-Type'] = 'application/json'
        handler.headers['Content-Length'] = str(len(body) if length is None else length)
        handler.rfile = io.BytesIO(body)
        handler.send_bytes = Mock()
        handler.do_POST()
        handler.send_bytes.assert_called_once()
        status, response, _ = handler.send_bytes.call_args.args
        return status, json.loads(response)

    def test_unicode_name_and_base64_round_trip_escaped_or_literal(self):
        for ascii_only in (True, False):
            for raw in (b'\xfb', b'\xfb\xff', b'\xfb\xff\xff'):
                with self.subTest(escaped=ascii_only, raw=raw):
                    name = '星穹小伴🪐.mp4'
                    payload = dict(name=name, mime='video/mp4', data_b64=base64.b64encode(raw).decode('ascii'))
                    body = json.dumps(payload, ensure_ascii=ascii_only).encode('utf-8')
                    if ascii_only:
                        body = body.replace(b'+', br'\u002B').replace(b'/', br'\/')
                    status, meta = self.post(body)
                    self.assertEqual(status, 201)
                    self.assertEqual((meta['name'], meta['mime'], meta['size']), (name, 'video/mp4', len(raw)))
                    self.assertNotIn('data_b64', meta)
                    self.assertEqual(self.files.load_raw(meta['id'])[1], raw)

    def test_strict_base64_and_invalid_types_never_save_an_upload(self):
        for invalid in ('A', 'AA', 'a=b=', '=YQ==', 'YQ===', 'YQ==!', 'YQ==\n', 'Y Q==', '中文', '🪐',
                        '', None, False, 42, [], {}):
            with self.subTest(invalid=invalid):
                status, error = self.post(json.dumps(dict(name='bad.txt', data_b64=invalid)).encode())
                self.assertEqual(status, 400)
                self.assertIn('error', error)
                self.assertEqual(list(self.files.root.iterdir()), [])

    def test_invalid_json_or_oversized_request_leaves_existing_upload_untouched(self):
        meta = self.files.save_upload('existing.txt', '', b'keep')
        self.assertEqual(self.post(b'{')[0], 400)
        self.assertEqual(self.post(b'[]')[0], 400)
        self.assertEqual(self.post(b'{}')[0], 400)
        self.assertEqual(self.post(b'{}', length=65_000_001)[0], 413)
        self.assertEqual(self.files.load_raw(meta['id'])[1], b'keep')


if __name__ == '__main__':
    unittest.main()
