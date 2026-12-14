using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using AgentBridge;

static class Tests
{
    private static int checks;
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); checks++; }
    static void Main()
    {
        foreach (float width in new[] { 1f, 32f, 128f, 640f, 1920f, 3840f })
        foreach (float height in new[] { 1f, 30f, 480f, 1080f, 2160f })
        foreach (int anchor in Enumerable.Range(0, 5))
        foreach (float offset in new[] { -1f, 0f, 0.5f, 1f, 2f, float.NaN, float.PositiveInfinity })
        {
            var rect = StatusGeometry.Place(width, height, 140, 36, anchor, offset, offset);
            Check(float.IsFinite(rect.x) && float.IsFinite(rect.y) && rect.x >= 0 && rect.y >= 0
                && rect.x + rect.width <= width && rect.y + rect.height <= height, "on-screen geometry including tiny/scaled screens and corrupt settings");
        }
        var right = StatusGeometry.Place(1920, 1080, 140, 36, 0, 0, 0);
        Check(right.x == 1772 && right.y == 8, "default top-right anchor");
        var custom = StatusGeometry.Place(640, 480, 140, 36, 4, 0.5f, 0.5f);
        Check(custom.x == 246 && custom.y == 218, "custom position scales with available space");
        string path = Path.Combine(Path.GetTempPath(), "agentbridge-metrics-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var writer = new MetricLog(path, 1024);
            const int count = 20000;
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < count; i++) writer.Enqueue("{\"sample\":" + i + "}");
            double enqueueMs = clock.Elapsed.TotalMilliseconds;
            writer.Complete();
            Check(writer.Join(10000), "bounded writer drains on shutdown");
            Check(writer.Failure == null, "writer succeeded");
            Check(writer.Written + writer.Dropped == count, "every accepted/dropped record accounted for");
            var files = Directory.GetFiles(path, "tps-*.jsonl");
            Check(files.Length <= MetricLog.FileCount && files.All(f => new FileInfo(f).Length <= 1024), "total retention limit");
            foreach (string file in files)
                foreach (string line in File.ReadLines(file)) using (JsonDocument.Parse(line)) { }
            var resumed = new MetricLog(path, 1024);
            resumed.Enqueue("{\"resumed\":true}"); resumed.Complete();
            Check(resumed.Join(10000) && resumed.Failure == null, "recording resumes after stop");
            Check(Directory.GetFiles(path).Length <= MetricLog.FileCount, "resume preserves retention bound");
            Check(!writer.Enqueue("{}"), "closed writer rejects new records");
            string notDirectory = Path.Combine(path, "occupied"); File.WriteAllText(notDirectory, "existing");
            var failed = new MetricLog(notDirectory);
            Check(failed.Join(10000) && failed.Failure != null, "disk error contained and exposed");
            Check(!failed.Enqueue("{}"), "failed writer stops accepting records"); failed.Complete();
            Console.WriteLine($"Writer enqueue stress: {count} attempts in {enqueueMs:F2} ms; written={writer.Written}, dropped={writer.Dropped} (bounded backpressure)");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
        var benchmark = Stopwatch.StartNew();
        double sum = 0;
        const int iterations = 1000000;
        for (int i = 0; i < iterations; i++)
        {
            var rect = StatusGeometry.Place(1920, 1080, 140, 36, i % 5, 0.5f, 0.5f);
            sum += rect.x + rect.y;
        }
        Console.WriteLine($"Geometry only: {iterations} placements in {benchmark.Elapsed.TotalMilliseconds:F2} ms, checksum={sum}; excludes Unity rendering and colony TPS");
        Console.WriteLine($"PASS: {checks} status/retention assertions");
    }
}
