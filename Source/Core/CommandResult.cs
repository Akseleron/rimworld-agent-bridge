using System;
using System.Threading;

namespace AgentBridge
{
    /// <summary>Thrown for expected, user-facing failures: becomes {"ok":false,"error":...} without a log stack.</summary>
    public sealed class CommandError : Exception
    {
        public CommandError(string message) : base(message) { }
    }

    public sealed partial class Pending
    {
        private readonly Func<object?> poll;
        private Func<object?>? onTimeout;
        public readonly float Deadline;
        public readonly double Seconds;
        public Func<string?>? ObserveAfterReply;

        internal Pending(Func<object?> poll, double seconds, Func<object?> onTimeout, float started)
        {
            this.poll = poll;
            this.onTimeout = onTimeout;
            Seconds = seconds;
            Deadline = started + (float)seconds;
        }

        public object? Poll() => poll();

        // Освобождаем обработчик до вызова: даже при исключении или повторном Stop очистка однократна.
        public object? OnTimeout() => Interlocked.Exchange(ref onTimeout, null)?.Invoke();
        internal CommandError Abort(Operations.Entry? operation, string reason, bool failed = false)
        {
            try { OnTimeout(); }
            catch { failed = true; reason += "; cleanup failed"; }
            Operations.Interrupt(operation, failed ? "poll or cleanup failed" : reason, failed: failed);
            return new CommandError(reason);
        }

        internal static double EffectiveTimeout(string command, double seconds)
        {
            if (command.Equals("newgame", StringComparison.OrdinalIgnoreCase)) return Math.Max(600, seconds);
            if (command.Equals("page-next", StringComparison.OrdinalIgnoreCase) ||
                command.Equals("quicktest", StringComparison.OrdinalIgnoreCase)) return Math.Max(300, seconds);
            return seconds;
        }

        internal static string? StopReason(int session, int current, ClientKeys.Grant? grant)
        {
            if (session != current) return "Agent Bridge server was stopped";
            if (grant != null && !ClientKeys.Valid(grant)) return "client key expired or revoked";
            return null;
        }

        internal object? Advance(Operations.Entry? operation, string? stop, float now, bool budgetExpired)
        {
            if (onTimeout == null) return new CommandError("command already finished");
            if (stop != null) return Abort(operation, stop);

            // Poll может управлять страницами создания игры, поэтому проверяем срок до вызова.
            if (budgetExpired || now >= Deadline)
            {
                Operations.Interrupt(operation, "command deadline exceeded", timedOut: true);
                try { return OnTimeout() ?? new CommandError("command timed out"); }
                catch (Exception error) { return new CommandError(error.Message); }
            }

            try
            {
                var result = Poll();
                if (result != null) onTimeout = null;
                return result;
            }
            catch (Exception error) { return Abort(operation, error.Message, failed: true); }
        }
    }
}
