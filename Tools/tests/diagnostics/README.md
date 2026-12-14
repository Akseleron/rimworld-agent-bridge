# Diagnostics verification

Offline state, pagination, redaction and bounded storage checks:

```sh
dotnet run --project Tools/tests/diagnostics/DiagnosticsTests.csproj -c Release
```

Main-menu integration checks (running RimWorld, explicit Power permission):

```sh
python3 Tools/tests/test_diagnostics_live.py
python3 Tools/tests/test_operations_live.py
```

The profiler test compiles the current profiling sources into an isolated validation namespace. It temporarily patches native tick methods and a throwing fixture, verifies recording, exception propagation, deadline stop and removal of its own Harmony owner. It does not load a save or advance the game. This is hook/lifecycle evidence, not colony performance evidence.

The operation test requires Agent Bridge 1.1.9 to be loaded. It uses synthetic pending commands to check completion, confirmation observation, timeout and cleanup after poll failure. It does not load/save a colony, register persistent commands, change mod settings or change game speed.

A meaningful performance comparison still requires a separately authorized, controlled colony session. Nested timing rows overlap and instrumentation itself adds overhead.
