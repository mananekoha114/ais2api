// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Workspace;

namespace Ais2Api.Client.Core.Abstractions;

/// <summary>
/// Resolved paths for configuration, gateway data, client state, and rotated service logs.
/// </summary>
public sealed record PlatformPaths
{
    public const ulong ServiceLogRotateBytes = 8UL * 1024UL * 1024UL;

    public required string AppDir { get; init; }
    public required bool IsPortable { get; init; }
    public required string ConfigFile { get; init; }
    public required string DataDir { get; init; }
    public required string ClientStateDir { get; init; }
    public required string ServiceLogFile { get; init; }
    public required string ServiceLogRotatedFile { get; init; }
    public required bool SupportsLocalGatewayHost { get; init; }
}

/// <summary>
/// Platform-specific path resolution contract for Windows, Linux, macOS (M4), and Android (M5).
/// </summary>
public interface IPlatformPaths
{
    bool SupportsLocalGatewayHost { get; }
    PlatformPaths Resolve();
    string? FindServiceExecutable(string? explicitOverride = null);
    string? FindBundledNoticesDirectory();
}

/// <summary>
/// Cross-platform pure rules for portable vs installed directory resolution,
/// gateway executable discovery order, and local wildcard bind URL normalization.
/// </summary>
public static class PathResolutionRules
{
    /// <summary>
    /// Resolves portable (<c>&lt;appDir&gt;/portable.flag</c> or <c>&lt;appDir&gt;/config.json</c>)
    /// versus installed (<c>&lt;baseDataRoot&gt;/ais2api</c>) directories.
    /// </summary>
    public static PlatformPaths ResolveDesktopLayout(
        string appDir,
        string installedBaseRoot,
        bool supportsLocalGatewayHost = true,
        string? installedConfigRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDir);
        string normalizedAppDir = Path.GetFullPath(appDir);

        bool hasPortableFlag = File.Exists(Path.Combine(normalizedAppDir, "portable.flag"));
        bool hasLocalConfig = File.Exists(Path.Combine(normalizedAppDir, "config.json"));
        bool isPortable = supportsLocalGatewayHost && (hasPortableFlag || hasLocalConfig);

        string configFile;
        string dataDir;
        string clientStateDir;

        if (isPortable)
        {
            configFile = Path.Combine(normalizedAppDir, "config.json");
            dataDir = Path.Combine(normalizedAppDir, "data");
            clientStateDir = Path.Combine(dataDir, "client");
        }
        else
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(installedBaseRoot);
            string dataRoot = Path.Combine(Path.GetFullPath(installedBaseRoot), "ais2api");
            string configRoot = !string.IsNullOrWhiteSpace(installedConfigRoot)
                ? Path.Combine(Path.GetFullPath(installedConfigRoot), "ais2api")
                : dataRoot;

