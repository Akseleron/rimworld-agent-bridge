using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace AgentBridge
{
    internal static class AnimalTraining
    {
        [Command("animal-training", Access.Read, "{id} -> trainables[{def,label,visible,assignable,reason?,wanted,learned}]")]
        private static object Read(Args a) => Run(a, false);

        [Command("animal-training-set", Access.Act, "{id,assignments:[{def,wanted:bool}]} -> trainables")]
        private static object Set(Args a) => Run(a, true);

        private static object Run(Args a, bool write)
        {
            if (a.Get("id") is not string id || string.IsNullOrWhiteSpace(id) || a.Has("ids"))
                throw new CommandError("animal_training_invalid_id");

            var map = G.Map;
            var pawn = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.ThingID == id);
            // Те же ограничения вкладки обучения действуют и при выключенной честной игре.
            if (pawn == null || !pawn.Spawned || pawn.Map != map || pawn.Dead || !pawn.IsColonyAnimal ||
                !G.VisibleOnMap(pawn) || pawn.training == null || pawn.RaceProps.hideTrainingTab ||
                !pawn.RaceProps.showTrainables || (pawn.IsMutant && pawn.mutant?.Def?.tameable != true))
                throw new CommandError("animal_training_unavailable");

            var tracker = pawn.training;
            var rows = new List<(TrainableDef def, AcceptanceReport report)>();
            foreach (var def in TrainableUtility.TrainableDefsInListOrder)
            {
                var report = tracker.CanAssignToTrain(def, out bool visible);
                if (visible) rows.Add((def, report));
            }

            object Snapshot() => new
            {
                id,
                trainables = rows.Select(row => new
                {
                    def = row.def.defName, label = row.def.LabelCap.ToString(), visible = true,
                    assignable = row.report.Accepted, reason = row.report.Accepted ? null : row.report.Reason,
                    wanted = tracker.GetWanted(row.def), learned = tracker.HasLearned(row.def),
                }).ToList(),
            };
            if (!write) return Snapshot();

            var items = a.List("assignments");
            if (items.Count == 0 || items.Count > TrainableUtility.TrainableDefsInListOrder.Count)
                throw new CommandError("animal_training_invalid_assignments");
            var wishes = new Dictionary<TrainableDef, bool>();
            foreach (var item in items)
            {
                if (item is not Dictionary<string, object?> fields || fields.Count != 2 ||
                    !fields.TryGetValue("def", out var key) || key is not string name ||
                    !fields.TryGetValue("wanted", out var flag) || flag is not bool wanted)
                    throw new CommandError("animal_training_invalid_assignment");
                var (def, report) = rows.FirstOrDefault(row => row.def.defName == name);
                if (def == null) throw new CommandError("animal_training_unknown_or_hidden");
                if (!report.Accepted)
                    throw new CommandError("animal_training_rejected " + name + " " + report.Reason);
                if (!wishes.TryAdd(def, wanted)) throw new CommandError("animal_training_duplicate " + name);
            }

            CheckDependencies(wishes);
            try
            {
                foreach (var (def, wanted) in wishes)
                    if (tracker.GetWanted(def) != wanted)
                        tracker.SetWantedRecursive(def, wanted);
                if (wishes.All(w => tracker.GetWanted(w.Key) == w.Value)) return Snapshot();
            }
            catch (Exception)
            {
                // Сторонний обработчик мог уже изменить часть флажков.
                throw Unconfirmed();
            }
            throw Unconfirmed();

            static CommandError Unconfirmed() =>
                new CommandError("animal_training_outcome_unknown " + "AB_TrainingCheck".Translate());
        }

        private static void CheckDependencies(Dictionary<TrainableDef, bool> wishes)
        {
            // Включение затрагивает требования, выключение — зависимые навыки, включая скрытые.
            // Проверяем оба направления до первого вызова рекурсивного метода игры.
            var all = DefDatabase<TrainableDef>.AllDefsListForReading;
            var path = new HashSet<TrainableDef>();
            int remaining = 4096;
            void Visit(TrainableDef def, bool wanted)
            {
                if (def == null || path.Count >= 64 || --remaining < 0 || !path.Add(def))
                    throw new CommandError("animal_training_invalid_dependencies");
                if (wishes.TryGetValue(def, out bool requested) && requested != wanted)
                    throw new CommandError("animal_training_conflict " + def.defName);
                if (wanted)
                {
                    if (def.prerequisites != null)
                        foreach (var prerequisite in def.prerequisites) Visit(prerequisite, true);
                }
                else
                {
                    foreach (var other in all)
                        if (other.prerequisites?.Contains(def) == true) Visit(other, false);
                }
                path.Remove(def);
            }
            foreach (var (def, wanted) in wishes) Visit(def, wanted);
        }
    }
}
