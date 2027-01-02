// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ais2Api.Acp.Models;

public sealed record StatRecordDto
{
    public string Account { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public long Success { get; init; }
    public long Failure { get; init; }
    public Dictionary<string, JsonElement>? Usage { get; init; }
}

public record UsageTotalDto
{
    public long Success { get; init; }
    public long Failure { get; init; }
    public long Priced { get; init; }
    public long Unpriced { get; init; }
    public long AmountNano { get; init; }
    public long KnownAmountNano { get; init; }
    public long PartiallyPriced { get; init; }
    public Dictionary<string, long> Usage { get; init; } = [];
}

public sealed record UsageGroupDto : UsageTotalDto
{
    public string Account { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
}

public sealed record UsageSummaryQuery
{
    public long? FromMs { get; init; }
    public long? ToMs { get; init; }
    public string? Model { get; init; }
    public string? Account { get; init; }
}

public sealed record UsageSummaryDto
{
    public List<UsageGroupDto> Records { get; init; } = [];
    public UsageTotalDto Totals { get; init; } = new();
    public List<StatRecordDto> LegacyRecords { get; init; } = [];
    public string Scope { get; init; } = "lifetime";
    public long Since { get; init; }
    public long DetailSince { get; init; }
}

/// <summary>
/// A time series query: <c>[FromMs, ToMs)</c> at most 367 days apart, optional model and account
/// filters, and the bucket width (900, 1800 or 3600 seconds; the gateway defaults to 3600).
/// </summary>
public sealed record UsageTimeseriesQuery
{
    public long FromMs { get; init; }
    public long ToMs { get; init; }
    public string? Model { get; init; }
    public string? Account { get; init; }
    public int? BucketSeconds { get; init; }
}

/// <summary>One UTC-aligned bucket of terminal requests that entered in <c>[Start, Start + bucket)</c>.</summary>
public sealed record UsageBucketDto : UsageTotalDto
{
    public long Start { get; init; }
}

/// <summary>Non-empty buckets in ascending order; detail before <see cref="DetailSince"/> is not covered.</summary>
public sealed record UsageTimeseriesDto
{
    public int BucketSeconds { get; init; }
    public long From { get; init; }
    public long To { get; init; }
    public long Since { get; init; }
    public long DetailSince { get; init; }
    public List<UsageBucketDto> Buckets { get; init; } = [];
}

public sealed record PriceTierDto
{
    public long AboveTokens { get; init; }
    public long? InputPico { get; init; }
    public long? OutputPico { get; init; }
    public long? CachePico { get; init; }
}

public sealed record PriceQuoteDto
{
    public string Model { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public long FetchedAt { get; init; }
    public string Currency { get; init; } = "USD";
    public bool Supported { get; init; }
    public List<PriceTierDto> Tiers { get; init; } = [];
}

public sealed record RequestCostLineDto
{
    public string Kind { get; init; } = string.Empty;
    public long Tokens { get; init; }
    public long? RatePico { get; init; }
    public long AmountNano { get; init; }
}

public record RequestCostDto
{
    public string Status { get; init; } = "unpriced";
    public string Reason { get; init; } = string.Empty;
    public long? AmountNano { get; init; }
    public string Currency { get; init; } = "USD";
    public PriceQuoteDto? Quote { get; init; }
    public long? AboveTokens { get; init; }
    public List<RequestCostLineDto>? Lines { get; init; }
}

public sealed record RequestEstimateDto : RequestCostDto
{
    public long? KnownAmountNano { get; init; }
    public long UnpricedAttempts { get; init; }
}

public sealed record RequestRecordDto
{
    public string Id { get; init; } = string.Empty;
    public string Endpoint { get; init; } = string.Empty;
    public long CreatedAt { get; init; }
    public long? EndedAt { get; init; }
    public string Model { get; init; } = string.Empty;
    public string RequestedModel { get; init; } = string.Empty;
    public string Account { get; init; } = string.Empty;
    public bool Stream { get; init; }
    public string Status { get; init; } = string.Empty;
    public int? HttpStatus { get; init; }
    public bool GenerationCompleted { get; init; }
    public bool DeliveryCompleted { get; init; }
    public string Error { get; init; } = string.Empty;
    public string FinishReason { get; init; } = string.Empty;
    public long? QueueMs { get; init; }
    public long? FirstTokenMs { get; init; }
    public long? GenerationMs { get; init; }
    public long? DurationMs { get; init; }
    public long? InitialPromptTokens { get; init; }
    public Dictionary<string, long> Usage { get; init; } = [];
    public RequestEstimateDto Cost { get; init; } = new();
    public int AttemptCount { get; init; }
}

public sealed record RequestAttemptDto
{
    public string? Kind { get; init; }
    public string Account { get; init; } = string.Empty;
    public long StartedAt { get; init; }
    public long? EndedAt { get; init; }
    public bool Completed { get; init; }
    public string FinishReason { get; init; } = string.Empty;
    public string Error { get; init; } = string.Empty;
    public Dictionary<string, long> Usage { get; init; } = [];
    public RequestCostDto Cost { get; init; } = new();
}

public sealed record RequestDetailDto
{
    public string Id { get; init; } = string.Empty;
    public string Endpoint { get; init; } = string.Empty;
    public long CreatedAt { get; init; }
    public long? EndedAt { get; init; }
    public string Model { get; init; } = string.Empty;
    public string RequestedModel { get; init; } = string.Empty;
    public string Account { get; init; } = string.Empty;
    public bool Stream { get; init; }
    public string Status { get; init; } = string.Empty;
    public int? HttpStatus { get; init; }
    public bool GenerationCompleted { get; init; }
    public bool DeliveryCompleted { get; init; }
    public string Error { get; init; } = string.Empty;
    public string FinishReason { get; init; } = string.Empty;
    public long? QueueMs { get; init; }
    public long? FirstTokenMs { get; init; }
    public long? GenerationMs { get; init; }
    public long? DurationMs { get; init; }
    public long? InitialPromptTokens { get; init; }
    public Dictionary<string, long> Usage { get; init; } = [];
    public RequestEstimateDto Cost { get; init; } = new();
    public Dictionary<string, JsonElement> Settings { get; init; } = [];
    public List<RequestAttemptDto> Attempts { get; init; } = [];
}

public sealed record UsageRequestsQuery
{
    public long? FromMs { get; init; }
    public long? ToMs { get; init; }
    public string? Model { get; init; }
    public string? Account { get; init; }
    public string? Status { get; init; }
    public long? Cursor { get; init; }
    public long? Snapshot { get; init; }
    public int? Limit { get; init; }
}

public sealed record UsageRequestIdQuery
{
    public string Id { get; init; } = string.Empty;
}

public sealed record RequestPageDto
{
    public List<RequestRecordDto> Records { get; init; } = [];
    public long Total { get; init; }
    public long Snapshot { get; init; }
    public long? NextCursor { get; init; }
    public long Since { get; init; }
    public long DetailSince { get; init; }
}

public sealed record PriceSourceDto
{
    public string Source { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public long FetchedAt { get; init; }
    public long AttemptedAt { get; init; }
    public string Error { get; init; } = string.Empty;
    public int Models { get; init; }
    public string PublishedAt { get; init; } = string.Empty;
    public bool Embedded { get; init; }
    public bool? Offline { get; init; }
}

public sealed record PriceStatusDto
{
    public string Currency { get; init; } = "USD";
    public bool Refreshing { get; init; }
    public bool? Offline { get; init; }
    public string Error { get; init; } = string.Empty;
    public List<PriceSourceDto> Sources { get; init; } = [];
}

public sealed record TierLimitDto
{
    public long Requests { get; init; }
    public long Tokens { get; init; }
}

public sealed record QuotaSourceDto
{
    public string Url { get; init; } = string.Empty;
    public long FetchedAt { get; init; }
    public long AttemptedAt { get; init; }
    public string Error { get; init; } = string.Empty;
    public string PublishedAt { get; init; } = string.Empty;
    public int Models { get; init; }
    public bool Embedded { get; init; }
    public bool? Offline { get; init; }
}

public sealed record QuotaModelEntryDto
{
    public string Origin { get; init; } = "catalog";
    public Dictionary<string, TierLimitDto?> Tiers { get; init; } = [];
}

public sealed record QuotaStatusDto
{
    public bool Refreshing { get; init; }
    public bool? Offline { get; init; }
    public string Error { get; init; } = string.Empty;
    public QuotaSourceDto Source { get; init; } = new();
    public Dictionary<string, QuotaModelEntryDto> Models { get; init; } = [];
}

public sealed record LogSourceDto
{
    public string Id { get; init; } = string.Empty;
    public ulong Bytes { get; init; }

