// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Xunit;

namespace Ais2Api.Acp.Tests;

public sealed class AcpSerializationAndAuthTests
{
    [Fact]
    public void HmacAuth_ComputesDeterministicLowerHexVectorAndVerifies()
    {
        const string adminKey = "s3cr3t-admin-key-2026";
        const string serverNonce = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const long serverTime = 1764345600L;
        const string clientNonce = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

        string signingInput = AcpHmacAuth.BuildSigningInput(serverNonce, serverTime, clientNonce);
        Assert.Equal($"{serverNonce}:1764345600:{clientNonce}", signingInput);

        string expected = Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(adminKey), Encoding.ASCII.GetBytes(signingInput)));
        string actual = AcpHmacAuth.ComputeHmacHex(adminKey, serverNonce, serverTime, clientNonce);

        Assert.Equal(64, actual.Length);
        Assert.Equal(expected, actual);
        Assert.True(AcpHmacAuth.VerifyHmacHex(adminKey, serverNonce, serverTime, clientNonce, actual));
        Assert.False(AcpHmacAuth.VerifyHmacHex("wrong-key", serverNonce, serverTime, clientNonce, actual));
        Assert.False(AcpHmacAuth.VerifyHmacHex(adminKey, serverNonce, serverTime + 1, clientNonce, actual));

        string randomNonce = AcpHmacAuth.GenerateNonceHex();
        Assert.Equal(64, randomNonce.Length);
        Assert.Equal(randomNonce.ToLowerInvariant(), randomNonce);
    }

    [Fact]
    public void AcpJsonContext_RoundtripsCriticalDtosWithExactFieldNamesAndInt64Precision()
    {
        // Preserves exact 64-bit signed & unsigned integers (archived test_json_models parity).
        var account = new AccountDto
        {
            Id = "test-account-01",
            Name = "Demo Account",
            Email = "user@example.com",
            Backend = "auto",
            EffectiveBackend = "spidermonkey",
            BackendSwitchedUntil = 1800003600L,
            BenefitTier = "pro",
            Fingerprint = new AccountFingerprintSummaryDto
            {
                Seed = 18446744073709551615UL, // ulong.MaxValue
                Timezone = "America/Los_Angeles",
                Locale = "en-US",
            },
            Failures =
            [
                new CooldownDto { Model = "*", Until = long.MaxValue, Count = 2, Kind = "permission" },
            ],
            DailyUsage =
            [
                new DailyUsageDto { Model = "gemini-3.1-flash-lite", Requests = 12, Tokens = 250000, RequestLimit = 50, TokenLimit = 15000000, Exhausted = false },
            ],
        };

        string accountJson = JsonSerializer.Serialize(account, AcpJsonContext.Default.AccountDto);
        Assert.Contains("\"effective_backend\":\"spidermonkey\"", accountJson);
        Assert.Contains("\"benefit_tier\":\"pro\"", accountJson);
        Assert.Contains("18446744073709551615", accountJson);
        Assert.Contains(long.MaxValue.ToString(), accountJson);

        AccountDto? decodedAccount = JsonSerializer.Deserialize(accountJson, AcpJsonContext.Default.AccountDto);
        Assert.NotNull(decodedAccount);
        Assert.Equal(ulong.MaxValue, decodedAccount.Fingerprint!.Seed);
        Assert.Equal(long.MaxValue, decodedAccount.Failures![0].Until);

        // Preserves camelCase Google/browser diagnostic properties.
        var model = new ModelDto
        {
            Name = "models/gemini-3.1-flash-lite",
            DisplayName = "Gemini 3.1 Flash Lite",
            InputTokenLimit = 1048576,
            OutputTokenLimit = 65536,
            SupportedGenerationMethods = ["generateContent"],
        };
        string modelJson = JsonSerializer.Serialize(model, AcpJsonContext.Default.ModelDto);
        Assert.Contains("\"displayName\":\"Gemini 3.1 Flash Lite\"", modelJson);
        Assert.Contains("\"inputTokenLimit\":1048576", modelJson);
        Assert.Contains("\"supportedGenerationMethods\":[\"generateContent\"]", modelJson);

        var browserDiag = new BrowserDiagnosticsDto
        {
            Status = "gateway_ready",
            BridgeSource = "embedded",
            IsolatedContext = true,
            TemplateCaptured = true,
            ModelDiscovery = "live_rpc",
            CookieRefresh = "saved",
            Proxy = new BrowserProxyDiagnosticsDto { Mode = "relay", RelayError = "timeout" },
        };
        string browserJson = JsonSerializer.Serialize(browserDiag, AcpJsonContext.Default.BrowserDiagnosticsDto);
        Assert.Contains("\"bridgeSource\":\"embedded\"", browserJson);
        Assert.Contains("\"cookieRefresh\":\"saved\"", browserJson);
        Assert.Contains("\"relayError\":\"timeout\"", browserJson);

        // Config includes admin_http_enabled, response_header_seconds, cooldown, downloads, catalogs, and new limits.
        var cfg = new GatewayConfigDto
        {
            Bind = "127.0.0.1",
            Port = 18451,
            AdminHttpEnabled = false,
            DefaultAccountBackend = "spidermonkey",
            ApiOrigins = ["*", "https://chat.example.com:8443"],
            ExposeSearchVariants = false,
            DefaultSafetyThreshold = "BLOCK_ONLY_HIGH",
            BackendFailoverSeconds = 3600,
            NonstreamKeepaliveSeconds = 15,
            Limits = new LimitsDto
            {
                RequestBytes = 67108864,
                ResponseHeaderSeconds = 30,
                MaxConnections = 64,
                HttpReadSeconds = 45,
                AdmissionMemoryBytes = 268435456,
                ToolRegistrySize = 8192,
                MaxContinuationRetries = 0,
            },
            Cooldown = new CooldownConfigDto
            {
                Enabled = false,
                RateLimitMinuteSeconds = 45,
                RateLimitModelSeconds = 15,
                RateLimitDaySeconds = 90,
                DailyResetCooldownEnabled = false,
                PermissionSeconds = 180,
                AuthSeconds = 240,
                TermsSeconds = 7200,
                RespectRetryAfter = false,
                ProbeIntervalSeconds = 10,
                CongestionWindowSeconds = 25,
            },
            Downloads = new DownloadsConfigDto { GithubMirror = "https://mirror.example.com/{url}" },
            Catalogs = new CatalogsConfigDto
            {
                PricingUrl = "",
                QuotaUrl = "http://127.0.0.1:8080/quota.json",
            },
        };
        string cfgJson = JsonSerializer.Serialize(cfg, AcpJsonContext.Default.GatewayConfigDto);
        Assert.Contains("\"admin_http_enabled\":false", cfgJson);
        Assert.Contains("\"default_account_backend\":\"spidermonkey\"", cfgJson);
        Assert.Contains("\"api_origins\":[\"*\",\"https://chat.example.com:8443\"]", cfgJson);
        Assert.Contains("\"expose_search_variants\":false", cfgJson);
        Assert.Contains("\"default_safety_threshold\":\"BLOCK_ONLY_HIGH\"", cfgJson);
        Assert.Contains("\"backend_failover_seconds\":3600", cfgJson);
        Assert.Contains("\"response_header_seconds\":30", cfgJson);
        Assert.Contains("\"max_connections\":64", cfgJson);
        Assert.Contains("\"http_read_seconds\":45", cfgJson);
        Assert.Contains("\"admission_memory_bytes\":268435456", cfgJson);
        Assert.Contains("\"tool_registry_size\":8192", cfgJson);
        Assert.Contains("\"max_continuation_retries\":0", cfgJson);
        Assert.Contains("\"cooldown\":{", cfgJson);
        Assert.Contains("\"enabled\":false", cfgJson);
        Assert.Contains("\"rate_limit_minute_seconds\":45", cfgJson);
        Assert.Contains("\"rate_limit_model_seconds\":15", cfgJson);
        Assert.Contains("\"rate_limit_day_seconds\":90", cfgJson);
        Assert.Contains("\"daily_reset_cooldown_enabled\":false", cfgJson);
        Assert.Contains("\"permission_seconds\":180", cfgJson);
        Assert.Contains("\"auth_seconds\":240", cfgJson);
        Assert.Contains("\"terms_seconds\":7200", cfgJson);
        Assert.Contains("\"respect_retry_after\":false", cfgJson);
        Assert.Contains("\"probe_interval_seconds\":10", cfgJson);
        Assert.Contains("\"congestion_window_seconds\":25", cfgJson);
        Assert.Contains("\"downloads\":{\"github_mirror\":\"https://mirror.example.com/{url}\"}", cfgJson);
        Assert.Contains("\"catalogs\":{\"pricing_url\":\"\",\"quota_url\":\"http://127.0.0.1:8080/quota.json\"}", cfgJson);
        GatewayConfigDto? decodedCfg = JsonSerializer.Deserialize(cfgJson, AcpJsonContext.Default.GatewayConfigDto);
        Assert.False(decodedCfg!.AdminHttpEnabled);
        Assert.Equal("spidermonkey", decodedCfg.DefaultAccountBackend);
        Assert.Equal(["*", "https://chat.example.com:8443"], decodedCfg.ApiOrigins);
        Assert.False(decodedCfg.ExposeSearchVariants);
        Assert.Equal("BLOCK_ONLY_HIGH", decodedCfg.DefaultSafetyThreshold);
        Assert.Equal(3600, decodedCfg.BackendFailoverSeconds);
        Assert.Equal(30, decodedCfg.Limits!.ResponseHeaderSeconds);
        Assert.Equal(64, decodedCfg.Limits.MaxConnections);
        Assert.Equal(45, decodedCfg.Limits.HttpReadSeconds);
        Assert.Equal(268435456UL, decodedCfg.Limits.AdmissionMemoryBytes);
        Assert.Equal(8192, decodedCfg.Limits.ToolRegistrySize);
        Assert.Equal(0, decodedCfg.Limits.MaxContinuationRetries);
        Assert.NotNull(decodedCfg.Cooldown);
        Assert.False(decodedCfg.Cooldown!.Enabled);
        Assert.Equal(45, decodedCfg.Cooldown.RateLimitMinuteSeconds);
        Assert.Equal(15, decodedCfg.Cooldown.RateLimitModelSeconds);
        Assert.Equal(90, decodedCfg.Cooldown.RateLimitDaySeconds);
        Assert.False(decodedCfg.Cooldown.DailyResetCooldownEnabled);
        Assert.Equal(180, decodedCfg.Cooldown.PermissionSeconds);
        Assert.Equal(240, decodedCfg.Cooldown.AuthSeconds);
        Assert.Equal(7200, decodedCfg.Cooldown.TermsSeconds);
        Assert.False(decodedCfg.Cooldown.RespectRetryAfter);
        Assert.Equal(10, decodedCfg.Cooldown.ProbeIntervalSeconds);
        Assert.Equal(25, decodedCfg.Cooldown.CongestionWindowSeconds);
        Assert.Equal("https://mirror.example.com/{url}", decodedCfg.Downloads!.GithubMirror);
        Assert.Equal("", decodedCfg.Catalogs!.PricingUrl);
        Assert.Equal("http://127.0.0.1:8080/quota.json", decodedCfg.Catalogs.QuotaUrl);

        // PriceStatusDto and QuotaStatusDto roundtrip top-level and source-level offline flags.
        var priceStatus = new PriceStatusDto
        {
            Offline = true,
            Sources = [new PriceSourceDto { Source = "gemini", Embedded = true, Offline = true }],
        };
        string priceJson = JsonSerializer.Serialize(priceStatus, AcpJsonContext.Default.PriceStatusDto);
        Assert.Contains("\"offline\":true", priceJson);
        PriceStatusDto? decodedPrice = JsonSerializer.Deserialize(priceJson, AcpJsonContext.Default.PriceStatusDto);
        Assert.True(decodedPrice!.Offline);
        Assert.True(decodedPrice.Sources[0].Offline);

        var quotaStatus = new QuotaStatusDto
        {
            Offline = true,
            Source = new QuotaSourceDto { Embedded = true, Offline = true },
        };
        string quotaJson = JsonSerializer.Serialize(quotaStatus, AcpJsonContext.Default.QuotaStatusDto);
        Assert.Contains("\"offline\":true", quotaJson);
        QuotaStatusDto? decodedQuota = JsonSerializer.Deserialize(quotaJson, AcpJsonContext.Default.QuotaStatusDto);
        Assert.True(decodedQuota!.Offline);
        Assert.True(decodedQuota.Source.Offline);

        // Queue snapshot & Vault document roundtrip.
        var queue = new QueueSnapshotDto
        {
            Active = new QueueActiveRequestDto
            {
                RequestId = "req-42",
                Kind = "generation",
                Endpoint = "chat_completions",
                Model = "gemini-3.1-flash-lite",
                Stream = true,
                AccountId = "test-account-01",
                Backend = "spidermonkey",
                Attempt = 1,
                Round = 1,
                FirstTokenMs = 120,
                ProducedTokens = 45,
                TokensPerSecond = 32.5,
            },
            Queued =
            [
                new QueueWaitingRequestDto { RequestId = "req-43", Endpoint = "messages", Model = "gemini-3.1-flash-lite", Stream = false, WaitMs = 80 },
            ],
        };
        string queueJson = JsonSerializer.Serialize(queue, AcpJsonContext.Default.QueueSnapshotDto);
        QueueSnapshotDto? decodedQueue = JsonSerializer.Deserialize(queueJson, AcpJsonContext.Default.QueueSnapshotDto);
        Assert.Equal("req-42", decodedQueue!.Active!.RequestId);
        Assert.Single(decodedQueue.Queued);

        // DiagnosticsSummaryDto with snake_case runtime summary roundtrip.
        var diagnostics = new DiagnosticsSummaryDto
        {
            Version = "0.2.0",
            BuildMode = "release",
            Runtime = new RuntimeDiagnosticsDto
            {
                BuildMode = "release",
                BrowserConfigured = true,
                BrowserExists = true,
                BackendsNeeded = [],
                FpgenModel = new RuntimeFpgenDto
                {
                    Tag = "model-2/2026",
                    Source = "embedded",
                    State = "installed",
                },
                Camoufox = new RuntimeCamoufoxDto
                {
                    Source = "bundle",
                    Pinned = "158.0.1-beta.41",
                    State = "installed",
                    SetupNeeded = false,
                },
                Spidermonkey = new RuntimeSpidermonkeyDto
                {
                    Available = true,
                    State = "ready",
                    SetupNeeded = false,
                },
            },
        };

        string diagJson = JsonSerializer.Serialize(diagnostics, AcpJsonContext.Default.DiagnosticsSummaryDto);
        Assert.Contains("\"build_mode\":\"release\"", diagJson);
        Assert.Contains("\"browser_configured\":true", diagJson);
        Assert.Contains("\"browser_exists\":true", diagJson);
        Assert.Contains("\"backends_needed\":[]", diagJson);
        Assert.Contains("\"fpgen_model\":{\"tag\":\"model-2/2026\",\"source\":\"embedded\",\"state\":\"installed\"}", diagJson);
        Assert.Contains("\"camoufox\":{\"source\":\"bundle\",\"pinned\":\"158.0.1-beta.41\",\"state\":\"installed\",\"setup_needed\":false}", diagJson);
        Assert.Contains("\"spidermonkey\":{\"available\":true,\"state\":\"ready\",\"setup_needed\":false}", diagJson);

        DiagnosticsSummaryDto? decodedDiag = JsonSerializer.Deserialize(diagJson, AcpJsonContext.Default.DiagnosticsSummaryDto);
        Assert.NotNull(decodedDiag?.Runtime);
        Assert.Equal("0.2.0", decodedDiag.Version);
        Assert.Equal("release", decodedDiag.BuildMode);
        Assert.True(decodedDiag.Runtime.BrowserExists);
        Assert.Equal("embedded", decodedDiag.Runtime.FpgenModel!.Source);
        Assert.Equal("bundle", decodedDiag.Runtime.Camoufox!.Source);
        Assert.Equal("158.0.1-beta.41", decodedDiag.Runtime.Camoufox.Pinned);
        Assert.True(decodedDiag.Runtime.Spidermonkey!.Available);
    }

    [Fact]
    public void EndpointResolver_PrefersEndpointJsonAndComputesDeterministicFallback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ais2api-acp-ep-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string testSid = "S-1-5-21-1000-2000-3000-1001";

            // Deterministic fallback matches trailing-separator and case normalization.
            string ep1 = AcpEndpointResolver.ComputeWindowsPipeEndpoint(tempDir, testSid);
            string ep2 = AcpEndpointResolver.ComputeWindowsPipeEndpoint(tempDir + Path.DirectorySeparatorChar, testSid);
            string ep3 = AcpEndpointResolver.ComputeWindowsPipeEndpoint(tempDir.ToUpperInvariant(), testSid);

            Assert.StartsWith(@"\\.\pipe\ais2api-acp-S-1-5-21-1000-2000-3000-1001-", ep1);
            Assert.Equal(ep1, ep2);
            Assert.Equal(ep1, ep3);
            Assert.Equal(ep1[@"\\.\pipe\".Length..], AcpEndpointResolver.ExtractWindowsPipeName(ep1));

            // Unix socket fallback.
            Assert.Equal(Path.Combine(tempDir, "acp.sock"), AcpEndpointResolver.ResolveUnixSocketPath(tempDir));

            // acp.endpoint.json takes priority over deterministic fallback.
            var discovery = new AcpEndpointDiscovery
            {
                Version = 2,
                Transport = "pipe",
                Endpoint = @"\\.\pipe\ais2api-acp-custom-override",
                Pid = 4242,
            };
            File.WriteAllBytes(
                Path.Combine(tempDir, AcpProtocolConstants.EndpointFileName),
                JsonSerializer.SerializeToUtf8Bytes(discovery, AcpJsonContext.Default.AcpEndpointDiscovery));

            Assert.Equal(
                @"\\.\pipe\ais2api-acp-custom-override",
                AcpEndpointResolver.ResolveWindowsPipeEndpoint(tempDir, testSid));

            if (OperatingSystem.IsWindows())
            {
                string actualSid = AcpEndpointResolver.GetCurrentWindowsUserSid();
                Assert.StartsWith("S-1-", actualSid);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LogDtos_SerializeSnakeCaseKeysAndOmitNullOptionalFields()
    {
        var source = new LogSourceDto
        {
            Id = "service",
            Bytes = 4096,
            Modified = 1764583200,
            Kind = "service",
        };
        string sourceJson = JsonSerializer.Serialize(source, AcpJsonContext.Default.LogSourceDto);
        Assert.Contains("\"id\":\"service\"", sourceJson);
        Assert.Contains("\"kind\":\"service\"", sourceJson);
        LogSourceDto? decodedSource = JsonSerializer.Deserialize(sourceJson, AcpJsonContext.Default.LogSourceDto);
        Assert.Equal("service", decodedSource!.Kind);

        var sparseRead = new LogsReadRequest { Source = string.Empty, Tail = 500 };
        string sparseReadJson = JsonSerializer.Serialize(sparseRead, AcpJsonContext.Default.LogsReadRequest);
        Assert.Contains("\"tail\":500", sparseReadJson);
        Assert.DoesNotContain("\"cursor\"", sparseReadJson);
        Assert.DoesNotContain("\"tail_bytes\"", sparseReadJson);
        Assert.DoesNotContain("\"min_level\"", sparseReadJson);
        Assert.DoesNotContain("\"events\"", sparseReadJson);
        Assert.DoesNotContain("\"request_id\"", sparseReadJson);
        Assert.DoesNotContain("\"account_id\"", sparseReadJson);
        Assert.DoesNotContain("\"q\"", sparseReadJson);

        var fullRead = new LogsReadRequest
        {
            Source = string.Empty,
            Limit = 500,
            Tail = 200,
            TailBytes = 262_144,
            MinLevel = "warn",
            Events = "generation,browser_failure",
            RequestId = "req-demo-1",
            AccountId = "acc-demo-1",
            Q = "timeout",
        };
        string fullReadJson = JsonSerializer.Serialize(fullRead, AcpJsonContext.Default.LogsReadRequest);
        Assert.Contains("\"tail\":200", fullReadJson);
        Assert.Contains("\"tail_bytes\":262144", fullReadJson);
        Assert.Contains("\"min_level\":\"warn\"", fullReadJson);
        Assert.Contains("\"events\":\"generation,browser_failure\"", fullReadJson);
        Assert.Contains("\"request_id\":\"req-demo-1\"", fullReadJson);
        Assert.Contains("\"account_id\":\"acc-demo-1\"", fullReadJson);
        Assert.Contains("\"q\":\"timeout\"", fullReadJson);

        var fullTail = new LogsTailRequest
        {
            Source = "service",
            Tail = 500,
            TailBytes = 262_144,
            MinLevel = "error",
            Events = "generation_attempt_failed",
            RequestId = "req-demo-2",
            AccountId = "acc-demo-2",
            Q = "code7",
        };
        string fullTailJson = JsonSerializer.Serialize(fullTail, AcpJsonContext.Default.LogsTailRequest);
        Assert.Contains("\"tail\":500", fullTailJson);
        Assert.Contains("\"tail_bytes\":262144", fullTailJson);
        Assert.Contains("\"min_level\":\"error\"", fullTailJson);
        Assert.Contains("\"events\":\"generation_attempt_failed\"", fullTailJson);
        Assert.Contains("\"request_id\":\"req-demo-2\"", fullTailJson);
        Assert.Contains("\"account_id\":\"acc-demo-2\"", fullTailJson);
        Assert.Contains("\"q\":\"code7\"", fullTailJson);

        var page = JsonSerializer.Deserialize(
            """{"entries":[],"next_cursor":"50","has_more":true,"oldest_cursor":"10"}""",
            AcpJsonContext.Default.LogPageDto);
        Assert.Equal("50", page!.NextCursor);
        Assert.Equal("10", page.OldestCursor);
        Assert.True(page.HasMore);

        var rawPage = JsonSerializer.Deserialize(
            """{"source":"service","cursor":"1024","next_cursor":"2048","has_more":false,"encoding":"base64","data":"","truncated_head":true}""",
            AcpJsonContext.Default.RawLogPageDto);
        Assert.True(rawPage!.TruncatedHead);
        Assert.Equal("2048", rawPage.NextCursor);
    }

    [Fact]
    public void WebSocketUriNormalization_ConvertsHttpAndAppendsDefaultPath()
    {
        Assert.Equal(
            "ws://127.0.0.1:18451/api/acp/v1",
            WebSocketAcpTransport.NormalizeWebSocketUri(new Uri("http://127.0.0.1:18451")).ToString());
        Assert.Equal(
            "wss://gateway.example.com:8443/api/acp/v1",
            WebSocketAcpTransport.NormalizeWebSocketUri(new Uri("https://gateway.example.com:8443/")).ToString());
        Assert.Equal(
            "wss://gateway.example.com/custom/acp",
            WebSocketAcpTransport.NormalizeWebSocketUri(new Uri("wss://gateway.example.com/custom/acp")).ToString());
    }

    [Fact]
    public void DefaultClientVersion_MatchesDirectoryBuildPropsAndHelloPayloadDefault()
    {
        string version = AcpProtocolConstants.DefaultClientVersion;
        Assert.False(string.IsNullOrWhiteSpace(version));
        Assert.NotEqual("0.0.0", version);
        Assert.NotEqual("0.2.0", version);
        Assert.DoesNotContain('+', version);

        var hello = new AcpHelloPayload();
        Assert.Equal(version, hello.ClientVersion);

        string? propsPath = FindClientDirectoryBuildProps();
        Assert.NotNull(propsPath);
        XDocument doc = XDocument.Load(propsPath);
        string? propsVersion = doc.Descendants("Version").FirstOrDefault()?.Value.Trim();
        Assert.False(string.IsNullOrWhiteSpace(propsVersion));
        Assert.Equal(propsVersion, version);
    }

    [Fact]
    public void ProxyPoolDtos_AndAccountProxyBinding_RoundtripExactSchemaContract()
    {
        Assert.Equal("domain.proxies.status", AcpMethods.ProxiesStatus);
        Assert.Equal("domain.proxies.check", AcpMethods.ProxiesCheck);

        // AccountUpdateRequest: null omits proxy_id; empty string explicitly unpins; non-empty pins.
        string nameOnlyJson = JsonSerializer.Serialize(
            new AccountUpdateRequest { Id = "acc-1", Name = "Renamed" },
            AcpJsonContext.Default.AccountUpdateRequest);
        Assert.Contains("\"name\":\"Renamed\"", nameOnlyJson);
        Assert.DoesNotContain("\"proxy_id\"", nameOnlyJson);

        string unpinJson = JsonSerializer.Serialize(
            new AccountUpdateRequest { Id = "acc-1", ProxyId = string.Empty },
            AcpJsonContext.Default.AccountUpdateRequest);
        Assert.Contains("\"proxy_id\":\"\"", unpinJson);

        string pinJson = JsonSerializer.Serialize(
            new AccountUpdateRequest { Id = "acc-1", ProxyId = "us-west" },
            AcpJsonContext.Default.AccountUpdateRequest);
        Assert.Contains("\"proxy_id\":\"us-west\"", pinJson);

        // AccountDto read-only proxy fields round-trip.
        const string accountWire = """
            {"id":"acc-1","name":"Demo","proxy_id":"us-west","proxy_pinned":true,"effective_proxy_id":"eu-central","proxy_status":"healthy"}
            """;
        AccountDto? account = JsonSerializer.Deserialize(accountWire, AcpJsonContext.Default.AccountDto);
        Assert.NotNull(account);
        Assert.Equal("us-west", account.ProxyId);
        Assert.True(account.ProxyPinned);
        Assert.Equal("eu-central", account.EffectiveProxyId);
        Assert.Equal("healthy", account.ProxyStatus);

        // ProxyPoolStatusDto with all 14 ProxyNodeStatusDto fields.
        const string statusWire = """
            {
              "enabled": true,
              "failover_policy": "sticky_failover",
              "health_check_interval_seconds": 300,
              "proxies": [
                {
                  "id": "us-west",
                  "name": "US West",
                  "url_redacted": "socks5://***@us-west.proxy.example.com:1080",
                  "has_credentials": true,
                  "enabled": true,
                  "relay": null,
                  "status": "healthy",
                  "consecutive_failures": 0,
                  "last_checked_at": 1764345600,
                  "last_success_at": 1764345599,
                  "last_latency_ms": 84,
                  "unhealthy_until": 0,
                  "last_error": "",
                  "bound_accounts": 3
                }
              ]
            }
            """;
        ProxyPoolStatusDto? status = JsonSerializer.Deserialize(statusWire, AcpJsonContext.Default.ProxyPoolStatusDto);
        Assert.NotNull(status);
        Assert.True(status.Enabled);
        Assert.Equal("sticky_failover", status.FailoverPolicy);
        Assert.Equal(300, status.HealthCheckIntervalSeconds);
        ProxyNodeStatusDto node = Assert.Single(status.Proxies);
        Assert.Equal("us-west", node.Id);
        Assert.Equal("US West", node.Name);
        Assert.Equal("socks5://***@us-west.proxy.example.com:1080", node.UrlRedacted);
        Assert.True(node.HasCredentials);
        Assert.True(node.Enabled);
        Assert.Null(node.Relay);
        Assert.Equal("healthy", node.Status);
        Assert.Equal(0, node.ConsecutiveFailures);
        Assert.Equal(1764345600L, node.LastCheckedAt);
        Assert.Equal(1764345599L, node.LastSuccessAt);
        Assert.Equal(84L, node.LastLatencyMs);
        Assert.Equal(0L, node.UnhealthyUntil);
        Assert.Equal(string.Empty, node.LastError);
        Assert.Equal(3, node.BoundAccounts);

        // ProxyPoolConfigDto preserves explicit relay: null in JSON.
        var poolCfg = new ProxyPoolConfigDto
        {
            Enabled = true,
            FailoverPolicy = "strict",
            HealthCheckIntervalSeconds = 120,
            HealthCheckTimeoutSeconds = 15,
            HealthCheckUrl = "https://www.gstatic.com/generate_204",
            FailureThreshold = 4,
            RecoverySeconds = 600,
            Proxies =
            [
                new ProxyPoolEntryDto
                {
                    Id = "node-1",
                    Name = "Node 1",
                    Url = "http://proxy.example.com:8080",
                    Enabled = true,
                    Relay = null,
                },
            ],
        };
        string poolJson = JsonSerializer.Serialize(poolCfg, AcpJsonContext.Default.ProxyPoolConfigDto);
        Assert.Contains("\"relay\":null", poolJson);
        Assert.Contains("\"failover_policy\":\"strict\"", poolJson);

        // DiagnosticsSummaryDto proxy_pool section.
        const string diagWire = """
            {"version":"0.3.0","proxy_pool":{"enabled":true,"failover_policy":"strict","count":3,"enabled_count":2,"healthy_count":1,"unhealthy_count":1}}
            """;
        DiagnosticsSummaryDto? diag = JsonSerializer.Deserialize(diagWire, AcpJsonContext.Default.DiagnosticsSummaryDto);
        Assert.NotNull(diag?.ProxyPool);
        Assert.True(diag!.ProxyPool!.Enabled);
        Assert.Equal("strict", diag.ProxyPool.FailoverPolicy);
        Assert.Equal(3, diag.ProxyPool.Count);
        Assert.Equal(2, diag.ProxyPool.EnabledCount);
        Assert.Equal(1, diag.ProxyPool.HealthyCount);
        Assert.Equal(1, diag.ProxyPool.UnhealthyCount);

        // ProxyCheckRequest omits proxy_id when null and includes it when set.
        Assert.DoesNotContain("proxy_id", JsonSerializer.Serialize(new ProxyCheckRequest(), AcpJsonContext.Default.ProxyCheckRequest));
        Assert.Contains("\"proxy_id\":\"us-west\"", JsonSerializer.Serialize(new ProxyCheckRequest { ProxyId = "us-west" }, AcpJsonContext.Default.ProxyCheckRequest));
    }

    [Fact]
    public void LoggingConfigAndDebugLoggingDtos_RoundTripAndOmitNullDurations()
    {
        Assert.Equal("domain.diagnostics.debug_logging", AcpMethods.DiagnosticsDebugLogging);
        Assert.Equal("diagnostics.debug_logging.changed", AcpTopics.DiagnosticsDebugLoggingChanged);

        // LoggingConfigDto round-trip inside GatewayConfigDto.
        var cfg = new GatewayConfigDto
        {
            Logging = new LoggingConfigDto
            {
                Level = "warn",
                HttpAudit = "all",
                RotateMb = 32,
                KeepFiles = 5,
                MirrorToServiceLog = true,
            },
        };
        string cfgJson = JsonSerializer.Serialize(cfg, AcpJsonContext.Default.GatewayConfigDto);
        Assert.Contains("\"logging\":{", cfgJson);
        Assert.Contains("\"level\":\"warn\"", cfgJson);
        Assert.Contains("\"http_audit\":\"all\"", cfgJson);
        Assert.Contains("\"rotate_mb\":32", cfgJson);
        Assert.Contains("\"keep_files\":5", cfgJson);
        Assert.Contains("\"mirror_to_service_log\":true", cfgJson);

        GatewayConfigDto? decodedCfg = JsonSerializer.Deserialize(cfgJson, AcpJsonContext.Default.GatewayConfigDto);
        Assert.NotNull(decodedCfg?.Logging);
        Assert.Equal("warn", decodedCfg!.Logging!.Level);
        Assert.Equal("all", decodedCfg.Logging.HttpAudit);
        Assert.Equal(32, decodedCfg.Logging.RotateMb);
        Assert.Equal(5, decodedCfg.Logging.KeepFiles);
        Assert.True(decodedCfg.Logging.MirrorToServiceLog);

        // DebugLoggingRequest: disable MUST NOT emit null duration fields!
        string disableJson = JsonSerializer.Serialize(
            new DebugLoggingRequest { Enabled = false },
            AcpJsonContext.Default.DebugLoggingRequest);
        Assert.Equal("{\"enabled\":false}", disableJson);
        Assert.DoesNotContain("duration_minutes", disableJson);
        Assert.DoesNotContain("duration_seconds", disableJson);

        string enableMinJson = JsonSerializer.Serialize(
            new DebugLoggingRequest { Enabled = true, DurationMinutes = 10 },
            AcpJsonContext.Default.DebugLoggingRequest);
        Assert.Equal("{\"enabled\":true,\"duration_minutes\":10}", enableMinJson);
        Assert.DoesNotContain("duration_seconds", enableMinJson);

        string enableSecJson = JsonSerializer.Serialize(
            new DebugLoggingRequest { Enabled = true, DurationSeconds = 120 },
            AcpJsonContext.Default.DebugLoggingRequest);
        Assert.Equal("{\"enabled\":true,\"duration_seconds\":120}", enableSecJson);
        Assert.DoesNotContain("duration_minutes", enableSecJson);

        // DebugLoggingStateDto & DebugLoggingChangedEventDto round-trip.
        const string eventWire = """
            {"active":true,"started_at_ms":1764345600000,"expires_at_ms":1764346200000,"duration_seconds":600,"remaining_seconds":599,"effective_level":"debug","configured_level":"info","effective_http_audit":"all","configured_http_audit":"errors","reason":"manual"}
            """;
        DebugLoggingChangedEventDto? evt = JsonSerializer.Deserialize(eventWire, AcpJsonContext.Default.DebugLoggingChangedEventDto);
        Assert.NotNull(evt);
        Assert.True(evt!.Active);
        Assert.Equal(1764345600000L, evt.StartedAtMs);
        Assert.Equal(1764346200000L, evt.ExpiresAtMs);
        Assert.Equal(600L, evt.DurationSeconds);
        Assert.Equal(599L, evt.RemainingSeconds);
        Assert.Equal("debug", evt.EffectiveLevel);
        Assert.Equal("info", evt.ConfiguredLevel);
        Assert.Equal("all", evt.EffectiveHttpAudit);
        Assert.Equal("errors", evt.ConfiguredHttpAudit);
        Assert.Equal("manual", evt.Reason);

        DebugLoggingStateDto state = evt.ToState();
        string stateJson = JsonSerializer.Serialize(state, AcpJsonContext.Default.DebugLoggingStateDto);
        DebugLoggingStateDto? decodedState = JsonSerializer.Deserialize(stateJson, AcpJsonContext.Default.DebugLoggingStateDto);
        Assert.Equal(state, decodedState);

        // StatusDto and DiagnosticsSummaryDto extensions.
        const string statusWire = """
            {"running":true,"debug_logging_active":true,"debug_logging_remaining_seconds":420}
            """;
        StatusDto? status = JsonSerializer.Deserialize(statusWire, AcpJsonContext.Default.StatusDto);
        Assert.True(status!.DebugLoggingActive);
        Assert.Equal(420L, status.DebugLoggingRemainingSeconds);

        const string diagWire = """
            {"version":"0.3.0","debug_logging":{"active":false,"started_at_ms":0,"expires_at_ms":0,"duration_seconds":0,"remaining_seconds":0,"effective_level":"info","configured_level":"info","effective_http_audit":"errors","configured_http_audit":"errors"}}
            """;
        DiagnosticsSummaryDto? diag = JsonSerializer.Deserialize(diagWire, AcpJsonContext.Default.DiagnosticsSummaryDto);
        Assert.NotNull(diag?.DebugLogging);
        Assert.False(diag!.DebugLogging!.Active);
        Assert.Equal("info", diag.DebugLogging.ConfiguredLevel);
        Assert.Equal("errors", diag.DebugLogging.ConfiguredHttpAudit);
    }

    private static string? FindClientDirectoryBuildProps()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "client", "Directory.Build.props");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
