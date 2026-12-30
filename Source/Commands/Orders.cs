using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace AgentBridge
{
    /// <summary>Normal player actions: time, pawn orders, colony management, save/load.</summary>
    internal static class Orders
    {
        private static object Speed(TimeSpeed s) { G.Ticks.CurTimeSpeed = s; return new { speed = s.ToString(), tick = G.Ticks.TicksGame }; }

        [Command("pause", Access.Act, "pause the game")]
        private static object Pause(Args a) => Speed(TimeSpeed.Paused);

        // Ultrafast (4) is a Dev-mode speed in vanilla, so fair play caps at 3.
        private static int MaxSpeed => Bridge.Settings.fairPlay ? 3 : 4;

        [Command("speed", Access.Act, "set speed {speed 0..4} (4 = ultrafast; capped at 3 in fair play)")]
        private static object SetSpeed(Args a) => Speed((TimeSpeed)Args.Clamp(a.Int("speed", 1), 0, MaxSpeed));

        // Expires on its own if the game unloads before the tick finishes.
        private static float tickBusyUntil;

        [Command("tick", Access.Act, "run n ticks then pause {n, speed=3, timeout=60, until?:hostile|fire|bleeding|starving, stopOnLetter=false}; stop=letter, blocked-by-window or paused-externally")]
        private static object Tick(Args a)
        {
            var tm = G.Ticks;
            // One shared stop target: a second tick would overwrite it and the first would pause the second.
            if (Time.realtimeSinceStartup < tickBusyUntil) throw new CommandError("another tick is already running; wait for it to finish");
            int n = Args.Clamp(a.Int("n", 60), 1, 60000 * 15), start = tm.TicksGame;
            if (start > int.MaxValue - n) throw new CommandError("tick target exceeds the game tick range");
            int target = start + n;
            var speed = (TimeSpeed)Args.Clamp(a.Int("speed", 3), 1, MaxSpeed);
            double timeout = a.Timeout;
            bool stopOnLetter = a.Bool("stopOnLetter", false);
            if (stopOnLetter && !(Hooks.LetterHook && Hooks.TickHook))
                throw new CommandError("stopOnLetter requires Harmony letter and tick hooks");
            var rule = ColonyWatch.StopRule(a);
            if (rule?.Invoke() is string active)
            {
                tm.CurTimeSpeed = TimeSpeed.Paused;
                return new { tick = start, ran = 0, stop = active };
            }
            Hooks.LetterAfter = stopOnLetter ? Feed.LastLetter : -1;
            Hooks.TickOwner = tm;
            Hooks.TickTarget = target;
            tickBusyUntil = Time.realtimeSinceStartup + (float)timeout + 1;
            try { tm.CurTimeSpeed = speed; }
            catch { ClearTarget(); throw; }
            void ClearTarget()
            {
                Hooks.TickOwner = null;
                Hooks.TickTarget = -1;
                Hooks.LetterAfter = -1;
                tickBusyUntil = 0;
            }
            int last = start; float stalledSince = Time.realtimeSinceStartup;
            object Done(string? stop)
            {
                ClearTarget();
                if (ReferenceEquals(Current.Game?.tickManager, tm)) tm.CurTimeSpeed = TimeSpeed.Paused;
                return new { tick = tm.TicksGame, ran = tm.TicksGame - start, stop, windows = stop == "blocked-by-window" ? Find.WindowStack.Windows.Where(w => w.forcePause).Select(w => w.GetType().Name).ToList() : null };
            }
            return new Pending(() =>
            {
                if (!ReferenceEquals(Current.Game?.tickManager, tm)) return Done("game-changed");  // loaded or quit: release the stop target
                if (Hooks.LetterReceived) return Done("letter");
                if (tm.TicksGame != last && rule?.Invoke() is string reason) return Done(reason);
                if (tm.TicksGame >= target) return Done(null);
                if (tm.TicksGame != last) { last = tm.TicksGame; stalledSince = Time.realtimeSinceStartup; return null; }
                if (Find.WindowStack.WindowsForcePause) return Done("blocked-by-window");
                if (tm.Paused && Hooks.TickTarget >= 0) return Done("paused-externally");
                return Time.realtimeSinceStartup - stalledSince > 1.5f && Find.WindowStack.WindowsForcePause ? Done("blocked-by-window") : null;
            }, timeout, () => Done("timeout"));
        }

        [Command("draft", Access.Act, "draft or undraft {ids, on=true}")]
        private static object Draft(Args a)
        {
            bool on = a.Bool("on", true);
            return G.ControlledPawns(a).Select(p =>
            {
                if (p.drafter == null) return (object)new { id = p.ThingID, error = "cannot be drafted" };
                if (Bridge.Settings.fairPlay && p.Drafted != on)
                {
                    if (!p.Spawned || !p.drafter.ShowDraftGizmo || p.Downed || p.Deathresting)
                        return (object)new { id = p.ThingID, error = "draft toggle unavailable" };
                    if (p.GetLord()?.AllowsDrafting(p) is AcceptanceReport duty && !duty.Accepted)
                        return (object)new { id = p.ThingID, error = duty.Reason ?? "cannot draft during current duty" };
                    if (p.IsColonyMech && MechanitorUtility.CanDraftMech(p) is AcceptanceReport r && !r.Accepted)
                        return (object)new { id = p.ThingID, error = r.Reason ?? "mech cannot be drafted" };
                }
                p.drafter.Drafted = on;
                return new { id = p.ThingID, drafted = p.Drafted };
            }).ToList();
        }

        [Command("move", Access.Act, "go to a cell {ids, x,z} (forced order; in fair play the pawn must be drafted, as in the game)")]
        private static object Move(Args a)
        {
            var c = G.Cell(a);
            if (Bridge.Settings.fairPlay) c = CellFinder.StandableCellNear(c, G.Map, 2.9f);
            return G.ControlledPawns(a).Select(p =>
            {
                if (p.Downed || p.Dead) return (object)new { id = p.ThingID, error = p.Dead ? "dead" : "downed" };
                if (Bridge.Settings.fairPlay)
                {
                    if (!p.Drafted) return (object)new { id = p.ThingID, error = "draft first" };
                    var gate = FloatMenuMakerMap.ShouldGenerateFloatMenuForPawn(p);
                    if (!gate.Accepted) return (object)new { id = p.ThingID, error = gate.Reason ?? "pawn cannot take orders on this map" };
                    if (!c.IsValid) return (object)new { id = p.ThingID, error = "unreachable" };
                    var canGo = FloatMenuOptionProvider_DraftedMove.PawnCanGoto(p, c);
                    if (!canGo.Accepted) return (object)new { id = p.ThingID, error = canGo.Reason ?? "unreachable" };
                }
                var dest = RCellFinder.BestOrderedGotoDestNear(c, p);
                if (!dest.IsValid) return (object)new { id = p.ThingID, error = "unreachable" };
                var job = JobMaker.MakeJob(JobDefOf.Goto, dest); job.playerForced = true;
                return new { id = p.ThingID, ok = p.jobs.TryTakeOrderedJob(job, JobTag.DraftedOrder), dest };
            }).ToList();
        }

        [Command("attack", Access.Act, "attack {ids, target:id | x,z, melee=false}; in fair play the pawn must be drafted")]
        private static object Attack(Args a)
        {
            var target = G.Target(a); bool melee = a.Bool("melee", false);
            if (Bridge.Settings.fairPlay && target.HasThing && !target.Thing.Spawned) throw new CommandError("no such target");
            return G.ControlledPawns(a).Select(p =>
            {
                if (p.Downed || p.Dead) return (object)new { id = p.ThingID, error = p.Dead ? "dead" : "downed" };
                bool ranged = !melee && p.equipment?.Primary?.def.IsRangedWeapon == true;
                if (Bridge.Settings.fairPlay)
                {
                    var gate = FloatMenuMakerMap.ShouldGenerateFloatMenuForPawn(p);
                    if (!gate.Accepted) return (object)new { id = p.ThingID, error = gate.Reason ?? "pawn cannot take orders on this map" };
                    if (G.CannotOrder(p, target) is string why) return (object)new { id = p.ThingID, error = why };
                    ranged = !melee && p.equipment?.Primary != null && FloatMenuUtility.UseRangedAttack(p);
                    if (!ranged && !target.HasThing) return (object)new { id = p.ThingID, error = "melee requires a target" };
                    string reason;
                    var action = ranged ? FloatMenuUtility.GetRangedAttackAction(p, target, out reason)
                        : FloatMenuUtility.GetMeleeAttackAction(p, target, out reason);
                    if (action == null) return (object)new { id = p.ThingID, error = reason.NullOrEmpty() ? "cannot attack" : reason };
                }
                var job = JobMaker.MakeJob(ranged ? JobDefOf.AttackStatic : JobDefOf.AttackMelee, target); job.playerForced = true;
                if (Bridge.Settings.fairPlay && !ranged && target.Thing is Pawn victim) job.killIncappedTarget = victim.Downed;
                return (object)new { id = p.ThingID, ok = p.jobs.TryTakeOrderedJob(job, Bridge.Settings.fairPlay ? JobTag.Misc : JobTag.DraftedOrder), job = job.def.defName };
            }).ToList();
        }

        [Command("job-end", Access.Act, "interrupt current jobs {ids}")]
        private static object JobEnd(Args a) { foreach (var p in G.ControlledPawns(a)) p.jobs.EndCurrentJob(JobCondition.InterruptForced); return "ok"; }

        [Command("forbid", Access.Act, "forbid or allow items {ids, on=true}")]
        private static object Forbid(Args a)
        {
            bool on = a.Bool("on", true);
            var targets = a.Strings("ids").Select(G.Thing).ToList();
            if (Bridge.Settings.fairPlay)
                foreach (var thing in targets)
                {
                    var comp = thing.TryGetComp<CompForbiddable>();
                    if (comp == null || (thing is Building && !comp.Props.allowNonPlayer && thing.Faction != Faction.OfPlayer) ||
                        (thing.SpawnedParentOrMe is Building holder && holder != thing))
                        throw new CommandError("fair-play mode: no forbid toggle for " + thing.ThingID);
                }
            foreach (var thing in targets) thing.SetForbidden(on, false);
            return on;
        }

        [Command("equip", Access.Act, "order equipping a weapon or wearing apparel {id, target}; in fair play the game may ask for confirmation")]
        private static object Equip(Args a)
        {
            var p = G.ControlledPawn(a); var t = G.Thing(a.Need("target"));
            if (Bridge.Settings.fairPlay)
            {
                if (!t.Spawned || t.Map != G.Map) throw new CommandError("item is not on the current map");
                var gate = FloatMenuMakerMap.ShouldGenerateFloatMenuForPawn(p);
                if (!gate.Accepted) throw new CommandError(gate.Reason ?? "pawn cannot take orders on this map");
                return G.AtCell(t.Position, () => ChooseEquipmentOption(p, t));
            }
            var job = JobMaker.MakeJob(t.def.IsApparel ? JobDefOf.Wear : JobDefOf.Equip, t); job.playerForced = true;
            bool ok = p.jobs.TryTakeOrderedJob(job, JobTag.Misc);
            if (ok) t.SetForbidden(false, false);  // the game's equip/wear order allows a forbidden item the same way
            return ok;
        }

        private static bool ChooseEquipmentOption(Pawn p, Thing t)
        {
            var context = new FloatMenuContext(new List<Pawn> { p }, t.Position.ToVector3Shifted(), t.Map);
            FloatMenuOptionProvider provider = t is Apparel ? new FloatMenuOptionProvider_Wear() : new FloatMenuOptionProvider_Equip();
            // SelectedPawnValid у мутантов обращается к текущему провайдеру. Восстанавливаем контекст до вызова действия.
            var previous = FloatMenuMakerMap.currentProvider;
            var previousPawn = FloatMenuMakerMap.makingFor;
            FloatMenuOption? option;
            try
            {
                FloatMenuMakerMap.currentProvider = provider;
                FloatMenuMakerMap.makingFor = p;
                if (!context.ValidSelectedPawns.Any() || !provider.Applies(context) || !provider.TargetThingValid(t, context))
                    throw new CommandError("fair-play mode: equip option unavailable");
                option = provider.GetOptionsFor(t, context).FirstOrDefault();
            }
            finally
            {
                FloatMenuMakerMap.currentProvider = previous;
                FloatMenuMakerMap.makingFor = previousPawn;
            }
            if (option == null || option.Disabled || EquipmentUtility.AlreadyBondedToWeapon(t, p))
                throw new CommandError(option?.Label ?? "cannot equip " + t.ThingID);
            option.Chosen(true, null);
            return true;
        }

        [Command("drop", Access.Act, "order dropping the primary weapon or worn apparel {id, target?}; in fair play the game may ask for confirmation")]
        private static object? Drop(Args a)
        {
            var p = G.Pawn(a); string? target = a.Str("target");
            if (Bridge.Settings.fairPlay)
            {
                // Вкладка снаряжения разрешает снимать вещи и у пленных за пределами домашней карты.
                if (!p.Spawned || p.DeadOrDowned || p.InMentalState || p.CarriedBy != null ||
                    (p.Faction != Faction.OfPlayer && !p.IsPrisonerOfColony) ||
                    (!p.IsColonistPlayerControlled && p.Map.IsPlayerHome) ||
                    (p.IsPrisonerOfColony && (!p.Map.mapPawns.AnyFreeColonistSpawned || PrisonBreakUtility.IsPrisonBreaking(p) || p.CurJob?.exitMapOnArrival == true)))
                    throw new CommandError("fair-play mode: cannot control this pawn's gear");
                Thing item = p.equipment?.Primary is ThingWithComps weapon && (target == null || target == weapon.ThingID)
                    ? weapon : p.apparel?.WornApparel.FirstOrDefault(x => x.ThingID == target) ?? throw new CommandError("nothing to drop");
                if (p.kindDef.destroyGearOnDrop || (item is Apparel worn && p.apparel.IsLocked(worn)) ||
                    (p.IsQuestLodger() && !EquipmentUtility.QuestLodgerCanUnequip(item, p)))
                    throw new CommandError("fair-play mode: cannot drop " + item.ThingID);
                bool ordered = false;
                void Order() => ordered = p.jobs.TryTakeOrderedJob(JobMaker.MakeJob(item is Apparel ? JobDefOf.RemoveApparel : JobDefOf.DropEquipment, item), JobTag.Misc);
                if (ModsConfig.BiotechActive && MechanitorUtility.TryConfirmBandwidthLossFromDroppingThing(p, item, Order)) return item.ThingID;
                Order();
                return ordered ? item.ThingID : null;
            }
            if (p.equipment?.Primary is ThingWithComps w && (target == null || target == w.ThingID)) { p.equipment.TryDropEquipment(w, out var d, p.Position); return d?.ThingID; }
            var ap = p.apparel?.WornApparel.FirstOrDefault(x => x.ThingID == target) ?? throw new CommandError("nothing to drop");
            p.apparel.TryDrop(ap, out var dropped);
            return dropped?.ThingID;
        }

        [Command("designate", Access.Act, "designate an area {designator: e.g. Mine|PlantsCut|Deconstruct|Hunt|Haul, x,z, x2?,z2?}; without designator lists them")]
        private static object Designate(Args a)
        {
            // Fair play: only designators the architect menu shows (Designator_Build for locked buildings is hidden).
            var all = DefDatabase<DesignationCategoryDef>.AllDefs.SelectMany(d => d.AllResolvedDesignators).Where(d => !Bridge.Settings.fairPlay || d.Visible).ToList();
            string Names() => string.Join(" ", all.Select(d => d.GetType().Name.Replace("Designator_", "")).Distinct().ToArray());
            string want = a.Str("designator") ?? throw new CommandError("need designator; have: " + Names());
            var des = all.FirstOrDefault(d => d.GetType().Name.Equals("Designator_" + want, StringComparison.OrdinalIgnoreCase) || d.GetType().Name.Equals(want, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(d => d.GetType().Name.Has(want))
                ?? throw new CommandError("no designator " + want + "; have: " + Names());
            var c1 = G.Cell(a); var c2 = a.Has("x2") ? G.Cell(a, "x2", "z2") : c1;
            var rect = CellRect.FromLimits(c1, c2);
            var cells = rect.Cells.Where(c => des.CanDesignateCell(c).Accepted).ToList();
            if (cells.Count > 0) des.DesignateMultiCell(cells);
            return new { designator = des.GetType().Name, accepted = cells.Count, total = rect.Area };
        }

        [Command("build", Access.Act, "place a construction blueprint {def, x,z, rot=0..3, stuff?}")]
        internal static object Build(Args a)
        {
            var map = G.Map; var def = G.Def<ThingDef>(a.Str("def")); var c = G.Cell(a); var rot = new Rot4(a.Int("rot", 0));
            var stuff = a.Str("stuff") is string s ? G.Def<ThingDef>(s) : def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null;
            if (def.blueprintDef == null || !typeof(Blueprint_Build).IsAssignableFrom(def.blueprintDef.thingClass))
                throw new CommandError(def.defName + " has no construction blueprint");
            // Research, ideology and other unlocks are enforced by the build menu (Designator_Build.Visible), not by placement.
            if (Bridge.Settings.fairPlay && !new Designator_Build(def).Visible) throw new CommandError("fair-play mode: " + def.defName + " is not available to build yet (research or other unlock missing)");
            var report = GenConstruct.CanPlaceBlueprintAt(def, c, rot, map, false, null, null, stuff);
            if (!report.Accepted) throw new CommandError("cannot place: " + report.Reason);
            return GenConstruct.PlaceBlueprintForBuild(def, c, map, rot, Faction.OfPlayer, stuff)?.ThingID
                ?? throw new CommandError("placement did not return a blueprint; inspect the cell before retrying");
        }

        [Command("zone", Access.Act, "create zone {type: stockpile|growing|dumping, x,z,x2,z2, plant?}")]
        private static object Zone(Args a)
        {
            var map = G.Map; var c1 = G.Cell(a); var c2 = a.Has("x2") ? G.Cell(a, "x2", "z2") : c1;
            string type = a.Str("type") ?? "stockpile";
            if (type != "growing" && type != "dumping" && type != "stockpile")
                throw new CommandError("zone type must be stockpile, growing or dumping");
            ThingDef? plant = null;
            if (a.Str("plant") is string name)
            {
                if (type != "growing") throw new CommandError("plant requires a growing zone");
                plant = G.Def<ThingDef>(name);
                if (plant.category != ThingCategory.Plant || plant.plant == null) throw new CommandError(name + " is not a plant");
                if (Bridge.Settings.fairPlay && !Command_SetPlantToGrow.IsPlantAvailable(plant, map))
                    throw new CommandError("fair-play mode: " + name + " is not available on this map yet");
            }
            Designator? tool = !Bridge.Settings.fairPlay ? null : type switch
            {
                "growing" => new Designator_ZoneAdd_Growing(),
                "dumping" => new Designator_ZoneAddStockpile_Dumping(),
                _ => new Designator_ZoneAddStockpile_Resources()
            };
            var cells = CellRect.FromLimits(c1, c2).Cells.Where(c => map.zoneManager.ZoneAt(c) == null
                && (tool == null ? c.Standable(map) : tool.CanDesignateCell(c).Accepted)).ToList();
            if (cells.Count == 0) throw new CommandError("no free zoneable cells in that rectangle");
            var regions = ZoneRegions(cells);
            if (plant != null && Bridge.Settings.fairPlay)
            {
                // Проверке загрязнения нужны клетки. AddCell уже меняет карту, поэтому проверяем на незарегистрированной зоне.
                foreach (var region in regions)
                {
                    var preview = new Zone_Growing { zoneManager = map.zoneManager };
                    preview.Cells.AddRange(region);
                    if (!PlantUtility.CanSowOnGrower(plant, preview))
                        throw new CommandError("fair-play mode: " + plant.defName + " cannot be sown in this zone");
                }
            }
            var labels = new List<string>(regions.Count);
            foreach (var region in regions)
            {
                Verse.Zone zone = type == "growing" ? new Zone_Growing(map.zoneManager)
                    : new Zone_Stockpile(type == "dumping" ? StorageSettingsPreset.DumpingStockpile : StorageSettingsPreset.DefaultStockpile, map.zoneManager);
                map.zoneManager.RegisterZone(zone);
                foreach (var cell in region) zone.AddCell(cell);
                if (zone is Zone_Growing growing && plant != null) growing.SetPlantDefToGrow(plant);
                if (zone is Zone_Stockpile stockpile) stockpile.slotGroup.RemoveHaulDesignationOnStoredThings();
                labels.Add(zone.label);
            }
            return new { zone = labels[0], cells = cells.Count, zones = labels.Count > 1 ? labels : null };
        }

        private static List<List<IntVec3>> ZoneRegions(List<IntVec3> cells)
        {
            // Инструмент игры создаёт отдельную зону для каждого связного участка.
            var remaining = new HashSet<IntVec3>(cells);
            var regions = new List<List<IntVec3>>();
            foreach (var start in cells)
            {
                if (!remaining.Remove(start)) continue;
                var region = new List<IntVec3> { start };
                for (int i = 0; i < region.Count; i++)
                    foreach (var direction in GenAdj.CardinalDirections)
                    {
                        var next = region[i] + direction;
                        if (remaining.Remove(next)) region.Add(next);
                    }
                regions.Add(region);
            }
            return regions;
        }

        [Command("bills", Access.Act, "workbench or medical bills {id, op: list|add|remove|clear, recipe?, count?, index?, part?: body part index}; surgery may open a confirmation")]
        private static object Bills(Args a)
        {
            var bench = G.Thing(a.Need("id")) as IBillGiver ?? throw new CommandError("not a workbench");
            if (Bridge.Settings.fairPlay && (bench is Pawn patient ? !CanManageOperations(patient) : bench is Corpse || ((Thing)bench).Faction != Faction.OfPlayer))
                throw new CommandError("fair-play mode: cannot manage bills for this workbench or patient");
            var stack = bench.BillStack;
            bool Available(RecipeDef r) => r.AvailableNow && (bench is Pawn || !Bridge.Settings.fairPlay || r.AvailableOnNow((Thing)bench));
            switch (a.Str("op") ?? "list")
            {
                case "list": break;
                case "add":
                    if (Bridge.Settings.fairPlay && stack.Count >= 15) throw new CommandError("fair-play mode: bill limit reached");
                    var recipe = G.Def<RecipeDef>(a.Str("recipe"));
                    if (!((Thing)bench).def.AllRecipes.Contains(recipe)) throw new CommandError(recipe.defName + " is not made at this workbench; see recipes");
                    if (Bridge.Settings.fairPlay && !Available(recipe)) throw new CommandError("fair-play mode: " + recipe.defName + " is not available here yet");
                    if (bench is Pawn pawn)
                    {
                        OrderSurgery(pawn, recipe, a);
                        break;
                    }
                    int count = a.Int("count", 1);
                    if (count < 1) throw new CommandError("count must be positive");
                    var bill = recipe.MakeNewBill();
                    if (bill is Bill_Production bp && a.Has("count")) { bp.repeatMode = BillRepeatModeDefOf.RepeatCount; bp.repeatCount = count; }
                    stack.AddBill(bill); break;
                case "remove":
                    int index = a.Int("index", 0);
                    if (index < 0 || index >= stack.Count) throw new CommandError("no bill at that index");
                    stack.Delete(stack.Bills[index]); break;
                case "clear":
                    foreach (var existing in stack.Bills.ToList()) stack.Delete(existing);
                    break;
                default: throw new CommandError("op must be list, add, remove or clear");
            }
            return new { bills = stack.Bills.Select(b => b.LabelCap.ToString()).ToList(), recipes = ((Thing)bench).def.AllRecipes.Where(Available).Select(r => r.defName).ToList() };
        }

        private static bool CanManageOperations(Pawn pawn)
        {
            // Условия открытия вкладки операций из ITab_Pawn_Health.ShouldAllowOperations.
            if (pawn.Dead || (pawn.IsMutant && !pawn.mutant.Def.entitledToMedicalCare)) return false;
            if (!pawn.def.AllRecipes.Any(r => r.AvailableNow && r.AvailableOnNow(pawn))) return false;
            if (pawn.Faction == Faction.OfPlayer || pawn.IsPrisonerOfColony ||
                (pawn.HostFaction == Faction.OfPlayer && !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving))) return true;
            if (pawn.RaceProps.IsFlesh && pawn.Faction?.HostileTo(Faction.OfPlayer) == true) return false;
            return !pawn.RaceProps.Humanlike && pawn.Downed;
        }

        private static void OrderSurgery(Pawn pawn, RecipeDef recipe, Args a)
        {
            if (pawn.Dead || pawn.MapHeld == null) throw new CommandError("patient unavailable");
            var report = recipe.Worker.AvailableReport(pawn);
            if (!report.Accepted) throw new CommandError(report.Reason ?? "operation unavailable");
            BodyPartRecord? part = null;
            if (recipe.targetsBodyPart)
            {
                var parts = recipe.Worker.GetPartsToApplyOn(pawn, recipe).Where(p => recipe.AvailableOnNow(pawn, p)).ToList();
                if (parts.Count == 0) throw new CommandError("no eligible body part");
                if (!a.Has("part") && parts.Count == 1) part = parts[0];
                else if (int.TryParse(a.Str("part"), out int index)) part = parts.FirstOrDefault(p => p.Index == index);
                if (part == null) throw new CommandError("choose part=<index> from " +
                    string.Join(", ", parts.Select(p => recipe.hideBodyPartNames ? p.Index.ToString() : p.Index + " " + p.Label)));
            }
            else if (a.Has("part") || (recipe.addsHediff != null && pawn.health.hediffSet.HasHediff(recipe.addsHediff)))
                throw new CommandError("operation not applicable");
            // MakeNewBill создаёт производственное задание. Действие вкладки здоровья создаёт Bill_Medical
            // и при необходимости запрашивает подтверждение или выбор ксенозародыша.
            var makeOption = typeof(HealthCardUtility).GetMethod("GenerateSurgeryOption", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(Pawn), typeof(Thing), typeof(RecipeDef), typeof(IEnumerable<ThingDef>), typeof(AcceptanceReport), typeof(int), typeof(BodyPartRecord) }, null);
            var missing = recipe.PotentiallyMissingIngredients(null, pawn.MapHeld).ToList();
            if (missing.Count != 0) throw new CommandError("missing medical ingredients");
            var option = makeOption?.Invoke(null, new object?[] { pawn, pawn, recipe, missing, report, 0, part }) as FloatMenuOption;
            if (option == null || option.Disabled) throw new CommandError(option?.Label ?? "surgery option unavailable");
            option.Chosen(false, null);
        }

        [Command("work", Access.Act, "work priorities {id, work?, priority 0..4?}; 1,2,4 switch on manual priorities")]
        private static object Work(Args a)
        {
            var p = G.OwnPawn(a);
            if (p.workSettings == null) throw new CommandError("pawn has no work settings");
            bool manualEnabled = false;
            if (a.Has("work"))
            {
                var work = G.Def<WorkTypeDef>(a.Str("work"));
                int priority = Args.Clamp(a.Int("priority", 3), 0, 4);
                // The work tab cannot enable a work type the pawn is incapable of; SetPriority would log an error.
                if (priority != 0 && p.WorkTypeIsDisabled(work)) throw new CommandError(p.LabelShort + " is incapable of " + work.defName + " (disabled by traits, backstory or health)");
                if (priority != 0 && priority != 3 && !Find.PlaySettings.useWorkPriorities) { Find.PlaySettings.useWorkPriorities = true; manualEnabled = true; }
                if (!p.workSettings.EverWork) p.workSettings.EnableAndInitialize();
                p.workSettings.SetPriority(work, priority);
            }
            return new { manual = Find.PlaySettings.useWorkPriorities, manualEnabled = manualEnabled ? true : (bool?)null, priorities = DefDatabase<WorkTypeDef>.AllDefs.ToDictionary(w => w.defName, w => p.WorkTypeIsDisabled(w) ? -1 : p.workSettings.GetPriority(w)) };
        }

        [Command("schedule", Access.Act, "timetable {id, hour?, assignment: Anything|Work|Joy|Sleep|Meditate}")]
        private static object Schedule(Args a)
        {
            var p = G.OwnPawn(a);
            if (p.timetable == null) throw new CommandError("pawn has no schedule");
            if (a.Has("hour"))
            {
                int hour = a.Int("hour", 0);
                if (hour < 0 || hour >= 24) throw new CommandError("hour must be 0..23");
                p.timetable.SetAssignment(hour, G.Def<TimeAssignmentDef>(a.Str("assignment") ?? "Anything"));
            }
            return string.Join(" ", Enumerable.Range(0, 24).Select(h => p.timetable.GetAssignment(h).defName.Substring(0, 2)).ToArray());
        }

        [Command("research-set", Access.Act, "set current research project {def}")]
        private static object ResearchSet(Args a)
        {
            var project = G.Def<ResearchProjectDef>(a.Str("def"));
            // The research tab only offers projects whose prerequisites are done; SetCurrentProject does not check.
            if (project.IsFinished) throw new CommandError(project.defName + " is already finished");
            if (!project.CanStartNow) throw new CommandError(project.defName + " cannot be started yet (prerequisites or research bench missing)");
            Find.ResearchManager.SetCurrentProject(project);
            return Find.ResearchManager.GetProject()?.defName ?? "none";
        }

        // Choose обращается к частям всех вариантов, в том числе отклонённых.
        internal static bool RequiresManualChoice(List<QuestPart_Choice> groups) =>
            groups.Count > 1 || groups.Any(g => g.choices == null ||
                g.choices.Any(c => c?.questParts == null || c.questParts.Contains(null)));

        internal static IReadOnlyList<Reward> VisibleRewards(QuestPart_Choice.Choice choice)
        {
            if (choice.rewards == null) return Array.Empty<Reward>();
            var visible = new List<Reward>();
            foreach (var reward in choice.rewards)
            {
                if (reward == null || reward is Reward_RelicInfo { relic: null }) return Array.Empty<Reward>();
                try
                {
                    // Как в DoRewards, проверяем весь стек. Ошибка возможна и после первого MoveNext.
                    if (reward.StackElements.Count() > 0) visible.Add(reward);
                }
                catch (Exception)
                {
                    // Нельзя разрешать необратимый Choose для частично прочитанного варианта.
                    return Array.Empty<Reward>();
                }
            }
            return visible;
        }

        internal static bool RequiresAccepter(Quest quest, QuestPart_Choice group, QuestPart_Choice.Choice chosen)
        {
            // Как в окне заданий, исключаем лишь части, принадлежащие только отклонённым наградам.
            var discarded = new HashSet<QuestPart>(group.choices.Where(c => c != chosen).SelectMany(c => c.questParts));
            discarded.ExceptWith(chosen.questParts);
            return quest.PartsListForReading.Any(part => !discarded.Contains(part) && part.RequiresAccepter);
        }

        [Command("quest-accept", Access.Act, "accept quest {id, choice?: zero-based reward index from quests, required for multiple options, pawn?: accepter ThingID}")]
        private static object QuestAccept(Args a)
        {
            if (!int.TryParse(a.Need("id"), out int id)) throw new CommandError("quest id must be an integer");
            var q = Find.QuestManager.QuestsListForReading.FirstOrDefault(x => x.id == id && !x.hidden && !x.hiddenInUI) ?? throw new CommandError("no quest");
            if (q.State != QuestState.NotYetAccepted) throw new CommandError("quest is " + q.State);
            var can = QuestUtility.CanAcceptQuest(q);
            if (!can.Accepted) throw new CommandError("cannot accept: " + (can.Reason ?? "requirements not met"));
            var groups = q.PartsListForReading.OfType<QuestPart_Choice>().Take(2).ToList();
            if (RequiresManualChoice(groups)) throw new CommandError("multiple or incomplete reward groups; accept this quest in the game");
            var group = groups.FirstOrDefault();
            QuestPart_Choice.Choice? chosen = null;
            if (group != null)
            {
                if (!a.Has("choice") && group.choices.Count > 1)
                    throw new CommandError("choose a reward with choice=<index>; see quests");
                if (!int.TryParse(a.Str("choice") ?? "0", out int index)) throw new CommandError("choice must be a zero-based integer");
                chosen = group.choices.ElementAtOrDefault(index);
                if (chosen == null || VisibleRewards(chosen).Count == 0)
                    throw new CommandError("no such reward choice; see quests");
            }
            else if (a.Has("choice")) throw new CommandError("this quest has no reward choices");
            Pawn? accepter = null;
            if (group == null ? q.RequiresAccepter : RequiresAccepter(q, group, chosen!))
            {
                var candidates = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists_NoSuspended;
                string? want = a.Str("pawn");
                accepter = candidates.FirstOrDefault(p => (want == null || p.ThingID == want) && QuestUtility.CanPawnAcceptQuest(p, q));
                if (accepter == null) throw new CommandError("no colonist can accept this quest" + (want != null ? " (that pawn is not eligible)" : ""));
            }
            // Choose удаляет остальные награды из задания. Все проверки должны завершиться до этого вызова.
            group?.Choose(chosen!);
            q.Accept(accepter);
            return q.State.ToString();
        }

        private static readonly HashSet<string> savesInFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        [Command("save", Access.Act, "save game as a NEW file {name}; never overwrites")]
        private static object Save(Args a)
        {
            if (!G.Playing) throw new CommandError("no game to save");
            string name = a.Need("name").Trim();
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new CommandError("bad file name");
            // Folder mods (RimSaves) prefix the physical name with "<folder>#§#"; match by suffix too.
            FileInfo? Match(DateTime after) => GenFilePaths.AllSavedGameFiles.FirstOrDefault(f => (Path.GetFileNameWithoutExtension(f.Name) == name || f.Name.EndsWith("#§#" + name + ".rws", StringComparison.Ordinal)) && f.LastWriteTimeUtc >= after);
            if (Match(DateTime.MinValue) is FileInfo existing) throw new CommandError("save exists (" + existing.Name + "); the bridge never overwrites");
            // Two saves with one name in flight would both pass the existence check and the second would overwrite.
            if (!savesInFlight.Add(name)) throw new CommandError("a save named '" + name + "' is already in progress");
            var started = DateTime.UtcNow.AddSeconds(-1);
            LongEventHandler.QueueLongEvent(() => GameDataSaveLoader.SaveGame(name), "SavingLongEvent", false, null);
            return new Pending(() =>
            {
                if (LongEventHandler.AnyEventNowOrWaiting || !(Match(started) is FileInfo f)) return null;
                savesInFlight.Remove(name);
                return new { saved = Bridge.LastSave = Path.GetFileNameWithoutExtension(f.Name) };
            }, a.Timeout, () => { savesInFlight.Remove(name); return new CommandError("save not confirmed within timeout"); });
        }

        [Command("load", Access.Act, "load a save {name, currentMods?=false}; reports mod mismatch instead of silently waiting")]
        private static object Load(Args a)
        {
            string name = a.Need("name");
            // Only saves the load menu lists: a path ("../x", absolute) could load any .rws on disk.
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !GenFilePaths.AllSavedGameFiles.Any(f => Path.GetFileNameWithoutExtension(f.Name) == name))
                throw new CommandError("no save '" + name + "'; see saves");
            var before = Current.Game;
            var previousWindows = Find.WindowStack.Windows.ToList();
            GameDataSaveLoader.CheckVersionAndLoadGame(name);
            var mismatch = Find.WindowStack.Windows.OfType<Dialog_ModMismatch>().FirstOrDefault(w => !previousWindows.Contains(w));
            if (mismatch != null && a.Bool("currentMods", false)) mismatch.OnAcceptKeyPressed();
            // Done only when a different Game is fully playing; the old one still reports Playing for a frame.
            return new Pending(() =>
            {
                if (mismatch != null && Find.WindowStack.Windows.Contains(mismatch))
                    return new { loading = name, done = false, blocked = "mod-mismatch", windows = Observe.Windows(a) };
                return Current.Game != null && !ReferenceEquals(Current.Game, before) && G.Playing && !LongEventHandler.AnyEventNowOrWaiting
                    ? (object)new { loaded = Bridge.LastSave = name, tick = Find.TickManager.TicksGame } : null;
            },
                a.Timeout, () => new { loading = name, done = false, windows = Observe.Windows(a) })
            {
                ObserveAfterReply = () => Current.Game != null && !ReferenceEquals(Current.Game, before) && G.Playing && !LongEventHandler.AnyEventNowOrWaiting
                    ? "completed" : mismatch != null && Find.WindowStack.Windows.Contains(mismatch) ? null
                    : !LongEventHandler.AnyEventNowOrWaiting ? "cancelled" : null
            };
        }

        [Command("main-menu", Access.Act, "quit to main menu without saving {confirm:true}")]
        private static object MainMenu(Args a)
        {
            if (!a.Bool("confirm", false)) throw new CommandError("pass confirm=true; leaves the colony without saving");
            GenScene.GoToMainMenu(); return "ok";
        }

        [Command("quit", Access.Act, "quit RimWorld without saving {confirm:true}")]
        private static object Quit(Args a)
        {
            if (!a.Bool("confirm", false)) throw new CommandError("pass confirm=true; quits RimWorld without saving");
            LongEventHandler.ExecuteWhenFinished(Root.Shutdown);
            return "quitting";
        }
    }
}
