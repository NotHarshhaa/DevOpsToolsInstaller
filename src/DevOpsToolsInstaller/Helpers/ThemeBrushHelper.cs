using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace DevOpsToolsInstaller.Helpers;

/// <summary>
/// Resolves theme-aware resources against the app's active <see cref="ElementTheme"/>
/// rather than relying solely on <see cref="Application.Current"/> top-level lookup,
/// which ignores in-app <see cref="FrameworkElement.RequestedTheme"/> overrides.
/// </summary>
public static class ThemeBrushHelper
{
    public static ElementTheme CurrentTheme
    {
        get
        {
            if (App.MainWindowInstance?.Content is FrameworkElement fe)
            {
                return fe.ActualTheme;
            }
            return Application.Current.RequestedTheme == ApplicationTheme.Light
                ? ElementTheme.Light
                : ElementTheme.Dark;
        }
    }

    public static Brush GetBrush(string key, Brush? fallback = null)
    {
        if (TryGetBrushFromDictionary(Application.Current.Resources, key, CurrentTheme, out var brush))
        {
            return brush;
        }

        if (Application.Current.Resources.TryGetValue(key, out var raw) && raw is Brush direct)
        {
            return direct;
        }

        return fallback ?? new SolidColorBrush(Colors.Transparent);
    }

    private static bool TryGetBrushFromDictionary(
        ResourceDictionary dict,
        string key,
        ElementTheme theme,
        out Brush brush)
    {
        var themeKey = theme == ElementTheme.Light ? "Light" : "Default";
        if (dict.ThemeDictionaries.TryGetValue(themeKey, out var tdObj) && tdObj is ResourceDictionary td)
        {
            if (td.TryGetValue(key, out var themedVal) && themedVal is Brush b)
            {
                brush = b;
                return true;
            }
        }

        // Fallback to "Dark" key if app doesn't define under "Default"
        if (theme != ElementTheme.Light &&
            dict.ThemeDictionaries.TryGetValue("Dark", out var darkObj) && darkObj is ResourceDictionary darkTd &&
            darkTd.TryGetValue(key, out var darkVal) && darkVal is Brush db)
        {
            brush = db;
            return true;
        }

        // Search merged dictionaries (styles, WinUI resources) in reverse load order
        for (int i = dict.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (TryGetBrushFromDictionary(dict.MergedDictionaries[i], key, theme, out brush))
            {
                return true;
            }
        }

        if (dict.TryGetValue(key, out var val) && val is Brush localBrush)
        {
            brush = localBrush;
            return true;
        }

        brush = null!;
        return false;
    }
}
