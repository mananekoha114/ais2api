// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Abstractions;

namespace Ais2Api.Client.Core.Vault;

public sealed record VaultSyncResult
{
    public int AccountsExported { get; init; }
    public int AccountsImported { get; init; }
    public long VaultBytes { get; init; }
    public string Sha256 { get; init; } = string.Empty;
    public List<AccountDto> ImportedAccounts { get; init; } = [];
}

/// <summary>
/// Orchestrates in-memory encrypted account transfer between two ACP v2 gateway sessions
/// (via <c>vault.export</c> streaming chunks and <c>vault.import</c>) without ever writing
/// plaintext credentials or temporary vault files to disk.
/// </summary>
public sealed class VaultSyncService
{
    /// <summary>
    /// Exports selected accounts (or all accounts when <paramref name="accountIds"/> is null/empty)
    /// from <paramref name="source"/> into raw encrypted <c>.ais2vault</c> bytes in memory.
    /// </summary>
    public async Task<(byte[] VaultBytes, VaultExportResponse Metadata)> ExportBytesAsync(
        AcpSessionClient source,
        string passphrase,
        IReadOnlyList<string>? accountIds = null,
        bool includeModels = true,
        int iterations = VaultCrypto.DefaultIterations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var request = new VaultExportRequest
        {
            Passphrase = passphrase,
            AccountIds = accountIds is { Count: > 0 } ? [.. accountIds] : null,
            IncludeModels = includeModels,
            Iterations = iterations,
            Inline = false,
        };

        await using AcpStreamCall stream = await source.ExportVaultStreamAsync(request, cancellationToken)
            .ConfigureAwait(false);

        using var ms = new MemoryStream();
        await foreach (ReadOnlyMemory<byte> chunk in stream.ReadChunksAsync(cancellationToken).ConfigureAwait(false))
        {
            await ms.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
        }

        AcpRpcResponseEnvelope completion = await stream.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (!completion.Ok || completion.Data is null)
        {
            int status = completion.Error?.Status is > 0 ? completion.Error.Status : 500;
            string code = completion.Error?.Code ?? "vault_export_failed";
            string message = completion.Error?.Message ?? "vault.export failed.";
            throw new AcpRpcException(AcpMethods.VaultExport, status, code, message);
        }

        VaultExportResponse metadata = completion.Data.Value.Deserialize(AcpJsonContext.Default.VaultExportResponse)
            ?? throw new AcpProtocolException("vault_export_decode", "Failed to decode vault.export completion metadata.");

        byte[] vaultBytes;
        if (ms.Length > 0)
        {
            vaultBytes = ms.ToArray();
        }
        else if (!string.IsNullOrEmpty(metadata.VaultBase64))
        {
            vaultBytes = Convert.FromBase64String(metadata.VaultBase64);
        }
        else
        {
            vaultBytes = [];
        }

        if (metadata.TotalBytes > 0 && vaultBytes.Length != metadata.TotalBytes)
        {
            throw new AcpProtocolException(
                "vault_size_mismatch",
                $"Received {vaultBytes.Length} vault bytes, but server reported {metadata.TotalBytes}.");
        }

        if (!string.IsNullOrEmpty(metadata.Sha256))
        {
            string actualHash = Convert.ToHexStringLower(SHA256.HashData(vaultBytes));
            if (!string.Equals(actualHash, metadata.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new AcpProtocolException(
                    "vault_checksum_mismatch",
                    "Transferred .ais2vault SHA-256 digest did not match server metadata.");
            }
        }

        return (vaultBytes, metadata);
    }

    /// <summary>
    /// Imports raw encrypted <c>.ais2vault</c> bytes into <paramref name="target"/> over ACP.
    /// </summary>
    public Task<VaultImportResponse> ImportBytesAsync(
        AcpSessionClient target,
        ReadOnlySpan<byte> vaultBytes,
        string passphrase,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        string base64 = Convert.ToBase64String(vaultBytes);
        return target.ImportVaultAsync(
            new VaultImportRequest
            {
                Passphrase = passphrase,
                VaultBase64 = base64,
            },
            cancellationToken);
    }

    /// <summary>
    /// Performs a direct gateway-to-gateway encrypted account sync entirely in memory using an
    /// ephemeral CSPRNG passphrase that is never persisted.
    /// </summary>
    public async Task<VaultSyncResult> SyncBetweenGatewaysAsync(
        AcpSessionClient source,
        AcpSessionClient target,
        IReadOnlyList<string>? accountIds = null,
        bool includeModels = true,
        int iterations = VaultCrypto.MinIterations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (ReferenceEquals(source, target))
        {
            throw new ArgumentException("Source and target gateway sessions must be distinct.", nameof(target));
        }

        string ephemeralPassphrase = SecretKeyGenerator.GenerateRandomHex(32);
        (byte[] vaultBytes, VaultExportResponse exportMeta) = await ExportBytesAsync(
                source,
                ephemeralPassphrase,
                accountIds,
                includeModels,
                iterations,
                cancellationToken)
            .ConfigureAwait(false);

        try
        {
            VaultImportResponse importResult = await ImportBytesAsync(
                    target,
                    vaultBytes,
                    ephemeralPassphrase,
                    cancellationToken)
                .ConfigureAwait(false);

            string sha256 = !string.IsNullOrEmpty(exportMeta.Sha256)
                ? exportMeta.Sha256
                : Convert.ToHexStringLower(SHA256.HashData(vaultBytes));

            return new VaultSyncResult
            {
                AccountsExported = exportMeta.AccountsExported,
                AccountsImported = importResult.Imported,
                VaultBytes = vaultBytes.Length,
                Sha256 = sha256,
                ImportedAccounts = importResult.Accounts,
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(vaultBytes);
        }
    }
}
