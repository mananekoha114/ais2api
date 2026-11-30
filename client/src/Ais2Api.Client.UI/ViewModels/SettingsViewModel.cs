// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Text;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.Themes;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record OssLicenseNotice(string Component, string License, string Notes);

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
/// Module 10: Client preferences (theme, minimize-to-tray, auto-start), local credential vault cleanup,
/// MPL-2.0 source code offers, and open-source license notices.
/// </summary>
public sealed partial class SettingsViewModel : ModuleViewModelBase
{
    private readonly bool _initialized;

    public SettingsViewModel(UiAppContext context)
        : base(context, NavigationModule.Settings)
    {
        ClientSettings settings = context.Settings.Current;
        AccentOptions = [.. Enum.GetValues<ClientAccent>().Select(static accent => new AccentOptionViewModel(accent))];
        SelectedThemeMode = context.Theme.CurrentMode;
        SelectedAccentOption = AccentOptions.FirstOrDefault(option => option.Accent == context.Theme.CurrentAccent);
        BackdropEnabled = context.Theme.BackdropEnabled;
        SelectedLanguage = ClientSettingValues.ParseLanguage(settings.Language);
        CloseToTray = settings.CloseToTray;

        AddSourceOffers();

        OssNotices.Add(new OssLicenseNotice("ais2api & ais2api-client", "MPL-2.0", "Core C++ gateway & cross-platform Avalonia client."));
        OssNotices.Add(new OssLicenseNotice("SpiderMonkey 158.0.1 & ICU", "MPL-2.0 / Unicode-3.0", "Embedded Firefox JavaScript engine and Unicode runtime."));
        OssNotices.Add(new OssLicenseNotice("Camoufox 158.0.1-beta.41 & Camoufox Launcher", "MPL-2.0 / MIT", "Bundled anti-fingerprint Firefox browser runtime & launcher."));
        OssNotices.Add(new OssLicenseNotice("fpgen & Embedded Model (model-2/2026)", "Apache-2.0", "Browser fingerprint generator and embedded statistical model."));
        OssNotices.Add(new OssLicenseNotice("curl-impersonate / BoringSSL / nghttp2 / brotli", "curl / MIT / Apache-2.0 / OpenSSL / ISC", "Firefox TLS/HTTP2 network fingerprint stack."));
        OssNotices.Add(new OssLicenseNotice("Gemma 4 Tokenizer", "Apache-2.0", "Local prompt token counting tokenizer."));
        OssNotices.Add(new OssLicenseNotice("AIStudio2API WAA Port", "MIT", "WAA runtime compatibility layer."));
        OssNotices.Add(new OssLicenseNotice("Boost / OpenSSL / SQLite / libarchive / zstd / ada-url", "BSL-1.0 / Apache-2.0 / Public Domain / BSD", "Core C++ networking, cryptography, storage, archive, and URL libraries."));
        OssNotices.Add(new OssLicenseNotice("Avalonia UI", "MIT", "Cross-platform .NET UI framework & Fluent2Theme."));
        OssNotices.Add(new OssLicenseNotice(".NET 10 Runtime & BCL", "MIT", ".NET 10 NativeAOT runtime, System.IO.Pipelines, System.Text.Json."));
        OssNotices.Add(new OssLicenseNotice("CommunityToolkit.Mvvm", "MIT", "Source-generated AOT-compatible MVVM toolkit."));
        OssNotices.Add(new OssLicenseNotice("SkiaSharp & HarfBuzzSharp & ANGLE", "MIT / BSD-3-Clause", "2D rendering, text shaping, and OpenGL ES translation layer."));
        OssNotices.Add(new OssLicenseNotice("Tmds.DBus.Protocol", "MIT", "Linux D-Bus protocol library for desktop integration & Secret Service."));
        OssNotices.Add(new OssLicenseNotice("Fluent System Icons", "MIT", "Microsoft icon set shared with the WebUI, embedded as vector paths."));
        if (OperatingSystem.IsAndroid())
        {
            OssNotices.Add(new OssLicenseNotice("AndroidX / Kotlin / kotlinx / Guava ListenableFuture / JSpecify / JetBrains Annotations", "Apache-2.0", "Android support libraries bundled in the APK."));
            OssNotices.Add(new OssLicenseNotice(".NET for Android bindings (Xamarin.*)", "MIT", "Managed bindings for the bundled Android libraries."));
        }

        _initialized = true;
    }

    public override string Title => Tr.SettingsTitle;

    public bool SupportsTray => Context.SystemIntegration.SupportsTray;
    public bool SupportsAutoStart => Context.SystemIntegration.SupportsAutoStart;
    public bool SupportsBatteryOptimizationGuide => Context.SystemIntegration.SupportsBatteryOptimizationGuide;
    public bool IsPersistentVaultAvailable => Context.CredentialVault.IsPersistentStorageAvailable;
    public string ClientStateDir => Context.PlatformPaths.Resolve().ClientStateDir;
    public bool HasBundledNoticesDirectory => !string.IsNullOrWhiteSpace(Context.PlatformPaths.FindBundledNoticesDirectory());

    /// <summary>Mica needs Windows 11 (build 22000); elsewhere the window always draws a solid color.</summary>
    public bool SupportsMica => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public ObservableCollection<MplSourceOfferNotice> MplSourceOffers { get; } = [];
    public ObservableCollection<OssLicenseNotice> OssNotices { get; } = [];

    /// <summary>The accent swatches, the system accent first.</summary>
    public IReadOnlyList<AccentOptionViewModel> AccentOptions { get; }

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
    private bool _closeToTray = true;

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
        BatteryOptimizationStatusText = DescribeBatteryOptimization(IsIgnoringBatteryOptimizations);
    }

    private static string DescribeBatteryOptimization(bool ignoring) =>
        ignoring ? Tr.BatteryExempt : Tr.BatteryRestricted;

    private void AddSourceOffers()
    {
        MplSourceOffers.Add(new MplSourceOfferNotice(
            "ais2api & ais2api-client",
            "MPL-2.0 (v0.2.0)",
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

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_initialized)
        {
            Context.Settings.Update(settings => settings with { CloseToTray = value });
        }
    }

    public override async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (SupportsAutoStart)
        {
            try
            {
                AutoStartEnabled = await Context.SystemIntegration.GetAutoStartEnabledAsync(cancellationToken)
                    .ConfigureAwait(false);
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

    [RelayCommand]
    public Task ToggleAutoStartAsync() => RunSafelyAsync(async () =>
    {
        if (!SupportsAutoStart)
        {
            throw new PlatformNotSupportedException(Tr.AutoStartUnsupported);
        }

        await Context.SystemIntegration.SetAutoStartEnabledAsync(AutoStartEnabled).ConfigureAwait(false);
    }, AutoStartEnabled ? Tr.AutoStartEnabled : Tr.AutoStartDisabled);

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
