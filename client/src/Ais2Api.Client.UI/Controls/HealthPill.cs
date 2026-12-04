// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Compact service health indicator for the title bar (WebUI AppShell <c>.health</c>): a status dot and
/// a caption. It is a button, so it can open a flyout with details and service actions.
/// </summary>
[PseudoClasses(TonePseudoClasses.Success, TonePseudoClasses.Caution, TonePseudoClasses.Critical)]
public class HealthPill : Button
{
    public static readonly StyledProperty<SemanticTone> ToneProperty =
        AvaloniaProperty.Register<HealthPill, SemanticTone>(nameof(Tone), SemanticTone.Neutral);

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<HealthPill, string?>(nameof(Text));

    public HealthPill() => TonePseudoClasses.Apply(PseudoClasses, Tone);

    public SemanticTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(HealthPill);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ToneProperty)
        {
            TonePseudoClasses.Apply(PseudoClasses, Tone);
        }
    }
}
