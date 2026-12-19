"""Loopback-only colony monitor. Run with python3 Tools/rwb_dashboard.py and open the printed URL."""
import argparse
import http.client
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import secrets
import time

import rwb


def sample():
    def read(cmd):
        reply = rwb.call({'cmd': cmd, 'requireCore': True, 'requireFairPlay': True,
                          'timing': True, 'timeout': 3}, timeout=5, agent='dashboard')
        if not reply.get('ok'):
            raise ValueError(reply.get('error', 'request failed'))
        return reply['result']

    state = read('state')
    perf = read('perf')
    care = read('care') if state.get('map') is not None else {}
    return dict(state={key: state.get(key) for key in ('programState', 'speed', 'tick', 'map')},
                fps=round(perf.get('fps', 0)), timing=perf.get('timing'), **care)


def render(data, interval):
    from html import escape
    import os
    ru = os.environ.get('LANG', '').lower().startswith('ru')
    def label(en, russian):
        return russian if ru else en

    def card(name, value):
        return '<section><h2>' + escape(name) + '</h2><pre>' + escape(str(value)) + '</pre></section>'

    if 'error' in data:
        cards = card(label('Connection', 'Подключение'), data['error'])
    else:
        state = data['state']
        defense = data.get('defense', {})
        food = data.get('food', {})
        timing = data.get('timing') or {}
        rows = [
            ('RimWorld', f"{state['programState']} · {state['speed'] or '—'} · {data['fps']} FPS"),
            (label('Game tick', 'Тик игры'), state['tick']),
            (label('Hostiles', 'Противники'), len(defense.get('hostiles', []))),
            (label('Fires', 'Очаги пожара'), defense.get('fires', '—')),
            (label('Stored nutrition', 'Питательность запасов'), round(food.get('storedNutrition', 0), 1)),
            (label('Starving', 'Голодают'), ', '.join(food.get('starving', [])) or '—'),
            (label('Medical attention', 'Нужна помощь'), ', '.join(p['id'] for p in data.get('medical', [])) or '—'),
            (label('Power grids', 'Электросети'), '\n'.join(f"{n['netWatts']:+.0f} W · {n['storedWd']:.0f} Wd"
                                                        for n in data.get('power', [])) or '—'),
            (label('Queue · p95', 'Очередь · p95'), str((timing.get('queueMs') or {}).get('p95', '—'))+' ms')]
        if state['map'] is None:
            rows = rows[:2]
        cards = ''.join(card(name, value) for name, value in rows)
    return f'''<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width">
<meta http-equiv="refresh" content="{interval}"><title>Agent Bridge</title>
<style>body{{margin:6vw auto;width:min(92vw,960px);background:#121b21;color:#edf2f2;font:16px system-ui}}
h1{{font-size:26px}}main{{display:grid;grid-template-columns:repeat(auto-fit,minmax(245px,1fr));gap:12px}}
section{{padding:20px;border-radius:8px;background:#202f38}}h2{{margin:0;color:#91cfce;font-size:15px}}
pre{{font:500 21px system-ui;overflow-wrap:anywhere;white-space:pre-wrap;margin:10px 0 0}}</style>
<h1>Agent Bridge</h1><main>{cards}</main>'''.encode()


class Monitor(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        server = self.server
        if self.headers.get('Host') != server.host or not secrets.compare_digest(self.path.encode(), server.route.encode()):
            self.send_error(404)
            return
        if time.monotonic() >= server.refresh_at:
            try:
                data = sample()
            except (OSError, ValueError, KeyError, http.client.HTTPException) as exc:
                data = {'error': str(exc)}
            server.cached = render(data, server.interval)
            server.refresh_at = time.monotonic() + server.interval - 0.25
        self.send_response(200)
        self.send_header('Content-Type', 'text/html; charset=utf-8')
        self.send_header('Content-Security-Policy', "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'")
        self.send_header('Cache-Control', 'no-store')
        self.send_header('Referrer-Policy', 'no-referrer')
        self.send_header('Content-Length', str(len(server.cached)))
        self.end_headers()
        self.wfile.write(server.cached)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--interval', type=int, default=5)
    args = parser.parse_args()
    with HTTPServer(('127.0.0.1', 0), Monitor) as server:
        server.host = f'127.0.0.1:{server.server_port}'
        server.route = '/' + secrets.token_urlsafe(24)
        server.interval = max(2, args.interval)
        server.refresh_at = 0
        print('http://' + server.host + server.route, flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == '__main__':
    main()
