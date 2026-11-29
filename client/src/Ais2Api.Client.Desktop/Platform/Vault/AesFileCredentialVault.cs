// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Desktop.Serialization;

namespace Ais2Api.Client.Desktop.Platform.Vault;

/// <summary>
/// Cross-platform <c>chmod 0600</c> random-keyfile + AES-256-GCM local credential vault
/// (<c>&lt;client_dir&gt;/vault.enc</c>) used as Linux headless fallback and macOS locked-keychain fallback.
/// </summary>
public sealed class AesFileCredentialVault : ICredentialVault
{
    private static readonly byte[] FileMagic = "AIS2KV\x01\x00"u8.ToArray(); // 8 bytes
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;

    private readonly string _stateDir;
    private readonly string _vaultFile;
    private readonly string _keyFile;
    private readonly ConcurrentDictionary<string, string> _sessionSecrets = new(StringComparer.Ordinal);
    private readonly Lock _fileLock = new();

    public AesFileCredentialVault(string clientStateDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientStateDir);
        _stateDir = Path.GetFullPath(clientStateDir);
        _vaultFile = Path.Combine(_stateDir, "vault.enc");
        _keyFile = Path.Combine(_stateDir, "vault.key");
    }

    public string VaultFilePath => _vaultFile;
    public string KeyFilePath => _keyFile;
    public bool IsPersistentStorageAvailable => true;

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
            Dictionary<string, string> map = LoadPersistedMapLocked();
            map[key] = secret;
            SavePersistedMapLocked(map);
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
            Dictionary<string, string> map = LoadPersistedMapLocked();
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
            Dictionary<string, string> map = LoadPersistedMapLocked();
            if (map.Remove(key))
            {
                SavePersistedMapLocked(map);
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
            if (File.Exists(_vaultFile))
            {
                File.Delete(_vaultFile);
            }
        }

        return ValueTask.CompletedTask;
    }

    private Dictionary<string, string> LoadPersistedMapLocked()
    {
        if (!File.Exists(_vaultFile) || !File.Exists(_keyFile))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        byte[] key = File.ReadAllBytes(_keyFile);
        if (key.Length != KeySize)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            byte[] blob = File.ReadAllBytes(_vaultFile);
            int headerLen = FileMagic.Length + NonceSize + TagSize;
            if (blob.Length < headerLen || !blob.AsSpan(0, FileMagic.Length).SequenceEqual(FileMagic))
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            ReadOnlySpan<byte> nonce = blob.AsSpan(FileMagic.Length, NonceSize);
            ReadOnlySpan<byte> tag = blob.AsSpan(FileMagic.Length + NonceSize, TagSize);
            ReadOnlySpan<byte> cipher = blob.AsSpan(headerLen);
            byte[] plaintext = new byte[cipher.Length];

            try
            {
                using var aes = new AesGcm(key, TagSize);
                aes.Decrypt(nonce, cipher, tag, plaintext, blob.AsSpan(0, FileMagic.Length + NonceSize));
                return JsonSerializer.Deserialize(plaintext, DesktopJsonContext.Default.DictionaryStringString)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
            catch
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private void SavePersistedMapLocked(Dictionary<string, string> map)
    {
        Directory.CreateDirectory(_stateDir);
        byte[] key = GetOrCreateKeyLocked();
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(map, DesktopJsonContext.Default.DictionaryStringString);
        try
        {
            int headerLen = FileMagic.Length + NonceSize + TagSize;
            byte[] output = new byte[headerLen + plaintext.Length];
            FileMagic.CopyTo(output, 0);
            Span<byte> nonce = output.AsSpan(FileMagic.Length, NonceSize);
            RandomNumberGenerator.Fill(nonce);
            Span<byte> tag = output.AsSpan(FileMagic.Length + NonceSize, TagSize);
            Span<byte> cipher = output.AsSpan(headerLen, plaintext.Length);

            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, cipher, tag, output.AsSpan(0, FileMagic.Length + NonceSize));
            WritePrivateAtomicFile(_vaultFile, output);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private byte[] GetOrCreateKeyLocked()
    {
        if (File.Exists(_keyFile))
        {
            byte[] existing = File.ReadAllBytes(_keyFile);
            if (existing.Length == KeySize)
            {
                return existing;
            }
        }

        byte[] generated = new byte[KeySize];
        RandomNumberGenerator.Fill(generated);
        WritePrivateAtomicFile(_keyFile, generated);
        return generated;
    }

    internal static void WritePrivateAtomicFile(string path, byte[] data)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                using var fs = new FileStream(tempPath, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                });
                fs.Write(data);
                fs.Flush(flushToDisk: true);
            }
            else
            {
                File.WriteAllBytes(tempPath, data);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }
}
