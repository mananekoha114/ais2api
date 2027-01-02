// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// In-memory ACP gateway that answers every read-only RPC used by the client pages with synthetic,
/// privacy-safe data (<c>example.com</c> addresses and <c>demo</c> identifiers only), so screenshots
/// show realistic, fully populated pages without touching a real gateway or real accounts. Names
/// follow the current <see cref="Locale"/> language. Shared with the screenshot tool.
/// </summary>
internal sealed class SyntheticGateway : IAsyncDisposable
{
    /// <summary>Neutral install paths the demo data reports; the screenshot tool uses them as its platform paths.</summary>
    public const string SyntheticAppDir = @"C:\ais2api";
    public const string SyntheticDataDir = @"C:\ais2api\data";
    public const string SyntheticConfigFile = @"C:\ais2api\config.json";

    private static readonly AcpJsonContext Json = AcpJsonContext.Default;

    private readonly MockAcpServer _server;
    private readonly ConcurrentDictionary<string, byte> _unhandled = new(StringComparer.Ordinal);
    private readonly long _nowS;
    private readonly long _nowMs;

    private SyntheticGateway(DuplexPipeAcpTransport client, DuplexPipeAcpTransport server, DateTimeOffset now)
    {
        ClientTransport = client;
        _nowS = now.ToUnixTimeSeconds();
        _nowMs = now.ToUnixTimeMilliseconds();
        _server = new MockAcpServer(server, HandleAsync);
    }

    public DuplexPipeAcpTransport ClientTransport { get; }

    /// <summary>RPC methods the pages called that have no synthetic answer yet (answered with an empty object).</summary>
    public IReadOnlyCollection<string> UnhandledMethods => [.. _unhandled.Keys.Order(StringComparer.Ordinal)];

    /// <summary>Whether the saved configuration waits for a restart (the keys and config pages show a banner).</summary>
    public bool RestartRequired { get; set; }

    /// <summary>
    /// Raw log files served through <c>logs.sources</c> and <c>logs.read</c> by id, with their Unix
    /// write time; while empty, <c>logs.sources</c> answers with the demo list.
    /// </summary>
    public ConcurrentDictionary<string, (byte[] Content, long Modified)> RawLogs { get; } = new(StringComparer.Ordinal);

    /// <summary>How many <c>logs.read</c> calls asked for a raw log.</summary>
    public int RawLogReads => Volatile.Read(ref _rawLogReads);

    private int _rawLogReads;

    private readonly object _debugLoggingGate = new();
    private DebugLoggingStateDto _debugLogging = new()
    {
        Active = false,
        StartedAtMs = 0,
        ExpiresAtMs = 0,
        DurationSeconds = 0,
        RemainingSeconds = 0,
        EffectiveLevel = "info",
        ConfiguredLevel = "info",
        EffectiveHttpAudit = "errors",
        ConfiguredHttpAudit = "errors",
    };

    public DebugLoggingStateDto DebugLoggingState
    {
        get
        {
            lock (_debugLoggingGate)
            {
                return _debugLogging;
            }
        }
        set
        {
            lock (_debugLoggingGate)
            {
                _debugLogging = value;
            }
        }
    }

    public Task PushEventAsync<TPayload>(string topic, TPayload payload, System.Text.Json.Serialization.Metadata.JsonTypeInfo<TPayload> typeInfo) =>
        _server.PushEventAsync(topic, payload, typeInfo);

    public static async Task<SyntheticGateway> StartAsync()
    {
        (DuplexPipeAcpTransport client, DuplexPipeAcpTransport server) = DuplexPipeAcpTransport.CreatePair("ipc");
        var gateway = new SyntheticGateway(client, server, DateTimeOffset.UtcNow);
        await gateway._server.StartAsync().ConfigureAwait(false);
        return gateway;
    }

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    /// <summary>A journal page in the same shape as a <c>logs.tail</c> stream chunk.</summary>
    public byte[] BuildJournalChunk() =>
        JsonSerializer.SerializeToUtf8Bytes(ReadJournalLog(null), Json.LogPageDto);

    private string[] BuildJournalRecordJsonLines() =>
    [
        $$"""{"timestamp":{{_nowS - 7380}},"level":"info","event":"listening","bind":"127.0.0.1","port":18451,"version":"0.3.0"}""",
        $$"""{"timestamp":{{_nowS - 7320}},"level":"info","event":"maintenance_started","task":"model_discovery"}""",
        $$"""{"timestamp":{{_nowS - 7290}},"level":"info","event":"maintenance_done","task":"model_discovery","models":6}""",
        $$"""{"timestamp":{{_nowS - 3605}},"level":"warn","event":"account_failure","account_id":"demo-03","model":"gemini-3.1-pro-preview","status":429,"cooldown_seconds":6000}""",
        $$"""{"timestamp":{{_nowS - 3020}},"level":"info","event":"http_request","request_id":"req-demo-7f32","method":"POST","route":"/v1/responses","status":200,"elapsed_ms":980}""",
        $$"""{"timestamp":{{_nowS - 2400}},"level":"info","event":"generation","request_id":"req-demo-7f33","account_id":"demo-01","model":"gemini-3.8-flash","backend":"spidermonkey","ttft_ms":290,"input_tokens":22100,"output_tokens":1480,"thought_tokens":820,"elapsed_ms":6480,"finish_reason":"MAX_TOKENS"}""",
        $$"""{"timestamp":{{_nowS - 2390}},"level":"warn","event":"generation_parameters_ignored","request_id":"req-demo-7f33","parameters":"logit_bias"}""",
        $$"""{"timestamp":{{_nowS - 1795}},"level":"info","event":"generation_attempt","request_id":"req-demo-7f34","account_id":"demo-02","model":"gemini-3.1-pro-preview","backend":"camoufox","attempt":2}""",
        $$"""{"timestamp":{{_nowS - 1790}},"level":"info","event":"generation","request_id":"req-demo-7f34","account_id":"demo-02","model":"gemini-3.1-pro-preview","backend":"camoufox","ttft_ms":2100,"input_tokens":28600,"output_tokens":1290,"elapsed_ms":11840,"finish_reason":"STOP"}""",
        $$"""{"timestamp":{{_nowS - 960}},"level":"warn","event":"session_recovery","request_id":"req-demo-7f36","account_id":"demo-04","backend":"camoufox","reason":"permission_denied"}""",
        $$"""{"timestamp":{{_nowS - 955}},"level":"warn","event":"generation_attempt_failed","request_id":"req-demo-7f36","account_id":"demo-04","model":"gemini-3.8-flash","backend":"camoufox","attempt":2,"status":403,"code":"permission_denied","rpc_code":7,"action":"session_rebuild","elapsed_ms":4200}""",
        $$"""{"timestamp":{{_nowS - 950}},"level":"error","event":"browser_failure","request_id":"req-demo-7f36","account_id":"demo-04","backend":"camoufox","error":"page crashed while waiting for the response"}""",
        $$"""{"timestamp":{{_nowS - 600}},"level":"info","event":"cookie_import","account_id":"demo-06","accounts":1}""",
        $$"""{"timestamp":{{_nowS - 120}},"level":"info","event":"http_request","method":"POST","route":"/v1/messages","status":200,"elapsed_ms":1840}""",
        $$"""{"timestamp":{{_nowS - 30}},"level":"info","event":"http_request","method":"GET","route":"/v1/models","status":200,"elapsed_ms":4}""",
    ];

