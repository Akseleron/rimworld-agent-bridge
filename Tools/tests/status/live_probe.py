#!/usr/bin/env python3
"""Ограниченный замер CPU внутри Draw; не продвигает мир и не измеряет TPS колонии.

Запускать только с согласованным доступом к игре. Временные изменения UI и Harmony снимаются при завершении/таймауте.
"""
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import rwb

CODE = r'''
using System; using System.Collections.Generic; using System.Diagnostics; using System.Reflection;
using AgentBridge; using HarmonyLib; using UnityEngine; using Verse;
public static class Script
{
    const string Owner = "akseleron.agentbridge.status-probe";
    static readonly Harmony harmony = new Harmony(Owner);
    static readonly long[] elapsed = new long[3], calls = new long[3];
    static readonly Stopwatch clock = new Stopwatch();
    static int phase; static bool savedShow; static object savedCompact;
    static FieldInfo compact; static MethodBase target;
    public static object Run(Dictionary<string, object> args)
    {
        if (Current.Game?.tickManager?.Paused != true) throw new Exception("pause the game before this CPU-only probe");
        target = AccessTools.Method(AccessTools.TypeByName("AgentBridge.StatusOverlay") ?? AccessTools.TypeByName("AgentBridge.Overlay"), "Draw");
        compact = AccessTools.Field(Bridge.Settings.GetType(), "compactOverlay");
        savedShow = Bridge.Settings.showOverlay; savedCompact = compact?.GetValue(Bridge.Settings);
        Array.Clear(elapsed); Array.Clear(calls);
        phase = 0; Bridge.Settings.showOverlay = false;
        try
        {
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(Script), nameof(Before)) { priority = Priority.First },
                finalizer: new HarmonyMethod(typeof(Script), nameof(After)) { priority = Priority.Last });
            clock.Restart();
        }
        catch { Cleanup(); throw; }
        return new Pending(() =>
        {
            int next = (int)(clock.Elapsed.TotalSeconds / 2.5);
            if (next >= (compact == null ? 2 : 3))
            {
                Cleanup();
                var rows = new List<object>();
                for (int i = 0; i < (compact == null ? 2 : 3); i++)
                    rows.Add(new { mode = i == 0 ? "hidden" : i == 1 ? "compact" : "legacy", repaintCalls = calls[i],
                        meanCpuMs = calls[i] == 0 ? 0 : elapsed[i] * 1000.0 / Stopwatch.Frequency / calls[i] });
                return new { rows, tick = Current.Game?.tickManager?.TicksGame,
                    evidence = "natural Repaint CPU time while paused, includes timing hook; excludes GPU and running-colony TPS" };
            }
            if (next != phase)
            {
                phase = next; Bridge.Settings.showOverlay = true;
                compact?.SetValue(Bridge.Settings, phase == 1);
            }
            return null;
        }, 15, () => { Cleanup(); return "CPU probe timed out; UI restored"; });
    }
    static void Before(out long __state) { __state = Event.current?.type == EventType.Repaint ? Stopwatch.GetTimestamp() : 0; }
    static void After(long __state) { if (__state != 0 && phase < 3) { elapsed[phase] += Stopwatch.GetTimestamp() - __state; calls[phase]++; } }
    static void Cleanup()
    {
        harmony.Unpatch(target, HarmonyPatchType.All, Owner);
        Bridge.Settings.showOverlay = savedShow;
        if (compact != null) compact.SetValue(Bridge.Settings, savedCompact);
    }
}
'''

if __name__ == '__main__':
    rwb.call({'cmd': 'capabilities'}, agent='status-ui-probe')
    print(json.dumps(rwb.eval_code(CODE, timeout=25), ensure_ascii=False, indent=2))
