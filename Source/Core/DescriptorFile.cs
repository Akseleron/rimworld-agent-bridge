using System;
using System.IO;

namespace AgentBridge
{
    internal static class DescriptorFile
    {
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
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
    }
}
