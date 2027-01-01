using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller.ViewModels;

public sealed class ActiveDownloadItemViewModel : ObservableObject
{
    public ToolDefinition Tool { get; }

    public string Name => Tool.Name;
    public string Version => Tool.Version;
    public string IconGlyph => Tool.IconGlyph;
    public string LogoUrl => Tool.LogoUrl;
    public bool HasLogo => !string.IsNullOrWhiteSpace(LogoUrl);

    public double Progress => Tool.Progress;
    public string DownloadSpeed => string.IsNullOrWhiteSpace(Tool.DownloadSpeed) ? "Downloading…" : Tool.DownloadSpeed;
    public string ProgressPercentText => $"{Tool.Progress:F0}%";
    public string SpeedText => Tool.DownloadSpeed;

    public string AutomationLabel => $"{Tool.Name} {Tool.Version}, {Tool.Progress:F0} percent downloaded, {DownloadSpeed}";

    public ActiveDownloadItemViewModel(ToolDefinition tool)
    {
        Tool = tool;
        Tool.PropertyChanged += Tool_PropertyChanged;
    }

    private void Tool_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ToolDefinition.Progress))
        {
            OnPropertyChanged(nameof(Progress));
            OnPropertyChanged(nameof(ProgressPercentText));
            OnPropertyChanged(nameof(AutomationLabel));
        }
        else if (e.PropertyName == nameof(ToolDefinition.DownloadSpeed))
        {
            OnPropertyChanged(nameof(DownloadSpeed));
            OnPropertyChanged(nameof(SpeedText));
            OnPropertyChanged(nameof(AutomationLabel));
        }
    }

    public void Detach()
    {
        Tool.PropertyChanged -= Tool_PropertyChanged;
    }
}

public sealed class HomeStackItemViewModel : ObservableObject
{
    public ToolBundle Bundle { get; }

    public string Id => Bundle.Id;
    public string Name => Bundle.Name;
    public string Description => Bundle.Description;
    public string Glyph => Bundle.Glyph;
    public string Category => Bundle.Category;

    private int _installedCount;
    public int InstalledCount
    {
        get => _installedCount;
        set
        {
            if (SetProperty(ref _installedCount, value))
            {
                OnPropertyChanged(nameof(ProgressPercentage));
                OnPropertyChanged(nameof(IsComplete));
                OnPropertyChanged(nameof(IsPartiallyInstalled));
                OnPropertyChanged(nameof(IsNotStarted));
                OnPropertyChanged(nameof(InstalledProgressText));
                OnPropertyChanged(nameof(ActionText));
                OnPropertyChanged(nameof(ActionGlyph));
                OnPropertyChanged(nameof(AutomationLabel));
            }
        }
    }

    public int TotalCount => Bundle.Tools.Count;
    public double ProgressPercentage => TotalCount > 0 ? (double)InstalledCount / TotalCount * 100.0 : 0.0;

    public bool IsComplete => InstalledCount >= TotalCount;
    public bool IsPartiallyInstalled => InstalledCount > 0 && InstalledCount < TotalCount;
    public bool IsNotStarted => InstalledCount == 0;

    public string InstalledProgressText => $"{InstalledCount} of {TotalCount} installed";

    public string ActionText
    {
        get
        {
            if (IsComplete) return "Complete";
            if (InstalledCount > 0)
            {
                int missing = TotalCount - InstalledCount;
                if (InstalledCount <= 2 && TotalCount >= 5)
                    return "Continue setup";
                return $"Install {missing} missing";
            }
            return "Install stack";
        }
    }

    public string ActionGlyph => IsComplete ? "\uE73E" : "\uE896";

    public string EstimatedSizeText { get; }
    public IReadOnlyList<string> ToolChips { get; }

    public string AutomationLabel => $"{Name}, {InstalledCount} of {TotalCount} installed, action: {ActionText}";

    public HomeStackItemViewModel(ToolBundle bundle, int installedCount, IEnumerable<ToolDefinition> allTools)
    {
        Bundle = bundle;
        _installedCount = installedCount;

        var toolsById = IndexById(allTools);
        var chipNames = new List<string>();
        long totalEstimatedBytes = 0;

        foreach (var toolId in bundle.Tools)
        {
            if (toolsById.TryGetValue(toolId, out var tool))
            {
                chipNames.Add(tool.Name);
                totalEstimatedBytes += EstimateToolSizeBytes(tool);
            }
            else
            {
                chipNames.Add(toolId);
                totalEstimatedBytes += 45L * 1024 * 1024;
            }
        }

        ToolChips = chipNames;
        int mb = (int)Math.Max(10, totalEstimatedBytes / (1024 * 1024));
        EstimatedSizeText = $"{TotalCount} tool{(TotalCount == 1 ? "" : "s")}, about {mb} MB";
    }

    /// <summary>Indexes tools by id; custom feeds may repeat an id, in which case the first wins.</summary>
    internal static Dictionary<string, ToolDefinition> IndexById(IEnumerable<ToolDefinition> tools)
    {
        var map = new Dictionary<string, ToolDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in tools) map.TryAdd(tool.Id, tool);
        return map;
    }

    private static long EstimateToolSizeBytes(ToolDefinition tool)
    {
        if (tool.Kind == ArtifactKind.Installer)
        {
            if (tool.Id.Contains("desktop", StringComparison.OrdinalIgnoreCase))
                return 550L * 1024 * 1024;
            if (tool.Id.Contains("cli", StringComparison.OrdinalIgnoreCase))
                return 120L * 1024 * 1024;
            return 80L * 1024 * 1024;
        }
        if (tool.Kind == ArtifactKind.Archive)
            return 50L * 1024 * 1024;
        return 35L * 1024 * 1024;
    }
}

