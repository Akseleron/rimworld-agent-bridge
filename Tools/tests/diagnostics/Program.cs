using System;
using System.Text.Json;
using System.Threading.Tasks;
using AgentBridge;

static class Tests
{
    static int passed;
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); passed++; }
    static JsonElement Snapshot(object value) => JsonSerializer.SerializeToElement(value);
    static void Main()
    {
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
