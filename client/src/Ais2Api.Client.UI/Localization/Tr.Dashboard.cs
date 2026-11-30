// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The overview page: service and account KPIs, the live request and queue, routing, quick actions and local setup.</summary>
public static partial class Tr
{
    public static string DashboardTitle => T("概览", "Overview");

    // Info bars and KPIs
    public static string LoadFailed => T("加载失败", "Couldn't load");
    public static string ServiceNotReady => T("服务尚未就绪", "The service isn't ready");
    public static string LogBacklog => T("日志写入积压", "Log backlog");
    public static string ServiceStatus => T("服务状态", "Service");
    public static string AvailableAccounts => T("可用账号", "Available accounts");
    public static string QueuedAndConnections => T("排队 · 连接", "Queue · HTTP");
    public static string QueuedAndConnectionsCaption => T("生成队列与活动 HTTP 连接", "Generation queue and active HTTP connections");
    public static string TotalRequestsKpi => T("累计请求", "Requests");
    public static string TotalTokensKpi => T("累计 Tokens", "Tokens");
    public static string TotalTokensCaption => T("上游返回的用量元数据", "Usage metadata from upstream");

    // Live request and queue
    public static string LiveRequest => T("实时请求", "Live request");
    public static string Generating => T("生成中", "Generating");
    public static string CancelRequest => T("取消请求", "Cancel request");
    public static string NoActiveRequest => T("没有进行中的请求，新请求会实时显示在这里。", "No request in progress. New requests show up here live.");
    public static string Elapsed => T("耗时", "Elapsed");
    public static string FirstToken => T("首字", "First token");
    public static string SpeedTps => T("速度（tok/s）", "Speed (tok/s)");
    public static string TokensGenerated => T("已生成 Tokens", "Tokens generated");
    public static string SpeedTrend => T("生成速度趋势", "Generation speed trend");
    public static string WaitingQueueOpen => T("等待队列（", "Queue (");
    public static string ParenClose => T("）", ")");
    public static string ClearQueue => T("清空队列", "Clear queue");
    public static string NoQueuedRequests => T("没有排队的请求。", "No queued requests.");
    public static string CancelThisRequest => T("取消此请求", "Cancel this request");
    public static string Streaming => T("流式", "Streaming");
    public static string NonStreaming => T("非流式", "Non-streaming");
    public static string WaitingForFirstToken => T("等待首字", "Waiting for the first token");

    // Routing and health
    public static string AccountRouting => T("账号调度", "Account routing");
    public static string ManageAccounts => T("管理账号", "Manage accounts");
    public static string PreferredAccount => T("首选账号", "Preferred account");
    public static string NextCandidate => T("下一个候选", "Next candidate");
    public static string GeneratingNow => T("正在生成", "Generating");
    public static string RoutingNote => T("首选账号与实际生成账号是不同概念；就绪仅表示本地前提满足，不代表 Google 生成已验证。", "The preferred account and the account that generates aren't the same thing. Ready only means the local prerequisites are met, not that Google generation was verified.");
    public static string AccountHealthTitle => T("账号健康", "Account health");
    public static string SuccessRateAllModels => T("成功率按全部模型合计", "Success rate across all models");
    public static string NoAccountsYet => T("尚未导入账号。", "No accounts imported yet.");
    public static string GoImport => T("去导入", "Import");
    public static string NotSet => T("未设置", "Not set");
    public static string NoAvailableAccount => T("无可用账号", "No available account");
    public static string NoGenerationInProgress => T("无进行中的生成", "No generation in progress");
    public static string NoAccountsImported => T("尚未导入账号", "No accounts imported yet");
    public static string AllAvailable => T("全部可用", "All available");
    public static string NoRequestsYet => T("暂无记录", "No requests yet");

