using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UninstallerTool.Infrastructure;
using UninstallerTool.Models;

namespace UninstallerTool.Core
{
    internal sealed class UninstallRunner
    {
        private const int SilentTimeoutSeconds = 600;
        private const int InteractiveTimeoutSeconds = 1800;
        private const int PollMilliseconds = 250;
        private const int CancellationGraceSeconds = 5;
        private const int MsiRetryCount = 3;

        private sealed class ExecutionOutcome
        {
            public int? ExitCode;
            public bool StillRunning;
            public bool TimedOut;
            public bool Cancelled;
            public string Message = string.Empty;
        }

        public async Task<UninstallSummary> RunAsync(
            IList<ProgramEntry> programs,
            bool silent,
            IProgress<UninstallProgress> progress,
            IProgress<string> stats,
            CancellationToken token)
        {
            var summary = new UninstallSummary();
            var total = programs == null ? 0 : programs.Count;
            if (total == 0)
            {
                return summary;
            }

            for (var index = 0; index < total; index++)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                var program = programs[index];
                progress?.Report(new UninstallProgress
                {
                    Done = index,
                    Total = total,
                    ProgramKey = program.Key,
                    Status = ProgramStatus.Running,
                    Message = "Uninstalling " + program.Name + "…"
                });

                UninstallResult outcome;
                try
                {
                    outcome = program.IsStoreApp
                        ? await RunStoreAsync(program, token).ConfigureAwait(false)
                        : await RunClassicAsync(program, silent, progress, stats, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    outcome = Failure("Uninstall cancelled. The running installer was not force-terminated.");
                    outcome.Cancelled = true;
                }
                catch (TimeoutException exception)
                {
                    outcome = Failure(exception.Message);
                    outcome.TimedOut = true;
                }
                catch (FileNotFoundException exception)
                {
                    outcome = Failure(exception.Message);
                }
                catch (IOException exception)
                {
                    Log.Warn("Could not uninstall " + program.Name + ": " + exception.Message);
                    outcome = Failure(exception.Message);
                }
                catch (InvalidOperationException exception)
                {
                    Log.Warn("Could not uninstall " + program.Name + ": " + exception.Message);
                    outcome = Failure(exception.Message);
                }
                catch (Exception exception)
                {
                    Log.Exception("Unexpected uninstall error for " + program.Name, exception);
                    outcome = Failure(exception.Message.Length > 0 ? exception.Message : exception.GetType().Name);
                }

                if (token.IsCancellationRequested)
                {
                    outcome.Success = false;
                    outcome.Cancelled = true;
                    if (outcome.Message.Length == 0)
                    {
                        outcome.Message = "Uninstall cancelled. The running installer was not force-terminated.";
                    }
                }

                outcome.ProgramKey = program.Key;
                outcome.Name = program.Name;
                summary.Results.Add(outcome);

                if (outcome.Success)
                {
                    if (outcome.RebootRequired)
                    {
                        summary.RebootRequired.Add(program.Name);
                    }

                    if (!outcome.StillRunning)
                    {
                        summary.Uninstalled.Add(program);
                        if (outcome.Message.Length == 0)
                        {
                            outcome.Message = outcome.AlreadyAbsent
                                ? program.Name + " was already uninstalled"
                                : program.Name + " was uninstalled";
                        }
                    }
                    else if (outcome.Message.Length == 0)
                    {
                        outcome.Message = "The uninstaller is still running; removal has not been confirmed";
                    }
                }
                else if (outcome.Message.Length == 0)
                {
                    outcome.Message = outcome.ExitCode.HasValue
                        ? UninstallCommands.ExitCodeDescription(
                            program.IsStoreApp ? null : UninstallCommands.BuildUninstallCommand(program, false),
                            outcome.ExitCode.Value)
                        : "Could not uninstall " + program.Name;
                }

                Log.Info(string.Format(
                    "{0}: success={1} code={2} running={3} message={4}",
                    program.Name,
                    outcome.Success,
                    outcome.ExitCode,
                    outcome.StillRunning,
                    outcome.Message));

                progress?.Report(new UninstallProgress
                {
                    Done = index + 1,
                    Total = total,
                    ProgramKey = program.Key,
                    Status = outcome.Success ? ProgramStatus.Success : ProgramStatus.Error,
                    Message = outcome.Message
                });

                stats?.Report(string.Empty);
            }

            return summary;
        }

