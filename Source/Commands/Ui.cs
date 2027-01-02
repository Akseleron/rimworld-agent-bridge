using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;

namespace AgentBridge
{
    /// <summary>Everything a player does with the mouse: gizmos, targeting, float menus, dialogs, windows, letters.</summary>
    internal static class Ui
    {
        private static readonly FieldInfo FloatMenuOptions = typeof(FloatMenu).GetField("options", BindingFlags.NonPublic | BindingFlags.Instance)!;
        private static readonly FieldInfo NodeField = typeof(Dialog_NodeTree).GetField("curNode", BindingFlags.NonPublic | BindingFlags.Instance)!;
        private static readonly FieldInfo DiaText = typeof(DiaOption).GetField("text", BindingFlags.NonPublic | BindingFlags.Instance)!;
        private static readonly MethodInfo DiaActivate = typeof(DiaOption).GetMethod("Activate", BindingFlags.NonPublic | BindingFlags.Instance)!;
        private static readonly FieldInfo TargeterAction = typeof(Targeter).GetField("action", BindingFlags.NonPublic | BindingFlags.Instance)!;

        internal static List<FloatMenuOption> FloatOptions(FloatMenu menu) => (List<FloatMenuOption>)FloatMenuOptions.GetValue(menu);
        internal static DiaNode? NodeOf(Dialog_NodeTree d) => (DiaNode?)NodeField.GetValue(d);
        internal static List<string> NodeOptions(Dialog_NodeTree d) => NodeOf(d)?.options.Select(o => (string)DiaText.GetValue(o)).ToList() ?? new List<string>();

        internal sealed record GizmoEntry(Gizmo? Command, string Key, string Label, string? Disabled);

        internal static List<GizmoEntry> GizmosOf(ISelectable s)
        {
            // Hospitality и другие моды читают выбранные объекты при перечислении команд.
            var selected = s is Thing ? Find.Selector.SelectedObjects : null;
            List<object>? original = null;
            var entries = new List<GizmoEntry>();
            if (selected != null && !selected.Contains(s))
            {
                original = new List<object>(selected);
                selected.Clear();
                selected.Add(s);
            }
            void Unavailable(Exception error)
            {
                var provider = error.TargetSite?.DeclaringType?.Assembly.GetName().Name ?? s.GetType().Name;
                entries.Add(new GizmoEntry(null, "unavailable:" + entries.Count, provider,
                    "gizmo unavailable (" + error.GetType().Name + ")"));
            }
            try
            {
                foreach (var g in s.GetGizmos())
                {
                    if (g == null) continue;
                    try
                    {
                        if (!g.Visible) continue;
                        var label = GizmoLabel(g) ?? "";
                        if (G.DevOnly(label)) continue;
                        entries.Add(new GizmoEntry(g, GizmoKey(g), label, g.Disabled ? g.disabledReason ?? "disabled" : null));
                    }
                    catch (Exception e) when (IsGizmoFailure(e)) { Unavailable(e); }
                }
            }
            // После сбоя MoveNext продолжать обход нельзя. Уже выданные команды сохраняют индексы.
            catch (Exception e) when (IsGizmoFailure(e)) { Unavailable(e); }
            finally
            {
                if (original != null) { selected!.Clear(); selected.AddRange(original); }
            }
            return entries;
        }

        private static bool IsGizmoFailure(Exception error) =>
            error is NullReferenceException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or MissingMemberException;

        internal static string GizmoLabel(Gizmo g)
        {
            if (g is Command_VerbTarget cv && string.IsNullOrEmpty(cv.LabelCap)) return cv.verb?.EquipmentSource?.LabelCap ?? cv.verb?.verbProps.label ?? "VerbTarget";
            if (g is Command c) return !string.IsNullOrEmpty(c.LabelCap) ? c.LabelCap : c.defaultLabel ?? c.GetType().Name;
            return g.GetType().Name;
        }

