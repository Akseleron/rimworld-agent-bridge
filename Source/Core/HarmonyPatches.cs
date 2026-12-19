using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AgentBridge
{
    /// <summary>The only type that references Harmony. Patches are applied by code (no [HarmonyPatch] attributes),
    /// so the rest of the assembly loads even when 0Harmony is absent. Each patch is independent: a method
    /// renamed by a game update disables one feature, not the bridge.</summary>
    internal static class HarmonyPatches
    {
        internal static void Apply()
        {
            var h = new Harmony("akseleron.agentbridge");
            bool Patch(Type type, string method, Type[]? args, string? prefix = null, string? postfix = null)
            {
                try
                {
                    var original = args == null ? AccessTools.Method(type, method) : AccessTools.Method(type, method, args);
                    if (original == null) { Log.Warning("[AgentBridge] patch target missing: " + type.Name + "." + method); return false; }
                    h.Patch(original,
                        prefix: prefix == null ? null : new HarmonyMethod(typeof(Hooks), prefix),
                        postfix: postfix == null ? null : new HarmonyMethod(typeof(Hooks), postfix));
                    return true;
                }
                catch (Exception e) { Log.Warning("[AgentBridge] patch " + type.Name + "." + method + " failed: " + e.Message); return false; }
            }
            Patch(typeof(Root), nameof(Root.Update), null, postfix: nameof(Hooks.Pump));
            // Overrides call base first and then draw everything else, so patch the overrides to draw on top.
            Patch(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI), null, postfix: nameof(Hooks.Overlay));
            Patch(typeof(UIRoot_Entry), nameof(UIRoot_Entry.UIRootOnGUI), null, postfix: nameof(Hooks.Overlay));
            Patch(typeof(UI), nameof(UI.MouseCell), null, prefix: nameof(Hooks.MouseCell));
            Patch(typeof(UI), nameof(UI.MouseMapPosition), null, prefix: nameof(Hooks.MouseMapPosition));
            Patch(typeof(LogMessageQueue), nameof(LogMessageQueue.Enqueue), new[] { typeof(LogMessage) }, postfix: nameof(Hooks.LogMessage));
            Patch(typeof(Messages), nameof(Messages.Message), new[] { typeof(Message), typeof(bool) }, postfix: nameof(Hooks.Message));
            Hooks.LetterHook = Patch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) }, postfix: nameof(Hooks.Letter));
            Patch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute), null, postfix: nameof(Hooks.Incident));
            Patch(typeof(Pawn), nameof(Pawn.Kill), null, prefix: nameof(Hooks.BeforeDeath), postfix: nameof(Hooks.Death));
            Hooks.TickHook = Patch(typeof(TickManager), nameof(TickManager.DoSingleTick), null, postfix: nameof(Hooks.TickStop));
        }

        internal static object Overlap(string? filter, int limit)
        {
            var mods = LoadedModManager.RunningModsListForReading.SelectMany(mod =>
                mod.assemblies.loadedAssemblies.Select(asm => (asm, mod.PackageId))).ToLookup(p => p.asm, p => p.PackageId);
            var result = new System.Collections.Generic.List<object>();
            foreach (var m in Harmony.GetAllPatchedMethods())
            {
                string method = m.DeclaringType?.FullName + ":" + m.Name;
                if (!string.IsNullOrEmpty(filter) && !method.Has(filter)) continue;
                var info = Harmony.GetPatchInfo(m);
                if (info == null || info.Owners.Distinct().Count() < 2) continue;
                if (result.Count == limit) return new { truncated = true, methods = result };
                object Detail(Patch p, string kind) => new { kind, p.owner, p.priority,
                    patch = p.PatchMethod.DeclaringType?.FullName + ":" + p.PatchMethod.Name,
                    assembly = p.PatchMethod.Module.Assembly.GetName().Name,
                    packages = mods[p.PatchMethod.Module.Assembly].Distinct().ToArray() };
                var patches = info.Prefixes.Select(p => Detail(p, "prefix"))
                    .Concat(info.Postfixes.Select(p => Detail(p, "postfix")))
                    .Concat(info.Transpilers.Select(p => Detail(p, "transpiler")))
                    .Concat(info.Finalizers.Select(p => Detail(p, "finalizer"))).ToArray();
                result.Add(new { method, signature = m.ToString(), patches });
            }
            return new { truncated = false, methods = result };
        }

        internal static object PatchInfo(string? owner, string? spec)
        {
            if (spec != null)
            {
                int colon = spec.LastIndexOf(':');
                var type = AccessTools.TypeByName(spec.Substring(0, colon)) ?? throw new CommandError("no type");
                return AccessTools.GetDeclaredMethods(type).Where(m => m.Name == spec.Substring(colon + 1)).Select(m => Harmony.GetPatchInfo(m) is Patches info ? new
                {
                    method = m.ToString(),
                    prefixes = info.Prefixes.Select(p => p.owner + " " + p.PatchMethod.DeclaringType?.FullName).ToList(),
                    postfixes = info.Postfixes.Select(p => p.owner + " " + p.PatchMethod.DeclaringType?.FullName).ToList(),
                    transpilers = info.Transpilers.Select(p => p.owner + " " + p.PatchMethod.DeclaringType?.FullName).ToList(),
                    finalizers = info.Finalizers.Select(p => p.owner + " " + p.PatchMethod.DeclaringType?.FullName).ToList(),
                } : null).Where(x => x != null).ToList();
            }
            return Harmony.GetAllPatchedMethods().Select(m => new { m, info = Harmony.GetPatchInfo(m) })
                .Where(x => owner == null || x.info.Owners.Contains(owner))
                .Select(x => new { method = x.m.DeclaringType?.FullName + ":" + x.m.Name, owners = x.info.Owners.ToList() }).ToList();
        }
    }

    /// <summary>Hook bodies; free of Harmony types so they are safe to reference from anywhere.</summary>
    internal static class Hooks
    {
        internal static IntVec3? MouseOverride;
        internal static bool LetterHook, TickHook;
        internal static TickManager? TickOwner;
        internal static int TickTarget = -1;
        internal static long LetterAfter = -1;
        internal static bool LetterReceived => LetterAfter >= 0 && Feed.LastLetter > LetterAfter;

        internal static void Pump() { try { Bridge.Pump(); } catch (Exception e) { Log.ErrorOnce("[AgentBridge] pump: " + e, 0x5eb71d); } }
        internal static void Overlay() { try { StatusOverlay.Draw(); } catch (Exception error) { Log.ErrorOnce("[AgentBridge] status UI: " + error, 0x5eb71e); } }

        internal static bool MouseCell(ref IntVec3 __result) { if (!(MouseOverride is IntVec3 c)) return true; __result = c; return false; }
        internal static bool MouseMapPosition(ref Vector3 __result) { if (!(MouseOverride is IntVec3 c)) return true; __result = c.ToVector3Shifted(); return false; }

        // These run inside the game's own code (every death, letter, log line): a throw here would break it, so each is
        // contained. The log hook swallows silently, a logged failure would re-enter it.
        internal static void LogMessage(LogMessage msg) { try { Feed.Add("log", msg.type.ToString(), msg.text, stack: msg.type == LogMessageType.Error || msg.type == LogMessageType.Warning ? msg.StackTrace : null); } catch { } }
        internal static void Message(Message msg) { try { Feed.Add("message", msg.def?.defName ?? "", msg.text); } catch { } }
        internal static void Letter(LetterStack __instance, Letter let, int delayTicks)
        {
            try
            {
                // Отложенное письмо повторно проходит ReceiveLetter в момент доставки.
                if (delayTicks > 0 || !__instance.LettersListForReading.Contains(let)) return;
                Feed.Add("letter", let.def?.defName ?? "", let.Label.ToString() +
                    ((let as ChoiceLetter)?.Text is TaggedString t ? ": " + t : ""));
            }
            catch { }
        }
        internal static void Incident(IncidentWorker __instance, IncidentParms parms, bool __result) { try { Feed.Add("incident", __result ? "fired" : "failed", __instance.def.defName + " points=" + parms.points); } catch { } }
        // Kill снимает пешку с карты и может сбросить невидимость до вызова postfix.
        internal static void BeforeDeath(Pawn __instance, DamageInfo? dinfo, out (bool alive, bool visible, bool sourceVisible) __state)
        {
            __state = default;
            try
            {
                __state.alive = !__instance.Dead;
                __state.visible = G.VisibleOnMap(__instance);
                __state.sourceVisible = dinfo?.Instigator is Thing source && G.VisibleOnMap(source);
            }
            catch { }
        }

        internal static void Death(Pawn __instance, DamageInfo? dinfo, (bool alive, bool visible, bool sourceVisible) __state)
        {
            try
            {
                if (!__state.alive || !__instance.Dead) return;
                var text = __instance.ThingID + " " + __instance.LabelShort;
                if (dinfo is DamageInfo d)
                    text += " by " + d.Def?.defName + (__state.sourceVisible ? " from " + d.Instigator?.ThingID : "");
                Feed.Add("death", __instance.Faction is { Hidden: false } faction ? faction.def.defName : "", text, !__state.visible);
            }
            catch { }
        }

        // TickManagerUpdate breaks its loop as soon as Paused is set, so this stops on the exact tick at any speed.
        internal static void TickStop(TickManager __instance)
        {
            if (TickTarget < 0 || !ReferenceEquals(__instance, TickOwner)) return;
            if (__instance.TicksGame < TickTarget && !LetterReceived) return;
            TickTarget = -1;
            __instance.CurTimeSpeed = TimeSpeed.Paused;
        }
    }
}
