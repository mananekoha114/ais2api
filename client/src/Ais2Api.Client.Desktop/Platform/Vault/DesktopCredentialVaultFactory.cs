// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Abstractions;

namespace Ais2Api.Client.Desktop.Platform.Vault;

/// <summary>
/// Creates the runtime-appropriate desktop <see cref="ICredentialVault"/> implementation
/// using runtime <see cref="OperatingSystem"/> dispatch so all 3 OS adapters remain AOT-analyzed.
/// </summary>
public static class DesktopCredentialVaultFactory
{
    public static ICredentialVault Create(string clientStateDir)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsDpapiCredentialVault(clientStateDir);
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacOsKeychainVault(clientStateDir);
        }

        return new LinuxSecretServiceVault(clientStateDir);
    }
}
