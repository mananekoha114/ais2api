// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;

namespace Ais2Api.Client.UI.Controls;

/// <summary>Maps a <see cref="SemanticTone"/> to the <c>:success</c>, <c>:caution</c> and <c>:critical</c> pseudo-classes.</summary>
internal static class TonePseudoClasses
{
    public const string Success = ":success";
    public const string Caution = ":caution";
    public const string Critical = ":critical";

    public static void Apply(IPseudoClasses classes, SemanticTone tone)
    {
        classes.Set(Success, tone == SemanticTone.Success);
        classes.Set(Caution, tone == SemanticTone.Caution);
        classes.Set(Critical, tone == SemanticTone.Critical);
    }
}

/// <summary>How a <see cref="StatusBadge"/> is drawn.</summary>
public enum StatusBadgeAppearance
{
    /// <summary>A tinted pill, for places that need emphasis such as a details header.</summary>
    Filled,

    /// <summary>Just the icon and the text, the tone on the icon only, for lists.</summary>
    Subtle,
}

/// <summary>
/// Pill with an optional filled icon and a short status text (WebUI <c>.badge</c>). The tone sets the
/// colors; the text always states the status, so it never depends on color alone.
/// </summary>
[PseudoClasses(TonePseudoClasses.Success, TonePseudoClasses.Caution, TonePseudoClasses.Critical, SubtlePseudoClass)]
public class StatusBadge : TemplatedControl
{
    private const string SubtlePseudoClass = ":subtle";

    public static readonly StyledProperty<StatusBadgeAppearance> AppearanceProperty =
        AvaloniaProperty.Register<StatusBadge, StatusBadgeAppearance>(nameof(Appearance));

    public static readonly StyledProperty<SemanticTone> ToneProperty =
        AvaloniaProperty.Register<StatusBadge, SemanticTone>(nameof(Tone), SemanticTone.Neutral);

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<StatusBadge, string?>(nameof(Text));

    /// <summary>Icon name from Icons.axaml, shown in its filled style when available.</summary>
    public static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<StatusBadge, string?>(nameof(Icon));

    public StatusBadge() => TonePseudoClasses.Apply(PseudoClasses, Tone);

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

    public string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public StatusBadgeAppearance Appearance
    {
        get => GetValue(AppearanceProperty);
        set => SetValue(AppearanceProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ToneProperty)
        {
            TonePseudoClasses.Apply(PseudoClasses, Tone);
        }
        else if (change.Property == AppearanceProperty)
        {
            PseudoClasses.Set(SubtlePseudoClass, Appearance == StatusBadgeAppearance.Subtle);
        }
    }
}
