// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;

namespace Ais2Api.Client.Core.Formatting;

public readonly record struct GatewayNotificationContent(string Title, string Body);

/// <summary>Alert categories controlled by <see cref="NotificationSettings"/>.</summary>
public enum NotificationCategory
{
    QuotaExhausted,
    AccountInvalid,
    BackendSwitched,
    ServiceDown,
    LocalGatewayFailed,
}

/// <summary>Four visual states rendered on the desktop tray icon badge.</summary>
public enum TrayVisualState
{
    Ready,
    Generating,
    NotReady,
    Stopped,
}

/// <summary>Formatted snapshot for the desktop tray icon, tooltip, and base HTTP URL.</summary>
public readonly record struct TrayStatusSnapshot(
    TrayVisualState State,
    string Tooltip,
    string? BaseUrl);

public static class NotificationSettingsExtensions
{
    public static bool IsEnabled(this NotificationSettings? settings, NotificationCategory category)
    {
        if (settings is null)
        {
            return true;
        }

        if (settings.Muted)
        {
            return false;
        }

        return category switch
        {
            NotificationCategory.QuotaExhausted => settings.QuotaExhausted,
            NotificationCategory.AccountInvalid => settings.AccountInvalid,
            NotificationCategory.BackendSwitched => settings.BackendSwitched,
            NotificationCategory.ServiceDown => settings.ServiceDown,
            NotificationCategory.LocalGatewayFailed => settings.LocalGatewayFailed,
            _ => true,
        };
    }
}

/// <summary>
/// Pure formatters for foreground-service notifications, alert notifications, tray status snapshots,
/// and UTF-16 surrogate-safe truncation.
/// </summary>
public static class GatewayNotificationFormatter
{
    /// <summary>Maximum UTF-16 length accepted by Win32 <c>NOTIFYICONDATAW.szTip</c> (excluding null terminator).</summary>
    public const int MaxTrayTooltipLength = 127;

    public static string DefaultTitle => Locale.T("ais2api 本地网关", "ais2api local gateway");

    public static GatewayNotificationContent Format(
        string? localBaseUrl,
        bool isRunning,
        int activeRequests = 0,
        int queuedRequests = 0,
        string? activeAccountLabel = null)
    {
        if (!isRunning)
        {
            return new GatewayNotificationContent(DefaultTitle, Locale.T("正在启动本地网关…", "Starting the local gateway…"));
        }

        string endpoint = NormalizeEndpoint(localBaseUrl);
        string statePart = (activeRequests, queuedRequests) switch
        {
            (> 0, > 0) => Locale.T($"活跃生成 {activeRequests} · 排队 {queuedRequests}", $"Generating {activeRequests} · queued {queuedRequests}"),
            (> 0, _) => Locale.T($"活跃生成 {activeRequests}", $"Generating {activeRequests}"),
            (_, > 0) => Locale.T($"排队 {queuedRequests}", $"Queued {queuedRequests}"),
            _ => Locale.T("就绪", "Ready"),
        };

        string body = string.IsNullOrWhiteSpace(activeAccountLabel)
            ? $"{endpoint} · {statePart}"
            : $"{endpoint} · {statePart} · {activeAccountLabel.Trim()}";

        return new GatewayNotificationContent(DefaultTitle, body);
    }

    /// <summary>Formats a daily quota exhausted alert (<c>account.state</c> cooldown with <c>rate_limit_day</c>).</summary>
    public static GatewayNotificationContent FormatQuotaExhausted(
        string? accountLabel,
        string? model = null,
        string? gatewayName = null)
    {
        string account = FormatAccountLabel(accountLabel);
        string title = WithGatewayPrefix(
            Locale.T("账号每日额度已耗尽", "Account daily quota exhausted"),
            gatewayName);
        string body = string.IsNullOrWhiteSpace(model)
            ? Locale.T(
                $"{account} 的每日额度已用尽，已进入冷却。",
                $"{account} reached its daily quota and entered cooldown.")
            : Locale.T(
                $"{account} 在 {model.Trim()} 上的每日额度已用尽，已进入冷却。",
                $"{account} reached its daily quota on {model.Trim()} and entered cooldown.");
        return new GatewayNotificationContent(title, body);
    }

