using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UninstallerTool.Core;
using UninstallerTool.Infrastructure;
using UninstallerTool.Models;
using UninstallerTool.Theme;

namespace UninstallerTool.Views.Dialogs
{
    public partial class DiskSpaceDialog : Window
    {
        private readonly List<ProgramEntry> _programs;
        private readonly Dictionary<string, long> _sizes;
        private readonly HashSet<string> _measured = new HashSet<string>(StringComparer.Ordinal);
        private CancellationTokenSource _measurement;
        private bool _closing;
        private TextBlock _totalValue;
        private TextBlock _programValue;
        private TextBlock _unknownValue;
        private readonly SizeCache _cache;

        public DiskSpaceDialog(IList<ProgramEntry> programs)
        {
            InitializeComponent();
            _programs = programs.ToList();
            _sizes = _programs.ToDictionary(item => item.Key, item => item.SizeBytes, StringComparer.Ordinal);
            _cache = new SizeCache();

            BuildStatCards();
            RefreshLists();

            Loaded += (sender, args) => StartMeasurement();
            Closing += OnClosing;
        }

        private void BuildStatCards()
        {
            _totalValue = AddCard("Total size", "Unknown");
            _programValue = AddCard("Programs", _programs.Count.ToString());
            _unknownValue = AddCard("No size info", _programs.Count.ToString());
            UpdateStatCards();
        }

        private TextBlock AddCard(string caption, string value)
        {
            var card = new Border
            {
                Background = (Brush)FindResource(ThemeManager.SurfaceBrushKey),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(18, 14, 18, 14),
                Margin = new Thickness(0, 0, 12, 0)
            };

            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource(ThemeManager.PrimaryBrushKey)
            });
            var valueBlock = (TextBlock)content.Children[0];
            content.Children.Add(new TextBlock
            {
                Text = caption,
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 0),
                Foreground = (Brush)FindResource(ThemeManager.TextSecondaryBrushKey)
            });

            card.Child = content;
            StatRow.Children.Add(card);
            return valueBlock;
        }

        private void UpdateStatCards()
        {
            var known = _sizes.Values.Where(value => value > 0).ToList();
            _totalValue.Text = known.Count > 0 ? Formatting.FormatSize(known.Sum()) : "Unknown";
            _programValue.Text = _programs.Count.ToString();
            _unknownValue.Text = (_programs.Count - _sizes.Count(pair => pair.Value > 0)).ToString();
        }

        private void RefreshLists()
        {
            TopList.Items.Clear();
            var ranked = _programs
                .Select(item => new { Program = item, Size = _sizes.TryGetValue(item.Key, out var size) ? size : 0 })
                .Where(item => item.Size > 0)
                .OrderByDescending(item => item.Size)
                .Take(10);

            foreach (var item in ranked)
            {
                var suffix = _measured.Contains(item.Program.Key) ? " (on disk)" : string.Empty;
                TopList.Items.Add(new TextBlock
                {
                    Text = item.Program.Name + "   \u00b7   " + Formatting.FormatSize(item.Size) + suffix,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            PublisherList.Items.Clear();
            var byPublisher = _programs
                .GroupBy(item => string.IsNullOrWhiteSpace(item.Publisher) ? "Unknown" : item.Publisher)
                .Select(group => new
                {
                    Publisher = group.Key,
                    Size = group.Sum(item => _sizes.TryGetValue(item.Key, out var size) ? size : 0)
                })
                .Where(item => item.Size > 0)
                .OrderByDescending(item => item.Size)
                .Take(10);

            foreach (var item in byPublisher)
            {
                PublisherList.Items.Add(new TextBlock
                {
                    Text = item.Publisher + "   \u00b7   " + Formatting.FormatSize(item.Size),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
        }

        private async void StartMeasurement()
        {
            var candidates = _programs
                .Where(item => item.SizeBytes == 0)
                .Where(item => !item.IsStoreApp)
                .Where(item => !string.IsNullOrWhiteSpace(item.InstallLocation))
                .ToList();

            if (candidates.Count == 0)
            {
                MeasureLabel.Visibility = Visibility.Collapsed;
                return;
            }

            _measurement = new CancellationTokenSource();
            var token = _measurement.Token;
            var total = candidates.Count;
            var measured = new Dictionary<string, long>(StringComparer.Ordinal);
            var fresh = new HashSet<string>(StringComparer.Ordinal);

            try
            {
                await TaskCompat.Run(
                    (Action)(() =>
                    {
                        for (var index = 0; index < candidates.Count; index++)
                        {
                            if (token.IsCancellationRequested)
                            {
                                break;
                            }

                            var program = candidates[index];
                            var cached = _cache.Get(program.InstallLocation);
                            if (cached.HasValue)
                            {
                                measured[program.Key] = cached.Value;
                                continue;
                            }

                            var position = index;
                            Dispatcher.Invoke(() =>
                                MeasureLabel.Text = "Measuring folder sizes… " + (position + 1) + " of " + total + ": " + program.Name);

                            var size = _cache.Measure(program, () => token.IsCancellationRequested);
                            if (!token.IsCancellationRequested && size > 0)
                            {
                                measured[program.Key] = size;
                                fresh.Add(program.Key);
                            }
                        }

                        if (!token.IsCancellationRequested)
                        {
                            _cache.Save();
                        }
                    }),
                    token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                Log.Exception("Folder size measurement failed", exception);
                MeasureLabel.Text = "Could not measure folder sizes: " + exception.Message;
                return;
            }

            if (_closing)
            {
                return;
            }

            foreach (var pair in measured)
            {
                _sizes[pair.Key] = pair.Value;
                if (fresh.Contains(pair.Key))
                {
                    _measured.Add(pair.Key);
                }
            }

            UpdateStatCards();
            RefreshLists();
            MeasureLabel.Text = token.IsCancellationRequested
                ? "Folder size measurement was cancelled"
                : fresh.Count == 0
                    ? "Folder sizes are already up to date"
                    : "Folder sizes measured and cached";
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            _closing = true;
            try
            {
                _measurement?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
