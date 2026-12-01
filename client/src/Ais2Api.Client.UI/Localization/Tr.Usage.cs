// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The usage page: range, totals, shares, request history, request details and the CSV export.</summary>
public static partial class Tr
{
    public static string UsageTitle => T("用量统计", "Usage");
    public static string RefreshPricing => T("刷新参考价", "Refresh prices");
    public static string RefreshQuotas => T("刷新额度表", "Refresh quotas");
    public static string ExportCsv => T("导出 CSV", "Export CSV");
    public static string ResetStats => T("清空统计", "Clear statistics");

    // Range
    public static string RangeHeader => T("时间范围", "Time range");
    public static string RangeDescription => T("汇总、占比和请求记录都按这个范围统计。", "Totals, shares and requests cover this range.");
    public static string CustomRangeHeader => T("自定义日期", "Custom dates");
    public static string CustomRangeDescription => T("按本地日期计算，包含结束当天。", "Local dates; the end date is included.");
    public static string StartDate => T("开始日期", "Start date");
    public static string EndDate => T("结束日期", "End date");
    public static string PickBothDates => T("请选择开始和结束日期。", "Pick a start and an end date.");
    public static string EndBeforeStart => T("结束日期不能早于开始日期。", "The end date can't be before the start date.");

    // Totals
    public static string RequestsKpi => T("请求", "Requests");
    public static string TokensKpi => T("Tokens", "Tokens");
    public static string AmountKpi => T("估算金额", "Estimated cost");
    public static string AmountCaption => T("按参考价估算，单位美元", "At reference prices, in US dollars");
    public static string CoverageKpi => T("完整计价", "Fully priced");

    // Shares
    public static string ShareSection => T("占比", "Share");
    public static string GroupByHeader => T("分组方式", "Group by");
    public static string GroupByDescription => T("按 Tokens 取前 5 项，其余合并为“其他”。", "Top 5 by tokens; the rest are grouped as Other.");
    public static string DimensionModel => T("模型", "Model");
    public static string DimensionAccount => T("账号", "Account");
    public static string DimensionAccountModel => T("账号 × 模型", "Account × model");
    public static string OtherGroup => T("其他", "Other");
    public static string NoUsageInRange => T("这个时间范围内没有用量。", "No usage in this range.");
    public static string RequestsColumn => T("请求", "Requests");
    public static string SuccessRateColumn => T("成功率", "Success rate");
    public static string TokensColumn => T("Tokens", "Tokens");
    public static string AmountColumn => T("金额", "Cost");

    // Trend
    public static string TrendSection => T("趋势", "Trend");
    public static string TrendMetricHeader => T("趋势指标", "Trend metric");
    public static string TrendRequests => T("请求", "Requests");
    public static string TrendTokens => T("Tokens", "Tokens");
    public static string TrendCost => T("已知费用", "Known cost");
    public static string TrendByHour => T("按小时", "By hour");
    public static string TrendByDay => T("按天", "By day");
    public static string TrendClipped => T("“全部”的趋势只显示最近 366 天。", "The trend for All shows the last 366 days.");
    public static string TrendBeforeDetail => T("趋势从明细可查起点开始，更早的请求不在图里。", "The trend starts where request details begin; earlier requests aren't shown.");
    public static string TrendTooLong => T("趋势最多显示 366 天，请缩小时间范围。", "The trend covers at most 366 days. Pick a shorter range.");
    public static string TrendUnavailable => T("这个网关版本不提供用量趋势。", "This gateway version doesn't provide usage trends.");

    // Requests
    public static string RequestsSection => T("请求记录", "Requests");
    public static string TimeColumn => T("时间", "Time");
    public static string ModelColumn => T("模型", "Model");
    public static string AccountColumn => T("账号", "Account");
    public static string StatusColumn => T("状态", "Status");
    public static string DurationColumn => T("耗时", "Duration");
    public static string NoRequestsInRange => T("这个时间范围内没有请求。", "No requests in this range.");
    public static string LoadMore => T("加载更多", "Load more");

