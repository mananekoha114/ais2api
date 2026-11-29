// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Ais2Api.Acp.Client;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed partial class GatewayProfileItemViewModel : ObservableObject
{
    public GatewayProfileItemViewModel(GatewayWorkspaceEntry entry, bool isActive)
    {
        Id = entry.Profile.Id;
        Name = entry.Profile.Name;
        Kind = entry.Profile.Kind;
        EndpointDisplay = entry.Profile.Kind == GatewayProfileKind.LocalIpc
            ? entry.Profile.DataDir ?? "Local IPC"
            : entry.Profile.RemoteEndpoint ?? string.Empty;
        ConnectionState = entry.ConnectionState;
        LastError = entry.LastError ?? string.Empty;
        IsActive = isActive;
    }

    public string Id { get; }
    public string Name { get; }
    public GatewayProfileKind Kind { get; }
    public string KindLabel => Kind == GatewayProfileKind.LocalIpc ? "本机 IPC（免密）" : "远程 WSS";
    public string EndpointDisplay { get; }

    [ObservableProperty]
    private AcpConnectionState _connectionState;

    [ObservableProperty]
    private string _lastError = string.Empty;

    [ObservableProperty]
    private bool _isActive;

    public bool IsConnected => ConnectionState == AcpConnectionState.Connected;

    partial void OnConnectionStateChanged(AcpConnectionState value) => OnPropertyChanged(nameof(IsConnected));
}

/// <summary>
/// Module 1a: Multi-gateway workspace connection manager supporting local IPC passwordless attach
/// (Win/Linux/Android; auto-hidden on macOS) and concurrent remote WSS profiles.
/// </summary>
public sealed partial class WorkspaceConnectViewModel : ModuleViewModelBase
{
    public WorkspaceConnectViewModel(UiAppContext context)
        : base(context, NavigationModule.WorkspaceConnect, "工作区与连接")
    {
        LocalDataDirInput = context.PlatformPaths.Resolve().DataDir;
        RefreshProfiles();
    }

    public bool SupportsLocalGateways => Context.Workspace.SupportsLocalGateways;

    public ObservableCollection<GatewayProfileItemViewModel> Profiles { get; } = [];

    [ObservableProperty]
    private GatewayProfileItemViewModel? _selectedProfile;

    [ObservableProperty]
    private string _localProfileName = "本机托管网关";

    [ObservableProperty]
    private string _localDataDirInput = string.Empty;

    [ObservableProperty]
    private string _remoteProfileName = "远程网关";

    [ObservableProperty]
    private string _remoteEndpointInput = "wss://127.0.0.1:18451/api/acp/v1";

    [ObservableProperty]
    private string _remoteAdminKeyInput = string.Empty;

    [ObservableProperty]
    private bool _rememberRemoteCredential = true;

    public event Action<AcpSessionClient>? ConnectedAndReady;

    public void RefreshProfiles()
    {
        string? activeId = Context.Workspace.ActiveGatewayId;
        string? selectedId = SelectedProfile?.Id;

        Profiles.Clear();
        foreach (GatewayWorkspaceEntry entry in Context.Workspace.GetGateways())
        {
            var item = new GatewayProfileItemViewModel(entry, string.Equals(entry.Profile.Id, activeId, StringComparison.Ordinal));
            Profiles.Add(item);
            if (selectedId is not null && string.Equals(item.Id, selectedId, StringComparison.Ordinal))
            {
                SelectedProfile = item;
            }
        }

        SelectedProfile ??= Profiles.FirstOrDefault(static p => p.IsActive) ?? Profiles.FirstOrDefault();
    }

    [RelayCommand]
    public Task AttachLocalIpcAsync() => RunSafelyAsync(async () =>
    {
        if (!SupportsLocalGateways)
        {
            throw new PlatformNotSupportedException("macOS 仅支持远程 WSS 网关模式。");
        }

        string dataDir = LocalDataDirInput.Trim();
        if (string.IsNullOrWhiteSpace(dataDir))
        {
            throw new InvalidOperationException("请填写本机网关数据目录。");
        }

        string id = "local-ipc";
        if (Context.Workspace.GetGateway(id) is null)
        {
            Context.Workspace.AddProfile(new GatewayProfile
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(LocalProfileName) ? "本机托管网关" : LocalProfileName.Trim(),
                Kind = GatewayProfileKind.LocalIpc,
                DataDir = dataDir,
            });
        }

        Context.Workspace.SetActiveGateway(id);
        AcpSessionClient session = await Context.Workspace.ConnectAsync(id).ConfigureAwait(false);
        RefreshProfiles();
        ConnectedAndReady?.Invoke(session);
    }, "已通过本机 IPC 免密连接");

    [RelayCommand]
    public Task AddAndConnectRemoteAsync() => RunSafelyAsync(async () =>
    {
        string endpoint = RemoteEndpointInput.Trim();
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out _))
        {
            throw new InvalidOperationException("请输入有效的远程 WSS / HTTP(S) 网关地址。");
        }

        if (string.IsNullOrEmpty(RemoteAdminKeyInput))
        {
            throw new InvalidOperationException("远程连接必须提供管理密钥。");
        }

        string id = $"remote-{Guid.NewGuid():N}"[..15];
        string credKey = $"gateway:{id}:admin_key";
        await Context.CredentialVault.SaveSecretAsync(
                credKey,
                RemoteAdminKeyInput,
                sessionOnly: !RememberRemoteCredential)
            .ConfigureAwait(false);

        Context.Workspace.AddProfile(new GatewayProfile
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(RemoteProfileName) ? endpoint : RemoteProfileName.Trim(),
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = endpoint,
            CredentialKey = credKey,
        });

        Context.Workspace.SetActiveGateway(id);
        AcpSessionClient session = await Context.Workspace.ConnectAsync(id).ConfigureAwait(false);
        RemoteAdminKeyInput = string.Empty;
        RefreshProfiles();
        ConnectedAndReady?.Invoke(session);
    }, "已连接远程网关");

    [RelayCommand]
    public Task ConnectProfileAsync(GatewayProfileItemViewModel? item) => RunSafelyAsync(async () =>
    {
        GatewayProfileItemViewModel? target = item ?? SelectedProfile;
        if (target is null)
        {
            return;
        }

        Context.Workspace.SetActiveGateway(target.Id);
        AcpSessionClient session = await Context.Workspace.ConnectAsync(target.Id).ConfigureAwait(false);
        RefreshProfiles();
        ConnectedAndReady?.Invoke(session);
    }, "网关连接成功");

    [RelayCommand]
    public Task DisconnectProfileAsync(GatewayProfileItemViewModel? item) => RunSafelyAsync(async () =>
    {
        GatewayProfileItemViewModel? target = item ?? SelectedProfile;
        if (target is null)
        {
            return;
        }

        await Context.Workspace.DisconnectAsync(target.Id).ConfigureAwait(false);
        RefreshProfiles();
    }, "已断开连接");

    [RelayCommand]
    public Task RemoveProfileAsync(GatewayProfileItemViewModel? item) => RunSafelyAsync(async () =>
    {
        GatewayProfileItemViewModel? target = item ?? SelectedProfile;
        if (target is null)
        {
            return;
        }

        GatewayWorkspaceEntry? entry = Context.Workspace.GetGateway(target.Id);
        await Context.Workspace.RemoveProfileAsync(target.Id).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(entry?.Profile.CredentialKey))
        {
            await Context.CredentialVault.DeleteSecretAsync(entry.Profile.CredentialKey).ConfigureAwait(false);
        }

        RefreshProfiles();
    }, "已移除网关档案");
}
