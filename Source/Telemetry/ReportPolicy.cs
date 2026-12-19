using System;
using System.Diagnostics;
using System.Linq;

namespace AgentBridge
{
    internal static class ReportPolicy
    {
        internal static bool Due(bool usage, bool crashes, bool pendingErrors,
            TimeSpan sessionAge, TimeSpan? sinceAttempt)
        {
            // Приёмник принимает один пакет с одним идентификатором за десять минут.
            if (crashes && pendingErrors) return !sinceAttempt.HasValue || sinceAttempt.Value >= TimeSpan.FromMinutes(10);
            return usage && (sinceAttempt ?? sessionAge) >= TimeSpan.FromMinutes(30);
        }

        internal static string Trace(Exception exception)
        {
            // Текст исключения и строки исходников могут содержать данные сохранения.
            var frames = new StackTrace(exception, false).GetFrames().Take(12)
                .Select(frame => frame.GetMethod())
                .Where(method => method != null)
                .Select(method => method!.DeclaringType?.FullName + "." + method.Name);
            string trace = exception.GetType().FullName + "\n" + string.Join("\n", frames);
            return trace.Length > 3500 ? trace.Substring(0, 3500) : trace;
        }
    }
}
