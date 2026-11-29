// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;

namespace Ais2Api.Acp.Transports;

/// <summary>
/// Resolves local ACP v2 IPC endpoints from <c>acp.endpoint.json</c> with deterministic
/// platform-native fallbacks matching <c>src/control.cpp</c> and <c>src/acp_server.cpp</c>.
/// </summary>
public static partial class AcpEndpointResolver
{
    /// <summary>
    /// Attempts to read and parse <c>&lt;dataDir&gt;/acp.endpoint.json</c>.
    /// Returns <see langword="null"/> if the file does not exist or is invalid.
    /// </summary>
    public static AcpEndpointDiscovery? TryReadEndpointDiscovery(string dataDir)
    {
        if (string.IsNullOrWhiteSpace(dataDir))
        {
            return null;
        }

        string path = Path.Combine(dataDir, AcpProtocolConstants.EndpointFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            byte[] jsonBytes = File.ReadAllBytes(path);
            AcpEndpointDiscovery? discovery = JsonSerializer.Deserialize(
                jsonBytes,
                AcpJsonContext.Default.AcpEndpointDiscovery);
            if (discovery is null ||
                discovery.Version != AcpProtocolConstants.Version ||
                string.IsNullOrWhiteSpace(discovery.Endpoint))
            {
                return null;
            }

            return discovery;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves the Windows Named Pipe full path (<c>\\.\pipe\ais2api-acp-&lt;SID&gt;-&lt;sha256&gt;</c>),
    /// preferring <c>&lt;dataDir&gt;/acp.endpoint.json</c> when present.
    /// </summary>
    public static string ResolveWindowsPipeEndpoint(string dataDir, string? sidOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);

        AcpEndpointDiscovery? discovery = TryReadEndpointDiscovery(dataDir);
        if (discovery is not null &&
            string.Equals(discovery.Transport, "pipe", StringComparison.OrdinalIgnoreCase) &&
            discovery.Endpoint.StartsWith(AcpProtocolConstants.WindowsPipePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return discovery.Endpoint;
        }

        string sid = sidOverride ?? (OperatingSystem.IsWindows()
            ? GetCurrentWindowsUserSid()
            : throw new PlatformNotSupportedException("Windows SID resolution is only supported on Windows."));

        return ComputeWindowsPipeEndpoint(dataDir, sid);
    }

    /// <summary>
    /// Computes the deterministic Windows Named Pipe path:
    /// <c>\\.\pipe\ais2api-acp-&lt;SID&gt;-&lt;sha256(utf8(lower(weakly_canonical(dataDir))))&gt;</c>.
    /// </summary>
    public static string ComputeWindowsPipeEndpoint(string dataDir, string userSid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);

        string canonical = CanonicalizeDataDirForHash(dataDir);
        string lowered = canonical.ToLowerInvariant();
        byte[] utf8 = Encoding.UTF8.GetBytes(lowered);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(utf8, hash);
        string hex = Convert.ToHexStringLower(hash);
        return $"{AcpProtocolConstants.WindowsPipePrefix}{AcpProtocolConstants.WindowsAcpPipeNamePrefix}{userSid}-{hex}";
    }

    /// <summary>
    /// Extracts the bare pipe name (without <c>\\.\pipe\</c>) required by <c>NamedPipeClientStream</c>.
    /// </summary>
    public static string ExtractWindowsPipeName(string pipeEndpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeEndpoint);
        return pipeEndpoint.StartsWith(AcpProtocolConstants.WindowsPipePrefix, StringComparison.OrdinalIgnoreCase)
            ? pipeEndpoint[AcpProtocolConstants.WindowsPipePrefix.Length..]
            : pipeEndpoint;
    }

    /// <summary>
    /// Resolves the POSIX Unix Domain Socket path, preferring <c>&lt;dataDir&gt;/acp.endpoint.json</c>
    /// and falling back to <c>&lt;dataDir&gt;/acp.sock</c>.
    /// </summary>
    public static string ResolveUnixSocketPath(string dataDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);

        AcpEndpointDiscovery? discovery = TryReadEndpointDiscovery(dataDir);
        if (discovery is not null &&
            string.Equals(discovery.Transport, "unix", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(discovery.Endpoint))
        {
            return discovery.Endpoint;
        }

        return Path.Combine(dataDir, AcpProtocolConstants.UnixSocketFileName);
    }

    /// <summary>
    /// Mirrors <c>std::filesystem::weakly_canonical</c> normalization for deterministic path hashing.
    /// </summary>
    internal static string CanonicalizeDataDirForHash(string dataDir)
    {
        string full = Path.GetFullPath(dataDir);
        try
        {
            if (Directory.Exists(full))
            {
                var info = new DirectoryInfo(full);
                FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null)
                {
                    full = Path.GetFullPath(target.FullName);
                }
            }
        }
        catch
        {
            // Keep Path.GetFullPath fallback if link target resolution is unavailable.
        }

        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) &&
            !string.Equals(full, root, StringComparison.Ordinal))
        {
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return full;
    }

    /// <summary>
    /// Retrieves the current process user SID on Windows using NativeAOT-compatible P/Invoke.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string GetCurrentWindowsUserSid()
    {
        const uint TokenQuery = 0x0008;
        const int TokenUserClass = 1;

        IntPtr currentProcess = GetCurrentProcess();
        if (!OpenProcessToken(currentProcess, TokenQuery, out IntPtr tokenHandle))
        {
            throw new InvalidOperationException(
                $"OpenProcessToken failed with Win32 error {Marshal.GetLastPInvokeError()}.");
        }

        try
        {
            GetTokenInformation(tokenHandle, TokenUserClass, IntPtr.Zero, 0, out uint requiredLength);
            if (requiredLength == 0)
            {
                throw new InvalidOperationException(
                    $"GetTokenInformation size query failed with Win32 error {Marshal.GetLastPInvokeError()}.");
            }

            IntPtr buffer = Marshal.AllocHGlobal(checked((int)requiredLength));
            try
            {
                if (!GetTokenInformation(tokenHandle, TokenUserClass, buffer, requiredLength, out _))
                {
                    throw new InvalidOperationException(
                        $"GetTokenInformation failed with Win32 error {Marshal.GetLastPInvokeError()}.");
                }

                // TOKEN_USER starts with SID_AND_ATTRIBUTES whose first field is PSID Sid.
                IntPtr pSid = Marshal.ReadIntPtr(buffer);
                if (!ConvertSidToStringSidW(pSid, out IntPtr pSidString))
                {
                    throw new InvalidOperationException(
                        $"ConvertSidToStringSidW failed with Win32 error {Marshal.GetLastPInvokeError()}.");
                }

                try
                {
                    return Marshal.PtrToStringUni(pSidString)
                        ?? throw new InvalidOperationException("ConvertSidToStringSidW returned null string.");
                }
                finally
                {
                    LocalFree(pSidString);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(tokenHandle);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr LocalFree(IntPtr hMem);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertSidToStringSidW(IntPtr sid, out IntPtr stringSid);
}
