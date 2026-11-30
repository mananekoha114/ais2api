// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;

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

public partial class AccountsView : UserControl
{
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

public partial class LogsView : UserControl
{
    public LogsView() => InitializeComponent();
}

public partial class ConfigView : UserControl
{
    public ConfigView() => InitializeComponent();
}

public partial class DiagnosticsView : UserControl
{
    public DiagnosticsView() => InitializeComponent();
}

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();
}

public partial class MoreView : UserControl
{
    public MoreView() => InitializeComponent();
}
