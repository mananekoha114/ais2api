// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// One part of a <see cref="ProportionBar"/>: a name, its amount as a number and as text, its share
/// of the whole as a fraction and as text, and its color slot (0 to 4, or <see cref="OtherSlot"/>).
/// </summary>
public sealed record ProportionSegment(string Label, long Value, string ValueText, double Share, string ShareText, int Slot)
{
    /// <summary>Slot of the part that gathers everything past the named ones.</summary>
    public const int OtherSlot = -1;

    /// <summary>Number of named color slots.</summary>
    public const int SlotCount = 5;

    public bool IsOther => Slot < 0;

    /// <summary>Resource key of the slot's brush (theme dependent, see Tokens.axaml).</summary>
    public static string BrushKey(int slot) =>
        slot is >= 0 and < SlotCount ? $"Ais.Series{slot + 1}Brush" : "Ais.SeriesOtherBrush";
}

/// <summary>
/// A thin segmented bar: one whole split into parts whose widths follow their values, with a 2px gap
/// between parts and fully rounded ends on each (the dataviz "thin segmented bar"). The bar is 8px
/// tall inside a 16px hover target; hovering a part shows its name, amount and share. Parts at zero
/// draw nothing. Colors come from the <c>Ais.Series*</c> brushes, so the bar follows the theme.
/// </summary>
public class ProportionBar : Control
{
    public const double BarHeight = 8;
    public const double HitHeight = 16;
    public const double Gap = 2;

    public static readonly StyledProperty<IReadOnlyList<ProportionSegment>?> SegmentsProperty =
        AvaloniaProperty.Register<ProportionBar, IReadOnlyList<ProportionSegment>?>(nameof(Segments));

    private int _hoverIndex = -1;

    static ProportionBar()
    {
        AffectsRender<ProportionBar>(SegmentsProperty);
    }

    public ProportionBar()
    {
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public IReadOnlyList<ProportionSegment>? Segments
    {
        get => GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    /// <summary>
    /// Left edge and width of each part for the given bar width; parts at zero get a zero width and
    /// take no gap. Every visible part is at least 2px wide so a tiny share stays visible.
    /// </summary>
    public static IReadOnlyList<(double X, double Width)> Layout(IReadOnlyList<ProportionSegment> segments, double width)
    {
        var result = new (double X, double Width)[segments.Count];
        long total = 0;
        int visible = 0;
        foreach (ProportionSegment segment in segments)
        {
            if (segment.Value > 0)
            {
                total += segment.Value;
                visible++;
            }
        }

        if (total <= 0 || width <= 0)
        {
            return result;
        }

        double usable = Math.Max(0, width - (Gap * (visible - 1)));
        double x = 0;
        int drawn = 0;
        for (int i = 0; i < segments.Count; i++)
        {
            if (segments[i].Value <= 0)
            {
                result[i] = (x, 0);
                continue;
            }

            drawn++;
            double w = drawn == visible
                ? Math.Max(0, width - x) // the last part ends exactly at the right edge
                : Math.Max(2, usable * segments[i].Value / total);
            result[i] = (x, w);
            x += w + Gap;
        }

        return result;
    }

    public override void Render(DrawingContext context)
    {
        IReadOnlyList<ProportionSegment>? segments = Segments;
        Size size = Bounds.Size;
        if (segments is null || segments.Count == 0 || size.Width <= 0)
        {
            return;
        }

        double top = Math.Max(0, (size.Height - BarHeight) / 2);
        IReadOnlyList<(double X, double Width)> layout = Layout(segments, size.Width);
        for (int i = 0; i < segments.Count; i++)
        {
            (double x, double w) = layout[i];
            if (w <= 0)
            {
                continue;
            }

            IBrush brush = ResolveBrush(this, segments[i].Slot);
            double radius = Math.Min(BarHeight / 2, w / 2);
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(x, top, w, BarHeight), radius));
        }
    }

    /// <summary>The slot's brush in the control's theme; a neutral gray when the resource is missing.</summary>
    public static IBrush ResolveBrush(Control control, int slot) =>
        control.TryFindResource(ProportionSegment.BrushKey(slot), control.ActualThemeVariant, out object? value) && value is IBrush brush
            ? brush
            : Brushes.Gray;

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, HitHeight);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        IReadOnlyList<ProportionSegment>? segments = Segments;
        if (segments is null)
        {
            return;
        }

        double px = e.GetPosition(this).X;
        IReadOnlyList<(double X, double Width)> layout = Layout(segments, Bounds.Width);
        int index = -1;
        for (int i = 0; i < layout.Count; i++)
        {
            // The gap after a part belongs to it, so the pointer never falls between parts.
            if (layout[i].Width > 0 && px >= layout[i].X && px < layout[i].X + layout[i].Width + Gap)
            {
                index = i;
                break;
            }
        }

        if (index == _hoverIndex)
        {
            return;
        }

        _hoverIndex = index;
        ToolTip.SetTip(this, index < 0 ? null : TipText(segments[index]));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hoverIndex = -1;
    }

    /// <summary>The hover text of a part: its name, amount and share.</summary>
    public static string TipText(ProportionSegment segment) =>
        $"{segment.Label} · {segment.ValueText} · {segment.ShareText}";
}

/// <summary>A 10px rounded square in a <see cref="ProportionBar"/> slot color, for legends and table rows.</summary>
public class ProportionSwatch : Control
{
    public const double SwatchSize = 10;

    public static readonly StyledProperty<int> SlotProperty =
        AvaloniaProperty.Register<ProportionSwatch, int>(nameof(Slot));

    static ProportionSwatch()
    {
        AffectsRender<ProportionSwatch>(SlotProperty);
    }

    public ProportionSwatch()
    {
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public int Slot
    {
        get => GetValue(SlotProperty);
        set => SetValue(SlotProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double top = Math.Max(0, (Bounds.Height - SwatchSize) / 2);
        context.DrawRectangle(ProportionBar.ResolveBrush(this, Slot), null, new RoundedRect(new Rect(0, top, SwatchSize, SwatchSize), 2));
    }

    protected override Size MeasureOverride(Size availableSize) => new(SwatchSize, SwatchSize);
}