        private async Task<UninstallResult> RunClassicAsync(
            ProgramEntry program,
            bool silent,
            IProgress<UninstallProgress> progress,
            IProgress<string> stats,
            CancellationToken token)
        {
            var installerType = UninstallCommands.DetectInstallerType(program);
            var arguments = UninstallCommands.BuildUninstallCommand(program, silent);
            if (arguments.Count == 0)
            {
                var detail = installerType == InstallerType.Unknown
                    ? "The installer type is unknown and no verified silent command is available. Disable Silent mode to run the original command."
                    : "This installer type has no verified silent command. Disable Silent mode to run the original command.";
                return Failure(detail);
            }

            if (!UninstallCommands.CommandExists(arguments))
            {
                throw new FileNotFoundException("The uninstall executable was not found at its registered path for " + program.Name);
            }

            var timeout = TimeSpan.FromSeconds(silent ? SilentTimeoutSeconds : InteractiveTimeoutSeconds);
            var attempt = 0;
            ExecutionOutcome execution;

            while (true)
            {
                execution = await ExecuteAsync(arguments, timeout, stats, token, silent).ConfigureAwait(false);
                if (!UninstallCommands.IsMsiBusy(arguments, execution.ExitCode ?? int.MinValue) ||
                    attempt >= MsiRetryCount || token.IsCancellationRequested || execution.StillRunning)
                {
                    break;
                }

                attempt++;
                var retryDelay = TimeSpan.FromSeconds(attempt * 5);
                Log.Warn("Windows Installer is busy; retry " + attempt + " of " + MsiRetryCount + " after " + retryDelay.TotalSeconds + " seconds");
                await TaskEx.Delay(retryDelay, token).ConfigureAwait(false);
            }

            if (!execution.ExitCode.HasValue)
            {
                return new UninstallResult
                {
                    Success = false,
                    StillRunning = execution.StillRunning,
                    TimedOut = execution.TimedOut,
                    Cancelled = execution.Cancelled,
                    Message = execution.Message
                };
            }

            var code = execution.ExitCode.Value;
            var alreadyAbsent = UninstallCommands.IsAlreadyUninstalled(arguments, code);
            var success = UninstallCommands.ExitCodeSucceeded(arguments, code) || UninstallCommands.IsRebootCode(code);
            var message = execution.Message;

            if (UninstallCommands.IsCancellationCode(arguments, code))
            {
                success = false;
                message = UninstallCommands.ExitCodeDescription(arguments, code);
            }
            else if (!success)
            {
                message = UninstallCommands.ExitCodeDescription(arguments, code);
            }

            if (success && !alreadyAbsent && !execution.StillRunning && program.RegistrySubkey.Length > 0)
            {
                await TaskEx.Delay(750).ConfigureAwait(false);
                var remains = await TaskCompat.Run(() => RegistryScanner.IsProgramRegistered(program)).ConfigureAwait(false);
                if (remains)
                {
                    success = false;
                    message = "The uninstaller returned success, but its uninstall registry entry is still present. Removal is not confirmed.";
                }
            }

            if (execution.TimedOut || execution.Cancelled || execution.StillRunning)
            {
                success = false;
                if (!string.IsNullOrWhiteSpace(execution.Message))
                {
                    message = execution.Message;
                }
            }

            if (alreadyAbsent && !execution.TimedOut && !execution.Cancelled && !execution.StillRunning)
            {
                message = "The product was already uninstalled";
            }

            return new UninstallResult
            {
                Success = success,
                ExitCode = code,
                RebootRequired = UninstallCommands.IsRebootCode(code),
                StillRunning = execution.StillRunning,
                AlreadyAbsent = alreadyAbsent,
                TimedOut = execution.TimedOut,
                Cancelled = execution.Cancelled,
                Message = message
            };
        }

