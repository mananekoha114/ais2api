// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Serialization;

namespace Ais2Api.Client.Core.Vault;

/// <summary>
/// Byte-exact implementation of the <c>.ais2vault</c> v1 encrypted account package format:
/// <list type="bullet">
///   <item><description><c>Bytes 0..7</c> (8B): ASCII <c>"AIS2VLT\x01"</c> (<c>41 49 53 32 56 4C 54 01</c>)</description></item>
///   <item><description><c>Bytes 8..11</c> (4B, uint32_le): PBKDF2 iterations (default 600,000; range 100,000..5,000,000)</description></item>
///   <item><description><c>Bytes 12..27</c> (16B): random salt</description></item>
///   <item><description><c>Bytes 28..39</c> (12B): random AES-256-GCM nonce</description></item>
///   <item><description><c>Bytes 40..55</c> (16B): AES-256-GCM authentication tag</description></item>
///   <item><description><c>Bytes 56..end</c>: ciphertext</description></item>
/// </list>
/// KDF: <c>PBKDF2-HMAC-SHA256(utf8(passphrase), salt, iterations, 32)</c>.
/// AAD: exact 40-byte prefix <c>Bytes 0..39</c> (Magic + Iterations + Salt + Nonce).
/// </summary>
public static class VaultCrypto
{
    public static ReadOnlySpan<byte> Magic => "AIS2VLT\x01"u8;

    public const int MagicSize = 8;
    public const int IterationsOffset = 8;
    public const int SaltOffset = 12;
    public const int SaltSize = 16;
    public const int NonceOffset = 28;
    public const int NonceSize = 12;
    public const int AadSize = 40; // Bytes 0..39
    public const int TagOffset = 40;
    public const int TagSize = 16;
    public const int HeaderSize = 56; // Bytes 0..55
    public const int KeySize = 32;

    public const int MinPassphraseBytes = 8;
    public const int DefaultIterations = 600_000;
    public const int MinIterations = 100_000;
    public const int MaxIterations = 5_000_000;

