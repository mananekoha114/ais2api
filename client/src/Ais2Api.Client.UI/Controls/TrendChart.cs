// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Ais2Api.Client.Core.Formatting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;

namespace Ais2Api.Client.UI.Controls;

/// <summary>One bar of a <see cref="TrendChart"/>: its axis label, its hover text (value first) and its value.</summary>
public sealed record TrendPoint(string AxisLabel, string TipText, double Value);

/// <summary>How a <see cref="TrendChart"/> labels its value axis.</summary>
public enum TrendValueFormat
{
    /// <summary>Counts, compact from 10,000 (1.2万, 12K).</summary>
    Count,

    /// <summary>Nano-dollars shown as US dollars.</summary>
    NanoDollars,
}

/// <summary>Where a bar sits: the bar itself and the slot around it that takes the pointer.</summary>
public readonly record struct TrendBar(double X, double Y, double Width, double Height, double SlotX, double SlotWidth)
{
    public double Center => X + (Width / 2);
}

/// <summary>The plot area, the axis ticks, every bar and how many slots one axis label covers.</summary>
public sealed record TrendChartLayout(
    double PlotLeft,
    double PlotTop,
    double PlotRight,
    double PlotBottom,
    IReadOnlyList<double> Ticks,
    IReadOnlyList<TrendBar> Bars,
    int LabelEvery);

/// <summary>
/// A single-series bar chart for usage over time (the dataviz bar spec): bars at most 24px wide with
/// a 2px gap and a 4px rounded top, square at the baseline, over hairline grid lines at clean ticks
/// from zero. Values label the left axis and every few slots label the bottom one. Hovering a slot
/// shades it and shows its tip. A single series needs no legend; the page names it. Brushes come
/// from the control theme, so the chart follows the app theme.
/// </summary>
public class TrendChart : Control
{
    public const double AxisBand = 24;
    public const double TopPadding = 8;
    public const double RightPadding = 8;
    public const double MaxBarWidth = 24;
    public const double BarGap = 2;
    public const double BarRadius = 4;
    public const double LabelSize = 12;

    /// <summary>The room one bottom label needs; labels skip slots to keep it.</summary>
    public const double LabelSpacing = 44;

    public static readonly StyledProperty<IReadOnlyList<TrendPoint>?> PointsProperty =
        AvaloniaProperty.Register<TrendChart, IReadOnlyList<TrendPoint>?>(nameof(Points));

    public static readonly StyledProperty<TrendValueFormat> ValueFormatProperty =
        AvaloniaProperty.Register<TrendChart, TrendValueFormat>(nameof(ValueFormat));

    public static readonly StyledProperty<IBrush?> BarBrushProperty =
        AvaloniaProperty.Register<TrendChart, IBrush?>(nameof(BarBrush));

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<TrendChart, IBrush?>(nameof(GridBrush));

    public static readonly StyledProperty<IBrush?> LabelBrushProperty =
        AvaloniaProperty.Register<TrendChart, IBrush?>(nameof(LabelBrush));

    public static readonly StyledProperty<IBrush?> HoverBrushProperty =
        AvaloniaProperty.Register<TrendChart, IBrush?>(nameof(HoverBrush));

    private sealed record AxisLabelRender(FormattedText Label, double X, double Y);

    private sealed class RenderCache
    {
        public required IReadOnlyList<TrendPoint> Points { get; init; }
        public required int PointCount { get; init; }
        public required Size Size { get; init; }
        public required TrendValueFormat ValueFormat { get; init; }
        public required IBrush LabelBrush { get; init; }
        public required IBrush GridBrush { get; init; }
        public required FontFamily FontFamily { get; init; }
        public required CultureInfo Culture { get; init; }
        public required TrendChartLayout Layout { get; init; }
        public required FormattedText[] TickTexts { get; init; }
        public required AxisLabelRender[] AxisLabels { get; init; }
        public required Pen GridPen { get; init; }
    }

    private TrendChartLayout? _layout;
    private RenderCache? _renderCache;
    private int _hoverIndex = -1;

    internal int CacheRebuildCount { get; private set; }

    static TrendChart()
    {
        AffectsRender<TrendChart>(PointsProperty, ValueFormatProperty, BarBrushProperty, GridBrushProperty, LabelBrushProperty, HoverBrushProperty);
    }

    public IReadOnlyList<TrendPoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public TrendValueFormat ValueFormat
    {
        get => GetValue(ValueFormatProperty);
        set => SetValue(ValueFormatProperty, value);
    }

    public IBrush? BarBrush
    {
        get => GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }

    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public IBrush? LabelBrush
    {
        get => GetValue(LabelBrushProperty);
        set => SetValue(LabelBrushProperty, value);
    }

    public IBrush? HoverBrush
    {
        get => GetValue(HoverBrushProperty);
        set => SetValue(HoverBrushProperty, value);
    }

    /// <summary>The slot under the pointer, or -1.</summary>
    public int HoverIndex => _hoverIndex;

