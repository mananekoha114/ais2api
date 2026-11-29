// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Abstractions;

namespace Ais2Api.Client.Desktop.Platform;

public enum DesktopOsKind
{
    Windows,
    Linux,
    MacOs,
}

/// <summary>
/// Cross-platform desktop path resolver supporting Windows (portable / %LOCALAPPDATA%),
/// Linux (portable / XDG), and macOS (~/Library/Application Support/ais2api/client, remote-only).
/// </summary>
public sealed class DesktopPlatformPaths : IPlatformPaths
{
    private readonly DesktopOsKind _osKind;
    private readonly string _appDir;
    private readonly string? _localAppDataOverride;
    private readonly string? _xdgConfigHomeOverride;
    private readonly string? _xdgDataHomeOverride;
    private readonly string? _homeDirOverride;

    public DesktopPlatformPaths(
        string? appDir = null,
        DesktopOsKind? osKindOverride = null,
        string? localAppDataOverride = null,
        string? xdgConfigHomeOverride = null,
        string? xdgDataHomeOverride = null,
        string? homeDirOverride = null)
    {
        _osKind = osKindOverride ?? DetectCurrentOs();
        _appDir = !string.IsNullOrWhiteSpace(appDir)
            ? Path.GetFullPath(appDir)
            : ResolveCurrentExeDir();
        _localAppDataOverride = localAppDataOverride;
        _xdgConfigHomeOverride = xdgConfigHomeOverride;
        _xdgDataHomeOverride = xdgDataHomeOverride;
        _homeDirOverride = homeDirOverride;
    }

    public DesktopOsKind OsKind => _osKind;
    public bool SupportsLocalGatewayHost => _osKind != DesktopOsKind.MacOs;

    public PlatformPaths Resolve()
    {
        switch (_osKind)
        {
            case DesktopOsKind.MacOs:
            {
                string home = GetHomeDirectory();
                string appSupport = Path.Combine(home, "Library", "Application Support");
                return PathResolutionRules.ResolveMacOsRemoteLayout(_appDir, appSupport);
            }

            case DesktopOsKind.Linux:
            {
                string home = GetHomeDirectory();
                string xdgConfig = !string.IsNullOrWhiteSpace(_xdgConfigHomeOverride)
                    ? _xdgConfigHomeOverride
                    : Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } envCfg
                        ? envCfg
                        : Path.Combine(home, ".config");
                string xdgData = !string.IsNullOrWhiteSpace(_xdgDataHomeOverride)
                    ? _xdgDataHomeOverride
                    : Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } envData
                        ? envData
                        : Path.Combine(home, ".local", "share");

                return PathResolutionRules.ResolveDesktopLayout(
                    _appDir,
                    installedBaseRoot: xdgData,
                    supportsLocalGatewayHost: true,
                    installedConfigRoot: xdgConfig);
            }

            default:
            {
                string localAppData = !string.IsNullOrWhiteSpace(_localAppDataOverride)
                    ? _localAppDataOverride
                    : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } lad
                        ? lad
                        : Path.Combine(GetHomeDirectory(), "AppData", "Local");

                return PathResolutionRules.ResolveDesktopLayout(
                    _appDir,
                    installedBaseRoot: localAppData,
                    supportsLocalGatewayHost: true);
            }
        }
    }

    public string? FindServiceExecutable(string? explicitOverride = null)
    {
        if (!SupportsLocalGatewayHost)
        {
            return null;
        }

        string exeName = _osKind == DesktopOsKind.Windows ? "ais2api.exe" : "ais2api";
        return PathResolutionRules.FindServiceExecutable(_appDir, explicitOverride, exeName);
    }

    public string? FindBundledNoticesDirectory() =>
        PathResolutionRules.FindBundledNoticesDirectory(_appDir);

    public static DesktopOsKind DetectCurrentOs()
    {
        if (OperatingSystem.IsMacOS()) return DesktopOsKind.MacOs;
        if (OperatingSystem.IsLinux()) return DesktopOsKind.Linux;
        return DesktopOsKind.Windows;
    }

    private string GetHomeDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_homeDirOverride))
        {
            return Path.GetFullPath(_homeDirOverride);
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            return profile;
        }

        return Environment.GetEnvironmentVariable("HOME") ?? Path.GetTempPath();
    }

    private static string ResolveCurrentExeDir()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            string? dir = Path.GetDirectoryName(processPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                return Path.GetFullPath(dir);
            }
        }

        return Path.GetFullPath(AppContext.BaseDirectory);
    }
}
