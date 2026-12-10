// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Ais2Api.Acp.Client;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>Tone and text of a gateway's connection state, shared by the workspace cards and the gateway switcher.</summary>
public static class GatewayConnectionDisplay
{
    public static SemanticTone Tone(AcpConnectionState state) => state switch
    {
        AcpConnectionState.Connected => SemanticTone.Success,
        AcpConnectionState.Reconnecting => SemanticTone.Caution,
        _ => SemanticTone.Neutral,
    };

    public static string Text(AcpConnectionState state) => state switch
    {
        AcpConnectionState.Connected => Tr.GatewayConnected,
        AcpConnectionState.Connecting or AcpConnectionState.Handshaking => Tr.GatewayConnecting,
        AcpConnectionState.Reconnecting => Tr.GatewayReconnecting,
        _ => Tr.NotConnected,
    };
}

/// <summary>A saved gateway profile on the workspace page; updated in place as its connection changes.</summary>
public sealed partial class GatewayProfileItemViewModel : ObservableObject
{
    private string _savedName;

    public GatewayProfileItemViewModel(WorkspaceConnectViewModel owner, GatewayWorkspaceEntry entry, bool isActive)
    {
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Id = entry.Profile.Id;
        _savedName = entry.Profile.Name;
        Kind = entry.Profile.Kind;
        EndpointDisplay = entry.Profile.Kind == GatewayProfileKind.LocalIpc
            ? entry.Profile.DataDir ?? "Local IPC"
            : entry.Profile.RemoteEndpoint ?? string.Empty;
        Update(entry, isActive);
    }

    /// <summary>The page, for the commands of the card's buttons and menu.</summary>
    public WorkspaceConnectViewModel Owner { get; }

    public string Id { get; }
    public string Name => Tr.GatewayName(_savedName);
    public GatewayProfileKind Kind { get; }
    public string KindLabel => Kind == GatewayProfileKind.LocalIpc ? Tr.LocalIpcKind : Tr.RemoteWssKind;
    public string Icon => Kind == GatewayProfileKind.LocalIpc ? "server" : "cloud";
    public string EndpointDisplay { get; private set; }
    public string Description => $"{KindLabel} · {EndpointDisplay}";
    public bool IsInsecureCleartext =>
        Kind == GatewayProfileKind.RemoteWss &&
        GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint(EndpointDisplay);
    public bool CanEditProfile => Kind == GatewayProfileKind.RemoteWss;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(Tone), nameof(StateText))]
    private AcpConnectionState _connectionState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _lastError = string.Empty;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _autoConnect;

    public bool CanToggleAutoConnect => !string.Equals(Id, WorkspaceConnectViewModel.LocalProfileId, StringComparison.Ordinal);

    public bool IsConnected => ConnectionState == AcpConnectionState.Connected;
    public bool HasError => LastError.Length > 0;
    public SemanticTone Tone => GatewayConnectionDisplay.Tone(ConnectionState);
    public string StateText => GatewayConnectionDisplay.Text(ConnectionState);

    public void Update(GatewayWorkspaceEntry entry, bool isActive)
    {
        bool nameChanged = !string.Equals(_savedName, entry.Profile.Name, StringComparison.Ordinal);
        string nextEndpoint = entry.Profile.Kind == GatewayProfileKind.LocalIpc
            ? entry.Profile.DataDir ?? "Local IPC"
            : entry.Profile.RemoteEndpoint ?? string.Empty;
        bool endpointChanged = !string.Equals(EndpointDisplay, nextEndpoint, StringComparison.Ordinal);

        if (nameChanged)
        {
            _savedName = entry.Profile.Name;
            OnPropertyChanged(nameof(Name));
        }

        if (endpointChanged)
        {
            EndpointDisplay = nextEndpoint;
            OnPropertyChanged(nameof(EndpointDisplay));
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(IsInsecureCleartext));
        }

        ConnectionState = entry.ConnectionState;
        LastError = entry.LastError ?? string.Empty;
        IsActive = isActive;
        AutoConnect = entry.Profile.AutoConnect;
    }

    /// <summary>Raises a change of the texts after the language changed.</summary>
    public void RefreshLabels()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(KindLabel));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(StateText));
    }
}

/// <summary>
/// The workspace page: one card per saved gateway profile (local IPC without a password on
/// Windows, Linux and Android; remote WSS everywhere) with its connection state and last error.
/// New gateways are added in the "add gateway" dialog (<see cref="AddGatewayViewModel"/>).
/// </summary>
public sealed partial class WorkspaceConnectViewModel : ModuleViewModelBase, IRefreshable
{
    /// <summary>Id of the local gateway's profile; there is one per client.</summary>
    public const string LocalProfileId = "local-ipc";