public sealed class HomeUpdateItemViewModel : ObservableObject
{
    public ToolDefinition Tool { get; }

    public string Name => Tool.Name;
    public string CurrentVersion { get; }
    public string NewVersion { get; }
    public string VersionTransitionText { get; }

    public string IconGlyph => Tool.IconGlyph;
    public string LogoUrl => Tool.LogoUrl;
    public bool HasLogo => !string.IsNullOrWhiteSpace(LogoUrl);

    public string AutomationLabel => $"Update {Name} from {CurrentVersion} to {NewVersion}";

    public HomeUpdateItemViewModel(ToolDefinition tool, string currentVer, string newVer, string transitionText)
    {
        Tool = tool;
        CurrentVersion = currentVer;
        NewVersion = newVer;
        VersionTransitionText = transitionText;
    }
}

public sealed class HomePopularToolItemViewModel : ObservableObject
{
    public ToolDefinition Tool { get; }

    public string Id => Tool.Id;
    public string Name => Tool.Name;
    public string Category => Tool.Category;
    public string Description => Tool.Description;
    public string Version => Tool.Version;

    public string IconGlyph => Tool.IconGlyph;
    public string LogoUrl => Tool.LogoUrl;
    public bool HasLogo => !string.IsNullOrWhiteSpace(LogoUrl);

    public bool IsInstalled => Tool.IsInstalled;
    public string StatusText => IsInstalled ? "Installed" : "Available";

    public string AutomationLabel => $"{Name}, {Category}, {(IsInstalled ? "Installed" : "Not installed, click to install")}";
    public string InstallButtonAutomationLabel => $"Install {Name}";

    public HomePopularToolItemViewModel(ToolDefinition tool)
    {
        Tool = tool;
        Tool.PropertyChanged += Tool_PropertyChanged;
    }

    /// <summary>
    /// Unhooks from the long-lived <see cref="ToolDefinition"/> so rebuilding the
    /// popular list does not accumulate dead subscriptions (the tools outlive
    /// the view models for the whole session).
    /// </summary>
    public void Detach()
    {
        Tool.PropertyChanged -= Tool_PropertyChanged;
    }

    private void Tool_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ToolDefinition.IsInstalled) ||
            e.PropertyName == nameof(ToolDefinition.Status))
        {
            OnPropertyChanged(nameof(IsInstalled));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(AutomationLabel));
        }
    }
}

public sealed class HomeFeatureCardViewModel : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Glyph { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Benefit { get; set; } = string.Empty;
    public string ActionLabel { get; init; } = string.Empty;
    public string NavigationTarget { get; init; } = string.Empty;
    public string AutomationName => $"{Title}: {Benefit}. Action: {ActionLabel}.";
}

/// <summary>A single row in the Home "Recently installed" list.</summary>
public sealed class HomeRecentInstallItemViewModel
{
    public string Name { get; }
    public string Version { get; }
    public string ActionLabel { get; }
    public string Glyph { get; }
    public string TimeText { get; }

    public string AutomationLabel => $"{Name}, {ActionLabel.ToLowerInvariant()}, {TimeText}";

    public HomeRecentInstallItemViewModel(InstallHistoryEvent evt)
    {
        Name = string.IsNullOrWhiteSpace(evt.ToolName) ? evt.ToolId : evt.ToolName;
        Version = string.IsNullOrWhiteSpace(evt.Version) ? string.Empty : $"v{evt.Version}";

        ActionLabel = evt.Action switch
        {
            nameof(HistoryAction.Update) => "Updated",
            nameof(HistoryAction.Rollback) => "Rolled back",
            nameof(HistoryAction.Uninstall) => "Uninstalled",
            _ => "Installed"
        };

        Glyph = evt.Action switch
        {
            nameof(HistoryAction.Update) => "\uE895",
            nameof(HistoryAction.Rollback) => "\uE7A7",
            nameof(HistoryAction.Uninstall) => "\uE74D",
            _ => "\uE896"
        };

        TimeText = DescribeWhen(evt.Timestamp);
    }

    private static string DescribeWhen(DateTime when)
    {
        int days = (DateTime.Today - when.Date).Days;
        return days switch
        {
            <= 0 => $"Today {when:HH:mm}",
            1 => $"Yesterday {when:HH:mm}",
            < 7 => $"{days} days ago",
            _ => when.ToString("MMM d")
        };
    }
}

public sealed partial class HomeViewModel : ObservableObject
{
    private readonly IPathHealthService _pathHealthService;
    private readonly IToolUpdateService _toolUpdateService;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _hasInstalledTools;

    [ObservableProperty]
    private int _installedCount;

    [ObservableProperty]
    private int _updateCount;

    [ObservableProperty]
    private int _totalCatalogToolsCount;

    [ObservableProperty]
    private int _totalStacksCount;

    [ObservableProperty]
    private bool _showTourBanner;

    [ObservableProperty]
    private int _activeDownloadsCount;

    [ObservableProperty]
    private bool _hasActiveDownloads;

    [ObservableProperty]
    private string? _nextInQueueText;

    [ObservableProperty]
    private bool _hasNextInQueue;

    [ObservableProperty]
    private string _pathStatus = "Checking…";

    [ObservableProperty]
    private bool _isPathHealthy = true;

    [ObservableProperty]
    private string _pathSummary = string.Empty;

    [ObservableProperty]
    private string _pathBinFolder = string.Empty;

    [ObservableProperty]
    private string _pathFixCommand = string.Empty;

    [ObservableProperty]
    private string _dynamicSubtitle = "Loading workstation overview…";

    [ObservableProperty]
    private bool _hasUpdates;

    [ObservableProperty]
    private bool _canUpdateAll;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    // ── Hero "next best action" line ──
    [ObservableProperty]
    private bool _hasNextAction;

    [ObservableProperty]
    private string _nextActionText = string.Empty;

