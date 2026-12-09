// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Ais2Api.Client.Core.Abstractions;

namespace Ais2Api.Client.Desktop.Platform.Vault;

/// <summary>
/// macOS native Keychain credential vault using NativeAOT-compatible P/Invoke into
/// <c>Security.framework</c> (<c>SecItemCopyMatching</c>, <c>SecItemAdd</c>, <c>SecItemUpdate</c>,
/// <c>SecItemDelete</c>) and <c>CoreFoundation.framework</c>, with automatic fallback to
/// <see cref="AesFileCredentialVault"/> (<c>chmod 0600</c>) when headless or locked.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed partial class MacOsKeychainVault : ICredentialVault
{
    private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundationFramework = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string ServiceName = "io.ais2api.client";
    private const int ErrSecSuccess = 0;
    private const int ErrSecItemNotFound = -25300;
    private const int ErrSecDuplicateItem = -25299;
    private const uint KcfStringEncodingUtf8 = 0x08000100;

    private readonly AesFileCredentialVault _fallback;
    private readonly ConcurrentDictionary<string, string> _sessionSecrets = new(StringComparer.Ordinal);
    private readonly Func<string, string, bool> _primarySave;
    private readonly Func<string, (bool Found, string? Secret)> _primaryLoad;
    private readonly Action<string> _primaryDelete;
    private readonly Action _primaryClearAll;

    public MacOsKeychainVault(string clientStateDir)
        : this(
            clientStateDir,
            primarySave: static (k, s) => OperatingSystem.IsMacOS() && TrySaveKeychainItem(k, s),
            primaryLoad: static k => OperatingSystem.IsMacOS() && TryLoadKeychainItem(k, out string? s) ? (true, s) : (false, null),
            primaryDelete: static k =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    TryDeleteKeychainItem(k);
                }
            },
            primaryClearAll: static () =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    TryDeleteAllKeychainItems();
                }
            })
    {
    }

    internal MacOsKeychainVault(
        string clientStateDir,
        Func<string, string, bool> primarySave,
        Func<string, (bool Found, string? Secret)> primaryLoad,
        Action<string> primaryDelete,
        Action primaryClearAll)
    {
        _fallback = new AesFileCredentialVault(clientStateDir);
        _primarySave = primarySave;
        _primaryLoad = primaryLoad;
        _primaryDelete = primaryDelete;
        _primaryClearAll = primaryClearAll;
    }

    public bool IsPersistentStorageAvailable => true;

    public async ValueTask SaveSecretAsync(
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
            return;
        }

        _sessionSecrets.TryRemove(key, out _);
        if (_primarySave(key, secret))
        {
            try
            {
                await _fallback.DeleteSecretAsync(key, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Primary Keychain save succeeded; ignore stale fallback cleanup failures.
            }

            return;
        }

        await _fallback.SaveSecretAsync(key, secret, sessionOnly: false, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<string?> LoadSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();

        if (_sessionSecrets.TryGetValue(key, out string? sessionSecret))
        {
            return sessionSecret;
        }

        (bool found, string? secret) = _primaryLoad(key);
        if (found)
        {
            return secret;
        }

        return await _fallback.LoadSecretAsync(key, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();

        _sessionSecrets.TryRemove(key, out _);
        _primaryDelete(key);

        await _fallback.DeleteSecretAsync(key, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _sessionSecrets.Clear();
        _primaryClearAll();

        await _fallback.ClearAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool TrySaveKeychainItem(string account, string secret)
    {
        IntPtr secLib = IntPtr.Zero;
        IntPtr cfLib = IntPtr.Zero;
        IntPtr query = IntPtr.Zero;
        IntPtr attrs = IntPtr.Zero;
        IntPtr cfService = IntPtr.Zero;
        IntPtr cfAccount = IntPtr.Zero;
        IntPtr cfData = IntPtr.Zero;

        byte[]? secretBytes = null;
        try
        {
            if (!TryLoadKeychainSymbols(out secLib, out cfLib, out KeychainSymbols sym))
            {
                return false;
            }

            cfService = CreateCfString(ServiceName);
            cfAccount = CreateCfString(account);
            secretBytes = Encoding.UTF8.GetBytes(secret);
            cfData = CreateCfData(secretBytes);

            query = CreateCfDictionary(
                [sym.KSecClass, sym.KSecAttrService, sym.KSecAttrAccount, sym.KSecValueData],
                [sym.KSecClassGenericPassword, cfService, cfAccount, cfData]);

            int status = SecItemAdd(query, IntPtr.Zero);
            if (status == ErrSecSuccess)
            {
                return true;
            }

            if (status == ErrSecDuplicateItem)
            {
                CFRelease(query);
                query = IntPtr.Zero;
                query = CreateCfDictionary(
                    [sym.KSecClass, sym.KSecAttrService, sym.KSecAttrAccount],
                    [sym.KSecClassGenericPassword, cfService, cfAccount]);
                attrs = CreateCfDictionary([sym.KSecValueData], [cfData]);
                return SecItemUpdate(query, attrs) == ErrSecSuccess;
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (secretBytes is not null)
            {
                CryptographicOperations.ZeroMemory(secretBytes);
            }

            ReleaseIfNonZero(attrs);
            ReleaseIfNonZero(query);
            ReleaseIfNonZero(cfData);
            ReleaseIfNonZero(cfAccount);
            ReleaseIfNonZero(cfService);
            if (secLib != IntPtr.Zero) NativeLibrary.Free(secLib);
            if (cfLib != IntPtr.Zero) NativeLibrary.Free(cfLib);
        }
    }

    private static bool TryLoadKeychainItem(string account, out string? secret)
    {
        secret = null;
        IntPtr secLib = IntPtr.Zero;
        IntPtr cfLib = IntPtr.Zero;
        IntPtr query = IntPtr.Zero;
        IntPtr cfService = IntPtr.Zero;
        IntPtr cfAccount = IntPtr.Zero;
        IntPtr resultData = IntPtr.Zero;

        try
        {
            if (!TryLoadKeychainSymbols(out secLib, out cfLib, out KeychainSymbols sym))
            {
                return false;
            }

            cfService = CreateCfString(ServiceName);
            cfAccount = CreateCfString(account);
            query = CreateCfDictionary(
                [sym.KSecClass, sym.KSecAttrService, sym.KSecAttrAccount, sym.KSecReturnData, sym.KSecMatchLimit],
                [sym.KSecClassGenericPassword, cfService, cfAccount, sym.KCfBooleanTrue, sym.KSecMatchLimitOne]);

            int status = SecItemCopyMatching(query, out resultData);
            if (status != ErrSecSuccess || resultData == IntPtr.Zero)
            {
                return false;
            }

            nint length = CFDataGetLength(resultData);
            IntPtr ptr = CFDataGetBytePtr(resultData);
            if (length <= 0 || ptr == IntPtr.Zero)
            {
                secret = string.Empty;
                return true;
            }

            byte[] bytes = new byte[length];
            try
            {
                Marshal.Copy(ptr, bytes, 0, (int)length);
                secret = Encoding.UTF8.GetString(bytes);
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseIfNonZero(resultData);
            ReleaseIfNonZero(query);
            ReleaseIfNonZero(cfAccount);
            ReleaseIfNonZero(cfService);
            if (secLib != IntPtr.Zero) NativeLibrary.Free(secLib);
            if (cfLib != IntPtr.Zero) NativeLibrary.Free(cfLib);
        }
    }

    private static void TryDeleteKeychainItem(string account)
    {
        IntPtr secLib = IntPtr.Zero;
        IntPtr cfLib = IntPtr.Zero;
        IntPtr query = IntPtr.Zero;
        IntPtr cfService = IntPtr.Zero;
        IntPtr cfAccount = IntPtr.Zero;

        try
        {
            if (!TryLoadKeychainSymbols(out secLib, out cfLib, out KeychainSymbols sym))
            {
                return;
            }

            cfService = CreateCfString(ServiceName);
            cfAccount = CreateCfString(account);
            query = CreateCfDictionary(
                [sym.KSecClass, sym.KSecAttrService, sym.KSecAttrAccount],
                [sym.KSecClassGenericPassword, cfService, cfAccount]);

            int status = SecItemDelete(query);
            _ = status == ErrSecSuccess || status == ErrSecItemNotFound;
        }
        catch
        {
            // Ignore keychain delete errors in headless environments.
        }
        finally
        {
            ReleaseIfNonZero(query);
            ReleaseIfNonZero(cfAccount);
            ReleaseIfNonZero(cfService);
            if (secLib != IntPtr.Zero) NativeLibrary.Free(secLib);
            if (cfLib != IntPtr.Zero) NativeLibrary.Free(cfLib);
        }
    }

    private static void TryDeleteAllKeychainItems()
    {
        IntPtr secLib = IntPtr.Zero;
        IntPtr cfLib = IntPtr.Zero;
        IntPtr query = IntPtr.Zero;
        IntPtr cfService = IntPtr.Zero;

        try
        {
            if (!TryLoadKeychainSymbols(out secLib, out cfLib, out KeychainSymbols sym))
            {
                return;
            }

            cfService = CreateCfString(ServiceName);
            query = CreateCfDictionary(
                [sym.KSecClass, sym.KSecAttrService],
                [sym.KSecClassGenericPassword, cfService]);

            int status = SecItemDelete(query);
            _ = status == ErrSecSuccess || status == ErrSecItemNotFound;
        }
        catch
        {
            // Ignore keychain delete errors in headless environments.
        }
        finally
        {
            ReleaseIfNonZero(query);
            ReleaseIfNonZero(cfService);
            if (secLib != IntPtr.Zero) NativeLibrary.Free(secLib);
            if (cfLib != IntPtr.Zero) NativeLibrary.Free(cfLib);
        }
    }

    private readonly record struct KeychainSymbols(
        IntPtr KSecClass,
        IntPtr KSecClassGenericPassword,
        IntPtr KSecAttrService,
        IntPtr KSecAttrAccount,
        IntPtr KSecValueData,
        IntPtr KSecReturnData,
        IntPtr KSecMatchLimit,
        IntPtr KSecMatchLimitOne,
        IntPtr KCfBooleanTrue);

    private static bool TryLoadKeychainSymbols(out IntPtr secLib, out IntPtr cfLib, out KeychainSymbols symbols)
    {
        secLib = IntPtr.Zero;
        cfLib = IntPtr.Zero;
        symbols = default;

        if (!NativeLibrary.TryLoad(SecurityFramework, out secLib) ||
            !NativeLibrary.TryLoad(CoreFoundationFramework, out cfLib))
        {
            return false;
        }

        IntPtr ReadPtr(IntPtr lib, string name) =>
            NativeLibrary.TryGetExport(lib, name, out IntPtr sym) ? Marshal.ReadIntPtr(sym) : IntPtr.Zero;

        symbols = new KeychainSymbols(
            ReadPtr(secLib, "kSecClass"),
            ReadPtr(secLib, "kSecClassGenericPassword"),
            ReadPtr(secLib, "kSecAttrService"),
            ReadPtr(secLib, "kSecAttrAccount"),
            ReadPtr(secLib, "kSecValueData"),
            ReadPtr(secLib, "kSecReturnData"),
            ReadPtr(secLib, "kSecMatchLimit"),
            ReadPtr(secLib, "kSecMatchLimitOne"),
            ReadPtr(cfLib, "kCFBooleanTrue"));

        return symbols.KSecClass != IntPtr.Zero &&
               symbols.KSecClassGenericPassword != IntPtr.Zero &&
               symbols.KSecAttrService != IntPtr.Zero &&
               symbols.KSecAttrAccount != IntPtr.Zero &&
               symbols.KSecValueData != IntPtr.Zero &&
               symbols.KSecReturnData != IntPtr.Zero &&
               symbols.KSecMatchLimit != IntPtr.Zero &&
               symbols.KSecMatchLimitOne != IntPtr.Zero &&
               symbols.KCfBooleanTrue != IntPtr.Zero;
    }

    private static IntPtr CreateCfString(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        unsafe
        {
            fixed (byte* ptr = utf8)
            {
                return CFStringCreateWithBytes(IntPtr.Zero, (IntPtr)ptr, utf8.Length, KcfStringEncodingUtf8, isExternalRepresentation: 0);
            }
        }
    }

    private static IntPtr CreateCfData(byte[] bytes)
    {
        unsafe
        {
            fixed (byte* ptr = bytes)
            {
                return CFDataCreate(IntPtr.Zero, (IntPtr)ptr, bytes.Length);
            }
        }
    }

    private static IntPtr CreateCfDictionary(IntPtr[] keys, IntPtr[] values)
    {
        unsafe
        {
            fixed (IntPtr* pKeys = keys)
            fixed (IntPtr* pValues = values)
            {
                return CFDictionaryCreate(IntPtr.Zero, (IntPtr)pKeys, (IntPtr)pValues, keys.Length, IntPtr.Zero, IntPtr.Zero);
            }
        }
    }

    private static void ReleaseIfNonZero(IntPtr cfRef)
    {
        if (cfRef != IntPtr.Zero)
        {
            CFRelease(cfRef);
        }
    }

    [LibraryImport(SecurityFramework)]
    private static partial int SecItemCopyMatching(IntPtr query, out IntPtr result);

    [LibraryImport(SecurityFramework)]
    private static partial int SecItemAdd(IntPtr attributes, IntPtr result);

    [LibraryImport(SecurityFramework)]
    private static partial int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

    [LibraryImport(SecurityFramework)]
    private static partial int SecItemDelete(IntPtr query);

    [LibraryImport(CoreFoundationFramework)]
    private static partial IntPtr CFStringCreateWithBytes(
        IntPtr allocator,
        IntPtr bytes,
        nint numBytes,
        uint encoding,
        byte isExternalRepresentation);

    [LibraryImport(CoreFoundationFramework)]
    private static partial IntPtr CFDataCreate(IntPtr allocator, IntPtr bytes, nint length);

    [LibraryImport(CoreFoundationFramework)]
    private static partial nint CFDataGetLength(IntPtr theData);

    [LibraryImport(CoreFoundationFramework)]
    private static partial IntPtr CFDataGetBytePtr(IntPtr theData);

    [LibraryImport(CoreFoundationFramework)]
    private static partial IntPtr CFDictionaryCreate(
        IntPtr allocator,
        IntPtr keys,
        IntPtr values,
        nint numValues,
        IntPtr keyCallBacks,
        IntPtr valueCallBacks);

    [LibraryImport(CoreFoundationFramework)]
    private static partial void CFRelease(IntPtr cf);
}
