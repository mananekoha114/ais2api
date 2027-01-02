// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;

namespace Ais2Api.Acp.Models;

public sealed record EventsSubscriptionRequest
{
    public List<string> Topics { get; init; } = [];
}

public sealed record EventsSubscriptionResponse
{
    public List<string> Subscribed { get; init; } = [];
}

public sealed record QueueActiveRequestDto
{
    public string RequestId { get; init; } = string.Empty;
    public string Kind { get; init; } = "generation";
    public string Endpoint { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public bool Stream { get; init; }
    public string AccountId { get; init; } = string.Empty;
    public string Backend { get; init; } = string.Empty;
    public int Attempt { get; init; }
    public int Round { get; init; }
    public long QueuedMs { get; init; }
    public long ElapsedMs { get; init; }
    public long? FirstTokenMs { get; init; }
    public long ProducedTokens { get; init; }
    public double TokensPerSecond { get; init; }
    public long ProducedBytes { get; init; }
}

public sealed record QueueWaitingRequestDto
{
    public string RequestId { get; init; } = string.Empty;
    public string Kind { get; init; } = "generation";
    public string Endpoint { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public bool Stream { get; init; }
    public long WaitMs { get; init; }
}

public sealed record QueueSnapshotDto
{
    public QueueActiveRequestDto? Active { get; init; }
    public List<QueueWaitingRequestDto> Queued { get; init; } = [];
}

public sealed record QueueCancelRequest
{
    public string RequestId { get; init; } = string.Empty;
}

public sealed record QueueCancelResponse
{
    public bool Cancelled { get; init; }
    public string State { get; init; } = "not_found";
}

public sealed record QueueDrainRequest
{
    public bool IncludeActive { get; init; }
}

public sealed record QueueDrainResponse
{
    public int CancelledQueued { get; init; }
    public bool CancelledActive { get; init; }
}

public sealed record VaultExportRequest
{
    public string Passphrase { get; init; } = string.Empty;
    public List<string>? AccountIds { get; init; }
    public bool? IncludeModels { get; init; }
    public int? Iterations { get; init; }
    public bool? Inline { get; init; }
}

public sealed record VaultExportResponse
{
    public int AccountsExported { get; init; }
    public long TotalBytes { get; init; }
    public string Sha256 { get; init; } = string.Empty;
    public string? VaultBase64 { get; init; }
}

public sealed record VaultImportRequest
{
    public string Passphrase { get; init; } = string.Empty;
    public string VaultBase64 { get; init; } = string.Empty;
}

public sealed record VaultImportResponse
{
    public int Imported { get; init; }
    public List<AccountDto> Accounts { get; init; } = [];
}

public sealed record VaultFingerprintDto
{
    public ulong Seed { get; init; }
    public string Timezone { get; init; } = string.Empty;
    public string Locale { get; init; } = string.Empty;
    public string Backend { get; init; } = "auto";
}

public sealed record VaultAccountDto
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string AuthUser { get; init; } = "0";
    public bool Disabled { get; init; }
    public string BenefitTier { get; init; } = string.Empty;
    public JsonElement StorageState { get; init; }
    public VaultFingerprintDto Fingerprint { get; init; } = new();
    public JsonElement? FirefoxIdentity { get; init; }
    public string? ProxyId { get; init; }
}

public sealed record VaultDocumentDto
{
    public int Version { get; init; } = 1;
    public long ExportedAt { get; init; }
    public List<VaultAccountDto> Accounts { get; init; } = [];
    public ModelCatalogDto? ModelCatalog { get; init; }
}

public sealed record BrowserRecycleRequest
{
    public bool Force { get; init; }
}

public sealed record BrowserRecycleResponse
{
    public bool Recycled { get; init; }
    public bool Busy { get; init; }
}
