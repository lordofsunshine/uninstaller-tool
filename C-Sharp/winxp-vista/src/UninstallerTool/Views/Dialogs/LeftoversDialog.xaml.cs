using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using UninstallerTool.Core;
using UninstallerTool.Infrastructure;
using UninstallerTool.Models;
using UninstallerTool.Theme;
using UninstallerTool.ViewModels;

namespace UninstallerTool.Views.Dialogs
{
    public sealed class LeftoverItem : ViewModelBase
    {
        private bool _isChecked = true;

        public LeftoverItem(string text, string value = null, RegistryEntry entry = null)
        {
            Text = text ?? string.Empty;
            Value = value ?? text ?? string.Empty;
            Entry = entry;
        }

        public string Text { get; }

        public string Value { get; }

        public RegistryEntry Entry { get; }

        public bool IsChecked
        {
            get => _isChecked;
            set => Set(ref _isChecked, value);
        }
    }

    public partial class LeftoversDialog : Window
    {
        private const int AutoCloseDelayMilliseconds = 1500;

        private readonly Leftovers _leftovers;
        private readonly List<LeftoverItem> _fileItems = new List<LeftoverItem>();
        private readonly List<LeftoverItem> _registryItems = new List<LeftoverItem>();
        private bool _busy;
        private bool _cleanupCompleted;
        private string _lastReport = string.Empty;
        private RemovalResult _lastResult;

        public LeftoversDialog(Leftovers leftovers)
        {
            InitializeComponent();
            _leftovers = leftovers ?? new Leftovers();
            Title = _leftovers.ProgramNames.Count > 1
                ? "Cleanup results for " + _leftovers.ProgramNames.Count + " programs"
                : "Leftover Files and Entries";

            foreach (var file in _leftovers.Files)
            {
                var owner = _leftovers.FileOwners.TryGetValue(file, out var name) ? name : string.Empty;
                var label = owner.Length == 0 ? file : owner + "  ·  " + file;
                _fileItems.Add(new LeftoverItem(label, file));
            }

            foreach (var entry in _leftovers.Registry)
            {
                var owner = _leftovers.RegistryOwners.TryGetValue(entry.Path, out var name) ? name : string.Empty;
                var label = owner.Length == 0 ? entry.Path : owner + "  ·  " + entry.Path;
                _registryItems.Add(new LeftoverItem(label, entry.Path, entry));
            }

            BuildSection("Files (" + ItemCount(_fileItems.Count) + ")", _fileItems);
            BuildSection("Registry entries (" + ItemCount(_registryItems.Count) + ")", _registryItems);
            ReportSummary.Text = BuildSearchSummary(_leftovers);
            ReportSummary.Visibility = Visibility.Visible;
            _lastReport = BuildSearchReport(_leftovers);
            ExportButton.Visibility = Visibility.Visible;
            CancelButton.Content = "Close";
            if (!_leftovers.HasItems)
            {
                TitleLabel.Text = "No leftover items found";
            }

            UpdateRemoveButton();
            Closing += OnClosing;
        }

        private static string ItemCount(int count)
        {
            return count == 1 ? "1 item" : count + " items";
        }

        private void BuildSection(string caption, List<LeftoverItem> items)
        {
            if (items.Count == 0)
            {
                return;
            }

            Sections.Children.Add(new TextBlock
            {
                Text = caption,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource(ThemeManager.PrimaryBrushKey),
                Margin = new Thickness(0, 0, 0, 6)
            });

            var list = new ListBox
            {
                Style = (Style)FindResource("ListPanel"),
                ItemTemplate = (DataTemplate)FindResource("LeftoverRow"),
                Height = Math.Min(220, Math.Max(84, items.Count * 34 + 10)),
                Margin = new Thickness(0, 0, 0, 12),
                ItemsSource = items
            };

            foreach (var item in items)
            {
                item.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName == nameof(LeftoverItem.IsChecked))
                    {
                        UpdateRemoveButton();
                    }
                };
            }

