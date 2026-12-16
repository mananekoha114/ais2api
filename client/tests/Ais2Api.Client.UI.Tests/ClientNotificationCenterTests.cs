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
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

public sealed class ClientNotificationCenterTests
{
    [Fact]
    public async Task Deduplication_SuppressesAt4m59s_AndAllowsAgainAt5m00s()
    {
        var time = new ManualTimeProvider();
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, sys, _) = TestContextFactory.Create(
            (_, _) => client,
            time: time);

        AddLocalProfile(ctx.Workspace);
        await using var shell = new MainShellViewModel(ctx);
        await ctx.Workspace.ConnectAsync("local");

        await PushEventAsync(server, AcpTopics.AccountState, """
            {"action":"cooldown","account_id":"acc-1","model":"gemini-2.5-pro","kind":"rate_limit_day"}
            """);
        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 1, "first daily quota alert arrives");
        Assert.Empty(sys.Notifications);

        // At 4m59s, identical event is still deduplicated.
        time.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));
        ctx.Notifications.DismissAll();
        await PushEventAsync(server, AcpTopics.AccountState, """
            {"action":"cooldown","account_id":"acc-1","model":"gemini-2.5-pro","kind":"rate_limit_day"}
            """);
        await Task.Delay(50);
        Assert.Empty(ctx.Notifications.Active);

        // At 5m00s, the deduplication window has elapsed and the alert fires again.
        time.Advance(TimeSpan.FromSeconds(1));
        await PushEventAsync(server, AcpTopics.AccountState, """
            {"action":"cooldown","account_id":"acc-1","model":"gemini-2.5-pro","kind":"rate_limit_day"}
            """);
        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 1, "second alert after 5m00s arrives");
    }

    [Fact]
    public async Task VisibilityRouting_UsesInfoBarInForeground_SystemWhenHidden_AndFallsBackOnFailure()
    {
        var time = new ManualTimeProvider();
        var visibility = new MutableVisibilitySource(isVisible: true);
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, sys, _) = TestContextFactory.Create(
            (_, _) => client,
            time: time,
            visibility: visibility);

        AddLocalProfile(ctx.Workspace);
        await using var shell = new MainShellViewModel(ctx);
        await ctx.Workspace.ConnectAsync("local");

        // 1. Foreground: goes to InfoBar, never calls OS notification.
        await PushEventAsync(server, AcpTopics.AccountState, """
            {"action":"backend_switch","account_id":"acc-1","from_backend":"camoufox","to_backend":"spidermonkey"}
            """);
        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 1, "foreground InfoBar alert arrives");
        Assert.Empty(sys.Notifications);

        // 2. Hidden + OS notification succeeds: goes to OS notification only.
        ctx.Notifications.DismissAll();
        visibility.IsVisibleInForeground = false;
        sys.NotificationResult = true;
        await PushEventAsync(server, AcpTopics.AccountState, """
            {"action":"backend_switch","account_id":"acc-2","from_backend":"spidermonkey","to_backend":"camoufox"}
            """);
        await TestWait.UntilAsync(() => sys.Notifications.Count == 1, "background OS notification arrives");
        Assert.Empty(ctx.Notifications.Active);

        // 3. Hidden + OS notification returns false: automatically falls back to InfoBar.
        sys.NotificationResult = false;
        await PushEventAsync(server, AcpTopics.AccountState, """
            {"action":"cooldown","account_id":"acc-3","model":"gemini-2.5-pro","kind":"rate_limit_day"}
            """);
        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 1, "fallback InfoBar alert arrives when OS returns false");
        Assert.Equal(2, sys.Notifications.Count);

        // 4. Hidden + OS notification throws: catches and falls back to InfoBar.
        ctx.Notifications.DismissAll();
        sys.NotificationException = new InvalidOperationException("D-Bus unavailable");
        await shell.NotificationCenter.ReportLocalGatewayFailed("spawn error");
        Assert.Single(ctx.Notifications.Active);
        Assert.Contains("spawn error", ctx.Notifications.Active[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CategoryToggles_DisableEachOfTheFiveAlertTypesIndependently()
    {
        var time = new ManualTimeProvider();
        var settings = ClientSettingsService.InMemory(new ClientSettings
        {
            Notifications = new NotificationSettings
            {
                QuotaExhausted = false,
                AccountInvalid = false,
                BackendSwitched = false,
                ServiceDown = false,
                LocalGatewayFailed = false,
            },
        });
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            (_, _) => client,
            time: time,
            settings: settings);

        AddLocalProfile(ctx.Workspace);
        await using var shell = new MainShellViewModel(ctx);
        await ctx.Workspace.ConnectAsync("local");

        await PushEventAsync(server, AcpTopics.AccountState, """{"action":"cooldown","account_id":"a1","model":"m1","kind":"rate_limit_day"}""");
        await PushEventAsync(server, AcpTopics.AccountState, """{"action":"cooldown","account_id":"a1","model":"m1","kind":"login_expired"}""");
        await PushEventAsync(server, AcpTopics.AccountState, """{"action":"backend_switch","account_id":"a1","from_backend":"camoufox","to_backend":"spidermonkey"}""");
        await PushEventAsync(server, AcpTopics.ServiceState, """{"stopping":true}""");
        await shell.NotificationCenter.ReportLocalGatewayFailed("failed");
        await Task.Delay(50);
        Assert.Empty(ctx.Notifications.Active);

        // Re-enable each category one by one and confirm it fires immediately (not suppressed by earlier disabled events).
        settings.Update(s => s with { Notifications = s.Notifications with { QuotaExhausted = true } });
        await PushEventAsync(server, AcpTopics.AccountState, """{"action":"cooldown","account_id":"a1","model":"m1","kind":"rate_limit_day"}""");
        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 1, "QuotaExhausted fires once re-enabled");
        ctx.Notifications.DismissAll();

        settings.Update(s => s with { Notifications = s.Notifications with { AccountInvalid = true } });
        await PushEventAsync(server, AcpTopics.AccountState, """{"action":"cooldown","account_id":"a1","model":"m1","kind":"terms_required"}""");
        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 1, "AccountInvalid fires once re-enabled");
        ctx.Notifications.DismissAll();

        settings.Update(s => s with { Notifications = s.Notifications with { BackendSwitched = true } });
        await PushEventAsync(server, AcpTopics.AccountState, """{"action":"backend_switch","account_id":"a1","from_backend":"camoufox","to_backend":"spidermonkey"}""");
        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 1, "BackendSwitched fires once re-enabled");
        ctx.Notifications.DismissAll();

        settings.Update(s => s with { Notifications = s.Notifications with { ServiceDown = true } });
        host.EmitState(new GatewayHostState { Running = true, OwnedProcessId = 42 });
        host.EmitState(new GatewayHostState { Running = false });
        Assert.Single(ctx.Notifications.Active);
        ctx.Notifications.DismissAll();

        settings.Update(s => s with { Notifications = s.Notifications with { LocalGatewayFailed = true } });
        await shell.NotificationCenter.ReportLocalGatewayFailed("failed again");
        Assert.Single(ctx.Notifications.Active);
    }

    [Fact]
    public async Task ProbeOperationFailure_EmitsAccountInvalid_WithSharedDedupKeyAndFriendlyLabel()
    {
        var time = new ManualTimeProvider();
        var (server, client) = await CreateMockServerAsync(
            operationPayload: """
                {
                    "operation_id": "op-probe-1",
                    "status": "done",
                    "result": {
                        "accounts": [
                            {
                                "account_id": "acc-1",
                                "status": "failed",
                                "error": { "status": 401, "code": "session_expired", "message": "redirected" }
                            },
                            {
                                "account_id": "acc-2",
                                "status": "failed",
                                "error": { "status": 409, "code": "terms_required", "message": "terms" }
                            },
                            {
                                "account_id": "acc-3",
                                "status": "failed",
                                "error": { "status": 401, "code": "unauthorized", "message": "401" }
                            }
                        ]
                    }
                }
                """);
        await using var _ = server;

        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            (_, _) => client,
            time: time);

        AddLocalProfile(ctx.Workspace);
        await using var shell = new MainShellViewModel(ctx);
        await ctx.Workspace.ConnectAsync("local");
        await shell.RefreshHealthAsync();

        await PushEventAsync(server, AcpTopics.OperationProgress, """{"operation_id":"op-probe-1","status":"running","action":"accounts.probe"}""");
        await PushEventAsync(server, AcpTopics.OperationProgress, """{"operation_id":"op-probe-1","status":"done"}""");

        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 3, "all three probe failure alerts arrive");

        // Friendly label from GetActiveRotationAsync ("Primary Alias"), never the raw email!
        Assert.Contains(ctx.Notifications.Active, n => n.Detail.Contains("Primary Alias", StringComparison.Ordinal));
        Assert.DoesNotContain(ctx.Notifications.Active, n => n.Detail.Contains("secret-user@example.com", StringComparison.Ordinal));

        // Subsequent cooldown event with the same normalized invalid kind ("login_expired") is deduplicated.
        ctx.Notifications.DismissAll();
        await PushEventAsync(server, AcpTopics.AccountState, """
            {"action":"cooldown","account_id":"acc-1","model":"*","kind":"login_expired"}
            """);
        await Task.Delay(50);
        Assert.Empty(ctx.Notifications.Active);
    }

    [Fact]
    public async Task IntentionalStopsAndDisconnects_DoNotTriggerServiceDown_WhileUnexpectedCrashDoes()
    {
        var time = new ManualTimeProvider();
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            (_, _) => client,
            time: time);

        AddLocalProfile(ctx.Workspace);
        await using var shell = new MainShellViewModel(ctx);
        await ctx.Workspace.ConnectAsync("local");

        // 1. User starts then stops local service via shell: intentional, no ServiceDown alert.
        await shell.StartLocalServiceAsync();
        ctx.Notifications.DismissAll();
        await shell.StopLocalServiceAsync();
        Assert.DoesNotContain(ctx.Notifications.Active, n => n.Severity == NotificationSeverity.Error);

        // 2. BeginIntentionalGatewayStop suppresses service.state(stopping: true).
        ctx.Notifications.DismissAll();
        using (shell.NotificationCenter.BeginIntentionalGatewayStop("local"))
        {
            await PushEventAsync(server, AcpTopics.ServiceState, """{"stopping":true}""");
            await Task.Delay(50);
        }

        Assert.Empty(ctx.Notifications.Active);

        // 3. Explicit Workspace.DisconnectAsync does not trigger ServiceDown.
        await ctx.Workspace.DisconnectAsync("local");
        Assert.Empty(ctx.Notifications.Active);

        // 4. Unexpected local host exit (Running: true -> false) DOES trigger ServiceDown.
        host.EmitState(new GatewayHostState { Running = true, OwnedProcessId = 999 });
        host.EmitState(new GatewayHostState { Running = false });
        NotificationMessage alert = Assert.Single(ctx.Notifications.Active);
        Assert.Equal(NotificationSeverity.Error, alert.Severity);
    }

    [Fact]
    public async Task UnexpectedRemoteDisconnect_TriggersServiceDown()
    {
        var time = new ManualTimeProvider();
        var (server, client) = await CreateMockServerAsync(transportKind: "wss");
        await using var _ = server;

        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            (_, _) => client,
            time: time);

        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-1",
            Name = "Remote One",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://remote-1.example.com/api/acp/v1",
        });
        ctx.Workspace.SetActiveGateway("remote-1");

        await using var shell = new MainShellViewModel(ctx);
        await ctx.Workspace.ConnectAsync("remote-1");

        // Drop the server side of the duplex pipe unexpectedly while the session is connected.
        await server.Transport.CloseAsync();
        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 1, "unexpected remote disconnect triggers ServiceDown");
        Assert.Contains(ctx.Notifications.Active, n => n.Severity is NotificationSeverity.Warning or NotificationSeverity.Error);
    }

    [Fact]
    public async Task MainShell_UpdatesTrayStatus_OnHealthRefresh_AccountState_AndLanguageChange()
    {
        var time = new ManualTimeProvider();
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            (_, _) => client,
            time: time);

        AddLocalProfile(ctx.Workspace);
        await using var shell = new MainShellViewModel(ctx);

        List<TrayStatusSnapshot> snapshots = [];
        shell.TrayStatusChanged += s => snapshots.Add(s);

        await ctx.Workspace.ConnectAsync("local");
        await shell.RefreshHealthAsync();

        Assert.Equal(TrayVisualState.Ready, shell.TrayStatus.State);
        Assert.Equal("http://127.0.0.1:18451", shell.TrayStatus.BaseUrl);
        Assert.Contains("Primary Alias", shell.TrayStatus.Tooltip, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-user@example.com", shell.TrayStatus.Tooltip, StringComparison.Ordinal);
        Assert.NotEmpty(snapshots);

        using (Locale.Override(ClientLanguage.En))
        {
            shell.ApplyLanguage();
            Assert.Contains("Ready", shell.TrayStatus.Tooltip, StringComparison.Ordinal);
        }

        shell.ApplyLanguage();
        Assert.Contains("就绪", shell.TrayStatus.Tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MultiGateway_AddsGatewayNamePrefix_AndRoutesLocalStartRestartFailures()
    {
        var time = new ManualTimeProvider();
        var (serverA, clientA) = await CreateMockServerAsync();
        await using var _a = serverA;
        var (serverB, clientB) = await CreateMockServerAsync(transportKind: "wss");
        await using var _b = serverB;

        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            (profile, _) => profile.Id == "local" ? clientA : clientB,
            time: time);

        AddLocalProfile(ctx.Workspace);
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-prod",
            Name = "Prod Remote",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://prod.example.com/api/acp/v1",
        });
        ctx.Workspace.SetActiveGateway("local");

        await using var shell = new MainShellViewModel(ctx);
        await ctx.Workspace.ConnectAsync("local");
        await ctx.Workspace.ConnectAsync("remote-prod");

        // Non-active gateway fires event -> title carries its profile name.
        await PushEventAsync(serverB, AcpTopics.AccountState, """
            {"action":"cooldown","account_id":"acc-9","model":"gemini-2.5-pro","kind":"rate_limit_day"}
            """);
        await TestWait.UntilAsync(() => ctx.Notifications.Active.Count == 1, "remote gateway alert arrives");
        Assert.Contains("Prod Remote", ctx.Notifications.Active[0].Title, StringComparison.Ordinal);

        // Restart failure routes through NotificationCenter.ReportLocalGatewayFailed.
        ctx.Notifications.DismissAll();
        host.RestartError = new InvalidOperationException("restart failed test");
        await shell.RestartLocalServiceAsync();
        NotificationMessage restartAlert = Assert.Single(ctx.Notifications.Active);
        Assert.Contains("restart failed test", restartAlert.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewModelLocalSetupAndHotRestart_SuppressFalseServiceDownAlerts()
    {
        var clock = new ManualTimeProvider();
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            (_, _) => client,
            time: clock,
            visibility: new MutableVisibilitySource(true));
        host.SimulateStopAndStartTransitions = true;
        AddLocalProfile(ctx.Workspace);

        await using var shell = new MainShellViewModel(ctx);
        await host.StartOrAttachAsync();
        await ctx.Workspace.ConnectAsync("local");
        await shell.RefreshHealthAsync();
        ctx.Notifications.DismissAll();

        await shell.DashboardQueue.RunLocalSetupAsync();
        await shell.Diagnostics.MaintainCamoufoxRuntimeAsync();
        await shell.Config.HotRestartLocalAsync();
        await shell.Keys.LocalHotRestartAsync();

        Assert.DoesNotContain(ctx.Notifications.Active, static item => item.Severity == NotificationSeverity.Error);
    }

    [Fact]
    public async Task HostIntentionalStopFlag_SuppressesServiceDownAndAcpStoppingEvents()
    {
        var clock = new ManualTimeProvider();
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, sys, host) = TestContextFactory.Create(
            (_, _) => client,
            time: clock,
            visibility: new MutableVisibilitySource(false));
        AddLocalProfile(ctx.Workspace);

        await using var shell = new MainShellViewModel(ctx);
        await host.StartOrAttachAsync();
        await ctx.Workspace.ConnectAsync("local");
        await shell.RefreshHealthAsync();
        sys.Notifications.Clear();
        ctx.Notifications.DismissAll();

        // Simulate Android notification quick-action stop (marks IntentionalStop before sending service.stop).
        host.EmitState(new GatewayHostState { Running = true, OwnedProcessId = 1234, IntentionalStop = true });
        await PushEventAsync(server, AcpTopics.ServiceState, """{"stopping":true}""");
        host.EmitState(new GatewayHostState { Running = false, IntentionalStop = true });
        await Task.Delay(50);

        Assert.Empty(sys.Notifications);
        Assert.Empty(ctx.Notifications.Active);

        // Once running again without IntentionalStop, an unexpected exit MUST alert.
        host.EmitState(new GatewayHostState { Running = true, OwnedProcessId = 1235, IntentionalStop = false });
        host.EmitState(new GatewayHostState { Running = false, IntentionalStop = false });
        await TestWait.UntilAsync(() => sys.Notifications.Count == 1, "unexpected exit triggers OS notification");

        Assert.Single(sys.Notifications);
    }

    private static void AddLocalProfile(MultiGatewayWorkspace workspace)
    {
        workspace.AddProfile(new GatewayProfile
        {
            Id = "local",
            Name = "Local",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = "/tmp/local",
        });
        workspace.SetActiveGateway("local");
    }

    private static async Task PushEventAsync(MockAcpServer server, string topic, string dataJson)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
            new AcpEventPushEnvelope
            {
                Topic = topic,
                Seq = 1,
                Data = JsonDocument.Parse(dataJson).RootElement.Clone(),
            },
            AcpJsonContext.Default.AcpEventPushEnvelope);
        await server.Transport.WriteFrameAsync(new AcpFrame(AcpFrameType.EventPush, 0, payload));
    }

    private static async Task<(MockAcpServer Server, DuplexPipeAcpTransport Client)> CreateMockServerAsync(
        string transportKind = "ipc",
        string? operationPayload = null)
    {
        (DuplexPipeAcpTransport client, DuplexPipeAcpTransport serverTransport) = DuplexPipeAcpTransport.CreatePair();
        var server = new MockAcpServer(
            serverTransport,
            (method, _, _, _) =>
            {
                string json = method switch
                {
                    AcpMethods.DomainStatus => """{"running":true,"ready":true,"active":false,"logging_healthy":true,"version":"0.2.0","uptime_seconds":120}""",
                    AcpMethods.ConfigGet => """{"config":{"bind":"127.0.0.1","port":18451},"defaults":{},"sources":{}}""",
                    AcpMethods.AccountsActive => """
                        {
                            "preferred_account_id": "acc-1",
                            "next_account_id": "acc-1",
                            "accounts": [
                                {"id": "acc-1", "name": "Primary Alias", "email": "secret-user@example.com"},
                                {"id": "acc-2", "name": "Backup Alias", "email": "backup-user@example.com"}
                            ]
                        }
                        """,
                    AcpMethods.OperationsGet => operationPayload ?? """{"operation_id":"op-1","status":"done","result":{}}""",
                    AcpMethods.EventsSubscribe => """{"subscribed":["service.state","request.live","account.state","operation.progress","config.changed"]}""",
                    _ => "{}",
                };
                return Task.FromResult<AcpRpcResponseEnvelope?>(new AcpRpcResponseEnvelope
                {
                    Ok = true,
                    Data = JsonDocument.Parse(json).RootElement.Clone(),
                });
            },
            transportKind: transportKind);
        await server.StartAsync();
        return (server, client);
    }

    [Fact]
    public async Task GlobalMuteDnd_SuppressesAllAlertsUntilUnmuted()
    {
        var clock = new ManualTimeProvider();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("No transport expected."),
            time: clock,
            visibility: new MutableVisibilitySource(true));

        await using var shell = new MainShellViewModel(ctx);

        ctx.Settings.Update(s => s with { Notifications = s.Notifications with { Muted = true } });
        await shell.NotificationCenter.ReportLocalGatewayFailed("muted failure");
        Assert.Empty(ctx.Notifications.Active);

        ctx.Settings.Update(s => s with { Notifications = s.Notifications with { Muted = false } });
        await shell.NotificationCenter.ReportLocalGatewayFailed("audible failure");
        NotificationMessage msg = Assert.Single(ctx.Notifications.Active);
        Assert.Contains("audible failure", msg.Detail, StringComparison.Ordinal);
    }
}
