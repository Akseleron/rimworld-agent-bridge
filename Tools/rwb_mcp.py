#!/usr/bin/env python3
"""Local MCP stdio server. Start with python3 and the full path to rwb_mcp.py."""
import argparse
from collections import OrderedDict, deque
from copy import deepcopy
from dataclasses import dataclass
import json
import os
import sys
import threading

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rwb
import rwb_guided as guided

PROTOCOL = '2025-06-18'

LIVE_HELP = ("Live control of the running RimWorld (Agent Bridge mod). Pass cmd plus its args. Call cmd='help' for the full list. "
             "Observe: changes care verify conflicts snapshot capabilities state map pawns pawn things cell area alerts letters feed windows gizmos menu inspect resources factions quests world "
             "debug-list saves defs def mods perf patches research errors operations profile. Act: pause speed tick select camera draft move attack job-end gizmo target "
             "menu-choose dialog window letter designate build zone bills work schedule research-set spawn destroy teleport kill damage heal hediff "
             "need skill forbid equip drop quit incident weather condition godmode goodwill research-finish build-instant quest-accept debug save load quicktest main-menu screenshot. "
             "Play (fair, like a human): trade trade-set trade-accept caravans caravan-form caravan-move world-objects world-tile world-menu world-menu-choose world-target policies assign area-edit storage prisoner colony newgame newgame-open page page-set page-next fair-play. Flow: wait batch. Power: obj (reflect live objects), exec. Other mods may add commands (see capabilities.extensions). "
             "Things are addressed by ThingID (e.g. Human123), cells by x,z. Start with cmd='snapshot'. Any command accepts "
             "fields:[...] to shrink output and timeout (seconds) for waiting commands. Gizmos: prefer the language-independent 'key'.")
TOOLS = [
    {'name': 'rimworld', 'description': LIVE_HELP,
     'inputSchema': {'type': 'object', 'properties': {'cmd': {'type': 'string'}, 'args': {'type': 'object', 'description': 'command arguments, e.g. {"ids":["Human12"],"x":40,"z":55}'}},
                     'required': ['cmd'], 'additionalProperties': False}},
    {'name': 'rimworld_eval', 'description': 'Compile and run C# inside the running game on the main thread. Body of `static object Run(Dictionary<string, object> args)`; '
     'usings Verse, RimWorld, Verse.AI, RimWorld.Planet, UnityEngine, HarmonyLib, System.Linq included. A bare expression is returned. Requires DevMode.',
     'inputSchema': {'type': 'object', 'properties': {'code': {'type': 'string'}, 'depth': {'type': 'integer', 'default': 2}, 'args': {'type': 'object'}}, 'required': ['code']}},
    {'name': 'rimworld_source', 'description': 'Decompile a game or mod type (full name, e.g. Verse.Pawn, RimWorld.JobDriver_Wait). Optional grep regex returns matching lines with context.',
     'inputSchema': {'type': 'object', 'properties': {'type': {'type': 'string'}, 'grep': {'type': 'string'}, 'assembly': {'type': 'string'}}, 'required': ['type']}},
    {'name': 'rimworld_defs', 'description': 'Search XML Defs (game Data, Mods, Workshop) by regex on defName/Name/label; returns the XML.',
     'inputSchema': {'type': 'object', 'properties': {'query': {'type': 'string'}, 'type': {'type': 'string', 'description': 'e.g. ThingDef'}, 'limit': {'type': 'integer', 'default': 20}, 'full': {'type': 'boolean', 'default': True}}, 'required': ['query']}},
    {'name': 'rimworld_log', 'description': 'Read Player.log (works without the bridge, e.g. after a crash).',
     'inputSchema': {'type': 'object', 'properties': {'lines': {'type': 'integer', 'default': 200}, 'grep': {'type': 'string'}, 'errors': {'type': 'boolean'}, 'previous': {'type': 'boolean'}}}},
]


