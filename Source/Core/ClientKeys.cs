using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace AgentBridge
{
    internal static class ClientKeys
    {
        internal sealed record Grant(string Id, string Profile, DateTime Expires);
        private static readonly Dictionary<string, Grant> keys = new(StringComparer.Ordinal);
        private static readonly HashSet<string> read = new(("help capabilities state snapshot map colony pawns pawn things cell area alerts letters feed " +
            "inspect resources factions quests world caravans world-objects world-tile research policies perf tps wait care changes verify").Split(' '));
        private static readonly HashSet<string> play = new(("windows gizmos menu world-menu trade pause speed tick select camera draft move attack job-end " +
            "gizmo target menu-choose dialog window letter designate build zone bills work schedule research-set forbid equip drop quest-accept trade-set " +
            "trade-accept trade-cancel caravan-form caravan-move world-menu-choose world-target assign area-edit storage prisoner").Split(' '));

        internal static bool Allows(Grant grant, string command) =>
            read.Contains(command) || (grant.Profile == "player" && play.Contains(command));

        internal static Grant? Resolve(string token)
        {
            lock (keys) return keys.TryGetValue(token, out var grant) && grant.Expires > DateTime.UtcNow ? grant : null;
        }

        internal static bool Valid(Grant grant)
        {
            lock (keys) return grant.Expires > DateTime.UtcNow && keys.ContainsValue(grant);
        }

        internal static void Clear() { lock (keys) keys.Clear(); }

        internal static (string token, Grant grant) Issue(string profile, int minutes)
        {
            if (profile is not ("observer" or "player") || minutes < 1 || minutes > 1440)
                throw new ArgumentException("expected observer or player and 1..1440 minutes");
            lock (keys)
            {
                foreach (var expired in keys.Where(p => p.Value.Expires <= DateTime.UtcNow).Select(p => p.Key).ToArray())
                    keys.Remove(expired);
                if (keys.Count >= 32) throw new ArgumentException("revoke a key first (limit 32)");
                string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                var grant = new Grant(Guid.NewGuid().ToString("N"), profile, DateTime.UtcNow.AddMinutes(minutes));
                keys.Add(token, grant);
                return (token, grant);
            }
        }

        internal static bool Revoke(string id)
        {
            lock (keys)
            {
                string? token = keys.FirstOrDefault(p => p.Value.Id == id).Key;
                return token != null && keys.Remove(token);
            }
        }

        internal static Grant[] Active()
        {
            lock (keys) return keys.Values.Where(g => g.Expires > DateTime.UtcNow).ToArray();
        }
    }
}
