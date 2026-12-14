using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Verse;

namespace AgentBridge
{
    internal static class Profiler
    {
        internal sealed class Row { public string category = ""; public long calls, ticks; }
        private static readonly Dictionary<string, Row> rows = new Dictionary<string, Row>();
        private static readonly Stopwatch clock = new Stopwatch();
        private static Game? game;
        private static int duration;
        private static long generation, dropped;
        private static string state = "idle";
        private static bool cleanupPending;
        private static DateTime retryCleanup;
        internal static bool Active;
        internal static long Generation => generation;
        internal static double ElapsedSeconds => clock.Elapsed.TotalSeconds;
        internal static double Progress => duration <= 0 ? 0 : Math.Min(1, clock.Elapsed.TotalSeconds / duration);
        internal static List<string> Targets = new List<string>();
        internal static object Start(int seconds)
        {
            if (cleanupPending) throw new CommandError("previous profiling hooks are still being removed; restart game if cleanup remains pending");
            if (Active) throw new CommandError("profile already running; stop it first");
            if (Current.Game == null) throw new CommandError("profile requires a loaded game; it will not load or advance one");
            if (!Bridge.HarmonyActive) throw new CommandError("profiling requires Harmony");
            rows.Clear(); dropped = 0; duration = seconds; generation++; game = Current.Game;
            try { ProfilePatches.Install(); }
            catch { cleanupPending = !ProfilePatches.Remove(); throw; }
            clock.Restart(); state = "running"; Active = true;
            return Snapshot();
        }
        internal static void Record(string category, long started, long session)
        {
            if (!Active || session != generation) return;
            if (!rows.TryGetValue(category, out var row))
            {
                if (rows.Count >= 512) { dropped++; return; }
                rows[category] = row = new Row { category = category };
            }
            row.calls++; row.ticks += Stopwatch.GetTimestamp() - started;
        }
        internal static void Pump()
        {
            if (cleanupPending && DateTime.UtcNow >= retryCleanup)
            {
                cleanupPending = !ProfilePatches.Remove();
                retryCleanup = DateTime.UtcNow.AddSeconds(1);
            }
            if (!Active) return;
            if (!ReferenceEquals(game, Current.Game)) Stop("game-changed");
            else if (Bridge.Settings.fairPlay || Bridge.Settings.readOnly || !Bridge.Settings.enabled || Bridge.Denied(Access.Power) != null) Stop("permission-changed");
            else if (clock.Elapsed.TotalSeconds >= duration) Stop("completed");
        }
        internal static void Stop(string reason)
        {
            if (!Active) return;
            Active = false; clock.Stop(); state = reason;
            cleanupPending = !ProfilePatches.Remove(); game = null;
        }
        internal static object Snapshot() => new { state, active = Active, cleanupPending, seconds = clock.Elapsed.TotalSeconds, requestedSeconds = duration,
            evidence = "inclusive instrumented wall time; nested rows overlap; instrumentation adds overhead; not an uninstrumented TPS benchmark",
            targets = Targets.ToList(), droppedSamples = dropped,
            rows = rows.Values.OrderByDescending(r => r.ticks).Select(r => new { r.category, r.calls,
                totalMs = r.ticks * 1000.0 / Stopwatch.Frequency, meanMs = r.ticks * 1000.0 / Stopwatch.Frequency / r.calls }).ToList() };
    }
}
