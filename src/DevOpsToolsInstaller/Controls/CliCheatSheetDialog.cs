using System;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using DevOpsToolsInstaller.Helpers;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller.Controls;

/// <summary>
/// Standalone Quick Runner & CLI Cheat-Sheet dialog reachable from Ctrl+K
/// Command Palette for any catalog tool.
/// </summary>
public static class CliCheatSheetDialog
{
    public static async Task ShowAsync(XamlRoot xamlRoot, ToolDefinition tool)
    {
        if (xamlRoot is null) return;

        var root = new StackPanel { Spacing = 10, MinWidth = 560, MaxWidth = 640 };

        root.Children.Add(new TextBlock
        {
            Text = $"Common {tool.Name} commands. Copy any snippet, preview safe checks inline, or launch an interactive terminal.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Foreground = ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
        });

        var outputBorder = new Border
        {
            Background = ThemeBrushHelper.GetBrush("LayerFillColorAltBrush"),
            BorderBrush = ThemeBrushHelper.GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12, 8, 12, 8),
            Visibility = Visibility.Collapsed
        };

        var outputText = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        outputBorder.Child = new ScrollViewer
        {
            MaxHeight = 170,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = outputText
        };

        var listStack = new StackPanel { Spacing = 8 };
        foreach (var recipe in CliCheatSheetService.GetRecipes(tool))
        {
            listStack.Children.Add(BuildRecipeCard(recipe, outputBorder, outputText));
        }

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = 290,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listStack
        });

        root.Children.Add(outputBorder);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = $"{tool.Name} — CLI Cheat-Sheet & Quick Runner",
            Content = root,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close
        };
        // The default 548px limit cuts off the right edge of this content.
        dialog.Resources["ContentDialogMaxWidth"] = 740.0;

        await dialog.ShowThemedAsync();
    }

    public static Border BuildRecipeCard(CliRecipe recipe, Border outputContainer, TextBlock outputText)
    {
        var card = new Border
        {
            Background = ThemeBrushHelper.GetBrush("CardBackgroundFillColorSecondaryBrush"),
            BorderBrush = ThemeBrushHelper.GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12, 10, 12, 10)
        };

        var grid = new Grid { RowSpacing = 6, ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(new TextBlock
        {
            Text = recipe.Title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13
        });
        header.Children.Add(new TextBlock
        {
            Text = recipe.Description,
            FontSize = 12,
            Foreground = ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetRow(header, 0);
        Grid.SetColumn(header, 0);
        grid.Children.Add(header);

        var cmdBox = new Border
        {
            Background = ThemeBrushHelper.GetBrush("LayerFillColorAltBrush"),
            BorderBrush = ThemeBrushHelper.GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 5, 8, 5)
        };
        cmdBox.Child = new TextBlock
        {
            Text = recipe.Command,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            IsTextSelectionEnabled = true,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetRow(cmdBox, 1);
        Grid.SetColumn(cmdBox, 0);
        grid.Children.Add(cmdBox);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        var copyBtn = new Button
        {
            Padding = new Thickness(8, 5, 8, 5),
            Content = new FontIcon { Glyph = "\uE8C8", FontSize = 12 }
        };
        ToolTipService.SetToolTip(copyBtn, "Copy command to clipboard");
        copyBtn.Click += (_, _) =>
        {
            try
            {
                var dp = new DataPackage();
                dp.SetText(recipe.Command);
                Clipboard.SetContent(dp);
            }
            catch { }
        };
        actions.Children.Add(copyBtn);

        if (recipe.CanRunPreview)
        {
            var runBtn = new Button
            {
                Padding = new Thickness(10, 5, 10, 5),
                Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children =
                    {
                        new FontIcon { Glyph = "\uE768", FontSize = 12 },
                        new TextBlock { Text = "Run", FontSize = 12, FontWeight = FontWeights.SemiBold }
                    }
                }
            };
            ToolTipService.SetToolTip(runBtn, "Execute command and preview output below");
            runBtn.Click += async (_, _) =>
            {
                runBtn.IsEnabled = false;
                outputContainer.Visibility = Visibility.Visible;
                outputText.Text = $"> {recipe.Command}\nRunning…";
                try
                {
                    var res = await CliCheatSheetService.RunPreviewAsync(recipe.Command);
                    outputText.Text = $"> {recipe.Command}  (exit {res.ExitCode}, {res.ElapsedMs} ms)\n\n{res.Output}";
                }
                finally
                {
                    runBtn.IsEnabled = true;
                }
            };
            actions.Children.Add(runBtn);
        }

        var termBtn = new Button
        {
            Padding = new Thickness(8, 5, 8, 5),
            Content = new FontIcon { Glyph = "\uE756", FontSize = 12 }
        };
        ToolTipService.SetToolTip(termBtn, "Open & run in Windows Terminal / PowerShell");
        termBtn.Click += (_, _) => CliCheatSheetService.LaunchInTerminal(recipe.Command);
        actions.Children.Add(termBtn);

        Grid.SetRow(actions, 0);
        Grid.SetRowSpan(actions, 2);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        card.Child = grid;
        return card;
    }
}