    private async Task<AcpRpcResponseEnvelope?> HandleAsync(
        string method,
        JsonElement? parameters,
        uint sid,
        DuplexPipeAcpTransport transport)
    {
        if (method == AcpMethods.LogsTail)
        {
            string? source = ReadString(parameters, "source");
            byte[] chunk = !string.IsNullOrEmpty(source) && RawLogs.ContainsKey(source)
                ? JsonSerializer.SerializeToUtf8Bytes(ReadRawLog(source, parameters), Json.RawLogPageDto)
                : string.IsNullOrEmpty(source) || string.Equals(source, "journal", StringComparison.OrdinalIgnoreCase)
                    ? JsonSerializer.SerializeToUtf8Bytes(ReadJournalLog(parameters), Json.LogPageDto)
                    : JsonSerializer.SerializeToUtf8Bytes(new RawLogPageDto
                    {
                        Source = source,
                        Cursor = ReadString(parameters, "cursor") ?? "0",
                        NextCursor = "64",
                        HasMore = false,
                        Encoding = "base64",
                        Data = Convert.ToBase64String("2026-12-08 09:59:58 INFO started\n2026-12-08 10:00:00 WARN slow upstream\n"u8.ToArray()),
                    }, Json.RawLogPageDto);

            await transport.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, sid, chunk)).ConfigureAwait(false);
            return null;
        }

        return Handle(method, parameters);
    }

    private AcpRpcResponseEnvelope Handle(string method, JsonElement? parameters) => method switch
    {
        AcpMethods.DomainStatus => MockAcpServer.Ok(Status(), Json.StatusDto),
        AcpMethods.QueueSnapshot => MockAcpServer.Ok(Queue(), Json.QueueSnapshotDto),
        AcpMethods.DiagnosticsSummary => MockAcpServer.Ok(Diagnostics(), Json.DiagnosticsSummaryDto),
        AcpMethods.DiagnosticsDebugLogging => HandleDebugLogging(parameters),
        AcpMethods.ProxiesStatus => MockAcpServer.Ok(ProxyPoolStatus(), Json.ProxyPoolStatusDto),
        AcpMethods.ProxiesCheck => MockAcpServer.Ok(ProxyPoolStatus(), Json.ProxyPoolStatusDto),
        AcpMethods.AccountsList => MockAcpServer.Ok(AccountsList(), Json.AccountsListResponse),
        AcpMethods.AccountsActive => MockAcpServer.Ok(Rotation(), Json.RotationDto),
        AcpMethods.AccountsFingerprint => MockAcpServer.Ok(Fingerprint(ReadString(parameters, "id")), Json.FingerprintViewDto),
        AcpMethods.ModelsCatalog => MockAcpServer.Ok(Catalog(), Json.ModelCatalogDto),
        AcpMethods.KeysList => MockAcpServer.Ok(Keys(), Json.KeyListDto),
        AcpMethods.KeysCreate => MockAcpServer.Ok(CreatedKey(ReadString(parameters, "name")), Json.KeyCreatedDto),
        AcpMethods.ConfigGet => MockAcpServer.Ok(Config(), Json.ConfigViewDto),
        AcpMethods.UsageSummary => MockAcpServer.Ok(UsageSummary(), Json.UsageSummaryDto),
        AcpMethods.UsageRequests => MockAcpServer.Ok(RequestPage(), Json.RequestPageDto),
        AcpMethods.UsageTimeseries => MockAcpServer.Ok(UsageTimeseries(parameters), Json.UsageTimeseriesDto),
        AcpMethods.UsageRequest => MockAcpServer.Ok(RequestDetail(ReadString(parameters, "id")), Json.RequestDetailDto),
        AcpMethods.PricingStatus => MockAcpServer.Ok(Pricing(), Json.PriceStatusDto),
        AcpMethods.QuotasStatus => MockAcpServer.Ok(Quotas(), Json.QuotaStatusDto),
        AcpMethods.LogsSources => MockAcpServer.Ok(RawLogs.IsEmpty ? LogSources() : RawLogSources(), Json.LogSourcesResponse),
        AcpMethods.LogsRead when ReadString(parameters, "source") is { } source && RawLogs.ContainsKey(source) =>
            MockAcpServer.Ok(ReadRawLog(source, parameters), Json.RawLogPageDto),
        AcpMethods.LogsRead => MockAcpServer.Ok(ReadJournalLog(parameters), Json.LogPageDto),
        AcpMethods.DiagnosticsExport => MockAcpServer.OkJson(DiagnosticsReport()),
        AcpMethods.EventsSubscribe => MockAcpServer.Ok(
            new EventsSubscriptionResponse { Subscribed = ReadStrings(parameters, "topics") },
            Json.EventsSubscriptionResponse),
        _ => Unhandled(method),
    };

    private AcpRpcResponseEnvelope Unhandled(string method)
    {
        _unhandled.TryAdd(method, 0);
        return MockAcpServer.OkJson("{}");
    }

    private static string? ReadString(JsonElement? parameters, string name) =>
        parameters is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long? ReadLong(JsonElement? parameters, string name) =>
        parameters is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : null;

    private static List<string> ReadStrings(JsonElement? parameters, string name) =>
        parameters is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(static e => e.ValueKind == JsonValueKind.String).Select(static e => e.GetString()!)]
            : [];

    private AcpRpcResponseEnvelope HandleDebugLogging(JsonElement? parameters)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } p || !p.TryGetProperty("enabled", out JsonElement enabledEl))
        {
            return MockAcpServer.Ok(DebugLoggingState, Json.DebugLoggingStateDto);
        }

        bool enabled = enabledEl.ValueKind == JsonValueKind.True;
        bool hasMinutes = p.TryGetProperty("duration_minutes", out JsonElement minsEl) && minsEl.ValueKind != JsonValueKind.Null;
        bool hasSeconds = p.TryGetProperty("duration_seconds", out JsonElement secsEl) && secsEl.ValueKind != JsonValueKind.Null;

        if (!enabled)
        {
            if (p.TryGetProperty("duration_minutes", out _) || p.TryGetProperty("duration_seconds", out _))
            {
                return MockAcpServer.Error("invalid_request", "duration_minutes and duration_seconds are not allowed when enabled is false");
            }

            DebugLoggingStateDto disabled = new()
            {
                Active = false,
                StartedAtMs = 0,
                ExpiresAtMs = 0,
                DurationSeconds = 0,
                RemainingSeconds = 0,
                EffectiveLevel = "info",
                ConfiguredLevel = "info",
                EffectiveHttpAudit = "errors",
                ConfiguredHttpAudit = "errors",
            };
            DebugLoggingState = disabled;
            return MockAcpServer.Ok(disabled, Json.DebugLoggingStateDto);
        }

        long durationSeconds = hasSeconds
            ? secsEl.GetInt64()
            : hasMinutes
                ? minsEl.GetInt64() * 60
                : 600;
        DebugLoggingStateDto active = new()
        {
            Active = true,
            StartedAtMs = _nowMs,
            ExpiresAtMs = _nowMs + (durationSeconds * 1000),
            DurationSeconds = durationSeconds,
            RemainingSeconds = durationSeconds,
            EffectiveLevel = "debug",
            ConfiguredLevel = "info",
            EffectiveHttpAudit = "all",
            ConfiguredHttpAudit = "errors",
        };
        DebugLoggingState = active;
        return MockAcpServer.Ok(active, Json.DebugLoggingStateDto);
    }

    private StatusDto Status()
    {
        DebugLoggingStateDto dbg = DebugLoggingState;
        return new StatusDto
        {
            Running = true,
            Ready = true,
            Version = "0.2.0",
            BuildMode = "release",
            LoggingHealthy = true,
            PendingLogs = 0,
            UptimeSeconds = (2 * 86400) + (3 * 3600) + (17 * 60),
            Active = true,
            ActiveGenerationAccountId = "demo-01",
            Queued = 2,
            Connections = 3,
            DebugLoggingActive = dbg.Active,
            DebugLoggingRemainingSeconds = dbg.RemainingSeconds,
        };
    }

    private static QueueSnapshotDto Queue() => new()
    {
        Active = new QueueActiveRequestDto
        {
            RequestId = "req-demo-7f3a",
            Endpoint = "chat_completions",
            Model = "models/gemini-3.8-flash",
            Stream = true,
            AccountId = "demo-01",
            Backend = "spidermonkey",
            Attempt = 1,
            Round = 1,
            QueuedMs = 120,
            ElapsedMs = 4200,
            FirstTokenMs = 380,
            ProducedTokens = 642,
            TokensPerSecond = 168.4,
            ProducedBytes = 2900,
        },
        Queued =
        [
            new QueueWaitingRequestDto { RequestId = "req-demo-7f3b", Endpoint = "messages", Model = "gemini-3.1-pro-preview", Stream = true, WaitMs = 1300 },
            new QueueWaitingRequestDto { RequestId = "req-demo-7f3c", Endpoint = "responses", Model = "gemini-3.1-flash-lite", Stream = false, WaitMs = 450 },
        ],
    };

    private DiagnosticsSummaryDto Diagnostics() => new()
    {
        Version = "0.2.0",
        BuildMode = "release",
        Status = Status(),
        Browser = new BrowserDiagnosticsDto
        {
            Status = "gateway_ready",
            Phase = "idle",
            BridgeSource = "embedded",
            Running = true,
            IsolatedContext = true,
            TemplateCaptured = true,
            ModelDiscovery = "live_rpc",
            ChunkBytes = 32768,
            CookieRefresh = "saved",
            Fingerprint = new BrowserFingerprintDiagnosticsDto { Seed = 1001, Platform = "windows", Timezone = "America/Los_Angeles", Locale = "en-US" },
            Proxy = new BrowserProxyDiagnosticsDto { Mode = "none" },
        },
        Events = new BackendEventsDto
        {
            Since = _nowS - (30 * 86400),
            Backends = new Dictionary<string, Dictionary<string, BackendEventCountDto>>(StringComparer.Ordinal)
            {
                ["spidermonkey"] = new(StringComparer.Ordinal)
                {
                    ["permission_denied"] = new() { Total = 4, Last7Days = 1, Today = 0, LastAt = _nowS - (2 * 86400) },
                    ["session_rebuild"] = new() { Total = 3, Last7Days = 1, Today = 0, LastAt = _nowS - (2 * 86400) },
                },
                ["camoufox"] = new(StringComparer.Ordinal)
                {
                    ["browser_restart"] = new() { Total = 2, Last7Days = 2, Today = 1, LastAt = _nowS - 950 },
                    ["backend_switch"] = new() { Total = 1, Last7Days = 1, Today = 1, LastAt = _nowS - 960 },
                },
            },
        },
        Runtime = new RuntimeDiagnosticsDto
        {
            BuildMode = "release",
            BrowserConfigured = true,
            BrowserExists = true,
            BackendsNeeded = [],
            FpgenModel = new RuntimeFpgenDto { Tag = "model-2/2026", Source = "embedded", State = "installed" },
            Camoufox = new RuntimeCamoufoxDto { Source = "bundle", Pinned = "158.0.1-beta.41", State = "installed", SetupNeeded = false },
            Spidermonkey = new RuntimeSpidermonkeyDto { Available = true, State = "ready", SetupNeeded = false },
        },
        ProxyPool = new ProxyPoolDiagnosticsDto
        {
            Enabled = true,
            FailoverPolicy = "sticky_failover",
            Count = 2,
            EnabledCount = 2,
            HealthyCount = 1,
            UnhealthyCount = 1,
        },
        DebugLogging = DebugLoggingState,
    };

    private ProxyPoolStatusDto ProxyPoolStatus() => new()
    {
        Enabled = true,
        FailoverPolicy = "sticky_failover",
        HealthCheckIntervalSeconds = 300,
        Proxies =
        [
            new ProxyNodeStatusDto
            {
                Id = "us-west",
                Name = Locale.T("美西节点", "US West"),
                UrlRedacted = "socks5://***@us-west.proxy.example.com:1080",
                HasCredentials = true,
                Enabled = true,
                Relay = true,
                Status = "healthy",
                ConsecutiveFailures = 0,
                LastCheckedAt = _nowS - 60,
                LastSuccessAt = _nowS - 60,
                LastLatencyMs = 84,
                UnhealthyUntil = 0,
                LastError = string.Empty,
                BoundAccounts = 2,
            },
            new ProxyNodeStatusDto
            {
                Id = "eu-central",
                Name = Locale.T("欧洲节点", "EU Central"),
                UrlRedacted = "http://eu-central.proxy.example.com:8080",
                HasCredentials = false,
                Enabled = true,
                Relay = null,
                Status = "unhealthy",
                ConsecutiveFailures = 3,
                LastCheckedAt = _nowS - 45,
                LastSuccessAt = _nowS - 900,
                LastLatencyMs = 0,
                UnhealthyUntil = _nowS + 255,
                LastError = "connection timed out",
                BoundAccounts = 1,
            },
        ],
    };

    private List<AccountDto> Accounts() =>
    [
        new AccountDto
        {
            Id = "demo-01",
            Name = Locale.T("主力账号", "Main"),
            Email = "demo-01@example.com",
            AuthUser = "0",
            Backend = "auto",
            EffectiveBackend = "spidermonkey",
            BenefitTier = "pro",
            BenefitTierAt = _nowS - 3600,
            ProxyId = "us-west",
            ProxyPinned = true,
            EffectiveProxyId = "us-west",
            ProxyStatus = "healthy",
            Fingerprint = new AccountFingerprintSummaryDto { Seed = 1001, Timezone = "America/Los_Angeles", Locale = "en-US" },
            DailyUsage =
            [
                new DailyUsageDto { Model = "gemini-3.8-flash", Requests = 412, Tokens = 6_820_000, RequestLimit = 1500, TokenLimit = 30_000_000 },
                new DailyUsageDto { Model = "gemini-3.1-pro-preview", Requests = 38, Tokens = 1_240_000, RequestLimit = 100, TokenLimit = 6_000_000 },
            ],
        },
        new AccountDto
        {
            Id = "demo-02",
            Name = Locale.T("备用 A", "Backup A"),
            Email = "demo-02@example.com",
            AuthUser = "0",
            Backend = "camoufox",
            EffectiveBackend = "camoufox",
            BenefitTier = "free",
            BenefitTierAt = _nowS - 7200,
            ProxyId = "eu-central",
            ProxyPinned = false,
            EffectiveProxyId = "us-west",
            ProxyStatus = "healthy",
            Fingerprint = new AccountFingerprintSummaryDto { Seed = 1002, Timezone = "Europe/Berlin", Locale = "de-DE" },
            DailyUsage =
            [
                new DailyUsageDto { Model = "gemini-3.8-flash", Requests = 18, Tokens = 410_000, RequestLimit = 20, TokenLimit = 1_000_000 },
                new DailyUsageDto { Model = "gemini-3.1-pro-preview", Requests = 5, Tokens = 260_000, RequestLimit = 5, TokenLimit = 250_000, Exhausted = true },
            ],
        },
        new AccountDto
        {
            Id = "demo-03",
            Name = Locale.T("备用 B", "Backup B"),
            Email = "demo-03@example.com",
            AuthUser = "1",
            Backend = "spidermonkey",
            EffectiveBackend = "spidermonkey",
            BenefitTier = "plus",
            BenefitTierAt = _nowS - 86400,
            ProxyId = "direct",
            ProxyPinned = true,
            EffectiveProxyId = "direct",
            ProxyStatus = "direct",
            Fingerprint = new AccountFingerprintSummaryDto { Seed = 1003, Timezone = "Asia/Tokyo", Locale = "ja-JP" },
            Failures =
            [
                new CooldownDto { Model = "gemini-3.1-pro-preview", Until = _nowS + 2400, Count = 2, Kind = "rate_limit" },
                new CooldownDto { Model = "gemini-3.8-flash", Until = _nowS + 720, Count = 1, Kind = "rate_limit" },
            ],
            DailyUsage =
            [
                new DailyUsageDto { Model = "gemini-3.8-flash", Requests = 9, Tokens = 180_000, RequestLimit = 20, TokenLimit = 1_000_000 },
            ],
        },
        new AccountDto
        {
            Id = "demo-04",
            Name = Locale.T("团队账号", "Team"),
            Email = "demo-04@example.com",
            AuthUser = "0",
            Backend = "auto",
            EffectiveBackend = "camoufox",
            BackendSwitchedUntil = _nowS + (5 * 3600),
            BenefitTier = "ultra",
            BenefitTierAt = _nowS - 600,
            ProxyId = "global",
            ProxyPinned = true,
            EffectiveProxyId = "global",
            ProxyStatus = "global",
            Fingerprint = new AccountFingerprintSummaryDto { Seed = 1004, Timezone = "America/New_York", Locale = "en-US" },
            Failures =
            [
                new CooldownDto { Model = "*", Until = _nowS + 1080, Count = 1, Kind = "permission" },
            ],
        },
        new AccountDto
        {
            Id = "demo-05",
            Name = Locale.T("旧账号", "Old account"),
            Email = "demo-05@example.com",
            AuthUser = "0",
            Backend = "auto",
            Expired = true,
            ProxyId = string.Empty,
            ProxyPinned = false,
            EffectiveProxyId = string.Empty,
            ProxyStatus = "unassigned",
            Fingerprint = new AccountFingerprintSummaryDto { Seed = 1005, Timezone = "Europe/London", Locale = "en-GB" },
        },
        new AccountDto
        {
            Id = "demo-06",
            Name = Locale.T("测试账号", "Test account"),
            Email = "demo-06@example.com",
            AuthUser = "2",
            Backend = "spidermonkey",
            Disabled = true,
            BenefitTier = "free",
            BenefitTierAt = _nowS - (3 * 86400),
            ProxyId = "removed-node",
            ProxyPinned = true,
            EffectiveProxyId = string.Empty,
            ProxyStatus = "missing",
            Fingerprint = new AccountFingerprintSummaryDto { Seed = 1006, Timezone = "Australia/Sydney", Locale = "en-AU" },
        },
    ];

    private long NextQuotaReset()
    {
        // Daily quotas reset at midnight Pacific time; an approximation is enough for synthetic data.
        DateTimeOffset pacificNow = DateTimeOffset.FromUnixTimeSeconds(_nowS).ToOffset(TimeSpan.FromHours(-8));
        DateTimeOffset nextMidnight = new DateTimeOffset(pacificNow.Date, pacificNow.Offset).AddDays(1);
        return nextMidnight.ToUnixTimeSeconds();
    }

    private AccountsListResponse AccountsList() => new()
    {
        Accounts = Accounts(),
        PreferredAccountId = "demo-01",
        NextAccountId = "demo-02",
        ActiveGenerationAccountId = "demo-01",
        QuotaResetsAt = NextQuotaReset(),
    };

    private RotationDto Rotation() => new()
    {
        PreferredAccountId = "demo-01",
        NextAccountId = "demo-02",
        ActiveGenerationAccountId = "demo-01",
        Accounts = Accounts(),
        QuotaResetsAt = NextQuotaReset(),
    };

    private FingerprintViewDto Fingerprint(string? accountId)
    {
        AccountDto account = Accounts().FirstOrDefault(a => a.Id == accountId) ?? Accounts()[0];
        return new FingerprintViewDto
        {
            Seed = account.Fingerprint?.Seed ?? 1001,
            Platform = "windows",
            Backend = account.Backend ?? "auto",
            EffectiveBackend = account.EffectiveBackend ?? account.Backend ?? "spidermonkey",
            BackendSwitchedUntil = account.BackendSwitchedUntil,
            Identity = "firefox",
            FirefoxIdentitySaved = true,
            SpidermonkeyAvailable = true,
            Timezone = account.Fingerprint?.Timezone ?? string.Empty,
            Locale = account.Fingerprint?.Locale ?? string.Empty,
            EffectiveTimezone = account.Fingerprint?.Timezone ?? "America/Los_Angeles",
            EffectiveLocale = account.Fingerprint?.Locale ?? "en-US",
            HostTimezone = "America/Los_Angeles",
            HostLocale = "en-US",
        };
    }

    private ModelCatalogDto Catalog() => new()
    {
        Source = "discovered",
        AccountId = "demo-01",
        SavedAt = _nowS - 7290,
        Models =
        [
            Model("gemini-3.8-flash", "Gemini 3.8 Flash", "Fast multimodal model for everyday tasks.", 1_048_576, 65_536),
            Model("gemini-3.1-pro-preview", "Gemini 3.1 Pro Preview", "Most capable model for complex reasoning and coding.", 1_048_576, 65_536),
            Model("gemini-3.1-flash-lite", "Gemini 3.1 Flash-Lite", "Lowest latency and cost for high-volume tasks.", 1_048_576, 65_536),
            Model("gemini-3.6-flash", "Gemini 3.6 Flash", "Balanced speed and quality.", 1_048_576, 65_536),
            Model("gemini-3.1-flash-image", "Gemini 3.1 Flash Image", "Image generation and editing.", 65_536, 32_768),
            Model("gemini-2.5-pro", "Gemini 2.5 Pro", "Previous generation reasoning model.", 1_048_576, 65_536),
        ],
    };

    private static ModelDto Model(string id, string displayName, string description, long input, long output) => new()
    {
        Name = $"models/{id}",
        DisplayName = displayName,
        Description = description,
        Source = "discovered",
        InputTokenLimit = input,
        OutputTokenLimit = output,
        SupportedGenerationMethods = ["generateContent", "streamGenerateContent", "countTokens"],
    };

    private KeyListDto Keys() => new()
    {
        Source = "managed",
        Configured = true,
        ConfigKeyConfigured = false,
        Keys =
        [
            new KeyDto { Id = "key-demo-01", Name = Locale.T("桌面聊天客户端", "Desktop chat client"), Created = _nowS - (21 * 86400), Source = "managed" },
            new KeyDto { Id = "key-demo-02", Name = Locale.T("命令行编程助手", "Command-line coding assistant"), Created = _nowS - (6 * 86400), Source = "managed" },
            new KeyDto { Id = "key-demo-03", Name = Locale.T("自动化脚本", "Automation scripts"), Created = _nowS - 7200, Source = "managed" },
        ],
    };

    private KeyCreatedDto CreatedKey(string? name) => new()
    {
        Id = "key-demo-04",
        Name = string.IsNullOrWhiteSpace(name) ? "demo" : name,
        Secret = "sk-ais-demo-7f3c9a1e5b2d4f6a8c0e1b3d5f7a9c2e",
        Created = _nowS,
    };

    private ConfigViewDto Config()
    {
        var config = new GatewayConfigDto
        {
            Version = 1,
            Bind = "127.0.0.1",
            Port = 18451,
            CookieImportMaxAccounts = 10,
            CookieImportTimeoutSeconds = 120,
            DataDir = SyntheticDataDir,
            BrowserExecutable = string.Empty,
            Proxy = string.Empty,
            BrowserProxyRelay = false,
            Headless = true,
            IgnoreUnsupportedParameters = true,
            SearchModelDropFunctions = true,
            ContinuationRetryEnabled = true,
            BrowserIdleSeconds = 900,
            NonstreamKeepaliveSeconds = 15,
            RequestRetentionDays = 30,
            ModelAliases = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["gpt-4o"] = "gemini-3.8-flash",
                ["claude-sonnet"] = "gemini-3.1-pro-preview",
            },
            Limits = new LimitsDto
            {
                RequestBytes = 32UL * 1024 * 1024,
                ObjectBytes = 64UL * 1024 * 1024,
                RelayBytes = 1UL * 1024 * 1024,
                QueueSize = 32,
                QueueSeconds = 300,
                ResponseHeaderSeconds = 120,
                GenerationSeconds = 900,
                StreamIdleSeconds = 120,
                MaxAttempts = 3,
                MaxContinuationRetries = 2,
            },
            AdminOrigins = [],
            AdminHttpEnabled = true,
            ProxyPool = new ProxyPoolConfigDto
            {
                Enabled = true,
                FailoverPolicy = "sticky_failover",
                HealthCheckIntervalSeconds = 300,
                HealthCheckTimeoutSeconds = 10,
                HealthCheckUrl = "https://www.gstatic.com/generate_204",
                FailureThreshold = 3,
                RecoverySeconds = 300,
                Proxies =
                [
                    new ProxyPoolEntryDto
                    {
                        Id = "us-west",
                        Name = Locale.T("美西节点", "US West"),
                        Url = "socks5://***@us-west.proxy.example.com:1080",
                        Enabled = true,
                        Relay = true,
                    },
                    new ProxyPoolEntryDto
                    {
                        Id = "eu-central",
                        Name = Locale.T("欧洲节点", "EU Central"),
                        Url = "http://eu-central.proxy.example.com:8080",
                        Enabled = true,
                        Relay = null,
                    },
                ],
            },
            Logging = new LoggingConfigDto
            {
                Level = "info",
                HttpAudit = "errors",
                RotateMb = 8,
                KeepFiles = 2,
                MirrorToServiceLog = false,
            },
        };

        return new ConfigViewDto
        {
            Config = config,
            SavedConfig = config,
            ConfigFile = SyntheticConfigFile,
            RestartRequired = RestartRequired,
        };
    }

    private static Dictionary<string, long> Tokens(long prompt, long output, long thoughts = 0, long cached = 0) => new(StringComparer.Ordinal)
    {
        ["promptTokenCount"] = prompt,
        ["candidatesTokenCount"] = output,
        ["thoughtsTokenCount"] = thoughts,
        ["cachedContentTokenCount"] = cached,
        ["totalTokenCount"] = prompt + output + thoughts,
    };

    /// <summary>
    /// Deterministic buckets of the requested span up to now: busy in the local daytime, quiet at
    /// night and a little different every slot, so "today" and "last 7 days" both look lived in.
    /// </summary>
    private UsageTimeseriesDto UsageTimeseries(JsonElement? parameters)
    {
        long from = ReadLong(parameters, "from_ms") ?? (_nowMs - 86_400_000);
        long to = Math.Min(ReadLong(parameters, "to_ms") ?? _nowMs, _nowMs);
        int seconds = (int)(ReadLong(parameters, "bucket_seconds") ?? 3600);
        long step = seconds * 1000L;
        var buckets = new List<UsageBucketDto>();
        for (long t = from - (from % step); t < to; t += step)
        {
            double hour = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(t), TimeZoneInfo.Local).TimeOfDay.TotalHours;
            double daylight = Math.Max(0, Math.Sin((hour - 7) / 15 * Math.PI)); // 07:00 to 22:00
            int variation = (int)(t / step * 7919 % 7);
            double weekday = 0.7 + (0.15 * (t / 86_400_000 * 3 % 5));
            long success = (long)Math.Round(daylight * weekday * (40 + (variation * 3)) * seconds / 3600);
            if (success == 0)
            {
                continue;
            }

            long failure = variation == 3 ? 1 : 0;
            buckets.Add(new UsageBucketDto
            {
                Start = t,
                Success = success,
                Failure = failure,
                Priced = success,
                Unpriced = failure,
                AmountNano = success * 2_600_000,
                KnownAmountNano = success * 2_600_000,
                Usage = Tokens(success * 11_600, success * 2_100),
            });
        }

        return new UsageTimeseriesDto
        {
            BucketSeconds = seconds,
            From = from,
            To = to,
            Since = _nowMs - (90L * 86400 * 1000),
            DetailSince = _nowMs - (30L * 86400 * 1000),
            Buckets = buckets,
        };
    }

    private UsageSummaryDto UsageSummary()
    {
        List<UsageGroupDto> records =
        [
            Group("demo-01", "gemini-3.8-flash", 1840, 12, Tokens(21_400_000, 3_900_000, 1_200_000, 6_100_000), 4_812_000_000),
            Group("demo-01", "gemini-3.1-pro-preview", 214, 6, Tokens(5_200_000, 980_000, 1_640_000, 900_000), 16_420_000_000),
            Group("demo-02", "gemini-3.8-flash", 386, 9, Tokens(3_100_000, 620_000, 140_000, 400_000), 702_000_000),
            Group("demo-02", "gemini-3.1-pro-preview", 41, 3, Tokens(980_000, 210_000, 330_000), 3_180_000_000),
            Group("demo-03", "gemini-3.1-flash-lite", 920, 4, Tokens(2_600_000, 410_000), 140_000_000),
            Group("demo-04", "gemini-3.8-flash", 133, 21, Tokens(1_400_000, 260_000, 52_000), 318_000_000),
        ];

        var totalUsage = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (UsageGroupDto record in records)
        {
            foreach ((string key, long value) in record.Usage)
            {
                totalUsage[key] = totalUsage.GetValueOrDefault(key) + value;
            }
        }

        return new UsageSummaryDto
        {
            Records = records,
            Totals = new UsageTotalDto
            {
                Success = records.Sum(static r => r.Success),
                Failure = records.Sum(static r => r.Failure),
                Priced = records.Sum(static r => r.Priced),
                Unpriced = records.Sum(static r => r.Unpriced),
                AmountNano = records.Sum(static r => r.AmountNano),
                KnownAmountNano = records.Sum(static r => r.KnownAmountNano),
                Usage = totalUsage,
            },
            Scope = "range",
            Since = _nowMs - (90L * 86400 * 1000),
            DetailSince = _nowMs - (30L * 86400 * 1000),
        };
    }

    private static UsageGroupDto Group(string account, string model, long success, long failure, Dictionary<string, long> usage, long amountNano) => new()
    {
        Account = account,
        Model = model,
        Success = success,
        Failure = failure,
        Priced = success,
        Unpriced = failure,
        AmountNano = amountNano,
        KnownAmountNano = amountNano,
        Usage = usage,
    };

    private List<RequestRecordDto> Requests()
    {
        (string Id, string Endpoint, string Model, string Account, string Status, int? Http, long AgoS, long? Ttft, long Duration, long Prompt, long Output, long Thoughts, long Nano, int Attempts, string Finish, string Error)[] rows =
        [
            ("req-demo-7f3a", "chat_completions", "gemini-3.8-flash", "demo-01", "running", null, 4, 380, 0, 18_420, 642, 0, 0, 1, "", ""),
            ("req-demo-7f39", "messages", "gemini-3.1-pro-preview", "demo-01", "succeeded", 200, 95, 1_420, 21_380, 41_200, 2_140, 3_820, 182_000_000, 1, "STOP", ""),
            ("req-demo-7f38", "chat_completions", "gemini-3.8-flash", "demo-01", "succeeded", 200, 260, 310, 3_920, 9_800, 512, 0, 4_100_000, 1, "STOP", ""),
            ("req-demo-7f37", "responses", "gemini-3.1-flash-lite", "demo-03", "succeeded", 200, 540, 190, 1_240, 2_400, 180, 0, 380_000, 1, "STOP", ""),
            ("req-demo-7f36", "messages", "gemini-3.8-flash", "demo-04", "failed", 503, 955, null, 31_200, 12_000, 0, 0, 0, 3, "", "browser adapter failed after session rebuild"),
            ("req-demo-7f35", "chat_completions", "gemini-3.8-flash", "demo-01", "cancelled", 499, 1_210, 420, 2_050, 7_400, 96, 0, 0, 1, "", "client disconnected"),
            ("req-demo-7f34", "chat_completions", "gemini-3.1-pro-preview", "demo-02", "succeeded", 200, 1_790, 2_100, 11_840, 28_600, 1_290, 2_410, 98_000_000, 2, "STOP", ""),
            ("req-demo-7f33", "chat_completions", "gemini-3.8-flash", "demo-01", "succeeded", 200, 2_400, 290, 6_480, 22_100, 1_480, 820, 12_600_000, 1, "MAX_TOKENS", ""),
            ("req-demo-7f32", "responses", "gemini-3.1-flash-lite", "demo-03", "succeeded", 200, 3_020, 170, 980, 1_900, 120, 0, 260_000, 1, "STOP", ""),
            ("req-demo-7f31", "chat_completions", "gemini-3.1-pro-preview", "demo-03", "failed", 429, 3_610, null, 640, 16_000, 0, 0, 0, 1, "", "rate limited by upstream"),
        ];

        return [.. rows.Select(r =>
        {
            long created = _nowMs - (r.AgoS * 1000);
            bool finished = r.Status != "running";
            return new RequestRecordDto
            {
                Id = r.Id,
                Endpoint = r.Endpoint,
                CreatedAt = created,
                EndedAt = finished ? created + r.Duration : null,
                Model = r.Model,
                RequestedModel = r.Model,
                Account = r.Account,
                Stream = r.Endpoint != "responses",
                Status = r.Status,
                HttpStatus = r.Http,
                GenerationCompleted = r.Status == "succeeded",
                DeliveryCompleted = r.Status == "succeeded",
                Error = r.Error,
                FinishReason = r.Finish,
                QueueMs = 40,
                FirstTokenMs = r.Ttft,
                GenerationMs = finished ? Math.Max(0, r.Duration - 40) : null,
                DurationMs = finished ? r.Duration : null,
                InitialPromptTokens = r.Prompt,
                Usage = r.Output > 0 ? Tokens(r.Prompt, r.Output, r.Thoughts) : [],
                Cost = r.Nano > 0
                    ? new RequestEstimateDto { Status = "priced", AmountNano = r.Nano, KnownAmountNano = r.Nano, Currency = "USD" }
                    : new RequestEstimateDto { Status = "unpriced", Reason = finished ? "missing_usage" : "pending", Currency = "USD" },
                AttemptCount = r.Attempts,
            };
        })];
    }

    private RequestPageDto RequestPage()
    {
        List<RequestRecordDto> records = Requests();
        return new RequestPageDto
        {
            Records = records,
            Total = records.Count,
            Snapshot = _nowMs,
            NextCursor = null,
            Since = _nowMs - (90L * 86400 * 1000),
            DetailSince = _nowMs - (30L * 86400 * 1000),
        };
    }

    private RequestDetailDto RequestDetail(string? id)
    {
        RequestRecordDto r = Requests().FirstOrDefault(x => x.Id == id) ?? Requests()[1];
        return new RequestDetailDto
        {
            Id = r.Id,
            Endpoint = r.Endpoint,
            CreatedAt = r.CreatedAt,
            EndedAt = r.EndedAt,
            Model = r.Model,
            RequestedModel = r.RequestedModel,
            Account = r.Account,
            Stream = r.Stream,
            Status = r.Status,
            HttpStatus = r.HttpStatus,
            GenerationCompleted = r.GenerationCompleted,
            DeliveryCompleted = r.DeliveryCompleted,
            Error = r.Error,
            FinishReason = r.FinishReason,
            QueueMs = r.QueueMs,
            FirstTokenMs = r.FirstTokenMs,
            GenerationMs = r.GenerationMs,
            DurationMs = r.DurationMs,
            InitialPromptTokens = r.InitialPromptTokens,
            Usage = r.Usage,
            Cost = r.Cost,
            Settings = JsonSerializer.Deserialize("""{"temperature":0.7,"top_p":0.95,"max_output_tokens":8192,"thinking":"medium"}""", Json.DictionaryStringJsonElement)!,
            Attempts = Attempts(r),
        };
    }

    /// <summary>
    /// Runs of a request: one for most, a continuation after MAX_TOKENS for succeeded requests with two
    /// runs, and retries that all failed (unpriced, usage missing) for failed requests with several.
    /// </summary>
    private static List<RequestAttemptDto> Attempts(RequestRecordDto r)
    {
        int count = Math.Max(1, r.AttemptCount);
        if (count == 1)
        {
            return
            [
                new RequestAttemptDto
                {
                    Kind = "initial",
                    Account = r.Account,
                    StartedAt = r.CreatedAt,
                    EndedAt = r.EndedAt,
                    Completed = r.GenerationCompleted,
                    FinishReason = r.FinishReason,
                    Error = r.Error,
                    Usage = r.Usage,
                    Cost = new RequestCostDto { Status = r.Cost.Status, Reason = r.Cost.Reason, AmountNano = r.Cost.AmountNano, Currency = "USD" },
                },
            ];
        }

        long started = r.CreatedAt;
        long step = Math.Max(1, (r.DurationMs ?? 1000) / count);
        var attempts = new List<RequestAttemptDto>(count);
        if (r.Status == "failed")
        {
            string[] errors = ["browser session expired", "page reload timed out"];
            for (int i = 0; i < count; i++)
            {
                attempts.Add(new RequestAttemptDto
                {
                    Kind = i == 0 ? "initial" : "retry",
                    Account = r.Account,
                    StartedAt = started + (i * step),
                    EndedAt = started + ((i + 1) * step),
                    Completed = false,
                    Error = i == count - 1 ? r.Error : errors[i % errors.Length],
                    Cost = new RequestCostDto { Status = "unpriced", Reason = "missing_usage", Currency = "USD" },
                });
            }

            return attempts;
        }

        long half = (r.Cost.AmountNano ?? 0) / 2;
        for (int i = 0; i < count; i++)
        {
            bool last = i == count - 1;
            attempts.Add(new RequestAttemptDto
            {
                Kind = i == 0 ? "initial" : "continuation",
                Account = r.Account,
                StartedAt = started + (i * step),
                EndedAt = started + ((i + 1) * step),
                Completed = last,
                FinishReason = last ? r.FinishReason : "MAX_TOKENS",
                Usage = r.Usage.ToDictionary(static kv => kv.Key, kv => kv.Value / count, StringComparer.Ordinal),
                Cost = new RequestCostDto { Status = "priced", AmountNano = last ? (r.Cost.AmountNano ?? 0) - (half * (count - 1)) : half, Currency = "USD" },
            });
        }

        return attempts;
    }

    private PriceStatusDto Pricing() => new()
    {
        Currency = "USD",
        Sources =
        [
            new PriceSourceDto
            {
                Source = "google",
                Url = "https://aistudio.google.com/docs/pricing.md",
                FetchedAt = _nowS - (5 * 3600),
                AttemptedAt = _nowS - (5 * 3600),
                Models = 25,
                PublishedAt = "2026-11-16",
            },
        ],
    };

    private QuotaStatusDto Quotas() => new()
    {
        Source = new QuotaSourceDto
        {
            Url = "https://aistudio.google.com/docs/rate-limits.md",
            FetchedAt = _nowS - (5 * 3600),
            AttemptedAt = _nowS - (5 * 3600),
            PublishedAt = "2026-11-16",
            Models = 3,
        },
        Models = new Dictionary<string, QuotaModelEntryDto>(StringComparer.Ordinal)
        {
            ["gemini-3.8-flash"] = new()
            {
                Tiers = new Dictionary<string, TierLimitDto?>(StringComparer.Ordinal)
                {
                    ["free"] = new TierLimitDto { Requests = 20, Tokens = 1_000_000 },
                    ["pro"] = new TierLimitDto { Requests = 1500, Tokens = 30_000_000 },
                    ["ultra"] = new TierLimitDto { Requests = 5000, Tokens = 100_000_000 },
                },
            },
            ["gemini-3.1-pro-preview"] = new()
            {
                Tiers = new Dictionary<string, TierLimitDto?>(StringComparer.Ordinal)
                {
                    ["free"] = new TierLimitDto { Requests = 5, Tokens = 250_000 },
                    ["pro"] = new TierLimitDto { Requests = 100, Tokens = 6_000_000 },
                    ["ultra"] = new TierLimitDto { Requests = 500, Tokens = 30_000_000 },
                },
            },
            ["gemini-3.1-flash-lite"] = new()
            {
                Tiers = new Dictionary<string, TierLimitDto?>(StringComparer.Ordinal)
                {
                    ["free"] = new TierLimitDto { Requests = 1000, Tokens = 10_000_000 },
                    ["pro"] = null,
                },
            },
        },
    };

    private LogSourcesResponse RawLogSources() => new()
    {
        Sources = [.. RawLogs.OrderBy(static p => p.Key, StringComparer.Ordinal)
            .Select(static p => new LogSourceDto
            {
                Id = p.Key,
                Bytes = (ulong)p.Value.Content.Length,
                Modified = p.Value.Modified,
                Kind = InferLogSourceKind(p.Key),
            })],
    };

    private static string InferLogSourceKind(string id) =>
        string.Equals(id, "management", StringComparison.OrdinalIgnoreCase) ? "raw_journal"
        : id.StartsWith("browser", StringComparison.OrdinalIgnoreCase) ? "browser"
        : "service";

    private LogPageDto ReadJournalLog(JsonElement? parameters)
    {
        string[] rawRecords = BuildJournalRecordJsonLines();
        List<JournalEntryDto> all = [.. rawRecords.Select((record, index) => new JournalEntryDto
        {
            Cursor = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Record = JsonSerializer.Deserialize(record, Json.DictionaryStringJsonElement)!,
        })];

        string? cursor = ReadString(parameters, "cursor");
        long? tail = ReadLong(parameters, "tail");
        long? limit = ReadLong(parameters, "limit");
        string? minLevel = ReadString(parameters, "min_level");
        string? events = ReadString(parameters, "events");
        string? requestId = ReadString(parameters, "request_id");
        string? accountId = ReadString(parameters, "account_id");
        string? query = ReadString(parameters, "q");

        HashSet<string>? eventSet = !string.IsNullOrWhiteSpace(events)
            ? new HashSet<string>(events.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal)
            : null;

        IEnumerable<JournalEntryDto> filtered = all.Where(entry =>
        {
            if (!string.IsNullOrEmpty(requestId) &&
                !string.Equals(ReadDictString(entry.Record, "request_id"), requestId, StringComparison.Ordinal))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(accountId))
            {
                string acc = ReadDictString(entry.Record, "account_id");
                if (string.IsNullOrEmpty(acc))
                {
                    acc = ReadDictString(entry.Record, "account");
                }

                if (!string.Equals(acc, accountId, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            if (eventSet is not null && !eventSet.Contains(ReadDictString(entry.Record, "event")))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(minLevel) && LevelRank(ReadDictString(entry.Record, "level")) < LevelRank(minLevel))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(query))
            {
                string raw = JsonSerializer.Serialize(entry.Record, Json.DictionaryStringJsonElement);
                if (!raw.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        });

        List<JournalEntryDto> matched;
        if (tail is > 0 && string.IsNullOrEmpty(cursor))
        {
            List<JournalEntryDto> list = [.. filtered];
            int take = (int)Math.Min(tail.Value, list.Count);
            matched = list.GetRange(list.Count - take, take);
        }
        else
        {
            int from = int.TryParse(cursor, System.Globalization.CultureInfo.InvariantCulture, out int c) ? c : 0;
            matched = [.. filtered.Where(e => int.Parse(e.Cursor, System.Globalization.CultureInfo.InvariantCulture) > from)];
            if (limit is > 0 && matched.Count > limit.Value)
            {
                matched = matched.GetRange(0, (int)limit.Value);
            }
        }

        return new LogPageDto
        {
            Entries = matched,
            NextCursor = all.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            HasMore = false,
            OldestCursor = matched.Count > 0 ? matched[0].Cursor : null,
        };
    }

    private static string ReadDictString(Dictionary<string, JsonElement> record, string key) =>
        record.TryGetValue(key, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : string.Empty;

    private static int LevelRank(string level) => level.ToLowerInvariant() switch
    {
        "debug" => 0,
        "info" => 1,
        "warn" or "warning" => 2,
        "error" => 3,
        _ => 1,
    };

    /// <summary>One chunk of a raw log, up to 48 KiB from the cursor or tail_bytes, the way the gateway reads it.</summary>
    private RawLogPageDto ReadRawLog(string source, JsonElement? parameters)
    {
        Interlocked.Increment(ref _rawLogReads);
        byte[] content = RawLogs[source].Content;
        string? cursor = ReadString(parameters, "cursor");
        long? tailBytes = ReadLong(parameters, "tail_bytes");
        int offset;
        bool truncatedHead = false;
        if (tailBytes is > 0 && string.IsNullOrEmpty(cursor))
        {
            offset = (int)Math.Max(0, content.Length - tailBytes.Value);
            if (offset > 0)
            {
                truncatedHead = true;
                int nl = Array.IndexOf(content, (byte)'\n', offset);
                offset = nl >= 0 && nl + 1 < content.Length ? nl + 1 : offset;
            }
        }
        else
        {
            offset = (int)Math.Min(long.Parse(cursor ?? "0", System.Globalization.CultureInfo.InvariantCulture), content.Length);
        }

        int count = Math.Min(49152, content.Length - offset);
        int next = offset + count;
        return new RawLogPageDto
        {
            Source = source,
            Cursor = offset.ToString(System.Globalization.CultureInfo.InvariantCulture),
            NextCursor = next.ToString(System.Globalization.CultureInfo.InvariantCulture),
            HasMore = next < content.Length,
            Encoding = "base64",
            Data = Convert.ToBase64String(content, offset, count),
            TruncatedHead = truncatedHead,
        };
    }

    /// <summary>An allowlisted report in the gateway's format 2: demo accounts, recent failures and a short timeline.</summary>
    private string DiagnosticsReport() => $$"""
        {"report":"ais2api-diagnostics","format":2,"generated_at":{{_nowS}},"version":"0.2.0","build_mode":"release",
         "platform":"windows-x64","service":{"running":true,"ready":true},"runtime":{"browser_backend":"auto"},
         "browser":{"status":"ready"},"config":{},"events":{},
         "accounts":[
          {"label":"account-1","expired":false,"cooldowns":[]},
          {"label":"account-2","expired":true,"cooldowns":[]},
          {"label":"account-3","expired":false,"cooldowns":[{"scope":"model","model":"gemini-3.1-pro-preview","kind":"quota","until":{{_nowS + 3600}}}]}],
         "recent":[
          {"timestamp":{{_nowS - 3605}},"event":"account_failure","status":429,"model":"gemini-3.1-pro-preview","account":"account-3"},
          {"timestamp":{{_nowS - 950}},"event":"browser_failure","code":"page_crashed","account":"account-3"}],
         "timeline":[
          {"event":"listening","timestamp":{{_nowS - 7380}}},
          {"event":"generation","timestamp":{{_nowS - 2400}},"stream":true,"account":"account-1","request":"r1"},
          {"event":"browser_failure","timestamp":{{_nowS - 950}},"code":"page_crashed","account":"account-3","request":"r2"}],
         "logs":[]}
        """;

    private static LogSourcesResponse LogSources() => new()
    {
        Sources =
        [
            new LogSourceDto { Id = "journal" },
            new LogSourceDto { Id = "service.log", Bytes = 1_245_184, Kind = "service" },
            new LogSourceDto { Id = "service.1.log", Bytes = 5_242_880, Kind = "service" },
        ],
    };
}
