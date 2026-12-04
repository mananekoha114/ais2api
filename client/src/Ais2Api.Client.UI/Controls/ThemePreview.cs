// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// A miniature app window in light or dark colors, for the theme cards of the settings page: a pane
/// with three items (the first in the accent color) beside a card with two text lines and an accent
/// button. <see cref="ClientThemeMode.System"/> draws the light window on the left half and the dark
/// one on the right. The colors come from the <c>Ais.Preview.Light.*</c> and <c>Ais.Preview.Dark.*</c>
/// brushes, which do not follow the app theme, and the accent shade each theme uses.
/// </summary>
public class ThemePreview : Control
{
    public static readonly StyledProperty<ClientThemeMode> ModeProperty =
        AvaloniaProperty.Register<ThemePreview, ClientThemeMode>(nameof(Mode));

    /// <summary>The accent shade of the light theme (set by the theme cards style).</summary>
    public static readonly StyledProperty<Color> LightAccentProperty =
        AvaloniaProperty.Register<ThemePreview, Color>(nameof(LightAccent), Colors.SteelBlue);

    /// <summary>The accent shade of the dark theme (set by the theme cards style).</summary>
    public static readonly StyledProperty<Color> DarkAccentProperty =
        AvaloniaProperty.Register<ThemePreview, Color>(nameof(DarkAccent), Colors.LightSteelBlue);

    static ThemePreview()
    {
        AffectsRender<ThemePreview>(ModeProperty, LightAccentProperty, DarkAccentProperty);
    }

    public ClientThemeMode Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public Color LightAccent
    {
        get => GetValue(LightAccentProperty);
        set => SetValue(LightAccentProperty, value);
    }

    public Color DarkAccent
    {
        get => GetValue(DarkAccentProperty);
        set => SetValue(DarkAccentProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        Rect bounds = new(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        switch (Mode)
        {
            case ClientThemeMode.Light:
                DrawWindow(context, bounds, dark: false);
                break;
            case ClientThemeMode.Dark:
                DrawWindow(context, bounds, dark: true);
                break;
            default:
                DrawWindow(context, bounds, dark: false);
                using (context.PushClip(new Rect(bounds.Width / 2, 0, bounds.Width / 2, bounds.Height)))
                {
                    DrawWindow(context, bounds, dark: true);
                }

                break;
        }
    }

    private void DrawWindow(DrawingContext context, Rect bounds, bool dark)
    {
        string prefix = dark ? "Ais.Preview.Dark." : "Ais.Preview.Light.";
        IBrush window = Resolve(prefix + "WindowBrush", dark ? Brushes.Black : Brushes.WhiteSmoke);
        IBrush card = Resolve(prefix + "CardBrush", dark ? Brushes.DimGray : Brushes.White);
        IBrush stroke = Resolve(prefix + "StrokeBrush", Brushes.Transparent);
        IBrush line = Resolve(prefix + "LineBrush", Brushes.Gray);
        IBrush accent = new ImmutableSolidColorBrush(dark ? DarkAccent : LightAccent);

        double w = bounds.Width;
        double h = bounds.Height;
        context.DrawRectangle(window, null, bounds);

        // The navigation pane: the selected item in the accent color, then two plain ones.
        double paneX = w * 0.07;
        double paneWidth = w * 0.2;
        double itemHeight = Math.Max(2, h * 0.05);
        context.DrawRectangle(accent, null, new RoundedRect(new Rect(paneX, h * 0.16, paneWidth, itemHeight), itemHeight / 2));
        context.DrawRectangle(line, null, new RoundedRect(new Rect(paneX, h * 0.28, paneWidth * 0.8, itemHeight), itemHeight / 2));
        context.DrawRectangle(line, null, new RoundedRect(new Rect(paneX, h * 0.40, paneWidth * 0.9, itemHeight), itemHeight / 2));

        // The page: one card with two text lines and an accent button.
        Rect cardRect = new(w * 0.34, h * 0.12, w * 0.6, h * 0.76);
        context.DrawRectangle(card, new Pen(stroke, 1), new RoundedRect(cardRect.Deflate(0.5), 3));
        double textX = cardRect.X + (cardRect.Width * 0.1);
        context.DrawRectangle(line, null, new RoundedRect(new Rect(textX, cardRect.Y + (cardRect.Height * 0.16), cardRect.Width * 0.62, itemHeight), itemHeight / 2));
        context.DrawRectangle(line, null, new RoundedRect(new Rect(textX, cardRect.Y + (cardRect.Height * 0.32), cardRect.Width * 0.42, itemHeight), itemHeight / 2));
        double buttonHeight = Math.Max(4, h * 0.12);
        context.DrawRectangle(accent, null, new RoundedRect(
            new Rect(textX, cardRect.Bottom - (cardRect.Height * 0.14) - buttonHeight, cardRect.Width * 0.36, buttonHeight),
            2));
    }

    private IBrush Resolve(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out object? value) && value is IBrush brush ? brush : fallback;
}
