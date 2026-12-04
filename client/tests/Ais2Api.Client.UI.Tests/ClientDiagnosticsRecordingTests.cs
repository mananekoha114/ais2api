// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Client;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>What the pages and the shell write to the client's event log for bug reports.</summary>
public sealed class ClientDiagnosticsRecordingTests
{
    [Fact]
    public async Task RunSafely_RecordsAFailedOperation_ButNotACancellation()
    {
        var events = new RecordingClientEventLog();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException(), diagnostics: events);
        var page = new FailingPage(ctx);

        await page.RunAsync(new OperationCanceledException());
        Assert.Empty(events.Events);

        var error = new InvalidOperationException("demo operation failed");
        await page.RunAsync(error);

        RecordedClientEvent recorded = Assert.Single(events.Events);
        Assert.Equal(("operation", "operation_failed"), (recorded.Category, recorded.Name));
        Assert.Same(error, recorded.Exception);
        Assert.Equal(NavigationModule.Logs, recorded.Field("page"));
        Assert.True(page.HasError);
    }

    [Fact]
    public async Task ReturningStartup_LocalHostFailure_IsRecordedWithTheGatewayKindOnly()
    {
        var events = new RecordingClientEventLog();
        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("Local IPC unavailable"),
            settings: ClientSettingsService.InMemory(new ClientSettings { AutoStartLocalGateway = true }),
            workspaceState: WorkspaceStateService.InMemory(onboardingCompleted: true),
            time: new ManualTimeProvider(),
            diagnostics: events);
        host.StartOrAttachError = new InvalidOperationException("demo local host failed");
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = WorkspaceConnectViewModel.LocalProfileId,
            Name = "Planted Local Name",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = "/tmp/demo-local",
        });

        await using var shell = new MainShellViewModel(ctx);
        await shell.RunStartupAsync();

        RecordedClientEvent failed = Assert.Single(events.Events, static e => e.Name == "connection_failed");
        Assert.Equal((ClientEventLevel.Warning, "connection"), (failed.Level, failed.Category));
        Assert.Equal(GatewayProfileKind.LocalIpc, failed.Field("kind"));
        Assert.Contains("demo local host failed", Assert.IsType<string>(failed.Field("message")), StringComparison.Ordinal);
        Assert.DoesNotContain(events.Events.SelectMany(static e => e.Fields), static f => f.Value is string s && s.Contains("Planted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Connection_RecordsConnectedAndDisconnected()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        var events = new RecordingClientEventLog();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => gateway.ClientTransport, diagnostics: events);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();

        RecordedClientEvent connected = Assert.Single(events.Events, static e => e.Name == "connected");
        Assert.Equal(GatewayProfileKind.LocalIpc, connected.Field("kind"));

        await ctx.Workspace.DisconnectAsync(WorkspaceConnectViewModel.LocalProfileId);

        RecordedClientEvent disconnected = Assert.Single(events.Events, static e => e.Name == "disconnected");
        Assert.Equal(ClientEventLevel.Warning, disconnected.Level);
        Assert.NotEqual(AcpConnectionState.Connected, disconnected.Field("state"));
        Assert.DoesNotContain(events.Events, static e => e.Name == "connection_failed");
    }

    private sealed class FailingPage(UiAppContext context) : ModuleViewModelBase(context, NavigationModule.Logs)
    {
        public override string Title => "Failing";

        public Task RunAsync(Exception error) => RunSafelyAsync(() => Task.FromException(error));
    }
}
