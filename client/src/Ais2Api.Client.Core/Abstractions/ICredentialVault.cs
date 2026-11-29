// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Ais2Api.Client.Core.Abstractions;

/// <summary>
/// Platform-native encrypted credential storage contract (DPAPI / Secret Service / Keychain / KeyStore)
/// with optional session-only in-memory mode.
/// </summary>
public interface ICredentialVault
{
    bool IsPersistentStorageAvailable { get; }

    ValueTask SaveSecretAsync(
        string key,
        string secret,
        bool sessionOnly = false,
        CancellationToken cancellationToken = default);

    ValueTask<string?> LoadSecretAsync(string key, CancellationToken cancellationToken = default);
    ValueTask DeleteSecretAsync(string key, CancellationToken cancellationToken = default);
    ValueTask ClearAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Session-only in-memory credential vault used when persistence is disabled or in unit tests.
/// </summary>
public sealed class InMemoryCredentialVault : ICredentialVault
{
    private readonly ConcurrentDictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public bool IsPersistentStorageAvailable => false;

    public ValueTask SaveSecretAsync(
        string key,
        string secret,
        bool sessionOnly = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(secret);
        _secrets[key] = secret;
        return ValueTask.CompletedTask;
    }

    public ValueTask<string?> LoadSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _secrets.TryGetValue(key, out string? secret);
        return ValueTask.FromResult(secret);
    }

    public ValueTask DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _secrets.TryRemove(key, out _);
        return ValueTask.CompletedTask;
    }

    public ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        _secrets.Clear();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// CSPRNG key generators for admin keys, API keys, and ephemeral vault transfer passphrases.
/// </summary>
public static class SecretKeyGenerator
{
    /// <summary>
    /// Generates a strong <c>adm-&lt;64 lowercase hex&gt;</c> (68-char) management key.
    /// </summary>
    public static string GenerateAdminKey() => $"adm-{GenerateRandomHex(32)}";

    /// <summary>
    /// Generates a strong <c>sk-ais-&lt;48 lowercase hex&gt;</c> API key.
    /// </summary>
    public static string GenerateApiKey() => $"sk-ais-{GenerateRandomHex(24)}";

    /// <summary>
    /// Generates <paramref name="byteCount"/> cryptographically random bytes as lowercase hex.
    /// </summary>
    public static string GenerateRandomHex(int byteCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(byteCount, 0);
        byte[] bytes = new byte[byteCount];
        try
        {
            RandomNumberGenerator.Fill(bytes);
            return Convert.ToHexStringLower(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
