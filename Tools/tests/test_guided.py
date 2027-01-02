"""AX2 stdio fixture. Only the game connection is replaced. Run directly to print message sizes."""
import io
import json
from pathlib import Path
import subprocess
import sys
import threading
import unittest
from unittest.mock import patch

TOOLS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOLS))
import rwb
import rwb_guided as guided
import rwb_mcp as mcp

KEY = 'a' * 32

# Мост заменён до открытия stdin. Никаких обращений к файлам игры, сокетам и реальным ключам.
HARNESS = """
import http.client, json, runpy, sys
import rwb
case = sys.argv[1]
key = 'a' * 32
observation = 0
def descriptor():
    if case == 'missing':
        raise FileNotFoundError('PRIVATE')
    return dict(port=1, token='fixture')
rwb.descriptor = descriptor

class Connection:
    sock = None
    status = 200
    def __init__(self, *args, **kwargs): pass
    def close(self): pass
    def request(self, method, url, body, headers):
        data = json.loads(body)
        print(json.dumps(data), file=sys.stderr, flush=True)
        self.data = data
    def getresponse(self):
        if self.data['cmd'] == 'draft' and case.startswith('lost'):
            raise TimeoutError('PRIVATE')
        return self
    def read(self):
        global key, observation
        d = self.data
        cmd = d['cmd']
        guided = d.get('guided') == 'ax2'
        if case == 'badkey':
            return b'{"ok":false,"error":"bad token PRIVATE"}'
        if case == 'stale' and cmd == 'draft':
            return b'{"ok":false,"error":"stale_context"}'
        if case == 'revoked' and cmd == 'draft':
            return b'{"ok":false,"error":"client key expired or revoked"}'
        if cmd == 'verify' and case.startswith('lost_'):
            error = {'lost_reload':'stale_context', 'lost_missing':'order_not_observed',
                     'lost_revoked':'client key expired or revoked'}[case]
            return json.dumps(dict(ok=False, error=error)).encode()
        state = dict(programState='Playing', map=0, tick=42, speed='Paused')
        settings = dict(fairPlay=True, readOnly=False)
        if cmd == 'state':
            observation += 1
            key = ('a' if observation == 1 else 'b') * 32
        pawn = 'Human123' if observation == 1 else 'Human124'
        actors = [dict(id=pawn, drafted=False)]
        report = dict(medical=[], food=dict(storedNutrition=50, starving=[]))
        if cmd == 'state':
            result = dict(state)
            if guided:
                result.update(settings, api=1, version='1.1.15', protocol='rwb-1', loading=False,
                              keyProfile='observer' if case=='observer' else 'player', context=key, save='PRIVATE')
                if case in ('menu','loading'):
                    result.update(programState='Entry', loading=case=='loading')
                    for k in ('map','tick','context','speed'): result.pop(k)
                if case == 'readonly': result['readOnly'] = True
        elif cmd == 'capabilities':
            settings.update(allowDev=False, allowPower=False, requireDevMode=True, devMode=False)
            result = dict(version='1.1.15', protocol='rwb-1', settings=settings)
        elif cmd == 'care':
            result = dict(context=key, tick=42, report=report, actors=actors, more=False) if guided else report
        elif cmd == 'pawns':
            result = [dict(id=pawn)]
        elif cmd == 'pawn':
            assert d['id'] == pawn and d['fields'] == ['mentalState', 'needs', 'queue']
            result = dict(needs=dict(Food=0.84), queue=[])
        elif cmd == 'help':
            result = dict(pawn='[Read] pawn detail {id}', exec='PRIVATE')
        elif cmd == 'draft':
            result = dict(id=pawn, drafted=True, tick=42) if guided else [dict(id=pawn, drafted=True)]
        elif cmd == 'verify':
            result = dict(satisfied=True)
            if guided:
                result.update(id='Human456' if case=='wrong_id' else pawn, drafted=True,
                              tick=42, requested=case!='wrong_target', outcomeUnknown=case=='uncertain')
                if case=='wrong_target': result['satisfied'] = False
        else:
            raise AssertionError('unexpected command')
        if case == 'old': return b'{"ok":true,"result":{"save":"PRIVATE"}}'
        return json.dumps(dict(ok=True, result=dict(guided=result) if guided else result)).encode()

http.client.HTTPConnection = Connection
sys.argv = sys.argv[2:]
runpy.run_path(sys.argv[0], run_name='__main__')
"""


