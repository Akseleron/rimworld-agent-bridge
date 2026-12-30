using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace AgentBridge
{
    internal static class DescriptorFile
    {
        private static readonly object gate = new();
        private static (string path, string json)? owned;

        static DescriptorFile()
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RemoveOwned();
        }

        // Именованный Mutex требует доступа к системному каталогу общей памяти.
        // Пустой файл блокировки оставляем на месте: при замене JSON его inode меняется.
        private static FileStream LockDescriptor(string path)
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            string lockPath = path + ".lock";
            long start = Stopwatch.GetTimestamp();
            while (true)
            {
                try { return new FileStream(lockPath, options); }
                catch (IOException) when (Stopwatch.GetElapsedTime(start).TotalSeconds < 2 && File.Exists(lockPath))
                {
                    Thread.Sleep(20);
                }
            }
        }

        internal static void RemoveOwned()
        {
            try
            {
                lock (gate)
                {
                    if (owned is not { } current) return;
                    using var lease = LockDescriptor(current.path);
                    if (File.Exists(current.path) && File.ReadAllText(current.path) == current.json)
                        File.Delete(current.path);
                    owned = null;
                }
            }
            catch (IOException) { /* Повторная попытка при завершении процесса. */ }
            catch (UnauthorizedAccessException) { /* Каталог мог стать недоступен. */ }
        }

        internal static void Write(string path, string json)
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            string temp = path + "." + Path.GetRandomFileName();
            var stream = new FileStream(temp, options);
            try
            {
                using (stream)
                using (var writer = new StreamWriter(stream)) writer.Write(json);
                lock (gate)
                {
                    using var lease = LockDescriptor(path);
                    File.Move(temp, path, overwrite: true);
                    owned = (path, json);
                }
            }
            finally { File.Delete(temp); }
        }
    }
}
