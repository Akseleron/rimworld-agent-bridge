using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;

namespace AgentBridge
{
    /// <summary>Shared lookups for command handlers. Things are addressed by ThingID, cells by x,z of the current map.</summary>
    public static class G
    {
        public static bool Playing => Current.ProgramState == ProgramState.Playing && Current.Game != null && Find.CurrentMap != null;
        public static Map Map => Playing ? Find.CurrentMap : throw new CommandError("no map loaded (main menu?)");
        public static TickManager Ticks => Current.Game?.tickManager ?? throw new CommandError("no game loaded");

        public static IntVec3 Cell(Args a, string x = "x", string z = "z")
        {
            if (!a.Has(x) || !a.Has(z)) throw new CommandError("need " + x + "," + z);
            var c = new IntVec3(a.Int(x, 0), 0, a.Int(z, 0));
            if (!c.InBounds(Map)) throw new CommandError("cell (" + c.x + "," + c.z + ") out of bounds; map size " + Map.Size.x + "x" + Map.Size.z);
            return c;
        }

        /// <summary>Options and gizmos that the game adds only in Dev mode are labelled "Dev:"/"DEV:" in every language.
        /// Fair play hides them, so an agent cannot use them even when the player has Dev mode on.</summary>
        public static bool DevOnly(string? label) => Bridge.Settings.fairPlay && label != null && label.IndexOf("dev:", StringComparison.OrdinalIgnoreCase) >= 0;

        private static readonly FieldInfo? ContentsKnown = typeof(Building_Casket).GetField("contentsKnown", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static bool HiddenFromPlayer(Pawn pawn)
        {
            if (!DebugSettings.showHiddenPawns) return pawn.IsHiddenFromPlayer();
            // Повторяем обычные условия InvisibilityUtility без переключения глобальной настройки разработчика.
            if (pawn.Faction == RimWorld.Faction.OfPlayer) return false;
            foreach (var hediff in pawn.health.hediffSet.hediffs)
            {
                var invisibility = hediff.TryGetComp<HediffComp_Invisibility>();
                if (invisibility != null && !invisibility.Props.visibleToPlayer && !invisibility.PsychologicallyVisible) return true;
            }
            return false;
        }

        internal static bool VisibleOnMap(Thing t)
        {
            var root = t.SpawnedParentOrMe;
            var map = root?.Map ?? t.MapHeld;
            var cell = root?.Position ?? t.PositionHeld;
            if (map == null || !cell.InBounds(map) || cell.Fogged(map)) return false;
            if (t is Pawn pawn && HiddenFromPlayer(pawn)) return false;
            // AllPawns включает содержимое неоткрытых древних капсул и переносимых пешек.
            for (var holder = t.ParentHolder; holder != null; holder = holder.ParentHolder)
            {
                if (holder is Building_Casket casket && ContentsKnown?.GetValue(casket) is not true) return false;
                if (holder is Pawn carrier && HiddenFromPlayer(carrier)) return false;
            }
            return true;
        }

        public static bool Seen(Thing t) => !Bridge.Settings.fairPlay || VisibleOnMap(t);

        internal static Faction? VisibleFaction(Faction? faction)
            => Bridge.Settings.fairPlay && faction?.Hidden == true ? null : faction;

        /// <summary>Gizmo owners: things by ThingID, or world objects as caravan:ID / wo:ID.</summary>
        public static ISelectable Selectable(string id)
        {
            if (id.StartsWith("caravan:") || id.StartsWith("wo:"))
            {
                string n = id.Substring(id.IndexOf(':') + 1);
                return Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID.ToString() == n) ?? throw new CommandError("no world object " + id);
            }
            return Thing(id);
        }

        public static Thing Thing(string id)
        {
            if (Current.Game == null) throw new CommandError("no game loaded");
            Thing? t = null;
            // Pawns first: the usual target, a short list, and they include pawns that are carried or in containers.
            foreach (var map in Find.Maps) if ((t = map.mapPawns.AllPawns.FirstOrDefault(p => p.ThingID == id)) != null) break;
            if (t == null && ThingIndex().TryGetValue(id, out var cached) && cached.Spawned) t = cached;
            // Miss: the thing may have been spawned after this frame's index was built (spawn + use in one batch).
            if (t == null) foreach (var map in Find.Maps) if ((t = map.listerThings.AllThings.FirstOrDefault(x => x.ThingID == id)) != null) { index![id] = t; break; }
            if (t == null) throw new CommandError("no thing '" + id + "' (ids look like Human123; see pawns/things)");
            // Hidden things answer exactly like missing ones: a different message would reveal them to id probing.
            return Seen(t) ? t : throw new CommandError("no thing '" + id + "' (ids look like Human123; see pawns/things)");
        }

