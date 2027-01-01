using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DevOpsToolsInstaller.Helpers;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DevOpsToolsInstaller.Controls;

/// <summary>
/// Browse and install any published version of a tool. Merges the catalog's
/// curated versions with the vendor's live release history
/// (<see cref="ToolVersionHistoryService"/>), lets the user search and filter
/// it, and — before anything is downloaded — shows the exact artifact, whether
/// the vendor still serves it (and how big it is), and whether the download
/// will be verified against a vendor-published SHA-256.
/// </summary>
public static class VersionBrowserDialog
{
    private sealed class Entry
    {
        public required string Version { get; init; }
        public DateTimeOffset? Date { get; set; }
        public bool IsPrerelease { get; set; }
        public bool IsLatest { get; init; }
        public bool InCatalog { get; init; }
        public bool IsCustom { get; init; }
        public string? Label { get; set; }
        public ToolReleaseVersion? Release { get; set; }
    }

    private sealed record Target(string Url, string FileName, bool CanTarget);

    /// <summary>
    /// Shows the browser. Returns true when the tool's target version changed
    /// (the caller should refresh its UI).
    /// </summary>
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, ToolDefinition tool)
    {
        if (xamlRoot is null || tool is null) return false;

        var secondary = DevOpsToolsInstaller.Helpers.ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush");
        var latestVersion = Normalize(tool.OriginalVersion);
        var entries = new List<Entry>();
        Entry? selected = null;
        CancellationTokenSource? probeCts = null;
        var loadCts = new CancellationTokenSource();
        bool? lastAvailability = null;

        // ── Seed with catalog versions (always available offline) ─────
        entries.Add(new Entry { Version = latestVersion, IsLatest = true, InCatalog = true });
        foreach (var v in tool.PreviousVersions ?? new List<string>())
        {
            var clean = Normalize(v);
            if (clean.Length > 0 && !entries.Any(e => SameVersion(e.Version, clean)))
                entries.Add(new Entry { Version = clean, InCatalog = true });
        }

        // ── Layout ─────────────────────────────────────────────────────
        var root = new StackPanel { Spacing = 10, MinWidth = 600, MaxWidth = 660 };

        var current = tool.IsPreviousVersionSelected
            ? $"Currently targeting v{tool.SelectedVersion} (latest is v{latestVersion})."
            : $"Currently targeting the latest catalog release, v{latestVersion}.";
        root.Children.Add(new TextBlock
        {
            Text = $"Pick any published version of {tool.Name} to download or install. {current}",
            TextWrapping = TextWrapping.Wrap,
            Foreground = secondary
        });

        var sourceRing = new ProgressRing { IsActive = true, Width = 16, Height = 16 };
        var sourceText = new TextBlock { FontSize = 12, Foreground = secondary, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var archiveLink = new HyperlinkButton { Content = "Vendor archive", Padding = new Thickness(6, 2, 6, 2), Visibility = Visibility.Collapsed, FontSize = 12 };
        var sourceRow = new Grid { ColumnSpacing = 8 };
        sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(sourceText, 1);
        Grid.SetColumn(archiveLink, 2);
        sourceRow.Children.Add(sourceRing);
        sourceRow.Children.Add(sourceText);
        sourceRow.Children.Add(archiveLink);
        root.Children.Add(sourceRow);

        var searchBox = new TextBox { PlaceholderText = "Filter versions (e.g. 1.9 or 2024)" };
        var preCheck = new CheckBox { Content = "Pre-releases", MinWidth = 0 };
        var patchCheck = new CheckBox { Content = "Newest patch per minor", MinWidth = 0 };
        var filterRow = new Grid { ColumnSpacing = 12 };
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(preCheck, 1);
        Grid.SetColumn(patchCheck, 2);
        filterRow.Children.Add(searchBox);
        filterRow.Children.Add(preCheck);
        filterRow.Children.Add(patchCheck);
        root.Children.Add(filterRow);

        var list = new ListView
        {
            Height = 260,
            SelectionMode = ListViewSelectionMode.Single,
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeBrushHelper.GetBrush("CardStrokeColorDefaultBrush"),
            CornerRadius = new CornerRadius(4)
        };
        root.Children.Add(list);

        var countText = new TextBlock { FontSize = 12, Foreground = secondary };
        root.Children.Add(countText);

        var customBox = new TextBox { PlaceholderText = "Not listed? Type an exact version, e.g. 1.8.5" };
        var customButton = new Button { Content = "Preview" };
        var customRow = new Grid { ColumnSpacing = 8 };
        customRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        customRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(customButton, 1);
        customRow.Children.Add(customBox);
        customRow.Children.Add(customButton);
        root.Children.Add(customRow);

        // Details card for the selected version.
        var detailTitle = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14 };
        var detailFile = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var detailUrl = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = secondary };
        var checksumIcon = new FontIcon { FontSize = 13 };
        var checksumText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var availIcon = new FontIcon { FontSize = 13 };
        var availText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var availRing = new ProgressRing { IsActive = false, Width = 13, Height = 13, Visibility = Visibility.Collapsed };

        static StackPanel IconLine(UIElement icon, UIElement extra, TextBlock text)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            p.Children.Add(icon);
            p.Children.Add(extra);
            p.Children.Add(text);
            return p;
        }

        var detailPanel = new StackPanel { Spacing = 4 };
        detailPanel.Children.Add(detailTitle);
        detailPanel.Children.Add(detailFile);
        detailPanel.Children.Add(detailUrl);
        detailPanel.Children.Add(IconLine(availIcon, availRing, availText));
        detailPanel.Children.Add(IconLine(checksumIcon, new Border(), checksumText));
        var detailCard = new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(4),
            Background = ThemeBrushHelper.GetBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeBrushHelper.GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = detailPanel,
            Visibility = Visibility.Collapsed
        };
        root.Children.Add(detailCard);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = $"{tool.Name} — choose a version",
            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Use this version",
            SecondaryButtonText = tool.IsPreviousVersionSelected ? "Reset to latest" : "",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false
        };
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;

        // ── Behaviour ──────────────────────────────────────────────────

        Target Resolve(Entry e)
        {
            if (e.IsLatest)
                return new Target(tool.OriginalDownloadUrl, tool.OriginalFileName, true);

            if (!string.IsNullOrWhiteSpace(e.Release?.WindowsAssetUrl))
            {
                // Single-binary tools keep their command name (kompose.exe) so
                // Tools\bin doesn't fill up with per-version asset names.
                var fileName = tool.Kind == ArtifactKind.Binary
                    ? tool.PreviewFileNameForVersion(e.Version)
                    : e.Release!.WindowsAssetName ?? tool.PreviewFileNameForVersion(e.Version);
                return new Target(e.Release!.WindowsAssetUrl!, fileName, true);
            }

            var url = tool.PreviewDownloadUrlForVersion(e.Version);
            // An unchanged URL means the vendor's link always serves the newest
            // build: picking this version would silently install the latest.
            var canTarget = !string.Equals(url, tool.OriginalDownloadUrl, StringComparison.OrdinalIgnoreCase);
            return new Target(url, tool.PreviewFileNameForVersion(e.Version), canTarget);
        }

        void UpdatePrimary()
        {
            if (selected is null) { dialog.IsPrimaryButtonEnabled = false; return; }
            var t = Resolve(selected);
            var hasChecksum = selected.IsLatest
                ? !string.IsNullOrWhiteSpace(tool.OriginalSha256)
                : selected.Release?.HasChecksum == true;
            var blockedByPolicy = EnterprisePolicyService.IsShaVerificationEnforced && !hasChecksum;
            dialog.IsPrimaryButtonEnabled = t.CanTarget && lastAvailability != false && !blockedByPolicy;
        }

        async void ShowDetails(Entry e)
        {
            selected = e;
            lastAvailability = null;
            detailCard.Visibility = Visibility.Visible;
            var t = Resolve(e);

            var tags = new List<string>();
            if (e.IsLatest) tags.Add("latest");
            if (e.IsPrerelease) tags.Add("pre-release");
            if (SameVersion(e.Version, tool.SelectedVersion)) tags.Add("currently selected");
            detailTitle.Text = $"v{e.Version}" + (tags.Count > 0 ? $"  ·  {string.Join(" · ", tags)}" : "");
            detailFile.Text = $"File: {t.FileName}";
            detailUrl.Text = t.Url;

            // Checksum status
            var policyBlocks = false;
            if (e.IsLatest ? !string.IsNullOrWhiteSpace(tool.OriginalSha256) : e.Release?.HasChecksum == true)
            {
                SetLine(checksumIcon, checksumText, "", "SystemFillColorSuccessBrush",
                    e.IsLatest ? "Verified against the catalog's SHA-256 after download."
                               : "Verified against the vendor-published SHA-256 after download.");
            }
            else if (EnterprisePolicyService.IsShaVerificationEnforced)
            {
                policyBlocks = true;
                SetLine(checksumIcon, checksumText, "", "SystemFillColorCriticalBrush",
                    "Your organization requires SHA-256 verification, and the vendor publishes no checksum for this build.");
            }
            else
            {
                SetLine(checksumIcon, checksumText, "", "SystemFillColorCautionBrush",
                    "The vendor publishes no checksum for this build — the download won't be hash-verified.");
            }

            if (!t.CanTarget)
            {
                SetLine(availIcon, availText, "", "SystemFillColorCautionBrush",
                    $"This vendor's link always serves the newest build, so v{e.Version} can't be downloaded from here. " +
                    "Use the vendor archive link above to fetch it manually.");
                UpdatePrimary();
                return;
            }

            UpdatePrimary();
            if (policyBlocks) return;

            // Availability probe (cancel the previous selection's probe).
            probeCts?.Cancel();
            probeCts = new CancellationTokenSource();
            var token = probeCts.Token;
            availIcon.Visibility = Visibility.Collapsed;
            availRing.Visibility = Visibility.Visible;
            availRing.IsActive = true;
            availText.Text = "Checking the vendor still serves this build…";

            DownloadAvailability result;
            try
            {
                result = await ToolVersionHistoryService.CheckAvailabilityAsync(t.Url, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (token.IsCancellationRequested || !ReferenceEquals(selected, e)) return;

            availRing.IsActive = false;
            availRing.Visibility = Visibility.Collapsed;
            availIcon.Visibility = Visibility.Visible;
            lastAvailability = result.IsAvailable;
            switch (result.IsAvailable)
            {
                case true:
                    SetLine(availIcon, availText, "", "SystemFillColorSuccessBrush",
                        result.SizeBytes is { } size ? $"Available · {FormatSize(size)}" : "Available");
                    break;
                case false:
                    SetLine(availIcon, availText, "", "SystemFillColorCriticalBrush", result.Message);
                    break;
                default:
                    SetLine(availIcon, availText, "", "TextFillColorSecondaryBrush", result.Message);
                    break;
            }
            UpdatePrimary();
        }

        void Rebuild()
        {
            var query = searchBox.Text.Trim().TrimStart('v', 'V');
            IEnumerable<Entry> view = entries
                .OrderByDescending(e => e, VersionOrder.Instance);
            if (preCheck.IsChecked != true)
                view = view.Where(e => !e.IsPrerelease || e.IsLatest);
            if (query.Length > 0)
                view = view.Where(e => e.Version.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                       (e.Date?.ToString("yyyy-MM-dd").Contains(query) ?? false));
            if (patchCheck.IsChecked == true)
                view = view.GroupBy(e => MinorKey(e.Version)).Select(g => g.First());

            var shown = view.ToList();
            list.Items.Clear();
            foreach (var e in shown)
            {
                var item = new ListViewItem { Content = BuildRow(e, tool, secondary), Tag = e };
                list.Items.Add(item);
                if (ReferenceEquals(e, selected)) list.SelectedItem = item;
            }
            countText.Text = $"Showing {shown.Count} of {entries.Count} versions";
        }

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListViewItem { Tag: Entry e } && !ReferenceEquals(e, selected))
                ShowDetails(e);
        };
        searchBox.TextChanged += (_, _) => Rebuild();
        preCheck.Checked += (_, _) => Rebuild();
        preCheck.Unchecked += (_, _) => Rebuild();
        patchCheck.Checked += (_, _) => Rebuild();
        patchCheck.Unchecked += (_, _) => Rebuild();

        void PreviewCustom()
        {
            var v = Normalize(customBox.Text);
            if (v.Length == 0) return;
            var existing = entries.FirstOrDefault(e => SameVersion(e.Version, v));
            if (existing is not null)
            {
                searchBox.Text = "";
                selected = null;
                ShowDetails(existing);
                Rebuild();
                return;
            }
            list.SelectedItem = null;
            ShowDetails(new Entry { Version = v, IsCustom = true });
        }
        customButton.Click += (_, _) => PreviewCustom();
        customBox.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter) { PreviewCustom(); args.Handled = true; }
        };

        // Initial state: catalog versions, current selection pre-selected.
        var initial = entries.FirstOrDefault(e => SameVersion(e.Version, tool.SelectedVersion)) ?? entries[0];
        ShowDetails(initial);
        Rebuild();

        // Live history fills in while the dialog is open.
        if (ToolVersionHistoryService.CanFetchVersionHistory(tool))
        {
            sourceText.Text = "Loading the vendor's full release history…";
            _ = LoadLiveAsync();
        }
        else
        {
            sourceRing.IsActive = false;
            sourceRing.Visibility = Visibility.Collapsed;
            sourceText.Text = tool.SupportsVersionTargeting
                ? "This vendor has no release feed we can read — showing the catalog's versions. Type any other version below."
                : "This vendor serves one always-latest installer link, so only the latest version can be downloaded here.";
            if (!string.IsNullOrWhiteSpace(tool.Homepage))
            {
                archiveLink.Content = "Vendor site";
                archiveLink.NavigateUri = new Uri(tool.Homepage);
                archiveLink.Visibility = Visibility.Visible;
            }
        }

        async Task LoadLiveAsync()
        {
            ToolVersionHistory? history = null;
            try
            {
                history = await ToolVersionHistoryService.GetVersionHistoryAsync(tool, loadCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (loadCts.IsCancellationRequested) return;

            sourceRing.IsActive = false;
            sourceRing.Visibility = Visibility.Collapsed;
            if (history is null)
            {
                sourceText.Text = "Couldn't reach the vendor's release feed — showing the catalog's versions. You can still type a version below.";
                return;
            }

            foreach (var rel in history.Releases)
            {
                var existing = entries.FirstOrDefault(e => SameVersion(e.Version, rel.Version));
                if (existing is null)
                {
                    entries.Add(new Entry
                    {
                        Version = Normalize(rel.Version),
                        Date = rel.PublishedAt,
                        IsPrerelease = rel.IsPrerelease,
                        Release = rel,
                        Label = rel.TagName.Contains("LTS") ? "LTS" : null
                    });
                }
                else
                {
                    existing.Release = rel;
                    existing.Date ??= rel.PublishedAt;
                    existing.IsPrerelease = rel.IsPrerelease;
                    if (rel.TagName.Contains("LTS")) existing.Label = "LTS";
                }
            }

            var stable = history.Releases.Count(r => !r.IsPrerelease);
            sourceText.Text = $"{history.Releases.Count} releases ({stable} stable) from {history.SourceName}.";
            if (history.SourceUrl is not null)
            {
                archiveLink.NavigateUri = new Uri(history.SourceUrl);
                archiveLink.Visibility = Visibility.Visible;
            }

            Rebuild();
            // Re-evaluate the open selection now that it may carry an exact asset/checksum.
            if (selected is not null && !selected.IsCustom)
            {
                var sel = selected;
                selected = null;
                ShowDetails(sel);
            }
        }

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowThemedAsync();
        }
        finally
        {
            loadCts.Cancel();
            probeCts?.Cancel();
        }

        if (result == ContentDialogResult.Secondary)
        {
            tool.SetVersion(tool.OriginalVersion);
            return true;
        }
        if (result != ContentDialogResult.Primary || selected is null) return false;

        var target = Resolve(selected);
        if (selected.IsLatest)
        {
            tool.SetVersion(tool.OriginalVersion);
            return true;
        }

        string? sha = null;
        if (selected.Release is not null)
        {
            using var shaCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { sha = await ToolVersionHistoryService.ResolveChecksumAsync(selected.Release, shaCts.Token); }
            catch (OperationCanceledException) { }
            if (sha is null && selected.Release.HasChecksum)
            {
                ActivityLogService.Warn(tool.Name,
                    $"Couldn't fetch the vendor checksum for v{selected.Version}; the download won't be hash-verified.");
            }
        }

        tool.SetVersionWithAsset(selected.Version, target.Url, target.FileName, sha);
        ActivityLogService.Info(tool.Name,
            $"Pinned to v{selected.Version} ({target.FileName})" + (sha is null ? "" : " with SHA-256 verification") + ".");
        return true;
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    private static UIElement BuildRow(Entry e, ToolDefinition tool, Brush secondary)
    {
        var grid = new Grid { Padding = new Thickness(0, 4, 0, 4), ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        left.Children.Add(new TextBlock { Text = $"v{e.Version}", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (e.IsLatest) left.Children.Add(Badge("Latest", "AccentFillColorDefaultBrush", "TextOnAccentFillColorPrimaryBrush"));
        if (e.Label is not null) left.Children.Add(Badge(e.Label, "SystemFillColorSuccessBackgroundBrush", "TextFillColorPrimaryBrush"));
        if (e.IsPrerelease) left.Children.Add(Badge("Pre-release", "SystemFillColorCautionBackgroundBrush", "TextFillColorPrimaryBrush"));
        if (SameVersion(e.Version, tool.SelectedVersion) && !e.IsLatest)
            left.Children.Add(Badge("Selected", "SystemFillColorAttentionBackgroundBrush", "TextFillColorPrimaryBrush"));
        if (e.Release?.HasChecksum == true || (e.IsLatest && !string.IsNullOrWhiteSpace(tool.OriginalSha256)))
        {
            left.Children.Add(new FontIcon
            {
                Glyph = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeBrushHelper.GetBrush("SystemFillColorSuccessBrush")
            });
        }
        grid.Children.Add(left);

        var right = new TextBlock
        {
            Text = e.Date?.ToLocalTime().ToString("MMM d, yyyy") ?? (e.InCatalog ? "catalog" : ""),
            Foreground = secondary,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private static Border Badge(string text, string bgKey, string fgKey) => new()
    {
        Background = ThemeBrushHelper.GetBrush(bgKey),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1, 6, 1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 12, Foreground = ThemeBrushHelper.GetBrush(fgKey) }
    };

    private static void SetLine(FontIcon icon, TextBlock text, string glyph, string brushKey, string message)
    {
        icon.Glyph = glyph;
        icon.Foreground = ThemeBrushHelper.GetBrush(brushKey);
        icon.Visibility = Visibility.Visible;
        text.Text = message;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} B"
    };

    private static string Normalize(string? v)
        => (v ?? "").Replace("(Latest)", "").Trim().TrimStart('v', 'V').Trim();

    private static bool SameVersion(string a, string b)
        => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static string MinorKey(string v)
    {
        var m = Regex.Match(v, @"^\d+(\.\d+)?");
        return m.Success ? m.Value : v;
    }

    /// <summary>Orders by numeric version segments, then stable before pre-release.</summary>
    private sealed class VersionOrder : IComparer<Entry>
    {
        public static readonly VersionOrder Instance = new();

        public int Compare(Entry? x, Entry? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var a = Regex.Matches(x.Version, @"\d+").Select(m => long.TryParse(m.Value, out var n) ? n : 0).ToArray();
            var b = Regex.Matches(y.Version, @"\d+").Select(m => long.TryParse(m.Value, out var n) ? n : 0).ToArray();
            // Compare only the leading numeric core (1.2.3) before any pre-release suffix.
            var coreA = CoreLength(x.Version);
            var coreB = CoreLength(y.Version);
            for (var i = 0; i < Math.Max(coreA, coreB); i++)
            {
                var l = i < coreA && i < a.Length ? a[i] : 0;
                var r = i < coreB && i < b.Length ? b[i] : 0;
                if (l != r) return l.CompareTo(r);
            }
            // Same core: a final release ranks above its pre-releases.
            if (x.IsPrerelease != y.IsPrerelease) return x.IsPrerelease ? -1 : 1;
            var dateCmp = Nullable.Compare(x.Date, y.Date);
            if (dateCmp != 0) return dateCmp;
            return string.Compare(x.Version, y.Version, StringComparison.OrdinalIgnoreCase);
        }

        private static int CoreLength(string v)
        {
            var m = Regex.Match(v, @"^\d+(\.\d+)*");
            return m.Success ? m.Value.Split('.').Length : 0;
        }
    }
}
