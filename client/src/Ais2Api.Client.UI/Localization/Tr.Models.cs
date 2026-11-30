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
    public static string ModelsTitle => T("模型", "Models");
    public static string DiscoverModels => T("发现模型", "Discover models");
    public static string CatalogHeader => T("模型目录", "Model catalog");
    public static string SearchModels => T("搜索模型", "Search models");
    public static string SearchModelsPlaceholder => T("搜索模型 ID 或名称", "Search model ID or name");
    public static string ModelList => T("模型列表", "Model list");
    public static string ModelAliases => T("模型别名", "Model aliases");
    public static string NoModelsTitle => T("还没有模型", "No models yet");
    public static string NoModelsMessage => T("发现一次模型，网关会保存目录。", "Discover models once; the gateway saves the catalog.");
    public static string NoMatchingModels => T("没有匹配的模型", "No matching models");
    public static string DiscoveringTitle => T("正在发现模型", "Discovering models");
    public static string ModelIdCopied => T("已复制模型 ID", "Model ID copied");
    public static string DiscoveryDone => T("模型发现已完成，目录已刷新。", "Model discovery finished; the catalog was refreshed.");
    public static string DiscoveryFailedFallback => T("发现失败", "Discovery failed");

    public static string ModelsSection(int count) =>
        T($"模型（{GatewayFormatters.FormatNumber(count)}）", $"Models ({GatewayFormatters.FormatNumber(count)})");

    public static string ModelLimits(string input, string output) =>
        T($"输入上限 {input} · 输出上限 {output}", $"Input limit {input} · output limit {output}");

    public static string AliasesDescription(int count) =>
        T($"共 {GatewayFormatters.FormatNumber(count)} 个，在服务配置里修改", $"{Locale.Plural(count, "alias", "aliases")}, edited in Configuration");

    public static string CatalogSource(string? source, int count, string savedAt) =>
        T($"来源：{source} · 共 {GatewayFormatters.FormatNumber(count)} 个模型 · 更新于 {savedAt}",
          $"Source: {source} · {Locale.Plural(count, "model")} · updated {savedAt}");

    public static string DiscoveryStarted(string operationId) =>
        T($"任务 {operationId} 已开始，完成后自动刷新目录。",
          $"Operation {operationId} started; the catalog refreshes when it finishes.");

    public static string DiscoveryOperationStatus(string? status) =>
        T($"任务状态：{status}", $"Operation status: {status}");

    public static string DiscoveryFailed(string error) =>
        T($"模型发现失败：{error}", $"Model discovery failed: {error}");

    public static string DiscoveryProgress(string? status) =>
        T($"发现进度：{status}", $"Discovery progress: {status}");
}
