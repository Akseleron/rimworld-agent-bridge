# Agent Bridge for RimWorld

**English** · [Русский](README.ru.md)

[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3828798135) · **1.2.0 RC · Local testing only · Unpublished** · [Release notes](CHANGELOG.md)

Agent Bridge connects a running RimWorld 1.7 game to an MCP client, a Python script or any tool that speaks HTTP.
Ask an assistant to check winter supplies, list injured colonists and inspect unfinished bills. Or use a script to
run a test for a fixed number of ticks and collect the errors. You can use the tools without an AI account.

## First connection

Enable the mod, open **Mod settings → Agent Bridge**, choose **Read-only** and open the Tools folder.
Run these commands there with Python 3. On Windows use `python` if `python3` is unavailable.

```sh
python3 rwb.py state
python3 rwb.py help filter=care
```

`state` works from the main menu. Run `python3 rwb.py snapshot` only with a colony open. To allow orders, turn off read-only and
enable **Fair play**. It blocks developer actions and limits what the client can see. Keep powerful commands
disabled for untrusted clients. See the [playing guide](docs/PLAYING.md).

## Features

- **119 built-in commands** cover observation (`snapshot`, `pawns`, `pawn`, `things`, `cell`, text map `area`, `alerts`, `letters`,
  `windows`), orders (`draft`, `move`, `attack`, `gizmo`+`target`, right-click `menu`/`menu-choose`, `designate`,
  `build`, `zone`, `bills`, `work`, `schedule`, `equip`), dialogs and letters, `save`/`load`, time control
  (`tick n=…` requires an active Harmony tick hook for exact stops, `wait until=death|letter|log…`), every Dev-mode debug action (`debug path=…`),
  world editing (`spawn`, `incident`, `damage`, `heal`…), and modder tools (`obj` live reflection, `patches`, C# `eval`).
- **Token-efficient**: compact JSON, null fields omitted, explicit false values supported, rich text stripped, `fields:[…]` projection, `snapshot`
  in one call, `batch` for several commands per frame, keep-alive connections.
- **Language-independent**: commands use defNames, ThingIDs and stable gizmo keys (`key:Command_ColonistDraft`).
- **No required dependencies.** Harmony (if installed, as in nearly every modlist) adds cell targeting for debug
  tools/menus, exact tick stops and event hooks; without it the bridge degrades gracefully.
- **Extensible by other mods** without a hard dependency (see [docs/EXTENDING.md](docs/EXTENDING.md)).
- **Player in control**: mod settings show connected agents and recent commands, offer read-only mode and permission
  levels, and an on-screen indicator shows when an agent acts. Only 127.0.0.1 is served; a random token is required.
- **Cross-platform**: one .NET 10 assembly for RimWorld 1.7 on Linux, Windows and macOS (Windows/macOS not yet
  verified natively — reports welcome).
- **Translated** into all 29 languages that ship with RimWorld.

## Install

Workshop and the latest release ZIP below refer to the public version.

1. Subscribe on [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3828798135) or extract the [release ZIP](https://github.com/Akseleron/rimworld-agent-bridge/releases/latest) into `RimWorld/Mods`.
2. Enable **Agent Bridge** (anywhere after Harmony, if you use it).
3. Start the game. The log shows `[AgentBridge] … listening on 127.0.0.1:8765`.

Connection details are written to a descriptor readable only by you:
`~/.local/state/rimworld-agent-bridge/descriptor.json` (Linux/macOS) or `%LOCALAPPDATA%\AgentBridge\descriptor.json`
(Windows). The tools read it automatically.

## Use from agents

**MCP** — add a local stdio server named `rimworld`. Use `python3` (Windows: `python`) as the command
and pass the absolute path to `Tools/rwb_mcp.py` as the first argument. Reconnect your client.

For a colony advisor, append `--profile observer` as two arguments. For orders in a running colony,
use `--profile player`. Both profiles require Fair play and expose only `rimworld` by default.
Add `--compact` for `rimworld_step`, or `--guided` for `rimworld_context` and, for players only, `rimworld_draft`.
With no profile or extra flags, the original five tools remain available.

For the MCP tool `rimworld`, pass `{"cmd":"pawns","args":{"filter":"hostile"}}`.
Only `cmd` and the optional `args` object belong in the tool arguments. This also applies in
`--guided` and `--compact` modes. A misplaced filter returns `-32602` before the game receives a request.

Start with `state`. Use `help` to check access.
[MCP profiles](docs/PROTOCOL.md#mcp-profiles) · [Status and errors](docs/PROTOCOL.md#mcp-status-and-errors) · [Playing guide](docs/PLAYING.md)

A Workshop installation lives in `steamapps/workshop/content/294100/3828798135`.
The Tools button in settings opens the right folder for the active installation.
The optional `eval` command requires the .NET 10 SDK and `source` uses `ilspycmd`.

The `full` profile offers `rimworld` (commands permitted by the bridge), `rimworld_eval` (C# in the game), `rimworld_source` (decompile game/mod types),
`rimworld_defs` (search XML defs), `rimworld_log` (read Player.log, works after a crash).

**CLI**: `python Tools/rwb.py <cmd> key=value …` (values are JSON when possible). `python Tools/rwb.py help`.

**HTTP**: `POST http://127.0.0.1:8765/` with header `X-Token: <token>` and body `{"cmd":"pawns","filter":"hostile"}`.
Protocol details: [docs/PROTOCOL.md](docs/PROTOCOL.md).

## Settings

Options → Mod settings → Agent Bridge: enable/disable the server, port, read-only mode, allow dev commands, allow power
commands (eval/reflection), require game Dev mode for both (default on), on-screen indicator, connected agents, recent
commands, copy MCP command, regenerate token (disconnects everyone), statistics/error reports, bug report.

## Colony monitor

[Animal training](docs/PROTOCOL.md#animal-training) shows which skills a colony animal has learned and which ones handlers should work on. Changing a checkbox never grants a skill.

With a colony open, run `python3 Tools/rwb.py care` for food, injuries, threats and power.
Enable Fair play and start `python3 Tools/rwb_dashboard.py`. Open the private local address it prints.
The page refreshes every five seconds while open. Stop the server with Ctrl+C.
See [monitoring, orders and client keys](docs/PROTOCOL.md#colony-monitoring).

## Privacy

Anonymous statistics and error reports are on by default. A one-time notice appears without pausing the game. You can turn them off
at any time. See [PRIVACY.md](PRIVACY.md) for exactly what is collected. "Report a bug" opens a prefilled GitHub issue.

## Building

```
cd Source && dotnet build -c Release     # Source/bin/AgentBridge.dll, copied to 1.7/Assemblies/
dotnet build -c Release -p:SkipModCopy=true   # while RimWorld runs: never overwrite a loaded assembly
```

Reference assemblies come from NuGet (`Krafs.Rimworld.Ref`, `Lib.Harmony`), so no game install is needed to build.
Releasing to Steam Workshop: [docs/RELEASING.md](https://github.com/Akseleron/rimworld-agent-bridge/blob/main/docs/RELEASING.md).
`python Tools/rwb_smoke.py` runs a live test of ~70+ commands against a throwaway colony (`rwb.py quicktest`).

## Status and local TPS

The compact status block appears at the top right only for real activity, enabled local recording or an unacknowledged request error. Click for details and controls. Mod settings provide the previous text indicator, corner presets and drag placement; the position survives UI scale and resolution changes.

Local TPS recording is **off by default**, enabled explicitly in mod settings. It samples every five seconds without advancing the game and writes under `<save data>/AgentBridge/Tps`. Four rotating files are capped at 8 MiB each; a bounded background queue keeps disk writes off the game thread. Paused/transition intervals and intervals with detailed profiling are marked. Nothing is uploaded by this collector, and it never starts detailed profiling automatically. A live `tps-session-collector` heartbeat takes precedence to avoid duplicate collection. `tps` and `status-ui` return read-only status.

New status/TPS strings are available in English and Russian; other language files currently use English fallback for those new strings.

The compact icons have no background panel. Only running tasks and profiling animate, at two steps per second; TPS status and confirmation waiting stay still. Escape cancels drag placement and restores the previous position.

## License

MIT. RimWorld is © Ludeon Studios; this is an unofficial mod.
