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
                if (old == null) old = entries[0];
                entries.Remove(old); evicted++;
            }
            var entry = new Entry { id = ++next, command = command };
            entries.Add(entry); return entry;
        }
        internal static void Finish(Entry? entry, string state, string? detail = null)
        {
            if (entry == null) return;
            entry.observe = null; entry.state = state; entry.detail = detail; entry.updated = DateTime.UtcNow;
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
                    var state = DateTime.UtcNow >= entry.observationDeadline ? "timed-out" : entry.observe();
                    if (state != null) { Finish(entry, state); entry.observe = null; }
                }
                catch { Finish(entry, "error", "operation observer failed"); entry.observe = null; }
            }
        }
        internal static object Read(long id) => new { capacity = 100, evicted, entries = entries.Where(e => id == 0 || e.id == id).Select(e => new {
            e.id, e.command, e.state, e.detail, startedUtc = e.started.ToString("O"), updatedUtc = e.updated.ToString("O"),
            elapsedSeconds = (((e.state == "running" || e.state == "waiting-confirmation") ? DateTime.UtcNow : e.updated) - e.started).TotalSeconds }).ToList() };
    }
}
