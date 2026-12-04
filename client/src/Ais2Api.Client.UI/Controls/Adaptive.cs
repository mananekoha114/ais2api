// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace Ais2Api.Client.UI.Controls;

/// <summary>Which layout of an <see cref="Adaptive"/> container shows an element.</summary>
public enum AdaptiveShow
{
    /// <summary>Both layouts.</summary>
    Always,

    /// <summary>Only while no enclosing container is narrow.</summary>
    Wide,

    /// <summary>Only while an enclosing container is narrow.</summary>
    Narrow,
}

/// <summary>
/// Width breakpoints for any control (a CSS container query): <c>c:Adaptive.NarrowWidth="640"</c> marks
/// the control narrow while it is narrower than 640 DIPs, and <c>c:Adaptive.MediumWidth</c> is an
/// optional wider breakpoint for dropping secondary columns before the narrow layout takes over. The
/// control must take its width from its parent (stretch), or the layout it switches to could switch it
/// back.
/// </summary>
/// <remarks>
/// <para>
/// A narrow container gets the <c>narrow</c> class, and it and everything inside it get
/// <see cref="IsNarrowProperty"/> (an inherited property; likewise <c>medium</c> and
/// <see cref="IsMediumProperty"/>). Elements inside test the property on themselves or their parent,
/// as in <c>StackPanel.row-quota[(c|Adaptive.IsNarrow)=True]</c> or
/// <c>Grid.toolbar[(c|Adaptive.IsNarrow)=True] &gt; TextBox</c>, and
/// <c>c:Adaptive.ShowWhen="Narrow"</c> or <c>"Wide"</c> shows an element in one layout only.
/// </para>
/// <para>
/// Do not write <c>.narrow X</c>: a descendant selector whose ancestor part has no type watches the
/// classes of every ancestor of every element of type X, which made each control of the app several
/// kilobytes heavier and its styling slower.
/// </para>
/// </remarks>
public static class Adaptive
{
    public const string NarrowClass = "narrow";
    public const string MediumClass = "medium";

    public static readonly AttachedProperty<double> NarrowWidthProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("NarrowWidth", typeof(Adaptive), double.NaN);

    public static readonly AttachedProperty<double> MediumWidthProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("MediumWidth", typeof(Adaptive), double.NaN);

    /// <summary>Whether the control is in a narrow container (or is one). Set by the containers; inherited.</summary>
    public static readonly AttachedProperty<bool> IsNarrowProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsNarrow", typeof(Adaptive), inherits: true);

    /// <summary>Whether the control is in a container below its medium breakpoint (or is one). Inherited.</summary>
    public static readonly AttachedProperty<bool> IsMediumProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsMedium", typeof(Adaptive), inherits: true);

    /// <summary>
    /// Shows the control in the wide or the narrow layout only. It sets IsVisible with the priority of a
    /// style trigger, so a local IsVisible value (or binding) on the same control would override it.
    /// </summary>
    public static readonly AttachedProperty<AdaptiveShow> ShowWhenProperty =
        AvaloniaProperty.RegisterAttached<Control, AdaptiveShow>("ShowWhen", typeof(Adaptive));

    // The IsVisible value ShowWhen set, removed before it sets the next one.
    private static readonly AttachedProperty<IDisposable?> ShownValueProperty =
        AvaloniaProperty.RegisterAttached<Control, IDisposable?>("ShownValue", typeof(Adaptive));

    static Adaptive()
    {
        NarrowWidthProperty.Changed.AddClassHandler<Control>(OnBreakpointChanged);
        MediumWidthProperty.Changed.AddClassHandler<Control>(OnBreakpointChanged);
        ShowWhenProperty.Changed.AddClassHandler<Control>(static (control, _) => ApplyShowWhen(control));
        IsNarrowProperty.Changed.AddClassHandler<Control>(static (control, _) => ApplyShowWhen(control));
    }

    public static double GetNarrowWidth(Control control) => control.GetValue(NarrowWidthProperty);

    public static void SetNarrowWidth(Control control, double value) => control.SetValue(NarrowWidthProperty, value);

    public static double GetMediumWidth(Control control) => control.GetValue(MediumWidthProperty);

    public static void SetMediumWidth(Control control, double value) => control.SetValue(MediumWidthProperty, value);

    public static bool GetIsNarrow(Control control) => control.GetValue(IsNarrowProperty);

    public static bool GetIsMedium(Control control) => control.GetValue(IsMediumProperty);

    public static AdaptiveShow GetShowWhen(Control control) => control.GetValue(ShowWhenProperty);

    public static void SetShowWhen(Control control, AdaptiveShow value) => control.SetValue(ShowWhenProperty, value);

    private static void OnBreakpointChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        control.SizeChanged -= OnSizeChanged;
        if (double.IsNaN(GetNarrowWidth(control)) && double.IsNaN(GetMediumWidth(control)))
        {
            Mark(control, NarrowClass, IsNarrowProperty, false);
            Mark(control, MediumClass, IsMediumProperty, false);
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
        // unset (NaN) breakpoint are false, so that state stays off.
        if (width > 0)
        {
            Mark(control, NarrowClass, IsNarrowProperty, width < GetNarrowWidth(control));
            Mark(control, MediumClass, IsMediumProperty, width < GetMediumWidth(control));
        }
    }

    private static void Mark(Control control, string className, AttachedProperty<bool> property, bool on)
    {
        control.Classes.Set(className, on);
        if (on)
        {
            control.SetValue(property, true);
        }
        else
        {
            // A wide container inside a narrow one is still in a narrow container.
            control.ClearValue(property);
        }
    }

    private static void ApplyShowWhen(Control control)
    {
        AdaptiveShow when = GetShowWhen(control);
        if (when == AdaptiveShow.Always && control.GetValue(ShownValueProperty) is null)
        {
            return;
        }

        control.GetValue(ShownValueProperty)?.Dispose();
        control.ClearValue(ShownValueProperty);
        if (when != AdaptiveShow.Always)
        {
            bool visible = (when == AdaptiveShow.Narrow) == GetIsNarrow(control);
            control.SetValue(ShownValueProperty, control.SetValue(Visual.IsVisibleProperty, visible, BindingPriority.StyleTrigger));
        }
    }
}