    public WorkspaceConnectViewModel(UiAppContext context)
        : base(context, NavigationModule.WorkspaceConnect)
    {
        DefaultLocalDataDir = context.PlatformPaths.Resolve().DataDir;
        AddGateway = new AddGatewayViewModel(this);
        RefreshProfiles();
    }

    public override string Title => Tr.WorkspaceTitle;

    protected override void OnLanguageChanged()
    {
        foreach (GatewayProfileItemViewModel item in Profiles)
        {
            item.RefreshLabels();
        }

        AddGateway.ApplyLanguage();
    }

    public bool SupportsLocalGateways => Context.Workspace.SupportsLocalGateways;

    /// <summary>Data folder of this device's gateway, suggested for the local profile.</summary>
    public string DefaultLocalDataDir { get; }

    /// <summary>The form of the "add gateway" dialog.</summary>
    public AddGatewayViewModel AddGateway { get; }

    public ObservableCollection<GatewayProfileItemViewModel> Profiles { get; } = [];

    public bool HasProfiles => Profiles.Count > 0;

    public event Action<AcpSessionClient>? ConnectedAndReady;

    /// <summary>Brings the cards up to date with the workspace: updates them in place, adds new profiles and drops removed ones.</summary>
    public Task RefreshAsync()
    {
        RefreshProfiles();
        return Task.CompletedTask;
    }

    public void RefreshProfiles()
    {
        string? activeId = Context.Workspace.ActiveGatewayId;
        IReadOnlyList<GatewayWorkspaceEntry> entries = Context.Workspace.GetGateways();

        for (int i = Profiles.Count - 1; i >= 0; i--)
        {
            if (!entries.Any(entry => string.Equals(entry.Profile.Id, Profiles[i].Id, StringComparison.Ordinal)))
            {
                Profiles.RemoveAt(i);
            }
        }

        for (int i = 0; i < entries.Count; i++)
        {
            GatewayWorkspaceEntry entry = entries[i];
            bool isActive = string.Equals(entry.Profile.Id, activeId, StringComparison.Ordinal);
            int existing = IndexOfProfile(entry.Profile.Id);
            if (existing < 0)
            {
                Profiles.Insert(Math.Min(i, Profiles.Count), new GatewayProfileItemViewModel(this, entry, isActive));
                continue;
            }

            Profiles[existing].Update(entry, isActive);
            if (existing != i && i < Profiles.Count)
            {
                Profiles.Move(existing, i);
            }
        }

        OnPropertyChanged(nameof(HasProfiles));
    }

