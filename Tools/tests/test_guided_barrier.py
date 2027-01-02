"""Доставка строк по локальному каналу с управляемой остановкой писателя."""
import io
import json
import os
from pathlib import Path
import sys
import threading
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb
import rwb_guided as guided
import rwb_mcp as mcp

KEY = 'a' * 32
PAWN = 'Human123'


class BarrierTests(unittest.TestCase):
    def setUp(self):
        self.s = mcp.Session('player', enable_guided=True)
        self.s.initialized = True
        self.posts = []
        self.failure = None
        fake = patch.object(rwb, 'call', side_effect=self.http)
        fake.start()
        self.addCleanup(fake.stop)
        self.worker = threading.Thread(target=self.s._worker, daemon=True)
        self.worker.start()
        self.addCleanup(self.close)

    def close(self):
        with self.s.cv:
            self.s._stop()
        self.worker.join(2)
        self.assertFalse(self.worker.is_alive())

    def http(self, payload, agent, before_send):
        before_send()
        cmd = payload['cmd']
        self.posts.append(cmd)
        if cmd == 'state':
            data = dict(api=1, keyProfile='player', fairPlay=True, readOnly=False, loading=False,
                        version='1.1.15', protocol='rwb-1', programState='Playing', map=0,
                        tick=42, context=KEY, speed='Paused')
        elif cmd == 'care':
            data = dict(context=KEY, tick=42, actors=[dict(id=PAWN, drafted=False)], more=False,
                        report=dict(medical=[], food=dict(storedNutrition=50, starving=[])))
        elif cmd == 'draft':
            if self.failure:
                return dict(ok=False, error=self.failure)
            data = dict(id=PAWN, drafted=True)
        elif cmd == 'verify':
            data = dict(id=PAWN, tick=42, drafted=True, requested=True, satisfied=True, outcomeUnknown=False)
        else:
            raise AssertionError(cmd)
        return dict(ok=True, result=dict(guided=data))

    def submit(self, rid, view):
        if view == 'draft':
            name, args = guided.DRAFT, dict(context=KEY, id=PAWN, on=True)
        elif view == 'generic':
            name, args = 'rimworld', dict(cmd='draft', args=dict(ids=[PAWN], on=True))
        else:
            name, args = guided.READ, dict(view=view)
            if view != 'state':
                args['context'] = KEY
        params = dict(name=name, arguments=args)
        self.s.receive(json.dumps(dict(jsonrpc='2.0', id=rid, method='tools/call', params=params)).encode())

    def pop(self):
        with self.s.cv:
            self.assertTrue(self.s.cv.wait_for(lambda: self.s.replies, timeout=2))
            line = self.s.replies.popleft()
            self.s.reply_bytes -= len(line)
            return line

    def reply(self, rid, visible=None, *, phase='flush', fail=False):
        # Клиент читает всю строку и подаёт следующий запрос до возврата write/flush.
        # Никаких sleep. На момент обратного вызова _delivered ещё не выполнялся.
        line = self.pop()
        self.assertLess(len(line), 4096)
        rx, tx = os.pipe()
        with os.fdopen(rx, 'rb') as reader, os.fdopen(tx, 'wb', buffering=0) as writer:
            seen = []
            def read():
                msg = json.loads(reader.readline())
                self.assertEqual(msg['id'], rid)
                seen.append(json.loads(msg['result']['content'][0]['text']))
                if visible:
                    visible(seen[0])
            class Output:
                complete = False
                def write(self, data):
                    n = writer.write(data)
                    self.complete = data.endswith(b'\n')
                    if self.complete and phase == 'write':
                        read()
                    return n

                def flush(self):
                    writer.flush()
                    if self.complete and phase == 'flush':
                        read()
                    if self.complete and fail:
                        raise BrokenPipeError()
            self.s._write_line(Output(), line)
            self.assertEqual(len(seen), 1)
            return seen[0]

    def state(self):
        self.submit(1, 'state')
        self.assertTrue(self.reply(1)['result']['canOrder'])

    def care(self):
        self.state()
        self.submit(2, 'care')

    def test_state_visible_before_write_returns(self):
        self.submit(1, 'state')
        def next_read(state):
            self.assertEqual(state['result']['context'], KEY)
            self.assertIsNone(self.s.context)
            self.submit(2, 'care')
        self.reply(1, next_read, phase='write')
        care = self.reply(2)
        self.assertTrue(care['ok'], (care, self.posts))
        self.assertEqual(self.posts, ['state', 'care'])

    def stale_or_revoked(self, phase, error, expected):
        self.failure = error
        self.care()
        def order(care):
            self.assertEqual(care['result']['actors'], [dict(id=PAWN, drafted=False)])
            self.assertFalse(self.s.actors)
            self.submit(3, 'draft')
            self.assertEqual(self.posts, ['state', 'care'])
        self.reply(2, order, phase=phase)
        result = self.reply(3)
        self.assertEqual(result['code'], expected, (result, self.posts))
        self.assertEqual(self.posts, ['state', 'care', 'draft'])

    def test_stale_after_visible_care_inside_write(self):
        self.stale_or_revoked('write', 'stale_context', 'stale_context')

    def test_stale_after_visible_care_inside_flush(self):
        self.stale_or_revoked('flush', 'stale_context', 'stale_context')

    def test_revocation_after_visible_care(self):
        self.stale_or_revoked('flush', 'client key expired or revoked', 'permission_denied')

    def test_one_order_then_verify_never_unblocks_early_mutation(self):
        self.care()
        def order(_):
            self.submit(3, 'draft')
            self.submit(4, 'draft')
        self.reply(2, order)
        self.assertTrue(self.reply(3)['ok'])
        self.assertFalse(self.reply(4)['ok'])
        self.submit(5, 'verify')
        def during_receipt(_):
            self.assertIsNotNone(self.s.pending_order)
            self.submit(6, 'generic')
            self.submit(7, 'draft')
        self.assertTrue(self.reply(5, during_receipt)['ok'])
        self.assertFalse(self.reply(6)['ok'])
        self.assertFalse(self.reply(7)['ok'])
        self.assertEqual(self.posts, ['state', 'care', 'draft', 'verify'])

    def test_cancel_visible_care(self):
        self.care()
        def cancel(_):
            self.submit(3, 'draft')
            self.s.cancel({'requestId': 2})
        self.reply(2, cancel)
        self.assertFalse(self.reply(3)['ok'])
        self.assertFalse(self.s.actors)
        self.assertEqual(self.posts, ['state', 'care'])

    def test_cancel_waiting_order(self):
        self.care()
        def cancel(_):
            self.submit(3, 'draft')
            self.s.cancel({'requestId': 3})
        self.reply(2, cancel)
        self.submit(4, 'state')
        self.assertTrue(self.reply(4)['ok'])
        self.assertEqual(self.posts, ['state', 'care', 'state'])

    def test_eof_during_care(self):
        self.care()
        def eof(_):
            self.submit(3, 'draft')
            self.s._read(io.BytesIO())
        self.reply(2, eof)
        self.worker.join(2)
        self.assertFalse(self.worker.is_alive())
        self.assertFalse(self.s.actors)
        self.assertEqual(self.posts, ['state', 'care'])

    def test_failed_flush_after_visible_care(self):
        self.care()
        with self.assertRaises(BrokenPipeError):
            self.reply(2, lambda _: self.submit(3, 'draft'), fail=True)
        with self.s.cv:
            self.s._stop()
        self.worker.join(2)
        self.assertFalse(self.s.actors)
        self.assertEqual(self.posts, ['state', 'care'])

    def test_incomplete_care_cannot_authorize_order(self):
        self.care()
        line = self.pop()
        def partial(data):
            self.submit(3, 'draft')
            return len(data) - 1
        with self.assertRaises(BrokenPipeError):
            self.s._write_line(type('Output', (), {'write': staticmethod(partial)})(), line)
        with self.s.cv:
            self.s._stop()
        self.worker.join(2)
        self.assertEqual(self.posts, ['state', 'care'])

    def test_queued_before_write_cannot_use_care(self):
        self.care()
        self.submit(3, 'draft')
        self.reply(2)
        self.assertFalse(self.reply(3)['ok'])
        self.assertEqual(self.posts, ['state', 'care'])

    def test_generic_draft_during_care_is_never_deferred(self):
        self.care()
        self.reply(2, lambda _: self.submit(3, 'generic'))
        self.assertFalse(self.reply(3)['ok'])
        self.assertEqual(self.posts, ['state', 'care'])
