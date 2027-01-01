using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DevOpsToolsInstaller.Models;

namespace DevOpsToolsInstaller.Services;

/// <summary>One discovered tool update candidate.</summary>
public sealed record DiscoveredToolUpdate(
    ToolDefinition Tool,
    string InstalledVersion,
    string AvailableVersion,
    string ReleaseNotesPreview,
    bool IsPinned,
    bool IsIgnored);

/// <summary>
/// Background update automation (feature 4).
///
/// Handles:
///   - Automated periodic background checks for installed tools
///   - Windows toast notifications with release notes preview
///   - Respecting pinned and ignored versions (via UpdatePreferenceService)
///   - Maintenance windows: optional automated quiet installations during off-hours
/// </summary>
public sealed class UpdateAutomationService : IDisposable
{
    private static UpdateAutomationService? _instance;
    public static UpdateAutomationService Instance => _instance ??= new UpdateAutomationService();

    /// <summary>How often the service looks whether a check or maintenance run is due.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(10);

    private readonly Timer _checkTimer;
    private int _isChecking = 0;
    private DateTime? _lastCheckTime;
    private DateTime? _lastMaintenanceRun;
    private string _lastToastSignature = string.Empty;
    private List<DiscoveredToolUpdate> _lastDiscovered = new();

    public event Action<IReadOnlyList<DiscoveredToolUpdate>>? UpdatesDiscovered;

    public DateTime? LastCheckTime => _lastCheckTime;
    public IReadOnlyList<DiscoveredToolUpdate> LastDiscoveredUpdates => _lastDiscovered;

