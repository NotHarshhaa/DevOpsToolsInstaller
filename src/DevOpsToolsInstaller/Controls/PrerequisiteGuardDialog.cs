using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using DevOpsToolsInstaller.Helpers;
using DevOpsToolsInstaller.Models;
using DevOpsToolsInstaller.Services;

namespace DevOpsToolsInstaller.Controls;

public enum PrerequisiteDecision
{
    InstallWithPrerequisites,
    InstallTargetOnly,
    Cancel
}

/// <summary>
/// Prompts the user when a selected tool has missing CLI prerequisites, offering
/// one-click bundled installation alongside the target tool.
/// </summary>
public static class PrerequisiteGuardDialog
{
    public static async Task<PrerequisiteDecision> PromptAsync(
        XamlRoot xamlRoot,
        ToolDefinition target,
        IReadOnlyList<ToolPrerequisite> missing)
    {
        if (xamlRoot is null || missing.Count == 0)
        {
            return PrerequisiteDecision.InstallTargetOnly;
        }

        var root = new StackPanel { Spacing = 10, MaxWidth = 520 };
        root.Children.Add(new TextBlock
        {
            Text = $"{target.Name} works alongside {missing.Count} prerequisite tool{(missing.Count == 1 ? "" : "s")} that {(missing.Count == 1 ? "is" : "are")} not yet installed on this workstation:",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Foreground = ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
        });

        var list = new StackPanel { Spacing = 6 };
        foreach (var item in missing)
        {
            var card = new Border
            {
                Background = ThemeBrushHelper.GetBrush("CardBackgroundFillColorSecondaryBrush"),
                BorderBrush = ThemeBrushHelper.GetBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(12, 8, 12, 8)
            };

            var col = new StackPanel { Spacing = 2 };
            col.Children.Add(new TextBlock
            {
                Text = item.Tool.NameWithVersion,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13
            });
            col.Children.Add(new TextBlock
            {
                Text = item.Reason,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeBrushHelper.GetBrush("TextFillColorSecondaryBrush")
            });
            card.Child = col;
            list.Children.Add(card);
        }

        root.Children.Add(list);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = $"Missing Prerequisites for {target.Name}",
            Content = root,
            PrimaryButtonText = $"Install All ({missing.Count + 1})",
            SecondaryButtonText = $"Only {target.Name}",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dialog.ShowThemedAsync();
        return result switch
        {
            ContentDialogResult.Primary => PrerequisiteDecision.InstallWithPrerequisites,
            ContentDialogResult.Secondary => PrerequisiteDecision.InstallTargetOnly,
            _ => PrerequisiteDecision.Cancel
        };
    }
}
