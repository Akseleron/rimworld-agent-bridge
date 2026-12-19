using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;
using Verse;

namespace AgentBridge
{
    /// <summary>A command that completes on a later frame. Poll returns null until done.</summary>
    public sealed class Pending
    {
        private readonly Func<object?> poll, onTimeout;
        public readonly float Deadline;
        public readonly double Seconds;
        public Func<string?>? ObserveAfterReply;
        public Pending(Func<object?> poll, double seconds, Func<object?> onTimeout)
        {
            this.poll = poll; this.onTimeout = onTimeout; Seconds = seconds; Deadline = Time.realtimeSinceStartup + (float)seconds;
        }
        public object? Poll() => poll();
        public object? OnTimeout() => onTimeout();
        internal void Cancel() { try { onTimeout(); } catch { } }
    }

    public sealed class ClientInfo
    {
        public string Name = "";
        public int Requests, Errors;
        public DateTime FirstSeen, LastSeen;
        public string LastCommand = "";
    }

    public sealed class LogEntry
    {
        public DateTime Time;
        public string Agent = "", Command = "";
        public double Ms;
        internal RequestTiming Timing;
        public bool Ok;
        public string? Error;
    }

    /// <summary>Bridge core. The socket threads only parse and queue requests; every command runs on the
    /// game main thread from Pump (driven by a Harmony Root.Update postfix and/or a MonoBehaviour, once per frame).</summary>
    [StaticConstructorOnStartup]
    public static class Bridge
    {
        public const string Version = "1.1.14";
        public const string Protocol = "rwb-1";
        private static readonly Queue<Request> queue = new Queue<Request>();
        private static readonly List<Request> waiting = new List<Request>();
        private static Server? server;
        private static string token = "";
        private static int lastPumpFrame = -1;
        // Bumped on every stop: requests from a stopped server are answered with an error, never run.
        private static volatile int generation;
        internal static string? LastSave;
        internal static bool HarmonyActive;
        public static readonly Dictionary<string, ClientInfo> Clients = new Dictionary<string, ClientInfo>();
        public static readonly List<LogEntry> RecentLog = new List<LogEntry>();
        public static int Port => server?.Port ?? 0;
        public static bool Running => server != null;
        /// <summary>The port the running server was asked for (it may sit a few ports higher if that one was busy).</summary>
        internal static int StartedFor;
        public static string Token => token;
        public static Settings Settings => AgentBridgeMod.Settings;

        static Bridge()
        {
            try
            {
                Application.quitting += DescriptorFile.RemoveOwned;
                Telemetry.SessionStart();
                Registry.ScanOwn();
                int external = Registry.ScanMods();
                HarmonyActive = TryHarmony();
                var go = new GameObject("AgentBridge");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<PumpBehaviour>();
                if (Settings.enabled) Start();
                Log.Message($"[AgentBridge] {Version}: {Registry.Commands.Count} commands ({external} from other mods), Harmony {(HarmonyActive ? "on" : "off")}, " + (Running ? "listening on 127.0.0.1:" + Port : "server disabled"));
            }
            catch (Exception error)
            {
                Log.Error("[AgentBridge] Startup failed: " + error);
                Telemetry.ReportException("startup", error);
                Telemetry.Pump();
            }
        }

        // Harmony is optional: everything referencing it lives in HarmonyPatches, so a missing 0Harmony
        // only fails this call (type load) instead of the whole assembly.
        private static bool TryHarmony()
        {
            try { HarmonyPatches.Apply(); return true; }
            catch (Exception e) { Log.Warning("[AgentBridge] Harmony unavailable, running with reduced features (no cell targeting, exact tick stop or event hooks): " + e.GetType().Name); return false; }
        }

