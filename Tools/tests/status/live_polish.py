#!/usr/bin/env python3
"""Применяет только рисунок значков к запущенной 1.1.10; мир и сбор TPS не меняет.

Рисунок берётся из актуального StatusOverlay.cs. --remove снимает патч.
При следующем запуске используется основной мод; этот патч не устанавливается автоматически.
"""
import json
from pathlib import Path
import sys
sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import rwb

ROOT = Path(__file__).resolve().parents[3]
source = (ROOT / 'Source/UI/StatusOverlay.cs').read_text()
icons = (ROOT / 'Source/UI/StatusIcons.cs').read_text()
icons = icons[icons.index('    internal static class StatusIcons'):icons.rfind('}')]
draw = source[source.index('        private static void DrawIcon('):source.index('        internal static void BeginMoving(')]
for before, after in [('taskAnimating', 'TaskAnimating()'), ('taskRunning', 'TaskRunning()'), ('taskFailed', 'TaskFailed()'),
                      ('Profiler.Active', 'ProfileActive()'), ('Profiler.Progress', 'ProfileProgress()'), ('TpsRecorder.State', 'RecorderState()')]:
    draw = draw.replace(before, after)
CODE = r'''
using System; using System.Collections; using System.Collections.Generic; using System.Linq;
using System.Linq.Expressions; using System.Reflection; using System.Reflection.Emit;
using AgentBridge; using HarmonyLib; using UnityEngine; using Verse;
public static class Script
{
    const string Owner = "akseleron.agentbridge.status-polish";
    static readonly Harmony harmony = new Harmony(Owner);
    static Func<bool> TaskRunning, TaskFailed, Moving, ProfileActive;
    static Func<double> ProfileProgress;
    static Func<string> RecorderState;
    static PropertyInfo entries;
    static FieldInfo entryState;
    static bool animating;
    static float nextTaskCheck;
    static readonly Color cyan = new Color(.45f,.86f,.93f), amber = new Color(1f,.76f,.32f), red = new Color(1f,.4f,.35f);
    static Func<T> Field<T>(Type type, string name) => Expression.Lambda<Func<T>>(Expression.Field(null, AccessTools.Field(type, name))).Compile();
    static Func<T> Property<T>(Type type, string name) => (Func<T>)AccessTools.PropertyGetter(type, name).CreateDelegate(typeof(Func<T>));
    public static object Run(Dictionary<string, object> args)
    {
        if (args.ContainsKey("remove")) { harmony.UnpatchAll(Owner); return new { removed = true, Owner }; }
        if ((string)typeof(Bridge).GetField("Version").GetRawConstantValue() != "1.1.10") throw new Exception("Hot patch is only for the loaded 1.1.10; newer releases include the fix.");
        var overlay = typeof(Bridge).Assembly.GetType("AgentBridge.StatusOverlay", true);
        var profiler = typeof(Bridge).Assembly.GetType("AgentBridge.Profiler", true);
        TaskRunning = Field<bool>(overlay, "taskRunning"); TaskFailed = Field<bool>(overlay, "taskFailed"); Moving = Field<bool>(overlay, "Moving");
        ProfileActive = Field<bool>(profiler, "Active"); ProfileProgress = Property<double>(profiler, "Progress");
        RecorderState = Property<string>(typeof(Bridge).Assembly.GetType("AgentBridge.TpsRecorder", true), "State");
        var operations = typeof(Bridge).Assembly.GetType("AgentBridge.Operations", true);
        entries = AccessTools.Property(operations, "Entries"); entryState = AccessTools.Field(operations.GetNestedType("Entry", BindingFlags.NonPublic), "state");
        harmony.UnpatchAll(Owner);
        try
        {
            harmony.Patch(AccessTools.Method(overlay,"Draw"), transpiler: new HarmonyMethod(typeof(Script),nameof(Backdrop)));
            harmony.Patch(AccessTools.Method(overlay,"DrawIcon"), prefix: new HarmonyMethod(typeof(Script),nameof(Icon)));
        }
        catch { harmony.UnpatchAll(Owner); throw; }
        return new { applied = true, Owner, background = false, ringSegments = 8, animationStepsPerSecond = 2,
            tpsEnabled = Bridge.Settings.tpsCollect, tick = Current.Game?.tickManager?.TicksGame };
    }
    static bool TaskAnimating()
    {
        if (!TaskRunning()) return false;
        if (Time.realtimeSinceStartup >= nextTaskCheck)
        {
            nextTaskCheck = Time.realtimeSinceStartup + .5f; animating = false;
            foreach (object entry in (IEnumerable)entries.GetValue(null))
                if ((string)entryState.GetValue(entry) == "running") { animating = true; break; }
        }
        return animating;
    }
    static IEnumerable<CodeInstruction> Backdrop(IEnumerable<CodeInstruction> input)
    {
        var code = input.ToList(); var original = AccessTools.Method(typeof(Widgets), "DrawBoxSolid", new[] { typeof(Rect), typeof(Color) });
        var calls = code.Where(c => c.Calls(original)).ToList();
        if (calls.Count != 1) throw new Exception("Unexpected overlay backdrop IL; patch aborted");
        calls[0].operand = AccessTools.Method(typeof(Script),nameof(DrawBackdrop));
        return code;
    }
    static void DrawBackdrop(Rect box, Color color) { if (Moving()) Widgets.DrawBox(box); }
    static bool Icon(Rect box, int kind) { DrawIcon(box,kind); return false; }
''' + draw + '\n}\n' + icons

if __name__ == '__main__':
    result = rwb.eval_code(CODE, args={'remove': True} if '--remove' in sys.argv else {}, depth=4)
    print(json.dumps(result, ensure_ascii=False, indent=2))
    sys.exit(0 if result.get('ok') else 1)
