#!/usr/bin/env python3
"""Live smoke test. Creates a disposable quick-test colony from the main menu.

The test edits the colony and advances time. Only pass --use-current for a disposable loaded colony.
Requires game Dev mode, dev commands enabled and fair play off.
"""
import argparse
import json
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
import rwb
import rwb_test_guard as guard


def run_checks():
    failures = []

    def c(cmd, *, expected_error=None, **args):
        start = time.monotonic()
        reply = rwb.call(dict(args, cmd=cmd), agent='smoke')
        elapsed = (time.monotonic() - start) * 1000
        ok = reply.get('ok') is True
        if expected_error is not None:
            ok = reply.get('ok') is False and any(s in reply.get('error', '') for s in expected_error)
        status = ('ERR-EXPECTED' if expected_error else 'OK') if ok else 'FAIL'
        print(f'{status:12} {elapsed:6.0f}ms {cmd:12} {json.dumps(args, ensure_ascii=False)[:70]:70} '
              f'{json.dumps(reply, ensure_ascii=False)[:260]}', flush=True)
        if not ok:
            failures.append(cmd)
        if cmd == 'tick':
            guard.ticks_run(reply.get('result'), args['n'])
        return reply.get('result')

    c('snapshot', fields=['state'])
    c('map')
    colonists = c('pawns')
    if not colonists:
        raise SystemExit('smoke test requires at least one colonist')
    pawn = colonists[0]['id']
    pos = colonists[0]['pos']
    x, z = pos
    c('pawn', id=pawn)
    c('things', near=pos, radius=4, limit=5)
    c('cell', x=x, z=z)
    c('area', x=x, z=z, radius=6)
    for cmd in ('alerts', 'letters', 'windows', 'resources'):
        c(cmd)
    c('gizmos', id=pawn)
    c('menu', pawns=[pawn], x=x+3, z=z)
    c('debug-list', filter='spawn', limit=5)
    c('saves', limit=2)
    c('defs', filter='revolver')
    c('select', ids=[pawn])
    c('camera', x=x, z=z)
    c('draft', ids=[pawn])
    c('move', ids=[pawn], x=x+5, z=z)
    c('tick', n=120)
    c('pawn', id=pawn)
    c('gizmo', id=pawn, key='key:Command_ColonistDraft')
    c('draft', ids=[pawn], on=True)
    spawned = c('spawn', kind='Mech_Scyther', x=x+8, z=z, faction='Mechanoid')
    c('spawn', **{'def': 'Steel'}, count=200, x=x+2, z=z+2)
    c('spawn', **{'def': 'Gun_Revolver'}, x=x+1, z=z+1, quality='Legendary')
    c('spawn', **{'def': 'Muffalo'}, x=x+6, z=z+3, faction='player')
    c('spawn', **{'def': 'Human'}, x=x+6, z=z+4)
    if spawned:
        c('attack', ids=[pawn], target=spawned[0])
    c('tick', n=60)
    c('feed', after=0, limit=5)
    if spawned:
        c('damage', id=spawned[0], amount=30, **{'def': 'Bullet'})
        c('inspect', id=spawned[0])
        c('kill', ids=[spawned[0]])
    c('wait', until='death', after=0, timeout=2)
    c('heal', ids=[pawn])
    c('hediff', id=pawn, **{'def': 'BionicArm'}, expected_error=('requires an intact body part',))
    c('hediff', id=pawn, **{'def': 'Flu'}, part='NoSuchPart_AB', expected_error=('no matching intact body part',))
    c('hediff', id=pawn, **{'def': 'Flu'}, severity=0.3)
    c('hediff', id=pawn, **{'def': 'Flu'}, remove=True)
    c('need', id=pawn, need='Food', value=0.5)
    c('skill', id=pawn, skill='Shooting', level=12)
    c('work', id=pawn, work='Cooking', priority=1)
    c('schedule', id=pawn, hour=3, assignment='Joy')
    research = c('research', list=True) or {}
    available = research.get('available') or []
    if available:
        c('research-set', **{'def': available[0]['defName']})
    c('research')
    c('assign', id=pawn, medical='999', expected_error=('invalid medical care category',))
    c('build', **{'def': 'Steel'}, x=x, z=z, expected_error=('no construction blueprint',))
    c('build', **{'def': 'Wall'}, x=x-4, z=z, stuff='WoodLog')
    c('build-instant', **{'def': 'ElectricStove'}, x=x-6, z=z+3)
    c('zone', type='stockpile', x=x-3, z=z-6, x2=x+3, z2=z-4)
    c('designate', designator='PlantsCut', x=x-10, z=z-10, x2=x+10, z2=z+10)
    c('weather', **{'def': 'Rain'})
    c('condition', **{'def': 'Eclipse'}, ticks=2000)
    c('incident')
    c('incident', **{'def': 'RaidEnemy'}, points=300)
    for cmd in ('factions', 'quests', 'world'):
        c(cmd)
    c('obj', target='map', path='mapPawns.AllPawnsCount')
    c('obj', target='thing:'+pawn, path='skills', op='members')
    c('obj', target='static:Verse.Prefs', path='AutosaveIntervalDays')
    for tile in (99999999, -5):
        c('world-tile', tile=tile, expected_error=('no world tile',))
    c('world-tile')
    c('obj', target='map', path='mapPawns.AllPawns[999999]', expected_error=('out of range',))
    c('obj', target='map', path='Biome', op='set', value='x',
      expected_error=('read-only', 'no ', 'power commands are disabled'))
    c('obj', target='static:Verse.Prefs', path='DevMode')
    c('def', type='ThingDef', name='Gun_Revolver', depth=0)
    c('patches', owner='akseleron.agentbridge')
    c('capabilities')
    c('mods', filter='harmony')
    c('help', access='Power')
    c('patches', method='Verse.Pawn:Kill')
    c('batch', cmds=[{'cmd': 'pause'}, {'cmd': 'state'}])
    c('debug', path=r'Actions\Spawn Pawn...\Thrumbo', x=x+4, z=z+4)
    c('windows')
    c('screenshot', name='rwb-smoke-'+str(int(time.time())))
    c('perf')
    if failures:
        raise SystemExit('unexpected smoke results: ' + ', '.join(failures))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    guard.add_use_current(parser)
    args = parser.parse_args()
    with guard.test_colony(args.use_current, smoke=True):
        run_checks()


if __name__ == '__main__':
    main()
