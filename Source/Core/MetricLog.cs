using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

namespace AgentBridge
{
    // Только этот поток владеет файлами. Очередь и ротация ограничены независимо от скорости диска.
    internal sealed class MetricLog
    {
        internal const int Capacity = 32, FileCount = 4, FileBytes = 8 * 1024 * 1024;
        private readonly BlockingCollection<string> queue = new BlockingCollection<string>(Capacity);
        private readonly Thread worker;
        private readonly string directory;
        private readonly int maxBytes;
        private long written, dropped;
        private volatile string? failure;
        internal string? Failure => failure;
        internal long Written => Interlocked.Read(ref written);
        internal long Dropped => Interlocked.Read(ref dropped);
        internal bool Finished => !worker.IsAlive;

        internal MetricLog(string directory, int maxBytes = FileBytes)
        {
            this.directory = directory; this.maxBytes = maxBytes;
            worker = new Thread(Write) { IsBackground = true, Name = "AgentBridge TPS log", Priority = ThreadPriority.BelowNormal };
            worker.Start();
        }

        internal bool Enqueue(string json)
        {
            if (Encoding.UTF8.GetByteCount(json) > 64 * 1024 || queue.IsAddingCompleted || failure != null || !queue.TryAdd(json))
            { Interlocked.Increment(ref dropped); return false; }
            return true;
        }

        internal void Complete() => queue.CompleteAdding();
        internal bool Join(int milliseconds) => worker.Join(milliseconds);

        private void Write()
        {
            StreamWriter? writer = null;
            try
            {
                Directory.CreateDirectory(directory);
                int slot = 0;
                DateTime newest = DateTime.MinValue;
                for (int i = 0; i < FileCount; i++)
                {
                    string path = Path.Combine(directory, "tps-" + i + ".jsonl");
                    if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > newest)
                    { slot = i; newest = File.GetLastWriteTimeUtc(path); }
                }
                string current = Path.Combine(directory, "tps-" + slot + ".jsonl");
                long bytes = File.Exists(current) ? new FileInfo(current).Length : 0;
                writer = new StreamWriter(new FileStream(current, FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                foreach (string line in queue.GetConsumingEnumerable())
                {
                    int size = Encoding.UTF8.GetByteCount(line) + 1;
                    if (bytes + size > maxBytes)
                    {
                        writer.Dispose();
                        slot = (slot + 1) % FileCount;
                        current = Path.Combine(directory, "tps-" + slot + ".jsonl");
                        writer = new StreamWriter(new FileStream(current, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                        bytes = 0;
                    }
                    writer.Write(line); writer.Write('\n'); writer.Flush();
                    bytes += size; Interlocked.Increment(ref written);
                }
            }
            catch (Exception error) { failure = error.GetType().Name + ": " + error.Message; }
            finally { try { writer?.Dispose(); } catch (Exception error) { failure ??= error.GetType().Name + ": " + error.Message; } }
        }
    }
}
