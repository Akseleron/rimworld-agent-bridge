"""Проверки stdio и точек отмены без игры, сети, компилятора и реального дескриптора."""
import io
import json
from pathlib import Path
import sys
import threading
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb
from rwb_mcp import Session


def message(method, **fields):
    return (json.dumps(dict(jsonrpc='2.0', method=method, **fields)) + '\n').encode()


def tool(rid, cmd='state', **params):
    return message('tools/call', id=rid, params=dict(name='rimworld', arguments={'cmd': cmd}, **params))


def cancel(rid, **extra):
    return message('notifications/cancelled', params=dict(requestId=rid, **extra))


def replies(session):
    return [json.loads(line) for line in session.replies]


class Cancellation(unittest.TestCase):
    def setUp(self):
        self.s = Session('full')
        self.http = Mock(sock=None)
        self.reply = self.http.getresponse.return_value
        self.reply.status = 200
        self.reply.read.return_value = b'{"ok":true}'
        self.descriptor = Mock(return_value={'port': 1, 'token': 'fixture'})
        for ctx in (patch.object(rwb, 'descriptor', self.descriptor), patch.object(rwb, '_conn', None),
                    patch.object(rwb, '_conn_key', None), patch.object(rwb.http.client, 'HTTPConnection', return_value=self.http),
                    patch.object(rwb.subprocess, 'run', side_effect=AssertionError('unexpected process'))):
            ctx.start()
            self.addCleanup(ctx.stop)
        self.entered = threading.Event()
        self.resume = threading.Event()

    def hold(self):
        self.entered.set()
        if not self.resume.wait(2):
            raise AssertionError('barrier not released')

    def blocked(self, request):
        self.s.receive(request)
        job = next(iter(self.s.waiting.values()))
        worker = threading.Thread(target=self.s._worker, daemon=True)
        worker.start()
        self.addCleanup(self.finish_worker, worker)
        self.assertTrue(self.entered.wait(2))
        return job

    def finish_worker(self, worker):
        with self.s.cv:
            self.s.eof = True
            self.s.cv.notify_all()
        self.resume.set()
        worker.join(2)
        self.assertFalse(worker.is_alive())

    def release(self):
        self.resume.set()
        with self.s.cv:
            self.assertTrue(self.s.cv.wait_for(lambda: not self.s.waiting and self.s.active is None, 2))

    def test_queue_and_ping_during_http(self):
        self.reply.read.side_effect = lambda: self.hold() or b'{"ok":true}'
        first = self.blocked(tool(1))
        self.s.receive(tool(2, 'save'))
        second = self.s.waiting[2]
        self.s.receive(cancel(2))
        self.s.receive(cancel(2))
        self.s.receive(message('ping', id=0))
        self.assertEqual(second.terminal, 'withdrawn')
        self.assertEqual([r['id'] for r in replies(self.s)], [0])
        self.release()
        self.s.receive(cancel(1))
        self.assertEqual(first.terminal, 'answered')
        self.assertEqual([r['id'] for r in replies(self.s)], [0, 1])
        self.http.request.assert_called_once()

    def test_cancel_before_post(self):
        self.descriptor.side_effect = lambda: self.hold() or self.descriptor.return_value
        job = self.blocked(tool('a', 'save'))
        self.s.receive(cancel('a'))
        self.release()
        self.assertEqual(job.terminal, 'withdrawn')
        self.http.request.assert_not_called()
        self.assertFalse(self.s.replies)

    def test_cancel_after_post_then_drain(self):
        self.reply.read.side_effect = lambda: self.hold() or b'{"ok":true}'
        job = self.blocked(tool(7, 'save'))
        self.s.receive(tool('7'))
        self.s.receive(cancel(7))
        self.assertEqual(job.terminal, 'outcomeUnknown')
        self.assertEqual(self.http.request.call_count, 1)
        self.release()
        self.assertEqual(job.terminal, 'outcomeUnknown')
        self.assertEqual([r['id'] for r in replies(self.s)], ['7'])
        self.assertEqual([json.loads(c.args[2])['cmd'] for c in self.http.request.call_args_list], ['save', 'state'])

    def test_cancel_during_compile_prevents_exec(self):
        req = message('tools/call', id=4, params={'name': 'rimworld_eval', 'arguments': {'code': '1'}})
        with patch.object(rwb, 'compile_snippet', side_effect=lambda *a, **k: self.hold() or ('fake.dll', None)):
            job = self.blocked(req)
            self.s.receive(cancel(4))
            self.release()
        self.assertEqual(job.terminal, 'withdrawn')
        self.descriptor.assert_not_called()
        self.http.request.assert_not_called()
        self.assertFalse(self.s.replies)

    def test_notification_shapes_progress_and_typed_ids(self):
        for rid in (0, 1, '1'):
            self.s.receive(tool(rid, _meta={'progressToken': 'progress-' + str(rid)}))
        for rid in (False, True, 1.0, None, {}, [], 'progress-1'):
            self.s.receive(cancel(rid))
        self.s.receive(cancel(1, reason=0))
        self.s.receive(message('notifications/progress', params={'progressToken': 1, 'progress': 1}))
        self.s.receive(message('tools/call', params={'name': 'rimworld', 'arguments': {'cmd': 'save'}}))
        self.assertEqual(list(self.s.waiting), [0, 1, '1'])
        self.assertFalse(self.s.replies)
        self.s.receive(message('notifications/cancelled', id=5, params={'requestId': 0}))
        self.s.receive(cancel('1'))
        self.s.receive(cancel(1))
        self.assertEqual(list(self.s.waiting), [0])
        self.assertEqual(replies(self.s)[0]['error']['code'], -32601)

    def test_duplicate_invalid_and_retired_ids(self):
        self.s.receive(tool('x'))
        original = self.s.waiting['x']
        for rid in ('x', True, None, 3.5, [], {}):
            self.s.receive(tool(rid))
        self.assertIs(self.s.waiting['x'], original)
        self.s.receive(cancel('x'))
        self.s.receive(tool('x'))
        self.assertFalse(self.s.waiting)
        self.assertEqual([(r['id'], r['error']['code']) for r in replies(self.s)], [(None, -32600)] * 7)
        other = Session('full')
        other.receive(tool('x'))
        self.s.receive(cancel('x'))
        self.assertIn('x', other.waiting)

    def test_version_initialize_and_task_capabilities(self):
        self.s.receive(message('initialize', id=0, params={'protocolVersion': '2099-01-01', 'clientInfo': {'name': 'A'}}))
        self.s.receive(cancel(0))
        self.s.receive(message('notifications/initialized'))
        self.s.receive(message('initialize', id=1, params={'clientInfo': {'name': 'B'}}))
        self.s.receive(message('tasks/cancel', id=2, params={'taskId': '0'}))
        self.s.receive(tool(3, task={}))
        init, repeated, task, augmented = replies(self.s)
        self.assertEqual(init['result']['protocolVersion'], '2025-06-18')
        self.assertNotIn('tasks', init['result']['capabilities'])
        self.assertEqual(self.s.client, 'mcp:A')
        self.assertEqual([r['error']['code'] for r in (repeated, task, augmented)], [-32602, -32601, -32602])
        self.assertFalse(self.s.waiting)

    def test_queue_and_history_limits(self):
        self.s.MAX_WAITING = 2
        for i in range(10):
            self.s.receive(tool(i))
            self.s.receive(cancel(i))
            self.assertEqual((len(self.s.waiting), self.s.wait_bytes), (0, 0))
        self.s.receive(tool(10))
        self.s.receive(tool(11))
        self.s.receive(tool(12))
        self.assertEqual(list(self.s.waiting), [10, 11])
        self.assertEqual(replies(self.s)[0]['error']['code'], -32000)
        self.s.MAX_IDS = len(self.s.ids)
        self.s.receive(tool(13))
        self.assertTrue(self.s.eof)
        self.assertNotIn(13, self.s.ids)

    def test_output_overflow_aborts_pending(self):
        self.s.receive(tool(1, 'save'))
        job = self.s.waiting[1]
        self.s.MAX_REPLY_BYTES = 1
        self.s.receive(message('ping', id=2))
        self.assertTrue(self.s.stopped)
        self.assertEqual(job.terminal, 'withdrawn')
        self.assertFalse(self.s.waiting)
        self.assertFalse(self.s.replies)

    def test_eof_drains_accepted_requests(self):
        output = io.BytesIO()
        source = io.BytesIO(tool(0) + tool('0') + message('ping', id=2))
        self.s.run(source, output)
        ids = [json.loads(line)['id'] for line in output.getvalue().splitlines()]
        self.assertCountEqual(ids, [0, '0', 2])
        self.assertEqual(self.http.request.call_count, 2)

    def test_initialized_eof_withdraws_queue_before_send(self):
        self.s.receive(message('initialize', id=0, params={'protocolVersion': '2025-06-18'}))
        self.descriptor.side_effect = lambda: self.hold() or self.descriptor.return_value
        job = self.blocked(tool(1, 'save'))
        self.s.receive(tool('next', 'load'))
        queued = self.s.waiting['next']
        self.s._read(io.BytesIO())
        self.release()
        self.assertEqual((job.terminal, queued.terminal), ('withdrawn', 'withdrawn'))
        self.assertEqual([r['id'] for r in replies(self.s)], [0])
        self.http.request.assert_not_called()

    def test_eof_after_post_does_not_confirm_cancellation(self):
        self.s.receive(message('initialize', id=0, params={'protocolVersion': '2025-06-18'}))
        self.reply.read.side_effect = lambda: self.hold() or b'{"ok":true}'
        job = self.blocked(tool(1, 'save'))
        self.s._read(io.BytesIO())
        self.release()
        self.assertEqual(job.terminal, 'outcomeUnknown')
        self.http.request.assert_called_once()
        self.assertEqual([r['id'] for r in replies(self.s)], [0])

    def test_unterminated_line_cannot_start_action(self):
        self.s.run(io.BytesIO(tool(1, 'save').rstrip()), io.BytesIO())
        self.http.request.assert_not_called()

    def test_late_cancel_during_write_keeps_committed_result(self):
        self.s.receive(tool(0))
        job = self.s.waiting[0]
        output = Mock()
        def write(line):
            self.s.receive(cancel(0))
            return len(line)
        output.write.side_effect = write
        self.s.run(io.BytesIO(), output)
        self.assertEqual(job.terminal, 'answered')
        output.write.assert_called_once()
        self.assertEqual(json.loads(output.write.call_args.args[0])['id'], 0)

    def test_partial_stdout_or_flush_does_not_retry(self):
        for partial in (True, False):
            with self.subTest(partial=partial):
                s = Session('full')
                output = Mock()
                output.write.side_effect = lambda line: 1 if partial else len(line)
                output.flush.side_effect = BrokenPipeError()
                s.run(io.BytesIO(message('ping', id=0) + message('ping', id=1)), output)
                output.write.assert_called_once()
                self.assertEqual(output.flush.call_count, int(not partial))
                self.assertTrue(s.stopped)

    def test_unconfirmed_result_without_repeat(self):
        for status, body in [(504, b'{"ok":false}'), (200, b''), (200, b'{')]:
            with self.subTest(status=status, body=body):
                self.http.reset_mock()
                self.reply.status = status
                self.reply.read.return_value = body
                output = io.BytesIO()
                Session('full').run(io.BytesIO(tool(4, 'save')), output)
                result = json.loads(output.getvalue())['result']
                self.assertTrue(result['isError'])
                self.assertTrue(json.loads(result['content'][0]['text'])['outcomeUnknown'])
                self.http.request.assert_called_once()
