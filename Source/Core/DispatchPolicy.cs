using System;
using System.Collections.Generic;
using System.Linq;

namespace AgentBridge
{
    internal enum DispatchDecision { Run, Defer, TransitionBusy }

    internal static class DispatchPolicy
    {
        private static readonly HashSet<string> loadSafe = new(StringComparer.OrdinalIgnoreCase)
        {
            "state", "help", "feed", "wait", "perf", "mods", "patches", "windows", "capabilities", "operations", "errors", "profile"
        };
        private static readonly HashSet<string> setup = new(StringComparer.OrdinalIgnoreCase)
        {
            "quicktest", "newgame", "load", "page-next", "newgame-open", "page-set"
        };

        internal static bool ActiveTransition(Operations.Entry entry) =>
            entry.state is "running" or "waiting-confirmation" && setup.Contains(entry.command);

        internal static DispatchDecision Check(string command, bool loading)
        {
            // Повторный запуск нельзя откладывать до конца первой загрузки.
            if (setup.Contains(command) && Operations.Entries.Any(ActiveTransition))
                return DispatchDecision.TransitionBusy;
            return loading && !loadSafe.Contains(command) ? DispatchDecision.Defer : DispatchDecision.Run;
        }
    }
}
