// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;
using Ais2Api.Acp.Protocol;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The settings page: theme cards, the auto-start switch, the data and about groups, notices.</summary>
public sealed partial class SettingsTests
{
    [GeneratedRegex(@"project\s*\(\s*ais2api\s+VERSION\s+([0-9]+\.[0-9]+\.[0-9]+)")]
    private static partial Regex CMakeProjectVersion();

    [Fact]
    public void ChoosingAThemeCard_AppliesAndSavesTheTheme()
    {
        var (ctx, _, _, theme, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var settings = new SettingsViewModel(ctx);

        Assert.Equal(
            [ClientThemeMode.System, ClientThemeMode.Light, ClientThemeMode.Dark],
            settings.ThemeOptions.Select(static o => o.Mode));
        Assert.Equal(["跟随系统", "浅色", "深色"], settings.ThemeOptions.Select(static o => o.Label));

        // The card list binds its selected index.
        settings.ThemeIndex = 2;
        Assert.Equal(ClientThemeMode.Dark, theme.CurrentMode);
        Assert.Equal("dark", ctx.Settings.Current.Theme);

        settings.ThemeIndex = 1;
        Assert.Equal(ClientThemeMode.Light, theme.CurrentMode);
        Assert.Equal("light", ctx.Settings.Current.Theme);

        // An index the list does not have changes nothing.
        settings.ThemeIndex = -1;
        Assert.Equal(ClientThemeMode.Light, settings.SelectedThemeMode);
    }

    [Fact]
    public async Task TheAutoStartSwitch_AppliesAtOnce_AndGoesBackWhenThePlatformRefuses()
    {
        var (ctx, _, _, _, sys, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        sys.AutoStartValue = true;
        var settings = new SettingsViewModel(ctx);

        // Showing the platform's state does not apply it again.
        await settings.ActivateAsync();
        Assert.True(settings.AutoStartEnabled);
        Assert.Equal(0, sys.AutoStartChangeCount);

        settings.AutoStartEnabled = false;
        Assert.False(sys.AutoStartValue);
        Assert.Equal(1, sys.AutoStartChangeCount);
        Assert.False(settings.HasError);

        sys.FailAutoStartChanges = true;
        settings.AutoStartEnabled = true;
        Assert.Equal(2, sys.AutoStartChangeCount);
        Assert.False(settings.AutoStartEnabled);
        Assert.False(sys.AutoStartValue);
        Assert.True(settings.HasError);
        Assert.Contains("denied", settings.ErrorMessage, StringComparison.Ordinal);

        // Putting the switch back is not another change.
        Assert.Equal(2, sys.AutoStartChangeCount);
    }

    [Fact]
    public void TheVersion_ComesFromTheAssembly_WithoutBuildMetadata()
    {
        Assert.Equal("0.2.0", AppInfo.StripBuildMetadata("0.2.0+6adf30e"));
        Assert.Equal("0.2.0", AppInfo.StripBuildMetadata("0.2.0"));

        string version = AppInfo.Version;
        Assert.False(string.IsNullOrWhiteSpace(version));
        Assert.DoesNotContain('+', version);
        Assert.Equal(AcpProtocolConstants.DefaultClientVersion, version);
        string? cmakeLists = FindRepositoryFile("CMakeLists.txt");
        if (cmakeLists is not null)
        {
            Match match = CMakeProjectVersion().Match(File.ReadAllText(cmakeLists));
            Assert.True(match.Success);
            Assert.Equal(match.Groups[1].Value, version);
        }

        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var settings = new SettingsViewModel(ctx);
        Assert.Equal(version, settings.AppVersion);
        Assert.Equal(Tr.AppVersionLine(version), settings.AppVersionText);
        Assert.Equal($"MPL-2.0 (v{version})", settings.MplSourceOffers[0].VersionTag);
    }

    [Fact]
    public async Task TheDataGroup_SaysWhereKeysAreKept_AndCopiesAVersion()
    {
        var (ctx, _, _, _, sys, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var settings = new SettingsViewModel(ctx);

        // The test vault keeps keys in memory only.
        Assert.False(settings.IsPersistentVaultAvailable);
        Assert.Equal(Tr.VaultMemoryOnly, settings.VaultStorageText);

        await settings.OpenClientStateDirectoryAsync();
        Assert.Equal(settings.ClientStateDir, sys.LastOpenedDirectory);

        await settings.CopyTextAsync(settings.AppVersion);
        Assert.Equal(AppInfo.Version, sys.LastCopiedText);
        await settings.CopyTextAsync(settings.MplSourceOffers[1].RepositoryUrl);
        Assert.Equal("https://github.com/mananekoha114/ais2api-spidermonkey", sys.LastCopiedText);
    }

    [Fact]
    public void SwitchingTheLanguage_RebuildsTheNotices()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var settings = new SettingsViewModel(ctx);
        OssLicenseNotice first = settings.OssNotices[0];
        Assert.Equal("C++ 网关与跨平台 Avalonia 客户端", first.Notes);
        Assert.Equal("MPL-2.0 · C++ 网关与跨平台 Avalonia 客户端", first.Description);

        using (Locale.Override(ClientLanguage.En))
        {
            settings.NotifyLanguageChanged();
            Assert.Equal("The C++ gateway and the cross-platform Avalonia client", settings.OssNotices[0].Notes);
            Assert.Equal("Dark", settings.ThemeOptions[2].Label);
            Assert.Equal(Tr.VaultMemoryOnly, settings.VaultStorageText);
            Assert.StartsWith("No system credential store", settings.VaultStorageText, StringComparison.Ordinal);
        }

        settings.NotifyLanguageChanged();
        Assert.Equal(first, settings.OssNotices[0]);
    }

    [Fact]
    public void NotificationSwitches_PersistImmediately_AndSyncExternalSettingsChanges()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var settings = new SettingsViewModel(ctx);

        Assert.True(settings.SupportsLocalGatewayHost);
        Assert.True(settings.NotifyQuotaExhausted);
        Assert.True(settings.NotifyAccountInvalid);
        Assert.True(settings.NotifyBackendSwitched);
        Assert.True(settings.NotifyServiceDown);
        Assert.True(settings.NotifyLocalGatewayFailed);

        settings.NotifyQuotaExhausted = false;
        settings.NotifyAccountInvalid = false;
        settings.NotifyBackendSwitched = false;
        settings.NotifyServiceDown = false;
        settings.NotifyLocalGatewayFailed = false;

        Assert.False(ctx.Settings.Current.Notifications.QuotaExhausted);
        Assert.False(ctx.Settings.Current.Notifications.AccountInvalid);
        Assert.False(ctx.Settings.Current.Notifications.BackendSwitched);
        Assert.False(ctx.Settings.Current.Notifications.ServiceDown);
        Assert.False(ctx.Settings.Current.Notifications.LocalGatewayFailed);

        ctx.Settings.Update(static s => s with
        {
            Notifications = s.Notifications with { QuotaExhausted = true, ServiceDown = true },
        });
        Assert.True(settings.NotifyQuotaExhausted);
        Assert.False(settings.NotifyAccountInvalid);
        Assert.True(settings.NotifyServiceDown);

        var (macCtx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException(), isMacOs: true);
        var macSettings = new SettingsViewModel(macCtx);
        Assert.False(macSettings.SupportsLocalGatewayHost);
    }

    [Fact]
    public async Task BatchD5Part1_StartupModes_MinimizedAutostart_Overrides_AndResets_Work()
    {
        var (ctx, dialogs, _, theme, sys, host) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        ctx.WorkspaceState.CompleteOnboarding();
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-keep",
            Name = "KeepMe",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://keep.example.com/api/acp/v1",
            CredentialKey = "gateway:remote-keep:admin_key",
            AutoConnect = false,
        });
        await ctx.CredentialVault.SaveSecretAsync("gateway:remote-keep:admin_key", "KeepSecret!2026");

