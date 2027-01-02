# Changelog

**English** · [Русский](CHANGELOG.ru.md)

## 1.2.0

- Check the Training tab for a colony animal with `animal-training` and update its wish list with `animal-training-set` (#19). The game handles prerequisites. Learned skills are preserved. The scoped client profiles keep their existing command lists.
- A failed right-click menu lookup now reports an unavailable menu and restores the previous menu context (#20). A valid empty menu still returns an empty list.
- If a direct debug action throws `InvalidOperationException`, the bridge reports an uncertain outcome without forwarding the exception as a bridge crash (#18). Check the game before taking another action.
- In the MCP tool `rimworld`, put command parameters inside `args`, for example `{"cmd":"state","args":{"fields":["programState"]}}`. Extra fields beside `cmd` and `args` now return `-32602` before the call reaches the game. The updated examples show the separate, flat HTTP format.
- In `--guided` and `--compact`, a missing or invalid `verify` tick or one earlier than `care` means `outcome_unknown`. Check with the player and do not repeat the order. A valid `satisfied=false` means the requested state was absent when checked.
- Run `python3 Tools/rwb.py --context` with Fair play enabled to see the connection profile, bridge version, current map and pause state. At the main menu the response explains why orders are unavailable.
- MCP clients can opt into `--guided` or use `--profile observer --compact` for a small read-only tool set. The new tools return structured results and matching JSON text. The existing `rimworld` tool remains available.
- With the player's approval, a player session can check food and injuries, inspect a colonist, issue one draft or undraft order while paused and verify the result. The bridge discards stale observations when commands switch maps, even on a round trip in the same frame.
- Reading the new-game screens no longer runs the game's Next checks. Setup reports missing choices and supports both save modes. Choose `reload` or `commitment` explicitly when needed. A warning about a nearby settlement still waits for a decision.
- Expired requests stop before the next pending step. Conflicting colony creation and load requests are refused while another transition is active. Incomplete HTTP requests are discarded.
- MCP can cancel a queued tool call. An action already sent to the game may still finish. After a lost reply, check the result before making another decision. The client never automatically resends the order.
- The bundled agent clients keep oversized replies valid JSON and stop dependent actions when an outcome is uncertain.

Update the mod and its Tools folder together, then restart RimWorld and reconnect your MCP client.

## 1.1.15

- Fixed startup on Unix when the runtime cannot create a named mutex (#15, #16). Instances coordinate through an empty lock file beside the connection file. A closing game still leaves another instance's connection intact.
- A missing relic or a reward that fails while loading its display details no longer breaks the entire `quests` list (#17). The bridge skips that choice, preserves the original indices of the others and refuses the invalid choice before changing the quest.

## 1.1.14

- On normal exit, the bridge removes its connection file so tools stop trying to reach a closed game. If another instance has replaced the file, it keeps its connection.

## 1.1.13

- Run colony checks with care, read deltas with changes and verify orders against the current map.
- Stop a tick run on a visible threat, fire, bleeding or starvation. Inspect shared Harmony patches with conflicts.
- Create expiring observer and player keys. Open a read-only local dashboard from Tools.
- Wait for a page of visible events in one request. Use `perf timing=true` to distinguish queue delays from processing time.
- Page through bursts of events with an explicit cursor and overflow warning. Waiting skips entries already checked.
- Stop a tick run on a delivered letter. Queued and suppressed letters stay out of the event feed. Invalid speed no longer leaves a stray pause target.
- Limit MCP clients to observation or fair-play orders. Existing clients keep the full tool set.
- Replace the first-run dialog with a notice. Statistics and error reports default on, with separate switches. Use a fresh session ID and omit exception messages. Send failures promptly in the background. Local TPS recording still defaults off.

## 1.1.12
- Fixed inconsistent grouping of repeated errors during concurrent startup. Sensitive values and paths are masked before grouping.
- Handle colony queries at the main menu, missing pawn policy trackers, invalid blueprints and missing body parts before making changes.
- Use turret targeting for turrets. Keep available gizmos when another mod fails while listing commands.
- Agent requests can require fair play with `requireFairPlay=true`. Live tests require `--use-current` to modify a loaded test colony.
- Improved quest reward selection, pawn visibility, dialog handling and server restarts. Only the player can answer the telemetry prompt through the UI.
- Release staging preserves the previous package and refuses unrelated folders.

## 1.1.11
- Removed the compact indicator background. Eight cached ring segments replace sixteen; animation advances twice per second only for running tasks and profiling. TPS recording and confirmation waiting have static indicators.
- Escape now restores the position from before dragging, including the previous visibility setting.
- Reworked the Workshop description with English and Russian setup guides and clearer permissions, time control and statistics instructions. Local TPS recording stays off by default; usage statistics and error reporting retain their existing defaults and consent flow.

## 1.1.10
- Integrated the existing animated mini-indicator into the mod: one compact status block for real operations, profiling progress, local TPS recording and request errors. Details and controls open on click; the previous text indicator remains selectable.
- Saved screen-relative positioning, corner presets and drag placement; bounds are clamped after UI-scale/resolution changes. The default is top right, below overlapping colonist portraits; modal windows retain input priority.
- Optional local TPS recording, off by default: five-second wall-clock samples, pause/speed-transition and instrumented-interval markers, bounded error summaries. Detailed profiling remains separate and never starts automatically.
- Local files are written by a background worker with a 32-record queue and four rotating files of at most 8 MiB. Collection drains on disable/exit and resumes for a loaded game. A live legacy collector heartbeat prevents duplicate recording and preserves the existing opt-in.
- Release tooling can package a SkipModCopy build without overwriting the DLL loaded by the game; the separate ActivityIndicator DLL is superseded by the integrated UI.

## 1.1.9
- `errors`: bounded, incremental warning/error groups with repeat counts, UTC timestamps, sanitized stack traces and tentative assembly attribution.
- `profile start|status|stop`: opt-in inclusive timings for ticks, pawn categories, jobs and map component ticks; 1–60 seconds, automatic hook removal, no game advancement.
- `operations`: bounded journal of pending command states, including confirmation, completion, error, timeout and disconnection. Pending responses include an operation ID; mod-mismatch loads remain observable after confirmation.
- Pending command failures run timeout cleanup; profiling stops on game or permission changes and server shutdown.

## 1.1.8
- Save loading reports a mod-list mismatch with the dialog text and available actions instead of silently waiting until timeout.
- Explicitly load with the current mod list using `window button=load-current` or `load currentMods=true`; the bridge does not change the mod list.
- `window expectedType=...` rejects an action if the selected dialog type changed.
- An unknown `window button` now returns an error without closing the dialog.

## 1.1.7
- `screenshot` no longer fails when the name is taken: the default name had one-second precision, so a second shot in
  the same second failed with "exists" (42% of all screenshot calls in the statistics). A taken name now gets a number
  (`name-2.png`, …); files are still never overwritten.
- Settings: the port label no longer says "applies after restart" (since 1.1.4 a new port applies at once).
- Release tooling: `Tools/steam_upload.py` updates the Workshop item from the running game.

## 1.1.6
- Report #6 (Windows, Russian): `world-tile` with a tile id outside the world grid crashed with a
  NullReferenceException. Every command that takes a world tile (`world-tile`, `world`, `world-objects near`,
  `caravan-form`, `caravan-move`, `world-menu`, `world-target`) now checks it and answers "no world tile N; ids are
  0..max".

## 1.1.5
- Reports #4 and #5 (Windows, Chinese): `spawn def=<creature>` built a pawn without health, story and other trackers,
  and the game's own code (and other mods' patches) crashed on it. A creature def is now generated as a proper pawn
  from its pawn kind; corpses, minified things, motes and projectiles get a clear error; `build-instant` only takes
  buildings.

## 1.1.4
Fixes from a second, wider review: what could go wrong for players, security, and fair play.
- Fair play matches the game's own rules more closely:
  - only pawns that take orders in the game can be drafted, moved or armed (no berserk colonists, no mechs out of
    their mechanitor's range or control);
  - `move` and `attack` need a drafted pawn;
  - targeting gizmos and world targeting check the game's own target rules;
  - you can only order your own caravans;
  - `equip` respects biocoding, role restrictions and body parts, and `drop` respects locked apparel;
  - zones follow the zone tool's rules, and growing zones only take plants you can sow;
  - `designate` offers only the designators the architect menu shows;
  - `quest-accept` checks the quest's requirements and the accepter;
  - `prisoner` offers only the interaction modes the prisoner tab shows.
- Fair play no longer reveals what a player cannot see: invisible pawns, pawns inside fogged containers, hidden
  quests and factions, deaths out of sight, fogged hostiles in counts, and the game log (a Dev-mode tool). A hidden
  thing now answers exactly like a missing one.
- Robustness:
  - deep `def`/`obj` dumps are capped instead of freezing the game;
  - a `wait` pattern cannot hang the main thread;
  - out-of-range or non-numeric arguments get a clear error;
  - an error in a waiting command's timeout no longer stalls the queue;
  - event hooks can never break the game's own code.
- Agent input errors such as bad numbers or enum names are no longer filed as crash reports.
- Saves:
  - `load` only opens saves from the load menu, never arbitrary paths;
  - two saves with one name cannot overwrite each other;
  - `main-menu` needs `confirm=true`, like `quit`.
- Privacy and security:
  - nothing is sent before the player answers the consent prompt;
  - the connection file is owner-only from the moment it is created;
  - a second game instance no longer deletes the first one's connection file.
- Windows: the MCP server and `rwb.py` work with non-ASCII text and user names, and the in-game MCP command uses
  `python`. A port change in the settings applies at once. README: Workshop path, Windows, Cursor, the .NET SDK
  needed for `eval`; the linked docs now ship with the mod.

## 1.1.3
Fixes from a full code review.
- Safety: `obj` reads no longer call methods without power access (a read of `Verse.Root.Shutdown` could quit the
  game). Turning the server off now closes open connections and drops queued commands; "Disconnect all agents" keeps
  a disabled server off.
- Fair play: orders, `drop`, policies and context menus work only on your own pawns (enemies could be disarmed);
  `build` respects research and other unlocks; bills accept only recipes of that workbench that are already
  researched; `pawn` hides health conditions the player cannot see. `research-set` now checks prerequisites in every mode.
- Python client: a command is never sent twice after a dropped connection or a timeout; the client waits as long as
  the command does; paths with `&` no longer break `eval`. The MCP server answers bad requests with an error instead
  of exiting.
- Game commands sent from the main menu answer "no game loaded" instead of a NullReferenceException crash report.
- `newgame` and `page-next` are no longer cut off after 75 seconds. A second `tick` while one is running is refused
  instead of stopping both. `batch` rejects waiting commands before running them.
- Telemetry: data from a failed delivery is kept for the next one. Receiver (telemetry/worker.js): a temporary
  GitHub error no longer loses an automatic issue, and duplicates from simultaneous reports are much less likely.

## 1.1.2
- Reports #2 and #3 (Windows, Chinese): an agent probing internals with `obj` set a get-only property and indexed past
  a list's end. `obj` now writes get-only auto-properties through their backing field, explains computed read-only
  properties and out-of-range indexes, and never throws on ambiguous names.
- Errors caused by agent input in `obj`, `exec`/`eval` and other mods' commands are returned to the agent and are no
  longer filed as Agent Bridge crash reports.
- Hardening: a malformed or negative `Content-Length` closes the connection instead of terminating the game; JSON
  nesting is capped at 128; at most 32 concurrent connections; any connection error is contained.
- Fair play: developer windows cannot be operated with `window`.
- Faster thing lookup: one ThingID index per frame instead of a scan of every thing per request.

## 1.1.1
- "Open tools folder" and "Report a bug": proper file:// URI (Windows paths, spaces), short issue link (long URLs were
  rejected), the path / full report always copied to the clipboard, and an on-screen message saying where it points.
- A `tick` whose client timed out no longer leaves a stop target that pauses the game later.
- A mod whose assembly fails to scan no longer stops Agent Bridge's startup.
- Invalid JSON returns 400; idle keep-alive connections close after 15 minutes; agent names are sanitised.
- Fair play also hides "Dev:" options inside already open menus; quitting never waits more than 2 s for statistics.
- The opened path/link is shown exactly (it was capitalised by the translation formatter).
- Shorter "Dev mode needed…" label in all languages (it wrapped over the next checkbox).

## 1.1.0 — fair play: let an AI play the whole game
- **Fair-play mode** (setting / `fair-play` command, only the player can switch it off): no cheats, reflection or
  Dev-only options, nothing under fog of war, speed ≤ 3.
- **New colony through the real setup pages**: `newgame`, or step by step `newgame-open`, `page`, `page-set`,
  `page-next` (scenario, storyteller, world, ideoligion, landing site, colonists).
- **Trading** through the game's trade window: `trade`, `trade-set`, `trade-accept`, `trade-cancel`.
- **Caravans and the world map**: `caravan-form`, `caravans`, `caravan-move`, `world-objects`, `world-tile`,
  `world-menu`, `world-menu-choose`, `world-target`, caravan gizmos (`id=caravan:<ID>`).
- **Colony management**: `policies`, `assign` (apparel/food/drug policy, medical care, allowed area), `area-edit`,
  `storage`, `prisoner`, `colony`, `research-set`.
- `menu`/`menu-choose` accept `target=<id>` (moving traders and animals); `tick` reports `blocked-by-window` right away.
- **Agent player** `Tools/rwb_agent.py`: the Anthropic SDK or any OpenAI-compatible/local model plays fairly;
  MCP prompt `play_rimworld`. Tests: `rwb_playtest.py` (24 checks), `tests/test_agent_loop.py`.

## 1.0.0 — first Steam Workshop release
- Workshop cover and screenshots; anonymous statistics go to the project's Cloudflare receiver
  (status shown in settings: delivered / postponed / offline) and new error signatures become GitHub issues.
- New `telemetry` command; settings window shows the version once (dialog already has the title).
- Agent indicator moved below the top bar and enlarged; `attack`/`move` report downed or dead pawns.
- `rwb eval` imports LudeonTK; clean release folder script (`Tools/make_release.py`).

## 0.4.0 — first public repository
- Standalone mod (was an internal tool of the Zero Sun project); MIT license.
- Own HTTP server on TcpListener (keep-alive, no URL ACL on Windows) and dependency-free JSON.
- Harmony optional: core works through a MonoBehaviour; Harmony adds cell targeting, exact ticks, event hooks.
- Command registry with access levels (Read/Act/Dev/Power) enforced by mod settings; extension API for other mods.
- Mod settings: server toggle, port, read-only, permissions, agents list, recent commands, MCP command, overlay.
- Anonymous statistics/error reports (opt-out, first-run prompt, no endpoint yet) and GitHub bug report button.
- Translations for all 29 game languages.
- Token-saving output: omitted null/false fields, rounded floats, `fields` projection, `snapshot`.

## 0.3.0 (internal)
- Live-tested on RimWorld 1.7 (Waylith/Linux): descriptor under HOME, RimSaves-aware save/load, exact tick stop,
  force-pause detection, language-independent gizmo keys, manual work priorities.
