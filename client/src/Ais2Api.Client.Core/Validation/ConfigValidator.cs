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

        if (config.Limits is LimitsDto limits)
        {
            if (limits.RequestBytes is ulong reqBytes && (reqBytes == 0 || reqBytes > MaxRequestBytes))
            {
                issues.Add(new ConfigValidationIssue("limits.request_bytes", Locale.T("必须在 1–67108864（64 MiB）之间。", "Must be 1–67108864 (64 MiB).")));
            }

            if (limits.ObjectBytes is ulong objBytes && objBytes == 0)
            {
                issues.Add(new ConfigValidationIssue("limits.object_bytes", Positive()));
            }

            if (limits.RelayBytes is ulong relayBytes)
            {
                if (relayBytes == 0)
                {
                    issues.Add(new ConfigValidationIssue("limits.relay_bytes", Positive()));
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

            if (limits.MaxContinuationRetries is int contRetries && (contRetries < 1 || contRetries > 16))
            {
                issues.Add(new ConfigValidationIssue("limits.max_continuation_retries", Range(1, 16)));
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
               previous.Headless != next.Headless ||
               previous.Limits?.GenerationSeconds != next.Limits?.GenerationSeconds ||
               previous.Limits?.StreamIdleSeconds != next.Limits?.StreamIdleSeconds ||
               previous.Limits?.ObjectBytes != next.Limits?.ObjectBytes ||
               previous.Limits?.RelayBytes != next.Limits?.RelayBytes;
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
}
