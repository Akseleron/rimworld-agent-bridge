#!/usr/bin/env python3
"""Let an LLM play RimWorld through Agent Bridge, in fair-play mode (no cheats).

Local / OpenAI-compatible models (Ollama, LM Studio, llama.cpp server, vLLM…), standard library only:
  python rwb_agent.py --base-url http://localhost:11434/v1 --model qwen3:32b
Anthropic API (official SDK, `pip install anthropic`):
  python rwb_agent.py --provider anthropic
MCP clients can skip this script and add the MCP server (see README) and ask them to play.

Options: --goal "...", --steps 200 (tool calls), --newgame --difficulty Peaceful --save-mode reload,
--log play.jsonl (full transcript). Fair play remains enabled until you turn it off in mod settings.
For custom endpoints, supply --api-key if needed. OPENAI_API_KEY is used only for api.openai.com over HTTPS.
"""
import argparse, http.client, json, os, sys, time, urllib.parse, urllib.request
from pathlib import Path

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rwb

PROMPT = (Path(__file__).with_name('rwb_play_prompt.md')).read_text(encoding='utf-8')
TOOL_DESC = ('Send one command to the running RimWorld game. cmd is the command name, args its arguments. '
             'Start with snapshot. Use help with args.filter for one topic. Listed commands may require more permissions.')
TOOL_SCHEMA = {'type': 'object', 'properties': {'cmd': {'type': 'string'}, 'args': {'type': 'object'}}, 'required': ['cmd'],
               'additionalProperties': False}
MAX_RESULT = 6000  # characters of tool output given back to the model per call
MAX_IDLE_TURNS = 3
BRIDGE_ERRORS = (OSError, http.client.HTTPException, ValueError, KeyError)


def model_reply(cmd, reply):
    def encode(data):
        return json.dumps(data, ensure_ascii=False, allow_nan=False, separators=(',', ':'))

    state = {'cmd': 'state', 'args': {'fields': ['programState', 'loading', 'map', 'tick', 'speed']}}
    compact = {'next': state}
    if isinstance(reply, dict) and type(reply.get('operation')) is int and 0 <= reply['operation'] <= 2**63 - 1:
        compact['operation'] = reply['operation']
    if not isinstance(reply, dict) or type(reply.get('ok')) is not bool or reply.get('outcomeUnknown'):
        compact.update(ok=False, code='outcome_unknown', outcomeUnknown=True,
                       error='No confirmed result. Check game state before repeating an order.')
        return encode(compact)
    text = encode(reply)
    if len(text) <= MAX_RESULT:
        return text

    # Не разрезаем JSON, массив команд или курсор событий посередине.
    compact.update(ok=reply['ok'], truncated=True)
    if isinstance(reply.get('error'), str):
        compact['error'] = reply['error'][:320]
    data = reply.get('result')
    if cmd == 'help' and isinstance(data, dict):
        compact['summary'] = {'commands': sorted(data)[:150], 'count': len(data)}
        compact['next'] = {'cmd': 'help', 'args': {'filter': 'draft'}}
    elif cmd == 'snapshot' and isinstance(data, dict):
        summary = {k: len(data[k]) for k in ('colonists', 'hostiles', 'alerts') if isinstance(data.get(k), list)}
        current = data.get('state')
        if isinstance(current, dict):
            summary['state'] = {k: current[k] for k in state['args']['fields'] if k in current}
        compact['summary'] = summary
        if summary.get('state', {}).get('map') is not None:
            compact['next'] = {'cmd': 'care', 'args': {'section': 'medical'}}
    elif isinstance(data, list):
        compact['summary'] = {'count': len(data)}
        if cmd in ('pawns', 'things'):
            compact['summary']['sampleIds'] = [row['id'] for row in data[:10] if isinstance(row, dict) and 'id' in row]
        if cmd == 'batch':
            compact['summary']['failed'] = sum(isinstance(row, dict) and row.get('ok') is False for row in data)
    text = encode(compact)
    if len(text) <= MAX_RESULT:
        return text
    compact.pop('summary', None)
    return encode(compact)


def run_tool(cmd, args, agent):
    if not isinstance(cmd, str) or not cmd.strip() or (args is not None and not isinstance(args, dict)):
        return '{"ok":false,"error":"expected a nonempty cmd string and an optional args object"}'
    payload = dict(args or {})
    payload.update(cmd=cmd, requireFairPlay=True)
    # Выдача ключей и отправка телеметрии остаются у владельца, включая элементы batch.
    commands = [cmd]
    if cmd.lower() == 'batch' and isinstance(payload.get('cmds'), list):
        commands.extend(row.get('cmd') for row in payload['cmds'] if isinstance(row, dict))
    if any(isinstance(name, str) and name.lower() in ('client-key', 'telemetry') for name in commands):
        return '{"ok":false,"code":"owner_only","error":"This command requires the game owner."}'
    if cmd.lower() == 'newgame':
        payload.setdefault('dismissIntro', True)
    try:
        return model_reply(cmd.lower(), rwb.call(payload, agent=agent))
    except BRIDGE_ERRORS:
        return model_reply(cmd.lower(), None)


