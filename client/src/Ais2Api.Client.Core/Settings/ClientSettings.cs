// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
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

    /// <summary>Start the local gateway with the client (legacy mirror of <see cref="LocalGatewayStartupMode"/>).</summary>
    public bool AutoStartLocalGateway { get; set; } = true;

    /// <summary>
    /// Three-state startup strategy for the local gateway: <c>start_or_attach</c>, <c>attach_only</c>,
    /// or <c>manual</c>. <see langword="null"/> in older files falls back to <see cref="AutoStartLocalGateway"/>.
    /// </summary>
    public string? LocalGatewayStartupMode { get; set; }

    /// <summary>Start hidden in the system tray when launched at sign-in (or via <c>--minimized</c>).</summary>
    public bool StartMinimized { get; set; }

    /// <summary>Tray icon primary click action: <c>activate</c> (show/focus) or <c>toggle</c> (show/hide).</summary>
    public string TrayLeftClickAction { get; set; } = ClientSettingValues.TrayLeftClickActivate;

    /// <summary>Optional desktop override path to a custom <c>ais2api</c> gateway binary.</summary>
    public string? LocalGatewayExecutableOverride { get; set; }

    /// <summary>Optional desktop override path to a custom gateway <c>config.json</c> file.</summary>
    public string? LocalGatewayConfigFileOverride { get; set; }

    /// <summary>Optional extra environment variables passed to the desktop-hosted local gateway.</summary>
    public Dictionary<string, string>? LocalGatewayExtraEnv { get; set; }

    /// <summary>Master accessibility toggle disabling page transitions and smooth wheel glides.</summary>
    public bool ReducedMotion { get; set; }

    /// <summary>Animate page switches in <c>PageHost</c> when <see cref="ReducedMotion"/> is off.</summary>
    public bool PageTransitionsEnabled { get; set; } = true;

    /// <summary>Glide mouse wheel notches smoothly when <see cref="ReducedMotion"/> is off.</summary>
    public bool SmoothScrollEnabled { get; set; } = true;

    /// <summary>Wheel scroll distance multiplier (<c>0.5..3.0</c>, default <c>1.0</c>).</summary>
    public double SmoothScrollSpeed { get; set; } = 1.0;

    /// <summary>Wrap long lines in the logs viewer instead of truncating with an ellipsis.</summary>
    public bool LogWrapLines { get; set; }

    /// <summary>Monospace font size (<c>10..20</c>, default <c>12</c>) in the logs viewer.</summary>
    public int LogFontSize { get; set; } = 12;

    /// <summary>Android foreground service WakeLock strategy: <c>auto_renew</c>, <c>timed_6h</c>, or <c>off</c>.</summary>
    public string AndroidWakeLockMode { get; set; } = ClientSettingValues.WakeLockAutoRenew;

    public NotificationSettings Notifications { get; set; } = new();

    /// <summary>Last main window position and size; none before the first close.</summary>
    public WindowPlacement? Window { get; set; }

    /// <summary>Whether the navigation pane shows its labels in the wide layout.</summary>
    public bool PaneExpanded { get; set; } = true;

    /// <summary>Returns the effective normalized startup mode, respecting legacy <see cref="AutoStartLocalGateway"/>.</summary>
    public string ResolveLocalGatewayStartupMode() =>
        ClientSettingValues.ResolveLocalGatewayStartupMode(LocalGatewayStartupMode, AutoStartLocalGateway);

    /// <summary>Returns a copy with <see cref="LocalGatewayStartupMode"/> and legacy <see cref="AutoStartLocalGateway"/> kept in sync.</summary>
    public ClientSettings WithLocalGatewayStartupMode(string? mode)
    {
        string normalized = ClientSettingValues.NormalizeLocalGatewayStartupMode(mode);
        return this with
        {
            LocalGatewayStartupMode = normalized,
            AutoStartLocalGateway = string.Equals(normalized, ClientSettingValues.StartupStartOrAttach, StringComparison.Ordinal),
        };
    }

    /// <summary>Puts defaults in place of values a file left out as <c>null</c> or outside valid ranges.</summary>
    public ClientSettings Normalize()
    {
        var defaults = new ClientSettings();
        string startupMode = ClientSettingValues.ResolveLocalGatewayStartupMode(LocalGatewayStartupMode, AutoStartLocalGateway);
        bool autoStartMirror = string.Equals(startupMode, ClientSettingValues.StartupStartOrAttach, StringComparison.Ordinal);

        double speed = double.IsFinite(SmoothScrollSpeed)
            ? Math.Clamp(SmoothScrollSpeed, ClientSettingValues.MinSmoothScrollSpeed, ClientSettingValues.MaxSmoothScrollSpeed)
            : defaults.SmoothScrollSpeed;
        int logFont = Math.Clamp(LogFontSize, ClientSettingValues.MinLogFontSize, ClientSettingValues.MaxLogFontSize);

        return this with
        {
            Theme = Theme ?? defaults.Theme,
            Accent = Accent ?? defaults.Accent,
            Backdrop = Backdrop ?? defaults.Backdrop,
            Language = Language ?? defaults.Language,
            AutoStartLocalGateway = autoStartMirror,
            LocalGatewayStartupMode = startupMode,
            TrayLeftClickAction = ClientSettingValues.NormalizeTrayLeftClickAction(TrayLeftClickAction),
            LocalGatewayExecutableOverride = NormalizeOptionalString(LocalGatewayExecutableOverride),
            LocalGatewayConfigFileOverride = NormalizeOptionalString(LocalGatewayConfigFileOverride),
            LocalGatewayExtraEnv = NormalizeExtraEnv(LocalGatewayExtraEnv),
            SmoothScrollSpeed = Math.Round(speed, 2),
            LogFontSize = logFont,
            AndroidWakeLockMode = ClientSettingValues.NormalizeWakeLockMode(AndroidWakeLockMode),
            Notifications = Notifications ?? defaults.Notifications,
        };
    }

    private static string? NormalizeOptionalString(string? value)
    {
        string? trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static Dictionary<string, string>? NormalizeExtraEnv(Dictionary<string, string>? env)
    {
        if (env is null || env.Count == 0)
        {
            return null;
        }

        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in env)
        {
            string trimmedKey = key?.Trim() ?? string.Empty;
            if (!ClientSettingValues.IsValidEnvVarName(trimmedKey))
            {
                continue;
            }

            normalized[trimmedKey] = value ?? string.Empty;
        }

        return normalized.Count == 0 ? null : normalized;
    }

    public bool Equals(ClientSettings? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return Version == other.Version
            && string.Equals(Theme, other.Theme, StringComparison.Ordinal)
            && string.Equals(Accent, other.Accent, StringComparison.Ordinal)
            && string.Equals(Backdrop, other.Backdrop, StringComparison.Ordinal)
            && string.Equals(Language, other.Language, StringComparison.Ordinal)
            && CloseToTray == other.CloseToTray
            && AutoStartLocalGateway == other.AutoStartLocalGateway
            && string.Equals(LocalGatewayStartupMode, other.LocalGatewayStartupMode, StringComparison.Ordinal)
            && StartMinimized == other.StartMinimized
            && string.Equals(TrayLeftClickAction, other.TrayLeftClickAction, StringComparison.Ordinal)
            && string.Equals(LocalGatewayExecutableOverride, other.LocalGatewayExecutableOverride, StringComparison.Ordinal)
            && string.Equals(LocalGatewayConfigFileOverride, other.LocalGatewayConfigFileOverride, StringComparison.Ordinal)
            && ExtraEnvEquals(LocalGatewayExtraEnv, other.LocalGatewayExtraEnv)
            && ReducedMotion == other.ReducedMotion
            && PageTransitionsEnabled == other.PageTransitionsEnabled
            && SmoothScrollEnabled == other.SmoothScrollEnabled
            && SmoothScrollSpeed.Equals(other.SmoothScrollSpeed)
            && LogWrapLines == other.LogWrapLines
            && LogFontSize == other.LogFontSize
            && string.Equals(AndroidWakeLockMode, other.AndroidWakeLockMode, StringComparison.Ordinal)
            && Equals(Notifications, other.Notifications)
            && Equals(Window, other.Window)
            && PaneExpanded == other.PaneExpanded;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Version);
        hash.Add(Theme, StringComparer.Ordinal);
        hash.Add(Accent, StringComparer.Ordinal);
        hash.Add(Backdrop, StringComparer.Ordinal);
        hash.Add(Language, StringComparer.Ordinal);
        hash.Add(CloseToTray);
        hash.Add(AutoStartLocalGateway);
        hash.Add(LocalGatewayStartupMode, StringComparer.Ordinal);
        hash.Add(StartMinimized);
        hash.Add(TrayLeftClickAction, StringComparer.Ordinal);
        hash.Add(LocalGatewayExecutableOverride, StringComparer.Ordinal);
        hash.Add(LocalGatewayConfigFileOverride, StringComparer.Ordinal);
        if (LocalGatewayExtraEnv is { Count: > 0 } env)
        {
            foreach (string key in env.Keys.OrderBy(static k => k, StringComparer.Ordinal))
            {
                hash.Add(key, StringComparer.Ordinal);
                hash.Add(env[key], StringComparer.Ordinal);
            }
        }

        hash.Add(ReducedMotion);
        hash.Add(PageTransitionsEnabled);
        hash.Add(SmoothScrollEnabled);
        hash.Add(SmoothScrollSpeed);
        hash.Add(LogWrapLines);
        hash.Add(LogFontSize);
        hash.Add(AndroidWakeLockMode, StringComparer.Ordinal);
        hash.Add(Notifications);
        hash.Add(Window);
        hash.Add(PaneExpanded);
        return hash.ToHashCode();
    }

    private static bool ExtraEnvEquals(
        IReadOnlyDictionary<string, string>? left,
        IReadOnlyDictionary<string, string>? right)
    {
        int leftCount = left?.Count ?? 0;
        int rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        if (leftCount == 0)
        {
            return true;
        }

        foreach ((string key, string value) in left!)
        {
            if (!right!.TryGetValue(key, out string? otherValue)
                || !string.Equals(value, otherValue, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Which events the client tells the user about.</summary>
public sealed record NotificationSettings
{
    /// <summary>Global Do Not Disturb switch suppressing all background/gateway alerts.</summary>
    public bool Muted { get; set; }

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

/// <summary>Well-known string values and helpers for <see cref="ClientSettings"/>.</summary>
public static class ClientSettingValues
{
    public const string SystemLanguage = "system";
    public const string ChineseLanguage = "zh-CN";
    public const string EnglishLanguage = "en";

    public const string StartupStartOrAttach = "start_or_attach";
    public const string StartupAttachOnly = "attach_only";
    public const string StartupManual = "manual";

    public const string TrayLeftClickActivate = "activate";
    public const string TrayLeftClickToggle = "toggle";

    public const string WakeLockAutoRenew = "auto_renew";
    public const string WakeLockTimed6h = "timed_6h";
    public const string WakeLockOff = "off";

    public const double MinSmoothScrollSpeed = 0.5;
    public const double MaxSmoothScrollSpeed = 3.0;
    public const int MinLogFontSize = 10;
    public const int MaxLogFontSize = 20;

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

    public static string ResolveLocalGatewayStartupMode(string? mode, bool legacyAutoStart) =>
        TryParseLocalGatewayStartupMode(mode, out string normalized)
            ? normalized
            : (legacyAutoStart ? StartupStartOrAttach : StartupManual);

    public static string NormalizeLocalGatewayStartupMode(string? mode) =>
        TryParseLocalGatewayStartupMode(mode, out string normalized) ? normalized : StartupStartOrAttach;

    private static bool TryParseLocalGatewayStartupMode(string? mode, out string normalized)
    {
        switch (mode?.Trim().ToLowerInvariant())
        {
            case StartupStartOrAttach:
                normalized = StartupStartOrAttach;
                return true;
            case StartupAttachOnly:
                normalized = StartupAttachOnly;
                return true;
            case StartupManual:
                normalized = StartupManual;
                return true;
            default:
                normalized = StartupStartOrAttach;
                return false;
        }
    }

    public static string NormalizeTrayLeftClickAction(string? value) =>
        string.Equals(value?.Trim(), TrayLeftClickToggle, StringComparison.OrdinalIgnoreCase)
            ? TrayLeftClickToggle
            : TrayLeftClickActivate;

    public static string NormalizeWakeLockMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        WakeLockTimed6h => WakeLockTimed6h,
        WakeLockOff => WakeLockOff,
        _ => WakeLockAutoRenew,
    };

    public static bool IsValidEnvVarName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256)
        {
            return false;
        }

        foreach (char ch in name)
        {
            if (ch <= 32 || ch >= 127 || ch == '=')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Parses <c>KEY=VALUE</c> lines (ignoring blank lines and <c>#</c> comments).</summary>
    public static bool TryParseExtraEnvLines(
        string? text,
        out Dictionary<string, string>? result,
        out string? errorLine)
    {
        errorLine = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            result = null;
            return true;
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq <= 0)
            {
                result = null;
                errorLine = line;
                return false;
            }

            string key = line[..eq].Trim();
            if (!IsValidEnvVarName(key))
            {
                result = null;
                errorLine = line;
                return false;
            }

            string value = line[(eq + 1)..];
            map[key] = value;
        }

        result = map.Count == 0 ? null : map;
        return true;
    }

    public static string FormatExtraEnvLines(IReadOnlyDictionary<string, string>? env)
    {
        if (env is null || env.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        bool first = true;
        foreach ((string key, string value) in env.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            if (!first)
            {
                sb.AppendLine();
            }

            first = false;
            sb.Append(key).Append('=').Append(value);
        }

        return sb.ToString();
    }

    /// <summary>Returns true if an environment variable name may hold a secret or credential and must be redacted in diagnostics.</summary>
    public static bool IsSensitiveEnvKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return true;
        }

        return key.Contains("KEY", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("SECRET", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("PASS", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("COOKIE", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("AUTH", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("CRED", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("PROXY", StringComparison.OrdinalIgnoreCase);
    }
}
