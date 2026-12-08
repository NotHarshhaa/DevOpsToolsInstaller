using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DevOpsToolsInstaller.Services;
using DevOpsToolsInstaller.Views;

namespace DevOpsToolsInstaller;

/// <summary>
/// Guided beginner tour: a single TeachingTip that walks a new user through
/// every major area of the app, one control at a time. Each step can open a
/// different page; the tip then anchors to a named control on that page (or
/// on the window chrome) and offers Back / "N of M" / Next / Skip.
///
/// Targets are looked up by x:Name at show time, so a step whose control is
/// not currently visible (an empty list, a collapsed panel, a narrow window)
/// degrades to a centred tip instead of breaking the tour.
/// </summary>
public sealed partial class MainWindow
{
    /// <param name="PageTag">Sidebar tag of the page to show (see <see cref="PageTypeForTag"/>).</param>
    /// <param name="Target">
    /// x:Name of the control to point at. Prefer a control whose bounds are
    /// on screen (a scroll viewport rather than the wide panel inside it, the
    /// title bar rather than the search box in its drag region), otherwise
    /// the tip cannot be anchored and lands in a corner.
    /// x:Name of the control to point at — looked up on the page first, then
    /// on the window. "nav:Tag" points at a sidebar entry. Null = centred tip.
    /// </param>
    private sealed record TourStep(
        string PageTag,
        string? Target,
        string Title,
        string Body,
        TeachingTipPlacementMode Placement = TeachingTipPlacementMode.Auto);

    private static readonly TourStep[] TourSteps =
    {
        new("Home", null,
            "Welcome to DevOps Tools Installer 👋",
            "This quick tour shows you where everything lives. It takes about a minute — use Next and Back to move around, or Skip to leave at any time. You can replay it later from Settings or the command palette (Ctrl+K)."),
        new("Home", "AppTitleBar",
            "Search anything",
            "Type a tool name (e.g. kubectl, terraform) to jump straight to it. Press Ctrl+K anywhere for the command palette: pages, actions and tools in one list.",
            TeachingTipPlacementMode.Bottom),
        new("Home", "HeroBrowseCatalogButton",
            "Quick actions",
            "The Home dashboard is your starting point: browse the catalog, build a stack, bootstrap from a project manifest, or scan a repository for the tools it needs.",
            TeachingTipPlacementMode.Bottom),
        new("Catalog", "SearchBox",
            "Tool Catalog",
            "Every tool comes straight from its official vendor. Search here to filter the 90+ tools instantly.",
            TeachingTipPlacementMode.Bottom),
        new("Catalog", "ChipsScrollViewer",
            "Filter by category",
            "Narrow the list to Cloud, Containers, Kubernetes, IaC, Security, Databases, Terminals and more.",
            TeachingTipPlacementMode.Bottom),
        new("Catalog", "ToolsCommandBar",
            "Sort, filter and select",
            "Sort by name or size, show only installed / not-installed tools, load presets, or select everything visible. Tick tools on their cards, then download them together from the selection bar that appears at the bottom.",
            TeachingTipPlacementMode.Bottom),
        new("Catalog", "ToolsScrollViewer",
            "Tool cards",
            "Tick a card to add it to your selection. Click the card itself to open its details: description, versions, checksums and the exact download URL.",
            TeachingTipPlacementMode.Top),
        new("Stacks", "ViewModeSegmented",
            "Stacks",
            "Stacks are ready-made bundles — Kubernetes, DevSecOps, Cloud, IaC, Observability and more. Switch to the builder to compose, save and export your own.",
            TeachingTipPlacementMode.Bottom),
        new("Stacks", "StacksGridView",
            "Install a whole stack",
            "Open a stack to review its tools, then install them all in one go — or export the stack as an offline bundle for air-gapped machines.",
            TeachingTipPlacementMode.Top),
        new("Downloads", "StatusSegmented",
            "Downloads",
            "Follow every transfer live: speed, ETA and verification. Interrupted downloads resume where they stopped, and each file is checked against its SHA-256 and digital signature.",
            TeachingTipPlacementMode.Bottom),
        new("Downloads", "nav:Downloads",
            "Install what's ready",
            "When downloads finish, an \"Install all ready\" button appears on this page. Vendor installers open their own setup wizards — nothing is ever installed silently. The badge here counts active downloads.",
            TeachingTipPlacementMode.Right),
        new("Installed", "FilterSegmented",
            "Installed tools",
            "See everything detected on this PC, with versions and health. Filter to tools that have updates waiting.",
            TeachingTipPlacementMode.Bottom),
        new("Installed", "UpdateAllButton",
            "Update everything",
            "Update all outdated tools at once. The sidebar badge on Installed tells you when new versions are available.",
            TeachingTipPlacementMode.Bottom),
        new("Doctor", "RerunButton",
            "Workstation Doctor",
            "Diagnoses your setup: duplicate or broken PATH entries, conflicting CLI versions, missing prerequisites and outdated tools.",
            TeachingTipPlacementMode.Bottom),
        new("Doctor", "FixAllSafeButton",
            "One-click fixes",
            "Apply every safe fix after confirming. Changes can be undone, and you can copy a report to share with your team.",
            TeachingTipPlacementMode.Bottom),
        new("Cloud", "AwsLoginButton",
            "Cloud & Contexts",
            "Check your AWS, Azure and Google Cloud sign-in state, log in with one click, and switch the active Kubernetes context.",
            TeachingTipPlacementMode.Bottom),
        new("Profiles", "SectionSegmented",
            "Profiles & History",
            "Save your toolset as a profile, take snapshots you can restore, review install history, and migrate everything to a new PC.",
            TeachingTipPlacementMode.Bottom),
        new("Environment", "nav:Environment",
            "Environment & Setup",
            "Set up the rest of your workstation: WSL, PATH and environment variables, Git identity and SSH keys, Windows Terminal and PowerShell.",
            TeachingTipPlacementMode.Right),
        new("Settings", "SignaturePolicyCard",
            "Security & preferences",
            "Choose what happens with unsigned installers, set a proxy or bandwidth limit, schedule downloads, and change the theme.",
            TeachingTipPlacementMode.Bottom),
        new("Settings", null,
            "You're all set 🚀",
            "Every action is logged locally — open the live log with the Logs button in the title bar (or Ctrl+`), and check the bell for finished installs and updates. Replay this tour anytime from Settings or Ctrl+K.",
            TeachingTipPlacementMode.Center),
    };

