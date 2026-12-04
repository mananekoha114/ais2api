// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Avalonia.Input;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

public sealed class CommandPaletteTests
{
    [Fact]
    public async Task Registry_ContainsAll26BuiltInCommandsAndSupportsBilingualSearch()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("Not used."));
        await using var shell = new MainShellViewModel(ctx);

        Assert.Equal(26, shell.CommandPalette.Commands.Count);

        // Chinese UI searching English queries.
        using (Locale.Override(ClientLanguage.ZhCn))
        {
            shell.CommandPalette.PrepareOpen();
            shell.CommandPalette.Query = "dark";
            Assert.Contains(shell.CommandPalette.FilteredItems, static item => item.Id == "theme.dark");
            Assert.Equal("主题：深色", shell.CommandPalette.FilteredItems.First(static item => item.Id == "theme.dark").Title);

            shell.CommandPalette.Query = "rotate next";
            Assert.Single(shell.CommandPalette.FilteredItems);
            Assert.Equal("accounts.rotate_next", shell.CommandPalette.FilteredItems[0].Id);
        }

        // English UI searching Chinese queries; displayed titles remain English.
        using (Locale.Override(ClientLanguage.En))
        {
            shell.CommandPalette.PrepareOpen();
            shell.CommandPalette.Query = "设置";
            Assert.Contains(shell.CommandPalette.FilteredItems, static item => item.Id == "nav.settings");
            Assert.Equal("Settings", shell.CommandPalette.FilteredItems.First(static item => item.Id == "nav.settings").Title);

            shell.CommandPalette.Query = "诊断 导出";
            Assert.Single(shell.CommandPalette.FilteredItems);
            Assert.Equal("diagnostics.export", shell.CommandPalette.FilteredItems[0].Id);
            Assert.Equal("Export diagnostics bundle", shell.CommandPalette.FilteredItems[0].Title);
        }
    }

    [Fact]
    public void Ranking_OrdersAvailableFirstThenTitlePrefixSubstringKeywordAndRegistration()
    {
        bool available = false;
        PaletteCommandDefinition[] defs =
        [
            new("cmd.keyword", new("其它", "Other"), new("分类", "Category"), new("日志", "logs"), "search", null, null, null, () => Task.CompletedTask),
            new("cmd.unavailable", new("日志导出", "Logs export"), new("分类", "Category"), new("", ""), "search", null, null, () => available, () => Task.CompletedTask),
            new("cmd.substring", new("查看日志", "View logs"), new("分类", "Category"), new("", ""), "search", null, null, null, () => Task.CompletedTask),
            new("cmd.prefix", new("日志", "Logs"), new("分类", "Category"), new("", ""), "search", null, null, null, () => Task.CompletedTask),
        ];

        var palette = new CommandPaletteViewModel(defs, KeyModifiers.Control);
        palette.Query = "logs";

        Assert.Equal(
            ["cmd.prefix", "cmd.substring", "cmd.keyword", "cmd.unavailable"],
            palette.FilteredItems.Select(static item => item.Id).ToArray());

        // MoveSelection cycles only through IsAvailable items, skipping cmd.unavailable.
        Assert.Equal("cmd.prefix", palette.SelectedItem?.Id);
        palette.MoveSelection(1);
        Assert.Equal("cmd.substring", palette.SelectedItem?.Id);
        palette.MoveSelection(1);
        Assert.Equal("cmd.keyword", palette.SelectedItem?.Id);
        palette.MoveSelection(1);
        Assert.Equal("cmd.prefix", palette.SelectedItem?.Id);
        palette.MoveSelection(-1);
        Assert.Equal("cmd.keyword", palette.SelectedItem?.Id);
    }

    [Fact]
    public async Task AvailabilityAndPlatformSupport_HideLocalCommandsWhenUnsupportedAndFormatMacShortcuts()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("Not used."),
            isMacOs: true);
        await using var shell = new MainShellViewModel(ctx);

        shell.SetCommandModifiers(KeyModifiers.Meta);
        Assert.Equal("⌘K", shell.CommandPaletteShortcutText);

        shell.CommandPalette.PrepareOpen();
        Assert.DoesNotContain(shell.CommandPalette.FilteredItems, static item => item.Id.StartsWith("gateway.local.", StringComparison.Ordinal));
        Assert.Equal("⌘1", shell.CommandPalette.FilteredItems.First(static item => item.Id == "nav.dashboard").ShortcutText);
        Assert.Equal("⌘,", shell.CommandPalette.FilteredItems.First(static item => item.Id == "nav.settings").ShortcutText);

        // Offline: connected-session actions are present in the list but unavailable; the diagnostics
        // bundle works without a connection.
        Assert.False(shell.CommandPalette.FilteredItems.First(static item => item.Id == "accounts.rotate_next").IsAvailable);
        Assert.False(shell.CommandPalette.FilteredItems.First(static item => item.Id == "config.reload").IsAvailable);
        Assert.True(shell.CommandPalette.FilteredItems.First(static item => item.Id == "diagnostics.export").IsAvailable);
    }

    [Fact]
    public async Task OpeningAndClosing_RespectsModalAndPasswordLockAndClosesPaneOverlay()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("Not used."));
        await using var shell = new MainShellViewModel(ctx);

        shell.UpdateViewportWidth(800);
        shell.TogglePaneCommand.Execute(null);
        Assert.True(shell.IsPaneOverlayOpen);

        shell.OpenCommandPalette();
        Assert.True(shell.IsCommandPaletteOpen);
        Assert.False(shell.IsPaneOverlayOpen);

        // Forced password change closes and blocks opening the palette.
        shell.IsPasswordChangeLocked = true;
        Assert.False(shell.IsCommandPaletteOpen);
        shell.OpenCommandPalette();
        Assert.False(shell.IsCommandPaletteOpen);
        shell.IsPasswordChangeLocked = false;

        // Open modal dialog blocks opening the palette.
        Task<DialogResult> dialog = shell.ShowDialogAsync(new DialogRequest("Title", "Message"));
        Assert.True(shell.IsModalOpen);
        shell.OpenCommandPalette();
        Assert.False(shell.IsCommandPaletteOpen);
        shell.CancelModal();
        await dialog;
    }

    [Fact]
    public async Task ExecuteCommand_ClosesOverlayBeforeRunningAndTriggersActions()
    {
        int rotateCalls = 0;
        int reloadCalls = 0;
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, (method, _, _, _) => Task.FromResult<AcpRpcResponseEnvelope?>(method switch
        {
            AcpMethods.DomainStatus => MockAcpServer.Ok(new StatusDto { Version = "1.0.0", Running = true }, AcpJsonContext.Default.StatusDto),
            AcpMethods.AccountsList => MockAcpServer.OkJson("""{"accounts":[]}"""),
            AcpMethods.AccountsActive => MockAcpServer.Ok(new RotationDto { PreferredAccountId = "demo-01", Accounts = [] }, AcpJsonContext.Default.RotationDto),
            AcpMethods.RotationNext => MockAcpServer.Ok(
                new RotationDto { PreferredAccountId = $"demo-0{++rotateCalls}", Accounts = [] },
                AcpJsonContext.Default.RotationDto),
            AcpMethods.ConfigGet => MockAcpServer.OkJson("""{"config":{},"configPath":"config.json"}"""),
            AcpMethods.ConfigReload => MockAcpServer.OkJson($"{{\"reloaded\":{++reloadCalls}}}"),
            AcpMethods.DiagnosticsSummary => MockAcpServer.Ok(new DiagnosticsSummaryDto(), AcpJsonContext.Default.DiagnosticsSummaryDto),
            _ => MockAcpServer.OkJson("{}"),
        }));
        await server.StartAsync();

        var (ctx, _, _, _, systemIntegration, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);

        var remote = new GatewayProfile
        {
            Id = "remote-demo",
            Name = "Remote Demo",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://gw.example.com:8443/api/acp/v1",
        };
        ctx.Workspace.AddProfile(remote);
        ctx.Workspace.SetActiveGateway(remote.Id);
        await ctx.Workspace.ConnectAsync(remote.Id);

        // Execute copy /v1 command: closes palette, copies address, posts InfoBar toast.
        shell.OpenCommandPalette();
        shell.CommandPalette.Query = "copy v1";
        PaletteCommandItemViewModel copyItem = Assert.Single(shell.CommandPalette.FilteredItems);
        Assert.True(copyItem.IsAvailable);
        await shell.ExecutePaletteItemAsync(copyItem);
        Assert.False(shell.IsCommandPaletteOpen);
        Assert.Equal("https://gw.example.com:8443/v1", systemIntegration.LastCopiedText);
        Assert.Contains(ctx.Notifications.Active, n => n.Severity == NotificationSeverity.Info && n.Detail == "https://gw.example.com:8443/v1");

        // Execute rotate next and reload config via palette.
        shell.OpenCommandPalette();
        shell.CommandPalette.Query = "accounts.rotate_next";
        await shell.ExecutePaletteItemAsync(Assert.Single(shell.CommandPalette.FilteredItems));
        Assert.Equal(1, rotateCalls);

        shell.OpenCommandPalette();
        shell.CommandPalette.Query = "config.reload";
        await shell.ExecutePaletteItemAsync(Assert.Single(shell.CommandPalette.FilteredItems));
        Assert.Equal(1, reloadCalls);
        Assert.Contains(ctx.Notifications.Active, n => n.Title == Tr.ConfigReloaded);

        // Execute theme command.
        shell.OpenCommandPalette();
        shell.CommandPalette.Query = "theme.dark";
        await shell.ExecutePaletteItemAsync(Assert.Single(shell.CommandPalette.FilteredItems));
        Assert.Equal(ClientThemeMode.Dark, shell.Settings.SelectedThemeMode);

        // Verify palette closes BEFORE command body runs (prevents modal gate deadlock).
        bool wasClosedDuringExecute = false;
        var customDef = new PaletteCommandDefinition(
            "test.close_first",
            new LocalizedText("测试", "Test"),
            new LocalizedText("测试", "Test"),
            new LocalizedText("", ""),
            "search",
            null,
            null,
            null,
            () =>
            {
                wasClosedDuringExecute = !shell.IsCommandPaletteOpen;
                return Task.CompletedTask;
            });
        var customItem = new PaletteCommandItemViewModel(customDef, KeyModifiers.Control);
        shell.OpenCommandPalette();
        Assert.True(shell.IsCommandPaletteOpen);
        await shell.ExecutePaletteItemAsync(customItem);
        Assert.True(wasClosedDuringExecute);
    }
}
