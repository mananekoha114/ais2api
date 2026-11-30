// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Avalonia;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// 8px status dot (WebUI <c>.dot</c>) colored by <see cref="Tone"/>. Always pair it with text that
/// states the status.
/// </summary>
[PseudoClasses(TonePseudoClasses.Success, TonePseudoClasses.Caution, TonePseudoClasses.Critical)]
public class StatusDot : TemplatedControl
{
    public static readonly StyledProperty<SemanticTone> ToneProperty =
        AvaloniaProperty.Register<StatusDot, SemanticTone>(nameof(Tone), SemanticTone.Neutral);

    public StatusDot() => TonePseudoClasses.Apply(PseudoClasses, Tone);

    public SemanticTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ToneProperty)
        {
            TonePseudoClasses.Apply(PseudoClasses, Tone);
        }
    }
}
