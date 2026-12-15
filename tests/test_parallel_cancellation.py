"""Batch and subagent lifecycle checks with no model or network."""
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import tempfile
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import subagent_pool as sub
import turbo_engine as turbo


class ParallelCancellationTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.manager = turbo.BatchMapReduceManager(self.root)
        self.workbench = SimpleNamespace(subagent_store=sub.SubagentConfigStore(self.root),
                                         _has_subagent_key=lambda *_: False)

    def start(self, runner, name='test', items=('a',), concurrency=1):
        return self.manager.start_batch(
            dict(map_prompt='summarize', reduce_enabled=False, items=list(items),
                 name=name, concurrency=concurrency),
            workbench=self.workbench, direct_runner=runner,
        )['id']

    def final(self, bid):
        worker = next((t for t in threading.enumerate() if t.name == 'starbot-batch-' + bid), None)
        if worker:
            worker.join(5)
            self.assertFalse(worker.is_alive())
        current = self.manager.get_batch(bid)
        self.assertTrue(current['finished_at'])
        return current

    def test_stop_keeps_earlier_success_and_failure_and_discards_late_output(self):
        entered, release = threading.Event(), threading.Event()
        calls = []
        def runner(stage, title, *_):
            calls.append(title)
            if title == 'bad':
                raise ValueError('bad input')
            if title == 'late':
                entered.set()
                release.wait(3)
            return 'answer-' + title
        bid = self.start(runner, items=['ready', 'bad', 'late', 'queued'])
        try:
            self.assertTrue(entered.wait(3))
            self.manager.cancel_batch(bid)
            self.manager.cancel_batch(bid)
            stopped = self.manager.get_batch(bid)
            # Simulate reopening before an uncooperative provider has returned.
            reopened = turbo.BatchMapReduceManager(self.root).get_batch(bid)
            release.wait(.04)
        finally:
            release.set()
            job = self.final(bid)
        self.assertEqual(calls, ['ready', 'bad', 'late'])
        self.assertIsNotNone(reopened)
        self.assertEqual(stopped, job)
        for state in (stopped, reopened, job, turbo.BatchMapReduceManager(self.root).get_batch(bid)):
            self.assertEqual(state['status'], 'cancelled')
            self.assertEqual([it['status'] for it in state['items']], ['done', 'failed', 'cancelled', 'cancelled'])
            self.assertEqual([it['output'] for it in state['items']], ['answer-ready', '', '', ''])
            self.assertEqual((state['succeeded'], state['failed'], state['cancelled'], state['completed']), (1, 1, 2, 4))
        self.assertNotIn('answer-late', self.manager.export_batch(bid)['content'])

    def test_legacy_stopped_items_are_not_reported_as_failures(self):
        bid = self.start(lambda *_: 'old', items=['a', 'b', 'c'])
        old = self.final(bid)
        old.pop('cancelled', None)
        old.update(status='cancelled', succeeded=1, failed=2)
        old['items'][1].update(status='failed', output='', error='bad')
        old['items'][2].update(status='cancelled', output='', error='已取消')
        self.manager.path.write_text(json.dumps([old]), encoding='utf8')
        manager = turbo.BatchMapReduceManager(self.root)
        row = manager.list_batches()[0]
        self.assertEqual((row['succeeded'], row['failed'], row['cancelled']), (1, 1, 1))
        self.assertNotIn('失败原因：已取消', manager.export_batch(bid)['content'])

    def test_batch_cancel_interrupts_backoff(self):
        waiting = threading.Event()
        def busy(*_):
            raise sub.ProviderError('HTTP 429')
        def jitter(*_):
            waiting.set()
            return .35
        with patch.object(turbo.random, 'uniform', jitter):
            bid = self.start(busy)
            self.assertTrue(waiting.wait(3))
            self.manager.cancel_batch(bid)
            worker = next((t for t in threading.enumerate() if t.name == 'starbot-batch-' + bid), None)
            if worker:
                worker.join(.55)
            prompt = not worker or not worker.is_alive()
            job = self.final(bid)
        self.assertTrue(prompt, 'Retry backoff delayed cancellation')
        self.assertEqual((job['succeeded'], job['failed'], job['cancelled']), (0, 0, 1))

    def test_two_saves_same_second_keep_newer_batch_first(self):
        entered, release = threading.Event(), threading.Event()
        writing, overlapped = threading.Lock(), threading.Event()
        save = turbo.atomic_write
        def slow_save(*args):
            if not writing.acquire(blocking=False):
                overlapped.set()
                writing.acquire()
            try:
                if not entered.is_set():
                    entered.set()
                    release.wait(3)
                save(*args)
            finally:
                writing.release()
        with patch.object(turbo, 'atomic_write', slow_save), patch.object(turbo, '_now_iso', lambda: 'same-second'):
            a = self.start(lambda *_: 'a', 'first')
            self.assertTrue(entered.wait(3))
            try:
                b = self.start(lambda *_: 'b', 'second')
                overlapped.wait(.15)
            finally:
                release.set()
            self.final(a)
            self.final(b)
        self.assertFalse(overlapped.is_set(), 'older snapshots must not replace newer ones')
        for manager in (self.manager, turbo.BatchMapReduceManager(self.root)):
            self.assertEqual([j['id'] for j in manager.list_batches()], [b, a])

    def test_subagent_stops_waiters_and_ignores_late_success_and_failure(self):
        cancel, release = threading.Event(), threading.Event()
        ready = threading.Barrier(3)
        gate = sub.SubagentConcurrencyGate(2)
        calls, logs, live = [], [], []
        def step(role, *_):
            calls.append(role.id)
            ready.wait(3)
            release.wait(3)
            if role.id == calls[0]:
                raise sub.ProviderError('stopped')
            return {'text': 'late output'}
        with ThreadPoolExecutor(max_workers=1) as pool:
            task = pool.submit(sub.run_parallel_subagents, ['x'] * 8,
                               config=dict(provider='ollama', max_concurrency=8),
                               call_step=step, local=True, global_gate=gate,
                               cancel_check=cancel.is_set, log=lambda *line: logs.append(line),
                               live_cb=live.append)
            try:
                ready.wait(3)
                cancel.set()
            finally:
                release.set()
            result = task.result(4)
        self.assertEqual(len(calls), 2)
        self.assertEqual(gate._active, 0)
        self.assertEqual((result['succeeded'], result['failed'], result['cancelled']), (0, 0, 8))
        self.assertTrue(all(it['cancelled'] and not it['output'] for it in result['results']))
        self.assertEqual({it['status'] for it in live[-1]['tasks']}, {'cancelled'})
        summary = json.loads(next(line[2] for line in logs if line[1] == 'subagent_summary'))
        self.assertEqual(summary['cancelled'], 8)
        self.assertEqual({it['status'] for it in summary['items']}, {'cancelled'})

    def test_subagent_cancel_interrupts_backoff(self):
        cancel, waiting = threading.Event(), threading.Event()
        def jitter(*_):
            waiting.set()
            return .35
        def busy(*_):
            raise sub.ProviderError('HTTP 429')
        with patch.object(sub.random, 'uniform', jitter), ThreadPoolExecutor(max_workers=1) as pool:
            future = pool.submit(sub.run_parallel_subagents, ['x'], config=dict(provider='ollama'),
                                 local=True, call_step=busy, cancel_check=cancel.is_set)
            self.assertTrue(waiting.wait(3))
            cancel.set()
            self.assertEqual(future.result(.55)['cancelled'], 1)


if __name__ == '__main__':
    unittest.main()
