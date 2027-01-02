"""Явный запуск на чистом одноразовом профиле Core + Agent Bridge. Переход к генерации мира не выполняется."""
import argparse
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb_test_guard as guard


def require(condition, message):
    if not condition:
        raise SystemExit(message)


def check_page(result, missing):
    require(result.get('page') == 'Page_SelectStoryteller', 'unexpected setup page')
    options = result['options']
    require(result.get('canNext') is (not missing), 'unexpected canNext')
    require(options.get('missing') == missing, 'unexpected missing choices')
    require(options.get('storyteller') in options['storytellers'], 'no visible storyteller selected')
    require(options.get('saveModes') == ['reload', 'commitment'], 'unexpected save mode options')
    require(options.get('saveMode') == (None if 'saveMode' in missing else 'reload'), 'unexpected save mode')
    require(options.get('difficulty') == (None if 'difficulty' in missing else 'Peaceful'), 'unexpected difficulty')
    return options


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--disposable-profile', action='store_true', required=True)
    parser.parse_args()
    guard.ready_state(False)
    settings = guard.check_settings(False, need_reload=True)
    require(settings.get('fairPlay') is True and settings.get('devMode') is False, 'require fair play, Dev Mode off')
    flags = dict(requireCore=True, requireFairPlay=True)

    def rejected(cmd, expected, **args):
        reply = guard.rwb.call(dict(cmd=cmd, **flags, **args), agent='storyteller-test')
        require(reply.get('ok') is False and expected in reply.get('error', ''), 'unexpected reply to ' + cmd)

    guard.ready_state(False)
    rejected('newgame', 'saveMode', saveMode='ironman')
    guard.ready_state(False)
    result = guard.checked('newgame', **flags)
    missing = ['difficulty', 'saveMode']
    require(result.get('started') is False and result.get('stuck') == 'Page_SelectStoryteller'
            and result.get('missing') == missing, 'blank profile did not stop safely')
    initial = check_page(guard.checked('page', **flags), missing)
    rejected('page-set', 'saveMode', difficulty='Peaceful', saveMode=False)
    rejected('page-set', 'DifficultyDef', difficulty='InvalidFixtureDifficulty', saveMode='reload')
    rejected('page-set', 'StorytellerDef', storyteller='InvalidFixtureStoryteller', saveMode='reload')
    require(check_page(guard.checked('page', **flags), missing) == initial, 'rejected request changed page')
    check_page(guard.checked('page-set', storyteller='Cassandra', difficulty='Peaceful', **flags), ['saveMode'])
    rejected('page-next', 'Page_SelectStoryteller')
    check_page(guard.checked('page', **flags), ['saveMode'])
    ready = check_page(guard.checked('page-set', saveMode='reload', **flags), [])
    require(check_page(guard.checked('page', **flags), []) == ready, 'reading page changed selection')
    print('PASS. Stopped on Page_SelectStoryteller with Reload anytime selected.')


if __name__ == '__main__':
    main()
