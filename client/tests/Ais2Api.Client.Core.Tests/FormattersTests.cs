// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class FormattersTests
{
    [Fact]
    public void NumbersBytesDurationIndefinite_MatchArchivedEdgeCases()
    {
        const long forever = long.MaxValue;
        const long now = 1800000000L;

        Assert.Equal("—", GatewayFormatters.FormatNumber((long?)null));
        Assert.Equal("1,284", GatewayFormatters.FormatNumber(1284));
        Assert.Equal("-1,234,567", GatewayFormatters.FormatNumber(-1234567));

        Assert.Equal("9,999", GatewayFormatters.FormatCompact(9999));
        Assert.Equal("1万", GatewayFormatters.FormatCompact(10000));
        Assert.Equal("1.3万", GatewayFormatters.FormatCompact(12840));
        Assert.Equal("1亿", GatewayFormatters.FormatCompact(100000000));

        Assert.Equal("—", GatewayFormatters.FormatBytes((ulong?)null));
        Assert.Equal("512 B", GatewayFormatters.FormatBytes(512UL));
        Assert.Equal("1.00 KiB", GatewayFormatters.FormatBytes(1024UL));
        Assert.Equal("10.0 KiB", GatewayFormatters.FormatBytes(10240UL));

        Assert.Equal("—", GatewayFormatters.FormatDuration((long?)null));
        Assert.Equal("45 秒", GatewayFormatters.FormatDuration(45));
        Assert.Equal("2 分 5 秒", GatewayFormatters.FormatDuration(125));
        Assert.Equal("1 小时 2 分", GatewayFormatters.FormatDuration(3720));
        Assert.Equal("1 天 1 小时", GatewayFormatters.FormatDuration(90000));

        Assert.False(GatewayFormatters.IsIndefinite(253402300799L));
        Assert.True(GatewayFormatters.IsIndefinite(253402300800L));
        Assert.True(GatewayFormatters.IsIndefinite(forever));

        Assert.Equal("—", GatewayFormatters.FormatTimestamp(0));
        Assert.Equal("—", GatewayFormatters.FormatTimestamp(null));
        Assert.Equal("无限期", GatewayFormatters.FormatTimestamp(forever));
        Assert.Equal("无限期", GatewayFormatters.FormatTime(forever));
        Assert.Equal("无限期", GatewayFormatters.FormatRelative(forever, now));
        Assert.Equal("30 秒后", GatewayFormatters.FormatRelative(now + 30, now));
        Assert.Equal("2 分钟前", GatewayFormatters.FormatRelative(now - 120, now));

        Assert.Equal("0%", GatewayFormatters.FormatPercent(0.0));
        Assert.Equal("100%", GatewayFormatters.FormatPercent(1.0));
        Assert.Equal("50.0%", GatewayFormatters.FormatPercent(0.5));
        Assert.Equal("gemini-2.5-pro", GatewayFormatters.ModelId("models/gemini-2.5-pro"));
    }

    [Fact]
    public void AccountsStateAnd6HourFailover_MatchArchivedEdgeCases()
    {
        const long forever = long.MaxValue;
        const long now = 1800000000L;

        var perm = new AccountDto
        {
            Id = "a",
            Failures = [new CooldownDto { Model = "*", Until = forever, Count = 1 }],
        };
        AccountStateDisplay permState = GatewayFormatters.GetAccountState(perm, now);
        Assert.Equal(SemanticTone.Critical, permState.Tone);
        Assert.False(permState.Available);
        Assert.Equal("权限受限", permState.Text);

        var timed = new AccountDto
        {
            Id = "a",
            Failures = [new CooldownDto { Model = "*", Until = now + 3600, Count = 0 }],
        };
        AccountStateDisplay timedState = GatewayFormatters.GetAccountState(timed, now);
        Assert.Equal(SemanticTone.Caution, timedState.Tone);
        Assert.False(timedState.Available);
        Assert.Equal("冷却中", timedState.Text);

        var modelCool = new AccountDto
        {
            Id = "a",
            Failures = [new CooldownDto { Model = "gemini-pro", Until = now + 60, Count = 0 }],
        };
        AccountStateDisplay mcState = GatewayFormatters.GetAccountState(modelCool, now);
        Assert.True(mcState.Available);
        Assert.Equal("1 个模型冷却", mcState.Text);

        var expiredCool = new AccountDto
        {
            Id = "a",
            Failures = [new CooldownDto { Model = "*", Until = now - 1, Count = 2 }],
        };
        Assert.True(GatewayFormatters.GetAccountState(expiredCool, now).Available);

        var terms = new AccountDto
        {
            Id = "a",
            Failures = [new CooldownDto { Model = "*", Until = now + 3600, Count = 1, Kind = "terms_required" }],
        };
        AccountStateDisplay termsState = GatewayFormatters.GetAccountState(terms, now);
        Assert.Equal(SemanticTone.Critical, termsState.Tone);
        Assert.False(termsState.Available);
        Assert.Equal("需同意条款", termsState.Text);
        Assert.Equal("需同意条款", GatewayFormatters.CooldownReason("terms_required"));
        Assert.Equal("something_new", GatewayFormatters.CooldownReason("something_new"));

        var b1 = new AccountDto { Id = "a", Backend = "camoufox", EffectiveBackend = "camoufox" };
        Assert.Equal("Camoufox", GatewayFormatters.GetAccountBackendSummary(b1, now).Text);

        var b2 = new AccountDto { Id = "a", Backend = "auto", EffectiveBackend = "camoufox" };
        Assert.Equal("自动（Firefox）（Camoufox）", GatewayFormatters.GetAccountBackendSummary(b2, now).Text);

        var b3 = new AccountDto
        {
            Id = "a",
            Backend = "auto",
            EffectiveBackend = "spidermonkey",
            BackendSwitchedUntil = now + 3600,
        };
        AccountBackendSummary switched = GatewayFormatters.GetAccountBackendSummary(b3, now);
        Assert.Equal("自动（Firefox） → SpiderMonkey", switched.Text);
        Assert.Contains("已临时切换至 SpiderMonkey", switched.Title);

        var b4 = new AccountDto
        {
            Id = "a",
            Backend = "auto",
            EffectiveBackend = "camoufox",
            BackendSwitchedUntil = now - 1,
        };
        Assert.Equal("自动（Firefox）（Camoufox）", GatewayFormatters.GetAccountBackendSummary(b4, now).Text);
    }

    [Fact]
    public void UsageDollarsCoverageAttemptsAndDstCalendarBounds_MatchArchivedEdgeCases()
    {
        Assert.Equal("未完整计价", GatewayFormatters.FormatDollars(null));
        Assert.Equal("$0", GatewayFormatters.FormatDollars(0));
        Assert.Equal("$0.000000001", GatewayFormatters.FormatDollars(1));
        Assert.Equal("$1.25", GatewayFormatters.FormatDollars(1250000000L));
        Assert.Equal("$1", GatewayFormatters.FormatDollars(1000000000L));
        Assert.Equal("缺价", GatewayFormatters.FormatRateDollars(null));
        Assert.Equal("$0.15 / 百万 Tokens", GatewayFormatters.FormatRateDollars(150000L));

        var total = new UsageTotalDto { Priced = 10, PartiallyPriced = 3, Unpriced = 7 };
        Assert.Equal("完整 10 次 · 部分 3 次 · 未知 4 次", GatewayFormatters.PricingCoverage(total));

        var est = new RequestEstimateDto
        {
            Status = "unpriced",
            Reason = "incomplete_attempts",
            KnownAmountNano = 500000000L,
            UnpricedAttempts = 2,
        };
        Assert.Equal("已知 $0.5", GatewayFormatters.EstimateDollars(est));
        Assert.Equal("部分计价 · 2 轮未完整计价", GatewayFormatters.EstimateCoverage(est));

        var est0 = est with { UnpricedAttempts = 0 };
        Assert.Equal("部分计价 · 部分轮次未完整计价", GatewayFormatters.EstimateCoverage(est0));

        List<RequestAttemptDto> modern =
        [
            new RequestAttemptDto { Kind = "initial", Error = "permission_denied" },
            new RequestAttemptDto { Kind = "retry", Error = "" },
            new RequestAttemptDto { Kind = "continuation", Error = "" },
        ];
        Assert.Equal("共 3 次执行 · 1 次失败重试 · 1 次自动续接", GatewayFormatters.AttemptsSummary(modern));
        Assert.Equal("第 3 次执行 · 自动续接", GatewayFormatters.AttemptLabel("continuation", 2));
        Assert.Equal("第 4 次执行 · 续接重试", GatewayFormatters.AttemptLabel("continuation_retry", 3));

        List<RequestAttemptDto> legacy =
        [
            new RequestAttemptDto { Kind = "", Error = "permission_denied" },
            new RequestAttemptDto { Kind = "", Error = "" },
        ];
        Assert.Equal("尝试 1", GatewayFormatters.AttemptLabel("", 0));
        Assert.Equal("共 2 次尝试 · 首次权限错误，随后再次执行", GatewayFormatters.AttemptsSummary(legacy));

        var rec = new RequestRecordDto { Status = "failed", Error = "content_filter" };
        Assert.Equal("失败 · 上游内容拦截", GatewayFormatters.RequestStatusLabel(rec));

        // DST transition calendar arithmetic (23h spring forward, 25h fall back) in US Eastern/Pacific.
        TimeZoneInfo pacific = PacificQuotaClock.PacificTimeZone;
        UsageBounds spring = GatewayFormatters.ComputeUsageBounds(UsageRange.Today, new DateOnly(2026, 3, 8), pacific);
        UsageBounds fall = GatewayFormatters.ComputeUsageBounds(UsageRange.Today, new DateOnly(2026, 11, 1), pacific);
        Assert.Equal(23L * 3600L * 1000L, spring.ToMs!.Value - spring.FromMs!.Value);
        Assert.Equal(25L * 3600L * 1000L, fall.ToMs!.Value - fall.FromMs!.Value);

        UsageBounds before = GatewayFormatters.ComputeUsageBounds(UsageRange.Today, new DateOnly(2026, 10, 29), pacific);
        UsageBounds after = GatewayFormatters.ComputeUsageBounds(UsageRange.Today, new DateOnly(2026, 10, 30), pacific);
        Assert.Equal(before.ToMs, after.FromMs);
        UsageBounds yest = GatewayFormatters.ComputeUsageBounds(UsageRange.Yesterday, new DateOnly(2026, 10, 30), pacific);
        Assert.Equal(before.FromMs, yest.FromMs);
        Assert.Equal(before.ToMs, yest.ToMs);

        UsageBounds custom = GatewayFormatters.ComputeUsageBounds(UsageRange.Custom, null, pacific, "2026-10-29", "2026-10-29");
        Assert.Equal(before.FromMs, custom.FromMs);
        Assert.Equal(before.ToMs, custom.ToMs);

        UsageBounds all = GatewayFormatters.ComputeUsageBounds(UsageRange.All);
        Assert.Null(all.FromMs);
        Assert.Null(all.ToMs);

        Assert.Throws<ArgumentException>(() =>
            GatewayFormatters.ComputeUsageBounds(UsageRange.Custom, null, pacific, "2026-02-30", "2026-03-01"));
        Assert.Throws<ArgumentException>(() =>
            GatewayFormatters.ComputeUsageBounds(UsageRange.Custom, null, pacific, "2026-03-02", "2026-03-01"));
    }

    [Fact]
    public void ErrorsBrowserLogsSettingsTiersAndQuotas_MatchArchivedEdgeCases()
    {
        Assert.Equal("管理密钥无效。", GatewayFormatters.DescribeError(401, "admin_authentication", "bad"));
        Assert.Equal("当前仍在使用默认管理密码，请先修改密码。", GatewayFormatters.DescribeError(403, "admin_password_change_required", ""));
        Assert.Contains("关闭网页", GatewayFormatters.DescribeError(403, "admin_http_disabled", ""));
        Assert.Contains("远程连接关闭网页管理端口", GatewayFormatters.DescribeError(409, "remote_admin_lockout", ""));
        Assert.Equal("无法连接", GatewayFormatters.DescribeError(0, "network", "无法连接"));
        Assert.Equal("请求已取消", GatewayFormatters.DescribeError(499, "cancelled", ""));
        Assert.Equal("网关错误（HTTP 502 · custom_reason）", GatewayFormatters.DescribeError(502, "custom_reason", "网关错误"));
        Assert.Equal("HTTP 500", GatewayFormatters.DescribeError(500, "", ""));

        Assert.Equal("引导：捕获请求模板", GatewayFormatters.BrowserPhase("bootstrap_capture"));
        Assert.Equal(SemanticTone.Success, GatewayFormatters.BrowserStatus("gateway_ready").Tone);
        Assert.Equal(SemanticTone.Critical, GatewayFormatters.BrowserStatus("something_missing").Tone);
        Assert.Equal("本机转发代理", GatewayFormatters.ProxyModeLabel("relay"));
        Assert.Equal("写回失败（沿用已保存的 Cookie）", GatewayFormatters.CookieRefreshLabel("failed"));
        Assert.Equal("已完成实时发现", GatewayFormatters.ModelDiscoveryLabel("live_rpc"));

        Assert.Equal("服务开始监听", GatewayFormatters.EventLabel("listening"));
        Assert.Equal("仍在使用已弃用的浏览器后端", GatewayFormatters.EventLabel("backend_deprecated"));
        Assert.Equal("上游模型拥塞，已免除误冷却", GatewayFormatters.EventLabel("upstream_congestion"));
        Assert.Equal("上游退避重试", GatewayFormatters.EventLabel("upstream_retry"));
        Assert.Equal("冷却探针放行", GatewayFormatters.EventLabel("cooldown_probe"));
        Assert.Equal("上游容量不足", GatewayFormatters.CooldownReason("upstream_capacity"));
        Assert.Equal("上游容量不足", GatewayFormatters.DescribeError(503, "upstream_capacity", ""));

        var jAccFail = ParseDict("""{"event":"account_failure","status":500}""");
        Assert.Equal(SemanticTone.Caution, GatewayFormatters.JournalTone(jAccFail));
        Assert.Equal(SemanticTone.Caution, GatewayFormatters.JournalTone(ParseDict("""{"event":"upstream_congestion"}""")));
        Assert.Equal(SemanticTone.Caution, GatewayFormatters.JournalTone(ParseDict("""{"event":"upstream_retry"}""")));
        Assert.Equal(SemanticTone.Caution, GatewayFormatters.JournalTone(ParseDict("""{"event":"cooldown_probe"}""")));

        var jErr = ParseDict("""{"timestamp":1800000000,"event":"browser_failure","id":"req-1","code":"code7","empty":"","nil":null,"status":502}""");
        Assert.Equal(SemanticTone.Critical, GatewayFormatters.JournalTone(jErr));
        Assert.Equal("code7 · HTTP 502", GatewayFormatters.SummarizeJournal(jErr));
        var jUnknown = ParseDict("""{"timestamp":1800000000,"event":"custom_future_event","id":"req-1","level":"info","code":"x","empty":"","nil":null,"status":202}""");
        Assert.Equal("code=x  status=202", GatewayFormatters.SummarizeJournal(jUnknown));

        Assert.Equal("Error: failed", GatewayFormatters.StripAnsi("\x1b[31mError\x1b[0m: failed"));
        Assert.Equal(SemanticTone.Critical, GatewayFormatters.RawTone("2026-11-16 [ERROR] request failed"));
        Assert.Equal(SemanticTone.Caution, GatewayFormatters.RawTone("2026-11-16 [Warning] retry soon"));
        Assert.Equal(SemanticTone.Neutral, GatewayFormatters.RawTone("2026-11-16 errors_count=0"));

        var settings = ParseDict("""{"temperature":0.7,"maxOutputTokens":4096,"responseMimeType":"application/json","thinkingConfig":{"includeThoughts":true,"thinkingLevel":"XHIGH"}}""");
        List<SettingDisplayItem> formattedSettings = GatewayFormatters.FormatGenerationSettings(settings);
        Assert.Equal(5, formattedSettings.Count);
        Assert.Contains(formattedSettings, item => item.Key == "maxOutputTokens" && item.Label == "最大输出 Tokens" && item.Value == "4,096");
        Assert.Contains(formattedSettings, item => item.Key == "thinkingConfig.thinkingLevel" && item.Label == "思考等级" && item.Value == "超高");

        Assert.Equal("Anthropic Messages", GatewayFormatters.EndpointLabel("messages"));
        Assert.Equal("响应格式错误", GatewayFormatters.FinishLabel("MALFORMED_RESPONSE"));
        Assert.Equal("响应格式错误", GatewayFormatters.FinishLabel("18"));
        Assert.Equal("上游内容拦截", GatewayFormatters.FinishLabel("19"));
        Assert.Equal("提示词被上游拦截", GatewayFormatters.FinishLabel("PROMPT_FEEDBACK"));

        var tierAcc = new AccountDto { Id = "test-tier" };
        Assert.False(GatewayFormatters.GetTierBadge(tierAcc).Known);
        Assert.Equal("等级未知", GatewayFormatters.GetTierBadge(tierAcc).Text);

        var plusAcc = tierAcc with
        {
            BenefitTier = "plus",
            DailyUsage =
            [
                new DailyUsageDto { Model = "gemini-pro", Requests = 50, Tokens = 15000000, RequestLimit = 50, TokenLimit = 15000000, Exhausted = true },
                new DailyUsageDto { Model = "gemini-3.1-flash-lite", Requests = 5, Tokens = 9500, Exhausted = false },
            ],
        };
        TierBadgeDisplay badge = GatewayFormatters.GetTierBadge(plusAcc);
        Assert.True(badge.Known);
        Assert.Equal("Plus", badge.Text);
        Assert.Contains("额度与 Free 相同", badge.Title);
        Assert.Single(GatewayFormatters.ExhaustedModels(plusAcc));

        Assert.Equal("9,500", GatewayFormatters.FormatTokensWan(9500));
        Assert.Equal("1.3 万", GatewayFormatters.FormatTokensWan(12500));
        Assert.Equal("1,500 万", GatewayFormatters.FormatTokensWan(15000000));
        Assert.Equal("12 / 50", GatewayFormatters.QuotaRequestsCell(12, 50));
        Assert.Equal("12", GatewayFormatters.QuotaRequestsCell(12, null));
        Assert.Equal("25 万 / 1,500 万", GatewayFormatters.QuotaTokensCell(250000, 15000000));
        Assert.Equal(1795392000L, GatewayFormatters.ParseIso8601Unix("2026-11-23T00:00:00Z"));
        Assert.Equal("正在读取额度数据…", GatewayFormatters.QuotaSourceText(null));

        var qs = new QuotaStatusDto
        {
            Source = new QuotaSourceDto
            {
                PublishedAt = "2026-11-23T00:00:00Z",
                Models = 12,
                Embedded = true,
            },
        };
        Assert.Contains("12 个模型 · 内置快照 · 尚未联网检查", GatewayFormatters.QuotaSourceText(qs));
        Assert.Equal("网络超时", GatewayFormatters.QuotaProblem(qs, "网络超时"));
        var qsErr = qs with { Source = qs.Source with { Error = "quota_http_404" } };
        Assert.Equal("quota_http_404", GatewayFormatters.QuotaProblem(qsErr));

        TokenUsageTotals totals = GatewayFormatters.ComputeUsageTotals(new Dictionary<string, long>
        {
            ["promptTokenCount"] = 100,
            ["candidatesTokenCount"] = 50,
            ["thoughtsTokenCount"] = 20,
            ["toolUsePromptTokenCount"] = 10,
        });
        Assert.Equal(100L, totals.Prompt);
        Assert.Equal(50L, totals.Output);
        Assert.Equal(20L, totals.Thoughts);
        Assert.Equal(160L, totals.Total);
    }

    [Theory]
    [InlineData(GatewayLinkState.NotConnected, SemanticTone.Neutral, "未连接")]
    [InlineData(GatewayLinkState.Connecting, SemanticTone.Neutral, "连接中")]
    [InlineData(GatewayLinkState.Reconnecting, SemanticTone.Caution, "正在重连")]
    [InlineData(GatewayLinkState.Unreachable, SemanticTone.Critical, "无法连接")]
    public void DescribeHealth_ReportsTheLinkBeforeAnyStatus(GatewayLinkState link, SemanticTone tone, string text)
    {
        // A stale status from an earlier connection must not mask the link state.
        var stale = new StatusDto { Ready = true, LoggingHealthy = true };
        Assert.Equal(new HealthDisplay(tone, text), GatewayFormatters.DescribeHealth(link, stale));
        Assert.Equal(new HealthDisplay(tone, text), GatewayFormatters.DescribeHealth(link, null));
    }

    [Fact]
    public void DescribeHealth_FollowsTheWebUiOrderWhenConnected()
    {
        const GatewayLinkState connected = GatewayLinkState.Connected;
        Assert.Equal(new HealthDisplay(SemanticTone.Neutral, "连接中"), GatewayFormatters.DescribeHealth(connected, null));
        Assert.Equal(
            new HealthDisplay(SemanticTone.Caution, "日志积压"),
            GatewayFormatters.DescribeHealth(connected, new StatusDto { Ready = true, Active = true, LoggingHealthy = false }));
        Assert.Equal(
            new HealthDisplay(SemanticTone.Success, "生成中"),
            GatewayFormatters.DescribeHealth(connected, new StatusDto { Ready = true, Active = true, LoggingHealthy = true }));
        Assert.Equal(
            new HealthDisplay(SemanticTone.Success, "就绪"),
            GatewayFormatters.DescribeHealth(connected, new StatusDto { Ready = true }));
        Assert.Equal(
            new HealthDisplay(SemanticTone.Caution, "未就绪"),
            GatewayFormatters.DescribeHealth(connected, new StatusDto { Ready = false, Running = true }));
        Assert.Equal(
            new HealthDisplay(SemanticTone.Caution, "未就绪"),
            GatewayFormatters.DescribeHealth(connected, new StatusDto()));

        // A session that must change the default password cannot read the status yet.
        Assert.Equal(
            new HealthDisplay(SemanticTone.Caution, "需修改密码"),
            GatewayFormatters.DescribeHealth(connected, null, passwordChangeRequired: true));
    }

    [Fact]
    public void TokensPerSecond_MatchesTheServerQueueFormula()
    {
        // Generation time starts at the first token when there is one.
        Assert.Equal(40.0, GatewayFormatters.TokensPerSecond(100, 3000, 500));
        Assert.Equal(50.0, GatewayFormatters.TokensPerSecond(100, 2000, null));
        Assert.Equal(100_000.0, GatewayFormatters.TokensPerSecond(100, 500, 500));
        Assert.Equal(0.0, GatewayFormatters.TokensPerSecond(0, 3000, 500));
        Assert.Equal(0.0, GatewayFormatters.TokensPerSecond(10, 0, null));
    }

    [Fact]
    public void DescribeReadinessIssues_NamesTheMissingPrerequisites()
    {
        Assert.Equal(
            ["尚未配置任何 API 密钥", "尚未导入账号"],
            GatewayFormatters.DescribeReadinessIssues(0, 0, 0, localSetupAvailable: false));
        Assert.Equal(
            ["没有可用账号（禁用、过期或冷却中）"],
            GatewayFormatters.DescribeReadinessIssues(2, 3, 0, localSetupAvailable: false));

        // Keys and accounts are fine, so the browser is what is missing.
        Assert.Equal(
            ["浏览器运行环境未就绪，可在下方“本机初始化”中准备"],
            GatewayFormatters.DescribeReadinessIssues(1, 1, 1, localSetupAvailable: true));
        Assert.Contains("ais2api doctor", Assert.Single(GatewayFormatters.DescribeReadinessIssues(null, null, 0, localSetupAvailable: false)));
    }

    [Fact]
    public void GetDailyQuotaSummary_UsesTheMostUsedLimit()
    {
        DailyQuotaSummary unused = GatewayFormatters.GetDailyQuotaSummary(new AccountDto { Id = "demo" });
        Assert.Equal((0.0, "今日未使用", false), (unused.Ratio, unused.Text, unused.HasLimits));

        DailyQuotaSummary partial = GatewayFormatters.GetDailyQuotaSummary(new AccountDto
        {
            Id = "demo",
            DailyUsage =
            [
                new DailyUsageDto { Model = "models/gemini-3.1-flash-lite", Requests = 10, RequestLimit = 40, Tokens = 600_000, TokenLimit = 1_000_000 },
                new DailyUsageDto { Model = "models/gemini-3.1-pro", Requests = 1 },
            ],
        });
        Assert.Equal(0.6, partial.Ratio, 6);
        Assert.Equal("60.0%", partial.Text);
        Assert.Equal(0, partial.ExhaustedCount);
        Assert.Equal(2, partial.Title.Split('\n').Length);
        Assert.StartsWith("gemini-3.1-flash-lite：次数 ", partial.Title);

        DailyQuotaSummary exhausted = GatewayFormatters.GetDailyQuotaSummary(new AccountDto
        {
            Id = "demo",
            DailyUsage = [new DailyUsageDto { Model = "models/gemini-3.1-pro", Requests = 50, RequestLimit = 50, Exhausted = true }],
        });
        Assert.Equal((1.0, "1 个模型用完", 1), (exhausted.Ratio, exhausted.Text, exhausted.ExhaustedCount));
        Assert.EndsWith("（已用完）", exhausted.Title);

        DailyQuotaSummary unknown = GatewayFormatters.GetDailyQuotaSummary(new AccountDto
        {
            Id = "demo",
            DailyUsage = [new DailyUsageDto { Model = "models/custom", Requests = 3 }],
        });
        Assert.Equal("无已知上限", unknown.Text);
    }

    [Fact]
    public void AccountInitial_TakesTheFirstTextElement()
    {
        Assert.Equal("D", GatewayFormatters.AccountInitial("demo account"));
        Assert.Equal("演", GatewayFormatters.AccountInitial("  演示账号"));
        Assert.Equal("?", GatewayFormatters.AccountInitial("   "));
        Assert.Equal("?", GatewayFormatters.AccountInitial(null));
    }

    [Fact]
    public void DescribeProbeImport_ExplainsTheLimitsOfTheCheck()
    {
        Assert.Equal(
            "仅验证了浏览器登录身份，生成能力需另行确认。",
            GatewayFormatters.DescribeProbeImport(new AccountProbeImportResponse { ImportedCount = 1 }));
        Assert.StartsWith(
            "已接近导入超时",
            GatewayFormatters.DescribeProbeImport(new AccountProbeImportResponse
            {
                Details = new AccountProbeImportDetailsDto { DeadlineReached = true, Truncated = true },
            }));
        Assert.Equal(
            "已达到单次探测上限，可能还有更多账号索引未检查。已丢弃 2 个来源的 localStorage，仅导入 Cookie。",
            GatewayFormatters.DescribeProbeImport(new AccountProbeImportResponse
            {
                Details = new AccountProbeImportDetailsDto { Truncated = true, DiscardedOrigins = 2 },
            }));
    }

    [Fact]
    public void English_FormatsTimeCountsHealthAndQuota()
    {
        using IDisposable english = Locale.Override(ClientLanguage.En);
        const long now = 1800000000L;

        Assert.Equal("in 30 seconds", GatewayFormatters.FormatRelative(now + 30, now));
        Assert.Equal("1 minute ago", GatewayFormatters.FormatRelative(now - 60, now));
        Assert.Equal("in 2 hours", GatewayFormatters.FormatRelative(now + 7200, now));
        Assert.Equal("Indefinite", GatewayFormatters.FormatRelative(long.MaxValue, now));
        Assert.Equal("45s", GatewayFormatters.FormatDuration(45));
        Assert.Equal("1d 1h", GatewayFormatters.FormatDuration(90000));

        // Compact numbers group by thousands in English and roll over to the next unit.
        Assert.Equal("9,999", GatewayFormatters.FormatCompact(9999));
        Assert.Equal("10K", GatewayFormatters.FormatCompact(10000));
        Assert.Equal("44.2M", GatewayFormatters.FormatCompact(44_200_000));
        Assert.Equal("1M", GatewayFormatters.FormatCompact(999_960));
        Assert.Equal("1.5B", GatewayFormatters.FormatCompact(1_500_000_000));
        Assert.Equal("180K / 1M", GatewayFormatters.QuotaTokensCell(180_000, 1_000_000));

        Assert.Equal(new HealthDisplay(SemanticTone.Neutral, "Not connected"), GatewayFormatters.DescribeHealth(GatewayLinkState.NotConnected, null));
        Assert.Equal(
            new HealthDisplay(SemanticTone.Success, "Generating"),
            GatewayFormatters.DescribeHealth(GatewayLinkState.Connected, new StatusDto { Ready = true, Active = true, LoggingHealthy = true }));
        Assert.Equal(["No API keys configured yet", "No accounts imported yet"], GatewayFormatters.DescribeReadinessIssues(0, 0, 0, true));

        var account = new AccountDto
        {
            Id = "demo-01",
            Failures = [new CooldownDto { Model = "models/gemini-3.1-pro", Until = now + 600, Count = 1, Kind = "rate_limit" }],
            DailyUsage =
            [
                new DailyUsageDto { Model = "models/gemini-3.1-pro", Requests = 50, RequestLimit = 50, Exhausted = true },
                new DailyUsageDto { Model = "models/gemini-3.1-flash-lite", Requests = 3, Tokens = 180_000, RequestLimit = 1000, TokenLimit = 1_000_000 },
            ],
        };
        Assert.Equal("1 model cooling down", GatewayFormatters.GetAccountState(account, now).Text);
        Assert.Equal("Rate limited", GatewayFormatters.CooldownReason("rate_limit"));
        Assert.Equal("Upstream capacity exhausted", GatewayFormatters.CooldownReason("upstream_capacity"));
        Assert.Equal("Upstream capacity exhausted", GatewayFormatters.DescribeError(503, "upstream_capacity", ""));
        Assert.Equal("Upstream model congestion; skipped cooldown", GatewayFormatters.EventLabel("upstream_congestion"));
        Assert.Equal("Upstream backoff retry", GatewayFormatters.EventLabel("upstream_retry"));
        Assert.Equal("Cooldown probe admitted", GatewayFormatters.EventLabel("cooldown_probe"));
        Assert.Equal("Unknown plan", GatewayFormatters.GetTierBadge(account).Text);
        DailyQuotaSummary quota = GatewayFormatters.GetDailyQuotaSummary(account);
        Assert.Equal("1 model used up", quota.Text);
        Assert.Equal(
            "gemini-3.1-pro: requests 50 / 50 · tokens 0 (used up)\ngemini-3.1-flash-lite: requests 3 / 1,000 · tokens 180K / 1M",
            quota.Title);
        string resetAt = GatewayFormatters.FormatTimestamp(now + 3600, TimeZoneInfo.Utc);
        Assert.Equal($"Resets {resetAt} (in 1 hour)", GatewayFormatters.QuotaResetText(now + 3600, now, TimeZoneInfo.Utc));
        Assert.Equal("3 runs · 1 retry · 1 auto continuation", GatewayFormatters.AttemptsSummary(
        [
            new RequestAttemptDto { Kind = "initial" },
            new RequestAttemptDto { Kind = "retry" },
            new RequestAttemptDto { Kind = "continuation" },
        ]));
        Assert.Equal(
            "The probe limit for one run was reached; more account indexes may be unchecked. Discarded localStorage from 2 origins; only the cookies were imported.",
            GatewayFormatters.DescribeProbeImport(new AccountProbeImportResponse
            {
                Details = new AccountProbeImportDetailsDto { Truncated = true, DiscardedOrigins = 2 },
            }));
    }

    [Fact]
    public void JournalLevelToneDisplayLabelAndSummaries_HandleNewAndLegacyRecords()
    {
        // Explicit level takes precedence over event heuristics.
        Assert.Equal(SemanticTone.Critical, GatewayFormatters.JournalTone(ParseDict("""{"event":"listening","level":"error"}""")));
        Assert.Equal(SemanticTone.Caution, GatewayFormatters.JournalTone(ParseDict("""{"event":"listening","level":"warn"}""")));
        Assert.Equal(SemanticTone.Neutral, GatewayFormatters.JournalTone(ParseDict("""{"event":"browser_failure","level":"info"}""")));
        Assert.Equal(SemanticTone.Neutral, GatewayFormatters.JournalTone(ParseDict("""{"event":"browser_failure","level":"debug"}""")));
        Assert.Equal("debug", GatewayFormatters.JournalLevel(ParseDict("""{"event":"spidermonkey_vm","level":"debug"}""")));

        // Legacy generation records without explicit level infer tone & display label from error.
        var genOk = ParseDict("""{"event":"generation","model":"models/gemini-3.1-flash-lite","backend":"spidermonkey","ttft_ms":340,"elapsed_ms":1800,"input_tokens":120,"output_tokens":450,"finish_reason":"STOP"}""");
        var genFailed = ParseDict("""{"event":"generation","model":"gemini-3.1-pro","backend":"camoufox","error":"upstream_timeout","http_status":504,"upstream_status":504,"phase":"read","network_detail":"read_timeout","elapsed_ms":30200}""");
        var genCancelled = ParseDict("""{"event":"generation","model":"gemini-3.1-flash-lite","error":"cancelled","elapsed_ms":520}""");

        Assert.Equal(SemanticTone.Neutral, GatewayFormatters.JournalTone(genOk));
        Assert.Equal(SemanticTone.Critical, GatewayFormatters.JournalTone(genFailed));
        Assert.Equal(SemanticTone.Caution, GatewayFormatters.JournalTone(genCancelled));

        Assert.Equal("生成完成", GatewayFormatters.EventDisplayLabel(genOk));
        Assert.Equal("生成失败", GatewayFormatters.EventDisplayLabel(genFailed));
        Assert.Equal("生成已取消", GatewayFormatters.EventDisplayLabel(genCancelled));

        string okSummary = GatewayFormatters.SummarizeJournal(genOk);
        Assert.Contains("gemini-3.1-flash-lite", okSummary);
        Assert.Contains("SpiderMonkey", okSummary);
        Assert.Contains("TTFT 340ms", okSummary);
        Assert.Contains("1.8s", okSummary);
        Assert.Contains("120→450 tokens", okSummary);

        string failSummary = GatewayFormatters.SummarizeJournal(genFailed);
        Assert.Contains("HTTP 504", failSummary);
        Assert.Contains("read_timeout", failSummary);

        var attemptFailed = ParseDict("""{"event":"generation_attempt_failed","level":"warn","model":"gemini-3.1-pro","backend":"spidermonkey","code":"permission_denied","status":403,"rpc_code":7,"action":"cool_and_switch","elapsed_ms":850}""");
        Assert.Equal("生成尝试失败", GatewayFormatters.EventDisplayLabel(attemptFailed));
        string attemptSummary = GatewayFormatters.SummarizeJournal(attemptFailed);
        Assert.Contains("HTTP 403", attemptSummary);
        Assert.Contains("RPC 7", attemptSummary);
        Assert.Contains("冷却并切换账号", attemptSummary);

        // Gateway's exact field names: generation_ms+normalize_ms, string probed, from_backend/to_backend, reverted_accounts.
        var genSplitLatency = ParseDict("""{"event":"generation","model":"gemini-3.1-flash-lite","backend":"spidermonkey","generation_ms":1450,"normalize_ms":50,"input_tokens":10,"output_tokens":20}""");
        Assert.Contains("1.5s", GatewayFormatters.SummarizeJournal(genSplitLatency));
        var probedAttempt = ParseDict("""{"event":"generation_attempt","model":"gemini-3.1-pro","backend":"spidermonkey","attempt":1,"probed":"rate_limit_model"}""");
        Assert.Contains("探针", GatewayFormatters.SummarizeJournal(probedAttempt));
        var backendSwitched = ParseDict("""{"event":"backend_switch","from_backend":"spidermonkey","to_backend":"camoufox","reason":"permission_denied","duration_seconds":21600}""");
        Assert.Contains("SpiderMonkey → Camoufox", GatewayFormatters.SummarizeJournal(backendSwitched));
        var congestion = ParseDict("""{"event":"upstream_congestion","model":"gemini-3.1-pro","status":503,"reverted_accounts":3,"window_seconds":30}""");
        string congestionSummary = GatewayFormatters.SummarizeJournal(congestion);
        Assert.Contains("3 个账号受影响", congestionSummary);
        Assert.Contains("窗口", congestionSummary);

        // Categories.
        Assert.Equal(LogEventCategory.Generation, GatewayFormatters.JournalCategory("generation_attempt_failed"));
        Assert.Equal(LogEventCategory.Accounts, GatewayFormatters.JournalCategory("tier_skip"));
        Assert.Equal(LogEventCategory.Backend, GatewayFormatters.JournalCategory("spidermonkey_vm_refresh_timeout"));
        Assert.Equal(LogEventCategory.Backend, GatewayFormatters.JournalCategory("camoufox_properties_dropped"));
        Assert.Equal(LogEventCategory.System, GatewayFormatters.JournalCategory("journal_rotated"));

        // Routine HTTP classification keeps admin write audits visible while filtering routine reads & /v1 200s.
        Assert.True(GatewayFormatters.IsRoutineHttpRequest(ParseDict("""{"event":"http_request","method":"GET","route":"/v1/models","status":200}""")));
        Assert.True(GatewayFormatters.IsRoutineHttpRequest(ParseDict("""{"event":"http_request","method":"POST","category":"api","route":"/v1/chat/completions","status":200}""")));
        Assert.True(GatewayFormatters.IsRoutineHttpRequest(ParseDict("""{"event":"http_request","method":"POST","route":"/v1/messages","status":200}""")));
        Assert.True(GatewayFormatters.IsRoutineHttpRequest(ParseDict("""{"event":"http_request","status":200}""")));
        Assert.False(GatewayFormatters.IsRoutineHttpRequest(ParseDict("""{"event":"http_request","method":"POST","category":"admin","route":"/api/admin/v1/accounts","status":200}""")));
        Assert.False(GatewayFormatters.IsRoutineHttpRequest(ParseDict("""{"event":"http_request","method":"PATCH","route":"/api/admin/v1/config","status":200}""")));
        Assert.False(GatewayFormatters.IsRoutineHttpRequest(ParseDict("""{"event":"http_request","method":"DELETE","route":"/api/admin/v1/keys/{id}","status":200}""")));
        Assert.False(GatewayFormatters.IsRoutineHttpRequest(ParseDict("""{"event":"http_request","method":"GET","route":"/v1/models","status":500}""")));
        Assert.False(GatewayFormatters.IsRoutineHttpRequest(ParseDict("""{"event":"http_request","method":"GET","route":"/v1/models","status":200,"error":"timeout"}""")));

        // Bilingual English verification for new labels & summaries.
        using (Locale.Override(ClientLanguage.En))
        {
            Assert.Equal("Generation finished", GatewayFormatters.EventDisplayLabel(genOk));
            Assert.Equal("Generation failed", GatewayFormatters.EventDisplayLabel(genFailed));
            Assert.Equal("Generation cancelled", GatewayFormatters.EventDisplayLabel(genCancelled));
            Assert.Equal("Generation attempt failed", GatewayFormatters.EventLabel("generation_attempt_failed"));
            Assert.Equal("Stream generation terminal", GatewayFormatters.EventLabel("generation_stream_terminal"));
            Assert.Equal("SpiderMonkey VM refresh timed out", GatewayFormatters.EventLabel("spidermonkey_vm_refresh_timeout"));
            Assert.Equal("Camoufox properties dropped", GatewayFormatters.EventLabel("camoufox_properties_dropped"));
            Assert.Equal("Event journal rotated", GatewayFormatters.EventLabel("journal_rotated"));
            Assert.Contains("action: cool down and switch account", GatewayFormatters.SummarizeJournal(attemptFailed));
            Assert.Contains("probe (Model quota)", GatewayFormatters.SummarizeJournal(probedAttempt));
        }
    }

    [Fact]
    public void LogRedactionExporter_DeterministicallyAnonymizesIdsAndScrubsSecrets()
    {
        var redactor = new DiagnosticsRedactor(userName: "aliceuser", machineName: "workstation-9", homeDirectory: @"C:\Users\aliceuser");
        string[] jsonLines =
        [
            """{"timestamp":1764583200,"event":"generation_attempt","request_id":"req-abc-1","account_id":"acc_11223344","email":"alice@example.com","path":"C:\\Users\\aliceuser\\ais2api\\config.json"}""",
            """{"timestamp":1764583201,"event":"generation_attempt","request_id":"req-abc-1","account_id":"acc_55667788","cookie":"SAPISID=secret123"}""",
            """{"timestamp":1764583202,"event":"generation","request_id":"req-xyz-2","account_id":"acc_11223344","error":"failed for acc_55667788 at https://user:pass@proxy.private.net:8080/a?token=abc"}""",
        ];

        string redactedJsonl = LogRedactionExporter.RedactToString(jsonLines, isJsonLines: true, redactor);
        string[] outLines = redactedJsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, outLines.Length);

        // Deterministic mapping across lines.
        Assert.Contains("\"request_id\":\"r1\"", outLines[0]);
        Assert.Contains("\"account_id\":\"account-1\"", outLines[0]);
        Assert.Contains("\"email\":\"<email>\"", outLines[0]);
        Assert.DoesNotContain("aliceuser", outLines[0]);
        Assert.DoesNotContain("alice@example.com", outLines[0]);

        Assert.Contains("\"request_id\":\"r1\"", outLines[1]);
        Assert.Contains("\"account_id\":\"account-2\"", outLines[1]);
        Assert.Contains("\"cookie\":\"<redacted>\"", outLines[1]);
        Assert.DoesNotContain("secret123", outLines[1]);

        Assert.Contains("\"request_id\":\"r2\"", outLines[2]);
        Assert.Contains("\"account_id\":\"account-1\"", outLines[2]);
        Assert.Contains("account-2", outLines[2]);
        Assert.DoesNotContain("acc_11223344", redactedJsonl);
        Assert.DoesNotContain("acc_55667788", redactedJsonl);
        Assert.DoesNotContain("proxy.private.net", redactedJsonl);
        Assert.DoesNotContain("pass@", redactedJsonl);

        // Raw log scrubbing with deterministic account mapping.
        string[] rawLines =
        [
            "2026-12-08 INFO acc_abcdef12 signed in as bob@example.org from /home/bob/data",
            "2026-12-08 WARN acc_abcdef12 SAPISID=xyz999 Bearer sk-secretkey1234567890",
        ];
        string redactedRaw = LogRedactionExporter.RedactToString(rawLines, isJsonLines: false, redactor);
        Assert.Contains("account-1", redactedRaw);
        Assert.DoesNotContain("acc_abcdef12", redactedRaw);
        Assert.DoesNotContain("bob@example.org", redactedRaw);
        Assert.DoesNotContain("/home/bob", redactedRaw);
        Assert.DoesNotContain("xyz999", redactedRaw);
        Assert.DoesNotContain("sk-secretkey1234567890", redactedRaw);
    }

    [Fact]
    public void ProxyErrorsAndStatusFormatters_WorkInChineseAndEnglish()
    {
        string[] expectedCodes =
        [
            "cookie_account_unsupported",
            "account_unsupported",
            "cookie_region_blocked",
            "region_blocked",
            "proxy_pool_exhausted",
            "proxy_check_in_progress",
            "invalid_proxy_id",
            "proxy_not_found",
        ];

        foreach (string code in expectedCodes)
        {
            string? zh = GatewayFormatters.ErrorReasonDescription(code);
            Assert.False(string.IsNullOrWhiteSpace(zh), $"Missing zh description for {code}");

            using (Locale.Override(ClientLanguage.En))
            {
                string? en = GatewayFormatters.ErrorReasonDescription(code);
                Assert.False(string.IsNullOrWhiteSpace(en), $"Missing en description for {code}");
                Assert.NotEqual(zh, en);
            }
        }

        Assert.Equal((SemanticTone.Success, "健康"), (GatewayFormatters.ProxyStatus("healthy").Tone, GatewayFormatters.ProxyStatus("healthy").Text));
        Assert.Equal((SemanticTone.Caution, "降级"), (GatewayFormatters.ProxyStatus("degraded").Tone, GatewayFormatters.ProxyStatus("degraded").Text));
        Assert.Equal((SemanticTone.Critical, "异常"), (GatewayFormatters.ProxyStatus("unhealthy").Tone, GatewayFormatters.ProxyStatus("unhealthy").Text));
        Assert.Equal((SemanticTone.Critical, "节点缺失"), (GatewayFormatters.ProxyStatus("missing").Tone, GatewayFormatters.ProxyStatus("missing").Text));
        Assert.Equal((SemanticTone.Neutral, "直连"), (GatewayFormatters.ProxyStatus("direct").Tone, GatewayFormatters.ProxyStatus("direct").Text));
        Assert.Equal((SemanticTone.Neutral, "全局代理"), (GatewayFormatters.ProxyStatus("global").Tone, GatewayFormatters.ProxyStatus("global").Text));
        Assert.Equal("85 ms", GatewayFormatters.FormatProxyLatency(85));
        Assert.Equal("1.25 s", GatewayFormatters.FormatProxyLatency(1250));
        Assert.Equal("—", GatewayFormatters.FormatProxyLatency(0));

        // Legacy account without proxy fields hides proxy badge cleanly.
        AccountProxyDisplay legacy = GatewayFormatters.FormatAccountProxy(new AccountDto { Id = "legacy" });
        Assert.False(legacy.HasProxyInfo);

        var nodes = new Dictionary<string, ProxyNodeStatusDto>(StringComparer.Ordinal)
        {
            ["us-west"] = new ProxyNodeStatusDto { Id = "us-west", Name = "US West", LastLatencyMs = 72 },
            ["eu-central"] = new ProxyNodeStatusDto { Id = "eu-central", Name = "EU Central" },
        };

        AccountProxyDisplay failover = GatewayFormatters.FormatAccountProxy(
            new AccountDto
            {
                Id = "acc-1",
                ProxyId = "eu-central",
                ProxyPinned = false,
                EffectiveProxyId = "us-west",
                ProxyStatus = "healthy",
            },
            nodes);
        Assert.True(failover.HasProxyInfo);
        Assert.Equal(SemanticTone.Success, failover.Tone);
        Assert.Contains("US West", failover.Label);
        Assert.Contains("72 ms", failover.Detail);

        using (Locale.Override(ClientLanguage.En))
        {
            Assert.Equal("Healthy", GatewayFormatters.ProxyStatus("healthy").Text);
            Assert.Equal("Sticky failover", GatewayFormatters.ProxyFailoverPolicyShortLabel("sticky_failover"));
            AccountProxyDisplay enFailover = GatewayFormatters.FormatAccountProxy(
                new AccountDto
                {
                    Id = "acc-1",
                    ProxyId = "eu-central",
                    ProxyPinned = false,
                    EffectiveProxyId = "us-west",
                    ProxyStatus = "healthy",
                },
                nodes);
            Assert.Equal("US West (failover)", enFailover.Label);
            Assert.Contains("Auto sticky", enFailover.Detail);
        }

        // Disabled proxy pool with preserved binding must NOT be labeled as failover.
        AccountProxyDisplay poolDisabledGlobal = GatewayFormatters.FormatAccountProxy(
            new AccountDto
            {
                Id = "acc-2",
                ProxyId = "us-west",
                ProxyPinned = true,
                EffectiveProxyId = "global",
                ProxyStatus = "global",
            },
            nodes);
        Assert.True(poolDisabledGlobal.HasProxyInfo);
        Assert.Equal(SemanticTone.Neutral, poolDisabledGlobal.Tone);
        Assert.DoesNotContain("容灾", poolDisabledGlobal.Label);
        Assert.Contains("池未启用", poolDisabledGlobal.Label);
        Assert.Contains("US West", poolDisabledGlobal.Label);

        AccountProxyDisplay poolDisabledDirect = GatewayFormatters.FormatAccountProxy(
            new AccountDto
            {
                Id = "acc-3",
                ProxyId = "us-west",
                ProxyPinned = true,
                EffectiveProxyId = "direct",
                ProxyStatus = "direct",
            },
            nodes);
        Assert.DoesNotContain("容灾", poolDisabledDirect.Label);
        Assert.Contains("直连", poolDisabledDirect.Label);

        using (Locale.Override(ClientLanguage.En))
        {
            AccountProxyDisplay enPoolDisabled = GatewayFormatters.FormatAccountProxy(
                new AccountDto
                {
                    Id = "acc-2",
                    ProxyId = "us-west",
                    ProxyPinned = true,
                    EffectiveProxyId = "global",
                    ProxyStatus = "global",
                },
                nodes);
            Assert.DoesNotContain("failover", enPoolDisabled.Label, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Global proxy (pool disabled, bound: US West)", enPoolDisabled.Label);
            Assert.Contains("Proxy pool disabled", enPoolDisabled.Detail);
        }
    }

    [Fact]
    public void DebugLoggingChangedEvent_FormatsBilingualLabelAndSummaries()
    {
        var enabled = ParseDict("""{"event":"debug_logging_changed","level":"info","active":true,"duration_seconds":600,"reason":"manual"}""");
        var expired = ParseDict("""{"event":"debug_logging_changed","level":"info","active":false,"reason":"expired"}""");

        Assert.Equal("调试日志状态变更", GatewayFormatters.EventDisplayLabel(enabled));
        Assert.Equal(LogEventCategory.System, GatewayFormatters.JournalCategory("debug_logging_changed"));
        string zhEnabled = GatewayFormatters.SummarizeJournal(enabled);
        Assert.Contains("已开启", zhEnabled);
        Assert.Contains("手动操作", zhEnabled);
        string zhExpired = GatewayFormatters.SummarizeJournal(expired);
        Assert.Contains("已关闭", zhExpired);
        Assert.Contains("到期自动关闭", zhExpired);

        using (Locale.Override(ClientLanguage.En))
        {
            Assert.Equal("Debug logging changed", GatewayFormatters.EventDisplayLabel(enabled));
            string enEnabled = GatewayFormatters.SummarizeJournal(enabled);
            Assert.Contains("Enabled", enEnabled);
            Assert.Contains("Manual", enEnabled);
            string enExpired = GatewayFormatters.SummarizeJournal(expired);
            Assert.Contains("Disabled", enExpired);
            Assert.Contains("Auto-expired", enExpired);
        }
    }

    private static Dictionary<string, JsonElement> ParseDict(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
        {
            result[prop.Name] = prop.Value.Clone();
        }

        return result;
    }
}
