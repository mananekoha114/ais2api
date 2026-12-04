// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ais2Api.Client.UI.Services;

/// <summary>What the client records about itself when it starts: version, system and runtime.</summary>
public static class ClientEnvironmentFields
{
    public static (string Key, object? Value)[] Startup() =>
    [
        ("version", AppInfo.Version),
        ("os", RuntimeInformation.OSDescription),
        ("os_arch", RuntimeInformation.OSArchitecture.ToString()),
        ("process_arch", RuntimeInformation.ProcessArchitecture.ToString()),
        ("framework", RuntimeInformation.FrameworkDescription),
        ("native_aot", !RuntimeFeature.IsDynamicCodeSupported),
    ];
}
