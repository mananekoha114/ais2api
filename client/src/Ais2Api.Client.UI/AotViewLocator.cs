// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace Ais2Api.Client.UI;

/// <summary>
/// 100% reflection-free, NativeAOT-compatible ViewLocator mapping ViewModels directly to Views.
/// </summary>
public sealed class AotViewLocator : IDataTemplate
{
    public Control? Build(object? param) => param switch
    {
        MainShellViewModel => new MainShellView(),
        WorkspaceConnectViewModel => new WorkspaceConnectView(),
        ChangePasswordViewModel => new ChangePasswordView(),
        DashboardQueueViewModel => new DashboardQueueView(),
        AccountsViewModel => new AccountsView(),
        ModelsViewModel => new ModelsView(),
        KeysViewModel => new KeysView(),
        StatsViewModel => new StatsView(),
        LogsViewModel => new LogsView(),
        ConfigViewModel => new ConfigView(),
        DiagnosticsViewModel => new DiagnosticsView(),
        SettingsViewModel => new SettingsView(),
        MoreViewModel => new MoreView(),
        AccountImportViewModel => new AccountImportView(),
        AddGatewayViewModel => new AddGatewayView(),
        OnboardingViewModel => new OnboardingView(),
        CreatedKeyViewModel => new CreatedKeyView(),
        DiagnosticsBundleDialogViewModel => new DiagnosticsBundleView(),
        RequestDetailsViewModel => new RequestDetailsView(),
        _ => new TextBlock { Text = $"No view registered for {param?.GetType().Name ?? "null"}" },
    };

    public bool Match(object? data) => data is ModuleViewModelBase or MainShellViewModel or IDialogContent;
}
