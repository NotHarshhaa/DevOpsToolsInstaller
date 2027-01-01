using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using DevOpsToolsInstaller.Helpers;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller.Views;

public sealed partial class DownloadsPage : Page, IRefreshablePage
{
    private string _searchFilter = string.Empty;
    private string _statusFilter = "All";
    private readonly ObservableCollection<ToolDefinition> _filteredQueue = new();
    private DispatcherQueueTimer? _searchDebounceTimer;

    /// <summary>Tools the user cleared from the list; revisiting the page must not bring them back.</summary>
    private static readonly HashSet<string> ClearedIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Status fingerprint of the queue, used to spot changes between ticks.</summary>
    private int _queueSignature;

    /// <summary>Until this moment an action's result message stays in the status line.</summary>
    private DateTime _statusMessageUntil = DateTime.MinValue;

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        _statusMessageUntil = DateTime.UtcNow.AddSeconds(8);
    }

    /// <summary>
    /// Downloads change state without touching the queue collection, so the
    /// filter tabs and counters are refreshed whenever any status moves.
    /// </summary>
    private void RefreshIfQueueChanged(MainWindow mw)
    {
        var hash = new HashCode();
        foreach (var tool in mw.DownloadQueue)
        {
            hash.Add(tool.Id);
            hash.Add(tool.Status);
            hash.Add(tool.IsInstalled);
        }
        hash.Add(DateTime.UtcNow < _statusMessageUntil);

        var signature = hash.ToHashCode();
        if (signature == _queueSignature) return;
        _queueSignature = signature;
        ApplyFilter();
    }

    public DownloadsPage()
    {
        InitializeComponent();

        // Wired here rather than in XAML: with IsSelected="True" on the first
        // SegmentedItem, a XAML-wired handler fires during InitializeComponent,
        // before the queue/filter state exists.
        StatusSegmented.SelectionChanged += StatusSegmented_SelectionChanged;

        Loaded += DownloadsPage_Loaded;
        Unloaded += (s, e) =>
        {
            TeardownThroughputChart();
            _searchDebounceTimer?.Stop();
            DownloadSchedulerService.Instance.SchedulerTicked -= OnSchedulerTicked;
            var mw = App.MainWindowInstance;
            if (mw is not null)
            {
                mw.DownloadQueue.CollectionChanged -= DownloadQueue_CollectionChanged;
            }
        };
        LogList.ItemsSource = ActivityLogService.Entries;
    }

    private void OnSchedulerTicked()
    {
        ApplyFilter();
    }

    // ── Total throughput chart (LiveCharts, throttled to ≤4 samples/s) ──

    private readonly ChartTelemetry.BoundedValues _throughputValues = new();
    private DispatcherQueueTimer? _throughputTimer;

    public System.Collections.ObjectModel.ObservableCollection<ISeries> ThroughputSeries { get; private set; } = new();
    public System.Collections.Generic.IEnumerable<LiveChartsCore.Kernel.Sketches.ICartesianAxis> ThroughputXAxes { get; private set; } = ChartTelemetry.HiddenAxes();
    public System.Collections.Generic.IEnumerable<LiveChartsCore.Kernel.Sketches.ICartesianAxis> ThroughputYAxes { get; private set; } = ChartTelemetry.HiddenAxes();

    private void InitializeThroughputChart()
    {
        ThroughputXAxes = ChartTelemetry.CreateSparkAxes(ActualTheme);
        ThroughputYAxes = ChartTelemetry.CreateSparkAxes(ActualTheme);
        ThroughputSeries = new System.Collections.ObjectModel.ObservableCollection<ISeries>
        {
            ChartTelemetry.CreateSparkLine(_throughputValues)
        };
        Bindings.Update();

        if (_throughputTimer is null)
        {
            _throughputTimer = DispatcherQueue.CreateTimer();
            _throughputTimer.Interval = TimeSpan.FromMilliseconds(250); // 4 samples/s max
            _throughputTimer.Tick += (s, e) => SampleThroughput();
        }
        _throughputTimer.Start();
    }

    private void SampleThroughput()
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        RefreshIfQueueChanged(mw);

        double totalMBps = 0;
        int active = 0;
        foreach (var tool in mw.DownloadQueue)
        {
            if (tool.Status == ToolStatus.Downloading)
            {
                totalMBps += tool.DownloadSpeedMBps;
                active++;
            }
        }

        if (active == 0)
        {
            // Empty state: nothing transferring — hide the chart card.
            ThroughputCard.Visibility = Visibility.Collapsed;
            return;
        }

        _throughputValues.Push(totalMBps);
        ThroughputValueText.Text = $"{totalMBps:F1} MB/s";
        ThroughputCard.Visibility = Visibility.Visible;
    }

    /// <summary>Stops sampling and releases chart data (navigation away / unload).</summary>
    private void TeardownThroughputChart()
    {
        _throughputTimer?.Stop();
        _throughputValues.ClearSamples();
        ThroughputCard.Visibility = Visibility.Collapsed;
    }

    private async void DownloadsPage_Loaded(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        // Subscribed symmetrically with Unloaded so the page keeps refreshing
        // across cached navigations (subscribe here, unsubscribe in Unloaded).
        DownloadSchedulerService.Instance.SchedulerTicked -= OnSchedulerTicked;
        DownloadSchedulerService.Instance.SchedulerTicked += OnSchedulerTicked;

        // Show the loading state while the catalog hydrates and the queue is
        // first populated, so the empty state doesn't flash prematurely.
        _isLoading = true;
        LoadingState.Visibility = Visibility.Visible;
        DownloadsList.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Collapsed;
        NoFilterResultsPanel.Visibility = Visibility.Collapsed;

        await mw.EnsureCatalogLoadedAsync();

        // Also include any already-downloaded tools from the catalog
        var dlFolder = DownloadService.DefaultDownloadsFolder;
        foreach (var tool in mw.Tools)
        {
            if (tool.Status == ToolStatus.Downloaded &&
                !ClearedIds.Contains(tool.Id) &&
                !mw.DownloadQueue.Contains(tool))
            {
                mw.DownloadQueue.Add(tool);
            }
        }

        mw.DownloadQueue.CollectionChanged -= DownloadQueue_CollectionChanged;
        mw.DownloadQueue.CollectionChanged += DownloadQueue_CollectionChanged;

        DownloadsList.ItemsSource = _filteredQueue;
        ApplyFilter();
        UpdateMetrics();

        RefreshInstalledStates(mw.DownloadQueue.ToList(), dlFolder);
        RefreshSignatures(mw.DownloadQueue.ToList(), dlFolder);

        InitializeThroughputChart();

        _isLoading = false;
        LoadingState.Visibility = Visibility.Collapsed;
        ApplyFilter();
    }

    void IRefreshablePage.RefreshView()
    {
        ApplyFilter();
        UpdateMetrics();
    }

    private void DownloadQueue_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ApplyFilter();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        TeardownThroughputChart();
    }

    private bool _isLoading;

    private void ApplyFilter()
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var items = mw.DownloadQueue.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(_searchFilter))
        {
            var q = _searchFilter.Trim().ToLowerInvariant();
            items = items.Where(t => (t.Name != null && t.Name.ToLowerInvariant().Contains(q)) ||
                                     (t.Category != null && t.Category.ToLowerInvariant().Contains(q)) ||
                                     (t.Description != null && t.Description.ToLowerInvariant().Contains(q)) ||
                                     (t.FileName != null && t.FileName.ToLowerInvariant().Contains(q)));
        }

        items = _statusFilter switch
        {
            "Downloading" => items.Where(t => t.Status == ToolStatus.Downloading),
            "Scheduled" => items.Where(t => t.Status == ToolStatus.Scheduled),
            "Ready" => items.Where(t => t.Status == ToolStatus.Downloaded && !t.IsInstalled),
            "Installed" => items.Where(t => t.IsInstalled),
            _ => items
        };

        var list = items.ToList();
        if (_filteredQueue.Count != list.Count || !_filteredQueue.SequenceEqual(list))
        {
            for (int i = _filteredQueue.Count - 1; i >= 0; i--)
            {
                if (!list.Contains(_filteredQueue[i]))
                    _filteredQueue.RemoveAt(i);
            }
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (i >= _filteredQueue.Count)
                    _filteredQueue.Add(item);
                else if (_filteredQueue[i] != item)
                {
                    int idx = _filteredQueue.IndexOf(item);
                    if (idx >= 0) _filteredQueue.Move(idx, i);
                    else _filteredQueue.Insert(i, item);
                }
            }
        }

        var total = mw.DownloadQueue.Count;
        if (_isLoading)
        {
            LoadingState.Visibility = Visibility.Visible;
            EmptyState.Visibility = Visibility.Collapsed;
            DownloadsList.Visibility = Visibility.Collapsed;
        }
        else
        {
            LoadingState.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
            DownloadsList.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        NoFilterResultsPanel.Visibility = (total > 0 && _filteredQueue.Count == 0) ? Visibility.Visible : Visibility.Collapsed;

        UpdateMetrics();
    }

    private void UpdateMetrics()
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var total = mw.DownloadQueue.Count;
        var downloading = mw.DownloadQueue.Count(t => t.Status == ToolStatus.Downloading);
        var scheduled = mw.DownloadQueue.Count(t => t.Status == ToolStatus.Scheduled);
        var ready = mw.DownloadQueue.Count(t => t.Status == ToolStatus.Downloaded && !t.IsInstalled);
        var installed = mw.DownloadQueue.Count(t => t.IsInstalled);

        if (scheduled > 0)
        {
            ScheduleInfoBar.IsOpen = true;
            ScheduleInfoBar.Message = $"{DevOpsToolsInstaller.Helpers.Plural.Count(scheduled, "tool transfer")} queued for off-peak hours ({SettingsService.GetScheduleWindowDescription()}).";
        }
        else
        {
            ScheduleInfoBar.IsOpen = false;
        }

        Header.BadgeText = downloading > 0
            ? $"{downloading} downloading"
            : scheduled > 0
                ? $"{scheduled} scheduled"
                : ready > 0 ? $"{ready} ready" : $"{total} items";

        if (DateTime.UtcNow >= _statusMessageUntil) StatusText.Text = downloading > 0
            ? $"{downloading} downloading, {ready} ready to install"
            : scheduled > 0
                ? $"{scheduled} scheduled for off-peak ({SettingsService.GetScheduleWindowDescription()})"
                : $"{ready} ready to install • {installed} deployed";

        if (InstallAllReadyButton != null)
        {
            InstallAllReadyButton.IsEnabled = ready > 0 && !_isInstallingAll;
            InstallAllReadyButton.Visibility = ready > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        if (ClearFinishedButton != null)
        {
            ClearFinishedButton.IsEnabled = (installed > 0);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchFilter = SearchBox.Text;
        _searchDebounceTimer?.Stop();
        _searchDebounceTimer = DispatcherQueue.CreateTimer();
        _searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
        _searchDebounceTimer.Tick += (s, ev) =>
        {
            _searchDebounceTimer?.Stop();
            ApplyFilter();
        };
        _searchDebounceTimer.Start();
    }

    private void StatusSegmented_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Resolve the active filter from the selected segment's Tag, falling
        // back to the index for resilience.
        var tag = StatusSegmented.SelectedItem is CommunityToolkit.WinUI.Controls.SegmentedItem item
            ? item.Tag as string
            : null;

        _statusFilter = tag ?? StatusSegmented.SelectedIndex switch
        {
            1 => "Downloading",
            2 => "Scheduled",
            3 => "Ready",
            4 => "Installed",
            _ => "All"
        };

        ApplyFilter();
    }

    private void StartAllScheduled_Click(object sender, RoutedEventArgs e)
    {
        DownloadSchedulerService.Instance.StartAllScheduledNow();
        ScheduleInfoBar.IsOpen = false;
        ApplyFilter();
    }

    private void LogToggle_Click(object sender, RoutedEventArgs e)
    {
        var isVisible = LogToggle.IsChecked == true;
        LogPanel.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
        LogRow.Height = isVisible ? new GridLength(240) : new GridLength(0);
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        ActivityLogService.Clear();
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        var entries = ActivityLogService.Entries;
        if (entries.Count == 0) return;

        var text = string.Join(Environment.NewLine, entries.Select(x => $"[{x.TimeLabel}] [{x.Severity}] {x.ToolName}: {x.Message}"));
        var dataPackage = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dataPackage.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dataPackage);
    }

    private static void RefreshInstalledStates(
        List<ToolDefinition> tools, string downloadsFolder)
    {
        // The registry/disk probe runs on a worker; the model mutations are
        // marshalled back to the UI thread so bindings never update from a
        // background thread.
        _ = Task.Run(() =>
        {
            var results = tools.ToDictionary(
                t => t, t => UninstallService.IsInstalled(t, downloadsFolder));

            var ui = App.MainWindowInstance?.DispatcherQueue;
            if (ui is null)
            {
                foreach (var (tool, installed) in results)
                {
                    tool.IsInstalled = installed;
                }
                return;
            }
            ui.TryEnqueue(() =>
            {
                foreach (var (tool, installed) in results)
                {
                    tool.IsInstalled = installed;
                }
            });
        });
    }

    private static void RefreshSignatures(
        List<ToolDefinition> tools, string downloadsFolder)
    {
        _ = Task.Run(() =>
        {
            var results = new List<(ToolDefinition Tool, AuthenticodeResult Sig)>();
            foreach (var tool in tools)
            {
                if (tool.Status == ToolStatus.Downloaded)
                {
                    var filePath = Path.Combine(downloadsFolder, tool.FileName);
                    if (File.Exists(filePath))
                    {
                        results.Add((tool, AuthenticodeService.VerifyFile(filePath)));
                    }
                }
            }

            var ui = App.MainWindowInstance?.DispatcherQueue;
            if (ui is null)
            {
                foreach (var (tool, sig) in results)
                {
                    tool.SignatureResult = sig;
                }
                return;
            }
            ui.TryEnqueue(() =>
            {
                foreach (var (tool, sig) in results)
                {
                    tool.SignatureResult = sig;
                }
            });
        });
    }

    private async void RunInstaller_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolDefinition tool }) return;

        var dlFolder = DownloadService.DefaultDownloadsFolder;
        var filePath = Path.Combine(dlFolder, tool.FileName);

        if (tool.Kind == ArtifactKind.Installer)
        {
            if (tool.SignatureResult is null && File.Exists(filePath))
            {
                tool.SignatureResult = await Task.Run(() => AuthenticodeService.VerifyFile(filePath));
            }

            // Fail closed to match ArtifactService: only SignatureStatus.IsValid is trusted.
            var isTrustworthy = tool.SignatureResult is not null && tool.SignatureResult.IsValid;
            var blockedByPolicy = SettingsService.SignaturePolicy == SignaturePolicy.BlockUnsigned ||
                                  EnterprisePolicyService.IsUnsignedBlocked;

            if (!isTrustworthy && blockedByPolicy)
            {
                var blockedReason = EnterprisePolicyService.IsUnsignedBlocked
                    ? "Your administrator has enforced an enterprise policy that blocks unsigned installers."
                    : "Your security policy is set to block unsigned installers. You can change this in Settings > Security.";
                ActivityLogService.Error(tool.Name, $"Launch blocked by signature policy: {tool.SignatureResult?.StatusBadge ?? "Missing signature"}");
                StatusText.Text = $"{tool.Name}: launch blocked by signature policy.";

                var blockDialog = new ContentDialog
                {
                    Title = "Launch Blocked by Security Policy",
                    Content = $"The installer for '{tool.Name}' does not have a verified digital signature from a " +
                              $"trusted certificate authority.\n\n" +
                              $"Status: {tool.SignatureResult?.StatusBadge ?? "Unverified"}\n" +
                              $"Details: {tool.SignatureResult?.Summary ?? "Signature could not be verified."}\n\n" +
                              blockedReason,
                    CloseButtonText = "OK",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = this.XamlRoot
                };
                await blockDialog.ShowThemedAsync();
                return;
            }

            if (tool.SignatureResult is not null && !tool.SignatureResult.IsValid)
            {
                var warningDialog = new ContentDialog
                {
                    Title = "Digital Signature Warning",
                    Content = $"The installer for '{tool.Name}' does not have a verified digital signature from a trusted certificate authority.\n\n" +
                              $"Status: {tool.SignatureResult.StatusBadge}\n" +
                              $"Details: {tool.SignatureResult.Summary}\n\n" +
                              "DevOpsToolsInstaller checks signatures to protect your workstation. Do you still wish to launch this vendor installer?",
                    PrimaryButtonText = "Launch Installer",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = this.XamlRoot
                };

                if (await warningDialog.ShowThemedAsync() != ContentDialogResult.Primary)
                    return;
            }
        }

        var result = await Task.Run(() => ArtifactService.Perform(tool, dlFolder));
        ShowStatus(result.Message);

        RefreshInstalledStates(new List<ToolDefinition> { tool }, dlFolder);
        UpdateMetrics();
    }

    private bool _isInstallingAll;

    private async void InstallAllReady_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;
        if (_isInstallingAll) return; // double-click / re-entrancy guard
        _isInstallingAll = true;

        InstallAllReadyButton.IsEnabled = false;
        try
        {
            var dlFolder = DownloadService.DefaultDownloadsFolder;
            var readyTools = mw.DownloadQueue.Where(t => t.IsDownloaded && !t.IsInstalled).ToList();
            if (readyTools.Count == 0) return;

            int processed = 0;
            // Extraction and registry scans run off the UI thread; results are
            // applied on it (IsInstalled only marshals via the Refresh helper).
            var results = await Task.Run(() =>
                readyTools.ToDictionary(t => t, t => ArtifactService.Perform(t, dlFolder)));

            foreach (var (tool, res) in results)
            {
                if (res.Success)
                {
                    if (tool.Kind != ArtifactKind.Installer)
                    {
                        tool.IsInstalled = true;
                    }
                    processed++;
                }
            }

            RefreshInstalledStates(readyTools, dlFolder);
            ShowStatus($"Processed {processed} of {readyTools.Count} tools.");
            UpdateMetrics();
        }
        catch (Exception ex)
        {
            ShowStatus($"Install failed: {ex.Message}");
        }
        finally
        {
            _isInstallingAll = false;
            UpdateMetrics();
        }
    }

    private void ClearFinished_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var toRemove = mw.DownloadQueue.Where(t => t.IsInstalled && t.Status != ToolStatus.Downloading).ToList();
        foreach (var tool in toRemove)
        {
            ClearedIds.Add(tool.Id);
            mw.DownloadQueue.Remove(tool);
        }
        ApplyFilter();
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolDefinition tool }) return;
        var dlFolder = DownloadService.DefaultDownloadsFolder;
        var filePath = Path.Combine(dlFolder, tool.FileName);
        LauncherService.OpenFileInFolder(filePath);
    }

    private void ToolLogo_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (sender is Image img)
        {
            img.Visibility = Visibility.Collapsed;
        }
    }

    private void RetryDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolDefinition tool }) return;
        DownloadSchedulerService.Instance.ClearFailure(tool.Id);
        tool.Status = ToolStatus.NotDownloaded;
        tool.Progress = 0;
        ToolActions.RunInBackground(tool, installAfter: false);
        ApplyFilter();
        UpdateMetrics();
    }

    private void StartScheduledNow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolDefinition tool }) return;
        tool.Status = ToolStatus.NotDownloaded;
        tool.Progress = 0;
        ToolActions.RunInBackground(tool, installAfter: false, bypassSchedule: true);
        ApplyFilter();
        UpdateMetrics();
    }

    private void RemoveFromQueue_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolDefinition tool }) return;
        var mw = App.MainWindowInstance;
        if (mw is null) return;
        if (tool.Status == ToolStatus.Downloading)
        {
            StatusText.Text = $"Cannot remove {tool.Name} while it is downloading.";
            return;
        }
        mw.DownloadQueue.Remove(tool);
        ApplyFilter();
        UpdateMetrics();
    }

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolDefinition tool }) return;

        var mw = App.MainWindowInstance;
        var dlFolder = DownloadService.DefaultDownloadsFolder;

        var (title, body, primary) = tool.Kind switch
        {
            ArtifactKind.Installer => (
                $"Uninstall {tool.Name}?",
                $"This opens the vendor uninstaller for {tool.Name}, which shows its own " +
                "prompts (and a UAC prompt if needed). The cached download will also be removed.",
                "Uninstall"),
            ArtifactKind.Archive => (
                $"Remove {tool.Name}?",
                $"This deletes the extracted files for {tool.Name} from your Tools folder " +
                "and removes the cached download. You can re-download and extract it anytime.",
                "Remove"),
            ArtifactKind.Binary => (
                $"Remove {tool.Name}?",
                $"This deletes {tool.FileName} from Tools\\bin and removes the cached " +
                "download. You can add it back anytime.",
                "Remove"),
            _ => (
                $"Delete {tool.Name}?",
                "This removes the cached download.",
                "Delete")
        };

        var dialog = new ContentDialog
        {
            Title = title,
            Content = body,
            PrimaryButtonText = primary,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot
        };

        if (await dialog.ShowThemedAsync() != ContentDialogResult.Primary)
            return;

        StatusText.Text = $"Removing {tool.Name}…";
        var result = await Task.Run(() => UninstallService.Uninstall(tool, dlFolder, removeDownload: true));
        ShowStatus(result.Message);

        if (result.Success)
        {
            tool.Status = ToolStatus.NotDownloaded;
            tool.Progress = 0;

            RefreshInstalledStates(new List<ToolDefinition> { tool }, dlFolder);

            if (mw is not null)
            {
                var completed = mw.DownloadQueue.Count(t => t.Status == ToolStatus.Downloaded);
                StatusText.Text = $"{result.Message} ({completed}/{mw.DownloadQueue.Count} ready to install)";
            }
            UpdateMetrics();
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        LauncherService.OpenDownloadsFolder(DownloadService.DefaultDownloadsFolder);
    }

    private async void Storage_Click(object sender, RoutedEventArgs e)
    {
        await DevOpsToolsInstaller.Controls.StorageManagerDialog.ShowAsync(XamlRoot);
    }

    private void GoToCatalog_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindowInstance?.NavigateTo("Catalog");
    }

    private void GoToStacks_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindowInstance?.NavigateTo("Stacks");
    }
}
