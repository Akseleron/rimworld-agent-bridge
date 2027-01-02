using System.Collections.Generic;

namespace AgentBridge
{
    // У режима три состояния. false означает явный выбор Reload anytime, а не отсутствие выбора.
    internal readonly record struct StorytellerSetup(string? Storyteller, string? Difficulty, bool? Commitment)
    {
        internal static string[] SaveModes => new[] { "reload", "commitment" };
        internal string? SaveMode => Commitment switch { true => "commitment", false => "reload", null => null };
        internal bool CanNext => Storyteller != null && Difficulty != null && Commitment.HasValue;

        internal void ApplySaveMode(ref bool chosen, ref bool permadeath)
        {
            if (Commitment is not bool value) return;
            chosen = true;
            permadeath = value;
        }

        internal List<string> Missing()
        {
            var missing = new List<string>();
            if (Storyteller == null) missing.Add("storyteller");
            if (Difficulty == null) missing.Add("difficulty");
            if (!Commitment.HasValue) missing.Add("saveMode");
            return missing;
        }

        internal static StorytellerSetup Parse(IReadOnlyDictionary<string, object?> args)
        {
            string? Choice(string key)
            {
                if (!args.TryGetValue(key, out var raw)) return null;
                if (raw is string name && !string.IsNullOrWhiteSpace(name)) return name;
                throw new CommandError(key + " must be a nonempty string");
            }
            return new StorytellerSetup(Choice("storyteller"), Choice("difficulty"), Choice("saveMode") switch
            {
                null => null,
                "reload" => false,
                "commitment" => true,
                _ => throw new CommandError("saveMode must be reload or commitment")
            });
        }
    }
}
