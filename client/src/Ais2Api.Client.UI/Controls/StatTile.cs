// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Avalonia;
using Avalonia.Controls.Primitives;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Key figure tile (WebUI StatTile): label and optional icon, a large value, and an optional status
/// badge and caption. Add the <c>compact</c> class for the smaller value used in phone KPI rows.
/// </summary>
public class StatTile : TemplatedControl
{
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<StatTile, string?>(nameof(Label));

    public static readonly StyledProperty<string?> ValueProperty =
        AvaloniaProperty.Register<StatTile, string?>(nameof(Value));

    public static readonly StyledProperty<string?> CaptionProperty =
        AvaloniaProperty.Register<StatTile, string?>(nameof(Caption));

    public static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<StatTile, string?>(nameof(Icon));

    public static readonly StyledProperty<string?> StatusTextProperty =
        AvaloniaProperty.Register<StatTile, string?>(nameof(StatusText));

    public static readonly StyledProperty<SemanticTone> StatusToneProperty =
        AvaloniaProperty.Register<StatTile, SemanticTone>(nameof(StatusTone), SemanticTone.Neutral);

    public static readonly StyledProperty<string?> StatusIconProperty =
        AvaloniaProperty.Register<StatTile, string?>(nameof(StatusIcon));

    public string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string? StatusText
    {
        get => GetValue(StatusTextProperty);
        set => SetValue(StatusTextProperty, value);
    }

    public SemanticTone StatusTone
    {
        get => GetValue(StatusToneProperty);
        set => SetValue(StatusToneProperty, value);
    }

    public string? StatusIcon
    {
        get => GetValue(StatusIconProperty);
        set => SetValue(StatusIconProperty, value);
    }
}
