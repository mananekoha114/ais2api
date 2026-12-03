// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;
using Ais2Api.Acp.Protocol;
using Ais2Api.Client.Core.Localization;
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
