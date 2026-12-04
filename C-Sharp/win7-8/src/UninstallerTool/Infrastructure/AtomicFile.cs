using System;
using System.IO;

namespace UninstallerTool.Infrastructure
{
    internal static class AtomicFile
    {
        public static void Write(string path, Action<Stream> write)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A destination path is required", nameof(path));
            }

            if (write == null)
            {
                throw new ArgumentNullException(nameof(write));
            }

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
            var preserveBackup = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(stream);
                    stream.Flush(true);
                }

                if (!File.Exists(path))
                {
                    File.Move(temporary, path);
                    return;
                }

                try
                {
                    File.Replace(temporary, path, null);
                    return;
                }
                catch (PlatformNotSupportedException)
                {
                }
                catch (NotSupportedException)
                {
                }
                catch (IOException)
                {
                }

                File.Move(path, backup);
                try
                {
                    File.Move(temporary, path);
                    TryDelete(backup);
                }
                catch
                {
                    if (!File.Exists(path) && File.Exists(backup))
                    {
                        try
                        {
                            File.Move(backup, path);
                        }
                        catch
                        {
                            preserveBackup = true;
                        }
                    }
                    else if (File.Exists(backup))
                    {
                        preserveBackup = true;
                    }

                    throw;
                }
            }
            finally
            {
                TryDelete(temporary);
                if (!preserveBackup)
                {
                    TryDelete(backup);
                }
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (System.Security.SecurityException)
            {
            }
        }
    }
}
