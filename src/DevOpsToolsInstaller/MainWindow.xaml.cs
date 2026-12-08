using System.Collections.ObjectModel;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using DevOpsToolsInstaller.Helpers;
using static DevOpsToolsInstaller.Services.TrayIconService;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;
using DevOpsToolsInstaller.Views;

namespace DevOpsToolsInstaller;

public sealed partial class MainWindow : Window
{
    private readonly CatalogService _catalog = new();
    private readonly DownloadService _download = new();

    /// <summary>
    /// Shared tool list — loaded once, referenced by all pages.
    /// </summary>
    public ObservableCollection<ToolDefinition> Tools { get; } = new();

    /// <summary>
    /// Curated tool stacks / presets loaded from bundles.json.
    /// </summary>
    public ObservableCollection<ToolBundle> Bundles { get; } = new();

    /// <summary>
    /// Tools that are queued / in-progress / completed downloads.
    /// </summary>
    public ObservableCollection<ToolDefinition> DownloadQueue { get; } = new();

    /// <summary>
    /// Holds a bundle ID to select when navigating to CatalogPage from another page (e.g. HomePage).
    /// </summary>
    public string? PendingBundleSelectionId { get; set; }

    public CatalogService CatalogSvc => _catalog;
    public DownloadService DownloadSvc => _download;

    private readonly SemaphoreSlim _catalogLoadLock = new(1, 1);
    private bool _catalogLoaded;
    private bool _forceExit;
    private bool _onboardingStarted;
    private int _lastUpdateBadgeCount;

    /// <summary>
    /// Set while the sidebar selection is being updated to mirror the frame's
    /// current page, so the change does not trigger a second navigation.
    /// </summary>
    private bool _syncingNavSelection;