        await using var shell = new MainShellViewModel(ctx);
        SettingsViewModel settings = shell.Settings;

        // 1. Three-state startup mode syncs with legacy AutoStartLocalGateway and RunStartupAsync attach_only.
        settings.LocalGatewayStartupModeIndex = 1; // attach_only
        Assert.Equal(ClientSettingValues.StartupAttachOnly, ctx.Settings.Current.LocalGatewayStartupMode);
        Assert.False(ctx.Settings.Current.AutoStartLocalGateway);

        host.TryAttachSucceeds = false;
        await shell.RunStartupAsync();
        Assert.Equal(1, host.TryAttachCount);
        Assert.Equal(0, host.StartOrAttachCount);

        // 2. StartMinimized syncs --minimized to autostart entry when autostart is enabled.
        settings.AutoStartEnabled = true;
        Assert.True(sys.AutoStartValue);
        Assert.False(sys.LastAutoStartMinimized);

        settings.StartMinimized = true;
        Assert.True(ctx.Settings.Current.StartMinimized);
        Assert.True(sys.LastAutoStartMinimized);

        // 3. Tray left click action and host overrides (with env validation).
        settings.TrayLeftClickActionIndex = 1; // toggle
        Assert.Equal(ClientSettingValues.TrayLeftClickToggle, ctx.Settings.Current.TrayLeftClickAction);