    [ObservableProperty]
    private string _nextActionButtonText = string.Empty;

    [ObservableProperty]
    private string _nextActionTag = string.Empty;

    [ObservableProperty]
    private bool _isNextActionWarning;

    // ── Workstation health ring (fast Doctor subset) ──
    [ObservableProperty]
    private bool _hasHealthData;

    [ObservableProperty]
    private double _healthScore;

    [ObservableProperty]
    private int _healthPassedCount;

    [ObservableProperty]
    private int _healthWarningCount;

    [ObservableProperty]
    private int _healthFailedCount;

    [ObservableProperty]
    private int _healthTotalCount;

    [ObservableProperty]
    private string _healthHeadline = "Not scanned";

    [ObservableProperty]
    private string _healthCountsText = string.Empty;

    [ObservableProperty]
    private string _healthDetail = string.Empty;

    // ── Local activity history (sparklines) ──
    [ObservableProperty]
    private bool _hasTrendData;

    [ObservableProperty]
    private string _installsTrendTotalText = "0 installs";

    [ObservableProperty]
    private string _updatesTrendTotalText = "0 updates";

    [ObservableProperty]
    private string _trendRangeText = string.Empty;

    // ── Recently installed ──
    [ObservableProperty]
    private bool _hasRecentInstalls;

    [ObservableProperty]
    private string _pathReason = string.Empty;

    public string InstalledMetricAutomationName => $"Installed tools: {InstalledCount}";
    public string UpdatesMetricAutomationName => $"Tool updates available: {UpdateCount}";
    public string DownloadsMetricAutomationName => $"Active downloads: {ActiveDownloadsCount}";
    public string PathMetricAutomationName => $"PATH health status: {PathStatus}";
    public string HealthRingAutomationName => HasHealthData
        ? $"Workstation health {HealthScore:F0} percent, {HealthCountsText}"
        : "Workstation health has not been scanned";

    public bool HasNextActionButton => !string.IsNullOrEmpty(NextActionButtonText);
    public bool IsHealthHealthy => HasHealthData && HealthFailedCount == 0 && HealthWarningCount == 0;
    public bool IsHealthDegraded => HasHealthData && HealthFailedCount == 0 && HealthWarningCount > 0;
    public bool IsHealthCritical => HasHealthData && HealthFailedCount > 0;
    public string HealthScoreText => HasHealthData ? $"{HealthScore:F0}%" : "—";

    partial void OnInstalledCountChanged(int value) => OnPropertyChanged(nameof(InstalledMetricAutomationName));
    partial void OnUpdateCountChanged(int value) => OnPropertyChanged(nameof(UpdatesMetricAutomationName));
    partial void OnActiveDownloadsCountChanged(int value) => OnPropertyChanged(nameof(DownloadsMetricAutomationName));
    partial void OnPathStatusChanged(string value) => OnPropertyChanged(nameof(PathMetricAutomationName));
    partial void OnNextActionButtonTextChanged(string value) => OnPropertyChanged(nameof(HasNextActionButton));

    partial void OnHasHealthDataChanged(bool value) => RaiseHealthComputed();
    partial void OnHealthPassedCountChanged(int value) => RaiseHealthComputed();
    partial void OnHealthWarningCountChanged(int value) => RaiseHealthComputed();
    partial void OnHealthFailedCountChanged(int value) => RaiseHealthComputed();
    partial void OnHealthScoreChanged(double value)
    {
        OnPropertyChanged(nameof(HealthScoreText));
        OnPropertyChanged(nameof(HealthRingAutomationName));
    }

    private void RaiseHealthComputed()
    {
        OnPropertyChanged(nameof(IsHealthHealthy));
        OnPropertyChanged(nameof(IsHealthDegraded));
        OnPropertyChanged(nameof(IsHealthCritical));
        OnPropertyChanged(nameof(HealthScoreText));
        OnPropertyChanged(nameof(HealthRingAutomationName));
    }

    public ObservableCollection<HomeRecentInstallItemViewModel> RecentInstalls { get; } = new();

    /// <summary>
    /// Installs/updates per day for the trailing window, used by the Home
    /// sparklines. Persisted locally (see <see cref="InstallTrendService"/>).
    /// </summary>
    public IReadOnlyList<DailyInstallActivity> DailyActivity { get; private set; } = Array.Empty<DailyInstallActivity>();

    public ObservableCollection<HomeFeatureCardViewModel> CoreFeatures { get; } = new();
    public ObservableCollection<ActiveDownloadItemViewModel> ActiveDownloads { get; } = new();
    public ObservableCollection<HomeStackItemViewModel> Stacks { get; } = new();
    public ObservableCollection<HomeUpdateItemViewModel> Updates { get; } = new();
    public ObservableCollection<HomePopularToolItemViewModel> PopularTools { get; } = new();
    public ObservableCollection<string> SearchSuggestions { get; } = new();

    private readonly List<ToolDefinition> _installedTools = new();
    private ObservableCollection<ToolDefinition>? _boundDownloadQueue;
    private bool _isUpdatingAll;

    public HomeViewModel(
        IPathHealthService? pathHealthService = null,
        IToolUpdateService? toolUpdateService = null)
    {
        _pathHealthService = pathHealthService ?? new PathHealthService();
        _toolUpdateService = toolUpdateService ?? new ToolUpdateService();
    }

    public void BindDownloadQueue(ObservableCollection<ToolDefinition> downloadQueue)
    {
        if (_boundDownloadQueue == downloadQueue) return;

        if (_boundDownloadQueue != null)
        {
            _boundDownloadQueue.CollectionChanged -= DownloadQueue_CollectionChanged;
            TrackQueueItems(Array.Empty<ToolDefinition>());
        }

        _boundDownloadQueue = downloadQueue;
        _boundDownloadQueue.CollectionChanged += DownloadQueue_CollectionChanged;
        TrackQueueItems(_boundDownloadQueue);

        SyncActiveDownloads();
    }