    /// <summary>
    /// Loads the catalog and bundles into <see cref="Tools"/> and <see cref="Bundles"/> exactly once.
    /// </summary>
    public async Task EnsureCatalogLoadedAsync()
    {
        if (_catalogLoaded) return;

        await _catalogLoadLock.WaitAsync();
        try
        {
            if (_catalogLoaded) return;

            var toolsTask = _catalog.LoadCatalogAsync();
            var bundlesTask = _catalog.LoadBundlesAsync();
            await Task.WhenAll(toolsTask, bundlesTask);

            var tools = await toolsTask;
            var bundles = await bundlesTask;

            // Mark already-downloaded tools based on files on disk.
            var dlFolder = DownloadService.DefaultDownloadsFolder;
            foreach (var tool in tools)
            {
                if (DownloadService.IsAlreadyDownloaded(tool, dlFolder))
                {
                    tool.Status = ToolStatus.Downloaded;
                    tool.Progress = 100;
                }
            }

            Tools.Clear();
            foreach (var tool in tools)
            {
                tool.IsFavorite = FavoritesService.IsFavorite(tool.Id);
                Tools.Add(tool);
            }

            Bundles.Clear();
            foreach (var bundle in bundles)
            {
                Bundles.Add(bundle);
            }

            var customStacks = CustomStacksService.LoadCustomStacks();
            foreach (var custom in customStacks)
            {
                if (!Bundles.Any(b => string.Equals(b.Id, custom.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    Bundles.Add(custom);
                }
            }

            _catalogLoaded = true;
        }
        finally
        {
            _catalogLoadLock.Release();
        }
    }

    /// <summary>
    /// Replaces the shared catalog with a freshly loaded one while preserving
    /// user state that lives on the old instances: favorites, downloaded status
    /// (from disk), catalog selections, and detected versions. Bare
    /// Clear()/Add() swaps drop all of this and leave other pages holding
    /// orphaned models, so every catalog-reload path must go through here.
    /// </summary>
    public async Task ReplaceCatalogToolsAsync(IReadOnlyList<ToolDefinition> tools)
    {
        var dlFolder = DownloadService.DefaultDownloadsFolder;

        // Snapshot state by id from the current instances (must run on the UI
        // thread — the caller already is, since Tools is UI-bound).
        var oldState = Tools.ToDictionary(
            t => t.Id,
            t => (t.IsFavorite, t.IsSelected, t.Status, t.Progress, t.DetectedVersion),
            StringComparer.OrdinalIgnoreCase);

        Tools.Clear();
        foreach (var tool in tools)
        {
            if (oldState.TryGetValue(tool.Id, out var state))
            {
                tool.IsFavorite = state.Item1;
                tool.IsSelected = state.Item2;
                if (state.Item3 == ToolStatus.Downloaded || DownloadService.IsAlreadyDownloaded(tool, dlFolder))
                {
                    tool.Status = ToolStatus.Downloaded;
                    tool.Progress = 100;
                }
                if (!string.IsNullOrWhiteSpace(state.Item5))
                {
                    tool.DetectedVersion = state.Item5;
                }
            }
            else if (DownloadService.IsAlreadyDownloaded(tool, dlFolder))
            {
                tool.Status = ToolStatus.Downloaded;
                tool.Progress = 100;
            }

            tool.IsFavorite = tool.IsFavorite || FavoritesService.IsFavorite(tool.Id);
            Tools.Add(tool);
        }
        await Task.CompletedTask;
    }

    /// <summary>
    /// Selects all tools belonging to the specified bundle and unselects others.
    /// Returns the number of tools selected.
    /// </summary>
    public int SelectBundle(ToolBundle bundle)
    {
        var targetIds = new HashSet<string>(bundle.Tools, StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (var tool in Tools)
        {
            tool.IsSelected = targetIds.Contains(tool.Id);
            if (tool.IsSelected) count++;
        }
        return count;
    }

    /// <summary>
    /// Navigates to the Catalog page and triggers selection of the given bundle.
    /// </summary>
    public void NavigateToCatalogWithBundle(string bundleId)
    {
        PendingBundleSelectionId = bundleId;
        NavigateTo("Catalog");
    }

    /// <summary>
    /// Navigates to the Catalog page and pre-populates the search query.
    /// </summary>
    public void NavigateToCatalogWithSearch(string query)
    {
        PendingCatalogSearchQuery = query;
        NavigateTo("Catalog");
    }

    public MainWindow()
    {
        App.MainWindowInstance = this;
        InitializeComponent();
        Title = "DevOps Tools Installer";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // Single source of truth for the product version: the assembly version.
        AppTitleBar.Subtitle = $"v{AppUpdaterService.CurrentVersion}";

        // Window material (Mica / Mica Alt / Acrylic / None). Defaults to the
        // neutral Mica so the title bar and sidebar do not take a strong
        // wallpaper tint; falls back to an opaque surface when transparency
        // effects are off or a high-contrast theme is active.
        ApplyWindowMaterial(SettingsService.WindowMaterial);

        // Set taskbar and window icon
        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (System.IO.File.Exists(iconPath))
        {
            AppWindow?.SetIcon(iconPath);
        }

        // Sensible default window size on first display.
        AppWindow?.Resize(new Windows.Graphics.SizeInt32(1280, 820));

        AppTitleBarIconSource.ImageSource = AppLogoHelper.GetLogoImage();

        RestoreSavedWindowBounds();
        ApplyTheme(SettingsService.Theme);

        InitializeTray();

        // Title-bar download pill + notification center (bell) badge sync.
        StartDownloadPillTimer();
        NotificationCenterService.Changed += UpdateNotificationBadge;
        UpdateNotificationBadge();

        // Keep the sidebar selection and the last-visited page in sync with
        // whatever the frame actually shows — including navigations that did
        // not originate from the NavigationView (Home cards, the search box,
        // deep links, or the tool-detail sub-page).
        ContentFrame.Navigated += (s, e) =>
        {
            if (e is not Microsoft.UI.Xaml.Navigation.NavigationEventArgs nav) return;
            var tag = nav.Content?.GetType().Name switch
            {
                nameof(HomePage) => "Home",
                nameof(CatalogPage) => "Catalog",
                nameof(ToolDetailPage) => "Catalog",
                nameof(StacksPage) => "Stacks",
                nameof(DownloadsPage) => "Downloads",
                nameof(InstalledPage) => "Installed",
                nameof(DoctorPage) => "Doctor",
                nameof(CloudDashboardPage) => "Cloud",
                nameof(ProfilesPage) => "Profiles",
                nameof(EnvironmentPage) => "Environment",
                nameof(CatalogEditorPage) => "CatalogEditor",
                nameof(SettingsPage) => "Settings",
                nameof(AboutPage) => "About",
                _ => SettingsService.LastPage
            };

            SettingsService.LastPage = tag;
            SyncNavSelection(tag);
        };

        ContentFrame.NavigationFailed += (s, e) =>
        {
            var details = e.Exception?.ToString() ?? "Unknown error";
            ActivityLogService.Error("Navigation", $"Navigation to {e.SourcePageType?.Name} failed: {details}");
        };

        // Close-to-tray: hide the window instead of exiting (unless the user
        // picked Exit from the tray menu).
        if (AppWindow is not null)
        {
            AppWindow.Closing += (s, e) =>
            {
                if (_forceExit || !SettingsService.CloseToTray || !TrayIconService.IsAvailable)
                {
                    return;
                }
                e.Cancel = true;
                SaveWindowState();
                _ = DispatcherQueue.TryEnqueue(() => AppWindow.Hide());
            };
        }

        Closed += (s, e) =>
        {
            SingleInstanceService.Shutdown();
            TrayIconService.Shutdown();
            SaveWindowState();
            ToastService.Shutdown();
        };

        Activated += async (s, e) =>
        {
            // async void: an exception here would go straight to the global
            // unhandled handler and tear down a healthy window.
            try
            {
                if (e.WindowActivationState != WindowActivationState.Deactivated && !_onboardingStarted)
                {
                    _onboardingStarted = true;
                    SaveWindowState();
                    await RunOnboardingIfFirstRunAsync();
                }
            }
            catch (Exception ex)
            {
                ActivityLogService.Error("Onboarding", $"First-run onboarding failed: {ex.Message}");
            }
        };

        SetupUpdateScheduler();

        RootGrid.ActualThemeChanged += (s, e) =>
        {
            UpdateTitleBarButtonColors();
        };

        // Restore the last visited page from the previous session directly,
        // avoiding instantiating HomePage and immediately tearing it down.
        var lastPage = SettingsService.LastPage;
        NavigationViewItem? initialItem = null;
        if (!string.IsNullOrEmpty(lastPage))
        {
            var allItems = NavView.MenuItems.OfType<NavigationViewItem>()
                .Concat(NavView.FooterMenuItems.OfType<NavigationViewItem>());
            initialItem = allItems.FirstOrDefault(i => (i.Tag as string) == lastPage);
        }
        NavView.SelectedItem = initialItem ?? NavView.MenuItems[0];

        NavView.Loaded += (s, e) =>
        {
            RemoveTogglePaneButtonFocusVisual(NavView);
            RefreshPaneSurface(SettingsService.WindowMaterial);
            ContentFrame.Focus(FocusState.Programmatic);
        };

        Activated += (s, e) =>
        {
            RemoveTogglePaneButtonFocusVisual(NavView);
        };

        // Ensure keyboard accelerator tooltips (such as floating 'Ctrl+K' badge) are suppressed
        RootGrid.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;

        // Shortcuts handled through KeyboardAccelerators so each chord fires once
        // even when controls inside the visual tree handle KeyDown.
        var logDrawerAccel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
            Key = (Windows.System.VirtualKey)192 // VK_OEM_3 (Backtick `)
        };
        logDrawerAccel.Invoked += (s, e) =>
        {
            BottomLogDrawer.Toggle(animate: true);
            e.Handled = true;
        };
        RootGrid.KeyboardAccelerators.Add(logDrawerAccel);

        var openSettingsAccel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
            Key = (Windows.System.VirtualKey)188 // VK_OEM_COMMA (Ctrl+,)
        };
        openSettingsAccel.Invoked += OpenSettings_Invoked;
        RootGrid.KeyboardAccelerators.Add(openSettingsAccel);
    }

    private void LogDrawerToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        BottomLogDrawer.Toggle(animate: true);
    }

