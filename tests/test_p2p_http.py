"""Verify room selection survives the local JSON boundary, without starting a peer."""
from email.message import Message
from io import BytesIO
import json
from types import SimpleNamespace
import unittest
from unittest.mock import Mock

from app import Handler


class RoomRequestTests(unittest.TestCase):
    def dispatch(self, endpoint, method, fields, *, stale=False):
        engine = Mock()
        operation = getattr(engine, method)
        if stale:
            operation.side_effect = ValueError('房间已切换')
        else:
            operation.return_value = {'ok': True}
        handler = Handler.__new__(Handler)
        handler.server = SimpleNamespace(server_port=12345, token='local-test',
                                         workbench=SimpleNamespace(), p2p=engine)
        handler.path = '/api/p2p/' + endpoint
        body = json.dumps(fields).encode()
        handler.headers = Message()
        handler.headers['Host'] = '127.0.0.1:12345'
        handler.headers['X-Workbench-Token'] = 'local-test'
        handler.headers['Content-Type'] = 'application/json'
        handler.headers['Content-Length'] = str(len(body))
        handler.rfile = BytesIO(body)
        handler.send_bytes = Mock()
        handler.do_POST()
        handler.send_bytes.assert_called_once()
        operation.assert_called_once()
        status, response, _ = handler.send_bytes.call_args.args
        return status, json.loads(response), operation.call_args.kwargs

    def test_preserve_room_identity_including_initial_version_and_legacy_clients(self):
        for endpoint, method, data in (
            ('send', 'send_chat_message', dict(content='测试', human_only=True)),
            ('upload', 'send_file_attachment', dict(data_b64='YWJj', name='file.txt', human_only=True)),
            ('invoke', 'invoke_ai', dict(target_node_id='peer', cli_id='mock', question='检查')),
        ):
            for target in ({}, dict(room_id='', room_version=0), dict(room_id='B', room_version=2)):
                with self.subTest(endpoint=endpoint, room=target):
                    status, result, args = self.dispatch(endpoint, method, {**data, **target})
                    self.assertEqual(status, 200)
                    self.assertTrue(result['ok'])
                    self.assertEqual(args['room_id'], target.get('room_id'))
                    self.assertEqual(args['room_version'], target.get('room_version'))
                    if endpoint != 'invoke':
                        self.assertTrue(args['human_only'])
                    if endpoint == 'upload':
                        self.assertEqual(args['raw_bytes'], b'abc')

    def test_changed_room_returns_error_without_falling_back_to_current_room(self):
        status, result, _ = self.dispatch('send', 'send_chat_message',
                                           dict(content='测试', room_id='A', room_version=1), stale=True)
        self.assertEqual(status, 400)
        self.assertEqual(result['error'], '房间已切换')