def wire(obj):
    return json.dumps(obj, ensure_ascii=False, separators=(',', ':')).encode()


class Client:
    def __init__(self, profile='player', enabled=True, case='normal', *, compact=False):
        command = [sys.executable, '-B', '-c', HARNESS, case, 'rwb_mcp.py', '--profile', profile]
        if compact:
            command.append('--compact')
        elif enabled:
            command.append('--guided')
        self.process = subprocess.Popen(command, cwd=TOOLS, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        stderr=subprocess.PIPE)
        self.timer = threading.Timer(5, self.process.kill)
        self.timer.start()
        self.index = self.text = self.structured = self.arguments = self.traffic = self.calls = 0
        self.setup_bytes = 0

    def __enter__(self):
        try:
            init = self.rpc('initialize', protocolVersion='2025-06-18', clientInfo={'name':'test', 'version':'1'},
                            capabilities={})
            assert init['result']['protocolVersion'] == '2025-06-18'
            self.instructions = init['result']['instructions']
            notification = wire(dict(jsonrpc='2.0', method='notifications/initialized')) + b'\n'
            self.process.stdin.write(notification)
            self.setup_bytes += len(notification)
            self.tools = self.rpc('tools/list')['result']['tools']
            self.schemas = {t['name']: t.get('outputSchema') for t in self.tools}
            return self
        except BaseException:
            self.__exit__(*sys.exc_info())
            raise

    def __exit__(self, kind, value, tb):
        try:
            self.process.stdin.close()
            self.process.wait(timeout=6)
            trace = self.process.stderr.read().decode()
            if kind is None:
                assert self.process.returncode == 0, trace
                self.posts = [json.loads(line) for line in trace.splitlines()]
        finally:
            self.timer.cancel()
            self.timer.join()
            for stream in (self.process.stdout, self.process.stderr):
                stream.close()

    def rpc(self, method, **params):
        self.index += 1
        data = wire(dict(jsonrpc='2.0', id=self.index, method=method, params=params)) + b'\n'
        self.process.stdin.write(data)
        self.process.stdin.flush()
        line = self.process.stdout.readline()
        if method == 'tools/call':
            self.traffic += len(data) + len(line)
        else:
            self.setup_bytes += len(data) + len(line)
        if not line:
            raise RuntimeError('stdio ended unexpectedly')
        msg = json.loads(line)
        assert msg['id'] == self.index
        return msg

    def call(self, name, **args):
        reply = self.rpc('tools/call', name=name, arguments=args)['result']
        text = guided.model_text(reply)
        data = json.loads(text)
        self.calls += 1
        self.arguments += len(wire(dict(name=name, arguments=args)))
        self.text += len(text.encode())
        assert reply['isError'] == (not data['ok'])
        if name != 'rimworld':
            assert reply['structuredContent'] == data
            self.structured += len(wire(data))
            schema = self.schemas[name]
            assert schema['type'] == 'object' and schema['additionalProperties'] is False
            assert set(schema['required']) <= data.keys() <= schema['properties'].keys()
            types = {'object':dict, 'string':str, 'boolean':bool}
            assert all(type(v) is types[schema['properties'][k]['type']] for k,v in data.items())
            assert sum(b['properties']['ok']['const'] is data['ok'] and set(b['required']) <= data.keys()
                       for b in schema['oneOf']) == 1
            assert 'PRIVATE' not in text
        return data