        /// <summary>Language-independent id: ability/verb def, hotkey def, or type + icon name.</summary>
        internal static string GizmoKey(Gizmo g)
        {
            switch (g)
            {
                case Command_Ability ca: return "ability:" + ca.Ability.def.defName;
                case Command_VerbTarget cv: return "verb:" + (cv.verb?.EquipmentSource?.def.defName ?? cv.verb?.GetType().Name);
                case Command c when c.hotKey != null: return "key:" + c.hotKey.defName;
                case Command c when c.icon != null && !string.IsNullOrEmpty(c.icon.name): return g.GetType().Name + ":" + c.icon.name;
                default: return g.GetType().Name;
            }
        }

        /// <summary>x,z or target=<ThingID> (the target's current cell — traders and animals keep moving).</summary>
        internal static IntVec3 MenuCell(Args a)
        {
            if (!a.Has("target")) return G.Cell(a);
            var target = G.Thing(a.Need("target"));
            if (!target.Spawned || target.Map != G.Map) throw new CommandError("menu target must be on the current map");
            return target.Position;
        }

        internal static List<FloatMenuOption> MenuOptions(Args a)
        {
            var map = G.Map;
            var pawns = G.OwnPawns(a, "pawns");
            var c = MenuCell(a);
            // При исключении внутри GetProviderOptions игра не сбрасывает оба поля.
            var previous = FloatMenuMakerMap.currentProvider;
            var previousPawn = FloatMenuMakerMap.makingFor;
            try
            {
                if (pawns.Any(p => p.Dead || !p.Spawned || p.Map != map) || !pawns.Any(p => p.CanTakeOrder))
                    throw new CommandError("menu_invalid_selection " + "AB_MenuUnavailable".Translate());
                var options = G.AtCell(c, () => FloatMenuMakerMap.GetOptions(pawns, c.ToVector3Shifted(), out _));
                if (options == null || options.Any(o => o == null))
                    throw new CommandError("menu_unavailable " + "AB_MenuUnavailable".Translate());
                return options.Where(o => !G.DevOnly(o.Label)).ToList();
            }
            catch (NullReferenceException)
            {
                throw new CommandError("menu_unavailable " + "AB_MenuUnavailable".Translate());
            }
            finally
            {
                FloatMenuMakerMap.currentProvider = previous;
                FloatMenuMakerMap.makingFor = previousPawn;
            }
        }

        [Command("select", Access.Act, "select things {ids:[...]} (empty clears)")]
        private static object Select(Args a)
        {
            var map = G.Map;
            Find.Selector.ClearSelection();
            foreach (var id in a.Strings("ids")) Find.Selector.Select(G.Thing(id), false, false);
            return Find.Selector.SelectedObjects.OfType<Thing>().Select(t => t.ThingID).ToList();
        }

        [Command("camera", Access.Act, "jump camera {x,z | id}")]
        private static object Camera(Args a)
        {
            if (a.Has("id")) CameraJumper.TryJump(G.Thing(a.Need("id"))); else Find.CameraDriver.JumpToCurrentMapLoc(G.Cell(a));
            return "ok";
        }

