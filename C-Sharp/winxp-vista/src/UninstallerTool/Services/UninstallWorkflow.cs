using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using UninstallerTool.Core;
using UninstallerTool.Infrastructure;
using UninstallerTool.Models;
using UninstallerTool.ViewModels;
using UninstallerTool.Views.Dialogs;

namespace UninstallerTool.Services
{
    internal sealed class UninstallWorkflow
    {
        private const double LeftoverBudgetSeconds = 40;

        private readonly Window _owner;
        private readonly MainViewModel _viewModel;
        private CancellationTokenSource _cancellation;

        public UninstallWorkflow(Window owner, MainViewModel viewModel)
        {
            _owner = owner;
            _viewModel = viewModel;
        }

        public void Cancel()
        {
            try
            {
                _cancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public async Task<bool> RunAsync(IList<ProgramEntry> programs, bool silent)
        {
            if (!EnsureAdministrator())
            {
                return false;
            }

            _cancellation?.Dispose();
            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _viewModel.SetBusy(true);
            _viewModel.SetProgress(true, false, 0, programs == null ? 0 : programs.Count);
            _viewModel.SetStatusMessage("Preparing uninstall operations…");

            UninstallSummary summary = null;
            try
            {
                var accepted = ConfirmUninstallerTrust(programs, silent);
                if (accepted.Count == 0)
                {
                    _viewModel.SetStatusMessage("No approved uninstallers to run");
                    return false;
                }

                var ready = await ConfirmRunningAsync(accepted, token).ConfigureAwait(true);
                if (ready == null || token.IsCancellationRequested)
                {
                    return false;
                }

                if (ready.Count == 0)
                {
                    _viewModel.SetStatusMessage("Nothing left to uninstall");
                    return false;
                }

                _viewModel.SetProgress(true, false, 0, ready.Count);
                _viewModel.SetStatusMessage("Starting the uninstaller…");

                var progress = new ProgressCompat<UninstallProgress>(OnProgress);
                var stats = new ProgressCompat<string>(_viewModel.AppendStatusMessage);
                var runner = new UninstallRunner();
                summary = await runner.RunAsync(ready, silent, progress, stats, token).ConfigureAwait(true);

                if (summary.Uninstalled.Count > 0)
                {
                    StoreApps.InvalidateCache();
                    await ReviewLeftoversAsync(summary, token).ConfigureAwait(true);
                }
                else if (summary.Results.Any(item => item.Cancelled || item.TimedOut))
                {
                    _viewModel.SetStatusMessage("Uninstallation was cancelled or timed out; no cleanup was started");
                }
                else
                {
                    _viewModel.SetStatusMessage("No programs were uninstalled");
                }

                if (summary.RebootRequired.Count > 0)
                {
                    var names = string.Join(Environment.NewLine, summary.RebootRequired.Take(10));
                    MessageDialog.Show(
                        _owner,
                        "Restart required",
                        "These programs requested a restart to finish removal:" + Environment.NewLine + Environment.NewLine +
                        names + Environment.NewLine + Environment.NewLine +
                        "Please restart Windows when convenient.",
                        MessageResult.Ok);
                }

                return summary.Uninstalled.Count > 0;
            }
            catch (OperationCanceledException)
            {
                _viewModel.SetStatusMessage("Cancellation requested. Running installers were not force-terminated.");
                return summary != null && summary.Uninstalled.Count > 0;
            }
            catch (Exception exception)
            {
                Log.Exception("Uninstall failed", exception);
                MessageDialog.Show(_owner, "Uninstall error", exception.Message, MessageResult.Ok);
                _viewModel.SetStatusMessage("Uninstallation failed");
                return summary != null && summary.Uninstalled.Count > 0;
            }
            finally
            {
                _viewModel.SetBusy(false);
                _viewModel.SetProgress(false, false, 0, 1);
                _viewModel.SetStatusMessage(null);
                _cancellation?.Dispose();
                _cancellation = null;
            }
        }

        private List<ProgramEntry> ConfirmUninstallerTrust(IList<ProgramEntry> programs, bool silent)
        {
            var accepted = new List<ProgramEntry>();
            foreach (var program in programs ?? new ProgramEntry[0])
            {
                if (ProcessService.ContainsCurrentProcess(program))
                {
                    var message = "The selected program contains the running Uninstaller Tool executable and cannot uninstall itself while it is open.";
                    Log.Warn(message);
                    _viewModel.SetStatus(program.Key, ProgramStatus.Error);
                    _viewModel.SetStatusMessage(message);
                    continue;
                }

                if (program.IsStoreApp)
                {
                    accepted.Add(program);
                    continue;
                }

                var command = UninstallCommands.BuildUninstallCommand(program, silent);
                var executable = command.Count == 0
                    ? string.Empty
                    : UninstallCommands.ResolveExecutable(command[0]);
                if (executable.Length == 0)
                {
                    var message = silent
                        ? "No verified silent uninstall command is available for " + program.Name + ". The program was skipped."
                        : "The registered uninstall executable could not be found at its exact path for " + program.Name + ". The program was skipped.";
                    Log.Warn(message);
                    _viewModel.SetStatusMessage(message);
                    continue;
                }

                if (Safety.HasReparseComponent(executable))
                {
                    Log.Warn("Skipped an uninstaller whose path contains a reparse point: " + executable);
                    _viewModel.SetStatusMessage("The uninstall executable is inside a linked or inaccessible path. The program was skipped.");
                    continue;
                }

                accepted.Add(program);
            }

            return accepted;
        }

        private void OnProgress(UninstallProgress progress)
        {
            _viewModel.SetProgress(true, false, progress.Done, Math.Max(1, progress.Total));
            if (progress.ProgramKey.Length > 0)
            {
                _viewModel.SetStatus(progress.ProgramKey, progress.Status);
            }

            if (progress.Message.Length > 0)
            {
                _viewModel.SetStatusMessage(progress.Message);
            }
        }

        private async Task ReviewLeftoversAsync(UninstallSummary summary, CancellationToken token)
        {
            if (summary.Uninstalled.Count == 0)
            {
                return;
            }

            _viewModel.SetProgress(true, true, 0, 1);
            _viewModel.SetStatusMessage("Checking for leftover files and registry entries…");

            var combined = new Leftovers
            {
                ProgramName = summary.Uninstalled.Count == 1
                    ? summary.Uninstalled[0].Name
                    : summary.Uninstalled.Count + " programs",
                ProgramNames = summary.Uninstalled.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                UninstallResults = summary.Results.ToList()
            };

            var clock = Stopwatch.StartNew();
            var protectedPrograms = new List<ProgramEntry>();
            RegistrySnapshot snapshot = null;
            try
            {
                var registryPrograms = await TaskCompat.Run(
                    () => RegistryScanner.ScanInstalledPrograms().ToList(),
                    token).ConfigureAwait(true);
                var remainingPrograms = _viewModel.AllPrograms
                    .Concat(registryPrograms)
                    .Where(item => !summary.Uninstalled.Any(removed =>
                        string.Equals(removed.Key, item.Key, StringComparison.Ordinal)))
                    .GroupBy(item => item.Key, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .ToList();
                protectedPrograms = remainingPrograms;
                snapshot = await TaskCompat.Run(
                    () => RegistrySnapshot.Build(registryPrograms),
                    token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                combined.TimedOut = true;
                combined.SearchErrors.Add("Registry snapshot was cancelled");
            }
            catch (Exception exception)
            {
                Log.Exception("Registry snapshot failed", exception);
                combined.SearchErrors.Add("Registry snapshot failed: " + exception.Message);
            }

            for (var index = 0; index < summary.Uninstalled.Count; index++)
            {
                var program = summary.Uninstalled[index];
                var programsRemaining = summary.Uninstalled.Count - index;
                var secondsRemaining = Math.Max(0, LeftoverBudgetSeconds - clock.Elapsed.TotalSeconds);
                var remaining = secondsRemaining / programsRemaining;
                if (remaining <= 0)
                {
                    combined.TimedOut = true;
                    combined.SearchErrors.Add("The shared leftover search budget was exhausted before " + program.Name);
                    break;
                }

                try
                {
                    var current = program;
                    var currentSnapshot = snapshot;
                    var result = await TaskCompat.Run(
                        () => LeftoverSearch.Search(
                            current,
                            currentSnapshot,
                            remaining,
                            () => token.IsCancellationRequested,
                            protectedPrograms),
                        token).ConfigureAwait(true);

                    combined.TimedOut |= result.TimedOut;
                    foreach (var file in result.Files)
                    {
                        var key = Safety.NormalizePath(file);
                        if (key.Length == 0)
                        {
                            continue;
                        }

                        var existing = combined.Files.FirstOrDefault(item =>
                            string.Equals(Safety.NormalizePath(item), key, StringComparison.OrdinalIgnoreCase));
                        if (existing == null)
                        {
                            combined.Files.Add(file);
                            existing = file;
                        }

                        AddOwner(combined.FileOwners, existing, program.Name);
                    }

                    foreach (var entry in result.Registry)
                    {
                        var existing = combined.Registry.FirstOrDefault(item =>
                            string.Equals(item.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
                        if (existing == null)
                        {
                            combined.Registry.Add(entry);
                            existing = entry;
                        }

                        AddOwner(combined.RegistryOwners, existing.Path, program.Name);
                    }

                    combined.SearchErrors.AddRange(result.SearchErrors);
                    if (token.IsCancellationRequested)
                    {
                        combined.TimedOut = true;
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    combined.TimedOut = true;
                    combined.SearchErrors.Add("Leftover search was cancelled for " + program.Name);
                    break;
                }
                catch (Exception exception)
                {
                    Log.Exception("Leftover search failed for " + program.Name, exception);
                    combined.SearchErrors.Add(program.Name + ": " + exception.Message);
                }
            }

            combined.Files = combined.Files
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToList();
            combined.Registry = combined.Registry
                .OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _viewModel.SetStatusMessage(combined.HasItems
                ? "Leftover items found across the selected programs"
                : combined.TimedOut ? "No leftovers were identified before the search time limit" : "No leftovers found");
            if (combined.SearchErrors.Count > 0)
            {
                Log.Warn(string.Join(" | ", combined.SearchErrors));
            }

            if (!combined.HasItems)
            {
                return;
            }

            var dialog = new LeftoversDialog(combined) { Owner = _owner };
            dialog.ShowDialog();
        }

        private static void AddOwner(IDictionary<string, string> owners, string key, string owner)
        {
            if (!owners.TryGetValue(key, out var current))
            {
                owners[key] = owner;
                return;
            }

            if (!current.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries)
                .Contains(owner, StringComparer.OrdinalIgnoreCase))
            {
                owners[key] = current + "; " + owner;
            }
        }

        private bool EnsureAdministrator()
        {
            if (Elevation.IsAdmin())
            {
                return true;
            }

            Log.Warn("The application is not running with administrator rights");
            MessageDialog.Show(
                _owner,
                "Administrator rights required",
                "Administrator rights are required to uninstall programs." + Environment.NewLine + Environment.NewLine +
                "Close the application, then start it with \"Run as administrator\".",
                MessageResult.Ok);
            _viewModel.SetStatusMessage("Administrator rights are required to uninstall programs");
            return false;
        }

        private async Task<List<ProgramEntry>> ConfirmRunningAsync(IList<ProgramEntry> programs, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var processScan = TaskCompat.Run(() => ProcessService.BatchFindRunning(programs), token);
            var serviceScan = TaskCompat.Run(() => (programs ?? new ProgramEntry[0])
                .ToDictionary(item => item.Key, ServiceControlService.FindRunningServices, StringComparer.Ordinal), token);
            await TaskCompat.WhenAll(processScan, serviceScan).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();

            var processSnapshot = processScan.Result;
            var serviceSnapshot = serviceScan.Result;
            var ready = new List<ProgramEntry>();

            foreach (var program in programs ?? new ProgramEntry[0])
            {
                token.ThrowIfCancellationRequested();
                processSnapshot.TryGetValue(program.Key, out var processes);
                serviceSnapshot.TryGetValue(program.Key, out var services);
                processes = processes ?? new List<ProcessEntry>();
                services = services ?? new List<ServiceInfo>();

                if (processes.Count == 0 && services.Count == 0)
                {
                    ready.Add(program);
                    continue;
                }

                var lines = processes.Take(10)
                    .Select(entry => "PID " + entry.Pid + "  -  " + entry.Name)
                    .Concat(services.Select(service => "Service: " + service.DisplayName + " (" + service.Name + ")"))
                    .ToList();
                var answer = MessageDialog.Show(
                    _owner,
                    "Program is running",
                    program.Name + " is currently using related files:" + Environment.NewLine + Environment.NewLine +
                    string.Join(Environment.NewLine, lines) + Environment.NewLine + Environment.NewLine +
                    "Stop its services and close related processes, then continue?",
                    MessageResult.Yes,
                    MessageResult.No,
                    MessageResult.Cancel);

                if (answer == MessageResult.Cancel)
                {
                    return null;
                }

                if (answer == MessageResult.No)
                {
                    Log.Info("Skipped " + program.Name + " because related processes or services are running");
                    continue;
                }

                if (services.Count > 0)
                {
                    var serviceErrors = await TaskCompat.Run(() => ServiceControlService.StopServices(services, TimeSpan.FromSeconds(12)), token)
                        .ConfigureAwait(true);
                    foreach (var error in serviceErrors)
                    {
                        Log.Warn("Could not stop service for " + program.Name + ": " + error);
                    }
                }

                if (processes.Count > 0)
                {
                    var killResult = await TaskCompat.Run(() => ProcessService.KillProcesses(processes), token)
                        .ConfigureAwait(true);
                    foreach (var error in killResult.Errors)
                    {
                        Log.Warn("Could not close process for " + program.Name + ": " + error);
                    }
                }

                List<ProcessEntry> remainingProcesses = new List<ProcessEntry>();
                List<ServiceInfo> remainingServices = new List<ServiceInfo>();
                for (var attempt = 0; attempt < 10; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    await TaskEx.Delay(500, token).ConfigureAwait(true);
                    var processCheck = TaskCompat.Run(() => ProcessService.FindRunning(program), token);
                    var serviceCheck = TaskCompat.Run(() => ServiceControlService.FindRunningServices(program), token);
                    await TaskCompat.WhenAll(processCheck, serviceCheck).ConfigureAwait(true);
                    remainingProcesses = processCheck.Result;
                    remainingServices = serviceCheck.Result;
                    if (remainingProcesses.Count == 0 && remainingServices.Count == 0)
                    {
                        break;
                    }
                }

                if (remainingProcesses.Count > 0 || remainingServices.Count > 0)
                {
                    MessageDialog.Show(
                        _owner,
                        "Program is still running",
                        program.Name + " is still using files or a service restarted. This program will be skipped.",
                        MessageResult.Ok);
                    continue;
                }

                ready.Add(program);
            }

            return ready;
        }
    }
}
