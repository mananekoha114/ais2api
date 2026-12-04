// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Ais2Api.Acp.Client;
using Ais2Api.Client.Core.Validation;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>One password rule: met ones show a check in the success color, the others an empty circle.</summary>
public sealed record PasswordRuleDisplayItem(string Id, bool Satisfied, string Description)
{
    public string Icon => Satisfied ? "checkmark_circle" : "circle";
}

/// <summary>
/// Changing the management password. Forced while the gateway still uses the default <c>admin</c>
/// password (the shell locks the other pages, and disconnecting is the way out); otherwise opened
/// from the configuration page, with a breadcrumb back to it. <c>auth.change_password</c> does not ask
/// for the current password, so the page only checks that the new one differs from it when the
/// current password is known: the default in forced mode, or the remembered credential of a remote
/// gateway.
/// </summary>
public sealed partial class ChangePasswordViewModel : ModuleViewModelBase
{
    public const string NotCurrentRuleId = "not_current";

    public ChangePasswordViewModel(UiAppContext context)
        : base(context, NavigationModule.ChangePassword)
    {
        Revalidate();
    }

    public override string Title => Tr.ChangePasswordTitle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParentTitle))]
    private bool _isForced;

    [ObservableProperty]
    private string _currentPassword = PasswordValidator.DefaultAdminPassword;

    /// <summary>Whether <see cref="CurrentPassword"/> is known, so the "different from the current password" rule applies.</summary>
    [ObservableProperty]
    private bool _knowsCurrentPassword = true;

    [ObservableProperty]
    private string _newPassword = string.Empty;

    [ObservableProperty]
    private string _confirmPassword = string.Empty;

    [ObservableProperty]
    private bool _canSubmit;

    public ObservableCollection<PasswordRuleDisplayItem> Rules { get; } = [];

    /// <summary>The breadcrumb's parent: the configuration page, except in forced mode.</summary>
    public string? ParentTitle => IsForced ? null : Tr.ConfigTitle;

    /// <summary>Raised after a successful change, with whether it was the forced change.</summary>
    public event Action<bool>? PasswordChanged;

    partial void OnNewPasswordChanged(string value) => Revalidate();
    partial void OnConfirmPasswordChanged(string value) => Revalidate();
    partial void OnCurrentPasswordChanged(string value) => Revalidate();
    partial void OnKnowsCurrentPasswordChanged(bool value) => Revalidate();

    /// <summary>Starts over in forced mode (current password <c>admin</c>) or in the normal mode.</summary>
    public void Configure(bool forced, string? currentPassword = null)
    {
        IsForced = forced;
        CurrentPassword = forced && string.IsNullOrEmpty(currentPassword)
            ? PasswordValidator.DefaultAdminPassword
            : currentPassword ?? string.Empty;
        KnowsCurrentPassword = !string.IsNullOrEmpty(CurrentPassword);
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
        ErrorMessage = string.Empty;
        Revalidate();
    }

    public override async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (IsForced || KnowsCurrentPassword)
        {
            return;
        }

        // A remote gateway with remembered credentials: its saved password is the current one.
        GatewayWorkspaceEntry? active = Context.ActiveGateway;
        if (active is { Profile.Kind: GatewayProfileKind.RemoteWss } && !string.IsNullOrWhiteSpace(active.Profile.CredentialKey))
        {
            string? saved = await Context.CredentialVault.LoadSecretAsync(active.Profile.CredentialKey, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrEmpty(saved))
            {
                Context.Dispatcher.Post(() =>
                {
                    if (!IsForced)
                    {
                        CurrentPassword = saved;
                        KnowsCurrentPassword = true;
                    }
                });
            }
        }
    }

    private void Revalidate()
    {
        PasswordValidationResult result = PasswordValidator.Validate(
            NewPassword,
            ConfirmPassword,
            KnowsCurrentPassword ? CurrentPassword : null);
        Rules.Clear();
        foreach (PasswordRuleResult r in result.Rules)
        {
            if (r.Id != NotCurrentRuleId || KnowsCurrentPassword)
            {
                Rules.Add(new PasswordRuleDisplayItem(r.Id, r.Satisfied, r.Description));
            }
        }

        CanSubmit = result.IsValid;
    }

    protected override void OnLanguageChanged() => Revalidate();

    /// <summary>Back to the configuration page, for the breadcrumb.</summary>
    [RelayCommand]
    private void BackToConfig() => RequestNavigationCommand.Execute(NavigationModule.Config);

    /// <summary>Leaves a gateway that insists on a new password; the shell then unlocks and shows the workspace.</summary>
    [RelayCommand]
    public Task DisconnectAsync() => RunSafelyAsync(async () =>
    {
        if (Context.ActiveGateway is { } active)
        {
            await Context.Workspace.DisconnectAsync(active.Profile.Id).ConfigureAwait(false);
        }
    });

    [RelayCommand]
    public Task SubmitAsync() => RunSafelyAsync(async () =>
    {
        Revalidate();
        if (!CanSubmit)
        {
            throw new InvalidOperationException(Tr.PasswordRulesNotMet);
        }

        AcpSessionClient session = GetConnectedSession()
            ?? throw new InvalidOperationException(Tr.NoConnectedSession);

        string nextPassword = NewPassword;
        bool wasForced = IsForced;
        await session.ChangePasswordAsync(nextPassword).ConfigureAwait(false);

        GatewayWorkspaceEntry? active = Context.ActiveGateway;
        if (active is not null && !string.IsNullOrWhiteSpace(active.Profile.CredentialKey))
        {
            await Context.CredentialVault.SaveSecretAsync(active.Profile.CredentialKey, nextPassword)
                .ConfigureAwait(false);
        }

        Context.Dispatcher.Post(() =>
        {
            IsForced = false;
            CurrentPassword = nextPassword;
            KnowsCurrentPassword = true;
            NewPassword = string.Empty;
            ConfirmPassword = string.Empty;
        });
        PasswordChanged?.Invoke(wasForced);
    }, Tr.AdminPasswordChanged, Tr.AdminPasswordChangedDetail);
}
