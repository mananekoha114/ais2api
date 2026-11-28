// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Ais2Api.Acp.Client;
using Ais2Api.Client.Core.Validation;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record PasswordRuleDisplayItem(string Id, bool Satisfied, string Description)
{
    public string StatusPrefix => Satisfied ? "✓" : "○";
}

/// <summary>
/// Module 1b: 5-rule management password change wizard (including forced default <c>admin</c> mode).
/// </summary>
public sealed partial class ChangePasswordViewModel : ModuleViewModelBase
{
    public ChangePasswordViewModel(UiAppContext context)
        : base(context, NavigationModule.ChangePassword, "修改管理密码")
    {
        Revalidate();
    }

    [ObservableProperty]
    private bool _isForced;

    [ObservableProperty]
    private string _currentPassword = PasswordValidator.DefaultAdminPassword;

    [ObservableProperty]
    private string _newPassword = string.Empty;

    [ObservableProperty]
    private string _confirmPassword = string.Empty;

    [ObservableProperty]
    private bool _canSubmit;

    public ObservableCollection<PasswordRuleDisplayItem> Rules { get; } = [];

    public event Action? PasswordChanged;

    partial void OnNewPasswordChanged(string value) => Revalidate();
    partial void OnConfirmPasswordChanged(string value) => Revalidate();
    partial void OnCurrentPasswordChanged(string value) => Revalidate();

    public void Configure(bool forced, string? currentPassword = null)
    {
        IsForced = forced;
        CurrentPassword = string.IsNullOrEmpty(currentPassword)
            ? (forced ? PasswordValidator.DefaultAdminPassword : string.Empty)
            : currentPassword;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
        ErrorMessage = string.Empty;
        Revalidate();
    }

    private void Revalidate()
    {
        PasswordValidationResult result = PasswordValidator.Validate(NewPassword, ConfirmPassword, CurrentPassword);
        Rules.Clear();
        foreach (PasswordRuleResult r in result.Rules)
        {
            Rules.Add(new PasswordRuleDisplayItem(r.Id, r.Satisfied, r.Description));
        }

        CanSubmit = result.IsValid;
    }

    [RelayCommand]
    public Task SubmitAsync() => RunSafelyAsync(async () =>
    {
        Revalidate();
        if (!CanSubmit)
        {
            throw new InvalidOperationException("新密码尚未满足全部 5 项安全要求。");
        }

        AcpSessionClient session = GetConnectedSession()
            ?? throw new InvalidOperationException("当前没有已连接的网关会话。");

        string nextPassword = NewPassword;
        await session.ChangePasswordAsync(nextPassword).ConfigureAwait(false);

        GatewayWorkspaceEntry? active = Context.ActiveGateway;
        if (active is not null && !string.IsNullOrWhiteSpace(active.Profile.CredentialKey))
        {
            await Context.CredentialVault.SaveSecretAsync(active.Profile.CredentialKey, nextPassword)
                .ConfigureAwait(false);
        }

        IsForced = false;
        CurrentPassword = nextPassword;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
        PasswordChanged?.Invoke();
    }, "管理密码已修改", "旧密码已立即失效，其他设备会话需使用新密码重新连接。");
}
