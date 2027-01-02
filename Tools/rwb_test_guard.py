"""Shared preflight for destructive live tests. Importing this module never contacts the game."""
from contextlib import contextmanager
import sys
import time

import rwb


def add_use_current(parser):
    parser.add_argument('--use-current', action='store_true',
                        help='modify the loaded colony instead of creating a test colony from the main menu')


def checked(cmd, **args):
    reply = rwb.call({'cmd': cmd, **args}, agent='test-setup')
    if not isinstance(reply, dict) or reply.get('ok') is not True or not isinstance(reply.get('result'), dict):
        error = reply.get('error') if isinstance(reply, dict) else None
        raise SystemExit(f'{cmd}: {error or "unexpected test setup reply"}')
    return reply['result']


def ready_state(use_current):
    state = checked('state')
    expected = 'Playing' if use_current else 'Entry'
    if state.get('programState') != expected:
        if use_current:
            raise SystemExit('--use-current requires a loaded disposable colony')
        raise SystemExit('start from the main menu or explicitly pass --use-current for a disposable colony')
    if state.get('loading') or state.get('forcePause') or state.get('windows'):
        raise SystemExit('finish loading and close open windows or dialogs yourself before running a live test')
    if use_current and type(state.get('map')) is not int:
        raise SystemExit('no active colony map')
    return state


def check_settings(smoke, *, need_reload=False):
    capabilities = checked('capabilities')
    settings = capabilities.get('settings')
    if not isinstance(settings, dict) or settings.get('readOnly') is not False:
        raise SystemExit('live tests require write access')
    modes = capabilities.get('newgameSaveModes')
    if need_reload and (not isinstance(modes, list) or 'reload' not in modes):
        raise SystemExit('install a bridge with explicit newgame save modes before creating a test colony')
    if smoke and (settings.get('fairPlay') is not False or settings.get('allowDev') is not True
                  or settings.get('devMode') is not True):
        raise SystemExit('smoke test requires game Dev mode, dev commands enabled and fair play off')
    return settings


def pause(smoke):
    if checked('pause', requireFairPlay=not smoke).get('speed') != 'Paused':
        raise SystemExit('game did not confirm the pause')


@contextmanager
def test_colony(use_current, *, smoke=False, scenario=None):
    initial = ready_state(use_current)
    settings = check_settings(smoke, need_reload=not use_current and not smoke)
    if not smoke and settings.get('fairPlay') is not True:
        if checked('fair-play', on=True).get('fairPlay') is not True:
            raise SystemExit('could not enable fair play')
        print('Fair play stays enabled after the test until changed in mod settings.')
    if use_current:
        expected_map = initial['map']
    else:
        # За время проверки режима игрок мог открыть диалог или загрузить колонию.
        ready_state(False)
        if smoke:
            started = checked('quicktest', timeout=900)
        else:
            args = {'scenario': scenario} if scenario else {}
            started = checked('newgame', timeout=900, requireCore=True, requireFairPlay=True, dismissIntro=True,
                              storyteller='Cassandra', difficulty='Peaceful', saveMode='reload', **args)
            if started.get('started') is not True:
                reason = 'timed out' if started.get('timeout') else started.get('stuck') or 'not started'
                raise SystemExit(f'newgame: {reason}')
        expected_map = started.get('map')
        if type(expected_map) is not int:
            raise SystemExit('the bridge did not confirm the test map')
        # Окно мода может заблокировать тест, оставив новую колонию на полной скорости.
        current = checked('state')
        if current.get('programState') != 'Playing' or current.get('map') != expected_map:
            raise SystemExit('the generated colony is no longer active')
        pause(smoke)
        # Уведомление о достижении само исчезает. Диалоги тест не подтверждает.
        deadline = time.monotonic() + 45
        while (current.get('windows') == ['AchievementNotification'] and not current.get('forcePause')
               and time.monotonic() < deadline):
            time.sleep(0.5)
            current = checked('state')
            if current.get('map') != expected_map or current.get('speed') != 'Paused':
                raise SystemExit('test map or speed changed during notification')
    if ready_state(True)['map'] != expected_map:
        raise SystemExit('the active map changed before the test started')
    if not smoke and check_settings(False).get('fairPlay') is not True:
        raise SystemExit('fair play is off')
    if use_current:
        pause(smoke)
    try:
        yield
    finally:
        # При разгрузке игры не отправляем команду паузы новой карте.
        failed = sys.exc_info()[0] is not None
        try:
            state = checked('state')
            if state.get('programState') != 'Playing' or state.get('loading') or state.get('map') != expected_map:
                raise SystemExit('the active map changed during the test')
            pause(smoke)
        except (SystemExit, Exception) as exc:
            if not failed: raise
            print(f'could not confirm final test pause: {exc}', file=sys.stderr)


def ticks_run(result, requested):
    if not isinstance(result, dict):
        raise SystemExit('tick did not return a result')
    ran = result.get('ran')
    if result.get('stop') or type(ran) is not int or ran < requested:
        raise SystemExit(f'tick interrupted ({ran}/{requested}): {result.get("stop") or "incomplete run"}')
    return ran
