using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UninstallerTool.Infrastructure;

namespace UninstallerTool.Core
{
    internal sealed class RegistryRestoreResult
    {
        public int Restored { get; set; }

        public List<string> Errors { get; } = new List<string>();
    }

    internal static class RegistryBackupService
    {
        public static RegistryRestoreResult Restore(IEnumerable<string> backupPaths)
        {
            var result = new RegistryRestoreResult();
            var registryTool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "reg.exe");
            if (!File.Exists(registryTool))
            {
                result.Errors.Add("reg.exe was not found");
                return result;
            }

            foreach (var path in (backupPaths ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var fullPath = Path.GetFullPath(path ?? string.Empty);
                    if (!File.Exists(fullPath) || !Safety.IsWithin(fullPath, AppPaths.BackupDirectory) ||
                        Safety.HasReparseComponent(fullPath) ||
                        !string.Equals(Path.GetExtension(fullPath), ".reg", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Errors.Add("Rejected registry backup path: " + path);
                        continue;
                    }

                    var startInfo = new ProcessStartInfo
                    {
                        FileName = registryTool,
                        Arguments = "import " + UninstallCommands.QuoteArgument(fullPath),
                        WorkingDirectory = Path.GetDirectoryName(registryTool),
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using (var process = Process.Start(startInfo))
                    {
                        if (process == null)
                        {
                            result.Errors.Add("Could not start registry import: " + fullPath);
                            continue;
                        }

                        if (!process.WaitForExit(60000))
                        {
                            result.Errors.Add("Registry import timed out: " + fullPath);
                            continue;
                        }

                        if (process.ExitCode == 0)
                        {
                            result.Restored++;
                        }
                        else
                        {
                            result.Errors.Add("reg.exe returned " + process.ExitCode + " for " + fullPath);
                        }
                    }
                }
                catch (Exception exception) when (exception is IOException ||
                                                 exception is UnauthorizedAccessException ||
                                                 exception is ArgumentException ||
                                                 exception is System.ComponentModel.Win32Exception ||
                                                 exception is System.Security.SecurityException)
                {
                    result.Errors.Add((path ?? string.Empty) + ": " + exception.Message);
                }
            }

            return result;
        }
    }
}
