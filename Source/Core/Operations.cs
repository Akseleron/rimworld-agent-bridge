using System;
using System.Collections.Generic;
using System.Linq;

namespace AgentBridge
{
    internal static class Operations
    {
        internal sealed class Entry
        {
            public long id;
            public string command = "", state = "running";
            public string? detail;
            public bool outcomeUnknown;
            internal Func<string?>? observe;
            internal DateTime observationDeadline;
            public DateTime started = DateTime.UtcNow, updated = DateTime.UtcNow;
        }
        private static long next, evicted;
        private static readonly List<Entry> entries = new List<Entry>();
        internal static System.Collections.Generic.IReadOnlyList<Entry> Entries => entries;
        internal static Entry Start(string command)
        {
            while (entries.Count >= 100)
            {
                var old = entries.FirstOrDefault(e => e.state != "running" && e.state != "waiting-confirmation");
                // Сохраняем наблюдение за переходом даже при переполнении журнала.
                old ??= entries.FirstOrDefault(e => !DispatchPolicy.ActiveTransition(e)) ?? entries[0];
                if (old.observe != null) Interrupt(old, "confirmation evicted");
                entries.Remove(old); evicted++;
            }
            var entry = new Entry { id = ++next, command = command };
            entries.Add(entry); return entry;
        }
        internal static void Finish(Entry? entry, string state, string? detail = null)
        {
            if (entry == null || entry.state is not ("running" or "waiting-confirmation")) return;
            entry.observe = null; entry.state = state; entry.detail = detail; entry.updated = DateTime.UtcNow;
        }
        internal static void Interrupt(Entry? entry, string reason, bool timedOut = false, bool failed = false)
        {
            if (entry == null || entry.state is not ("running" or "waiting-confirmation")) return;
            // Прекращение ожидания не отзывает уже переданное движку действие.
            entry.outcomeUnknown = !entry.command.Equals("wait", StringComparison.OrdinalIgnoreCase) &&
                !entry.command.Equals("tick", StringComparison.OrdinalIgnoreCase);
            if (entry.outcomeUnknown) reason += "; game action may still complete";
            Finish(entry, timedOut ? "timed-out" : failed || entry.outcomeUnknown ? "error" : "cancelled", reason);
        }

        internal static void StopWatching()
        {
            foreach (var entry in entries)
                if (entry.observe != null) Interrupt(entry, "server stopped while awaiting confirmation");
        }
        internal static void Watch(Entry entry, Func<string?> observe)
        {
            entry.observe = observe;
            entry.observationDeadline = DateTime.UtcNow.AddMinutes(10);
        }
        internal static void Pump()
        {
            foreach (var entry in entries)
            {
                if (entry.observe == null) continue;
                try
                {
                    if (DateTime.UtcNow >= entry.observationDeadline)
                        Interrupt(entry, "confirmation deadline exceeded", timedOut: true);
                    else if (entry.observe() is string state)
                    {
                        // Исчезновение окна ещё не доказывает, что движок отменил загрузку.
                        if (state == "cancelled" && entry.command.Equals("load", StringComparison.OrdinalIgnoreCase))
                            Interrupt(entry, "load dialog closed without confirmation");
                        else Finish(entry, state);
                    }
                }
                catch { Interrupt(entry, "operation observer failed", failed: true); }
            }
        }
        internal static object Read(long id) => new { capacity = 100, evicted, entries = entries.Where(e => id == 0 || e.id == id).Select(e => new {
            e.id, e.command, e.state, e.detail, e.outcomeUnknown, startedUtc = e.started.ToString("O"), updatedUtc = e.updated.ToString("O"),
            elapsedSeconds = (((e.state == "running" || e.state == "waiting-confirmation") ? DateTime.UtcNow : e.updated) - e.started).TotalSeconds }).ToList() };
    }
}
