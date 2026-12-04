// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The settings service, the settings page and the shell's pane state; none of these change the language.</summary>
public sealed class ClientSettingsTests
{
    private static IAcpTransport NoTransport(Core.Workspace.GatewayProfile profile, string? key) =>
        throw new InvalidOperationException("Settings tests never connect.");

    [Fact]
    public void Update_SavesOnceAfterThePause()
    {
        var time = new ManualTimeProvider();
        var saved = new List<ClientSettings>();
        using var service = new ClientSettingsService(new ClientSettings(), saved.Add, time);
        int changes = 0;
        service.Changed += () => changes++;

        service.Update(static s => s with { Theme = "dark" });
        time.Advance(TimeSpan.FromMilliseconds(300));
        service.Update(static s => s with { Accent = "teal" });
        service.Update(static s => s with { Accent = "teal" });

        Assert.Equal(2, changes);
        Assert.Equal("teal", service.Current.Accent);
        time.Advance(TimeSpan.FromMilliseconds(400));
        Assert.Empty(saved);

        time.Advance(TimeSpan.FromMilliseconds(100));
        ClientSettings written = Assert.Single(saved);
        Assert.Equal(("dark", "teal"), (written.Theme, written.Accent));

        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Single(saved);
    }

    [Fact]
    public void Flush_SavesAPendingChangeNow_AndDisposeSavesTheLastOne()
    {
        var time = new ManualTimeProvider();
        var saved = new List<ClientSettings>();
        var service = new ClientSettingsService(new ClientSettings(), saved.Add, time);

        service.Flush();
        Assert.Empty(saved);

        service.Update(static s => s with { CloseToTray = false });
        service.Flush();
        Assert.False(Assert.Single(saved).CloseToTray);

        service.Update(static s => s with { PaneExpanded = false });
        service.Dispose();
        Assert.Equal(2, saved.Count);
        Assert.False(saved[1].PaneExpanded);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, saved.Count);
    }

    [Fact]
    public void AFailedSave_IsTriedAgainWithTheNextFlush()
    {
        int attempts = 0;
        var saved = new List<ClientSettings>();
        using var service = new ClientSettingsService(new ClientSettings(), settings =>
        {
            if (++attempts == 1)
            {
                throw new IOException("The disk is full.");
            }

            saved.Add(settings);
        }, new ManualTimeProvider());

        service.Update(static s => s with { Theme = "light" });
        service.Flush();
        Assert.IsType<IOException>(service.LastSaveError);
        Assert.Empty(saved);

        service.Flush();
        Assert.Null(service.LastSaveError);
        Assert.Equal("light", Assert.Single(saved).Theme);
    }

    [Fact]
    public void ForStore_ReadsTheFileAndWritesChangesBack()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ais2api-ui-settings-{Guid.NewGuid():N}");
        try
        {
            var store = new ClientSettingsStore(dir);
            store.Save(new ClientSettings { Accent = "purple" });

            using (ClientSettingsService service = ClientSettingsService.ForStore(store, new ManualTimeProvider()))
            {
                Assert.Equal("purple", service.Current.Accent);
                service.Update(static s => s with { Accent = "slate" });
            }

            Assert.Equal("slate", store.Load().Accent);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("dark", ClientThemeMode.Dark)]
    [InlineData("LIGHT", ClientThemeMode.Light)]
    [InlineData("system", ClientThemeMode.System)]
    [InlineData("2", ClientThemeMode.System)]
    [InlineData("sepia", ClientThemeMode.System)]
    [InlineData(null, ClientThemeMode.System)]
    public void Theme_ParsesKnownNamesOnly(string? value, ClientThemeMode expected) =>
        Assert.Equal(expected, ClientSettingsMapping.ParseTheme(value));

    [Theory]
    [InlineData("teal", ClientAccent.Teal)]
    [InlineData("System", ClientAccent.System)]
    [InlineData("3", ClientAccent.Blue)]
    [InlineData("orange", ClientAccent.Blue)]
    public void Accent_ParsesKnownNamesOnly(string? value, ClientAccent expected)
    {
        Assert.Equal(expected, ClientSettingsMapping.ParseAccent(value));
        Assert.Equal(expected, ClientSettingsMapping.ParseAccent(ClientSettingsMapping.FormatAccent(expected)));
    }

    [Theory]
    [InlineData("mica", true)]
    [InlineData("solid", false)]
    [InlineData(" Solid ", false)]
    [InlineData("acrylic", true)]
    public void Backdrop_OnlySolidTurnsMicaOff(string value, bool expected) =>
        Assert.Equal(expected, ClientSettingsMapping.ParseBackdrop(value));

    [Fact]
    public async Task SettingsPage_AppliesAndSavesEachChoice()
    {
        ClientSettingsService settings = ClientSettingsService.InMemory();
        var (ctx, _, _, theme, _, _) = TestContextFactory.Create(NoTransport, settings: settings);
        await using var shell = new MainShellViewModel(ctx);
        SettingsViewModel page = shell.Settings;

        page.ThemeIndex = 2;
        Assert.Equal(ClientThemeMode.Dark, theme.CurrentMode);
        Assert.Equal("dark", settings.Current.Theme);

        page.SelectedAccentOption = page.AccentOptions.Single(static option => option.Accent == ClientAccent.Teal);
        Assert.Equal(ClientAccent.Teal, theme.CurrentAccent);
        Assert.Equal("teal", settings.Current.Accent);

        page.BackdropEnabled = false;
        Assert.False(theme.BackdropEnabled);
        Assert.Equal("solid", settings.Current.Backdrop);

        page.CloseToTray = false;
        Assert.False(settings.Current.CloseToTray);

        // An out-of-range selection (an empty list) changes nothing.
        page.ThemeIndex = -1;
        Assert.Equal(ClientThemeMode.Dark, page.SelectedThemeMode);
    }

    [Fact]
    public async Task SettingsPage_StartsFromTheAppliedThemeAndSavedChoices()
    {
        ClientSettingsService settings = ClientSettingsService.InMemory(new ClientSettings { Language = "zh-CN", CloseToTray = false });
        var (ctx, _, _, theme, _, _) = TestContextFactory.Create(NoTransport, settings: settings);
        theme.ApplyTheme(ClientThemeMode.Light);
        theme.ApplyAccent(ClientAccent.Plum);
        theme.ApplyBackdrop(false);

        await using var shell = new MainShellViewModel(ctx);
        SettingsViewModel page = shell.Settings;

        Assert.Equal(1, page.ThemeIndex);
        Assert.Equal(ClientAccent.Plum, page.SelectedAccentOption?.Accent);
        Assert.False(page.BackdropEnabled);
        Assert.Equal(1, page.LanguageIndex);
        Assert.False(page.CloseToTray);
        Assert.Equal(Enum.GetValues<ClientAccent>().Length, page.AccentOptions.Count);
        Assert.True(page.AccentOptions[0].IsSystem);
        Assert.Null(page.AccentOptions[0].Swatch);
        Assert.All(page.AccentOptions.Skip(1), static option => Assert.NotNull(option.Swatch));

        // Reading the saved choices back must not count as a change.
        Assert.Equal(new ClientSettings { Language = "zh-CN", CloseToTray = false }, settings.Current);
    }

    [Fact]
    public async Task Shell_RestoresAndSavesThePaneState()
    {
        ClientSettingsService settings = ClientSettingsService.InMemory(new ClientSettings { PaneExpanded = false });
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(NoTransport, settings: settings);
        await using var shell = new MainShellViewModel(ctx);
        shell.UpdateViewportWidth(1280);

        Assert.True(shell.IsPaneCollapsed);
        Assert.False(shell.IsPaneOpen);

        shell.TogglePane();
        Assert.True(settings.Current.PaneExpanded);

        shell.TogglePane();
        Assert.False(settings.Current.PaneExpanded);
    }
}

