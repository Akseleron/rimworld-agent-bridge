"""Автономный вход через rwb_playtest. Все ответы моста локальные."""
import contextlib
import io
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb_playtest as play


class NewGameGuardTests(unittest.TestCase):
    def setUp(self):
        self.menu = {'programState': 'Entry', 'windows': []}
        self.colony = {'programState': 'Playing', 'map': 4, 'speed': 'Paused', 'windows': []}
        self.state = self.menu
        self.caps = {'settings': {'readOnly': False, 'fairPlay': True},
                     'newgameSaveModes': ['reload', 'commitment']}
        self.start = {'started': True, 'map': 4}
        self.sent = []

    def reply(self, request, *, agent):
        self.assertEqual(agent, 'test-setup')
        self.sent.append(request)
        cmd = request['cmd']
        if cmd == 'newgame' and self.start.get('started'):
            self.state = self.colony
        return {'ok': True, 'result': {'state': self.state, 'capabilities': self.caps,
                                      'pause': {'speed': 'Paused'}, 'newgame': self.start}[cmd]}

    def entry(self, *args):
        with patch.object(sys, 'argv', ['rwb_playtest.py', *args]), patch.object(play.rwb, 'call', self.reply), \
                patch.object(play, 'run_checks') as checks, contextlib.redirect_stdout(io.StringIO()):
            play.main()
            checks.assert_called_once()

    def test_clean_profile_uses_explicit_choices_and_pauses(self):
        self.entry('--scenario', 'Crashlanded')
        self.assertEqual([r for r in self.sent if r['cmd'] == 'newgame'], [{
            'cmd': 'newgame', 'scenario': 'Crashlanded', 'timeout': 900, 'requireCore': True,
            'requireFairPlay': True, 'dismissIntro': True, 'storyteller': 'Cassandra',
            'difficulty': 'Peaceful', 'saveMode': 'reload'}])
        self.assertEqual([r['cmd'] for r in self.sent].count('pause'), 2)

    def test_missing_reload_support_stops_before_any_mutation(self):
        self.caps['settings']['fairPlay'] = False
        for modes in (None, 'reload', ['commitment']):
            self.sent.clear()
            self.caps['newgameSaveModes'] = modes
            with self.subTest(modes=modes), self.assertRaisesRegex(SystemExit, 'save modes'):
                self.entry()
            self.assertEqual([r['cmd'] for r in self.sent], ['state', 'capabilities'])

    def test_refusal_never_retries_or_presses_next(self):
        self.start = {'started': False, 'stuck': 'Page_SelectStoryteller', 'missing': ['saveMode']}
        with self.assertRaisesRegex(SystemExit, 'Page_SelectStoryteller'):
            self.entry()
        self.assertEqual([r['cmd'] for r in self.sent], ['state', 'capabilities', 'state', 'newgame'])

    def test_loaded_colony_never_changes_setup(self):
        self.state = self.colony
        del self.caps['newgameSaveModes']
        self.entry('--use-current')
        self.assertTrue(all(r['cmd'] in ('state', 'capabilities', 'pause') for r in self.sent))

    def test_open_page_prevents_start(self):
        self.menu['windows'] = ['Page_SelectStoryteller']
        with self.assertRaisesRegex(SystemExit, 'close open windows'):
            self.entry()
        self.assertEqual(self.sent, [{'cmd': 'state'}])
