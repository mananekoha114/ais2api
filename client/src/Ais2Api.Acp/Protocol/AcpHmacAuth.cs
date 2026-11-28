// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ais2Api.Acp.Protocol;

/// <summary>
/// Challenge-response HMAC-SHA256 authentication helper for remote WebSocket ACP v2 sessions.
/// </summary>
public static class AcpHmacAuth
{
    public const int NonceByteLength = 32;

    /// <summary>
    /// Generates a cryptographically random 32-byte nonce formatted as 64 lowercase hex characters.
    /// </summary>
    public static string GenerateNonceHex()
    {
        Span<byte> bytes = stackalloc byte[NonceByteLength];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexStringLower(bytes);
    }

    /// <summary>
    /// Builds the exact ASCII signing input: <c>server_nonce + ":" + server_time_decimal + ":" + client_nonce</c>.
    /// </summary>
    public static string BuildSigningInput(string serverNonce, long serverTime, string clientNonce)
    {
        ArgumentException.ThrowIfNullOrEmpty(serverNonce);
        ArgumentException.ThrowIfNullOrEmpty(clientNonce);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{serverNonce}:{serverTime}:{clientNonce}");
    }

    /// <summary>
    /// Computes <c>lower_hex(HMAC_SHA256(utf8(adminKey), ascii(server_nonce:server_time:client_nonce)))</c>.
    /// </summary>
    public static string ComputeHmacHex(string adminKey, string serverNonce, long serverTime, string clientNonce)
    {
        ArgumentNullException.ThrowIfNull(adminKey);
        string input = BuildSigningInput(serverNonce, serverTime, clientNonce);
        byte[] keyBytes = Encoding.UTF8.GetBytes(adminKey);
        byte[] inputBytes = Encoding.ASCII.GetBytes(input);
        Span<byte> mac = stackalloc byte[SHA256.HashSizeInBytes];

        try
        {
            HMACSHA256.HashData(keyBytes, inputBytes, mac);
            return Convert.ToHexStringLower(mac);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
            CryptographicOperations.ZeroMemory(mac);
        }
    }

    /// <summary>
    /// Verifies a candidate lowercase hex HMAC digest in constant time.
    /// </summary>
    public static bool VerifyHmacHex(
        string adminKey,
        string serverNonce,
        long serverTime,
        string clientNonce,
        string candidateHex)
    {
        if (string.IsNullOrEmpty(candidateHex) || candidateHex.Length != SHA256.HashSizeInBytes * 2)
        {
            return false;
        }

        string expected = ComputeHmacHex(adminKey, serverNonce, serverTime, clientNonce);
        byte[] expectedBytes = Encoding.ASCII.GetBytes(expected);
        byte[] candidateBytes = Encoding.ASCII.GetBytes(candidateHex);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, candidateBytes);
    }
}
