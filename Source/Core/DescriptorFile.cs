using System;
using System.IO;
using System.Threading;

namespace AgentBridge
{
    internal static class DescriptorFile
    {
        private static (string path, string json)? owned;

        static DescriptorFile()
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RemoveOwned();
        }

        // Сериализуем замену и проверку владельца между экземплярами игры.
        private static void Exclusive(Action action)
        {
            using var mutex = new Mutex(false, "AgentBridge.Descriptor.v1");
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException("descriptor busy");
            }
            catch (AbandonedMutexException) { /* Владение перешло текущему потоку. */ }
            try { action(); }
            finally { mutex.ReleaseMutex(); }
        }

        internal static void RemoveOwned()
        {
            try
            {
                Exclusive(() =>
                {
                    if (owned is not { } current) return;
                    if (File.Exists(current.path) && File.ReadAllText(current.path) == current.json)
                        File.Delete(current.path);
                    owned = null;
                });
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
                Exclusive(() =>
                {
                    File.Move(temp, path, overwrite: true);
                    owned = (path, json);
                });
            }
            finally { File.Delete(temp); }
        }
    }
}
