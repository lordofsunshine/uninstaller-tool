using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UninstallerTool.Infrastructure;

namespace UninstallerTool.Core
{
    internal sealed class PowerShellResult
    {
        public PowerShellResult(int exitCode, string output, string error, bool timedOut = false, bool cancelled = false)
        {
            ExitCode = exitCode;
            Output = output ?? string.Empty;
            Error = error ?? string.Empty;
            TimedOut = timedOut;
            Cancelled = cancelled;
        }

        public int ExitCode { get; private set; }

        public string Output { get; private set; }

        public string Error { get; private set; }

        public bool TimedOut { get; private set; }

        public bool Cancelled { get; private set; }
    }

    internal static class PowerShellRunner
    {
        public static string EncodeCommand(string script)
        {
            var text = "[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false); " +
                       "$OutputEncoding = New-Object System.Text.UTF8Encoding($false); " +
                       (script ?? string.Empty);
            return Convert.ToBase64String(Encoding.Unicode.GetBytes(text));
        }

        public static async Task<PowerShellResult> RunAsync(string script, TimeSpan timeout, CancellationToken token)
        {
            var executable = UninstallCommands.PowerShellPath();
            if (string.IsNullOrWhiteSpace(executable))
            {
                throw new InvalidOperationException("Windows PowerShell was not found");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + EncodeCommand(script),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var process = new Process { StartInfo = startInfo })
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException("Could not start PowerShell");
                }

                using (var outputReader = new StreamReader(process.StandardOutput.BaseStream, Encoding.UTF8, true))
                using (var errorReader = new StreamReader(process.StandardError.BaseStream, Encoding.UTF8, true))
                {
                    var outputTask = TaskCompat.Run(() => outputReader.ReadToEnd());
                    var errorTask = TaskCompat.Run(() => errorReader.ReadToEnd());
                    var deadline = DateTime.UtcNow + timeout;

                    while (!process.HasExited && DateTime.UtcNow < deadline && !token.IsCancellationRequested)
                    {
                        await TaskEx.Delay(100).ConfigureAwait(false);
                    }

                    if (!process.HasExited)
                    {
                        var cancelled = token.IsCancellationRequested;
                        TryClose(process);
                        Observe(outputTask);
                        Observe(errorTask);
                        return new PowerShellResult(
                            -1,
                            string.Empty,
                            cancelled
                                ? "Cancellation requested. PowerShell was not force-terminated."
                                : "PowerShell exceeded the time limit and was not force-terminated.",
                            !cancelled,
                            cancelled);
                    }

                    var output = await outputTask.ConfigureAwait(false);
                    var error = await errorTask.ConfigureAwait(false);
                    return new PowerShellResult(process.ExitCode, output, error);
                }
            }
        }

        private static void Observe(Task task)
        {
            task.ContinueWith(
                completed =>
                {
                    var ignored = completed.Exception;
                },
                TaskContinuationOptions.OnlyOnFaulted);
        }

        private static void TryClose(Process process)
        {
            try
            {
                if (process.MainWindowHandle != IntPtr.Zero)
                {
                    process.CloseMainWindow();
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }
    }
}
