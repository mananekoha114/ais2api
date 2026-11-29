// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Small trend line over the control's bounds, optionally with a filled area underneath, for live
/// figures such as tokens per second. The vertical range starts at zero unless values go negative.
/// Collections that raise change notifications redraw as they change.
/// </summary>
public class Sparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<Sparkline, IReadOnlyList<double>?>(nameof(Values));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<Sparkline, double>(nameof(StrokeThickness), 1.5);

    /// <summary>Top of the vertical range; NaN (the default) uses the largest value.</summary>
    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<Sparkline, double>(nameof(Maximum), double.NaN);

    private INotifyCollectionChanged? _observed;
    private bool _attached;

    static Sparkline()
    {
        AffectsRender<Sparkline>(ValuesProperty, StrokeProperty, FillProperty, StrokeThicknessProperty, MaximumProperty);
    }

    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        IReadOnlyList<double>? values = Values;
        Size size = Bounds.Size;
        if (values is null || values.Count < 2 || size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        double minimum = Math.Min(0, values.Min());
        double maximum = double.IsNaN(Maximum) ? values.Max() : Maximum;
        if (maximum <= minimum)
        {
            maximum = minimum + 1;
        }

        // Keep the stroke inside the bounds at the top and bottom.
        double inset = StrokeThickness / 2;
        double usableHeight = Math.Max(0, size.Height - StrokeThickness);
        double step = size.Width / (values.Count - 1);
        Point PointAt(int index)
        {
            double ratio = (Math.Clamp(values[index], minimum, maximum) - minimum) / (maximum - minimum);
            return new Point(index * step, inset + (usableHeight * (1 - ratio)));
        }

        if (Fill is { } fill)
        {
            var area = new StreamGeometry();
            using (StreamGeometryContext ctx = area.Open())
            {
                ctx.BeginFigure(new Point(0, size.Height), isFilled: true);
                for (int i = 0; i < values.Count; i++)
                {
                    ctx.LineTo(PointAt(i));
                }

                ctx.LineTo(new Point(size.Width, size.Height));
                ctx.EndFigure(isClosed: true);
            }

            context.DrawGeometry(fill, null, area);
        }

        if (Stroke is { } stroke)
        {
            var line = new StreamGeometry();
            using (StreamGeometryContext ctx = line.Open())
            {
                ctx.BeginFigure(PointAt(0), isFilled: false);
                for (int i = 1; i < values.Count; i++)
                {
                    ctx.LineTo(PointAt(i));
                }

                ctx.EndFigure(isClosed: false);
            }

            context.DrawGeometry(null, new Pen(stroke, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValuesProperty && _attached)
        {
            Observe(Values as INotifyCollectionChanged);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Observe(Values as INotifyCollectionChanged);
    }

    // Unsubscribe while detached so a long-lived view model collection does not keep the control alive.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Observe(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Observe(INotifyCollectionChanged? collection)
    {
        if (ReferenceEquals(collection, _observed))
        {
            return;
        }

        if (_observed is not null)
        {
            _observed.CollectionChanged -= OnCollectionChanged;
        }

        _observed = collection;
        if (collection is not null)
        {
            collection.CollectionChanged += OnCollectionChanged;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();
}
