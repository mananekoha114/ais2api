// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.Core.Validation;

public readonly record struct ConfigValidationIssue(string Field, string Message);

public sealed record ConfigValidationResult(IReadOnlyList<ConfigValidationIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// Client-side mirror of <c>Config::validate()</c> and <c>restart_required()</c> from <c>src/config.cpp</c>.
/// Issue messages are in the client language and describe the field's own value, since the page shows
/// each one under its setting.
/// </summary>
public static class ConfigValidator
{
    public const ulong MaxRequestBytes = 64UL * 1024UL * 1024UL;
    public const ulong MinAdmissionMemoryBytes = 1024UL * 1024UL;
    public const ulong MaxUInt32Bytes = uint.MaxValue;

    public static ConfigValidationResult Validate(GatewayConfigDto config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var issues = new List<ConfigValidationIssue>();

        ValidateSecret(config.AdminKey, "admin_key", issues);
        ValidateSecret(config.ApiKey, "api_key", issues);
        ValidateSecret(config.CookieImportKey, "cookie_import_key", issues);

        if (config.AdminOrigins is not null)
        {
            foreach (string origin in config.AdminOrigins)
            {
                if (!IsValidAdminOrigin(origin))
                {
                    issues.Add(new ConfigValidationIssue("admin_origins", Locale.T($"不是有效的 http(s) 来源：{origin}", $"Not a valid http(s) origin: {origin}")));
                }
            }
        }

        if (config.ApiOrigins is not null)
        {
            foreach (string origin in config.ApiOrigins)
            {
                if (!IsValidApiOrigin(origin))
                {
                    issues.Add(new ConfigValidationIssue("api_origins", Locale.T($"不是有效的推理 CORS 来源（* 或 http(s)://主机[:端口]）：{origin}", $"Not a valid inference CORS origin (* or http(s)://host[:port]): {origin}")));
                }
            }
        }

        if (config.DefaultAccountBackend is string defaultBackend &&
            defaultBackend is not ("auto" or "camoufox" or "spidermonkey"))
        {
            issues.Add(new ConfigValidationIssue("default_account_backend", Locale.T("必须是 auto、camoufox 或 spidermonkey。", "Must be auto, camoufox, or spidermonkey.")));
        }

        if (config.DefaultSafetyThreshold is string safety &&
            safety is not ("OFF" or "BLOCK_NONE" or "BLOCK_ONLY_HIGH" or "BLOCK_MEDIUM_AND_ABOVE" or "BLOCK_LOW_AND_ABOVE" or "UNSET"))
        {
            issues.Add(new ConfigValidationIssue("default_safety_threshold", Locale.T("不是有效的安全过滤阈值。", "Not a valid safety threshold.")));
        }

        if (config.BackendFailoverSeconds is int failover && (failover < 0 || failover > 604800))
        {
            issues.Add(new ConfigValidationIssue("backend_failover_seconds", Range(0, 604800)));
        }

        if (config.Downloads?.GithubMirror is string mirror && !string.IsNullOrEmpty(mirror) && !IsValidRemoteUrl(mirror, allowQuery: false))
        {
            issues.Add(new ConfigValidationIssue(
                "downloads.github_mirror",
                Locale.T(
                    "必须为空、https:// 地址或私网/回环 http:// 地址，且不能包含账密、查询参数或片段。",
                    "Must be empty, an https:// URL, or a private/loopback http:// URL without credentials, query, or fragment.")));
        }

        if (config.Catalogs is CatalogsConfigDto catalogs)
        {
            if (catalogs.PricingUrl is string pricingUrl && !string.IsNullOrEmpty(pricingUrl) && !IsValidRemoteUrl(pricingUrl, allowQuery: true))
            {
                issues.Add(new ConfigValidationIssue(
                    "catalogs.pricing_url",
                    Locale.T(
                        "必须为空（离线模式）、https:// 地址或私网/回环 http:// 地址，且不能包含账密或片段。",
                        "Must be empty (offline mode), an https:// URL, or a private/loopback http:// URL without credentials or fragment.")));
            }

            if (catalogs.QuotaUrl is string quotaUrl && !string.IsNullOrEmpty(quotaUrl) && !IsValidRemoteUrl(quotaUrl, allowQuery: true))
            {
                issues.Add(new ConfigValidationIssue(
                    "catalogs.quota_url",
                    Locale.T(
                        "必须为空（离线模式）、https:// 地址或私网/回环 http:// 地址，且不能包含账密或片段。",
                        "Must be empty (offline mode), an https:// URL, or a private/loopback http:// URL without credentials or fragment.")));
            }
        }

        if (string.IsNullOrWhiteSpace(config.Bind))
        {
            issues.Add(new ConfigValidationIssue("bind", Locale.T("请填写监听地址。", "Enter a listen address.")));
        }

        if (string.IsNullOrWhiteSpace(config.DataDir))
        {
            issues.Add(new ConfigValidationIssue("data_dir", Locale.T("请填写数据目录。", "Enter a data folder.")));
        }

        if (config.Port is null or < 1 or > 65535)
        {
            issues.Add(new ConfigValidationIssue("port", Range(1, 65535)));
        }

        if (config.BrowserProxyRelay == true && !string.IsNullOrWhiteSpace(config.Proxy))
        {
            if (!IsRelaySupportedProxy(config.Proxy))
            {
                issues.Add(new ConfigValidationIssue(
                    "proxy",
                    Locale.T(
                        "使用本机代理转发时，代理必须写成 http://[用户名:密码@]主机:端口 或 socks5://[用户名:密码@]主机:端口。",
                        "With the local proxy relay, the proxy must be http://[user:pass@]host:port or socks5://[user:pass@]host:port.")));
            }
        }

        if (config.BrowserIdleSeconds is int idle && idle != 0 && (idle < 10 || idle > 86400))
        {
            issues.Add(new ConfigValidationIssue("browser_idle_seconds", Locale.T("必须是 0，或在 10–86400 之间。", "Must be 0 or 10–86400.")));
        }

        if (config.NonstreamKeepaliveSeconds is int keepalive && (keepalive < 0 || keepalive > 120))
        {
            issues.Add(new ConfigValidationIssue("nonstream_keepalive_seconds", Range(0, 120)));
        }

        if (config.RequestRetentionDays is int retention && (retention < 1 || retention > 3650))
        {
            issues.Add(new ConfigValidationIssue("request_retention_days", Range(1, 3650)));
        }

        if (config.CookieImportMaxAccounts is int maxAcc && (maxAcc < 1 || maxAcc > 32))
        {
            issues.Add(new ConfigValidationIssue("cookie_import_max_accounts", Range(1, 32)));
        }

        if (config.CookieImportTimeoutSeconds is int importTimeout && (importTimeout < 1 || importTimeout > 240))
        {
            issues.Add(new ConfigValidationIssue("cookie_import_timeout_seconds", Range(1, 240)));
        }

        if (config.ModelAliases is not null)
        {
            foreach ((string alias, string target) in config.ModelAliases)
            {
                if (string.IsNullOrWhiteSpace(alias) || string.IsNullOrWhiteSpace(target))
                {
                    issues.Add(new ConfigValidationIssue("model_aliases", Locale.T("别名和目标模型都不能为空。", "Aliases and their target models can't be empty.")));
                    break;
                }
            }
        }

        if (config.ConfiguredModels is not null)
        {
            foreach (JsonElement model in config.ConfiguredModels)
            {
                if (model.ValueKind is not (JsonValueKind.String or JsonValueKind.Object))
                {
                    issues.Add(new ConfigValidationIssue("configured_models", Locale.T("每一项必须是字符串或对象。", "Each entry must be a string or an object.")));
                    break;
                }
            }
        }

        if (config.ModelDefaults is not null)
        {
            ValidateModelDefaults(config.ModelDefaults, issues);
        }

        if (config.Limits is LimitsDto limits)
        {
            if (limits.RequestBytes is ulong reqBytes && (reqBytes == 0 || reqBytes > MaxRequestBytes))
            {
                issues.Add(new ConfigValidationIssue("limits.request_bytes", Locale.T("必须在 1–67108864（64 MiB）之间。", "Must be 1–67108864 (64 MiB).")));
            }

            if (limits.ObjectBytes is ulong objBytes && (objBytes == 0 || objBytes > MaxUInt32Bytes))
            {
                issues.Add(new ConfigValidationIssue("limits.object_bytes", Locale.T("必须在 1–4294967295 之间。", "Must be 1–4294967295.")));
            }

            if (limits.RelayBytes is ulong relayBytes)
            {
                if (relayBytes == 0 || relayBytes > MaxUInt32Bytes)
                {
                    issues.Add(new ConfigValidationIssue("limits.relay_bytes", Locale.T("必须在 1–4294967295 之间。", "Must be 1–4294967295.")));
                }
                else if (limits.ObjectBytes is ulong ob && relayBytes > ob)
                {
                    issues.Add(new ConfigValidationIssue("limits.relay_bytes", Locale.T("不能大于单个对象上限（limits.object_bytes）。", "Can't exceed the object limit (limits.object_bytes).")));
                }
            }

            if (limits.QueueSize is int qs && (qs < 1 || qs > 4096))
            {
                issues.Add(new ConfigValidationIssue("limits.queue_size", Range(1, 4096)));
            }

            if (limits.QueueSeconds is int qSec && qSec < 1)
            {
                issues.Add(new ConfigValidationIssue("limits.queue_seconds", Positive()));
            }

            if (limits.ResponseHeaderSeconds is int rhSec && rhSec < 1)
            {
                issues.Add(new ConfigValidationIssue("limits.response_header_seconds", Positive()));
            }

            if (limits.GenerationSeconds is int genSec && genSec < 1)
            {
                issues.Add(new ConfigValidationIssue("limits.generation_seconds", Positive()));
            }

            if (limits.StreamIdleSeconds is int idleSec && idleSec < 1)
            {
                issues.Add(new ConfigValidationIssue("limits.stream_idle_seconds", Positive()));
            }

            if (limits.MaxAttempts is int attempts && (attempts < 1 || attempts > 16))
            {
                issues.Add(new ConfigValidationIssue("limits.max_attempts", Range(1, 16)));
            }

            if (limits.MaxContinuationRetries is int contRetries && (contRetries < 0 || contRetries > 16))
            {
                issues.Add(new ConfigValidationIssue("limits.max_continuation_retries", Range(0, 16)));
            }

            if (limits.MaxConnections is int maxConn && (maxConn < 1 || maxConn > 1024))
            {
                issues.Add(new ConfigValidationIssue("limits.max_connections", Range(1, 1024)));
            }

            if (limits.HttpReadSeconds is int httpRead && (httpRead < 1 || httpRead > 3600))
            {
                issues.Add(new ConfigValidationIssue("limits.http_read_seconds", Range(1, 3600)));
            }

            if (limits.AdmissionMemoryBytes is ulong admBytes)
            {
                if (admBytes < MinAdmissionMemoryBytes || admBytes > MaxUInt32Bytes)
                {
                    issues.Add(new ConfigValidationIssue("limits.admission_memory_bytes", Locale.T("必须在 1048576–4294967295（1 MiB–4 GiB）之间。", "Must be 1048576–4294967295 (1 MiB–4 GiB).")));
                }
                else if (limits.RequestBytes is ulong rb && admBytes < rb)
                {
                    issues.Add(new ConfigValidationIssue("limits.admission_memory_bytes", Locale.T("不能小于请求体上限（limits.request_bytes）。", "Can't be less than the request body limit (limits.request_bytes).")));
                }
            }

            if (limits.ToolRegistrySize is int toolSize && (toolSize < 64 || toolSize > 65536))
            {
                issues.Add(new ConfigValidationIssue("limits.tool_registry_size", Range(64, 65536)));
            }
        }

        if (config.Cooldown is CooldownConfigDto cooldown)
        {
            if (cooldown.RateLimitMinuteSeconds is int rlMinute && (rlMinute < 0 || rlMinute > 86400))
            {
                issues.Add(new ConfigValidationIssue("cooldown.rate_limit_minute_seconds", Range(0, 86400)));
            }

            if (cooldown.RateLimitModelSeconds is int rlModel && (rlModel < 0 || rlModel > 86400))
            {
                issues.Add(new ConfigValidationIssue("cooldown.rate_limit_model_seconds", Range(0, 86400)));
            }

            if (cooldown.RateLimitDaySeconds is int rlDay && (rlDay < 0 || rlDay > 86400))
            {
                issues.Add(new ConfigValidationIssue("cooldown.rate_limit_day_seconds", Range(0, 86400)));
            }

            if (cooldown.PermissionSeconds is int permSec && (permSec < 0 || permSec > 86400))
            {
                issues.Add(new ConfigValidationIssue("cooldown.permission_seconds", Range(0, 86400)));
            }

            if (cooldown.AuthSeconds is int authSec && (authSec < 0 || authSec > 86400))
            {
                issues.Add(new ConfigValidationIssue("cooldown.auth_seconds", Range(0, 86400)));
            }

            if (cooldown.TermsSeconds is int termsSec && (termsSec < 0 || termsSec > 86400))
            {
                issues.Add(new ConfigValidationIssue("cooldown.terms_seconds", Range(0, 86400)));
            }

            if (cooldown.ProbeIntervalSeconds is int probeSec && (probeSec < 0 || probeSec > 3600))
            {
                issues.Add(new ConfigValidationIssue("cooldown.probe_interval_seconds", Range(0, 3600)));
            }

            if (cooldown.CongestionWindowSeconds is int congSec && (congSec < 0 || congSec > 300))
            {
                issues.Add(new ConfigValidationIssue("cooldown.congestion_window_seconds", Range(0, 300)));
            }
        }

        return new ConfigValidationResult(issues);
    }

    /// <summary>
    /// Determines whether switching from <paramref name="previous"/> to <paramref name="next"/>
    /// requires a gateway restart. Hot-reloadable fields such as <c>admin_http_enabled</c> return <see langword="false"/>.
    /// </summary>
    public static bool RequiresRestart(GatewayConfigDto previous, GatewayConfigDto next)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(next);

        return !string.Equals(previous.Bind, next.Bind, StringComparison.Ordinal) ||
               previous.Port != next.Port ||
               !string.Equals(previous.DataDir, next.DataDir, StringComparison.Ordinal) ||
               !string.Equals(previous.BrowserExecutable, next.BrowserExecutable, StringComparison.Ordinal) ||
               !string.Equals(previous.Proxy, next.Proxy, StringComparison.Ordinal) ||
               previous.BrowserProxyRelay != next.BrowserProxyRelay ||
               previous.Headless != next.Headless;
    }

    public static bool IsValidApiOrigin(string? origin) =>
        string.Equals(origin, "*", StringComparison.Ordinal) || IsValidAdminOrigin(origin);

    public static bool IsValidRemoteUrl(string? url, bool allowQuery)
    {
        if (string.IsNullOrEmpty(url) || url.Length > 2048)
        {
            return false;
        }

        bool isHttps;
        int schemeEnd;
        if (url.StartsWith("https://", StringComparison.Ordinal))
        {
            isHttps = true;
            schemeEnd = 8;
        }
        else if (url.StartsWith("http://", StringComparison.Ordinal))
        {
            isHttps = false;
            schemeEnd = 7;
        }
        else
        {
            return false;
        }

        foreach (char ch in url)
        {
            if (ch <= 32 || ch >= 127 || ch == '\\')
            {
                return false;
            }
        }

        if (url.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        if (!allowQuery && url.Contains('?', StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> afterScheme = url.AsSpan(schemeEnd);
        int authorityEnd = afterScheme.IndexOfAny("/?#");
        ReadOnlySpan<char> authority = authorityEnd >= 0 ? afterScheme[..authorityEnd] : afterScheme;
        if (authority.IsEmpty || authority.Contains('@') || authority.Contains('*'))
        {
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        return isHttps || IsPrivateOrLoopbackHost(uri.Host);
    }

    private static bool IsPrivateOrLoopbackHost(string host)
    {
        ReadOnlySpan<char> bare = host.AsSpan();
        if (bare.Length >= 2 && bare[0] == '[' && bare[^1] == ']')
        {
            bare = bare[1..^1];
        }

        if (bare.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(bare, out IPAddress? ip))
        {
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }
            else
            {
                byte[] v6 = ip.GetAddressBytes();
                return IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || (v6[0] & 0xfe) == 0xfc;
            }
        }

        byte[] v4 = ip.GetAddressBytes();
        return v4[0] == 127 ||
               v4[0] == 10 ||
               (v4[0] == 172 && v4[1] is >= 16 and <= 31) ||
               (v4[0] == 192 && v4[1] == 168) ||
               (v4[0] == 169 && v4[1] == 254);
    }

    public static bool IsValidAdminOrigin(string? origin)
    {
        if (string.IsNullOrEmpty(origin))
        {
            return false;
        }

        int start = origin.StartsWith("https://", StringComparison.Ordinal)
            ? 8
            : origin.StartsWith("http://", StringComparison.Ordinal) ? 7 : 0;
        if (start == 0)
        {
            return false;
        }

        ReadOnlySpan<char> authority = origin.AsSpan(start);
        if (authority.IsEmpty || authority.IndexOfAny("/?#@*\\") >= 0)
        {
            return false;
        }

        foreach (char ch in authority)
        {
            if (ch <= 32 || ch >= 127)
            {
                return false;
            }
        }

        ReadOnlySpan<char> portSpan = ReadOnlySpan<char>.Empty;
        if (authority[0] == '[')
        {
            int end = authority.IndexOf(']');
            if (end < 0)
            {
                return false;
            }

            ReadOnlySpan<char> host = authority.Slice(1, end - 1);
            if (host.Contains('%') || !IPAddress.TryParse(host, out IPAddress? ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }

            ReadOnlySpan<char> rest = authority[(end + 1)..];
            if (!rest.IsEmpty)
            {
                if (rest[0] != ':' || rest.Length == 1)
                {
                    return false;
                }

                portSpan = rest[1..];
            }
        }
        else
        {
            int colon = authority.IndexOf(':');
            ReadOnlySpan<char> host = colon >= 0 ? authority[..colon] : authority;
            if (colon >= 0)
            {
                portSpan = authority[(colon + 1)..];
                if (portSpan.IsEmpty)
                {
                    return false;
                }
            }

            if (host.IsEmpty || host.Length > 253)
            {
                return false;
            }

            if (host[^1] == '.')
            {
                host = host[..^1];
            }

            if (host.IsEmpty)
            {
                return false;
            }

            while (!host.IsEmpty)
            {
                int dot = host.IndexOf('.');
                ReadOnlySpan<char> label = dot >= 0 ? host[..dot] : host;
                if (label.IsEmpty || label.Length > 63 || label[0] == '-' || label[^1] == '-')
                {
                    return false;
                }

                foreach (char ch in label)
                {
                    bool ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-';
                    if (!ok)
                    {
                        return false;
                    }
                }

                if (dot < 0)
                {
                    break;
                }

                host = host[(dot + 1)..];
            }
        }

        if (!portSpan.IsEmpty)
        {
            uint port = 0;
            foreach (char ch in portSpan)
            {
                if (ch < '0' || ch > '9')
                {
                    return false;
                }

                port = (port * 10u) + (uint)(ch - '0');
                if (port > 65535u)
                {
                    return false;
                }
            }

            if (port == 0)
            {
                return false;
            }
        }

        return true;
    }

    private static string Range(int min, int max) =>
        Locale.T($"必须在 {min}–{max} 之间。", $"Must be {min}–{max}.");

    private static string Positive() => Locale.T("必须大于 0。", "Must be greater than 0.");

    private static void ValidateSecret(string? secret, string field, List<ConfigValidationIssue> issues)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return;
        }

        if (string.Equals(secret, "***", StringComparison.Ordinal))
        {
            issues.Add(new ConfigValidationIssue(field, Locale.T("不能保存隐藏后的密钥（***）。", "A hidden secret (***) can't be saved.")));
            return;
        }

        if (secret.Length > PasswordValidator.MaxLength || !PasswordValidator.IsVisibleAsciiWithoutWhitespace(secret))
        {
            issues.Add(new ConfigValidationIssue(
                field,
                Locale.T("最多 4096 个可见 ASCII 字符，不能包含空白。", "At most 4096 visible ASCII characters, without whitespace.")));
        }
    }

    private static bool IsRelaySupportedProxy(string proxy)
    {
        if (!Uri.TryCreate(proxy, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        bool supportedScheme = string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(uri.Scheme, "socks5", StringComparison.OrdinalIgnoreCase);
        return supportedScheme && !string.IsNullOrWhiteSpace(uri.Host) && uri.Port is >= 1 and <= 65535;
    }

    private static void ValidateModelDefaults(Dictionary<string, JsonElement> modelDefaults, List<ConfigValidationIssue> issues)
    {
        foreach ((string key, JsonElement value) in modelDefaults)
        {
            if (!IsValidModelDefaultsKey(key))
            {
                issues.Add(new ConfigValidationIssue(
                    "model_defaults",
                    Locale.T("键必须是 \"*\" 或有效的模型 ID。", "Keys must be \"*\" or valid model IDs.")));
                return;
            }

            if (value.ValueKind != JsonValueKind.Object)
            {
                issues.Add(new ConfigValidationIssue(
                    "model_defaults",
                    Locale.T($"model_defaults[\"{key}\"] 的值必须是 JSON 对象。", $"model_defaults[\"{key}\"] must be a JSON object.")));
                return;
            }

            string? error = ValidateModelDefaultEntry(value);
            if (error is not null)
            {
                issues.Add(new ConfigValidationIssue("model_defaults", $"model_defaults[\"{key}\"]: {error}"));
                return;
            }
        }
    }

    private static bool IsValidModelDefaultsKey(string key)
    {
        if (string.Equals(key, "*", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.IsNullOrEmpty(key) || key.Length > 256)
        {
            return false;
        }

        foreach (char ch in key)
        {
            if (ch < 33 || ch > 126 || ch is '/' or '?' or '#' or '\\' or '(' or ')')
            {
                return false;
            }
        }

        return true;
    }

    private static string? ValidateModelDefaultEntry(JsonElement entry)
    {
        var seenTop = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty prop in entry.EnumerateObject())
        {
            string canonical = CanonicalTopLevelDefaultKey(prop.Name);
            if (!seenTop.Add(canonical))
            {
                return Locale.T($"存在冲突的重复字段：{canonical}。", $"Conflicting duplicate field: {canonical}.");
            }

            JsonElement fv = prop.Value;
            switch (canonical)
            {
                case "generationConfig":
                    if (fv.ValueKind != JsonValueKind.Object)
                    {
                        return Locale.T("generationConfig 必须是对象。", "generationConfig must be an object.");
                    }

                    string? genErr = ValidateGenerationConfig(fv);
                    if (genErr is not null)
                    {
                        return genErr;
                    }

                    break;

                case "safetySettings":
                    if (fv.ValueKind != JsonValueKind.Array)
                    {
                        return Locale.T("safetySettings 必须是数组。", "safetySettings must be an array.");
                    }

                    foreach (JsonElement item in fv.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object ||
                            !item.TryGetProperty("category", out JsonElement cat) ||
                            cat.ValueKind != JsonValueKind.String ||
                            string.IsNullOrEmpty(cat.GetString()) ||
                            !item.TryGetProperty("threshold", out JsonElement thr) ||
                            thr.ValueKind != JsonValueKind.String ||
                            string.IsNullOrEmpty(thr.GetString()))
                        {
                            return Locale.T(
                                "safetySettings 的每一项都必须是包含非空字符串 category 和 threshold 的对象。",
                                "safetySettings items must be objects with non-empty string category and threshold.");
                        }
                    }

                    break;

                case "systemInstruction":
                    if (fv.ValueKind != JsonValueKind.Object)
                    {
                        return Locale.T("systemInstruction 必须是对象。", "systemInstruction must be an object.");
                    }

                    break;

                case "toolConfig":
                    if (fv.ValueKind != JsonValueKind.Object)
                    {
                        return Locale.T("toolConfig 必须是对象。", "toolConfig must be an object.");
                    }

                    break;

                case "tools":
                    if (fv.ValueKind != JsonValueKind.Array)
                    {
                        return Locale.T("tools 必须是数组。", "tools must be an array.");
                    }

                    foreach (JsonElement item in fv.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            return Locale.T("tools 的每一项都必须是对象。", "tools items must be objects.");
                        }
                    }

                    break;

                default:
                    return Locale.T($"不支持的默认参数字段：{prop.Name}。", $"Unsupported default field: {prop.Name}.");
            }
        }

        return null;
    }

    private static string? ValidateGenerationConfig(JsonElement gen)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool hasResponseSchema = false;
        bool hasResponseJsonSchema = false;

        foreach (JsonProperty prop in gen.EnumerateObject())
        {
            string key = CanonicalGenerationConfigKey(prop.Name);
            if (string.Equals(key, "responseSchema", StringComparison.Ordinal))
            {
                if (string.Equals(prop.Name, "responseJsonSchema", StringComparison.Ordinal) ||
                    string.Equals(prop.Name, "response_json_schema", StringComparison.Ordinal))
                {
                    hasResponseJsonSchema = true;
                }
                else
                {
                    hasResponseSchema = true;
                }

                if (hasResponseSchema && hasResponseJsonSchema)
                {
                    return Locale.T(
                        "generationConfig.responseSchema 与 responseJsonSchema 冲突。",
                        "generationConfig.responseSchema conflicts with responseJsonSchema.");
                }
            }
            else if (!seen.Add(key))
            {
                return Locale.T($"generationConfig 存在冲突的重复字段：{key}。", $"Conflicting duplicate generationConfig field: {key}.");
            }

            JsonElement v = prop.Value;
            switch (key)
            {
                case "thinkingConfig":
                case "imageConfig":
                case "responseSchema":
                case "speechConfig":
                case "routingConfig":
                case "modelSelectionConfig":
                    if (v.ValueKind != JsonValueKind.Object)
                    {
                        return Locale.T($"generationConfig.{key} 必须是对象。", $"generationConfig.{key} must be an object.");
                    }

                    break;

                case "temperature":
                case "topP":
                case "presencePenalty":
                case "frequencyPenalty":
                    if (v.ValueKind != JsonValueKind.Number)
                    {
                        return Locale.T($"generationConfig.{key} 必须是数字。", $"generationConfig.{key} must be a number.");
                    }

                    break;

                case "topK":
                case "maxOutputTokens":
                case "candidateCount":
                case "seed":
                    if (v.ValueKind != JsonValueKind.Number || (!v.TryGetInt64(out _) && !v.TryGetUInt64(out _)))
                    {
                        return Locale.T($"generationConfig.{key} 必须是整数。", $"generationConfig.{key} must be an integer.");
                    }

                    break;

                case "responseMimeType":
                case "mediaResolution":
                    if (v.ValueKind != JsonValueKind.String)
                    {
                        return Locale.T($"generationConfig.{key} 必须是字符串。", $"generationConfig.{key} must be a string.");
                    }

                    break;

                case "responseLogprobs":
                case "audioTimestamp":
                    if (v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        return Locale.T($"generationConfig.{key} 必须是布尔值。", $"generationConfig.{key} must be a boolean.");
                    }

                    break;

                case "stopSequences":
                case "responseModalities":
                    if (v.ValueKind != JsonValueKind.Array)
                    {
                        return Locale.T($"generationConfig.{key} 必须是数组。", $"generationConfig.{key} must be an array.");
                    }

                    foreach (JsonElement item in v.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String)
                        {
                            return Locale.T($"generationConfig.{key} 的每一项都必须是字符串。", $"generationConfig.{key} items must be strings.");
                        }
                    }

                    break;
            }
        }

        return null;
    }

    private static string CanonicalTopLevelDefaultKey(string name) => name switch
    {
        "generation_config" => "generationConfig",
        "safety_settings" => "safetySettings",
        "system_instruction" => "systemInstruction",
        "tool_config" => "toolConfig",
        "cached_content" => "cachedContent",
        _ => name,
    };

    private static string CanonicalGenerationConfigKey(string name) => name switch
    {
        "stop_sequences" => "stopSequences",
        "max_output_tokens" => "maxOutputTokens",
        "top_p" => "topP",
        "top_k" => "topK",
        "response_mime_type" => "responseMimeType",
        "response_schema" or "responseJsonSchema" or "response_json_schema" => "responseSchema",
        "presence_penalty" => "presencePenalty",
        "frequency_penalty" => "frequencyPenalty",
        "response_logprobs" => "responseLogprobs",
        "response_modalities" => "responseModalities",
        "thinking_config" => "thinkingConfig",
        "media_resolution" => "mediaResolution",
        "image_config" => "imageConfig",
        "candidate_count" => "candidateCount",
        "speech_config" => "speechConfig",
        "routing_config" => "routingConfig",
        "model_selection_config" => "modelSelectionConfig",
        "audio_timestamp" => "audioTimestamp",
        _ => name,
    };
}