    public void ApplyTheme(AppTheme theme)
    {
        var elementTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        if (RootGrid != null)
        {
            RootGrid.RequestedTheme = elementTheme;
            UpdateTitleBarButtonColors();
        }
    }

    /// <summary>
    /// Holds a pending search query to apply when navigating to the Tool Catalog.
    /// </summary>
    public string? PendingCatalogSearchQuery { get; set; }

    /// <summary>
    /// Applies a window material to the title bar, sidebar and window chrome and
    /// persists the choice. Called on startup with the saved setting and again
    /// from Settings when the user picks a different material.
    /// </summary>
    public void ApplyWindowMaterial(WindowMaterial material)
    {
        SettingsService.WindowMaterial = material;

        AllowMaterialTransparency(material);

        try
        {
            SystemBackdrop = Helpers.SystemBackdropHelper.CreateWindowBackdrop(material);
        }
        catch
        {
            // Backdrop is a nice-to-have; ignore if unavailable.
            SystemBackdrop = null;
        }

        RefreshPaneSurface(material);
        UpdateTitleBarButtonColors();
    }

    /// <summary>
    /// Shows an opaque, theme-aware layer behind the whole window when no
    /// system material is active (material "None", transparency effects turned
    /// off, or a high-contrast theme). The layer uses a ThemeResource brush so
    /// it re-resolves when the theme changes.
    /// </summary>
    private void AllowMaterialTransparency(WindowMaterial material)
    {
        var effective = Helpers.SystemBackdropHelper.EffectiveMaterial(material);
        if (MaterialFallbackLayer is not null)
        {
            MaterialFallbackLayer.Visibility = effective == WindowMaterial.None
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void UpdateTitleBarButtonColors()
    {
        var titleBar = this.AppWindow?.TitleBar;
        if (titleBar is null || RootGrid is null) return;

        bool isDark = RootGrid.ActualTheme == ElementTheme.Dark;

        if (isDark)
        {
            titleBar.ButtonForegroundColor = Microsoft.UI.Colors.White;
            titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(25, 255, 255, 255);
            titleBar.ButtonPressedForegroundColor = Microsoft.UI.Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(50, 255, 255, 255);
            titleBar.ButtonInactiveForegroundColor = Microsoft.UI.Colors.Gray;
            titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        }
        else
        {
            titleBar.ButtonForegroundColor = Microsoft.UI.Colors.Black;
            titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.ButtonHoverForegroundColor = Microsoft.UI.Colors.Black;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(25, 0, 0, 0);
            titleBar.ButtonPressedForegroundColor = Microsoft.UI.Colors.Black;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(50, 0, 0, 0);
            titleBar.ButtonInactiveForegroundColor = Microsoft.UI.Colors.Gray;
            titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        }
    }

    private void NavView_SelectionChanged(
        NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        // Programmatic selection sync (below) must not re-navigate.
        if (_syncingNavSelection) return;

        if (args.SelectedItem is not NavigationViewItem item) return;
        if (item.Tag is not string tag) return;

        NavigateToTag(tag);
    }

    /// <summary>
    /// Highlights the sidebar item that corresponds to the page currently in
    /// the content frame. Keeps the selection truthful for navigations that
    /// bypass the NavigationView (Home cards, search box, deep links).
    /// </summary>
    private void SyncNavSelection(string? tag)
    {
        if (string.IsNullOrEmpty(tag)) return;

        var allItems = NavView.MenuItems.OfType<NavigationViewItem>()
            .Concat(NavView.FooterMenuItems.OfType<NavigationViewItem>());

        foreach (var item in allItems)
        {
            if (item.Tag as string != tag) continue;
            if (ReferenceEquals(NavView.SelectedItem, item)) return;

            _syncingNavSelection = true;
            try
            {
                NavView.SelectedItem = item;
            }
            finally
            {
                _syncingNavSelection = false;
            }
            return;
        }
    }

    private void NavigateToTag(string tag) => ContentFrame.Navigate(PageTypeForTag(tag));

    /// <summary>Maps a sidebar tag to the page type it opens.</summary>
    private static Type PageTypeForTag(string tag) => tag switch
    {
        "Home"      => typeof(HomePage),
        "Catalog"   => typeof(CatalogPage),
        "Stacks"    => typeof(StacksPage),
        "Downloads" => typeof(DownloadsPage),
        "Installed" => typeof(InstalledPage),
        "Doctor"    => typeof(DoctorPage),
        "Cloud"     => typeof(CloudDashboardPage),
        "Profiles"  => typeof(ProfilesPage),
        "Environment" => typeof(EnvironmentPage),
        "CatalogEditor" => typeof(CatalogEditorPage),
        "Settings"  => typeof(SettingsPage),
        "About"     => typeof(AboutPage),
        _           => typeof(HomePage)
    };

    /// <summary>
    /// Safety net for the sidebar. <c>SelectionChanged</c> does not fire when
    /// the user re-invokes the item that is already selected, so if the
    /// selection and the displayed page ever disagreed the page would refuse
    /// to open. Here we make sure the frame really shows the invoked item's
    /// page. Items that differ from the current selection are left to
    /// <c>SelectionChanged</c> so no navigation happens twice.
    /// </summary>
    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is not NavigationViewItem item) return;
        if (item.Tag is not string tag) return;
        if (!ReferenceEquals(NavView.SelectedItem, item)) return;
        if (ContentFrame.Content?.GetType() == PageTypeForTag(tag)) return;

        NavigateToTag(tag);
    }

