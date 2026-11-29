// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Themes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// A Fluent System Icon from Icons.axaml by name (WebUI FIcon), 16px by default and colored by the
/// inherited foreground. The icon is drawn on its 20px design grid scaled to the control, so it keeps
/// the grid's padding; <c>PathIcon</c> would stretch each shape to fill the box instead.
/// </summary>
public class FluentIcon : Control
{
    /// <summary>Size of the icon design grid, in icon units.</summary>
    public const double GridSize = 20;

    /// <summary>Size used when no width or height is set.</summary>
    public const double DefaultSize = 16;

    /// <summary>Icon name from Icons.axaml, such as <c>home</c> or <c>timer</c>.</summary>
    public static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<FluentIcon, string?>(nameof(Icon));

    /// <summary>Uses the filled style when the icon has one, as for selected navigation items.</summary>
    public static readonly StyledProperty<bool> IsFilledProperty =
        AvaloniaProperty.Register<FluentIcon, bool>(nameof(IsFilled));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<FluentIcon>();

    private Geometry? _geometry;
    private bool _resolved;

    static FluentIcon()
    {
        AffectsRender<FluentIcon>(IconProperty, IsFilledProperty, ForegroundProperty);

        // Centered by default so that an icon without a size stays 16px instead of filling its slot.
        HorizontalAlignmentProperty.OverrideDefaultValue<FluentIcon>(HorizontalAlignment.Center);
        VerticalAlignmentProperty.OverrideDefaultValue<FluentIcon>(VerticalAlignment.Center);
    }

    public string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public bool IsFilled
    {
        get => GetValue(IsFilledProperty);
        set => SetValue(IsFilledProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>The geometry drawn for <see cref="Icon"/>, or null when the name is unknown.</summary>
    public Geometry? Geometry
    {
        get
        {
            if (!_resolved)
            {
                _geometry = IconGeometry.Find(Icon, IsFilled);
                _resolved = true;
            }

            return _geometry;
        }
    }

    public override void Render(DrawingContext context)
    {
        double side = Math.Min(Bounds.Width, Bounds.Height);
        if (Geometry is not { } geometry || Foreground is not { } brush || side <= 0)
        {
            return;
        }

        double scale = side / GridSize;
        Matrix transform = Matrix.CreateScale(scale, scale) *
            Matrix.CreateTranslation((Bounds.Width - side) / 2, (Bounds.Height - side) / 2);
        using (context.PushTransform(transform))
        {
            context.DrawGeometry(brush, null, geometry);
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(DefaultSize, DefaultSize);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty || change.Property == IsFilledProperty)
        {
            _resolved = false;
        }
    }
}