    // Quick actions
    public static string QuickActions => T("快捷操作", "Quick actions");
    public static string ProbeAllAccounts => T("探测全部账号", "Probe all accounts");
    public static string ProbeAllAccountsHint => T("启动浏览器检查每个账号的登录状态", "Open a browser to check each account's sign-in");
    public static string SwitchToNextAccount => T("切换到下一个账号", "Switch to the next account");
    public static string SwitchToNextAccountHint => T("让下一个候选账号接手生成", "Let the next candidate take over generation");
    public static string RefreshModelList => T("刷新模型列表", "Refresh the model list");
    public static string ReloadConfigFile => T("重新加载配置文件", "Reload the config file");
    public static string ReloadConfigFileHint => T("重新读取配置，无需重启服务", "Read the configuration again without a restart");
    public static string ProbeAllStarted => T("已开始探测全部账号", "Probing all accounts");
    public static string ProbeAllStartedDetail => T("后端会逐个启动浏览器确认账号身份，可能需要数分钟，结果见“账号”页。", "The backend opens a browser for each account to confirm who it is. This can take a few minutes; see the Accounts page for results.");
    public static string SwitchedToNextAccount => T("已切换到下一个可用账号", "Switched to the next available account");
    public static string ModelRefreshStarted => T("已开始刷新模型列表", "Refreshing the model list");
    public static string ModelRefreshStartedDetail => T("完成后“模型”页会自动更新。", "The Models page updates when it's done.");
    public static string ConfigReloadedNow => T("配置已重新加载", "Configuration reloaded");
    public static string CancellationSent => T("已发送取消请求", "Cancellation sent");
    public static string WaitingQueueCleared => T("已清空等待队列", "Waiting queue cleared");

    // Service state
    public static string Ready => T("就绪", "Ready");
    public static string Stopped => T("已停止", "Stopped");
    public static string NotReady => T("未就绪", "Not ready");
    public static string Idle => T("空闲", "Idle");
    public static string CheckPrerequisites => T("检查前提", "Check prerequisites");

    // Local setup
    public static string LocalSetup => T("本机初始化", "Local setup");
    public static string FirefoxBackend => T("Firefox 后端", "Firefox backend");
    public static string PrepareRuntime => T("准备运行环境", "Prepare the runtime");
    public static string PrepareRuntimeHint => T("为本机网关下载或更新浏览器运行环境（ais2api setup）。“自动”按当前配置准备所需组件。", "Download or update the browser runtime for the local gateway (ais2api setup). Automatic prepares what the current configuration needs.");
    public static string Prepare => T("准备", "Prepare");
    public static string Output => T("输出", "Output");
    public static string LocalSetupUnsupported => T("当前平台不支持本机网关初始化。", "This platform can't set up a local gateway.");
    public static string LocalRuntimeReady => T("本机运行环境准备完成", "Local runtime ready");
    public static string SpiderMonkeyReadyPart => T("SpiderMonkey 内置就绪", "SpiderMonkey built in, ready");
    public static string SpiderMonkeyNeedsSetupPart => T("SpiderMonkey 待准备", "SpiderMonkey needs setup");
    public static string SpiderMonkeyNotBuiltPart => T("SpiderMonkey 未编入", "SpiderMonkey not built in");
    public static string CamoufoxBundledPart => T("Camoufox 随包内置", "Camoufox bundled");
    public static string CamoufoxNeedsUpdatePart => T("Camoufox 待更新", "Camoufox needs an update");
    public static string CamoufoxInstalledPart => T("Camoufox 已安装", "Camoufox installed");
    public static string CamoufoxCustomPathPart => T("Camoufox 自定义路径", "Camoufox custom path");
    public static string CamoufoxCustomPathMissingPart => T("Camoufox 自定义路径（未找到）", "Camoufox custom path (not found)");
    public static string CamoufoxUnpinnedPart => T("Camoufox 当前平台未固定", "Camoufox not pinned on this platform");
    public static string CamoufoxNeedsInstallPart => T("Camoufox 待安装", "Camoufox needs installing");
    public static string CamoufoxNotInstalledPart => T("Camoufox 未安装", "Camoufox not installed");
    public static string FpgenEmbeddedPart => T("fpgen 已内嵌", "fpgen embedded");
    public static string FpgenInstalledPart => T("fpgen 已安装", "fpgen installed");
    public static string FpgenNotInstalledPart => T("fpgen 未安装", "fpgen not installed");
    public static string ReadyOutOfTheBoxPrefix => T("开箱即用已就绪：", "Ready out of the box: ");
    public static string RuntimeReadyPrefix => T("运行环境已就绪：", "Runtime ready: ");
    public static string RuntimeSetupNeededPrefix => T("需要运行环境初始化：", "Runtime setup needed: ");
    public static string RuntimeReady => T("运行环境已就绪", "Runtime ready");
    public static string RuntimeSetupNeeded => T("需要运行环境初始化", "Runtime setup needed");