    public async Task OpenCuratedStacksDialogAsync()
    {
        await EnsureCatalogLoadedAsync();
        if (ContentFrame.XamlRoot is null) return;
        var selected = await Controls.BundleSelectionDialog.ShowAsync(ContentFrame.XamlRoot, Bundles, Tools);
        if (selected != null)
        {
            NavigateToCatalogWithBundle(selected.Id);
        }
    }

    private void NavSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var query = args.QueryText?.Trim();
        if (!string.IsNullOrEmpty(query))
        {
            PendingCatalogSearchQuery = query;
            NavigateTo("Catalog");
        }
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _navSearchDebounceTimer;

    private void NavSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            if (_navSearchDebounceTimer is null)
            {
                _navSearchDebounceTimer = DispatcherQueue.CreateTimer();
                _navSearchDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
                _navSearchDebounceTimer.Tick += (s, e) =>
                {
                    _navSearchDebounceTimer.Stop();
                    var text = NavSearchBox.Text?.Trim();
                    if (string.IsNullOrEmpty(text))
                    {
                        NavSearchBox.ItemsSource = null;
                        return;
                    }

                    var matches = Tools
                        .Where(t => t.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                    t.Category.Contains(text, StringComparison.OrdinalIgnoreCase))
                        .Take(5)
                        .Select(t => t.Name)
                        .ToList();
                    NavSearchBox.ItemsSource = matches;
                };
            }

