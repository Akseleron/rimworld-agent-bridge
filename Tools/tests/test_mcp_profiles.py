"""Offline JSON-RPC tests. No descriptor, game or network access."""
import json
from pathlib import Path
import re
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / 'Tools' / 'rwb_mcp.py'
HARNESS = """
import runpy, sys, types
def call(payload, **kwargs):
    if payload['cmd'] == 'help':
        return {'ok': True, 'result': {'pawn':'read', 'exec':'power', 'tick':'act'}}
    return {'ok': True, 'result': payload}
sys.modules['rwb'] = types.SimpleNamespace(call=call)
sys.argv = sys.argv[1:]
runpy.run_path(sys.argv[0], run_name='__main__')
"""


def rpc(profile, *requests):
    lines = [json.dumps(dict(jsonrpc='2.0', id=i, method=m, params=p)) for i, (m, p) in enumerate(requests)]
    cmd = [sys.executable, '-B', '-c', HARNESS, str(SCRIPT)]
    if profile:
        cmd.extend(['--profile', profile])
    proc = subprocess.run(cmd, input='\n'.join(lines) + '\n', capture_output=True, encoding='utf-8',
                          timeout=15, check=True)
    responses = [json.loads(line) for line in proc.stdout.splitlines()]
    assert len(responses) == len(lines)
    return responses


def call(cmd, **args):
    return 'tools/call', {'name': 'rimworld', 'arguments': {'cmd': cmd, 'args': args}}


def result(response):
    return json.loads(response['result']['content'][0]['text'])['result']


class Profiles(unittest.TestCase):
    def test_observer(self):
        tools, prompts, read, help_reply = rpc('observer', ('tools/list', {}), ('prompts/list', {}),
                                              call('state', cmd_override='quit', requireFairPlay=False), call('help'))
        only, = tools['result']['tools']
        self.assertTrue(only['annotations']['readOnlyHint'])
        self.assertEqual(prompts['result']['prompts'], [])
        self.assertIs(result(read)['requireFairPlay'], True)
        self.assertEqual(result(help_reply), {'pawn': 'read'})
        commands = only['inputSchema']['properties']['cmd']['enum']
        sources = '\n'.join(p.read_text(encoding='utf-8') for p in (ROOT / 'Source/Commands').glob('*.cs'))
        reads = set(re.findall(r'\[Command\("([^"]+)", Access.Read,', sources))
        self.assertFalse(set(commands) - reads)

    def test_blocked_at_dispatch(self):
        for profile in ('observer', 'player'):
            commands = ['exec', 'obj', 'save', 'quit', 'batch', 'telemetry', 'custom', 'load', 'spawn']
            if profile == 'observer':
                commands.extend(['pause', 'tick', 'draft'])
            requests = [call(cmd, cmds=[{'cmd': 'quit'}], send=True) for cmd in commands]
            requests.extend(('tools/call', {'name': 'rimworld_' + name}) for name in ['eval', 'defs', 'source', 'log'])
            for response in rpc(profile, *requests):
                self.assertEqual(response['error']['code'], -32602)

    def test_player(self):
        request = call('tick', n=40, requireFairPlay=False, requireCore=False)
        request[1]['arguments']['args']['cmd'] = 'exec'
        response, help_reply = rpc('player', request, call('help'))
        self.assertEqual(result(response), {'cmd': 'tick', 'requireFairPlay': True, 'requireCore': True, 'n': 40})
        self.assertEqual(result(help_reply), {'pawn': 'read', 'tick': 'act'})

    def test_default(self):
        tools, response = rpc(None, ('tools/list', {}), call('batch'))
        self.assertEqual(len(tools['result']['tools']), 5)
        self.assertEqual(result(response), {'cmd': 'batch'})
