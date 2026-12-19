using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AgentBridge
{
    /// <summary>Ring buffer of game events with increasing sequence numbers: log lines, messages, letters,
    /// incidents, deaths. Agents read it with feed/wait after=&lt;seq&gt; instead of polling the whole state.</summary>
    public static partial class Feed
    {
        public sealed class Entry
        {
            public long seq;
            public string kind = "", level = "";
            public string? text;
            public int? tick;
            /// <summary>Not visible to a player (a death under fog, of an invisible or off-map pawn): hidden in fair play.</summary>
            internal bool hidden;
        }

        private static readonly object gate = new object();
        private static readonly Queue<Entry> items = new Queue<Entry>();
        private static long seq, lastLetter;
        internal static long LastLetter => System.Threading.Volatile.Read(ref lastLetter);
        public static long Last { get { lock (gate) return seq; } }

        internal static void Append(string kind, string level, string? text, bool hidden, int? tick)
        {
            if (text != null && text.Length > 1500) text = text.Substring(0, 1500) + "…";
            lock (gate)
            {
                items.Enqueue(new Entry { seq = ++seq, kind = kind, level = level, text = text, tick = tick, hidden = hidden });
                if (kind == "letter" && !hidden) System.Threading.Volatile.Write(ref lastLetter, seq);
                while (items.Count > 2000) items.Dequeue();
            }
        }

        private static readonly string stream = Guid.NewGuid().ToString("N");

        private static bool Visible(Entry entry, bool fair) =>
            !fair || !(entry.hidden || entry.kind == "incident" || entry.kind == "log");

        public static Entry? Find(long after, string kind, Regex? rx, bool fair = false) =>
            FindNext(ref after, kind, rx, fair);

        internal static Entry? FindNext(ref long after, string kind, Regex? rx, bool fair)
        {
            Entry[] candidates;
            long end;
            lock (gate)
            {
                if (seq <= after) return null;
                end = seq;
                long start = after;
                candidates = items.Where(i => i.seq > start && i.kind == kind && Visible(i, fair)).ToArray();
            }
            // Регулярное выражение не должно задерживать запись из других потоков.
            foreach (var entry in candidates)
            {
                if (rx == null || rx.IsMatch(entry.level + " " + entry.text))
                {
                    after = entry.seq;
                    return entry;
                }
            }
            after = end;
            return null;
        }

        public static object Since(long after, string? kind, int limit, bool fair = false)
        {
            lock (gate)
            {
                var matches = items.Where(i => i.seq > after && (kind == null || i.kind == kind) && Visible(i, fair));
                return new { last = seq, items = matches.TakeLast(Math.Clamp(limit, 0, 2000)).ToList() };
            }
        }

        internal sealed class Reader(long after, string? kind, int limit, string? expectedStream)
        {
            private long position = after;
            private bool started;

            internal object? Poll(bool fair, bool wait, bool timedOut = false)
            {
                lock (gate)
                {
                    if (started && wait && !timedOut && position == seq) return null;
                    bool reset = !started && (position > seq || (expectedStream != null && expectedStream != stream));
                    started = true;
                    if (reset) position = 0;
                    bool gap = items.Count > 0 && position < items.Peek().seq - 1;
                    var entries = items.Where(i => i.seq > position && (kind == null || i.kind == kind) && Visible(i, fair))
                        .Take(limit + 1).ToList();
                    bool hasMore = entries.Count > limit;
                    if (hasMore) entries.RemoveAt(limit);
                    position = hasMore ? entries[entries.Count - 1].seq : seq;
                    if (wait && !timedOut && !gap && !reset && entries.Count == 0) return null;
                    return new { stream, last = seq, cursor = position, hasMore, gap, reset, items = entries,
                        timedOut = timedOut && entries.Count == 0 };
                }
            }
        }
    }
}
