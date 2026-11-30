// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Localization;

/// <summary>The diagnostics page: browser adapter, event counters, runtime sources and maintenance.</summary>
public static partial class Tr
{
    public static string DiagnosticsTitle => T("诊断与维护", "Diagnostics and maintenance");
    public static string DiagnosticsHeading => T("诊断与浏览器维护", "Diagnostics and browser maintenance");
    public static string ExportRedactedDiagnostics => T("导出脱敏诊断包", "Export redacted diagnostics");
    public static string BrowserAdapterStatus => T("浏览器适配器状态", "Browser adapter status");
    public static string ForceRecycle => T("强制回收（force）", "Force (force)");
    public static string RecycleBrowser => T("一键安全回收浏览器内存（browser.recycle）", "Free browser memory safely (browser.recycle)");
    public static string BackendColumn => T("后端", "Backend");
    public static string EventColumn => T("事件", "Event");
    public static string TotalColumn => T("累计", "Total");
    public static string Last7DaysColumn => T("近 7 天", "Last 7 days");
    public static string TodayColumn => T("今日", "Today");
    public static string LocalRuntimeSection => T("本机运行时诊断与 Camoufox 维护", "Local runtime diagnostics and Camoufox maintenance");
    public static string RunLocalDoctor => T("运行本机 doctor", "Run local doctor");
    public static string MaintainCamoufox => T("维护 / 更新 Camoufox 运行时", "Maintain or update the Camoufox runtime");
    public static string VerifyBundledCamoufox => T("校验随包内置 Camoufox（免下载）", "Verify the bundled Camoufox (no download)");
    public static string BundledRuntimeNote => T("当前运行随客户端一并打包的锁定版 Camoufox 与内嵌 fpgen 模型，随客户端安装包统一更新，无需联网下载。", "This client runs the pinned Camoufox and embedded fpgen model bundled with it. They update with the client, without downloads.");
    public static string EventsSinceUnknown => T("统计起点：—", "Counting since: —");

    // Runtime sources
    public static string SpiderMonkeyNotBuilt => T("未编入", "Not built in");
    public static string SpiderMonkeyReady => T("内置就绪", "Built in, ready");
    public static string SpiderMonkeyNeedsFpgen => T("需准备 fpgen", "Needs fpgen");
    public static string RuntimeBundled => T("随包内置 (bundle)", "Bundled (bundle)");
    public static string RuntimeSetupNeedsUpdate => T("setup（需更新）", "setup (needs update)");
    public static string RuntimeSetupInstalled => T("setup 安装", "Installed by setup");
    public static string RuntimeCustomPath => T("自定义路径", "Custom path");
    public static string RuntimeCustomPathMissing => T("自定义路径（未找到）", "Custom path (not found)");
    public static string RuntimeUnpinned => T("当前平台未固定", "Not pinned on this platform");
    public static string RuntimeNotInstalledNeedsSetup => T("未安装（需 setup）", "Not installed (needs setup)");
    public static string RuntimeNotInstalled => T("未安装", "Not installed");
    public static string RuntimeEmbedded => T("二进制内嵌 (embedded)", "Embedded in the binary (embedded)");
    public static string RuntimeSetupNotInstalled => T("setup（未安装）", "setup (not installed)");

    // Messages
    public static string BrowserMemoryFreed => T("已回收浏览器内存", "Browser memory freed");
    public static string BrowserMemoryFreedDetail => T("空闲适配器与浏览器资源已安全释放。", "Idle adapters and browser resources were released safely.");
    public static string GatewayBusy => T("网关正在处理请求", "The gateway is handling requests");
    public static string GatewayBusyDetail => T("当前存在活跃生成请求，请等待完成或勾选强制回收。", "Generation is in progress. Wait for it to finish or choose Force.");
    public static string NothingToRecycle => T("无需回收", "Nothing to free");
    public static string NothingToRecycleDetail => T("当前没有运行中的浏览器适配器实例。", "No browser adapter is running.");
    public static string DiagnosticsExported => T("诊断包已导出", "Diagnostics exported");
    public static string DiagnosticsExportedDetail => T("已自动脱敏，不包含 Cookie 或敏感密钥。", "Redacted automatically: no cookies or secret keys.");
    public static string DoctorUnsupported => T("当前平台不支持本机 doctor 诊断。", "This platform doesn't support the local doctor.");
    public static string DoctorDone => T("本机环境检查完成", "Local environment check finished");
    public static string CamoufoxMaintenanceUnsupported => T("当前平台不支持本机 Camoufox 运行时维护。", "This platform doesn't support Camoufox runtime maintenance.");
    public static string CamoufoxMaintenanceDone => T("Camoufox 运行时维护完成", "Camoufox runtime maintenance finished");

    public static string ErrorSuffix(string error) => T($"（错误：{error}）", $" (error: {error})");

    public static string EventsSince(string timestamp) => T($"统计起点：{timestamp}", $"Counting since: {timestamp}");
}