    // Backend choices
    public static string BackendAuto => T("自动", "Automatic");
    public static string BackendAutoHint => T("由 ais2api 选择 Firefox 后端（桌面与服务器默认 Camoufox，Termux 默认 SpiderMonkey）；就地重建会话后仍遇 403 时，若另一后端已就绪则临时切换 6 小时。", "ais2api picks the Firefox backend (Camoufox on desktops and servers, SpiderMonkey on Termux). If a 403 persists after rebuilding the session and the other backend is ready, it switches for 6 hours.");
    public static string BackendCamoufoxHint => T("固定使用 Camoufox 浏览器。", "Always use the Camoufox browser.");
    public static string BackendSpiderMonkey => T("SpiderMonkey（实验性）", "SpiderMonkey (experimental)");
    public static string BackendSpiderMonkeyHint => T("不启动浏览器，在本进程内运行 Google 的 WAA 程序，沿用 Camoufox 生成的 Firefox 身份。仅供测试账号使用。", "Runs Google's WAA program in this process without a browser, reusing the Firefox identity Camoufox generated. For test accounts only.");

    public static string RunningFor(string uptime) => T($"运行 {uptime}", $"Up {uptime}");

    public static string LoggingBacklog(long pending) =>
        T($"待写入 {GatewayFormatters.FormatNumber(pending)} 条，HTTP 接入会暂停直至积压消化。",
          $"{Locale.Plural(pending, "log entry", "log entries")} waiting to be written. HTTP access pauses until the backlog clears.");

    public static string DashboardFooter(string version, bool isDev, bool backlogged) =>
        Locale.IsEnglish
            ? $"ais2api {version}{(isDev ? " (dev)" : string.Empty)} · logs {(backlogged ? "backlogged" : "normal")} · status pushed live by the gateway"
            : $"ais2api {version}{(isDev ? "（开发版）" : string.Empty)} · 日志{(backlogged ? "积压" : "正常")} · 状态由网关实时推送";

    public static string UnavailableAccounts(int count) => T($"{count} 个不可用", $"{count} unavailable");

    public static string SuccessRateAndFailures(string rate, string failures) =>
        T($"成功率 {rate} · 失败 {failures}", $"{rate} success · {failures} failed");

    public static string ModelsCached(long count) =>
        T($"{GatewayFormatters.FormatNumber(count)} 个已缓存", $"{GatewayFormatters.FormatNumber(count)} cached");

    /// <summary>Readiness issues as one sentence.</summary>
    public static string Sentence(IEnumerable<string> parts) =>
        Locale.IsEnglish ? string.Join("; ", parts) + "." : string.Join("；", parts) + "。";

    public static string WaitedFor(string duration) => T($"已等待 {duration}", $"Waited {duration}");

    public static string AttemptNumber(int attempt) => T($"第 {attempt} 次尝试", $"Attempt {attempt}");

    public static string AttemptAndRound(int attempt, int round) =>
        T($"第 {attempt} 次尝试 · 第 {round} 轮", $"Attempt {attempt} · round {round}");

    public static string SecondsValue(string seconds) => T($"{seconds} 秒", $"{seconds} s");

    public static string RequestState(string requestId, string? state) =>
        T($"请求 {requestId} 状态：{state}", $"Request {requestId}: {state}");

    public static string QueuedRequestsCancelled(long count) =>
        T($"已取消 {count} 条排队请求。", $"Cancelled {Locale.Plural(count, "queued request")}.");
}
