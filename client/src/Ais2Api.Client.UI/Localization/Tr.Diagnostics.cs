// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Localization;

/// <summary>The diagnostics page: runtime engines, browser adapter, event counters and local maintenance.</summary>
public static partial class Tr
{
    public static string DiagnosticsTitle => T("诊断", "Diagnostics");
    public static string ExportDiagnostics => T("导出诊断包", "Export diagnostics");
    public static string ExportDiagnosticsTip => T("把网关报告、客户端记录和日志片段打包成 zip，用于报告问题；未连接时也能导出。", "Packs the gateway report, client records and log excerpts into a zip for a bug report; works without a connection.");

    // Sections
    public static string RuntimeEnginesSection => T("运行时与引擎", "Runtime and engines");
    public static string BrowserSection => T("浏览器", "Browser");
    public static string BackendEventsSection => T("后端事件", "Backend events");
    public static string LocalRuntimeSection => T("本机运行时", "Local runtime");

    // Runtime engines
    public static string SpiderMonkeyDescription => T("不启动浏览器、在进程内运行页面脚本的后端（实验性）", "Runs the page scripts in process, without a browser (experimental)");
    public static string CamoufoxDescription => T("基于 Firefox 的浏览器后端", "The Firefox-based browser backend");
    public static string FpgenName => T("fpgen 模型", "fpgen model");
    public static string FpgenDescription => T("为每个账号生成 Firefox 身份", "Generates each account's Firefox identity");
    public static string NoRuntimeReported => T("网关没有报告运行时信息。", "The gateway did not report its runtime.");
    public static string EngineNotReported => T("未报告", "Not reported");
    public static string SpiderMonkeyNotBuilt => T("此版本未包含", "Not in this build");
    public static string SpiderMonkeyReady => T("内置就绪", "Built in, ready");
    public static string SpiderMonkeyNeedsFpgen => T("需准备 fpgen", "Needs fpgen");
    public static string RuntimeBundled => T("随包内置", "Bundled");
    public static string RuntimeSetupNeedsUpdate => T("需要更新（setup）", "Needs an update (setup)");
    public static string RuntimeSetupInstalled => T("由 setup 安装", "Installed by setup");
    public static string RuntimeCustomPath => T("自定义路径", "Custom path");
    public static string RuntimeCustomPathMissing => T("自定义路径（未找到）", "Custom path (not found)");
    public static string RuntimeUnpinned => T("当前平台没有锁定版本", "No pinned version for this platform");
    public static string RuntimeNotInstalledNeedsSetup => T("未安装（需 setup）", "Not installed (needs setup)");
    public static string RuntimeNotInstalled => T("未安装", "Not installed");
    public static string RuntimeEmbedded => T("内嵌", "Embedded");

    // Browser
    public static string BrowserAdapterHeader => T("适配器状态", "Adapter status");
    public static string BrowserProxyHeader => T("浏览器代理", "Browser proxy");
    public static string BrowserProxyDescription => T("浏览器访问 AI Studio 的方式（proxy、browser_proxy_relay）", "How the browser reaches AI Studio (proxy, browser_proxy_relay)");
    public static string ProxyPoolDiagnosticsHeader => T("多账号代理池", "Proxy pool");
    public static string ProxyPoolDiagnosticsDisabled => T("未启用", "Disabled");
    public static string ProxyPoolDiagnosticsNoEnabled => T("无已启用节点", "No enabled nodes");
    public static string ProxyPoolDiagnosticsNoHealthy => T("无可用节点", "No healthy nodes");
    public static string ProxyPoolDiagnosticsPending(int enabled) =>
        T($"待检测（{enabled} 个启用）", $"Pending check ({enabled} enabled)");
    public static string ProxyPoolDiagnosticsPartial(int healthy, int enabled) =>
        T($"{healthy}/{enabled} 健康（部分待检测或降级）", $"{healthy}/{enabled} healthy (some degraded or unchecked)");
    public static string ProxyPoolDiagnosticsHealthy(int healthy, int enabled) =>
        T($"{healthy}/{enabled} 节点健康", $"{healthy}/{enabled} healthy");
    public static string ProxyPoolDiagnosticsDegraded(int healthy, int enabled, int unhealthy) =>
        T($"{healthy}/{enabled} 健康 · {unhealthy} 异常", $"{healthy}/{enabled} healthy · {unhealthy} unhealthy");
    public static string ProxyPoolDiagnosticsDetail(string policy, int count, int enabledCount, int healthyCount, int unhealthyCount) =>
        T($"策略：{policy} · 共 {count} 个节点（启用 {enabledCount}，健康 {healthyCount}，异常 {unhealthyCount}）",
          $"Policy: {policy} · {count} total ({enabledCount} enabled, {healthyCount} healthy, {unhealthyCount} unhealthy)");
    public static string CookieRefreshHeader => T("Cookie 写回", "Cookie write-back");
    public static string CookieRefreshDescription => T("会话中被 Google 轮换的 Cookie 会写回账号，延长凭据有效期", "Cookies Google rotates during a session are saved back to the account, keeping it signed in longer");
    public static string ModelDiscoveryHeader => T("模型发现", "Model discovery");
    public static string ModelDiscoveryDescription => T("从 AI Studio 读取可用模型列表的结果", "Reading the available models from AI Studio");
    public static string RecycleBrowserHeader => T("回收浏览器", "Free browser memory");
    public static string RecycleBrowserDescription => T("关闭空闲的浏览器和适配器以释放内存（browser.recycle）。正在生成时，勾选“强制”才会回收。", "Closes idle browsers and adapters to free memory (browser.recycle). While generating, only Force frees them.");
    public static string ForceRecycle => T("强制", "Force");
    public static string RecycleBrowser => T("回收", "Free memory");

