#!/usr/bin/env python3
"""Plumbing test for rwb_agent.py without a real model: a scripted OpenAI-compatible server issues tool calls
(snapshot, colony, a cheat that fair play must refuse, tick) against the running game, then the loop ends.
Run from the main menu: python Tools/tests/test_agent_loop.py
Pass --use-current only for a disposable loaded colony."""
import argparse, json, subprocess, sys, tempfile, threading
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOLS))
import rwb_test_guard as guard

SCRIPT = [('snapshot', {'fields': ['state']}), ('colony', {}), ('spawn', {'def': 'Steel', 'x': 1, 'z': 1}), ('tick', {'n': 120})]


class Fake(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        i = sum(1 for m in body['messages'] if m['role'] == 'tool')
        if i < len(SCRIPT):
            cmd, args = SCRIPT[i]
            msg = {'role': 'assistant', 'content': f'step {i}', 'tool_calls': [{'id': f'c{i}', 'type': 'function', 'function': {'name': 'rimworld', 'arguments': json.dumps({'cmd': cmd, 'args': args})}}]}
        else:
            msg = {'role': 'assistant', 'content': 'done'}
        data = json.dumps({'choices': [{'message': msg}]}).encode()
        self.send_response(200); self.send_header('Content-Type', 'application/json'); self.send_header('Content-Length', str(len(data))); self.end_headers(); self.wfile.write(data)


def run_checks():
    with HTTPServer(('127.0.0.1', 0), Fake) as srv, tempfile.TemporaryDirectory() as work:
        log = Path(work) / 'agent_loop.jsonl'
        worker = threading.Thread(target=srv.serve_forever, daemon=True)
        worker.start()
        try:
            run = subprocess.run([sys.executable, str(TOOLS / 'rwb_agent.py'), '--base-url',
                                  f'http://127.0.0.1:{srv.server_port}/v1', '--model', 'scripted',
                                  '--steps', str(len(SCRIPT)), '--log', str(log)], capture_output=True,
                                 encoding='utf-8', errors='replace', timeout=600)
        finally:
            srv.shutdown()
            worker.join()
        if run.returncode or not log.is_file():
            raise SystemExit('agent failed\n' + run.stdout[-1500:] + run.stderr[-1500:])
        records = [json.loads(line) for line in log.read_text(encoding='utf-8').splitlines()]
    tools = [record for record in records if record['kind'] == 'tool']
    if [t['cmd'] for t in tools] != [cmd for cmd, _ in SCRIPT]:
        raise SystemExit('incomplete or unexpected script execution')
    snapshot, colony, denied, ticks = [json.loads(t['result']) for t in tools]
    if not snapshot.get('ok') or not colony.get('ok'):
        raise SystemExit('failed to observe the test colony')
    if denied.get('ok') is not False or 'fair-play' not in denied.get('error', ''):
        raise SystemExit('fair-play denial not confirmed')
    guard.ticks_run(ticks.get('result') if ticks.get('ok') else None, SCRIPT[-1][1]['n'])
    print('PASS', [t['cmd'] for t in tools])


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    guard.add_use_current(parser)
    args = parser.parse_args()
    with guard.test_colony(args.use_current):
        run_checks()


if __name__ == '__main__':
    main()