def route(client, mode):
    if mode == 'legacy':
        def old(cmd, **args):
            return client.call('rimworld', cmd=cmd, args=args)['result']
        state = old('state', fields=['programState','loading','map','tick','speed'])
        old('capabilities', fields=['version','protocol','settings'])
        care = old('care', fields=['medical','food'])
        pawn = old('pawns', filter='colonists', fields=['id','drafted'], limit=16)[0]['id']
        draft = old('draft', ids=[pawn], on=True)[0]
        verified = old('verify', check='drafted', id=pawn, on=True, fields=['satisfied'])
    else:
        def step(view, **args):
            if mode == 'compact':
                return client.call(guided.STEP, view=view, **args)['result']
            if view == 'draft':
                return client.call(guided.DRAFT, **args)['result']
            return client.call(guided.READ, view=view, **args)['result']
        state = step('state')
        assert state['canOrder'] and state['fairPlay'] and state['keyProfile'] == 'player'
        key = state['context']
        care = step('care', context=key)
        pawn = care['actors'][0]['id']
        draft = step('draft', context=key, id=pawn, on=True)
        verified = step('verify', context=key)
        assert verified['id'] == pawn and verified['requested'] and not verified['outcomeUnknown']
    assert state['map'] == 0 and state['speed'] == 'Paused'
    assert care['food']['storedNutrition'] == 50 and not care['medical']
    assert draft['id'] == pawn and draft['drafted'] and verified['satisfied']
    return pawn


def scenario(mode, *, discover=False):
    with Client(enabled=mode == 'guided', compact=mode == 'compact') as client:
        results = {}
        pawns = []
        for phase in ('cold', 'warm'):
            cold = phase == 'cold'
            catalog = len(wire(client.tools)) if cold else 0
            setup = client.setup_bytes if cold else 0
            client.text = client.structured = client.arguments = client.traffic = client.calls = 0
            if discover and cold:
                schema = client.call(guided.STEP, view='schema', command='draft')['result']
                assert set(schema['required']) == {'view', 'context', 'id', 'on'}
            pawns.append(route(client, mode))
            payload = client.arguments + client.text
            results[phase] = dict(calls=client.calls, catalog=catalog, arguments=client.arguments,
                                  text=client.text, structured=client.structured,
                                  singleFormBytes=payload + catalog, bothFormsBytes=payload + catalog + client.structured,
                                  setupWireBytes=setup, toolRoundTripBytes=client.traffic,
                                  totalWireBytes=setup + client.traffic)
    assert pawns == ['Human123', 'Human124']
    assert all(p['requireCore'] and p['requireFairPlay'] for p in client.posts)
    starts = [i for i, p in enumerate(client.posts) if p['cmd'] == 'state']
    assert len(starts) == 2 and starts[0] == 0
    for phase, start, end in zip(results, starts, [starts[1], len(client.posts)]):
        requests = client.posts[start:end]
        assert sum(p['cmd'] == 'draft' for p in requests) == 1
        assert requests[-1]['cmd'] == 'verify'
        results[phase]['posts'] = len(requests)
    return results


