using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DevOpsToolsInstaller.Models;

using DevOpsToolsInstaller.Helpers;

namespace DevOpsToolsInstaller.Services;

public enum AppTheme
{
    Default,
    Light,
    Dark
}

/// <summary>
/// Window material (system backdrop) applied to the title bar, sidebar and
/// window chrome. The window content itself always sits on an opaque,
/// theme-aware surface so the wallpaper never bleeds through behind pages.
/// </summary>
public enum WindowMaterial
{
    /// <summary>Neutral, subtle Mica tint (default). Least wallpaper influence.</summary>
    Mica,
    /// <summary>Deeper, more saturated Mica Alt tint.</summary>
    MicaAlt,
    /// <summary>Translucent acrylic blur.</summary>
    Acrylic,
    /// <summary>No system material — a fully opaque, solid theme background.</summary>
    None
}

/// <summary>
/// How strictly the app treats vendor installers with missing or untrusted
/// digital signatures before they are launched.
/// </summary>
public enum SignaturePolicy
{
    /// <summary>Show a confirmation warning before launching (default).</summary>
    Warn,
    /// <summary>Refuse to launch installers without a verified trusted signature.</summary>
    BlockUnsigned
}

public static class SettingsService
{
    private static readonly string SettingsFilePath = DevOpsToolsInstaller.Helpers.AppPaths.SettingsFile;

    public static AppTheme Theme { get; set; } = AppTheme.Default;

    /// <summary>
    /// Window material for the title bar and sidebar. Defaults to the neutral
    /// <see cref="WindowMaterial.Mica"/> so the chrome does not pick up a strong
    /// wallpaper tint that clashes with the opaque content surface.
    /// </summary>
    public static WindowMaterial WindowMaterial { get; set; } = WindowMaterial.Mica;