    /// <summary>Unix seconds of the last write; missing from gateways older than the field.</summary>
    public long? Modified { get; init; }

    /// <summary>Source category (<c>service</c>, <c>browser</c>, or <c>raw_journal</c>); omitted by older gateways.</summary>
    public string? Kind { get; init; }
}

public sealed record LogSourcesResponse
{
    public List<LogSourceDto> Sources { get; init; } = [];
}

public sealed record LogsReadRequest
{
    public string? Source { get; init; }
    public string? Cursor { get; init; }
    public int? Limit { get; init; }
    public int? Tail { get; init; }
    public int? TailBytes { get; init; }
    public string? MinLevel { get; init; }
    public string? Events { get; init; }
    public string? RequestId { get; init; }
    public string? AccountId { get; init; }
    public string? Q { get; init; }
}

public sealed record LogsTailRequest
{
    public string? Source { get; init; }
    public string? Cursor { get; init; }
    public int? Limit { get; init; }
    public int? Tail { get; init; }
    public int? TailBytes { get; init; }
    public string? MinLevel { get; init; }
    public string? Events { get; init; }
    public string? RequestId { get; init; }
    public string? AccountId { get; init; }
    public string? Q { get; init; }
}

public sealed record JournalEntryDto
{
    public string Cursor { get; init; } = string.Empty;
    public Dictionary<string, JsonElement> Record { get; init; } = [];
}

public sealed record LogPageDto
{
    public List<JournalEntryDto> Entries { get; init; } = [];
    public string NextCursor { get; init; } = "0";
    public bool HasMore { get; init; }
    public string? OldestCursor { get; init; }
}

public sealed record RawLogPageDto
{
    public string Source { get; init; } = string.Empty;
    public string? Cursor { get; init; }
    public string NextCursor { get; init; } = "0";
    public bool HasMore { get; init; }
    public string Encoding { get; init; } = "base64";
    public string Data { get; init; } = string.Empty;
    public bool TruncatedHead { get; init; }
}

public sealed record LimitsDto
{
    public ulong? RequestBytes { get; init; }
    public ulong? ObjectBytes { get; init; }
    public ulong? RelayBytes { get; init; }
    public int? QueueSize { get; init; }
    public int? QueueSeconds { get; init; }
    public int? ResponseHeaderSeconds { get; init; }
    public int? GenerationSeconds { get; init; }
    public int? StreamIdleSeconds { get; init; }
    public int? MaxAttempts { get; init; }
    public int? MaxContinuationRetries { get; init; }
    public int? MaxConnections { get; init; }
    public int? HttpReadSeconds { get; init; }
    public ulong? AdmissionMemoryBytes { get; init; }
    public int? ToolRegistrySize { get; init; }
}

public sealed record CooldownConfigDto
{
    public bool? Enabled { get; init; }
    public int? RateLimitMinuteSeconds { get; init; }
    public int? RateLimitModelSeconds { get; init; }
    public int? RateLimitDaySeconds { get; init; }
    public bool? DailyResetCooldownEnabled { get; init; }
    public int? PermissionSeconds { get; init; }
    public int? AuthSeconds { get; init; }
    public int? TermsSeconds { get; init; }
    public bool? RespectRetryAfter { get; init; }
    public int? ProbeIntervalSeconds { get; init; }
    public int? CongestionWindowSeconds { get; init; }
}

public sealed record DownloadsConfigDto
{
    public string? GithubMirror { get; init; }
}

public sealed record CatalogsConfigDto
{
    public string? PricingUrl { get; init; }
    public string? QuotaUrl { get; init; }
}

public sealed record ProxyPoolEntryDto
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public bool Enabled { get; init; } = true;

