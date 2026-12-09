// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Services;
using Avalonia;
using Avalonia.Controls;

namespace Ais2Api.Client.Desktop.Platform;

/// <summary>
/// Tracks whether the desktop main window is currently visible and not minimized so
/// <see cref="ClientNotificationCenter"/> routes foreground alerts to the in-app InfoBar
/// and background/tray alerts to native OS notifications.
/// </summary>
public sealed class DesktopWindowVisibilitySource : IClientVisibilitySource, IDisposable
{
    private Window? _window;
    private volatile bool _isVisibleInForeground = true;
    private bool _disposed;

    public DesktopWindowVisibilitySource(Window? window = null)
    {
        if (window is not null)
        {
            Attach(window);
        }
    }

    public bool IsVisibleInForeground => _isVisibleInForeground;

    public event Action<bool>? VisibilityChanged;

    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ObjectDisposedException.ThrowIf(_disposed, this);

        DetachCurrent();
        _window = window;
        window.PropertyChanged += OnWindowPropertyChanged;
        window.Closed += OnWindowClosed;
        UpdateState(window);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_window is null)
        {
            return;
        }

        if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty)
        {
            UpdateState(_window);
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        SetVisibility(false);
        DetachCurrent();
    }

    private void UpdateState(Window window)
    {
        SetVisibility(window.IsVisible && window.WindowState != WindowState.Minimized);
    }

    private void SetVisibility(bool next)
    {
        if (_isVisibleInForeground == next)
        {
            return;
        }

        _isVisibleInForeground = next;
        VisibilityChanged?.Invoke(next);
    }

    private void DetachCurrent()
    {
        if (_window is null)
        {
            return;
        }

        _window.PropertyChanged -= OnWindowPropertyChanged;
        _window.Closed -= OnWindowClosed;
        _window = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SetVisibility(false);
        DetachCurrent();
    }
}