    /// <summary>
    /// Formats an account invalidation alert for cooldown kinds (<c>login_expired</c>, <c>auth</c>,
    /// <c>terms_required</c>) and probe failures (<c>session_expired</c>, <c>missing_cookies</c>,
    /// <c>terms_required</c>, <c>401</c>).
    /// </summary>
    public static GatewayNotificationContent FormatAccountInvalid(
        string? accountLabel,
        string? kindOrCode = null,
        string? gatewayName = null)
    {
        string account = FormatAccountLabel(accountLabel);
        string normalized = kindOrCode?.Trim().ToLowerInvariant() ?? string.Empty;
        string title;
        string body;
        switch (normalized)
        {
            case "terms_required":
                title = Locale.T("账号需要同意条款", "Account requires terms acceptance");
                body = Locale.T(
                    $"{account} 需要在浏览器中登录 AI Studio 并同意条款后才能继续使用。",
                    $"{account} must sign in to AI Studio in a browser and accept its terms before continuing.");
                break;

            case "login_expired":
            case "session_expired":
            case "missing_cookies":
                title = Locale.T("账号登录已失效", "Account sign-in expired");
                body = Locale.T(
                    $"{account} 的登录会话已失效，请重新导入 Cookie 或重新登录。",
                    $"{account}'s sign-in session expired. Re-import cookies or sign in again.");
                break;

            default:
                title = Locale.T("账号认证失败", "Account authentication failed");
                body = Locale.T(
                    $"{account} 认证失败，请检查账号状态或重新导入凭据。",
                    $"Authentication failed for {account}. Check the account status or re-import credentials.");
                break;
        }

        return new GatewayNotificationContent(WithGatewayPrefix(title, gatewayName), body);
    }

    /// <summary>Formats an automatic browser backend switch alert (<c>account.state</c> <c>backend_switch</c>).</summary>
    public static GatewayNotificationContent FormatBackendSwitched(
        string? accountLabel,
        string? fromBackend,
        string? toBackend,
        string? gatewayName = null)
    {
        string account = FormatAccountLabel(accountLabel);
        string title = WithGatewayPrefix(
            Locale.T("浏览器后端已自动切换", "Browser backend switched"),
            gatewayName);
        bool hasFrom = !string.IsNullOrWhiteSpace(fromBackend);
        bool hasTo = !string.IsNullOrWhiteSpace(toBackend);
        string body;
        if (hasFrom && hasTo)
        {
            string fromName = GatewayFormatters.BackendLabel(fromBackend);
            string toName = GatewayFormatters.BackendLabel(toBackend);
            body = Locale.T(
                $"{account} 已从 {fromName} 临时切换至 {toName}。",
                $"{account} temporarily switched from {fromName} to {toName}.");
        }
        else if (hasTo)
        {
            string toName = GatewayFormatters.BackendLabel(toBackend);
            body = Locale.T(
                $"{account} 已临时切换至 {toName}。",
                $"{account} temporarily switched to {toName}.");
        }
        else
        {
            body = Locale.T(
                $"{account} 已自动切换浏览器后端。",
                $"{account} switched browser backends automatically.");
        }

        return new GatewayNotificationContent(title, body);
    }

    /// <summary>Formats a gateway service stop or unexpected disconnection alert.</summary>
    public static GatewayNotificationContent FormatServiceDown(
        string? gatewayName = null,
        string? reason = null,
        bool isReconnecting = false)
    {
        string title = WithGatewayPrefix(
            isReconnecting
                ? Locale.T("网关连接中断", "Gateway connection lost")
                : Locale.T("网关服务已停止", "Gateway service stopped"),
            gatewayName);

        string body;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            string trimmedReason = reason.Trim();
            body = isReconnecting
                ? Locale.T(
                    $"与网关的连接已断开，正在尝试重连：{trimmedReason}",
                    $"Connection to the gateway dropped; reconnecting: {trimmedReason}")
                : Locale.T(
                    $"网关意外停止或断开：{trimmedReason}",
                    $"The gateway stopped or disconnected unexpectedly: {trimmedReason}");
        }
        else
        {
            body = isReconnecting
                ? Locale.T(
                    "与网关的连接已断开，正在尝试自动重连。",
                    "Connection to the gateway dropped. Attempting to reconnect.")
                : Locale.T(
                    "网关服务意外停止或连接中断，请检查服务状态。",
                    "The gateway service stopped or disconnected unexpectedly. Check the service status.");
        }

