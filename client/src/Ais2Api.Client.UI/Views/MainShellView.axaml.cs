// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;

namespace Ais2Api.Client.UI.Views;

public partial class MainShellView : UserControl
{
    private IInsetsManager? _insetsManager;
    private IInputPane? _inputPane;

    public MainShellView()
    {
        InitializeComponent();
        SizeChanged += OnShellSizeChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (Bounds.Width > 0 && DataContext is MainShellViewModel vm)
        {
            vm.UpdateViewportWidth(Bounds.Width);
        }

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        DetachPlatformInsets();

        _insetsManager = topLevel.InsetsManager;
        if (_insetsManager is not null)
        {
            _insetsManager.SafeAreaChanged += OnSafeAreaChanged;
            ApplySafeArea(_insetsManager.SafeAreaPadding);
        }

        _inputPane = topLevel.InputPane;
        if (_inputPane is not null)
        {
            _inputPane.StateChanged += OnInputPaneStateChanged;
            ApplyInputPane(_inputPane.State, _inputPane.OccludedRect);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachPlatformInsets();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnShellSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is MainShellViewModel vm)
        {
            vm.UpdateViewportWidth(e.NewSize.Width);
        }
    }

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) =>
        ApplySafeArea(e.SafeAreaPadding);

    private void OnInputPaneStateChanged(object? sender, InputPaneStateEventArgs e) =>
        ApplyInputPane(e.NewState, e.EndRect);

    private void ApplySafeArea(Thickness padding)
    {
        if (DataContext is MainShellViewModel vm)
        {
            vm.UpdateSafeAreaPadding(padding);
        }
    }

    private void ApplyInputPane(InputPaneState state, Rect occludedRect)
    {
        if (DataContext is MainShellViewModel vm)
        {
            double bottomInset = state == InputPaneState.Open ? occludedRect.Height : 0.0;
            vm.UpdateInputPaneBottomInset(bottomInset);
        }
    }

    private void DetachPlatformInsets()
    {
        if (_insetsManager is not null)
        {
            _insetsManager.SafeAreaChanged -= OnSafeAreaChanged;
            _insetsManager = null;
        }

        if (_inputPane is not null)
        {
            _inputPane.StateChanged -= OnInputPaneStateChanged;
            _inputPane = null;
        }
    }
}
