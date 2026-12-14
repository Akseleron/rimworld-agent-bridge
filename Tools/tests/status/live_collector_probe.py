#!/usr/bin/env python3
"""Замер CPU диспетчера уже работающего коллектора на паузе; сбор не выключается."""
import json
from pathlib import Path
import sys
sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import rwb

CODE = r'''
using System; using System.Collections.Generic; using System.Diagnostics; using System.Reflection;
using AgentBridge; using HarmonyLib; using Verse;
public static class Script
{
    const string Owner = "akseleron.agentbridge.collector-probe";
    static readonly Harmony harmony = new Harmony(Owner);
    static MethodBase target; static long elapsed, calls, maximum;
    static readonly Stopwatch clock = new Stopwatch();
    public static object Run(Dictionary<string,object> args)
    {
        if (Current.Game?.tickManager?.Paused != true || !Bridge.Settings.tpsCollect)
            throw new Exception("requires paused game and an already enabled collector");
        int tick = Current.Game.tickManager.TicksGame;
        elapsed = calls = maximum = 0;
        target = AccessTools.Method(AccessTools.TypeByName("AgentBridge.TpsRecorder"), "Pump");
        try {
            harmony.Patch(target, prefix:new HarmonyMethod(typeof(Script),nameof(Before)), finalizer:new HarmonyMethod(typeof(Script),nameof(After)));
            clock.Restart();
        } catch { Cleanup(); throw; }
        return new Pending(() => {
            if(clock.Elapsed.TotalSeconds < 6) return null;
            Cleanup();
            return new {calls, meanCpuMs=calls==0?0:elapsed*1000.0/Stopwatch.Frequency/calls,
                maxCpuMs=maximum*1000.0/Stopwatch.Frequency, tickBefore=tick,tickAfter=Current.Game?.tickManager?.TicksGame,
                evidence="main-thread collector Pump CPU only, includes timing hook; excludes background I/O, GPU and running-colony TPS; collection stayed enabled"};
        },15,()=>{Cleanup();return "collector CPU probe timed out; hooks removed";});
    }
    static void Before(out long __state) { __state=Stopwatch.GetTimestamp(); }
    static void After(long __state) { long n=Stopwatch.GetTimestamp()-__state;elapsed+=n;calls++;maximum=Math.Max(maximum,n); }
    static void Cleanup() { harmony.Unpatch(target,HarmonyPatchType.All,Owner); }
}
'''

if __name__ == '__main__':
    print(json.dumps(rwb.eval_code(CODE, timeout=25), ensure_ascii=False, indent=2))
