using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using DevOpsToolsInstaller.Helpers;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller.Views;

/// <summary>
/// A category of tools shown under a single header in the catalog.
/// </summary>
public sealed class ToolCategoryGroup : List<ToolDefinition>
{
    public ToolCategoryGroup(string key, IEnumerable<ToolDefinition> items) : base(items)
        => Key = key;

    public string Key { get; }
}

public sealed partial class CatalogPage : Page, IRefreshablePage
{
    /// <summary>Pixels moved by one click of the category scroll buttons.</summary>
    private const double ChipScrollStep = 220;

    /// <summary>Skeleton cards drawn while the catalog loads.</summary>
    private const int ShimmerCardCount = 6;

    /// <summary>Marker set on a card template's root border so a click on any
    /// child can walk back up to the card itself.</summary>
    private const string CardRootTag = "tool-card";

    /// <summary>
    /// The category chips, in display order: (button label, catalog category).
    /// The tag must be the exact category string the catalog uses — the display
    /// label is the friendlier short form shown on the chip.
    /// </summary>
    private static readonly (string Label, string Tag)[] CategoryDefinitions =
    {
        ("All Tools", "All"),
        ("Favorites", "Favorites"),
        ("Cloud CLIs", "Cloud CLIs"),
        ("Containerization", "Containerization"),
        ("Kubernetes", "Kubernetes"),
        ("Infrastructure as Code", "Infrastructure as Code"),
        ("CI/CD & Version Control", "CI/CD and Version Control"),
        ("Monitoring & Observability", "Monitoring and Observability"),
        ("Security", "Security"),
        ("Networking", "Networking"),
        ("Policy & Compliance", "Policy & Compliance"),
        ("Database & Data", "Database & Data"),
        ("Languages & Runtimes", "Languages & Runtimes"),
        ("Editors & Terminals", "Editors and Terminals"),
        ("Utilities", "Utilities"),
    };

    private readonly ObservableCollection<ToolDefinition> _filteredTools = new();
    private readonly List<Button> _categoryChipButtons = new();
    private readonly HashSet<ToolDefinition> _hookedTools = new();

    private bool _busy;
    private int _activeSingleDownloads;
    private bool _hooked;
    private CancellationTokenSource? _downloadCts;
    private string _selectedCategory = "All";
    private string _categorySignature = string.Empty;
    private string _sortMode = "category"; // az, za, category, kind, downloaded, favorites
    private string _statusFilter = "all";  // all, not_installed, installed, updates, favorites
    private string _density = "cards";     // cards, list
    private string? _appliedDensity;
    private bool _reloading;
    private ToolBundle? _activeBundle;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _searchDebounceTimer;

    // Detail pane state
    private ToolDefinition? _detailTool;
    private int _detailLoadToken;
    private int _connectedAnimationKey;
    private bool _suppressVersionChange;

    public CatalogPage()
    {
        InitializeComponent();

        Header.BadgeText = "All tools";

        ToolsRepeater.ItemTemplate = (DataTemplate)Resources["CatalogCardTemplate"];
        ToolsRepeater.ItemsSource = _filteredTools;
        ShimmerRepeater.ItemsSource = Enumerable.Range(0, ShimmerCardCount).ToArray();

        BuildCategoryChips();

        Loaded += CatalogPage_Loaded;
        Unloaded += CatalogPage_Unloaded;
    }