    private int IndexOfProfile(string id)
    {
        for (int i = 0; i < Profiles.Count; i++)
        {
            if (string.Equals(Profiles[i].Id, id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Opens the "add gateway" dialog.</summary>
    [RelayCommand]
    private void OpenAddGateway()
    {
        AddGateway.Reset();
        _ = Context.Dialogs.ShowAsync(new DialogRequest(Tr.AddGateway, string.Empty)
        {
            Content = AddGateway,
            PrimaryText = Tr.AddAndConnect,
            IsWide = true,
        });
    }

    /// <summary>Opens the edit &amp; re-authenticate dialog for a saved remote gateway profile.</summary>
    [RelayCommand]
    public async Task OpenEditGatewayAsync(GatewayProfileItemViewModel? item)
    {
        if (item is null || !item.CanEditProfile)
        {
            return;
        }

        GatewayWorkspaceEntry? entry = Context.Workspace.GetGateway(item.Id);
        if (entry is null || entry.Profile.Kind != GatewayProfileKind.RemoteWss)
        {
            return;
        }

        bool hasSavedCredential = false;
        if (!string.IsNullOrWhiteSpace(entry.Profile.CredentialKey))
        {
            try
            {
                string? secret = await Context.CredentialVault.LoadSecretAsync(entry.Profile.CredentialKey).ConfigureAwait(false);
                hasSavedCredential = !string.IsNullOrEmpty(secret);
            }
            catch
            {
                hasSavedCredential = false;
            }
        }

        Context.Dispatcher.Post(() =>
        {
            AddGateway.Edit(entry.Profile, hasSavedCredential);
            _ = Context.Dialogs.ShowAsync(new DialogRequest(Tr.EditRemoteGateway, string.Empty)
            {
                Content = AddGateway,
                PrimaryText = Tr.SaveAndReconnect,
                IsWide = true,
            });
        });
    }

    /// <summary>Connects to this device's gateway, adding its profile first if needed.</summary>
    public Task AttachLocalIpcAsync(string? dataDir = null) => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = await AddLocalGatewayAsync(Tr.DefaultLocalProfileName, dataDir ?? DefaultLocalDataDir).ConfigureAwait(false);
        CompleteConnection(session, successTitle: null);
    }, Tr.ConnectedLocalIpc);

    /// <summary>Adds the local profile (once) and connects to it; throws when the input is invalid or the connection fails.</summary>
    internal async Task<AcpSessionClient> AddLocalGatewayAsync(string name, string dataDir)
    {
        if (!SupportsLocalGateways)
        {
            throw new PlatformNotSupportedException(Tr.MacOsRemoteOnly);
        }

        dataDir = dataDir.Trim();
        if (string.IsNullOrWhiteSpace(dataDir))
        {
            throw new InvalidOperationException(Tr.EnterLocalDataDir);
        }

        GatewayWorkspaceEntry? existing = Context.Workspace.GetGateway(LocalProfileId);
        GatewayProfile? previousProfile = existing?.Profile;
        string? previousActiveId = Context.Workspace.ActiveGatewayId;
        bool addedProfile = false;
        bool updatedProfile = false;

        if (existing is null)
        {
            Context.Workspace.AddProfile(new GatewayProfile
            {
                Id = LocalProfileId,
                Name = string.IsNullOrWhiteSpace(name) ? Tr.DefaultLocalProfileName : name.Trim(),
                Kind = GatewayProfileKind.LocalIpc,
                DataDir = dataDir,
            });
            addedProfile = true;
        }
        else if (!string.Equals(existing.Profile.DataDir, dataDir, StringComparison.Ordinal))
        {
            Context.Workspace.UpdateProfile(existing.Profile with { DataDir = dataDir });
            updatedProfile = true;
        }

        Context.Workspace.SetActiveGateway(LocalProfileId);
        try
        {
            return await Context.Workspace.ConnectAsync(LocalProfileId).ConfigureAwait(false);
        }
        catch
        {
            if (addedProfile)
            {
                try
                {
                    await Context.Workspace.RemoveProfileAsync(LocalProfileId).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort rollback on connect failure.
                }
            }
            else if (updatedProfile && previousProfile is not null)
            {
                try
                {
                    Context.Workspace.UpdateProfile(previousProfile);
                }
                catch
                {
                    // Best-effort rollback on connect failure.
                }
            }

            if (!string.IsNullOrEmpty(previousActiveId) && Context.Workspace.GetGateway(previousActiveId) is not null)
            {
                Context.Workspace.SetActiveGateway(previousActiveId);
            }

            Context.Dispatcher.Post(RefreshProfiles);
            throw;
        }
    }

    /// <summary>Adds a remote profile, keeps its admin key in the vault and connects; throws when the input is invalid or the connection fails.</summary>
    internal async Task<AcpSessionClient> AddRemoteGatewayAsync(
        string name,
        string endpoint,
        string adminKey,
        bool remember,
        bool allowInsecureCleartext = false)
    {
        endpoint = endpoint.Trim();
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out _))
        {
            throw new InvalidOperationException(Tr.EnterRemoteAddress);
        }

        if (string.IsNullOrEmpty(adminKey))
        {
            throw new InvalidOperationException(Tr.RemoteNeedsAdminKey);
        }

        if (GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint(endpoint) && !allowInsecureCleartext)
        {
            throw new InvalidOperationException(Tr.InsecureCleartextBlocked);
        }

        string id = $"remote-{Guid.NewGuid():N}"[..15];
        string credKey = $"gateway:{id}:admin_key";
        string? previousActiveId = Context.Workspace.ActiveGatewayId;
        bool savedSecret = false;
        bool addedProfile = false;

        try
        {
            await Context.CredentialVault.SaveSecretAsync(credKey, adminKey, sessionOnly: !remember).ConfigureAwait(false);
            savedSecret = true;

            Context.Workspace.AddProfile(new GatewayProfile
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(name) ? endpoint : name.Trim(),
                Kind = GatewayProfileKind.RemoteWss,
                RemoteEndpoint = endpoint,
                CredentialKey = credKey,
                AllowInsecureCleartext = allowInsecureCleartext,
            });
            addedProfile = true;

            Context.Workspace.SetActiveGateway(id);
            return await Context.Workspace.ConnectAsync(id).ConfigureAwait(false);
        }
        catch
        {
            if (addedProfile)
            {
                try
                {
                    await Context.Workspace.RemoveProfileAsync(id).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort rollback on connect failure.
                }
            }

            if (savedSecret)
            {
                try
                {
                    await Context.CredentialVault.DeleteSecretAsync(credKey).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort rollback on connect failure.
                }
            }

            if (!string.IsNullOrEmpty(previousActiveId) && Context.Workspace.GetGateway(previousActiveId) is not null)
            {
                Context.Workspace.SetActiveGateway(previousActiveId);
            }

            Context.Dispatcher.Post(RefreshProfiles);
            throw;
        }
    }

    /// <summary>
    /// Verifies a connection using the edited remote gateway details and atomically updates the profile,
    /// credential vault, and live session. On verification failure the existing profile and vault remain untouched.
    /// </summary>
    internal async Task<AcpSessionClient> EditRemoteGatewayAsync(
        string profileId,
        string name,
        string endpoint,
        string adminKey,
        bool remember,
        bool allowInsecureCleartext = false)
    {
        GatewayWorkspaceEntry entry = Context.Workspace.GetGateway(profileId)
            ?? throw new KeyNotFoundException($"Gateway profile '{profileId}' not found.");
        if (entry.Profile.Kind != GatewayProfileKind.RemoteWss)
        {
            throw new InvalidOperationException("Only remote WSS profiles can be edited.");
        }

        endpoint = endpoint.Trim();
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out _))
        {
            throw new InvalidOperationException(Tr.EnterRemoteAddress);
        }

        if (GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint(endpoint) && !allowInsecureCleartext)
        {
            throw new InvalidOperationException(Tr.InsecureCleartextBlocked);
        }

        string? effectiveKey = !string.IsNullOrEmpty(adminKey) ? adminKey : null;
        if (effectiveKey is null && !string.IsNullOrWhiteSpace(entry.Profile.CredentialKey))
        {
            effectiveKey = await Context.CredentialVault.LoadSecretAsync(entry.Profile.CredentialKey).ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(effectiveKey))
        {
            throw new InvalidOperationException(Tr.RemoteNeedsAdminKey);
        }

        GatewayProfile updatedProfile = entry.Profile with
        {
            Name = string.IsNullOrWhiteSpace(name) ? endpoint : name.Trim(),
            RemoteEndpoint = endpoint,
            AllowInsecureCleartext = allowInsecureCleartext,
        };

        AcpSessionClient session = await Context.Workspace
            .UpdateAndReconnectRemoteProfileAsync(updatedProfile, effectiveKey, remember)
            .ConfigureAwait(false);
        Context.Workspace.SetActiveGateway(profileId);
        return session;
    }

    /// <summary>Refreshes the cards and hands a new connection to the shell.</summary>
    internal void CompleteConnection(AcpSessionClient session, string? successTitle)
    {
        Context.Dispatcher.Post(RefreshProfiles);
        if (successTitle is not null)
        {
            Context.Notifications.Notify(NotificationSeverity.Success, successTitle, string.Empty);
        }

        ConnectedAndReady?.Invoke(session);
    }

    [RelayCommand]
    public Task ConnectProfileAsync(GatewayProfileItemViewModel? item) => RunSafelyAsync(async () =>
    {
        if (item is null)
        {
            return;
        }

        Context.Workspace.SetActiveGateway(item.Id);
        AcpSessionClient session = await Context.Workspace.ConnectAsync(item.Id).ConfigureAwait(false);
        CompleteConnection(session, successTitle: null);
    }, Tr.GatewayConnectedOk);

    [RelayCommand]
    public Task DisconnectProfileAsync(GatewayProfileItemViewModel? item) => RunSafelyAsync(async () =>
    {
        if (item is null)
        {
            return;
        }

        await Context.Workspace.DisconnectAsync(item.Id).ConfigureAwait(false);
        Context.Dispatcher.Post(RefreshProfiles);
    }, Tr.Disconnected);

    /// <summary>Toggles whether a remote gateway profile reconnects automatically on startup.</summary>
    [RelayCommand]
    public void ToggleAutoConnect(GatewayProfileItemViewModel? item)
    {
        if (item is null || !item.CanToggleAutoConnect)
        {
            return;
        }

        GatewayWorkspaceEntry? entry = Context.Workspace.GetGateway(item.Id);
        if (entry is null)
        {
            return;
        }

        Context.Workspace.UpdateProfile(entry.Profile with { AutoConnect = !entry.Profile.AutoConnect });
        RefreshProfiles();
    }

    /// <summary>Removes a profile and its remembered admin key, after the user confirms.</summary>
    [RelayCommand]
    public async Task RemoveProfileAsync(GatewayProfileItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(Tr.RemoveGatewayTitle(item.Name), Tr.RemoveGatewayMessage)
        {
            PrimaryText = Tr.Remove,
            IsDanger = true,
        }).ConfigureAwait(false);
        if (answer.Button != DialogButton.Primary)
        {
            return;
        }

        await RunSafelyAsync(async () =>
        {
            GatewayWorkspaceEntry? entry = Context.Workspace.GetGateway(item.Id);
            await Context.Workspace.RemoveProfileAsync(item.Id).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(entry?.Profile.CredentialKey))
            {
                await Context.CredentialVault.DeleteSecretAsync(entry.Profile.CredentialKey).ConfigureAwait(false);
            }

            Context.Dispatcher.Post(RefreshProfiles);
        }, Tr.ProfileRemoved).ConfigureAwait(false);
    }
}
