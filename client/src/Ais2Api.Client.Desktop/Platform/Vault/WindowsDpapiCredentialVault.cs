// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Desktop.Serialization;

namespace Ais2Api.Client.Desktop.Platform.Vault;

/// <summary>
/// Windows DPAPI user-scoped credential vault using NativeAOT-compatible P/Invoke into
/// <c>crypt32.dll</c> (<c>CryptProtectData</c> / <c>CryptUnprotectData</c> with
/// <c>CRYPTPROTECT_UI_FORBIDDEN</c>), storing <c>&lt;client_dir&gt;/credentials.dpapi</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsDpapiCredentialVault : ICredentialVault
{
    private const uint CryptProtectUiForbidden = 0x01;

    private readonly string _stateDir;
    private readonly string _dpapiFile;
    private readonly ConcurrentDictionary<string, string> _sessionSecrets = new(StringComparer.Ordinal);
    private readonly Lock _fileLock = new();

    public WindowsDpapiCredentialVault(string clientStateDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientStateDir);
        _stateDir = Path.GetFullPath(clientStateDir);
        _dpapiFile = Path.Combine(_stateDir, "credentials.dpapi");
    }

    public string DpapiFilePath => _dpapiFile;
    public bool IsPersistentStorageAvailable => OperatingSystem.IsWindows();

    public ValueTask SaveSecretAsync(
        string key,
        string secret,
        bool sessionOnly = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(secret);
        cancellationToken.ThrowIfCancellationRequested();

        if (sessionOnly)
        {
            _sessionSecrets[key] = secret;
            return ValueTask.CompletedTask;
        }

        _sessionSecrets.TryRemove(key, out _);
        lock (_fileLock)
        {
            Dictionary<string, string> map = LoadMapLocked(throwOnError: true);
            map[key] = secret;
            SaveMapLocked(map);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<string?> LoadSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();

        if (_sessionSecrets.TryGetValue(key, out string? sessionSecret))
        {
            return ValueTask.FromResult<string?>(sessionSecret);
        }

        lock (_fileLock)
        {
            Dictionary<string, string> map = LoadMapLocked(throwOnError: false);
            map.TryGetValue(key, out string? persisted);
            return ValueTask.FromResult(persisted);
        }
    }

    public ValueTask DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();

        _sessionSecrets.TryRemove(key, out _);
        lock (_fileLock)
        {
            Dictionary<string, string> map = LoadMapLocked(throwOnError: true);
            if (map.Remove(key))
            {
                SaveMapLocked(map);
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _sessionSecrets.Clear();
        lock (_fileLock)
        {
            if (File.Exists(_dpapiFile))
            {
                File.Delete(_dpapiFile);
            }
        }

        return ValueTask.CompletedTask;
    }

    public static byte[] ProtectBytes(ReadOnlySpan<byte> plaintext)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI is only available on Windows.");
        }

        unsafe
        {
            fixed (byte* pPlain = plaintext)
            {
                var input = new DataBlob
                {
                    CbData = (uint)plaintext.Length,
                    PbData = (IntPtr)pPlain,
                };
                if (!CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out DataBlob output))
                {
                    throw new CryptographicException(
                        $"CryptProtectData failed with Win32 error {Marshal.GetLastPInvokeError()}.");
                }

                try
                {
                    byte[] result = new byte[output.CbData];
                    if (output.CbData > 0)
                    {
                        Marshal.Copy(output.PbData, result, 0, (int)output.CbData);
                    }

                    return result;
                }
                finally
                {
                    if (output.PbData != IntPtr.Zero)
                    {
                        if (output.CbData > 0)
                        {
                            CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.PbData, (int)output.CbData));
                        }

                        LocalFree(output.PbData);
                    }
                }
            }
        }
    }

    public static byte[] UnprotectBytes(ReadOnlySpan<byte> protectedBytes)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI is only available on Windows.");
        }

        unsafe
        {
            fixed (byte* pProtected = protectedBytes)
            {
                var input = new DataBlob
                {
                    CbData = (uint)protectedBytes.Length,
                    PbData = (IntPtr)pProtected,
                };
                if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out DataBlob output))
                {
                    throw new CryptographicException(
                        $"CryptUnprotectData failed with Win32 error {Marshal.GetLastPInvokeError()}.");
                }

                try
                {
                    byte[] result = new byte[output.CbData];
                    if (output.CbData > 0)
                    {
                        Marshal.Copy(output.PbData, result, 0, (int)output.CbData);
                    }

                    return result;
                }
                finally
                {
                    if (output.PbData != IntPtr.Zero)
                    {
                        if (output.CbData > 0)
                        {
                            CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.PbData, (int)output.CbData));
                        }

                        LocalFree(output.PbData);
                    }
                }
            }
        }
    }

    private Dictionary<string, string> LoadMapLocked(bool throwOnError)
    {
        if (!File.Exists(_dpapiFile))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            byte[] encrypted = File.ReadAllBytes(_dpapiFile);
            byte[] plaintext = UnprotectBytes(encrypted);
            try
            {
                Dictionary<string, string>? decoded = JsonSerializer.Deserialize(
                    plaintext,
                    DesktopJsonContext.Default.DictionaryStringString);
                if (decoded is null)
                {
                    if (throwOnError)
                    {
                        throw new InvalidDataException("DPAPI credential vault payload deserialized to null.");
                    }

                    return new Dictionary<string, string>(StringComparer.Ordinal);
                }

                return new Dictionary<string, string>(decoded, StringComparer.Ordinal);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
        catch
        {
            if (throwOnError)
            {
                throw;
            }

            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private void SaveMapLocked(Dictionary<string, string> map)
    {
        Directory.CreateDirectory(_stateDir);
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(map, DesktopJsonContext.Default.DictionaryStringString);
        try
        {
            byte[] encrypted = ProtectBytes(plaintext);
            AesFileCredentialVault.WritePrivateAtomicFile(_dpapiFile, encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint CbData;
        public IntPtr PbData;
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr LocalFree(IntPtr hMem);
}
