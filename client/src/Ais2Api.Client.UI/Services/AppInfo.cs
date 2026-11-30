// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Reflection;

namespace Ais2Api.Client.UI.Services;

/// <summary>Facts about the running client, such as its version for the settings page.</summary>
public static class AppInfo
{
    /// <summary>
    /// The client's version from the assembly's informational version (set by <c>Version</c> in
    /// client/Directory.Build.props), without the <c>+commit</c> build metadata the SDK appends.
    /// </summary>
    public static string Version { get; } = ReadVersion(typeof(AppInfo).Assembly);

    internal static string ReadVersion(Assembly assembly)
    {
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(version))
        {
            version = assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        return StripBuildMetadata(version);
    }

    /// <summary>Drops the build metadata of a semantic version: <c>0.2.0+abc123</c> becomes <c>0.2.0</c>.</summary>
    public static string StripBuildMetadata(string version)
    {
        int plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? version[..plus] : version;
    }
}
