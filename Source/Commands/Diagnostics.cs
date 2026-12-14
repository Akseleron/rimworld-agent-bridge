using System;
using System.Linq;
using Verse;

namespace AgentBridge
{
    internal static class Diagnostics
    {
        [Command("errors", Access.Inspect, "grouped warnings/errors since bridge startup {after?=0,limit?=30}; bounded, sanitized, counts are lifetime per retained group")]
        private static object Errors(Args a)
        {
            var mods = LoadedModManager.RunningModsListForReading.Select(m => new { id = m.PackageId,
                assemblies = m.assemblies.loadedAssemblies.Select(asm => asm.GetName().Name).Where(n => !string.IsNullOrEmpty(n)).ToList() }).ToList();
            return ErrorSummary.Read(a.Int("after", 0), Math.Clamp(a.Int("limit", 30), 1, 256),
                text => mods.Where(m => m.assemblies.Any(n => text.Contains(n + ".", StringComparison.Ordinal) || text.Contains(n + ":", StringComparison.Ordinal))).Select(m => m.id));
        }

        [Command("operations", Access.Read, "recent long-running command states {id?}; observation does not cancel or retry an operation")]
        private static object OperationsCmd(Args a) => Operations.Read(a.Int("id", 0));

        [Command("tps", Access.Read, "local TPS recording status; enable/disable only in mod settings; no game advancement or automatic profiling")]
        private static object Tps(Args a) => TpsRecorder.Snapshot();

        [Command("status-ui", Access.Read, "cached agent status overlay geometry and activity; read-only")]
        private static object StatusUi(Args a) => StatusOverlay.Snapshot();

        [Command("profile", Access.Inspect, "bounded inclusive CPU timings {action: start|status|stop,seconds?=10}; start needs power permission; never advances the game")]
        private static object Profile(Args a)
        {
            string action = a.Str("action") ?? "status";
            if (action == "status") return Profiler.Snapshot();
            if (action == "stop") { Profiler.Stop("stopped"); return Profiler.Snapshot(); }
            if (action != "start") throw new CommandError("action must be start|status|stop");
            if (Bridge.Denied(Access.Power) is string denied) throw new CommandError(denied);
            return Profiler.Start(System.Math.Clamp(a.Int("seconds", 10), 1, 60));
        }
    }
}