            Sections.Children.Add(list);
        }

        private void UpdateRemoveButton()
        {
            RemoveButton.IsEnabled = !_busy && !_cleanupCompleted && SelectedFiles().Count + SelectedRegistry().Count > 0;
        }

        private List<string> SelectedFiles()
        {
            return _fileItems.Where(item => item.IsChecked).Select(item => item.Value).ToList();
        }

        private List<RegistryEntry> SelectedRegistry()
        {
            return _registryItems.Where(item => item.IsChecked).Select(item => item.Entry).ToList();
        }

        private async void OnRemoveClick(object sender, RoutedEventArgs e)
        {
            if (_busy || !RemoveButton.IsEnabled)
            {
                return;
            }

            var files = SelectedFiles();
            var registry = SelectedRegistry();
            var selection = new Leftovers
            {
                ProgramKey = _leftovers.ProgramKey,
                ProgramName = _leftovers.ProgramName,
                Files = files,
                Registry = registry,
                FileOwners = _leftovers.FileOwners,
                RegistryOwners = _leftovers.RegistryOwners,
                ProgramNames = _leftovers.ProgramNames,
                UninstallResults = _leftovers.UninstallResults,
                TimedOut = _leftovers.TimedOut
            };
            selection.SearchErrors.AddRange(_leftovers.SearchErrors);

            SetBusy(true);
            RemovalResult result;
            try
            {
                result = await TaskCompat.Run(() => RemovalService.RemoveLeftovers(selection));
            }
            catch (Exception exception)
            {
                Log.Exception("Cleanup failed", exception);
                SetBusy(false);
                MessageDialog.Show(
                    this,
                    "Cleanup failed",
                    "Could not complete cleanup:" + Environment.NewLine + exception.Message,
                    MessageResult.Ok);
                return;
            }

            _lastResult = result;
            _cleanupCompleted = true;
            _lastReport = BuildReport(result, selection);
            ReportSummary.Text = BuildSummary(result);
            ReportSummary.Visibility = Visibility.Visible;
            TitleLabel.Text = "Cleanup completed";
            CancelButton.Content = "Close";
            ExportButton.Visibility = Visibility.Visible;
            RestoreBackupsButton.Visibility = result.Backups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Sections.IsEnabled = false;
            SetBusy(false);
            RemoveButton.IsEnabled = false;

            if (result.Errors.Count == 0)
            {
                CloseHint.Text = "Cleanup completed successfully. This window closes itself.";
                await TaskEx.Delay(AutoCloseDelayMilliseconds);
                Close();
                return;
            }

            CloseHint.Text = "Some items could not be removed. Review the result before closing this window.";
        }

        private static string BuildSearchSummary(Leftovers leftovers)
        {
            var message = "Found file locations: " + leftovers.Files.Count + Environment.NewLine +
                          "Found registry entries: " + leftovers.Registry.Count + Environment.NewLine +
                          "Uninstall operations in this batch: " + leftovers.UninstallResults.Count;
            if (leftovers.TimedOut)
            {
                message += Environment.NewLine + "The search time limit was reached; some locations may not have been scanned.";
            }

            if (leftovers.SearchErrors.Count > 0)
            {
                message += Environment.NewLine + "Search warnings: " + leftovers.SearchErrors.Count;
            }

            return message;
        }

        private static string BuildSearchReport(Leftovers leftovers)
        {
            var builder = new StringBuilder();
            builder.AppendLine("Uninstaller Tool batch cleanup report");
            builder.AppendLine("Created: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            AppendUninstallResults(builder, leftovers.UninstallResults);
            AppendFoundItems(builder, leftovers);
            AppendSearchWarnings(builder, leftovers);
            return builder.ToString();
        }

        private static void AppendUninstallResults(StringBuilder builder, IEnumerable<UninstallResult> results)
        {
            builder.AppendLine();
            builder.AppendLine("Uninstall operations");
            foreach (var result in results ?? Enumerable.Empty<UninstallResult>())
            {
                builder.AppendLine((result.Success ? "SUCCESS" : "NOT CONFIRMED") + "  " + result.Name +
                    "  exit=" + (result.ExitCode.HasValue ? result.ExitCode.Value.ToString() : "n/a") +
                    "  running=" + result.StillRunning +
                    "  timeout=" + result.TimedOut +
                    "  cancelled=" + result.Cancelled +
                    (result.Message.Length > 0 ? "  " + result.Message : string.Empty));
            }
        }

        private static void AppendFoundItems(StringBuilder builder, Leftovers leftovers)
        {
            builder.AppendLine();
            builder.AppendLine("Found file locations");
            foreach (var file in leftovers.Files)
            {
                var owner = leftovers.FileOwners.TryGetValue(file, out var value) ? value : string.Empty;
                builder.AppendLine((owner.Length > 0 ? owner + "  |  " : string.Empty) + file);
            }

            builder.AppendLine();
            builder.AppendLine("Found registry entries");
            foreach (var entry in leftovers.Registry)
            {
                var owner = leftovers.RegistryOwners.TryGetValue(entry.Path, out var value) ? value : string.Empty;
                builder.AppendLine((owner.Length > 0 ? owner + "  |  " : string.Empty) + entry.Hive + "\\" + entry.Path);
            }
        }

        private static void AppendSearchWarnings(StringBuilder builder, Leftovers leftovers)
        {
            builder.AppendLine();
            builder.AppendLine("Leftover search warnings");
            if (leftovers.TimedOut)
            {
                builder.AppendLine("The shared search time limit was reached.");
            }

            foreach (var warning in leftovers.SearchErrors)
            {
                builder.AppendLine(warning);
            }
        }

        private static string BuildSummary(RemovalResult result)
        {
            return "Removed file locations: " + result.RemovedFiles + Environment.NewLine +
                   "Registry entries removed: " + result.RemovedRegistry + Environment.NewLine +
                   "Locked processes identified: " + result.LockingProcesses.Count + Environment.NewLine +
                   "Errors: " + result.Errors.Count + Environment.NewLine +
                   "Registry backups: " + result.Backups.Count;
        }

        private string BuildReport(RemovalResult result, Leftovers selection)
        {
            var builder = new StringBuilder();
            builder.AppendLine("Uninstaller Tool cleanup report");
            builder.AppendLine("Created: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            builder.AppendLine("Programs: " + string.Join(", ", selection.ProgramNames));
            AppendUninstallResults(builder, selection.UninstallResults);
            AppendFoundItems(builder, _leftovers);
            builder.AppendLine();
            builder.AppendLine("Removed file locations: " + result.RemovedFiles);
            builder.AppendLine("Registry entries removed: " + result.RemovedRegistry);
            builder.AppendLine("Errors: " + result.Errors.Count);
            builder.AppendLine();

            builder.AppendLine("Processes locking selected files");
            foreach (var process in result.LockingProcesses)
            {
                builder.AppendLine(process.ProcessId + "  " + process.ApplicationName +
                                   (process.ServiceName.Length > 0 ? "  [service: " + process.ServiceName + "]" : string.Empty));
            }

            builder.AppendLine();
            builder.AppendLine("Registry backups");
            foreach (var backup in result.Backups)
            {
                builder.AppendLine(backup);
            }

            builder.AppendLine();
            builder.AppendLine("Errors");
            foreach (var error in result.Errors)
            {
                builder.AppendLine(error);
            }

            AppendSearchWarnings(builder, selection);

            return builder.ToString();
        }

        private void OnExportClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_lastReport))
            {
                return;
            }

            var dialog = new SaveFileDialog
            {
                AddExtension = true,
                DefaultExt = ".txt",
                FileName = "UninstallerTool-cleanup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
                Filter = "Text report (*.txt)|*.txt",
                OverwritePrompt = true
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                File.WriteAllText(dialog.FileName, _lastReport, new UTF8Encoding(false));
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                MessageDialog.Show(this, "Could not save report", exception.Message, MessageResult.Ok);
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            TitleLabel.Text = busy
                ? "Removing leftover items…"
                : _cleanupCompleted ? "Cleanup completed" : (_leftovers.HasItems ? "Found leftover items:" : "No leftover items found");
            CancelButton.IsEnabled = !busy;
            RemoveButton.IsEnabled = !busy && !_cleanupCompleted && SelectedFiles().Count + SelectedRegistry().Count > 0;
            ExportButton.IsEnabled = !busy && _lastReport.Length > 0;
            RestoreBackupsButton.IsEnabled = !busy && _lastResult != null && _lastResult.Backups.Count > 0;
        }

        private async void OnRestoreBackupsClick(object sender, RoutedEventArgs e)
        {
            if (_busy || _lastResult == null || _lastResult.Backups.Count == 0)
            {
                return;
            }

            if (!MessageDialog.Confirm(
                this,
                "Restore registry backups",
                "This will import the registry keys and values saved before cleanup. Existing values with the same names may be overwritten. Continue?",
                false))
            {
                return;
            }

            SetBusy(true);
            RegistryRestoreResult restore;
            try
            {
                restore = await TaskCompat.Run(() => RegistryBackupService.Restore(_lastResult.Backups));
            }
            catch (Exception exception)
            {
                Log.Exception("Registry backup restore failed", exception);
                restore = new RegistryRestoreResult();
                restore.Errors.Add(exception.Message);
            }
            finally
            {
                SetBusy(false);
            }

            var message = "Registry backups restored: " + restore.Restored + Environment.NewLine +
                          "Errors: " + restore.Errors.Count;
            if (restore.Errors.Count > 0)
            {
                message += Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, restore.Errors.Take(10));
            }

            MessageDialog.Show(this, "Registry restore result", message, MessageResult.Ok);
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }

            DialogResult = _cleanupCompleted;
            Close();
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (_busy)
            {
                e.Cancel = true;
            }
        }
    }
}
