// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Ais2Api.Client.UI.Themes;

/// <summary>
/// Writes an <see cref="AccentPalette"/> into the light and dark theme dictionaries of a resource
/// dictionary (normally <c>Application.Resources</c>). Fluent2Theme reads the WinUI 3 slots
/// (<c>SystemAccentColor</c> and its six shades, see <see cref="AccentPalette.WinUiShades"/>); the
/// design tokens in Tokens.axaml read the same slots plus the accent text and companion colors.
/// Entries defined here take precedence over the theme's own (platform) accent colors.
/// </summary>
public static class AccentResources
{
    public const string AccentColorKey = "SystemAccentColor";
    public const string AccentDark1Key = "SystemAccentColorDark1";
    public const string AccentDark2Key = "SystemAccentColorDark2";
    public const string AccentDark3Key = "SystemAccentColorDark3";
    public const string AccentLight1Key = "SystemAccentColorLight1";
    public const string AccentLight2Key = "SystemAccentColorLight2";
    public const string AccentLight3Key = "SystemAccentColorLight3";
    public const string AccentTextColorKey = "Ais.AccentTextColor";
    public const string AccentAltColorKey = "Ais.AccentAltColor";

    public static void Apply(IResourceDictionary resources, AccentPalette palette)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(palette);

        // Light colors go under Default, as in Fluent2Theme: Light lookups fall back to Default, and
        // the theme's light brushes (declared under Default) resolve the accent slots with that key.
        // Both variants share one WinUI ramp; each theme picks its own slots from it.
        Write(GetOrAddThemeDictionary(resources, ThemeVariant.Default), palette, palette.LightText);
        Write(GetOrAddThemeDictionary(resources, ThemeVariant.Dark), palette, palette.DarkText);
    }

    private static void Write(IResourceDictionary dictionary, AccentPalette palette, Color text)
    {
        (Color baseColor, Color dark1, Color dark2, Color dark3, Color light1, Color light2, Color light3) = palette.WinUiShades();
        Color alt = palette.Alt;
        SetIfChanged(dictionary, AccentColorKey, baseColor);
        SetIfChanged(dictionary, AccentDark1Key, dark1);
        SetIfChanged(dictionary, AccentDark2Key, dark2);
        SetIfChanged(dictionary, AccentDark3Key, dark3);
        SetIfChanged(dictionary, AccentLight1Key, light1);
        SetIfChanged(dictionary, AccentLight2Key, light2);
        SetIfChanged(dictionary, AccentLight3Key, light3);
        SetIfChanged(dictionary, AccentTextColorKey, text);
        SetIfChanged(dictionary, AccentAltColorKey, alt);
    }

    // Each write raises a resources-changed notification that walks the visual tree, so unchanged
    // colors (for example when the system accent event fires without a change) are skipped.
    private static void SetIfChanged(IResourceDictionary dictionary, string key, Color color)
    {
        if (!dictionary.TryGetValue(key, out object? current) || current is not Color existing || existing != color)
        {
            dictionary[key] = color;
        }
    }

    private static IResourceDictionary GetOrAddThemeDictionary(IResourceDictionary resources, ThemeVariant variant)
    {
        if (resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? provider) &&
            provider is IResourceDictionary existing)
        {
            return existing;
        }

        var created = new ResourceDictionary();
        resources.ThemeDictionaries[variant] = created;
        return created;
    }
}
