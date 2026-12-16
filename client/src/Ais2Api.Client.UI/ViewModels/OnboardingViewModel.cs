// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>Optional navigation action chosen by the user on step 2 of the first-run onboarding dialog.</summary>
public enum OnboardingFollowUp
{
    None,
    ImportAccounts,
    CreateKey,
}

/// <summary>
/// Two-step first-run onboarding dialog: step 1 configures and connects a local or remote gateway;
/// step 2 shows the ready summary and quick next steps (import accounts, create API key, copy /v1 URL).
/// </summary>
public sealed partial class OnboardingViewModel : ObservableObject, IDialogContent
{
    private readonly UiAppContext _context;
    private readonly WorkspaceConnectViewModel _workspaceConnect;
    private readonly Action? _closeModal;

    public OnboardingViewModel(MainShellViewModel shell, Action? closeModal = null)
        : this(
            (shell ?? throw new ArgumentNullException(nameof(shell))).Context,
            shell.WorkspaceConnect,
            closeModal ?? shell.ConfirmModal)
    {
    }

    public OnboardingViewModel(
        UiAppContext context,
        WorkspaceConnectViewModel workspaceConnect,
        Action? closeModal = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _workspaceConnect = workspaceConnect ?? throw new ArgumentNullException(nameof(workspaceConnect));
        _closeModal = closeModal;

        IsRemote = !SupportsLocal;
        RemoteName = Tr.DefaultRemoteProfileName;
        RemoteEndpoint = AddGatewayViewModel.DefaultRemoteEndpoint;
        AutoStartOnLaunch = true;
        RememberCredential = true;
    }

    /// <summary>Whether local gateway setup is available on this platform (hidden on macOS).</summary>
    public bool SupportsLocal => _context.Workspace.SupportsLocalGateways;

