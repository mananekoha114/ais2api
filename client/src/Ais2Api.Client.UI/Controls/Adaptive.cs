// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Width breakpoints for any control: <c>c:Adaptive.NarrowWidth="640"</c> gives the control the
/// <c>narrow</c> class while it is narrower than 640 DIPs, so styles such as
/// <c>.narrow .wide-only</c> can rearrange its content (a CSS container query).
/// <c>c:Adaptive.MediumWidth</c> is an optional wider breakpoint that adds the <c>medium</c> class, for
/// dropping secondary columns before the narrow layout takes over. The control must take its width
/// from its parent (stretch), or the layout it switches to could switch it back.
/// </summary>
public static class Adaptive
{
    public const string NarrowClass = "narrow";
    public const string MediumClass = "medium";

    public static readonly AttachedProperty<double> NarrowWidthProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("NarrowWidth", typeof(Adaptive), double.NaN);

    public static readonly AttachedProperty<double> MediumWidthProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("MediumWidth", typeof(Adaptive), double.NaN);

    static Adaptive()
    {
        NarrowWidthProperty.Changed.AddClassHandler<Control>(OnBreakpointChanged);
        MediumWidthProperty.Changed.AddClassHandler<Control>(OnBreakpointChanged);
    }

    public static double GetNarrowWidth(Control control) => control.GetValue(NarrowWidthProperty);

    public static void SetNarrowWidth(Control control, double value) => control.SetValue(NarrowWidthProperty, value);

    public static double GetMediumWidth(Control control) => control.GetValue(MediumWidthProperty);

    public static void SetMediumWidth(Control control, double value) => control.SetValue(MediumWidthProperty, value);

    private static void OnBreakpointChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        control.SizeChanged -= OnSizeChanged;
        if (double.IsNaN(GetNarrowWidth(control)) && double.IsNaN(GetMediumWidth(control)))
        {
            control.Classes.Set(NarrowClass, false);
            control.Classes.Set(MediumClass, false);
            return;
        }

        control.SizeChanged += OnSizeChanged;
        Update(control, control.Bounds.Width);
    }

    private static void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is Control control)
        {
            Update(control, e.NewSize.Width);
        }
    }

    private static void Update(Control control, double width)
    {
        // Before the first layout the width is 0; stay wide until it is known. Comparisons with an
        // unset (NaN) breakpoint are false, so that class stays off.
        if (width > 0)
        {
            control.Classes.Set(NarrowClass, width < GetNarrowWidth(control));
            control.Classes.Set(MediumClass, width < GetMediumWidth(control));
        }
    }
}
