// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Text;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.Themes;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record OssLicenseNotice(string Component, string License, string Notes)
{
    /// <summary>The row's description: the license, then what the component does.</summary>
    public string Description => $"{License} · {Notes}";
}

/// <summary>One theme card on the settings page, drawn as a miniature window.</summary>
public sealed class ThemeOptionViewModel(ClientThemeMode mode)
{
    public ClientThemeMode Mode { get; } = mode;

    /// <summary>Read when the view is built, so it follows the language.</summary>
    public string Label => Tr.ThemeModeName(Mode);
}

/// <summary>One accent swatch on the settings page.</summary>
public sealed class AccentOptionViewModel(ClientAccent accent)
{
    public ClientAccent Accent { get; } = accent;

    public bool IsSystem => Accent == ClientAccent.System;

    /// <summary>The preset's color; the system accent shows as a neutral swatch with an icon.</summary>
    public IBrush? Swatch { get; } = accent == ClientAccent.System ? null : new ImmutableSolidColorBrush(AccentPalette.ForPreset(accent).Swatch);

    /// <summary>Read when the view is built, so it follows the language.</summary>
    public string Label => Tr.AccentName(Accent);
}

public sealed record MplSourceOfferNotice(
    string Component,
    string VersionTag,
    string RepositoryUrl,
    string Instructions);

/// <summary>
/// Module 10: client preferences (theme, accent, Mica, language, tray, auto-start), the client's data
/// (state folder and credential vault), the version, MPL-2.0 source code offers and open source notices.
/// </summary>
public sealed partial class SettingsViewModel : ModuleViewModelBase, IRefreshable
{
    private readonly bool _initialized;

    // Set while the switch shows the platform's state, so that does not apply it again.
    private bool _showingAutoStart;
    private bool _syncingSettings;

    public SettingsViewModel(UiAppContext context)
        : base(context, NavigationModule.Settings)
    {
        ClientSettings settings = context.Settings.Current;
        AccentOptions = [.. Enum.GetValues<ClientAccent>().Select(static accent => new AccentOptionViewModel(accent))];
        ThemeOptions = [.. Enum.GetValues<ClientThemeMode>().Select(static mode => new ThemeOptionViewModel(mode))];
        SelectedThemeMode = context.Theme.CurrentMode;
        SelectedAccentOption = AccentOptions.FirstOrDefault(option => option.Accent == context.Theme.CurrentAccent);
        BackdropEnabled = context.Theme.BackdropEnabled;
        SelectedLanguage = ClientSettingValues.ParseLanguage(settings.Language);
        string startupMode = settings.ResolveLocalGatewayStartupMode();
        AutoStartLocalGateway = string.Equals(startupMode, ClientSettingValues.StartupStartOrAttach, StringComparison.Ordinal);
        LocalGatewayStartupMode = startupMode;
        CloseToTray = settings.CloseToTray;
        StartMinimized = settings.StartMinimized;
        TrayLeftClickAction = ClientSettingValues.NormalizeTrayLeftClickAction(settings.TrayLeftClickAction);
        LocalGatewayExecutableOverride = settings.LocalGatewayExecutableOverride ?? string.Empty;
        LocalGatewayConfigFileOverride = settings.LocalGatewayConfigFileOverride ?? string.Empty;
        LocalGatewayExtraEnvText = ClientSettingValues.FormatExtraEnvLines(settings.LocalGatewayExtraEnv);
        ReducedMotion = settings.ReducedMotion;
        PageTransitionsEnabled = settings.PageTransitionsEnabled;
        SmoothScrollEnabled = settings.SmoothScrollEnabled;
        SmoothScrollSpeed = Math.Clamp(settings.SmoothScrollSpeed, ClientSettingValues.MinSmoothScrollSpeed, ClientSettingValues.MaxSmoothScrollSpeed);
        LogWrapLines = settings.LogWrapLines;
        LogFontSize = Math.Clamp(settings.LogFontSize, ClientSettingValues.MinLogFontSize, ClientSettingValues.MaxLogFontSize);
        AndroidWakeLockMode = ClientSettingValues.NormalizeWakeLockMode(settings.AndroidWakeLockMode);
        NotificationSettings notifications = settings.Notifications ?? new NotificationSettings();
        NotificationsMuted = notifications.Muted;
        NotifyQuotaExhausted = notifications.QuotaExhausted;
        NotifyAccountInvalid = notifications.AccountInvalid;
        NotifyBackendSwitched = notifications.BackendSwitched;
        NotifyServiceDown = notifications.ServiceDown;
        NotifyLocalGatewayFailed = notifications.LocalGatewayFailed;

        AddSourceOffers();

        AddOssNotices();

        context.Settings.Changed += OnSettingsChanged;
        _initialized = true;
    }

    public override string Title => Tr.SettingsTitle;

