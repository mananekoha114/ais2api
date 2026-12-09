// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>
/// The configuration page: commands, notices and every setting's header and description. The
/// descriptions follow docs/configuration.md and name the configuration key in parentheses.
/// </summary>
public static partial class Tr
{
    public static string ConfigTitle => T("服务配置", "Configuration");
    public static string Validate => T("校验", "Validate");
    public static string ReloadFromFile => T("从文件重新加载", "Reload from file");
    public static string SaveConfig => T("保存", "Save");
    public static string SaveAndHotRestart => T("保存并重启", "Save and restart");

    // Notices and the config file
    public static string ConfigIssuesTitle => T("有设置需要修正", "Some settings need fixing");
    public static string ConfigFileHeader => T("配置文件", "Config file");
    public static string OpenConfigFolder => T("打开目录", "Open folder");

    // Sections
    public static string ConfigSectionNetwork => T("网络", "Network");
    public static string ConfigSectionSecurity => T("安全与访问", "Security and access");
    public static string ConfigSectionBrowser => T("浏览器", "Browser");
    public static string ConfigSectionCompat => T("兼容与续写", "Compatibility and continuation");
    public static string ConfigSectionQueue => T("队列与超时", "Queue and timeouts");
    public static string ConfigSectionCooldown => T("账号冷却", "Account cooldown");
    public static string ConfigSectionTransfer => T("传输限制", "Transfer limits");
    public static string ConfigSectionCookies => T("Cookie 导入与存储", "Cookie import and storage");
    public static string ConfigSectionModels => T("模型与额度", "Models and quotas");

    // Units
    public static string UnitSeconds => T("秒", "seconds");
    public static string UnitDays => T("天", "days");
    public static string UnitBytes => T("字节", "bytes");
    public static string UnitTimes => T("次", "times");
    public static string UnitRequests => T("个请求", "requests");
    public static string UnitAccounts => T("个账号", "accounts");

    // Network
    public static string BindHeader => T("监听地址", "Listen address");
    public static string BindDescription => T("服务监听的地址（bind）。需要局域网访问时改为 0.0.0.0 或具体网卡地址。", "Address the service listens on (bind). Use 0.0.0.0 or a network adapter's address for access from the local network.");
    public static string PortHeader => T("端口", "Port");
    public static string PortDescription => T("服务监听的端口（port），1–65535。", "Port the service listens on (port), 1–65535.");
    public static string ProxyHeader => T("上游代理", "Upstream proxy");
    public static string ProxyDescription => T("浏览器和服务端下载共用的代理（proxy），http:// 或 socks5://；留空直连。", "Proxy for the browser and server downloads (proxy), http:// or socks5://. Leave empty to connect directly.");
    public static string ProxyRelayHeader => T("本机代理转发", "Local proxy relay");
    public static string ProxyRelayDescription => T("让浏览器经本机转发器使用带用户名和密码的 HTTP 或 SOCKS5 代理（browser_proxy_relay）。", "Lets the browser use an HTTP or SOCKS5 proxy with a user name and password through a local relay (browser_proxy_relay).");

