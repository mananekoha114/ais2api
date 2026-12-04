// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

public sealed class StartupAndOnboardingTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ais2api-startup-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static async Task<(MockAcpServer Server, DuplexPipeAcpTransport Client)> CreateMockServerAsync(
        bool passwordChangeRequired = false,
        int configPort = 18451,
        string configBind = "0.0.0.0")
    {
        var (client, serverTransport) = DuplexPipeAcpTransport.CreatePair();
        var server = new MockAcpServer(
            serverTransport,
            (method, _, _, _) =>
            {
                AcpRpcResponseEnvelope response = method switch
                {
                    AcpMethods.DomainStatus => MockAcpServer.Ok(
                        new StatusDto { Running = true, Version = "0.2.0", UptimeSeconds = 10 },
                        AcpJsonContext.Default.StatusDto),
                    AcpMethods.ConfigGet => MockAcpServer.Ok(
                        new ConfigViewDto
                        {
                            ConfigFile = "/tmp/config.json",
                            Config = new GatewayConfigDto { Bind = configBind, Port = configPort },
                        },
                        AcpJsonContext.Default.ConfigViewDto),
                    AcpMethods.AccountsList => MockAcpServer.Ok(
                        new AccountsListResponse { Accounts = [] },
                        AcpJsonContext.Default.AccountsListResponse),
                    AcpMethods.KeysList => MockAcpServer.Ok(
                        new KeyListDto { Keys = [] },
                        AcpJsonContext.Default.KeyListDto),
                    AcpMethods.ModelsCatalog => MockAcpServer.Ok(
                        new ModelCatalogDto { Models = [] },
                        AcpJsonContext.Default.ModelCatalogDto),
                    AcpMethods.QueueSnapshot => MockAcpServer.Ok(
                        new QueueSnapshotDto(),
                        AcpJsonContext.Default.QueueSnapshotDto),
                    AcpMethods.UsageSummary => MockAcpServer.Ok(
                        new UsageSummaryDto(),
                        AcpJsonContext.Default.UsageSummaryDto),
                    AcpMethods.EventsSubscribe => MockAcpServer.OkJson("{\"subscribed\":[]}"),
                    _ => MockAcpServer.OkJson("{\"ok\":true}"),
                };

                return Task.FromResult<AcpRpcResponseEnvelope?>(response);
            },
            passwordChangeRequired: passwordChangeRequired);
        await server.StartAsync();
        return (server, client);
    }

    [Fact]
    public async Task FirstRun_LocalSetup_ConnectsEntersStep2AndSupportsCopyAndImportFollowUp()
    {
        var (server, client) = await CreateMockServerAsync(configPort: 19451);
        await using var _ = server;

        var (ctx, _, _, _, sys, host) = TestContextFactory.Create(
            (_, _) => client,
            dialogs: new AvaloniaDialogService(),
            time: new ManualTimeProvider());
        await using var shell = new MainShellViewModel(ctx);

        Task startup = shell.RunStartupAsync();

        Assert.True(shell.IsModalOpen);
        OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(shell.ModalContent);
        Assert.True(onboarding.SupportsLocal);
        Assert.True(onboarding.IsLocal);
        Assert.True(onboarding.AutoStartOnLaunch);
        Assert.True(shell.IsModalCancelVisible);

        // Submit step 1: starts host, connects local-ipc, stays open on step 2.
        bool closeOnStep1 = await onboarding.SubmitAsync();
        Assert.False(closeOnStep1);
        Assert.Equal(1, host.StartOrAttachCount);
        Assert.True(onboarding.IsReadyStep);
        Assert.True(onboarding.CompletedSetup);
        Assert.True(onboarding.HideCloseButton);
        Assert.False(shell.IsModalCancelVisible);
        Assert.True(ctx.WorkspaceState.OnboardingCompleted);
        Assert.True(ctx.Settings.Current.AutoStartLocalGateway);
        Assert.Equal("http://127.0.0.1:19451/v1", onboarding.V1EndpointUrl);

        // Step 2: Copy /v1 URL without closing the modal.
        await onboarding.CopyV1EndpointCommand.ExecuteAsync(null);
        Assert.Equal("http://127.0.0.1:19451/v1", sys.LastCopiedText);
        Assert.True(onboarding.V1Copied);
        Assert.True(shell.IsModalOpen);

        // Step 2: Choose "Import accounts" -> closes onboarding modal, navigates to Accounts, opens import dialog.
        onboarding.ChooseImportAccountsCommand.Execute(null);
        await startup;

        Assert.Equal(NavigationModule.Accounts, shell.CurrentPage.Module);
        Assert.True(shell.IsModalOpen);
        Assert.IsType<AccountImportViewModel>(shell.ModalContent);
        shell.CancelModal();
    }

    [Fact]
    public async Task FirstRun_CreateKeyFollowUp_NavigatesToKeys()
    {
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            (_, _) => client,
            dialogs: new AvaloniaDialogService(),
            time: new ManualTimeProvider());
        await using var shell = new MainShellViewModel(ctx);

        Task startup = shell.RunStartupAsync();
        OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(shell.ModalContent);

        Assert.False(await onboarding.SubmitAsync());
        Assert.True(onboarding.IsReadyStep);

        onboarding.ChooseCreateKeyCommand.Execute(null);
        await startup;

        Assert.Equal(NavigationModule.Keys, shell.CurrentPage.Module);
    }

    [Fact]
    public async Task FirstRun_RemoteSetup_DisablesLocalAutoStartAndDerivesHttpsV1()
    {
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            (_, _) => client,
            dialogs: new AvaloniaDialogService(),
            time: new ManualTimeProvider());
        await using var shell = new MainShellViewModel(ctx);

        Task startup = shell.RunStartupAsync();
        OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(shell.ModalContent);

        onboarding.ModeIndex = 1;
        onboarding.RemoteName = "Demo cloud";
        onboarding.RemoteEndpoint = "wss://api.example.com/proxy/api/acp/v1";
        onboarding.RemoteAdminKey = "demo-secret-key";
        onboarding.RememberCredential = true;

        Assert.False(await onboarding.SubmitAsync());
        Assert.Equal(0, host.StartOrAttachCount);
        Assert.True(onboarding.IsReadyStep);
        Assert.Equal("https://api.example.com/proxy/v1", onboarding.V1EndpointUrl);
        Assert.True(ctx.WorkspaceState.OnboardingCompleted);
        Assert.False(ctx.Settings.Current.AutoStartLocalGateway);
        Assert.False(shell.Settings.AutoStartLocalGateway);

        GatewayWorkspaceEntry entry = Assert.Single(ctx.Workspace.GetGateways());
        Assert.Equal(GatewayProfileKind.RemoteWss, entry.Profile.Kind);
        Assert.Equal("demo-secret-key", await ctx.CredentialVault.LoadSecretAsync(entry.Profile.CredentialKey!));

        shell.ConfirmModal();
        await startup;
    }

    [Fact]
    public async Task FirstRun_RemotePasswordChangeRequired_ClosesImmediatelyToPasswordPage()
    {
        var (server, client) = await CreateMockServerAsync(passwordChangeRequired: true);
        await using var _ = server;

        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            (_, _) => client,
            dialogs: new AvaloniaDialogService(),
            time: new ManualTimeProvider());
        await using var shell = new MainShellViewModel(ctx);

        Task startup = shell.RunStartupAsync();
        OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(shell.ModalContent);
        onboarding.ModeIndex = 1;
        onboarding.RemoteEndpoint = "wss://demo.example.com/api/acp/v1";
        onboarding.RemoteAdminKey = "demo-initial-key";

        shell.ConfirmModal();
        await startup;

        Assert.False(shell.IsModalOpen);
        Assert.False(onboarding.IsReadyStep);
        Assert.True(shell.IsPasswordChangeLocked);
        Assert.Equal(NavigationModule.ChangePassword, shell.CurrentPage.Module);
    }

    [Fact]
    public async Task FirstRun_MacOs_LocksRemoteOnlyMode()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("No transport expected."),
            isMacOs: true,
            dialogs: new AvaloniaDialogService(),
            time: new ManualTimeProvider());
        await using var shell = new MainShellViewModel(ctx);

        Task startup = shell.RunStartupAsync();
        OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(shell.ModalContent);

        Assert.False(onboarding.SupportsLocal);
        Assert.True(onboarding.IsRemote);
        Assert.False(shell.Settings.SupportsLocalGatewayHost);

        onboarding.ModeIndex = 0;
        Assert.True(onboarding.IsRemote);

        shell.CancelModal();
        await startup;
    }

    [Fact]
    public async Task FirstRun_Skip_MarksOnboardingCompletedAndDisablesAutoStart()
    {
        var store = new WorkspaceStore(_tempDir);
        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("No transport expected."),
            dialogs: new AvaloniaDialogService(),
            time: new ManualTimeProvider());
        using WorkspaceStateService persisted = WorkspaceStateService.ForStore(store, ctx.Workspace);
        var ctxWithStore = new UiAppContext
        {
            Workspace = ctx.Workspace,
            CredentialVault = ctx.CredentialVault,
            PlatformPaths = ctx.PlatformPaths,
            SystemIntegration = ctx.SystemIntegration,
            VaultSync = ctx.VaultSync,
            Dialogs = ctx.Dialogs,
            Files = ctx.Files,
            Theme = ctx.Theme,
            Notifications = ctx.Notifications,
            Dispatcher = ctx.Dispatcher,
            LocalGatewayHost = ctx.LocalGatewayHost,
            Settings = ctx.Settings,
            WorkspaceState = persisted,
            Time = ctx.Time,
        };

        await using var shell = new MainShellViewModel(ctxWithStore);
        Task startup = shell.RunStartupAsync();
        Assert.True(shell.IsModalOpen);

        shell.CancelModal();
        await startup;

        Assert.True(persisted.OnboardingCompleted);
        Assert.False(ctx.Settings.Current.AutoStartLocalGateway);
        Assert.Equal(0, host.StartOrAttachCount);

        // Second launch with persisted workspace.json does not show onboarding again.
        var (ctx2, _, _, _, _, host2) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("No transport expected."),
            dialogs: new AvaloniaDialogService(),
            settings: ClientSettingsService.InMemory(new ClientSettings { AutoStartLocalGateway = false }),
            time: new ManualTimeProvider());
        using WorkspaceStateService persisted2 = WorkspaceStateService.ForStore(store, ctx2.Workspace);
        var ctx2WithStore = new UiAppContext
        {
            Workspace = ctx2.Workspace,
            CredentialVault = ctx2.CredentialVault,
            PlatformPaths = ctx2.PlatformPaths,
            SystemIntegration = ctx2.SystemIntegration,
            VaultSync = ctx2.VaultSync,
            Dialogs = ctx2.Dialogs,
            Files = ctx2.Files,
            Theme = ctx2.Theme,
            Notifications = ctx2.Notifications,
            Dispatcher = ctx2.Dispatcher,
            LocalGatewayHost = ctx2.LocalGatewayHost,
            Settings = ctx2.Settings,
            WorkspaceState = persisted2,
            Time = ctx2.Time,
        };

        await using var shell2 = new MainShellViewModel(ctx2WithStore);
        await shell2.RunStartupAsync();

        Assert.False(shell2.IsModalOpen);
        Assert.Equal(0, host2.StartOrAttachCount);
    }

    [Fact]
    public async Task ReturningStartup_AutoStartLocalTrue_StartsHostAndConnectsLocalIpc()
    {
        var (server, client) = await CreateMockServerAsync();
        await using var _ = server;

        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            (_, _) => client,
            settings: ClientSettingsService.InMemory(new ClientSettings { AutoStartLocalGateway = true }),
            workspaceState: WorkspaceStateService.InMemory(onboardingCompleted: true),
            time: new ManualTimeProvider());
        await using var shell = new MainShellViewModel(ctx);

        await shell.RunStartupAsync();
        // Second call is idempotent.
        await shell.RunStartupAsync();

        Assert.Equal(1, host.StartOrAttachCount);
        GatewayWorkspaceEntry? local = ctx.Workspace.GetGateway(WorkspaceConnectViewModel.LocalProfileId);
        Assert.NotNull(local);
        Assert.Equal(AcpConnectionState.Connected, local!.ConnectionState);
        Assert.Equal(NavigationModule.DashboardQueue, shell.CurrentPage.Module);
    }

    [Fact]
    public async Task ReturningStartup_AutoStartLocalFalse_DoesNotStartLocalHostAndConnectsAutoConnectRemotesOnly()
    {
        var (serverB, clientB) = await CreateMockServerAsync();
        await using var _ = serverB;
        var connectedIds = new List<string>();

        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            (profile, _) =>
            {
                connectedIds.Add(profile.Id);
                return profile.Id == "remote-b"
                    ? clientB
                    : throw new InvalidOperationException($"Unexpected connect to {profile.Id}");
            },
            settings: ClientSettingsService.InMemory(new ClientSettings { AutoStartLocalGateway = false }),
            workspaceState: WorkspaceStateService.InMemory(onboardingCompleted: true),
            time: new ManualTimeProvider());

        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-a",
            Name = "Manual remote",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://a.example.com/api/acp/v1",
            AutoConnect = false,
        });
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-b",
            Name = "Auto remote",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://b.example.com/api/acp/v1",
            AutoConnect = true,
        });
        ctx.Workspace.SetActiveGateway("remote-b");

        await using var shell = new MainShellViewModel(ctx);
        await shell.RunStartupAsync();

        Assert.Equal(0, host.StartOrAttachCount);
        Assert.Equal(["remote-b"], connectedIds);
        Assert.Equal("remote-b", ctx.Workspace.ActiveGatewayId);
        Assert.Equal(NavigationModule.DashboardQueue, shell.CurrentPage.Module);
        Assert.Equal("https://b.example.com", shell.Keys.GatewayBaseUrl);
    }

    [Fact]
    public async Task ReturningStartup_LocalHostFailure_RecordsErrorAndStillConnectsAutoConnectRemote()
    {
        var (serverR, clientR) = await CreateMockServerAsync();
        await using var _ = serverR;

        var (ctx, _, _, _, _, host) = TestContextFactory.Create(
            (profile, _) => profile.Id == "remote-1"
                ? clientR
                : throw new InvalidOperationException("Local IPC unavailable"),
            settings: ClientSettingsService.InMemory(new ClientSettings { AutoStartLocalGateway = true }),
            workspaceState: WorkspaceStateService.InMemory(onboardingCompleted: true),
            time: new ManualTimeProvider());
        host.StartOrAttachError = new InvalidOperationException("demo local host failed");

        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = WorkspaceConnectViewModel.LocalProfileId,
            Name = "Local",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = "/tmp/demo-local",
        });
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-1",
            Name = "Remote",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://remote.example.com/api/acp/v1",
            AutoConnect = true,
        });
        ctx.Workspace.SetActiveGateway("remote-1");

        await using var shell = new MainShellViewModel(ctx);
        await shell.RunStartupAsync();

        Assert.Equal(1, host.StartOrAttachCount);
        Assert.Contains("demo local host failed", ctx.Workspace.GetGateway(WorkspaceConnectViewModel.LocalProfileId)!.LastError);
        Assert.Equal(AcpConnectionState.Connected, ctx.Workspace.GetGateway("remote-1")!.ConnectionState);
        Assert.Equal("remote-1", ctx.Workspace.ActiveGatewayId);
        Assert.Equal(NavigationModule.DashboardQueue, shell.CurrentPage.Module);
    }

    [Fact]
    public async Task WorkspaceStateService_PersistsAddUpdateActiveChangeAndRemove()
    {
        var store = new WorkspaceStore(_tempDir);
        store.Save(new WorkspaceDocument
        {
            OnboardingCompleted = true,
            ActiveProfileId = "remote-1",
            Profiles =
            [
                new GatewayProfile
                {
                    Id = "remote-1",
                    Name = "First",
                    Kind = GatewayProfileKind.RemoteWss,
                    RemoteEndpoint = "wss://first.example.com/api/acp/v1",
                    AutoConnect = true,
                },
            ],
        });

        DateTime initialWrite = File.GetLastWriteTimeUtc(store.FilePath);
        await using var workspace = new MultiGatewayWorkspace(new InMemoryCredentialVault(), isMacOsOverride: false);
        using WorkspaceStateService service = WorkspaceStateService.ForStore(store, workspace);

        // Initial load suppresses write-back and restores profiles + active id.
        Assert.Equal(initialWrite, File.GetLastWriteTimeUtc(store.FilePath));
        Assert.True(service.OnboardingCompleted);
        Assert.Equal("remote-1", workspace.ActiveGatewayId);

        // Adding a profile persists immediately.
        workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-2",
            Name = "Second",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://second.example.com/api/acp/v1",
            AutoConnect = true,
        });
        Assert.Equal(2, store.Load().Profiles.Count);

        // Updating a profile (AutoConnect) persists immediately.
        GatewayWorkspaceEntry second = workspace.GetGateway("remote-2")!;
        workspace.UpdateProfile(second.Profile with { AutoConnect = false });
        Assert.False(store.Load().Profiles.Single(p => p.Id == "remote-2").AutoConnect);

        // Switching active gateway persists immediately.
        workspace.SetActiveGateway("remote-2");
        Assert.Equal("remote-2", store.Load().ActiveProfileId);

        // Removing a profile persists immediately.
        await workspace.RemoveProfileAsync("remote-2");
        WorkspaceDocument afterRemove = store.Load();
        Assert.Single(afterRemove.Profiles);
        Assert.Equal("remote-1", afterRemove.ActiveProfileId);
    }

    [Fact]
    public async Task Settings_AutoStartLocalGatewayToggle_UpdatesAndSyncsWithSettingsService()
    {
        var settingsService = ClientSettingsService.InMemory(new ClientSettings { AutoStartLocalGateway = true });
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("No transport expected."),
            settings: settingsService,
            time: new ManualTimeProvider());
        await using var shell = new MainShellViewModel(ctx);

        Assert.True(shell.Settings.SupportsLocalGatewayHost);
        Assert.True(shell.Settings.AutoStartLocalGateway);

        shell.Settings.AutoStartLocalGateway = false;
        Assert.False(settingsService.Current.AutoStartLocalGateway);

        settingsService.Update(static s => s with { AutoStartLocalGateway = true });
        Assert.True(shell.Settings.AutoStartLocalGateway);
    }
}
