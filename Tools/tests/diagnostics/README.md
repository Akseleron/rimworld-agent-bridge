# Diagnostics verification

Offline state, pagination, redaction and bounded storage checks:

```sh
dotnet run --project Tools/tests/diagnostics/DiagnosticsTests.csproj -c Release
```

The descriptor tests run two processes, check lock contention and verify that an older process cannot delete a newer connection. On Linux with Bubblewrap, the following additional check leaves only the test directory writable. It reproduces the named mutex failure on affected runtimes with 1.1.14 and must succeed with 1.1.15.

```sh
set -e
work=$(mktemp -d "$PWD/Tools/tests/diagnostics/bin/descriptor.XXXXXXXX")
bwrap --ro-bind / / --bind "$work" "$work" --tmpfs /tmp --remount-ro /tmp -- \
  "$PWD/Tools/tests/diagnostics/bin/Release/net10.0/DiagnosticsTests" --descriptor-child "$work/descriptor.json"
test ! -e "$work/descriptor.json"
test -f "$work/descriptor.json.lock" && test ! -s "$work/descriptor.json.lock"
```

Main-menu integration checks (running RimWorld, explicit Power permission):

```sh
python3 Tools/tests/test_diagnostics_live.py
python3 Tools/tests/test_operations_live.py
python3 Tools/tests/test_command_regressions_live.py
```

The profiler test compiles the current profiling sources into an isolated validation namespace. It temporarily patches native tick methods and a throwing fixture, verifies recording, exception propagation, deadline stop and removal of its own Harmony owner. It does not load a save or advance the game. This is hook/lifecycle evidence, not colony performance evidence.

The operation test requires Agent Bridge 1.1.9 to be loaded. It uses synthetic pending commands to check completion, confirmation observation, timeout and cleanup after poll failure. It does not load/save a colony, register persistent commands, change mod settings or change game speed.

A meaningful performance comparison still requires a separately authorized, controlled colony session. Nested timing rows overlap and instrumentation itself adds overhead.

### Disposable save regression

Run `python3 Tools/tests/test_colony_live.py --create-test-save` from an idle main menu on a test installation.
It requires Dev mode, write access, fair play off and Harmony. It starts a quicktest, pauses, tests care,
delta cursors, event waits, order verification, timings and conditional advancement, then saves under a fresh
UUID and reloads only that save. It leaves the test colony paused and the test file in the save directory.
Unexpected dialogs stop the test. No existing save is selected.
