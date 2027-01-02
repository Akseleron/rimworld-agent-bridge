"""Validate the documented MCP inputs locally. No commands or workers are run."""
import json
from pathlib import Path
import re
import sys
import types
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
with patch.dict(sys.modules, {'rwb': types.ModuleType('rwb')}), patch.object(sys, 'path', [str(ROOT / 'Tools'), *sys.path]):
    import rwb_mcp as mcp


def examples(filename):
    text = (ROOT / filename).read_text(encoding='utf-8')
    for line in text.splitlines():
        # В PROTOCOL на отдельных строках идут параметры tools/call, в тексте есть шаблоны HTTP.
        if filename.startswith('docs/PROTOCOL'):
            if line.startswith('{"name"'):
                yield json.loads(line)
        else:
            for value in ([line] if line.startswith('{') else re.findall(r'`(\{"(?:cmd|view)".*?\})`', line)):
                yield json.loads(value)


def session(role, mode):
    return mcp.Session(role, enable_guided=mode == 'guided', compact=mode == 'compact')


class Examples(unittest.TestCase):
    def check_fields(self, schema, args):
        # Только ограничения входных полей, используемые в этих схемах.
        self.assertTrue(set(schema['required']) <= args.keys())
        props = schema['properties']
        if schema.get('additionalProperties') is False:
            self.assertTrue(args.keys() <= props.keys())
        for name, value in args.items():
            field = props[name]
            self.assertIs(type(value), {'string': str, 'boolean': bool, 'object': dict}[field['type']])
            if 'enum' in field:
                self.assertIn(value, field['enum'])
            if 'const' in field:
                self.assertEqual(value, field['const'])
            if 'pattern' in field:
                self.assertRegex(value, field['pattern'])
            if 'minLength' in field:
                self.assertGreaterEqual(len(value), field['minLength'])

    def check_input(self, server, params):
        name, args = params['name'], params['arguments']
        tools = {t['name']: t['inputSchema'] for t in server.tools}
        self.check_fields(tools[name], args)
        if name == 'rimworld_step' and args['view'] != 'schema':
            exact = mcp.guided.step_schema(server.profile, args['view'])
            self.assertTrue(exact['ok'])
            self.check_fields(exact['result'], args)
        mcp.tool_params(params, server.tools, server.profile)

    def test_generic_and_http_are_distinct(self):
        for suffix in ('.md', '.ru.md'):
            rows = list(examples('README' + suffix))
            self.assertEqual(len(rows), 2)
            mcp_args, http = rows
            self.assertEqual(mcp_args, dict(cmd=http['cmd'], args={k:v for k,v in http.items() if k != 'cmd'}))
            for role in ('observer', 'player'):
                for mode in ('classic', 'guided', 'compact'):
                    s = session(role, mode)
                    self.check_input(s, dict(name='rimworld', arguments=mcp_args))
                    with self.assertRaisesRegex(mcp.InvalidParams, 'inside args'):
                        mcp.tool_params(dict(name='rimworld', arguments=http), s.tools, role)

    def test_protocol_examples_in_both_languages(self):
        rows = list(examples('docs/PROTOCOL.md'))
        self.assertEqual(rows, list(examples('docs/PROTOCOL.ru.md')))
        self.assertTrue({'rimworld', 'rimworld_context', 'rimworld_draft', 'rimworld_step'} <= {p['name'] for p in rows})
        for params in rows:
            name, args = params['name'], params['arguments']
            modes = ('classic', 'guided', 'compact') if name == 'rimworld' else (
                ('compact',) if name == 'rimworld_step' else ('guided',))
            player_only = name == 'rimworld_draft' or args.get('view') in ('draft', 'verify') or args.get('command') == 'draft'
            for mode in modes:
                self.check_input(session('player', mode), params)
                observer = session('observer', mode)
                if player_only:
                    with self.assertRaises(mcp.InvalidParams):
                        mcp.tool_params(params, observer.tools, 'observer')
                else:
                    self.check_input(observer, params)

    def test_agent_guide_and_play_prompt(self):
        commands = list(examples('docs/AGENT_EXPERIENCE.md'))
        prompt = list(examples('Tools/rwb_play_prompt.md'))
        self.assertTrue({'feed', 'care'} <= {a['cmd'] for a in prompt})
        for args in commands + prompt:
            if 'view' in args:
                for role in ('observer', 'player'):
                    self.check_input(session(role, 'compact'), dict(name='rimworld_step', arguments=args))
                continue
            for mode in ('classic', 'guided', 'compact'):
                params = dict(name='rimworld', arguments=args)
                self.check_input(session('player', mode), params)
                if args['cmd'] != 'draft':
                    self.check_input(session('observer', mode), params)
                else:
                    with self.assertRaises(mcp.InvalidParams):
                        mcp.tool_params(params, session('observer', mode).tools, 'observer')

    def test_guided_misplaced_args_explain_the_shape(self):
        params = dict(name='rimworld_context', arguments=dict(view='care', args={'context': 'a' * 32}))
        for role in ('observer', 'player'):
            s = session(role, 'guided')
            with self.assertRaisesRegex(mcp.InvalidParams, 'directly in arguments'):
                mcp.tool_params(params, s.tools, role)

    def test_playing_guide_matches_prompt_availability(self):
        for suffix in ('.md', '.ru.md'):
            guide = (ROOT / ('docs/PLAYING' + suffix)).read_text(encoding='utf-8')
            self.assertIn('--profile observer', guide)
            self.assertRegex(guide, r'--profile player.*play_rimworld')
        for mode in ('classic', 'guided', 'compact'):
            for role in ('observer', 'player'):
                s = session(role, mode)
                s.receive(b'{"jsonrpc":"2.0","id":1,"method":"prompts/list"}\n')
                prompts = json.loads(s.replies.popleft())['result']['prompts']
                self.assertEqual([p['name'] for p in prompts], ['play_rimworld'] if role == 'player' else [])
                for cmd in ('fair-play', 'page', 'page-set', 'page-next', 'newgame', 'save', 'load', 'saves'):
                    with self.assertRaises(mcp.InvalidParams):
                        mcp.tool_params(dict(name='rimworld', arguments=dict(cmd=cmd)), s.tools, role)
                self.assertFalse(s.waiting)
