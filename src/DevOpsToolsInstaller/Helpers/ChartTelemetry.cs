using System.Collections.ObjectModel;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.UI.Xaml;
using SkiaSharp;

namespace DevOpsToolsInstaller.Helpers;

/// <summary>
/// Shared plumbing for the LiveCharts (SkiaSharp/WinUI) sparklines and bar
/// charts. Centralizes accent/theme colors, bounded sample buffers, and
/// series/axis factories so pages never repeat chart styling.
///
/// All charts are fed at or below ~4 samples/second — the download pipeline
/// reports every 400 ms and page timers tick at 250 ms–1 s.
/// </summary>
public static class ChartTelemetry
{
    /// <summary>Samples kept per sparkline before the oldest is dropped.</summary>
    public const int DefaultCapacity = 60;

    /// <summary>Fixed-size ring buffer of chart values.</summary>
    public sealed class BoundedValues : ObservableCollection<ObservableValue>
    {
        private readonly int _capacity;

        public BoundedValues(int capacity = DefaultCapacity) => _capacity = capacity;

        public void Push(double value)
        {
            Add(new ObservableValue(value));
            while (Count > _capacity)
            {
                RemoveAt(0);
            }
        }

        public void ClearSamples() => Clear();
    }

    /// <summary>Active Rust/Cargo accent color as an SKColor.</summary>
    public static SKColor Accent()
    {
        try
        {
            if (ThemeBrushHelper.GetBrush("CustomAccentPrimaryBrush") is Microsoft.UI.Xaml.Media.SolidColorBrush sb &&
                sb.Color.A > 0)
            {
                return new SKColor(sb.Color.R, sb.Color.G, sb.Color.B);
            }
        }
        catch
        {
            // Fall through to Rust terracotta accent.
        }
        return ThemeBrushHelper.CurrentTheme == ElementTheme.Light
            ? new SKColor(0xC2, 0x41, 0x0C)
            : new SKColor(0xDE, 0x5D, 0x2B);
    }

    /// <summary>Axis label / text color for the current theme.</summary>
    public static SKColor TextColor(ElementTheme theme) =>
        theme == ElementTheme.Light
            ? new SKColor(0x57, 0x50, 0x49)
            : new SKColor(0xB5, 0xAC, 0xA3);

    /// <summary>Solid series stroke in the accent color.</summary>
    public static SolidColorPaint AccentStroke(float thickness = 2f) =>
        new(Accent()) { StrokeThickness = thickness };

    /// <summary>Translucent accent area fill (for line sparklines).</summary>
    public static SolidColorPaint AccentFill() =>
        new(new SKColor(Accent().Red, Accent().Green, Accent().Blue, 0x33));

    /// <summary>A sparkline line series (no points, smooth, accent-colored).</summary>
    public static LineSeries<ObservableValue> CreateSparkLine(ObservableCollection<ObservableValue> values) =>
        new()
        {
            Values = values,
            Stroke = AccentStroke(),
            Fill = AccentFill(),
            GeometrySize = 0,
            GeometryFill = null,
            GeometryStroke = null,
            LineSmoothness = 0.7,
            DataPadding = new LiveChartsCore.Drawing.LvcPoint(0, 0.4f),
            AnimationsSpeed = TimeSpan.Zero
        };

    /// <summary>A rounded accent bar series (for per-tool latency).</summary>
    public static ColumnSeries<ObservableValue> CreateBarSeries(ObservableCollection<ObservableValue> values) =>
        new()
        {
            Values = values,
            Fill = AccentFill(),
            Stroke = null,
            MaxBarWidth = 26,
            DataPadding = new LiveChartsCore.Drawing.LvcPoint(0, 0.4f)
        };

    /// <summary>Minimal axes for a sparkline: hidden X, tick-only Y starting at zero.</summary>
    public static Axis[] CreateSparkAxes(ElementTheme theme)
    {
        var text = TextColor(theme);
        return
        [
            new Axis // X — hidden
            {
                IsVisible = false,
                LabelsPaint = null
            },
            new Axis // Y — sparse ticks, no grid clutter
            {
                LabelsPaint = new SolidColorPaint(text),
                TextSize = 10,
                MinLimit = 0,
                ShowSeparatorLines = false,
                SeparatorsPaint = null
            }
        ];
    }

    /// <summary>
    /// Axes for a daily sparkline: sparse date labels along X (so 30 days do not
    /// turn into 30 overlapping labels) and a hidden Y axis — the totals are
    /// shown as text next to the chart.
    /// </summary>
    public static Axis[] CreateDailySparkAxes(string[] labels, ElementTheme theme)
    {
        var text = TextColor(theme);
        return
        [
            new Axis // X — dates, at most one label per week
            {
                Labels = labels,
                LabelsPaint = new SolidColorPaint(text),
                TextSize = 9,
                MinStep = 7,
                ShowSeparatorLines = false,
                SeparatorsPaint = null
            },
            new Axis // Y — hidden
            {
                IsVisible = false,
                LabelsPaint = null
            }
        ];
    }

    /// <summary>Axes for a labeled bar chart (tool names on X, values on Y).</summary>
    public static Axis[] CreateLabeledAxes(string[] labels, ElementTheme theme, double labelsRotation)
    {
        var text = TextColor(theme);
        return
        [
            new Axis // X — tool names
            {
                Labels = labels,
                LabelsPaint = new SolidColorPaint(text),
                TextSize = 10,
                LabelsRotation = labelsRotation,
                ShowSeparatorLines = false,
                SeparatorsPaint = null
            },
            new Axis // Y — values (ms)
            {
                LabelsPaint = new SolidColorPaint(text),
                TextSize = 10,
                MinLimit = 0,
                ShowSeparatorLines = false,
                SeparatorsPaint = null
            }
        ];
    }

    /// <summary>Empty axes (used to hide chart chrome entirely).</summary>
    public static Axis[] HiddenAxes() => [new Axis { IsVisible = false }, new Axis { IsVisible = false }];
}