    private static string? _customDownloadsFolder;
    public static string DownloadsFolder
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_customDownloadsFolder) && Directory.Exists(_customDownloadsFolder))
                return _customDownloadsFolder;

            var defaultFolder = Path.Combine(DevOpsToolsInstaller.Helpers.AppPaths.Root, "Downloads");
            Directory.CreateDirectory(defaultFolder);
            return defaultFolder;
        }
        set
        {
            _customDownloadsFolder = value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                try { Directory.CreateDirectory(value); } catch { }
            }
        }
    }

    public static bool CheckForUpdatesOnStartup { get; set; } = true;
    public static DateTime? LastUpdateCheckTime { get; set; }

    /// <summary>Show Windows toast notifications for background events.</summary>
    public static bool EnableNotifications { get; set; } = true;

    /// <summary>Closing the window hides it to the system tray instead of exiting.</summary>
    public static bool CloseToTray { get; set; } = true;

    /// <summary>How unsigned/untrusted vendor installers are handled before launch.</summary>
    public static SignaturePolicy SignaturePolicy { get; set; } = SignaturePolicy.Warn;

    /// <summary>Route all HTTP(S) traffic (downloads, catalog, update checks) through a proxy.</summary>
    public static bool ProxyEnabled { get; set; } = false;

    // ── Window & session state ───────────────────────────────────────────
    /// <summary>Persisted window bounds as "x,y,w,h" in Win32 screen pixels.</summary>
    public static string WindowBounds { get; set; } = string.Empty;
    /// <summary>Last visited page tag (Home/Catalog/…), restored on launch.</summary>
    public static string LastPage { get; set; } = string.Empty;
    /// <summary>Whether the first-run TeachingTip onboarding should be offered.</summary>
    public static bool ShowOnboardingTips { get; set; } = true;
    /// <summary>Set once the onboarding sequence has been fully shown.</summary>
    public static bool OnboardingCompleted { get; set; } = false;

    /// <summary>Proxy address, e.g. "http://proxy.corp.local:8080".</summary>
    public static string ProxyUrl { get; set; } = string.Empty;

    /// <summary>Optional proxy credentials. Stored in the local settings file.</summary>
    public static string ProxyUsername { get; set; } = string.Empty;
    public static string ProxyPassword { get; set; } = string.Empty;

    /// <summary>Maximum download bandwidth limit in MB/s. 0 means unlimited.</summary>
    public static int BandwidthLimitMBps { get; set; } = 0;

    /// <summary>Optional custom or private catalog feed URL or local json file path.</summary>
    public static string CustomCatalogSource { get; set; } = string.Empty;

    /// <summary>
    /// Master switch for user-authored pre/post-install hooks. Off by default so
    /// no shell command ever runs unless the user explicitly opts in.
    /// </summary>
    public static bool HooksEnabled { get; set; } = false;

    /// <summary>
    /// Optional sync folder (OneDrive/Dropbox/network share) used to merge
    /// profiles, custom tools, hooks and snapshots across machines.
    /// </summary>
    public static string SyncFolder { get; set; } = string.Empty;

    /// <summary>Timestamp of the last successful profile sync.</summary>
    public static DateTime? LastSyncTime { get; set; }

    /// <summary>Schedule artifact downloads during off-peak hours only.</summary>
    public static bool DownloadScheduleEnabled { get; set; } = false;

    /// <summary>Off-peak schedule start hour (0-23, 24-hour format). Default is 23 (11 PM).</summary>
    public static int ScheduleStartHour { get; set; } = 23;

    /// <summary>Off-peak schedule end hour (0-23, 24-hour format). Default is 7 (7 AM).</summary>
    public static int ScheduleEndHour { get; set; } = 7;

    /// <summary>Automated background periodic update checks for installed tools.</summary>
    public static bool AutoUpdateCheckEnabled { get; set; } = true;

    /// <summary>Interval in hours between background update checks (4, 8, 12, 24).</summary>
    public static int UpdateCheckIntervalHours { get; set; } = 12;

    /// <summary>Dedicated maintenance window for tool updates.</summary>
    public static bool MaintenanceWindowEnabled { get; set; } = false;

    /// <summary>Maintenance window start hour (0-23). Default is 2 (2 AM).</summary>
    public static int MaintenanceStartHour { get; set; } = 2;

    /// <summary>Maintenance window end hour (0-23). Default is 5 (5 AM).</summary>
    public static int MaintenanceEndHour { get; set; } = 5;

    /// <summary>Automatically install approved updates during the maintenance window without prompting.</summary>
    public static bool AutoInstallDuringMaintenance { get; set; } = false;

    /// <summary>Show Windows toast notifications with release notes when updates are detected.</summary>
    public static bool ShowUpdateToastWithReleaseNotes { get; set; } = true;

    public static bool IsWithinMaintenanceWindow()
    {
        if (!MaintenanceWindowEnabled) return true;
        return IsHourInWindow(DateTime.Now.Hour, MaintenanceStartHour, MaintenanceEndHour);
    }

    /// <summary>
    /// Whether <paramref name="hour"/> falls inside a start/end window. Windows may
    /// cross midnight; identical start and end hours mean "all day".
    /// </summary>
    public static bool IsHourInWindow(int hour, int start, int end)
    {
        if (start == end) return true;
        return start < end
            ? hour >= start && hour < end
            : hour >= start || hour < end;
    }

    public static string GetMaintenanceWindowDescription()
    {
        var startAmPm = DateTime.Today.AddHours(MaintenanceStartHour).ToString("h:mm tt");
        var endAmPm = DateTime.Today.AddHours(MaintenanceEndHour).ToString("h:mm tt");
        return $"{startAmPm} - {endAmPm}";
    }

    /// <summary>Automatically retry failed downloads after network drops or transient errors.</summary>
    public static bool AutoRetryFailedDownloads { get; set; } = true;

    /// <summary>Interval in minutes between automatic download retries.</summary>
    public static int AutoRetryIntervalMinutes { get; set; } = 10;

    /// <summary>
    /// Automatically delete completed download artifacts older than this many
    /// days when the app starts (Settings → Storage). 0 disables auto-cleanup.
    /// Never removes files belonging to an in-flight transfer.
    /// </summary>
    public static int AutoCleanDownloadsAfterDays { get; set; } = 0;

    /// <summary>Collapsible bottom log drawer height in pixels (default 260).</summary>
    public static double LogDrawerHeight { get; set; } = 260.0;

    /// <summary>Whether the bottom log drawer is currently open.</summary>
    public static bool LogDrawerIsOpen { get; set; } = false;

    /// <summary>Whether live log drawer auto-scroll is enabled.</summary>
    public static bool LogDrawerAutoScroll { get; set; } = true;

    /// <summary>Active level filter in the live log drawer ("All", "Info", "Warning", "Error").</summary>
    public static string LogDrawerLevelFilter { get; set; } = "All";

    /// <summary>Redact the username and machine name when copying the Doctor report.</summary>
    public static bool DoctorRedactReport { get; set; } = true;

    /// <summary>Run a background workstation health re-check when the app starts.</summary>
    public static bool DoctorRecheckOnStartup { get; set; } = false;

    /// <summary>Default installation backend: Direct vendor download (default, zero bloat), or winget/scoop/choco.</summary>
    public static Models.ToolBackend DefaultBackend { get; set; } = Models.ToolBackend.Direct;

    public static bool IsWithinScheduleWindow()
    {
        if (!DownloadScheduleEnabled) return true;
        return IsHourInWindow(DateTime.Now.Hour, ScheduleStartHour, ScheduleEndHour);
    }

    public static string GetScheduleWindowDescription()
    {
        var startAmPm = DateTime.Today.AddHours(ScheduleStartHour).ToString("h:mm tt");
        var endAmPm = DateTime.Today.AddHours(ScheduleEndHour).ToString("h:mm tt");
        return $"{startAmPm} – {endAmPm}";
    }

    public static void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFilePath)) return;
            var json = File.ReadAllText(SettingsFilePath);
            using var doc = JsonDocument.Parse(json);

            // Each property is isolated: one malformed value (hand-edited or
            // partially-written settings.json) must not abort the whole load
            // and silently reset every setting after it back to defaults.
            void Read(string name, Action<System.Text.Json.JsonElement> apply)
            {
                try
                {
                    if (doc.RootElement.TryGetProperty(name, out var el))
                    {
                        apply(el);
                    }
                }
                catch (Exception ex)
                {
                    ActivityLogService.Warn("Settings",
                        $"Setting '{name}' could not be read from settings.json — keeping its current value ({ex.Message}).");
                }
            }

            Read("Theme", el => { if (Enum.TryParse<AppTheme>(el.GetString(), out var theme)) Theme = theme; });
            Read("WindowMaterial", el => { if (Enum.TryParse<WindowMaterial>(el.GetString(), out var material)) WindowMaterial = material; });
            Read("DownloadsFolder", el =>
            {
                var dl = el.GetString();
                if (!string.IsNullOrWhiteSpace(dl))
                {
                    DownloadsFolder = dl;
                }
            });
            Read("CheckForUpdatesOnStartup", el => CheckForUpdatesOnStartup = el.GetBoolean());
            Read("LastUpdateCheckTime", el => { if (DateTime.TryParse(el.GetString(), out var lastCheck)) LastUpdateCheckTime = lastCheck; });
            Read("EnableNotifications", el => EnableNotifications = el.GetBoolean());
            Read("CloseToTray", el => CloseToTray = el.GetBoolean());
            Read("SignaturePolicy", el => { if (Enum.TryParse<SignaturePolicy>(el.GetString(), out var policy)) SignaturePolicy = policy; });
            Read("ProxyEnabled", el => ProxyEnabled = el.GetBoolean());
            Read("ProxyUrl", el => ProxyUrl = el.GetString() ?? string.Empty);
            Read("ProxyUsername", el => ProxyUsername = el.GetString() ?? string.Empty);
            Read("ProxyPassword", el => ProxyPassword = el.GetString() ?? string.Empty);
            Read("WindowBounds", el => WindowBounds = el.GetString() ?? string.Empty);
            Read("LastPage", el => LastPage = el.GetString() ?? string.Empty);
            Read("ShowOnboardingTips", el => ShowOnboardingTips = el.GetBoolean());
            Read("OnboardingCompleted", el => OnboardingCompleted = el.GetBoolean());
            Read("BandwidthLimitMBps", el => BandwidthLimitMBps = el.GetInt32());
            Read("CustomCatalogSource", el => CustomCatalogSource = el.GetString() ?? string.Empty);
            Read("HooksEnabled", el => HooksEnabled = el.GetBoolean());
            Read("SyncFolder", el => SyncFolder = el.GetString() ?? string.Empty);
            Read("LastSyncTime", el => { if (DateTime.TryParse(el.GetString(), out var lastSync)) LastSyncTime = lastSync; });
            Read("DownloadScheduleEnabled", el => DownloadScheduleEnabled = el.GetBoolean());
            Read("ScheduleStartHour", el => ScheduleStartHour = Math.Clamp(el.GetInt32(), 0, 23));
            Read("ScheduleEndHour", el => ScheduleEndHour = Math.Clamp(el.GetInt32(), 0, 23));
            Read("AutoUpdateCheckEnabled", el => AutoUpdateCheckEnabled = el.GetBoolean());
            Read("UpdateCheckIntervalHours", el => UpdateCheckIntervalHours = el.GetInt32());
            Read("MaintenanceWindowEnabled", el => MaintenanceWindowEnabled = el.GetBoolean());
            Read("MaintenanceStartHour", el => MaintenanceStartHour = Math.Clamp(el.GetInt32(), 0, 23));
            Read("MaintenanceEndHour", el => MaintenanceEndHour = Math.Clamp(el.GetInt32(), 0, 23));
            Read("AutoInstallDuringMaintenance", el => AutoInstallDuringMaintenance = el.GetBoolean());
            Read("ShowUpdateToastWithReleaseNotes", el => ShowUpdateToastWithReleaseNotes = el.GetBoolean());
            Read("AutoRetryFailedDownloads", el => AutoRetryFailedDownloads = el.GetBoolean());
            Read("AutoRetryIntervalMinutes", el => AutoRetryIntervalMinutes = el.GetInt32());
            Read("AutoCleanDownloadsAfterDays", el => AutoCleanDownloadsAfterDays = Math.Clamp(el.GetInt32(), 0, 365));
            Read("LogDrawerHeight", el => LogDrawerHeight = Math.Clamp(el.GetDouble(), 120.0, 700.0));
            Read("LogDrawerIsOpen", el => LogDrawerIsOpen = el.GetBoolean());
            Read("LogDrawerAutoScroll", el => LogDrawerAutoScroll = el.GetBoolean());
            Read("LogDrawerLevelFilter", el =>
            {
                var filt = el.GetString();
                if (!string.IsNullOrWhiteSpace(filt)) LogDrawerLevelFilter = filt;
            });
            Read("DoctorRedactReport", el => DoctorRedactReport = el.GetBoolean());
            Read("DoctorRecheckOnStartup", el => DoctorRecheckOnStartup = el.GetBoolean());
            Read("DefaultBackend", el => DefaultBackend = Models.ToolBackendExtensions.Parse(el.GetString()));
        }
        catch (Exception ex)
        {
            // Unreadable settings file (locked, invalid JSON, …) — fall back to defaults.
            ActivityLogService.Warn("Settings", $"settings.json could not be loaded: {ex.Message}");
        }
    }

    public static void SaveSettings()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var data = new
            {
                Theme = Theme.ToString(),
                WindowMaterial = WindowMaterial.ToString(),
                // Keep the configured folder even while its drive is unplugged —
                // the getter falls back to the default in the meantime.
                DownloadsFolder = string.IsNullOrWhiteSpace(_customDownloadsFolder) ? DownloadsFolder : _customDownloadsFolder,
                CheckForUpdatesOnStartup = CheckForUpdatesOnStartup,
                LastUpdateCheckTime = LastUpdateCheckTime?.ToString("o"),
                EnableNotifications = EnableNotifications,
                CloseToTray = CloseToTray,
                SignaturePolicy = SignaturePolicy.ToString(),
                ProxyEnabled = ProxyEnabled,
                ProxyUrl = ProxyUrl,
                ProxyUsername = ProxyUsername,
                ProxyPassword = ProxyPassword,
                WindowBounds = WindowBounds,
                LastPage = LastPage,
                ShowOnboardingTips = ShowOnboardingTips,
                OnboardingCompleted = OnboardingCompleted,
                BandwidthLimitMBps = BandwidthLimitMBps,
                CustomCatalogSource = CustomCatalogSource,
                HooksEnabled = HooksEnabled,
                SyncFolder = SyncFolder,
                LastSyncTime = LastSyncTime?.ToString("o"),
                DownloadScheduleEnabled = DownloadScheduleEnabled,
                ScheduleStartHour = ScheduleStartHour,
                ScheduleEndHour = ScheduleEndHour,
                AutoUpdateCheckEnabled = AutoUpdateCheckEnabled,
                UpdateCheckIntervalHours = UpdateCheckIntervalHours,
                MaintenanceWindowEnabled = MaintenanceWindowEnabled,
                MaintenanceStartHour = MaintenanceStartHour,
                MaintenanceEndHour = MaintenanceEndHour,
                AutoInstallDuringMaintenance = AutoInstallDuringMaintenance,
                ShowUpdateToastWithReleaseNotes = ShowUpdateToastWithReleaseNotes,
                AutoRetryFailedDownloads = AutoRetryFailedDownloads,
                AutoRetryIntervalMinutes = AutoRetryIntervalMinutes,
                AutoCleanDownloadsAfterDays = AutoCleanDownloadsAfterDays,
                LogDrawerHeight = LogDrawerHeight,
                LogDrawerIsOpen = LogDrawerIsOpen,
                LogDrawerAutoScroll = LogDrawerAutoScroll,
                LogDrawerLevelFilter = LogDrawerLevelFilter,
                DoctorRedactReport = DoctorRedactReport,
                DoctorRecheckOnStartup = DoctorRecheckOnStartup,
                DefaultBackend = DefaultBackend.ShortName()
            };
            var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });

            // Atomic + serialized write: settings are saved from the UI thread
            // and from background update checks at the same time, and a crash
            // or power loss mid-write used to leave a truncated settings.json
            // that silently reset every preference on the next launch.
            lock (SaveLock)
            {
                var tmp = SettingsFilePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, SettingsFilePath, overwrite: true);
            }
        }
        catch
        {
            // Ignore write errors
        }
    }

    private static readonly object SaveLock = new();

    // ── User PATH Environment Variable Management ────────────────────────

    /// <summary>
    /// Checks whether the specified folder is present in the current user's PATH.
    /// </summary>
    public static bool IsFolderOnUserPath(string folder)
    {
        try
        {
            var userPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
            var processPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process) ?? "";
            var combined = userPath + Path.PathSeparator + processPath;

            var cleanTarget = folder.Trim().TrimEnd('\\', '/');

            return combined
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Any(p => string.Equals(p.Trim().TrimEnd('\\', '/'), cleanTarget, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Safely appends the specified folder to the User's persistent PATH environment variable.
    /// </summary>
    public static bool AddToUserPath(string folder)
    {
        try
        {
            var userPath = UserEnvironmentStore.ReadRaw("Path") ?? "";
            var cleanTarget = folder.Trim().TrimEnd('\\', '/');

            // Existing entries are kept exactly as written (%VAR% references,
            // drive roots such as "D:\") — only the comparison is normalized.
            var entries = userPath
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            if (!entries.Any(p => string.Equals(
                    UserEnvironmentStore.NormalizePathEntry(p), cleanTarget, StringComparison.OrdinalIgnoreCase)))
            {
                entries.Add(folder.Trim().TrimEnd('\\', '/'));
                UserEnvironmentStore.Write("Path", string.Join(Path.PathSeparator, entries));

                // Also update process PATH for immediate availability
                var procPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process) ?? "";
                Environment.SetEnvironmentVariable("PATH", procPath + Path.PathSeparator + folder, EnvironmentVariableTarget.Process);
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Safely removes the specified folder from the User's persistent PATH environment variable.
    /// </summary>
    public static bool RemoveFromUserPath(string folder)
    {
        try
        {
            var userPath = UserEnvironmentStore.ReadRaw("Path") ?? "";
            var cleanTarget = folder.Trim().TrimEnd('\\', '/');

            var entries = userPath
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => !string.Equals(
                    UserEnvironmentStore.NormalizePathEntry(p), cleanTarget, StringComparison.OrdinalIgnoreCase))
                .ToList();

            UserEnvironmentStore.Write("Path", string.Join(Path.PathSeparator, entries));

            // Keep this process in step, or IsFolderOnUserPath would still say "yes".
            var procPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, procPath
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !string.Equals(
                    UserEnvironmentStore.NormalizePathEntry(p), cleanTarget, StringComparison.OrdinalIgnoreCase))));
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ── Desktop & Start Menu Shortcuts ────────────────────────────────────

    public static string DesktopShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        "DevOps Tools Installer.lnk");

    public static string StartMenuShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        "DevOps Tools Installer.lnk");

    public static bool HasDesktopShortcut() => File.Exists(DesktopShortcutPath);
    public static bool HasStartMenuShortcut() => File.Exists(StartMenuShortcutPath);

    public static bool CreateDesktopShortcut() => CreateShortcut(DesktopShortcutPath);
    public static bool CreateStartMenuShortcut() => CreateShortcut(StartMenuShortcutPath);

    private static bool CreateShortcut(string shortcutPath)
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                exePath = Path.Combine(AppContext.BaseDirectory, "DevOpsToolsInstaller.exe");
            }

            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (!File.Exists(iconPath))
            {
                iconPath = exePath;
            }

            var escapedShortcut = shortcutPath.Replace("'", "''");
            var escapedTarget = exePath.Replace("'", "''");
            var escapedWorking = (Path.GetDirectoryName(exePath) ?? "").Replace("'", "''");
            var escapedIcon = iconPath.Replace("'", "''");

            var psCommand = $"$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{escapedShortcut}'); $s.TargetPath = '{escapedTarget}'; $s.WorkingDirectory = '{escapedWorking}'; $s.IconLocation = '{escapedIcon},0'; $s.Description = 'DevOps Tools Installer'; $s.Save()";

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -Command \"{psCommand}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var proc = System.Diagnostics.Process.Start(psi);
            proc?.WaitForExit(3000);
            return File.Exists(shortcutPath);
        }
        catch
        {
            return false;
        }
    }
}
