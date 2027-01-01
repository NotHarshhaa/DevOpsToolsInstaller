using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using DevOpsToolsInstaller.Helpers;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller.Controls;

/// <summary>
/// Interactive dialog that scans any local project/repository folder for build,
/// container, IaC, CI/CD, and cloud files, shows detected stacks, and installs
/// missing DevOps tools in one click.
/// </summary>
public static class RepoScannerDialog
{
    public static async Task ShowAsync(XamlRoot xamlRoot, MainWindow mw, string? initialFolder = null)
    {
        if (xamlRoot is null) return;

        await mw.EnsureCatalogLoadedAsync();

        var startFolder = !string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder)
            ? initialFolder
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var root = new StackPanel { Spacing = 12, MinWidth = 600, MaxWidth = 680 };

        root.Children.Add(new TextBlock
        {
            Text = "Scan a local repository for Cargo.toml, Dockerfile, Chart.yaml, *.tf, .github/workflows, go.mod, or devtools.json and install missing toolchain dependencies.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Foreground = ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
        });

        // Folder selector row
        var pathRow = new Grid { ColumnSpacing = 8 };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var folderBox = new TextBox
        {
            Text = startFolder,
            PlaceholderText = "Select or paste path to a local project repository...",
            FontFamily = new FontFamily("Cascadia Mono, Consolas")
        };
        Grid.SetColumn(folderBox, 0);
        pathRow.Children.Add(folderBox);

        var browseBtn = new Button { Content = "Browse…" };
        Grid.SetColumn(browseBtn, 1);
        pathRow.Children.Add(browseBtn);

        var scanBtn = new Button
        {
            Content = "Scan Repo",
            Style = (Style)Application.Current.Resources["AccentButtonStyle"]
        };
        Grid.SetColumn(scanBtn, 2);
        pathRow.Children.Add(scanBtn);

        root.Children.Add(pathRow);