    public bool SupportsLocalGatewayHost => Context.LocalGatewayHost is { IsSupported: true };
    public bool SupportsDesktopLocalGatewayOverrides => SupportsLocalGatewayHost && !OperatingSystem.IsAndroid();
    public bool SupportsDesktopWindowPlacement => !OperatingSystem.IsAndroid();
    public bool SupportsTray => Context.SystemIntegration.SupportsTray;
    public bool SupportsAutoStart => Context.SystemIntegration.SupportsAutoStart;
    public bool SupportsBatteryOptimizationGuide => Context.SystemIntegration.SupportsBatteryOptimizationGuide;
    public bool SupportsAndroidWakeLock => OperatingSystem.IsAndroid() || SupportsBatteryOptimizationGuide;
    public bool IsPersistentVaultAvailable => Context.CredentialVault.IsPersistentStorageAvailable;

    public static readonly string[] LocalGatewayStartupModeValues =
    [
        ClientSettingValues.StartupStartOrAttach,
        ClientSettingValues.StartupAttachOnly,
        ClientSettingValues.StartupManual,
    ];

    public static readonly string[] TrayLeftClickActionValues =
    [
        ClientSettingValues.TrayLeftClickActivate,
        ClientSettingValues.TrayLeftClickToggle,
    ];

    public static readonly string[] AndroidWakeLockModeValues =
    [
        ClientSettingValues.WakeLockAutoRenew,
        ClientSettingValues.WakeLockTimed6h,
        ClientSettingValues.WakeLockOff,
    ];

    public IReadOnlyList<string> LocalGatewayStartupModeOptions =>
    [
        Tr.StartupModeStartOrAttach,
        Tr.StartupModeAttachOnly,
        Tr.StartupModeManual,
    ];

    public IReadOnlyList<string> TrayLeftClickActionOptions =>
    [
        Tr.TrayActionActivate,
        Tr.TrayActionToggle,
    ];

    public IReadOnlyList<string> AndroidWakeLockModeOptions =>
    [
        Tr.WakeLockModeAutoRenew,
        Tr.WakeLockModeTimed6h,
        Tr.WakeLockModeOff,
    ];

    /// <summary>Where the credential vault keeps the remote admin keys.</summary>
    public string VaultStorageText => IsPersistentVaultAvailable ? Tr.VaultPersistent : Tr.VaultMemoryOnly;

    /// <summary>The client's version, without build metadata.</summary>
    public string AppVersion => AppInfo.Version;

    /// <summary>The about card's second line: the version and the license.</summary>
    public string AppVersionText => Tr.AppVersionLine(AppInfo.Version);
    public string ClientStateDir => Context.PlatformPaths.Resolve().ClientStateDir;
    public bool HasBundledNoticesDirectory => !string.IsNullOrWhiteSpace(Context.PlatformPaths.FindBundledNoticesDirectory());

    /// <summary>Mica needs Windows 11 (build 22000); elsewhere the window always draws a solid color.</summary>
    public bool SupportsMica => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public ObservableCollection<MplSourceOfferNotice> MplSourceOffers { get; } = [];
    public ObservableCollection<OssLicenseNotice> OssNotices { get; } = [];

    /// <summary>The accent swatches, the system accent first.</summary>
    public IReadOnlyList<AccentOptionViewModel> AccentOptions { get; }

