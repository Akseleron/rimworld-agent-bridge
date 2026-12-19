using System.Linq;
using Verse;

namespace AgentBridge
{
    public static partial class Feed
    {
        private static LogMessage? lastSeenLog;
        private static int lastLetterCount = -1;

        public static void Add(string kind, string level, string? text, bool hidden = false, string? stack = null)
        {
            if (kind == "log") ErrorSummary.Add(level, text == null ? null : text + (string.IsNullOrEmpty(stack) ? "" : "\n" + stack));
            Append(kind, level, text, hidden, Current.Game?.tickManager?.TicksGame);
        }

        /// <summary>Without Harmony there are no hooks; tail Log.Messages and the letter stack instead.</summary>
        internal static void PollFallback()
        {
            if (Bridge.HarmonyActive) return;
            var messages = Log.Messages.ToList();
            int start = lastSeenLog == null ? messages.Count : messages.LastIndexOf(lastSeenLog) + 1;
            for (int i = start; i < messages.Count; i++) Add("log", messages[i].type.ToString(), messages[i].text, stack: messages[i].StackTrace);
            if (messages.Count > 0) lastSeenLog = messages[messages.Count - 1];
            var letters = Current.ProgramState == ProgramState.Playing ? Verse.Find.LetterStack?.LettersListForReading : null;
            if (letters != null)
            {
                if (lastLetterCount >= 0) for (int i = lastLetterCount; i < letters.Count; i++) Add("letter", letters[i].def?.defName ?? "", letters[i].Label.ToString());
                lastLetterCount = letters.Count;
            }
        }
    }
}
