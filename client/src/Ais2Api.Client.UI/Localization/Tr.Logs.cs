// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The logs page: live tail, filters and export.</summary>
public static partial class Tr
{
    public static string LogsTitle => T("实时日志", "Live logs");
    public static string StartTail => T("开始实时跟踪 (logs.tail)", "Start live tail (logs.tail)");
    public static string StopTail => T("停止跟踪", "Stop tail");
    public static string ClearBuffer => T("清空缓冲", "Clear buffer");
    public static string ExportLogs => T("导出日志", "Export logs");
    public static string LogsHeading => T("实时日志流（ACP StreamChunk · 20,000 行环形缓冲）", "Live log stream (ACP StreamChunk · 20,000-line ring buffer)");
    public static string LogSourcePlaceholder => T("日志源 ID（如 journal）", "Log source ID (such as journal)");
    public static string KeywordFilterPlaceholder => T("关键词过滤（实时匹配）", "Filter by keyword (live)");
    public static string SelectedLineRaw => T("选中行原始 JSON / 文本展开", "Raw JSON or text of the selected line");
    public static string LogsExported => T("日志已导出", "Logs exported");

    public static string LogsExportedDetail(int count) =>
        T($"共导出 {count} 行。", $"Exported {Locale.Plural(count, "line")}.");

    public static string LogLineCount(int visible, int buffered) =>
        T($"{GatewayFormatters.FormatNumber(visible)} / {GatewayFormatters.FormatNumber(buffered)}（上限 20,000 行）",
          $"{GatewayFormatters.FormatNumber(visible)} / {GatewayFormatters.FormatNumber(buffered)} (up to 20,000 lines)");
}
