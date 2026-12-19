using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Security.Cryptography;

namespace AgentBridge
{
    internal static class ChangeSet
    {
        internal static object Compare(Dictionary<string, object> rows, string context, Dictionary<string, object?>? since, Func<object,string> encode)
        {
            bool reset = since == null || !since.TryGetValue("context", out var id) || id as string != context;
            var before = !reset && since!.TryGetValue("hashes", out var v) ? v as Dictionary<string, object?> : null;
            reset |= before == null;
            var hashes = new Dictionary<string, string>();
            var changed = new Dictionary<string, object>();
            foreach (var pair in rows)
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(encode(pair.Value))).AsSpan(0, 12));
                hashes[pair.Key] = hash;
                if (before == null || !before.TryGetValue(pair.Key, out var prior) || prior as string != hash)
                    changed[pair.Key] = pair.Value;
            }
            var removed = before?.Keys.Where(k => !rows.ContainsKey(k)).ToArray() ?? Array.Empty<string>();
            return new { reset, changed, removed, cursor = new { context, hashes } };
        }
    }
}
