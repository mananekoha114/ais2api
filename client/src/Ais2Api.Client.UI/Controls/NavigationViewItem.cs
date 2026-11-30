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
/// A page entry of the WinUI NavigationView (WebUI <c>.nav-item</c>): an icon that turns filled and an
/// accent pill when <see cref="IsSelected"/>, and the label in <see cref="ContentControl.Content"/>.
/// The default theme is the pane row; the <c>NavigationTabItemTheme</c> resource renders a bottom tab.
/// </summary>
[PseudoClasses(SelectedPseudoClass)]
public class NavigationViewItem : Button
{
    public const string SelectedPseudoClass = ":selected";

    /// <summary>Icon name from Icons.axaml.</summary>
    public static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<NavigationViewItem, string?>(nameof(Icon));

    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<NavigationViewItem, bool>(nameof(IsSelected));

    public string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public bool IsSelected
    {
        get => GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(NavigationViewItem);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSelectedProperty)
        {
            PseudoClasses.Set(SelectedPseudoClass, IsSelected);
        }
    }
}