    // Backend events
    public static string EventsSinceHeader => T("统计起点", "Counting since");
    public static string EventsSinceDescription => T("下面的累计数从这时开始计算", "The totals below count from this time");
    public static string BackendColumn => T("后端", "Backend");
    public static string EventColumn => T("事件", "Event");
    public static string TotalColumn => T("累计", "Total");
    public static string Last7DaysColumn => T("近 7 天", "7 days");
    public static string TodayColumn => T("今日", "Today");
    public static string NoBackendEvents => T("还没有记录到后端事件。", "No backend events recorded yet.");

    // Local runtime
    public static string LocalDoctorHeader => T("环境检查", "Environment check");
    public static string LocalDoctorDescription => T("运行 ais2api doctor，检查本机网关的浏览器与运行环境", "Runs ais2api doctor to check the local gateway's browser and environment");
    public static string RunLocalDoctor => T("运行检查", "Run check");
    public static string NoDoctorResult => T("还没有运行过检查。", "No check has run yet.");
    public static string CamoufoxRuntimeHeader => T("Camoufox 运行时", "Camoufox runtime");
    public static string CamoufoxMaintenanceDescription => T("下载或更新锁定版本的 Camoufox，需要联网", "Downloads or updates the pinned Camoufox; needs internet access");
    public static string MaintainCamoufox => T("检查并更新", "Check and update");
    public static string VerifyBundledCamoufox => T("校验", "Verify");
    public static string BundledRuntimeNote => T("当前运行随客户端打包的锁定版 Camoufox 与内嵌 fpgen 模型，随客户端更新，无需联网下载。", "This client runs the pinned Camoufox and embedded fpgen model bundled with it. They update with the client, without downloads.");
    public static string MaintenanceLogHeader => T("维护日志", "Maintenance log");
    public static string MaintenanceLogDescription => T("最近一次 Camoufox 维护的输出", "Output of the last Camoufox maintenance");
    public static string MaintenanceRunning => T("正在维护…", "Running…");
    public static string NoMaintenanceLog => T("还没有维护记录。", "No maintenance has run yet.");

    // Messages
    public static string BrowserMemoryFreed => T("已回收浏览器内存", "Browser memory freed");
    public static string BrowserMemoryFreedDetail => T("空闲适配器与浏览器资源已安全释放。", "Idle adapters and browser resources were released safely.");
    public static string GatewayBusy => T("网关正在处理请求", "The gateway is handling requests");
    public static string GatewayBusyDetail => T("当前存在活跃生成请求，请等待完成或勾选强制回收。", "Generation is in progress. Wait for it to finish or choose Force.");
    public static string NothingToRecycle => T("无需回收", "Nothing to free");
    public static string NothingToRecycleDetail => T("当前没有运行中的浏览器适配器实例。", "No browser adapter is running.");
    public static string DoctorUnsupported => T("当前平台不支持本机 doctor 诊断。", "This platform doesn't support the local doctor.");
    public static string DoctorDone => T("本机环境检查完成", "Local environment check finished");
    public static string CamoufoxMaintenanceUnsupported => T("当前平台不支持本机 Camoufox 运行时维护。", "This platform doesn't support Camoufox runtime maintenance.");
    public static string CamoufoxMaintenanceDone => T("Camoufox 运行时维护完成", "Camoufox runtime maintenance finished");

    public static string BrowserPhaseLine(string phase) => T($"当前阶段：{phase}", $"Phase: {phase}");

    public static string ProxyRelayError(string error) => T($"转发代理最近的错误：{error}", $"Last relay proxy error: {error}");

    public static string EventLastAt(string timestamp) => T($"最近一次：{timestamp}", $"Last: {timestamp}");

