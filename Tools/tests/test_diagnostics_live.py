#!/usr/bin/env python3
"""Проверка исходников профилировщика в главном меню с явным доступом Power.
Временно подключает хуки тиков без загрузки колонии и снимает собственные патчи.
Запуск: python3 Tools/tests/test_diagnostics_live.py
"""
import json
import sys
from pathlib import Path
ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'Tools'))
import rwb


def main():
    state = rwb.call({'cmd': 'state'})
    if not state.get('ok') or state['result'].get('programState') != 'Entry':
        raise SystemExit('main menu required; no game will be loaded by this test')
    sources = [(ROOT / 'Source/Core' / f).read_text() for f in ('Profiler.cs', 'ProfilePatches.cs')]
    usings = set()
    bodies = []
    for source in sources:
        lines = []
        for line in source.splitlines():
            if line.startswith('using '):
                usings.add(line)
            else:
                lines.append(line)
        bodies.append('\n'.join(lines).replace('namespace AgentBridge', 'namespace AgentBridgeCandidate')
                      .replace('akseleron.agentbridge.profile', 'akseleron.agentbridge.profile.validation'))
    code = '\n'.join(sorted(usings)) + '\nusing AgentBridge;\n' + '\n'.join(bodies) + r'''
namespace AgentBridgeCandidate {
internal static class Bridge {
 internal static bool HarmonyActive => true;
 internal static AgentBridge.Settings Settings => AgentBridge.Bridge.Settings;
 internal static string Denied(Access access) => AgentBridge.Bridge.Denied(access);
}
}
public static class Script {
 [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
 public static void Fixture() { throw new InvalidOperationException("expected fixture exception"); }
 public static object Run(Dictionary<string,object> args) {
  if(Current.Game != null) throw new Exception("main menu required");
  const string owner="akseleron.agentbridge.profile.validation";
  var checks=new List<string>();
  var profiler=typeof(AgentBridgeCandidate.Profiler);
  var patches=typeof(AgentBridgeCandidate.ProfilePatches);
  var fixture=typeof(Script).GetMethod("Fixture");
  var h=new Harmony(owner);
  try {
   try { AgentBridgeCandidate.Profiler.Start(1); throw new Exception("main-menu profiling accepted"); }
   catch(CommandError) { checks.Add("start rejects main menu"); }
   AgentBridgeCandidate.ProfilePatches.Install();
   if(!Harmony.GetAllPatchedMethods().Any(m=>Harmony.GetPatchInfo(m).Owners.Contains(owner))) throw new Exception("no native patches");
   checks.Add("native tick hooks installed");
   AgentBridgeCandidate.Profiler.Active=true;
   h.Patch(fixture,prefix:new HarmonyMethod(patches.GetMethod("Before",BindingFlags.Static|BindingFlags.NonPublic)),finalizer:new HarmonyMethod(patches.GetMethod("After",BindingFlags.Static|BindingFlags.NonPublic)));
   try {Fixture(); throw new Exception("fixture exception swallowed");} catch(InvalidOperationException) {checks.Add("finalizer preserves original exception");}
   var snapshot=AgentBridgeCandidate.Profiler.Snapshot();
   if(!Json.Write(snapshot).Contains("Script:Fixture")) throw new Exception("sample absent");
   checks.Add("inclusive sample recorded on exception");
   profiler.GetField("duration",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,0);
   ((Stopwatch)profiler.GetField("clock",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null)).Restart();
   AgentBridgeCandidate.Profiler.Pump();
   if(AgentBridgeCandidate.Profiler.Active) throw new Exception("deadline did not stop");
   checks.Add("deadline stops profiler");
  } finally {
   AgentBridgeCandidate.Profiler.Stop("test-cleanup");
   AgentBridgeCandidate.ProfilePatches.Remove();
   h.Unpatch(fixture,HarmonyPatchType.All,owner);
  }
  if(Harmony.GetAllPatchedMethods().Any(m=>Harmony.GetPatchInfo(m).Owners.Contains(owner)))throw new Exception("patch leak");
  checks.Add("no validation patches remain");
  return new {checks,mainMenu=Current.Game==null};
 }
}'''
    result = rwb.eval_code(code, depth=5)
    print(json.dumps(result, ensure_ascii=False))
    return 0 if result.get('ok') else 1


if __name__ == '__main__':
    raise SystemExit(main())
