"""Автономные проверки игрового клиента. Сеть и игра заменены на тестовые ответы."""
import contextlib
import io
import json
import os
from pathlib import Path
import re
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
        self.assertNotIn('saveMode', self.bridge.call_args_list[3].args[0])

    def test_explicit_save_mode_only_for_newgame(self):
        for args in (['--save-mode', 'reload'], ['--difficulty', 'Peaceful'],
                     ['--newgame', '--save-mode', 'yes'], ['--newgame', '--difficulty', ' ']):
            with self.subTest(args=args), self.assertRaises(SystemExit):
                self.start('--model', 'test', *args)
        self.bridge.assert_not_called()

    def test_explicit_newgame_choices_reach_bridge_once(self):
        self.answers['state'] = success(programState='Entry')
        self.answers['capabilities']['result']['newgameSaveModes'] = ['reload', 'commitment']
        for mode in ('reload', 'commitment'):
            self.bridge.reset_mock()
            self.url.return_value = response({'role': 'assistant', 'tool_calls': [tool('snapshot')]})
            self.start('--model', 'test', '--newgame', '--difficulty', 'Peaceful', '--save-mode', mode)
            self.assertEqual(self.sent().count('newgame'), 1)
            self.assertEqual(self.bridge.call_args_list[3].args[0], {
                'cmd': 'newgame', 'timeout': 900, 'dismissIntro': True, 'requireFairPlay': True,
                'requireCore': True, 'difficulty': 'Peaceful', 'saveMode': mode})

    def test_save_mode_on_old_bridge_stops_before_fair_play_change(self):
        self.answers['state'] = success(programState='Entry')
        with self.assertRaisesRegex(SystemExit, 'save mode'):
            self.start('--model', 'test', '--newgame', '--save-mode', 'commitment')
        self.assertEqual(self.sent(), ['state', 'capabilities'])
        self.url.assert_not_called()

    def test_incomplete_storyteller_stops_before_model_and_no_retry(self):
        self.answers['state'] = success(programState='Entry')
        self.answers['newgame'] = success(started=False, stuck='Page_SelectStoryteller', missing=['saveMode'])
        with self.assertRaisesRegex(SystemExit, '--save-mode'):
            self.start('--model', 'test', '--newgame', '--difficulty', 'Peaceful')
        self.assertEqual(self.sent(), ['state', 'capabilities', 'fair-play', 'newgame'])
        self.assertNotIn('saveMode', self.bridge.call_args.args[0])
        self.url.assert_not_called()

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

    def test_exact_limit_and_truncated_error_keep_valid_json(self):
        error = {'operation': 19, 'error': '', 'ok': False}
        error['error'] = 'я' * (agent.MAX_RESULT - len(json.dumps(error, separators=(',', ':'))))
        exact = agent.model_reply('draft', error)
        self.assertEqual(len(exact), agent.MAX_RESULT)
        self.assertEqual(json.loads(exact), error)
        error['error'] += 'я'
        short = agent.model_reply('draft', error)
        self.assertLessEqual(len(short), agent.MAX_RESULT)
        result = json.loads(short)
        self.assertEqual((result['ok'], result['operation'], result['truncated']), (False, 19, True))
        self.assertEqual(result['next']['cmd'], 'state')

    def test_oversized_snapshot_and_help_have_bounded_summaries(self):
        state = {'programState': 'Playing', 'map': 0, 'tick': 42, 'save': 'PRIVATE'}
        self.answers['snapshot'] = success(state=state, colonists=[{'id': 'Pawn1'}],
                                           windows=[{'text': 'PRIVATE' * 1000}])
        text = agent.run_tool('snapshot', {}, 'test')
        self.assertNotIn('PRIVATE', text)
        snapshot = json.loads(text)
        self.assertEqual(snapshot['summary']['state']['map'], 0)
        self.assertEqual(snapshot['summary']['colonists'], 1)
        self.assertEqual(snapshot['next']['cmd'], 'care')
        self.answers['help'] = {'ok': True, 'result': {'draft': 'x' * 6100, 'state': 'y'}}
        help_reply = json.loads(agent.run_tool('help', {}, 'test'))
        self.assertEqual(help_reply['summary']['commands'], ['draft', 'state'])
        self.assertEqual(help_reply['next']['cmd'], 'help')
        self.assertEqual(self.sent(), ['snapshot', 'help'])

    def test_core_help_budget_from_declared_commands(self):
        source = Path(__file__).resolve().parents[2] / 'Source' / 'Commands'
        commands = {}
        pattern = r'\[Command\("([^"]+)", Access\.(\w+), "(.*)"\)\]'
        for file in source.glob('*.cs'):
            for name, level, help_text in re.findall(pattern, file.read_text(encoding='utf-8')):
                commands[name] = f'[{level}] ' + json.loads('"' + help_text + '"')
        self.assertIn('care', commands)
        reply = {'ok': True, 'result': commands}
        raw = json.dumps(reply, ensure_ascii=False, separators=(',', ':'))
        self.assertGreater(len(raw), agent.MAX_RESULT)
        compact = agent.model_reply('help', reply)
        self.assertLessEqual(len(compact), agent.MAX_RESULT)
        self.assertLess(len(compact.encode()), len(raw.encode()) // 2)
        summary = json.loads(compact)['summary']
        self.assertEqual(summary['count'], len(commands))
        self.assertIn('verify', summary['commands'])

    def test_oversized_batch_and_cursor_do_not_claim_complete_data(self):
        for cmd, data in [('batch', [success(text='x' * 6000), {'ok': False}]),
                          ('changes', {'cursor': {'hashes': {'a': 'x' * 6000}}}),
                          ('things', [{'id': 'x' * 7000}])]:
            text = agent.model_reply(cmd, {'ok': True, 'result': data})
            self.assertLessEqual(len(text), agent.MAX_RESULT)
            reply = json.loads(text)
            self.assertTrue(reply['truncated'])
            self.assertNotIn('result', reply)
            if cmd == 'batch':
                self.assertEqual(reply['summary']['failed'], 1)

    def test_owner_commands_blocked_before_post_including_batch(self):
        for cmd in ('Client-Key', 'TELEMETRY'):
            for name, args in [(cmd, {}), ('Batch', {'cmds': [{'cmd': 'draft'}, {'cmd': cmd}]})]:
                result = json.loads(agent.run_tool(name, args, 'test'))
                self.assertEqual(result['code'], 'owner_only')
        self.bridge.assert_not_called()

    def test_uncertain_reply_stops_dependent_actions_in_both_loops(self):
        def disconnected(payload, **kwargs):
            if payload['cmd'] == 'save':
                raise TimeoutError('PRIVATE')
            return self.answers[payload['cmd']]
        self.bridge.side_effect = disconnected
        self.url.return_value = response({'role': 'assistant', 'tool_calls': [tool('save'), tool('load', '2')]})
        self.client.beta.messages.create.return_value = SimpleNamespace(
            stop_reason='tool_use', content=[SimpleNamespace(type='tool_use', name='rimworld', id=cmd,
                                                              input={'cmd': cmd}) for cmd in ('save', 'load')])
        for args in (['--model', 'test'], ['--provider', 'anthropic']):
            self.bridge.reset_mock()
            with self.assertRaisesRegex(SystemExit, 'outcome unknown'):
                self.start(*args, '--steps', '2')
            self.assertEqual(self.sent()[-2:], ['save', 'pause'])
            self.assertEqual(self.sent().count('save'), 1)
            self.assertNotIn('load', self.sent())
        text = agent.run_tool('save', {}, 'test')
        self.assertNotIn('PRIVATE', text)
        self.assertTrue(json.loads(text)['outcomeUnknown'])

    def test_unconfirmed_pause_not_repeated_by_cleanup(self):
        def send(*args, **kw):
            self.answers['pause'] = {'ok': False, 'outcomeUnknown': True, 'operation': 9}
            return response({'role': 'assistant', 'tool_calls': [tool('pause')]})
        self.url.side_effect = send
        with self.assertRaisesRegex(SystemExit, 'outcome unknown'):
            self.start('--model', 'test')
        self.assertEqual(self.sent().count('pause'), 2)  # начальная пауза и один запрос модели

    def test_anthropic_error_flag_does_not_depend_on_field_order(self):
        self.answers['snapshot'] = {'error': 'x' * 100, 'ok': False}
        create = self.client.beta.messages.create
        create.side_effect = [
            SimpleNamespace(stop_reason='tool_use', content=[SimpleNamespace(
                type='tool_use', name='rimworld', id='a', input={'cmd': 'snapshot'})]),
            SimpleNamespace(stop_reason='refusal', content=[])]
        self.start('--provider', 'anthropic', '--steps', '2')
        messages = create.call_args.kwargs['messages']
        self.assertTrue(messages[2]['content'][0]['is_error'])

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
