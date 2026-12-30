using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using AgentBridge;

static class Tests
{
    static int passed;
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); passed++; }
    static JsonElement Snapshot(object value) => JsonSerializer.SerializeToElement(value);
    static void TestFeed()
    {
        var options = new JsonSerializerOptions { IncludeFields = true };
        JsonElement Page(long after, int limit, string? stream = null, string? kind = null) =>
            JsonSerializer.SerializeToElement(new Feed.Reader(after, kind, limit, stream).Poll(true, false), options);
        var watch = new Feed.Reader(0, null, 2, null);
        Check(watch.Poll(true, true) == null, "waiting on empty feed");
        Feed.Append("log", "", "private", false, 1);
        Feed.Append("death", "", "private", true, 2);
        Feed.Append("incident", "", "private", false, 3);
        Check(watch.Poll(true, true) == null, "hidden events never wake reader");
        Check(watch.Poll(true, true) == null, "empty repeated poll");
        Feed.Append("letter", "", "delivered", false, 4);
        Feed.Append("letter", "", "private", true, 5);
        var delivered = Snapshot(watch.Poll(true, true)!);
        Check(delivered.GetProperty("cursor").GetInt64() == 5 && !delivered.GetProperty("timedOut").GetBoolean(), "long poll delivery");
        Check(Snapshot(watch.Poll(true, true, true)!).GetProperty("timedOut").GetBoolean(), "idle timeout");
        Check(Feed.LastLetter == 4, "only visible letters trigger a stop");
        for (int i = 0; i < 249; i++) Feed.Append("message", "", i.ToString(), false, i);
        var page = Page(0, 200);
        string stream = page.GetProperty("stream").GetString()!;
        Check(page.GetProperty("hasMore").GetBoolean() && !page.ToString().Contains("private"), "visibility before paging");
        Check(page.GetProperty("items")[0].GetProperty("seq").GetInt64() == 4, "oldest visible first");
        long cursor = page.GetProperty("cursor").GetInt64();
        Check(cursor == 204, "cursor keeps unread events");
        var rest = Page(cursor, 200, stream);
        Check(!rest.GetProperty("hasMore").GetBoolean() && rest.GetProperty("items").GetArrayLength() == 50, "complete burst");
        Check(rest.GetProperty("items")[0].GetProperty("seq").GetInt64() == 205, "no overlap");
        var tail = JsonSerializer.SerializeToElement(Feed.Since(0, null, 2, true), options);
        Check(tail.GetProperty("items")[0].GetProperty("seq").GetInt64() == 253, "legacy latest first page");
        Check(Page(4, 1, stream, "letter").GetProperty("cursor").GetInt64() == Feed.Last, "empty filtered page");
        Check(Page(100, 1, "other").GetProperty("reset").GetBoolean(), "stream changed");
        Check(Page(999, 1).GetProperty("reset").GetBoolean(), "future cursor");
        long pos = 0;
        Check(Feed.FindNext(ref pos, "death", null, true) == null && pos == Feed.Last, "skip hidden death");
        Feed.Append("message", "", "new", false, 255);
        Check(Feed.FindNext(ref pos, "message", new("new"), true)?.seq == 255, "incremental wait");
        Parallel.For(0, 2000, i => Feed.Append("message", "", "concurrent", false, i));
        Check(Snapshot(new Feed.Reader(0, "letter", 1, stream).Poll(true, true)!).GetProperty("gap").GetBoolean(), "gap wakes waiting reader");
        Check(Page(254, 1).GetProperty("gap").GetBoolean(), "overflow");
        Check(!Page(255, 1).GetProperty("gap").GetBoolean(), "exact retention boundary");
        var retained = Page(255, 2000).GetProperty("items");
        Check(retained.GetArrayLength() == 2000 && retained[1999].GetProperty("seq").GetInt64() == 2255, "concurrent writes");
    }

    static void TestReports()
    {
        TimeSpan first = TimeSpan.FromSeconds(2), later = TimeSpan.FromHours(1);
        Check(!ReportPolicy.Due(false, false, true, later, null), "opt out");
        Check(ReportPolicy.Due(true, true, true, first, null), "first session error");
        Check(ReportPolicy.Due(false, true, true, first, null), "crash reports alone");
        Check(!ReportPolicy.Due(false, true, false, later, null), "no empty crash reports");
        Check(!ReportPolicy.Due(true, false, true, first, null), "disabled crash reports");
        Check(!ReportPolicy.Due(true, true, true, later, TimeSpan.FromMinutes(9)), "receiver cooldown");
        Check(ReportPolicy.Due(true, true, true, later, TimeSpan.FromMinutes(10)), "retry after cooldown");
        Check(ReportPolicy.Due(true, false, false, TimeSpan.FromMinutes(30), null), "periodic usage");
        try { throw new InvalidOperationException("private colony /home/person/save.rws"); }
        catch (Exception e)
        {
            string trace = ReportPolicy.Trace(e);
            Check(trace.Contains("TestReports") && trace.Contains("InvalidOperationException"), "trace useful");
            Check(!trace.Contains("private colony") && !trace.Contains("/home/") && !trace.Contains(".cs:"), "no message or path");
        }
    }

    static void TestWatch()
    {
        var (token, grant) = ClientKeys.Issue("observer", 1);
        Check(ClientKeys.Resolve(token) == grant && ClientKeys.Resolve("unknown") == null, "key resolution");
        Check(ClientKeys.Allows(grant, "care") && !ClientKeys.Allows(grant, "tick"), "observer restriction");
        var player = ClientKeys.Issue("player", 1).grant;
        Check(ClientKeys.Allows(player, "draft"), "player orders");
        foreach (string cmd in new[] { "exec", "telemetry", "batch", "quit", "load", "client-key", "custom" })
            Check(!ClientKeys.Allows(player, cmd), "restricted command " + cmd);
        Check(ClientKeys.Revoke(grant.Id) && !ClientKeys.Valid(grant) && ClientKeys.Valid(player), "individual revocation");
        ClientKeys.Clear();
        Check(!ClientKeys.Valid(player), "restart clears all keys");
        var rows = new Dictionary<string, object> { ["a"] = 1, ["b"] = 2 };
        JsonElement Read(string id, Dictionary<string, object?>? cursor) =>
            Snapshot(ChangeSet.Compare(rows, id, cursor, x => x.ToString()!));
        var first = Read("map", null);
        var hashes = new Dictionary<string, object?>();
        foreach (var h in first.GetProperty("cursor").GetProperty("hashes").EnumerateObject())
            hashes[h.Name] = h.Value.GetString();
        var prior = new Dictionary<string, object?> { ["context"] = "map", ["hashes"] = hashes };
        Check(Read("map", prior).GetProperty("changed").GetRawText() == "{}", "empty delta");
        rows.Remove("a"); rows["b"] = 3;
        var next = Read("map", prior);
        Check(next.GetProperty("removed")[0].GetString() == "a" && next.GetProperty("changed").GetProperty("b").GetInt32() == 3, "delta update and removal");
        Check(Read("other", prior).GetProperty("reset").GetBoolean(), "map change");
    }

    static void TestDescriptor()
    {
        var dir = Directory.CreateTempSubdirectory("agentbridge-descriptor-");
        try
        {
            string path = Path.Combine(dir.FullName, "descriptor.json");
            DescriptorFile.Write(path, "old");
            if (!OperatingSystem.IsWindows())
            {
                Check(File.GetUnixFileMode(path) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "private descriptor");
                Check(File.GetUnixFileMode(path + ".lock") == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "private lock");
            }
            Check(new FileInfo(path + ".lock").Length == 0, "lock contains no credentials");
            File.WriteAllText(path, "new");
            DescriptorFile.RemoveOwned();
            Check(File.ReadAllText(path) == "new", "keep another process descriptor");
            DescriptorFile.Write(path, "mine");
            DescriptorFile.RemoveOwned();
            DescriptorFile.RemoveOwned();
            Check(!File.Exists(path), "normal and repeated shutdown");
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
            };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
                start.ArgumentList.Add(typeof(Tests).Assembly.Location);
            start.ArgumentList.Add("--descriptor-holder");
            start.ArgumentList.Add(path);
            using var child = Process.Start(start)!;
            try
            {
                string? Next() => child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                Check(Next() == "locked", "child holds descriptor lock");
                string other = Path.Combine(dir.FullName, "other.json");
                DescriptorFile.Write(other, "independent");
                DescriptorFile.RemoveOwned();
                Check(!File.Exists(other), "different paths do not contend");
                bool busy = false;
                try { DescriptorFile.Write(path, "collision"); }
                catch (IOException) { busy = true; }
                Check(busy && File.ReadAllText(path) == "child", "locked descriptor is not replaced");
                Check(new HashSet<string>(Directory.GetFiles(dir.FullName)).SetEquals(
                    new[] { path, path + ".lock", other + ".lock" }), "failed write removes temp");
                child.StandardInput.WriteLine("release");
                Check(Next() == "released", "child released lock");
                DescriptorFile.Write(path, "parent");
                child.StandardInput.Close();
                Check(child.WaitForExit(15000) && child.ExitCode == 0, "descriptor child completion");
                Check(File.ReadAllText(path) == "parent", "exiting child keeps new owner's descriptor");
                DescriptorFile.RemoveOwned();
            }
            finally
            {
                if (!child.HasExited) { child.Kill(); child.WaitForExit(); }
            }
            start.RedirectStandardInput = start.RedirectStandardOutput = false;
            start.ArgumentList[^2] = "--descriptor-child";
            using var last = Process.Start(start)!;
            Check(last.WaitForExit(15000) && last.ExitCode == 0 && !File.Exists(path), "process exit fallback");
        }
        finally { dir.Delete(true); }
    }

    static void Main(string[] args)
    {
        if (args is ["--descriptor-child" or "--descriptor-holder", var path])
        {
            DescriptorFile.Write(path, "child");
            Check(File.ReadAllText(path) == "child", "child published");
            if (args[0] == "--descriptor-holder")
            {
                using (File.Open(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Console.WriteLine("locked");
                    Console.ReadLine();
                }
                Console.WriteLine("released");
                Console.ReadLine();
            }
            return;
        }
        TestDescriptor();
        long second = System.Diagnostics.Stopwatch.Frequency;
        var time = RequestTiming.Measure(1, second+1, second*2+1, second*5+1, second*6+1);
        Check(time.TotalMs == 6000 && time.PendingMs == 3000 && time.QueueMs == 1000, "separate dispatch and pending");
        Check(RequestTiming.Measure(1, 0, 0, second+1, second+1).DispatchMs == 0, "never dispatched");
        var series = new RequestTiming[20];
        for (int i = 0; i < series.Length; i++) series[i] = new(20-i, 1, 0, 1);
        var stats = Snapshot(RequestTiming.Summary(series, 3, 1));
        Check(stats.GetProperty("queueMs").GetProperty("p95").GetDouble() == 19, "nearest rank p95");
        Check(stats.GetProperty("totalMs").GetProperty("p50").GetDouble() == 12, "median across totals");
        Check(Snapshot(RequestTiming.Summary(Array.Empty<RequestTiming>(), 0, 0)).GetProperty("samples").GetInt32() == 0, "empty stats");
        TestReports();
        TestWatch();
        TestFeed();
        Parallel.For(0, 1000, i => ErrorSummary.Add("Error", "identical error\n at Mod.Type.Method()"));
        var summary = Snapshot(ErrorSummary.Read(0, 10));
        Check(summary.GetProperty("groups").GetArrayLength() == 1, "identical messages must have a single group");
        var first = summary.GetProperty("groups")[0];
        Check(first.GetProperty("count").GetInt64() == 1000, "concurrent repeat count");
        Check(first.GetProperty("firstUtc").GetString() != null, "UTC timestamps");
        long cursor = summary.GetProperty("cursor").GetInt64();
        Check(Snapshot(ErrorSummary.Read(cursor, 10)).GetProperty("groups").GetArrayLength() == 0, "incremental cursor");
        ErrorSummary.Add("Message", "not an error");
        Check(Snapshot(ErrorSummary.Read(cursor, 10)).GetProperty("groups").GetArrayLength() == 0, "severity filter");
        ErrorSummary.Add("Warning", "password=secret token=abc\nAuthorization: Bearer PRIVATE\nat /home/person/private/mod.cs:40");
        var redacted = JsonSerializer.Serialize(ErrorSummary.Read(cursor, 10));
        Check(!redacted.Contains("secret") && !redacted.Contains("PRIVATE") && !redacted.Contains("/home/person"), "redaction");
        Check(redacted.Contains("[redacted]") && redacted.Contains("[path]"), "keep useful text after masking");
        var since = Snapshot(ErrorSummary.Read(0, 10)).GetProperty("cursor").GetInt64();
        Parallel.For(0, 1000, i => ErrorSummary.Add("Warning", "api_key=value" + i + "\r\nAuthorization: Bearer token" + i + "\r\nat C:\\Users\\sample\\file.cs:10"));
        var masked = Snapshot(ErrorSummary.Read(since, 10)).GetProperty("groups");
        Check(masked.GetArrayLength() == 1 && masked[0].GetProperty("count").GetInt64() == 1000, "redacted group under contention");
        Check(masked[0].GetProperty("message").GetString()?.TrimEnd() == "api_key=[redacted]", "api key redaction");
        Check(masked[0].GetProperty("stack").GetString() == "Authorization: [redacted]\r\nat [path]", "authorization and Windows path");
        for (int i = 0; i < 300; i++) ErrorSummary.Add("Error", "unique " + i);
        summary = Snapshot(ErrorSummary.Read(0, 256));
        Check(summary.GetProperty("groups").GetArrayLength() == 256, "bounded error groups");
        Check(summary.GetProperty("evictedGroups").GetInt64() > 0, "eviction visible");
        long pageCursor = 0; int seen = 0;
        bool more;
        do {
            var page = Snapshot(ErrorSummary.Read(pageCursor, 7));
            seen += page.GetProperty("groups").GetArrayLength();
            pageCursor = page.GetProperty("cursor").GetInt64();
            more = page.GetProperty("hasMore").GetBoolean();
        } while (more);
        Check(seen == 256, "pagination does not skip retained groups");
        var operation = Operations.Start("load");
        Check(operation.state == "running", "initial operation state");
        Operations.Finish(operation, "waiting-confirmation", "mod-mismatch");
        bool accepted = false;
        Operations.Watch(operation, () => accepted ? "completed" : null);
        Operations.Pump();
        Check(operation.state == "waiting-confirmation", "confirmation remains pending");
        accepted = true; Operations.Pump();
        Check(operation.state == "completed" && operation.observe == null, "confirmation observer completion");
        var timeout = Operations.Start("load");
        Operations.Watch(timeout, () => null); timeout.observationDeadline = DateTime.UtcNow.AddSeconds(-1);
        Operations.Pump();
        Check(timeout.state == "timed-out" && timeout.observe == null, "observer timeout cleanup");
        var failed = Operations.Start("test");
        Operations.Watch(failed, () => throw new Exception("synthetic")); Operations.Pump();
        Check(failed.state == "error" && failed.observe == null, "observer exception containment");
        for (int i = 0; i < 120; i++) Operations.Start("pending");
        Check(Snapshot(Operations.Read(0)).GetProperty("entries").GetArrayLength() == 100, "bounded operation journal including active entries");
        Console.WriteLine($"PASS: {passed} diagnostic assertions");
    }
}
