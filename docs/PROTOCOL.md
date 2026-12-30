# Protocol (rwb-1)

**English** · [Русский](PROTOCOL.ru.md)

- Transport: HTTP/1.1 on `127.0.0.1:<port>` (default 8765, next free up to +9). Keep-alive supported.
- Discovery: descriptor JSON `{protocol, version, port, token, pid, gameRoot, managed, runtime, os, assemblies}` at
  `~/.local/state/rimworld-agent-bridge/descriptor.json` or `%LOCALAPPDATA%\AgentBridge\descriptor.json`
  (override with `RWB_DESCRIPTOR`). It is rewritten on every start and deleted when the server stops.
  The adjacent empty `.lock` file may remain after shutdown. It contains no token and does not indicate a running server.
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
  Indices can have gaps. A missing relic or an unreadable reward makes its choice unavailable. If no choices can be shown safely, the bridge returns `acceptInGame: true`.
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
With Agent Bridge 1.1.13, `feed page=true after=0 limit=100` reads the oldest retained matches first.
Pass the returned `cursor` as `after` and echo `stream` on the next request, keeping the same `kind` and
visibility settings. Drain pages while `hasMore` is true. Save the final cursor for the next poll.
`last` is the global sequence. The legacy feed and snapshot return the newest matches and can skip older ones.
`gap` indicates that part of the 2,000-event buffer expired, possibly including filtered events.
`reset` means the buffer changed or the cursor was ahead. Refresh with `snapshot` on either flag.
The stream belongs to the process and can span multiple saves. Page size is 1–2,000.

`wait until=letter pattern=Raid after=<seq>` waits for a match. Without Harmony the fallback polls logs and letters.
Check `capabilities.stopOnLetter` before using `tick n=2500 stopOnLetter=true`. A delivered letter pauses
the run and returns `stop=letter`. Read `letters` before resuming.

Add `wait=true timeout=20` to a paged request to wait for visible matches without repeated HTTP calls.
Set `after` to the most recent cursor to skip earlier events. An idle timeout returns `timedOut=true` and
a usable cursor. A gap or reset returns immediately. Waiting requests cannot run in batch.
Each open request occupies one HTTP connection. Use a separate connection for independent orders.

`perf timing=true` adds local p50, p95 and maximum milliseconds from up to 200 completed requests.
`queueMs` includes loading deferrals, `dispatchMs` measures the initial command handler, `pendingMs`
includes waiting and subsequent polls, and `finishMs` includes serialization. `totalMs` excludes socket I/O.
`queued` and `pending` are instantaneous counts. These measurements are wall time, not CPU usage or TPS.

### MCP profiles

`python3 Tools/rwb_mcp.py --profile observer` exposes a small read-only command list.
`--profile player` adds orders, time and UI actions. Both set `requireFairPlay=true` and `requireCore=true`
for every request. Use matching client and mod versions. Enable Fair play first. Check `help` for the list.
Neither profile exposes local file tools, extensions, batch, telemetry, eval, direct save/load or quit commands.
Player can change the game through UI actions. Profiles only restrict this stdio connection.
A client with access to the descriptor or shell can use other interfaces. The default is `full`.

## Colony monitoring

- `care section=all` returns medical, food, defense and power reports. Select a single section by name.
  Food counts human-edible nutrition in storage. Medical checks cover spawned free colonists on the active map.
  Negative watts indicate battery draw or a shortfall. No power networks or pawns are modified.
- `changes` returns a full first result, then changed colonists, active hostiles, resources and alerts when given
  `since` equal to the prior `cursor` object. Replace the local view on `reset`. Otherwise remove the keys in
  `removed` and merge `changed`. The cursor includes per-record hashes and can be large. Keep it in the client.
- `verify check=built def=Wall x=90 z=70` checks a player building and reports blueprint, frame or absence.
  Use `check=position id=Human12 x=90 z=70`, `check=drafted id=Human12 on=true`, `check=equipped id=Human12 def=Gun_Revolver`
  or `check=stable id=Human12` (alive, standing and not bleeding). Verify the result after giving an order.
  An observed state alone does not establish which action caused it.
- `tick n=1200 until=fire` pauses immediately if a fire is present, otherwise checks at game frame boundaries.
  The JSON argument `"until":["fire","hostile","bleeding","starving"]` stops on the first active condition.
  Use `stopOnLetter=true` to include delivered letters. Check `ran` and `stop` after each call.
- `conflicts filter=TickManager limit=20` lists methods patched by multiple Harmony owners, including patch kind,
  priority, assembly and matching packages. Inspect permission required. Overlap alone does not prove a bug.

### Individual client keys

With the main descriptor, run `python3 Tools/rwb_client.py issue /private/observer.json --minutes 30`.
Choose a new file in a private directory. On Windows use a folder restricted to your account.
Add `--profile player` for orders. The CLI prints an ID and expiration, keeping the actual token in the file.
Give only that file to the client via the `RWB_DESCRIPTOR` environment variable and use the matching MCP profile.
Enable Fair play before using it. Keep the main descriptor inaccessible to untrusted clients.
The bridge verifies scope on the server. Creating, listing and revoking keys require the main descriptor and write access.
Run `python3 Tools/rwb_client.py list` or `python3 Tools/rwb_client.py revoke ID`.
Up to 32 keys remain valid for 1–1440 minutes. Restarting the bridge clears all keys.
Revocation cannot undo an order already issued.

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