            _navSearchDebounceTimer.Stop();
            _navSearchDebounceTimer.Start();
        }
    }

    /// <summary>
    /// Navigate to a page by its sidebar tag. Used by quick-link buttons.
    /// </summary>
    public void NavigateTo(string tag)
    {
        var allItems = NavView.MenuItems.OfType<NavigationViewItem>()
            .Concat(NavView.FooterMenuItems.OfType<NavigationViewItem>());

        foreach (var item in allItems)
        {
            if (item.Tag as string == tag)
            {
                if (ReferenceEquals(NavView.SelectedItem, item))
                {
                    NavigateToTag(tag);
                }
                else
                {
                    NavView.SelectedItem = item;
                }
                return;
            }
        }
    }

    /// <summary>
    /// Navigates to the Stacks page and switches to Custom Stack Builder mode.
    /// </summary>
    public void NavigateToStackBuilder()
    {
        NavigateTo("Stacks");
        if (ContentFrame.Content is StacksPage sp)
        {
            sp.SelectBuilderMode();
        }
    }

    // ── System tray ──────────────────────────────────────────────────────
    // Native Shell_NotifyIcon icon; right-click opens a WinUI-styled
    // MenuFlyout hosted in a borderless flyout window (TrayMenuWindow).

    private TrayMenuWindow? _trayMenuWindow;

    private void InitializeTray()
    {
        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (!System.IO.File.Exists(iconPath)) return;

        if (!TrayIconService.InitializeExternalMenu(iconPath, "DevOps Tools Installer")) return;

        TrayIconService.OpenRequested += () =>
            DispatcherQueue.TryEnqueue(ShowMainWindow);
        TrayIconService.ContextMenuRequested += point =>
            DispatcherQueue.TryEnqueue(() => ShowTrayMenu(point));
    }

    private void ShowTrayMenu(POINT point)
    {
        if (_trayMenuWindow is null)
        {
            _trayMenuWindow = new TrayMenuWindow(
                () => DispatcherQueue.TryEnqueue(ShowMainWindow),
                () => DispatcherQueue.TryEnqueue(() => NavigateTo("Catalog")),
                () => DispatcherQueue.TryEnqueue(() => NavigateTo("Installed")),
                () => DispatcherQueue.TryEnqueue(ExitApplication));
        }
        _trayMenuWindow.ShowAt(point);
    }

    internal void ShowMainWindow()
    {
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
            presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }
        AppWindow.Show();
        Activate();
    }

    private void ExitApplication()
    {
        _forceExit = true;
        TrayIconService.Shutdown();
        _trayMenuWindow?.CloseWindow();
        Close();
    }

    // ── Window state persistence ─────────────────────────────────────────

    /// <summary>Applies the saved window bounds ("x,y,w,h") from the last session.</summary>
    private void RestoreSavedWindowBounds()
    {
        try
        {
            var parts = SettingsService.WindowBounds.Split(',');
            if (parts.Length == 4 &&
                int.TryParse(parts[0], out var x) && int.TryParse(parts[1], out var y) &&
                int.TryParse(parts[2], out var w) && int.TryParse(parts[3], out var h) &&
                w > 200 && h > 200)
            {
                (x, y) = ClampToVisibleArea(x, y, w, h);
                AppWindow.Move(new Windows.Graphics.PointInt32(x, y));
                AppWindow.Resize(new Windows.Graphics.SizeInt32(w, h));
                return;
            }
        }
        catch
        {
            // Fall through to the default size.
        }

        AppWindow?.Resize(new Windows.Graphics.SizeInt32(1280, 820));
    }

    /// <summary>
    /// Keeps a restored window on-screen. After a monitor change (dock/undock,
    /// remote session), a saved position can point at coordinates that no
    /// monitor covers, leaving the window unreachable.
    /// </summary>
    private (int X, int Y) ClampToVisibleArea(int x, int y, int w, int h)
    {
        try
        {
            // Virtual screen = union of all monitors (SM_XVIRTUALSCREEN et al.).
            int vx = GetSystemMetrics(76);
            int vy = GetSystemMetrics(77);
            int vw = GetSystemMetrics(78);
            int vh = GetSystemMetrics(79);
            if (vw <= 0 || vh <= 0) return (x, y);

            // At least 120x60 px of the title bar area must remain visible.
            const int minVisible = 120;
            const int minVertical = 60;
            x = Math.Clamp(x, vx - w + minVisible, vx + vw - minVisible);
            y = Math.Clamp(y, vy, vy + vh - minVertical);
        }
        catch
        {
            // Best-effort clamping only.
        }
        return (x, y);
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    private void SaveWindowState()
    {
        try
        {
            var pos = AppWindow.Position;
            var size = AppWindow.Size;
            SettingsService.WindowBounds = $"{pos.X},{pos.Y},{size.Width},{size.Height}";
            SettingsService.SaveSettings();
        }
        catch
        {
            // Persistence is best-effort.
        }
    }

    // ── Ctrl+K command palette ───────────────────────────────────────────

    private sealed record PaletteCommand(string Title, string Glyph, string Category, Action Run);

    private void CommandPalette_Invoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _ = ShowCommandPaletteAsync();
    }

    private void FocusSearch_Invoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavSearchBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
    }

    private void OpenSettings_Invoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        NavigateTo("Settings");
    }

    private void RefreshPage_Invoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (ContentFrame.Content is IRefreshablePage page)
        {
            page.RefreshView();
        }
    }

    private void NavigateAccel_Invoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        // Ctrl+N opens the N-th sidebar entry, so the shortcuts always match
        // the order the user sees (section headers are skipped).
        var index = (int)sender.Key - (int)Windows.System.VirtualKey.Number1;
        var items = NavView.MenuItems.OfType<NavigationViewItem>().ToList();
        if (index < 0 || index >= items.Count || items[index].Tag is not string tag) return;
        args.Handled = true;
        NavigateTo(tag);
    }

    private bool _commandPaletteOpen;

    private async System.Threading.Tasks.Task ShowCommandPaletteAsync()
    {
        if (_commandPaletteOpen || ContentFrame.XamlRoot is null) return;
        _commandPaletteOpen = true;
        try
        {

        var search = new AutoSuggestBox
        {
            PlaceholderText = "Type a page, action, or tool name... (e.g. Doctor, Stacks)",
            QueryIcon = new FontIcon { Glyph = "\uE721" },
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 8, 0, 0)
        };

        const string itemTemplateXaml = @"
<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
    <Grid Padding=""6,5"" ColumnSpacing=""12"">
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width=""Auto"" />
            <ColumnDefinition Width=""*"" />
            <ColumnDefinition Width=""Auto"" />
        </Grid.ColumnDefinitions>
        <Border Grid.Column=""0"" Width=""28"" Height=""28"" CornerRadius=""6""
                Background=""{ThemeResource ControlFillColorSecondaryBrush}""
                VerticalAlignment=""Center"">
            <FontIcon Glyph=""{Binding Glyph}"" FontSize=""13""
                      Foreground=""{ThemeResource CustomAccentPrimaryBrush}""
                      HorizontalAlignment=""Center"" VerticalAlignment=""Center"" />
        </Border>
        <TextBlock Grid.Column=""1"" Text=""{Binding Title}""
                   VerticalAlignment=""Center"" FontWeight=""Medium"" FontSize=""13"" />
        <Border Grid.Column=""2"" CornerRadius=""10"" Padding=""8,2""
                Background=""{ThemeResource CustomNeutralBadgeBackgroundBrush}""
                BorderBrush=""{ThemeResource CustomNeutralBadgeBorderBrush}""
                BorderThickness=""1"" VerticalAlignment=""Center"">
            <TextBlock Text=""{Binding Category}"" FontSize=""10"" FontWeight=""SemiBold""
                       Foreground=""{ThemeResource CustomNeutralBadgeTextBrush}"" />
        </Border>
    </Grid>
</DataTemplate>";

        try
        {
            search.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(itemTemplateXaml);
        }
        catch { /* fallback to default string rendering */ }

        search.SuggestionChosen += (s, e) =>
        {
            if (e.SelectedItem is PaletteCommand cmd)
            {
                s.Text = cmd.Title;
            }
        };

        var hint = new TextBlock
        {
            Text = "Press Enter to execute the selected command. Tools, diagnostic checks, and page navigation are all available.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Opacity = 0.7,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var panel = new StackPanel { Spacing = 4, MinWidth = 480 };
        panel.Children.Add(search);
        panel.Children.Add(hint);

        var dialog = new ContentDialog
        {
            Title = "Command Palette",
            Content = panel,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = ContentFrame.XamlRoot
        };

        PaletteCommand? chosen = null;

        search.ItemsSource = BuildPaletteCommands(string.Empty).Take(8).ToList();

        search.TextChanged += (s, e) =>
        {
            s.ItemsSource = BuildPaletteCommands(s.Text).Take(8).ToList();
        };

        search.QuerySubmitted += (s, e) =>
        {
            if (e.ChosenSuggestion is PaletteCommand cmd)
            {
                chosen = cmd;
            }
            else
            {
                var top = BuildPaletteCommands(e.QueryText).FirstOrDefault();
                if (top is not null) chosen = top;
            }
            dialog.Hide();
        };

        await dialog.ShowAsync();

        if (chosen is not null)
        {
            DispatcherQueue.TryEnqueue(() => chosen.Run());
        }
        }
        finally
        {
            _commandPaletteOpen = false;
        }
    }

    private System.Collections.Generic.IEnumerable<PaletteCommand> BuildPaletteCommands(string query)
    {
        query = query?.Trim() ?? string.Empty;
        bool match(string text) => string.IsNullOrEmpty(query) ||
            text.Contains(query, StringComparison.OrdinalIgnoreCase);

        var commands = new System.Collections.Generic.List<PaletteCommand>
        {
            new("Go to Home", "\uE80F", "Navigation", () => NavigateTo("Home")),
            new("Browse Tool Catalog", "\uE8F1", "Catalog", () => NavigateTo("Catalog")),
            new("Explore Stacks", "\uE71D", "Stacks", () => NavigateTo("Stacks")),
            new("View Downloads", "\uE896", "Downloads", () => NavigateTo("Downloads")),
            new("Installed Tools & Updates", "\uE73E", "Installed", () => NavigateTo("Installed")),
            new("Run Workstation Doctor", "\uE9D9", "Diagnostics", () => NavigateTo("Doctor")),
            new("Cloud & Contexts", "\uE753", "Navigation", () => NavigateTo("Cloud")),
            new("Profiles & History", "\uE77B", "Profiles", () => NavigateTo("Profiles")),
            new("Environment & Setup (WSL, PATH, Git)", "\uE756", "Environment", () => NavigateTo("Environment")),
            new("Edit Custom Tools", "\uE70F", "Tools", () => NavigateTo("CatalogEditor")),
            new("Refresh Current View (F5)", "\uE72C", "Action", () =>
            {
                if (ContentFrame.Content is IRefreshablePage p) p.RefreshView();
            }),
            new("Open Downloads Folder", "\uE838", "Action", () =>
                LauncherService.OpenDownloadsFolder(DownloadService.DefaultDownloadsFolder)),
            new("Manage Storage & Cache", "\uE7B3", "Action", () =>
            {
                if (ContentFrame.XamlRoot is not null)
                {
                    _ = DevOpsToolsInstaller.Controls.StorageManagerDialog
                        .ShowAsync(ContentFrame.XamlRoot)
                        .ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted);
                }
            }),
            new("Capture Workstation Snapshot", "\uE7C3", "Profiles", () => NavigateTo("Profiles")),
            new("Toggle Live Activity Logs (Ctrl+`)", "\uE756", "View", () => BottomLogDrawer.Toggle(animate: true)),
            new("Settings & Preferences", "\uE713", "Settings", () => NavigateTo("Settings")),
            new("About DevOps Tools Installer", "\uE946", "Help", () => NavigateTo("About")),
            new("Check For Tool Updates", "\uE895", "Updates", () => NavigateTo("Installed")),
            new("Switch Theme (Dark / Light)", "\uE771", "Preferences", () =>
            {
                var next = SettingsService.Theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
                SettingsService.Theme = next;
                SettingsService.SaveSettings();
                ApplyTheme(next);
            }),
            new("Switch Kubernetes Context (kubectx)", "\uE753", "Cloud", () => NavigateTo("Cloud")),
            new("Run CLI Health Checks", "\uE9D9", "Diagnostics", () => NavigateTo("Installed")),
            new("Fix PATH Duplicates & Dead Entries", "\uE90F", "Diagnostics", () => NavigateTo("Doctor")),
            new("New-PC Migration Wizard", "\uE8B7", "Profiles", () => NavigateTo("Profiles")),
            new("Scan Local Repo for DevOps Tools", "\uE721", "Workspace", () =>
            {
                if (ContentFrame.XamlRoot is not null)
                {
                    _ = DevOpsToolsInstaller.Controls.RepoScannerDialog
                        .ShowAsync(ContentFrame.XamlRoot, this)
                        .ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted);
                }
            }),
        };

        foreach (var tool in Tools)
        {
            if (match(tool.Name) || match(tool.Category) || match(tool.Id))
            {
                if (tool.HasUpdate)
                {
                    commands.Add(new PaletteCommand($"Update {tool.Name} to v{tool.Version}", "\uE895", "Update",
                        () => ToolActions.RunInBackground(tool, installAfter: true)));
                }
                else if (tool.Status != ToolStatus.Downloaded && tool.Status != ToolStatus.Downloading)
                {
                    commands.Add(new PaletteCommand($"Install {tool.Name}", "\uE896", "Install",
                        () => ToolActions.RunInBackground(tool, installAfter: true)));
                }
                else
                {
                    commands.Add(new PaletteCommand($"View {tool.Name} (Installed)", "\uE73E", "Installed",
                        () =>
                        {
                            NavigateTo("Catalog");
                            if (ContentFrame.Content is CatalogPage cp)
                            {
                                cp.OpenDetailPaneFor(tool);
                            }
                        }));
                }

                commands.Add(new PaletteCommand($"CLI Cheat-Sheet & Runner: {tool.Name}", "\uE756", "CLI",
                    () =>
                    {
                        if (ContentFrame.XamlRoot is not null)
                        {
                            _ = DevOpsToolsInstaller.Controls.CliCheatSheetDialog
                                .ShowAsync(ContentFrame.XamlRoot, tool)
                                .ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted);
                        }
                    }));
            }
        }

        return commands.Where(c => match(c.Title) || match(c.Category));
    }

    // ── First-run onboarding (TeachingTips, 3 steps max) ─────────────────

    private async System.Threading.Tasks.Task RunOnboardingIfFirstRunAsync()
    {
        if (!SettingsService.ShowOnboardingTips || SettingsService.OnboardingCompleted) return;
        if (ContentFrame.XamlRoot is null) return;

        await System.Threading.Tasks.Task.Delay(1200);

        if (!SettingsService.ShowOnboardingTips || SettingsService.OnboardingCompleted) return;

        var tip1 = new TeachingTip
        {
            Title = "Search anything, instantly",
            Content = "Use the search box up here — or press Ctrl+K anywhere — to jump to pages, install tools, and run actions.",
            Target = AppTitleBar,
            PreferredPlacement = TeachingTipPlacementMode.Bottom,
            CloseButtonContent = "Next",
            IsLightDismissEnabled = false
        };
        tip1.Closed += (s, e) => ShowOnboardingTip2();
        tip1.IsOpen = true;
    }

    private void ShowOnboardingTip2()
    {
        if (!SettingsService.ShowOnboardingTips) return;

        var tip2 = new TeachingTip
        {
            Title = "Track what's installed",
            Content = "The Installed page shows everything on your workstation, with update badges when new versions ship.",
            Target = InstalledNavItem,
            PreferredPlacement = TeachingTipPlacementMode.Right,
            CloseButtonContent = "Next",
            IsLightDismissEnabled = false
        };
        tip2.Closed += (s, e) => ShowOnboardingTip3();
        tip2.IsOpen = true;
    }

    private void ShowOnboardingTip3()
    {
        if (!SettingsService.ShowOnboardingTips) return;

        var tip3 = new TeachingTip
        {
            Title = "Made to stay out of your way",
            Content = "Closing the window keeps the app in your system tray. You can turn these tips off in Settings.",
            Target = NavView.FooterMenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == "Settings"),
            PreferredPlacement = TeachingTipPlacementMode.Left,
            CloseButtonContent = "Got it",
            IsLightDismissEnabled = false
        };
        tip3.Closed += (s, e) =>
        {
            SettingsService.OnboardingCompleted = true;
            SettingsService.SaveSettings();
        };
        tip3.IsOpen = true;
    }

    // ── Background tool-update scheduler ─────────────────────────────────

    private void SetupUpdateScheduler()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMinutes(30);
        timer.Tick += async (s, e) => await CheckToolUpdatesForBadgeAsync(toastOnNew: false);
        timer.Start();

        _ = RunInitialBadgeCheckAsync();
        _ = RunScheduledDoctorRecheckAsync();
        _ = RunDownloadCacheAutoCleanAsync();
    }

    /// <summary>
    /// Optional on-start workstation health re-check (Settings on the Doctor
    /// page). Runs quietly in the background and only raises a toast when the
    /// quick scan finds something worth acting on.
    /// </summary>
    private async Task RunScheduledDoctorRecheckAsync()
    {
        if (!SettingsService.DoctorRecheckOnStartup) return;

        try
        {
            // Let startup settle before competing for CPU/disk.
            await Task.Delay(TimeSpan.FromSeconds(12));

            var report = await DoctorService.RunQuickHealthAsync();
            var issues = report.WarningCount + report.FailedCount;
            if (issues == 0) return;

            ToastService.Show(
                "Workstation check found issues",
                $"{issues} item{(issues == 1 ? "" : "s")} need attention. Health score {report.HealthScore}/100 — open Doctor for details.",
                NoteKind.Warning);
        }
        catch
        {
            // Best effort: a failed re-check must never disrupt startup.
        }
    }

    private async Task RunInitialBadgeCheckAsync()
    {
        try
        {
            // Give startup a moment, then do the first scan for the nav badge.
            await Task.Delay(8000);
            await CheckToolUpdatesForBadgeAsync(toastOnNew: true);
        }
        catch
        {
            // Best effort.
        }
    }

    /// <summary>
    /// Optional on-start download-cache maintenance (Settings → Storage):
    /// deletes completed artifacts older than the configured number of days.
    /// Runs quietly in the background; in-flight transfers and installed
    /// tools are never touched.
    /// </summary>
    private async Task RunDownloadCacheAutoCleanAsync()
    {
        var days = SettingsService.AutoCleanDownloadsAfterDays;
        if (days <= 0) return;

        try
        {
            // Let startup settle so the cleanup never competes with the
            // catalog load or transfers that resume right away.
            await Task.Delay(TimeSpan.FromSeconds(20));

            var result = await Task.Run(() => StorageManagerService.RunStartupCleanup(days));
            if (result.FreedBytes > 0)
            {
                ToastService.Show(
                    "Download cache cleaned",
                    $"Removed {result.DeletedFiles} artifact(s) older than {days} day(s) — reclaimed {StorageManagerService.FormatBytes(result.FreedBytes)}.",
                    NoteKind.Success);
            }
        }
        catch
        {
            // Best effort: cleanup must never disrupt startup.
        }
    }

    private async Task CheckToolUpdatesForBadgeAsync(bool toastOnNew)
    {
        try
        {
            await EnsureCatalogLoadedAsync();

            var dlFolder = DownloadService.DefaultDownloadsFolder;
            // Snapshot the UI-bound collection on the UI thread first — a feed
            // sync can Clear()/Add() it while the background enumeration runs.
            var snapshot = Tools.ToList();
            var installed = await Task.Run(() =>
            {
                var list = new System.Collections.Generic.List<ToolDefinition>();
                foreach (var tool in snapshot)
                {
                    if (UninstallService.IsInstalled(tool, dlFolder) || tool.Status == ToolStatus.Downloaded)
                    {
                        list.Add(tool);
                    }
                }
                return list;
            });

            var updates = await new ToolUpdateService().CheckForUpdatesAsync(installed);
            var actionable = updates.Where(u => u.Tool.HasActionableUpdate).ToList();
            int count = actionable.Count;

            UpdateInstalledBadge(count);

            if (toastOnNew && count > 0 && count != _lastUpdateBadgeCount)
            {
                var names = string.Join(", ", actionable.Take(3).Select(u => u.Name)) +
                            (count > 3 ? $" and {count - 3} more" : "");
                ToastService.Show(
                    $"{count} tool update{(count == 1 ? "" : "s")} available",
                    names,
                    NoteKind.Update);
            }

            _lastUpdateBadgeCount = count;
        }
        catch
        {
            // Background check is best-effort.
        }
    }

    private void UpdateInstalledBadge(int count)
    {
        InstalledNavItem.InfoBadge = count > 0 ? new InfoBadge { Value = count } : null;
    }

    // ── Title-bar download pill ─────────────────────────────────────────
    //
    // A compact, always-visible indicator of in-flight downloads so the user
    // never has to navigate away from the page they are on to see progress.

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _downloadPillTimer;

    private void StartDownloadPillTimer()
    {
        _downloadPillTimer = DispatcherQueue.CreateTimer();
        _downloadPillTimer.Interval = TimeSpan.FromMilliseconds(500);
        _downloadPillTimer.Tick += (_, _) => UpdateDownloadPill();
        _downloadPillTimer.Start();
        UpdateDownloadPill();
    }

    private void UpdateDownloadPill()
    {
        ToolDefinition? active = null;
        int scheduled = 0;
        int activeCount = 0;
        foreach (var t in DownloadQueue)
        {
            switch (t.Status)
            {
                case ToolStatus.Downloading:
                    activeCount++;
                    active ??= t;
                    break;
                case ToolStatus.Scheduled:
                    scheduled++;
                    break;
            }
        }

        UpdateDownloadsBadge(activeCount + scheduled);

        if (active is null && scheduled == 0)
        {
            if (DownloadPillButton.Visibility != Visibility.Collapsed)
            {
                DownloadPillButton.Visibility = Visibility.Collapsed;
            }
            return;
        }

        if (active is not null)
        {
            DownloadPillRing.Visibility = Visibility.Visible;
            DownloadPillRing.Value = Math.Clamp(active.ProgressPercent, 0, 100);
            DownloadPillText.Text = activeCount > 1
                ? $"{activeCount} active · {active.Name} {active.ProgressPercent}% · {active.DownloadSpeed}"
                : $"{active.Name} {active.ProgressPercent}% · {active.DownloadSpeed}";
            ToolTipService.SetToolTip(DownloadPillButton, $"{active.Name}: {active.ProgressPercent}% — {active.DownloadEta}");
        }
        else
        {
            DownloadPillRing.Visibility = Visibility.Collapsed;
            DownloadPillText.Text = $"{scheduled} scheduled for off-peak";
        }

        DownloadPillButton.Visibility = Visibility.Visible;
    }

    private int _lastDownloadsBadgeCount = -1;

    /// <summary>
    /// Mirrors the number of active + scheduled transfers onto the Downloads
    /// sidebar entry. Only rebuilt when the count changes (the pill timer
    /// ticks every 500 ms).
    /// </summary>
    private void UpdateDownloadsBadge(int count)
    {
        if (count == _lastDownloadsBadgeCount) return;
        _lastDownloadsBadgeCount = count;
        DownloadsNavItem.InfoBadge = count > 0 ? new InfoBadge { Value = count } : null;
    }

    private void DownloadPill_Click(object sender, RoutedEventArgs e)
        => NavigateTo("Downloads");

    // ── Title-bar notification center ───────────────────────────────────

    private void NotificationBell_Click(object sender, RoutedEventArgs e)
    {
        RefreshNotificationList();
    }

    private void NotificationFlyout_Opened(object sender, object e)
    {
        RefreshNotificationList();
        NotificationCenterService.MarkAllRead();
    }

    private void NotificationClear_Click(object sender, RoutedEventArgs e)
    {
        NotificationCenterService.Clear();
        RefreshNotificationList();
    }

    private void RefreshNotificationList()
    {
        var snapshot = NotificationCenterService.Snapshot;
        NotificationList.ItemsSource = snapshot;
        NotificationEmptyText.Visibility = snapshot.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationClearButton.IsEnabled = snapshot.Count > 0;
    }

    private void UpdateNotificationBadge()
    {
        int unread = NotificationCenterService.UnreadCount;
        NotificationUnreadBadge.Value = Math.Min(unread, 99);
        NotificationUnreadBadge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Inserts an in-app Acrylic SystemBackdropElement (Windows App SDK 2.x)
    /// behind the NavigationView pane content, giving the sidebar its own
    /// surface distinct from the window's Mica Alt backdrop. Skipped when
    /// Windows transparency effects are disabled or high contrast is on —
    /// the pane then shows the window's (auto-fallback) Mica surface.
    /// </summary>
    /// <summary>
    /// Gives the NavigationView pane its own in-app surface (Windows App SDK
    /// 2.x <see cref="Microsoft.UI.Xaml.Controls.SystemBackdropElement"/>) using
    /// the selected window material, so the sidebar and title bar read as one
    /// continuous chrome surface. The element is removed entirely for
    /// <see cref="WindowMaterial.None"/> — and for transparency-off /
    /// high-contrast, where the helper resolves the material to None — leaving
    /// the opaque pane background in place.
    /// </summary>
    private void RefreshPaneSurface(WindowMaterial material)
    {
        var paneGrid = FindDescendantGridByName(NavView, "PaneContentGrid");
        if (paneGrid is null) return;

        var existing = paneGrid.Children.Count > 0
            ? paneGrid.Children[0] as Microsoft.UI.Xaml.Controls.SystemBackdropElement
            : null;

        var backdrop = Helpers.SystemBackdropHelper.CreateSidebarBackdrop(material);
        if (backdrop is null)
        {
            if (existing is not null) paneGrid.Children.Remove(existing);
            return;
        }

        if (existing is null)
        {
            paneGrid.Children.Insert(0, new Microsoft.UI.Xaml.Controls.SystemBackdropElement
            {
                SystemBackdrop = backdrop,
                IsHitTestVisible = false
            });
        }
        else
        {
            existing.SystemBackdrop = backdrop;
        }
    }

    private static Grid? FindDescendantGridByName(DependencyObject parent, string name)
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is Grid grid && grid.Name == name) return grid;
            var result = FindDescendantGridByName(child, name);
            if (result is not null) return result;
        }
        return null;
    }

    private static void RemoveTogglePaneButtonFocusVisual(DependencyObject parent)
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is Button btn && (btn.Name == "TogglePaneButton" || btn.Name == "PaneToggleButton"))
            {
                btn.IsTabStop = false;
                btn.FocusVisualPrimaryThickness = new Thickness(0);
                btn.FocusVisualSecondaryThickness = new Thickness(0);
                btn.FocusVisualPrimaryBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
                btn.FocusVisualSecondaryBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            }
            else
            {
                RemoveTogglePaneButtonFocusVisual(child);
            }
        }
    }
}
