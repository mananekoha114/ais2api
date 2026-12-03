// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class NotificationAndTrayFormatterTests
{
    [Fact]
    public void NotificationSettings_IsEnabled_MapsEveryCategoryAndNullDefaultsTrue()
    {
        NotificationSettings? none = null;
        foreach (NotificationCategory category in Enum.GetValues<NotificationCategory>())
        {
            Assert.True(none.IsEnabled(category));
        }

        var settings = new NotificationSettings
        {
            QuotaExhausted = false,
            AccountInvalid = true,
            BackendSwitched = false,
            ServiceDown = true,
            LocalGatewayFailed = false,
        };

        Assert.False(settings.IsEnabled(NotificationCategory.QuotaExhausted));
        Assert.True(settings.IsEnabled(NotificationCategory.AccountInvalid));
        Assert.False(settings.IsEnabled(NotificationCategory.BackendSwitched));
        Assert.True(settings.IsEnabled(NotificationCategory.ServiceDown));
        Assert.False(settings.IsEnabled(NotificationCategory.LocalGatewayFailed));
    }

    [Fact]
    public void Formatters_RenderAllFiveCategories_InChineseAndEnglish_WithOptionalGatewayPrefix()
    {
        using (Locale.Override(ClientLanguage.ZhCn))
        {
            GatewayNotificationContent quota = GatewayNotificationFormatter.FormatQuotaExhausted("Alice", "gemini-2.5-pro", "远端 A");
            Assert.Equal("远端 A · 账号每日额度已耗尽", quota.Title);
            Assert.Contains("Alice", quota.Body, StringComparison.Ordinal);
            Assert.Contains("gemini-2.5-pro", quota.Body, StringComparison.Ordinal);

            GatewayNotificationContent expired = GatewayNotificationFormatter.FormatAccountInvalid("Alice", "session_expired");
            Assert.Equal("账号登录已失效", expired.Title);
            Assert.Contains("Alice", expired.Body, StringComparison.Ordinal);

            GatewayNotificationContent terms = GatewayNotificationFormatter.FormatAccountInvalid("Alice", "terms_required", "本机");
            Assert.Equal("本机 · 账号需要同意条款", terms.Title);
            Assert.Contains("条款", terms.Body, StringComparison.Ordinal);

            GatewayNotificationContent auth = GatewayNotificationFormatter.FormatAccountInvalid("Alice", "401");
            Assert.Equal("账号认证失败", auth.Title);

            GatewayNotificationContent switched = GatewayNotificationFormatter.FormatBackendSwitched("Alice", "camoufox", "spidermonkey", "远端 A");
            Assert.Equal("远端 A · 浏览器后端已自动切换", switched.Title);
            Assert.Contains("Camoufox", switched.Body, StringComparison.Ordinal);
            Assert.Contains("SpiderMonkey", switched.Body, StringComparison.Ordinal);

            GatewayNotificationContent down = GatewayNotificationFormatter.FormatServiceDown("远端 A", "EOF", isReconnecting: true);
            Assert.Equal("远端 A · 网关连接中断", down.Title);
            Assert.Contains("EOF", down.Body, StringComparison.Ordinal);

            GatewayNotificationContent stopped = GatewayNotificationFormatter.FormatServiceDown();
            Assert.Equal("网关服务已停止", stopped.Title);

            GatewayNotificationContent localFail = GatewayNotificationFormatter.FormatLocalGatewayFailed("bind failed");
            Assert.Equal("本机网关启动失败", localFail.Title);
            Assert.Equal("bind failed", localFail.Body);
        }

        using (Locale.Override(ClientLanguage.En))
        {
            GatewayNotificationContent quota = GatewayNotificationFormatter.FormatQuotaExhausted("Alice", "gemini-2.5-pro", "Remote A");
            Assert.Equal("Remote A · Account daily quota exhausted", quota.Title);
            Assert.Contains("Alice", quota.Body, StringComparison.Ordinal);
            Assert.Contains("gemini-2.5-pro", quota.Body, StringComparison.Ordinal);

            GatewayNotificationContent expired = GatewayNotificationFormatter.FormatAccountInvalid("Alice", "missing_cookies");
            Assert.Equal("Account sign-in expired", expired.Title);

            GatewayNotificationContent terms = GatewayNotificationFormatter.FormatAccountInvalid("Alice", "terms_required");
            Assert.Equal("Account requires terms acceptance", terms.Title);

            GatewayNotificationContent auth = GatewayNotificationFormatter.FormatAccountInvalid("Alice", "auth");
            Assert.Equal("Account authentication failed", auth.Title);

            GatewayNotificationContent switched = GatewayNotificationFormatter.FormatBackendSwitched("Alice", "auto", "camoufox");
            Assert.Equal("Browser backend switched", switched.Title);
            Assert.Contains("Auto (Firefox)", switched.Body, StringComparison.Ordinal);
            Assert.Contains("Camoufox", switched.Body, StringComparison.Ordinal);

            GatewayNotificationContent down = GatewayNotificationFormatter.FormatServiceDown("Remote A", isReconnecting: false);
            Assert.Equal("Remote A · Gateway service stopped", down.Title);

            GatewayNotificationContent localFail = GatewayNotificationFormatter.FormatLocalGatewayFailed(null);
            Assert.Equal("Local gateway failed to start", localFail.Title);
            Assert.Contains("Diagnostics", localFail.Body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FormatTrayStatus_MapsAllFourVisualStates_AndLocalizesTooltip()
    {
        using (Locale.Override(ClientLanguage.ZhCn))
        {
            TrayStatusSnapshot ready = GatewayNotificationFormatter.FormatTrayStatus(
                GatewayLinkState.Connected,
                new StatusDto { Ready = true, Active = false, LoggingHealthy = true },
                passwordChangeRequired: false,
                httpBaseUrl: "http://127.0.0.1:18451/",
                activeAccountLabel: "主账号");
            Assert.Equal(TrayVisualState.Ready, ready.State);
            Assert.Equal("ais2api · 就绪 · 127.0.0.1:18451 · 主账号", ready.Tooltip);
            Assert.Equal("http://127.0.0.1:18451", ready.BaseUrl);

            TrayStatusSnapshot generating = GatewayNotificationFormatter.FormatTrayStatus(
                GatewayLinkState.Connected,
                new StatusDto { Ready = true, Active = true, LoggingHealthy = true },
                passwordChangeRequired: false,
                httpBaseUrl: "https://gw.example.com/",
                activeAccountLabel: "主账号");
            Assert.Equal(TrayVisualState.Generating, generating.State);
            Assert.Equal("ais2api · 生成中 · gw.example.com · 主账号", generating.Tooltip);
            Assert.Equal("https://gw.example.com", generating.BaseUrl);

            TrayStatusSnapshot logBacklog = GatewayNotificationFormatter.FormatTrayStatus(
                GatewayLinkState.Connected,
                new StatusDto { Ready = true, Active = true, LoggingHealthy = false },
                passwordChangeRequired: false,
                httpBaseUrl: "http://127.0.0.1:18451",
                activeAccountLabel: "主账号");
            Assert.Equal(TrayVisualState.NotReady, logBacklog.State);

            TrayStatusSnapshot passwordLocked = GatewayNotificationFormatter.FormatTrayStatus(
                GatewayLinkState.Connected,
                new StatusDto { Ready = true, Active = false, LoggingHealthy = true },
                passwordChangeRequired: true,
                httpBaseUrl: "http://127.0.0.1:18451",
                activeAccountLabel: "主账号");
            Assert.Equal(TrayVisualState.NotReady, passwordLocked.State);
            Assert.DoesNotContain("主账号", passwordLocked.Tooltip, StringComparison.Ordinal);

            TrayStatusSnapshot reconnecting = GatewayNotificationFormatter.FormatTrayStatus(
                GatewayLinkState.Reconnecting,
                status: null,
                passwordChangeRequired: false,
                httpBaseUrl: "https://gw.example.com",
                activeAccountLabel: "主账号");
            Assert.Equal(TrayVisualState.NotReady, reconnecting.State);
            Assert.DoesNotContain("主账号", reconnecting.Tooltip, StringComparison.Ordinal);

            TrayStatusSnapshot stopped = GatewayNotificationFormatter.FormatTrayStatus(
                GatewayLinkState.NotConnected,
                status: null,
                passwordChangeRequired: false,
                httpBaseUrl: null,
                activeAccountLabel: "主账号");
            Assert.Equal(TrayVisualState.Stopped, stopped.State);
            Assert.Equal("ais2api · 未连接", stopped.Tooltip);
            Assert.Null(stopped.BaseUrl);

            TrayStatusSnapshot unreachable = GatewayNotificationFormatter.FormatTrayStatus(
                GatewayLinkState.Unreachable,
                status: null,
                passwordChangeRequired: false,
                httpBaseUrl: "http://127.0.0.1:18451",
                activeAccountLabel: null);
            Assert.Equal(TrayVisualState.Stopped, unreachable.State);
        }

        using (Locale.Override(ClientLanguage.En))
        {
            TrayStatusSnapshot ready = GatewayNotificationFormatter.FormatTrayStatus(
                GatewayLinkState.Connected,
                new StatusDto { Ready = true, Active = false, LoggingHealthy = true },
                passwordChangeRequired: false,
                httpBaseUrl: "http://127.0.0.1:18451",
                activeAccountLabel: "Primary");
            Assert.Equal(TrayVisualState.Ready, ready.State);
            Assert.Equal("ais2api · Ready · 127.0.0.1:18451 · Primary", ready.Tooltip);
        }
    }

    [Theory]
    [InlineData(63)]
    [InlineData(127)]
    [InlineData(255)]
    public void TruncateUtf16_RespectsLimit_AndNeverSplitsSurrogatePairs(int maxChars)
    {
        // Place a 2-code-unit emoji right across the cut boundary (cut = maxChars - 1).
        string prefix = new('a', maxChars - 2);
        string input = $"{prefix}🚀trailing";

        string truncated = GatewayNotificationFormatter.TruncateUtf16(input, maxChars);

        Assert.True(truncated.Length <= maxChars, $"Expected length <= {maxChars}, got {truncated.Length}");
        Assert.EndsWith("…", truncated, StringComparison.Ordinal);
        AssertNoUnpairedSurrogates(truncated);
    }

    [Fact]
    public void TruncateUtf16_HandlesEdgeCases_AndTrayTooltipNeverExceeds127Utf16Chars()
    {
        Assert.Equal(string.Empty, GatewayNotificationFormatter.TruncateUtf16(null, 10));
        Assert.Equal(string.Empty, GatewayNotificationFormatter.TruncateUtf16("abc", 0));
        Assert.Equal(string.Empty, GatewayNotificationFormatter.TruncateUtf16("🚀", 1));
        Assert.Equal("a", GatewayNotificationFormatter.TruncateUtf16("ab", 1));
        Assert.Equal("…", GatewayNotificationFormatter.TruncateUtf16("🚀a", 2));
        Assert.Equal("a…", GatewayNotificationFormatter.TruncateUtf16("a🚀b", 3));
        Assert.Equal("a🚀b", GatewayNotificationFormatter.TruncateUtf16("a🚀b", 4));

        string longEmojiAccount = string.Concat(Enumerable.Repeat("测试🚀账号", 40));
        TrayStatusSnapshot snapshot = GatewayNotificationFormatter.FormatTrayStatus(
            GatewayLinkState.Connected,
            new StatusDto { Ready = true, Active = true, LoggingHealthy = true },
            passwordChangeRequired: false,
            httpBaseUrl: "https://very-long-gateway-hostname.example.com:8443/prefix",
            activeAccountLabel: longEmojiAccount);

        Assert.True(snapshot.Tooltip.Length <= GatewayNotificationFormatter.MaxTrayTooltipLength);
        AssertNoUnpairedSurrogates(snapshot.Tooltip);
    }

    private static void AssertNoUnpairedSurrogates(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                Assert.True(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]), $"Unpaired high surrogate at index {i}.");
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(text[i]), $"Unpaired low surrogate at index {i}.");
            }
        }
    }
}