class GuidedTests(unittest.TestCase):
    def test_scenario(self):
        for mode, expected in (('legacy', 6), ('guided', 4)):
            for result in scenario(mode).values():
                self.assertEqual((result['calls'], result['posts']), (expected, expected))

    def test_observer_cannot_use_draft_or_verify(self):
        for case in ('observer', 'normal'):
            with self.subTest(profile='observer', case=case):
                with Client('observer', case=case) as c:
                    self.assertNotIn(guided.DRAFT, c.schemas)
                    self.assertFalse(c.call(guided.READ, view='state')['result']['canOrder'])
                    for name, args in [(guided.DRAFT, dict(context=KEY, id='Human123', on=True)),
                                       (guided.READ, dict(view='verify', context=KEY)),
                                       ('rimworld', dict(cmd='draft', args={'ids': ['Human123']}))]:
                        self.assertEqual(c.rpc('tools/call', name=name, arguments=args)['error']['code'], -32602)
                self.assertEqual(len(c.posts), 1)
        for case in ('observer', 'readonly'):
            with self.subTest(profile='player', case=case):
                with Client('player', case=case) as c:
                    self.assertFalse(c.call(guided.READ, view='state')['result']['canOrder'])
                    c.call(guided.READ, view='care', context=KEY)
                    refused = c.call(guided.DRAFT, context=KEY, id='Human123', on=True)
                    self.assertEqual(refused['code'], 'permission_denied')
                self.assertEqual([p['cmd'] for p in c.posts], ['state', 'care'])

    def test_extra_fields_and_invalid_ids_fail_before_http(self):
        with Client() as c:
            for extra in ({'cmd':'quit'}, {'requireFairPlay':False}, {'id':''}, {'on':1}, {'context':'bad'}):
                args = dict(context=KEY, id='Human123', on=True)
                args.update(extra)
                self.assertEqual(c.rpc('tools/call', name=guided.DRAFT, arguments=args)['error']['code'], -32602)
        self.assertEqual(c.posts, [])

    def test_connection_errors_and_projections(self):
        for case, code in [('missing','descriptor_missing'),('old','unsupported_bridge'),('badkey','unauthorized')]:
            with Client(case=case) as c:
                self.assertEqual(c.call(guided.READ, view='state')['code'], code)
        for case in ('menu','loading','readonly'):
            with Client(case=case) as c:
                info = c.call(guided.READ, view='state')['result']
                self.assertFalse(info['canOrder'])
                self.assertNotIn('save', info)
                if case != 'readonly':
                    self.assertNotIn('context', info)

    def test_stale_or_revoked_does_not_fall_back(self):
        for case, code in [('stale','stale_context'),('revoked','permission_denied')]:
            with Client(case=case) as c:
                c.call(guided.READ, view='state')
                c.call(guided.READ, view='care', context=KEY)
                result = c.call(guided.DRAFT, context=KEY, id='Human123', on=True)
                self.assertEqual(result['code'], code)
            self.assertEqual(len(c.posts), 3)
            self.assertNotIn('ids', c.posts[-1])
            self.assertNotIn('id', c.posts[-1])

    def test_lost_reply_allows_only_receipt_check(self):
        with Client(case='lost') as c:
            c.call(guided.READ, view='state')
            c.call(guided.READ, view='care', context=KEY)
            args = dict(context=KEY,id='Human123',on=True)
            self.assertTrue(c.call(guided.DRAFT, **args)['outcomeUnknown'])
            self.assertEqual(c.call(guided.DRAFT, **args)['code'], 'verification_required')
            self.assertEqual(c.call('rimworld', cmd='draft', args={'ids':['Human123']})['code'], 'verification_required')
            self.assertEqual(c.call(guided.READ, view='verify', context='b'*32)['code'], 'verification_required')
            self.assertTrue(c.call(guided.READ, view='verify', context=KEY)['result']['satisfied'])
            self.assertEqual(c.call(guided.DRAFT, **args)['code'], 'refresh_context')
        self.assertEqual([p['cmd'] for p in c.posts], ['state','care','draft','verify'])

    def test_unknown_or_mismatched_receipt_keeps_barrier(self):
        for case in ('uncertain', 'wrong_id', 'wrong_target', 'lost_reload', 'lost_missing', 'lost_revoked'):
            with self.subTest(case=case):
                with Client(case=case) as c:
                    c.call(guided.READ, view='state')
                    c.call(guided.READ, view='care', context=KEY)
                    order = c.call(guided.DRAFT, context=KEY, id='Human123', on=True)
                    if case.startswith('lost_'):
                        self.assertTrue(order['outcomeUnknown'])
                    self.assertTrue(c.call(guided.READ, view='verify', context=KEY)['outcomeUnknown'])
                    self.assertEqual(c.call('rimworld', cmd='tick')['code'], 'verification_required')
                    self.assertEqual(c.call(guided.READ, view='state')['code'], 'verification_required')
                    self.assertEqual(c.call(guided.DRAFT, context=KEY, id='Human123', on=True)['code'],
                                     'verification_required')
                self.assertEqual([p['cmd'] for p in c.posts], ['state','care','draft','verify'])

    def test_cancelled_verify_and_queued_replay(self):
        for cancel_first in (False, True):
            with self.subTest(cancel_first=cancel_first):
                self._competing_orders(cancel_first)
        session = mcp.Session('player', enable_guided=True)
        session.context = KEY
        session.care_tick = 42
        session.pending_order = (KEY, 'Human123', True)
        queued = mcp.Job(3, 'rimworld', dict(cmd='draft', args=dict(ids=['Human123'])), 'test', 1)
        session.waiting[3] = queued
        def verify(rid, cancel):
            job = session.active = mcp.Job(rid, guided.READ, dict(view='verify', context=KEY), 'test', 1)
            def read(payload, agent, before_send):
                before_send()
                if cancel:
                    session.cancel({'requestId': rid})
                receipt = dict(id='Human123', tick=42, requested=True, drafted=True, satisfied=True, outcomeUnknown=False)
                return dict(ok=True, result=dict(guided=receipt))
            with patch.object(rwb, 'call', side_effect=read):
                line = session._execute(job)
            with session.cv:
                session._finish(job, line)
        verify(1, True)
        self.assertIsNotNone(session.pending_order)
        self.assertFalse(session.replies)
        verify(2, False)
        session.active = session.waiting.pop(3)
        with patch.object(rwb, 'call') as post:
            self.assertIn(session._invoke(queued)['code'], ('refresh_context', 'verification_required'))
            post.assert_not_called()
        session.active = None
        output = io.BytesIO()
        session._write_line(output, session.replies.popleft())
        self.assertEqual(json.loads(output.getvalue())['id'], 2)
        self.assertIsNone(session.pending_order)

    def _competing_orders(self, cancel_first):
        session = mcp.Session('player', enable_guided=True)
        session.context = KEY
        session.order_blocked = None
        session.actors = {'Human123': False, 'Human456': False}

        def enqueue(rid, name, **args):
            params = dict(name=name, arguments=args)
            session.receive(wire(dict(jsonrpc='2.0', id=rid, method='tools/call', params=params)))

        def send(payload, agent, before_send):
            before_send()
            if cancel_first:
                session.cancel({'requestId': 1})
            raise TimeoutError('PRIVATE')

        # Все три вызова уже в очереди до первого ответа. Закрываем приём новых
        # заданий, чтобы обработчик вышел сразу после опустошения очереди.
        enqueue(1, guided.DRAFT, context=KEY, id='Human123', on=True)
        enqueue(2, guided.DRAFT, context=KEY, id='Human456', on=True)
        enqueue(3, 'rimworld', cmd='draft', args={'ids': ['Human123']})
        session.eof = True
        with patch.object(rwb, 'call', side_effect=send) as post:
            session._worker()
            post.assert_called_once()
            self.assertEqual(post.call_args.args[0]['pawn'], 'Human123')
        replies = [json.loads(line) for line in session.replies]
        self.assertEqual([r['id'] for r in replies], [2, 3] if cancel_first else [1, 2, 3])
        errors = [json.loads(r['result']['content'][0]['text']) for r in replies]
        self.assertTrue(all(error['outcomeUnknown'] for error in errors))
        self.assertEqual([error['code'] for error in errors[-2:]], ['verification_required'] * 2)

    def test_no_guided_calls_via_generic_tool(self):
        with Client() as c:
            for cmd in ('draft', 'state'):
                self.assertEqual(c.call('rimworld', cmd=cmd, args={'guided':'ax2'})['code'], 'invalid_arguments')
        self.assertEqual(c.posts, [])

    def test_cli_context(self):
        with patch.object(rwb, 'descriptor', side_effect=FileNotFoundError('PRIVATE')):
            result = rwb.main(['--context'])
        self.assertEqual(result['code'], 'descriptor_missing')
        self.assertNotIn('PRIVATE', str(result))