        private static Dictionary<string, Thing>? index;
        private static int indexFrame = -1;
        private static Game? indexGame;

        /// <summary>ThingID index of all spawned things, built at most once per frame (maps hold tens of thousands of
        /// things, and agents often look up several per frame via batch). Destroyed entries are skipped by callers.</summary>
        private static Dictionary<string, Thing> ThingIndex()
        {
            if (index == null || indexFrame != UnityEngine.Time.frameCount || !ReferenceEquals(indexGame, Current.Game))
            {
                index = new Dictionary<string, Thing>();
                foreach (var map in Find.Maps)
                    foreach (var x in map.listerThings.AllThings) index[x.ThingID] = x;
                indexFrame = UnityEngine.Time.frameCount; indexGame = Current.Game;
            }
            return index;
        }

        public static List<Pawn> Pawns(Args a, string key = "ids")
        {
            var ids = a.Strings(key);
            if (ids.Count == 0 && key == "ids") ids = a.Strings("id");
            if (ids.Count == 0) throw new CommandError("need '" + key + "' (pawn ThingIDs)");
            return ids.Select(i => Thing(i) as Pawn ?? throw new CommandError(i + " is not a pawn")).ToList();
        }

        public static Pawn Pawn(Args a) => Pawns(a).First();

        /// <summary>Pawns the agent gives orders to. In fair play only the player's own pawns, like the vanilla UI.</summary>
        public static List<Pawn> OwnPawns(Args a, string key = "ids")
        {
            var pawns = Pawns(a, key);
            if (Bridge.Settings.fairPlay)
                foreach (var p in pawns)
                    if (p.Faction != RimWorld.Faction.OfPlayer) throw new CommandError("fair-play mode: " + p.ThingID + " is not your pawn");
            return pawns;
        }

        public static Pawn OwnPawn(Args a) => OwnPawns(a).First();

        /// <summary>A world tile from the agent (surface layer), or the current map's tile. Report #6: an id outside the
        /// grid made WorldGrid return null and the command crash.</summary>
        public static RimWorld.Planet.PlanetTile Tile(Args a, string key = "tile")
        {
            if (Find.World == null) throw new CommandError("no world loaded");
            RimWorld.Planet.PlanetTile fallback = Find.CurrentMap?.Tile ?? Find.WorldObjects.Caravans.FirstOrDefault(c => c.IsPlayerControlled)?.Tile ?? RimWorld.Planet.PlanetTile.Invalid;
            if (!a.Has(key))
                return fallback.Valid ? fallback : throw new CommandError("need '" + key + "' (world tile id)");
            var tile = new RimWorld.Planet.PlanetTile(a.Int(key, -1));
            if (!tile.Valid || !Find.WorldGrid.InBounds(tile) || Find.WorldGrid[tile] == null)
                throw new CommandError("no world tile " + a.Str(key) + "; ids are 0.." + (Find.WorldGrid.TilesCount - 1) + " (see world-objects)");
            return tile;
        }

        /// <summary>Доступность конкретного приказа проверяется отдельно от принадлежности пешки игроку.</summary>
        public static List<Pawn> ControlledPawns(Args a)
        {
            var pawns = OwnPawns(a);
            if (Bridge.Settings.fairPlay)
                foreach (var p in pawns)
                    if (!p.IsPlayerControlled) throw new CommandError("fair-play mode: " + p.ThingID + " is not currently player-controlled");
            return pawns;
        }

        public static Pawn ControlledPawn(Args a) => ControlledPawns(a).First();

        /// <summary>Fair play: drafted move/attack orders need a drafted pawn, and a mech within its mechanitor's range.</summary>
        public static string? CannotOrder(Pawn p, LocalTargetInfo target)
        {
            if (!Bridge.Settings.fairPlay) return null;
            if (!p.Drafted) return "draft first";
            if (p.IsColonyMech && !MechanitorUtility.InMechanitorCommandRange(p, target)) return "out of mechanitor command range";
            return null;
        }

