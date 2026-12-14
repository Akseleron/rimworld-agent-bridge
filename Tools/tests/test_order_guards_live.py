"""Проверка кода обработчиков в главном меню с отдельными объектами и без создания карты.
Нужен Power. Берём методы рабочего дерева и подменяем только источники контекста.
"""
from pathlib import Path
import sys
ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'Tools'))
import rwb

CODE = r'''
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using AgentBridge;
using RimWorld;
using Verse;

public static class Script {
    private static readonly FieldInfo TargeterAction = typeof(Targeter).GetField("action", BindingFlags.Instance | BindingFlags.NonPublic);
    private sealed class TestTurret : Building_Turret {
        public override LocalTargetInfo CurrentTarget => LocalTargetInfo.Invalid;
        public override Verb AttackVerb => null;
        public int Calls;
        public override void OrderAttack(LocalTargetInfo target) { if (target.Cell == cell) Calls++; }
    }
    private sealed class TestVerb : Verb_Shoot {
        public override bool CanHitTarget(LocalTargetInfo target) => true;
        public override bool ValidateTarget(LocalTargetInfo target, bool showMessages = true) => true;
        public override void OrderForceTarget(LocalTargetInfo target) => throw new Exception("pawn-only path used for turret");
    }
    private static readonly IntVec3 cell = new IntVec3(10,0,10);
    private static bool Reject(Action operation, string message) {
        try { operation(); }
        catch (CommandError error) { return error.Message.Contains(message); }
        return false;
    }
    public static object Run(Dictionary<string,object> args) {
        if(Current.Game != null || Current.ProgramState != ProgramState.Entry)
            throw new InvalidOperationException("requires main menu");
        var first = new Pawn { def = ThingDefOf.Human };
        first.playerSettings = (Pawn_PlayerSettings)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Pawn_PlayerSettings));
        first.playerSettings.medCare = MedicalCareCategory.Best;
        var second = new Pawn { def = ThingDefOf.Human };
        var testPawns = new List<Pawn> { first, second };
        var turret = new TestTurret();
        var testTargeter = new Targeter { targetingSource = new TestVerb { caster = turret } };
        Map mapForTest = null;
        var a = new Args(new Dictionary<string,object>());
        var group = Reject(() => Assign(a.With("medical", "NoCare")), "medical care");
        var unchanged = first.playerSettings.medCare == MedicalCareCategory.Best;
        var unsupported = new[]{"apparel","food","drugs","area"}.All(k => Reject(() => Assign(a.With(k,"test")), "does not support"));
        var blueprint = Reject(() => Build(a.With("def", "Steel")), "no construction blueprint");
        var implant = Reject(() => Hediff(a.With("def", "BionicArm")), "requires an intact body part");
        Target(a);
        return new {group, unchanged, unsupported, blueprint, implant, turretOrder = turret.Calls == 1 && !testTargeter.IsTargeting};

        // COMMANDS
    }
}
'''


def script():
    methods = []
    for source, name in [('Play','Assign'), ('Orders','Build'), ('Dev','Hediff'), ('Ui','Target')]:
        code = (ROOT / 'Source/Commands' / (source + '.cs')).read_text(encoding='utf-8')
        start = code.index(f'object {name}(Args a)')
        end = code.index('\n        }', start) + len('\n        }')
        method = code[start:end]
        for old, new in [('G.OwnPawns(a)', 'testPawns'), ('G.Pawn(a)', 'first'), ('G.Map', 'mapForTest'),
                         ('G.Cell(a)', 'cell'), ('G.Target(a)', 'new LocalTargetInfo(cell)'),
                         ('Find.Targeter', 'testTargeter')]:
            method = method.replace(old, new)
        methods.append(method)
    return CODE.replace('// COMMANDS', '\n'.join(methods))


if __name__ == '__main__':
    state = rwb.call({'cmd':'state'}).get('result', {})
    if state.get('programState') != 'Entry' or state.get('loading'):
        raise SystemExit('main menu required')
    result = rwb.eval_code(script())
    print(result)
    if result.get('result') != dict.fromkeys(('group','unchanged','unsupported','blueprint','implant','turretOrder'), True):
        raise SystemExit(1)
