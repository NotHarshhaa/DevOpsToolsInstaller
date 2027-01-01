using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace DevOpsToolsInstaller.Helpers;

public static class ContentDialogExtensions
{
    /// <summary>
    /// Shows the dialog in the app's own theme. Dialogs open outside the page
    /// tree, so they don't inherit the theme chosen in Settings and would follow
    /// Windows instead. Use this rather than <see cref="ContentDialog.ShowAsync()"/>.
    /// </summary>
    public static IAsyncOperation<ContentDialogResult> ShowThemedAsync(this ContentDialog dialog)
    {
        dialog.RequestedTheme = ThemeBrushHelper.CurrentTheme;
        return dialog.ShowAsync();
    }
}
