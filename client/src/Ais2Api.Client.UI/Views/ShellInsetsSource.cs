// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;

namespace Ais2Api.Client.UI.Views;

/// <summary>
/// Platform safe-area and soft-keyboard insets for <see cref="MainShellView"/>, with a single
/// change notification that also covers render-scaling updates.
/// </summary>
public interface IShellInsetsSource : IDisposable
{
    /// <summary>The current system safe-area padding in device-independent pixels.</summary>
    Thickness SafeAreaPadding { get; }

    /// <summary>The current bottom inset occupied by the soft keyboard, in DIPs.</summary>
    double InputPaneBottomInset { get; }

    /// <summary>Raised when safe-area or input-pane insets may have changed.</summary>
    event EventHandler? Changed;
}

/// <summary>
/// Reads safe-area and input-pane insets from a <see cref="TopLevel"/> and refreshes both on
/// <see cref="TopLevel.ScalingChanged"/> so initial pre-surface unscaled Android values do not stick.
/// </summary>
public sealed class TopLevelShellInsetsSource : IShellInsetsSource
{
    private readonly TopLevel _topLevel;
    private readonly IInsetsManager? _insetsManager;
    private readonly IInputPane? _inputPane;
    private Thickness _safeAreaPadding;
    private double _inputPaneBottomInset;
    private bool _disposed;

    public TopLevelShellInsetsSource(TopLevel topLevel)
    {
        ArgumentNullException.ThrowIfNull(topLevel);

        _topLevel = topLevel;
        _insetsManager = topLevel.InsetsManager;
        _inputPane = topLevel.InputPane;

        _topLevel.ScalingChanged += OnScalingChanged;

        if (_insetsManager is not null)
        {
            _insetsManager.SafeAreaChanged += OnSafeAreaChanged;
            _safeAreaPadding = _insetsManager.SafeAreaPadding;
        }

        if (_inputPane is not null)
        {
            _inputPane.StateChanged += OnInputPaneStateChanged;
            _inputPaneBottomInset = ComputeInputPaneBottomInset(
                _inputPane.State,
                _inputPane.OccludedRect,
                _topLevel.ClientSize.Height,
                _safeAreaPadding.Bottom);
        }
    }

    public Thickness SafeAreaPadding => _safeAreaPadding;

    public double InputPaneBottomInset => _inputPaneBottomInset;

    public event EventHandler? Changed;

    public static double ComputeInputPaneBottomInset(
        InputPaneState state,
        Rect occludedRect,
        double clientHeight,
        double safeAreaBottom)
    {
        if (state != InputPaneState.Open ||
            !double.IsFinite(occludedRect.Height) ||
            occludedRect.Height <= 0.0)
        {
            return 0.0;
        }

        double height = occludedRect.Height;
        double safeBottom = double.IsFinite(safeAreaBottom) && safeAreaBottom > 0.0 ? safeAreaBottom : 0.0;
        if (double.IsFinite(clientHeight) && clientHeight > 0.0 &&
            double.IsFinite(occludedRect.Y) && occludedRect.Y >= 0.0 &&
            occludedRect.Bottom <= clientHeight)
        {
            // Android 15+ edge-to-edge positions OccludedRect above SafeAreaPadding.Bottom
            // (Y = ClientSize.Height - SafeAreaPadding.Bottom - imeHeight). Bridge at most safeBottom
            // so the shell clears the full keyboard without double-counting if OccludedRect already
            // reaches the bottom edge on other platforms or future Avalonia releases.
            double belowRect = Math.Min(clientHeight - occludedRect.Bottom, safeBottom);
            return height + belowRect;
        }

        return height;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _topLevel.ScalingChanged -= OnScalingChanged;

        if (_insetsManager is not null)
        {
            _insetsManager.SafeAreaChanged -= OnSafeAreaChanged;
        }

        if (_inputPane is not null)
        {
            _inputPane.StateChanged -= OnInputPaneStateChanged;
        }
    }

    private void OnScalingChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (_insetsManager is not null)
        {
            _safeAreaPadding = _insetsManager.SafeAreaPadding;
        }

        if (_inputPane is not null)
        {
            _inputPaneBottomInset = ComputeInputPaneBottomInset(
                _inputPane.State,
                _inputPane.OccludedRect,
                _topLevel.ClientSize.Height,
                _safeAreaPadding.Bottom);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _safeAreaPadding = e.SafeAreaPadding;

        if (_inputPane is not null)
        {
            _inputPaneBottomInset = ComputeInputPaneBottomInset(
                _inputPane.State,
                _inputPane.OccludedRect,
                _topLevel.ClientSize.Height,
                _safeAreaPadding.Bottom);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnInputPaneStateChanged(object? sender, InputPaneStateEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _inputPaneBottomInset = ComputeInputPaneBottomInset(
            e.NewState,
            e.EndRect,
            _topLevel.ClientSize.Height,
            _safeAreaPadding.Bottom);

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