/// <summary>
/// Settings that switch the process-wide language. They run alone with the other headless tests, on the
/// session's UI thread, which owns the application resources a switch rewrites.
/// </summary>
[Collection(HeadlessCollection.Name)]
public sealed class ClientSettingsLanguageTests(HeadlessSessionFixture fixture)
{
    [Fact]
    public Task Bootstrap_AppliesTheSavedLanguageThemeAccentAndBackdrop() =>
        fixture.Session.Dispatch(async () =>
        {
            ClientSettingsService settings = ClientSettingsService.InMemory(
                new ClientSettings { Theme = "dark", Accent = "slate", Backdrop = "solid", Language = "en" });
            var (ctx, _, _, theme, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Never connects."),
                settings: settings);
            try
            {
                ClientBootstrap.Apply(ctx);

                Assert.Equal(ClientLanguage.En, Locale.Current);
                Assert.Equal(ClientThemeMode.Dark, theme.CurrentMode);
                Assert.Equal(ClientAccent.Slate, theme.CurrentAccent);
                Assert.False(theme.BackdropEnabled);

                await using var shell = new MainShellViewModel(ctx);
                Assert.Equal("Overview", shell.NavigationItems[0].Label);
                Assert.Equal(2, shell.Settings.LanguageIndex);
                Assert.Equal(2, shell.Settings.ThemeIndex);
                Assert.Equal(ClientAccent.Slate, shell.Settings.SelectedAccentOption?.Accent);
            }
            finally
            {
                Locale.Set(ClientLanguage.ZhCn);
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task SettingsPage_LanguageChoiceSwitchesAndSaves() =>
        fixture.Session.Dispatch(async () =>
        {
            ClientSettingsService settings = ClientSettingsService.InMemory();
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Never connects."),
                settings: settings);
            await using var shell = new MainShellViewModel(ctx);
            try
            {
                // The test dispatcher runs the posted switch at once.
                shell.Settings.LanguageIndex = 2;
                Assert.Equal("en", settings.Current.Language);
                Assert.Equal(ClientLanguage.En, Locale.Current);

                shell.Settings.LanguageIndex = 0;
                Assert.Equal("system", settings.Current.Language);
                Assert.Equal(Locale.DetectSystem(), Locale.Current);

                shell.Settings.LanguageIndex = 1;
                Assert.Equal("zh-CN", settings.Current.Language);
                Assert.Equal(ClientLanguage.ZhCn, Locale.Current);
            }
            finally
            {
                Locale.Set(ClientLanguage.ZhCn);
            }

            return true;
        }, CancellationToken.None);
}