    /// <summary>Per-node local browser relay override; <see langword="null"/> inherits <c>browser_proxy_relay</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool? Relay { get; init; }
}

public sealed record ProxyPoolConfigDto
{
    public bool? Enabled { get; init; }
    public string? FailoverPolicy { get; init; }
    public int? HealthCheckIntervalSeconds { get; init; }
    public int? HealthCheckTimeoutSeconds { get; init; }
    public string? HealthCheckUrl { get; init; }
    public int? FailureThreshold { get; init; }
    public int? RecoverySeconds { get; init; }
    public List<ProxyPoolEntryDto>? Proxies { get; init; }
}

public sealed record LoggingConfigDto
{
    public string? Level { get; init; }
    public string? HttpAudit { get; init; }
    public int? RotateMb { get; init; }
    public int? KeepFiles { get; init; }
    public bool? MirrorToServiceLog { get; init; }
}

public sealed record GatewayConfigDto
{
    public int? Version { get; init; }
    public string? Bind { get; init; }
    public int? Port { get; init; }
    public string? ApiKey { get; init; }
    public string? CookieImportKey { get; init; }
    public int? CookieImportMaxAccounts { get; init; }
    public int? CookieImportTimeoutSeconds { get; init; }
    public string? DataDir { get; init; }
    public string? DefaultAccountBackend { get; init; }
    public string? BrowserExecutable { get; init; }
    public string? Proxy { get; init; }
    public bool? BrowserProxyRelay { get; init; }
    public bool? Headless { get; init; }
    public bool? IgnoreUnsupportedParameters { get; init; }
    public bool? SearchModelDropFunctions { get; init; }
    public bool? ExposeSearchVariants { get; init; }
    public string? DefaultSafetyThreshold { get; init; }
    public bool? ContinuationRetryEnabled { get; init; }
    public int? BrowserIdleSeconds { get; init; }
    public int? BackendFailoverSeconds { get; init; }
    public int? NonstreamKeepaliveSeconds { get; init; }
    public int? RequestRetentionDays { get; init; }
    public Dictionary<string, string>? ModelAliases { get; init; }
    public List<JsonElement>? ConfiguredModels { get; init; }
    public Dictionary<string, JsonElement>? ModelDefaults { get; init; }
    public Dictionary<string, Dictionary<string, TierLimitDto?>>? TierQuotas { get; init; }
    public LimitsDto? Limits { get; init; }
    public CooldownConfigDto? Cooldown { get; init; }
    public DownloadsConfigDto? Downloads { get; init; }
    public CatalogsConfigDto? Catalogs { get; init; }
    public ProxyPoolConfigDto? ProxyPool { get; init; }
    public LoggingConfigDto? Logging { get; init; }
    public string? AdminKey { get; init; }
    public List<string>? AdminOrigins { get; init; }
    public List<string>? ApiOrigins { get; init; }
    public bool? AdminHttpEnabled { get; init; }
}

public sealed record ConfigViewDto
{
    public GatewayConfigDto Config { get; init; } = new();
    public GatewayConfigDto? SavedConfig { get; init; }
    public string ConfigFile { get; init; } = string.Empty;
    public bool RestartRequired { get; init; }
}

public sealed record ConfigValidateRequest
{
    public JsonElement Patch { get; init; }
}

public sealed record ConfigPatchRequest
{
    public JsonElement Patch { get; init; }
    public bool? ConfirmRemoteLockout { get; init; }
}

public sealed record ConfigSavedDto
{
    public bool Saved { get; init; }
    public bool Applied { get; init; }
    public bool RestartRequired { get; init; }
}

public sealed record BackendEventCountDto
{
    public long Total { get; init; }
    public long Last7Days { get; init; }
    public long Today { get; init; }
    public long LastAt { get; init; }
}

public sealed record BackendEventsDto
{
    public long? Since { get; init; }
    public Dictionary<string, Dictionary<string, BackendEventCountDto>>? Backends { get; init; }
}

public sealed record BrowserFingerprintDiagnosticsDto
{
    public ulong Seed { get; init; }
    public string Platform { get; init; } = string.Empty;
    public string Timezone { get; init; } = string.Empty;
    public string Locale { get; init; } = string.Empty;
}

public sealed record BrowserProxyDiagnosticsDto
{
    public string Mode { get; init; } = "none";

