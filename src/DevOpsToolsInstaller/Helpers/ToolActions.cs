using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller.Helpers;

/// <summary>
/// Shared single-tool download/install action used by the tool detail page
/// and the Ctrl+K command palette. Runs on a background thread; progress is
/// visible on the Downloads page and completion lands in a toast.
/// </summary>
public static class ToolActions
{
    /// <summary>Tools with a run in flight, so a double-click cannot launch an installer twice.</summary>
    private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Downloads <paramref name="tool"/> and optionally installs it. Tools that are
    /// already installed are only processed when a newer catalog release or a
    /// different version has been picked.
    /// </summary>
    /// <param name="bypassSchedule">Ignore the off-peak window (the "Start now" action).</param>
    public static void RunInBackground(ToolDefinition tool, bool installAfter, bool bypassSchedule = false)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var changesVersion = tool.HasUpdate || tool.IsPreviousVersionSelected;
        if (tool.Status == ToolStatus.Downloading) return;
        if (tool.IsInstalled && !changesVersion) return;
        if (tool.Status == ToolStatus.Downloaded && !installAfter && !changesVersion) return;

        if (!mw.DownloadQueue.Contains(tool))
        {
            mw.DownloadQueue.Add(tool);
        }

        if (!bypassSchedule && DownloadSchedulerService.IsOffPeakActive)
        {
            tool.Status = ToolStatus.Scheduled;
            tool.Progress = 0;
            ActivityLogService.Info(tool.Name, $"Transfer scheduled for off-peak window ({SettingsService.GetScheduleWindowDescription()}).");
            if (SettingsService.EnableNotifications)
            {
                ToastService.Show($"{tool.Name} Scheduled", $"Download scheduled for off-peak hours ({SettingsService.GetScheduleWindowDescription()}).", NoteKind.Update);
            }
            return;
        }

        if (!InFlight.TryAdd(tool.Id, 0)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                var dlFolder = DownloadService.DefaultDownloadsFolder;

                if (tool.SelectedBackend != ToolBackend.Direct && installAfter)
                {
                    tool.Status = ToolStatus.Downloading;
                    var bRes = await ToolBackendService.InstallWithBackendAsync(tool, tool.SelectedBackend, dlFolder);
                    if (bRes.Success)
                    {
                        tool.IsInstalled = true;
                        tool.DetectedVersion = tool.SelectedVersion;
                        tool.Status = ToolStatus.Downloaded;
                        tool.Progress = 100;

                        _ = Task.Run(async () =>
                        {
                            var probe = await CliHealthService.ProbeToolAsync(tool, timeoutSeconds: 3);
                            if (probe.Success && !string.IsNullOrWhiteSpace(probe.DetectedVersion))
                            {
                                tool.DetectedVersion = probe.DetectedVersion;
                            }
                        });
                    }
                    else
                    {
                        tool.Status = ToolStatus.Failed;
                        tool.Progress = 0;
                    }

                    ToastService.Show(
                        $"{tool.Name} ({tool.SelectedBackend.ShortName()})",
                        bRes.Message,
                        bRes.Success ? NoteKind.Success : NoteKind.Error);
                    return;
                }

                if (tool.IsInstalled && changesVersion)
                {
                    DownloadService.DiscardStaleArtifact(tool, dlFolder);
                }

                await mw.DownloadSvc.DownloadBatchAsync(new[] { tool }, dlFolder, maxConcurrency: 1);

                if (tool.Status == ToolStatus.Downloaded && installAfter)
                {
                    var res = ArtifactService.Perform(tool, dlFolder);
                    ToastService.Show(
                        res.Success ? $"{tool.Name} ready" : $"{tool.Name} needs attention",
                        res.Message,
                        res.Success ? NoteKind.Success : NoteKind.Warning);
                }
                else if (tool.Status == ToolStatus.Downloaded)
                {
                    ToastService.Show($"{tool.Name} downloaded", "Ready to install from the Downloads page.", NoteKind.Success);
                }
                else
                {
                    ToastService.Show($"{tool.Name} download failed", "Check your connection and try again.", NoteKind.Error);
                }
            }
            catch (Exception ex)
            {
                // Never leave the row spinning on "Downloading" after a fault.
                if (tool.Status == ToolStatus.Downloading)
                {
                    tool.Status = ToolStatus.Failed;
                    tool.Progress = 0;
                }
                ActivityLogService.Error(tool.Name, $"Install failed: {ex.Message}");
                ToastService.Show($"{tool.Name} failed", ex.Message, NoteKind.Error);
            }
            finally
            {
                InFlight.TryRemove(tool.Id, out _);
            }
        });
    }
}
