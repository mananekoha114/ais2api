// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The logs page: log sources, the live tail, filters, trace focus, line details and export.</summary>
public static partial class Tr
{
    public static string LogsTitle => T("日志", "Logs");
    public static string StartTail => T("开始", "Start");
    public static string PauseTail => T("暂停", "Pause");
    public static string ClearBuffer => T("清空", "Clear");
    public static string ClearBufferTip => T("清空已收到的行；继续时只接收之后的新行。", "Clear the received lines; resuming only receives newer lines.");
    public static string ExportLogs => T("导出", "Export");
    public static string ExportRedactedLogs => T("脱敏导出", "Export redacted");
    public static string ExportRawLogs => T("原始导出", "Export raw");
    public static string ExportLogsTitle => T("导出日志", "Export logs");
    public static string ExportRedactedLogsTitle => T("导出脱敏日志", "Export redacted logs");
    public static string ViewLogs => T("查看日志", "View logs");

    // Source and filter
    public static string LogSourceHeader => T("日志源", "Log source");
    public static string LogSourceDescription => T("事件日志是网关的结构化事件，客户端事件保存在本机，其余是服务写出的原始日志文件。", "The event journal holds the gateway's structured events, client events live on this device, and the others are raw log files written by the service.");
    public static string JournalSourceLabel => T("事件日志", "Event journal");
    public static string JournalSourceDetail => T("结构化事件", "Structured events");
    public static string ClientEventsSourceLabel => T("客户端事件", "Client events");
    public static string ClientEventsSourceDetail => T("本机诊断与崩溃", "Local diagnostics & crashes");
    public static string CrashReportEvent => T("崩溃报告", "Crash report");
    public static string RefreshSources => T("刷新日志源", "Refresh log sources");
    public static string KeywordFilterPlaceholder => T("筛选日志", "Filter logs");
    public static string FollowLatest => T("自动滚动到最新", "Follow new lines");
    public static string Receiving => T("正在接收", "Receiving");
    public static string Paused => T("已暂停", "Paused");
    public static string LocalSourceState => T("本机日志", "Local log");
    public static string BufferLimitTip => T("最多保留最近 20,000 行。", "Keeps the latest 20,000 lines.");
    public static string NoLogsYet => T("还没有日志。点击“开始”接收网关日志。", "No logs yet. Select Start to receive the gateway's logs.");
    public static string NoClientEventsYet => T("本机还没有客户端事件或崩溃记录。", "No client events or crash reports recorded on this device yet.");
    public static string WaitingForLines => T("正在等待新的日志…", "Waiting for new lines…");
    public static string NoMatchingLines => T("没有符合筛选条件的行。", "No lines match the filter.");
    public static string LogTruncatedNotice => T("日志文件已轮转或截断，已自动从最新位置重新连接。", "The log file was rotated or truncated; automatically reconnected from the latest position.");

    // Multi-dimensional filters
    public static string LogLevelAll => T("全部", "All");

    public static string LogLevelWarnAndError(int count) =>
        count > 0
            ? T($"警告+错误 ({GatewayFormatters.FormatNumber(count)})", $"Warn & Error ({GatewayFormatters.FormatNumber(count)})")
            : T("警告+错误", "Warn & Error");

    public static string LogLevelErrorOnly(int count) =>
        count > 0
            ? T($"仅错误 ({GatewayFormatters.FormatNumber(count)})", $"Errors ({GatewayFormatters.FormatNumber(count)})")
            : T("仅错误", "Errors");

    public static string LogCategoryAll => T("全部分类", "All categories");
    public static string LogCategoryGeneration => T("生成链路", "Generation");
    public static string LogCategoryAccounts => T("账号与冷却", "Accounts");
    public static string LogCategoryBackend => T("后端与浏览器", "Backend");
    public static string LogCategorySystem => T("HTTP 与系统", "System");
    public static string HideRoutineHttp => T("隐藏常规 HTTP", "Hide routine HTTP");
    public static string HideRoutineHttpTip => T("隐藏状态码低于 400 的常规 http_request 事件。", "Hide routine http_request events with status below 400.");
    public static string LogWrapLines => T("自动换行", "Wrap lines");
    public static string LogWrapLinesTip => T("长日志行自动折行显示而非单行省略。", "Wrap long log lines instead of truncating with an ellipsis.");
    public static string DecreaseLogFontSize => T("减小日志字号", "Decrease log font size");
    public static string IncreaseLogFontSize => T("增大日志字号", "Increase log font size");

    // Trace focus
    public static string TraceRequest => T("追踪此请求", "Trace request");
    public static string FilterAccount => T("仅看此账号", "Filter account");
    public static string ClearFocus => T("清除聚焦", "Clear focus");
    public static string TraceFocusRequest(string id) => T($"当前聚焦请求：{id}", $"Focused on request: {id}");
    public static string TraceFocusAccount(string id) => T($"当前聚焦账号：{id}", $"Focused on account: {id}");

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

    // Timed in-memory debug logging
    public static string DebugLoggingTitle => T("限时调试日志", "Timed debug logging");
    public static string DebugLoggingInactiveBadge => T("未开启", "Inactive");
    public static string DebugLoggingRemaining(string countdown) => T($"调试中 · 剩余 {countdown}", $"Active · {countdown} left");
    public static string DebugLoggingEnable5Min => T("开启 5 分钟", "5 min");
    public static string DebugLoggingEnable10Min => T("开启 10 分钟", "10 min");
    public static string DebugLoggingEnable30Min => T("开启 30 分钟", "30 min");
    public static string DebugLoggingDisableNow => T("立即关闭", "Disable now");
    public static string DebugLoggingPrivacyNotice => T(
        "仅在网关内存中临时提升为 debug 级别与全量 HTTP 审计，到期或重启后自动恢复，不修改 config.json；脱敏规则保持生效，绝不记录请求体与 Cookie。",
        "Temporarily enables debug level and full HTTP audit in gateway memory only; reverts automatically on expiry or restart without editing config.json. Redaction stays active and request bodies/cookies are never logged.");
    public static string DebugLoggingNotConnected => T("连接网关后可临时开启限时调试日志。", "Connect to a gateway to control timed debug logging.");
    public static string DebugLoggingEffectiveSummary(
        string effectiveLevel,
        string configuredLevel,
        string effectiveAudit,
        string configuredAudit) =>
        T($"当前生效：level={effectiveLevel}（配置 {configuredLevel}）· http_audit={effectiveAudit}（配置 {configuredAudit}）",
          $"Effective: level={effectiveLevel} (configured {configuredLevel}) · http_audit={effectiveAudit} (configured {configuredAudit})");
    public static string DebugLoggingEnabledNotice(int minutes) =>
        T($"已临时开启调试日志（{minutes} 分钟）", $"Timed debug logging enabled ({minutes} min)");
    public static string DebugLoggingDisabledNotice =>
        T("已关闭限时调试日志", "Timed debug logging disabled");
    public static string DebugLoggingUncertainBadge =>
        T("状态待确认", "Status unconfirmed");
    public static string DebugLoggingTimeoutError =>
        T("请求超时，请稍后刷新以确认网关当前的调试日志状态。", "Request timed out. Refresh to check the gateway's current debug logging state.");
}