    private UpdateAutomationService()
    {
        _checkTimer = new Timer(OnTimerTick, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Starts background checks. Called once by the main window; the headless CLI
    /// only uses <see cref="CheckNowAsync"/> and never starts the timer.
    /// </summary>
    public void Start() => _checkTimer.Change(TimeSpan.FromSeconds(30), PollInterval);

    /// <summary>
    /// Re-evaluates the schedule right after a settings change.
    /// </summary>
    public void RefreshTimerSchedule() => _checkTimer.Change(TimeSpan.FromSeconds(5), PollInterval);

    private void OnTimerTick(object? state)
    {
        if (!SettingsService.AutoUpdateCheckEnabled) return;

        // Polling (rather than one long interval) means a short maintenance
        // window is never skipped because a 12-hour timer happened to fire
        // outside it.
        var interval = TimeSpan.FromHours(Math.Clamp(SettingsService.UpdateCheckIntervalHours, 1, 48));
        var checkDue = _lastCheckTime is null || DateTime.Now - _lastCheckTime >= interval;
        var maintenanceDue = IsMaintenanceActive &&
            (_lastMaintenanceRun is null || DateTime.Now - _lastMaintenanceRun >= TimeSpan.FromHours(24));

        if (checkDue || maintenanceDue)
        {
            _ = RunCheckCycleAsync(isAutomatic: true);
        }
    }

    private static bool IsMaintenanceActive =>
        SettingsService.MaintenanceWindowEnabled &&
        SettingsService.AutoInstallDuringMaintenance &&
        SettingsService.IsWithinMaintenanceWindow();

    /// <summary>
    /// The catalog to check. With the app open this is the shared list, so
    /// detected versions and progress show up on every page; headless runs load
    /// their own copy.
    /// </summary>
    private static async Task<IReadOnlyList<ToolDefinition>> GetCatalogAsync()
    {
        var mw = App.MainWindowInstance;
        var queue = UiDispatcher.Queue;
        if (mw is null || queue is null)
        {
            return await new CatalogService().LoadCatalogAsync();
        }

        var tcs = new TaskCompletionSource<IReadOnlyList<ToolDefinition>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = queue.TryEnqueue(async () =>
        {
            try
            {
                await mw.EnsureCatalogLoadedAsync();
                tcs.TrySetResult(mw.Tools.ToList());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        if (!queued) tcs.TrySetResult(Array.Empty<ToolDefinition>());
        return await tcs.Task;
    }

    /// <summary>
    /// Manually triggers an update check cycle.
    /// </summary>
    public Task<IReadOnlyList<DiscoveredToolUpdate>> CheckNowAsync()
    {
        return RunCheckCycleAsync(isAutomatic: false);
    }

    private async Task<IReadOnlyList<DiscoveredToolUpdate>> RunCheckCycleAsync(bool isAutomatic)
    {
        if (Interlocked.CompareExchange(ref _isChecking, 1, 0) != 0)
        {
            return _lastDiscovered;
        }

        try
        {
            _lastCheckTime = DateTime.Now;

            var catalog = await GetCatalogAsync();
            var dlFolder = DownloadService.DefaultDownloadsFolder;

            var installed = catalog
                .Where(t => UninstallService.IsInstalled(t, dlFolder) ||
                            File.Exists(Path.Combine(ArtifactService.BinFolder, t.FileName)))
                .ToList();

            var updates = new List<DiscoveredToolUpdate>();

            foreach (var tool in installed)
            {
                var curVer = !string.IsNullOrWhiteSpace(tool.DetectedVersion)
                    ? tool.DetectedVersion
                    : ProjectManifestService.TryGetInstalledVersion(tool);
                if (string.IsNullOrWhiteSpace(curVer)) continue;
                tool.DetectedVersion = curVer;

                bool isPinned = UpdatePreferenceService.IsPinned(tool.Id);
                bool isIgnored = UpdatePreferenceService.IsIgnored(tool.Id, tool.Version);

                // Only a genuinely newer catalog version counts — installs that are
                // ahead of the catalog must never be offered (or given) a downgrade.
                if (tool.HasUpdate)
                {
                    string notesPreview = string.Empty;
                    try
                    {
                        var notes = await ToolReleaseNotesService.GetReleaseNotesAsync(tool.DownloadUrl);
                        if (notes != null && !string.IsNullOrWhiteSpace(notes.Body))
                        {
                            var firstLine = notes.Body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                                .FirstOrDefault(l => !l.StartsWith("#") && !string.IsNullOrWhiteSpace(l)) ?? "";
                            notesPreview = firstLine.Length > 120 ? firstLine[..120] + "…" : firstLine;
                        }
                    }
                    catch { }

                    updates.Add(new DiscoveredToolUpdate(
                        tool, curVer, tool.Version, notesPreview, isPinned, isIgnored));
                }
            }

            _lastDiscovered = updates;
            UiDispatcher.Run(() => UpdatesDiscovered?.Invoke(updates));

            var actionableUpdates = updates.Where(u => !u.IsPinned && !u.IsIgnored).ToList();

            if (actionableUpdates.Count == 0)
            {
                if (!isAutomatic)
                {
                    ToastService.Show("Tools Up-to-Date", "All installed tools match the latest catalog versions.");
                }
                return updates;
            }

            // Maintenance Window check: if enabled and inside the window, auto-install!
            if (isAutomatic && IsMaintenanceActive)
            {
                _lastMaintenanceRun = DateTime.Now;
                ActivityLogService.Info("Maintenance Window", $"Applying {DevOpsToolsInstaller.Helpers.Plural.Count(actionableUpdates.Count, "update")} during maintenance window...");
                var dl = new DownloadService();
                int successCount = 0;
                var readyToInstall = new List<string>();

                foreach (var update in actionableUpdates)
                {
                    try
                    {
                        var t = update.Tool;
                        if (t.Status is ToolStatus.Downloading or ToolStatus.Scheduled || t.IsPreviousVersionSelected) continue;

                        DownloadService.DiscardStaleArtifact(t, dlFolder);
                        await dl.DownloadAsync(t, dlFolder);
                        if (t.Status != ToolStatus.Downloaded) continue;

                        // Vendor wizards need a person in front of them, so those are
                        // only downloaded; portable tools are deployed right away.
                        if (t.Kind is ArtifactKind.Archive or ArtifactKind.Binary)
                        {
                            if (ArtifactService.Perform(t, dlFolder).Success) successCount++;
                        }
                        else
                        {
                            readyToInstall.Add(t.Name);
                        }
                    }
                    catch (Exception ex)
                    {
                        ActivityLogService.Warn(update.Tool.Name, $"Maintenance update failed: {ex.Message}");
                    }
                }

                var maintMsg = $"{successCount} of {actionableUpdates.Count} tool update{(actionableUpdates.Count == 1 ? "" : "s")} applied.";
                if (readyToInstall.Count > 0)
                {
                    maintMsg += $" Downloaded and ready to install: {string.Join(", ", readyToInstall)}.";
                }
                ActivityLogService.Success("Maintenance Window", maintMsg);
                ToastService.Show("Maintenance window finished", maintMsg, NoteKind.Update);
            }
            else
            {
                // Surface a toast with release notes — once per set of updates, so the
                // periodic check does not repeat itself.
                var signature = string.Join("|", actionableUpdates.Select(u => $"{u.Tool.Id}@{u.AvailableVersion}"));
                if (SettingsService.ShowUpdateToastWithReleaseNotes &&
                    (!isAutomatic || signature != _lastToastSignature))
                {
                    _lastToastSignature = signature;
                    if (actionableUpdates.Count == 1)
                    {
                        var u = actionableUpdates[0];
                        var note = string.IsNullOrWhiteSpace(u.ReleaseNotesPreview)
                            ? $"v{u.InstalledVersion} → v{u.AvailableVersion}"
                            : $"v{u.InstalledVersion} → v{u.AvailableVersion} • {u.ReleaseNotesPreview}";

                        ToastService.Show($"Update available: {u.Tool.Name}", note, NoteKind.Update);
                    }
                    else
                    {
                        var names = string.Join(", ", actionableUpdates.Take(3).Select(u => u.Tool.Name));
                        var extra = actionableUpdates.Count > 3 ? $" and {actionableUpdates.Count - 3} more" : "";
                        var msg = $"{actionableUpdates.Count} updates available ({names}{extra}). Open Installed to review.";

                        ToastService.Show("Tool updates available", msg, NoteKind.Update);
                    }
                }
            }

            return updates;
        }
        catch (Exception ex)
        {
            ActivityLogService.Warn("Update Automation", $"Check failed: {ex.Message}");
            return _lastDiscovered;
        }
        finally
        {
            Interlocked.Exchange(ref _isChecking, 0);
        }
    }

    public void Dispose()
    {
        _checkTimer.Dispose();
    }
}