OBSERVE = frozenset("""
    help capabilities state snapshot map colony pawns pawn things cell area alerts letters feed
    inspect resources factions quests world caravans world-objects world-tile research policies
    perf tps wait care changes verify
""".split())
PLAY = OBSERVE.union("""
    windows gizmos menu world-menu trade pause speed tick select camera draft move attack job-end
    gizmo target menu-choose dialog window letter designate build zone bills work schedule
    research-set forbid equip drop quest-accept trade-set trade-accept trade-cancel caravan-form
    caravan-move world-menu-choose world-target assign area-edit storage prisoner
""".split())


class InvalidParams(ValueError): pass
class Stopped(Exception): pass


def profile_tools(profile, *, compact=False):
    if compact:
        if profile not in ('observer', 'player'):
            raise ValueError('compact mode needs an observer or player profile')
        fallback = {'name': 'rimworld', 'description': f'Fair-play {profile}. Discover with cmd=help and args.filter. Inspect with cmd=pawn and args.id.',
                    'inputSchema': {'type': 'object', 'properties': {'cmd': {'type': 'string'}, 'args': {'type': 'object'}},
                                    'required': ['cmd'], 'additionalProperties': False}}
        if profile == 'observer':
            fallback['annotations'] = {'readOnlyHint': True}
        return [fallback, guided.compact_tool(profile)]
    if profile == 'full':
        return TOOLS
    tool = deepcopy(TOOLS[0])
    tool['description'] = (f'RimWorld {profile}. Fair play must already be enabled. Start with snapshot. '
                           'Use help for supported arguments. Use feed page=true with after=cursor and stream '
                           'to catch up. Check gap and reset before relying on event history.')
    tool['inputSchema']['properties']['cmd']['enum'] = sorted(OBSERVE if profile == 'observer' else PLAY)
    if profile == 'observer':
        tool['annotations'] = {'readOnlyHint': True}
    return [tool]


def tool_params(p, tools, profile):
    tool = next((t for t in tools if t['name'] == p.get('name')), None)
    if tool is None: raise InvalidParams('unknown or missing tool name')
    a = p.get('arguments', {})
    if not isinstance(a, dict): raise InvalidParams('arguments must be an object')
    schema = tool['inputSchema']
    # Потеря speed=0 или on=false меняет смысл приказа ещё до отправки в игру.
    if tool['name'] == 'rimworld' and set(a) - {'cmd', 'args'}:
        raise InvalidParams('Only cmd and args are allowed. Put command parameters inside args, '
                            'e.g. {"cmd":"state","args":{"fields":["programState"]}}.')
    for key in schema.get('required', []):
        if key not in a: raise InvalidParams(f'missing argument: {key}')
    types = {'string': str, 'object': dict, 'integer': int, 'boolean': bool}
    for key, value in a.items():
        kind = schema['properties'].get(key, {}).get('type')
        if kind and (not isinstance(value, types[kind]) or (kind == 'integer' and isinstance(value, bool))):
            raise InvalidParams(f'{key} must be {kind}')
    name = tool['name']
    if name == guided.STEP:
        if a['view'] == 'schema':
            if set(a) != {'view', 'command'} or a['command'] not in guided.views(profile):
                raise InvalidParams('Use view=schema and command from the listed actions, for example care.')
            return name, a
        if a['view'] == 'draft':
            name, a = guided.DRAFT, {k: v for k, v in a.items() if k != 'view'}
        else:
            name = guided.READ
    if name in (guided.READ, guided.DRAFT):
        if not guided.validate(name, a, profile):
            if tool['name'] == guided.STEP:
                view = p['arguments']['view']
                if view in guided.views(profile):
                    raise InvalidParams(f'Check inputs with view=schema and command={view}.')
                raise InvalidParams('View unavailable. Check the views listed for this profile.')
            raise InvalidParams('Put the listed fields directly in arguments, without cmd or args. '
                                'Only view=state can omit context.')
    elif profile != 'full' and a['cmd'] not in (OBSERVE if profile == 'observer' else PLAY):
        raise InvalidParams(f'command unavailable in {profile} profile')
    return name, a


def valid_id(value):
    return type(value) in (str, int)