    private async void CatalogPage_Loaded(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        HookCatalog(mw);

        if (mw.Tools.Count == 0)
        {
            // Shimmer placeholders while the catalog loads; suppressed under
            // the Windows "reduce animations" setting (falls back to the ring).
            var showShimmer = AnimationSettingsHelper.AnimationsEnabled;
            ShowShimmer(showShimmer);
            SetBusy(true, "Loading catalog...");
            try
            {
                await mw.EnsureCatalogLoadedAsync();
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Failed to load catalog: {ex.Message}";
            }
            finally
            {
                ShowShimmer(false);
                SetBusy(false);
                HookCatalog(mw);
            }
        }

        EnsureCategoryChipsUpToDate();

        if (!string.IsNullOrWhiteSpace(mw.PendingCatalogSearchQuery))
        {
            var query = mw.PendingCatalogSearchQuery;
            mw.PendingCatalogSearchQuery = null;

            // The page is cached: a leftover category, status or stack filter would
            // hide the very tool the user just searched for.
            ResetFilters();
            SearchBox.Text = query;
        }

        ApplyFilter();
        ApplyDensity();
        PopulatePresetsMenu();

        if (!string.IsNullOrWhiteSpace(mw.PendingBundleSelectionId))
        {
            var bundleId = mw.PendingBundleSelectionId;
            mw.PendingBundleSelectionId = null;
            var targetBundle = mw.Bundles.FirstOrDefault(b => string.Equals(b.Id, bundleId, StringComparison.OrdinalIgnoreCase));
            if (targetBundle != null)
            {
                ResetFilters(keepStackBar: true);
                ApplyBundleSelection(targetBundle);
            }
            else
            {
                StatusText.Text = $"{mw.Tools.Count} tools available";
            }
        }
        else
        {
            StatusText.Text = $"{mw.Tools.Count} tools available";
        }

        // Background check for installed tools so "Installed" badges appear accurately
        var toolsSnapshot = mw.Tools.ToList();
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var dlFolder = DownloadService.DefaultDownloadsFolder;
                foreach (var tool in toolsSnapshot)
                {
                    if (!tool.IsInstalled && UninstallService.IsInstalled(tool, dlFolder))
                    {
                        _ = DispatcherQueue.TryEnqueue(() => tool.IsInstalled = true);
                    }
                }
            }
            catch { }
        });

        UpdateScrollButtons();
        UpdateSelectionBar();
    }

    private void CatalogPage_Unloaded(object sender, RoutedEventArgs e)
    {
        // The page is cached by the Frame, so unhook the long-lived catalog
        // subscriptions here to avoid leaking handlers across navigations.
        _searchDebounceTimer?.Stop();

        var mw = App.MainWindowInstance;
        if (mw is not null)
        {
            mw.Tools.CollectionChanged -= Tools_CollectionChanged;
        }

        foreach (var tool in _hookedTools)
        {
            tool.PropertyChanged -= Tool_PropertyChanged;
        }

        _hookedTools.Clear();
        _hooked = false;

        CloseDetailPane();
    }

    // ── Selection model plumbing ─────────────────────────────────────────

    /// <summary>
    /// Subscribes to the catalog so the selection bar and the open detail pane
    /// stay in sync when any tool's state changes.
    /// </summary>
    private void HookCatalog(MainWindow mw)
    {
        if (!_hooked)
        {
            mw.Tools.CollectionChanged += Tools_CollectionChanged;
            _hooked = true;
        }

        foreach (var tool in mw.Tools)
        {
            if (_hookedTools.Add(tool))
            {
                tool.PropertyChanged += Tool_PropertyChanged;
            }
        }
    }

    private void Tools_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // A Reset (catalog reload) carries no OldItems, so unhook everything and
        // re-subscribe to whatever the collection now holds.
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var hooked in _hookedTools)
            {
                hooked.PropertyChanged -= Tool_PropertyChanged;
            }
            _hookedTools.Clear();

            if (sender is ObservableCollection<ToolDefinition> tools)
            {
                foreach (var tool in tools)
                {
                    if (_hookedTools.Add(tool))
                    {
                        tool.PropertyChanged += Tool_PropertyChanged;
                    }
                }
            }

            UpdateSelectionBar();
            return;
        }

        if (e.NewItems is not null)
        {
            foreach (ToolDefinition tool in e.NewItems)
            {
                if (_hookedTools.Add(tool))
                {
                    tool.PropertyChanged += Tool_PropertyChanged;
                }
            }
        }

        if (e.OldItems is not null)
        {
            foreach (ToolDefinition tool in e.OldItems)
            {
                if (_hookedTools.Remove(tool))
                {
                    tool.PropertyChanged -= Tool_PropertyChanged;
                }
            }
        }
    }

    private void Tool_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ToolDefinition tool) return;

        if (e.PropertyName is nameof(ToolDefinition.IsSelected))
        {
            UpdateSelectionBar();
            return;
        }

        if (ReferenceEquals(tool, _detailTool) &&
            e.PropertyName is nameof(ToolDefinition.IsInstalled)
                or nameof(ToolDefinition.Status)
                or nameof(ToolDefinition.DetectedVersion)
                or nameof(ToolDefinition.DownloadUrl)
                or nameof(ToolDefinition.FileName)
                or nameof(ToolDefinition.Sha256)
                or nameof(ToolDefinition.IsFavorite)
                or nameof(ToolDefinition.SelectedVersion))
        {
            RefreshDetailPane();
        }
    }

    private void UpdateSelectionBar()
    {
        if (SelectionBar is null) return;

        var mw = App.MainWindowInstance;
        var selected = mw?.Tools.Where(t => t.IsSelected).ToList() ?? new List<ToolDefinition>();

        if (selected.Count == 0)
        {
            SelectionBar.Visibility = Visibility.Collapsed;
            ToolsScrollViewer.Padding = new Thickness(0, 6, 32, 8);
            return;
        }

        var downloadable = DownloadableSelection(selected).Count;

        SelectionCountText.Text = selected.Count == 1
            ? "1 selected"
            : $"{selected.Count} selected";
        SelectionDownloadButton.IsEnabled = !_busy && downloadable > 0;
        SelectionDownloadButton.Opacity = downloadable > 0 ? 1 : 0.5;
        ToolTipService.SetToolTip(SelectionDownloadButton, downloadable > 0
            ? $"Download {downloadable} selected tool{(downloadable == 1 ? "" : "s")}. Install them from the Downloads page."
            : "Every selected tool is already downloaded and up to date");

        SelectionBar.Visibility = Visibility.Visible;

        // Reserve room at the bottom of the grid so the floating bar never hides
        // the last row of cards.
        ToolsScrollViewer.Padding = new Thickness(0, 6, 32, 88);
    }

    /// <summary>
    /// The tools in a selection that a batch download would actually act on:
    /// not on this machine yet, or installed but with a newer release available.
    /// The selection bar's count and the download itself share this predicate so
    /// the number always matches what happens.
    /// </summary>
    private static List<ToolDefinition> DownloadableSelection(IEnumerable<ToolDefinition> tools) =>
        tools
            .Where(t => t.Status != ToolStatus.Downloading &&
                        (!t.IsDownloadedOrInstalled || t.HasUpdate))
            .ToList();

    private void SelectionClear_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        foreach (var tool in mw.Tools) tool.IsSelected = false;
        UpdateSelectionBar();
    }

    private void SelectionCopyMarkdown_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var selected = mw.Tools.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0)
        {
            StatusText.Text = "Select at least one tool before copying a Markdown table.";
            return;
        }

        CopyToClipboard(Helpers.MarkdownExport.ToolsTable(selected, "DevOps Toolset"));
        StatusText.Text = $"Copied {DevOpsToolsInstaller.Helpers.Plural.Count(selected.Count, "tool")} as a Markdown table to the clipboard.";
    }

    private async void SelectionSaveProfile_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var selected = mw.Tools.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0)
        {
            StatusText.Text = "Select at least one tool before saving a profile.";
            return;
        }

        var nameBox = new TextBox
        {
            Header = "Profile name",
            PlaceholderText = "e.g. Frontend workstation",
            Text = $"{Environment.MachineName} selection"
        };
        var descriptionBox = new TextBox
        {
            Header = "Description (optional)",
            PlaceholderText = "What is this profile for?"
        };

        var panel = new StackPanel { Spacing = 10, MaxWidth = 400 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Save the {DevOpsToolsInstaller.Helpers.Plural.Count(selected.Count, "selected tool")} as a named workstation profile you can reapply on any machine.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
        });
        panel.Children.Add(nameBox);
        panel.Children.Add(descriptionBox);

        var dialog = new ContentDialog
        {
            Title = "Save selection as profile",
            Content = panel,
            PrimaryButtonText = "Save profile",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowThemedAsync() != ContentDialogResult.Primary) return;

        if (string.IsNullOrWhiteSpace(nameBox.Text))
        {
            StatusText.Text = "A profile name is required.";
            return;
        }

        var profile = ProfileStoreService.CreateFromSelection(
            nameBox.Text, descriptionBox.Text, selected.Select(t => t.Id));

        StatusText.Text = $"Saved profile '{profile.Name}' with {DevOpsToolsInstaller.Helpers.Plural.Count(profile.ToolCount, "tool")}.";
        ToastService.Show("Profile saved",
            $"{profile.Name} — {DevOpsToolsInstaller.Helpers.Plural.Count(profile.ToolCount, "tool")}. Manage it on the Profiles page.");
    }

    // ── Category chips ───────────────────────────────────────────────────

    private void EnsureCategoryChipsUpToDate()
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var sig = string.Join("|", mw.Tools
            .Select(t => t.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase));

        if (string.Equals(sig, _categorySignature, StringComparison.Ordinal)) return;
        _categorySignature = sig;
        BuildCategoryChips();
    }

    private void BuildCategoryChips()
    {
        CategoryChipPanel.Children.Clear();
        _categoryChipButtons.Clear();

        var knownTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (label, tag) in CategoryDefinitions)
        {
            knownTags.Add(tag);
            var chip = new Button
            {
                Content = label,
                Tag = tag,
                VerticalAlignment = VerticalAlignment.Center
            };
            chip.Click += CategoryChip_Click;
            AutomationProperties.SetName(chip, $"{label} category filter");

            CategoryChipPanel.Children.Add(chip);
            _categoryChipButtons.Add(chip);
        }

        // Dynamically add any additional custom/private feed categories
        var mw = App.MainWindowInstance;
        if (mw != null && mw.Tools.Count > 0)
        {
            var extraCategories = mw.Tools
                .Select(t => t.Category)
                .Where(c => !string.IsNullOrWhiteSpace(c) && !knownTags.Contains(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase);

            foreach (var extraCat in extraCategories)
            {
                knownTags.Add(extraCat);
                var chip = new Button
                {
                    Content = extraCat,
                    Tag = extraCat,
                    VerticalAlignment = VerticalAlignment.Center
                };
                chip.Click += CategoryChip_Click;
                AutomationProperties.SetName(chip, $"{extraCat} category filter");

                CategoryChipPanel.Children.Add(chip);
                _categoryChipButtons.Add(chip);
            }
        }

        UpdateChipSelection();
    }

    private void UpdateChipSelection()
    {
        var selected = Resources["CatalogChipSelectedStyle"] as Style;
        var normal = Resources["CatalogChipStyle"] as Style;

        foreach (var chip in _categoryChipButtons)
        {
            var isSelected = chip.Tag is string tag &&
                             string.Equals(tag, _selectedCategory, StringComparison.OrdinalIgnoreCase);
            chip.Style = isSelected ? selected : normal;
        }
    }

    private void CategoryChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } chip) return;

        _selectedCategory = tag;
        UpdateChipSelection();
        ApplyFilter();
        chip.StartBringIntoView();

        // Re-evaluate the fade now that the row may have scrolled.
        DispatcherQueue.TryEnqueue(UpdateScrollButtons);
    }

    private void ScrollLeft_Click(object sender, RoutedEventArgs e)
    {
        var target = Math.Max(0, ChipsScrollViewer.HorizontalOffset - ChipScrollStep);
        ChipsScrollViewer.ChangeView(target, null, null, false);
    }

    private void ScrollRight_Click(object sender, RoutedEventArgs e)
    {
        var target = Math.Min(ChipsScrollViewer.ScrollableWidth, ChipsScrollViewer.HorizontalOffset + ChipScrollStep);
        ChipsScrollViewer.ChangeView(target, null, null, false);
    }

    private void ChipsScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs? e)
        => UpdateScrollButtons();

    private void ChipsScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateScrollButtons();

    private void UpdateScrollButtons()
    {
        if (ChipsScrollViewer is null || ScrollLeftButton is null || ScrollRightButton is null) return;

        ScrollLeftButton.Visibility = ChipsScrollViewer.HorizontalOffset > 5
            ? Visibility.Visible
            : Visibility.Collapsed;

        ScrollRightButton.Visibility = ChipsScrollViewer.HorizontalOffset < (ChipsScrollViewer.ScrollableWidth - 5)
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApplyChipEdgeFade();
    }

    /// <summary>
    /// Shows a soft gradient over whichever edge of the category row has more
    /// chips hidden beyond it, so the row reads as scrollable rather than
    /// clipped. The overlays are plain rectangles filled with a theme-aware
    /// gradient; when the row fits, both are hidden so no chip is ever dimmed.
    /// </summary>
    private void ApplyChipEdgeFade()
    {
        if (ChipsScrollViewer is null || ChipFadeLeft is null || ChipFadeRight is null) return;

        var width = ChipsScrollViewer.ActualWidth;
        if (width <= 0 || double.IsNaN(width))
        {
            ChipFadeLeft.Visibility = Visibility.Collapsed;
            ChipFadeRight.Visibility = Visibility.Collapsed;
            return;
        }

        ChipFadeLeft.Visibility = ChipsScrollViewer.HorizontalOffset > 1
            ? Visibility.Visible
            : Visibility.Collapsed;

        ChipFadeRight.Visibility = ChipsScrollViewer.HorizontalOffset < ChipsScrollViewer.ScrollableWidth - 1
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // ── Filtering / sorting ──────────────────────────────────────────────

    private void ApplyFilter()
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var query = SearchBox.Text?.Trim() ?? "";

        bool Matches(ToolDefinition tool)
        {
            if (_activeBundle != null && !_activeBundle.Tools.Contains(tool.Id, StringComparer.OrdinalIgnoreCase))
                return false;

            var textMatch = string.IsNullOrEmpty(query)
                || tool.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || tool.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                || tool.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                || tool.Description.Contains(query, StringComparison.OrdinalIgnoreCase);

            bool categoryMatch;
            if (_selectedCategory == "All")
                categoryMatch = true;
            else if (_selectedCategory == "Favorites")
                categoryMatch = tool.IsFavorite;
            else
                categoryMatch = string.Equals(tool.Category, _selectedCategory, StringComparison.OrdinalIgnoreCase);

            bool statusMatch = _statusFilter switch
            {
                "not_installed" => !tool.IsDownloadedOrInstalled,
                "installed" => tool.IsDownloadedOrInstalled,
                "updates" => tool.HasUpdate,
                "favorites" => tool.IsFavorite,
                _ => true
            };

            return textMatch && categoryMatch && statusMatch;
        }

        var filtered = mw.Tools.Where(Matches);

        // Apply sort
        var sorted = _sortMode switch
        {
            "az" => filtered.OrderBy(t => t.Name),
            "za" => filtered.OrderByDescending(t => t.Name),
            "kind" => filtered.OrderBy(t => t.KindLabel).ThenBy(t => t.Name),
            "downloaded" => filtered.OrderByDescending(t => t.IsDownloadedOrInstalled).ThenBy(t => t.Name),
            "updates" => filtered.OrderByDescending(t => t.HasUpdate).ThenBy(t => t.Category).ThenBy(t => t.Name),
            "favorites" => filtered.OrderByDescending(t => t.IsFavorite).ThenBy(t => t.Category).ThenBy(t => t.Name),
            _ => filtered.OrderBy(t => t.Category).ThenBy(t => t.Name), // "category" (default)
        };

        var sortedList = sorted.ToList();

        // Fast path: if items match exactly, do not churn the ObservableCollection
        if (_filteredTools.Count == sortedList.Count && _filteredTools.SequenceEqual(sortedList))
        {
            FinishFilterRefresh(mw, _filteredTools.Count, updateStatus: true);
            return;
        }

        // Smart diff update: remove only missing items and insert/move new items
        for (int i = _filteredTools.Count - 1; i >= 0; i--)
        {
            if (!sortedList.Contains(_filteredTools[i]))
            {
                _filteredTools.RemoveAt(i);
            }
        }

        for (int i = 0; i < sortedList.Count; i++)
        {
            var item = sortedList[i];
            if (i >= _filteredTools.Count)
            {
                _filteredTools.Add(item);
            }
            else if (_filteredTools[i] != item)
            {
                int existingIdx = _filteredTools.IndexOf(item);
                if (existingIdx >= 0)
                {
                    _filteredTools.Move(existingIdx, i);
                }
                else
                {
                    _filteredTools.Insert(i, item);
                }
            }
        }

        FinishFilterRefresh(mw, _filteredTools.Count, updateStatus: true);
    }

    private void FinishFilterRefresh(MainWindow mw, int shown, bool updateStatus)
    {
        if (updateStatus)
        {
            StatusText.Text = $"{shown} of {mw.Tools.Count} tools shown";
            if (FooterStatusText != null)
            {
                FooterStatusText.Text = $"{shown} tools available • Catalog: {CatalogService.CatalogFreshness}";
            }
        }

        if (NoResults != null)
        {
            NoResults.Visibility = shown == 0 && ShimmerPanel.Visibility != Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void NoResults_ActionClick(object sender, RoutedEventArgs e)
    {
        ResetFilters();
        ApplyFilter();
    }

    /// <summary>Clears search, category, status and stack filters without refreshing the grid.</summary>
    private void ResetFilters(bool keepStackBar = false)
    {
        SearchBox.Text = string.Empty;
        _statusFilter = "all";
        StatusFilterButton.Label = "Filter: All";
        _selectedCategory = "All";
        _activeBundle = null;
        if (!keepStackBar) ActiveStackInfoBar.IsOpen = false;
        Header.BadgeText = "All tools";
        UpdateChipSelection();
    }

    /// <summary>Toggles a favorite and refreshes the grid when favorites drive what it shows.</summary>
    private void ToggleFavorite(ToolDefinition tool)
    {
        tool.IsFavorite = FavoritesService.Toggle(tool.Id);
        if (_selectedCategory == "Favorites" || _statusFilter == "favorites" || _sortMode == "favorites")
        {
            ApplyFilter();
        }
    }

    /// <summary>Every tool currently visible in the catalog grid.</summary>
    private IEnumerable<ToolDefinition> VisibleTools => _filteredTools;

    // ── Density ──────────────────────────────────────────────────────────

    private void Density_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: string tag } item) return;
        _density = tag;
        ApplyDensity();
        StatusText.Text = tag == "list" ? "Compact list layout." : "Card layout.";
    }

    /// <summary>
    /// Swaps the repeater's layout (and item template) between the roomy card
    /// grid and the compact single-line list. The items source is reset so the
    /// repeater re-realizes every element with the new template.
    /// </summary>
    private void ApplyDensity()
    {
        // Re-realizing every card loses the scroll position, so only do it when
        // the density really changed (the page is cached between visits).
        if (_appliedDensity == _density) return;
        _appliedDensity = _density;

        var compact = string.Equals(_density, "list", StringComparison.OrdinalIgnoreCase);
        var templateKey = compact ? "CatalogCompactRowTemplate" : "CatalogCardTemplate";

        if (Resources[templateKey] is DataTemplate template)
        {
            ToolsRepeater.ItemTemplate = template;
        }

        ToolsRepeater.Layout = compact
            ? new StackLayout { Orientation = Orientation.Vertical, Spacing = 8 }
            : new UniformGridLayout
            {
                MinItemWidth = 340,
                MinRowSpacing = 12,
                MinColumnSpacing = 12,
                ItemsStretch = UniformGridLayoutItemsStretch.Fill
            };

        // Force re-realization: ItemsRepeater recycles containers per template.
        ToolsRepeater.ItemsSource = null;
        ToolsRepeater.ItemsSource = _filteredTools;

        if (DensityButton is not null)
        {
            DensityButton.Label = compact ? "Density: List" : "Density: Cards";
            DensityButton.Icon = new FontIcon { Glyph = compact ? "\uE8FD" : "\uE80A" };
        }
    }

    // ── Right-hand detail pane ───────────────────────────────────────────

    private void ToolCard_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement card || card.DataContext is not ToolDefinition tool) return;

        // Ignore taps that landed on an interactive child (checkbox, install
        // split-button, favorite star, version link …).
        if (IsInteractiveSource(e.OriginalSource as DependencyObject, card)) return;

        OpenDetailPane(tool, card);
    }

    private static bool IsInteractiveSource(DependencyObject? source, DependencyObject boundary)
    {
        while (source is not null && !ReferenceEquals(source, boundary))
        {
            if (source is ButtonBase or HyperlinkButton or SplitButton or MenuFlyoutItem or TextBox)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private void ToolDetails_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ToolDefinition tool } element) return;

        // Context-menu items are not part of the card's visual tree, so the
        // row lookup legitimately fails there and the pane simply opens without
        // a connected animation.
        OpenDetailPane(tool, FindCardRoot(element));
    }

    /// <summary>Walks up from a card's child to the card's own root border.</summary>
    private static FrameworkElement? FindCardRoot(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is Border { Tag: CardRootTag } border) return border;
            element = VisualTreeHelper.GetParent(element);
        }

        return null;
    }

    /// <summary>Depth-first search for the card's logo badge (glyph + image pair).</summary>
    private static Border? FindLogoBadge(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);

            if (child is Border { Child: Grid grid } candidate &&
                grid.Children.OfType<Image>().Any() &&
                grid.Children.OfType<FontIcon>().Any())
            {
                return candidate;
            }

            if (FindLogoBadge(child) is { } found) return found;
        }

        return null;
    }

    /// <summary>Opens the right-hand inspection drawer for the specified tool.</summary>
    public void OpenDetailPaneFor(ToolDefinition tool) => OpenDetailPane(tool, null);

    private void OpenDetailPane(ToolDefinition tool, FrameworkElement? source)
    {
        if (!ReferenceEquals(_detailTool, tool))
        {
            UnhookDetailTool();
            ShowDetailPane(tool);
        }

        DetailSplitView.IsPaneOpen = true;

        // Let the grid reflow first so the connected animation starts from the
        // card's final position rather than its pre-reflow one.
        DetailPaneRoot.UpdateLayout();

        if (source is null || !AnimationSettingsHelper.AnimationsEnabled) return;

        try
        {
            var from = FindLogoBadge(source) ?? source;
            var key = $"catalogToolDetail{++_connectedAnimationKey}";
            var animation = ConnectedAnimationService.GetForCurrentView().PrepareToAnimate(key, from);
            animation?.TryStart(PaneLogoBorder);
        }
        catch
        {
            // A connected animation is a nicety: if the runtime refuses the
            // target the pane is simply already visible.
        }
    }

    private void CloseDetailPane()
    {
        UnhookDetailTool();
        _detailTool = null;
        if (DetailSplitView is not null) DetailSplitView.IsPaneOpen = false;
    }

    private void DetailSplitView_PaneClosed(SplitView sender, object args)
    {
        // PaneClosed arrives after the close animation, so a rapid re-open of a
        // different tool can land first — don't clear that pane's state.
        if (sender.IsPaneOpen) return;

        UnhookDetailTool();
        _detailTool = null;
    }

    private void PaneClose_Click(object sender, RoutedEventArgs e) => CloseDetailPane();

    private void UnhookDetailTool()
    {
        // Bump the token so an in-flight licence lookup can no longer write to
        // the pane now that it is showing (or going to show) a different tool.
        _detailLoadToken++;
    }

    private void ShowDetailPane(ToolDefinition tool)
    {
        _detailTool = tool;

        PaneName.Text = tool.Name;
        PaneVendor.Text = tool.VendorLabel;
        PaneCategory.Text = tool.Category;
        PaneKind.Text = tool.KindLabel;
        PaneDescription.Text = string.IsNullOrWhiteSpace(tool.Description)
            ? "No description was provided for this tool in the catalog."
            : tool.Description;
        PaneGlyph.Glyph = string.IsNullOrWhiteSpace(tool.IconGlyph) ? "\uE74C" : tool.IconGlyph;

        ApplyPaneLogo(tool);

        // Version picker (guarded: populating it raises SelectionChanged).
        _suppressVersionChange = true;
        PaneVersionCombo.Items.Clear();
        foreach (var version in tool.AllAvailableVersions)
        {
            PaneVersionCombo.Items.Add(version);
        }

        var selectedIndex = 0;
        for (var i = 0; i < PaneVersionCombo.Items.Count; i++)
        {
            if (PaneVersionCombo.Items[i] is not string candidate) continue;

            var value = candidate.Replace("(Latest)", "").Trim();
            if (string.Equals(value, tool.SelectedVersion, StringComparison.OrdinalIgnoreCase))
            {
                selectedIndex = i;
                break;
            }
        }
        PaneVersionCombo.SelectedIndex = PaneVersionCombo.Items.Count > 0 ? selectedIndex : -1;
        _suppressVersionChange = false;

        RefreshDetailPane();
        _ = LoadLicenseAsync(tool);
    }

    private void ApplyPaneLogo(ToolDefinition tool)
    {
        ImageSource? imageSource = null;

        if (tool.HasLogo)
        {
            try
            {
                // Reuse the same URL handling the catalog cards bind through, so
                // ms-appx:/// and https:// logos both resolve identically.
                imageSource = new Converters.StringToImageSourceConverter()
                    .Convert(tool.LogoUrl, typeof(ImageSource), string.Empty, string.Empty)
                    as ImageSource;
            }
            catch
            {
                imageSource = null;
            }
        }

        PaneLogo.Source = imageSource;
        PaneLogo.Visibility = imageSource is null ? Visibility.Collapsed : Visibility.Visible;
        PaneGlyph.Visibility = imageSource is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PaneLogo_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        PaneLogo.Visibility = Visibility.Collapsed;
        PaneGlyph.Visibility = Visibility.Visible;
    }

    private void RefreshDetailPane()
    {
        var tool = _detailTool;
        if (tool is null) return;

        PaneInstalledBadge.Visibility = tool.IsDownloadedOrInstalled ? Visibility.Visible : Visibility.Collapsed;
        PaneInstalledText.Text = tool.InstalledVersionLabel;

        PaneInstalledDetail.Text = !tool.IsDownloadedOrInstalled
            ? "Not installed on this machine"
            : string.IsNullOrWhiteSpace(tool.DetectedVersion)
                ? tool.StatusText
                : $"{tool.DisplayDetectedVersion} — {tool.VersionStateText}";

        PaneSizeText.Text = GetArtifactSizeText(tool);

        PaneShaText.Text = string.IsNullOrWhiteSpace(tool.Sha256) ? "Not published" : tool.Sha256;
        ToolTipService.SetToolTip(PaneShaText, tool.Sha256);

        PaneSourceUrl.Text = string.IsNullOrWhiteSpace(tool.DownloadUrl) ? "Not published" : tool.DownloadUrl;
        ToolTipService.SetToolTip(PaneSourceUrl, tool.DownloadUrl);

        PaneFavoriteIcon.Glyph = tool.FavoriteGlyph;

        var installed = tool.IsDownloadedOrInstalled;
        var canInstall = tool.CanInstallSelection;
        PaneInstallButton.Visibility = canInstall ? Visibility.Visible : Visibility.Collapsed;
        PaneDownloadOnlyButton.Visibility = canInstall && (!installed || tool.IsInstalled)
            ? Visibility.Visible
            : Visibility.Collapsed;
        PaneInstallText.Text = !tool.IsInstalled ? "Install"
            : tool.IsPreviousVersionSelected ? $"Install {tool.DisplayVersionWithV}"
            : "Update";
        PaneInstallButton.IsEnabled = !_busy && tool.Status != ToolStatus.Downloading;

        PaneReleaseNotesLink.Visibility = ToolReleaseNotesService.GetReleasesUrl(tool.DownloadUrl) is null
            ? Visibility.Collapsed
            : Visibility.Visible;

        PaneSourceLink.Visibility = string.IsNullOrWhiteSpace(tool.DownloadUrl)
            ? Visibility.Collapsed
            : Visibility.Visible;

        PaneHomepageLink.Visibility = string.IsNullOrWhiteSpace(tool.Homepage)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private static string GetArtifactSizeText(ToolDefinition tool)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(tool.FileName))
            {
                var path = Path.Combine(DownloadService.DefaultDownloadsFolder, tool.FileName);
                if (File.Exists(path))
                {
                    return CustomStacksService.FormatBytes(new FileInfo(path).Length);
                }
            }
        }
        catch
        {
            // Fall through to the unknown-size label.
        }

        return "Not downloaded yet";
    }

    private async Task LoadLicenseAsync(ToolDefinition tool)
    {
        var token = ++_detailLoadToken;

        if (!string.IsNullOrWhiteSpace(tool.License))
        {
            PaneLicenseText.Text = tool.License;
            return;
        }

        var githubHosted = ToolReleaseNotesService.IsGitHubHosted(tool.DownloadUrl);
        if (!githubHosted)
        {
            PaneLicenseText.Text = "See vendor homepage";
            return;
        }

        PaneLicenseText.Text = "Checking…";

        string? spdx = null;
        try
        {
            spdx = await ToolReleaseNotesService.GetRepositoryLicenseAsync(tool.DownloadUrl);
        }
        catch
        {
            // Offline or rate-limited: fall through to the generic label.
        }

        // The user may have opened a different tool while this was in flight.
        if (token != _detailLoadToken || !ReferenceEquals(_detailTool, tool)) return;

        PaneLicenseText.Text = spdx ?? "Not declared by vendor";
    }

    private void PaneVersion_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressVersionChange || _detailTool is null) return;
        if (PaneVersionCombo.SelectedItem is not string raw) return;

        var clean = raw.Replace("(Latest)", "").Trim();
        if (string.IsNullOrWhiteSpace(clean)) return;

        _detailTool.SetVersion(clean);

        StatusText.Text = _detailTool.IsPreviousVersionSelected
            ? $"{_detailTool.Name} pinned to v{_detailTool.SelectedVersion}."
            : $"{_detailTool.Name} reset to the latest release.";

        RefreshDetailPane();
        ApplyFilter();
    }

    private async void PaneInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_detailTool is null) return;
        await RunSingleToolAsync(_detailTool, installAfter: true);
        RefreshDetailPane();
    }

    private async void PaneDownloadOnly_Click(object sender, RoutedEventArgs e)
    {
        if (_detailTool is null) return;
        await RunSingleToolAsync(_detailTool, installAfter: false);
        RefreshDetailPane();
    }

    private void PaneFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (_detailTool is null) return;
        ToggleFavorite(_detailTool);
    }

    private void PaneHomepage_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_detailTool?.Homepage))
        {
            LauncherService.OpenUrl(_detailTool.Homepage);
        }
    }

    private void PaneSourceLink_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_detailTool?.DownloadUrl))
        {
            LauncherService.OpenUrl(_detailTool.DownloadUrl);
        }
    }

    private void PaneReleaseNotes_Click(object sender, RoutedEventArgs e)
    {
        if (_detailTool is null) return;

        var url = ToolReleaseNotesService.GetReleasesUrl(_detailTool.DownloadUrl);
        if (!string.IsNullOrWhiteSpace(url))
        {
            LauncherService.OpenUrl(url);
        }
        else if (!string.IsNullOrWhiteSpace(_detailTool.Homepage))
        {
            LauncherService.OpenUrl(_detailTool.Homepage);
        }
    }

    private void PaneFullDetails_Click(object sender, RoutedEventArgs e)
    {
        if (_detailTool is null) return;

        // Prepare the cross-page connected animation under the key
        // ToolDetailPage requests ("toolCard") — a mismatched key means
        // GetAnimation returns null and the hero entrance never plays.
        if (AnimationSettingsHelper.AnimationsEnabled)
        {
            try
            {
                ConnectedAnimationService.GetForCurrentView()
                    .PrepareToAnimate("toolCard", PaneLogoBorder);
            }
            catch
            {
                // Animation is a nicety — navigation proceeds regardless.
            }
        }

        Frame.Navigate(typeof(ToolDetailPage), _detailTool);
    }

    private void CopySha_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_detailTool?.Sha256))
        {
            StatusText.Text = "This tool does not publish a SHA-256 checksum.";
            return;
        }

        CopyToClipboard(_detailTool.Sha256);
        StatusText.Text = $"Copied the SHA-256 checksum for {_detailTool.Name}.";
    }

    private void CopySourceUrl_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_detailTool?.DownloadUrl)) return;

        CopyToClipboard(_detailTool.DownloadUrl);
        StatusText.Text = $"Copied the download link for {_detailTool.Name}.";
    }

    private static void CopyToClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    // ── Shimmer ──────────────────────────────────────────────────────────

    private void ShowShimmer(bool show)
    {
        if (ShimmerPanel is null) return;
        ShimmerPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToolsScrollViewer.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (NoResults is not null) NoResults.Visibility = Visibility.Collapsed;
    }

    // ── Search & Command Bar ─────────────────────────────────────────────
    // (The native CommandBar handles overflow/labels automatically.)

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            if (_searchDebounceTimer is null)
            {
                _searchDebounceTimer = DispatcherQueue.CreateTimer();
                _searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
                _searchDebounceTimer.Tick += (s, e) =>
                {
                    _searchDebounceTimer.Stop();
                    ApplyFilter();
                };
            }

            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }
    }

    // ── Sort & Filter ───────────────────────────────────────────────────

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not string tag) return;
        _sortMode = tag;
        ApplyFilter();
    }

    private void StatusFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not string tag) return;
        _statusFilter = tag;
        StatusFilterButton.Label = tag switch
        {
            "not_installed" => "Filter: Not installed",
            "installed" => "Filter: Installed",
            "updates" => "Filter: Updates",
            "favorites" => "Filter: Favorites",
            _ => "Filter: All"
        };
        ApplyFilter();
    }

    // ── Favorites ───────────────────────────────────────────────────────

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ToolDefinition tool }) return;
        ToggleFavorite(tool);
    }

    // ── Copy Install Command ────────────────────────────────────────────

    private void CopyCommand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ToolDefinition tool }) return;

        var commands = new List<string>
        {
            $"# {tool.Name} v{tool.Version}",
            "# Direct download URL:",
            $"curl -LO \"{tool.DownloadUrl}\""
        };

        if (!string.IsNullOrWhiteSpace(tool.Sha256))
        {
            commands.Add($"# SHA256: {tool.Sha256}");
        }

        CopyToClipboard(string.Join(Environment.NewLine, commands));
        StatusText.Text = $"Copied install command for {tool.Name}";
    }

    // ── Presets ──────────────────────────────────────────────────────────

    private void PopulatePresetsMenu()
    {
        var mw = App.MainWindowInstance;
        if (mw is null || PresetsMenuFlyout is null) return;

        PresetsMenuFlyout.Items.Clear();

        // 1. Quick batch actions
        var selectNotInstalledItem = new MenuFlyoutItem
        {
            Text = "Select All Not Installed",
            Icon = new FontIcon { Glyph = "\uE896" }
        };
        selectNotInstalledItem.Click += (s, e) =>
        {
            int count = 0;
            foreach (var tool in mw.Tools)
            {
                tool.IsSelected = !tool.IsDownloadedOrInstalled;
                if (tool.IsSelected) count++;
            }
            StatusText.Text = $"Selected {DevOpsToolsInstaller.Helpers.Plural.Count(count, "uninstalled tool")}.";
        };
        PresetsMenuFlyout.Items.Add(selectNotInstalledItem);

        var selectUpdatesItem = new MenuFlyoutItem
        {
            Text = "Select All with Updates Available",
            Icon = new FontIcon { Glyph = "\uE72C" }
        };
        selectUpdatesItem.Click += (s, e) =>
        {
            int count = 0;
            foreach (var tool in mw.Tools)
            {
                tool.IsSelected = tool.HasUpdate;
                if (tool.IsSelected) count++;
            }
            StatusText.Text = $"Selected {DevOpsToolsInstaller.Helpers.Plural.Count(count, "tool")} with available updates.";
        };
        PresetsMenuFlyout.Items.Add(selectUpdatesItem);

        var browseAllItem = new MenuFlyoutItem
        {
            Text = "Explore All Stacks Section…",
            Icon = new FontIcon { Glyph = "\uE71D" }
        };
        browseAllItem.Click += (s, e) => mw.NavigateTo("Stacks");
        PresetsMenuFlyout.Items.Add(browseAllItem);
        PresetsMenuFlyout.Items.Add(new MenuFlyoutSeparator());

        // 2. Add each bundle dynamically from mw.Bundles
        foreach (var bundle in mw.Bundles)
        {
            var item = new MenuFlyoutItem
            {
                Text = $"{bundle.Name} ({bundle.Tools.Count})",
                Icon = new FontIcon { Glyph = bundle.Glyph }
            };
            ToolTipService.SetToolTip(item, bundle.Description);
            var capturedBundle = bundle;
            item.Click += (s, e) => ApplyBundleSelection(capturedBundle);
            PresetsMenuFlyout.Items.Add(item);
        }
    }

    private void ApplyBundleSelection(ToolBundle bundle)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        _activeBundle = bundle;
        int selectedCount = mw.SelectBundle(bundle);

        ActiveStackInfoBar.Title = $"Stack Filter: {bundle.Name} ({bundle.Tools.Count} tools)";
        ActiveStackInfoBar.Message = $"Showing only tools included in {bundle.Name}. All {selectedCount} tools are pre-selected. Use the selection bar to download them, or customize your selection.";
        ActiveStackInfoBar.IsOpen = true;

        Header.BadgeText = $"{bundle.Name} ({bundle.Tools.Count} tools)";
        StatusText.Text = $"Showing {selectedCount} tools from {bundle.Name}";

        ApplyFilter();
        UpdateSelectionBar();
    }

    private void ClearStackFilter_Click(object sender, RoutedEventArgs e)
    {
        _activeBundle = null;
        ActiveStackInfoBar.IsOpen = false;
        Header.BadgeText = "All tools";
        ApplyFilter();
    }

    private void ActiveStackInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _activeBundle = null;
        Header.BadgeText = "All tools";
        ApplyFilter();
    }

    // ── Select / Clear ──────────────────────────────────────────────────

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in VisibleTools) item.IsSelected = true;
        UpdateSelectionBar();
    }

    // ── Export / Import ─────────────────────────────────────────────────

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var selectedCount = mw.Tools.Count(t => t.IsSelected);
        if (selectedCount == 0)
        {
            StatusText.Text = "Select at least one tool before exporting.";
            return;
        }

        var savePicker = new FileSavePicker();

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowInstance!);
        WinRT.Interop.InitializeWithWindow.Initialize(savePicker, hwnd);

        savePicker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        savePicker.SuggestedFileName = "devops-tool-profile";
        savePicker.FileTypeChoices.Add("JSON Profile", new List<string> { ".json" });

        var file = await savePicker.PickSaveFileAsync();
        if (file is null) return;

        var json = ProfileService.Export(mw.Tools);
        await Windows.Storage.FileIO.WriteTextAsync(file, json);
        StatusText.Text = $"Exported {DevOpsToolsInstaller.Helpers.Plural.Count(selectedCount, "tool")} to {file.Name}";
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        var openPicker = new FileOpenPicker();

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowInstance!);
        WinRT.Interop.InitializeWithWindow.Initialize(openPicker, hwnd);

        openPicker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        openPicker.FileTypeFilter.Add(".json");

        var file = await openPicker.PickSingleFileAsync();
        if (file is null) return;

        var json = await Windows.Storage.FileIO.ReadTextAsync(file);
        var count = ProfileService.Import(json, mw.Tools);
        ApplyFilter();
        UpdateSelectionBar();
        StatusText.Text = $"Imported profile — {DevOpsToolsInstaller.Helpers.Plural.Count(count, "tool")} selected from {file.Name}";
    }

    // ── Batch download (selection bar) ──────────────────────────────────

    private async void SelectionDownload_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null || _busy) return;

        var selected = DownloadableSelection(mw.Tools.Where(t => t.IsSelected));

        if (selected.Count == 0)
        {
            var anySelected = mw.Tools.Any(t => t.IsSelected);
            StatusText.Text = anySelected
                ? "Every selected tool is already downloaded and up to date."
                : "Select at least one tool to download.";
            return;
        }

        _downloadCts = new CancellationTokenSource();
        CancelButton.Visibility = Visibility.Visible;
        SetBusy(true, $"Downloading {DevOpsToolsInstaller.Helpers.Plural.Count(selected.Count, "tool")}...");

        // Add to download queue for the DownloadsPage to track
        foreach (var tool in selected)
        {
            if (!mw.DownloadQueue.Contains(tool))
                mw.DownloadQueue.Add(tool);
        }

        try
        {
            var dlFolder = DownloadService.DefaultDownloadsFolder;
            var token = _downloadCts.Token;
            foreach (var tool in selected.Where(t => t.IsDownloadedOrInstalled))
            {
                // An update whose file name did not change must be fetched again.
                DownloadService.DiscardStaleArtifact(tool, dlFolder);
            }

            await mw.DownloadSvc.DownloadBatchAsync(selected, dlFolder, maxConcurrency: 3, ct: token);

            if (token.IsCancellationRequested)
            {
                StatusText.Text = "Downloads cancelled.";
                return;
            }

            var succeeded = selected.Count(t => t.Status == ToolStatus.Downloaded);
            var failed = selected.Count(t => t.Status == ToolStatus.Failed);
            StatusText.Text = $"Done - {succeeded} succeeded, {failed} failed";

            ToastService.Show(
                $"Download finished ({succeeded}/{selected.Count})",
                failed > 0
                    ? $"{DevOpsToolsInstaller.Helpers.Plural.Count(failed, "download")} failed. Interrupted transfers can resume on the next attempt."
                    : "All selected tools were downloaded successfully.",
                failed > 0 ? NoteKind.Warning : NoteKind.Success);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Downloads cancelled.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Download error: {ex.Message}";
        }
        finally
        {
            CancelButton.Visibility = Visibility.Collapsed;
            _downloadCts?.Dispose();
            _downloadCts = null;
            SetBusy(false);
        }
    }

    private void CancelDownload_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        StatusText.Text = "Cancelling downloads...";
    }

    // ── Busy state ──────────────────────────────────────────────────────

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SelectAllButton.IsEnabled = !busy;
        PresetsButton.IsEnabled = !busy;
        ProfileButton.IsEnabled = !busy;
        DensityButton.IsEnabled = !busy;
        if (SelectionDownloadButton is not null) SelectionDownloadButton.IsEnabled = !busy;
        if (PaneInstallButton is not null) PaneInstallButton.IsEnabled = !busy;
        if (!busy)
        {
            // Re-derive the selection-bar and pane button states from the current
            // tool states — unconditionally enabling them can leave a download
            // button active for a selection that is already downloaded/installed.
            UpdateSelectionBar();
            if (_detailTool is not null) RefreshDetailPane();
        }
        if (status is not null) StatusText.Text = status;
    }

    private async void VersionPicker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ToolDefinition tool }) return;
        await ShowVersionPickerDialogAsync(tool);
    }

    private async Task ShowVersionPickerDialogAsync(ToolDefinition tool)
    {
        if (this.XamlRoot is null) return;
        if (!await Controls.VersionBrowserDialog.ShowAsync(this.XamlRoot, tool)) return;

        StatusText.Text = tool.IsPreviousVersionSelected
            ? $"{tool.Name} pinned to v{tool.SelectedVersion} ({tool.FileName})."
            : $"Reset {tool.Name} to the latest version (v{tool.Version}).";
        if (_detailTool == tool) RefreshDetailPane();
    }

    // ── Logo fallback ───────────────────────────────────────────────────

    private void LogoImage_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (sender is Image img && img.Parent is Grid parent)
        {
            img.Visibility = Visibility.Collapsed;
            foreach (var child in parent.Children)
            {
                if (child is FontIcon icon)
                {
                    icon.Visibility = Visibility.Visible;
                }
            }
        }
    }

    // ── Install actions ─────────────────────────────────────────────────

    private async void InstallSingleTool_Click(Microsoft.UI.Xaml.Controls.SplitButton sender, Microsoft.UI.Xaml.Controls.SplitButtonClickEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: ToolDefinition tool }) return;
        await RunSingleToolAsync(tool, installAfter: true);
    }

    /// <summary>Compact-list row install button.</summary>
    private async void CompactInstall_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ToolDefinition tool }) return;
        await RunSingleToolAsync(tool, installAfter: true);
    }

    /// <summary>SplitButton menu: download without running the install step.</summary>
    private async void DownloadOnly_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ToolDefinition tool }) return;
        await RunSingleToolAsync(tool, installAfter: false);
    }

    /// <summary>SplitButton menu: open the tool's vendor homepage.</summary>
    private void OpenHomepage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ToolDefinition tool }) return;
        if (!string.IsNullOrWhiteSpace(tool.Homepage))
        {
            LauncherService.OpenUrl(tool.Homepage);
        }
    }

    private async Task RunSingleToolAsync(ToolDefinition tool, bool installAfter)
    {
        var mw = App.MainWindowInstance;
        if (mw is null) return;

        if (tool.Status == ToolStatus.Downloading) return;
        if (!tool.CanInstallSelection)
        {
            StatusText.Text = $"{tool.Name} is already installed and up to date.";
            return;
        }
        if (!installAfter && !tool.IsInstalled && tool.Status == ToolStatus.Downloaded)
        {
            StatusText.Text = $"{tool.Name} is already downloaded.";
            return;
        }

        var batch = new List<ToolDefinition> { tool };
        if (installAfter && this.XamlRoot is not null)
        {
            var missingPrereqs = ToolDependencyService.GetMissingPrerequisites(tool, mw.Tools.ToList());
            if (missingPrereqs.Count > 0)
            {
                var decision = await Controls.PrerequisiteGuardDialog.PromptAsync(this.XamlRoot, tool, missingPrereqs);
                if (decision == Controls.PrerequisiteDecision.Cancel) return;
                if (decision == Controls.PrerequisiteDecision.InstallWithPrerequisites)
                {
                    batch = missingPrereqs.Select(m => m.Tool).Concat(new[] { tool }).ToList();
                }
            }
        }

        if (_downloadCts is null || _downloadCts.IsCancellationRequested)
        {
            _downloadCts?.Dispose();
            _downloadCts = new CancellationTokenSource();
        }
        var token = _downloadCts.Token;

        _activeSingleDownloads++;
        CancelButton.Visibility = Visibility.Visible;
        StatusText.Text = batch.Count > 1
            ? $"Installing {tool.Name} + {batch.Count - 1} prerequisite(s)..."
            : $"Installing {tool.Name}...";

        foreach (var item in batch)
        {
            if (!mw.DownloadQueue.Contains(item))
                mw.DownloadQueue.Add(item);
        }

        try
        {
            var dlFolder = DownloadService.DefaultDownloadsFolder;
            if (tool.IsInstalled) DownloadService.DiscardStaleArtifact(tool, dlFolder);
            await mw.DownloadSvc.DownloadBatchAsync(batch, dlFolder, maxConcurrency: batch.Count > 1 ? 3 : 1, ct: token);

            if (token.IsCancellationRequested)
            {
                StatusText.Text = $"{tool.Name} cancelled.";
                return;
            }

            if (installAfter)
            {
                int succeeded = 0;
                var toolSucceeded = false;
                foreach (var item in batch.Where(t => t.Status == ToolStatus.Downloaded).ToList())
                {
                    // Extraction and PATH work can take seconds: keep it off the UI thread.
                    var res = await Task.Run(() => ArtifactService.Perform(item, dlFolder));
                    if (res.Success) succeeded++;
                    if (item == tool) toolSucceeded = res.Success;
                    if (item == tool && !string.IsNullOrWhiteSpace(res.Message))
                    {
                        StatusText.Text = res.Message;
                    }
                }

                if (batch.Count > 1)
                {
                    StatusText.Text = $"Completed {succeeded} of {batch.Count} tools ({tool.Name} + prerequisites).";
                    ToastService.Show($"{tool.Name} + prerequisites", $"Installed {succeeded} of {batch.Count} tools.",
                        succeeded == batch.Count ? NoteKind.Success : NoteKind.Warning);
                }
                else if (tool.Status == ToolStatus.Downloaded)
                {
                    ToastService.Show(
                        toolSucceeded ? $"{tool.Name} ready" : $"{tool.Name} needs attention",
                        StatusText.Text,
                        toolSucceeded ? NoteKind.Success : NoteKind.Warning);
                }
                else
                {
                    StatusText.Text = $"{tool.Name} download failed.";
                }
            }
            else if (tool.Status == ToolStatus.Downloaded)
            {
                StatusText.Text = $"{tool.Name} downloaded (install skipped).";
                ToastService.Show($"{tool.Name} downloaded", "Install it from the Downloads page whenever you're ready.");
            }
            else
            {
                StatusText.Text = $"{tool.Name} download failed.";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Installation cancelled.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            _activeSingleDownloads = Math.Max(0, _activeSingleDownloads - 1);
            if (_activeSingleDownloads == 0 && !_busy)
            {
                CancelButton.Visibility = Visibility.Collapsed;
                _downloadCts?.Dispose();
                _downloadCts = null;
            }
            if (_detailTool == tool) RefreshDetailPane();
        }
    }

    // ── Installed Card Button Action Menu ────────────────────────────────

    private void InstalledAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not ToolDefinition tool) return;

        var flyout = new MenuFlyout();

        if (tool.CanInstallSelection)
        {
            var installItem = new MenuFlyoutItem
            {
                Text = !tool.IsInstalled ? "Install now"
                    : tool.IsPreviousVersionSelected ? $"Install {tool.DisplayVersionWithV}"
                    : $"Update to {tool.DisplayVersionWithV}",
                Icon = new FontIcon { Glyph = "\uE896" }
            };
            installItem.Click += async (_, _) => await RunSingleToolAsync(tool, installAfter: true);
            flyout.Items.Add(installItem);
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        var specsItem = new MenuFlyoutItem
        {
            Text = $"{tool.Name} Specifications…",
            Icon = new FontIcon { Glyph = "\uE946" }
        };
        specsItem.Click += (_, _) => ToolDetails_Click(btn, e);
        flyout.Items.Add(specsItem);

        var verItem = new MenuFlyoutItem
        {
            Text = $"Switch Version (Current: {tool.DisplayVersionWithV})…",
            Icon = new FontIcon { Glyph = "\uE8EC" }
        };
        verItem.Click += (_, _) => VersionPicker_Click(btn, e);
        flyout.Items.Add(verItem);

        var copyItem = new MenuFlyoutItem
        {
            Text = "Copy Install Command",
            Icon = new FontIcon { Glyph = "\uE8C8" }
        };
        copyItem.Click += (_, _) => CopyCommand_Click(btn, e);
        flyout.Items.Add(copyItem);

        if (!string.IsNullOrWhiteSpace(tool.Homepage))
        {
            var docsItem = new MenuFlyoutItem
            {
                Text = "Open Documentation / Homepage",
                Icon = new FontIcon { Glyph = "\uE8A7" }
            };
            docsItem.Click += (_, _) => LauncherService.OpenUrl(tool.Homepage);
            flyout.Items.Add(docsItem);
        }

        flyout.ShowAt(btn);
    }

    // ── Footer Refresh & Sync ───────────────────────────────────────────

    private async void RefreshCatalog_Click(object sender, RoutedEventArgs e)
    {
        var mw = App.MainWindowInstance;
        if (mw is null || _reloading || _busy) return;

        _reloading = true;
        var detailId = _detailTool?.Id;
        StatusText.Text = "Reloading catalog…";
        try
        {
            var tools = await mw.CatalogSvc.LoadCatalogAsync();
            await mw.ReplaceCatalogToolsAsync(tools);

            EnsureCategoryChipsUpToDate();
            ApplyFilter();

            // Reloading swaps the tool objects, so point the open pane at the new one.
            if (detailId is not null)
            {
                var fresh = mw.Tools.FirstOrDefault(t => string.Equals(t.Id, detailId, StringComparison.OrdinalIgnoreCase));
                if (fresh is null) CloseDetailPane();
                else ShowDetailPane(fresh);
            }

            StatusText.Text = $"Catalog reloaded • {mw.Tools.Count} tools";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not reload the catalog: {ex.Message}";
        }
        finally
        {
            _reloading = false;
        }
    }

    void IRefreshablePage.RefreshView() => RefreshCatalog_Click(this, new RoutedEventArgs());
}
