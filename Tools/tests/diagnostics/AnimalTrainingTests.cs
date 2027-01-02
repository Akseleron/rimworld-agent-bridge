using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AgentBridge;
using RimWorld;
using Verse;

static partial class Tests
{
    static void TestAnimalTraining()
    {
        int start = passed;
        Registry.ScanOwn();
        const string read = "animal-training", set = "animal-training-set";
        Check(Registry.Commands[read].Access == Access.Read && Registry.Commands[set].Access == Access.Act, "Read/Act");
        foreach (var profile in new[] { "observer", "player" })
        {
            var grant = new ClientKeys.Grant("fixture", profile, DateTime.MaxValue);
            Check(!ClientKeys.Allows(grant, read) && !ClientKeys.Allows(grant, set), "scoped permissions unchanged");
        }

        var tame = new TrainableDef("Tameness");
        var guard = new TrainableDef("Obedience", tame);
        var haul = new TrainableDef("Haul", guard);
        var blocked = new TrainableDef("Rescue") { Reason = "Too small" };
        var hidden = new TrainableDef("Hidden", guard) { Visible = false };
        DefDatabase<TrainableDef>.AllDefsListForReading.AddRange([tame, guard, haul, blocked, hidden]);
        var tracker = new Pawn_TrainingTracker();
        tracker.Learned.Add(tame);
        var animal = new Pawn { Map = G.Map, training = tracker };
        G.Map.mapPawns.AllPawnsSpawned.Add(animal);

        JsonElement Call(string cmd, string payload, string id = "Donkey1")
        {
            var args = new Args((Dictionary<string, object?>)Json.Parse(
                $"{{\"cmd\":\"{cmd}\",\"id\":\"{id}\",\"assignments\":{payload}}}")!);
            var result = Registry.Commands[args.Cmd].Run(args);
            return JsonDocument.Parse(Json.Write(result)).RootElement;
        }
        void Refuse(string payload, string reason, string id = "Donkey1")
        {
            int before = tracker.Writes;
            try { Call(set, payload, id); throw new Exception("accepted " + reason); }
            catch (CommandError error)
            {
                Check(error.Message.Contains(reason) && before == tracker.Writes, "prevalidate " + reason);
            }
        }

        const string on = """{"def":"Haul","wanted":true}""";
        const string off = """{"def":"Tameness","wanted":false}""";
        var rows = Call(read, "null").GetProperty("trainables");
        Check(rows.GetArrayLength() == 4 && rows[0].GetProperty("learned").GetBoolean() &&
            !rows[0].GetProperty("wanted").GetBoolean() && tracker.Writes == 0, "read-only visible rows");
        Check(!rows[3].GetProperty("assignable").GetBoolean() && rows[3].GetProperty("reason").GetString() == "Too small", "reason");
        foreach (var bad in new[] { "null", "[]", "false", "{}", "[null]", "[1]", """[{"def":"Haul"}]""",
            """[{"def":"Haul","wanted":"false"}]""", """[{"def":"Haul","wanted":0}]""",
            """[{"def":"Haul","wanted":true,"extra":1}]""" })
            Refuse(bad, "invalid_assignment");
        foreach (string def in new[] { "Missing", "Hidden", "Rescue" })
            Refuse($"[{on},{{\"def\":\"{def}\",\"wanted\":true}}]", def == "Rescue" ? "Too small" : "unknown_or_hidden");
        Refuse($"[{on},{on}]", "duplicate");
        Refuse($"[{on},{off}]", "conflict");
        Refuse($"[{off},{on}]", "conflict");
        tame.prerequisites.Add(haul);
        Refuse($"[{on}]", "dependencies");
        Refuse($"[{off}]", "dependencies");
        tame.prerequisites.Clear();
        Refuse($"[{on}]", "unavailable", "Missing");
        void Block(Action disable, Action restore)
        {
            disable();
            Refuse($"[{on}]", "unavailable");
            try { Call(read, "null"); throw new Exception("exposed unavailable pawn"); }
            catch (CommandError e) { Check(e.Message == "animal_training_unavailable", "same read refusal"); }
            restore();
        }
        Block(() => animal.Spawned = false, () => animal.Spawned = true);
        Block(() => animal.Dead = true, () => animal.Dead = false);
        Block(() => animal.Map = new Map(), () => animal.Map = G.Map);
        Block(() => animal.IsColonyAnimal = false, () => animal.IsColonyAnimal = true);
        Block(() => animal.Visible = false, () => animal.Visible = true);
        Block(() => animal.training = null!, () => animal.training = tracker);
        Block(() => animal.RaceProps.hideTrainingTab = true, () => animal.RaceProps.hideTrainingTab = false);
        Block(() => animal.RaceProps.showTrainables = false, () => animal.RaceProps.showTrainables = true);
        Block(() => animal.IsMutant = true, () => animal.IsMutant = false);

        rows = Call(set, $"[{on}]").GetProperty("trainables");
        Check(Enumerable.Range(0,3).All(i => rows[i].GetProperty("wanted").GetBoolean()), "enable prerequisites");
        Check(!rows[2].GetProperty("learned").GetBoolean() && tracker.Learned.SetEquals([tame]), "no instant learning");
        int writes = tracker.Writes;
        Call(set, $"[{on}]");
        Check(tracker.Writes == writes, "unchanged wish");
        tracker.Wanted.Add(hidden);
        tracker.Learned.Add(hidden);
        rows = Call(set, $"[{off}]").GetProperty("trainables");
        Check(Enumerable.Range(0,3).All(i => !rows[i].GetProperty("wanted").GetBoolean()) &&
              rows[0].GetProperty("learned").GetBoolean(), "disable dependents, retain learning");
        Check(!tracker.GetWanted(hidden) && tracker.HasLearned(hidden) &&
              rows.EnumerateArray().All(row => row.GetProperty("def").GetString() != hidden.defName),
              "implicit dependent stays hidden and learned");
        Call(set, """[{"def":"Tameness","wanted":true},{"def":"Obedience","wanted":true}]""");
        Check(tracker.Wanted.SetEquals([tame, guard]), "compatible batch");
        foreach (var mode in new[] { "throw", "ignore", "lost_readback" })
        {
            tracker.Failure = mode;
            writes = tracker.Writes;
            try { Call(set, $"[{on}]"); throw new Exception("false success"); }
            catch (CommandError e)
            {
                Check(e.Message.StartsWith("animal_training_outcome_unknown") && tracker.Writes == writes + 1,
                      "unconfirmed update without retry " + mode);
            }
        }
        Console.WriteLine($"PASS: {passed - start} animal training checks");
    }
}