def checked_command(cmd, log=None, **args):
    try:
        reply = rwb.call({'cmd': cmd, **args})
    except BRIDGE_ERRORS as exc:
        raise RuntimeError(f'{cmd}: bridge request failed: {exc}') from exc
    if log is not None: log('setup', result=reply)
    if not isinstance(reply, dict) or reply.get('ok') is not True or not isinstance(reply.get('result'), dict):
        error = reply.get('error') if isinstance(reply, dict) else None
        raise RuntimeError(f'{cmd}: {error or "invalid bridge reply"}')
    return reply['result']


def pause():
    if checked_command('pause', requireFairPlay=True).get('speed') != 'Paused':
        raise RuntimeError('pause: game did not confirm the pause')


def setup(newgame, log, *, difficulty=None, save_mode=None):
    state = checked_command('state')
    expected = 'Entry' if newgame else 'Playing'
    if state.get('programState') != expected or state.get('loading'):
        raise RuntimeError('start --newgame from the main menu' if newgame else 'load a colony before starting the agent')
    capabilities = checked_command('capabilities')
    settings = capabilities.get('settings')
    if not isinstance(settings, dict) or settings.get('readOnly'):
        raise RuntimeError('cannot start the player: mod settings unavailable or read-only mode enabled')
    modes = capabilities.get('newgameSaveModes')
    if newgame and save_mode is not None and (not isinstance(modes, list) or save_mode not in modes):
        raise RuntimeError('newgame: the installed bridge does not advertise the requested save mode')
    if checked_command('fair-play', on=True).get('fairPlay') is not True:
        raise RuntimeError('fair-play: bridge did not confirm fair play')
    if not settings.get('fairPlay'):
        print('Fair play stays on until you turn it off in Options → Mod settings → Agent Bridge.')
    if newgame:
        choices = {}
        if difficulty is not None:
            choices['difficulty'] = difficulty
        if save_mode is not None:
            choices['saveMode'] = save_mode
        result = checked_command('newgame', log=log, timeout=900, requireCore=True, requireFairPlay=True,
                                 dismissIntro=True, **choices)
        if result.get('started') is not True:
            if result.get('stuck') == 'Page_SelectStoryteller':
                raise RuntimeError('newgame: check page and choose the missing settings in game. '
                                   'For a fresh start supply --difficulty and --save-mode.')
            reason = 'timed out' if result.get('timeout') else result.get('stuck') or 'could not start a colony'
            raise RuntimeError(f'newgame: {reason}')
    pause()


class Logger:
    def __init__(self, path): self.f = open(path, 'a', encoding='utf-8') if path else None
    def __call__(self, kind, **data):
        line = {'t': round(time.time(), 3), 'kind': kind, **data}
        if self.f: self.f.write(json.dumps(line, ensure_ascii=False) + '\n'); self.f.flush()
        if kind in ('say', 'tool'): print(f"[{kind}] " + (data.get('text') or f"{data.get('cmd')} {json.dumps(data.get('args') or {}, ensure_ascii=False)[:160]} -> {data.get('result', '')[:200]}"), flush=True)


