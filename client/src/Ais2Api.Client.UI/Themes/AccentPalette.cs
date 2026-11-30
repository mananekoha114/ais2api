// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Services;
using Avalonia.Media;

namespace Ais2Api.Client.UI.Themes;

/// <summary>
/// The accent colors of both theme variants. Presets copy the WebUI values
/// (<c>webui/src/stores/theme.ts</c>); <see cref="FromSystemAccent"/> derives an equivalent set
/// from an arbitrary platform accent color.
/// </summary>
/// <param name="Swatch">The color shown in accent pickers.</param>
/// <param name="LightFill">Accent fill in the light theme; white text sits on it.</param>
/// <param name="LightText">Accent-colored text and links in the light theme.</param>
/// <param name="DarkFill">Accent fill in the dark theme; black text sits on it.</param>
/// <param name="DarkText">Accent-colored text and links in the dark theme.</param>
/// <param name="Alt">Companion hue for a second chart series.</param>
public sealed record AccentPalette(
    Color Swatch,
    Color LightFill,
    Color LightText,
    Color DarkFill,
    Color DarkText,
    Color Alt)
{
    // Contrast targets for derived palettes, in WCAG ratios. They match what the WebUI presets reach:
    // white on the light fill passes AA comfortably, black on the dark fill is around 10:1, and accent
    // text clears 7:1 against the theme's base surface.
    internal const double LightFillOnWhiteContrast = 5.5;
    internal const double LightTextContrast = 7.0;
    internal const double DarkFillOnBlackContrast = 9.5;
    internal const double DarkTextContrast = 11.0;

    internal static readonly Color LightSurface = Color.FromRgb(0xF3, 0xF3, 0xF3);
    internal static readonly Color DarkSurface = Color.FromRgb(0x20, 0x20, 0x20);

    private const double LightnessStep = 0.01;

    public static AccentPalette Blue { get; } = FromHex(0x0078D4, 0x005FB8, 0x003E92, 0x60CDFF, 0x99EBFF, 0x8A63D2);

    public static AccentPalette Teal { get; } = FromHex(0x00B7C3, 0x00727C, 0x00525A, 0x5AD8E0, 0xA5F0F4, 0x2F8FDC);

    public static AccentPalette Purple { get; } = FromHex(0x8764B8, 0x744DA9, 0x4F2F86, 0xC3A6FF, 0xE0D0FF, 0xD0569B);

    public static AccentPalette Plum { get; } = FromHex(0xC30052, 0xB0004A, 0x7A0033, 0xFF99C2, 0xFFC8DE, 0x7D4EC5);

    public static AccentPalette Slate { get; } = FromHex(0x68768A, 0x4A5A70, 0x2F3D50, 0xA9C1DE, 0xD3E1F1, 0x5B8AB8);

    /// <summary>The fixed presets in picker order. <see cref="ClientAccent.System"/> is not a preset.</summary>
    public static IReadOnlyList<ClientAccent> PresetAccents { get; } =
        [ClientAccent.Blue, ClientAccent.Teal, ClientAccent.Purple, ClientAccent.Plum, ClientAccent.Slate];

    /// <summary>Returns the preset palette; <see cref="ClientAccent.System"/> falls back to blue.</summary>
    public static AccentPalette ForPreset(ClientAccent accent) => accent switch
    {
        ClientAccent.Teal => Teal,
        ClientAccent.Purple => Purple,
        ClientAccent.Plum => Plum,
        ClientAccent.Slate => Slate,
        _ => Blue,
    };

    public Color FillFor(bool dark) => dark ? DarkFill : LightFill;

    public Color TextFor(bool dark) => dark ? DarkText : LightText;

    /// <summary>
    /// Derives a palette from a platform accent color. The light theme gets a darker shade and the
    /// dark theme a lighter tint of the same hue, each moved until it reaches the contrast the presets
    /// have, so any system color stays readable.
    /// </summary>
    public static AccentPalette FromSystemAccent(Color accent)
    {
        accent = Color.FromRgb(accent.R, accent.G, accent.B);
        HslColor hsl = accent.ToHsl();

        Color lightFill = ShiftLightness(hsl, -1, minimumShift: 0.04, c => Contrast(c, Colors.White) >= LightFillOnWhiteContrast);
        Color lightText = ShiftLightness(lightFill.ToHsl(), -1, minimumShift: 0.08, c => Contrast(c, LightSurface) >= LightTextContrast);
        Color darkFill = ShiftLightness(hsl, +1, minimumShift: 0.15, c => Contrast(c, Colors.Black) >= DarkFillOnBlackContrast);
        Color darkText = ShiftLightness(darkFill.ToHsl(), +1, minimumShift: 0.08, c => Contrast(c, DarkSurface) >= DarkTextContrast);

        // Near-gray accents have no meaningful hue to rotate, so they borrow the slate companion.
        Color alt = hsl.S < 0.12
            ? Slate.Alt
            : new HslColor(1, (hsl.H + 50) % 360, Math.Clamp(hsl.S, 0.35, 0.65), 0.55).ToRgb();

        return new AccentPalette(accent, lightFill, lightText, darkFill, darkText, alt);
    }

    /// <summary>
    /// The WinUI 3 accent slots (<c>SystemAccentColor</c>, <c>Dark1-3</c>, <c>Light1-3</c>) that
    /// Fluent2Theme reads. The palette already holds the slots that matter: the light theme fills with
    /// Dark1 and writes accent text with Dark2, the dark theme fills with Light2 and writes text with
    /// Light3. Dark3 and Light1 are interpolated in lightness to keep the ramp even.
    /// </summary>
    public (Color Base, Color Dark1, Color Dark2, Color Dark3, Color Light1, Color Light2, Color Light3) WinUiShades()
    {
        HslColor lightFill = LightFill.ToHsl();
        HslColor lightText = LightText.ToHsl();
        HslColor swatch = Swatch.ToHsl();
        HslColor darkFill = DarkFill.ToHsl();
        Color dark3 = WithLightness(lightText, lightText.L - Math.Max(lightFill.L - lightText.L, 0.04));
        Color light1 = WithLightness(swatch, (swatch.L + darkFill.L) / 2);
        return (Swatch, LightFill, LightText, dark3, light1, DarkFill, DarkText);
    }

    /// <summary>WCAG 2 contrast ratio between two opaque colors, from 1 to 21.</summary>
    public static double Contrast(Color first, Color second)
    {
        double a = RelativeLuminance(first);
        double b = RelativeLuminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    internal static double RelativeLuminance(Color color)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));
    }

    private static Color ShiftLightness(HslColor start, int direction, double minimumShift, Func<Color, bool> isEnough)
    {
        double lightness = Math.Clamp(start.L + (direction * minimumShift), 0, 1);
        while (true)
        {
            Color candidate = WithLightness(start, lightness);
            bool atLimit = direction < 0 ? lightness <= 0 : lightness >= 1;
            if (atLimit || isEnough(candidate))
            {
                return candidate;
            }

            lightness = Math.Clamp(lightness + (direction * LightnessStep), 0, 1);
        }
    }

    private static Color WithLightness(HslColor hsl, double lightness) =>
        new HslColor(1, hsl.H, hsl.S, Math.Clamp(lightness, 0, 1)).ToRgb();

    private static AccentPalette FromHex(uint swatch, uint lightFill, uint lightText, uint darkFill, uint darkText, uint alt) =>
        new(Rgb(swatch), Rgb(lightFill), Rgb(lightText), Rgb(darkFill), Rgb(darkText), Rgb(alt));

    private static Color Rgb(uint value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
}
