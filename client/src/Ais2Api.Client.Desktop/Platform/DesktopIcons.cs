// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;
using Avalonia.Platform;

namespace Ais2Api.Client.Desktop.Platform;

/// <summary>Loads the app icon for the main window and the tray.</summary>
internal static class DesktopIcons
{
    private static readonly Uri MultiSizeIcon = new("avares://ais2api-client/Assets/ais2api.ico");
    private static readonly Uri BrandPng = new("avares://Ais2Api.Client.UI/Assets/ais2api-64.png");

    /// <summary>The multi-size .ico on Windows, the 64px PNG elsewhere; null if it cannot be decoded.</summary>
    public static WindowIcon? Load()
    {
        try
        {
            using Stream stream = AssetLoader.Open(OperatingSystem.IsWindows() ? MultiSizeIcon : BrandPng);
            return new WindowIcon(stream);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }
}
