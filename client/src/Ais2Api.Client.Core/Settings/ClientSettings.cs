// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.Core.Settings;

/// <summary>
/// The client's own preferences, saved as <c>client-settings.json</c> in the client state folder by
/// <see cref="ClientSettingsStore"/>. Choices are plain strings so a hand-edited file with an unknown
/// value only loses that one choice: the reader falls back to its default.
/// </summary>
/// <remarks>
/// Properties have setters, not <c>init</c>, because the JSON source generator gives missing init-only
/// properties their type's default (<c>false</c>) instead of the initializer. Treat instances as values
/// and make changes with <c>with</c>.
/// </remarks>
public sealed record ClientSettings
{
    /// <summary>Format version written with every save.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary><c>system</c>, <c>light</c> or <c>dark</c>.</summary>
    public string Theme { get; set; } = "system";

    /// <summary><c>system</c>, <c>blue</c>, <c>teal</c>, <c>purple</c>, <c>plum</c> or <c>slate</c>.</summary>
    public string Accent { get; set; } = "blue";

    /// <summary><c>mica</c> (Windows 11; other systems draw a solid color) or <c>solid</c>.</summary>
    public string Backdrop { get; set; } = "mica";

    /// <summary><c>system</c>, <c>zh-CN</c> or <c>en</c>; see <see cref="ClientSettingValues"/>.</summary>
    public string Language { get; set; } = ClientSettingValues.SystemLanguage;

    /// <summary>Closing the main window hides it to the tray where the platform has one.</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Start the local gateway with the client.</summary>
    public bool AutoStartLocalGateway { get; set; } = true;

    public NotificationSettings Notifications { get; set; } = new();

    /// <summary>Last main window position and size; none before the first close.</summary>
    public WindowPlacement? Window { get; set; }

    /// <summary>Whether the navigation pane shows its labels in the wide layout.</summary>
    public bool PaneExpanded { get; set; } = true;

    /// <summary>Puts defaults in place of values a file left out as <c>null</c>.</summary>
    public ClientSettings Normalize()
    {
        var defaults = new ClientSettings();
        return this with
        {
            Theme = Theme ?? defaults.Theme,
            Accent = Accent ?? defaults.Accent,
            Backdrop = Backdrop ?? defaults.Backdrop,
            Language = Language ?? defaults.Language,
            Notifications = Notifications ?? defaults.Notifications,
        };
    }
}

/// <summary>Which events the client tells the user about.</summary>
public sealed record NotificationSettings
{
    /// <summary>An account used up its daily quota.</summary>
    public bool QuotaExhausted { get; set; } = true;

    /// <summary>An account's sign-in expired or was refused.</summary>
    public bool AccountInvalid { get; set; } = true;

    /// <summary>The gateway switched an account to its other browser backend.</summary>
    public bool BackendSwitched { get; set; } = true;

    /// <summary>The gateway stopped or the connection to it dropped.</summary>
    public bool ServiceDown { get; set; } = true;

    /// <summary>The local gateway failed to start.</summary>
    public bool LocalGatewayFailed { get; set; } = true;
}

/// <summary>Main window bounds: position in screen pixels, size in device-independent pixels.</summary>
public sealed record WindowPlacement
{
    public int X { get; set; }

    public int Y { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public bool Maximized { get; set; }
}

/// <summary>The language values of <see cref="ClientSettings.Language"/>.</summary>
public static class ClientSettingValues
{
    public const string SystemLanguage = "system";
    public const string ChineseLanguage = "zh-CN";
    public const string EnglishLanguage = "en";

    /// <summary>Reads a language value; anything unknown follows the system.</summary>
    public static LanguagePreference ParseLanguage(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "ZH-CN" or "ZH" or "ZH-HANS" => LanguagePreference.ZhCn,
        "EN" or "EN-US" => LanguagePreference.En,
        _ => LanguagePreference.System,
    };

    public static string FormatLanguage(LanguagePreference preference) => preference switch
    {
        LanguagePreference.ZhCn => ChineseLanguage,
        LanguagePreference.En => EnglishLanguage,
        _ => SystemLanguage,
    };
}
