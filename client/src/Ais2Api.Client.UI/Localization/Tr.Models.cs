// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The models page: catalog, aliases and live model discovery.</summary>
public static partial class Tr
{
    public static string ModelsTitle => T("模型目录", "Model catalog");
    public static string ModelsHeading => T("模型目录与别名", "Model catalog and aliases");
    public static string DiscoverModels => T("实时发现模型（零轮询）", "Discover models live (no polling)");
    public static string SearchModelsPlaceholder => T("搜索模型 ID 或名称", "Search model ID or name");
    public static string ModelIdColumn => T("模型 ID", "Model ID");
    public static string DisplayNameColumn => T("显示名", "Display name");
    public static string InputLimitColumn => T("输入上限", "Input limit");
    public static string ActionsColumn => T("操作", "Actions");
    public static string ModelAliases => T("模型别名映射（model_aliases）", "Model aliases (model_aliases)");
    public static string ModelIdCopied => T("已复制模型 ID", "Model ID copied");
    public static string DiscoveryDone => T("实时模型发现已完成，正在刷新目录…", "Model discovery finished. Refreshing the catalog…");
    public static string DiscoveryFailedFallback => T("发现失败", "Discovery failed");

    public static string CatalogSource(string? source, int count, string savedAt) =>
        T($"来源：{source} · 共 {GatewayFormatters.FormatNumber(count)} 个模型 · 更新于 {savedAt}",
          $"Source: {source} · {Locale.Plural(count, "model")} · updated {savedAt}");

    public static string DiscoveryStarted(string operationId) =>
        T($"实时发现已启动（任务 {operationId}，等待 ACP 事件推送…）",
          $"Live discovery started (operation {operationId}, waiting for ACP events…)");

    public static string DiscoveryOperationStatus(string? status) =>
        T($"任务状态：{status}", $"Operation status: {status}");

    public static string DiscoveryFailed(string error) =>
        T($"模型发现失败：{error}", $"Model discovery failed: {error}");

    public static string DiscoveryProgress(string? status) =>
        T($"发现进度：{status}", $"Discovery progress: {status}");
}
