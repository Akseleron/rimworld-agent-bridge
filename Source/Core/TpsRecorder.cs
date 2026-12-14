using System;
using System.Diagnostics;
using System.IO;
using Verse;

namespace AgentBridge
{
    internal static class TpsRecorder
    {
        private static MetricLog? log;
        private static Game? game;
        private static double nextCheck, sampledAt;
        private static int tick, speed;
        private static bool instrumented, paused, loading, stopping;
        private static string state = "off";
        private static long samples;
        internal static double? LastTps;
        internal static string State => state;
        internal static string DirectoryPath => Path.Combine(GenFilePaths.SaveDataFolderPath, "AgentBridge", "Tps");
        internal static bool ExternalActive => Bridge.Clients.TryGetValue("tps-session-collector", out var client)
            && (DateTime.Now - client.LastSeen).TotalSeconds < 20;

        internal static void Pump()
        {
            instrumented |= Profiler.Active;
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            if (now < nextCheck) return;
            nextCheck = now + 0.5;
            bool external = ExternalActive;
            if (log?.Failure != null)
            {
                log.Complete();
                if (Bridge.Settings.tpsCollect && !external) { state = "error"; return; }
                stopping = true;
            }
            if (stopping)
            {
                if (log != null && !log.Finished) { state = "stopping"; return; }
                log = null; stopping = false;
            }
            bool enabled = Bridge.Settings.tpsCollect;
            bool playing = Current.ProgramState == ProgramState.Playing && Current.Game != null && !LongEventHandler.AnyEventNowOrWaiting;
            if (external || !enabled || !playing)
            {
                Stop(external ? "external" : enabled ? "waiting" : "off");
                state = external ? "external" : stopping ? "stopping" : enabled ? "waiting" : "off";
                return;
            }
            if (log == null)
            {
                log = new MetricLog(DirectoryPath);
                game = Current.Game; sampledAt = now; tick = game!.tickManager.TicksGame;
                speed = (int)game.tickManager.CurTimeSpeed; paused = game.tickManager.Paused; loading = false;
                instrumented = Profiler.Active;
                Emit("start", new { version = Bridge.Version, sampleSeconds = 5, localOnly = true, maxFiles = MetricLog.FileCount, maxFileBytes = MetricLog.FileBytes });
            }
            if (!ReferenceEquals(game, Current.Game)) { Stop("game-changed"); return; }
            var tm = game!.tickManager;
            bool transition = paused != tm.Paused || speed != (int)tm.CurTimeSpeed;
            if (transition) { paused = tm.Paused; speed = (int)tm.CurTimeSpeed; loading = true; }
            state = tm.Paused ? "paused" : "recording";
            if (now - sampledAt < 5) return;
            int currentTick = tm.TicksGame;
            double seconds = now - sampledAt;
            bool valid = !loading && currentTick >= tick;
            LastTps = valid ? (currentTick - tick) / seconds : null;
            Emit("sample", new { elapsedSeconds = seconds, tick = currentTick, speed = tm.CurTimeSpeed.ToString(), paused = tm.Paused,
                observedTps = LastTps, stableInterval = valid, instrumentedInterval = instrumented,
                fps = 1.0 / Math.Max(UnityEngine.Time.smoothDeltaTime, 0.0001), errors = ErrorSummary.Latest(), dropped = log.Dropped });
            samples++; sampledAt = now; tick = currentTick; loading = false; instrumented = Profiler.Active;
        }

        private static void Emit(string kind, object data) => log?.Enqueue(Json.Write(new { utc = DateTime.UtcNow.ToString("O"), kind, data }));
        private static void Stop(string reason)
        {
            if (log == null || stopping) return;
            Emit("stop", new { reason }); log.Complete(); stopping = true; game = null; LastTps = null;
        }
        internal static void Shutdown()
        {
            Stop("game-exited");
            log?.Join(1500);
        }
        internal static object Snapshot() => new { enabled = Bridge.Settings.tpsCollect, state, external = ExternalActive,
            observedTps = LastTps, samples, written = log?.Written ?? 0, dropped = log?.Dropped ?? 0, error = log?.Failure,
            localOnly = true, directory = DirectoryPath, maxFiles = MetricLog.FileCount, maxFileBytes = MetricLog.FileBytes };
    }
}
