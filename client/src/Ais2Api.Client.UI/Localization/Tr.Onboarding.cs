// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Localization;

/// <summary>First-run onboarding dialog: local vs remote setup, progress, and next steps.</summary>
public static partial class Tr
{
    public static string OnboardingTitle => T("欢迎使用 ais2api", "Welcome to ais2api");
    public static string OnboardingWelcomeHint => T(
        "选择如何连接网关：可直接在这台设备上启动内置本机网关，或连接到已部署的远程网关。",
        "Choose how to connect: start the built-in local gateway on this device, or connect to a remote gateway.");
    public static string OnboardingModeLocalRecommended => T("本机（推荐）", "Local (recommended)");
    public static string OnboardingLocalExplanation => T(
        "无需配置密码：客户端会自动启动这台设备上的网关（内置 SpiderMonkey 与 Camoufox 双引擎），并通过本机 IPC 安全连接。",
        "No password required: the client starts the gateway on this device (with the built-in SpiderMonkey and Camoufox engines) and connects over local IPC.");
    public static string OnboardingAutoStartLocal => T(
        "每次打开客户端时自动启动并连接本机网关",
        "Start and connect the local gateway automatically when the client opens");
    public static string StartAndConnect => T("开始并连接", "Start and connect");
    public static string Skip => T("跳过", "Skip");
    public static string OnboardingStartingLocal => T("正在初始化并启动本机网关…", "Initializing and starting the local gateway…");
    public static string OnboardingConnectingLocal => T("正在通过本机 IPC 连接…", "Connecting over local IPC…");
    public static string OnboardingConnectingRemote => T("正在连接远程网关…", "Connecting to the remote gateway…");
    public static string OnboardingReadyTitle => T("网关已就绪", "Gateway is ready");
    public static string OnboardingReadySummary(string gatewayName, string v1Url) =>
        T($"已连接到“{gatewayName}”，API 接入地址：{v1Url}", $"Connected to “{gatewayName}”. API endpoint: {v1Url}");
    public static string OnboardingNextSteps => T("下一步", "Next steps");
    public static string OnboardingImportAccounts => T("导入账号", "Import accounts");
    public static string OnboardingImportAccountsDescription => T(
        "导入 Google AI Studio 账号 Cookie 以启用模型代理",
        "Import Google AI Studio account cookies to enable model proxying");
    public static string OnboardingCreateKey => T("创建 API 密钥", "Create an API key");
    public static string OnboardingCreateKeyDescription => T(
        "生成供客户端、编辑器或脚本调用的 API 密钥",
        "Generate an API key for apps, editors, or scripts");
    public static string OnboardingCopyV1 => T("复制 /v1 接入地址", "Copy /v1 endpoint URL");
    public static string OnboardingV1Copied(string v1Url) =>
        T($"已复制：{v1Url}", $"Copied: {v1Url}");
}