        var statusBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = false,
            Severity = InfoBarSeverity.Informational
        };
        root.Children.Add(statusBar);

        var signalsHost = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
        root.Children.Add(signalsHost);

        var listHost = new StackPanel { Spacing = 6 };
        var listScroll = new ScrollViewer
        {
            MaxHeight = 290,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listHost
        };
        root.Children.Add(listScroll);

        var footerGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var installBtn = new Button
        {
            Content = "Install Missing Selected",
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = false
        };
        Grid.SetColumn(installBtn, 0);
        footerGrid.Children.Add(installBtn);

        var catalogBtn = new Button { Content = "Select in Catalog", IsEnabled = false };
        Grid.SetColumn(catalogBtn, 1);
        footerGrid.Children.Add(catalogBtn);

        var exportBtn = new Button { Content = "Export devtools.json", IsEnabled = false };
        Grid.SetColumn(exportBtn, 2);
        footerGrid.Children.Add(exportBtn);

        root.Children.Add(footerGrid);

        RepoScanResult? currentResult = null;
        var checkboxes = new List<(RepoToolRecommendation Item, CheckBox Box)>();

        void UpdateInstallButtonLabel()
        {
            var selectedMissing = checkboxes.Count(c => c.Box.IsChecked == true && !c.Item.IsInstalled);
            installBtn.Content = selectedMissing > 0
                ? $"Install Missing Selected ({selectedMissing})"
                : "All Recommended Installed";
            installBtn.IsEnabled = selectedMissing > 0;
        }

        async Task RunScanAsync()
        {
            var path = folderBox.Text.Trim();
            signalsHost.Children.Clear();
            listHost.Children.Clear();
            checkboxes.Clear();
            installBtn.IsEnabled = false;
            catalogBtn.IsEnabled = false;
            exportBtn.IsEnabled = false;

            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                statusBar.Severity = InfoBarSeverity.Warning;
                statusBar.Title = "Folder not found";
                statusBar.Message = "Enter or browse an existing local project directory.";
                statusBar.IsOpen = true;
                return;
            }

            scanBtn.IsEnabled = false;
            try
            {
                statusBar.Severity = InfoBarSeverity.Informational;
                statusBar.Title = "Scanning…";
                statusBar.Message = $"Inspecting manifests and config files in {path}";
                statusBar.IsOpen = true;

                currentResult = await RepoScannerService.ScanAsync(path, mw.Tools);

                if (currentResult.Signals.Count == 0)
                {
                    statusBar.Severity = InfoBarSeverity.Informational;
                    statusBar.Title = "No DevOps project files detected";
                    statusBar.Message = $"Checked '{currentResult.ProjectName}' (depth 3). Try selecting the root folder containing Cargo.toml, Dockerfile, *.tf, Chart.yaml, or workflows.";
                    return;
                }

                statusBar.Severity = currentResult.MissingCount > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
                statusBar.Title = $"{currentResult.ProjectName}: {DevOpsToolsInstaller.Helpers.Plural.Count(currentResult.Recommendations.Count, "recommended tool")}";
                statusBar.Message = currentResult.MissingCount > 0
                    ? $"{currentResult.MissingCount} missing on this workstation, {currentResult.InstalledCount} already installed."
                    : "All detected tools for this repository are already installed.";

                foreach (var sig in currentResult.Signals.DistinctBy(s => s.Evidence, StringComparer.OrdinalIgnoreCase).Take(10))
                {
                    var chip = new Border
                    {
                        Background = ThemeBrushHelper.GetBrush("CustomAccentBadgeBackgroundBrush"),
                        BorderBrush = ThemeBrushHelper.GetBrush("CustomAccentBadgeBorderBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(7, 2, 7, 2)
                    };
                    chip.Child = new TextBlock
                    {
                        Text = $"{sig.Ecosystem}: {sig.Evidence}",
                        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                        FontSize = 12,
                        Foreground = ThemeBrushHelper.GetBrush("CustomAccentBadgeTextBrush")
                    };
                    signalsHost.Children.Add(chip);
                }

                foreach (var rec in currentResult.Recommendations)
                {
                    var card = new Border
                    {
                        Background = ThemeBrushHelper.GetBrush("CardBackgroundFillColorSecondaryBrush"),
                        BorderBrush = ThemeBrushHelper.GetBrush("CardStrokeColorDefaultBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(10, 8, 10, 8)
                    };

                    var row = new Grid { ColumnSpacing = 10 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var cb = new CheckBox
                    {
                        IsChecked = !rec.IsInstalled,
                        MinWidth = 0,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    cb.Checked += (_, _) => UpdateInstallButtonLabel();
                    cb.Unchecked += (_, _) => UpdateInstallButtonLabel();
                    Grid.SetColumn(cb, 0);
                    row.Children.Add(cb);
                    checkboxes.Add((rec, cb));

                    var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
                    textCol.Children.Add(new TextBlock
                    {
                        Text = rec.Tool.NameWithVersion,
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 13
                    });
                    textCol.Children.Add(new TextBlock
                    {
                        Text = rec.Reason,
                        FontSize = 12,
                        Foreground = ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush"),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    Grid.SetColumn(textCol, 1);
                    row.Children.Add(textCol);

                    var statusBadge = new Border
                    {
                        Background = ThemeBrushHelper.GetBrush(rec.IsInstalled
                            ? "CustomSuccessBadgeBackgroundBrush"
                            : "CustomWarningBadgeBackgroundBrush"),
                        BorderBrush = ThemeBrushHelper.GetBrush(rec.IsInstalled
                            ? "CustomSuccessBadgeBorderBrush"
                            : "CustomWarningBadgeBorderBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(7, 2, 7, 2),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    statusBadge.Child = new TextBlock
                    {
                        Text = rec.IsInstalled ? "Installed" : "Missing",
                        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeBrushHelper.GetBrush(rec.IsInstalled
                            ? "CustomSuccessBadgeTextBrush"
                            : "CustomWarningBadgeTextBrush")
                    };
                    Grid.SetColumn(statusBadge, 2);
                    row.Children.Add(statusBadge);

                    card.Child = row;
                    listHost.Children.Add(card);
                }

                UpdateInstallButtonLabel();
                catalogBtn.IsEnabled = currentResult.Recommendations.Count > 0;
                exportBtn.IsEnabled = currentResult.Recommendations.Count > 0;
            }
            catch (Exception ex)
            {
                statusBar.Severity = InfoBarSeverity.Error;
                statusBar.Title = "Scan failed";
                statusBar.Message = ex.Message;
                statusBar.IsOpen = true;
            }
            finally
            {
                scanBtn.IsEnabled = true;
            }
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Project & Repo Auto-Detector",
            Content = root,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close
        };
        // The default 548px limit cuts off the right edge of this content.
        dialog.Resources["ContentDialogMaxWidth"] = 740.0;

        browseBtn.Click += async (_, _) =>
        {
            var picker = new FolderPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(mw);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
            picker.FileTypeFilter.Add("*");

            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                folderBox.Text = folder.Path;
                await RunScanAsync();
            }
        };

        scanBtn.Click += async (_, _) => await RunScanAsync();

        installBtn.Click += (_, _) =>
        {
            var targets = checkboxes
                .Where(c => c.Box.IsChecked == true && !c.Item.IsInstalled)
                .Select(c => c.Item.Tool)
                .ToList();

            if (targets.Count == 0) return;

            foreach (var tool in targets)
            {
                if (!mw.DownloadQueue.Contains(tool))
                {
                    mw.DownloadQueue.Add(tool);
                }
            }

            if (DownloadSchedulerService.IsOffPeakActive)
            {
                foreach (var tool in targets)
                {
                    tool.Status = ToolStatus.Scheduled;
                    tool.Progress = 0;
                }
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var dlFolder = DownloadService.DefaultDownloadsFolder;
                        await mw.DownloadSvc.DownloadBatchAsync(targets, dlFolder, maxConcurrency: 3);
                        foreach (var tool in targets.Where(t => t.Status == ToolStatus.Downloaded))
                        {
                            var res = ArtifactService.Perform(tool, dlFolder);
                            if (res.Success && tool.Kind != ArtifactKind.Installer)
                            {
                                UiDispatcher.Run(() => tool.IsInstalled = true);
                            }
                        }
                        ToastService.Show(
                            "Repo toolchain ready",
                            $"Processed {DevOpsToolsInstaller.Helpers.Plural.Count(targets.Count, "detected project tool")}.",
                            NoteKind.Success);
                    }
                    catch (Exception ex)
                    {
                        ActivityLogService.Error("RepoScanner", $"Batch install failed: {ex.Message}");
                    }
                });
            }

            dialog.Hide();
            mw.NavigateTo("Downloads");
        };

        catalogBtn.Click += (_, _) =>
        {
            if (currentResult is null) return;
            var ids = checkboxes
                .Where(c => c.Box.IsChecked == true)
                .Select(c => c.Item.Tool.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var tool in mw.Tools)
            {
                tool.IsSelected = ids.Contains(tool.Id);
            }

            dialog.Hide();
            mw.NavigateTo("Catalog");
        };

        exportBtn.Click += (_, _) =>
        {
            if (currentResult is null) return;
            try
            {
                var manifest = new ProjectManifest
                {
                    Project = currentResult.ProjectName,
                    Tools = currentResult.Recommendations.Select(r => new ProjectManifestTool
                    {
                        Id = r.Tool.Id,
                        Version = string.IsNullOrWhiteSpace(r.Tool.Version) ? "latest" : r.Tool.Version
                    }).ToList()
                };

                var outPath = Path.Combine(currentResult.FolderPath, ProjectManifestService.ManifestFileName);
                var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(outPath, json);

                statusBar.Severity = InfoBarSeverity.Success;
                statusBar.Title = "Manifest exported";
                statusBar.Message = $"Saved {DevOpsToolsInstaller.Helpers.Plural.Count(manifest.Tools.Count, "tool")} to {outPath}";
                ActivityLogService.Success("RepoScanner", $"Exported {ProjectManifestService.ManifestFileName} to {outPath}");
            }
            catch (Exception ex)
            {
                statusBar.Severity = InfoBarSeverity.Error;
                statusBar.Title = "Export failed";
                statusBar.Message = ex.Message;
            }
        };

        _ = RunScanAsync();
        await dialog.ShowThemedAsync();
    }
}
