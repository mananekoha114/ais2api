// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ais2Api.Acp.Models;

public sealed record DeprecationDto
{
    public string Code { get; init; } = string.Empty;
    public bool? DefaultBackend { get; init; }
    public bool? Accounts { get; init; }
}

public sealed record StatusDto
{
    public bool? Running { get; init; }
    public string? Version { get; init; }
    public string? BuildMode { get; init; }
    public bool? LoggingHealthy { get; init; }
    public long? PendingLogs { get; init; }
    public long? UptimeSeconds { get; init; }
    public bool? Active { get; init; }
    public string? ActiveGenerationAccountId { get; init; }
    public int? Queued { get; init; }
    public int? Connections { get; init; }
    public bool? Ready { get; init; }
    public List<DeprecationDto>? Deprecations { get; init; }
    public string? Verification { get; init; }
    public bool? DebugLoggingActive { get; init; }
    public long? DebugLoggingRemainingSeconds { get; init; }
}

public sealed record VersionDto
{
    public string Version { get; init; } = string.Empty;
    public string? BuildMode { get; init; }
}

public sealed record CapabilitiesDto
{
    public string? ApiVersion { get; init; }
    public List<string>? Features { get; init; }
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record ChangePasswordRequest
{
    public string Password { get; init; } = string.Empty;
}

public sealed record ChangePasswordResponse
{
    public bool Changed { get; init; }
}

public sealed record ServiceStopResponse
{
    public bool Stopping { get; init; }
}

public sealed record CooldownDto
{
    public string Model { get; init; } = string.Empty;
    public long Until { get; init; }
    public int Count { get; init; }
    public string? Kind { get; init; }
}

public sealed record DailyUsageDto
{
    public string Model { get; init; } = string.Empty;
    public long Requests { get; init; }
    public long Tokens { get; init; }
    public long? RequestLimit { get; init; }
    public long? TokenLimit { get; init; }
    public bool Exhausted { get; init; }
}

public sealed record AccountFingerprintSummaryDto
{
    public ulong Seed { get; init; }
    public string Timezone { get; init; } = string.Empty;
    public string Locale { get; init; } = string.Empty;
}

public sealed record AccountDto
{
    public string Id { get; init; } = string.Empty;
    public string? Name { get; init; }
    public string? Email { get; init; }
    public string? AuthUser { get; init; }
    public bool Disabled { get; init; }
    public bool Expired { get; init; }
    public List<CooldownDto>? Failures { get; init; }
    public bool? FirefoxIdentity { get; init; }
    public string? Backend { get; init; }
    public string? EffectiveBackend { get; init; }
    public long? BackendSwitchedUntil { get; init; }
    public AccountFingerprintSummaryDto? Fingerprint { get; init; }
    public string? BenefitTier { get; init; }
    public long? BenefitTierAt { get; init; }
    public List<DailyUsageDto>? DailyUsage { get; init; }
    public string? ProxyId { get; init; }
    public bool ProxyPinned { get; init; }
    public string? EffectiveProxyId { get; init; }
    public string? ProxyStatus { get; init; }
}

public sealed record RotationDto
{
    public string? PreferredAccountId { get; init; }
    public string? NextAccountId { get; init; }
    public string? ActiveGenerationAccountId { get; init; }
    public List<AccountDto>? Accounts { get; init; }
    public long? QuotaResetsAt { get; init; }
}

public sealed record AccountsListResponse
{
    public List<AccountDto> Accounts { get; init; } = [];
    public string? PreferredAccountId { get; init; }
    public string? NextAccountId { get; init; }
    public string? ActiveGenerationAccountId { get; init; }
    public long? QuotaResetsAt { get; init; }
}

public sealed record AccountIdRequest
{
    public string Id { get; init; } = string.Empty;
}

public sealed record AccountOptionalIdRequest
{
    public string? Id { get; init; }
}

public sealed record AccountImportRequest
{
    public JsonElement Input { get; init; }
    public string? Name { get; init; }
}

/// <summary>Result of <c>domain.accounts.import</c>, which stores the credentials as given.</summary>
public sealed record AccountImportResponse
{
    public int Imported { get; init; }
    public List<AccountDto> Accounts { get; init; } = [];
}

/// <summary>
/// Parameters of <c>domain.accounts.probe_import</c>: the service opens a browser, confirms the Google
/// identity and merges the verified accounts. Set exactly one of <see cref="Cookies"/> (Cookie header
/// text, Netscape text or a Cookie array) and <see cref="StorageState"/>; the service rejects any other
/// field, so unset values must stay null (they are not serialized).
/// </summary>
public sealed record AccountProbeImportRequest
{
    public JsonElement? Cookies { get; init; }
    public JsonElement? StorageState { get; init; }
    public string? NamePrefix { get; init; }

    /// <summary>Google account index (<c>authuser</c>) as decimal digits; null probes indexes 0 to 7.</summary>
    public string? AuthUser { get; init; }

