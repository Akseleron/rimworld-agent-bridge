"""Opt-in disposable save regression. Start from an empty main menu with Dev mode enabled.
Creates a uniquely named test save. Never loads a user-supplied file or overwrites a save.
"""
import argparse
from pathlib import Path
import sys
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb
import rwb_test_guard as guard


def read(cmd, **kwargs):
    reply = rwb.call(dict(cmd=cmd, requireCore=True, **kwargs), agent='colony-regression')
    if not reply.get('ok'):
        raise RuntimeError(f"{cmd}: {reply.get('error')}")
    return reply['result']


def check(condition, name):
    if not condition:
        raise RuntimeError(name)
    print('PASS', name, flush=True)


def checks():
    report = read('care')
    check(set(report) == {'medical', 'food', 'defense', 'power'}, 'four care sections')
    first = read('changes')
    check(first['reset'] and 'alerts' in first['changed'], 'full baseline')
    second = read('changes', since=first['cursor'])
    check(not second['reset'] and not second['removed'], 'delta on same map')
    pawns = read('pawns')
    pawn = pawns[0]
    x, z = pawn['pos']
    check(read('verify', check='position', id=pawn['id'], x=x, z=z)['satisfied'], 'position postcondition')
    check(not rwb.call(dict(cmd='tick', n=1, speed='invalid')).get('ok'), 'reject invalid speed')
    check(read('state')['speed'] == 'Paused', 'invalid tick leaves game paused')
    before = read('feed', page=True, limit=2000)
    idle = read('feed', page=True, kind='letter', after=before['last'], stream=before['stream'], wait=True, timeout=1)
    check(idle['timedOut'] or idle['items'], 'long poll')
    check('queueMs' in read('perf', timing=True)['timing'], 'request metrics')
    matches = read('conflicts', filter='TickManager', limit=2)
    check(len(matches['methods']) <= 2, 'bounded Harmony diagnostic')
    tick = read('tick', n=1, until=['fire', 'hostile', 'starving', 'bleeding'])
    check(tick['ran'] in (0, 1) and read('state')['speed'] == 'Paused', 'bounded conditional advance')
    return first['cursor']


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--create-test-save', action='store_true', required=True)
    p.parse_args()
    with guard.test_colony(False, smoke=True):
        cursor = checks()
    name = 'AgentBridge-QA-' + uuid.uuid4().hex
    saved = read('save', name=name, timeout=300)['saved']
    check(saved == name or saved.endswith('#§#'+name), 'unique disposable save')
    loaded = read('load', name=saved, timeout=900)
    check(loaded.get('loaded') == saved, 'reload confirmed')
    guard.pause(True)
    check(read('changes', since=cursor)['reset'], 'reset after reload')
    checks()
    print('PASS save fixture', name)


if __name__ == '__main__':
    main()