    // Security and access
    public static string AdminHttpHeader => T("网页管理端口", "Web admin port");
    public static string AdminHttpDescription => T("开放 HTTP WebUI、/api/admin/v1 和远程 /api/acp/v1（admin_http_enabled）。关闭后只能在本机通过系统管道管理，立即生效。", "Serves the HTTP WebUI, /api/admin/v1 and remote /api/acp/v1 (admin_http_enabled). When off, the gateway can only be managed on its own device through the system pipe. Applies right away.");
    public static string ApiKeyHeader => T("配置文件 API 密钥", "Config file API key");
    public static string ApiKeyDescription => T("生成与模型接口的密钥（api_key），与管理密码相互独立。", "Key for the generation and model APIs (api_key), separate from the admin password.");
    public static string CookieImportKeyHeader => T("Cookie 导入密钥", "Cookie import key");
    public static string CookieImportKeyDescription => T("userscript 导入 Cookie 使用的独立密钥（cookie_import_key），不能用于生成接口。", "Separate key for importing cookies with the userscript (cookie_import_key); it can't call the generation APIs.");
    public static string KeepSecretPlaceholder => T("留空则保持不变", "Leave empty to keep it");
    public static string ClearSecretKey => T("清空密钥", "Clear key");
    public static string ClearApiKeyAutomationName => T("清空配置文件 API 密钥", "Clear config file API key");
    public static string ClearCookieImportKeyAutomationName => T("清空 Cookie 导入密钥", "Clear cookie import key");
    public static string AdminOriginsHeader => T("允许的网页来源", "Allowed web origins");
    public static string AdminOriginsDescription => T("允许跨域访问管理接口的完整来源（admin_origins），每行一个，例如 http://localhost:5173；为空时只允许同源。", "Full origins allowed to call the admin API across origins (admin_origins), one per line, such as http://localhost:5173. When empty, only the same origin is allowed.");
    public static string ChangePasswordHeader => T("修改管理密码", "Change admin password");
    public static string ChangePasswordDescription => T("管理接口、WebUI 和远程连接使用的密码。", "The password for the admin API, the WebUI and remote connections.");

    // Browser
    public static string HeadlessHeader => T("无界面模式", "Headless mode");
    public static string HeadlessDescription => T("浏览器在后台运行，不显示窗口（headless）。", "Runs the browser in the background without a window (headless).");
    public static string BrowserExecutableHeader => T("浏览器路径", "Browser path");
    public static string BrowserExecutableDescription => T("Camoufox 可执行文件的位置（browser_executable）；留空时使用随附或 setup 安装的浏览器。", "Where the Camoufox executable is (browser_executable). Leave empty to use the bundled browser or the one setup installed.");
    public static string AutoDetectPlaceholder => T("自动查找", "Find automatically");
    public static string DataDirHeader => T("数据目录", "Data folder");
    public static string DataDirDescription => T("数据库、日志、下载与浏览器临时资料所在的目录（data_dir）。", "Folder for the database, logs, downloads and temporary browser data (data_dir).");
    public static string BrowserIdleHeader => T("空闲后关闭浏览器", "Close the browser when idle");
    public static string BrowserIdleDescription => T("连续空闲这么多秒后关闭浏览器以释放内存，下次请求时重新启动（browser_idle_seconds）；0 表示不关闭，或 10–86400。", "Closes the browser after this many idle seconds to free memory; the next request starts it again (browser_idle_seconds). 0 keeps it open; otherwise 10–86400.");

    // Compatibility and continuation
    public static string IgnoreUnsupportedHeader => T("忽略不支持的参数", "Ignore unsupported parameters");
    public static string IgnoreUnsupportedDescription => T("舍弃已知不支持的可选参数后继续生成，而不是报错（ignore_unsupported_parameters）。", "Drops known unsupported optional parameters and goes on instead of failing (ignore_unsupported_parameters).");
    public static string SearchDropFunctionsHeader => T("搜索模型优先保留搜索", "Search models keep search");
    public static string SearchDropFunctionsDescription => T("-search 模型同时收到自定义函数时，舍弃函数、保留搜索；关闭则保留函数、不加搜索（search_model_drop_functions）。", "When a -search model also gets custom functions, drops the functions and keeps search; when off, keeps the functions without search (search_model_drop_functions).");
    public static string ContinuationRetryHeader => T("续接失败时补试", "Retry failed continuations");
    public static string ContinuationRetryDescription => T("续接遇到没有生成数据的 403 时自动补试；关闭不影响正常续接（continuation_retry_enabled）。", "Retries a continuation that gets a 403 with no generated data; turning it off keeps normal continuation (continuation_retry_enabled).");
    public static string MaxContinuationRetriesHeader => T("续接补试次数", "Continuation retries");
    public static string MaxContinuationRetriesDescription => T("整条回答共用的额外补试次数（limits.max_continuation_retries），1–16。", "Extra retries shared by a whole answer (limits.max_continuation_retries), 1–16.");
    public static string KeepaliveHeader => T("非流式保活", "Non-streaming keep-alive");
    public static string KeepaliveDescription => T("生成超过这么多秒仍未完成时先返回 200，再按同样间隔写换行，防止反向代理断开（nonstream_keepalive_seconds）；0 表示关闭，最大 120。", "When a generation takes longer than this, sends 200 first and then a newline at each interval so reverse proxies stay connected (nonstream_keepalive_seconds). 0 turns it off; at most 120.");