    /// <summary>
    /// Clean ticks from zero up to at least <paramref name="max"/>, stepping by 1, 2, 2.5 or 5 times a
    /// power of ten (never below 1, the values are counts). Only zero when there is nothing to show.
    /// </summary>
    public static IReadOnlyList<double> NiceTicks(double max, int count = 4)
    {
        if (!(max > 0) || double.IsInfinity(max))
        {
            return [0];
        }

        double raw = max / count;
        double power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double[] multipliers = power < 10 ? [1, 2, 5, 10] : [1, 2, 2.5, 5, 10];
        double step = 10 * power;
        foreach (double multiplier in multipliers)
        {
            if (multiplier * power >= raw)
            {
                step = multiplier * power;
                break;
            }
        }

        step = Math.Max(1, step);
        var ticks = new List<double> { 0 };
        while (ticks[^1] < max)
        {
            double next = ticks.Count * step;
            if (double.IsInfinity(next))
            {
                break; // the bars clamp to the top of the plot
            }

            ticks.Add(next);
        }

        return ticks;
    }

    /// <summary>The text of a value-axis tick.</summary>
    public static string FormatTick(double value, TrendValueFormat format)
    {
        // Double to long saturates, so huge ticks stay readable.
        long whole = (long)Math.Round(value);
        return format == TrendValueFormat.NanoDollars ? GatewayFormatters.FormatDollars(whole) : GatewayFormatters.FormatCompact(whole);
    }

    /// <summary>
    /// Lays the bars out in a <paramref name="width"/> × <paramref name="height"/> control whose value
    /// labels take <paramref name="gutter"/> on the left. Missing, negative and NaN values draw nothing;
    /// any other value is at least 2px tall so it stays visible.
    /// </summary>
    public static TrendChartLayout Layout(IReadOnlyList<TrendPoint> points, double width, double height, double gutter)
    {
        ArgumentNullException.ThrowIfNull(points);
        double max = 0;
        foreach (TrendPoint point in points)
        {
            max = Math.Max(max, Sanitize(point.Value));
        }

        IReadOnlyList<double> ticks = NiceTicks(max);
        double top = ticks[^1] > 0 ? ticks[^1] : 1;
        double left = Math.Max(0, gutter);
        double right = Math.Max(left + 1, width - RightPadding);
        double plotTop = TopPadding;
        double bottom = Math.Max(plotTop + 1, height - AxisBand);
        double plotHeight = bottom - plotTop;
        double slotWidth = (right - left) / Math.Max(1, points.Count);
        double barWidth = Math.Max(1, Math.Min(MaxBarWidth, slotWidth - BarGap));
        var bars = new TrendBar[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            double value = Sanitize(points[i].Value);
            double barHeight = value > 0 ? Math.Min(plotHeight, Math.Max(2, value / top * plotHeight)) : 0;
            double slotX = left + (i * slotWidth);
            bars[i] = new TrendBar(slotX + ((slotWidth - barWidth) / 2), bottom - barHeight, barWidth, barHeight, slotX, slotWidth);
        }

        int labelEvery = Math.Max(1, (int)Math.Ceiling(LabelSpacing / slotWidth));
        return new TrendChartLayout(left, plotTop, right, bottom, ticks, bars, labelEvery);
    }

    /// <summary>The slot that holds a horizontal position, or -1 outside the plot.</summary>
    public static int SlotAt(TrendChartLayout layout, double x)
    {
        ArgumentNullException.ThrowIfNull(layout);
        for (int i = 0; i < layout.Bars.Count; i++)
        {
            TrendBar bar = layout.Bars[i];
            if (x >= bar.SlotX && x < bar.SlotX + bar.SlotWidth)
            {
                return i;
            }
        }

        return -1;
    }

