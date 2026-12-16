// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The workspace page's gateway cards, the "add gateway" dialog and removing a profile.</summary>
public sealed class WorkspaceTests
{
    [Fact]
    public async Task AddGatewayDialog_ConnectsTheLocalGateway_AndTheCardFollowsTheConnection()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        var (ctx, dialogs, _, _, _, _) = TestContextFactory.Create((_, _) => gateway.ClientTransport);
        await using var shell = new MainShellViewModel(ctx);
        WorkspaceConnectViewModel workspace = shell.WorkspaceConnect;
        Assert.False(workspace.HasProfiles);

        // The page and the gateway flyout open the same dialog with the form as its content.
        workspace.OpenAddGatewayCommand.Execute(null);
        DialogRequest request = Assert.Single(dialogs.Requests);
        Assert.Same(workspace.AddGateway, request.Content);
        Assert.True(request.IsWide);

        AddGatewayViewModel form = workspace.AddGateway;
        Assert.True(form.SupportsLocal);
        Assert.True(form.IsLocal);
        Assert.Equal(workspace.DefaultLocalDataDir, form.LocalDataDir);
        Assert.True(form.CanSubmit);
        Assert.True(await form.SubmitAsync(), form.Error);

        GatewayProfileItemViewModel card = Assert.Single(workspace.Profiles);
        Assert.Equal(WorkspaceConnectViewModel.LocalProfileId, card.Id);
        Assert.Equal("server", card.Icon);
        Assert.True(card.IsActive);
        Assert.True(card.IsConnected);
        Assert.Equal(SemanticTone.Success, card.Tone);
        Assert.Equal("已连接", card.StateText);
        Assert.False(card.HasError);