    // Request details
    public static string RequestDetailsTitle => T("请求详情", "Request details");
    public static string RequestIdLabel => T("请求 ID", "Request ID");
    public static string EndpointLabel => T("接口", "Endpoint");
    public static string RequestedModelLabel => T("请求的模型", "Requested model");
    public static string AccountLabel => T("账号", "Account");
    public static string StartedAtLabel => T("开始时间", "Started");
    public static string DurationLabel => T("耗时", "Duration");
    public static string TokensLabel => T("Tokens", "Tokens");
    public static string PricingLabel => T("计价", "Pricing");
    public static string RunsSection => T("执行记录", "Runs");
    public static string SettingsSection => T("生成参数", "Generation settings");
    public static string NoSettingsRecorded => T("没有记录生成参数。", "No generation settings were recorded.");
    public static string CopyRequestId => T("复制请求 ID", "Copy request ID");
    public static string RequestIdCopied => T("已复制请求 ID", "Request ID copied");

    // Notifications and dialogs
    public static string PricingRefreshed => T("已刷新参考价", "Reference prices refreshed");
    public static string QuotasRefreshed => T("已刷新每日额度表", "Daily quotas refreshed");
    public static string ResetStatsTitle => T("清空统计", "Clear statistics");
    public static string ResetStatsMessage => T("确定要清空累计统计与后端事件计数吗？", "Clear the accumulated statistics and backend event counts?");
    public static string StatsCleared => T("统计数据已清空", "Statistics cleared");
    public static string ExportUsageCsv => T("导出用量 CSV", "Export usage CSV");
    public static string CsvExported => T("已导出 CSV", "CSV exported");

    public static string SucceededAndFailed(long success, long failure) =>
        T($"{GatewayFormatters.FormatNumber(success)} 成功 / {GatewayFormatters.FormatNumber(failure)} 失败",
          $"{GatewayFormatters.FormatNumber(success)} succeeded / {GatewayFormatters.FormatNumber(failure)} failed");

    public static string TokensInOut(string input, string output) =>
        T($"输入 {input} · 输出 {output}", $"{input} in · {output} out");

    public static string QuotaTableCaption(string text) => T($"每日额度表：{text}", $"Daily quota table: {text}");

    /// <summary>Separator between the items of an inline list.</summary>
    public static string ListSeparator => T("，", ", ");

    public static string ShareSummary(string parts) => T($"Tokens 占比：{parts}", $"Token share: {parts}");

    public static string TokensValue(string tokens) => T($"{tokens} Tokens", $"{tokens} tokens");

    /// <summary>The caption under the trend metric: the grouping and the time zone.</summary>
    public static string TrendCaption(bool byHour, string timeZone) => $"{(byHour ? TrendByHour : TrendByDay)} · {timeZone}";

    public static string TrendRequestsValue(long count) =>
        T($"{GatewayFormatters.FormatNumber(count)} 次请求", Locale.Plural(count, "request"));

    public static string TrendSummary(string metric, int slots, string total, string peak, string period) =>
        T($"{metric}趋势：{slots} 个时段，合计 {total}，最高 {peak}（{period}）",
          $"{metric} trend: {Locale.Plural(slots, "period")}, {total} in total, peak {peak} ({period})");

    public static string RequestCount(long count) =>
        T($"{GatewayFormatters.FormatNumber(count)} 次", Locale.Plural(count, "request"));

    public static string AttemptDescription(string account, string finish, string tokens) =>
        T($"{account} · {finish} · {tokens} Tokens", $"{account} · {finish} · {tokens} tokens");

    public static string CsvExportedDetail(int count) =>
        T($"共导出 {count} 行聚合记录。", $"Exported {Locale.Plural(count, "aggregate row")}.");
}
