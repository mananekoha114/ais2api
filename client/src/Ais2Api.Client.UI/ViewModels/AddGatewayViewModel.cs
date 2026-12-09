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
/// The "add gateway" dialog: a local gateway reached over IPC (not on macOS) or a remote one over WSS.
/// Its primary button adds the profile and connects; on an error the dialog stays open and shows it.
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

    /// <summary>The two kinds, labeled in the current language.</summary>
    public IReadOnlyList<SegmentOption> Kinds =>
        [new SegmentOption(Tr.GatewayKindLocal, "server"), new SegmentOption(Tr.GatewayKindRemote, "cloud")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KindIndex), nameof(IsLocal), nameof(Description), nameof(IsInsecureCleartextEndpoint), nameof(CanSubmit))]
    private bool _isRemote;

    public bool IsLocal => !IsRemote;

    public int KindIndex
    {
        get => IsRemote ? 1 : 0;
        set => IsRemote = value == 1 || !SupportsLocal;
    }

    public string Description => IsRemote ? Tr.RemoteGatewayHint : Tr.LocalGatewayHint;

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
        ? RemoteEndpoint.Trim().Length > 0 && RemoteAdminKey.Length > 0 && (!IsInsecureCleartextEndpoint || AllowInsecureCleartext)
        : LocalDataDir.Trim().Length > 0);

    public string? SubmitText => Tr.AddAndConnect;

    /// <summary>Clears the form back to the suggested names and addresses.</summary>
    public void Reset()
    {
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

    /// <summary>Suggested names the user kept follow the language.</summary>
    public void ApplyLanguage()
    {
        if (Tr.IsInAnyLanguage(LocalName, static () => Tr.DefaultLocalProfileName))
        {
            LocalName = Tr.DefaultLocalProfileName;
        }

        if (Tr.IsInAnyLanguage(RemoteName, static () => Tr.DefaultRemoteProfileName))
        {
            RemoteName = Tr.DefaultRemoteProfileName;
        }

        OnPropertyChanged(nameof(Kinds));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(SubmitText));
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
            AcpSessionClient session = IsRemote
                ? await _owner.AddRemoteGatewayAsync(RemoteName, RemoteEndpoint, RemoteAdminKey, RememberCredential, AllowInsecureCleartext).ConfigureAwait(false)
                : await _owner.AddLocalGatewayAsync(LocalName, LocalDataDir).ConfigureAwait(false);
            await PostOnUiAsync(() => RemoteAdminKey = string.Empty).ConfigureAwait(false);
            _owner.CompleteConnection(session, IsRemote ? Tr.RemoteConnected : Tr.ConnectedLocalIpc);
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