            configFile = Path.Combine(configRoot, "config.json");
            dataDir = Path.Combine(dataRoot, "data");
            clientStateDir = Path.Combine(dataRoot, "client");
        }

        return new PlatformPaths
        {
            AppDir = normalizedAppDir,
            IsPortable = isPortable,
            ConfigFile = Path.GetFullPath(configFile),
            DataDir = Path.GetFullPath(dataDir),
            ClientStateDir = Path.GetFullPath(clientStateDir),
            ServiceLogFile = Path.GetFullPath(Path.Combine(dataDir, "service.log")),
            ServiceLogRotatedFile = Path.GetFullPath(Path.Combine(dataDir, "service.1.log")),
            SupportsLocalGatewayHost = supportsLocalGatewayHost,
        };
    }

    public const string AndroidNativeExecutableName = "libais2api_exec.so";

    /// <summary>
    /// Resolves the macOS remote-only client layout (<c>~/Library/Application Support/ais2api/client</c>).
    /// </summary>
    public static PlatformPaths ResolveMacOsRemoteLayout(string appDir, string appSupportDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(appSupportDir);

        string supportRoot = Path.Combine(Path.GetFullPath(appSupportDir), "ais2api");
        string clientDir = Path.Combine(supportRoot, "client");
        return new PlatformPaths
        {
            AppDir = Path.GetFullPath(appDir),
            IsPortable = false,
            ConfigFile = Path.Combine(clientDir, "config.json"),
            DataDir = clientDir,
            ClientStateDir = clientDir,
            ServiceLogFile = Path.Combine(clientDir, "service.log"),
            ServiceLogRotatedFile = Path.Combine(clientDir, "service.1.log"),
            SupportsLocalGatewayHost = false,
        };
    }

    /// <summary>
    /// Resolves the Android all-in-one APK layout:
    /// <c>AppDir = nativeLibDir</c> (read-only executable dir containing <c>libais2api_exec.so</c>),
    /// <c>ConfigFile = &lt;filesDir&gt;/config.json</c>,
    /// <c>DataDir = &lt;filesDir&gt;/data</c>,
    /// <c>ClientStateDir = &lt;filesDir&gt;/client</c>,
    /// and rotated logs under <c>&lt;filesDir&gt;/data/service(.1).log</c>.
    /// </summary>
    public static PlatformPaths ResolveAndroidLayout(string nativeLibDir, string filesDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nativeLibDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(filesDir);

        bool usePosixStyle = filesDir.StartsWith('/') || nativeLibDir.StartsWith('/');
        string normalizedNativeLibDir = NormalizeAndroidPath(nativeLibDir, usePosixStyle);
        string normalizedFilesDir = NormalizeAndroidPath(filesDir, usePosixStyle);

        string configFile = CombineAndroidPath(normalizedFilesDir, "config.json", usePosixStyle);
        string dataDir = CombineAndroidPath(normalizedFilesDir, "data", usePosixStyle);
        string clientStateDir = CombineAndroidPath(normalizedFilesDir, "client", usePosixStyle);
        string serviceLogFile = CombineAndroidPath(dataDir, "service.log", usePosixStyle);
        string serviceLogRotatedFile = CombineAndroidPath(dataDir, "service.1.log", usePosixStyle);

        return new PlatformPaths
        {
            AppDir = normalizedNativeLibDir,
            IsPortable = false,
            ConfigFile = configFile,
            DataDir = dataDir,
            ClientStateDir = clientStateDir,
            ServiceLogFile = serviceLogFile,
            ServiceLogRotatedFile = serviceLogRotatedFile,
            SupportsLocalGatewayHost = true,
        };
    }

    /// <summary>
    /// Resolves the effective gateway <c>data_dir</c> by reading <c>data_dir</c> from an existing
    /// <paramref name="configFile"/> (matching <c>src/config.cpp</c> relative-path resolution against
    /// the config file's parent directory) and falling back to <paramref name="fallbackDataDir"/>
    /// when the file is absent, unreadable, invalid JSON, or omits <c>data_dir</c>.
    /// </summary>
    public static string ResolveEffectiveDataDir(string configFile, string fallbackDataDir)
    {
        if (string.IsNullOrWhiteSpace(configFile) || !File.Exists(configFile))
        {
            return fallbackDataDir;
        }

        try
        {
            byte[] raw = File.ReadAllBytes(configFile);
            GatewayConfigDto? config = JsonSerializer.Deserialize(raw, AcpJsonContext.Default.GatewayConfigDto);
            string? configured = config?.DataDir?.Trim();
            if (string.IsNullOrEmpty(configured))
            {
                return fallbackDataDir;
            }

            if (Path.IsPathRooted(configured))
            {
                return Path.GetFullPath(configured);
            }

            string configDir = Path.GetDirectoryName(Path.GetFullPath(configFile)) ?? Directory.GetCurrentDirectory();
            return Path.GetFullPath(Path.Combine(configDir, configured));
        }
        catch
        {
            return fallbackDataDir;
        }
    }

    /// <summary>
    /// Searches for the gateway binary in strict priority order:
    /// <c>explicitOverride</c> &gt; <c>&lt;appDir&gt;/bin/&lt;exeName&gt;</c> &gt; <c>&lt;appDir&gt;/&lt;exeName&gt;</c>
    /// (also probing <c>libais2api_exec.so</c> when <paramref name="executableName"/> is omitted).
    /// </summary>
    public static string? FindServiceExecutable(
        string appDir,
        string? explicitOverride = null,
        string? executableName = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitOverride) && File.Exists(explicitOverride))
        {
            return Path.GetFullPath(explicitOverride);
        }

        if (string.IsNullOrWhiteSpace(appDir))
        {
            return null;
        }

        string exe = !string.IsNullOrWhiteSpace(executableName)
            ? executableName
            : (OperatingSystem.IsAndroid()
                ? AndroidNativeExecutableName
                : (OperatingSystem.IsWindows() ? "ais2api.exe" : "ais2api"));

        string binCandidate = Path.Combine(appDir, "bin", exe);
        if (File.Exists(binCandidate))
        {
            return Path.GetFullPath(binCandidate);
        }

        string rootCandidate = Path.Combine(appDir, exe);
        if (File.Exists(rootCandidate))
        {
            return Path.GetFullPath(rootCandidate);
        }

        if (string.IsNullOrWhiteSpace(executableName) &&
            !string.Equals(exe, AndroidNativeExecutableName, StringComparison.Ordinal))
        {
            string androidCandidate = Path.Combine(appDir, AndroidNativeExecutableName);
            if (File.Exists(androidCandidate))
            {
                return Path.GetFullPath(androidCandidate);
            }
        }

        return null;
    }

    private static string NormalizeAndroidPath(string path, bool usePosixStyle)
    {
        if (usePosixStyle)
        {
            string normalized = path.Replace('\\', '/');
            while (normalized.Contains("//", StringComparison.Ordinal))
            {
                normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
            }

            return normalized.Length > 1 ? normalized.TrimEnd('/') : normalized;
        }

        return Path.GetFullPath(path);
    }

    private static string CombineAndroidPath(string baseDir, string child, bool usePosixStyle)
    {
        if (usePosixStyle)
        {
            return baseDir == "/" ? $"/{child}" : $"{baseDir}/{child}";
        }

        return Path.GetFullPath(Path.Combine(baseDir, child));
    }

    /// <summary>
    /// Locates the bundled license and source-offer notices directory in priority order:
    /// <c>&lt;appDir&gt;/share/doc/ais2api</c> &gt; <c>&lt;appDir&gt;/licenses</c>.
    /// </summary>
    public static string? FindBundledNoticesDirectory(string appDir)
    {
        if (string.IsNullOrWhiteSpace(appDir))
        {
            return null;
        }

        string shareDocCandidate = Path.Combine(appDir, "share", "doc", "ais2api");
        if (Directory.Exists(shareDocCandidate))
        {
            return Path.GetFullPath(shareDocCandidate);
        }

        string licensesCandidate = Path.Combine(appDir, "licenses");
        if (Directory.Exists(licensesCandidate))
        {
            return Path.GetFullPath(licensesCandidate);
        }

        return null;
    }

    /// <summary>
    /// Maps wildcard listen addresses (<c>""</c>, <c>"0.0.0.0"</c>, <c>"::"</c>, <c>"[::]"</c>, <c>"*"</c>)
    /// to <c>127.0.0.1</c>, wraps bare IPv6 literals in brackets, and returns <c>http://&lt;host&gt;:&lt;port&gt;</c>.
    /// </summary>
    public static string BuildLocalBaseUrl(string? bind, ushort port, string scheme = "http")
    {
        string trimmed = bind?.Trim() ?? string.Empty;
        string host;
        if (trimmed.Length == 0 ||
            trimmed is "0.0.0.0" or "::" or "[::]" or "*")
        {
            host = "127.0.0.1";
        }
        else if (trimmed.Contains(':', StringComparison.Ordinal) && !trimmed.StartsWith('['))
        {
            host = $"[{trimmed}]";
        }
        else
        {
            host = trimmed;
        }

        return $"{scheme}://{host}:{port}";
    }

    /// <summary>
    /// Derives the HTTP(S) base URL for API requests (<c>/v1</c> parent) from the active gateway profile
    /// and optional gateway config listener settings. Remote WSS profiles convert <c>ws</c>/<c>wss</c>
    /// to <c>http</c>/<c>https</c> and strip a trailing <c>/api/acp/v1</c> segment; local IPC profiles
    /// fall back to <see cref="BuildLocalBaseUrl"/>.
    /// </summary>
    public static string ResolveGatewayHttpBaseUrl(GatewayProfile? profile, string? configBind, int? configPort)
    {
        if (profile is { Kind: GatewayProfileKind.RemoteWss, RemoteEndpoint: { Length: > 0 } endpoint } &&
            Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out Uri? uri))
        {
            string? scheme = uri.Scheme.ToLowerInvariant() switch
            {
                "ws" or "http" => "http",
                "wss" or "https" => "https",
                _ => null,
            };

            if (scheme is not null)
            {
                var builder = new UriBuilder(uri)
                {
                    Scheme = scheme,
                    Query = string.Empty,
                    Fragment = string.Empty,
                };

                if ((scheme == "https" && uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort) ||
                    (scheme == "http" && uri.Scheme.Equals("ws", StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort))
                {
                    builder.Port = -1;
                }

                string path = builder.Path.TrimEnd('/');
                const string acpSuffix = "/api/acp/v1";
                if (path.EndsWith(acpSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    path = path[..^acpSuffix.Length].TrimEnd('/');
                }

                builder.Path = path;
                return builder.Uri
                    .GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)
                    .TrimEnd('/');
            }
        }

        ushort port = configPort is > 0 and <= 65535 ? (ushort)configPort.Value : (ushort)18451;
        return BuildLocalBaseUrl(configBind, port);
    }
}
