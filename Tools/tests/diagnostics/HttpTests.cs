using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AgentBridge;

static partial class Tests
{
    // Соединение использует один таймер на фазу. Часы идут только при явном шаге теста.
    private sealed class Clock : TimeProvider
    {
        private Alarm? alarm;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => alarm = new Alarm(callback, state, dueTime);

        internal void Advance(int seconds) => alarm?.Advance(TimeSpan.FromSeconds(seconds));

        private sealed class Alarm(TimerCallback callback, object? state, TimeSpan remaining) : ITimer
        {
            private bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                remaining = dueTime;
                return !disposed;
            }
            internal void Advance(TimeSpan step)
            {
                if (disposed || remaining == Timeout.InfiniteTimeSpan) return;
                remaining -= step;
                if (remaining > TimeSpan.Zero) return;
                remaining = Timeout.InfiniteTimeSpan;
                callback(state);
            }
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private sealed class Chunks(byte[] bytes, Clock clock, int chunk, int delay) : MemoryStream(bytes)
    {
        internal int Delay = delay;
        internal int Writes;

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            clock.Advance(Delay);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Read(buffer, offset, Math.Min(count, chunk)));
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            Writes++;
            clock.Advance(Delay);
            token.ThrowIfCancellationRequested();
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }
    }

    static void TestHttp()
    {
        const string get = "GET /health HTTP/1.1\r\n";
        const string post = "POST / HTTP/1.1\r\n";
        const string start = post + "Content-Length: 2\r\n\r\n";
        static HttpConnection Input(string text, int chunk = 4096, int delay = 0)
        {
            var clock = new Clock();
            return new HttpConnection(new Chunks(Encoding.UTF8.GetBytes(text), clock, chunk, delay), clock);
        }
        static void Reject(string text)
        {
            try { Input(text).ReadRequest(); }
            catch (IOException) { Check(true, "invalid framing rejected"); return; }
            throw new Exception("incomplete or invalid HTTP request returned");
        }
        static void Expire(Action call)
        {
            try { call(); }
            catch (OperationCanceledException) { Check(true, "phase deadline"); return; }
            throw new Exception("late I/O accepted");
        }

        Check(Input("").ReadRequest() == null, "clean end of stream");
        Reject("GET /health HTTP/1.1");
        Reject(get + "Host: localhost\r\n");
        Reject(get + "\r");
        Reject(start + "{");
        Reject(get + "Connection: close\r\nX: incomplete");
        Reject(post + "\r\n");
        Reject(post + "Content-Length: 1\r\ncontent-length: 1\r\n\r\na");
        Reject(post + "Transfer-Encoding: chunked\r\n\r\n");
        Reject(post + "Content-Length: 0\r\nTransfer-Encoding: chunked\r\n\r\n");
        Reject(post + "Content-Length: 8388609\r\n\r\n");
        Reject(get + "X: " + new string('a', 16382) + "\r\n\r\n");
        var repeated = string.Concat(Enumerable.Repeat("X: a\r\n", 100));
        Check(Input(get + repeated + "\r\n").ReadRequest() != null, "100 header lines");
        Reject(get + repeated + "X: a\r\n\r\n");
        var large = get + string.Concat(Enumerable.Repeat("X: " + new string('a', 16000) + "\r\n", 4));
        large += "Y: " + new string('b', HttpConnection.MaxHeaderBytes - large.Length - 7);
        Check(Input(large + "\r\n\r\n").ReadRequest() != null, "exact aggregate byte limit");
        Reject(large + "b\r\n\r\n");

        foreach (int chunk in new[] { 1, 4096 })
        {
            var input = Input(start + "я" + get + "Connection: keep-alive, close\r\n\r\n", chunk);
            Check(input.ReadRequest() is { Body: "я", KeepAlive: true }, "UTF-8 length in bytes");
            Check(input.ReadRequest() is { Path: "/health", KeepAlive: false }, "next request intact");
            Check(input.ReadRequest() == null, "no replay at end");
        }
        Expire(() => Input(get + "\r\n", 6, 4).ReadRequest());
        Check(Input(start + "{}", start.Length, 14).ReadRequest()?.Body == "{}", "body gets an independent deadline");
        Expire(() => Input(post + "Content-Length: 220\r\n\r\n" + new string('x', 220), 50, 8).ReadRequest());
        var idleClock = new Clock();
        using var source = new Chunks(Encoding.ASCII.GetBytes(get + "\r\n" + get + "\r\n"), idleClock, get.Length + 2, 0);
        var idle = new HttpConnection(source, idleClock);
        Check(idle.ReadRequest() != null, "initial read");
        idleClock.Advance(1000);
        source.Delay = 61;
        Expire(() => idle.ReadRequest());
        using var success = new Chunks(new byte[512], idleClock, 512, 0);
        var normal = new HttpConnection(success, idleClock);
        idleClock.Advance(1000);
        normal.WriteResponse(200, "я", true);
        Check(Encoding.UTF8.GetString(success.ToArray()).Contains("Content-Length: 2\r\n"), "response length in bytes");
        using var buffer = new Chunks(new byte[512], idleClock, 512, 8);
        var output = new HttpConnection(buffer, idleClock);
        Expire(() => output.WriteResponse(200, "{}", true));
        Check(buffer.Writes == 2 && buffer.Position > 0 && !Encoding.ASCII.GetString(buffer.ToArray()).Contains("{}"),
            "partial response not retried");
    }
}