        settings.LocalGatewayExecutableOverride = " /opt/custom/ais2api ";
        settings.LocalGatewayConfigFileOverride = " /etc/ais2api/custom.json ";
        Assert.Equal("/opt/custom/ais2api", ctx.Settings.Current.LocalGatewayExecutableOverride);
        Assert.Equal("/etc/ais2api/custom.json", ctx.Settings.Current.LocalGatewayConfigFileOverride);

        settings.LocalGatewayExtraEnvText = "INVALID_LINE_NO_EQUALS";
        Assert.NotNull(settings.LocalGatewayExtraEnvError);
        Assert.Null(ctx.Settings.Current.LocalGatewayExtraEnv);

        settings.LocalGatewayExtraEnvText = "# comment\nAIS2API_CONSOLE_FORMAT=json\nAIS2API_API_KEY=super-secret-value";
        Assert.Null(settings.LocalGatewayExtraEnvError);
        Assert.Equal("json", ctx.Settings.Current.LocalGatewayExtraEnv!["AIS2API_CONSOLE_FORMAT"]);
        Assert.Equal("super-secret-value", ctx.Settings.Current.LocalGatewayExtraEnv["AIS2API_API_KEY"]);

        // 4. ResetWindowPlacement clears Window and raises the window reset event.
        ctx.Settings.Update(s => s with { Window = new WindowPlacement { X = 10, Y = 20, Width = 800, Height = 600 } });
        int resetEvents = 0;
        ctx.WindowPlacementResetRequested += () => resetEvents++;
        settings.ResetWindowPlacementCommand.Execute(null);
        Assert.Null(ctx.Settings.Current.Window);
        Assert.Equal(1, resetEvents);

        // 5. ResetClientSettings restores defaults while preserving gateway profiles and credentials.
        settings.ThemeIndex = 2; // dark
        dialogs.ConfirmResult = true;
        await settings.ResetClientSettingsAsync();

