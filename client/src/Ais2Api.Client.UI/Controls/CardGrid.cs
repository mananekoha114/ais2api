// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Grid of equal-width cells (WebUI <c>.card-grid</c>, CSS <c>repeat(auto-fill, minmax(min, 1fr))</c>):
/// as many columns as fit at <see cref="MinItemWidth"/>, or exactly <see cref="Columns"/> when set.
/// With <see cref="BalanceRows"/> the children are spread evenly over the rows they need (5 tiles in 4
/// columns become 3 + 2 instead of 4 + 1). Children fill the cells row by row; each row is as tall as
/// its tallest child, which stretches the others so tiles in a row line up.
/// </summary>
public class CardGrid : Panel
{
    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<CardGrid, double>(nameof(MinItemWidth), 260);

    /// <summary>Fixed column count; 0 (the default) fits as many as <see cref="MinItemWidth"/> allows.</summary>
    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<CardGrid, int>(nameof(Columns), 0, coerce: static (_, value) => Math.Max(0, value));

    /// <summary>Uses the fewest columns that keep the same number of rows, so rows hold even counts.</summary>
    public static readonly StyledProperty<bool> BalanceRowsProperty =
        AvaloniaProperty.Register<CardGrid, bool>(nameof(BalanceRows));

    public static readonly StyledProperty<double> ColumnSpacingProperty =
        AvaloniaProperty.Register<CardGrid, double>(nameof(ColumnSpacing), 12);

    public static readonly StyledProperty<double> RowSpacingProperty =
        AvaloniaProperty.Register<CardGrid, double>(nameof(RowSpacing), 12);

    static CardGrid()
    {
        AffectsMeasure<CardGrid>(MinItemWidthProperty, ColumnsProperty, BalanceRowsProperty, ColumnSpacingProperty, RowSpacingProperty);
    }

    public double MinItemWidth
    {
        get => GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public int Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public bool BalanceRows
    {
        get => GetValue(BalanceRowsProperty);
        set => SetValue(BalanceRowsProperty, value);
    }

    public double ColumnSpacing
    {
        get => GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public double RowSpacing
    {
        get => GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    /// <summary>Column count for an available width and the visible children.</summary>
    public int ColumnCountFor(double width) => ColumnCountFor(width, VisibleChildren().Count);

    private int ColumnCountFor(double width, int count)
    {
        if (Columns > 0)
        {
            return Columns;
        }

        if (double.IsInfinity(width) || double.IsNaN(width))
        {
            return Math.Max(1, count);
        }

        double min = Math.Max(1, MinItemWidth);
        int columns = Math.Max(1, (int)Math.Floor((width + ColumnSpacing) / (min + ColumnSpacing)));
        if (BalanceRows && count > 0)
        {
            int rows = (count + columns - 1) / columns;
            columns = (count + rows - 1) / rows;
        }

        return columns;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        List<Control> visible = VisibleChildren();
        if (visible.Count == 0)
        {
            return default;
        }

        int columns = ColumnCountFor(availableSize.Width, visible.Count);
        double cellWidth = CellWidth(availableSize.Width, columns);
        double height = 0;
        double widest = 0;
        for (int start = 0; start < visible.Count; start += columns)
        {
            double rowHeight = 0;
            for (int i = start; i < Math.Min(start + columns, visible.Count); i++)
            {
                visible[i].Measure(new Size(cellWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, visible[i].DesiredSize.Height);
                widest = Math.Max(widest, visible[i].DesiredSize.Width);
            }

            height += rowHeight + (start > 0 ? RowSpacing : 0);
        }

        int used = Math.Min(columns, visible.Count);
        double width = double.IsInfinity(availableSize.Width)
            ? (widest * used) + (ColumnSpacing * (used - 1))
            : availableSize.Width;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        List<Control> visible = VisibleChildren();
        int columns = ColumnCountFor(finalSize.Width, visible.Count);
        double cellWidth = CellWidth(finalSize.Width, columns);
        double y = 0;
        for (int start = 0; start < visible.Count; start += columns)
        {
            int end = Math.Min(start + columns, visible.Count);
            double rowHeight = 0;
            for (int i = start; i < end; i++)
            {
                rowHeight = Math.Max(rowHeight, visible[i].DesiredSize.Height);
            }

            for (int i = start; i < end; i++)
            {
                double x = (i - start) * (cellWidth + ColumnSpacing);
                visible[i].Arrange(new Rect(x, y, cellWidth, rowHeight));
            }

            y += rowHeight + RowSpacing;
        }

        return finalSize;
    }

    // auto-fill keeps empty tracks, so a short last row keeps the cell width instead of stretching.
    private double CellWidth(double width, int columns) =>
        double.IsInfinity(width) || double.IsNaN(width)
            ? double.PositiveInfinity
            : Math.Max(0, (width - (ColumnSpacing * (columns - 1))) / columns);

    private List<Control> VisibleChildren()
    {
        var visible = new List<Control>(Children.Count);
        foreach (Control child in Children)
        {
            if (child.IsVisible)
            {
                visible.Add(child);
            }
        }

        return visible;
    }
}
