"""Автономные проверки подтверждения записи stdio, без потоков, сети и файлов игры."""
import io
import json
from pathlib import Path
import sys
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb
import rwb_guided as guided
import rwb_mcp as mcp

KEY = 'b' * 32
ORDER = (KEY, 'Human42', True)


class DeliveryTests(unittest.TestCase):
    def setUp(self):
        self.s = mcp.Session('player', enable_guided=True)
        self.s.initialized = True
        self.posts = []
        self.cancel_during_http = False
        self.observed_tick = 1
        self.receipt_fields = dict(tick=1)
        fake = patch.object(rwb, 'call', side_effect=self.http)
        fake.start()
        self.addCleanup(fake.stop)

    def http(self, payload, agent, before_send):
        before_send()
        cmd = payload['cmd']
        self.posts.append(cmd)
        if self.cancel_during_http:
            self.s.cancel({'requestId': self.s.active.rid})
        if cmd == 'state':
            data = dict(api=1, keyProfile='player', fairPlay=True, readOnly=False, loading=False,
                        version='1.1.15', protocol='rwb-1', programState='Playing', map=0,
                        tick=1, context=KEY, speed='Paused')
        elif cmd == 'care':
            data = dict(context=KEY, tick=self.observed_tick, actors=[dict(id='Human42', drafted=False)],
                        report=dict(medical=[], food=dict(storedNutrition=1, starving=[])), more=False)
        elif cmd == 'verify':
            data = dict(id='Human42', drafted=True, requested=True, satisfied=True, outcomeUnknown=False)
            data.update(self.receipt_fields)
        else:
            data = dict(id='Human42', drafted=True, outcomeUnknown=True)
        return dict(ok=True, result=dict(guided=data))

    def queue(self, rid, name, **args):
        params = dict(name=name, arguments=args)
        self.s.receive(json.dumps(dict(jsonrpc='2.0', id=rid, method='tools/call', params=params)).encode())

    def dispatch(self):
        s = self.s
        _, job = s.waiting.popitem(last=False)
        s.wait_bytes -= job.size
        s.active = job
        line = s._execute(job)
        with s.cv:
            s._finish(job, line)
            s.active = None

    def read(self, rid, view):
        args = {} if view == 'state' else {'context': KEY}
        self.queue(rid, guided.READ, view=view, **args)
        self.dispatch()

    def write(self, output=None):
        line = self.s.replies.popleft()
        self.s.reply_bytes -= len(line)
        self.s._write_line(output or io.BytesIO(), line)
        return json.loads(line)

    def receipt(self):
        self.s.context = KEY
        self.s.care_tick = 1
        self.s.pending_order = ORDER
        self.read(1, 'verify')
        self.assertEqual(self.s.pending_order, ORDER)

    def test_state_and_care_apply_only_after_matching_flush(self):
        self.s.receive(b'{"jsonrpc":"2.0","id":9,"method":"ping"}')
        self.read(1, 'state')
        self.assertEqual(self.write()['id'], 9)
        self.assertIsNone(self.s.context)
        self.write()
        self.assertEqual(self.s.context, KEY)
        self.read(2, 'care')
        self.assertFalse(self.s.actors)
        self.assertIsNone(self.s.care_tick)
        output = Mock()
        output.write.side_effect = len
        output.flush.side_effect = lambda: self.assertFalse(self.s.actors)
        self.write(output)
        self.assertEqual(self.s.actors, {'Human42': False})
        self.assertEqual(self.s.care_tick, 1)

    def unconfirmed_order(self, tick):
        self.read(1, 'state')
        self.write()
        self.observed_tick = tick
        self.read(2, 'care')
        self.assertTrue(self.write()['result']['structuredContent']['ok'])
        self.queue(3, guided.DRAFT, context=KEY, id='Human42', on=True)
        self.dispatch()
        self.assertTrue(self.write()['result']['structuredContent']['outcomeUnknown'])
        self.assertEqual(self.s.pending_order, ORDER)

    def test_bad_receipt_tick_cannot_confirm_or_release(self):
        self.unconfirmed_order(42)
        invalid = [{}, *[dict(tick=t) for t in (41, None, False, '42', 42.0, 2**31)]]
        for rid, fields in enumerate(invalid, 4):
            with self.subTest(fields=fields):
                self.receipt_fields = fields
                self.read(rid, 'verify')
                reply = self.write()['result']
                self.assertTrue(reply['isError'])
                data = json.loads(guided.model_text(reply))
                self.assertEqual(data['code'], 'outcome_unknown')
                self.assertTrue(data['outcomeUnknown'])
                self.assertNotIn('result', data)
                self.assertEqual(self.s.pending_order, ORDER)
        self.read(20, 'state')
        self.assertEqual(self.write()['result']['structuredContent']['code'], 'verification_required')
        self.receipt_fields = dict(tick=43, drafted=False, satisfied=False)
        self.read(21, 'verify')
        self.assertEqual(self.s.pending_order, ORDER)
        data = self.write()['result']['structuredContent']
        self.assertTrue(data['ok'])
        self.assertIs(data['result']['satisfied'], False)
        self.assertIs(data['result']['outcomeUnknown'], False)
        self.assertIsNone(self.s.pending_order)
        self.assertEqual(self.posts, ['state', 'care', 'draft'] + ['verify'] * (len(invalid) + 1))

    def test_zero_tick_is_valid(self):
        self.unconfirmed_order(0)
        self.receipt_fields = dict(tick=0)
        self.read(4, 'verify')
        self.assertTrue(self.write()['result']['structuredContent']['result']['satisfied'])
        self.assertIsNone(self.s.pending_order)

    def test_bad_care_tick_cannot_authorize(self):
        self.read(1, 'state')
        self.write()
        self.observed_tick = False
        self.read(2, 'care')
        self.assertTrue(self.write()['result']['isError'])
        self.assertFalse(self.s.actors)
        self.assertIsNone(self.s.care_tick)

    def test_cancelled_care_cannot_authorize_queued_order(self):
        self.s.context = KEY
        self.s.order_blocked = None
        self.cancel_during_http = True
        self.queue(1, guided.READ, view='care', context=KEY)
        self.queue(2, guided.DRAFT, context=KEY, id='Human42', on=True)
        self.dispatch()
        self.assertFalse(self.s.replies)
        self.dispatch()
        self.assertEqual(self.posts, ['care'])
        self.assertFalse(self.s.actors)

    def test_failed_flush_cannot_apply_state(self):
        self.read(1, 'state')
        output = Mock()
        output.write.side_effect = len
        output.flush.side_effect = BrokenPipeError()
        with self.assertRaises(BrokenPipeError):
            self.write(output)
        self.assertIsNone(self.s.context)

    def test_partial_verify_write_and_reentrant_order(self):
        self.receipt()
        def partial(line):
            self.queue(2, 'rimworld', cmd='draft', args={'ids': ['Human42']})
            self.dispatch()
            return len(line) - 1
        output = Mock()
        output.write.side_effect = partial
        with self.assertRaises(BrokenPipeError):
            self.write(output)
        output.flush.assert_not_called()
        self.assertEqual(self.s.pending_order, ORDER)
        self.assertEqual(self.posts, ['verify'])

    def test_verify_flush_failure_keeps_order_pending(self):
        self.receipt()
        output = Mock()
        output.write.side_effect = len
        output.flush.side_effect = BrokenPipeError()
        with self.assertRaises(BrokenPipeError):
            self.write(output)
        self.assertEqual(self.s.pending_order, ORDER)

    def test_verify_cancel_during_flush_keeps_order_pending(self):
        self.receipt()
        output = Mock()
        output.write.side_effect = len
        output.flush.side_effect = lambda: self.s.cancel({'requestId': 1})
        self.write(output)
        self.assertEqual(self.s.pending_order, ORDER)
        self.read(2, 'verify')
        self.write()
        self.assertIsNone(self.s.pending_order)

    def test_eof_during_flush_keeps_order_pending(self):
        self.receipt()
        output = Mock()
        output.write.side_effect = len
        output.flush.side_effect = lambda: self.s._read(io.BytesIO())
        self.write(output)
        self.assertEqual(self.s.pending_order, ORDER)

    def test_order_received_before_flush_cannot_use_confirmation(self):
        self.receipt()
        output = Mock()
        output.write.side_effect = len
        output.flush.side_effect = lambda: self.queue(2, 'rimworld', cmd='draft', args={'ids': ['Human42']})
        self.write(output)
        self.assertIsNone(self.s.pending_order)
        self.dispatch()
        self.assertEqual(self.posts, ['verify'])

    def test_reply_flushed_during_argument_validation(self):
        self.receipt()
        original = mcp.tool_params
        def delayed(*args):
            self.write()
            return original(*args)
        with patch.object(mcp, 'tool_params', side_effect=delayed):
            self.queue(2, 'rimworld', cmd='draft', args={'ids': ['Human42']})
        self.dispatch()
        self.assertEqual(self.posts, ['verify'])

    def test_nested_uncertainty_requires_verification(self):
        self.s.context = KEY
        self.s.order_blocked = None
        self.s.actors = {'Human42': False}
        self.queue(1, guided.DRAFT, context=KEY, id='Human42', on=True)
        self.dispatch()
        result = self.write()['result']['structuredContent']
        self.assertFalse(result['ok'])
        self.assertTrue(result['outcomeUnknown'])
        self.assertEqual(self.s.pending_order, ORDER)