    // Queue and timeouts
    public static string QueueSizeHeader => T("排队上限", "Queue size");
    public static string QueueSizeDescription => T("等待中的生成请求数上限，超出返回 429（limits.queue_size），1–4096。", "Most generation requests waiting at once; more get a 429 (limits.queue_size), 1–4096.");
    public static string QueueSecondsHeader => T("排队时限", "Queue timeout");
    public static string QueueSecondsDescription => T("请求最多排队多少秒，超时返回 504（limits.queue_seconds）。", "Longest a request waits in the queue before a 504 (limits.queue_seconds).");
    public static string ResponseHeaderHeader => T("响应头时限", "Response header timeout");
    public static string ResponseHeaderDescription => T("等待上游返回响应头的最长时间（limits.response_header_seconds）。", "Longest wait for upstream to send the response headers (limits.response_header_seconds).");
    public static string GenerationSecondsHeader => T("生成时限", "Generation timeout");
    public static string GenerationSecondsDescription => T("非流式生成的总时限，自动续接与补试不重新计时（limits.generation_seconds）。", "Total time for a non-streaming generation; continuations and retries don't restart it (limits.generation_seconds).");
    public static string StreamIdleHeader => T("流式空闲时限", "Stream idle timeout");
    public static string StreamIdleDescription => T("流式请求两次收到数据之间的最长间隔（limits.stream_idle_seconds）。", "Longest gap between two pieces of streamed data (limits.stream_idle_seconds).");
    public static string MaxAttemptsHeader => T("最多尝试次数", "Maximum attempts");
    public static string MaxAttemptsDescription => T("单个请求在输出任何内容前最多尝试的次数（limits.max_attempts），1–16。", "Most attempts for one request before any output (limits.max_attempts), 1–16.");