        // Disconnecting updates the same card instead of rebuilding the list.
        await workspace.DisconnectProfileAsync(card);
        Assert.Same(card, Assert.Single(workspace.Profiles));
        Assert.False(card.IsConnected);
        Assert.Equal(SemanticTone.Neutral, card.Tone);
    }

    [Fact]
    public async Task AddGatewayDialog_StaysOpenOnAFailure_RollsBackNewProfileAndSecret_AndExistingCardShowsLastError()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("pipe not found"));
        await using var shell = new MainShellViewModel(ctx);
        WorkspaceConnectViewModel workspace = shell.WorkspaceConnect;
        AddGatewayViewModel form = workspace.AddGateway;

        // Pre-seed an existing profile so we also verify ActiveGatewayId restoration on rollback.
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "existing-remote",
            Name = "Existing Remote",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://existing.example.com:18451/api/acp/v1",
        });
        ctx.Workspace.SetActiveGateway("existing-remote");
        workspace.RefreshProfiles();

        // 1. An invalid remote address never adds a profile.
        form.KindIndex = 1;
        Assert.True(form.IsRemote);
        form.RemoteEndpoint = "not a url";
        form.RemoteAdminKey = "secret-key";
        Assert.False(await form.SubmitAsync());
        Assert.True(form.HasError);
        Assert.Single(ctx.Workspace.GetGateways());

        // 2. A remote gateway that fails to connect rolls back the new profile, saved secret, and ActiveGatewayId.
        form.RemoteEndpoint = "wss://unreachable.example.com:18451/api/acp/v1";
        form.RemoteAdminKey = "secret-key";
        form.RememberCredential = true;
        Assert.False(await form.SubmitAsync());
        Assert.True(form.HasError);
        Assert.True(form.CanClose);
        Assert.Equal("existing-remote", ctx.Workspace.ActiveGatewayId);
        Assert.Single(ctx.Workspace.GetGateways());

        // 3. A local gateway that fails to connect during add rolls back cleanly too.
        form.KindIndex = 0;
        Assert.False(await form.SubmitAsync());
        Assert.True(form.HasError);
        Assert.True(form.CanClose);
        Assert.Equal("existing-remote", ctx.Workspace.ActiveGatewayId);
        Assert.Null(ctx.Workspace.GetGateway(WorkspaceConnectViewModel.LocalProfileId));

        // 4. Reconnecting an already-saved profile that cannot be reached records the error on its card.
        GatewayProfileItemViewModel existingCard = Assert.Single(workspace.Profiles);
        await workspace.ConnectProfileAsync(existingCard);
        Assert.False(existingCard.IsConnected);
        Assert.True(existingCard.HasError);
        Assert.Contains("pipe not found", existingCard.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddGatewayDialog_AndOnboarding_EnforceQ2CleartextOptIn_AndShowBadge()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => gateway.ClientTransport);
        await using var shell = new MainShellViewModel(ctx);
        WorkspaceConnectViewModel workspace = shell.WorkspaceConnect;
        AddGatewayViewModel form = workspace.AddGateway;

        form.KindIndex = 1;
        form.RemoteName = "LAN Gateway";
        form.RemoteEndpoint = "ws://192.168.1.42:18451/api/acp/v1";
        form.RemoteAdminKey = "lan-secret-2026";

        // Default blocked for new non-loopback cleartext endpoint until user opts in.
        Assert.True(form.IsInsecureCleartextEndpoint);
        Assert.False(form.AllowInsecureCleartext);
        Assert.False(form.CanSubmit);
        Assert.False(await form.SubmitAsync());
        Assert.True(form.HasError);
        Assert.Empty(ctx.Workspace.GetGateways());

        // Opting in allows connecting, persists AllowInsecureCleartext = true, and flags the card.
        form.AllowInsecureCleartext = true;
        Assert.True(form.CanSubmit);
        Assert.True(await form.SubmitAsync(), form.Error);

        GatewayProfileItemViewModel card = Assert.Single(workspace.Profiles);
        Assert.True(card.IsInsecureCleartext);
        Assert.True(ctx.Workspace.GetGateway(card.Id)!.Profile.AllowInsecureCleartext);

        // OnboardingViewModel enforces the same Q2 guard for non-loopback ws://.
        var onboarding = new OnboardingViewModel(ctx, workspace)
        {
            IsRemote = true,
            RemoteEndpoint = "http://10.0.0.5:18451",
            RemoteAdminKey = "lan-secret-2026",
        };
        Assert.True(onboarding.IsInsecureCleartextEndpoint);
        Assert.False(onboarding.CanSubmit);
        Assert.False(await onboarding.SubmitAsync());
        Assert.True(onboarding.HasError);
    }

    [Fact]
    public async Task RemoveProfile_AsksFirst_AndDeletesTheRememberedAdminKey()
    {
        var (ctx, dialogs, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("Never connects."));
        await using var shell = new MainShellViewModel(ctx);
        WorkspaceConnectViewModel workspace = shell.WorkspaceConnect;

        const string credentialKey = "gateway:remote-demo:admin_key";
        await ctx.CredentialVault.SaveSecretAsync(credentialKey, "secret-key");
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-demo",
            Name = "demo-remote",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://gateway.example.com:18451/api/acp/v1",
            CredentialKey = credentialKey,
        });
        GatewayProfileItemViewModel card = Assert.Single(workspace.Profiles);
        Assert.Equal("cloud", card.Icon);
        Assert.Equal("远程 WSS · wss://gateway.example.com:18451/api/acp/v1", card.Description);

        // Cancelled: nothing changes.
        dialogs.ShowHandler = static _ => DialogResult.None;
        await workspace.RemoveProfileAsync(card);
        Assert.Single(workspace.Profiles);
        DialogRequest question = Assert.Single(dialogs.Requests);
        Assert.True(question.IsDanger);
        Assert.Contains("demo-remote", question.Title, StringComparison.Ordinal);

        // Confirmed: the profile and its key go.
        dialogs.ShowHandler = static _ => new DialogResult(DialogButton.Primary);
        await workspace.RemoveProfileAsync(card);
        Assert.Empty(workspace.Profiles);
        Assert.False(workspace.HasProfiles);
        Assert.Null(await ctx.CredentialVault.LoadSecretAsync(credentialKey));
    }

    [Fact]
    public async Task AddGatewayDialog_OnMacOs_OnlyOffersRemoteGateways()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("Never connects."),
            isMacOs: true);
        await using var shell = new MainShellViewModel(ctx);
        AddGatewayViewModel form = shell.WorkspaceConnect.AddGateway;

        Assert.False(form.SupportsLocal);
        Assert.True(form.IsRemote);
        form.KindIndex = 0;
        Assert.True(form.IsRemote);
        Assert.Equal(AddGatewayViewModel.DefaultRemoteEndpoint, form.RemoteEndpoint);
        Assert.False(form.CanSubmit);
        form.RemoteAdminKey = "secret-key";
        Assert.True(form.CanSubmit);
    }

    [Fact]
    public async Task EditRemoteGateway_VerifiesBeforeMutating_RollsBackOnFailure_AndKeepsSavedKeyWhenBlank()
    {
        (DuplexPipeAcpTransport clientA, DuplexPipeAcpTransport serverA) = DuplexPipeAcpTransport.CreatePair("ws");
        (DuplexPipeAcpTransport clientB, DuplexPipeAcpTransport serverB) = DuplexPipeAcpTransport.CreatePair("ws");
        await using var mockA = new MockAcpServer(serverA, static (_, _, _, _) =>
            Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}")), transportKind: "ws");
        await using var mockB = new MockAcpServer(serverB, static (_, _, _, _) =>
            Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}")), transportKind: "ws");
        await mockA.StartAsync();
        await mockB.StartAsync();

        string? lastSeenSecret = null;
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((profile, secret) =>
        {
            lastSeenSecret = secret;
            if (string.Equals(profile.RemoteEndpoint, "wss://bad.example.com/api/acp/v1", StringComparison.Ordinal))
            {
                throw new IOException("connection refused");
            }

            return string.Equals(profile.RemoteEndpoint, "wss://next.example.com/api/acp/v1", StringComparison.Ordinal)
                ? clientB
                : clientA;
        });

        await using var shell = new MainShellViewModel(ctx);
        WorkspaceConnectViewModel workspace = shell.WorkspaceConnect;
        AddGatewayViewModel form = workspace.AddGateway;

        // Add initial remote profile.
        form.IsRemote = true;
        form.RemoteName = "prod-old";
        form.RemoteEndpoint = "wss://old.example.com/api/acp/v1";
        form.RemoteAdminKey = "InitialAdminKey!2026";
        Assert.True(await form.SubmitAsync());

        GatewayProfileItemViewModel card = Assert.Single(workspace.Profiles);
        string profileId = card.Id;
        string credKey = ctx.Workspace.GetGateway(profileId)!.Profile.CredentialKey!;

        // Open edit mode: failed verification must leave profile, credential, and live session intact.
        await workspace.OpenEditGatewayAsync(card);
        Assert.True(form.IsEditMode);
        Assert.False(form.CanChooseKind);
        Assert.True(form.HasSavedCredential);
        Assert.True(form.CanSubmit); // blank password allowed when credential is already saved

        form.RemoteName = "prod-broken";
        form.RemoteEndpoint = "wss://bad.example.com/api/acp/v1";
        form.RemoteAdminKey = "WrongKey!2026";
        Assert.False(await form.SubmitAsync());
        Assert.True(form.HasError);

        GatewayWorkspaceEntry afterFail = ctx.Workspace.GetGateway(profileId)!;
        Assert.Equal("prod-old", afterFail.Profile.Name);
        Assert.Equal("wss://old.example.com/api/acp/v1", afterFail.Profile.RemoteEndpoint);
        Assert.Equal(AcpConnectionState.Connected, afterFail.ConnectionState);
        Assert.Equal("InitialAdminKey!2026", await ctx.CredentialVault.LoadSecretAsync(credKey));

        // Leave password blank and change name + endpoint: reuses saved credential and updates card in place.
        form.RemoteName = "prod-new";
        form.RemoteEndpoint = "wss://next.example.com/api/acp/v1";
        form.RemoteAdminKey = string.Empty;
        Assert.True(await form.SubmitAsync());

        GatewayWorkspaceEntry afterOk = ctx.Workspace.GetGateway(profileId)!;
        Assert.Equal("prod-new", afterOk.Profile.Name);
        Assert.Equal("wss://next.example.com/api/acp/v1", afterOk.Profile.RemoteEndpoint);
        Assert.Equal("InitialAdminKey!2026", lastSeenSecret);
        Assert.Equal(AcpConnectionState.Connected, afterOk.ConnectionState);
        Assert.Equal("prod-new", card.Name);
        Assert.Equal("wss://next.example.com/api/acp/v1", card.EndpointDisplay);
    }
}
