// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;

namespace Ais2Api.Client.UI.Themes;

/// <summary>The platform accent color and its change notifications.</summary>
public interface ISystemAccentSource
{
    /// <summary>The current platform accent, or <see langword="null"/> when the platform reports none.</summary>
    Color? Accent { get; }

    /// <summary>Raised when the platform colors change; may be raised off the UI thread.</summary>
    event Action? Changed;
}

/// <summary>
/// Reads the accent from the running application's platform settings and listens for changes only
/// while someone is subscribed.
/// </summary>
public sealed class PlatformAccentSource : ISystemAccentSource
{
    private IPlatformSettings? _subscribedSettings;
    private Action? _changed;

    public Color? Accent =>
        Application.Current?.PlatformSettings?.GetColorValues().AccentColor1 is { A: > 0 } accent ? accent : null;

    public event Action? Changed
    {
        add
        {
            if (_changed is null && Application.Current?.PlatformSettings is { } settings)
            {
                settings.ColorValuesChanged += OnColorValuesChanged;
                _subscribedSettings = settings;
            }

            _changed += value;
        }

        remove
        {
            _changed -= value;
            if (_changed is null && _subscribedSettings is { } settings)
            {
                settings.ColorValuesChanged -= OnColorValuesChanged;
                _subscribedSettings = null;
            }
        }
    }

    private void OnColorValuesChanged(object? sender, PlatformColorValues values) => _changed?.Invoke();
}