    /// <summary>The theme cards in <see cref="ThemeIndex"/> order: follow the system, light, dark.</summary>
    public IReadOnlyList<ThemeOptionViewModel> ThemeOptions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeIndex))]
    private ClientThemeMode _selectedThemeMode = ClientThemeMode.System;

    /// <summary>The theme list's selection: follow the system, light, dark.</summary>
    public int ThemeIndex
    {
        get => (int)SelectedThemeMode;
        set
        {
            if (Enum.IsDefined((ClientThemeMode)value))
            {
                SelectedThemeMode = (ClientThemeMode)value;
            }
        }
    }

    [ObservableProperty]
    private AccentOptionViewModel? _selectedAccentOption;

    [ObservableProperty]
    private bool _backdropEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanguageIndex))]
    private LanguagePreference _selectedLanguage = LanguagePreference.System;

    /// <summary>The language list's selection: follow the system, Chinese, English.</summary>
    public int LanguageIndex
    {
        get => (int)SelectedLanguage;
        set
        {
            if (Enum.IsDefined((LanguagePreference)value))
            {
                SelectedLanguage = (LanguagePreference)value;
            }
        }
    }

    [ObservableProperty]
    private bool _autoStartLocalGateway = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocalGatewayStartupModeIndex))]
    private string _localGatewayStartupMode = ClientSettingValues.StartupStartOrAttach;

    public int LocalGatewayStartupModeIndex
    {
        get => Math.Max(0, Array.IndexOf(LocalGatewayStartupModeValues, LocalGatewayStartupMode));
        set
        {
            if (value >= 0 && value < LocalGatewayStartupModeValues.Length)
            {
                LocalGatewayStartupMode = LocalGatewayStartupModeValues[value];
            }
        }
    }

    [ObservableProperty]
    private bool _closeToTray = true;

    [ObservableProperty]
    private bool _startMinimized;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrayLeftClickActionIndex))]
    private string _trayLeftClickAction = ClientSettingValues.TrayLeftClickActivate;

    public int TrayLeftClickActionIndex
    {
        get => Math.Max(0, Array.IndexOf(TrayLeftClickActionValues, TrayLeftClickAction));
        set
        {
            if (value >= 0 && value < TrayLeftClickActionValues.Length)
            {
                TrayLeftClickAction = TrayLeftClickActionValues[value];
            }
        }
    }

    [ObservableProperty]
    private string _localGatewayExecutableOverride = string.Empty;

    [ObservableProperty]
    private string _localGatewayConfigFileOverride = string.Empty;

    [ObservableProperty]
    private string _localGatewayExtraEnvText = string.Empty;

    [ObservableProperty]
    private string? _localGatewayExtraEnvError;

    [ObservableProperty]
    private bool _isLocalGatewayOverridesExpanded;

    [ObservableProperty]
    private bool _reducedMotion;

    [ObservableProperty]
    private bool _pageTransitionsEnabled = true;

    [ObservableProperty]
    private bool _smoothScrollEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SmoothScrollSpeedText))]
    private double _smoothScrollSpeed = 1.0;

    public string SmoothScrollSpeedText => $"{SmoothScrollSpeed:0.00}×";

    [ObservableProperty]
    private bool _logWrapLines;

    [ObservableProperty]
    private int _logFontSize = 12;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AndroidWakeLockModeIndex))]
    private string _androidWakeLockMode = ClientSettingValues.WakeLockAutoRenew;

    public int AndroidWakeLockModeIndex
    {
        get => Math.Max(0, Array.IndexOf(AndroidWakeLockModeValues, AndroidWakeLockMode));
        set
        {
            if (value >= 0 && value < AndroidWakeLockModeValues.Length)
            {
                AndroidWakeLockMode = AndroidWakeLockModeValues[value];
            }
        }
    }

    [ObservableProperty]
    private bool _notificationsMuted;

    [ObservableProperty]
    private bool _notifyQuotaExhausted = true;

    [ObservableProperty]
    private bool _notifyAccountInvalid = true;

    [ObservableProperty]
    private bool _notifyBackendSwitched = true;

    [ObservableProperty]
    private bool _notifyServiceDown = true;

    [ObservableProperty]
    private bool _notifyLocalGatewayFailed = true;

    /// <summary>Whether the MPL-2.0 source code expander is open.</summary>
    [ObservableProperty]
    private bool _isSourceOffersExpanded;

    /// <summary>Whether the third-party licenses expander is open.</summary>
    [ObservableProperty]
    private bool _isNoticesExpanded;

    [ObservableProperty]
    private bool _autoStartEnabled;

    [ObservableProperty]
    private bool _isIgnoringBatteryOptimizations = true;

    [ObservableProperty]
    private string _batteryOptimizationStatusText = Tr.BatteryExempt;

    protected override void OnLanguageChanged()
    {
        MplSourceOffers.Clear();
        AddSourceOffers();
        OssNotices.Clear();
        AddOssNotices();
        BatteryOptimizationStatusText = DescribeBatteryOptimization(IsIgnoringBatteryOptimizations);
        OnPropertyChanged(nameof(LocalGatewayStartupModeOptions));
        OnPropertyChanged(nameof(LocalGatewayStartupModeIndex));
        OnPropertyChanged(nameof(TrayLeftClickActionOptions));
        OnPropertyChanged(nameof(TrayLeftClickActionIndex));
        OnPropertyChanged(nameof(AndroidWakeLockModeOptions));
        OnPropertyChanged(nameof(AndroidWakeLockModeIndex));
    }

    private static string DescribeBatteryOptimization(bool ignoring) =>
        ignoring ? Tr.BatteryExempt : Tr.BatteryRestricted;

    private void AddSourceOffers()
    {
        MplSourceOffers.Add(new MplSourceOfferNotice(
            "ais2api & ais2api-client",
            $"MPL-2.0 (v{AppInfo.Version})",
            "https://github.com/mananekoha114/ais2api",
            Tr.SourceOfferClientInstructions));
        MplSourceOffers.Add(new MplSourceOfferNotice(
            Tr.SpiderMonkeyComponent,
            "MPL-2.0 (spidermonkey-158.0.1-r2)",
            "https://github.com/mananekoha114/ais2api-spidermonkey",
            Tr.SourceOfferSpiderMonkeyInstructions));
        MplSourceOffers.Add(new MplSourceOfferNotice(
            Tr.CamoufoxComponent,
            "MPL-2.0 (v158.0.1-beta.41)",
            "https://github.com/daijro/camoufox",
            Tr.SourceOfferCamoufoxInstructions));
    }

    private void AddOssNotices()
    {
        OssNotices.Add(new OssLicenseNotice("ais2api & ais2api-client", "MPL-2.0", Tr.OssNoteAis2Api));
        OssNotices.Add(new OssLicenseNotice("SpiderMonkey 158.0.1 & ICU", "MPL-2.0 / Unicode-3.0", Tr.OssNoteSpiderMonkey));
        OssNotices.Add(new OssLicenseNotice("Camoufox 158.0.1-beta.41 & Camoufox Launcher", "MPL-2.0 / MIT", Tr.OssNoteCamoufox));
        OssNotices.Add(new OssLicenseNotice("fpgen & Embedded Model (model-2/2026)", "Apache-2.0", Tr.OssNoteFpgen));
        OssNotices.Add(new OssLicenseNotice("curl-impersonate / BoringSSL / nghttp2 / brotli", "curl / MIT / Apache-2.0 / OpenSSL / ISC", Tr.OssNoteCurlImpersonate));
        OssNotices.Add(new OssLicenseNotice("Gemma 4 Tokenizer", "Apache-2.0", Tr.OssNoteTokenizer));
        OssNotices.Add(new OssLicenseNotice("AIStudio2API WAA Port", "MIT", Tr.OssNoteWaaPort));
        OssNotices.Add(new OssLicenseNotice("Boost / OpenSSL / SQLite / libarchive / zstd / ada-url", "BSL-1.0 / Apache-2.0 / Public Domain / BSD", Tr.OssNoteCppLibraries));
        OssNotices.Add(new OssLicenseNotice("Avalonia UI", "MIT", Tr.OssNoteAvalonia));
        OssNotices.Add(new OssLicenseNotice(".NET 10 Runtime & BCL", "MIT", Tr.OssNoteDotNet));
        OssNotices.Add(new OssLicenseNotice("CommunityToolkit.Mvvm", "MIT", Tr.OssNoteMvvmToolkit));
        OssNotices.Add(new OssLicenseNotice("SkiaSharp & HarfBuzzSharp & ANGLE", "MIT / BSD-3-Clause", Tr.OssNoteSkia));
        OssNotices.Add(new OssLicenseNotice("Tmds.DBus.Protocol", "MIT", Tr.OssNoteDBus));
        OssNotices.Add(new OssLicenseNotice("Fluent System Icons", "MIT", Tr.OssNoteFluentIcons));
        if (OperatingSystem.IsAndroid())
        {
            OssNotices.Add(new OssLicenseNotice("AndroidX / Kotlin / kotlinx / Guava ListenableFuture / JSpecify / JetBrains Annotations", "Apache-2.0", Tr.OssNoteAndroidX));
            OssNotices.Add(new OssLicenseNotice(".NET for Android bindings (Xamarin.*)", "MIT", Tr.OssNoteAndroidBindings));
        }
    }

    // Each choice takes effect at once and is saved in the client settings.
    partial void OnSelectedThemeModeChanged(ClientThemeMode value)
    {
        if (!_initialized)
        {
            return;
        }

        Context.Theme.ApplyTheme(value);
        Context.Settings.Update(settings => settings with { Theme = ClientSettingsMapping.FormatTheme(value) });
    }

    partial void OnSelectedAccentOptionChanged(AccentOptionViewModel? value)
    {
        if (!_initialized || value is null)
        {
            return;
        }

        Context.Theme.ApplyAccent(value.Accent);
        Context.Settings.Update(settings => settings with { Accent = ClientSettingsMapping.FormatAccent(value.Accent) });
    }

    partial void OnBackdropEnabledChanged(bool value)
    {
        if (!_initialized)
        {
            return;
        }

        Context.Theme.ApplyBackdrop(value);
        Context.Settings.Update(settings => settings with { Backdrop = ClientSettingsMapping.FormatBackdrop(value) });
    }

    partial void OnSelectedLanguageChanged(LanguagePreference value)
    {
        if (!_initialized)
        {
            return;
        }

        Context.Settings.Update(settings => settings with { Language = ClientSettingValues.FormatLanguage(value) });

        // The switch rebuilds every view, the list that raised this change included; let its input event finish first.
        Context.Dispatcher.Post(() => Locale.Set(value));
    }

    partial void OnAutoStartLocalGatewayChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            string mode = value ? ClientSettingValues.StartupStartOrAttach : ClientSettingValues.StartupManual;
            LocalGatewayStartupMode = mode;
        }
    }

    partial void OnLocalGatewayStartupModeChanged(string value)
    {
        if (_initialized && !_syncingSettings)
        {
            string normalized = ClientSettingValues.NormalizeLocalGatewayStartupMode(value);
            bool autoStartMirror = string.Equals(normalized, ClientSettingValues.StartupStartOrAttach, StringComparison.Ordinal);
            _syncingSettings = true;
            try
            {
                if (AutoStartLocalGateway != autoStartMirror)
                {
                    AutoStartLocalGateway = autoStartMirror;
                }
            }
            finally
            {
                _syncingSettings = false;
            }

            Context.Settings.Update(settings => settings.WithLocalGatewayStartupMode(normalized));
        }
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with { CloseToTray = value });
        }
    }

    partial void OnStartMinimizedChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with { StartMinimized = value });
            if (AutoStartEnabled && SupportsAutoStart)
            {
                _ = SyncAutoStartEntryAsync(enabled: true, startMinimized: value);
            }
        }
    }

    partial void OnTrayLeftClickActionChanged(string value)
    {
        if (_initialized && !_syncingSettings)
        {
            string normalized = ClientSettingValues.NormalizeTrayLeftClickAction(value);
            Context.Settings.Update(settings => settings with { TrayLeftClickAction = normalized });
        }
    }

    partial void OnLocalGatewayExecutableOverrideChanged(string value)
    {
        if (_initialized && !_syncingSettings)
        {
            string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            Context.Settings.Update(settings => settings with { LocalGatewayExecutableOverride = trimmed });
        }
    }

    partial void OnLocalGatewayConfigFileOverrideChanged(string value)
    {
        if (_initialized && !_syncingSettings)
        {
            string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            Context.Settings.Update(settings => settings with { LocalGatewayConfigFileOverride = trimmed });
        }
    }

    partial void OnLocalGatewayExtraEnvTextChanged(string value)
    {
        if (!_initialized || _syncingSettings)
        {
            return;
        }

        if (!ClientSettingValues.TryParseExtraEnvLines(value, out Dictionary<string, string>? parsed, out string? badLine))
        {
            LocalGatewayExtraEnvError = Tr.LocalGatewayExtraEnvInvalidLine(badLine ?? string.Empty);
            return;
        }

        LocalGatewayExtraEnvError = null;
        Context.Settings.Update(settings => settings with { LocalGatewayExtraEnv = parsed });
    }

    partial void OnReducedMotionChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            MotionPreferences.ReducedMotion = value;
            Context.Settings.Update(settings => settings with { ReducedMotion = value });
        }
    }

    partial void OnPageTransitionsEnabledChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            MotionPreferences.PageTransitionsEnabled = value;
            Context.Settings.Update(settings => settings with { PageTransitionsEnabled = value });
        }
    }

    partial void OnSmoothScrollEnabledChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            MotionPreferences.SmoothScrollEnabled = value;
            Context.Settings.Update(settings => settings with { SmoothScrollEnabled = value });
        }
    }

    partial void OnSmoothScrollSpeedChanged(double value)
    {
        double clamped = double.IsFinite(value)
            ? Math.Round(Math.Clamp(value, ClientSettingValues.MinSmoothScrollSpeed, ClientSettingValues.MaxSmoothScrollSpeed), 2)
            : 1.0;
        if (Math.Abs(clamped - value) > 1e-6)
        {
            SmoothScrollSpeed = clamped;
            return;
        }

        if (_initialized && !_syncingSettings)
        {
            MotionPreferences.SmoothScrollSpeed = clamped;
            Context.Settings.Update(settings => settings with { SmoothScrollSpeed = clamped });
        }
    }

    partial void OnLogWrapLinesChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with { LogWrapLines = value });
        }
    }

    partial void OnLogFontSizeChanged(int value)
    {
        int clamped = Math.Clamp(value, ClientSettingValues.MinLogFontSize, ClientSettingValues.MaxLogFontSize);
        if (clamped != value)
        {
            LogFontSize = clamped;
            return;
        }

        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with { LogFontSize = clamped });
        }
    }

    partial void OnAndroidWakeLockModeChanged(string value)
    {
        if (_initialized && !_syncingSettings)
        {
            string normalized = ClientSettingValues.NormalizeWakeLockMode(value);
            Context.Settings.Update(settings => settings with { AndroidWakeLockMode = normalized });
            Context.NotifyAndroidWakeLockModeChanged?.Invoke(normalized);
        }
    }

    partial void OnNotificationsMutedChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with
            {
                Notifications = (settings.Notifications ?? new NotificationSettings()) with { Muted = value },
            });
        }
    }

    partial void OnNotifyQuotaExhaustedChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with
            {
                Notifications = (settings.Notifications ?? new NotificationSettings()) with { QuotaExhausted = value },
            });
        }
    }

    partial void OnNotifyAccountInvalidChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with
            {
                Notifications = (settings.Notifications ?? new NotificationSettings()) with { AccountInvalid = value },
            });
        }
    }

    partial void OnNotifyBackendSwitchedChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with
            {
                Notifications = (settings.Notifications ?? new NotificationSettings()) with { BackendSwitched = value },
            });
        }
    }

    partial void OnNotifyServiceDownChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with
            {
                Notifications = (settings.Notifications ?? new NotificationSettings()) with { ServiceDown = value },
            });
        }
    }

    partial void OnNotifyLocalGatewayFailedChanged(bool value)
    {
        if (_initialized && !_syncingSettings)
        {
            Context.Settings.Update(settings => settings with
            {
                Notifications = (settings.Notifications ?? new NotificationSettings()) with { LocalGatewayFailed = value },
            });
        }
    }

    private void OnSettingsChanged()
    {
        ClientSettings current = Context.Settings.Current;
        string startupMode = current.ResolveLocalGatewayStartupMode();
        bool autoStartLocal = string.Equals(startupMode, ClientSettingValues.StartupStartOrAttach, StringComparison.Ordinal);
        bool closeToTray = current.CloseToTray;
        bool startMinimized = current.StartMinimized;
        string trayAction = ClientSettingValues.NormalizeTrayLeftClickAction(current.TrayLeftClickAction);
        string exeOverride = current.LocalGatewayExecutableOverride ?? string.Empty;
        string cfgOverride = current.LocalGatewayConfigFileOverride ?? string.Empty;
        string envText = ClientSettingValues.FormatExtraEnvLines(current.LocalGatewayExtraEnv);
        bool reducedMotion = current.ReducedMotion;
        bool pageTransitions = current.PageTransitionsEnabled;
        bool smoothScroll = current.SmoothScrollEnabled;
        double smoothScrollSpeed = Math.Clamp(current.SmoothScrollSpeed, ClientSettingValues.MinSmoothScrollSpeed, ClientSettingValues.MaxSmoothScrollSpeed);
        bool logWrapLines = current.LogWrapLines;
        int logFontSize = Math.Clamp(current.LogFontSize, ClientSettingValues.MinLogFontSize, ClientSettingValues.MaxLogFontSize);
        string wakeLockMode = ClientSettingValues.NormalizeWakeLockMode(current.AndroidWakeLockMode);
        NotificationSettings notifications = current.Notifications ?? new NotificationSettings();
        MotionPreferences.Apply(current);
        Context.Dispatcher.Post(() =>
        {
            _syncingSettings = true;
            try
            {
                if (AutoStartLocalGateway != autoStartLocal)
                {
                    AutoStartLocalGateway = autoStartLocal;
                }

                if (!string.Equals(LocalGatewayStartupMode, startupMode, StringComparison.Ordinal))
                {
                    LocalGatewayStartupMode = startupMode;
                }

                if (CloseToTray != closeToTray)
                {
                    CloseToTray = closeToTray;
                }

                if (StartMinimized != startMinimized)
                {
                    StartMinimized = startMinimized;
                }

                if (!string.Equals(TrayLeftClickAction, trayAction, StringComparison.Ordinal))
                {
                    TrayLeftClickAction = trayAction;
                }

                if (!string.Equals(LocalGatewayExecutableOverride, exeOverride, StringComparison.Ordinal))
                {
                    LocalGatewayExecutableOverride = exeOverride;
                }

                if (!string.Equals(LocalGatewayConfigFileOverride, cfgOverride, StringComparison.Ordinal))
                {
                    LocalGatewayConfigFileOverride = cfgOverride;
                }

                if (LocalGatewayExtraEnvError is null && !string.Equals(LocalGatewayExtraEnvText, envText, StringComparison.Ordinal))
                {
                    LocalGatewayExtraEnvText = envText;
                }

                if (ReducedMotion != reducedMotion)
                {
                    ReducedMotion = reducedMotion;
                }

                if (PageTransitionsEnabled != pageTransitions)
                {
                    PageTransitionsEnabled = pageTransitions;
                }

                if (SmoothScrollEnabled != smoothScroll)
                {
                    SmoothScrollEnabled = smoothScroll;
                }

                if (Math.Abs(SmoothScrollSpeed - smoothScrollSpeed) > 1e-6)
                {
                    SmoothScrollSpeed = smoothScrollSpeed;
                }

                if (LogWrapLines != logWrapLines)
                {
                    LogWrapLines = logWrapLines;
                }

                if (LogFontSize != logFontSize)
                {
                    LogFontSize = logFontSize;
                }

                if (!string.Equals(AndroidWakeLockMode, wakeLockMode, StringComparison.Ordinal))
                {
                    AndroidWakeLockMode = wakeLockMode;
                }

                if (NotificationsMuted != notifications.Muted)
                {
                    NotificationsMuted = notifications.Muted;
                }

                if (NotifyQuotaExhausted != notifications.QuotaExhausted)
                {
                    NotifyQuotaExhausted = notifications.QuotaExhausted;
                }

                if (NotifyAccountInvalid != notifications.AccountInvalid)
                {
                    NotifyAccountInvalid = notifications.AccountInvalid;
                }

                if (NotifyBackendSwitched != notifications.BackendSwitched)
                {
                    NotifyBackendSwitched = notifications.BackendSwitched;
                }

                if (NotifyServiceDown != notifications.ServiceDown)
                {
                    NotifyServiceDown = notifications.ServiceDown;
                }

                if (NotifyLocalGatewayFailed != notifications.LocalGatewayFailed)
                {
                    NotifyLocalGatewayFailed = notifications.LocalGatewayFailed;
                }
            }
            finally
            {
                _syncingSettings = false;
            }
        });
    }

    partial void OnAutoStartEnabledChanged(bool value)
    {
        if (_initialized && !_showingAutoStart)
        {
            _ = ToggleAutoStartAsync();
        }
    }

    /// <summary>Shows the platform's auto-start state without applying it again.</summary>
    private void ShowAutoStart(bool enabled)
    {
        _showingAutoStart = true;
        try
        {
            AutoStartEnabled = enabled;
        }
        finally
        {
            _showingAutoStart = false;
        }
    }

    public Task RefreshAsync() => ActivateAsync();

    public override async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (SupportsAutoStart)
        {
            try
            {
                bool enabled = await Context.SystemIntegration.GetAutoStartEnabledAsync(cancellationToken)
                    .ConfigureAwait(false);
                Context.Dispatcher.Post(() => ShowAutoStart(enabled));
            }
            catch
            {
                // Ignore platform auto-start read errors.
            }
        }

        if (SupportsBatteryOptimizationGuide)
        {
            await RefreshBatteryOptimizationStatusAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    public Task RequestIgnoreBatteryOptimizationsAsync() => RunSafelyAsync(async () =>
    {
        if (!SupportsBatteryOptimizationGuide)
        {
            return;
        }

        await Context.SystemIntegration.RequestIgnoreBatteryOptimizationsAsync().ConfigureAwait(false);
        await RefreshBatteryOptimizationStatusAsync().ConfigureAwait(false);
    }, Tr.BatterySettingsOpened);

    private async Task RefreshBatteryOptimizationStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            bool ignoring = await Context.SystemIntegration
                .IsIgnoringBatteryOptimizationsAsync(cancellationToken)
                .ConfigureAwait(false);
            Context.Dispatcher.Post(() =>
            {
                IsIgnoringBatteryOptimizations = ignoring;
                BatteryOptimizationStatusText = DescribeBatteryOptimization(ignoring);
            });
        }
        catch
        {
            // Ignore platform battery status query errors.
        }
    }

    [RelayCommand]
    public Task SetThemeModeAsync(ClientThemeMode mode)
    {
        SelectedThemeMode = mode;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Applies the auto-start switch; the switch runs it as soon as it changes. When the platform
    /// refuses, the switch goes back and the page shows the error.
    /// </summary>
    [RelayCommand]
    public Task ToggleAutoStartAsync()
    {
        bool enabled = AutoStartEnabled;
        bool minimized = StartMinimized;
        return RunSafelyAsync(async () =>
        {
            try
            {
                if (!SupportsAutoStart)
                {
                    throw new PlatformNotSupportedException(Tr.AutoStartUnsupported);
                }

                await Context.SystemIntegration.SetAutoStartEnabledAsync(enabled, minimized).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Context.Dispatcher.Post(() => ShowAutoStart(!enabled));
                throw;
            }
        }, enabled ? Tr.AutoStartEnabled : Tr.AutoStartDisabled);
    }

    private Task SyncAutoStartEntryAsync(bool enabled, bool startMinimized) => RunSafelyAsync(async () =>
    {
        if (!SupportsAutoStart)
        {
            return;
        }

        await Context.SystemIntegration.SetAutoStartEnabledAsync(enabled, startMinimized).ConfigureAwait(false);
    });

    [RelayCommand]
    public void ResetWindowPlacement()
    {
        Context.Settings.Update(static settings => settings with { Window = null });
        Context.RequestWindowPlacementReset();
        Context.Notifications.Notify(NotificationSeverity.Success, Tr.WindowPlacementReset, string.Empty);
    }

    [RelayCommand]
    public Task ResetClientSettingsAsync() => RunSafelyAsync(async () =>
    {
        bool confirmed = await Context.Dialogs.ConfirmAsync(
                Tr.ResetClientSettingsHeader,
                Tr.ResetClientSettingsMessage,
                Tr.ResetClientSettingsButton)
            .ConfigureAwait(false);
        if (!confirmed)
        {
            return;
        }

        ClientSettings defaults = new ClientSettings().Normalize();
        Context.Settings.Update(_ => defaults);

        if (AutoStartEnabled && SupportsAutoStart)
        {
            try
            {
                await Context.SystemIntegration.SetAutoStartEnabledAsync(true, defaults.StartMinimized).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort autostart flag sync during reset.
            }
        }

        Context.Dispatcher.Post(() =>
        {
            _syncingSettings = true;
            try
            {
                LocalGatewayExtraEnvError = null;
                SelectedThemeMode = ClientSettingsMapping.ParseTheme(defaults.Theme);
                SelectedAccentOption = AccentOptions.FirstOrDefault(o => o.Accent == ClientSettingsMapping.ParseAccent(defaults.Accent));
                BackdropEnabled = ClientSettingsMapping.ParseBackdrop(defaults.Backdrop);
                SelectedLanguage = ClientSettingValues.ParseLanguage(defaults.Language);
            }
            finally
            {
                _syncingSettings = false;
            }

            Context.Theme.ApplyTheme(ClientSettingsMapping.ParseTheme(defaults.Theme));
            Context.Theme.ApplyAccent(ClientSettingsMapping.ParseAccent(defaults.Accent));
            Context.Theme.ApplyBackdrop(ClientSettingsMapping.ParseBackdrop(defaults.Backdrop));
            MotionPreferences.Apply(defaults);
            Context.NotifyAndroidWakeLockModeChanged?.Invoke(defaults.AndroidWakeLockMode);
            Locale.Set(ClientSettingValues.ParseLanguage(defaults.Language));
        });
    }, Tr.ClientSettingsReset);

    [RelayCommand]
    public async Task CopyTextAsync(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        await Context.SystemIntegration.CopyTextAsync(text).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Info, Tr.CopiedToClipboard);
    }

    [RelayCommand]
    public Task ClearCredentialVaultAsync() => RunSafelyAsync(async () =>
    {
        bool confirmed = await Context.Dialogs.ConfirmAsync(
                Tr.ClearCredentialVault,
                Tr.ClearVaultMessage,
                Tr.ClearAll)
            .ConfigureAwait(false);
        if (!confirmed)
        {
            return;
        }

        await Context.CredentialVault.ClearAsync().ConfigureAwait(false);
    }, Tr.VaultCleared);

    /// <summary>Opens the diagnostics bundle dialog; works without a connection.</summary>
    [RelayCommand]
    public Task ExportDiagnosticsBundleAsync() => RunSafelyAsync(() => DiagnosticsBundleDialogViewModel.ShowAsync(Context));

    [RelayCommand]
    public Task ClearDiagnosticRecordsAsync() => RunSafelyAsync(async () =>
    {
        bool confirmed = await Context.Dialogs.ConfirmAsync(
                Tr.ClearDiagnosticRecords,
                Tr.ClearDiagnosticRecordsMessage,
                Tr.Clear)
            .ConfigureAwait(false);
        if (!confirmed)
        {
            return;
        }

        Context.Diagnostics.Clear();
        Context.Notifications.Notify(NotificationSeverity.Success, Tr.DiagnosticRecordsCleared, string.Empty);
    });

    [RelayCommand]
    public Task OpenClientStateDirectoryAsync() => RunSafelyAsync(async () =>
    {
        await Context.SystemIntegration.OpenDirectoryAsync(ClientStateDir).ConfigureAwait(false);
    });

    [RelayCommand]
    public Task CopyMplSourceOffersAsync() => RunSafelyAsync(async () =>
    {
        StringBuilder sb = new();
        sb.AppendLine(Tr.SourceOffersCopyHeading);
        foreach (MplSourceOfferNotice offer in MplSourceOffers)
        {
            sb.AppendLine($"- {offer.Component} [{offer.VersionTag}]");
            sb.AppendLine(Tr.SourceOfferRepository(offer.RepositoryUrl));
            sb.AppendLine(Tr.SourceOfferInstructions(offer.Instructions));
        }

        await Context.SystemIntegration.CopyTextAsync(sb.ToString().TrimEnd()).ConfigureAwait(false);
    }, Tr.SourceOffersCopied);

    [RelayCommand]
    public Task OpenBundledNoticesDirectoryAsync() => RunSafelyAsync(async () =>
    {
        string? dir = Context.PlatformPaths.FindBundledNoticesDirectory();
        if (string.IsNullOrWhiteSpace(dir))
        {
            throw new DirectoryNotFoundException(Tr.BundledNoticesNotFound);
        }

        try
        {
            await Context.SystemIntegration.OpenDirectoryAsync(dir).ConfigureAwait(false);
        }
        catch (PlatformNotSupportedException)
        {
            string summary = ReadBundledNoticesSummary(dir);
            await Context.Dialogs.ShowInfoAsync(Tr.BundledNoticesTitle, summary).ConfigureAwait(false);
        }
    });

    internal static string ReadBundledNoticesSummary(string noticesDir)
    {
        var sb = new StringBuilder();
        sb.Append(Tr.BundledFolderLabel).AppendLine(noticesDir);

        string sourceOfferPath = Path.Combine(noticesDir, "SOURCE_OFFER.md");
        if (File.Exists(sourceOfferPath))
        {
            sb.AppendLine();
            sb.AppendLine("── SOURCE_OFFER.md ──");
            sb.AppendLine(ReadBoundedText(sourceOfferPath, 6000));
        }

        string noticesPath = Path.Combine(noticesDir, "THIRD_PARTY_NOTICES.md");
        if (File.Exists(noticesPath))
        {
            sb.AppendLine();
            sb.AppendLine("── THIRD_PARTY_NOTICES.md ──");
            sb.AppendLine(ReadBoundedText(noticesPath, 6000));
        }

        if (!File.Exists(sourceOfferPath) && !File.Exists(noticesPath))
        {
            sb.AppendLine();
            sb.AppendLine(Tr.NoticeFilesMissing);
        }

        return sb.ToString().TrimEnd();
    }

    private static string ReadBoundedText(string filePath, int maxChars)
    {
        string content = File.ReadAllText(filePath, Encoding.UTF8).Trim();
        if (content.Length <= maxChars)
        {
            return content;
        }

        return string.Concat(content.AsSpan(0, maxChars), Tr.TextTruncated);
    }
}
