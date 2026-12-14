#!/usr/bin/env python3
"""Let an LLM play RimWorld through Agent Bridge, in fair-play mode (no cheats).

Local / OpenAI-compatible models (Ollama, LM Studio, llama.cpp server, vLLM…), standard library only:
  python rwb_agent.py --base-url http://localhost:11434/v1 --model qwen3:32b
Anthropic API (official SDK, `pip install anthropic`):
  python rwb_agent.py --provider anthropic
MCP clients can skip this script and add the MCP server (see README) and ask them to play.

Options: --goal "...", --steps 200 (tool calls), --newgame (start a colony from the main menu first),
--log play.jsonl (full transcript). Fair play remains enabled until you turn it off in mod settings.
For custom endpoints, supply --api-key if needed. OPENAI_API_KEY is used only for api.openai.com over HTTPS.
"""
import argparse, http.client, json, os, sys, time, urllib.parse, urllib.request
from pathlib import Path

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rwb

PROMPT = (Path(__file__).with_name('rwb_play_prompt.md')).read_text(encoding='utf-8')
TOOL_DESC = ('Send one command to the running RimWorld game. cmd is the command name, args its arguments. '
             'Start with snapshot; help lists commands (fair play hides cheats).')
TOOL_SCHEMA = {'type': 'object', 'properties': {'cmd': {'type': 'string'}, 'args': {'type': 'object'}}, 'required': ['cmd'],
               'additionalProperties': False}
MAX_RESULT = 6000  # characters of tool output given back to the model per call
MAX_IDLE_TURNS = 3
BRIDGE_ERRORS = (OSError, http.client.HTTPException, ValueError, KeyError)


def run_tool(cmd, args, agent):
    if not isinstance(cmd, str) or not cmd.strip() or (args is not None and not isinstance(args, dict)):
        return '{"ok":false,"error":"expected a nonempty cmd string and an optional args object"}'
    payload = dict(args or {})
    payload.update(cmd=cmd, requireFairPlay=True)
    if cmd.lower() == 'newgame':
        payload.setdefault('dismissIntro', True)
    try: result = rwb.call(payload, agent=agent)
    except BRIDGE_ERRORS as e: result = {'ok': False, 'error': f'bridge request failed: {e}'}
    text = json.dumps(result, ensure_ascii=False, separators=(',', ':'))
    return text if len(text) <= MAX_RESULT else text[:MAX_RESULT] + '…(truncated; use fields/limit/filter)'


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


def setup(newgame, log):
    state = checked_command('state')
    expected = 'Entry' if newgame else 'Playing'
    if state.get('programState') != expected or state.get('loading'):
        raise RuntimeError('start --newgame from the main menu' if newgame else 'load a colony before starting the agent')
    settings = checked_command('capabilities').get('settings')
    if not isinstance(settings, dict) or settings.get('readOnly'):
        raise RuntimeError('cannot start the player: mod settings unavailable or read-only mode enabled')
    if checked_command('fair-play', on=True).get('fairPlay') is not True:
        raise RuntimeError('fair-play: bridge did not confirm fair play')
    if not settings.get('fairPlay'):
        print('Fair play stays on until you turn it off in Options → Mod settings → Agent Bridge.')
    if newgame:
        result = checked_command('newgame', log=log, timeout=900, requireFairPlay=True, dismissIntro=True)
        if result.get('started') is not True:
            reason = 'timed out' if result.get('timeout') else result.get('stuck') or 'could not start a colony'
            raise RuntimeError(f'newgame: {reason}')
    pause()


class Logger:
    def __init__(self, path): self.f = open(path, 'a', encoding='utf-8') if path else None
    def __call__(self, kind, **data):
        line = {'t': round(time.time(), 3), 'kind': kind, **data}
        if self.f: self.f.write(json.dumps(line, ensure_ascii=False) + '\n'); self.f.flush()
        if kind in ('say', 'tool'): print(f"[{kind}] " + (data.get('text') or f"{data.get('cmd')} {json.dumps(data.get('args') or {}, ensure_ascii=False)[:160]} -> {data.get('result', '')[:200]}"), flush=True)


def openai_loop(a, log):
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
            out = run_tool(inp.get('cmd'), inp.get('args'), 'agent:' + a.model)
            log('tool', cmd=inp.get('cmd'), args=inp.get('args'), result=out)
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
    p.add_argument('--log', default='rwb_play.jsonl')
    a = p.parse_args()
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
    try:
        try:
            setup(a.newgame, log)
        except RuntimeError as exc:
            sys.exit(str(exc))
        try:
            if a.provider == 'anthropic':
                rwb_agent_anthropic.loop(a, log, PROMPT, TOOL_DESC, TOOL_SCHEMA, run_tool, client, MAX_IDLE_TURNS)
            else:
                openai_loop(a, log)
        finally:
            # Не скрываем ошибку модели, если к этому моменту мост уже недоступен.
            failed = sys.exc_info()[0] is not None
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
