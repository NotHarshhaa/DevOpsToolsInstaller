using System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;

namespace DevOpsToolsInstaller;

/// <summary>
/// Borderless always-on-top window that shows a WinUI-styled MenuFlyout at
/// the tray icon's cursor position (the tray icon itself is a native
/// Shell_NotifyIcon; this gives it a Fluent context menu with proper
/// keyboard and Narrator support).
/// </summary>
public sealed partial class TrayMenuWindow : Window
{
    private readonly Action _open;
    private readonly Action _catalog;
    private readonly Action _checkUpdates;
    private readonly Action _exit;
    private readonly MenuFlyout _menu;

    public TrayMenuWindow(Action open, Action catalog, Action checkUpdates, Action exit)
    {
        _open = open;
        _catalog = catalog;
        _checkUpdates = checkUpdates;
        _exit = exit;

        InitializeComponent();

        Title = "DevOps Tools Installer";
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _menu = BuildMenu();
        MenuHost.ContextFlyout = _menu;
        _menu.Closed += (s, e) => HideWindow();
    }

    private MenuFlyout BuildMenu()
    {
        var menu = new MenuFlyout();

        var open = new MenuFlyoutItem { Text = "Open", Icon = new FontIcon { Glyph = "\uE8A7" } };
        open.Click += (s, e) => { HideWindow(); _open(); };
        menu.Items.Add(open);

        var catalog = new MenuFlyoutItem { Text = "Open Tool Catalog", Icon = new FontIcon { Glyph = "\uE8F1" } };
        catalog.Click += (s, e) => { HideWindow(); _catalog(); };
        menu.Items.Add(catalog);

        var updates = new MenuFlyoutItem { Text = "Check for tool updates", Icon = new FontIcon { Glyph = "\uE895" } };
        updates.Click += (s, e) => { HideWindow(); _checkUpdates(); };
        menu.Items.Add(updates);

        menu.Items.Add(new MenuFlyoutSeparator());

        var exit = new MenuFlyoutItem { Text = "Exit", Icon = new FontIcon { Glyph = "\uE711" } };
        exit.Click += (s, e) => { HideWindow(); _exit(); };
        menu.Items.Add(exit);

        return menu;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    /// <summary>Positions the window under the cursor and opens the flyout.</summary>
    public void ShowAt(Services.TrayIconService.POINT cursor)
    {
        // Use the monitor the icon was clicked on; move there first so the window
        // reports that monitor's DPI.
        var workArea = DisplayArea.GetFromPoint(
            new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Move(new PointInt32(workArea.X + 8, workArea.Y + 8));

        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        int width = (int)(240 * scale), height = (int)(190 * scale);
        AppWindow.Resize(new SizeInt32(width, height));

        var x = Math.Min(cursor.X, workArea.X + workArea.Width - width - 8);
        var y = Math.Min(cursor.Y - height - 8, workArea.Y + workArea.Height - height - 8);
        AppWindow.Move(new PointInt32(Math.Max(workArea.X + 8, x), Math.Max(workArea.Y + 8, y)));

        Activate();

        // A flyout needs a live XamlRoot. On the first right-click the content has
        // not loaded yet, and opening it then takes the whole app down.
        if (MenuHost.IsLoaded)
        {
            OpenMenu();
        }
        else
        {
            MenuHost.Loaded -= MenuHost_Loaded;
            MenuHost.Loaded += MenuHost_Loaded;
        }
    }

    private void MenuHost_Loaded(object sender, RoutedEventArgs e)
    {
        MenuHost.Loaded -= MenuHost_Loaded;
        OpenMenu();
    }

    private void OpenMenu()
    {
        try
        {
            _menu.ShowAt(MenuHost, new FlyoutShowOptions
            {
                Placement = FlyoutPlacementMode.TopEdgeAlignedLeft
            });
        }
        catch (Exception ex)
        {
            Services.ActivityLogService.Error("Tray", $"Could not open the tray menu: {ex}");
            HideWindow();
        }
    }

    /// <summary>Hides the flyout host window (reused on next right-click).</summary>
    public void HideWindow() => AppWindow.Hide();

    public void CloseWindow() => Close();
}
