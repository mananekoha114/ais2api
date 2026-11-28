// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.ViewModels;
using Avalonia.Controls;

namespace Ais2Api.Client.UI.Views;

public partial class MainShellView : UserControl
{
    public MainShellView()
    {
        InitializeComponent();
        SizeChanged += OnShellSizeChanged;
    }

    private void OnShellSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is MainShellViewModel vm)
        {
            vm.UpdateViewportWidth(e.NewSize.Width);
        }
    }
}
