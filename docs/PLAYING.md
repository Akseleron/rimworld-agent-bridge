# Let an AI play RimWorld — fairly

**English** · [Русский](PLAYING.ru.md)

Enable **Fair play** to give your agent access to player orders while restricting developer tools and hidden information. You can take over at any time.

## Fair play

Enable **Fair play (only what a player can do)** in Options → Mod settings → Agent Bridge.
MCP profiles `observer` and `player` require it to be on before connecting to the game.
Clients with access to `fair-play` can enable it. Only you can turn it off.

- refused: spawning, damage/heal, incidents, weather, god mode, debug actions, C# eval, reflection
  (`obj`, `patches`, `debug-list`), Dev-only menu options and gizmos ("Dev: …"), ultrafast speed;
- hidden: everything under fog of war, incident internals (only letters/messages are visible);
- supported actions include orders, right-click menus, gizmos and abilities, building, zones and areas,
  storage, work, schedules, policies, research, prisoners, trading, caravans and the world map, dialogs and letters,
  save/load, and starting a new colony through the normal setup pages.

Pause the game before handing control to an agent if you do not want time to pass while it plans. The `tick` command advances a bounded interval and then pauses again. Fair play itself does not pause the game.

## Choose your player

| Player | How |
|---|---|
| MCP advice | Add `--profile observer` to the [MCP setup](PROTOCOL.md#mcp-profiles). [Check status](PROTOCOL.md#mcp-status-and-errors) with `state`. Use `snapshot` only with a colony open. This profile has no play prompt. |
| MCP orders | Use `--profile player` for an open colony. The `play_rimworld` prompt is available. Approve orders explicitly. |
| Anthropic API | `pip install anthropic`, set `ANTHROPIC_API_KEY`, `python Tools/rwb_agent.py --provider anthropic` |
| Local model (Ollama, LM Studio, llama.cpp, vLLM) | `python Tools/rwb_agent.py --base-url http://localhost:11434/v1 --model qwen3:32b` |
| Any OpenAI-compatible service | `--base-url <url>/v1 --model <name> --api-key <key>` |

`rwb_agent.py` options: `--newgame` (start a colony from the main menu first), `--goal "…"`, `--steps 200`,
`--effort high` (Anthropic), `--log play.jsonl` (local transcript of decisions and tool replies). Use `--log ""` to skip this file.
The script enables fair play and requests a pause when it stops. Press Ctrl+C to interrupt it.

For a fresh colony, add `--newgame --difficulty Peaceful --save-mode reload` if those are the player's choices.
The default visible storyteller stays selected. Use `--save-mode commitment` only when the player explicitly
chooses restricted reloading. Without these flags the bridge keeps existing selections and stops if any are missing.
The disposable playtest uses Cassandra, Peaceful and Reload anytime. `--use-current` skips colony creation.

The two built-in player loops limit each tool reply to 6,000 characters. If `truncated` is true, use a narrower
read such as `help filter=draft`, `care section=medical` or `pawns filter=colonists limit=5`. Keep the last complete
event cursor. If a reply is lost, the loop stops before the next order. Check actual speed and game state before
resuming. A pause with a missing confirmation is never automatically repeated. Manage client keys and telemetry
outside the player loop. An external model service can see the game information you send it.

Tips: models with good tool use and a large context play best; small local models work but forget plans — give them
a narrow goal ("survive the first 10 days", "build a kitchen and a freezer"). The system prompt the agents use is
`Tools/rwb_play_prompt.md`; edit it to change the play style.

## Test that a player-agent can play

Run live tests from the main menu. The `--use-current` flag allows changes to a loaded colony. Use it only on a disposable test map. An open prompt stops setup so the player can answer it.

- `python Tools/rwb_playtest.py --days 1` — from the main menu: new colony through the setup pages, fair play on,
  cheats refused, then work, schedules, policies, areas, zones, storage, research, building, designations, a day of
  play and a caravan (24 checks).
- `python Tools/tests/test_agent_loop.py` (source checkout only) — the agent loop with a scripted model against the running game.
- `python Tools/rwb_smoke.py` — all ~90 tool commands (dev mode, fair play off) on a throwaway colony.

## Commands for playing

This table covers the bridge. Check `help` for the commands in your MCP profile.
With `observer` or `player`, the player handles colony setup and saves in the game.

| Area | Commands |
|---|---|
| Overview | `snapshot`, `colony`, `alerts`, `letters`, `windows`, `area`, `pawns`, `pawn`, `things`, `cell` |
| Time | `tick n=…` (stops on dialogs: `stop=blocked-by-window`), `pause`, `speed`, `wait until=letter…` |
| Orders | `draft`, `move`, `attack`, `equip`, `drop`, `forbid`, `job-end`, `gizmos`/`gizmo`+`target`, `menu`/`menu-choose` (`target=<id>` for moving things) |
| Colony | `build`, `designate`, `zone`, `area-edit`, `storage`, `bills`, `work`, `schedule`, `assign`, `policies`, `research`/`research-set`, `prisoner` |
| Dialogs | `dialog`, `window`, `letter` |
| Trade | open with `menu-choose` (“Trade with …”) or the comms console, then `trade`, `trade-set`, `trade-accept`, `trade-cancel` |
| World | `caravan-form` (needs `tile`), `caravans`, `caravan-move`, `world-objects`, `world-tile`, `world-menu`/`world-menu-choose`, `world-target`, caravan gizmos via `gizmos id=caravan:<ID>` |
| New game | `newgame` (all pages) or `newgame-open`, `page`, `page-set`, `page-next` |
| Saves | `save` (never overwrites), `load`, `saves` |
