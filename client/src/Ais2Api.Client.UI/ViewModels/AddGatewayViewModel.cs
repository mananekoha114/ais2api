// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Client;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// The "add gateway" / "edit remote gateway" dialog: adds a local gateway over IPC (not on macOS) or
/// a remote one over WSS, or edits and re-authenticates an existing remote profile without losing it
/// when verification fails.
/// </summary>
public sealed partial class AddGatewayViewModel : ObservableObject, IDialogContent
{
    /// <summary>Address suggested for a remote gateway.</summary>
    public const string DefaultRemoteEndpoint = "wss://127.0.0.1:18451/api/acp/v1";

    private readonly WorkspaceConnectViewModel _owner;

    public AddGatewayViewModel(WorkspaceConnectViewModel owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Reset();
    }

    /// <summary>Whether local gateways are offered; macOS only connects to remote ones.</summary>
    public bool SupportsLocal => _owner.SupportsLocalGateways;

    /// <summary>Whether the kind selector is shown (hidden when editing an existing profile or on macOS).</summary>
    public bool CanChooseKind => SupportsLocal && !IsEditMode;

    /// <summary>The two kinds, labeled in the current language.</summary>
    public IReadOnlyList<SegmentOption> Kinds =>
        [new SegmentOption(Tr.GatewayKindLocal, "server"), new SegmentOption(Tr.GatewayKindRemote, "cloud")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsEditMode),
        nameof(CanChooseKind),
        nameof(Description),
        nameof(SubmitText),
        nameof(AdminKeyPlaceholder),
        nameof(CanSubmit))]
    private string? _editingProfileId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AdminKeyPlaceholder), nameof(CanSubmit))]
    private bool _hasSavedCredential;

    public bool IsEditMode => !string.IsNullOrEmpty(EditingProfileId);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KindIndex), nameof(IsLocal), nameof(Description), nameof(IsInsecureCleartextEndpoint), nameof(CanSubmit))]
    private bool _isRemote;

    public bool IsLocal => !IsRemote;

    public int KindIndex
    {
        get => IsRemote ? 1 : 0;
        set
        {
            if (IsEditMode)
            {
                IsRemote = true;
                return;
            }

            IsRemote = value == 1 || !SupportsLocal;
        }
    }

    public string Description => IsEditMode
        ? Tr.EditRemoteGatewayHint
        : (IsRemote ? Tr.RemoteGatewayHint : Tr.LocalGatewayHint);

    public string AdminKeyPlaceholder => IsEditMode && HasSavedCredential
        ? Tr.KeepRemoteAdminKeyPlaceholder
        : string.Empty;

    [ObservableProperty]
    private string _localName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    private string _localDataDir = string.Empty;

    [ObservableProperty]
    private string _remoteName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInsecureCleartextEndpoint), nameof(CanSubmit))]
    private string _remoteEndpoint = DefaultRemoteEndpoint;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    private string _remoteAdminKey = string.Empty;

    [ObservableProperty]
    private bool _rememberCredential = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    private bool _allowInsecureCleartext;

    public bool IsInsecureCleartextEndpoint =>
        IsRemote && GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint(RemoteEndpoint);

    partial void OnRemoteEndpointChanged(string value)
    {
        if (!GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint(value) && AllowInsecureCleartext)
        {
            AllowInsecureCleartext = false;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit), nameof(CanEdit), nameof(CanClose))]
    private bool _isConnecting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _error = string.Empty;

    public bool HasError => Error.Length > 0;
    public bool CanEdit => !IsConnecting;
    public bool CanClose => !IsConnecting;

    public bool CanSubmit => !IsConnecting && (IsRemote
        ? RemoteEndpoint.Trim().Length > 0
          && (RemoteAdminKey.Length > 0 || (IsEditMode && HasSavedCredential))
          && (!IsInsecureCleartextEndpoint || AllowInsecureCleartext)
        : LocalDataDir.Trim().Length > 0);

    public string? SubmitText => IsEditMode ? Tr.SaveAndReconnect : Tr.AddAndConnect;

    /// <summary>Clears the form back to add mode with suggested names and addresses.</summary>
    public void Reset()
    {
        EditingProfileId = null;
        HasSavedCredential = false;
        IsRemote = !SupportsLocal;
        LocalName = Tr.DefaultLocalProfileName;
        LocalDataDir = _owner.DefaultLocalDataDir;
        RemoteName = Tr.DefaultRemoteProfileName;
        RemoteEndpoint = DefaultRemoteEndpoint;
        RemoteAdminKey = string.Empty;
        RememberCredential = true;
        AllowInsecureCleartext = false;
        Error = string.Empty;
    }

    /// <summary>Opens the form in edit mode for an existing remote gateway profile.</summary>
    public void Edit(GatewayProfile profile, bool hasSavedCredential)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Kind != GatewayProfileKind.RemoteWss)
        {
            throw new InvalidOperationException("Only remote WSS profiles can be edited.");
        }

        EditingProfileId = profile.Id;
        HasSavedCredential = hasSavedCredential;
        IsRemote = true;
        RemoteName = profile.Name;
        RemoteEndpoint = profile.RemoteEndpoint ?? DefaultRemoteEndpoint;
        RemoteAdminKey = string.Empty;
        RememberCredential = true;
        AllowInsecureCleartext = profile.AllowInsecureCleartext == true ||
            (profile.AllowInsecureCleartext is null && GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint(profile.RemoteEndpoint));
        Error = string.Empty;
    }

    /// <summary>Suggested names the user kept follow the language.</summary>
    public void ApplyLanguage()
    {
        if (!IsEditMode)
        {
            if (Tr.IsInAnyLanguage(LocalName, static () => Tr.DefaultLocalProfileName))
            {
                LocalName = Tr.DefaultLocalProfileName;
            }

            if (Tr.IsInAnyLanguage(RemoteName, static () => Tr.DefaultRemoteProfileName))
            {
                RemoteName = Tr.DefaultRemoteProfileName;
            }
        }

        OnPropertyChanged(nameof(Kinds));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(SubmitText));
        OnPropertyChanged(nameof(AdminKeyPlaceholder));
    }

    public async Task<bool> SubmitAsync()
    {
        if (IsInsecureCleartextEndpoint && !AllowInsecureCleartext)
        {
            await PostOnUiAsync(() => Error = Tr.InsecureCleartextBlocked).ConfigureAwait(false);
            return false;
        }

        if (!CanSubmit)
        {
            return false;
        }

        await PostOnUiAsync(() =>
        {
            Error = string.Empty;
            IsConnecting = true;
        }).ConfigureAwait(false);

        try
        {
            AcpSessionClient session;
            string successTitle;
            if (IsEditMode && EditingProfileId is { } editId)
            {
                session = await _owner.EditRemoteGatewayAsync(
                        editId,
                        RemoteName,
                        RemoteEndpoint,
                        RemoteAdminKey,
                        RememberCredential,
                        AllowInsecureCleartext)
                    .ConfigureAwait(false);
                successTitle = Tr.RemoteProfileUpdated;
            }
            else if (IsRemote)
            {
                session = await _owner.AddRemoteGatewayAsync(
                        RemoteName,
                        RemoteEndpoint,
                        RemoteAdminKey,
                        RememberCredential,
                        AllowInsecureCleartext)
                    .ConfigureAwait(false);
                successTitle = Tr.RemoteConnected;
            }
            else
            {
                session = await _owner.AddLocalGatewayAsync(LocalName, LocalDataDir).ConfigureAwait(false);
                successTitle = Tr.ConnectedLocalIpc;
            }

            await PostOnUiAsync(() => RemoteAdminKey = string.Empty).ConfigureAwait(false);
            _owner.CompleteConnection(session, successTitle);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            string message = ModuleViewModelBase.FormatException(ex);
            await PostOnUiAsync(() => Error = message).ConfigureAwait(false);
            return false;
        }
        finally
        {
            await PostOnUiAsync(() => IsConnecting = false).ConfigureAwait(false);
        }
    }

    private Task PostOnUiAsync(Action action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _owner.Context.Dispatcher.Post(() =>
        {
            try
            {
                action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}
