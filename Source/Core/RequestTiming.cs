using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace AgentBridge
{
    internal readonly record struct RequestTiming(double QueueMs, double DispatchMs, double PendingMs, double FinishMs)
    {
        internal double TotalMs => QueueMs + DispatchMs + PendingMs + FinishMs;

        internal static RequestTiming Measure(long created, long started, long dispatched, long finishing, long finished)
        {
            // Запрос старого поколения может завершиться без вызова обработчика.
            if (started == 0) started = dispatched = finishing;
            return new RequestTiming(Stopwatch.GetElapsedTime(created, started).TotalMilliseconds,
                Stopwatch.GetElapsedTime(started, dispatched).TotalMilliseconds,
                Stopwatch.GetElapsedTime(dispatched, finishing).TotalMilliseconds,
                Stopwatch.GetElapsedTime(finishing, finished).TotalMilliseconds);
        }

        internal static object Summary(IEnumerable<RequestTiming> source, int queued, int pending)
        {
            var samples = source.ToArray();
            object? Stats(Func<RequestTiming, double> select)
            {
                if (samples.Length == 0) return null;
                var sorted = samples.Select(select).OrderBy(x => x).ToArray();
                double Percentile(int percent) => Math.Round(sorted[(sorted.Length * percent - 1) / 100], 3);
                return new { p50 = Percentile(50), p95 = Percentile(95), max = Percentile(100) };
            }
            return new
            {
                queued, pending, samples = samples.Length,
                queueMs = Stats(t => t.QueueMs), dispatchMs = Stats(t => t.DispatchMs),
                pendingMs = Stats(t => t.PendingMs), finishMs = Stats(t => t.FinishMs), totalMs = Stats(t => t.TotalMs)
            };
        }
    }
}
