"""Room transitions with in-memory peers. No network, pairing, devices or tools."""
from io import BytesIO
from pathlib import Path
from types import SimpleNamespace
import time
import unittest
from unittest.mock import AsyncMock, Mock, patch

import p2p_iroh as p2p


def run_immediate(coro, **kwargs):
    """All test transports complete synchronously, without creating a socket-backed loop."""
    try:
        coro.send(None)
    except StopIteration as result:
        return result.value
    finally:
        coro.close()
    raise AssertionError('test attempted to wait on an external resource')


async def serial(*tasks, **kwargs):
    for task in tasks:
        await task


class RoomLifecycleTests(unittest.TestCase):
    def setUp(self):
        self.outbox = []
        self.addCleanup(lambda: [c.close() for c in self.outbox])
        service = p2p.P2pChatService
        with (patch.object(Path, 'mkdir'), patch.object(service, '_load_or_init_config', return_value={}),
              patch.object(service, '_load_or_create_secret_key', return_value=b''),
              patch.object(service, '_load_trusted_peers', return_value={'known': {}}),
              patch.object(p2p, 'RemoteCliSerialQueue'), patch.object(p2p, 'ensure_sandbox_dir'),
              patch.object(p2p.atexit, 'register')):
            self.svc = s = service(Path('test-fixture'))
        transport = self.enterContext(patch.object(p2p, 'iroh', Mock()))
        transport.EndpointTicket.from_addr.return_value = 'fake-endpoint'
        self.enterContext(patch.object(p2p.asyncio, 'gather', serial))
        self.writes = self.enterContext(patch.object(p2p, '_write_frame', AsyncMock()))
        self.cli = self.enterContext(patch.object(p2p, 'execute_cli_sandboxed', Mock()))
        self.cli.return_value = SimpleNamespace(text='mock output', artifacts=[])
        s._loop = SimpleNamespace(call_soon_threadsafe=lambda f, *args: f(*args), is_running=lambda: True)
        s._run_sync = run_immediate
        s._submit_coro = self.outbox.append
        s._endpoint = Mock()
        s._ensure_endpoint_async = AsyncMock(return_value=s._endpoint)
        s._current_sandbox_state = Mock(return_value={'active_mode': 'test'})
        s._emit_ui = Mock()
        s.list_peers = s.list_available_ais = Mock(return_value=[])
        s._save_config = s._save_trusted_peers = Mock()
        s.get_status = Mock(return_value={})
        s._node_id = 'self'
        self.initial = s.create_room_ticket()
        self.peer = self.add_peer()
        self.retry = s._reconnect_tasks['other'] = Mock()
        s._known_peer_tickets['old'] = 'stale'
        s._connecting_nodes.add('connecting')
        s._append_message(dict(messageId='old', roomId=s._room_id, content='old room'))
        s._mark_seen('old')
        self.pending = Mock()
        self.pending.done.return_value = False
        s._pending_approvals['a'] = p2p._PendingApproval('a', 'visitor', 'test', '', time.time(),
                                                          time.time() + 40, self.pending)
        s._files_by_id['old'] = {'fileId': 'old'}
        s._incoming_files['old'] = Mock()

    def add_peer(self):
        peer = p2p.PeerSession('peer', 'test', 'stub', Mock(), Mock(), Mock())
        self.svc._peers[peer.node_id] = peer
        return peer

    def assert_detached(self):
        s = self.svc
        for state in (s._peers, s._reconnect_tasks, s._connecting_nodes, s._known_peer_tickets,
                      s._pending_approvals, s._messages, s._messages_by_id, s._seen_set, s._seen_ids,
                      s._files_by_id, s._incoming_files):
            self.assertFalse(state)
        self.retry.cancel.assert_called_once()
        self.pending.set_result.assert_called_once_with(False)
        self.peer.conn.close.assert_called_once()
        self.assertEqual(s._trusted_peers, {'known': {}})
        with self.assertRaises(ValueError):
            s.decide_join_approval('a', allow=True)

    def test_reset_ends_old_room_and_refuses_old_approvals(self):
        result = self.svc.create_room_ticket(reset_room=True)
        self.assertNotEqual(result['room_id'], self.initial['room_id'])
        self.assert_detached()

    def test_leave_releases_room_scoped_state(self):
        self.svc.leave_room()
        self.assert_detached()
        self.assertIsNone(self.svc._active_pin)

    def test_refresh_retains_room_and_existing_participants(self):
        result = self.svc.create_room_ticket()
        self.assertEqual(result['room_id'], self.initial['room_id'])
        self.assertEqual(result['room_version'], self.initial['room_version'])
        self.assertIs(self.svc._peers['peer'], self.peer)
        self.assertIn('old', self.svc._messages_by_id)
        self.assertIn('a', self.svc._pending_approvals)
        self.retry.cancel.assert_not_called()
        self.peer.conn.close.assert_not_called()

    def test_joining_with_same_name_and_id_but_different_key_detaches_previous_room(self):
        ticket = dict(roomId=self.initial['room_id'], roomKey='another', endpointTicket='fake')
        self.svc._connect_to_ticket_async = AsyncMock(return_value=Mock())
        self.svc.join_room_by_ticket(p2p.encode_room_ticket(ticket))
        self.assert_detached()
        self.assertIsNone(self.svc._active_pin)
        with self.assertRaises(ValueError):
            self.svc.send_chat_message('old', human_only=True, room_id=self.initial['room_id'],
                                       room_version=self.initial['room_version'])

    def test_replaced_peer_and_mismatched_room_frames_are_ignored(self):
        self.svc.create_room_ticket(reset_room=True)
        current = self.add_peer()
        frames = [dict(type='CHAT_MESSAGE', messageId='late', content='old'),
                  dict(type='AI_STREAM_CHUNK', messageId='late', chunk='old'),
                  dict(type='AI_STREAM_DONE', messageId='late', content='old'),
                  dict(type='AI_ERROR', messageId='late', error='old')]
        for frame in frames:
            run_immediate(self.svc._dispatch_peer_frame(self.peer, frame))
            run_immediate(self.svc._dispatch_peer_frame(current, dict(frame, roomId=self.initial['room_id'])))
        self.assertFalse(self.svc._messages)
        self.assertFalse(self.outbox)
        self.writes.assert_not_awaited()
        run_immediate(self.svc._dispatch_peer_frame(current, dict(frames[0], roomId=self.svc._room_id)))
        self.assertEqual(len(self.svc._messages), 1)

    def test_delayed_text_and_upload_cannot_broadcast_to_next_room(self):
        self.svc.send_chat_message('old text', human_only=True)
        with (patch.object(Path, 'open', side_effect=lambda *a, **kw: BytesIO(b'file')),
              patch.object(Path, 'write_bytes', return_value=4)):
            self.svc.send_file_attachment(raw_bytes=b'file', file_name='old.txt', mime_type='text/plain')
            self.svc.create_room_ticket(reset_room=True)
            self.add_peer()
            while self.outbox:
                run_immediate(self.outbox.pop(0))
        self.writes.assert_not_awaited()
        self.assertFalse(self.svc._messages)

    def test_expired_approval_cannot_change_trust(self):
        self.svc._pending_approvals['a'].expires_at = time.time() - 1
        with self.assertRaises(ValueError):
            self.svc.decide_join_approval('a', allow=True)
        self.assertEqual(self.svc._trusted_peers, {'known': {}})

    def test_current_approval_still_works_once(self):
        result = self.svc.decide_join_approval('a', allow=True)
        self.assertTrue(result['allowed'])
        self.pending.set_result.assert_called_once_with(True)
        self.assertIn('visitor', self.svc._trusted_peers)
        with self.assertRaises(ValueError):
            self.svc.decide_join_approval('a', allow=True)

    def test_queued_reply_does_not_execute_after_switch(self):
        cli_id = next(iter(p2p.CLI_CATALOG))
        self.svc._config['shared_clis'] = [cli_id]
        frame = dict(type='AI_INVOKE', cliId=cli_id, messageId='placeholder', requestId='mock',
                     roomId=self.svc._room_id, targetNodeId='self', question='old')
        run_immediate(self.svc._dispatch_peer_frame(self.peer, frame))
        callback = self.svc._remote_queue.enqueue.call_args.args[0]
        self.svc.create_room_ticket(reset_room=True)
        callback()
        self.cli.assert_not_called()
        self.assertFalse(self.svc._messages)

    def test_first_send_returns_binding_for_remaining_batch_and_rejects_stale_bindings(self):
        s = self.svc
        s.leave_room()
        version = s._room_version
        first = s.send_chat_message('hello', human_only=True, room_id='', room_version=version)
        bound = dict(room_id=first['room_id'], room_version=first['room_version'])
        self.assertEqual(bound['room_version'], version + 1)
        self.assertEqual(bound['room_id'], s._room_id)
        with (patch.object(Path, 'open', side_effect=lambda *a, **kw: BytesIO(b'file')),
              patch.object(Path, 'write_bytes', return_value=4)):
            result = s.send_file_attachment(raw_bytes=b'file', file_name='test.txt', mime_type='text/plain', **bound)
        self.assertEqual((result['room_id'], result['room_version']), (s._room_id, s._room_version))
        s.create_room_ticket(reset_room=True)
        with self.assertRaises(ValueError):
            s.send_chat_message('late', human_only=True, **bound)
        with self.assertRaises(ValueError):
            s.invoke_ai(target_node_id='peer', cli_id=next(iter(p2p.CLI_CATALOG)), question='late', **bound)
        with patch.object(Path, 'write_bytes') as write, self.assertRaises(ValueError):
            s.send_file_attachment(raw_bytes=b'new', **bound)
        write.assert_not_called()
        self.assertFalse(s._messages)

    def test_switch_during_file_metadata_send_drops_remaining_chunks(self):
        def switch(stream, msg):
            if msg.get('stage') == 'meta':
                self.svc.create_room_ticket(reset_room=True)
                self.add_peer()
        self.writes.side_effect = switch
        with (patch.object(Path, 'open', side_effect=lambda *a, **kw: BytesIO(b'file')),
              patch.object(Path, 'write_bytes', return_value=4)):
            self.svc.send_file_attachment(raw_bytes=b'file', file_name='old.txt', mime_type='text/plain')
            run_immediate(self.outbox.pop())
        self.writes.assert_awaited_once()
        self.assertIs(self.writes.call_args.args[0], self.peer.send_stream)
        self.assertFalse(self.svc._files_by_id)

    def test_upload_that_finishes_hashing_after_switch_cannot_attach_to_new_room(self):
        def reading(*args, **kwargs):
            self.svc.create_room_ticket(reset_room=True)
            return BytesIO(b'file')
        with (patch.object(Path, 'open', side_effect=reading), patch.object(Path, 'write_bytes', return_value=4),
              self.assertRaises(ValueError)):
            self.svc.send_file_attachment(raw_bytes=b'file', file_name='old.txt', mime_type='text/plain')
        self.assertFalse(self.svc._files_by_id)
        self.assertFalse(self.svc._messages)
        self.assertFalse(self.outbox)

    def test_stale_registration_cannot_restore_old_peer_or_its_trust(self):
        s = self.svc
        version = self.initial['room_version']
        delayed = p2p.PeerSession('late', 'old', 'stub', Mock(), Mock(), Mock())
        s.create_room_ticket(reset_room=True)
        self.assertIsNone(s._build_hello_frame(version))
        self.assertFalse(run_immediate(s._register_peer(delayed, version, trust_host=True)))
        self.assertNotIn('late', s._trusted_peers)
        self.assertFalse(s._peers)
        delayed.conn.close.assert_called_once()

    def test_late_disconnect_does_not_notify_or_reconnect_on_behalf_of_replacement(self):
        s = self.svc
        s.create_room_ticket(reset_room=True)
        replacement = self.add_peer()
        s._emit_ui.reset_mock()
        with patch.object(p2p, '_read_frame', AsyncMock(return_value=None)), patch.object(s, '_schedule_reconnect') as retry:
            run_immediate(s._peer_read_loop(self.peer))
        retry.assert_not_called()
        s._emit_ui.assert_not_called()
        self.assertIs(s._peers['peer'], replacement)

    def test_previous_retry_finishing_cannot_remove_a_new_retry(self):
        old = Mock()
        def schedule(coro):
            coro.close()
            return old
        with patch.object(p2p.asyncio, 'create_task', side_effect=schedule):
            self.svc._schedule_reconnect('known', 'ticket', self.svc._room_version)
        callback = old.add_done_callback.call_args.args[0]
        self.svc.create_room_ticket(reset_room=True)
        replacement = self.svc._reconnect_tasks['known'] = Mock()
        callback(old)
        old.cancel.assert_called_once()
        self.assertIs(self.svc._reconnect_tasks['known'], replacement)

    def test_status_and_leave_report_current_version(self):
        s = self.svc
        del s.get_status
        with (patch.object(p2p, 'detect_available_clis', return_value=[]),
              patch.object(p2p, 'resolve_sandbox_proxy_url', return_value=''),
              patch.object(p2p, 'ensure_sandbox_dir', return_value='')):
            current = s.get_status()
            left = s.leave_room()
        self.assertEqual(current['room_version'], self.initial['room_version'])
        self.assertGreater(left['room_version'], current['room_version'])
        self.assertEqual(left['room_id'], '')

    def test_late_mesh_completion_does_not_clear_new_attempt(self):
        s = self.svc
        def switch(*args, **kwargs):
            s.create_room_ticket(reset_room=True)
            s._connecting_nodes.add('deferred')
        s._connect_to_ticket_async = AsyncMock(side_effect=switch)
        run_immediate(s._mesh_connect_peer('deferred', 'stub', s._room_version))
        self.assertIn('deferred', s._connecting_nodes)

    def test_stale_stream_callbacks_and_finish_are_suppressed(self):
        def finish_after_switch(*args, **kwargs):
            self.svc.create_room_ticket(reset_room=True)
            kwargs['on_chunk']('old tokens')
            return SimpleNamespace(text='old completion', artifacts=[])
        self.cli.side_effect = finish_after_switch
        self.svc._run_ai_invoke_worker(dict(messageId='answer', question='old'), 'remote', self.svc._room_version)
        self.cli.assert_called_once()
        self.assertFalse(self.svc._messages)
        self.assertFalse(self.outbox)

    def test_ui_subscription_does_not_replay_pending_events_from_the_previous_room(self):
        s = self.svc
        del s._emit_ui
        events = s.subscribe()
        s._emit_ui('message', {'messageId': 'old'})
        s.create_room_ticket(reset_room=True)
        event = events.get_nowait()
        self.assertEqual(event['type'], 'status')
        self.assertEqual(event['room_version'], s._room_version)
        self.assertEqual(event['room_id'], s._room_id)
        self.assertTrue(events.empty())


if __name__ == '__main__':
    unittest.main()