    // Account cooldown
    public static string CooldownEnabledHeader => T("启用账号冷却", "Enable account cooldown");
    public static string CooldownEnabledDescription => T("总开关（cooldown.enabled）。关闭后不再写入临时冷却，并立即跳过未到期的临时冷却；禁用、登录失效与等级限制仍保留。热生效。", "Master switch (cooldown.enabled). When off, temporary cooldowns are neither recorded nor enforced while disabled, expired and tier limits stay active. Applies right away.");
    public static string CooldownRateLimitMinuteHeader => T("每分钟限流冷却", "Per-minute rate limit cooldown");
    public static string CooldownRateLimitMinuteDescription => T("遇到每分钟配额 429 时的基础冷却秒数（cooldown.rate_limit_minute_seconds），0 表示该类不冷却，0–86400。", "Base cooldown seconds after a per-minute quota 429 (cooldown.rate_limit_minute_seconds). 0 disables this cooldown; 0–86400.");
    public static string CooldownRateLimitModelHeader => T("模型限流基础冷却", "Model rate limit base cooldown");
    public static string CooldownRateLimitModelDescription => T("不透明模型 429 的基础冷却秒数（cooldown.rate_limit_model_seconds），连续失败按 1x/2x/4x 递增、单次成功即清零，0 表示不冷却，0–86400。", "Base cooldown seconds for opaque model 429s (cooldown.rate_limit_model_seconds). Escalates 1x/2x/4x on consecutive failures and resets on a single success; 0 disables it; 0–86400.");
    public static string CooldownRateLimitDayHeader => T("每日限流基础冷却", "Daily rate limit base cooldown");
    public static string CooldownRateLimitDayDescription => T("每日配额 429 未命中本地耗尽估算时的基础冷却秒数（cooldown.rate_limit_day_seconds），按阶梯递增，0 表示不冷却，0–86400。", "Base cooldown seconds for daily quota 429s when the local estimate is not exhausted (cooldown.rate_limit_day_seconds). Escalates in steps; 0 disables it; 0–86400.");
    public static string CooldownDailyResetHeader => T("耗尽后冷至重置点", "Cool until daily reset when exhausted");
    public static string CooldownDailyResetDescription => T("遇到每日配额 429 且本地估算已耗尽时，是否直接冷却至太平洋零点重置（cooldown.daily_reset_cooldown_enabled）。", "Cools the account until the Pacific midnight quota reset when a daily 429 matches an exhausted local estimate (cooldown.daily_reset_cooldown_enabled).");
    public static string CooldownPermissionHeader => T("临时 403 冷却", "Temporary 403 cooldown");
    public static string CooldownPermissionDescription => T("遇到临时 403 权限拒绝时的冷却秒数（cooldown.permission_seconds），0 表示不冷却，0–86400。", "Cooldown seconds after a temporary 403 permission refusal (cooldown.permission_seconds). 0 disables this cooldown; 0–86400.");
    public static string CooldownAuthHeader => T("认证失败冷却", "Authentication failure cooldown");
    public static string CooldownAuthDescription => T("认证临时失败时的冷却秒数（cooldown.auth_seconds），0 表示不冷却，0–86400。", "Cooldown seconds after a temporary authentication failure (cooldown.auth_seconds). 0 disables this cooldown; 0–86400.");
    public static string CooldownRespectRetryAfterHeader => T("尊重上游退避建议", "Respect upstream Retry-After");
    public static string CooldownRespectRetryAfterDescription => T("允许上游返回的 Retry-After 或 RetryInfo 缩短或延长冷却与退避时长（cooldown.respect_retry_after）。", "Lets upstream Retry-After or RetryInfo headers shorten or lengthen cooldown and backoff durations (cooldown.respect_retry_after).");
    public static string CooldownProbeIntervalHeader => T("全员冷却探针间隔", "All-cooling probe interval");
    public static string CooldownProbeIntervalDescription => T("所有账号处于临时冷却时，放行单次自愈探针的最短间隔（cooldown.probe_interval_seconds），0 表示关闭，0–3600。", "Minimum interval between controlled self-healing probes when all accounts are temporarily cooling down (cooldown.probe_interval_seconds). 0 disables probing; 0–3600.");
    public static string CooldownCongestionWindowHeader => T("拥塞判定滑窗", "Congestion correlation window");
    public static string CooldownCongestionWindowDescription => T("识别 503/429 混出及跨账号 429 上游模型拥塞的时间窗口（cooldown.congestion_window_seconds），0 表示关闭，0–300。", "Sliding window for detecting mixed 503/429 or multi-account 429 upstream model congestion (cooldown.congestion_window_seconds). 0 disables it; 0–300.");

    // Transfer limits
    public static string RequestBytesHeader => T("请求体上限", "Request body limit");
    public static string RequestBytesDescription => T("单个 HTTP 请求体及媒体展开后的累计上限（limits.request_bytes），最大 64 MiB。", "Limit for one HTTP request body including expanded media (limits.request_bytes), at most 64 MiB.");
    public static string ObjectBytesHeader => T("单个对象上限", "Object limit");
    public static string ObjectBytesDescription => T("非流式响应、内联媒体等单个对象的聚合上限（limits.object_bytes）。", "Limit for one object such as a non-streaming response or inline media (limits.object_bytes).");
    public static string RelayBytesHeader => T("转发窗口", "Relay window");
    public static string RelayBytesDescription => T("浏览器到服务的转发窗口（limits.relay_bytes），不能大于单个对象上限。", "Window for data the browser relays to the service (limits.relay_bytes); at most the object limit.");

