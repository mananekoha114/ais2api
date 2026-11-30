// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// A settings card that expands into a group of related settings, after the Windows Community Toolkit
/// SettingsExpander: clicking the header card toggles <see cref="IsExpanded"/>, and the items (usually
/// <see cref="SettingsCard"/>s) are listed under it, indented past the header icon and divided by lines.
/// <see cref="Content"/> sits on the right of the header card, before the chevron.
/// </summary>
[TemplatePart(HeaderPartName, typeof(SettingsCard))]
[PseudoClasses(ExpandedPseudoClass)]
public class SettingsExpander : ItemsControl
{
    public const string HeaderPartName = "PART_Header";

    /// <summary>Class given to <see cref="SettingsCard"/> items so the theme lays them out as group rows.</summary>
    public const string ItemClass = "expander-item";

    private const string ExpandedPseudoClass = ":expanded";

    public static readonly StyledProperty<string?> HeaderProperty =
        AvaloniaProperty.Register<SettingsExpander, string?>(nameof(Header));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<SettingsExpander, string?>(nameof(Description));

    /// <summary>Icon name from Icons.axaml.</summary>
    public static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<SettingsExpander, string?>(nameof(Icon));

    /// <summary>Control on the right of the header card.</summary>
    public static readonly StyledProperty<object?> ContentProperty =
        AvaloniaProperty.Register<SettingsExpander, object?>(nameof(Content));

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<SettingsExpander, bool>(nameof(IsExpanded), defaultBindingMode: BindingMode.TwoWay);

    private SettingsCard? _header;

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

    public object? Content
    {
        get => GetValue(ContentProperty);
        set => SetValue(ContentProperty, value);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_header is not null)
        {
            _header.Click -= OnHeaderClick;
        }

        _header = e.NameScope.Find<SettingsCard>(HeaderPartName);
        if (_header is not null)
        {
            _header.Click += OnHeaderClick;
        }

        PseudoClasses.Set(ExpandedPseudoClass, IsExpanded);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsExpandedProperty)
        {
            PseudoClasses.Set(ExpandedPseudoClass, change.GetNewValue<bool>());
        }
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if ((item ?? container) is SettingsCard card && !card.Classes.Contains(ItemClass))
        {
            card.Classes.Add(ItemClass);
        }
    }

    private void OnHeaderClick(object? sender, RoutedEventArgs e)
    {
        IsExpanded = !IsExpanded;
        e.Handled = true;
    }
}
