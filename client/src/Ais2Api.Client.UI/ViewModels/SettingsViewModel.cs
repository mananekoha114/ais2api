// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record OssLicenseNotice(string Component, string License, string Notes);

/// <summary>
/// Module 10: Client preferences (theme, minimize-to-tray, auto-start), local credential vault cleanup,
/// and open-source license notices.
/// </summary>
public sealed partial class SettingsViewModel : ModuleViewModelBase
{
    public SettingsViewModel(UiAppContext context)
        : base(context, NavigationModule.Settings, "客户端设置")
    {
        SelectedThemeMode = context.Theme.CurrentMode;
        CloseToTray = context.SystemIntegration.SupportsTray;

        OssNotices.Add(new OssLicenseNotice("ais2api", "MPL-2.0", "Core gateway & cross-platform Avalonia client."));
        OssNotices.Add(new OssLicenseNotice("Avalonia UI", "MIT", "Cross-platform .NET UI framework & FluentTheme."));
        OssNotices.Add(new OssLicenseNotice("CommunityToolkit.Mvvm", "MIT", "Source-generated AOT-compatible MVVM toolkit."));
        OssNotices.Add(new OssLicenseNotice(".NET Runtime & Libraries", "MIT", ".NET 10 BCL, System.IO.Pipelines, System.Text.Json."));
        OssNotices.Add(new OssLicenseNotice("xUnit.net", "Apache-2.0", "Unit testing framework (test projects only)."));
    }

    public bool SupportsTray => Context.SystemIntegration.SupportsTray;
    public bool SupportsAutoStart => Context.SystemIntegration.SupportsAutoStart;
    public bool IsPersistentVaultAvailable => Context.CredentialVault.IsPersistentStorageAvailable;
    public string ClientStateDir => Context.PlatformPaths.Resolve().ClientStateDir;

    public ObservableCollection<OssLicenseNotice> OssNotices { get; } = [];

    [ObservableProperty]
    private ClientThemeMode _selectedThemeMode = ClientThemeMode.System;

    [ObservableProperty]
    private bool _closeToTray;

    [ObservableProperty]
    private bool _autoStartEnabled;

    partial void OnSelectedThemeModeChanged(ClientThemeMode value)
    {
        Context.Theme.ApplyTheme(value);
    }

    public override async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (SupportsAutoStart)
        {
            try
            {
                AutoStartEnabled = await Context.SystemIntegration.GetAutoStartEnabledAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Ignore platform auto-start read errors.
            }
        }
    }

    [RelayCommand]
    public Task SetThemeModeAsync(ClientThemeMode mode)
    {
        SelectedThemeMode = mode;
        return Task.CompletedTask;
    }

    [RelayCommand]
    public Task ToggleAutoStartAsync() => RunSafelyAsync(async () =>
    {
        if (!SupportsAutoStart)
        {
            throw new PlatformNotSupportedException("当前平台不支持开机自启配置。");
        }

        await Context.SystemIntegration.SetAutoStartEnabledAsync(AutoStartEnabled).ConfigureAwait(false);
    }, AutoStartEnabled ? "已开启开机自启" : "已关闭开机自启");

    [RelayCommand]
    public Task ClearCredentialVaultAsync() => RunSafelyAsync(async () =>
    {
        bool confirmed = await Context.Dialogs.ConfirmAsync(
                "清空本地凭据库",
                "确定要清除本地保存的所有远程网关管理密钥吗？清除后重新连接远程网关需要重新输入密钥。",
                "清空")
            .ConfigureAwait(false);
        if (!confirmed)
        {
            return;
        }

        await Context.CredentialVault.ClearAsync().ConfigureAwait(false);
    }, "本地凭据库已清空");

    [RelayCommand]
    public Task OpenClientStateDirectoryAsync() => RunSafelyAsync(async () =>
    {
        await Context.SystemIntegration.OpenDirectoryAsync(ClientStateDir).ConfigureAwait(false);
    });
}