    /// <summary>
    /// Encrypts a <see cref="VaultDocumentDto"/> into a <c>.ais2vault</c> v1 binary payload.
    /// </summary>
    public static byte[] Encrypt(
        VaultDocumentDto document,
        string passphrase,
        int iterations = DefaultIterations)
    {
        ArgumentNullException.ThrowIfNull(document);
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(document, AcpJsonContext.Default.VaultDocumentDto);
        try
        {
            return EncryptRaw(plaintext, passphrase, iterations);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>
    /// Encrypts raw UTF-8 plaintext bytes with fresh CSPRNG salt and nonce.
    /// </summary>
    public static byte[] EncryptRaw(
        ReadOnlySpan<byte> plaintext,
        string passphrase,
        int iterations = DefaultIterations)
    {
        Span<byte> salt = stackalloc byte[SaltSize];
        Span<byte> nonce = stackalloc byte[NonceSize];
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);
        return EncryptRaw(plaintext, passphrase, iterations, salt, nonce);
    }

    /// <summary>
    /// Deterministic encryption overload accepting caller-supplied salt and nonce for cross-language test vectors.
    /// </summary>
    public static byte[] EncryptRaw(
        ReadOnlySpan<byte> plaintext,
        string passphrase,
        int iterations,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> nonce)
    {
        ValidatePassphrase(passphrase);
        ValidateIterations(iterations);
        if (salt.Length != SaltSize)
        {
            throw new ArgumentException($"Salt must be exactly {SaltSize} bytes.", nameof(salt));
        }

        if (nonce.Length != NonceSize)
        {
            throw new ArgumentException($"Nonce must be exactly {NonceSize} bytes.", nameof(nonce));
        }

        byte[] output = new byte[HeaderSize + plaintext.Length];
        Magic.CopyTo(output.AsSpan(0, MagicSize));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(IterationsOffset, 4), (uint)iterations);
        salt.CopyTo(output.AsSpan(SaltOffset, SaltSize));
        nonce.CopyTo(output.AsSpan(NonceOffset, NonceSize));

        ReadOnlySpan<byte> aad = output.AsSpan(0, AadSize);
        Span<byte> tag = output.AsSpan(TagOffset, TagSize);
        Span<byte> ciphertext = output.AsSpan(HeaderSize, plaintext.Length);

        byte[] passphraseBytes = Encoding.UTF8.GetBytes(passphrase);
        byte[] key = new byte[KeySize];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(
                passphraseBytes,
                salt,
                key,
                iterations,
                HashAlgorithmName.SHA256);

            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passphraseBytes);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Decrypts a <c>.ais2vault</c> v1 binary payload and deserializes the <see cref="VaultDocumentDto"/>.
    /// </summary>
    public static VaultDocumentDto Decrypt(ReadOnlySpan<byte> vaultBytes, string passphrase)
    {
        byte[] plaintext = DecryptRaw(vaultBytes, passphrase);
        try
        {
            VaultDocumentDto? doc = JsonSerializer.Deserialize(plaintext, AcpJsonContext.Default.VaultDocumentDto);
            if (doc is null || doc.Version != 1)
            {
                throw new CryptographicException("Invalid or unsupported .ais2vault plaintext JSON document.");
            }

            return doc;
        }
        catch (JsonException ex)
        {
            throw new CryptographicException("Failed to parse decrypted .ais2vault JSON payload.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>
    /// Decrypts and authenticates raw plaintext bytes from a <c>.ais2vault</c> v1 payload.
    /// </summary>
    public static byte[] DecryptRaw(ReadOnlySpan<byte> vaultBytes, string passphrase)
    {
        ValidatePassphrase(passphrase);
        if (vaultBytes.Length < HeaderSize)
        {
            throw new CryptographicException(
                $"Vault payload is too short ({vaultBytes.Length} bytes; minimum {HeaderSize}).");
        }

        if (!vaultBytes.Slice(0, MagicSize).SequenceEqual(Magic))
        {
            throw new CryptographicException("Invalid .ais2vault magic or version.");
        }

        uint rawIterations = BinaryPrimitives.ReadUInt32LittleEndian(vaultBytes.Slice(IterationsOffset, 4));
        if (rawIterations < MinIterations || rawIterations > MaxIterations)
        {
            throw new CryptographicException(
                $"Vault PBKDF2 iterations {rawIterations} outside allowed range {MinIterations}..{MaxIterations}.");
        }

        int iterations = (int)rawIterations;
        ReadOnlySpan<byte> aad = vaultBytes.Slice(0, AadSize);
        ReadOnlySpan<byte> salt = vaultBytes.Slice(SaltOffset, SaltSize);
        ReadOnlySpan<byte> nonce = vaultBytes.Slice(NonceOffset, NonceSize);
        ReadOnlySpan<byte> tag = vaultBytes.Slice(TagOffset, TagSize);
        ReadOnlySpan<byte> ciphertext = vaultBytes.Slice(HeaderSize);

        byte[] plaintext = new byte[ciphertext.Length];
        byte[] passphraseBytes = Encoding.UTF8.GetBytes(passphrase);
        byte[] key = new byte[KeySize];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(
                passphraseBytes,
                salt,
                key,
                iterations,
                HashAlgorithmName.SHA256);

            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            return plaintext;
        }
        catch (AuthenticationTagMismatchException ex)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new CryptographicException("Vault authentication failed (wrong passphrase or tampered data).", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passphraseBytes);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static void ValidatePassphrase(string passphrase)
    {
        ArgumentNullException.ThrowIfNull(passphrase);
        int byteLen = Encoding.UTF8.GetByteCount(passphrase);
        if (byteLen < MinPassphraseBytes)
        {
            throw new ArgumentException(
                $"Vault passphrase must be at least {MinPassphraseBytes} UTF-8 bytes.",
                nameof(passphrase));
        }
    }

    private static void ValidateIterations(int iterations)
    {
        if (iterations is < MinIterations or > MaxIterations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                iterations,
                $"Vault iterations must be between {MinIterations} and {MaxIterations}.");
        }
    }
}
