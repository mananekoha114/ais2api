// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Rounded horizontal bar filled to <see cref="Value"/> (0 to 1) over a track, as used by success
/// meters and daily quotas. Its height comes from the control's <c>Height</c>.
/// </summary>
public class MeterBar : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<MeterBar, double>(nameof(Value), coerce: static (_, value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1));

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<MeterBar, IBrush?>(nameof(TrackBrush));

    public static readonly StyledProperty<IBrush?> FillBrushProperty =
        AvaloniaProperty.Register<MeterBar, IBrush?>(nameof(FillBrush));

    static MeterBar()
    {
        AffectsRender<MeterBar>(ValueProperty, TrackBrushProperty, FillBrushProperty);
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush? TrackBrush
    {
        get => GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public IBrush? FillBrush
    {
        get => GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        double radius = bounds.Height / 2;
        if (TrackBrush is { } track)
        {
            context.DrawRectangle(track, null, new RoundedRect(bounds, radius));
        }

        double fillWidth = bounds.Width * Value;
        if (FillBrush is { } fill && fillWidth > 0)
        {
            context.DrawRectangle(fill, null, new RoundedRect(new Rect(0, 0, fillWidth, bounds.Height), Math.Min(radius, fillWidth / 2)));
        }
    }
}
