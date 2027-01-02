// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Specialized;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Ais2Api.Client.UI.Views;

public partial class WorkspaceConnectView : UserControl
{
    public WorkspaceConnectView() => InitializeComponent();
}

public partial class AddGatewayView : UserControl
{
    public AddGatewayView() => InitializeComponent();
}

public partial class CreatedKeyView : UserControl
{
    public CreatedKeyView() => InitializeComponent();
}

public partial class DiagnosticsBundleView : UserControl
{
    public DiagnosticsBundleView() => InitializeComponent();
}

public partial class RequestDetailsView : UserControl
{
    public RequestDetailsView() => InitializeComponent();
}

public partial class ChangePasswordView : UserControl
{
    public ChangePasswordView() => InitializeComponent();
}

public partial class DashboardQueueView : UserControl
{
    public DashboardQueueView() => InitializeComponent();
}

public partial class DebugLoggingBarView : UserControl
{
    public DebugLoggingBarView() => InitializeComponent();
}

public partial class AccountsView : UserControl
{
    private AccountsViewModel? _boundViewModel;

    public AccountsView()
    {
        InitializeComponent();

        // A sub page opens at its top, whatever the previous account's page was scrolled to.
        foreach (ScrollViewer scroller in new[] { DetailsScroller, TransferScroller })
        {
            scroller.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty && scroller.IsVisible)
                {
                    scroller.Offset = default;
                }
            };
        }

        AccountList.AddHandler(InputElement.PointerPressedEvent, OnAccountListPointerPressed, RoutingStrategies.Tunnel);

        if (BatchSyncButton.Flyout is MenuFlyout syncFlyout)
        {
            syncFlyout.Opening += OnBatchSyncFlyoutOpening;
        }

        DataContextChanged += OnAccountsDataContextChanged;
        AttachedToVisualTree += OnAccountsAttachedToVisualTree;
        DetachedFromVisualTree += OnAccountsDetachedFromVisualTree;
    }

    private void OnAccountsDataContextChanged(object? sender, EventArgs e) =>
        AttachViewModel(DataContext as AccountsViewModel);

    private void OnAccountsAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e) =>
        AttachViewModel(DataContext as AccountsViewModel);

    private void OnAccountsDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e) =>
        AttachViewModel(null);

    private void AttachViewModel(AccountsViewModel? viewModel)
    {
        if (ReferenceEquals(_boundViewModel, viewModel))
        {
            RebuildBatchSyncMenu(viewModel);
            return;
        }

        if (_boundViewModel is not null)
        {
            _boundViewModel.SyncTargets.CollectionChanged -= OnSyncTargetsChanged;
        }

        _boundViewModel = viewModel;
        if (_boundViewModel is not null)
        {
            _boundViewModel.SyncTargets.CollectionChanged += OnSyncTargetsChanged;
        }

        RebuildBatchSyncMenu(_boundViewModel);
    }

    private void OnSyncTargetsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => RebuildBatchSyncMenu(_boundViewModel));
            return;
        }

        RebuildBatchSyncMenu(_boundViewModel);
    }

    private void OnBatchSyncFlyoutOpening(object? sender, EventArgs e)
    {
        if (DataContext is AccountsViewModel vm)
        {
            vm.RefreshSyncTargets();
            RebuildBatchSyncMenu(vm);
        }
    }

    private void RebuildBatchSyncMenu(AccountsViewModel? vm)
    {
        if (BatchSyncButton.Flyout is not MenuFlyout flyout)
        {
            return;
        }

        flyout.Items.Clear();
        if (vm is null)
        {
            return;
        }

        foreach (SyncTargetOption target in vm.SyncTargets)
        {
            flyout.Items.Add(new MenuItem
            {
                Header = target.Name,
                Command = vm.BatchSyncToGatewayCommand,
                CommandParameter = target.Id,
            });
        }
    }

    private void OnAccountListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not AccountsViewModel vm ||
            !e.GetCurrentPoint(AccountList).Properties.IsLeftButtonPressed)
        {
            return;
        }

        KeyModifiers commandModifiers = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers
            ?? KeyModifiers.Control;
        KeyModifiers modifiers = e.KeyModifiers;
        bool shift = modifiers.HasFlag(KeyModifiers.Shift);
        bool toggle = (commandModifiers != KeyModifiers.None && modifiers.HasFlag(commandModifiers))
            || modifiers.HasFlag(KeyModifiers.Control)
            || modifiers.HasFlag(KeyModifiers.Meta);
        if (!shift && !toggle)
        {
            return;
        }

        SettingsCard? card = null;
        for (Visual? current = e.Source as Visual;
             current is not null && !ReferenceEquals(current, AccountList);
             current = current.GetVisualParent())
        {
            if (current is SettingsCard candidate && candidate.DataContext is AccountRowViewModel)
            {
                card = candidate;
                break;
            }

            if (current is CheckBox or Button)
            {
                return;
            }
        }

        if (card?.DataContext is not AccountRowViewModel row)
        {
            return;
        }

        vm.HandleRowSelectionClick(row, shift, toggle);
        e.Handled = true;
    }
}

public partial class AccountImportView : UserControl
{
    public AccountImportView() => InitializeComponent();
}

public partial class ModelsView : UserControl
{
    public ModelsView() => InitializeComponent();
}

public partial class KeysView : UserControl
{
    public KeysView() => InitializeComponent();
}

public partial class StatsView : UserControl
{
    public StatsView() => InitializeComponent();
}

public partial class ConfigView : UserControl
{
    public ConfigView() => InitializeComponent();
}

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();
}

public partial class MoreView : UserControl
{
    public MoreView() => InitializeComponent();
}