        public static T Def<T>(string? name) where T : Def
            => DefDatabase<T>.GetNamedSilentFail(name ?? "") ?? throw new CommandError("no " + typeof(T).Name + " '" + name + "'; search with defs type=" + typeof(T).Name + " filter=...");

        public static Def AnyDef(string type, string name)
        {
            var defType = DefType(type);
            return (Def?)GenGeneric.InvokeStaticMethodOnGenericType(typeof(DefDatabase<>), defType, "GetNamedSilentFail", name) ?? throw new CommandError("no " + type + " '" + name + "'");
        }

        public static Type DefType(string type) => GenTypes.GetTypeInAnyAssembly(type) ?? GenTypes.GetTypeInAnyAssembly("Verse." + type) ?? GenTypes.GetTypeInAnyAssembly("RimWorld." + type) ?? throw new CommandError("no def type " + type);

        public static Faction? Faction(Args a)
        {
            string? f = a.Str("faction");
            if (f == null) return null;
            if (f.Equals("player", StringComparison.OrdinalIgnoreCase)) return RimWorld.Faction.OfPlayer;
            return Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x.def.defName.Equals(f, StringComparison.OrdinalIgnoreCase) || x.Name == f || x.loadID.ToString() == f)
                ?? Find.FactionManager.FirstFactionOfDef(Def<FactionDef>(f));
        }

        public static LocalTargetInfo Target(Args a)
        {
            if (!a.Has("target")) return new LocalTargetInfo(Cell(a));
            var target = Thing(a.Need("target"));
            if (Bridge.Settings.fairPlay && (target.SpawnedParentOrMe?.Map ?? target.MapHeld) != Map)
                throw new CommandError("target is not on the current map");
            return new LocalTargetInfo(target);
        }

        /// <summary>Runs code while UI.MouseCell reports the given cell (needs Harmony; otherwise the real cursor is used).</summary>
        public static T AtCell<T>(IntVec3 cell, Func<T> f)
        {
            Hooks.MouseOverride = cell;
            try { return f(); } finally { Hooks.MouseOverride = null; }
        }

        public static bool Has(this string s, string part) => s.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        private static object? JobTarget(Pawn pawn)
        {
            if (pawn.CurJob?.targetA is not LocalTargetInfo target || !target.IsValid) return null;
            if (!Bridge.Settings.fairPlay) return target;
            if (target.HasThing) return VisibleOnMap(target.Thing) ? target : null;
            var map = pawn.MapHeld;
            return map != null && target.Cell.InBounds(map) && !target.Cell.Fogged(map) ? target : null;
        }

        public static object PawnBrief(Pawn p) => new
        {
            id = p.ThingID, name = p.LabelShortCap, kind = p.kindDef?.defName, faction = VisibleFaction(p.Faction)?.Name, pos = p.Spawned ? (object)p.Position : null,
            hostile = p.HostileTo(RimWorld.Faction.OfPlayer) ? true : (bool?)null, drafted = p.Drafted ? true : (bool?)null,
            downed = p.Downed ? true : (bool?)null, dead = p.Dead ? true : (bool?)null,
            health = p.health?.summaryHealth?.SummaryHealthPercent, job = p.CurJob?.def.defName, jobTarget = JobTarget(p),
            mood = p.needs?.mood?.CurLevelPercentage, weapon = p.equipment?.Primary?.def.defName,
        };

        public static object ThingBrief(Thing t) => new
        {
            id = t.ThingID, def = t.def.defName, label = t.LabelCap.ToString(), pos = t.Spawned ? (object)t.Position : null, stack = t.stackCount > 1 ? t.stackCount : (int?)null,
            hp = t.def.useHitPoints ? t.HitPoints : (int?)null, maxHp = t.def.useHitPoints ? t.MaxHitPoints : (int?)null, faction = VisibleFaction(t.Faction)?.Name,
            category = t.def.category.ToString(), forbidden = t.IsForbidden(RimWorld.Faction.OfPlayer) ? true : (bool?)null,
        };
    }
}
