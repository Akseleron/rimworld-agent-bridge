using System.Collections.Generic;
using AgentBridge;

static partial class Tests
{
    static void TestStoryteller()
    {
        var args = new Dictionary<string, object?>();
        var blank = StorytellerSetup.Parse(args);
        Check(!blank.CanNext && blank.Missing().Count == 3, "empty setup is incomplete");
        args["storyteller"] = "Cassandra";
        var initial = StorytellerSetup.Parse(args);
        Check(!initial.CanNext && initial.SaveMode == null &&
              initial.Missing() is ["difficulty", "saveMode"], "fresh page has only a storyteller");
        args["difficulty"] = "Peaceful";
        var partial = StorytellerSetup.Parse(args);
        Check(!partial.CanNext && partial.Missing() is ["saveMode"], "difficulty alone cannot advance");
        bool chosen = false, permadeath = false;
        partial.ApplySaveMode(ref chosen, ref permadeath);
        Check(!chosen && !permadeath, "omission does not imply reload");
        args["saveMode"] = "commitment";
        var commitment = StorytellerSetup.Parse(args);
        commitment.ApplySaveMode(ref chosen, ref permadeath);
        Check(commitment.CanNext && commitment.SaveMode == "commitment" && chosen && permadeath, "explicit commitment");
        partial.ApplySaveMode(ref chosen, ref permadeath);
        Check(chosen && permadeath, "difficulty update preserves commitment");
        args["saveMode"] = "reload";
        var reload = StorytellerSetup.Parse(args);
        reload.ApplySaveMode(ref chosen, ref permadeath);
        Check(reload.CanNext && reload.SaveMode == "reload" && reload.Missing().Count == 0 &&
              chosen && !permadeath, "reload is a complete explicit choice");
        Check(!(reload with { Difficulty = null }).CanNext, "mode alone cannot advance");
        Check(!(reload with { Storyteller = null }).CanNext, "requires visible storyteller");
        foreach (var key in new[] { "saveMode", "storyteller", "difficulty" })
        {
            var original = args[key];
            foreach (object? invalid in new object?[] { null, false, 1L, "", " " })
            {
                args[key] = invalid;
                bool rejected = false;
                try { StorytellerSetup.Parse(args); }
                catch (CommandError) { rejected = true; }
                Check(rejected, "invalid " + key);
            }
            args[key] = original;
        }
        args["saveMode"] = "ironman";
        try { StorytellerSetup.Parse(args); Check(false, "unknown mode accepted"); }
        catch (CommandError error) { Check(error.Message.Contains("reload or commitment"), "allowed modes in error"); }
    }
}