    private void DownloadQueue_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        TrackQueueItems(_boundDownloadQueue ?? Enumerable.Empty<ToolDefinition>());
        SyncActiveDownloads();
    }

    private readonly HashSet<ToolDefinition> _trackedQueueItems = new();

    /// <summary>
    /// Follows the status of every queued tool. Tools enter the queue before
    /// their transfer starts, so collection changes alone would leave the
    /// "active downloads" card empty for the whole download.
    /// </summary>
    private void TrackQueueItems(IEnumerable<ToolDefinition> current)
    {
        var wanted = current.ToHashSet();
        foreach (var tool in _trackedQueueItems.Where(t => !wanted.Contains(t)).ToList())
        {
            tool.PropertyChanged -= QueueItem_PropertyChanged;
            _trackedQueueItems.Remove(tool);
        }
        foreach (var tool in wanted)
        {
            if (_trackedQueueItems.Add(tool)) tool.PropertyChanged += QueueItem_PropertyChanged;
        }
    }

    private void QueueItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ToolDefinition.Status)) SyncActiveDownloads();
    }

    public void SyncActiveDownloads()
    {
        if (_boundDownloadQueue == null)
        {
            ActiveDownloads.Clear();
            HasActiveDownloads = false;
            ActiveDownloadsCount = 0;
            NextInQueueText = null;
            HasNextInQueue = false;
            UpdateNextBestAction();
            return;
        }

        var downloading = _boundDownloadQueue
            .Where(t => t.Status == ToolStatus.Downloading)
            .ToList();

        var queued = _boundDownloadQueue
            .Where(t => t.Status == ToolStatus.NotDownloaded)
            .ToList();

        // Update active downloads list
        var existingTools = ActiveDownloads.Select(a => a.Tool).ToHashSet();
        var toRemove = ActiveDownloads.Where(a => !downloading.Contains(a.Tool)).ToList();
        foreach (var item in toRemove)
        {
            item.Detach();
            ActiveDownloads.Remove(item);
        }

        foreach (var tool in downloading)
        {
            if (!existingTools.Contains(tool))
            {
                ActiveDownloads.Add(new ActiveDownloadItemViewModel(tool));
            }
        }

        ActiveDownloadsCount = downloading.Count;
        HasActiveDownloads = downloading.Count > 0;

        if (queued.Count > 0)
        {
            var names = queued.Take(3).Select(t => t.Name);
            var remaining = queued.Count > 3 ? $" (+{queued.Count - 3} more)" : "";
            NextInQueueText = $"Next in queue: {string.Join(", ", names)}{remaining}";
            HasNextInQueue = true;
        }
        else
        {
            NextInQueueText = null;
            HasNextInQueue = false;
        }

        UpdateNextBestAction();
    }

    public async Task LoadDashboardAsync(MainWindow mw, CancellationToken ct = default)
    {
        IsLoading = true;
        HasError = false;
        ErrorMessage = null;

        try
        {
            await mw.EnsureCatalogLoadedAsync();

            BindDownloadQueue(mw.DownloadQueue);

            // 1. Scan installed tools. The registry/disk probe runs on a worker,
            // but model mutations are applied back on the UI thread (only
            // Status/Progress marshal internally — IsInstalled does not), and
            // the collection is snapshotted first so a concurrent catalog
            // reload can't invalidate the enumeration.
            var snapshot = mw.Tools.ToList();
            var dlFolder = DownloadService.DefaultDownloadsFolder;
            var detected = await Task.Run(() =>
            {
                var list = new List<(ToolDefinition Tool, string? VersionToApply)>();
                foreach (var tool in snapshot)
                {
                    if (UninstallService.IsInstalled(tool, dlFolder))
                    {
                        string? version = null;
                        // Always re-read it: a vendor wizard may have finished an
                        // upgrade since the last scan.
                        if (tool.Kind == ArtifactKind.Installer)
                        {
                            version = UninstallService.GetInstalledVersion(tool);
                        }
                        list.Add((tool, version));
                    }
                }
                return list;
            }, ct);

            var detectedSet = detected.Select(d => d.Tool).ToHashSet();
            foreach (var tool in snapshot)
            {
                if (!detectedSet.Contains(tool) &&
                    tool.IsInstalled &&
                    tool.Status != ToolStatus.Downloading &&
                    tool.Status != ToolStatus.Scheduled)
                {
                    tool.IsInstalled = false;
                }
            }

            foreach (var (tool, versionToApply) in detected)
            {
                tool.IsInstalled = true;
                if (!string.IsNullOrWhiteSpace(versionToApply)) tool.DetectedVersion = versionToApply;
            }

            _installedTools.Clear();
            _installedTools.AddRange(detected.Select(d => d.Tool));
            InstalledCount = _installedTools.Count;
            HasInstalledTools = InstalledCount > 0;

            // 2. PATH Health check
            var pathReport = _pathHealthService.CheckPathHealth();
            PathStatus = pathReport.StatusBadge;
            IsPathHealthy = pathReport.IsHealthy;
            PathSummary = pathReport.Summary;
            PathBinFolder = pathReport.BinFolder;
            PathFixCommand = pathReport.SuggestedFixCommand;
            PathReason = pathReport.IsHealthy
                ? "User PATH is clean and Tools\\bin is registered."
                : CompactPathIssue(pathReport.Summary);

            // 3. Tool Updates check
            var updates = await _toolUpdateService.CheckForUpdatesAsync(_installedTools, ct);
            Updates.Clear();
            foreach (var upd in updates.Where(u => u.Tool.HasActionableUpdate))
            {
                Updates.Add(new HomeUpdateItemViewModel(
                    upd.Tool, upd.CurrentVersion, upd.NewVersion, upd.VersionTransitionText));
            }
            UpdateCount = Updates.Count;
            HasUpdates = UpdateCount > 0;
            CanUpdateAll = UpdateCount >= 2;

            // 3a. Persisted local activity history (installs / updates per day)
            RefreshActivityHistory();

            // 3b. Lightweight workstation health for the health ring. The fast
            //     Doctor subset is used so the dashboard never waits on the
            //     version-freshness probes that launch every installed CLI.
            await RefreshHealthAsync(ct);

            // 3c. Single "next best action" for the hero
            UpdateNextBestAction();

            // Dynamic Subtitle
            UpdateDynamicSubtitle();

            // 4. Stacks & Ordering
            BuildStacks(mw);

            // 5. Popular Tools
            BuildPopularTools(mw);

            // 6. Core Features Showcase
            BuildCoreFeatures(mw);

            // 7. Tour eligibility
            CheckTourEligibility();

            IsLoading = false;
        }
        catch (Exception ex)
        {
            HasError = true;
            ErrorMessage = $"Unable to load workstation dashboard: {ex.Message}";
            IsLoading = false;
        }
    }

    private void UpdateDynamicSubtitle()
    {
        if (HasInstalledTools)
        {
            string pathDesc = IsPathHealthy ? "PATH is healthy." : "PATH needs attention.";
            if (UpdateCount > 0)
            {
                string s = UpdateCount == 1 ? "" : "s";
                DynamicSubtitle = $"{UpdateCount} update{s} available. {pathDesc}";
            }
            else
            {
                DynamicSubtitle = InstalledCount == 1
                    ? $"Your installed tool is up to date. {pathDesc}"
                    : $"All {InstalledCount} tools are up to date. {pathDesc}";
            }
        }
        else
        {
            DynamicSubtitle = "Select a curated stack or search the catalog to configure your workstation.";
        }
    }

    /// <summary>
    /// Rebuilds the persisted per-day activity series and the "Recently
    /// installed" list from the local install history file.
    /// </summary>
    public void RefreshActivityHistory()
    {
        DailyActivity = InstallTrendService.GetDailyActivity();

        int installs = DailyActivity.Sum(d => d.Installs);
        int updates = DailyActivity.Sum(d => d.Updates);

        HasTrendData = installs > 0 || updates > 0;
        InstallsTrendTotalText = installs == 1 ? "1 install" : $"{installs} installs";
        UpdatesTrendTotalText = updates == 1 ? "1 update" : $"{updates} updates";
        TrendRangeText = DailyActivity.Count > 0
            ? $"Last {DailyActivity.Count} days · {DailyActivity[0].Date:MMM d} – {DailyActivity[^1].Date:MMM d}"
            : string.Empty;

        // 15-week range that feeds the activity heatmap on the dashboard.
        HeatActivity = InstallTrendService.GetDailyActivity(HeatRangeDays);
        BusyDay = HeatActivity.OrderByDescending(d => d.Total).FirstOrDefault();
        HeatTotalEvents = HeatActivity.Sum(d => d.Total);
        bool hasHeat = HeatTotalEvents > 0;
        ActivityHeatSummary = hasHeat && BusyDay is { } busy
            ? $"Last {HeatRangeDays} days · {HeatTotalEvents} events ({installs} installs / {updates} updates) · busiest day {busy.Date:ddd, MMM d} with {busy.Total}"
            : $"No recorded workstation activity in the last {HeatRangeDays} days.";

        var recent = InstallHistoryService.Load(60)
            .Where(e => IsActivityAction(e.Action))
            .Take(5)
            .ToList();

        RecentInstalls.Clear();
        foreach (var evt in recent)
        {
            RecentInstalls.Add(new HomeRecentInstallItemViewModel(evt));
        }
        HasRecentInstalls = RecentInstalls.Count > 0;

        OnPropertyChanged(nameof(DailyActivity));
        OnPropertyChanged(nameof(HeatActivity));
        OnPropertyChanged(nameof(ActivityHeatSummary));
    }

    /// <summary>Days covered by the Home activity heatmap (15 full weeks).</summary>
    public const int HeatRangeDays = 105;

    /// <summary>Zero-filled daily activity over the last 105 days, oldest first.</summary>
    public IReadOnlyList<DailyInstallActivity> HeatActivity { get; private set; } = Array.Empty<DailyInstallActivity>();

    /// <summary>Busiest day in the heat range, or null when there is no activity.</summary>
    public DailyInstallActivity? BusyDay { get; private set; }

    /// <summary>Total install/update/rollback events in the heat range.</summary>
    public int HeatTotalEvents { get; private set; }

    /// <summary>Caption under the activity heatmap.</summary>
    public string ActivityHeatSummary { get => _activityHeatSummary; private set { _activityHeatSummary = value; OnPropertyChanged(nameof(ActivityHeatSummary)); } }
    private string _activityHeatSummary = string.Empty;

    private static bool IsActivityAction(string action) =>
        string.Equals(action, nameof(HistoryAction.Install), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(action, nameof(HistoryAction.Update), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(action, nameof(HistoryAction.Rollback), StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs the fast Doctor subset that backs the Home health ring.</summary>
    private async Task RefreshHealthAsync(CancellationToken ct)
    {
        try
        {
            var report = await DoctorService.RunQuickHealthAsync(ct);
            ApplyHealthReport(report);
        }
        catch (OperationCanceledException)
        {
            // Page navigated away — keep whatever is already shown.
        }
        catch (Exception ex)
        {
            HasHealthData = false;
            HealthHeadline = "Not scanned";
            HealthCountsText = "The quick health scan could not run.";
            HealthDetail = ex.Message;
        }
    }

    private void ApplyHealthReport(DoctorReport report)
    {
        HealthPassedCount = report.PassedCount;
        HealthWarningCount = report.WarningCount;
        HealthFailedCount = report.FailedCount;
        HealthTotalCount = report.TotalCount;

        HasHealthData = report.TotalCount > 0;
        HealthScore = HasHealthData ? report.HealthScore : 0.0;

        HealthHeadline = !HasHealthData
            ? "Not scanned"
            : report.FailedCount > 0
                ? "Needs attention"
                : report.WarningCount > 0
                    ? "Minor issues"
                    : "Healthy";

        HealthCountsText = HasHealthData
            ? $"{report.PassedCount} passed • {report.WarningCount} warning{(report.WarningCount == 1 ? "" : "s")} • {report.FailedCount} failed"
            : "No checks ran";

        var problems = report.Checks
            .Where(c => c.Status != DoctorStatus.Passed)
            .Select(c => c.Title)
            .ToList();

        HealthDetail = problems.Count == 0
            ? "PATH, prerequisites and CLI conflicts all look good."
            : string.Join(" • ", problems.Take(3)) +
              (problems.Count > 3 ? $" (+{problems.Count - 3} more)" : string.Empty);
    }

    /// <summary>Picks the single most useful thing to do right now for the hero.</summary>
    public void UpdateNextBestAction()
    {
        if (!IsPathHealthy)
        {
            NextActionText = $"{PathReason} Run Doctor to fix it.";
            NextActionButtonText = "Run Doctor";
            NextActionTag = "Doctor";
            IsNextActionWarning = true;
        }
        else if (UpdateCount > 0)
        {
            NextActionText = UpdateCount == 1
                ? "1 tool update is available."
                : $"{UpdateCount} tool updates are available.";
            NextActionButtonText = "Review updates";
            NextActionTag = "Installed";
            IsNextActionWarning = false;
        }
        else if (HasActiveDownloads)
        {
            NextActionText = ActiveDownloadsCount == 1
                ? "1 download is in progress."
                : $"{ActiveDownloadsCount} downloads are in progress.";
            NextActionButtonText = "View downloads";
            NextActionTag = "Downloads";
            IsNextActionWarning = false;
        }
        else if (HasInstalledTools)
        {
            NextActionText = "Nothing to do — your tools are current and PATH is healthy.";
            NextActionButtonText = string.Empty;
            NextActionTag = string.Empty;
            IsNextActionWarning = false;
        }
        else
        {
            NextActionText = "Nothing installed yet — start from a curated stack or browse the catalog.";
            NextActionButtonText = "Browse catalog";
            NextActionTag = "Catalog";
            IsNextActionWarning = false;
        }

        HasNextAction = true;
    }

    /// <summary>Shortens the Doctor PATH summary into a phrase for the metric card.</summary>
    private static string CompactPathIssue(string summary)
    {
        if (string.IsNullOrWhiteSpace(summary)) return "PATH needs attention.";

        var text = summary.Trim();
        const string prefix = "Found ";
        const string suffix = " in User PATH.";

        if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) text = text[prefix.Length..];
        if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) text = text[..^suffix.Length];

        text = text.Trim().TrimEnd('.');
        return string.IsNullOrEmpty(text) ? "PATH needs attention." : $"{text} in PATH.";
    }

    private void BuildStacks(MainWindow mw)
    {
        var toolsById = HomeStackItemViewModel.IndexById(mw.Tools);

        var stackList = new List<HomeStackItemViewModel>();
        foreach (var bundle in mw.Bundles)
        {
            int installedInBundle = 0;
            foreach (var toolId in bundle.Tools)
            {
                if (toolsById.TryGetValue(toolId, out var tool))
                {
                    if (tool.IsInstalled)
                    {
                        installedInBundle++;
                    }
                }
            }

            stackList.Add(new HomeStackItemViewModel(bundle, installedInBundle, mw.Tools));
        }

        // Order stacks by relevance: partially installed first, then not started, then complete.
        var ordered = stackList
            .OrderBy(s => s.IsPartiallyInstalled ? 0 : (s.IsNotStarted ? 1 : 2))
            .ThenByDescending(s => s.InstalledCount)
            .ToList();

        Stacks.Clear();
        foreach (var item in ordered)
        {
            Stacks.Add(item);
        }
    }

    private void BuildPopularTools(MainWindow mw)
    {
        // Defined popular & essential tools
        var targetIds = new[]
        {
            "docker-desktop",
            "kubectl",
            "terraform",
            "git",
            "azure-cli",
            "awscli",
            "helm",
            "trivy"
        };

        var toolsById = HomeStackItemViewModel.IndexById(mw.Tools);

        // Detach before clearing — the old VMs subscribe to tools that live on.
        foreach (var vm in PopularTools.OfType<HomePopularToolItemViewModel>())
        {
            vm.Detach();
        }
        PopularTools.Clear();
        foreach (var id in targetIds)
        {
            if (toolsById.TryGetValue(id, out var tool))
            {
                PopularTools.Add(new HomePopularToolItemViewModel(tool));
            }
        }
    }

    public void BuildCoreFeatures(MainWindow mw)
    {
        TotalCatalogToolsCount = mw.Tools.Count;
        TotalStacksCount = mw.Bundles.Count;

        CoreFeatures.Clear();

        CoreFeatures.Add(new HomeFeatureCardViewModel
        {
            Id = "catalog",
            Glyph = "\uE8F1",
            Title = "Tool Catalog",
            Benefit = $"{TotalCatalogToolsCount} DevOps tools and cloud CLIs (AWS, Azure, GCP) from official sources.",
            ActionLabel = "Explore Catalog",
            NavigationTarget = "Catalog"
        });

        CoreFeatures.Add(new HomeFeatureCardViewModel
        {
            Id = "official",
            Glyph = "\uE897",
            Title = "Official Installers Only",
            Benefit = "Nothing bundled, nothing repackaged, and no silent installs — vendor setup wizards run interactively with standard UAC prompts.",
            ActionLabel = "Security Model",
            NavigationTarget = "About"
        });

        CoreFeatures.Add(new HomeFeatureCardViewModel
        {
            Id = "verified",
            Glyph = "\uEA18",
            Title = "Verified Downloads",
            Benefit = "HTTPS-only, SHA-256 integrity checks, and Authenticode signature verification.",
            ActionLabel = "Signature Policy",
            NavigationTarget = "Settings"
        });

        CoreFeatures.Add(new HomeFeatureCardViewModel
        {
            Id = "stacks",
            Glyph = "\uE8EC",
            Title = "Stacks & Bundles",
            Benefit = $"{TotalStacksCount} one-click role bundles and an interactive drag-and-drop stack builder.",
            ActionLabel = "Browse Stacks",
            NavigationTarget = "Stacks"
        });

        CoreFeatures.Add(new HomeFeatureCardViewModel
        {
            Id = "downloads",
            Glyph = "\uE896",
            Title = "Live Progress",
            Benefit = "Real-time download speeds, checksum validation, and a collapsible diagnostic log.",
            ActionLabel = "View Downloads",
            NavigationTarget = "Downloads"
        });

        CoreFeatures.Add(new HomeFeatureCardViewModel
        {
            Id = "installed",
            Glyph = "\uE73E",
            Title = "Installed & Updates",
            Benefit = $"{InstalledCount} tools detected; automated update checks with 1-click upgrade.",
            ActionLabel = "Manage Tools",
            NavigationTarget = "Installed"
        });

        CoreFeatures.Add(new HomeFeatureCardViewModel
        {
            Id = "doctor",
            Glyph = "\uE95E",
            Title = "Workstation Doctor",
            Benefit = "5-point health check: PATH duplicates, multi-version CLIs, and missing prerequisites.",
            ActionLabel = "Run Diagnostics",
            NavigationTarget = "Doctor"
        });

        CoreFeatures.Add(new HomeFeatureCardViewModel
        {
            Id = "cli",
            Glyph = "\uE756",
            Title = "Headless CLI Mode",
            Benefit = "Automate machine provisioning and CI with native flags (--install, --status).",
            ActionLabel = "View CLI Commands",
            NavigationTarget = "CLI:Docs"
        });

        CoreFeatures.Add(new HomeFeatureCardViewModel
        {
            Id = "notifications",
            Glyph = "\uEA8F",
            Title = "Tray & Notifications",
            Benefit = "Close-to-tray background scans, scheduler off-peak hours, and toast alerts.",
            ActionLabel = "Configure Alerts",
            NavigationTarget = "Settings"
        });
    }

    public void CheckTourEligibility()
    {
        ShowTourBanner = SettingsService.ShowOnboardingTips && !SettingsService.OnboardingCompleted;
    }

    public void DismissTour()
    {
        ShowTourBanner = false;
        SettingsService.OnboardingCompleted = true;
        SettingsService.SaveSettings();
    }

    public void UpdateSearchSuggestions(string query, MainWindow mw)
    {
        SearchSuggestions.Clear();
        if (string.IsNullOrWhiteSpace(query)) return;

        var matches = mw.Tools
            .Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        t.Category.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(5)
            .Select(t => t.Name)
            .ToList();

        foreach (var m in matches)
        {
            SearchSuggestions.Add(m);
        }
    }

    public async Task InstallToolAsync(ToolDefinition tool, MainWindow mw)
    {
        if (tool.Status == ToolStatus.Downloading) return;

        tool.IsSelected = true;
        if (!mw.DownloadQueue.Contains(tool))
        {
            mw.DownloadQueue.Add(tool);
        }

        SyncActiveDownloads();

        var wasInstalled = tool.IsInstalled;
        _ = Task.Run(async () =>
        {
            var succeeded = false;
            var message = $"The download of {tool.Name} did not complete. Check the Downloads page for details.";
            try
            {
                var dlFolder = DownloadService.DefaultDownloadsFolder;
                if (wasInstalled)
                {
                    DownloadService.DiscardStaleArtifact(tool, dlFolder);
                }
                await mw.DownloadSvc.DownloadAsync(tool, dlFolder);
                if (tool.Status == ToolStatus.Downloaded)
                {
                    var installRes = ArtifactService.Perform(tool, dlFolder);
                    succeeded = installRes.Success;
                    message = installRes.Message;
                    if (!succeeded)
                    {
                        ActivityLogService.Warn(tool.Name, installRes.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                message = ex.Message;
                ActivityLogService.Error(tool.Name, $"Install failed: {ex.Message}");
            }
            finally
            {
                _ = mw.DispatcherQueue.TryEnqueue(() =>
                {
                    SyncActiveDownloads();
                    if (tool.IsInstalled)
                    {
                        if (!wasInstalled && !_installedTools.Contains(tool))
                        {
                            _installedTools.Add(tool);
                            InstalledCount = _installedTools.Count;
                        }
                        HasInstalledTools = InstalledCount > 0;
                        var matchedUpdate = Updates.FirstOrDefault(u => u.Tool == tool);
                        if (matchedUpdate is not null && !tool.HasActionableUpdate)
                        {
                            Updates.Remove(matchedUpdate);
                        }
                        UpdateCount = Updates.Count;
                        HasUpdates = UpdateCount > 0;
                        CanUpdateAll = UpdateCount >= 2;
                    }
                    RefreshActivityHistory();
                    UpdateNextBestAction();
                    UpdateDynamicSubtitle();
                });

                ToastService.Show(
                    succeeded ? $"{tool.Name} ready" : $"{tool.Name} install failed",
                    message,
                    succeeded ? NoteKind.Success : NoteKind.Error);
            }
        });
    }

    public async Task UpdateToolAsync(ToolDefinition tool, MainWindow mw)
    {
        await InstallToolAsync(tool, mw);
    }

    public async Task UpdateAllAsync(MainWindow mw)
    {
        if (_isUpdatingAll) return;
        _isUpdatingAll = true;

        var toolsToUpdate = Updates.Select(u => u.Tool).ToList();
        foreach (var tool in toolsToUpdate)
        {
            // Drop the previously downloaded artifact so version-pinned file
            // names (e.g. "kubectl.exe") fetch the new release instead of
            // short-circuiting on the stale download.
            DownloadService.DiscardStaleArtifact(tool, DownloadService.DefaultDownloadsFolder);

            tool.IsSelected = true;
            if (!mw.DownloadQueue.Contains(tool))
            {
                mw.DownloadQueue.Add(tool);
            }
        }

        SyncActiveDownloads();

        try
        {
            var catalogSnapshot = mw.Tools.ToList();
            await Task.Run(() => SnapshotService.CapturePreUpdateSnapshot(catalogSnapshot));

            var dlFolder = DownloadService.DefaultDownloadsFolder;
            await mw.DownloadSvc.DownloadBatchAsync(toolsToUpdate, dlFolder);

            var succeeded = new List<ToolDefinition>();
            foreach (var tool in toolsToUpdate)
            {
                if (tool.Status == ToolStatus.Downloaded)
                {
                    // Extraction and signature checks are slow — keep them off the UI thread.
                    var installRes = await Task.Run(() => ArtifactService.Perform(tool, dlFolder));
                    if (installRes.Success)
                    {
                        succeeded.Add(tool);
                    }
                    else
                    {
                        ActivityLogService.Warn(tool.Name, installRes.Message);
                    }
                }
                else
                {
                    ActivityLogService.Warn(tool.Name, "Update download failed — kept in the updates list.");
                }
            }

            _ = mw.DispatcherQueue.TryEnqueue(() =>
            {
                SyncActiveDownloads();
                // Only drop the updates that actually applied; failed ones and
                // installers whose wizard is still open stay listed.
                foreach (var upd in Updates.Where(u => !u.Tool.HasActionableUpdate).ToList())
                {
                    Updates.Remove(upd);
                }
                InstalledCount = _installedTools.Count;
                HasInstalledTools = InstalledCount > 0;
                UpdateCount = Updates.Count;
                HasUpdates = UpdateCount > 0;
                CanUpdateAll = UpdateCount >= 2;
                RefreshActivityHistory();
                UpdateNextBestAction();
                UpdateDynamicSubtitle();
            });

            var allDone = succeeded.Count == toolsToUpdate.Count;
            var wizards = succeeded.Count(t => t.Kind == ArtifactKind.Installer);
            ToastService.Show(
                $"Update all finished ({succeeded.Count}/{toolsToUpdate.Count})",
                !allDone ? "Some tools could not be updated — they stay listed on the Home page."
                    : wizards > 0 ? $"Finish the setup wizard{(wizards == 1 ? "" : "s")} that opened to complete the updates."
                    : "All tools were updated.",
                allDone ? NoteKind.Success : NoteKind.Warning);
        }
        catch (Exception ex)
        {
            // A batch failure must not escape into the caller's async-void click
            // handler — surface it and keep the updates listed for a retry.
            ActivityLogService.Error("Updates", $"Update-all failed: {ex.Message}");
            ToastService.Show("Update all failed", ex.Message, NoteKind.Error);
            _ = mw.DispatcherQueue.TryEnqueue(SyncActiveDownloads);
        }
        finally
        {
            _isUpdatingAll = false;
        }
    }

    public void InstallStack(HomeStackItemViewModel stack, MainWindow mw)
    {
        var toolsById = HomeStackItemViewModel.IndexById(mw.Tools);
        var missingTools = new List<ToolDefinition>();

        foreach (var toolId in stack.Bundle.Tools)
        {
            if (toolsById.TryGetValue(toolId, out var tool))
            {
                if (!tool.IsInstalled && tool.Status != ToolStatus.Downloading)
                {
                    missingTools.Add(tool);
                }
            }
        }

        if (missingTools.Count == 0)
        {
            // Already complete, navigate to Catalog with bundle
            mw.NavigateToCatalogWithBundle(stack.Id);
            return;
        }

        foreach (var tool in missingTools)
        {
            tool.IsSelected = true;
            if (!mw.DownloadQueue.Contains(tool))
            {
                mw.DownloadQueue.Add(tool);
            }
        }

        SyncActiveDownloads();

        _ = Task.Run(async () =>
        {
            var dlFolder = DownloadService.DefaultDownloadsFolder;
            await mw.DownloadSvc.DownloadBatchAsync(missingTools, dlFolder);

            int installedCount = 0;
            foreach (var tool in missingTools)
            {
                if (tool.Status == ToolStatus.Downloaded)
                {
                    var installRes = ArtifactService.Perform(tool, dlFolder);
                    if (installRes.Success) installedCount++;
                    else ActivityLogService.Warn(tool.Name, installRes.Message);
                }
            }

            _ = mw.DispatcherQueue.TryEnqueue(() =>
            {
                SyncActiveDownloads();
                RefreshActivityHistory();
            });

            ToastService.Show(
                $"{stack.Name}: {installedCount} of {missingTools.Count} tools ready",
                installedCount == missingTools.Count
                    ? "Portable tools are deployed. Finish any setup wizards that opened."
                    : "Some tools could not be installed — see the Downloads page for details.",
                installedCount == missingTools.Count ? NoteKind.Success : NoteKind.Warning);
        });

        mw.NavigateTo("Downloads");
    }
}
