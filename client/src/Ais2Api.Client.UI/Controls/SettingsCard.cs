// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// One row of a Windows 11 settings list: an icon, a header with an optional description and a control
/// on the right. Sizes follow the Windows Community Toolkit SettingsCard: below
/// <see cref="StackWidth"/> the control moves under the text, and below <see cref="NoIconWidth"/> the
/// icon goes too. With <see cref="IsClickEnabled"/> the whole card is a button that runs
/// <see cref="Button.Command"/> and shows <see cref="ActionIcon"/> (a chevron by default).
/// </summary>
[PseudoClasses(StackedPseudoClass, NoIconPseudoClass, ClickablePseudoClass)]
public class SettingsCard : Button
{
    /// <summary>Width below which the control moves under the text.</summary>
    public const double StackWidth = 476;

    /// <summary>Width below which a stacked card also drops its icon.</summary>
    public const double NoIconWidth = 286;

    private const string StackedPseudoClass = ":stacked";
    private const string NoIconPseudoClass = ":no-icon";
    private const string ClickablePseudoClass = ":clickable";

    public static readonly StyledProperty<string?> HeaderProperty =
        AvaloniaProperty.Register<SettingsCard, string?>(nameof(Header));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<SettingsCard, string?>(nameof(Description));

    /// <summary>Icon name from Icons.axaml.</summary>
    public static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<SettingsCard, string?>(nameof(Icon));

    /// <summary>Custom header in place of the icon, header and description texts, such as an avatar with two lines.</summary>
    public static readonly StyledProperty<object?> HeaderContentProperty =
        AvaloniaProperty.Register<SettingsCard, object?>(nameof(HeaderContent));

    /// <summary>Always puts the control under the text, for wide controls such as text boxes.</summary>
    public static readonly StyledProperty<bool> IsStackedProperty =
        AvaloniaProperty.Register<SettingsCard, bool>(nameof(IsStacked));

    /// <summary>Makes the whole card clickable, with hover and pressed states and the action icon.</summary>
    public static readonly StyledProperty<bool> IsClickEnabledProperty =
        AvaloniaProperty.Register<SettingsCard, bool>(nameof(IsClickEnabled));

    /// <summary>Icon at the right edge of a clickable card.</summary>
    public static readonly StyledProperty<string?> ActionIconProperty =
        AvaloniaProperty.Register<SettingsCard, string?>(nameof(ActionIcon), "chevron_right");

    /// <summary>A problem with the setting's value, shown in the critical color under the card's text and control.</summary>
    public static readonly StyledProperty<string?> ErrorTextProperty =
        AvaloniaProperty.Register<SettingsCard, string?>(nameof(ErrorText));

    /// <summary>Optional short badge shown next to <see cref="Header"/>, for example a restart notice.</summary>
    public static readonly StyledProperty<string?> BadgeTextProperty =
        AvaloniaProperty.Register<SettingsCard, string?>(nameof(BadgeText));

    /// <summary>Semantic tone of <see cref="BadgeText"/>; defaults to caution.</summary>
    public static readonly StyledProperty<SemanticTone> BadgeToneProperty =
        AvaloniaProperty.Register<SettingsCard, SemanticTone>(nameof(BadgeTone), SemanticTone.Caution);

    private double _width = double.PositiveInfinity;

    static SettingsCard()
    {
        FocusableProperty.OverrideDefaultValue<SettingsCard>(false);
    }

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

    public object? HeaderContent
    {
        get => GetValue(HeaderContentProperty);
        set => SetValue(HeaderContentProperty, value);
    }

    public bool IsStacked
    {
        get => GetValue(IsStackedProperty);
        set => SetValue(IsStackedProperty, value);
    }

    public bool IsClickEnabled
    {
        get => GetValue(IsClickEnabledProperty);
        set => SetValue(IsClickEnabledProperty, value);
    }

    public string? ActionIcon
    {
        get => GetValue(ActionIconProperty);
        set => SetValue(ActionIconProperty, value);
    }

    public string? ErrorText
    {
        get => GetValue(ErrorTextProperty);
        set => SetValue(ErrorTextProperty, value);
    }

    public string? BadgeText
    {
        get => GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    public SemanticTone BadgeTone
    {
        get => GetValue(BadgeToneProperty);
        set => SetValue(BadgeToneProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsStackedProperty)
        {
            UpdateLayoutClasses();
        }
        else if (change.Property == IsClickEnabledProperty)
        {
            bool clickable = change.GetNewValue<bool>();
            PseudoClasses.Set(ClickablePseudoClass, clickable);
            Focusable = clickable;
        }
    }

    // Cards listed in a SettingsExpander (directly or through an item template) become its rows; the
    // expander's own header card does not.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SettingsExpander? expander = this.FindAncestorOfType<SettingsExpander>();
        bool isItem = expander is not null && !ReferenceEquals(TemplatedParent, expander);
        if (isItem && !Classes.Contains(SettingsExpander.ItemClass))
        {
            Classes.Add(SettingsExpander.ItemClass);
        }
        else if (!isItem)
        {
            Classes.Remove(SettingsExpander.ItemClass);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _width = e.NewSize.Width;
        UpdateLayoutClasses();
    }

    // A card that is not clickable is a plain container: it neither takes the pointer nor the keyboard
    // from the controls inside it.
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (IsClickEnabled)
        {
            base.OnPointerPressed(e);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (IsClickEnabled)
        {
            base.OnPointerReleased(e);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsClickEnabled)
        {
            base.OnKeyDown(e);
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (IsClickEnabled)
        {
            base.OnKeyUp(e);
        }
    }

    protected override void OnClick()
    {
        if (IsClickEnabled)
        {
            base.OnClick();
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        IsClickEnabled ? base.OnCreateAutomationPeer() : new ControlAutomationPeer(this);

    private void UpdateLayoutClasses()
    {
        bool stacked = IsStacked || _width < StackWidth;
        PseudoClasses.Set(StackedPseudoClass, stacked);
        PseudoClasses.Set(NoIconPseudoClass, stacked && _width < NoIconWidth);
    }
}