        Assert.Equal("system", ctx.Settings.Current.Theme);
        Assert.Equal(ClientThemeMode.System, theme.CurrentMode);
        Assert.Equal(ClientSettingValues.StartupStartOrAttach, ctx.Settings.Current.ResolveLocalGatewayStartupMode());
        Assert.False(ctx.Settings.Current.StartMinimized);
        Assert.False(sys.LastAutoStartMinimized);
        Assert.Equal(ClientSettingValues.TrayLeftClickActivate, ctx.Settings.Current.TrayLeftClickAction);
        Assert.Null(ctx.Settings.Current.LocalGatewayExecutableOverride);
        Assert.Null(ctx.Settings.Current.LocalGatewayExtraEnv);
        Assert.NotNull(ctx.Workspace.GetGateway("remote-keep"));
        Assert.Equal("KeepSecret!2026", await ctx.CredentialVault.LoadSecretAsync("gateway:remote-keep:admin_key"));
    }

    [Fact]
    public async Task BatchD5Part2_Motion_LogDisplay_Dnd_AndAndroidWakeLock_SyncLive()
    {
        Ais2Api.Client.UI.Controls.MotionPreferences.ResetToDefaults();
        try
        {
            string? notifiedWakeLockMode = null;
            var (baseCtx, _, _, _, sys, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
            sys.SupportsBatteryOptimizationGuide = true;
            var ctx = new UiAppContext
            {
                Workspace = baseCtx.Workspace,
                CredentialVault = baseCtx.CredentialVault,
                PlatformPaths = baseCtx.PlatformPaths,
                SystemIntegration = baseCtx.SystemIntegration,
                VaultSync = baseCtx.VaultSync,
                Dialogs = baseCtx.Dialogs,
                Files = baseCtx.Files,
                Theme = baseCtx.Theme,
                Notifications = baseCtx.Notifications,
                Dispatcher = baseCtx.Dispatcher,
                LocalGatewayHost = baseCtx.LocalGatewayHost,
                Settings = baseCtx.Settings,
                WorkspaceState = baseCtx.WorkspaceState,
                NotifyAndroidWakeLockModeChanged = mode => notifiedWakeLockMode = mode,
            };

            await using var shell = new MainShellViewModel(ctx);
            SettingsViewModel settings = shell.Settings;
            LogsViewModel logs = shell.Logs;

            // Motion preferences propagate immediately.
            settings.ReducedMotion = true;
            settings.PageTransitionsEnabled = false;
            settings.SmoothScrollEnabled = false;
            settings.SmoothScrollSpeed = 2.25;
            Assert.True(Ais2Api.Client.UI.Controls.MotionPreferences.ReducedMotion);
            Assert.False(Ais2Api.Client.UI.Controls.MotionPreferences.EffectivePageTransitionsEnabled);
            Assert.False(Ais2Api.Client.UI.Controls.MotionPreferences.EffectiveSmoothScrollEnabled);
            Assert.Equal(2.25, Ais2Api.Client.UI.Controls.MotionPreferences.SmoothScrollSpeed, 2);

            // Logs wrap and font size stay synchronized bidirectionally between LogsViewModel and SettingsViewModel.
            settings.LogWrapLines = true;
            settings.LogFontSize = 16;
            Assert.True(logs.WrapLines);
            Assert.Equal(16, logs.LogFontSize);

            logs.IncreaseLogFontSizeCommand.Execute(null);
            Assert.Equal(17, settings.LogFontSize);
            Assert.Equal(17, ctx.Settings.Current.LogFontSize);

            logs.WrapLines = false;
            Assert.False(settings.LogWrapLines);
            Assert.False(ctx.Settings.Current.LogWrapLines);

            // Global DND switch persists and mutes notifications.
            settings.NotificationsMuted = true;
            Assert.True(ctx.Settings.Current.Notifications.Muted);
            Assert.False(Ais2Api.Client.Core.Formatting.NotificationSettingsExtensions.IsEnabled(
                ctx.Settings.Current.Notifications,
                Ais2Api.Client.Core.Formatting.NotificationCategory.ServiceDown));

            // Android WakeLock mode updates settings and invokes live foreground service hook.
            Assert.True(settings.SupportsAndroidWakeLock);
            settings.AndroidWakeLockModeIndex = 1; // timed_6h
            Assert.Equal(ClientSettingValues.WakeLockTimed6h, ctx.Settings.Current.AndroidWakeLockMode);
            Assert.Equal(ClientSettingValues.WakeLockTimed6h, notifiedWakeLockMode);

            settings.AndroidWakeLockModeIndex = 2; // off
            Assert.Equal(ClientSettingValues.WakeLockOff, notifiedWakeLockMode);
        }
        finally
        {
            Ais2Api.Client.UI.Controls.MotionPreferences.ResetToDefaults();
        }
    }

    private static string? FindRepositoryFile(string name)
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, name);
            if (File.Exists(candidate) && Directory.Exists(Path.Combine(dir.FullName, "client")))
            {
                return candidate;
            }
        }

        return null;
    }
}