        return new GatewayNotificationContent(title, body);
    }

    /// <summary>Formats a local gateway start or restart failure alert.</summary>
    public static GatewayNotificationContent FormatLocalGatewayFailed(string? detail = null)
    {
        string title = Locale.T("本机网关启动失败", "Local gateway failed to start");
        string body = string.IsNullOrWhiteSpace(detail)
            ? Locale.T(
                "无法启动或重启本机网关，请检查环境诊断信息。",
                "Could not start or restart the local gateway. Check Diagnostics for details.")
            : detail.Trim();
        return new GatewayNotificationContent(title, body);
    }

    /// <summary>
    /// Computes the tray icon visual state and UTF-16 bounded tooltip (<c>&lt;= 127</c> chars)
    /// from the active gateway's link state, status, HTTP base URL, and friendly account label.
    /// </summary>
    public static TrayStatusSnapshot FormatTrayStatus(
        GatewayLinkState link,
        StatusDto? status,
        bool passwordChangeRequired,
        string? httpBaseUrl,
        string? activeAccountLabel)
    {
        TrayVisualState state = ResolveTrayVisualState(link, status, passwordChangeRequired);
        string healthText = GatewayFormatters.DescribeHealth(link, status, passwordChangeRequired).Text;

        var parts = new List<string>(4) { "ais2api", healthText };
        string? normalizedBaseUrl = string.IsNullOrWhiteSpace(httpBaseUrl)
            ? null
            : httpBaseUrl.Trim().TrimEnd('/');
        if (normalizedBaseUrl is not null)
        {
            string compactAddress = StripHttpScheme(normalizedBaseUrl);
            if (!string.IsNullOrEmpty(compactAddress))
            {
                parts.Add(compactAddress);
            }
        }

        if (link == GatewayLinkState.Connected &&
            !passwordChangeRequired &&
            !string.IsNullOrWhiteSpace(activeAccountLabel))
        {
            parts.Add(activeAccountLabel.Trim());
        }

        string tooltip = TruncateUtf16(string.Join(" · ", parts), MaxTrayTooltipLength);
        return new TrayStatusSnapshot(state, tooltip, normalizedBaseUrl);
    }

    /// <summary>
    /// Truncates <paramref name="value"/> to at most <paramref name="maxChars"/> UTF-16 code units,
    /// appending an ellipsis when truncated and never splitting a UTF-16 surrogate pair.
    /// </summary>
    public static string TruncateUtf16(string? value, int maxChars)
    {
        if (string.IsNullOrEmpty(value) || maxChars <= 0)
        {
            return string.Empty;
        }

        if (value.Length <= maxChars)
        {
            return value;
        }

        if (maxChars == 1)
        {
            return char.IsSurrogate(value[0]) ? string.Empty : value[..1];
        }

        int cut = maxChars - 1;
        if (char.IsHighSurrogate(value[cut - 1]))
        {
            cut--;
        }

        return string.Concat(value.AsSpan(0, cut), "…");
    }

    private static TrayVisualState ResolveTrayVisualState(
        GatewayLinkState link,
        StatusDto? status,
        bool passwordChangeRequired)
    {
        if (link == GatewayLinkState.Connected &&
            !passwordChangeRequired &&
            status is { Ready: true } &&
            status.LoggingHealthy != false)
        {
            return status.Active == true ? TrayVisualState.Generating : TrayVisualState.Ready;
        }

        if (link is GatewayLinkState.NotConnected or GatewayLinkState.Unreachable)
        {
            return TrayVisualState.Stopped;
        }

        return TrayVisualState.NotReady;
    }

    private static string FormatAccountLabel(string? accountLabel) =>
        string.IsNullOrWhiteSpace(accountLabel)
            ? Locale.T("账号", "Account")
            : accountLabel.Trim();

    private static string WithGatewayPrefix(string title, string? gatewayName) =>
        string.IsNullOrWhiteSpace(gatewayName)
            ? title
            : $"{gatewayName.Trim()} · {title}";

    private static string NormalizeEndpoint(string? localBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(localBaseUrl))
        {
            return "127.0.0.1:18451";
        }

        return StripHttpScheme(localBaseUrl.Trim().TrimEnd('/'));
    }

    private static string StripHttpScheme(string value)
    {
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return value["http://".Length..];
        }

        if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return value["https://".Length..];
        }

        return value;
    }
}