        [Command("gizmo", Access.Act, "press a gizmo {id, key|label|index, target?|x,z?}; if it starts targeting, pass the target or call 'target'")]
        private static object Gizmo(Args a)
        {
            var t = G.Selectable(a.Need("id"));
            var list = GizmosOf(t);
            GizmoEntry? entry;
            if (a.Has("index")) entry = list.ElementAtOrDefault(a.Int("index", -1));
            else if (a.Str("key") is string key) entry = list.FirstOrDefault(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            else
            {
                string label = a.Str("label") ?? throw new CommandError("need key, label or index; see gizmos");
                entry = list.FirstOrDefault(x => x.Label.Equals(label, StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault(x => x.Label.Has(label));
            }
            if (entry == null) throw new CommandError("no such gizmo; have: " + string.Join(" | ", list.Select(x => x.Key)));
            if (entry.Disabled != null || entry.Command == null) throw new CommandError("gizmo disabled: " + entry.Disabled);
            var g = entry.Command;
            if (t is Thing th && !Find.Selector.IsSelected(th)) { Find.Selector.ClearSelection(); Find.Selector.Select(th, false, false); }
            if (t is RimWorld.Planet.WorldObject wo) { Find.WorldSelector.ClearSelection(); Find.WorldSelector.Select(wo, false); }
            g.ProcessInput(new Event());
            if (Find.Targeter.IsTargeting && (a.Has("target") || a.Has("x"))) return new { gizmo = entry.Key, target = Target(a) };
            return new { gizmo = entry.Key, targeting = Find.Targeter.IsTargeting ? true : (bool?)null, worldTargeting = Find.WorldTargeter.IsTargeting ? true : (bool?)null, windows = Find.WindowStack.Windows.Where(w => !(w is ImmediateWindow)).Select(w => w.GetType().Name).ToList() };
        }

        [Command("target", Access.Act, "complete active targeting {target:id | x,z}")]
        private static object Target(Args a)
        {
            var targeter = Find.Targeter;
            if (!targeter.IsTargeting) throw new CommandError("not targeting; press a targeting gizmo first");
            var target = G.Target(a);
            var action = (Action<LocalTargetInfo>?)TargeterAction.GetValue(targeter);
            try
            {
                G.AtCell(target.Cell, () =>
                {
                    if (targeter.targetingSource is ITargetingSource source)
                    {
                        if (!source.CanHitTarget(target) || !source.ValidateTarget(target, false)) throw new CommandError("invalid target for this ability/verb");
                        if (source.CasterIsPawn)
                        {
                            if (source.Caster is not Pawn pawn || pawn.jobs == null || pawn.MapHeld != G.Map)
                                throw new CommandError("targeting pawn is unavailable");
                            source.OrderForceTarget(target);
                        }
                        else if (source.Caster is Building_Turret turret && turret.Map == G.Map)
                            turret.OrderAttack(target);
                        else throw new CommandError("unsupported targeting source");
                    }
                    else if (action != null)
                    {
                        // What Targeter does before calling its action: target parameters, the optional validator, fog.
                        if (Bridge.Settings.fairPlay)
                        {
                            var parms = typeof(Targeter).GetField("targetParams", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(targeter) as TargetingParameters;
                            var validator = typeof(Targeter).GetField("targetValidator", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(targeter) as Func<LocalTargetInfo, bool>;
                            if (target.Cell.Fogged(G.Map) || (target.HasThing && !G.Seen(target.Thing)) || (parms != null && !parms.CanTarget(target.ToTargetInfo(G.Map))) || (validator != null && !validator(target)))
                                throw new CommandError("invalid target");
                        }
                        action(target);
                    }
                    else throw new CommandError("targeter has no action");
                    return 0;
                });
            }
            finally { targeter.StopTargeting(); }
            return new { target = Plain.Of(target) };
        }

        [Command("menu-choose", Access.Act, "choose a right-click option {pawns, x,z | target:id, label|index}")]
        private static object MenuChoose(Args a)
        {
            var options = MenuOptions(a);
            FloatMenuOption? option = a.Has("index") ? options.ElementAtOrDefault(a.Int("index", -1)) : options.FirstOrDefault(o => o.Label.Has(a.Need("label")));
            if (option == null) throw new CommandError("no option; have: " + string.Join(" | ", options.Select(o => o.Label).ToArray()));
            if (option.Disabled) throw new CommandError("option disabled: " + option.Label);
            G.AtCell(MenuCell(a), () => { option.Chosen(true, null); return 0; });
            return new { chosen = option.Label };
        }

        [Command("window", Access.Act, "act on a window {index?=top, button: A|B|C|accept|cancel|close|option|load-current, expectedType?, option?|label?}")]
        private static object Window(Args a)
        {
            var windows = Find.WindowStack.Windows.Where(w => !(w is ImmediateWindow)).ToList();
            var all = Find.WindowStack.Windows;
            var w = a.Has("index") ? all.ElementAtOrDefault(a.Int("index", -1)) : windows.LastOrDefault();
            if (w == null) throw new CommandError("no window");
            if (Bridge.Settings.fairPlay && w.IsDebug) throw new CommandError("fair-play mode: developer windows are off limits");
            string expectedType = a.Str("expectedType");
            if (expectedType != null && w.GetType().Name != expectedType && w.GetType().FullName != expectedType)
                throw new CommandError("window type changed: expected " + expectedType + ", found " + w.GetType().Name + "; see windows");
            string button = a.Str("button") ?? (a.Has("option") || a.Has("label") ? "option" : "close");
            if (!new[] { "A", "B", "C", "accept", "cancel", "close", "option", "load-current" }.Contains(button))
                throw new CommandError("unknown window button '" + button + "'; use A|B|C|accept|cancel|close|option|load-current");
            if (button == "load-current")
            {
                if (!(w is Dialog_ModMismatch mismatch)) throw new CommandError("load-current requires Dialog_ModMismatch");
                mismatch.OnAcceptKeyPressed();
                return new { window = w.GetType().Name, button };
            }
            if (button == "option")
            {
                if (w is Dialog_NodeTree tree) return ChooseDialog(tree, a, "option");
                if (!(w is FloatMenu fm)) throw new CommandError("window has no options");
                var opts = FloatOptions(fm).Where(o => !G.DevOnly(o.Label)).ToList();
                var o = a.Has("label") ? opts.FirstOrDefault(x => x.Label.Has(a.Need("label"))) : opts.ElementAtOrDefault(a.Int("option", -1));
                if (o == null) throw new CommandError("no option; have: " + string.Join(" | ", opts.Select(x => x.Label).ToArray()));
                if (o.Disabled) throw new CommandError("disabled option: " + o.Label);
                o.Chosen(false, fm); fm.Close(false);
                return new { chosen = o.Label };
            }
            if (button == "A" || button == "B" || button == "C")
            {
                if (w is not Dialog_MessageBox m || button == "B" && m.buttonBText == null || button == "C" && m.buttonCText == null)
                    throw new CommandError("this window has no button " + button);
                if (button == "A" && m.interactionDelay > 0 &&
                    typeof(Dialog_MessageBox).GetProperty("InteractionDelayExpired", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(m) is not true)
                    throw new CommandError("button A is not available yet");
                var act = button == "A" ? m.buttonAAction : button == "B" ? m.buttonBAction : m.buttonCAction;
                act?.Invoke();
                if (button != "C" || m.buttonCClose) m.Close(false);
                return new { pressed = button };
            }
            if (button == "accept") w.OnAcceptKeyPressed();
            else if (button == "cancel") w.OnCancelKeyPressed();
            else w.Close(false);
            return new { window = w.GetType().Name, button };
        }

        [Command("dialog", Access.Act, "event/quest dialog (Dialog_NodeTree): no args shows text+options; {index|label} chooses")]
        private static object Dialog(Args a)
        {
            var w = Find.WindowStack.Windows.LastOrDefault(x => x is Dialog_NodeTree) as Dialog_NodeTree ?? throw new CommandError("no event dialog open");
            return ChooseDialog(w, a, a.Has("index") ? "index" : "option");
        }

        private static object ChooseDialog(Dialog_NodeTree w, Args a, string key)
        {
            var node = NodeOf(w) ?? throw new CommandError("dialog has no active node");
            var labels = NodeOptions(w);
            if (!a.Has(key) && !a.Has("label")) return new { text = node.text.ToString(), options = labels };
            int idx = a.Has("label") ? labels.FindIndex(l => l.Has(a.Need("label"))) : a.Int(key, -1);
            var option = node.options.ElementAtOrDefault(idx) ?? throw new CommandError("no option; have: " + string.Join(" | ", labels.ToArray()));
            if (option.disabled) throw new CommandError("disabled: " + option.disabledReason);
            DiaActivate.Invoke(option, null);
            var next = Find.WindowStack.Windows.Contains(w) ? w : Find.WindowStack.Windows.OfType<Dialog_NodeTree>().LastOrDefault();
            return new { chosen = labels[idx], next = next == null ? null : NodeOf(next)?.text.ToString() };
        }

        [Command("letter", Access.Act, "open or dismiss a letter {index=last, action: open|dismiss}")]
        private static object Letter(Args a)
        {
            var letters = Find.LetterStack.LettersListForReading;
            var l = letters.ElementAtOrDefault(a.Int("index", letters.Count - 1)) ?? throw new CommandError("no letter");
            if (a.Str("action") == "dismiss") Find.LetterStack.RemoveLetter(l); else l.OpenLetter();
            return new { letter = l.Label.ToString() };
        }
    }
}
