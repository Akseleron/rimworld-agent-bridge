"""Автономные проверки транспорта без сокетов и файлов подключения."""
import http.client
import json
from pathlib import Path
import subprocess
import sys
import unittest
from unittest.mock import Mock, patch

TOOLS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOLS))
import rwb


CASES = (
    ('QuIcKtEsT', 330, 330),
    ('PAGE-next', 330, 330),
    ('NewGame', 630, 630),
    ('tick', 90, 31),
)


class TimeoutTests(unittest.TestCase):
    def setUp(self):
        self.conn = Mock(sock=None)
        self.conn.getresponse.return_value.read.return_value = b'{"ok":true}'
        for ctx in (patch.object(rwb, '_conn', None), patch.object(rwb, '_conn_key', None),
                    patch.object(rwb, 'descriptor', return_value={'port': 1, 'token': 'fixture'}),
                    patch.object(http.client, 'HTTPConnection', return_value=self.conn)):
            ctx.start()
            self.addCleanup(ctx.stop)

    def test_deadlines(self):
        for cmd, default, minimum in CASES:
            for args, expected in (({}, default), ({'timeout': 1}, minimum), ({'timeout': 900}, 930),
                                   ({'timeout': '840'}, 870), ({'timeout': 9999}, 930)):
                with self.subTest(cmd=cmd, args=args):
                    rwb.call(dict(cmd=cmd, **args), agent='unit')
                    self.assertEqual(self.conn.timeout, expected)

    def test_explicit_transport_limit_on_reused_socket(self):
        rwb.call({'cmd': 'newgame'}, agent='unit')
        self.conn.sock = Mock()
        with patch.object(rwb.select, 'select', return_value=([], [], [])):
            rwb.call({'cmd': 'newgame', 'timeout': 900}, timeout=2, agent='unit')
        self.conn.sock.settimeout.assert_called_once_with(2)
        self.assertEqual(self.conn.timeout, 2)

    def test_uncertain_reply_never_replays_post(self):
        for failure in (TimeoutError(), http.client.RemoteDisconnected(), http.client.IncompleteRead(b'{')):
            with self.subTest(failure=failure):
                self.conn.reset_mock()
                self.conn.getresponse.side_effect = failure
                with self.assertRaises(type(failure)):
                    rwb.call({'cmd': 'save', 'name': 'fixture'}, agent='unit')
                self.conn.request.assert_called_once()
                self.assertEqual(self.conn.request.call_args.args[0], 'POST')
                self.conn.close.assert_called_once()
                self.assertIsNone(rwb._conn)

    def test_mcp_uses_same_transport(self):
        harness = """
import http.client, json, runpy, sys
from unittest.mock import Mock
import rwb
rwb.descriptor = lambda: dict(port=1, token='fixture')
conn = Mock(sock=None)
http.client.HTTPConnection = Mock(return_value=conn)
conn.getresponse.return_value.read.side_effect = lambda: json.dumps(dict(ok=True, result=conn.timeout)).encode()
sys.argv = ['rwb_mcp.py']
runpy.run_path(sys.argv[0], run_name='__main__')
"""
        requests, expected = [], []
        for cmd, default, minimum in CASES:
            for args, seconds in (({}, default), ({'timeout': 1}, minimum), ({'timeout': 900}, 930)):
                params = {'name': 'rimworld', 'arguments': {'cmd': cmd, 'args': args}}
                requests.append(json.dumps(dict(jsonrpc='2.0', id=len(requests), method='tools/call', params=params)))
                expected.append(seconds)
        proc = subprocess.run([sys.executable, '-B', '-c', harness], cwd=TOOLS, input='\n'.join(requests) + '\n',
                              capture_output=True, encoding='utf-8', timeout=15, check=True)
        results = [json.loads(line)['result']['content'][0]['text'] for line in proc.stdout.splitlines()]
        self.assertEqual([json.loads(result)['result'] for result in results], expected)