class CommandArgumentsTests(unittest.TestCase):
    def test_misplaced_parameters_never_reach_the_bridge(self):
        for profile in ('observer', 'player', 'full'):
            modes = ('classic',) if profile == 'full' else ('classic', 'guided', 'compact')
            for mode in modes:
                with self.subTest(profile=profile, mode=mode):
                    with Client(profile, enabled=mode == 'guided', compact=mode == 'compact') as c:
                        invalid = [dict(cmd='state', fields=['map'])]
                        if profile != 'observer':
                            invalid += [dict(cmd='speed', speed=0),
                                        dict(cmd='tick', args={'n': 5}, stopOnLetter=True)]
                        replies = [c.rpc('tools/call', name='rimworld', arguments=a) for a in invalid]
                        valid = c.rpc('tools/call', name='rimworld', _meta={'progressToken': 7},
                                      arguments=dict(cmd='state', args={'fields': ['map']}))
                    self.assertEqual([p['cmd'] for p in c.posts], ['state'])
                    self.assertEqual(c.posts[0]['fields'], ['map'])
                    self.assertNotIn('_meta', c.posts[0])
                    self.assertFalse(valid['result']['isError'])
                    for reply in replies:
                        self.assertEqual(reply['error']['code'], -32602)
                        self.assertIn('inside args', reply['error']['message'])
                    tool = next(t for t in c.tools if t['name'] == 'rimworld')
                    self.assertIs(tool['inputSchema']['additionalProperties'], False)


