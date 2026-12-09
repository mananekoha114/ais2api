// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Ais2Api.Client.Android.Serialization;
using Ais2Api.Client.Core.Abstractions;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace Ais2Api.Client.Android.Platform;

/// <summary>
/// Hardware-backed <c>AndroidKeyStore</c> AES-256-GCM credential vault storing encrypted
/// remote gateway secrets in <c>&lt;ClientStateDir&gt;/vault.keystore.json</c> (mode <c>0600</c>),
/// with a separate in-memory channel for <c>sessionOnly</c> credentials.
/// </summary>
public sealed class AndroidKeystoreCredentialVault : ICredentialVault
{
    private const string KeyStoreProvider = "AndroidKeyStore";
    private const string KeyAlias = "io.github.mananekoha114.ais2api.vault.v1";
    private const string CipherTransformation = "AES/GCM/NoPadding";
    private const int GcmTagLengthBits = 128;

    private readonly string _vaultFilePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, string> _sessionSecrets = new(StringComparer.Ordinal);

    public AndroidKeystoreCredentialVault(string clientStateDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientStateDir);
        _vaultFilePath = Path.Combine(clientStateDir, "vault.keystore.json");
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

        if (sessionOnly)
        {
            _sessionSecrets[key] = secret;
            await DeletePersistentEntryAsync(key, cancellationToken).ConfigureAwait(false);
            return;
        }

        _sessionSecrets.TryRemove(key, out _);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AndroidKeystoreVaultDocument doc = LoadDocumentLocked(throwOnError: true);
            doc.Entries[key] = EncryptSecret(secret);
            SaveDocumentLocked(doc);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<string?> LoadSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (_sessionSecrets.TryGetValue(key, out string? sessionSecret))
        {
            return sessionSecret;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AndroidKeystoreVaultDocument doc = LoadDocumentLocked(throwOnError: false);
            if (!doc.Entries.TryGetValue(key, out AndroidKeystoreVaultEntry? entry))
            {
                return null;
            }

            return DecryptSecret(entry);
        }
        catch
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _sessionSecrets.TryRemove(key, out _);
        await DeletePersistentEntryAsync(key, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        _sessionSecrets.Clear();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(_vaultFilePath))
            {
                File.Delete(_vaultFilePath);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask DeletePersistentEntryAsync(string key, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_vaultFilePath))
            {
                return;
            }

            AndroidKeystoreVaultDocument doc = LoadDocumentLocked(throwOnError: true);
            if (doc.Entries.Remove(key))
            {
                SaveDocumentLocked(doc);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private AndroidKeystoreVaultDocument LoadDocumentLocked(bool throwOnError)
    {
        if (!File.Exists(_vaultFilePath))
        {
            return new AndroidKeystoreVaultDocument();
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(_vaultFilePath);
            AndroidKeystoreVaultDocument? doc = JsonSerializer.Deserialize(
                bytes,
                AndroidJsonContext.Default.AndroidKeystoreVaultDocument);
            if (doc is null)
            {
                if (throwOnError)
                {
                    throw new InvalidDataException("Android Keystore credential vault payload deserialized to null.");
                }

                return new AndroidKeystoreVaultDocument();
            }

            return doc;
        }
        catch
        {
            if (throwOnError)
            {
                throw;
            }

            return new AndroidKeystoreVaultDocument();
        }
    }

    private void SaveDocumentLocked(AndroidKeystoreVaultDocument document)
    {
        string? parentDir = Path.GetDirectoryName(_vaultFilePath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(document, AndroidJsonContext.Default.AndroidKeystoreVaultDocument);
        string tempPath = $"{_vaultFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            }))
            {
                fs.Write(json);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, _vaultFilePath, overwrite: true);
            File.SetUnixFileMode(_vaultFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private static AndroidKeystoreVaultEntry EncryptSecret(string plaintext)
    {
        ISecretKey key = GetOrCreateMasterKey();
        Cipher cipher = Cipher.GetInstance(CipherTransformation)
            ?? throw new InvalidOperationException("Failed to initialize AES/GCM cipher.");
        cipher.Init(CipherMode.EncryptMode, key);

        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            byte[] ciphertext = cipher.DoFinal(plainBytes)
                ?? throw new InvalidOperationException("AES/GCM encryption produced null output.");
            byte[] iv = cipher.GetIV()
                ?? throw new InvalidOperationException("AES/GCM encryption produced null IV.");

            return new AndroidKeystoreVaultEntry
            {
                IvBase64 = Convert.ToBase64String(iv),
                CiphertextBase64 = Convert.ToBase64String(ciphertext),
            };
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    private static string DecryptSecret(AndroidKeystoreVaultEntry entry)
    {
        ISecretKey key = GetOrCreateMasterKey();
        byte[] iv = Convert.FromBase64String(entry.IvBase64);
        byte[] ciphertext = Convert.FromBase64String(entry.CiphertextBase64);

        Cipher cipher = Cipher.GetInstance(CipherTransformation)
            ?? throw new InvalidOperationException("Failed to initialize AES/GCM cipher.");
        using var gcmSpec = new GCMParameterSpec(GcmTagLengthBits, iv);
        cipher.Init(CipherMode.DecryptMode, key, gcmSpec);

        byte[] plainBytes = cipher.DoFinal(ciphertext)
            ?? throw new InvalidOperationException("AES/GCM decryption produced null output.");
        try
        {
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    private static ISecretKey GetOrCreateMasterKey()
    {
        KeyStore keyStore = KeyStore.GetInstance(KeyStoreProvider)
            ?? throw new InvalidOperationException("AndroidKeyStore provider is unavailable.");
        keyStore.Load(null, null);

        if (keyStore.ContainsAlias(KeyAlias))
        {
            if (keyStore.GetKey(KeyAlias, null) is ISecretKey existing)
            {
                return existing;
            }
        }

        KeyGenerator generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, KeyStoreProvider)
            ?? throw new InvalidOperationException("Failed to create AndroidKeyStore AES KeyGenerator.");

        using KeyGenParameterSpec spec = new KeyGenParameterSpec.Builder(
                KeyAlias,
                KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
            .SetKeySize(256)
            .SetRandomizedEncryptionRequired(true)
            .Build();

        generator.Init(spec);
        return generator.GenerateKey()
            ?? throw new InvalidOperationException("AndroidKeyStore failed to generate AES-256 master key.");
    }
}
