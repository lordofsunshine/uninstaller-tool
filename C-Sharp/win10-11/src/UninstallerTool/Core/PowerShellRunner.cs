using System;
using System.Diagnostics;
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

        public int ExitCode { get; }

        public string Output { get; }

        public string Error { get; }

        public bool TimedOut { get; }

        public bool Cancelled { get; }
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
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var process = new Process { StartInfo = startInfo })
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException("Could not start PowerShell");
                }

                var outputTask = process.StandardOutput.ReadToEndAsync();
                var errorTask = process.StandardError.ReadToEndAsync();
                var deadline = DateTime.UtcNow + timeout;

                while (!process.HasExited && DateTime.UtcNow < deadline && !token.IsCancellationRequested)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                }

                if (!process.HasExited)
                {
                    var cancelled = token.IsCancellationRequested;
                    TryClose(process);
                    if (process.WaitForExit(2000))
                    {
                        var timedOutOutput = await outputTask.ConfigureAwait(false);
                        var timedOutError = await errorTask.ConfigureAwait(false);
                        return new PowerShellResult(
                            process.ExitCode,
                            timedOutOutput,
                            timedOutError,
                            !cancelled,
                            cancelled);
                    }

                    Observe(outputTask);
                    Observe(errorTask);
                    return new PowerShellResult(
                        -1,
                        string.Empty,
                        cancelled
                            ? "Cancellation requested. PowerShell remains running and was not force-terminated."
                            : "PowerShell exceeded the time limit and remains running; it was not force-terminated.",
                        !cancelled,
                        cancelled);
                }

                var output = await outputTask.ConfigureAwait(false);
                var error = await errorTask.ConfigureAwait(false);
                return new PowerShellResult(process.ExitCode, output, error);
            }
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

        private static void Observe(Task task)
        {
            task.ContinueWith(completed =>
            {
                var ignored = completed.Exception;
            }, TaskContinuationOptions.OnlyOnFaulted);
        }
    }
}