def response(rid, result=None, code=None, message=None):
    msg = {'jsonrpc': '2.0', 'id': rid}
    if code is None:
        msg['result'] = result
    else:
        msg['error'] = {'code': code, 'message': message}
    return (json.dumps(msg, ensure_ascii=False, allow_nan=False, separators=(',', ':')) + '\n').encode()


@dataclass(eq=False)
class Job:
    rid: object
    name: str
    args: dict
    client: str
    size: int
    sent: bool = False
    terminal: str = ''
    effect: tuple = ()
    before_delivery: bool = False
    observed_id: object = None


class Session:
    # Один сеанс stdio, один владелец HTTP-соединения и один писатель stdout.
    MAX_LINE = 8 * 1024 * 1024
    MAX_WAITING = 32
    MAX_WAIT_BYTES = 16 * 1024 * 1024
    MAX_REPLIES = 64
    MAX_REPLY_BYTES = 32 * 1024 * 1024
    MAX_IDS = 65536
    MAX_ID_BYTES = 4 * 1024 * 1024
    DRAIN_SECONDS = 5

    def __init__(self, profile, *, enable_guided=False, compact=False):
        self.profile = profile
        self.tools = profile_tools(profile, compact=compact)
        self.guide = None
        if compact or enable_guided:
            self.guide = guided.start(profile, guided.STEP if compact else guided.READ)
        if enable_guided and not compact:
            fallback = dict(self.tools[0], description='Use cmd=help with args.filter. Inspect with cmd=pawn and args.id.')
            self.tools = [fallback, *self.tools[1:], *guided.tools(profile)]
        self.context = None
        self.order_blocked = 'permission_denied'
        self.actors = {}
        self.care_tick = None
        self.pending_order = None
        self.delivery = None
        self.delivered_id = None
        self.publishing = None
        self.client = 'mcp'
        self.initialized = False
        self.ids = set()
        self.id_bytes = 0
        self.cv = threading.Condition()
        self.waiting = OrderedDict()
        self.wait_bytes = 0
        self.active = None
        self.replies = deque()
        self.reply_bytes = 0
        self.eof = self.stopped = False

    def _finish(self, job, line=None):
        # Под cv только один из двух исходов может победить. Поздний результат игнорируем.
        if job.terminal:
            return
        if line is None:
            job.terminal = 'outcomeUnknown' if job.sent else 'withdrawn'
        elif self._publish(line):
            job.terminal = 'answered'
            if job.effect and not self.eof:
                # Единственный исполнитель не начинает следующий переход, пока писатель
                # не подтвердит именно эту строку. Не удерживаем весь ответ повторно.
                self.delivery = (line, job.rid, job.effect)
                for queued in self.waiting.values():
                    queued.before_delivery = True

    def _delivered(self, line):
        with self.cv:
            if self.delivery is None or self.delivery[0] is not line:
                return
            _, rid, (kind, value) = self.delivery
            self.delivery = None
            self.publishing = None
            self.cv.notify_all()
            if self.stopped or self.eof:
                return
            self.delivered_id = rid
            if kind == 'state':
                self.context, self.order_blocked = value
            elif kind == 'care':
                self.care_tick, self.actors = value
            elif kind == 'release' and self.pending_order == value:
                self.pending_order = None

    def _withdraw(self):
        if self.active:
            self._finish(self.active)
        for job in self.waiting.values():
            self._finish(job)
        self.waiting.clear()
        self.wait_bytes = 0

    def _stop(self):
        self.stopped = True
        self.delivery = None
        self.publishing = None
        self._withdraw()
        self.replies.clear()
        self.reply_bytes = 0
        self.cv.notify_all()

    def _publish(self, line):
        if self.stopped:
            return
        if len(self.replies) >= self.MAX_REPLIES or self.reply_bytes + len(line) > self.MAX_REPLY_BYTES:
            self._stop()
            return
        self.replies.append(line)
        self.reply_bytes += len(line)
        self.cv.notify_all()
        return True

    def cancel(self, params):
        if not isinstance(params, dict) or not valid_id(params.get('requestId')):
            return
        if 'reason' in params and not isinstance(params['reason'], str):
            return
        rid = params['requestId']
        with self.cv:
            # Зафиксированный ответ не отзываем. Отмена до flush запрещает использовать
            # его для следующего приказа, в том числе при уже начавшейся записи.
            if self.delivery is not None and self.delivery[1] == rid:
                self.delivery = None
                self.publishing = None
                self.cv.notify_all()
            job = self.waiting.pop(rid, None)
            if job:
                self.wait_bytes -= job.size
                self._finish(job)
            elif self.active and self.active.rid == rid:
                self._finish(self.active)

    def _submit(self, rid, params, size, observed):
        if 'task' in params:
            raise InvalidParams('MCP tasks are not supported')
        name, args = tool_params(params, self.tools, self.profile)
        with self.cv:
            if self.stopped or self.eof:
                return
            outstanding = len(self.waiting) + int(self.active is not None) + len(self.replies)
            if (len(self.waiting) < self.MAX_WAITING and self.wait_bytes + size <= self.MAX_WAIT_BYTES
                    and outstanding < self.MAX_REPLIES - 1):
                previous, early, publishing = observed
                early = early or self.delivery is not None
                # Клиент мог уже прочитать строку, пока write/flush ещё не вернулся.
                # Только одно продолжение ждёт именно этот ответ. Общие приказы
                # и любые мутации во время выдачи verify остаются запрещены.
                if publishing is not None and (
                        name == guided.READ or (name == guided.DRAFT and publishing[1] == 'care')
                        or (name == 'rimworld' and self.profile != 'full' and args['cmd'] in OBSERVE)):
                    previous, early = publishing[0], False
                    if self.publishing is publishing:
                        self.publishing = None
                self.waiting[rid] = Job(rid, name, args, self.client, size,
                                        before_delivery=early, observed_id=previous)
                self.wait_bytes += size
                self.cv.notify_all()
                return
        return response(rid, code=-32000, message='MCP queue full')

    def _request(self, rid, method, p, size, observed):
        if not isinstance(p, dict):
            raise InvalidParams('params must be an object')
        if method == 'initialize':
            info = p.get('clientInfo', {})
            if self.initialized or not isinstance(info, dict) or not isinstance(p.get('protocolVersion', PROTOCOL), str):
                raise InvalidParams('invalid or repeated initialization')
            self.client = ('mcp:' + str(info.get('name', 'client')))[:48]
            self.initialized = True
            return response(rid, {'protocolVersion': PROTOCOL, 'capabilities': {'tools': {}, 'prompts': {}},
                                  'serverInfo': {'name': 'rimworld-agent-bridge', 'version': '1.2.0'},
                                  'instructions': self.guide or 'Cancellation may leave the action running. '
                                                  'Check the effect. Do not replay an unconfirmed order.'})
        if method == 'tools/list':
            return response(rid, {'tools': self.tools})
        if method == 'tools/call':
            return self._submit(rid, p, size, observed)
        if method == 'ping':
            return response(rid, {})
        if method == 'prompts/list':
            prompts = [] if self.profile == 'observer' else [
                {'name': 'play_rimworld', 'description': 'Play the running colony fairly (no cheats) as the player',
                 'arguments': [{'name': 'goal', 'description': 'what to aim for', 'required': False}]}]
            return response(rid, {'prompts': prompts})
        if method == 'prompts/get':
            if self.profile == 'observer' or p.get('name') != 'play_rimworld':
                raise InvalidParams('unknown or missing prompt name')
            a = p.get('arguments', {})
            if not isinstance(a, dict) or not isinstance(a.get('goal', ''), str):
                raise InvalidParams('prompt arguments must contain a string goal')
            if self.guide:
                goal = a.get('goal') or 'Report the colony situation without changing it.'
                text = self.guide + '\n\nGoal: ' + goal
                return response(rid, {'messages': [{'role': 'user', 'content': {'type': 'text', 'text': text}}]})
            goal = a.get('goal') or 'Survive, grow, and work towards escaping the planet.'
            with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'rwb_play_prompt.md'), encoding='utf-8') as f:
                text = f.read()
            text += '\n\nFirst use rimworld cmd=capabilities with args.fields=["settings"]. Goal: ' + goal
            return response(rid, {'messages': [{'role': 'user', 'content': {'type': 'text', 'text': text}}]})
        return response(rid, code=-32601, message='method not found')

    def receive(self, line):
        # Выдача могла закончиться во время разбора уже принятой строки.
        with self.cv:
            observed = self.delivered_id, self.delivery is not None, self.publishing
        # Таблица id принадлежит только читателю. Храним id до конца сеанса без вытеснения.
        rid = None
        try:
            req = json.loads(line.decode('utf-8'))
            if not isinstance(req, dict) or req.get('jsonrpc') != '2.0' or not isinstance(req.get('method'), str):
                reply = response(None, code=-32600, message='invalid request')
            elif 'id' not in req:
                if req['method'] == 'notifications/cancelled':
                    self.cancel(req.get('params'))
                return
            elif not valid_id(req['id']) or req['id'] in self.ids:
                reply = response(None, code=-32600, message='invalid or duplicate request id')
            else:
                size = len(str(req['id']).encode())
                if len(self.ids) >= self.MAX_IDS or self.id_bytes + size > self.MAX_ID_BYTES:
                    error = response(req['id'], code=-32000, message='request id limit reached, reconnect')
                    with self.cv:
                        self._publish(error)
                        self.eof = True
                        self.cv.notify_all()
                    return
                rid = req['id']
                self.ids.add(rid)
                self.id_bytes += size
                reply = self._request(rid, req['method'], req.get('params', {}), len(line), observed)
        except InvalidParams as e:
            reply = response(rid, code=-32602, message=str(e))
        except (ValueError, RecursionError):
            reply = response(None, code=-32700, message='parse error')
        except Exception:
            reply = response(rid, code=-32603, message='internal error')
        if reply is not None:
            with self.cv:
                self._publish(reply)

    def _invoke(self, job):
        def checkpoint(sending=False):
            # До этой границы отмена запрещает отправку. Позже результат игры может быть неизвестен.
            with self.cv:
                if job.terminal or self.active is not job or self.stopped:
                    raise Stopped()
                if sending:
                    job.sent = True
                    if job.name == guided.DRAFT:
                        self.pending_order = (job.args['context'], job.args['id'], job.args['on'])
                        self.actors.clear()

        def before_send():
            checkpoint(sending=True)

        checkpoint()
        name, a = job.name, job.args
        if name == guided.STEP and a['command'] == 'verify':
            # Локальная справка для восстановления не обращается к игре.
            return guided.step_schema(self.profile, 'verify')
        # Один исполнитель. До получения квитанции даже следующий уже поставленный
        # в очередь вызов не может отправить повторный приказ через общий инструмент.
        with self.cv:
            if job.before_delivery or self.delivery is not None or job.observed_id != self.delivered_id:
                if self.pending_order is not None:
                    return guided.failure('verification_required', True)
                return guided.failure('refresh_context')
            if self.pending_order is not None and not (name == guided.READ and a['view'] == 'verify'
                                                      and a['context'] == self.pending_order[0]):
                return guided.failure('verification_required', True)
        if name == guided.STEP:
            return guided.step_schema(self.profile, a['command'])
        if name in (guided.READ, guided.DRAFT):
            view = 'draft' if name == guided.DRAFT else a['view']
            if view == 'state':
                self.context = None
                self.order_blocked = 'permission_denied'
            elif a['context'] != self.context:
                return guided.failure('stale_context')
            if view in ('state', 'care'):
                self.care_tick = None
                self.actors.clear()
            if view == 'draft':
                if self.order_blocked:
                    return guided.failure(self.order_blocked)
                if self.actors and a['id'] not in self.actors:
                    return guided.failure('unknown_actor')
                if not self.actors:
                    return guided.failure('refresh_context')
                if self.actors[a['id']] == a['on']:
                    return dict(guided.failure('refresh_context'), next='Already in the requested state. Stop here.')
            out = guided.invoke(rwb.call, name, a, self.profile, job.client, before_send)
            if view == 'verify' and self.pending_order:
                if out['ok']:
                    receipt = out['result']
                    if (receipt['id'], receipt['requested']) != self.pending_order[1:]:
                        out = guided.failure('outcome_unknown', True)
                if not out['ok']:
                    out.update(outcomeUnknown=True, next='Check the game with the player. Do not retry the order.')
            if view == 'draft' and job.sent and not out['ok'] and not out.get('outcomeUnknown'):
                job.effect = ('release', self.pending_order)
            if out['ok']:
                data = out['result']
                if view == 'state':
                    blocked = None if data['canOrder'] else data.get('blocked', 'permission_denied')
                    job.effect = ('state', (data.get('context'), blocked))
                elif view in ('care', 'verify'):
                    # Игра выдаёт Int32. Проверка может быть позже приказа, но не раньше наблюдения.
                    tick = data.get('tick')
                    valid_tick = type(tick) is int and -(2**31) <= tick < 2**31
                    if view == 'care':
                        if not valid_tick:
                            return dict(guided.failure('refresh_context'),
                                        next='Invalid care tick. Stop and read state and care again.')
                        actors = {p['id']: p['drafted'] for p in data['actors']}
                        job.effect = ('care', (tick, actors))
                    elif not valid_tick or self.care_tick is None or tick < self.care_tick:
                        return dict(guided.failure('outcome_unknown', True),
                                    next='Missing, invalid or stale receipt tick. Check with the player. Do not retry the order.')
                    elif self.pending_order:
                        job.effect = ('release', self.pending_order)
            return out
        if name == 'rimworld':
            payload = dict(a.get('args') or {})
            payload['cmd'] = a['cmd']
            if 'guided' in payload and a['cmd'].lower() in ('state', 'care', 'draft', 'verify'):
                return guided.failure('invalid_arguments')
            if self.profile != 'full':
                payload.update(requireFairPlay=True, requireCore=True)
            out = rwb.call(payload, agent=job.client, before_send=before_send)
            if self.profile != 'full' and a['cmd'] == 'help' and isinstance(out.get('result'), dict):
                allowed = OBSERVE if self.profile == 'observer' else PLAY
                out['result'] = {k: v for k, v in out['result'].items() if k in allowed}
            return out
        if name == 'rimworld_eval':
            return rwb.eval_code(a['code'], a.get('depth', 2), a.get('args'),
                                 checkpoint=checkpoint, before_send=before_send)
        if name == 'rimworld_source':
            return rwb.source(a['type'], a.get('assembly'), a.get('grep'), checkpoint=checkpoint)
        if name == 'rimworld_defs':
            return rwb.defs(a['query'], a.get('type'), a.get('limit', 20), a.get('full', True), checkpoint=checkpoint)
        if name == 'rimworld_log':
            return rwb.log(a.get('lines', 200), a.get('grep'), a.get('errors', False), a.get('previous', False))
        raise InvalidParams('unknown tool')

    def _execute(self, job):
        def encode(out):
            text = json.dumps(out, ensure_ascii=False, allow_nan=False, separators=(',', ':'))
            result = {'content': [{'type': 'text', 'text': text}], 'isError': not out.get('ok', True)}
            if job.name in (guided.READ, guided.DRAFT, guided.STEP):
                result['structuredContent'] = out
            return response(job.rid, result)

        try:
            out = self._invoke(job)
            with self.cv:
                if job.terminal:
                    return None
            line = encode(out)
            if len(line) > self.MAX_REPLY_BYTES:
                raise ValueError('response too large')
            return line
        except Stopped:
            return None
        except Exception as e:
            job.effect = ()
            if job.name in (guided.READ, guided.DRAFT, guided.STEP):
                uncertain = job.sent and job.name == guided.DRAFT
                return encode(guided.failure('outcome_unknown' if uncertain else 'read_failed', uncertain))
            error = {'ok': False, 'error': 'tool failed: ' + type(e).__name__}
            if job.sent:
                error.update(outcomeUnknown=True, error='No confirmed result. Check game state before retrying.')
            return encode(error)

    def _worker(self):
        while True:
            with self.cv:
                self.cv.wait_for(lambda: (self.waiting and self.delivery is None) or self.eof or self.stopped)
                if self.stopped or not self.waiting:
                    return
                _, job = self.waiting.popitem(last=False)
                self.wait_bytes -= job.size
                self.active = job
            line = self._execute(job)
            with self.cv:
                self._finish(job, line)
                self.active = None
                self.cv.notify_all()

    def _write(self, output):
        while True:
            with self.cv:
                self.cv.wait_for(lambda: self.stopped or self.replies or
                                 (self.eof and not self.waiting and self.active is None))
                if self.stopped or not self.replies:
                    return
                line = self.replies.popleft()
                self.reply_bytes -= len(line)
            self._write_line(output, line)

    def _write_line(self, output, line):
        with self.cv:
            delivery = self.delivery
        tail = line
        if delivery is not None and delivery[0] is line:
            # До начала выдачи разделителя care никакой приказ не может
            # зависеть от этой строки. Запись в канал не держит блокировку.
            if delivery[2][0] == 'care':
                if output.write(line[:-1]) != len(line) - 1:
                    raise BrokenPipeError()
                output.flush()
                tail = line[-1:]
            with self.cv:
                if self.delivery is delivery:
                    self.publishing = (delivery[1], delivery[2][0])
        # После короткой записи граница JSON-строки потеряна. Повторять запись нельзя.
        if output.write(tail) != len(tail):
            raise BrokenPipeError()
        output.flush()
        self._delivered(line)

    def _read(self, source):
        while True:
            line = source.readline(self.MAX_LINE + 1)
            if len(line) > self.MAX_LINE:
                raise ValueError('MCP line too long')
            if not line.endswith(b'\n'):
                # В установленном MCP-сеансе EOF начинает остановку. Старый пакетный
                # клиент без initialize закрывает stdin перед чтением готовых ответов.
                with self.cv:
                    self.eof = True
                    if self.initialized:
                        self._withdraw()
                    self.cv.notify_all()
                return
            if line.strip():
                self.receive(line)
            with self.cv:
                if self.eof or self.stopped:
                    return

    def run(self, source, output):
        def guarded(action, *args):
            try:
                action(*args)
            except Exception:
                with self.cv:
                    self._stop()

        writer = threading.Thread(target=guarded, args=(self._write, output), daemon=True)
        worker = threading.Thread(target=guarded, args=(self._worker,), daemon=True)
        reader = threading.Thread(target=guarded, args=(self._read, source), daemon=True)
        for thread in (writer, worker, reader):
            thread.start()
        try:
            with self.cv:
                self.cv.wait_for(lambda: self.stopped or self.eof)
                if self.stopped:
                    return
            # EOF после конечного пакета. Оставляем время дописать ответы на принятые вызовы.
            writer.join(self.DRAIN_SECONDS)
        finally:
            with self.cv:
                self._stop()


def main():
    parser = argparse.ArgumentParser(description='Agent Bridge MCP server', allow_abbrev=False)
    parser.add_argument('--profile', choices=('full', 'observer', 'player'), default='full')
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--guided', action='store_true', help='add scoped context, care and verified draft tools')
    mode.add_argument('--compact', action='store_true', help='use one guided tool and a scoped rimworld fallback')
    options = parser.parse_args()
    if options.compact and options.profile == 'full':
        parser.error('--compact requires --profile observer or --profile player')
    # Отдельные бинарные потоки не используют кодировку консоли Windows и буферы sys.std* при выходе.
    source = open(sys.stdin.fileno(), 'rb', closefd=False)
    output = open(sys.stdout.fileno(), 'wb', buffering=0, closefd=False)
    Session(options.profile, enable_guided=options.guided, compact=options.compact).run(source, output)


if __name__ == '__main__':
    main()
