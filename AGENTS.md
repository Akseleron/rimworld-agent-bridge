# Agent Bridge — project guidelines

Standalone RimWorld 1.7 mod (not part of Zero Sun). Public repo github.com/Akseleron/rimworld-agent-bridge,
Steam Workshop id 3828798135 (About/PublishedFileId.txt). English mod name "Agent Bridge" everywhere.

- Build: `cd Source && dotnet build -c Release` (copies to 1.7/Assemblies). While RimWorld runs use
  `-p:SkipModCopy=true` — never overwrite a loaded DLL. Game Mods/AgentBridge is a symlink to this repo.
- Launch the game only via RimStack «Играть»; quit with `python Tools/rwb.py quit confirm=true`.
  Do not start the game or click while the user uses the desktop (DP-3).
- Offline checks: `python Tools/check_languages.py`, `python -m unittest discover -s Tools/tests` (live tests must be opt-in),
  `dotnet run --project Tools/tests/status`, `dotnet run --project Tools/tests/diagnostics`.
- The mod and test projects target `net10.0`. SDK 11 can build them with .NET 10 reference packs.
  Standalone tests need a matching runtime. Check `dotnet --list-runtimes` on the host used for tests,
  including child processes. Record the actual runtime. A major roll-forward to .NET 11 only tests .NET 11.
  RimWorld uses its own bundled runtime. Keep the mod target unchanged.
- Live tests only with explicit permission: `Tools/rwb_smoke.py` (quicktest colony, Dev mode on, fair play off), `Tools/rwb_playtest.py`
  (fair play, from main menu), `Tools/tests/test_agent_loop.py`.
- Check actual game settings first. Only with explicit permission, edit Config/Prefs.xml and
  Config/Mod_AgentBridge_AgentBridgeMod.xml only while the game is closed, and restore them afterwards.
- Release: bump About.xml modVersion, Source csproj Version, Bridge.Version, rwb_mcp version, CHANGELOG(.ru);
  `python Tools/make_release.py` → ../AgentBridge-release; `python Tools/steam_upload.py "note"` with the game running
  (needs fair play off and "require Dev mode" off in Agent Bridge settings; restore prior settings afterwards). Description docs/steam/description.bbcode (EN then RU); signed tag
  `git tag -s vX.Y.Z`, GitHub release with zip (no `zip` binary: `shutil.make_archive`); close fixed issues.
- Mods outside this repo (e.g. a broken Workshop mod) are fixed in Akseleron Session Fixes 1.7
  (~/projects/rimworld-mod-lab/mods/akseleron.sessionfixes17), never in Agent Bridge.
- Telemetry: auto error reports become GitHub issues (label auto-report). Agent-caused errors in Power/Inspect
  commands must not be reported as crashes.
- Every user-facing string goes through Languages/*/Keyed/AgentBridge.xml (all 29 languages, `\n` for newlines).