    // Cookie import and storage
    public static string CookieImportMaxAccountsHeader => T("导入探测账号数", "Accounts to probe");
    public static string CookieImportMaxAccountsDescription => T("脚本未指定账号索引时最多依次探测的账号数（cookie_import_max_accounts），1–32。", "Most accounts probed in turn when the script names no account index (cookie_import_max_accounts), 1–32.");
    public static string CookieImportTimeoutHeader => T("导入验证时限", "Import timeout");
    public static string CookieImportTimeoutDescription => T("单次 Cookie 导入验证的时限（cookie_import_timeout_seconds），1–240。", "Time limit for verifying one cookie import (cookie_import_timeout_seconds), 1–240.");
    public static string RetentionHeader => T("请求明细保存天数", "Keep request details");
    public static string RetentionDescription => T("已结束请求明细的保存天数，累计用量和费用继续保留（request_retention_days），1–3650。", "Days to keep finished requests' details; totals and costs stay (request_retention_days), 1–3650.");

    // Models and quotas
    public static string ModelAliasesHeader => T("模型别名", "Model aliases");
    public static string ModelAliasesDescription => T("客户端使用的名称到实际模型 id 的映射（model_aliases），JSON 对象。", "Names clients use mapped to real model ids (model_aliases), a JSON object.");
    public static string ConfiguredModelsHeader => T("备用模型", "Fallback models");
    public static string ConfiguredModelsDescription => T("没有发现结果时列出的模型（configured_models），JSON 数组。", "Models listed when there are no discovery results (configured_models), a JSON array.");
    public static string TierQuotasHeader => T("每日额度覆盖", "Daily quota overrides");
    public static string TierQuotasDescription => T("按模型替换或补充订阅等级的每日额度（tier_quotas），JSON 对象。", "Replaces or adds plans' daily quotas per model (tier_quotas), a JSON object.");

    // Saving
    public static string CloseRemoteAdminTitle => T("确认关闭远程网页与管理端口", "Close the remote web and admin port?");
    public static string CloseRemoteAdminMessage => T("当前通过远程连接管理此网关。将 admin_http_enabled 设为 false 后，WebUI、/api/admin/v1 及远程 /api/acp/v1 将立即关闭，后续只能在本机通过系统管道管理。确定继续吗？", "You're managing this gateway over a remote connection. With admin_http_enabled set to false, the WebUI, /api/admin/v1 and remote /api/acp/v1 close right away, and the gateway can only be managed on its own device through the system pipe. Continue?");
    public static string CloseRemoteAdminConfirm => T("确认关闭", "Close it");
    public static string ConfigRestartRequired => T("部分网络或资源上限配置需重启服务后生效。", "Some network or limit settings take effect after a restart.");
    public static string ConfigAppliedLive => T("配置已热生效，无需重启服务。", "The configuration took effect without a restart.");
    public static string ConfigSaved => T("配置已保存", "Configuration saved");
    public static string LocalServiceRestarted => T("本机服务已重启", "Local service restarted");
    public static string AllNewSettingsApplied => T("所有新配置已生效。", "All new settings are in effect.");
    public static string ConfigReloaded => T("已重新加载配置文件", "Config file reloaded");

    public static string BytesEquals(string size) => $"= {size}";

    public static string JsonInvalid(string error) => T($"JSON 格式错误：{error}", $"Invalid JSON: {error}");

    public static string ConfigIssueCount(int count) =>
        T($"共 {count} 处问题，见各项设置下方的说明。", $"{Locale.Plural(count, "problem")}; see the notes under the settings.");

    public static string ConfigValidationErrors(int count) =>
        T($"配置存在 {count} 处问题，请先修正。",
          $"Fix {Locale.Plural(count, "problem")} first.");
}
