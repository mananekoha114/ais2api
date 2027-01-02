// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Validation;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class ValidationAndPathsTests
{
    [Fact]
    public void PasswordValidator_EnforcesAllFiveRules()
    {
        PasswordValidationResult tooShort = PasswordValidator.Validate("abc1234", "abc1234", "admin");
        Assert.False(tooShort.IsValid);
        Assert.False(tooShort.LengthValid);
        Assert.Equal(5, tooShort.Rules.Count);

        PasswordValidationResult withSpace = PasswordValidator.Validate("pass word 1", "pass word 1", "admin");
        Assert.False(withSpace.VisibleAsciiOnly);

        PasswordValidationResult nonAscii = PasswordValidator.Validate("密码12345678", "密码12345678", "admin");
        Assert.False(nonAscii.VisibleAsciiOnly);

        PasswordValidationResult isDefault = PasswordValidator.Validate("admin", "admin", "other");
        Assert.False(isDefault.NotDefaultPassword);

        PasswordValidationResult sameAsCurrent = PasswordValidator.Validate("StrongPass!1", "StrongPass!1", "StrongPass!1");
        Assert.False(sameAsCurrent.DiffersFromCurrent);

        PasswordValidationResult mismatch = PasswordValidator.Validate("StrongPass!1", "StrongPass!2", "admin");
        Assert.False(mismatch.MatchesConfirmation);

        PasswordValidationResult valid = PasswordValidator.Validate("StrongPass!2026", "StrongPass!2026", "admin");
        Assert.True(valid.IsValid);
        Assert.All(valid.Rules, r => Assert.True(r.Satisfied));
    }

    [Fact]
    public void ConfigValidator_MirrorsBackendConstraintsAndRestartRules()
    {
        var baseline = new GatewayConfigDto
        {
            Bind = "127.0.0.1",
            Port = 18451,
            DataDir = "/tmp/ais2api-data",
            AdminKey = "StrongAdminKey!1",
            AdminHttpEnabled = true,
            AdminOrigins = ["http://127.0.0.1:5173", "https://console.example.com:8443", "http://[::1]:3000"],
            ApiOrigins = ["*", "https://chat.example.com:8443"],
            DefaultAccountBackend = "auto",
            ExposeSearchVariants = true,
            DefaultSafetyThreshold = "OFF",
            BackendFailoverSeconds = 21600,
            BrowserProxyRelay = true,
            Proxy = "socks5://127.0.0.1:1080",
            BrowserIdleSeconds = 300,
            NonstreamKeepaliveSeconds = 15,
            RequestRetentionDays = 30,
            CookieImportMaxAccounts = 8,
            CookieImportTimeoutSeconds = 60,
            Limits = new LimitsDto
            {
                RequestBytes = 64UL * 1024UL * 1024UL,
                ObjectBytes = 32UL * 1024UL * 1024UL,
                RelayBytes = 16UL * 1024UL * 1024UL,
                QueueSize = 64,
                QueueSeconds = 30,
                ResponseHeaderSeconds = 60,
                GenerationSeconds = 600,
                StreamIdleSeconds = 120,
                MaxAttempts = 4,
                MaxContinuationRetries = 0,
                MaxConnections = 32,
                HttpReadSeconds = 30,
                AdmissionMemoryBytes = 256UL * 1024UL * 1024UL,
                ToolRegistrySize = 4096,
            },
            Cooldown = new CooldownConfigDto
            {
                Enabled = true,
                RateLimitMinuteSeconds = 60,
                RateLimitModelSeconds = 20,
                RateLimitDaySeconds = 60,
                DailyResetCooldownEnabled = true,
                PermissionSeconds = 300,
                AuthSeconds = 300,
                TermsSeconds = 3600,
                RespectRetryAfter = true,
                ProbeIntervalSeconds = 20,
                CongestionWindowSeconds = 30,
            },
            Downloads = new DownloadsConfigDto { GithubMirror = "https://mirror.example.com/{url}" },
            Catalogs = new CatalogsConfigDto
            {
                PricingUrl = "",
                QuotaUrl = "http://192.168.1.20:8080/quota.json",
            },
        };

        Assert.True(ConfigValidator.Validate(baseline).IsValid);

        // admin_http_enabled, cooldown, new top-level fields, and hot-reloaded limits do not require restart.
        Assert.False(ConfigValidator.RequiresRestart(baseline, baseline with { AdminHttpEnabled = false }));
        Assert.False(ConfigValidator.RequiresRestart(baseline, baseline with { DefaultAccountBackend = "spidermonkey", BackendFailoverSeconds = 0 }));
        Assert.False(ConfigValidator.RequiresRestart(baseline, baseline with
        {
            Limits = baseline.Limits! with
            {
                GenerationSeconds = 900,
                StreamIdleSeconds = 300,
                ObjectBytes = 64UL * 1024UL * 1024UL,
                RelayBytes = 8UL * 1024UL * 1024UL,
                MaxConnections = 128,
                HttpReadSeconds = 60,
                AdmissionMemoryBytes = 512UL * 1024UL * 1024UL,
                ToolRegistrySize = 8192,
            },
        }));
        Assert.False(ConfigValidator.RequiresRestart(baseline, baseline with
        {
            Cooldown = baseline.Cooldown! with { Enabled = false, RateLimitModelSeconds = 0, TermsSeconds = 0, CongestionWindowSeconds = 60 },
        }));
        // The 7 startup fields require restart.
        Assert.True(ConfigValidator.RequiresRestart(baseline, baseline with { Bind = "0.0.0.0" }));
        Assert.True(ConfigValidator.RequiresRestart(baseline, baseline with { Port = 18452 }));
        Assert.True(ConfigValidator.RequiresRestart(baseline, baseline with { DataDir = "/tmp/other" }));
        Assert.True(ConfigValidator.RequiresRestart(baseline, baseline with { BrowserExecutable = "/usr/bin/camoufox" }));
        Assert.True(ConfigValidator.RequiresRestart(baseline, baseline with { Proxy = "http://127.0.0.1:7890" }));
        Assert.True(ConfigValidator.RequiresRestart(baseline, baseline with { BrowserProxyRelay = false }));
        Assert.True(ConfigValidator.RequiresRestart(baseline, baseline with { Headless = false }));

        // Invalid cases.
        var bad = baseline with
        {
            AdminKey = "***",
            Port = 0,
            AdminOrigins = ["https://bad.example.com/path", "ftp://example.com"],
            ApiOrigins = ["https://bad.example.com/path"],
            DefaultAccountBackend = "cloakbrowser",
            DefaultSafetyThreshold = "INVALID",
            BackendFailoverSeconds = 604801,
            Proxy = "https://unsupported-relay-scheme.example.com:8080",
            BrowserIdleSeconds = 5,
            NonstreamKeepaliveSeconds = 121,
            Limits = baseline.Limits! with
            {
                RequestBytes = 64UL * 1024UL * 1024UL + 1,
                ObjectBytes = (ulong)uint.MaxValue + 1,
                RelayBytes = (ulong)uint.MaxValue + 1,
                MaxContinuationRetries = -1,
                MaxConnections = 1025,
                HttpReadSeconds = 3601,
                AdmissionMemoryBytes = 1024UL * 1024UL - 1,
                ToolRegistrySize = 63,
            },
            Cooldown = new CooldownConfigDto
            {
                RateLimitMinuteSeconds = -1,
                RateLimitModelSeconds = 86401,
                RateLimitDaySeconds = -5,
                PermissionSeconds = 90000,
                AuthSeconds = -1,
                TermsSeconds = 86401,
                ProbeIntervalSeconds = 3601,
                CongestionWindowSeconds = 301,
            },
            Downloads = new DownloadsConfigDto { GithubMirror = "http://mirror.example.com/?x=1" },
            Catalogs = new CatalogsConfigDto
            {
                PricingUrl = "https://user:pass@example.com/pricing.json",
                QuotaUrl = "http://public.example.com/quota.json",
            },
        };
        ConfigValidationResult result = ConfigValidator.Validate(bad);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Field == "admin_key");
        Assert.Contains(result.Issues, i => i.Field == "port");
        Assert.Contains(result.Issues, i => i.Field == "admin_origins");
        Assert.Contains(result.Issues, i => i.Field == "api_origins");
        Assert.Contains(result.Issues, i => i.Field == "default_account_backend");
        Assert.Contains(result.Issues, i => i.Field == "default_safety_threshold");
        Assert.Contains(result.Issues, i => i.Field == "backend_failover_seconds");
        Assert.Contains(result.Issues, i => i.Field == "proxy");
        Assert.Contains(result.Issues, i => i.Field == "browser_idle_seconds");
        Assert.Contains(result.Issues, i => i.Field == "nonstream_keepalive_seconds");
        Assert.Contains(result.Issues, i => i.Field == "limits.request_bytes");
        Assert.Contains(result.Issues, i => i.Field == "limits.object_bytes");
        Assert.Contains(result.Issues, i => i.Field == "limits.relay_bytes");
        Assert.Contains(result.Issues, i => i.Field == "limits.max_continuation_retries");
        Assert.Contains(result.Issues, i => i.Field == "limits.max_connections");
        Assert.Contains(result.Issues, i => i.Field == "limits.http_read_seconds");
        Assert.Contains(result.Issues, i => i.Field == "limits.admission_memory_bytes");
        Assert.Contains(result.Issues, i => i.Field == "limits.tool_registry_size");
        Assert.Contains(result.Issues, i => i.Field == "cooldown.rate_limit_minute_seconds");
        Assert.Contains(result.Issues, i => i.Field == "cooldown.rate_limit_model_seconds");
        Assert.Contains(result.Issues, i => i.Field == "cooldown.rate_limit_day_seconds");
        Assert.Contains(result.Issues, i => i.Field == "cooldown.permission_seconds");
        Assert.Contains(result.Issues, i => i.Field == "cooldown.auth_seconds");
        Assert.Contains(result.Issues, i => i.Field == "cooldown.terms_seconds");
        Assert.Contains(result.Issues, i => i.Field == "cooldown.probe_interval_seconds");
        Assert.Contains(result.Issues, i => i.Field == "cooldown.congestion_window_seconds");
        Assert.Contains(result.Issues, i => i.Field == "downloads.github_mirror");
        Assert.Contains(result.Issues, i => i.Field == "catalogs.pricing_url");
        Assert.Contains(result.Issues, i => i.Field == "catalogs.quota_url");

        // Admission memory must be >= request_bytes.
        ConfigValidationResult admSmall = ConfigValidator.Validate(baseline with
        {
            Limits = baseline.Limits! with { RequestBytes = 32UL * 1024UL * 1024UL, AdmissionMemoryBytes = 16UL * 1024UL * 1024UL },
        });
        Assert.Contains(admSmall.Issues, i => i.Field == "limits.admission_memory_bytes");

        // Remote URL host & scheme checks match gateway src/config.cpp 1:1.
        Assert.False(ConfigValidator.IsValidRemoteUrl("http://sub.localhost:8080/", allowQuery: false));
        Assert.False(ConfigValidator.IsValidRemoteUrl("http://100.64.0.1:8080/", allowQuery: false));
        Assert.False(ConfigValidator.IsValidRemoteUrl("HTTPS://mirror.example.com/", allowQuery: false));
        Assert.False(ConfigValidator.IsValidRemoteUrl(" https://mirror.example.com/", allowQuery: false));
        Assert.True(ConfigValidator.IsValidRemoteUrl("http://localhost:8080/", allowQuery: false));
        Assert.True(ConfigValidator.IsValidRemoteUrl("http://[::1]:8080/quota.json?v=1", allowQuery: true));

        // model_defaults validation mirrors src/protocol.cpp validate_model_defaults().
        var validDefaults = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"*":{"generation_config":{"temperature":0.7,"top_k":40,"stop_sequences":["END"]},"safety_settings":[{"category":"HARM_CATEGORY_HARASSMENT","threshold":"OFF"}]}}""")!;
        Assert.True(ConfigValidator.Validate(baseline with { ModelDefaults = validDefaults }).IsValid);

        var badKeyDefaults = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"bad/model":{"generationConfig":{"temperature":0.5}}}""")!;
        Assert.Contains(ConfigValidator.Validate(baseline with { ModelDefaults = badKeyDefaults }).Issues, i => i.Field == "model_defaults");

        var unknownFieldDefaults = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"*":{"bogusField":123}}""")!;
        Assert.Contains(ConfigValidator.Validate(baseline with { ModelDefaults = unknownFieldDefaults }).Issues, i => i.Field == "model_defaults");

        var badTempDefaults = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"*":{"generationConfig":{"temperature":"hot"}}}""")!;
        Assert.Contains(ConfigValidator.Validate(baseline with { ModelDefaults = badTempDefaults }).Issues, i => i.Field == "model_defaults");

        var badSafetyDefaults = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"*":{"safetySettings":[{"category":"HARM_CATEGORY_HARASSMENT"}]}}""")!;
        Assert.Contains(ConfigValidator.Validate(baseline with { ModelDefaults = badSafetyDefaults }).Issues, i => i.Field == "model_defaults");
    }

    [Fact]
    public async Task PathResolutionRules_CredentialVault_AndSecretGenerators_MatchArchivedBehavior()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ais2api-paths-{Guid.NewGuid():N}");
        string appDir = Path.Combine(tempRoot, "app");
        string localData = Path.Combine(tempRoot, "LocalAppData");
        Directory.CreateDirectory(appDir);
        try
        {
            // Installed mode (no portable.flag and no config.json).
            PlatformPaths installed = PathResolutionRules.ResolveDesktopLayout(appDir, localData);
            Assert.False(installed.IsPortable);
            Assert.True(installed.SupportsLocalGatewayHost);
            Assert.Equal(Path.GetFullPath(Path.Combine(localData, "ais2api", "config.json")), installed.ConfigFile);
            Assert.Equal(Path.GetFullPath(Path.Combine(localData, "ais2api", "data")), installed.DataDir);
            Assert.Equal(Path.GetFullPath(Path.Combine(localData, "ais2api", "client")), installed.ClientStateDir);

            // Portable via portable.flag.
            File.WriteAllText(Path.Combine(appDir, "portable.flag"), string.Empty);
            PlatformPaths portable1 = PathResolutionRules.ResolveDesktopLayout(appDir, localData);
            Assert.True(portable1.IsPortable);
            Assert.Equal(Path.GetFullPath(Path.Combine(appDir, "config.json")), portable1.ConfigFile);
            Assert.Equal(Path.GetFullPath(Path.Combine(appDir, "data")), portable1.DataDir);
            Assert.Equal(Path.GetFullPath(Path.Combine(appDir, "data", "client")), portable1.ClientStateDir);

            // Portable via config.json without portable.flag.
            File.Delete(Path.Combine(appDir, "portable.flag"));
            File.WriteAllText(Path.Combine(appDir, "config.json"), "{}");
            PlatformPaths portable2 = PathResolutionRules.ResolveDesktopLayout(appDir, localData);
            Assert.True(portable2.IsPortable);

            // macOS remote-only layout.
            PlatformPaths macLayout = PathResolutionRules.ResolveMacOsRemoteLayout(appDir, localData);
            Assert.False(macLayout.SupportsLocalGatewayHost);
            Assert.False(macLayout.IsPortable);

            // Executable discovery priority: explicit > bin/exe > root/exe.
            string rootExe = Path.Combine(appDir, "ais2api.exe");
            string binDir = Path.Combine(appDir, "bin");
            string binExe = Path.Combine(binDir, "ais2api.exe");
            string overrideExe = Path.Combine(tempRoot, "custom.exe");
            Directory.CreateDirectory(binDir);
            File.WriteAllText(rootExe, "stub");
            Assert.Equal(Path.GetFullPath(rootExe), PathResolutionRules.FindServiceExecutable(appDir, null, "ais2api.exe"));
            File.WriteAllText(binExe, "stub");
            Assert.Equal(Path.GetFullPath(binExe), PathResolutionRules.FindServiceExecutable(appDir, null, "ais2api.exe"));
            File.WriteAllText(overrideExe, "stub");
            Assert.Equal(Path.GetFullPath(overrideExe), PathResolutionRules.FindServiceExecutable(appDir, overrideExe, "ais2api.exe"));

            // Bundled notices directory discovery priority: share/doc/ais2api > licenses > null.
            Assert.Null(PathResolutionRules.FindBundledNoticesDirectory(appDir));
            string licensesDir = Path.Combine(appDir, "licenses");
            Directory.CreateDirectory(licensesDir);
            Assert.Equal(Path.GetFullPath(licensesDir), PathResolutionRules.FindBundledNoticesDirectory(appDir));
            string shareDocDir = Path.Combine(appDir, "share", "doc", "ais2api");
            Directory.CreateDirectory(shareDocDir);
            Assert.Equal(Path.GetFullPath(shareDocDir), PathResolutionRules.FindBundledNoticesDirectory(appDir));

            // Wildcard listen URL normalization.
            Assert.Equal("http://127.0.0.1:18451", PathResolutionRules.BuildLocalBaseUrl("0.0.0.0", 18451));
            Assert.Equal("http://127.0.0.1:18451", PathResolutionRules.BuildLocalBaseUrl("::", 18451));
            Assert.Equal("http://127.0.0.1:18451", PathResolutionRules.BuildLocalBaseUrl("[::]", 18451));
            Assert.Equal("http://127.0.0.1:18451", PathResolutionRules.BuildLocalBaseUrl("", 18451));
            Assert.Equal("http://[::1]:18451", PathResolutionRules.BuildLocalBaseUrl("::1", 18451));
            Assert.Equal("http://127.0.0.2:19000", PathResolutionRules.BuildLocalBaseUrl("127.0.0.2", 19000));

            // CSPRNG key generators & InMemoryCredentialVault.
            string adm1 = SecretKeyGenerator.GenerateAdminKey();
            string adm2 = SecretKeyGenerator.GenerateAdminKey();
            Assert.StartsWith("adm-", adm1);
            Assert.Equal(68, adm1.Length);
            Assert.NotEqual(adm1, adm2);

            string apiKey = SecretKeyGenerator.GenerateApiKey();
            Assert.StartsWith("sk-ais-", apiKey);
            Assert.Equal(55, apiKey.Length);

            var vault = new InMemoryCredentialVault();
            await vault.SaveSecretAsync("remote-1", adm1);
            Assert.Equal(adm1, await vault.LoadSecretAsync("remote-1"));
            await vault.DeleteSecretAsync("remote-1");
            Assert.Null(await vault.LoadSecretAsync("remote-1"));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ConfigValidator_ValidatesProxyPoolRules_RedactedPreservation_AndHotReload()
    {
        var baseline = new GatewayConfigDto
        {
            Bind = "127.0.0.1",
            Port = 18451,
            DataDir = "/tmp/ais2api-data",
            BrowserProxyRelay = false,
            ProxyPool = new ProxyPoolConfigDto
            {
                Enabled = true,
                FailoverPolicy = "strict",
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
                        Name = "US West",
                        Url = "socks5h://***@us-west.proxy.example.com:1080",
                        Enabled = true,
                        Relay = true,
                    },
                    new ProxyPoolEntryDto
                    {
                        Id = "eu-https",
                        Name = "EU HTTPS",
                        Url = "https://eu.proxy.example.com:8443",
                        Enabled = true,
                        Relay = false,
                    },
                ],
            },
        };

        // Without baseline, redacted URL is rejected.
        ConfigValidationResult withoutBaseline = ConfigValidator.Validate(baseline);
        Assert.False(withoutBaseline.IsValid);
        Assert.Contains(withoutBaseline.Issues, i => i.Field == "proxy_pool.proxies");

        // With matching baseline, unchanged redacted URL for existing ID is permitted.
        Assert.True(ConfigValidator.Validate(baseline, baseline).IsValid);

        // Editing host while keeping ***@ is rejected even for existing ID.
        var modifiedHost = baseline with
        {
            ProxyPool = baseline.ProxyPool! with
            {
                Proxies =
                [
                    baseline.ProxyPool.Proxies![0] with { Url = "socks5h://***@other.proxy.example.com:1080" },
                ],
            },
        };
        Assert.Contains(ConfigValidator.Validate(modifiedHost, baseline).Issues, i => i.Field == "proxy_pool.proxies");

        // New entry with ***@ is rejected even with baseline.
        var newRedacted = baseline with
        {
            ProxyPool = baseline.ProxyPool! with
            {
                Proxies =
                [
                    baseline.ProxyPool.Proxies![0],
                    new ProxyPoolEntryDto { Id = "jp-1", Url = "http://***@jp.proxy.example.com:8080", Enabled = true },
                ],
            },
        };
        Assert.Contains(ConfigValidator.Validate(newRedacted, baseline).Issues, i => i.Field == "proxy_pool.proxies");

        // Proxy pool edits are hot-reloadable (do not require restart).
        Assert.False(ConfigValidator.RequiresRestart(baseline, baseline with
        {
            ProxyPool = baseline.ProxyPool! with { Enabled = false, FailoverPolicy = "sticky_failover" },
        }));

        // Scalar bounds & URL checks.
        var badScalars = baseline with
        {
            ProxyPool = new ProxyPoolConfigDto
            {
                Enabled = true,
                FailoverPolicy = "round_robin",
                HealthCheckIntervalSeconds = 15,
                HealthCheckTimeoutSeconds = 61,
                HealthCheckUrl = "http://public.example.com/204",
                FailureThreshold = 21,
                RecoverySeconds = 5,
                Proxies = [],
            },
        };
        ConfigValidationResult scalarResult = ConfigValidator.Validate(badScalars, baseline);
        Assert.Contains(scalarResult.Issues, i => i.Field == "proxy_pool.failover_policy");
        Assert.Contains(scalarResult.Issues, i => i.Field == "proxy_pool.health_check_interval_seconds");
        Assert.Contains(scalarResult.Issues, i => i.Field == "proxy_pool.health_check_timeout_seconds");
        Assert.Contains(scalarResult.Issues, i => i.Field == "proxy_pool.health_check_url");
        Assert.Contains(scalarResult.Issues, i => i.Field == "proxy_pool.failure_threshold");
        Assert.Contains(scalarResult.Issues, i => i.Field == "proxy_pool.recovery_seconds");

        // Reserved IDs, duplicate IDs, >64 entries, invalid scheme, relay-incompatible scheme.
        Assert.False(ConfigValidator.IsValidProxyId("auto"));
        Assert.False(ConfigValidator.IsValidProxyId("DIRECT"));
        Assert.False(ConfigValidator.IsValidProxyId("Global"));
        Assert.False(ConfigValidator.IsValidProxyId("bad id"));
        Assert.True(ConfigValidator.IsValidProxyId("us_west-01.a"));

        var relayIncompatible = baseline with
        {
            ProxyPool = baseline.ProxyPool! with
            {
                Proxies =
                [
                    new ProxyPoolEntryDto { Id = "bad-relay", Url = "https://proxy.example.com:8443", Enabled = true, Relay = true },
                ],
            },
        };
        Assert.Contains(ConfigValidator.Validate(relayIncompatible).Issues, i => i.Field == "proxy_pool.proxies");

        var duplicateIds = baseline with
        {
            ProxyPool = baseline.ProxyPool! with
            {
                Proxies =
                [
                    new ProxyPoolEntryDto { Id = "dup", Url = "http://a.proxy.example.com:8080", Enabled = true },
                    new ProxyPoolEntryDto { Id = "dup", Url = "http://b.proxy.example.com:8080", Enabled = true },
                ],
            },
        };
        Assert.Contains(ConfigValidator.Validate(duplicateIds).Issues, i => i.Field == "proxy_pool.proxies");

        var tooMany = baseline with
        {
            ProxyPool = baseline.ProxyPool! with
            {
                Proxies = Enumerable.Range(1, 65)
                    .Select(i => new ProxyPoolEntryDto { Id = $"node-{i}", Url = "http://proxy.example.com:8080", Enabled = true })
                    .ToList(),
            },
        };
        Assert.Contains(ConfigValidator.Validate(tooMany).Issues, i => i.Field == "proxy_pool.proxies");
        Assert.Equal("socks5://***@proxy.example.com:1080", ConfigValidator.RedactProxyUrl("socks5://user:secret@proxy.example.com:1080"));

        // Schemeless proxy URLs default to http:// (matching backend parse_proxy), while empty "://host" is rejected.
        Assert.True(ConfigValidator.IsValidProxyUrl("proxy.example.com:8080"));
        Assert.True(ConfigValidator.IsValidProxyUrl("user:pass@proxy.example.com:8080"));
        Assert.True(ConfigValidator.IsValidProxyUrl("[::1]:8080"));
        Assert.True(ConfigValidator.IsRelaySupportedProxy("proxy.example.com:8080"));
        Assert.False(ConfigValidator.IsValidProxyUrl("://proxy.example.com:8080"));
        Assert.True(ConfigValidator.Validate(baseline with
        {
            BrowserProxyRelay = true,
            Proxy = "proxy.example.com:8080",
            ProxyPool = baseline.ProxyPool! with
            {
                Proxies = [new ProxyPoolEntryDto { Id = "bare-http", Url = "proxy.example.com:8080", Enabled = true, Relay = true }],
            },
        }).IsValid);

        // RedactProxyUrl handles empty/path-only/no-authority strings without throwing.
        Assert.Equal(string.Empty, ConfigValidator.RedactProxyUrl(string.Empty));
        Assert.Equal("/x", ConfigValidator.RedactProxyUrl("/x"));
        Assert.Equal("http:///x", ConfigValidator.RedactProxyUrl("http:///x"));
        Assert.Equal("http://", ConfigValidator.RedactProxyUrl("http://"));
        Assert.Equal("***@proxy.example.com:8080", ConfigValidator.RedactProxyUrl("user:pass@proxy.example.com:8080"));

        // SOCKS5 RFC 1929 credential length counts decoded raw bytes (e.g. %FF = 1 byte, not 3-byte U+FFFD).
        string user255 = string.Concat(Enumerable.Repeat("%FF", 255));
        string user256 = string.Concat(Enumerable.Repeat("%FF", 256));
        Assert.True(ConfigValidator.IsRelaySupportedProxy($"socks5://{user255}:pass@proxy.example.com:1080"));
        Assert.False(ConfigValidator.IsRelaySupportedProxy($"socks5://{user256}:pass@proxy.example.com:1080"));
    }

    [Fact]
    public void ResolveEffectiveDataDir_ReadsConfigJson_ResolvesRelativeAgainstConfigDir_AndFallsBack()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ais2api-datadir-{Guid.NewGuid():N}");
        string cfgDir = Path.Combine(tempRoot, "cfg");
        string fallbackDir = Path.Combine(tempRoot, "fallback-data");
        string configFile = Path.Combine(cfgDir, "config.json");
        Directory.CreateDirectory(cfgDir);

        try
        {
            // Missing config file -> returns fallback verbatim.
            Assert.Equal(fallbackDir, PathResolutionRules.ResolveEffectiveDataDir(configFile, fallbackDir));

            // Relative data_dir -> resolved against Path.GetDirectoryName(configFile).
            File.WriteAllText(configFile, "{\"data_dir\":\"custom-data\"}");
            Assert.Equal(
                Path.GetFullPath(Path.Combine(cfgDir, "custom-data")),
                PathResolutionRules.ResolveEffectiveDataDir(configFile, fallbackDir));

            // Absolute data_dir -> preserved as full path.
            string absDataDir = Path.Combine(tempRoot, "abs-store");
            string escapedAbs = absDataDir.Replace("\\", "\\\\", StringComparison.Ordinal);
            File.WriteAllText(configFile, $"{{\"data_dir\":\"{escapedAbs}\"}}");
            Assert.Equal(
                Path.GetFullPath(absDataDir),
                PathResolutionRules.ResolveEffectiveDataDir(configFile, fallbackDir));

            // Empty or corrupt config.json -> returns fallback.
            File.WriteAllText(configFile, "{\"data_dir\":\"   \"}");
            Assert.Equal(fallbackDir, PathResolutionRules.ResolveEffectiveDataDir(configFile, fallbackDir));

            File.WriteAllText(configFile, "{not valid json");
            Assert.Equal(fallbackDir, PathResolutionRules.ResolveEffectiveDataDir(configFile, fallbackDir));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ConfigValidator_ValidatesLoggingBounds_AndHotReload()
    {
        var baseline = new GatewayConfigDto
        {
            Bind = "127.0.0.1",
            Port = 18451,
            DataDir = "/tmp/ais2api-data",
            Logging = new LoggingConfigDto
            {
                Level = GatewayConfigDefaults.LoggingLevel,
                HttpAudit = GatewayConfigDefaults.LoggingHttpAudit,
                RotateMb = GatewayConfigDefaults.LoggingRotateMb,
                KeepFiles = GatewayConfigDefaults.LoggingKeepFiles,
                MirrorToServiceLog = GatewayConfigDefaults.LoggingMirrorToServiceLog,
            },
        };

        Assert.True(ConfigValidator.Validate(baseline).IsValid);

        // Valid boundary values.
        var minBounds = baseline with
        {
            Logging = new LoggingConfigDto
            {
                Level = "debug",
                HttpAudit = "off",
                RotateMb = 1,
                KeepFiles = 1,
                MirrorToServiceLog = true,
            },
        };
        var maxBounds = baseline with
        {
            Logging = new LoggingConfigDto
            {
                Level = "error",
                HttpAudit = "all",
                RotateMb = 128,
                KeepFiles = 10,
                MirrorToServiceLog = false,
            },
        };
        Assert.True(ConfigValidator.Validate(minBounds).IsValid);
        Assert.True(ConfigValidator.Validate(maxBounds).IsValid);

        // Hot-reloadable: never triggers RequiresRestart.
        Assert.False(ConfigValidator.RequiresRestart(baseline, minBounds));
        Assert.False(ConfigValidator.RequiresRestart(baseline, maxBounds));

        // Invalid enum and out-of-range bounds.
        var invalidLow = baseline with
        {
            Logging = new LoggingConfigDto
            {
                Level = "trace",
                HttpAudit = "headers",
                RotateMb = 0,
                KeepFiles = 0,
                MirrorToServiceLog = false,
            },
        };
        ConfigValidationResult lowResult = ConfigValidator.Validate(invalidLow);
        Assert.False(lowResult.IsValid);
        Assert.Contains(lowResult.Issues, i => i.Field == "logging.level");
        Assert.Contains(lowResult.Issues, i => i.Field == "logging.http_audit");
        Assert.Contains(lowResult.Issues, i => i.Field == "logging.rotate_mb");
        Assert.Contains(lowResult.Issues, i => i.Field == "logging.keep_files");

        var invalidHigh = baseline with
        {
            Logging = new LoggingConfigDto
            {
                Level = "warn",
                HttpAudit = "errors",
                RotateMb = 129,
                KeepFiles = 11,
                MirrorToServiceLog = true,
            },
        };
        ConfigValidationResult highResult = ConfigValidator.Validate(invalidHigh);
        Assert.False(highResult.IsValid);
        Assert.Contains(highResult.Issues, i => i.Field == "logging.rotate_mb");
        Assert.Contains(highResult.Issues, i => i.Field == "logging.keep_files");
    }
}