        public static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        /// <summary>Where agents find port and token. Under the user profile: Steam's Linux container (pressure-vessel)
        /// hides /run/user and /tmp from the host, while the home directory is shared.</summary>
        public static string DescriptorPath
        {
            get
            {
                string? env = Environment.GetEnvironmentVariable("RWB_DESCRIPTOR");
                if (!string.IsNullOrEmpty(env)) return env!;
                return IsWindows
                    ? Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentBridge"), "descriptor.json")
                    : Path.Combine(Path.Combine(Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local"), "state"), "rimworld-agent-bridge"), "descriptor.json");
            }
        }

        public static void Start()
        {
            if (server != null) return;
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            token = string.Concat(bytes.Select(b => b.ToString("x2")));
            string? fixedToken = Environment.GetEnvironmentVariable("RWB_TOKEN");
            if (fixedToken != null && fixedToken.Length >= 16) token = fixedToken;
            int wanted = int.TryParse(Environment.GetEnvironmentVariable("RWB_PORT"), out var p) ? p : Settings.port;
            if (wanted < 1 || wanted > 65535) { Log.Error("[AgentBridge] Port must be between 1 and 65535"); return; }
            StartedFor = wanted;
            int session = generation;
            string secret = token;
            server = Server.Start(wanted, (method, path, headers, body) => Handle(method, path, headers, body, session, secret));
            if (server == null) { Log.Error("[AgentBridge] No free port in " + wanted + ".." + Math.Min(wanted + 9, 65535)); return; }
            try { WriteDescriptor(); }
            catch (Exception e) { Stop(); Log.Error("[AgentBridge] Cannot write descriptor: " + e.Message); Telemetry.ReportException("descriptor", e); }
        }

        public static void Stop()
        {
            Profiler.Stop("server-stopped");
            lock (queue) generation++;
            ClientKeys.Clear();
            server?.Stop(); server = null;
            DescriptorFile.RemoveOwned();
        }

        /// <summary>New token, all agents disconnected. A disabled server stays off.</summary>
        public static void RegenerateToken() { Stop(); if (Settings.enabled) Start(); }

        private static void WriteDescriptor()
        {
            string path = Path.GetFullPath(DescriptorPath);
            string dir = Path.GetDirectoryName(path)!;
            // The descriptor holds the token: owner-only from creation, never readable by other local users for a moment.
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
            else
            {
                var owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                Directory.CreateDirectory(dir, owner);
                // Default folder only (older versions created it 0755); a custom RWB_DESCRIPTOR folder is the user's choice.
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RWB_DESCRIPTOR"))) try { File.SetUnixFileMode(dir, owner); } catch { }
            }
            var assemblies = LoadedModManager.RunningModsListForReading.SelectMany(m => m.assemblies.loadedAssemblies)
                .Select(a => { try { return a.Location; } catch { return ""; } }).Where(l => !string.IsNullOrEmpty(l)).Distinct().ToList();
            string json = Json.Write(new
            {
                protocol = Protocol, version = Version, port = Port, token, pid = Process.GetCurrentProcess().Id,
                gameRoot = Path.GetDirectoryName(GenFilePaths.ModsFolderPath.TrimEnd('/', '\\')),
                managed = Path.GetDirectoryName(typeof(Game).Assembly.Location),
                runtime = RuntimeName, os = Environment.OSVersion.Platform.ToString(), assemblies,
            });
            DescriptorFile.Write(path, json);
        }

        public static string RuntimeName => Type.GetType("Mono.Runtime") != null ? "mono" : "coreclr";

        internal static string ErrorJson(string message) => Json.Write(new Dictionary<string, object?> { ["ok"] = false, ["error"] = message });

        // ---------- socket thread ----------
        private static (int, string) Handle(string method, string path, Dictionary<string, string> headers, string body, int session, string secret)
        {
            if (path.StartsWith("/health")) return (200, Json.Write(new { ok = true, protocol = Protocol, version = Version }));
            string presented = headers.TryGetValue("X-Token", out var t) ? t : headers.TryGetValue("Authorization", out var auth) && auth.StartsWith("Bearer ") ? auth.Substring(7) : "";
            bool primary = FixedTimeEquals(presented, secret);
            var grant = primary ? null : ClientKeys.Resolve(presented);
            if (!primary && grant == null) return (401, ErrorJson("bad token (read it from the descriptor: " + DescriptorPath + ")"));
            if (method != "POST") return (405, ErrorJson("POST a JSON object {\"cmd\":...}"));
            object? parsed;
            try { parsed = Json.Parse(body.Length == 0 ? "{}" : body); }
            catch (Exception e) { return (400, ErrorJson("invalid JSON: " + e.Message)); }
            if (!(parsed is Dictionary<string, object?> raw)) return (400, ErrorJson("body must be a JSON object"));
            string agent = headers.TryGetValue("X-Agent", out var xa) ? xa : headers.TryGetValue("User-Agent", out var ua) ? ua : "unknown";
            // Shown in the settings window and the overlay: printable characters only, short.
            agent = new string(agent.Where(ch => !char.IsControl(ch) && ch != '<' && ch != '>').Take(48).ToArray());
            if (agent.Length == 0) agent = "unknown";
            if (grant != null)
            {
                if (!raw.TryGetValue("cmd", out var name) || name is not string cmd || !ClientKeys.Allows(grant, cmd))
                    return (403, ErrorJson("client key does not allow this command"));
                raw["requireFairPlay"] = raw["requireCore"] = true;
                agent = grant.Profile + "-" + grant.Id.Substring(0, 8);
            }
            var request = new Request(new Args(raw), agent, session) { Grant = grant };
            double timeout;
            try { timeout = request.Args.Timeout; } catch (Exception e) { return (400, ErrorJson(e.Message)); }
            lock (queue)
            {
                if (session != generation) return (503, ErrorJson("Agent Bridge server was stopped"));
                queue.Enqueue(request);
            }
            // Waiting commands may set a longer deadline than the requested timeout (newgame waits at least 600 s).
            var waited = Stopwatch.StartNew();
            while (!request.Done.WaitOne(TimeSpan.FromSeconds(1)))
            {
                if (waited.Elapsed.TotalSeconds < Math.Max(timeout, Volatile.Read(ref request.PendingSeconds)) + 15) continue;
                request.Cancelled = true;  // the event stays alive: the main thread may still finish it
                return (504, ErrorJson("main thread did not answer (game loading, frozen or minimized?)"));
            }
            request.Done.Close();
            return (200, request.Result!);
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        // ---------- main thread ----------
        private static readonly HashSet<string> LoadSafe = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "state", "help", "feed", "wait", "perf", "mods", "patches", "windows", "capabilities", "operations", "errors", "profile" };

        internal static void Pump()
        {
            if (Time.frameCount == lastPumpFrame) return;
            lastPumpFrame = Time.frameCount;
            Feed.PollFallback();
            Profiler.Pump();
            Operations.Pump();
            TpsRecorder.Pump();
            if (Time.frameCount % 120 == 0) Telemetry.Pump();
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                var w = waiting[i];
                string? reason = w.Cancelled ? "client disconnected" :
                    w.Grant != null && !ClientKeys.Valid(w.Grant) ? "client key expired or revoked" :
                    w.Generation != generation ? "Agent Bridge server was stopped" :
                    CheckFairPlay(w.Args) ?? Denied(Registry.Commands[w.Args.Cmd].Access);
                var pending = w.Pending!;
                object? result;
                if (reason != null)
                {
                    Operations.Finish(w.Operation, "cancelled", reason);
                    pending.Cancel();
                    result = new CommandError(reason);
                }
                else
                {
                    try { result = pending.Poll(); }
                    catch (Exception error) { pending.Cancel(); result = new CommandError(error.Message); }
                    if (result == null && Time.realtimeSinceStartup > pending.Deadline)
                    {
                        Operations.Finish(w.Operation, "timed-out", "confirmation deadline exceeded; game action may still complete");
                        try { result = pending.OnTimeout() ?? new CommandError("command timed out"); }
                        catch (Exception error) { result = new CommandError(error.Message); }
                    }
                }
                if (result != null) { waiting.RemoveAt(i); Finish(w, result); }
            }
            lock (queue) if (queue.Count == 0) return;
            bool loading = LongEventHandler.AnyEventNowOrWaiting;
            var clock = Stopwatch.StartNew();
            var deferred = new List<Request>();
            // Time budget instead of a count: many cheap queries finish in one frame, heavy ones yield.
            while (clock.ElapsedMilliseconds < 12)
            {
                Request request;
                lock (queue) { if (queue.Count == 0) break; request = queue.Dequeue(); }
                if (request.Cancelled) continue;
                if (request.Generation != generation) { Finish(request, new CommandError("Agent Bridge server was stopped")); continue; }
                if (request.Grant != null && !ClientKeys.Valid(request.Grant))
                {
                    Finish(request, new CommandError("client key expired or revoked"));
                    continue;
                }
                if (loading && !LoadSafe.Contains(request.Args.Cmd)) { deferred.Add(request); continue; }
                request.Started = Stopwatch.GetTimestamp();
                object? result = Execute(request.Args);
                request.Dispatched = Stopwatch.GetTimestamp();
                if (result is Pending pending)
                {
                    request.Pending = pending;
                    Volatile.Write(ref request.PendingSeconds, pending.Seconds);
                    // Пассивное чтение ленты не должно постоянно включать индикатор задачи.
                    if (!request.Args.Cmd.Equals("feed", StringComparison.OrdinalIgnoreCase))
                        request.Operation = Operations.Start(request.Args.Cmd);
                    waiting.Add(request);
                }
                else Finish(request, result);
            }
            if (deferred.Count > 0) lock (queue) foreach (var d in deferred) queue.Enqueue(d);
        }

        private static string? CheckFairPlay(Args a)
        {
            if (!a.Raw.TryGetValue("requireFairPlay", out var value)) return null;
            if (value is not bool required) return "'requireFairPlay' must be a boolean";
            return required && !Settings.fairPlay ? "fair-play mode is required for this request" : null;
        }

        /// <summary>Runs one command with access checks. Also used by batch.</summary>
        internal static object? Execute(Args a)
        {
            if (!Registry.Commands.TryGetValue(a.Cmd, out var cmd)) return new CommandError("unknown cmd '" + a.Cmd + "'; try help");
            if (a.Bool("requireCore", false) && !cmd.BuiltIn)
                return new CommandError("this request requires a built-in command");
            if ((CheckFairPlay(a) ?? Denied(cmd.Access)) is string why) return new CommandError(why);
            try { return cmd.Run(a); }
            catch (CommandError e) { return e; }
            catch (Exception e)
            {
                var inner = e is System.Reflection.TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
                // Reflection and agent-supplied code (obj, exec/eval, extension commands) fail on the agent's input,
                // not on Agent Bridge: answer the agent, but do not file it as a mod crash.
                if (cmd.Access == Access.Power || cmd.Access == Access.Inspect || !cmd.BuiltIn) return new CommandError(inner.GetType().Name + ": " + inner.Message);
                // Game commands sent from the main menu: the agent's timing, not a crash.
                if (inner is NullReferenceException && Current.Game == null) return new CommandError("no game loaded (main menu?); start or load a colony first");
                // Values the agent sent that do not parse (enum names, numbers): its input, not a crash.
                if (inner is FormatException || inner is OverflowException || inner is InvalidCastException || (inner is ArgumentException && !(inner is ArgumentNullException))) return new CommandError(inner.GetType().Name + ": " + inner.Message);
                Telemetry.ReportException(cmd.Name, inner);
                Log.Warning("[AgentBridge] " + a.Cmd + ": " + inner);
                return new CommandError(inner.GetType().Name + ": " + inner.Message);
            }
        }

        public static string? Denied(Access access)
        {
            var s = Settings;
            if (access == Access.Read) return null;
            if (access == Access.Inspect) return s.fairPlay ? "fair-play mode: internal state is hidden (Agent Bridge settings)" : null;
            if (s.fairPlay && access >= Access.Dev) return "fair-play mode: only what a player can do (Agent Bridge settings)";
            if (s.readOnly) return "read-only mode is on (Agent Bridge mod settings)";
            if (access == Access.Dev && !s.allowDev) return "dev commands are disabled in Agent Bridge settings";
            if (access == Access.Power && !s.allowPower) return "power commands (eval/reflection) are disabled in Agent Bridge settings";
            if (access >= Access.Dev && s.requireDevMode && !Prefs.DevMode) return "enable Dev mode in game options (or untick 'require Dev mode' in Agent Bridge settings)";
            return null;
        }

        private static void Finish(Request request, object? result)
        {
            long finishing = Stopwatch.GetTimestamp();
            string? error = (result as CommandError)?.Message;
            if (request.Operation is Operations.Entry operation && operation.state == "running")
            {
                string? blocked = null;
                if (request.Pending?.ObserveAfterReply != null && result != null && Plain.IsAnonymous(result.GetType()))
                    blocked = result.GetType().GetProperty("blocked")?.GetValue(result) as string;
                Operations.Finish(operation, error != null ? "error" : blocked != null ? "waiting-confirmation" : "completed", blocked);
                if (blocked != null && request.Pending?.ObserveAfterReply != null) Operations.Watch(operation, request.Pending.ObserveAfterReply);
            }
            try
            {
                request.Result = error != null ? "{\"ok\":false,\"error\":" + Json.Write(error) + (request.Operation == null ? "" : ",\"operation\":" + request.Operation.id) + "}"
                    : "{\"ok\":true,\"result\":" + Json.Write(result, request.Args.Fields) + (request.Operation == null ? "" : ",\"operation\":" + request.Operation.id) + "}";
            }
            catch (Exception e) { error = "serialize: " + e.Message; Operations.Finish(request.Operation, "error", "response serialization failed"); request.Result = ErrorJson(error); }
            var timing = RequestTiming.Measure(request.Created, request.Started, request.Dispatched, finishing, Stopwatch.GetTimestamp());
            Record(request.Agent, request.Args.Cmd, timing, error);
            request.Done.Set();
        }

        internal static object Timings()
        {
            int queued;
            lock (queue) queued = queue.Count;
            return RequestTiming.Summary(RecentLog.Select(entry => entry.Timing), queued, waiting.Count);
        }

        private static void Record(string agent, string cmd, RequestTiming timing, string? error)
        {
            var now = DateTime.Now;
            if (!Clients.TryGetValue(agent, out var c)) Clients[agent] = c = new ClientInfo { Name = agent, FirstSeen = now };
            c.Requests++; if (error != null) c.Errors++;
            c.LastSeen = now; c.LastCommand = cmd;
            RecentLog.Add(new LogEntry { Time = now, Agent = agent, Command = cmd, Ms = timing.TotalMs, Timing = timing, Ok = error == null, Error = error });
            if (RecentLog.Count > 200) RecentLog.RemoveRange(0, RecentLog.Count - 200);
            Telemetry.CountCommand(cmd, error == null);
        }

        private sealed class Request
        {
            public ClientKeys.Grant? Grant;
            public readonly Args Args;
            public readonly string Agent;
            public readonly long Created = Stopwatch.GetTimestamp();
            public long Started, Dispatched;
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public string? Result;
            public readonly int Generation;
            public volatile bool Cancelled;
            public Pending? Pending;
            public Operations.Entry? Operation;
            public double PendingSeconds;  // written on the main thread, read by the waiting socket thread
            public Request(Args args, string agent, int generation) { Args = args; Agent = agent; Generation = generation; }
        }
    }

    /// <summary>Per-frame driver that works without Harmony (Unity and Waylith both deliver MonoBehaviour messages).</summary>
    public sealed class PumpBehaviour : MonoBehaviour
    {
        internal static int Frames;
        public void Update() { Frames++; try { Bridge.Pump(); } catch (Exception e) { Log.ErrorOnce("[AgentBridge] pump: " + e, 0x5eb71d); } }
        public void OnApplicationQuit()
        {
            try { Bridge.Stop(); }
            finally { TpsRecorder.Shutdown(); }
        }
        public void OnGUI() { if (!Bridge.HarmonyActive) StatusOverlay.Draw(); }
    }
}