def openai_loop(a, log, invoke):
    """Chat Completions with function calling; works with any OpenAI-compatible server."""
    url = a.base_url.rstrip('/') + '/chat/completions'
    endpoint = urllib.parse.urlsplit(url)
    key = a.api_key
    if key is None and endpoint.scheme == 'https' and endpoint.netloc.lower() in ('api.openai.com', 'api.openai.com:443'):
        key = os.environ.get('OPENAI_API_KEY')
    tools = [{'type': 'function', 'function': {'name': 'rimworld', 'description': TOOL_DESC, 'parameters': TOOL_SCHEMA}}]
    messages = [{'role': 'system', 'content': PROMPT}, {'role': 'user', 'content': a.goal}]
    steps = idle = 0
    while steps < a.steps:
        body = json.dumps({'model': a.model, 'messages': messages, 'tools': tools, 'tool_choice': 'auto'}).encode()
        req = urllib.request.Request(url, body, {'Content-Type': 'application/json'})
        if key:
            req.add_unredirected_header('Authorization', 'Bearer ' + key)
        with urllib.request.urlopen(req, timeout=600) as r:
            choice = json.loads(r.read())['choices'][0]
        msg = choice['message']
        messages.append({k: v for k, v in msg.items() if k in ('role', 'content', 'tool_calls')})
        if msg.get('content'): log('say', text=msg['content'])
        if msg.get('refusal') or choice.get('finish_reason') == 'content_filter':
            log('say', text='[the model declined this turn]')
            break
        calls = msg.get('tool_calls') or []
        if choice.get('finish_reason') == 'length' and calls:
            sys.exit('stopped: model reply was cut off during a tool call')
        if not calls:
            idle += 1
            if idle >= MAX_IDLE_TURNS:
                sys.exit('stopped after repeated replies without tool calls')
            messages.append({'role': 'user', 'content': 'Continue playing: take a snapshot, decide, act, advance time.'})
            continue
        idle = 0
        for c in calls[:a.steps - steps]:
            fn = c['function']
            call_id = c['id']
            try: inp = json.loads(fn.get('arguments') or '{}')
            except (TypeError, ValueError): inp = {}
            if fn.get('name') != 'rimworld' or not isinstance(inp, dict): inp = {}
            out = invoke(inp.get('cmd'), inp.get('args'), 'agent:' + a.model)
            messages.append({'role': 'tool', 'tool_call_id': call_id, 'content': out})
            steps += 1
        # Local models have small contexts: keep the system prompt, the goal and the most recent exchanges.
        if len(messages) > 80:
            tail = messages[-60:]
            while tail and tail[0]['role'] == 'tool': tail = tail[1:]
            messages = messages[:2] + tail


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('--provider', type=lambda name: 'anthropic' if name == 'claude' else name, choices=['openai', 'anthropic'], default='openai')
    p.add_argument('--base-url', default=os.environ.get('RWB_LLM_URL', 'http://localhost:11434/v1'))
    p.add_argument('--model', default=None)
    p.add_argument('--api-key', help='API key for the selected OpenAI-compatible endpoint')
    p.add_argument('--effort', default='high', help='Anthropic effort: low|medium|high|xhigh|max')
    p.add_argument('--goal', default='Play this colony: survive, grow, and work towards escaping the planet.')
    p.add_argument('--steps', type=int, default=200)
    p.add_argument('--newgame', action='store_true', help='start a new colony first (game must be in the main menu)')
    p.add_argument('--difficulty', help='new colony difficulty defName, e.g. Peaceful')
    p.add_argument('--save-mode', choices=('reload', 'commitment'),
                   help='new colony save mode. Commitment restricts reloading. Omit to keep the current selection.')
    p.add_argument('--log', default='rwb_play.jsonl')
    a = p.parse_args()
    if not a.newgame and (a.difficulty is not None or a.save_mode is not None):
        p.error('--difficulty and --save-mode require --newgame')
    if a.difficulty is not None and not a.difficulty.strip():
        p.error('--difficulty must be a nonempty defName')
    if a.steps <= 0: p.error('--steps must be positive')
    if a.provider == 'openai':
        if not (a.model and a.model.strip()):
            p.error('--model is required for OpenAI-compatible servers (e.g. qwen3:32b)')
        try:
            endpoint = urllib.parse.urlsplit(a.base_url)
            if endpoint.scheme not in ('http', 'https') or not endpoint.hostname or endpoint.port == 0:
                raise ValueError()
        except ValueError:
            p.error('--base-url must be a valid HTTP or HTTPS endpoint')
    else:
        import rwb_agent_anthropic
        client = rwb_agent_anthropic.create_client()
    log = Logger(a.log)
    final_pause = True

    def invoke(cmd, args, identity):
        nonlocal final_pause
        text = run_tool(cmd, args, identity)
        reply = json.loads(text)
        if reply.get('outcomeUnknown') and cmd.lower() == 'pause':
            final_pause = False
        log('tool', cmd=cmd, args=None if reply.get('code') == 'owner_only' else args, result=text)
        if reply.get('outcomeUnknown'):
            raise SystemExit('stopped: action outcome unknown. Check state and operations before resuming.')
        return text

    try:
        try:
            setup(a.newgame, log, difficulty=a.difficulty, save_mode=a.save_mode)
        except RuntimeError as exc:
            sys.exit(str(exc))
        try:
            if a.provider == 'anthropic':
                rwb_agent_anthropic.loop(a, log, PROMPT, TOOL_DESC, TOOL_SCHEMA, invoke, client, MAX_IDLE_TURNS)
            else:
                openai_loop(a, log, invoke)
        finally:
            # Не скрываем ошибку модели, если к этому моменту мост уже недоступен.
            failed = sys.exc_info()[0] is not None
            if final_pause:
                try:
                    pause()
                except RuntimeError as exc:
                    message = f'could not confirm final pause: {exc}'
                    if not failed: sys.exit(message)
                    print(message, file=sys.stderr)
    except KeyboardInterrupt: print('\nstopped')
    finally:
        if log.f: log.f.close()


if __name__ == '__main__':
    main()
