// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// One setting row (Fluent SettingsCard): an optional icon, a header and description, and the
/// setting's control (the content) on the right. The card is <c>:stacked</c>, with the control under
/// the text, when <see cref="IsStacked"/> is set or the card is narrower than <see cref="StackWidth"/>.
/// </summary>
[PseudoClasses(StackedPseudoClass)]
public class SettingsCard : ContentControl
{
    /// <summary>Width below which the control moves under the text.</summary>
    public const double StackWidth = 520;

    private const string StackedPseudoClass = ":stacked";

    public static readonly StyledProperty<string?> HeaderProperty =
        AvaloniaProperty.Register<SettingsCard, string?>(nameof(Header));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<SettingsCard, string?>(nameof(Description));

    /// <summary>Icon name from Icons.axaml.</summary>
    public static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<SettingsCard, string?>(nameof(Icon));

    /// <summary>Always puts the control under the text, for wide controls such as text boxes.</summary>
    public static readonly StyledProperty<bool> IsStackedProperty =
        AvaloniaProperty.Register<SettingsCard, bool>(nameof(IsStacked));

    private bool _narrow;

    public string? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public bool IsStacked
    {
        get => GetValue(IsStackedProperty);
        set => SetValue(IsStackedProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsStackedProperty)
        {
            UpdateStacked();
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _narrow = e.NewSize.Width < StackWidth;
        UpdateStacked();
    }

    private void UpdateStacked() => PseudoClasses.Set(StackedPseudoClass, IsStacked || _narrow);
}