class CompactTests(unittest.TestCase):
    def test_discover_inspect_then_stop_or_issue_one_approved_order(self):
        for profile, approval in (('observer', None), ('player', None), ('player', ('Human123', True))):
            with self.subTest(profile=profile, approval=approval):
                with Client(profile, compact=True, case='observer' if profile == 'observer' else 'normal') as c:
                    self.assertIn('rimworld_step view=state', c.instructions)
                    if profile == 'player':
                        text = c.rpc('prompts/get', name='play_rimworld')['result']['messages'][0]['content']['text']
                        self.assertIn('player approval', text)
                        self.assertIn('view=verify', text)
                        self.assertNotIn('snapshot', text)
                    else:
                        self.assertEqual(c.rpc('prompts/list')['result']['prompts'], [])
                    state = c.call(guided.STEP, view='state')['result']
                    ctx = state['context']
                    care = c.call(guided.STEP, view='care', context=ctx)['result']
                    target = care['actors'][0]['id']
                    help_rows = c.call('rimworld', cmd='help', args={'filter': 'pawn'})['result']
                    self.assertEqual(list(help_rows), ['pawn'])
                    info = c.call('rimworld', cmd='pawn', args=dict(id=target, fields=['mentalState', 'needs', 'queue']))
                    self.assertEqual(info['result']['queue'], [])
                    self.assertEqual(state['canOrder'], profile == 'player')
                    if approval is not None:
                        self.assertTrue(state['canOrder'])
                        self.assertEqual((target, not care['actors'][0]['drafted']), approval)
                        order = dict(view='draft', context=ctx, id=target, on=approval[1])
                        self.assertTrue(c.call(guided.STEP, **order)['ok'])
                        receipt = c.call(guided.STEP, view='verify', context=ctx)['result']
                        self.assertEqual((receipt['id'], receipt['requested'], receipt['satisfied']), (target, True, True))
                        self.assertFalse(receipt['outcomeUnknown'])
                expected = ['state', 'care', 'help', 'pawn']
                self.assertEqual([p['cmd'] for p in c.posts], expected + (['draft', 'verify'] if approval else []))
                self.assertTrue(all(p['requireCore'] and p['requireFairPlay'] for p in c.posts))

    def test_bad_arguments_explain_recovery_before_http(self):
        with Client(compact=True) as c:
            args = dict(cmd='draft', args=dict(ids=['Human123']), on=False)
            error = c.rpc('tools/call', name='rimworld', arguments=args)['error']
            self.assertEqual(error['code'], -32602)
            self.assertIn('inside args', error['message'])
            args = dict(view='draft', context=KEY, id='  ', on=True)
            error = c.rpc('tools/call', name=guided.STEP, arguments=args)['error']
            self.assertIn('command=draft', error['message'])
            schema = c.call(guided.STEP, view='schema', command='draft')['result']
            self.assertNotRegex('  ', schema['properties']['id']['pattern'])
        self.assertEqual(c.posts, [])

    def test_legacy_prompt_and_misplaced_undraft_do_not_write(self):
        for profile in ('player', 'full'):
            with self.subTest(profile=profile):
                with Client(profile, enabled=False) as c:
                    text = c.rpc('prompts/get', name='play_rimworld')['result']['messages'][0]['content']['text']
                    self.assertIn('cmd=capabilities', text)
                    self.assertNotIn('cmd=fair-play', text)
                    args = dict(cmd='draft', args=dict(id='Human123'), on=False)
                    self.assertEqual(c.rpc('tools/call', name='rimworld', arguments=args)['error']['code'], -32602)
                self.assertEqual(c.posts, [])

    def test_unavailable_state_explains_wait_without_mutation(self):
        for case, reason in [('loading', 'loading'), ('menu', 'no_active_map'), ('readonly', 'permission_denied')]:
            with Client(compact=True, case=case) as c:
                state = c.call(guided.STEP, view='state')['result']
                self.assertFalse(state['canOrder'])
                self.assertEqual(state['blocked'], reason)
                self.assertTrue(state['next'])
            self.assertEqual([p['cmd'] for p in c.posts], ['state'])

    def test_cold_warm_and_schema_cost(self):
        baseline = scenario('guided')
        compact = scenario('compact')
        discovered = scenario('compact', discover=True)
        self.assertLess(compact['cold']['catalog'], baseline['cold']['catalog'])
        self.assertLess(compact['cold']['bothFormsBytes'], baseline['cold']['bothFormsBytes'])
        self.assertGreater(discovered['cold']['bothFormsBytes'], compact['cold']['bothFormsBytes'])
        for rows in (compact, discovered):
            for phase, result in rows.items():
                self.assertEqual(result['posts'], 4)
                schema_call = rows is discovered and phase == 'cold'
                self.assertEqual(result['calls'], 4 + int(schema_call))
                if schema_call:
                    self.assertGreater(result['text'], baseline[phase]['text'])
                else:
                    self.assertEqual(result['text'], baseline[phase]['text'])
                self.assertEqual(result['structured'], result['text'])
            self.assertEqual(rows['warm']['catalog'], 0)
            self.assertEqual(rows['warm']['setupWireBytes'], 0)

    def test_schema_and_observer_scope_without_game(self):
        with Client('observer', case='missing', compact=True) as c:
            self.assertEqual(set(c.schemas), {'rimworld', guided.STEP})
            self.assertTrue(all(tool['annotations']['readOnlyHint'] for tool in c.tools))
            self.assertNotIn('draft', wire(c.tools).decode())
            state = c.call(guided.STEP, view='schema', command='state')['result']
            self.assertEqual(state['required'], ['view'])
            for name, args in [(guided.STEP, dict(view='schema', command='draft')),
                               (guided.STEP, dict(view='draft', context=KEY, id='Human123', on=True)),
                               (guided.STEP, dict(view='verify', context=KEY)),
                               (guided.STEP, dict(view='schema', command='state', cmd='exec')),
                               ('rimworld', dict(cmd='draft')), ('rimworld', dict(cmd='exec'))]:
                self.assertEqual(c.rpc('tools/call', name=name, arguments=args)['error']['code'], -32602)
        self.assertEqual(c.posts, [])

    def test_compact_legacy_fallback_is_scoped(self):
        with Client(compact=True) as c:
            c.call('rimworld', cmd='state', args={'requireCore': False, 'requireFairPlay': False})
            for cmd in ('exec', 'batch', 'client-key', 'custom'):
                self.assertEqual(c.rpc('tools/call', name='rimworld', arguments={'cmd': cmd})['error']['code'], -32602)
        self.assertEqual(c.posts, [dict(cmd='state', requireCore=True, requireFairPlay=True)])

    def test_lost_reply_blocks_compact_and_generic_orders(self):
        with Client(compact=True, case='lost') as c:
            c.call(guided.STEP, view='state')
            c.call(guided.STEP, view='care', context=KEY)
            args = dict(view='draft', context=KEY, id='Human123', on=True)
            self.assertTrue(c.call(guided.STEP, **args)['outcomeUnknown'])
            self.assertEqual(c.call(guided.STEP, **args)['code'], 'verification_required')
            self.assertEqual(c.call('rimworld', cmd='draft')['code'], 'verification_required')
            self.assertEqual(c.call(guided.STEP, view='schema', command='verify')['result']['required'],
                             ['view', 'context'])
            self.assertTrue(c.call(guided.STEP, view='verify', context=KEY)['result']['satisfied'])
        self.assertEqual([p['cmd'] for p in c.posts], ['state', 'care', 'draft', 'verify'])

    def test_model_adapter_rejects_conflicting_copies(self):
        data = dict(ok=False, outcomeUnknown=True, code='outcome_unknown', next='Verify')
        result = dict(content=[dict(type='text', text=json.dumps(data))], structuredContent=data, isError=True)
        self.assertEqual(json.loads(guided.model_text(result)), data)
        for change in (dict(isError=False), dict(structuredContent=dict(data, outcomeUnknown=False)),
                       dict(structuredContent=dict(data, outcomeUnknown=1))):
            with self.assertRaises(ValueError):
                guided.model_text(dict(result, **change))


if __name__ == '__main__':
    rows = {mode: scenario(mode) for mode in ('legacy', 'guided', 'compact')}
    rows['compactWithSchema'] = scenario('compact', discover=True)
    print(json.dumps(rows, indent=2))
