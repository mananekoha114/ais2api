// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The logs page: log sources, the live tail, the filter, line details and the export.</summary>
public static partial class Tr
{
    public static string LogsTitle => T("日志", "Logs");
    public static string StartTail => T("开始", "Start");
    public static string PauseTail => T("暂停", "Pause");
    public static string ClearBuffer => T("清空", "Clear");
    public static string ClearBufferTip => T("清空已收到的行；继续时只接收之后的新行。", "Clear the received lines; resuming only receives newer lines.");
    public static string ExportLogs => T("导出", "Export");
    public static string ExportLogsTitle => T("导出日志", "Export logs");

    // Source and filter
    public static string LogSourceHeader => T("日志源", "Log source");
    public static string LogSourceDescription => T("事件日志是网关的结构化事件，其余是服务写出的原始日志文件。", "The event journal holds the gateway's structured events; the others are raw log files written by the service.");
    public static string JournalSourceLabel => T("事件日志", "Event journal");
    public static string JournalSourceDetail => T("结构化事件", "Structured events");
    public static string RefreshSources => T("刷新日志源", "Refresh log sources");
    public static string KeywordFilterPlaceholder => T("筛选日志", "Filter logs");
    public static string FollowLatest => T("自动滚动到最新", "Follow new lines");
    public static string Receiving => T("正在接收", "Receiving");
    public static string Paused => T("已暂停", "Paused");
    public static string BufferLimitTip => T("最多保留最近 20,000 行。", "Keeps the latest 20,000 lines.");
    public static string NoLogsYet => T("还没有日志。点击“开始”接收网关日志。", "No logs yet. Select Start to receive the gateway's logs.");
    public static string WaitingForLines => T("正在等待新的日志…", "Waiting for new lines…");
    public static string NoMatchingLines => T("没有符合筛选条件的行。", "No lines match the filter.");

    // Line details
    public static string LogDetailsTitle => T("行详情", "Line details");
    public static string CopyLine => T("复制这一行", "Copy the line");
    public static string CloseDetails => T("关闭详情", "Close details");
    public static string RawLineEvent => T("原始日志", "Raw log");

    // Export
    public static string LogsExported => T("日志已导出", "Logs exported");

    public static string LogsExportedDetail(int count) =>
        T($"共导出 {count} 行。", $"Exported {Locale.Plural(count, "line")}.");

    public static string LogLineCount(int visible, int buffered) =>
        visible == buffered
            ? T($"{GatewayFormatters.FormatNumber(buffered)} 行", Locale.Plural(buffered, "line"))
            : T($"显示 {GatewayFormatters.FormatNumber(visible)} / {GatewayFormatters.FormatNumber(buffered)} 行",
                $"{GatewayFormatters.FormatNumber(visible)} of {Locale.Plural(buffered, "line")}");
}
