// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The usage page: totals, aggregates, request history, pricing and quotas.</summary>
public static partial class Tr
{
    public static string UsageTitle => T("用量与账单", "Usage and billing");
    public static string UsageHeading => T("用量统计与纳美元账单", "Usage and billing in nano-dollars");
    public static string RefreshPricing => T("刷新价表", "Refresh prices");
    public static string RefreshQuotas => T("刷新额度", "Refresh quotas");
    public static string ExportCsvBom => T("导出 CSV (UTF-8 BOM)", "Export CSV (UTF-8 BOM)");
    public static string ResetStats => T("清空统计", "Clear statistics");
    public static string TotalRequests => T("请求总数", "Total requests");
    public static string TotalTokens => T("Tokens 总量", "Total tokens");
    public static string EstimatedCostUsd => T("估算金额（USD）", "Estimated cost (USD)");
    public static string PricingCoverageLabel => T("计价覆盖", "Pricing coverage");
    public static string GroupColumn => T("分组（模型 / 账号）", "Group (model / account)");
    public static string SuccessColumn => T("成功", "Succeeded");
    public static string CostColumn => T("金额", "Cost");
    public static string RequestHistory => T("请求明细历史", "Request history");
    public static string TimeColumn => T("时间", "Time");
    public static string EndpointColumn => T("接口", "Endpoint");
    public static string ModelColumn => T("模型", "Model");
    public static string StatusColumn => T("状态", "Status");
    public static string DetailsColumn => T("详情", "Details");
    public static string View => T("查看", "View");
    public static string LoadMoreHistory => T("加载更多历史记录", "Load more history");
    public static string SelectRequestHint => T("选择一条请求查看多轮执行与计费明细", "Select a request to see its runs and billing");
    public static string PricingRefreshed => T("已刷新参考价表", "Reference prices refreshed");
    public static string QuotasRefreshed => T("已刷新每日额度表", "Daily quotas refreshed");
    public static string ResetStatsTitle => T("重置统计", "Reset statistics");
    public static string ResetStatsMessage => T("确定要清空累计统计与后端事件计数吗？", "Clear the accumulated statistics and backend event counts?");
    public static string StatsCleared => T("统计数据已清空", "Statistics cleared");
    public static string ExportUsageCsv => T("导出用量 CSV", "Export usage CSV");
    public static string CsvExported => T("已导出 CSV", "CSV exported");

    public static string SucceededAndFailed(long success, long failure) =>
        T($"{GatewayFormatters.FormatNumber(success)} 成功 / {GatewayFormatters.FormatNumber(failure)} 失败",
          $"{GatewayFormatters.FormatNumber(success)} succeeded / {GatewayFormatters.FormatNumber(failure)} failed");

    public static string CsvExportedDetail(int count) =>
        T($"共导出 {count} 行聚合记录。", $"Exported {Locale.Plural(count, "aggregate row")}.");
}