    public override void Render(DrawingContext context)
    {
        IReadOnlyList<TrendPoint>? points = Points;
        Size size = Bounds.Size;
        if (points is null || points.Count == 0 || size.Width <= 0 || size.Height <= 0)
        {
            _layout = null;
            _renderCache = null;
            return;
        }

        // Transparent fill makes the gaps between bars take the pointer too.
        context.FillRectangle(Brushes.Transparent, new Rect(size));
        FontFamily fontFamily = TextElement.GetFontFamily(this);
        IBrush labelBrush = LabelBrush ?? Brushes.Gray;
        IBrush gridBrush = GridBrush ?? Brushes.LightGray;
        CultureInfo culture = CultureInfo.CurrentUICulture;
        TrendValueFormat valueFormat = ValueFormat;

        RenderCache cache = GetOrBuildRenderCache(points, size, valueFormat, labelBrush, gridBrush, fontFamily, culture);
        TrendChartLayout layout = cache.Layout;
        _layout = layout;

        double top = layout.Ticks[^1] > 0 ? layout.Ticks[^1] : 1;
        for (int i = 0; i < layout.Ticks.Count; i++)
        {
            double y = Math.Round(layout.PlotBottom - (layout.Ticks[i] / top * (layout.PlotBottom - layout.PlotTop))) + 0.5;
            context.DrawLine(cache.GridPen, new Point(layout.PlotLeft, y), new Point(layout.PlotRight, y));
            FormattedText label = cache.TickTexts[i];
            context.DrawText(label, new Point(layout.PlotLeft - 8 - label.Width, y - (label.Height / 2)));
        }

        if (_hoverIndex >= 0 && _hoverIndex < layout.Bars.Count && HoverBrush is { } hover)
        {
            TrendBar slot = layout.Bars[_hoverIndex];
            context.FillRectangle(hover, new Rect(slot.SlotX, layout.PlotTop, slot.SlotWidth, layout.PlotBottom - layout.PlotTop));
        }

        IBrush barBrush = BarBrush ?? Brushes.SteelBlue;
        for (int i = 0; i < layout.Bars.Count; i++)
        {
            TrendBar bar = layout.Bars[i];
            if (bar.Height > 0)
            {
                double r = Math.Min(BarRadius, Math.Min(bar.Width / 2, bar.Height));
                var corner = new Vector(r, r);
                context.DrawRectangle(barBrush, null, new RoundedRect(new Rect(bar.X, bar.Y, bar.Width, bar.Height), corner, corner, default, default));
            }
        }

        foreach (AxisLabelRender axisLabel in cache.AxisLabels)
        {
            context.DrawText(axisLabel.Label, new Point(axisLabel.X, axisLabel.Y));
        }
    }

    private RenderCache GetOrBuildRenderCache(
        IReadOnlyList<TrendPoint> points,
        Size size,
        TrendValueFormat valueFormat,
        IBrush labelBrush,
        IBrush gridBrush,
        FontFamily fontFamily,
        CultureInfo culture)
    {
        if (_renderCache is { } cached &&
            ReferenceEquals(cached.Points, points) &&
            cached.PointCount == points.Count &&
            cached.Size == size &&
            cached.ValueFormat == valueFormat &&
            ReferenceEquals(cached.LabelBrush, labelBrush) &&
            ReferenceEquals(cached.GridBrush, gridBrush) &&
            Equals(cached.FontFamily, fontFamily) &&
            Equals(cached.Culture, culture))
        {
            return cached;
        }

        var typeface = new Typeface(fontFamily);
        FormattedText CreateText(string text) =>
            new(text, culture, FlowDirection.LeftToRight, typeface, LabelSize, labelBrush);

        double max = points.Max(static p => Sanitize(p.Value));
        IReadOnlyList<double> niceTicks = NiceTicks(max);
        var tickTexts = new FormattedText[niceTicks.Count];
        double maxTickWidth = 0;
        for (int i = 0; i < niceTicks.Count; i++)
        {
            FormattedText tickText = CreateText(FormatTick(niceTicks[i], valueFormat));
            tickTexts[i] = tickText;
            if (tickText.Width > maxTickWidth)
            {
                maxTickWidth = tickText.Width;
            }
        }

        double gutter = Math.Max(24, maxTickWidth + 8);
        TrendChartLayout layout = Layout(points, size.Width, size.Height, gutter);

        var axisLabels = new List<AxisLabelRender>((layout.Bars.Count / layout.LabelEvery) + 1);
        for (int i = 0; i < layout.Bars.Count; i += layout.LabelEvery)
        {
            TrendBar bar = layout.Bars[i];
            FormattedText label = CreateText(points[i].AxisLabel);
            double x = Math.Clamp(bar.Center - (label.Width / 2), 0, Math.Max(0, size.Width - label.Width));
            double y = layout.PlotBottom + ((AxisBand - label.Height) / 2);
            axisLabels.Add(new AxisLabelRender(label, x, y));
        }

        var next = new RenderCache
        {
            Points = points,
            PointCount = points.Count,
            Size = size,
            ValueFormat = valueFormat,
            LabelBrush = labelBrush,
            GridBrush = gridBrush,
            FontFamily = fontFamily,
            Culture = culture,
            Layout = layout,
            TickTexts = tickTexts,
            AxisLabels = [.. axisLabels],
            GridPen = new Pen(gridBrush, 1),
        };

        _renderCache = next;
        CacheRebuildCount++;
        return next;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, 200);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PointsProperty)
        {
            _renderCache = null;
            SetHover(-1);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        SetHover(_layout is null ? -1 : SlotAt(_layout, e.GetPosition(this).X));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(-1);
    }

    private void SetHover(int index)
    {
        IReadOnlyList<TrendPoint>? points = Points;
        if (points is null || index >= points.Count)
        {
            index = -1;
        }

        if (index == _hoverIndex)
        {
            return;
        }

        _hoverIndex = index;
        ToolTip.SetTip(this, index < 0 ? null : points![index].TipText);
        InvalidateVisual();
    }

    private static double Sanitize(double value) => double.IsNaN(value) || value < 0 ? 0 : value;
}
