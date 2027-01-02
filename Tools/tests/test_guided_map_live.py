"""Опциональная проверка A → B → A в одном кадре на временной колонии с двумя картами."""
import argparse
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb


def command(cmd, **args):
    return dict(cmd=cmd, requireCore=True, requireFairPlay=True, **args)


def checked(cmd, **args):
    response = rwb.call(command(cmd, **args), agent='map-probe')
    if response.get('ok') is not True or response.get('outcomeUnknown'):
        raise SystemExit('Inconclusive. Test request refused. Inspect the active map.')
    return response['result']


def observe(initial):
    state = checked('state', guided='ax2', fields=['guided']).get('guided', {})
    if (state.get('keyProfile') != 'primary' or state.get('readOnly') is not False or not state.get('context')
            or state.get('fairPlay') is not True or state.get('loading') is not False
            or state.get('map') != initial['map'] or state.get('tick') != initial['tick']
            or state.get('speed') != 'Paused'):
        raise SystemExit('Requires an authorized owner test session on map A with guided support.')
    return state['context']


def require_stale(view, key):
    reply = rwb.call(command(view, guided='ax2', context=key, fields=['guided']), agent='map-probe')
    if reply.get('outcomeUnknown'):
        raise SystemExit('Inconclusive. Unknown outcome. Do not repeat automatically.')
    if reply.get('ok') is False and reply.get('error') == 'stale_context':
        print(f'{view}: stale_context')
        return
    if (reply.get('error') == 'order_not_observed' or
            reply.get('result', {}).get('guided', {}).get('context') == key):
        raise SystemExit(f'FAIL. Old observation survived ({view}). No draft was attempted.')
    raise SystemExit('Inconclusive. No definitive response to the observation check.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--use-current', action='store_true', required=True,
                        help='move the camera on a paused disposable colony')
    parser.add_argument('--from-id', required=True, help='visible free colonist on the active map A')
    parser.add_argument('--to-id', required=True, help='visible free colonist on a different loaded map B')
    args = parser.parse_args()
    fields = ['map', 'maps', 'tick', 'loading', 'speed', 'windows', 'forcePause', 'targeting', 'selected']
    initial = checked('state', fields=fields)
    if (initial.get('speed') != 'Paused' or type(initial.get('map')) is not int or len(initial.get('maps', [])) < 2
            or type(initial.get('tick')) is not int
            or any(initial.get(k) for k in ('loading', 'windows', 'forcePause', 'targeting', 'selected'))):
        raise SystemExit('Requires a paused temporary colony with two maps and no dialog, target or selection.')
    actors = checked('pawns', filter='colonists', fields=['id', 'drafted'])
    local = {p['id'] for p in actors}
    if args.from_id not in local or args.to_id in local or not args.to_id.strip():
        raise SystemExit('Check the two colonist IDs before moving the camera.')
    started = time.monotonic()
    unused = observe(initial)
    seen = observe(initial)
    care = checked('care', guided='ax2', context=seen, fields=['guided']).get('guided', {})
    if (unused == seen or care.get('context') != seen or care.get('tick') != initial['tick']
            or not any(p.get('id') == args.from_id and p.get('drafted') is False for p in care.get('actors', []))):
        raise SystemExit('Requires a visible undrafted actor and two independent contexts.')
    steps = [command('perf'), command('state'), command('camera', id=args.to_id), command('state'),
             command('perf'), command('camera', id=args.from_id), command('state'), command('perf')]
    rows = checked('batch', cmds=steps, stopOnError=True)
    if len(rows) != len(steps) or not all(row.get('ok') is True for row in rows):
        raise SystemExit('Inconclusive. Camera or observation failed. Inspect the active map.')
    frames = [rows[i]['result']['frame'] for i in (0, 4, 7)]
    snapshots = [rows[i]['result'] for i in (1, 3, 6)]
    maps = [s.get('map') for s in snapshots]
    if (any(type(i) is not int for i in frames + maps) or len(set(frames)) != 1
            or maps[0] != initial['map'] or maps[2] != maps[0] or maps[1] == maps[0]
            or maps[1] not in {m['id'] for m in initial['maps']}
            or any(s.get('tick') != initial['tick'] or s.get('speed') != 'Paused' or s.get('loading')
                   or s.get('forcePause') or s.get('targeting') or s.get('windows') for s in snapshots)):
        raise SystemExit('Inconclusive. A to B to A on one paused tick and frame was not observed.')
    print(f"maps={maps} tick={initial['tick']} frame={frames[0]}")
    # Без приказа verify на действующем снимке вернёт order_not_observed.
    require_stale('verify', seen)
    require_stale('care', unused)
    if (checked('state', fields=fields) != initial
            or checked('pawns', filter='colonists', fields=['id', 'drafted']) != actors
            or time.monotonic() - started > 30):
        raise SystemExit('Inconclusive. Late response or changed state. Do not repeat automatically.')
    print('PASS. Both old contexts rejected. No pawn order sent.')


if __name__ == '__main__':
    main()
