// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

        // Config includes admin_http_enabled, response_header_seconds, and cooldown policy.
        var cfg = new GatewayConfigDto
        {
            Bind = "127.0.0.1",
            Port = 18451,
            AdminHttpEnabled = false,
            NonstreamKeepaliveSeconds = 15,
            Limits = new LimitsDto { RequestBytes = 67108864, ResponseHeaderSeconds = 30 },
            Cooldown = new CooldownConfigDto
            {
                Enabled = false,
                RateLimitMinuteSeconds = 45,
                RateLimitModelSeconds = 15,
                RateLimitDaySeconds = 90,
                DailyResetCooldownEnabled = false,
                PermissionSeconds = 180,
                AuthSeconds = 240,
                RespectRetryAfter = false,
                ProbeIntervalSeconds = 10,
                CongestionWindowSeconds = 25,
            },
        };
        string cfgJson = JsonSerializer.Serialize(cfg, AcpJsonContext.Default.GatewayConfigDto);
        Assert.Contains("\"admin_http_enabled\":false", cfgJson);
        Assert.Contains("\"response_header_seconds\":30", cfgJson);
        Assert.Contains("\"cooldown\":{", cfgJson);
        Assert.Contains("\"enabled\":false", cfgJson);
        Assert.Contains("\"rate_limit_minute_seconds\":45", cfgJson);
        Assert.Contains("\"rate_limit_model_seconds\":15", cfgJson);
        Assert.Contains("\"rate_limit_day_seconds\":90", cfgJson);
        Assert.Contains("\"daily_reset_cooldown_enabled\":false", cfgJson);
        Assert.Contains("\"permission_seconds\":180", cfgJson);
        Assert.Contains("\"auth_seconds\":240", cfgJson);
        Assert.Contains("\"respect_retry_after\":false", cfgJson);
        Assert.Contains("\"probe_interval_seconds\":10", cfgJson);
        Assert.Contains("\"congestion_window_seconds\":25", cfgJson);
        GatewayConfigDto? decodedCfg = JsonSerializer.Deserialize(cfgJson, AcpJsonContext.Default.GatewayConfigDto);
        Assert.False(decodedCfg!.AdminHttpEnabled);
        Assert.Equal(30, decodedCfg.Limits!.ResponseHeaderSeconds);
        Assert.NotNull(decodedCfg.Cooldown);
        Assert.False(decodedCfg.Cooldown!.Enabled);
        Assert.Equal(45, decodedCfg.Cooldown.RateLimitMinuteSeconds);
        Assert.Equal(15, decodedCfg.Cooldown.RateLimitModelSeconds);
        Assert.Equal(90, decodedCfg.Cooldown.RateLimitDaySeconds);
        Assert.False(decodedCfg.Cooldown.DailyResetCooldownEnabled);
        Assert.Equal(180, decodedCfg.Cooldown.PermissionSeconds);
        Assert.Equal(240, decodedCfg.Cooldown.AuthSeconds);
        Assert.False(decodedCfg.Cooldown.RespectRetryAfter);
        Assert.Equal(10, decodedCfg.Cooldown.ProbeIntervalSeconds);
        Assert.Equal(25, decodedCfg.Cooldown.CongestionWindowSeconds);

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
}
