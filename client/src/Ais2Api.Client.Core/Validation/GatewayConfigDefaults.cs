// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.Core.Validation;

/// <summary>
/// The gateway's configuration defaults, mirrored from <c>include/ais2api/config.hpp</c> (and
/// <c>docs/configuration.md</c>). The configuration page starts from them and falls back to them for
/// fields a gateway leaves out.
/// </summary>
public static class GatewayConfigDefaults
{
    public const string Bind = "127.0.0.1";
    public const int Port = 18451;
    public const bool AdminHttpEnabled = true;
    public const int CookieImportMaxAccounts = 8;
    public const int CookieImportTimeoutSeconds = 180;
    public const bool BrowserProxyRelay = false;
    public const bool Headless = true;
    public const string DefaultAccountBackend = "auto";
    public const bool IgnoreUnsupportedParameters = false;
    public const bool SearchModelDropFunctions = true;
    public const bool ExposeSearchVariants = true;
    public const string DefaultSafetyThreshold = "OFF";
    public const bool ContinuationRetryEnabled = true;
    public const int BrowserIdleSeconds = 0;
    public const int BackendFailoverSeconds = 21600;
    public const int NonstreamKeepaliveSeconds = 0;
    public const int RequestRetentionDays = 90;

    // limits
    public const ulong RequestBytes = 32UL * 1024 * 1024;
    public const ulong ObjectBytes = 64UL * 1024 * 1024;
    public const ulong RelayBytes = 1024UL * 1024;
    public const int QueueSize = 8;
    public const int QueueSeconds = 30;
    public const int ResponseHeaderSeconds = 120;
    public const int GenerationSeconds = 240;
    public const int StreamIdleSeconds = 240;
    public const int MaxAttempts = 3;
    public const int MaxContinuationRetries = 1;
    public const int MaxConnections = 32;
    public const int HttpReadSeconds = 30;
    public const ulong AdmissionMemoryBytes = 256UL * 1024 * 1024;
    public const int ToolRegistrySize = 4096;

    // cooldown
    public const bool CooldownEnabled = true;
    public const int CooldownRateLimitMinuteSeconds = 60;
    public const int CooldownRateLimitModelSeconds = 20;
    public const int CooldownRateLimitDaySeconds = 60;
    public const bool CooldownDailyResetEnabled = true;
    public const int CooldownPermissionSeconds = 300;
    public const int CooldownAuthSeconds = 300;
    public const int CooldownTermsSeconds = 3600;
    public const bool CooldownRespectRetryAfter = true;
    public const int CooldownProbeIntervalSeconds = 20;
    public const int CooldownCongestionWindowSeconds = 30;

    // downloads
    public const string GithubMirror = "";

    // catalogs
    public const string PricingUrl = "https://raw.githubusercontent.com/mananekoha114/ais2api/pricing-data/gemini.json";
    public const string QuotaUrl = "https://raw.githubusercontent.com/mananekoha114/ais2api/main/quotas/aistudio.json";

    // proxy_pool
    public const bool ProxyPoolEnabled = false;
    public const string ProxyPoolFailoverPolicy = "strict";
    public const int ProxyPoolHealthCheckIntervalSeconds = 300;
    public const int ProxyPoolHealthCheckTimeoutSeconds = 10;
    public const string ProxyPoolHealthCheckUrl = "https://www.gstatic.com/generate_204";
    public const int ProxyPoolFailureThreshold = 3;
    public const int ProxyPoolRecoverySeconds = 300;
    public const int ProxyPoolMaxEntries = 64;

    // logging
    public const string LoggingLevel = "info";
    public const string LoggingHttpAudit = "errors";
    public const int LoggingRotateMb = 8;
    public const int LoggingKeepFiles = 2;
    public const bool LoggingMirrorToServiceLog = false;
}
