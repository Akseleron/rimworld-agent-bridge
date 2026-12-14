"""Автономные проверки игрового клиента. Сеть и игра заменены на тестовые ответы."""
import contextlib
import io
import json
import os
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb_agent as agent
import rwb_agent_anthropic as anthropic


def success(**data):
    return {'ok': True, 'result': data}


def response(message):
    return io.BytesIO(json.dumps({'choices': [{'message': message}]}).encode())


def tool(cmd, call_id='1'):
    return {'id': call_id, 'type': 'function', 'function': {
        'name': 'rimworld', 'arguments': json.dumps({'cmd': cmd})}}


class PlayerTests(unittest.TestCase):
    def setUp(self):
        stack = contextlib.ExitStack()
        self.addCleanup(stack.close)
        stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
        self.stderr = stack.enter_context(contextlib.redirect_stderr(io.StringIO()))
        self.url = stack.enter_context(patch.object(agent.urllib.request, 'urlopen'))
        self.client = stack.enter_context(patch.object(anthropic, 'create_client')).return_value
        self.bridge = stack.enter_context(patch.object(agent.rwb, 'call'))
        self.answers = {
            'state': success(programState='Playing'), 'capabilities': success(settings={'fairPlay': False}),
            'fair-play': success(fairPlay=True), 'pause': success(speed='Paused'),
            'newgame': success(started=True), 'snapshot': success(tick=40)}
        self.bridge.side_effect = lambda payload, **kw: self.answers[payload['cmd']]
        stack.enter_context(patch.dict(os.environ, {'OPENAI_API_KEY': 'test-only', 'RWB_LLM_URL': 'http://localhost:11434/v1'}))

    def start(self, *args):
        with patch.object(sys, 'argv', ['rwb_agent.py', '--log', '', '--steps', '1', *args]):
            agent.main()

    def sent(self):
        return [call.args[0]['cmd'] for call in self.bridge.call_args_list]

    def test_bad_arguments_do_not_start_a_colony(self):
        for args in ([], ['--model', 'test', '--steps', '0'], ['--model', 'test', '--base-url', 'bad']):
            with self.assertRaises(SystemExit):
                self.start('--newgame', *args)
        self.bridge.assert_not_called()

    def test_newgame_on_loaded_colony_does_not_change_permissions_or_time(self):
        with self.assertRaisesRegex(SystemExit, 'main menu'):
            self.start('--model', 'test', '--newgame')
        self.assertEqual(self.sent(), ['state'])

    def test_fair_play_must_be_confirmed_before_newgame_or_model(self):
        self.answers['state'] = success(programState='Entry')
        for reply in ({'ok': False, 'error': 'disabled'}, success(fairPlay=False), success(), None):
            self.answers['fair-play'] = reply
            with self.assertRaisesRegex(SystemExit, 'fair-play'):
                self.start('--model', 'test', '--newgame')
        self.assertNotIn('newgame', self.sent())
        self.url.assert_not_called()

    def test_newgame_error_stall_and_timeout_stop_both_backends(self):
        self.answers['state'] = success(programState='Entry')
        for reply in ({'ok': False, 'error': 'failed'}, success(started=False, stuck='Page'),
                      success(started=False, timeout=True), success()):
            self.answers['newgame'] = reply
            for args in (['--model', 'test'], ['--provider', 'claude']):
                with self.assertRaisesRegex(SystemExit, 'newgame'):
                    self.start('--newgame', *args)
        self.url.assert_not_called()
        self.client.beta.messages.create.assert_not_called()

    def test_pause_must_be_confirmed_before_planning(self):
        self.answers['pause'] = success(speed='Normal')
        with self.assertRaisesRegex(SystemExit, 'pause'):
            self.start('--model', 'test')
        self.url.assert_not_called()

    def test_newgame_pause_and_hard_tool_budget(self):
        self.answers['state'] = success(programState='Entry')
        def send(*args, **kw):
            self.assertEqual(self.sent(), ['state', 'capabilities', 'fair-play', 'newgame', 'pause'])
            return response({'role': 'assistant', 'tool_calls': [tool('snapshot'), tool('tick', '2')]})
        self.url.side_effect = send
        self.start('--model', 'test', '--newgame')
        self.assertEqual(self.sent()[-2:], ['snapshot', 'pause'])
        for call in self.bridge.call_args_list[3:]:
            self.assertIs(call.args[0]['requireFairPlay'], True)
        self.assertIs(self.bridge.call_args_list[3].args[0]['dismissIntro'], True)

    def test_explicit_intro_preference_is_preserved(self):
        agent.run_tool('newgame', {'dismissIntro': False}, 'test')
        self.assertIs(self.bridge.call_args.args[0]['dismissIntro'], False)

    def test_anthropic_budget_stops_multiple_calls_in_one_turn(self):
        self.client.beta.messages.create.return_value = SimpleNamespace(
            stop_reason='tool_use', content=[SimpleNamespace(type='tool_use', name='rimworld', id=cmd,
                                                              input={'cmd': cmd}) for cmd in ('snapshot', 'tick')])
        self.start('--provider', 'anthropic')
        self.assertEqual(self.sent()[-3:], ['pause', 'snapshot', 'pause'])

    def test_incomplete_model_turn_cannot_execute_an_order(self):
        choice = {'finish_reason': 'length', 'message': {'role': 'assistant', 'tool_calls': [tool('tick')]}}
        self.url.return_value = io.BytesIO(json.dumps({'choices': [choice]}).encode())
        self.client.beta.messages.create.return_value = SimpleNamespace(
            stop_reason='max_tokens', content=[SimpleNamespace(type='tool_use', name='rimworld', id='1',
                                                               input={'cmd': 'tick'})])
        for args in (['--model', 'test'], ['--provider', 'claude']):
            with self.assertRaisesRegex(SystemExit, 'cut off'):
                self.start(*args)
            self.assertNotIn('tick', self.sent())
            self.assertEqual(self.sent()[-1], 'pause')

    def test_idle_turns_do_not_run_forever(self):
        self.url.side_effect = lambda *a, **k: response({'role': 'assistant', 'content': 'no calls'})
        self.client.beta.messages.create.return_value = SimpleNamespace(stop_reason='end_turn', content=[])
        for args in (['--model', 'test'], ['--provider', 'claude']):
            with self.assertRaisesRegex(SystemExit, 'without tool calls'):
                self.start(*args)
            self.assertEqual(self.sent()[-1], 'pause')
        self.assertEqual(self.url.call_count, 3)
        self.assertEqual(self.client.beta.messages.create.call_count, 3)

    def test_no_fallback_to_snapshot_for_invalid_input(self):
        for cmd, args in [(None, {}), ('', {}), ('tick', ['n']), ('tick', 1)]:
            self.assertFalse(json.loads(agent.run_tool(cmd, args, 'test'))['ok'])
        self.bridge.assert_not_called()

    def test_model_cannot_override_command_or_disable_fair_play_guard(self):
        agent.run_tool('snapshot', {'cmd': 'tick', 'requireFairPlay': False}, 'test')
        self.bridge.assert_called_once_with({'cmd': 'snapshot', 'requireFairPlay': True}, agent='test')

    def test_model_failure_is_not_masked_by_final_pause_error(self):
        def disconnected(*args, **kw):
            self.bridge.side_effect = OSError('connection closed')
            raise RuntimeError('model failed')
        self.url.side_effect = disconnected
        with self.assertRaisesRegex(RuntimeError, 'model failed'):
            self.start('--model', 'test')
        self.assertIn('could not confirm final pause', self.stderr.getvalue())

    def test_failed_final_pause_does_not_report_success(self):
        def disconnected(*args, **kw):
            self.answers['pause'] = {'ok': False, 'error': 'disconnected'}
            return response({'role': 'assistant', 'tool_calls': [tool('snapshot')]})
        self.url.side_effect = disconnected
        with self.assertRaisesRegex(SystemExit, 'could not confirm final pause'):
            self.start('--model', 'test')

    def test_api_key_is_only_sent_to_intended_endpoint(self):
        for endpoint, key, expected in (
                ('http://localhost:11434/v1', None, None),
                ('https://api.openai.com.invalid/v1', None, None),
                ('http://api.openai.com/v1', None, None),
                ('https://api.openai.com:123/v1', None, None),
                ('https://api.openai.com/v1', None, 'Bearer test-only'),
                ('https://custom.invalid/v1', 'explicit', 'Bearer explicit')):
            with self.subTest(endpoint=endpoint):
                self.url.return_value = response({'role': 'assistant', 'tool_calls': [tool('snapshot')]})
                args = ['--api-key', key] if key else []
                self.start('--model', 'test', '--base-url', endpoint, *args)
                request = self.url.call_args.args[0]
                self.assertEqual(request.get_header('Authorization'), expected)
                self.assertNotIn('Authorization', request.headers)


if __name__ == '__main__':
    unittest.main()