    private TeachingTip? _tourTip;
    private TextBlock? _tourBody;
    private TextBlock? _tourCounter;
    private HyperlinkButton? _tourBack;
    private Button? _tourNext;
    private int _tourIndex = -1;
    private int _tourShowVersion;
    private bool _tourRepositioning;

    /// <summary>True while the guided tour is on screen.</summary>
    public bool IsTourRunning => _tourIndex >= 0;

    /// <summary>Starts (or restarts) the guided tour from the first step.</summary>
    public void StartGuidedTour()
    {
        EnsureTourTip();
        _tourIndex = 0;
        _ = ShowTourStepAsync();
    }

    private void EnsureTourTip()
    {
        if (_tourTip is not null) return;

        _tourBody = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 300,
            Margin = new Thickness(0, 2, 0, 12),
        };

        _tourBack = new HyperlinkButton { Content = "Back", Padding = new Thickness(0, 4, 4, 4) };
        _tourBack.Click += (_, _) => MoveTour(-1);

        _tourCounter = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };

        var navRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        navRow.Children.Add(_tourBack);
        navRow.Children.Add(_tourCounter);

        _tourNext = new Button
        {
            Content = "Next",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        _tourNext.Click += (_, _) => MoveTour(+1);

        var skip = new Button { Content = "Skip", HorizontalAlignment = HorizontalAlignment.Stretch };
        skip.Click += (_, _) => EndTour(completed: false);

        var buttons = new Grid { ColumnSpacing = 8 };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(skip, 1);
        buttons.Children.Add(_tourNext);
        buttons.Children.Add(skip);

        var content = new StackPanel();
        content.Children.Add(_tourBody);
        content.Children.Add(navRow);
        content.Children.Add(buttons);

        _tourTip = new TeachingTip
        {
            Content = content,
            IsLightDismissEnabled = false,
            ShouldConstrainToRootBounds = true,
        };
        AutomationPropertiesHelper(_tourTip);

        // The header close (X) and Esc end the tour; programmatic closes are
        // only us re-anchoring the tip between steps.
        _tourTip.Closed += (_, e) =>
        {
            if (_tourRepositioning || e.Reason == TeachingTipCloseReason.Programmatic) return;
            EndTour(completed: false);
        };

        RootGrid.Children.Add(_tourTip);
    }

    private static void AutomationPropertiesHelper(TeachingTip tip) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tip, "Guided tour");

    private void MoveTour(int delta)
    {
        if (_tourIndex < 0) return;
        var next = _tourIndex + delta;
        if (next >= TourSteps.Length)
        {
            EndTour(completed: true);
            return;
        }
        _tourIndex = Math.Max(0, next);
        _ = ShowTourStepAsync();
    }

    private async Task ShowTourStepAsync()
    {
        if (_tourTip is null || _tourIndex < 0) return;

        // A newer click supersedes a step that is still waiting for its page.
        var version = ++_tourShowVersion;
        var step = TourSteps[_tourIndex];

        try
        {
            await EnsureTourPageAsync(step.PageTag);
            if (version != _tourShowVersion || _tourIndex < 0) return;

            var target = FindTourTarget(step.Target);
            if (target is not null)
            {
                target.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.3 });
                await Task.Delay(120);
                if (version != _tourShowVersion || _tourIndex < 0) return;
            }

            _tourRepositioning = true;
            _tourTip.IsOpen = false;

            _tourTip.Title = step.Title;
            _tourBody!.Text = step.Body;
            _tourCounter!.Text = $"{_tourIndex + 1} of {TourSteps.Length}";
            _tourBack!.Visibility = _tourIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
            _tourNext!.Content = _tourIndex == 0
                ? "Start"
                : _tourIndex == TourSteps.Length - 1 ? "Finish" : "Next";
            _tourTip.Target = target;
            _tourTip.PreferredPlacement = target is null ? TeachingTipPlacementMode.Center : step.Placement;

            _tourTip.IsOpen = true;
        }
        catch (Exception ex)
        {
            ActivityLogService.Warn("Tour", $"Tour step '{step.Title}' could not be shown: {ex.Message}");
        }
        finally
        {
            _tourRepositioning = false;
        }

        _tourNext?.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// Navigates to the step's page (if not already there) and waits until it
    /// is loaded and laid out, so its controls can be targeted.
    /// </summary>
    private async Task EnsureTourPageAsync(string pageTag)
    {
        var pageType = PageTypeForTag(pageTag);
        if (ContentFrame.Content?.GetType() != pageType)
        {
            NavigateTo(pageTag);
        }

        // Pages load their data asynchronously; give them up to ~3 s.
        for (int i = 0; i < 60; i++)
        {
            if (ContentFrame.Content is FrameworkElement page && page.GetType() == pageType && page.IsLoaded)
            {
                break;
            }
            await Task.Delay(50);
        }

        // Let entrance transitions and first layout pass settle.
        await Task.Delay(350);
    }

    private FrameworkElement? FindTourTarget(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;

        FrameworkElement? element;
        if (name.StartsWith("nav:", StringComparison.Ordinal))
        {
            var tag = name[4..];
            element = NavView.MenuItems.OfType<NavigationViewItem>()
                .Concat(NavView.FooterMenuItems.OfType<NavigationViewItem>())
                .FirstOrDefault(i => i.Tag as string == tag);
        }
        else
        {
            element = (ContentFrame.Content as FrameworkElement)?.FindName(name) as FrameworkElement
                      ?? RootGrid.FindName(name) as FrameworkElement;
        }

        return IsTourTargetUsable(element) ? element : null;
    }

    /// <summary>Only anchor to controls that are actually on screen.</summary>
    private static bool IsTourTargetUsable(FrameworkElement? element)
    {
        if (element is null || !element.IsLoaded || element.ActualWidth < 1 || element.ActualHeight < 1)
        {
            return false;
        }

        for (DependencyObject? node = element; node is not null;
             node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
        }
        return true;
    }

    private void EndTour(bool completed)
    {
        if (_tourIndex < 0) return;
        _tourIndex = -1;
        _tourShowVersion++;

        if (_tourTip is not null)
        {
            _tourRepositioning = true;
            _tourTip.IsOpen = false;
            _tourRepositioning = false;
        }

        // Finished or skipped, the user has seen the offer: don't auto-start
        // it again. It stays available from Home, Settings and Ctrl+K.
        SettingsService.OnboardingCompleted = true;
        SettingsService.SaveSettings();

        ActivityLogService.Info("Tour", completed ? "Guided tour completed" : "Guided tour skipped");

        if (completed)
        {
            NavigateTo("Home");
        }

        if (ContentFrame.Content is HomePage home)
        {
            home.ViewModel.CheckTourEligibility();
        }
    }
}
