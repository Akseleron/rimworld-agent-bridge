using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentBridge
{
    internal static class ErrorSummary
    {
        private sealed class Group
        {
            public string id = "", level = "", message = "", stack = "";
            public long count, lastSequence;
            public DateTime first, last;
        }
        private static readonly object gate = new object();
        private static readonly Dictionary<string, Group> groups = new Dictionary<string, Group>();
        private static long sequence, evicted;
        private static string latestLevel = "", latestMessage = "";
        internal static object Latest()
        {
            lock (gate) return new { sequence, level = latestLevel, message = latestMessage };
        }
        // Шаблоны фиксированы, длина входа ограничена. Линейный поиск даёт одинаковый ключ
        // даже при первом запуске на загруженном процессоре.
        private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        private static readonly Regex secrets = new Regex(@"(?i)(\b(?:token|password|authorization|api[_-]?key)\s*[:=]\s*)\S+", Options, Regex.InfiniteMatchTimeout);
        private static readonly Regex authorization = new Regex(@"(?im)(authorization\s*[:=]\s*)[^\r\n]+", Options, Regex.InfiniteMatchTimeout);
        private static readonly Regex paths = new Regex(@"(?:[A-Za-z]:\\|/(?:home|Users|tmp|run)/)[^\s\r\n]+", Options, Regex.InfiniteMatchTimeout);

        private static string Clean(string text)
        {
            text = text.Substring(0, Math.Min(text.Length, 12000));
            if (text.AsSpan().IndexOfAny(':', '=') >= 0)
            {
                text = authorization.Replace(text, "$1[redacted]");
                text = secrets.Replace(text, "$1[redacted]");
            }
            return text.AsSpan().IndexOfAny('/', '\\') < 0 ? text : paths.Replace(text, "[path]");
        }

        internal static void Add(string level, string? text)
        {
            if (text == null || (level != "Error" && level != "Warning")) return;
            string clean = Clean(text);
            string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(level + "\n" + clean))).Substring(0, 16);
            lock (gate)
            {
                var now = DateTime.UtcNow;
                if (!groups.TryGetValue(id, out var g))
                {
                    if (groups.Count >= 256) { groups.Remove(groups.Values.OrderBy(x => x.lastSequence).First().id); evicted++; }
                    int newline = clean.IndexOf('\n');
                    groups[id] = g = new Group { id = id, level = level, first = now,
                        message = newline < 0 ? clean : clean.Substring(0, newline),
                        stack = newline < 0 ? "" : clean.Substring(newline + 1) };
                }
                g.count++; g.last = now; g.lastSequence = ++sequence;
                latestLevel = level; latestMessage = g.message.Substring(0, Math.Min(g.message.Length, 500));
            }
        }
        internal static object Read(long after, int limit, Func<string, IEnumerable<string>>? owners = null)
        {
            lock (gate)
            {
                var changed = groups.Values.Where(g => g.lastSequence > after).OrderBy(g => g.lastSequence).ToList();
                var selected = changed.Take(limit).ToList();
                return new { cursor = selected.Count == 0 ? sequence : selected.Last().lastSequence, latest = sequence,
                    hasMore = changed.Count > selected.Count, evictedGroups = evicted, capacity = 256,
                    groups = selected.Select(g => new { g.id, g.level, g.count, firstUtc = g.first.ToString("O"), lastUtc = g.last.ToString("O"),
                        g.lastSequence, g.message, g.stack, possibleMods = owners?.Invoke(g.message + "\n" + g.stack).Distinct().Take(8).ToList(),
                        attribution = "stack evidence only; a frame does not establish fault" }).ToList() };
            }
        }
    }
}