    /// <summary>Segmented choices in the current language.</summary>
    public IReadOnlyList<SegmentOption> Modes =>
        [new SegmentOption(Tr.OnboardingModeLocalRecommended, "server"), new SegmentOption(Tr.GatewayKindRemote, "cloud")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeIndex), nameof(IsLocal), nameof(IsInsecureCleartextEndpoint), nameof(CanSubmit))]
    private bool _isRemote;

    public bool IsLocal => !IsRemote;

    public int ModeIndex
    {
        get => IsRemote ? 1 : 0;
        set => IsRemote = value == 1 || !SupportsLocal;
    }

    [ObservableProperty]
    private bool _autoStartOnLaunch = true;

    [ObservableProperty]
    private string _remoteName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInsecureCleartextEndpoint), nameof(CanSubmit))]
    private string _remoteEndpoint = AddGatewayViewModel.DefaultRemoteEndpoint;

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
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _error = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetupStep), nameof(CanEdit), nameof(CanSubmit), nameof(HideCloseButton), nameof(SubmitText))]
    private bool _isReadyStep;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectedSummaryText))]
    private string _connectedGatewayName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectedSummaryText), nameof(CopyV1Description))]
    private string _v1EndpointUrl = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyV1Description), nameof(CopyV1ActionIcon))]
    private bool _v1Copied;

    public bool IsSetupStep => !IsReadyStep;
    public bool HasError => Error.Length > 0;
    public bool CanEdit => !IsBusy && !IsReadyStep;
    public bool CanClose => !IsBusy;
    public bool HideCloseButton => IsReadyStep;

    /// <summary>Whether step 1 succeeded in connecting a gateway.</summary>
    public bool CompletedSetup { get; private set; }

    /// <summary>Optional navigation requested from step 2, executed after the modal closes.</summary>
    public OnboardingFollowUp FollowUp { get; private set; } = OnboardingFollowUp.None;

    public bool CanSubmit => IsReadyStep || (!IsBusy && (IsRemote
        ? RemoteEndpoint.Trim().Length > 0 && RemoteAdminKey.Length > 0 && (!IsInsecureCleartextEndpoint || AllowInsecureCleartext)
        : SupportsLocal));

    public string? SubmitText => IsReadyStep ? Tr.Done : Tr.StartAndConnect;

    public string ConnectedSummaryText => Tr.OnboardingReadySummary(ConnectedGatewayName, V1EndpointUrl);
    public string CopyV1Description => V1Copied ? Tr.OnboardingV1Copied(V1EndpointUrl) : V1EndpointUrl;
    public string CopyV1ActionIcon => V1Copied ? "checkmark" : "copy";

    /// <summary>Places the dialog directly into step 2 for previews, screenshots, and render tests.</summary>
    public void ShowReadyStep(string gatewayName, string v1EndpointUrl)
    {
        CompletedSetup = true;
        ConnectedGatewayName = gatewayName;
        V1EndpointUrl = v1EndpointUrl;
        V1Copied = false;
        Error = string.Empty;
        StatusText = string.Empty;
        IsBusy = false;
        IsReadyStep = true;
    }

    public async Task<bool> SubmitAsync()
    {
        if (IsReadyStep)
        {
            return true;
        }

        if (IsInsecureCleartextEndpoint && !AllowInsecureCleartext)
        {
            Error = Tr.InsecureCleartextBlocked;
            return false;
        }

        if (!CanSubmit)
        {
            return false;
        }

        Error = string.Empty;
        IsBusy = true;
        try
        {
            AcpSessionClient session;
            if (IsRemote)
            {
                StatusText = Tr.OnboardingConnectingRemote;
                session = await _workspaceConnect.AddRemoteGatewayAsync(
                    RemoteName,
                    RemoteEndpoint,
                    RemoteAdminKey,
                    RememberCredential,
                    AllowInsecureCleartext);
                RemoteAdminKey = string.Empty;
            }
            else
            {
                string dataDir = _workspaceConnect.DefaultLocalDataDir;
                if (_context.LocalGatewayHost is { IsSupported: true } host)
                {
                    StatusText = Tr.OnboardingStartingLocal;
                    GatewayBootstrapResult bootstrap = await host.StartOrAttachAsync();
                    dataDir = !string.IsNullOrWhiteSpace(bootstrap.DataDir)
                        ? bootstrap.DataDir
                        : PathResolutionRules.ResolveEffectiveDataDir(host.Paths.ConfigFile, host.Paths.DataDir);
                }

                StatusText = Tr.OnboardingConnectingLocal;
                session = await _workspaceConnect.AddLocalGatewayAsync(Tr.DefaultLocalProfileName, dataDir);
            }

            GatewayProfile? profile = _context.ActiveGateway?.Profile;
            string? bind = null;
            int? port = null;
            if (profile?.Kind == GatewayProfileKind.LocalIpc && !session.PasswordChangeRequired)
            {
                try
                {
                    ConfigViewDto cfg = await session.GetConfigAsync();
                    bind = cfg.Config.Bind;
                    port = cfg.Config.Port;
                }
                catch
                {
                    // Fall back to default local base URL if config query fails.
                }
            }

            string baseUrl = PathResolutionRules.ResolveGatewayHttpBaseUrl(profile, bind, port);
            string v1Url = $"{baseUrl.TrimEnd('/')}/v1";
            string gatewayName = profile is not null ? Tr.GatewayName(profile.Name) : Tr.DefaultLocalProfileName;

            CompletedSetup = true;
            _context.WorkspaceState.CompleteOnboarding();
            bool autoStartLocal = !IsRemote && AutoStartOnLaunch;
            string startupMode = autoStartLocal
                ? ClientSettingValues.StartupStartOrAttach
                : ClientSettingValues.StartupManual;
            _context.Settings.Update(settings => settings.WithLocalGatewayStartupMode(startupMode));
            _workspaceConnect.CompleteConnection(session, successTitle: null);

            if (session.PasswordChangeRequired)
            {
                return true;
            }

            ShowReadyStep(gatewayName, v1Url);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Error = ModuleViewModelBase.FormatException(ex);
            return false;
        }
        finally
        {
            IsBusy = false;
            StatusText = string.Empty;
        }
    }

    [RelayCommand]
    private void ChooseImportAccounts()
    {
        if (!IsReadyStep)
        {
            return;
        }

        FollowUp = OnboardingFollowUp.ImportAccounts;
        _closeModal?.Invoke();
    }

    [RelayCommand]
    private void ChooseCreateKey()
    {
        if (!IsReadyStep)
        {
            return;
        }

        FollowUp = OnboardingFollowUp.CreateKey;
        _closeModal?.Invoke();
    }

    [RelayCommand]
    private async Task CopyV1EndpointAsync()
    {
        if (string.IsNullOrWhiteSpace(V1EndpointUrl))
        {
            return;
        }

        await _context.SystemIntegration.CopyTextAsync(V1EndpointUrl);
        V1Copied = true;
    }
}
