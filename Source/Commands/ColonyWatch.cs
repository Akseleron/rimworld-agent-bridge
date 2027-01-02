using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace AgentBridge
{
    internal static class ColonyWatch
    {
        private static readonly HashSet<string> conditions = new() { "hostile", "fire", "bleeding", "starving" };

        internal static Func<string?>? StopRule(Args a)
        {
            if (!a.Has("until")) return null;
            var rules = a.Strings("until").Distinct().ToArray();
            if (rules.Length == 0 || rules.Any(k => !conditions.Contains(k)))
                throw new CommandError("until expects hostile, fire, bleeding or starving");
            var map = G.Map;
            return () =>
            {
                if (!G.Playing || Find.CurrentMap != map) return "map-changed";
                foreach (string rule in rules)
                {
                    bool active = rule switch
                    {
                        "hostile" => Threats(map).Any(),
                        "fire" => Fires(map).Any(),
                        "bleeding" => Colonists(map).Any(p => p.health.hediffSet.BleedRateTotal > 0),
                        "starving" => Colonists(map).Any(p => p.needs?.food?.Starving == true),
                        _ => false
                    };
                    if (active) return rule;
                }
                return null;
            };
        }

        private static IEnumerable<Pawn> Colonists(Map m) => m.mapPawns.FreeColonistsSpawned.Where(G.Seen);
        private static IEnumerable<Pawn> Threats(Map m) => m.mapPawns.AllPawnsSpawned
            .Where(p => !p.Dead && !p.Downed && p.HostileTo(Faction.OfPlayer) && G.Seen(p));
        private static IEnumerable<Thing> Fires(Map m) => m.listerThings.ThingsInGroup(ThingRequestGroup.Fire).Where(G.Seen);

        private static object Medical(Map map) => Colonists(map).Select(p => new { id = p.ThingID, downed = p.Downed,
            bleeding = p.health.hediffSet.BleedRateTotal, tendable = p.health.hediffSet.HasTendableHediff() })
            .Where(p => p.downed || p.bleeding > 0 || p.tendable).ToList();
        private static object Food(Map map) => new { storedNutrition = map.resourceCounter.TotalHumanEdibleNutrition,
            starving = Colonists(map).Where(p => p.needs?.food?.Starving == true).Select(p => p.ThingID).ToArray() };
        internal static object Triage() => new { medical = Medical(G.Map), food = Food(G.Map) };

        [Command("care", Access.Read, "colony checks {section: all|medical|food|defense|power}")]
        internal static object Care(Args a)
        {
            var map = G.Map;
            string section = a.Str("section") ?? "all";
            var report = new Dictionary<string, object>();
            if (section is "all" or "medical") report["medical"] = Medical(map);
            if (section is "all" or "food") report["food"] = Food(map);
            if (section is "all" or "defense")
                report["defense"] = new { hostiles = Threats(map).Select(p => p.ThingID).ToArray(),
                    fires = Fires(map).Count(), fireCells = Fires(map).Take(20).Select(t => t.Position).ToArray() };
            if (section is "all" or "power")
                report["power"] = map.powerNetManager.AllNetsListForReading
                    .Where(net => net.powerComps.Any(c => c.parent.Faction == Faction.OfPlayer && G.Seen(c.parent)))
                    .Where(net => !Bridge.Settings.fairPlay || (net.powerComps.All(c => G.Seen(c.parent)) &&
                        net.batteryComps.All(c => G.Seen(c.parent))))
                    .Select(net => new { storedWd = net.CurrentStoredEnergy(), netWatts = net.CurrentEnergyGainRate() / CompPower.WattsToWattDaysPerTick }).ToArray();
            if (report.Count == 0) throw new CommandError("unknown care section");
            return report;
        }

        [Command("verify", Access.Read, "test a postcondition {check:built,def,x,z} or {check:position|drafted|equipped|stable,id,x?,z?,on?,def?}")]
        private static object Verify(Args a)
        {
            string check = a.Need("check");
            if (check == "built")
            {
                var map = G.Map;
                var cell = G.Cell(a);
                if (Bridge.Settings.fairPlay && cell.Fogged(map)) throw new CommandError("cell is fogged");
                string def = a.Need("def");
                var things = cell.GetThingList(map).Where(G.Seen).ToList();
                bool ok = things.Any(t => t is Building && t.def.defName == def && t.Faction == Faction.OfPlayer);
                var planned = things.FirstOrDefault(t => (t is Blueprint || t is Frame) && t.def.entityDefToBuild?.defName == def);
                return new { satisfied = ok, stage = ok ? "built" : planned is Frame ? "frame" : planned != null ? "blueprint" : "absent" };
            }
            var p = G.OwnPawn(a);
            if (!p.Spawned || p.Map != G.Map) throw new CommandError("pawn is not on the active map");
            bool satisfied = check switch
            {
                "drafted" => p.Drafted == a.Bool("on", true),
                "position" => p.Position == G.Cell(a),
                "equipped" => p.equipment?.Primary?.def.defName == a.Need("def"),
                "stable" => !p.Dead && !p.Downed && p.health.hediffSet.BleedRateTotal <= 0,
                _ => throw new CommandError("unknown check")
            };
            return new { satisfied, pawn = G.PawnBrief(p) };
        }

        private static System.WeakReference<Map>? previous;
        private static string context = "";

        [Command("changes", Access.Read, "changed visible actors, resources and alerts {since?: previous cursor}")]
        private static object Changes(Args a)
        {
            var map = G.Map;
            if (previous == null || !previous.TryGetTarget(out var old) || old != map)
            {
                previous = new System.WeakReference<Map>(map);
                context = Guid.NewGuid().ToString("N");
            }
            var rows = new Dictionary<string, object>();
            foreach (var p in Colonists(map)) rows["colonist/" + p.ThingID] = G.PawnBrief(p);
            foreach (var p in Threats(map)) rows["hostile/" + p.ThingID] = G.PawnBrief(p);
            foreach (var kv in map.resourceCounter.AllCountedAmounts)
                if (kv.Value > 0) rows["resource/" + kv.Key.defName] = kv.Value;
            rows["alerts"] = Observe.Alerts(a);
            var since = a.Get("since") as Dictionary<string, object?>;
            if (a.Has("since") && since == null) throw new CommandError("since must be the previous cursor object");
            return ChangeSet.Compare(rows, context + (Bridge.Settings.fairPlay ? "-fair" : "-all"), since, row => Json.Write(row));
        }
    }
}
