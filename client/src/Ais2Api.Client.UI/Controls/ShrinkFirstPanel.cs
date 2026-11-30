// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// A horizontal row whose first child gives way: the other children keep their natural width and the
/// first one, typically a trimmed name, gets the rest, so badges stay right after the name instead
/// of being cut off (a CSS flex row with a shrinking first item). Hidden children take no space.
/// </summary>
public class ShrinkFirstPanel : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<ShrinkFirstPanel, double>(nameof(Spacing), 6);

    static ShrinkFirstPanel()
    {
        AffectsMeasure<ShrinkFirstPanel>(SpacingProperty);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Control? first = FirstVisible();
        double others = 0;
        double height = 0;
        foreach (Control child in Children)
        {
            if (child.IsVisible && child != first)
            {
                child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                others += child.DesiredSize.Width;
                height = Math.Max(height, child.DesiredSize.Height);
            }
        }

        double width = others + Gaps();
        if (first is not null)
        {
            first.Measure(new Size(Math.Max(0, availableSize.Width - width), availableSize.Height));
            width += first.DesiredSize.Width;
            height = Math.Max(height, first.DesiredSize.Height);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control? first = FirstVisible();
        double others = 0;
        foreach (Control child in Children)
        {
            if (child.IsVisible && child != first)
            {
                others += child.DesiredSize.Width;
            }
        }

        double x = 0;
        foreach (Control child in Children)
        {
            if (!child.IsVisible)
            {
                continue;
            }

            double width = child == first
                ? Math.Min(child.DesiredSize.Width, Math.Max(0, finalSize.Width - others - Gaps()))
                : child.DesiredSize.Width;
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width + Spacing;
        }

        return finalSize;
    }

    /// <summary>The first child when it is visible; only the first child shrinks.</summary>
    private Control? FirstVisible() => Children.Count > 0 && Children[0].IsVisible ? Children[0] : null;

    private double Gaps()
    {
        int visible = 0;
        foreach (Control child in Children)
        {
            visible += child.IsVisible ? 1 : 0;
        }

        return Math.Max(0, visible - 1) * Spacing;
    }
}