    [JsonPropertyName("relayError")]
    public string? RelayError { get; init; }
}

public sealed record BrowserDiagnosticsDto
{
    public string? Status { get; init; }
    public string? Phase { get; init; }

    [JsonPropertyName("bridgeSource")]
    public string? BridgeSource { get; init; }

    [JsonPropertyName("bridgeSha256")]
    public string? BridgeSha256 { get; init; }

    public bool? Running { get; init; }

    [JsonPropertyName("isolatedContext")]
    public bool? IsolatedContext { get; init; }

    [JsonPropertyName("templateCaptured")]
    public bool? TemplateCaptured { get; init; }

    [JsonPropertyName("modelDiscovery")]
    public string? ModelDiscovery { get; init; }

    [JsonPropertyName("chunkBytes")]
    public long? ChunkBytes { get; init; }

    [JsonPropertyName("cookieRefresh")]
    public string? CookieRefresh { get; init; }

    public BrowserFingerprintDiagnosticsDto? Fingerprint { get; init; }
    public BrowserProxyDiagnosticsDto? Proxy { get; init; }
}

public sealed record RuntimeFpgenDto
{
    public string Tag { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string State { get; init; } = string.Empty;
}

public sealed record RuntimeCamoufoxDto
{
    public string Source { get; init; } = string.Empty;
    public string? Pinned { get; init; }
    public string? State { get; init; }
    public bool SetupNeeded { get; init; }
}

public sealed record RuntimeSpidermonkeyDto
{
    public bool Available { get; init; }
    public string State { get; init; } = string.Empty;
    public bool SetupNeeded { get; init; }
}

public sealed record RuntimeDiagnosticsDto
{
    public string? BuildMode { get; init; }
    public bool BrowserConfigured { get; init; }
    public bool BrowserExists { get; init; }
    public List<string>? BackendsNeeded { get; init; }
    public RuntimeFpgenDto? FpgenModel { get; init; }
    public RuntimeCamoufoxDto? Camoufox { get; init; }
    public RuntimeSpidermonkeyDto? Spidermonkey { get; init; }
}

public sealed record ProxyPoolDiagnosticsDto
{
    public bool Enabled { get; init; }
    public string FailoverPolicy { get; init; } = "strict";
    public int Count { get; init; }
    public int EnabledCount { get; init; }
    public int HealthyCount { get; init; }
    public int UnhealthyCount { get; init; }
}

public sealed record DebugLoggingStateDto
{
    public bool Active { get; init; }
    public long StartedAtMs { get; init; }
    public long ExpiresAtMs { get; init; }
    public long DurationSeconds { get; init; }
    public long RemainingSeconds { get; init; }
    public string EffectiveLevel { get; init; } = string.Empty;
    public string ConfiguredLevel { get; init; } = string.Empty;
    public string EffectiveHttpAudit { get; init; } = string.Empty;
    public string ConfiguredHttpAudit { get; init; } = string.Empty;
}

public sealed record DebugLoggingRequest
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DurationMinutes { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DurationSeconds { get; init; }
}

public sealed record DebugLoggingChangedEventDto
{
    public bool Active { get; init; }
    public long StartedAtMs { get; init; }
    public long ExpiresAtMs { get; init; }
    public long DurationSeconds { get; init; }
    public long RemainingSeconds { get; init; }
    public string EffectiveLevel { get; init; } = string.Empty;
    public string ConfiguredLevel { get; init; } = string.Empty;
    public string EffectiveHttpAudit { get; init; } = string.Empty;
    public string ConfiguredHttpAudit { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;

    public DebugLoggingStateDto ToState() => new()
    {
        Active = Active,
        StartedAtMs = StartedAtMs,
        ExpiresAtMs = ExpiresAtMs,
        DurationSeconds = DurationSeconds,
        RemainingSeconds = RemainingSeconds,
        EffectiveLevel = EffectiveLevel,
        ConfiguredLevel = ConfiguredLevel,
        EffectiveHttpAudit = EffectiveHttpAudit,
        ConfiguredHttpAudit = ConfiguredHttpAudit,
    };
}

public sealed record DiagnosticsSummaryDto
{
    public string? Version { get; init; }
    public string? BuildMode { get; init; }
    public StatusDto? Status { get; init; }
    public BrowserDiagnosticsDto? Browser { get; init; }
    public BackendEventsDto? Events { get; init; }
    public RuntimeDiagnosticsDto? Runtime { get; init; }
    public ProxyPoolDiagnosticsDto? ProxyPool { get; init; }
    public DebugLoggingStateDto? DebugLogging { get; init; }
}
