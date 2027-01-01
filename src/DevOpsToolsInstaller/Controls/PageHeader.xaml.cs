using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DevOpsToolsInstaller.Controls;

/// <summary>
/// Shared page header used by every page so titles, badges and left edges line
/// up: a title, an optional count/status badge, an optional subtitle and an
/// optional set of right-aligned actions (<see cref="ActionsContent"/>).
/// Below the wide breakpoint the actions automatically drop onto their own row.
/// </summary>
public sealed partial class PageHeader : UserControl
{
    public PageHeader()
    {
        InitializeComponent();
        Loaded += (_, _) => Apply();
    }

    private string _title = string.Empty;

    /// <summary>Primary page title.</summary>
    public string Title
    {
        get => _title;
        set { _title = value ?? string.Empty; Apply(); }
    }

    private string _subtitle = string.Empty;

    /// <summary>Supporting sentence under the title. Hidden when empty.</summary>
    public string Subtitle
    {
        get => _subtitle;
        set { _subtitle = value ?? string.Empty; Apply(); }
    }

    private string _badgeText = string.Empty;

    /// <summary>Optional count/status badge next to the title. Hidden when empty.</summary>
    public string BadgeText
    {
        get => _badgeText;
        set { _badgeText = value ?? string.Empty; Apply(); }
    }

    private object? _actionsContent;

    /// <summary>Optional right-aligned actions (typically a StackPanel of buttons).</summary>
    public object? ActionsContent
    {
        get => _actionsContent;
        set { _actionsContent = value; Apply(); }
    }

    private void Apply()
    {
        // Property setters can run before the visual tree exists in theory; the
        // Loaded handler re-applies once everything is realized.
        if (TitleText is null) return;

        if (!string.IsNullOrWhiteSpace(_title)) TitleText.Text = _title;

        SubtitleText.Text = _subtitle;
        SubtitleText.Visibility = string.IsNullOrWhiteSpace(_subtitle)
            ? Visibility.Collapsed
            : Visibility.Visible;

        BadgeTextBlock.Text = _badgeText;
        BadgeBorder.Visibility = string.IsNullOrWhiteSpace(_badgeText)
            ? Visibility.Collapsed
            : Visibility.Visible;

        ActionsHost.Content = _actionsContent;
        UpdateActionsPlacement(HeaderGrid.ActualWidth);
    }

    private void HeaderGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateActionsPlacement(e.NewSize.Width);

    /// <summary>
    /// Keeps the actions beside the title while both fit and moves them onto
    /// their own row otherwise. Uses the measured sizes rather than a window
    /// breakpoint because action widths differ a lot between pages.
    /// </summary>
    private void UpdateActionsPlacement(double availableWidth)
    {
        if (availableWidth <= 0 || ActionsHost.Content is null) return;

        var unlimited = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        TitleRow.Measure(unlimited);
        ActionsHost.Measure(unlimited);

        var margin = ActionsHost.Margin.Left + ActionsHost.Margin.Right;
        var needed = TitleRow.DesiredSize.Width + ActionsHost.DesiredSize.Width - margin + HeaderGrid.ColumnSpacing;
        var stacked = needed > availableWidth;

        Grid.SetRow(ActionsHost, stacked ? 1 : 0);
        Grid.SetColumn(ActionsHost, stacked ? 0 : 1);
        Grid.SetColumnSpan(ActionsHost, stacked ? 2 : 1);
        ActionsHost.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ActionsHost.Margin = stacked ? new Thickness(0, 10, 0, 0) : new Thickness(0);
    }
}
