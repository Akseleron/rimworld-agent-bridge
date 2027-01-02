using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RimWorld;
using Verse;

namespace AgentBridge
{
    internal static class Guided
    {
        private static readonly OrderContexts contexts = new();
        private static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        internal static void Clear() => contexts.Clear();
        internal static void Pump()
        {
            if (!contexts.Active) return;
            try { Sync(); }
            catch { Clear(); }
        }

        private static bool Sync()
        {
            if (!Bridge.Settings.fairPlay || LongEventHandler.AnyEventNowOrWaiting || !G.Playing ||
                Find.World == null || Current.Game.tickManager == null)
            {
                contexts.Clear();
                return false;
            }
            contexts.Sync(Current.Game, Find.World, G.Map, G.Ticks, G.Map.uniqueID, G.Ticks.TicksGame, Now);
            return true;
        }

        internal static object Run(Args a, ClientKeys.Grant? grant)
        {
            string owner = grant?.Id ?? "primary";
            bool ready = Sync();
            if (a.Cmd == "state")
            {
                return new
                {
                    api = 1, version = Bridge.Version, protocol = Bridge.Protocol, keyProfile = grant?.Profile ?? "primary",
                    programState = Current.ProgramState.ToString(), loading = LongEventHandler.AnyEventNowOrWaiting,
                    fairPlay = Bridge.Settings.fairPlay, readOnly = Bridge.Settings.readOnly,
                    context = ready ? contexts.Issue(owner, Now) : null,
                    map = ready ? G.Map.uniqueID : (int?)null, tick = ready ? G.Ticks.TicksGame : (int?)null,
                    speed = ready ? G.Ticks.CurTimeSpeed.ToString() : null,
                };
            }

            if (!ready || a.Get("context") is not string key || contexts.Find(key, owner) is not { } entry)
                throw new CommandError("stale_context");
            if (a.Cmd == "care")
            {
                if (entry.Tick != null || entry.Pawn != null) throw new CommandError("refresh_context");
                int tick = G.Ticks.TicksGame;
                var actors = G.Map.mapPawns.FreeColonistsSpawned.Where(p => p.IsPlayerControlled && p.drafter != null && G.Seen(p))
                    .Take(17).ToArray();
                var report = ColonyWatch.Triage();
                foreach (var actor in actors.Take(16)) entry.Observe(tick, actor.ThingID, actor, actor.Drafted);
                entry.Tick = tick;
                return new { tick, context = key, report, more = actors.Length > 16,
                    actors = actors.Take(16).Select(p => new { id = p.ThingID, drafted = p.Drafted }).ToArray() };
            }

            if (a.Cmd == "verify")
            {
                if (entry.Pawn == null) throw new CommandError("order_not_observed");
                var pawn = G.OwnPawn(new Args(new Dictionary<string, object?> { ["id"] = entry.Pawn }));
                if (!pawn.Spawned || pawn.Map != G.Map || !entry.Actors[entry.Pawn].actor.TryGetTarget(out var previous)
                    || !ReferenceEquals(previous, pawn)) throw new CommandError("stale_context");
                bool drafted = pawn.Drafted;
                return new { id = entry.Pawn, tick = G.Ticks.TicksGame, drafted, requested = entry.Target,
                    satisfied = drafted == entry.Target, outcomeUnknown = !entry.Applied };
            }

            if (a.Cmd != "draft" || a.Get("pawn") is not string id || a.Get("on") is not bool on ||
                a.Has("ids") || a.Has("id")) throw new CommandError("invalid_order");
            if (entry.Pawn != null) throw new CommandError("order_already_attempted");
            if (!entry.Actors.ContainsKey(id)) throw new CommandError("unknown_actor");
            Pawn p;
            try { p = G.ControlledPawn(new Args(new Dictionary<string, object?> { ["id"] = id })); }
            catch (CommandError) { throw new CommandError("stale_context"); }
            if (!p.Spawned || p.Map != G.Map || Orders.DraftError(p, on) != null)
                throw new CommandError("draft_unavailable");
            if (!Sync() || contexts.Find(key, owner) != entry || Bridge.Settings.readOnly ||
                (grant != null && !ClientKeys.Valid(grant))) throw new CommandError("stale_context");
            if (G.Ticks.CurTimeSpeed != TimeSpeed.Paused) throw new CommandError("pause_required");
            if (!contexts.Claim(key, entry, G.Ticks.TicksGame, id, p, p.Drafted, on, Now))
                throw new CommandError("stale_context");
            try
            {
                p.drafter.Drafted = on;
                entry.Applied = true;
                return new { id, drafted = p.Drafted, tick = G.Ticks.TicksGame };
            }
            catch { throw new CommandError("outcome_unknown"); }
        }
    }
}