        private async Task<UninstallResult> RunStoreAsync(ProgramEntry program, CancellationToken token)
        {
            if (!StoreApps.IsValidPackageFullName(program.PackageFullName))
            {
                return Failure("The Store package identifier is invalid");
            }

            var script = StoreApps.BuildRemovalScript(program.PackageFullName);
            var result = await PowerShellRunner
                .RunAsync(script, TimeSpan.FromSeconds(SilentTimeoutSeconds), token)
                .ConfigureAwait(false);

            return new UninstallResult
            {
                Success = result.ExitCode == 0 && !result.TimedOut && !result.Cancelled,
                ExitCode = result.ExitCode,
                TimedOut = result.TimedOut,
                Cancelled = result.Cancelled,
                Message = result.Cancelled
                    ? "Store removal was cancelled"
                    : result.TimedOut
                        ? "Store removal exceeded the time limit"
                        : result.ExitCode == 0 ? string.Empty : result.Error.Trim()
            };
        }

        private async Task<ExecutionOutcome> ExecuteAsync(
            List<string> arguments,
            TimeSpan timeout,
            IProgress<string> stats,
            CancellationToken token,
            bool silent)
        {
            var workingDirectory = arguments.Count > 0
                ? Path.GetDirectoryName(arguments[0])
                : string.Empty;
            if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
            {
                workingDirectory = Path.GetDirectoryName(UninstallCommands.ResolveExecutable(arguments[0]));
            }

            if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
            {
                workingDirectory = Environment.CurrentDirectory;
            }

            var prepared = UninstallCommands.PrepareProcessArguments(arguments);
            var executable = prepared[0];

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = UninstallCommands.QuoteCommandLine(prepared.Skip(1)),
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = silent,
                WindowStyle = silent ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
            };

            Log.Info("Starting uninstaller: " + UninstallCommands.QuoteCommandLine(prepared));
            using (var job = ProcessJob.Start(startInfo))
            {
                var clock = Stopwatch.StartNew();
                var lastStats = 0d;
                var lastActiveCount = uint.MaxValue;

                while (true)
                {
                    uint active;
                    try
                    {
                        active = job.ActiveProcessCount;
                    }
                    catch (System.ComponentModel.Win32Exception exception)
                    {
                        Log.Warn("Could not query the uninstaller process job: " + exception.Message);
                        active = job.RootHasExited ? 0u : 1u;
                    }

                    if (active == 0)
                    {
                        var exitCode = job.RootExitCode;
                        return new ExecutionOutcome { ExitCode = exitCode };
                    }

                    if (token.IsCancellationRequested)
                    {
                        job.RequestGracefulClose();
                        var graceDeadline = DateTime.UtcNow.AddSeconds(CancellationGraceSeconds);
                        while (DateTime.UtcNow < graceDeadline)
                        {
                            await TaskEx.Delay(PollMilliseconds).ConfigureAwait(false);
                            try
                            {
                                if (job.ActiveProcessCount == 0)
                                {
                                    break;
                                }
                            }
                            catch (System.ComponentModel.Win32Exception)
                            {
                                break;
                            }
                        }

                        var stillActive = true;
                        try
                        {
                            stillActive = job.ActiveProcessCount > 0;
                        }
                        catch (System.ComponentModel.Win32Exception)
                        {
                        }

                        return new ExecutionOutcome
                        {
                            ExitCode = job.RootHasExited ? (int?)job.RootExitCode : null,
                            StillRunning = stillActive,
                            Cancelled = true,
                            Message = stillActive
                                ? "Cancellation requested. The installer remains running and was not force-terminated."
                                : "Uninstall cancelled."
                        };
                    }

                    if (clock.Elapsed >= timeout)
                    {
                        return new ExecutionOutcome
                        {
                            ExitCode = job.RootHasExited ? (int?)job.RootExitCode : null,
                            StillRunning = true,
                            TimedOut = true,
                            Message = "The uninstaller exceeded the time limit. Its process group was left running to avoid interrupting an installation transaction."
                        };
                    }

                    if (clock.Elapsed.TotalSeconds - lastStats >= 1.5)
                    {
                        lastStats = clock.Elapsed.TotalSeconds;
                        if (active != lastActiveCount)
                        {
                            lastActiveCount = active;
                        }

                        stats?.Report(string.Format(
                            "Elapsed: {0:0} s   |   Active uninstaller processes: {1}   |   Memory: {2:0.0} MB",
                            clock.Elapsed.TotalSeconds,
                            active,
                            job.RootWorkingSetMb));
                    }

                    await TaskEx.Delay(PollMilliseconds).ConfigureAwait(false);
                }
            }
        }

        private static UninstallResult Failure(string message)
        {
            return new UninstallResult { Success = false, Message = message ?? string.Empty };
        }
    }
}