// Изолированы только зависимости движка. Запрос проходит через настоящие Json, Args, Registry и обработчики.
namespace AgentBridge
{
    static class G
    {
        internal static readonly Map Map = new();
        internal static bool VisibleOnMap(Pawn p) => p.Visible;
    }
    static class Plain { internal static object? Of(object? value) => value; }
}

namespace Verse
{
    public readonly record struct IntVec3(int X, int Y, int Z);
    public readonly record struct AcceptanceReport(bool Accepted, string? Reason);
    static class DefDatabase<T> { internal static readonly List<T> AllDefsListForReading = new(); }
    static class LoadedModManager
    {
        internal static (string PackageId, Bundle assemblies)[] RunningModsListForReading => [];
        internal class Bundle { internal System.Reflection.Assembly[] loadedAssemblies => []; }
    }
    static class Log { internal static void Warning(string text) => throw new Exception(text); }
    static class Translation { internal static string Translate(this string key) => key; }
    class Map
    {
        internal Map mapPawns => this;
        internal readonly List<Pawn> AllPawnsSpawned = new();
    }
    class Pawn
    {
        internal string ThingID => "Donkey1";
        internal bool Spawned = true, Dead, IsColonyAnimal = true, Visible = true, IsMutant;
        internal bool hideTrainingTab, showTrainables = true;
        internal Pawn RaceProps => this;
        internal Pawn? mutant => null;
        internal Pawn Def => this;
        internal bool tameable => false;
        internal required Map Map;
        internal required Pawn_TrainingTracker training;
    }
}

namespace RimWorld
{
    class TrainableDef(string name, params TrainableDef[] needs)
    {
        internal readonly List<TrainableDef> prerequisites = new(needs);
        internal string defName => name;
        internal string LabelCap => name;
        internal bool Visible = true;
        internal string? Reason;
    }
    static class TrainableUtility
    {
        internal static List<TrainableDef> TrainableDefsInListOrder => DefDatabase<TrainableDef>.AllDefsListForReading;
    }
    class Pawn_TrainingTracker
    {
        internal HashSet<TrainableDef> Wanted = new(), Learned = new();
        internal int Writes;
        internal string? Failure;
        internal bool GetWanted(TrainableDef def) => Failure == "throw_readback"
            ? throw new InvalidOperationException() : Wanted.Contains(def);
        internal bool HasLearned(TrainableDef def) => Learned.Contains(def);
        internal AcceptanceReport CanAssignToTrain(TrainableDef def, out bool visible)
        {
            visible = def.Visible;
            return new(visible && def.Reason == null, def.Reason);
        }
        internal void SetWantedRecursive(TrainableDef def, bool value)
        {
            Writes++;
            if (Failure == "throw") throw new InvalidOperationException();
            if (Failure == "ignore") return;
            if (Failure == "lost_readback")
            {
                Wanted.Add(def);
                Failure = "throw_readback";
                return;
            }
            if (value) Wanted.Add(def); else Wanted.Remove(def);
            IEnumerable<TrainableDef> cascade = value ? def.prerequisites :
                TrainableUtility.TrainableDefsInListOrder.Where(t => t.prerequisites.Contains(def));
            foreach (var entry in cascade) SetWantedRecursive(entry, value);
        }
    }
}
