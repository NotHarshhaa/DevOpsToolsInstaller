using System;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using CommunityToolkit.WinUI.Controls;
using DevOpsToolsInstaller.Controls;
using DevOpsToolsInstaller.Helpers;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
        SettingsLogoImage.Source = AppLogoHelper.GetLogoImage();
        SettingsAuthorPicture.ProfilePicture = AppLogoHelper.GetAuthorImage();
        SettingsVersionText.Text = $"v{AppUpdaterService.CurrentVersion}";
        Loaded += SettingsPage_Loaded;
    }

    private AppReleaseInfo? _discoveredRelease;

    /// <summary>True when the latest check was against the Microsoft Store, so the banner install button routes to the Store flow instead of the GitHub update dialog.</summary>
    private bool _isStoreUpdate;

    // Settings search state: remembers which expanders were open before the
    // first search so clearing the box restores the user's layout.
    private bool _filterActive;
    private readonly Dictionary<SettingsExpander, bool> _expandState = new();

    // Programmatic IsOn/SelectedItem assignments in Loaded fire the same
    // Toggled/SelectionChanged handlers a user click would — saving settings
    // and popping notices on every page visit. Suppressed while the UI
    // reflects persisted state.
    private bool _suppressSettingsEvents;

    private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _suppressSettingsEvents = true;
        try
        {
            LoadSettingsIntoControls();
        }
        finally
        {
            _suppressSettingsEvents = false;
        }
    }

    private void LoadSettingsIntoControls()
    {
        var dlFolder = DownloadService.DefaultDownloadsFolder;
        DownloadPathText.Text = dlFolder;
        ToolsPathText.Text = ArtifactService.BinFolder;
        UpdateStorageInfo(dlFolder);
        UpdatePathStatus();
        UpdatePathDoctorSummary();
        UpdateCompletionStatus();
        UpdateLastCheckedDisplay();
        AutoUpdateToggle.IsOn = SettingsService.CheckForUpdatesOnStartup;
        ToolAutoUpdateToggle.IsOn = SettingsService.AutoUpdateCheckEnabled;
        ToolUpdateToastToggle.IsOn = SettingsService.ShowUpdateToastWithReleaseNotes;
        MaintenanceWindowToggle.IsOn = SettingsService.MaintenanceWindowEnabled;
        AutoInstallDuringMaintenanceToggle.IsOn = SettingsService.AutoInstallDuringMaintenance;
        NotificationsToggle.IsOn = SettingsService.EnableNotifications;
        CloseToTrayToggle.IsOn = SettingsService.CloseToTray;
        OnboardingToggle.IsOn = SettingsService.ShowOnboardingTips || !SettingsService.OnboardingCompleted;

        // Hooks & automation section
        HooksPathText.Text = HookService.StorageFolder;
        HooksToggle.IsOn = SettingsService.HooksEnabled;
        UpdateHooksWarning();

        // Set theme selector active value
        var currentTheme = SettingsService.Theme;
        foreach (ComboBoxItem item in ThemeComboBox.Items)
        {
            if (item.Tag as string == currentTheme.ToString())
            {
                ThemeComboBox.SelectedItem = item;
                break;
            }
        }

        // Window material selector
        foreach (ComboBoxItem item in MaterialComboBox.Items)
        {
            if (item.Tag as string == SettingsService.WindowMaterial.ToString())
            {
                MaterialComboBox.SelectedItem = item;
                break;
            }
        }

        // Transparency-off / high-contrast fallback: the window is drawn with an
        // opaque surface, so explain why the material choice has no visible
        // effect and disable the selector.
        if (!SystemBackdropHelper.TransparencyEffectsEnabled)
        {
            MaterialCard.Description =
                "Windows transparency effects are off (or a high-contrast theme is active), so the window always uses a solid, opaque surface. Turn on Transparency effects in Windows Settings \u2192 Accessibility \u2192 Visual effects to enable Mica or Acrylic.";
            MaterialComboBox.IsEnabled = false;
        }

        // Security section
        AuditLogPathText.Text = ActivityLogService.LogDirectory;
        foreach (ComboBoxItem item in SignaturePolicyComboBox.Items)
        {
            if (item.Tag as string == SettingsService.SignaturePolicy.ToString())
            {
                SignaturePolicyComboBox.SelectedItem = item;
                break;
            }
        }
        UpdateSignaturePolicyWarning();

        // Network section
        ProxyToggle.IsOn = SettingsService.ProxyEnabled;
        ProxyFieldsPanel.Visibility = SettingsService.ProxyEnabled ? Visibility.Visible : Visibility.Collapsed;
        ProxyUrlBox.Text = SettingsService.ProxyUrl;
        ProxyUsernameBox.Text = SettingsService.ProxyUsername;
        ProxyPasswordBox.Password = SettingsService.ProxyPassword;

        foreach (ComboBoxItem item in BandwidthLimitComboBox.Items)
        {
            if (item.Tag as string == SettingsService.BandwidthLimitMBps.ToString())
            {
                BandwidthLimitComboBox.SelectedItem = item;
                break;
            }
        }
        if (BandwidthLimitComboBox.SelectedItem is null)
        {
            BandwidthLimitComboBox.SelectedIndex = 0;
        }

        // Off-peak scheduler & retries
        ScheduleToggle.IsOn = SettingsService.DownloadScheduleEnabled;
        PopulateScheduleHourComboBoxes();
        AutoRetryToggle.IsOn = SettingsService.AutoRetryFailedDownloads;
        foreach (ComboBoxItem item in AutoRetryIntervalComboBox.Items)
        {
            if (item.Tag as string == SettingsService.AutoRetryIntervalMinutes.ToString())
            {
                AutoRetryIntervalComboBox.SelectedItem = item;
                break;
            }
        }
        if (AutoRetryIntervalComboBox.SelectedItem is null)
        {
            AutoRetryIntervalComboBox.SelectedIndex = 1;
        }

        // Download cache auto-clean
        SelectComboItemByTag(AutoCleanComboBox, SettingsService.AutoCleanDownloadsAfterDays.ToString());
        if (AutoCleanComboBox.SelectedItem is null)
        {
            AutoCleanComboBox.SelectedIndex = 0;
        }

        // Custom catalog source
        CustomCatalogSourceBox.Text = SettingsService.CustomCatalogSource;

        BindFeedsSection();
        BindEnterprisePolicySection();
        BindBackendsSection();

        RefreshSummaries();
        ApplySettingsFilter(string.Empty);
    }

    private void PopulateScheduleHourComboBoxes()
    {
        ScheduleStartComboBox.Items.Clear();
        ScheduleEndComboBox.Items.Clear();
        for (int h = 0; h < 24; h++)
        {
            var text = DateTime.Today.AddHours(h).ToString("h:00 tt");
            var itemStart = new ComboBoxItem { Content = text, Tag = h };
            var itemEnd = new ComboBoxItem { Content = text, Tag = h };
            ScheduleStartComboBox.Items.Add(itemStart);
            ScheduleEndComboBox.Items.Add(itemEnd);
            if (h == SettingsService.ScheduleStartHour) ScheduleStartComboBox.SelectedItem = itemStart;
            if (h == SettingsService.ScheduleEndHour) ScheduleEndComboBox.SelectedItem = itemEnd;
        }
    }

    private void BandwidthLimitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        if (BandwidthLimitComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            int.TryParse(tag, out var limit) &&
            SettingsService.BandwidthLimitMBps != limit)
        {
            SettingsService.BandwidthLimitMBps = limit;
            SettingsService.SaveSettings();
            ShowNotice(
                limit > 0
                    ? $"Download speed limit set to {limit} MB/s."
                    : "Download bandwidth limit disabled (unlimited).",
                InfoBarSeverity.Success);
        }
    }

    private void CustomCatalogSource_LostFocus(object sender, RoutedEventArgs e)
    {
        SettingsService.CustomCatalogSource = CustomCatalogSourceBox.Text.Trim();
        SettingsService.SaveSettings();
    }

    private async void ApplyCustomCatalog_Click(object sender, RoutedEventArgs e)
    {
        SettingsService.CustomCatalogSource = CustomCatalogSourceBox.Text.Trim();
        SettingsService.SaveSettings();

        var mw = App.MainWindowInstance;
        if (mw is null) return;

        try
        {
            ShowNotice("Reloading tool catalog...", InfoBarSeverity.Informational);
            var tools = await mw.CatalogSvc.LoadCatalogAsync();
            await mw.ReplaceCatalogToolsAsync(tools);
            ShowNotice($"Catalog successfully updated! {mw.Tools.Count} tools loaded.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice($"Failed to reload catalog: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private void ProxyToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.ProxyEnabled = ProxyToggle.IsOn;
        ProxyFieldsPanel.Visibility = ProxyToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        SettingsService.SaveSettings();
        ShowNotice(
            ProxyToggle.IsOn
                ? "Proxy enabled — it will be used for downloads and update checks after the app restarts."
                : "Proxy disabled — the Windows system proxy will be used.",
            InfoBarSeverity.Success);
        RefreshSummaries();
    }

    private void ProxyField_LostFocus(object sender, RoutedEventArgs e)
    {
        SettingsService.ProxyUrl = ProxyUrlBox.Text.Trim();
        SettingsService.ProxyUsername = ProxyUsernameBox.Text.Trim();
        SettingsService.ProxyPassword = ProxyPasswordBox.Password;
        SettingsService.SaveSettings();
        RefreshSummaries();
    }

    private void SignaturePolicyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        if (SignaturePolicyComboBox.SelectedItem is ComboBoxItem selectedItem &&
            selectedItem.Tag is string tag &&
            Enum.TryParse<SignaturePolicy>(tag, out var policy) &&
            SettingsService.SignaturePolicy != policy)
        {
            SettingsService.SignaturePolicy = policy;
            SettingsService.SaveSettings();
            ShowNotice(
                policy == SignaturePolicy.BlockUnsigned
                    ? "Signature policy updated: installers without a verified trusted signature will be blocked."
                    : "Signature policy updated: you will be warned before launching unsigned installers.",
                InfoBarSeverity.Success);
            UpdateSignaturePolicyWarning();
            RefreshSummaries();
        }
    }

    private void UpdateSignaturePolicyWarning()
    {
        // While "Warn" is selected, surface a persistent warning that
        // unsigned installers are still launchable after confirmation.
        SignatureWarningInfoBar.Visibility = SettingsService.SignaturePolicy == SignaturePolicy.Warn
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OpenAuditLogFolder_Click(object sender, RoutedEventArgs e)
    {
        LauncherService.OpenDownloadsFolder(ActivityLogService.LogDirectory);
    }

    private void UpdateCompletionStatus()
    {
        var inProfile = ShellCompletionService.IsSnippetInProfile();
        CompletionStatusText.Text = inProfile ? "Configured in $PROFILE" : "Not configured";
        if (inProfile)
        {
            CompletionStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBackgroundBrush");
            CompletionStatusText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush");
        }
        else
        {
            CompletionStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("CardBackgroundFillColorDefaultBrush");
            CompletionStatusText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush");
        }
    }

    private void UpdatePathStatus()
    {
        var onPath = SettingsService.IsFolderOnUserPath(ArtifactService.BinFolder);
        if (onPath)
        {
            PathStatusText.Text = "On User PATH";
            PathStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBackgroundBrush");
            PathStatusText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush");
            AddToPathButton.IsEnabled = false;
        }
        else
        {
            PathStatusText.Text = "Not on PATH";
            PathStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("CardBackgroundFillColorDefaultBrush");
            PathStatusText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush");
            AddToPathButton.IsEnabled = true;
        }
    }

    private void CopyDownloadsPath_Click(object sender, RoutedEventArgs e)
    {
        var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dp.SetText(DownloadPathText.Text ?? DownloadService.DefaultDownloadsFolder);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        ShowNotice("Downloads folder path copied to clipboard.", InfoBarSeverity.Informational);
    }

    private void CopyToolsPath_Click(object sender, RoutedEventArgs e)
    {
        var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dp.SetText(ToolsPathText.Text ?? ArtifactService.BinFolder);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        ShowNotice("Tools bin folder path copied to clipboard.", InfoBarSeverity.Informational);
    }

    private void AddToPath_Click(object sender, RoutedEventArgs e)
    {
        var binFolder = ArtifactService.BinFolder;
        var added = SettingsService.AddToUserPath(binFolder);
        UpdatePathStatus();

        NoticeInfoBar.IsOpen = true;
        if (added)
        {
            NoticeInfoBar.Severity = InfoBarSeverity.Success;
            NoticeInfoBar.Title = "PATH Updated";
            NoticeInfoBar.Message = $"{binFolder} was successfully added to your User PATH. Any newly opened terminals can run installed CLI tools directly.";
        }
        else
        {
            NoticeInfoBar.Severity = InfoBarSeverity.Informational;
            NoticeInfoBar.Title = "Already on PATH";
            NoticeInfoBar.Message = $"{binFolder} is already present in your PATH.";
        }
        UpdatePathDoctorSummary();
    }

    private void ScheduleToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.DownloadScheduleEnabled = ScheduleToggle.IsOn;
        SettingsService.SaveSettings();
        ShowNotice(
            SettingsService.DownloadScheduleEnabled
                ? $"Off-peak download scheduler enabled ({SettingsService.GetScheduleWindowDescription()})."
                : "Off-peak download scheduler disabled. Downloads will run immediately.",
            InfoBarSeverity.Success);
        RefreshSummaries();
    }

    private void ScheduleTime_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        if (ScheduleStartComboBox.SelectedItem is ComboBoxItem startItem && startItem.Tag is int startHour)
        {
            SettingsService.ScheduleStartHour = startHour;
        }
        if (ScheduleEndComboBox.SelectedItem is ComboBoxItem endItem && endItem.Tag is int endHour)
        {
            SettingsService.ScheduleEndHour = endHour;
        }
        SettingsService.SaveSettings();
    }

    private void AutoRetryToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.AutoRetryFailedDownloads = AutoRetryToggle.IsOn;
        SettingsService.SaveSettings();
    }

    private void AutoRetryInterval_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        if (AutoRetryIntervalComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            int.TryParse(tag, out var mins))
        {
            SettingsService.AutoRetryIntervalMinutes = mins;
            SettingsService.SaveSettings();
        }
    }

    private void AutoClean_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        if (AutoCleanComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            int.TryParse(tag, out var days) &&
            SettingsService.AutoCleanDownloadsAfterDays != days)
        {
            SettingsService.AutoCleanDownloadsAfterDays = days;
            SettingsService.SaveSettings();
            ShowNotice(
                days > 0
                    ? $"Download cache will be cleaned automatically — artifacts older than {DevOpsToolsInstaller.Helpers.Plural.Count(days, "day")} are removed at startup."
                    : "Download cache auto-cleanup disabled.",
                InfoBarSeverity.Success);
        }
    }

    private void UpdatePathDoctorSummary()
    {
        var doc = PathDoctorService.Diagnose();
        PathDoctorSummaryText.Text = doc.Summary;
        if (!doc.IsHealthy)
        {
            var details = new List<string>();
            if (doc.DuplicateEntries.Count > 0)
                details.Add($"Duplicates: {string.Join(", ", doc.DuplicateEntries.Take(2))}{(doc.DuplicateEntries.Count > 2 ? "..." : "")}");
            if (doc.MissingDirectories.Count > 0)
                details.Add($"Broken: {string.Join(", ", doc.MissingDirectories.Take(2))}{(doc.MissingDirectories.Count > 2 ? "..." : "")}");
            PathDoctorDetailsText.Text = string.Join(" • ", details);
            PathDoctorDetailsText.Visibility = Visibility.Visible;
            FixPathButton.IsEnabled = true;
        }
        else
        {
            PathDoctorDetailsText.Visibility = Visibility.Collapsed;
            FixPathButton.IsEnabled = false;
        }
    }

    private async void DiagnosePath_Click(object sender, RoutedEventArgs e)
    {
        var doc = PathDoctorService.Diagnose();
        UpdatePathDoctorSummary();

        var dialog = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Title = "PATH Environment Doctor Report",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close
        };

        var sp = new StackPanel { Spacing = 12, MaxWidth = 520 };
        sp.Children.Add(new TextBlock
        {
            Text = doc.Summary,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });

        if (doc.Diagnostics.Count > 0)
        {
            sp.Children.Add(new TextBlock
            {
                Text = "Detected Issues:",
                Style = (Style)Application.Current.Resources["BaseTextBlockStyle"]
            });

            var issueList = new ListView { MaxHeight = 220, SelectionMode = ListViewSelectionMode.None };
            issueList.ItemsSource = doc.Diagnostics.Select(d => $"[{d.IssueType}] {d.Entry} - {d.Message}").ToList();
            sp.Children.Add(issueList);
        }

        sp.Children.Add(new TextBlock
        {
            Text = $"Total entries: {doc.TotalEntries} • Unique valid entries: {doc.CleanedEntries.Count}",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
        });

        dialog.Content = sp;
        await dialog.ShowThemedAsync();
    }

    private void FixPath_Click(object sender, RoutedEventArgs e)
    {
        var res = PathDoctorService.FixUserPath();
        UpdatePathStatus();
        UpdatePathDoctorSummary();

        if (res.Success)
        {
            ShowNotice(
                $"{res.Message} Removed {DevOpsToolsInstaller.Helpers.Plural.Count(res.RemovedDuplicatesCount, "duplicate")} and {DevOpsToolsInstaller.Helpers.Plural.Count(res.RemovedMissingCount, "broken path")}.",
                InfoBarSeverity.Success);
        }
        else
        {
            ShowNotice(res.Message, InfoBarSeverity.Error);
        }
    }

    private async void RestorePathBackup_Click(object sender, RoutedEventArgs e)
    {
        var backups = PathDoctorService.GetBackups();
        if (backups.Count == 0)
        {
            ShowNotice("No previous PATH backups found to restore.", InfoBarSeverity.Informational);
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Title = "Restore PATH Backup",
            PrimaryButtonText = "Restore Selected",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        var sp = new StackPanel { Spacing = 10, MaxWidth = 480 };
        sp.Children.Add(new TextBlock
        {
            Text = "Select a timestamped PATH backup created prior to an optimization:",
            TextWrapping = TextWrapping.Wrap
        });

        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var b in backups)
        {
            combo.Items.Add(new ComboBoxItem
            {
                Content = $"{b.Timestamp:yyyy-MM-dd HH:mm:ss} ({b.EntryCount} entries) - {b.FileName}",
                Tag = b.FilePath
            });
        }
        combo.SelectedIndex = 0;
        sp.Children.Add(combo);

        dialog.Content = sp;
        var result = await dialog.ShowThemedAsync();

        if (result == ContentDialogResult.Primary &&
            combo.SelectedItem is ComboBoxItem selItem &&
            selItem.Tag is string backupPath)
        {
            if (PathDoctorService.RestoreBackup(backupPath))
            {
                UpdatePathStatus();
                UpdatePathDoctorSummary();
                ShowNotice($"Successfully restored User PATH from {Path.GetFileName(backupPath)}.", InfoBarSeverity.Success);
            }
            else
            {
                ShowNotice("Failed to restore PATH backup.", InfoBarSeverity.Error);
            }
        }
    }

    private async void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads;
            picker.FileTypeFilter.Add("*");

            if (App.MainWindowInstance != null)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowInstance);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            }

            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                SettingsService.DownloadsFolder = folder.Path;
                SettingsService.SaveSettings();

                DownloadPathText.Text = folder.Path;
                UpdateStorageInfo(folder.Path);

                NoticeInfoBar.IsOpen = true;
                NoticeInfoBar.Severity = InfoBarSeverity.Success;
                NoticeInfoBar.Title = "Downloads Directory Changed";
                NoticeInfoBar.Message = $"Installers will now be saved to: {folder.Path}";
            }
        }
        catch (Exception ex)
        {
            NoticeInfoBar.IsOpen = true;
            NoticeInfoBar.Severity = InfoBarSeverity.Error;
            NoticeInfoBar.Title = "Folder Selection Failed";
            NoticeInfoBar.Message = ex.Message;
        }
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        if (ThemeComboBox.SelectedItem is ComboBoxItem selectedItem &&
            selectedItem.Tag is string tag &&
            Enum.TryParse<AppTheme>(tag, out var theme))
        {
            if (SettingsService.Theme != theme)
            {
                SettingsService.Theme = theme;
                SettingsService.SaveSettings();

                // Apply theme dynamically to the MainWindow
                var mw = App.MainWindowInstance;
                if (mw is not null)
                {
                    mw.ApplyTheme(theme);
                }
            }
            RefreshSummaries();
        }
    }

    private void MaterialComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        if (MaterialComboBox.SelectedItem is ComboBoxItem selectedItem &&
            selectedItem.Tag is string tag &&
            Enum.TryParse<WindowMaterial>(tag, out var material))
        {
            if (SettingsService.WindowMaterial != material)
            {
                SettingsService.WindowMaterial = material;
                SettingsService.SaveSettings();

                // Apply the material live (window backdrop + sidebar surface).
                App.MainWindowInstance?.ApplyWindowMaterial(material);
            }
            RefreshSummaries();
        }
    }

    private void UpdateStorageInfo(string folder)
    {
        var scan = StorageManagerService.Scan(folder);

        if (scan.ArtifactCount == 0 && scan.PartialCount == 0)
        {
            StorageText.Text = "No files downloaded yet.";
            StorageSummaryText.Text = "No downloads yet";
            return;
        }

        var text = $"{DevOpsToolsInstaller.Helpers.Plural.Count(scan.ArtifactCount, "artifact")} • {StorageManagerService.FormatBytes(scan.ArtifactsBytes)}";
        if (scan.PartialCount > 0)
        {
            text += $", plus {DevOpsToolsInstaller.Helpers.Plural.Count(scan.PartialCount, "interrupted transfer")} • {StorageManagerService.FormatBytes(scan.PartialBytes)}";
        }
        text += $" — {StorageManagerService.FormatBytes(scan.ReclaimableBytes)} reclaimable";
        StorageText.Text = text;
        StorageSummaryText.Text = $"{scan.ArtifactCount + scan.PartialCount} file(s) · {StorageManagerService.FormatBytes(scan.DownloadsBytes)}";
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        LauncherService.OpenDownloadsFolder(DownloadService.DefaultDownloadsFolder);
    }

    private async void ManageStorage_Click(object sender, RoutedEventArgs e)
    {
        await DevOpsToolsInstaller.Controls.StorageManagerDialog.ShowAsync(XamlRoot);
        UpdateStorageInfo(DownloadService.DefaultDownloadsFolder);
    }

    private void OpenToolsFolder_Click(object sender, RoutedEventArgs e)
    {
        LauncherService.OpenDownloadsFolder(ArtifactService.BinFolder);
    }

    private async void ClearDownloads_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Clear Downloads",
            Content = "Delete all downloaded installer files? You can re-download them anytime. Transfers currently in flight are skipped.",
            PrimaryButtonText = "Delete All",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot
        };

        var result = await dialog.ShowThemedAsync();
        if (result == ContentDialogResult.Primary)
        {
            var folder = DownloadService.DefaultDownloadsFolder;
            var artifacts = StorageManagerService.CleanCompletedArtifacts(olderThanDays: 0, downloadsFolder: folder);
            var partials = StorageManagerService.CleanResumeState(folder);
            var freed = artifacts.FreedBytes + partials.FreedBytes;
            StorageText.Text = $"Cleared {StorageManagerService.FormatBytes(freed)} ({artifacts.DeletedFiles + partials.DeletedFiles} file(s))";

            // Reset tool statuses — only for tools whose cached file is really gone.
            var mw = App.MainWindowInstance;
            if (mw is not null)
            {
                foreach (var tool in mw.Tools)
                {
                    // Transfers that are running or waiting for their slot keep their state.
                    if (tool.Status is Models.ToolStatus.Downloading or Models.ToolStatus.Scheduled) continue;

                    if (!System.IO.File.Exists(System.IO.Path.Combine(folder, tool.FileName)))
                    {
                        tool.Status = Models.ToolStatus.NotDownloaded;
                        tool.Progress = 0;
                    }
                }

                for (int i = mw.DownloadQueue.Count - 1; i >= 0; i--)
                {
                    var queued = mw.DownloadQueue[i];
                    if (!System.IO.File.Exists(System.IO.Path.Combine(folder, queued.FileName)) &&
                        queued.Status is not (Models.ToolStatus.Downloading or Models.ToolStatus.Scheduled))
                    {
                        mw.DownloadQueue.RemoveAt(i);
                    }
                }
            }

            UpdateStorageInfo(folder);
        }
    }

    private void GitHub_Click(object sender, RoutedEventArgs e)
    {
        LauncherService.OpenUrl("https://github.com/NotHarshhaa/DevOpsToolsInstaller");
    }

    private void AuthorGitHub_Click(object sender, RoutedEventArgs e)
    {
        LauncherService.OpenUrl("https://github.com/NotHarshhaa");
    }

    private void ViewAboutPage_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindowInstance?.NavigateTo("About");
    }

    private void ShowNotice(string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        NoticeInfoBar.Message = message;
        NoticeInfoBar.Severity = severity;
        NoticeInfoBar.IsOpen = true;
    }

    private void DesktopShortcut_Click(object sender, RoutedEventArgs e)
    {
        var ok = SettingsService.CreateDesktopShortcut();
        if (ok)
        {
            ShortcutStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBackgroundBrush");
            ShortcutStatusText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush");
            ShortcutStatusText.Text = "Desktop Shortcut Created";
            ShowNotice("Desktop shortcut created with official logo.", InfoBarSeverity.Success);
        }
        else
        {
            ShowNotice("Could not create desktop shortcut.", InfoBarSeverity.Error);
        }
    }

    private void StartMenuShortcut_Click(object sender, RoutedEventArgs e)
    {
        var ok = SettingsService.CreateStartMenuShortcut();
        if (ok)
        {
            ShortcutStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBackgroundBrush");
            ShortcutStatusText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush");
            ShortcutStatusText.Text = "Start Menu Shortcut Created";
            ShowNotice("Start Menu shortcut created with official logo.", InfoBarSeverity.Success);
        }
        else
        {
            ShowNotice("Could not create Start Menu shortcut.", InfoBarSeverity.Error);
        }
    }

    private async void GenerateCompletion_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        var tools = mw?.Tools.Where(t => t.IsInstalled).ToList() ?? new System.Collections.Generic.List<Models.ToolDefinition>();

        var psSnippet = ShellCompletionService.GeneratePowerShellSnippet(tools, includeAllSupported: tools.Count == 0);
        var bashSnippet = ShellCompletionService.GenerateBashSnippet(tools, includeAllSupported: tools.Count == 0);

        var snippetBox = new TextBox
        {
            Text = psSnippet,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            FontSize = 12,
            Height = 220
        };

        var statusLabel = new TextBlock
        {
            Text = ShellCompletionService.IsSnippetInProfile()
                ? "Active in your PowerShell profile ($PROFILE)"
                : "Not yet configured in your PowerShell profile",
            FontSize = 12,
            Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
        };

        var psRadio = new RadioButton { Content = "PowerShell ($PROFILE)", IsChecked = true, Margin = new Thickness(0, 0, 12, 0) };
        var bashRadio = new RadioButton { Content = "Bash / Zsh (WSL / Git Bash)" };

        var radioPanel = new StackPanel { Orientation = Orientation.Horizontal };
        radioPanel.Children.Add(psRadio);
        radioPanel.Children.Add(bashRadio);

        var saveProfileBtn = new Button
        {
            Content = "Append to $PROFILE",
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            CornerRadius = new CornerRadius(4)
        };
        saveProfileBtn.Click += (s, ev) =>
        {
            var (success, msg) = ShellCompletionService.ApplyToPowerShellProfile(psSnippet);
            statusLabel.Text = msg;
            if (success)
            {
                saveProfileBtn.IsEnabled = false;
                saveProfileBtn.Content = "Saved to $PROFILE";
                UpdateCompletionStatus();
            }
        };

        psRadio.Checked += (s, ev) =>
        {
            snippetBox.Text = psSnippet;
            saveProfileBtn.Visibility = Visibility.Visible;
        };
        bashRadio.Checked += (s, ev) =>
        {
            snippetBox.Text = bashSnippet;
            saveProfileBtn.Visibility = Visibility.Collapsed;
        };

        var copyBtn = new Button { Content = "Copy to Clipboard", CornerRadius = new CornerRadius(4) };
        copyBtn.Click += (s, ev) =>
        {
            var dataPackage = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dataPackage.SetText(snippetBox.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dataPackage);
            copyBtn.Content = "Copied!";
        };

        var actionPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        actionPanel.Children.Add(copyBtn);
        actionPanel.Children.Add(saveProfileBtn);

        var root = new StackPanel { Spacing = 12, MaxWidth = 540 };
        root.Children.Add(new TextBlock
        {
            Text = "Enable instant tab completion for tools installed on your workstation.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
        });
        root.Children.Add(radioPanel);
        root.Children.Add(snippetBox);
        root.Children.Add(statusLabel);
        root.Children.Add(actionPanel);

        var dialog = new ContentDialog
        {
            Title = "Terminal Shell Autocompletion",
            Content = root,
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot
        };

        await dialog.ShowThemedAsync();
    }

    private void UpdateLastCheckedDisplay()
    {
        if (SettingsService.LastUpdateCheckTime.HasValue)
        {
            var dt = SettingsService.LastUpdateCheckTime.Value;
            var isToday = dt.Date == DateTime.Today;
            var timeStr = isToday ? $"Today at {dt:hh:mm tt}" : dt.ToString("MMM dd, yyyy 'at' hh:mm tt");
            UpdateLastCheckedText.Text = $"Last checked: {timeStr}";
        }
        else
        {
            UpdateLastCheckedText.Text = "Last checked: Never";
        }
    }

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CheckForUpdatesButton.IsEnabled = false;
            UpdateCheckRing.IsActive = true;
            UpdateCheckRing.Visibility = Visibility.Visible;
            UpdateStatusBadgeText.Text = "Checking…";
            UpdateStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("CardBackgroundFillColorDefaultBrush");
            UpdateStatusBadgeText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush");

            // Store installs have package identity: the Store is the only valid
            // update channel and GitHub Releases must never be queried there
            // (releases carry .exe payloads for portable/Setup installs only).
            if (AppUpdaterService.IsRunningAsPackagedApp)
            {
                await CheckStoreForUpdatesAsync();
                return;
            }

            var release = await AppUpdaterService.CheckForUpdatesAsync();
            UpdateLastCheckedDisplay();

            if (release == null)
            {
                UpdateStatusBadgeText.Text = "Check Failed";
                ShowNotice("Unable to reach GitHub Releases. Please check your internet connection.", InfoBarSeverity.Warning);
                return;
            }

            _discoveredRelease = release;

            if (release.IsUpdateAvailable)
            {
                UpdateStatusBadgeText.Text = $"Update {release.TagName} Available";
                UpdateStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBackgroundBrush");
                UpdateStatusBadgeText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush");

                UpdateAvailableTitle.Text = $"Update Available — {release.TagName}";
                UpdateAvailableSubtitle.Text = string.IsNullOrWhiteSpace(release.Title)
                    ? $"A new version of DevOps Tools Installer is ready to download and install."
                    : release.Title;
                UpdateAvailableBanner.Visibility = Visibility.Visible;

                // Prompt user with UpdateDialog modal
                await UpdateDialog.ShowAsync(this.XamlRoot, release);
            }
            else
            {
                UpdateAvailableBanner.Visibility = Visibility.Collapsed;
                UpdateStatusBadgeText.Text = $"Up to date (v{AppUpdaterService.CurrentVersion})";
                UpdateStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBackgroundBrush");
                UpdateStatusBadgeText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush");
                ShowNotice($"You are running the latest version of DevOps Tools Installer (v{AppUpdaterService.CurrentVersion}).", InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            UpdateStatusBadgeText.Text = "Error";
            ShowNotice($"Failed to check for updates: {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            UpdateCheckRing.IsActive = false;
            UpdateCheckRing.Visibility = Visibility.Collapsed;
            CheckForUpdatesButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Update check for Microsoft Store installations: queries the Store (not
    /// GitHub) and, with an update pending, routes the banner's install button
    /// to the Store flow instead of the GitHub download dialog.
    /// </summary>
    private async Task CheckStoreForUpdatesAsync()
    {
        var store = await StoreUpdateService.CheckAsync();
        UpdateLastCheckedDisplay();

        if (store.IsUpdateAvailable)
        {
            _discoveredRelease = null;
            _isStoreUpdate = true;
            UpdateStatusBadgeText.Text = "Store Update Available";
            UpdateStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBackgroundBrush");
            UpdateStatusBadgeText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush");

            UpdateAvailableTitle.Text = "Update Available — Microsoft Store";
            UpdateAvailableSubtitle.Text = $"Current version: v{store.CurrentVersion}. A newer build is available in the Microsoft Store — install it directly, or open the Store to update.";
            UpdateBannerInstallText.Text = "Update via Store";
            UpdateAvailableBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _isStoreUpdate = false;
            UpdateAvailableBanner.Visibility = Visibility.Collapsed;
            UpdateStatusBadgeText.Text = $"Up to date (v{AppUpdaterService.CurrentVersion})";
            UpdateStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBackgroundBrush");
            UpdateStatusBadgeText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush");
            ShowNotice("Updates for this installation are managed by the Microsoft Store. You are on the latest version the Store has.", InfoBarSeverity.Success);
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        // Store installs: the banner button runs the Store's own install prompt
        // (or falls back to opening the product page there).
        if (_isStoreUpdate)
        {
            var ok = await StoreUpdateService.InstallNowAsync();
            if (!ok)
            {
                await StoreUpdateService.OpenStorePageAsync();
            }
            return;
        }

        if (_discoveredRelease != null)
        {
            await UpdateDialog.ShowAsync(this.XamlRoot, _discoveredRelease);
        }
        else
        {
            CheckForUpdates_Click(sender, e);
        }
    }

    private void AutoUpdateToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.CheckForUpdatesOnStartup = AutoUpdateToggle.IsOn;
        SettingsService.SaveSettings();
    }

    private void NotificationsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.EnableNotifications = NotificationsToggle.IsOn;
        SettingsService.SaveSettings();
        RefreshSummaries();
    }

    private void CloseToTrayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.CloseToTray = CloseToTrayToggle.IsOn;
        SettingsService.SaveSettings();
        RefreshSummaries();
    }

    private void OnboardingToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.ShowOnboardingTips = OnboardingToggle.IsOn;
        if (!OnboardingToggle.IsOn)
        {
            SettingsService.OnboardingCompleted = true;
        }
        else
        {
            // Home/MainWindow gate the tips on !OnboardingCompleted, so turning
            // the toggle back on must also re-arm the tour or the setting would
            // never bring the tips back.
            SettingsService.OnboardingCompleted = false;
        }
        SettingsService.SaveSettings();
    }

    private void ReplayTour_Click(object sender, RoutedEventArgs e)
        => App.MainWindowInstance?.StartGuidedTour();

    private void HooksToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.HooksEnabled = HooksToggle.IsOn;
        SettingsService.SaveSettings();
        UpdateHooksWarning();
        ShowNotice(HooksToggle.IsOn
            ? "Hooks enabled — your pre/post-install commands will run during installs."
            : "Hooks disabled — no pre/post-install commands will run.",
            HooksToggle.IsOn ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        RefreshSummaries();
    }

    private void UpdateHooksWarning()
    {
        HooksWarningInfoBar.Visibility = SettingsService.HooksEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OpenHooksFolder_Click(object sender, RoutedEventArgs e)
    {
        LauncherService.OpenFolder(HookService.StorageFolder);
    }

    // ───────────────────────────── Helpers ─────────────────────────────

    private static void SelectComboItemByTag(ComboBox box, string tag)
    {
        foreach (ComboBoxItem item in box.Items)
        {
            if (item.Tag as string == tag)
            {
                box.SelectedItem = item;
                return;
            }
        }
    }

    private static string OnOff(bool value) => value ? "On" : "Off";

    private static string PolicyShortLabel(SignaturePolicy policy)
        => policy == SignaturePolicy.BlockUnsigned ? "Block" : "Warn";

    private static string SelectedComboText(ComboBox box)
        => (box.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "—";

    // ─────────────────────── Current-value summaries ───────────────────────

    /// <summary>Refreshes every "current value on the right" readout.</summary>
    private void RefreshSummaries()
    {
        UpdateSectionSummaries();
        UpdateSecurityPosture();
    }

    private void UpdateSectionSummaries()
    {
        AppearanceSummaryText.Text =
            $"Theme: {SelectedComboText(ThemeComboBox)} · Material: {SelectedComboText(MaterialComboBox)}";
        SecuritySummaryText.Text = $"Policy: {PolicyShortLabel(SettingsService.SignaturePolicy)}";
        NotificationsSummaryText.Text =
            $"Toasts: {OnOff(NotificationsToggle.IsOn)} · Tray: {OnOff(CloseToTrayToggle.IsOn)}";
        HooksSummaryText.Text = $"Hooks: {OnOff(HooksToggle.IsOn)}";
        NetworkSummaryText.Text = $"Proxy: {OnOff(ProxyToggle.IsOn)}";
        SchedulingSummaryText.Text = $"Schedule: {OnOff(ScheduleToggle.IsOn)}";
    }

    private void UpdateSecurityPosture()
    {
        var policy = SettingsService.SignaturePolicy;
        PosturePolicyText.Text = policy == SignaturePolicy.BlockUnsigned
            ? "Block unsigned installers"
            : "Warn before launch";

        PostureHooksText.Text = SettingsService.HooksEnabled
            ? "Enabled — commands run on install"
            : "Disabled";

        PostureProxyText.Text = SettingsService.ProxyEnabled
            ? (string.IsNullOrWhiteSpace(SettingsService.ProxyUrl)
                ? "Enabled (no address set)"
                : $"Enabled · {SettingsService.ProxyUrl}")
            : "Off — Windows system proxy";

        PostureSummaryText.Text =
            $"Policy: {PolicyShortLabel(policy)} · Hooks: {OnOff(SettingsService.HooksEnabled)} · Proxy: {OnOff(SettingsService.ProxyEnabled)}";
    }

    // ───────────────────────────── Actions ─────────────────────────────

    /// <summary>One-click escalation from the unsigned-installer warning.</summary>
    private void SwitchToBlock_Click(object sender, RoutedEventArgs e)
    {
        SettingsService.SignaturePolicy = SignaturePolicy.BlockUnsigned;
        SettingsService.SaveSettings();
        SelectComboItemByTag(SignaturePolicyComboBox, SignaturePolicy.BlockUnsigned.ToString());
        UpdateSignaturePolicyWarning();
        RefreshSummaries();
        ShowNotice(
            "Signature policy set to Block — installers without a verified trusted signature will be refused.",
            InfoBarSeverity.Success);
    }

    /// <summary>Restores the defaults for a single section (Tag on the invoking button).</summary>
    private void ResetSection_Click(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)?.Tag as string ?? string.Empty;
        string label;

        switch (tag)
        {
            case "appearance":
                SettingsService.Theme = AppTheme.Default;
                SettingsService.WindowMaterial = WindowMaterial.Mica;
                SelectComboItemByTag(ThemeComboBox, AppTheme.Default.ToString());
                SelectComboItemByTag(MaterialComboBox, WindowMaterial.Mica.ToString());
                App.MainWindowInstance?.ApplyTheme(AppTheme.Default);
                App.MainWindowInstance?.ApplyWindowMaterial(WindowMaterial.Mica);
                label = "Appearance";
                break;

            case "security":
                SettingsService.SignaturePolicy = SignaturePolicy.Warn;
                SelectComboItemByTag(SignaturePolicyComboBox, SignaturePolicy.Warn.ToString());
                UpdateSignaturePolicyWarning();
                label = "Security";
                break;

            case "notifications":
                SettingsService.EnableNotifications = true;
                SettingsService.CloseToTray = true;
                SettingsService.ShowOnboardingTips = true;
                SettingsService.OnboardingCompleted = false;
                NotificationsToggle.IsOn = true;
                CloseToTrayToggle.IsOn = true;
                OnboardingToggle.IsOn = true;
                label = "Notifications & tray";
                break;

            case "hooks":
                SettingsService.HooksEnabled = false;
                HooksToggle.IsOn = false;
                UpdateHooksWarning();
                label = "Hooks & automation";
                break;

            case "network":
                SettingsService.ProxyEnabled = false;
                SettingsService.ProxyUrl = string.Empty;
                SettingsService.ProxyUsername = string.Empty;
                SettingsService.ProxyPassword = string.Empty;
                SettingsService.BandwidthLimitMBps = 0;
                ProxyToggle.IsOn = false;
                ProxyFieldsPanel.Visibility = Visibility.Collapsed;
                ProxyUrlBox.Text = string.Empty;
                ProxyUsernameBox.Text = string.Empty;
                ProxyPasswordBox.Password = string.Empty;
                SelectComboItemByTag(BandwidthLimitComboBox, "0");
                label = "Network";
                break;

            case "scheduling":
                SettingsService.DownloadScheduleEnabled = false;
                SettingsService.ScheduleStartHour = 23;
                SettingsService.ScheduleEndHour = 7;
                SettingsService.AutoRetryFailedDownloads = true;
                SettingsService.AutoRetryIntervalMinutes = 10;
                SettingsService.AutoCleanDownloadsAfterDays = 0;
                ScheduleToggle.IsOn = false;
                PopulateScheduleHourComboBoxes();
                AutoRetryToggle.IsOn = true;
                SelectComboItemByTag(AutoRetryIntervalComboBox, "10");
                SelectComboItemByTag(AutoCleanComboBox, "0");
                label = "Off-peak scheduling";
                break;

            case "storage":
                SettingsService.DownloadsFolder = string.Empty;
                DownloadPathText.Text = DownloadService.DefaultDownloadsFolder;
                UpdateStorageInfo(DownloadService.DefaultDownloadsFolder);
                label = "Storage & shortcuts";
                break;

            case "updates":
                SettingsService.CheckForUpdatesOnStartup = true;
                SettingsService.CustomCatalogSource = string.Empty;
                AutoUpdateToggle.IsOn = true;
                CustomCatalogSourceBox.Text = string.Empty;
                label = "Updates";
                break;

            default:
                return;
        }

        SettingsService.SaveSettings();
        RefreshSummaries();
        ShowNotice($"{label} settings reset to defaults.", InfoBarSeverity.Success);
    }

    // ─────────────────────────── Search / filter ───────────────────────────

    private void SettingsSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        => ApplySettingsFilter(sender.Text);

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SettingsSearchBox.Text = string.Empty;
        SettingsSearchBox.Focus(FocusState.Programmatic);
    }

    private void ApplySettingsFilter(string? term)
    {
        term = (term ?? string.Empty).Trim();
        var filtering = term.Length > 0;

        if (filtering && !_filterActive)
        {
            _expandState.Clear();
            foreach (var expander in EnumerateExpanders(SettingsSections))
            {
                _expandState[expander] = expander.IsExpanded;
            }
            _filterActive = true;
        }
        else if (!filtering && _filterActive)
        {
            foreach (var pair in _expandState)
            {
                pair.Key.IsExpanded = pair.Value;
            }
            _expandState.Clear();
            _filterActive = false;
        }

        var visibleSections = 0;
        foreach (var child in SettingsSections.Children)
        {
            if (child is FrameworkElement element && FilterElement(element, term, forceShow: false))
            {
                visibleSections++;
            }
        }

        NoSettingsResults.Visibility = filtering && visibleSections == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static IEnumerable<SettingsExpander> EnumerateExpanders(Panel root)
    {
        foreach (var child in root.Children)
        {
            if (child is SettingsExpander expander)
            {
                yield return expander;
            }
            else if (child is Panel panel)
            {
                foreach (var nested in EnumerateExpanders(panel))
                {
                    yield return nested;
                }
            }
        }
    }

    private static bool FilterElement(FrameworkElement element, string term, bool forceShow)
    {
        if (term.Length == 0 || forceShow)
        {
            SetVisibleDeep(element, true);
            return true;
        }

        switch (element)
        {
            case SettingsExpander expander:
            {
                var selfMatch = Matches(expander.Header, expander.Description, term);
                var childMatch = false;
                foreach (var item in expander.Items)
                {
                    if (item is FrameworkElement itemElement)
                    {
                        childMatch |= FilterElement(itemElement, term, selfMatch);
                    }
                }

                var visible = selfMatch || childMatch;
                expander.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (visible)
                {
                    expander.IsExpanded = true;
                }
                return visible;
            }

            case SettingsCard card:
            {
                var match = Matches(card.Header, card.Description, term);
                card.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                return match;
            }

            case Panel panel:
            {
                var tagMatch = panel.Tag is string tag && ContainsIgnoreCase(tag, term);
                var any = false;
                foreach (var child in panel.Children)
                {
                    if (child is SettingsExpander or SettingsCard or Panel)
                    {
                        any |= FilterElement((FrameworkElement)child, term, tagMatch);
                    }
                }

                var visible = tagMatch || any;
                panel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                return visible;
            }

            default:
                // Elements that are not settings cards (e.g. the warning InfoBars)
                // keep their own managed visibility and never count as a match.
                return true;
        }
    }

    private static void SetVisibleDeep(FrameworkElement element, bool visible)
    {
        switch (element)
        {
            case SettingsExpander expander:
                foreach (var item in expander.Items)
                {
                    if (item is FrameworkElement itemElement)
                    {
                        SetVisibleDeep(itemElement, visible);
                    }
                }
                break;

            case SettingsCard:
                break;

            case Panel panel:
                foreach (var child in panel.Children)
                {
                    if (child is SettingsExpander or SettingsCard or Panel)
                    {
                        SetVisibleDeep((FrameworkElement)child, visible);
                    }
                }
                break;

            default:
                // Non-filterable element: leave its visibility untouched.
                return;
        }

        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool Matches(object? header, object? description, string term)
        => ContainsIgnoreCase(ExtractText(header), term) || ContainsIgnoreCase(ExtractText(description), term);

    private static bool ContainsIgnoreCase(string? text, string term)
        => !string.IsNullOrEmpty(text) && text.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static string ExtractText(object? content)
    {
        switch (content)
        {
            case null:
                return string.Empty;
            case string text:
                return text;
            case TextBlock textBlock:
                return textBlock.Text;
            case Panel panel:
                return string.Join(" ", panel.Children.Select(child => ExtractText(child)));
            default:
                return content.ToString() ?? string.Empty;
        }
    }
    private void ToolAutoUpdateToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.AutoUpdateCheckEnabled = ToolAutoUpdateToggle.IsOn;
        SettingsService.SaveSettings();
        UpdateAutomationService.Instance.RefreshTimerSchedule();
    }

    private void ToolUpdateToastToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.ShowUpdateToastWithReleaseNotes = ToolUpdateToastToggle.IsOn;
        SettingsService.SaveSettings();
    }

    private void MaintenanceWindowToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.MaintenanceWindowEnabled = MaintenanceWindowToggle.IsOn;
        SettingsService.SaveSettings();
    }

    private void AutoInstallDuringMaintenanceToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        SettingsService.AutoInstallDuringMaintenance = AutoInstallDuringMaintenanceToggle.IsOn;
        SettingsService.SaveSettings();
    }

    // ── Corporate & Private Feeds ─────────────────────────────────────

    private void BindFeedsSection()
    {
        FeedsContainer.Children.Clear();
        var feeds = PrivateFeedService.LoadFeeds();

        if (feeds.Count == 0)
        {
            FeedsContainer.Children.Add(new TextBlock
            {
                Text = "No private catalog feeds subscribed yet.",
                FontSize = 12,
                Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
            });
            return;
        }

        foreach (var feed in feeds)
        {
            var card = new Border
            {
                Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("CardBackgroundFillColorSecondaryBrush"),
                BorderBrush = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(12, 8, 12, 8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            title.Children.Add(new FontIcon { Glyph = "\uE8A5", FontSize = 12 });
            title.Children.Add(new TextBlock { Text = feed.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13 });

            if (feed.IsPolicyEnforced)
            {
                var lockBadge = new Border
                {
                    Padding = new Thickness(4, 1, 4, 1),
                    CornerRadius = new CornerRadius(3),
                    Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("AccentFillColorDefaultBrush")
                };
                lockBadge.Child = new TextBlock
                {
                    Text = "IT Enforced",
                    FontSize = 10,
                    Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextOnAccentFillColorPrimaryBrush")
                };
                title.Children.Add(lockBadge);
            }

            info.Children.Add(title);
            info.Children.Add(new TextBlock
            {
                Text = $"{feed.Url} • {feed.StatusText}",
                FontSize = 12,
                Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
            });

            Grid.SetColumn(info, 0);
            grid.Children.Add(info);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

            var syncBtn = new Button { Padding = new Thickness(6, 4, 6, 4) };
            syncBtn.Content = new FontIcon { Glyph = "\uE72C", FontSize = 12 };
            ToolTipService.SetToolTip(syncBtn, "Sync this feed now");
            syncBtn.Click += async (s, e) =>
            {
                ShowNotice($"Syncing '{feed.Name}'...", InfoBarSeverity.Informational);
                var res = await PrivateFeedService.SyncFeedAsync(feed);
                ShowNotice(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
                BindFeedsSection();
            };
            actions.Children.Add(syncBtn);

            if (!feed.IsPolicyEnforced)
            {
                var delBtn = new Button { Padding = new Thickness(6, 4, 6, 4) };
                delBtn.Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 };
                ToolTipService.SetToolTip(delBtn, "Unsubscribe from feed");
                delBtn.Click += async (s, e) =>
                {
                    PrivateFeedService.RemoveFeed(feed.Id);
                    ShowNotice($"Unsubscribed from '{feed.Name}'.", InfoBarSeverity.Informational);
                    BindFeedsSection();

                    var mw = App.MainWindowInstance;
                    if (mw is not null)
                    {
                        var tools = await mw.CatalogSvc.LoadCatalogAsync();
                        await mw.ReplaceCatalogToolsAsync(tools);
                    }
                };
                actions.Children.Add(delBtn);
            }

            Grid.SetColumn(actions, 1);
            grid.Children.Add(actions);

            card.Child = grid;
            FeedsContainer.Children.Add(card);
        }
    }

    private async void AddFeed_Click(object sender, RoutedEventArgs e)
    {
        if (EnterprisePolicyService.AreSettingsLocked)
        {
            ShowNotice("Adding private feeds is disabled by enterprise IT policy.", InfoBarSeverity.Error);
            return;
        }

        var url = FeedUrlInput.Text.Trim();
        var name = FeedNameInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            ShowNotice("Please enter a valid feed URL or path.", InfoBarSeverity.Warning);
            return;
        }

        try
        {
            ShowNotice($"Subscribing to '{url}'...", InfoBarSeverity.Informational);
            var feed = await PrivateFeedService.AddOrUpdateFeedAsync(name, url);
            FeedUrlInput.Text = "";
            FeedNameInput.Text = "";
            BindFeedsSection();

            var mw = App.MainWindowInstance;
            if (mw is not null)
            {
                var tools = await mw.CatalogSvc.LoadCatalogAsync();
                await mw.ReplaceCatalogToolsAsync(tools);
            }

            ShowNotice($"Subscribed to feed '{feed.Name}' ({feed.ToolCount} tools synced).", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice($"Failed to subscribe to feed: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void SyncAllFeeds_Click(object sender, RoutedEventArgs e)
    {
        ShowNotice("Syncing all private catalog feeds...", InfoBarSeverity.Informational);
        var results = await PrivateFeedService.SyncAllFeedsAsync();
        var successCount = results.Count(r => r.Success);
        var failCount = results.Count - successCount;

        BindFeedsSection();

        var mw = App.MainWindowInstance;
        if (mw is not null)
        {
            var tools = await mw.CatalogSvc.LoadCatalogAsync();
            await mw.ReplaceCatalogToolsAsync(tools);
        }

        ShowNotice($"Feed sync complete: {successCount} succeeded, {failCount} failed. {mw?.Tools.Count} tools active.",
            failCount == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    // ── Enterprise Policy & IT Deployment ──────────────────────────────

    private void BindEnterprisePolicySection()
    {
        if (EnterprisePolicyService.IsPolicyActive)
        {
            PolicyStatusText.Text = $"Managed by {EnterprisePolicyService.Current.OrganizationName}";
            PolicyStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("AccentFillColorDefaultBrush");
            PolicyStatusText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextOnAccentFillColorPrimaryBrush");

            if (EnterprisePolicyService.AreSettingsLocked)
            {
                FeedUrlInput.IsEnabled = false;
                FeedNameInput.IsEnabled = false;
                DefaultBackendCombo.IsEnabled = false;
            }
        }
        else
        {
            PolicyStatusText.Text = "Standard (Unmanaged)";
            PolicyStatusBadge.Background = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("InsetFillBrush");
            PolicyStatusText.Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush");
        }
    }

    private async void ExportIntuneScript_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.FileTypeChoices.Add("PowerShell Script", new List<string> { ".ps1" });
            picker.SuggestedFileName = "deploy-intune.ps1";

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(mw);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            var script = EnterprisePolicyService.GenerateIntuneScript();
            await Windows.Storage.FileIO.WriteTextAsync(file, script);
            ShowNotice($"Microsoft Intune script exported successfully to '{file.Path}'.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice($"Failed to export Intune script: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    // ── Settings Backup & Restore ──────────────────────────────────────

    private async void ExportSettings_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        if (EnterprisePolicyService.AreSettingsLocked)
        {
            ShowNotice("Settings backup is disabled by corporate IT policy.", InfoBarSeverity.Error);
            return;
        }

        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.FileTypeChoices.Add("Settings Bundle", new List<string> { ".json" });
            picker.SuggestedFileName = $"devops-tools-settings-{DateTime.Now:yyyyMMdd}";

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(mw);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            var includeSecrets = IncludeSecretsCheck?.IsChecked == true;
            var (ok, error) = await SettingsBackupService.ExportAsync(file.Path, includeSecrets);
            if (!ok)
            {
                ShowNotice($"Failed to export settings: {error}", InfoBarSeverity.Error);
                return;
            }

            BackupSummaryText.Text = $"Last export: {DateTime.Now:g}";
            ShowNotice(
                includeSecrets
                    ? $"Settings bundle exported to '{file.Path}'. It contains your proxy password in plain text — store it securely."
                    : $"Settings bundle exported to '{file.Path}'.",
                includeSecrets ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice($"Failed to export settings: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void ImportSettings_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        if (EnterprisePolicyService.AreSettingsLocked)
        {
            ShowNotice("Settings restore is disabled by corporate IT policy.", InfoBarSeverity.Error);
            return;
        }

        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add(".json");
            picker.FileTypeFilter.Add("*");

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(mw);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            var result = await SettingsBackupService.ImportAsync(file.Path, importSecrets: false);
            ShowNotice(result.Message, result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
            if (result.Success)
            {
                LoadSettingsIntoControls();
            }
        }
        catch (Exception ex)
        {
            ShowNotice($"Failed to restore settings: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void ExportPolicyTemplate_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.FileTypeChoices.Add("Registry Policy Script", new List<string> { ".reg" });
            picker.SuggestedFileName = "install-policy.reg";

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(mw);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            var reg = EnterprisePolicyService.GenerateRegistryPolicyScript(EnterprisePolicyService.Current);
            await Windows.Storage.FileIO.WriteTextAsync(file, reg);
            ShowNotice($"Registry policy template exported successfully to '{file.Path}'.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice($"Failed to export policy template: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    // ── Package Manager Backends ───────────────────────────────────────

    private void BindBackendsSection()
    {
        WingetDetectText.Text = ToolBackendService.IsWingetAvailable ? "winget: Available" : "winget: Missing";
        ScoopDetectText.Text = ToolBackendService.IsScoopAvailable ? "Scoop: Available" : "Scoop: Missing";
        ChocoDetectText.Text = ToolBackendService.IsChocolateyAvailable ? "Chocolatey: Available" : "Chocolatey: Missing";

        SettingsWingetItem.IsEnabled = ToolBackendService.IsWingetAvailable;
        SettingsScoopItem.IsEnabled = ToolBackendService.IsScoopAvailable;
        SettingsChocoItem.IsEnabled = ToolBackendService.IsChocolateyAvailable;

        var pref = SettingsService.DefaultBackend;
        DefaultBackendCombo.SelectedIndex = pref switch
        {
            ToolBackend.Winget when ToolBackendService.IsWingetAvailable => 1,
            ToolBackend.Scoop when ToolBackendService.IsScoopAvailable => 2,
            ToolBackend.Chocolatey when ToolBackendService.IsChocolateyAvailable => 3,
            _ => 0
        };

        BackendSummaryText.Text = $"Default: {pref.DisplayName()}";
    }

    private void DefaultBackendCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsEvents) return;
        if (DefaultBackendCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            var backend = ToolBackendExtensions.Parse(tag);
            SettingsService.DefaultBackend = backend;
            SettingsService.SaveSettings();
            BackendSummaryText.Text = $"Default: {backend.DisplayName()}";
            ShowNotice($"Default installation backend set to {backend.DisplayName()}.", InfoBarSeverity.Success);
        }
    }
}