    // Diagnostics bundle dialog
    public static string BundleIntro => T(
        "诊断包是一个 zip 文件，用于向开发者报告问题。网关报告只含白名单字段；客户端记录、日志片段和错误信息按规则脱敏。不含 Cookie、密钥、凭据库和配置文件。",
        "The bundle is a zip file for reporting a problem to the developer. The gateway report holds allowlisted fields only; client records, log excerpts and error messages are redacted by pattern. No cookies, keys, credential vault or configuration files.");
    public static string BundleCollecting => T("正在收集…", "Collecting…");
    public static string BundleGatewayReport => T("网关报告", "Gateway report");
    public static string BundleClientRecords => T("客户端记录", "Client records");
    public static string BundleLogExcerpts => T("日志片段", "Log excerpts");
    public static string BundleEnvironment => T("环境与设置", "Environment and settings");
    public static string BundleCollected => T("已收集", "Collected");
    public static string BundleViaConnection => T("已收集（当前连接）", "Collected (current connection)");
    public static string BundleViaLocalCli => T("已收集（本机网关，未连接）", "Collected (local gateway, not connected)");
    public static string BundleSkipNotConnected => T("未连接网关", "Not connected to a gateway");
    public static string BundleSkipRemoteNotConnected => T("远程网关未连接", "The remote gateway is not connected");
    public static string BundleSkipMissing => T("没有找到日志", "No log found");
    public static string BundleSkipEmpty => T("没有记录", "Nothing recorded");
    public static string BundleSkipTooLarge => T("太大，未放入", "Too large, left out");
    public static string BundleCollectFailed(string message) => T($"收集失败：{message}", $"Couldn't collect: {message}");
    public static string BundleRecordCounts(int events, int crashes) => T($"{events} 条事件，{crashes} 份崩溃报告", $"{events} events, {crashes} crash reports");
    public static string BundleLogCounts(int service, int browser) => T($"服务输出 {service} 行，浏览器日志 {browser} 行", $"{service} lines of service output, {browser} lines of browser log");
    public static string IncludeLogExcerpts => T("包含日志片段（按规则脱敏，发到公开场合前请自查）", "Include log excerpts (redacted by pattern; check them before posting publicly)");
    public static string ProblemDescription => T("问题描述（可选）", "Description (optional)");
    public static string ProblemDescriptionPlaceholder => T("发生了什么，怎样重现", "What happened, and how to make it happen again");
    public static string CopySummary => T("复制摘要", "Copy summary");
    public static string SaveBundle => T("保存…", "Save…");
    public static string DiagnosticsBundleSaved => T("诊断包已保存", "Diagnostics bundle saved");
    public static string SummaryCopied => T("摘要已复制", "Summary copied");

    // Settings: diagnostic records
    public static string ExportDiagnosticsDescription => T("打包网关报告、客户端记录和日志片段，用于向开发者报告问题", "Packs the gateway report, client records and log excerpts for a bug report");
    public static string ClearDiagnosticRecords => T("清除诊断记录", "Clear diagnostic records");
    public static string ClearDiagnosticRecordsDescription => T("删除客户端自己的事件记录和崩溃报告，在客户端状态目录的 diagnostics 下", "Deletes the client's own event records and crash reports, under diagnostics in the client state folder");
    public static string ClearDiagnosticRecordsMessage => T("删除客户端的事件记录和崩溃报告吗？网关的日志不受影响。", "Delete the client's event records and crash reports? The gateway's logs stay.");
    public static string DiagnosticRecordsCleared => T("诊断记录已清除", "Diagnostic records cleared");

    // Summary (copied text and summary.txt)
    public static string SummaryTitle(string time) => T($"ais2api 诊断摘要 · {time}", $"ais2api diagnostics summary · {time}");
    public static string SummaryClient(string details) => T($"客户端：{details}", $"Client: {details}");
    public static string SummaryGateway(string details) => T($"网关：{details}", $"Gateway: {details}");
    public static string SummaryGatewayMissing(string reason) => T($"网关：没有报告（{reason}）", $"Gateway: no report ({reason})");
    public static string SummaryServiceRunning => T("服务运行中", "service running");
    public static string SummaryServiceStopped => T("服务未运行", "service stopped");
    public static string SummaryBackend(string backend) => T($"后端 {backend}", $"backend {backend}");
    public static string SummaryConnection(string kind, string state) => T($"连接：{kind} · {state}", $"Connection: {kind} · {state}");
    public static string SummaryNoGateway => T("连接：没有选择网关", "Connection: no gateway selected");
    public static string SummaryAccounts(int total, int expired, int cooling) => T($"账号：{total} 个（过期 {expired}，冷却中 {cooling}）", $"Accounts: {total} ({expired} expired, {cooling} cooling down)");
    public static string SummaryGatewayFailures => T("最近网关故障：", "Recent gateway failures:");
    public static string SummaryClientErrors => T("最近客户端错误：", "Recent client errors:");
    public static string SummaryNone => T("- 无", "- none");
    public static string SummaryDescription(string text) => T($"问题描述：{text}", $"Description: {text}");
}
