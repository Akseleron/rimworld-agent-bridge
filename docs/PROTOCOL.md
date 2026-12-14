# Protocol (rwb-1)

**English** · [Русский](PROTOCOL.ru.md)

- Transport: HTTP/1.1 on `127.0.0.1:<port>` (default 8765, next free up to +9). Keep-alive supported.
- Discovery: descriptor JSON `{protocol, version, port, token, pid, gameRoot, managed, runtime, os, assemblies}` at
  `~/.local/state/rimworld-agent-bridge/descriptor.json` or `%LOCALAPPDATA%\AgentBridge\descriptor.json`
  (override with `RWB_DESCRIPTOR`). It is rewritten on every start and deleted when the server stops.
- Auth: header `X-Token: <token>` (or `Authorization: Bearer <token>`). `GET /health` needs no token.
- Identity: optional header `X-Agent: <name>` shown in mod settings (e.g. `test-runner`, `mcp:local`).
- Request: `POST /` with a JSON object `{"cmd": "<name>", ...args}`.
- Response: `{"ok":true,"result":…}` or `{"ok":false,"error":"…"}`. HTTP 401 bad token, 504 main thread stalled.

## Conventions

- Things: `ThingID` strings (`Human123`, `Steel4567`). Cells: `x`,`z` args; positions in results are `[x,z]`.
- Defs by `defName`. Gizmos by `key` (`key:Command_ColonistDraft`, `verb:Gun_Revolver`, `ability:<def>`), not labels.
- Results omit `null` and `false` fields; booleans appear only when true.
- `fields:["a","b"]` keeps only those keys of the top-level object or of each element of a top-level list.
- `timeout` (seconds, default 60, max 900) is the deadline of waiting commands (`tick`, `wait`, `load`, `save`, …).
- Commands run on the game's main thread, one frame per request (several cheap ones share a frame).
  During loading only `state help feed wait perf mods patches windows capabilities operations errors profile` run; others wait.

## Command checks in 1.1.12

- Send the JSON field `"requireFairPlay": true` to reject a request when fair play is off. Call `fair-play` first to enable it. Older servers can ignore the field.
- `quests text=true` lists candidates. For multiple rewards pass `choices[].index` as `choice` to `quest-accept` and supply `pawn` when needed. Use the game UI for `acceptInGame` quests.
- `gizmos` keeps commands returned before a provider failure. Entries with an `unavailable:` key are disabled. Refresh the list after fixing an interrupted provider.
- `newgame dismissIntro=true` closes the standard scenario introduction and pauses the game.

## Access levels

| Level | Examples | Gate |
|---|---|---|
| Read | snapshot, pawns, feed, wait, obj get | always |
| Act | draft, move, gizmo, designate, save, load | off in read-only mode |
| Dev | spawn, incident, damage, debug, quicktest | "allow dev" + game Dev mode (if required) |
| Power | exec/eval, obj set/call | "allow power" + game Dev mode (if required) |
| Inspect | obj get, patches, debug-list | always, except in fair play |

**Fair play** (setting, or `fair-play` command — clients can only switch it on) refuses Dev, Power and Inspect,
hides fog-of-war things and incident events, hides Dev-only menu options and gizmos, and caps speed at 3.

## Events

`feed after=<seq>` returns log lines, messages, letters, incidents and deaths with increasing `seq`.
`wait until=letter pattern=Raid after=<seq>` blocks until a matching event (use the `last` seq you saw so nothing is
missed). Without Harmony only log lines and letters are captured (polled).

## Eval

`rwb.py eval '<C#>'` compiles a snippet against the running game's assemblies (from the descriptor) with `dotnet`
and sends the DLL path to `exec`. A bare expression is returned; statements need `return`. `args` is a
`Dictionary<string, object>`. Returning `AgentBridge.Pending` makes the command wait across frames.

On a mod mismatch, `load` returns `done:false, blocked:"mod-mismatch"` with the dialog buttons. Confirm with `window button=load-current`, then wait for `state.programState=Playing`. For an explicitly authorized current-list load, use `load name=… currentMods=true`. This does not change the mod list.

`window expectedType=Dialog_ModMismatch button=load-current` additionally checks the selected window type. Unknown button names return an error and leave the window open.

## Diagnostics (1.1.9)

- `errors after=0 limit=30` (Inspect): warnings/errors observed since Bridge startup, grouped by sanitized text and stack. Counts are cumulative within each retained group. Up to 256 groups, 12,000 characters per event; eviction is reported. Read subsequent pages using `cursor` while `hasMore` is true. `latest` is the current high-water mark. Assembly-name matches in `possibleMods` are tentative, not fault attribution. Path/credential redaction is best effort; review before sharing. This does not read the historical Player.log or upload data.
- `profile action=start seconds=10` (Inspect plus Power permission to start): inclusive instrumented wall time, for 1–60 seconds. `profile action=status` reads results; `profile action=stop` removes temporary hooks. Categories include pawn kind/race, current job, tick totals and declared tick overrides of up to 128 map component types. Missing targets are reported. Up to 512 result rows; excess samples are counted. Nested rows overlap: do not sum them as independent CPU costs. Instrumentation adds overhead, so this is not a baseline TPS benchmark. The command never changes speed or advances ticks. It requires a loaded game and Harmony. Cleanup is checked each main-thread frame and on server stop; loading a different game or losing permissions stops collection. If cleanup fails, `cleanupPending` is reported and removal is retried. A frozen process cannot run cleanup until its main thread resumes.
- `operations id=<id>` (Read): recent long-running command states. States: `running`, `waiting-confirmation`, `completed`, `error`, `timed-out`, `cancelled`. Pending responses carry a top-level `operation` ID, without changing `result`. Other connections can inspect active operations while the original request waits. The journal retains up to 100 entries and reports evictions. It is memory-only and resets on restart. A timeout or lost client does not prove that the underlying game action was cancelled; check game state before retrying. A mod-mismatch load remains observed after the initial blocked response, for at most ten minutes. The journal does not automatically accept any dialog.

### Local collection and status UI

`tps` (Read) returns enabled/state/external, observed wall-clock TPS, written/dropped counts, local output directory and retention limits. Enable or disable recording through mod settings. `status-ui` (Read) returns cached overlay geometry and activity, not rendering-performance evidence. The collector does not advance ticks, load saves, change speed, send data or start a profile. Pause and transition samples are marked; instrumented intervals must not be treated as an uninstrumented benchmark.
