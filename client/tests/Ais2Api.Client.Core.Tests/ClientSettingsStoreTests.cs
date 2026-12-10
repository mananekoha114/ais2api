// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json.Nodes;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class ClientSettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ais2api-settings-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsEveryField()
    {
        var store = new ClientSettingsStore(_dir);
        var saved = new ClientSettings
        {
            Theme = "dark",
            Accent = "teal",
            Backdrop = "solid",
            Language = "en",
            CloseToTray = false,
            AutoStartLocalGateway = false,
            LocalGatewayStartupMode = ClientSettingValues.StartupAttachOnly,
            StartMinimized = true,
            TrayLeftClickAction = ClientSettingValues.TrayLeftClickToggle,
            LocalGatewayExecutableOverride = "/opt/ais2api/bin/ais2api",
            LocalGatewayConfigFileOverride = "/opt/ais2api/config.json",
            LocalGatewayExtraEnv = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["AIS2API_LOG_LEVEL"] = "debug",
                ["CUSTOM_FLAG"] = "1",
            },
            ReducedMotion = true,
            PageTransitionsEnabled = false,
            SmoothScrollEnabled = false,
            SmoothScrollSpeed = 1.75,
            LogWrapLines = true,
            LogFontSize = 15,
            AndroidWakeLockMode = ClientSettingValues.WakeLockTimed6h,
            Notifications = new NotificationSettings { Muted = true, QuotaExhausted = false, ServiceDown = false },
            Window = new WindowPlacement { X = -8, Y = 40, Width = 1280.5, Height = 800, Maximized = true },
            PaneExpanded = false,
        };

        store.Save(saved);

        Assert.Equal(saved, store.Load());
        Assert.Equal([ClientSettingsStore.FileName], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void Save_WritesSnakeCaseJsonWithTheVersion()
    {
        var store = new ClientSettingsStore(_dir);
        store.Save(new ClientSettings { Version = 0, PaneExpanded = false });

        JsonObject json = JsonNode.Parse(File.ReadAllText(store.FilePath))!.AsObject();
        Assert.Equal(ClientSettings.CurrentVersion, (int)json["version"]!);
        Assert.Equal("system", (string)json["theme"]!);
        Assert.False((bool)json["pane_expanded"]!);
        Assert.True((bool)json["close_to_tray"]!);
        Assert.True((bool)json["auto_start_local_gateway"]!);
        Assert.True((bool)json["notifications"]!["local_gateway_failed"]!);
        Assert.False(json.ContainsKey("window"));
    }

    [Fact]
    public void Load_WithoutAFile_GivesTheDefaults()
    {
        var store = new ClientSettingsStore(_dir);

        ClientSettings settings = store.Load();

        Assert.Equal(new ClientSettings(), settings);
        Assert.Equal("system", settings.Theme);
        Assert.Equal("blue", settings.Accent);
        Assert.Equal("mica", settings.Backdrop);
        Assert.Equal("system", settings.Language);
        Assert.True(settings.CloseToTray);
        Assert.True(settings.AutoStartLocalGateway);
        Assert.True(settings.PaneExpanded);
        Assert.Null(settings.Window);
        Assert.False(Directory.Exists(_dir));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("[1, 2]")]
    [InlineData("""{ "close_to_tray": "yes" }""")]
    public void Load_ACorruptFile_SetsItAsideAndGivesTheDefaults(string content)
    {
        var store = new ClientSettingsStore(_dir);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.FilePath, content);

        Assert.Equal(new ClientSettings(), store.Load());

        Assert.False(File.Exists(store.FilePath));
        Assert.Equal(content, File.ReadAllText(store.CorruptFilePath));

        // The next save starts a fresh file next to the set-aside one.
        store.Save(new ClientSettings { Theme = "light" });
        Assert.Equal("light", store.Load().Theme);
    }

    [Fact]
    public void Load_KeepsKnownFields_IgnoresUnknownOnes_AndDefaultsMissingOnes()
    {
        var store = new ClientSettingsStore(_dir);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.FilePath, """
            {
              "version": 7,
              "theme": "dark",
              "future_option": { "nested": [1, 2, 3] },
              "notifications": { "service_down": false, "future_category": true },
              "window": { "x": 10, "y": 20, "width": 900, "height": 700 },
              "language": null
            }
            """);

        ClientSettings settings = store.Load();

        Assert.Equal("dark", settings.Theme);
        Assert.Equal("blue", settings.Accent);
        Assert.Equal("system", settings.Language);
        Assert.False(settings.Notifications.ServiceDown);
        Assert.True(settings.Notifications.QuotaExhausted);
        Assert.Equal(new WindowPlacement { X = 10, Y = 20, Width = 900, Height = 700 }, settings.Window);
        Assert.True(settings.PaneExpanded);
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Save_ReplacesTheOldFileAndLeavesNoTemporaryFile()
    {
        var store = new ClientSettingsStore(_dir);
        store.Save(new ClientSettings { Theme = "light" });
        store.Save(new ClientSettings { Theme = "dark" });

        Assert.Equal("dark", store.Load().Theme);
        Assert.Equal([ClientSettingsStore.FileName], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void Load_LegacyFileWithoutStartupMode_MapsAutoStartAndClampsValues()
    {
        var store = new ClientSettingsStore(_dir);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.FilePath, """
            {
              "version": 1,
              "auto_start_local_gateway": false,
              "smooth_scroll_speed": 99.0,
              "log_font_size": 4,
              "tray_left_click_action": "unknown",
              "android_wake_lock_mode": "invalid"
            }
            """);

        ClientSettings settings = store.Load();

        Assert.Equal(ClientSettingValues.StartupManual, settings.LocalGatewayStartupMode);
        Assert.False(settings.AutoStartLocalGateway);
        Assert.Equal(ClientSettingValues.MaxSmoothScrollSpeed, settings.SmoothScrollSpeed);
        Assert.Equal(ClientSettingValues.MinLogFontSize, settings.LogFontSize);
        Assert.Equal(ClientSettingValues.TrayLeftClickActivate, settings.TrayLeftClickAction);
        Assert.Equal(ClientSettingValues.WakeLockAutoRenew, settings.AndroidWakeLockMode);
    }

    [Theory]
    [InlineData("system", LanguagePreference.System)]
    [InlineData("zh-CN", LanguagePreference.ZhCn)]
    [InlineData("zh", LanguagePreference.ZhCn)]
    [InlineData(" EN ", LanguagePreference.En)]
    [InlineData("en-US", LanguagePreference.En)]
    [InlineData("fr", LanguagePreference.System)]
    [InlineData(null, LanguagePreference.System)]
    public void Language_ParsesKnownValuesAndFollowsTheSystemOtherwise(string? value, LanguagePreference expected)
    {
        Assert.Equal(expected, ClientSettingValues.ParseLanguage(value));
        Assert.Equal(expected, ClientSettingValues.ParseLanguage(ClientSettingValues.FormatLanguage(expected)));
    }
}
