"""Проверка команд в главном меню. Нужен Power, колония и сохранения не затрагиваются."""
from pathlib import Path
import sys
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import rwb

CODE = r'''
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using AgentBridge;
using Verse;

public static class Script {
    private sealed class Broken : Command_Action {
        public override bool Visible => throw new InvalidOperationException("test visibility");
    }
    private sealed class Provider : ISelectable {
        public bool EmptySelection;
        public IEnumerable<Gizmo> GetGizmos() {
            if (EmptySelection) yield return Array.Empty<Gizmo>().First();
            yield return new Command_Action {defaultLabel = "before"};
            yield return new Broken();
            yield return new Command_Action {defaultLabel = "after"};
            throw new NullReferenceException("test iterator");
        }
        public string GetInspectString() => "";
        public IEnumerable<InspectTabBase> GetInspectTabs() => Array.Empty<InspectTabBase>();
    }
    public static object Run(Dictionary<string,object> args) {
        if (Current.ProgramState != ProgramState.Entry || Current.Game != null)
            throw new InvalidOperationException("requires main menu");
        var type = typeof(Bridge).Assembly.GetType("AgentBridge.Ui", true);
        var method = type.GetMethod("GizmosOf", BindingFlags.Static | BindingFlags.NonPublic);
        var items = (IList)method.Invoke(null, new object[] {new Provider()});
        var empty = (IList)method.Invoke(null, new object[] {new Provider {EmptySelection = true}});
        object Field(int i, string field) => items[i].GetType().GetProperty(field).GetValue(items[i]);
        bool Disabled(int i) => Field(i, "Command") == null && Field(i, "Disabled") != null;
        return new {
            emptySelection = empty.Count == 1 && empty[0].GetType().GetProperty("Command").GetValue(empty[0]) == null &&
                ((string)empty[0].GetType().GetProperty("Disabled").GetValue(empty[0])).Contains("InvalidOperationException"),
            preserved = items.Count == 4 && (string)Field(0, "Label") == "Before" && (string)Field(2, "Label") == "After",
            disabled = items.Count == 4 && Disabled(1) && Disabled(3),
            nested = new[] {new { label = "ok" }}
        };
    }
}'''


def main():
    state = rwb.call({'cmd': 'state'}).get('result', {})
    if state.get('programState') != 'Entry' or state.get('loading'):
        raise SystemExit('main menu required')
    response = rwb.call({'cmd': 'colony'})
    assert response.get('ok') is False and 'requires a loaded game' in response.get('error', ''), response
    response = rwb.call({'cmd': 'state', 'requireFairPlay': 'true'})
    assert response.get('ok') is False and 'boolean' in response.get('error', ''), response
    settings = rwb.call({'cmd': 'capabilities'})['result']['settings']
    response = rwb.call({'cmd': 'state', 'requireFairPlay': True})
    assert response['ok'] == settings['fairPlay'], response
    response = rwb.eval_code(CODE)
    assert response.get('result') == {'emptySelection': True, 'preserved': True, 'disabled': True, 'nested': [{'label': 'ok'}]}, response
    print('OK: colony at menu, fair-play request guard, gizmo property and iterator failures, nested result')


if __name__ == '__main__':
    main()
