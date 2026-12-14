using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Linq;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace AgentBridge
{
    internal static class ProfilePatches
    {
        private const string Owner = "akseleron.agentbridge.profile";
        private static readonly Harmony harmony = new Harmony(Owner);
        private static readonly List<MethodBase> installed = new List<MethodBase>();
        private struct Sample { internal long started, generation; internal string category; }
        internal static void Install()
        {
            Profiler.Targets.Clear();
            Add(typeof(TickManager), "DoSingleTick");
            Add(typeof(Pawn), "TickInterval");
            Add(typeof(Pawn_JobTracker), "JobTrackerTick");
            Add(typeof(Pawn_JobTracker), "JobTrackerTickInterval");
            Add(typeof(Map), "MapPostTick");
            foreach (var type in (Current.Game?.Maps ?? new List<Map>()).SelectMany(m => m.components).Select(c => c.GetType()).Distinct().Take(128))
                Add(type, "MapComponentTick");
            if (installed.Count == 0) throw new CommandError("no supported profiling targets found");
        }
        private static void Add(Type type, string name)
        {
            var method = AccessTools.DeclaredMethod(type, name);
            if (method == null) { Profiler.Targets.Add(type.FullName + ":" + name + " (unavailable)"); return; }
            installed.Add(method);
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(ProfilePatches), nameof(Before)), finalizer: new HarmonyMethod(typeof(ProfilePatches), nameof(After)));
            Profiler.Targets.Add(type.FullName + ":" + name);
        }
        private static void Before(object __instance, MethodBase __originalMethod, out Sample __state)
        {
            __state = default;
            if (!Profiler.Active) return;
            try
            {
                string category = __originalMethod.DeclaringType?.Name + ":" + __originalMethod.Name;
                if (__instance is Pawn p) category += "/" + (p.RaceProps.IsMechanoid ? "mech" : p.RaceProps.Animal ? "animal" : p.IsPrisoner ? "prisoner" : "humanlike") + "/" + p.def.defName;
                if (__instance is Pawn_JobTracker jobs) category += "/" + (jobs.curJob?.def?.defName ?? "none");
                __state = new Sample { started = Stopwatch.GetTimestamp(), generation = Profiler.Generation, category = category };
            } catch { __state = default; }
        }
        private static void After(Sample __state)
        {
            try { if (__state.started != 0) Profiler.Record(__state.category, __state.started, __state.generation); } catch { }
        }
        internal static bool Remove()
        {
            foreach (var method in installed.ToList())
            {
                try { harmony.Unpatch(method, HarmonyPatchType.All, Owner); installed.Remove(method); }
                catch { }
            }
            return installed.Count == 0;
        }
    }
}