    /// <summary>Expected email, checked against the identity the browser finds.</summary>
    public string? Email { get; init; }
}

public sealed record AccountProbeImportDetailsDto
{
    public bool? Truncated { get; init; }
    public bool? DeadlineReached { get; init; }
    public long? DiscardedOrigins { get; init; }
}

/// <summary>Result of <c>domain.accounts.probe_import</c>.</summary>
public sealed record AccountProbeImportResponse
{
    public int ImportedCount { get; init; }
    public List<AccountDto> Accounts { get; init; } = [];
    public AccountProbeImportDetailsDto? Details { get; init; }
}

public sealed record AccountUpdateRequest
{
    public string Id { get; init; } = string.Empty;
    public string? Name { get; init; }
    public bool? Disabled { get; init; }

    /// <summary>
    /// Pin the account to a proxy pool entry ID, <c>"direct"</c>, or <c>"global"</c>;
    /// pass <c>""</c> to unpin and return to automatic sticky assignment; leave <see langword="null"/>
    /// to omit the property and keep the existing binding unchanged.
    /// </summary>
    public string? ProxyId { get; init; }
}

public sealed record FingerprintViewDto
{
    public ulong Seed { get; init; }
    public string Platform { get; init; } = string.Empty;
    public string Backend { get; init; } = string.Empty;
    public string EffectiveBackend { get; init; } = string.Empty;
    public long? BackendSwitchedUntil { get; init; }
    public string Identity { get; init; } = "firefox";
    public bool FirefoxIdentitySaved { get; init; }
    public bool? SpidermonkeyAvailable { get; init; }
    public string Timezone { get; init; } = string.Empty;
    public string Locale { get; init; } = string.Empty;
    public string EffectiveTimezone { get; init; } = string.Empty;
    public string EffectiveLocale { get; init; } = string.Empty;
    public string HostTimezone { get; init; } = string.Empty;
    public string HostLocale { get; init; } = string.Empty;
}

public sealed record FingerprintUpdateRequest
{
    public string Id { get; init; } = string.Empty;
    public string? Timezone { get; init; }
    public string? Locale { get; init; }
    public string? Backend { get; init; }
}

public sealed record AccountsBackendAllRequest
{
    public string Backend { get; init; } = string.Empty;
}

public sealed record RotationClearRequest
{
    public string? Id { get; init; }
    public string? Model { get; init; }
}

public sealed record OperationDto
{
    public string OperationId { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public JsonElement? Result { get; init; }
    public AcpErrorPayload? Error { get; init; }
}

public sealed record ProbeResultDto
{
    public string AccountId { get; init; } = string.Empty;
    public string? Status { get; init; }
    public string? Email { get; init; }
    public bool? Ready { get; init; }
    public bool? Login { get; init; }

    [JsonPropertyName("identityAmbiguous")]
    public bool? IdentityAmbiguous { get; init; }

    [JsonPropertyName("regionBlocked")]
    public bool? RegionBlocked { get; init; }

    public AcpErrorPayload? Error { get; init; }
}

public sealed record ModelDto
{
    public string? Name { get; init; }

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }

    public string? Description { get; init; }
    public string? Source { get; init; }

    [JsonPropertyName("inputTokenLimit")]
    public long? InputTokenLimit { get; init; }

    [JsonPropertyName("outputTokenLimit")]
    public long? OutputTokenLimit { get; init; }

    [JsonPropertyName("supportedGenerationMethods")]
    public List<string>? SupportedGenerationMethods { get; init; }
}

public sealed record ModelCatalogDto
{
    public List<ModelDto> Models { get; init; } = [];
    public string Source { get; init; } = "none";
    public string? AccountId { get; init; }
    public long? SavedAt { get; init; }
}

public sealed record KeyDto
{
    public string Id { get; init; } = string.Empty;
    public string? Name { get; init; }
    public long? Created { get; init; }
    public string? Source { get; init; }
}

public sealed record KeyListDto
{
    public string? Source { get; init; }
    public bool? Configured { get; init; }
    public bool? ConfigKeyConfigured { get; init; }
    public List<KeyDto> Keys { get; init; } = [];
}

public sealed record KeyCreateRequest
{
    public string Name { get; init; } = string.Empty;
}

public sealed record KeyCreatedDto
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Secret { get; init; } = string.Empty;
    public long Created { get; init; }
}

public sealed record KeyRenameRequest
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
}

public sealed record ProxyNodeStatusDto
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string UrlRedacted { get; init; } = string.Empty;
    public bool HasCredentials { get; init; }
    public bool Enabled { get; init; }
    public bool? Relay { get; init; }
    public string Status { get; init; } = "unknown";
    public int ConsecutiveFailures { get; init; }
    public long LastCheckedAt { get; init; }
    public long LastSuccessAt { get; init; }
    public long LastLatencyMs { get; init; }
    public long UnhealthyUntil { get; init; }
    public string LastError { get; init; } = string.Empty;
    public int BoundAccounts { get; init; }
}

public sealed record ProxyPoolStatusDto
{
    public bool Enabled { get; init; }
    public string FailoverPolicy { get; init; } = "strict";
    public int HealthCheckIntervalSeconds { get; init; }
    public List<ProxyNodeStatusDto> Proxies { get; init; } = [];
}

public sealed record ProxyCheckRequest
{
    public string? ProxyId { get; init; }
}
