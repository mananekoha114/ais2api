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
    public static string RevertChanges => T("还原", "Revert");
    public static string RestartRequiredBadge => T("需重启", "Restart required");

    public static string UnsavedChangesSummary(int count, bool requiresRestart) =>
        requiresRestart
            ? T($"有 {count} 项未保存更改（保存后需重启）", $"{Locale.Plural(count, "unsaved change")} (restart required)")
            : T($"有 {count} 项未保存更改", $"{Locale.Plural(count, "unsaved change")}");

    // Notices and the config file
    public static string ConfigIssuesTitle => T("有设置需要修正", "Some settings need fixing");
    public static string ConfigFileHeader => T("配置文件", "Config file");
    public static string OpenConfigFolder => T("打开目录", "Open folder");

    // Sections
    public static string ConfigSectionNetwork => T("网络", "Network");
    public static string ConfigSectionProxyPool => T("多账号代理池", "Proxy pool");
    public static string ConfigSectionSecurity => T("安全与访问", "Security and access");
    public static string ConfigSectionBrowser => T("浏览器与后端", "Browser and backends");
    public static string ConfigSectionMirrors => T("镜像与远程目录", "Mirrors and remote catalogs");
    public static string ConfigSectionCompat => T("兼容与续写", "Compatibility and continuation");
    public static string ConfigSectionQueue => T("队列与超时", "Queue and timeouts");
    public static string ConfigSectionCooldown => T("账号冷却", "Account cooldown");
    public static string ConfigSectionTransfer => T("传输限制", "Transfer limits");
    public static string ConfigSectionCookies => T("Cookie 导入与存储", "Cookie import and storage");
    public static string ConfigSectionLogging => T("日志", "Logging");
    public static string ConfigSectionModels => T("模型与额度", "Models and quotas");

    // Units
    public static string UnitSeconds => T("秒", "seconds");
    public static string UnitDays => T("天", "days");
    public static string UnitBytes => T("字节", "bytes");
    public static string UnitMiB => T("MiB", "MiB");
    public static string UnitFiles => T("个文件", "files");
    public static string UnitTimes => T("次", "times");
    public static string UnitRequests => T("个请求", "requests");
    public static string UnitAccounts => T("个账号", "accounts");
    public static string UnitConnections => T("个连接", "connections");
    public static string UnitEntries => T("条", "entries");

    // Network
    public static string BindHeader => T("监听地址", "Listen address");
    public static string BindDescription => T("服务监听的地址（bind）。需要局域网访问时改为 0.0.0.0 或具体网卡地址。", "Address the service listens on (bind). Use 0.0.0.0 or a network adapter's address for access from the local network.");
    public static string PortHeader => T("端口", "Port");
    public static string PortDescription => T("服务监听的端口（port），1–65535。", "Port the service listens on (port), 1–65535.");
    public static string ProxyHeader => T("上游代理", "Upstream proxy");
    public static string ProxyDescription => T("浏览器和服务端下载共用的代理（proxy），http:// 或 socks5://；留空直连。", "Proxy for the browser and server downloads (proxy), http:// or socks5://. Leave empty to connect directly.");
    public static string ProxyRelayHeader => T("本机代理转发", "Local proxy relay");
    public static string ProxyRelayDescription => T("让浏览器经本机转发器使用带用户名和密码的 HTTP 或 SOCKS5 代理（browser_proxy_relay）。", "Lets the browser use an HTTP or SOCKS5 proxy with a user name and password through a local relay (browser_proxy_relay).");

    // Proxy pool
    public static string ProxyPoolEnabledHeader => T("启用多账号代理池", "Enable proxy pool");
    public static string ProxyPoolEnabledDescription => T("为不同账号分配或固定独立代理出口（proxy_pool.enabled）；关闭时沿用全局上游代理或直连。热生效。", "Assigns or pins separate upstream proxies per account (proxy_pool.enabled); when off, accounts use the global proxy or direct connection. Applies right away.");
    public static string ProxyPoolFailoverPolicyHeader => T("故障切换策略", "Failover policy");
    public static string ProxyPoolFailoverPolicyDescription => T("绑定节点不健康时的处理方式（proxy_pool.failover_policy）：严格固定直接报错不换 IP，粘性容灾临时借用其他健康节点并保留原绑定。", "How requests behave when an account's bound node is unhealthy (proxy_pool.failover_policy): strict fails closed without changing IP, sticky_failover temporarily routes through another healthy node while keeping the binding.");
    public static string ProxyPoolFailoverStrict => T("严格固定（故障不切换）", "Strict (fail closed)");
    public static string ProxyPoolFailoverSticky => T("粘性容灾（故障临时切换）", "Sticky failover (temporary switch)");
    public static string ProxyPoolHealthCheckIntervalHeader => T("定时健康检查间隔", "Health check interval");
    public static string ProxyPoolHealthCheckIntervalDescription => T("后台主动探测代理节点的周期（proxy_pool.health_check_interval_seconds）；0 表示关闭定时检查，否则 30–86400。", "Interval for periodic background proxy probes (proxy_pool.health_check_interval_seconds). 0 disables periodic checks; otherwise 30–86400.");
    public static string ProxyPoolHealthCheckTimeoutHeader => T("单次探测超时", "Health check timeout");
    public static string ProxyPoolHealthCheckTimeoutDescription => T("单次代理健康检查探测的超时时间（proxy_pool.health_check_timeout_seconds），1–60。", "Per-probe timeout for active proxy health checks (proxy_pool.health_check_timeout_seconds), 1–60.");
    public static string ProxyPoolHealthCheckUrlHeader => T("健康检查探测地址", "Health check URL");
    public static string ProxyPoolHealthCheckUrlDescription => T("主动健康检查访问的目标地址（proxy_pool.health_check_url），需为 https:// 或私网/回环 http://。", "Target URL probed by active health checks (proxy_pool.health_check_url); must be https:// or private/loopback http://.");
    public static string ProxyPoolFailureThresholdHeader => T("不健康判定阈值", "Failure threshold");
    public static string ProxyPoolFailureThresholdDescription => T("节点连续失败达到此次数后标记为不健康（proxy_pool.failure_threshold），1–20。", "Consecutive failures before marking a node unhealthy (proxy_pool.failure_threshold), 1–20.");
    public static string ProxyPoolRecoverySecondsHeader => T("不健康恢复时长", "Recovery duration");
    public static string ProxyPoolRecoverySecondsDescription => T("节点被标为不健康后等待自动恢复探测的秒数（proxy_pool.recovery_seconds），10–86400。", "Seconds an unhealthy node waits before becoming eligible for automatic recovery (proxy_pool.recovery_seconds), 10–86400.");
    public static string ProxyPoolNodesHeader => T("代理节点列表", "Proxy pool nodes");
    public static string ProxyPoolNodesDescription => T("配置最多 64 个代理节点（proxy_pool.proxies）；保存后立即生效，已有节点的脱敏地址保持不变即可保留账密。", "Configure up to 64 proxy nodes (proxy_pool.proxies). Applies right away; keeping an existing node's redacted URL preserves stored credentials.");
    public static string ProxyPoolNodesEmptyHint => T("暂未配置代理节点，点击“添加节点”新增。", "No proxy nodes configured. Click “Add node” to add one.");
    public static string ProxyPoolAddNode => T("添加节点", "Add node");
    public static string ProxyPoolRemoveNode => T("删除节点", "Remove node");
    public static string ProxyPoolCheckAll => T("全部检测", "Check all");
    public static string ProxyPoolCheckNode => T("检测", "Check");
    public static string ProxyPoolNodeIdPlaceholder => T("节点 ID，如 us-west", "Node ID, e.g. us-west");
    public static string ProxyPoolNodeNamePlaceholder => T("显示名称（可选）", "Display name (optional)");
    public static string ProxyPoolNodeUrlPlaceholder => T("socks5://user:pass@host:1080", "socks5://user:pass@host:1080");
    public static string ProxyPoolNodeEnabled => T("启用", "Enabled");
    public static string ProxyPoolNodeRelayHeader => T("转发模式", "Relay");
    public static string ProxyRelayInherit => T("继承全局转发", "Inherit global relay");
    public static string ProxyRelayOn => T("强制启用转发", "Force relay on");
    public static string ProxyRelayOff => T("强制关闭转发", "Force relay off");
    public static string ProxyCredentialsPreservedHint => T("已保存凭据；保持脱敏地址不变可保留账密，修改地址时请填写完整 URL。", "Credentials stored; keeping the redacted URL preserves them. Enter a full URL to replace.");
    public static string ProxyCheckCompleted => T("代理健康检查完成", "Proxy health check finished");
    public static string ProxyCheckIssuesTitle => T("代理健康检查发现异常", "Proxy health check found issues");
    public static string ProxyCheckIssuesDetail(int healthy, int enabled) => T($"{healthy}/{enabled} 个启用节点健康", $"{healthy}/{enabled} enabled nodes healthy");
    public static string ProxyCheckAllHealthyDetail(int healthy) => T($"{healthy} 个启用节点全部健康", $"All {Locale.Plural(healthy, "enabled node")} healthy");
    public static string ProxyCheckTimedOutTitle => T("代理检测超时", "Proxy health check timed out");
    public static string ProxyCheckTimedOutMessage => T("检测超时或网关仍在后台检测中，请稍后刷新状态。", "Health check timed out or is still running on the gateway. Refresh status shortly.");
    public static string ProxyCheckBusyTitle => T("代理检查正在进行", "Proxy check in progress");
    public static string ProxyNodeNotFoundTitle => T("节点尚未保存或不存在", "Proxy node not found");
    public static string ProxyPoolNodeUnsaved => T("未保存", "Unsaved");
    public static string ProxyPoolDuplicateIdError(string id) => T($"代理节点 ID 重复：{id}。", $"Duplicate proxy node ID: {id}.");
    public static string ProxyPoolBoundAccounts(int count) => T($"{count} 个账号", Locale.Plural(count, "account"));
    public static string ProxyPoolStatusSummaryText(bool enabled, int healthy, int enabledCount, int total, string policyLabel) =>
        enabled
            ? T($"已启用 · {healthy}/{enabledCount} 健康（共 {total} 个）· {policyLabel}",
                $"Enabled · {healthy}/{enabledCount} healthy ({total} total) · {policyLabel}")
            : T($"未启用 · 已配置 {total} 个节点 · {policyLabel}",
                $"Disabled · {Locale.Plural(total, "node")} configured · {policyLabel}");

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
    public static string ApiOriginsHeader => T("推理接口跨域来源", "Inference CORS origins");
    public static string ApiOriginsDescription => T("允许浏览器跨域调用推理与模型接口的来源（api_origins），每行一个，支持 * 或完整 http(s)://主机[:端口]；为空时拒绝跨域。", "Origins allowed to call inference and model APIs across origins (api_origins), one per line. Accepts * or exact http(s)://host[:port]. Empty disables CORS.");
    public static string ChangePasswordHeader => T("修改管理密码", "Change admin password");
    public static string ChangePasswordDescription => T("管理接口、WebUI 和远程连接使用的密码。", "The password for the admin API, the WebUI and remote connections.");

    // Browser
    public static string DefaultAccountBackendHeader => T("默认账号后端", "Default account backend");
    public static string DefaultAccountBackendDescription => T("账号后端设为「自动」时默认采用的后端（default_account_backend）。保存后立即生效。", "Backend used for accounts set to Auto (default_account_backend). Applies right away.");
    public static string BackendOptionAuto => T("自动（按平台默认并支持故障切换）", "Auto (platform default with failover)");
    public static string BackendOptionSpiderMonkey => T("SpiderMonkey（内置轻量引擎）", "SpiderMonkey (embedded lightweight engine)");
    public static string BackendOptionCamoufox => T("Camoufox（完整 Firefox 浏览器）", "Camoufox (full Firefox browser)");
    public static string BackendFailoverHeader => T("故障切换持续时长", "Backend failover duration");
    public static string BackendFailoverDescription => T("自动模式下后端异常时临时切换到备用后端的时长（backend_failover_seconds），0 表示禁用自动切换，0–604800。", "How long auto mode stays on the fallback backend after an error (backend_failover_seconds). 0 disables automatic failover; 0–604800.");
    public static string HeadlessHeader => T("无界面模式", "Headless mode");
    public static string HeadlessDescription => T("浏览器在后台运行，不显示窗口（headless）。", "Runs the browser in the background without a window (headless).");
    public static string BrowserExecutableHeader => T("浏览器路径", "Browser path");
    public static string BrowserExecutableDescription => T("Camoufox 可执行文件的位置（browser_executable）；留空时使用随附或 setup 安装的浏览器。", "Where the Camoufox executable is (browser_executable). Leave empty to use the bundled browser or the one setup installed.");
    public static string AutoDetectPlaceholder => T("自动查找", "Find automatically");
    public static string DataDirHeader => T("数据目录", "Data folder");
    public static string DataDirDescription => T("数据库、日志、下载与浏览器临时资料所在的目录（data_dir）。", "Folder for the database, logs, downloads and temporary browser data (data_dir).");
    public static string BrowserIdleHeader => T("空闲后关闭浏览器", "Close the browser when idle");
    public static string BrowserIdleDescription => T("连续空闲这么多秒后关闭浏览器以释放内存，下次请求时重新启动（browser_idle_seconds）；0 表示不关闭，或 10–86400。", "Closes the browser after this many idle seconds to free memory; the next request starts it again (browser_idle_seconds). 0 keeps it open; otherwise 10–86400.");

    // Mirrors and remote catalogs
    public static string GithubMirrorHeader => T("GitHub 下载镜像", "GitHub download mirror");
    public static string GithubMirrorDescription => T("改写 GitHub 下载地址的镜像前缀或含 {url} 模板（downloads.github_mirror）；留空直连，仍强制 SHA-256 校验。", "Mirror prefix or {url} template for GitHub downloads (downloads.github_mirror). Leave empty to connect directly; SHA-256 is still verified.");
    public static string GithubMirrorPlaceholder => T("留空直连，例如 https://mirror.example.com/", "Leave empty to connect directly");
    public static string PricingUrlHeader => T("价格目录地址", "Pricing catalog URL");
    public static string PricingUrlDescription => T("远程模型价格 JSON 地址（catalogs.pricing_url）；留空则进入离线模式，仅使用内嵌快照。", "Remote pricing catalog JSON URL (catalogs.pricing_url). Leave empty for offline mode using the bundled snapshot only.");
    public static string QuotaUrlHeader => T("额度目录地址", "Quota catalog URL");
    public static string QuotaUrlDescription => T("远程订阅等级额度 JSON 地址（catalogs.quota_url）；留空则进入离线模式，仅使用内嵌快照。", "Remote tier quota catalog JSON URL (catalogs.quota_url). Leave empty for offline mode using the bundled snapshot only.");
    public static string OfflineCatalogPlaceholder => T("留空进入离线模式（仅用内嵌快照）", "Leave empty for offline mode (bundled snapshot only)");

    // Compatibility and continuation
    public static string IgnoreUnsupportedHeader => T("忽略不支持的参数", "Ignore unsupported parameters");
    public static string IgnoreUnsupportedDescription => T("舍弃已知不支持的可选参数后继续生成，而不是报错（ignore_unsupported_parameters）。", "Drops known unsupported optional parameters and goes on instead of failing (ignore_unsupported_parameters).");
    public static string SearchDropFunctionsHeader => T("搜索模型优先保留搜索", "Search models keep search");
    public static string SearchDropFunctionsDescription => T("-search 模型同时收到自定义函数时，舍弃函数、保留搜索；关闭则保留函数、不加搜索（search_model_drop_functions）。", "When a -search model also gets custom functions, drops the functions and keeps search; when off, keeps the functions without search (search_model_drop_functions).");
    public static string ExposeSearchVariantsHeader => T("模型列表展开搜索变体", "Expose -search model variants");
    public static string ExposeSearchVariantsDescription => T("在模型列表接口中展开 *-search 变体（expose_search_variants）；关闭后仍可直接请求 *-search 模型。", "Lists *-search variants in model list endpoints (expose_search_variants). Direct requests to *-search models still work when off.");
    public static string DefaultSafetyThresholdHeader => T("默认安全过滤阈值", "Default safety threshold");
    public static string DefaultSafetyThresholdDescription => T("请求未显式指定安全设置时应用的默认阈值（default_safety_threshold）；UNSET 表示不注入、交由上游默认。", "Default safety threshold when a request omits safety settings (default_safety_threshold). UNSET leaves it to upstream defaults.");
    public static string SafetyThresholdOption(string value) => value switch
    {
        "OFF" => T("OFF（关闭过滤，默认）", "OFF (disable filtering, default)"),
        "BLOCK_NONE" => T("BLOCK_NONE（不拦截）", "BLOCK_NONE (block none)"),
        "BLOCK_ONLY_HIGH" => T("BLOCK_ONLY_HIGH（仅拦截高风险）", "BLOCK_ONLY_HIGH (high only)"),
        "BLOCK_MEDIUM_AND_ABOVE" => T("BLOCK_MEDIUM_AND_ABOVE（拦截中高风险）", "BLOCK_MEDIUM_AND_ABOVE (medium and above)"),
        "BLOCK_LOW_AND_ABOVE" => T("BLOCK_LOW_AND_ABOVE（拦截低及以上风险）", "BLOCK_LOW_AND_ABOVE (low and above)"),
        "UNSET" => T("UNSET（不注入，使用上游默认）", "UNSET (use upstream defaults)"),
        _ => value,
    };
    public static string ContinuationRetryHeader => T("续接失败时补试", "Retry failed continuations");
    public static string ContinuationRetryDescription => T("续接遇到没有生成数据的 403 时自动补试；关闭不影响正常续接（continuation_retry_enabled）。", "Retries a continuation that gets a 403 with no generated data; turning it off keeps normal continuation (continuation_retry_enabled).");
    public static string MaxContinuationRetriesHeader => T("续接补试次数", "Continuation retries");
    public static string MaxContinuationRetriesDescription => T("整条回答共用的额外补试次数（limits.max_continuation_retries），0–16（0 等价不补试）。", "Extra retries shared by a whole answer (limits.max_continuation_retries), 0–16 (0 disables retries).");
    public static string KeepaliveHeader => T("非流式保活", "Non-streaming keep-alive");
    public static string KeepaliveDescription => T("生成超过这么多秒仍未完成时先返回 200，再按同样间隔写换行，防止反向代理断开（nonstream_keepalive_seconds）；0 表示关闭，最大 120。", "When a generation takes longer than this, sends 200 first and then a newline at each interval so reverse proxies stay connected (nonstream_keepalive_seconds). 0 turns it off; at most 120.");

    // Queue and timeouts
    public static string MaxConnectionsHeader => T("最大并发连接数", "Maximum connections");
    public static string MaxConnectionsDescription => T("服务端同时受理的 HTTP 连接数上限（limits.max_connections），1–1024。", "Maximum concurrent HTTP connections accepted by the gateway (limits.max_connections), 1–1024.");
    public static string HttpReadSecondsHeader => T("HTTP 读取时限", "HTTP read timeout");
    public static string HttpReadSecondsDescription => T("等待客户端发完请求头和请求体的最长时间（limits.http_read_seconds），1–3600。", "Longest wait for a client to send the request headers and body (limits.http_read_seconds), 1–3600.");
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
    public static string CooldownTermsHeader => T("需同意条款冷却", "Terms-required cooldown");
    public static string CooldownTermsDescription => T("账号遇到 AI Studio 条款确认提示时的冷却秒数（cooldown.terms_seconds），0 表示不冷却，0–86400。", "Cooldown seconds when an account hits an AI Studio terms prompt (cooldown.terms_seconds). 0 disables this cooldown; 0–86400.");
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
    public static string AdmissionMemoryBytesHeader => T("准入内存上限", "Admission memory limit");
    public static string AdmissionMemoryBytesDescription => T("在途请求缓冲内存总量上限（limits.admission_memory_bytes），1 MiB–4 GiB 且不得小于请求体上限。", "Total buffer memory budget for in-flight requests (limits.admission_memory_bytes), 1 MiB–4 GiB and at least the request body limit.");
    public static string ToolRegistrySizeHeader => T("工具签名缓存上限", "Tool signature cache size");
    public static string ToolRegistrySizeDescription => T("跨轮次工具调用签名 LRU 缓存条目上限（limits.tool_registry_size），64–65536。", "Maximum tool-call signature entries kept in the LRU cache (limits.tool_registry_size), 64–65536.");

    // Cookie import and storage
    public static string CookieImportMaxAccountsHeader => T("导入探测账号数", "Accounts to probe");
    public static string CookieImportMaxAccountsDescription => T("脚本未指定账号索引时最多依次探测的账号数（cookie_import_max_accounts），1–32。", "Most accounts probed in turn when the script names no account index (cookie_import_max_accounts), 1–32.");
    public static string CookieImportTimeoutHeader => T("导入验证时限", "Import timeout");
    public static string CookieImportTimeoutDescription => T("单次 Cookie 导入验证的时限（cookie_import_timeout_seconds），1–240。", "Time limit for verifying one cookie import (cookie_import_timeout_seconds), 1–240.");
    public static string RetentionHeader => T("请求明细保存天数", "Keep request details");
    public static string RetentionDescription => T("已结束请求明细的保存天数，累计用量和费用继续保留（request_retention_days），1–3650。", "Days to keep finished requests' details; totals and costs stay (request_retention_days), 1–3650.");

    // Logging
    public static string LoggingLevelHeader => T("默认日志级别", "Default log level");
    public static string LoggingLevelDescription => T("控制事件日志写入与控制台输出的最低级别（logging.level）。保存后立即热生效，无需重启。", "Minimum severity written to the event journal and console (logging.level). Applies right away without restarting.");
    public static string LoggingLevelDebug => T("debug（含调试明细）", "debug (verbose diagnostics)");
    public static string LoggingLevelInfo => T("info（常规事件，默认）", "info (standard events, default)");
    public static string LoggingLevelWarn => T("warn（仅警告与错误）", "warn (warnings and errors only)");
    public static string LoggingLevelError => T("error（仅错误）", "error (errors only)");
    public static string LoggingHttpAuditHeader => T("HTTP 审计日志", "HTTP audit logging");
    public static string LoggingHttpAuditDescription => T("控制 http_request 事件记录范围（logging.http_audit）：关闭、仅记录 4xx/5xx 错误及管理写操作，或记录全部请求。热生效。", "Controls which http_request events are recorded (logging.http_audit): off, 4xx/5xx errors and admin writes, or all requests. Applies right away.");
    public static string LoggingHttpAuditOff => T("off（关闭）", "off (disabled)");
    public static string LoggingHttpAuditErrors => T("errors（错误与管理写操作，默认）", "errors (4xx/5xx & admin writes, default)");
    public static string LoggingHttpAuditAll => T("all（全部 HTTP 请求）", "all (every HTTP request)");
    public static string LoggingRotateMbHeader => T("单文件轮转上限", "Log rotation size");
    public static string LoggingRotateMbDescription => T("management.log 达到此大小后触发轮转（logging.rotate_mb），1–128 MiB。热生效。", "Size threshold at which management.log rotates (logging.rotate_mb), 1–128 MiB. Applies right away.");
    public static string LoggingKeepFilesHeader => T("保留历史文件数", "Rotated files to keep");
    public static string LoggingKeepFilesDescription => T("轮转后最多保留的归档文件数量 management.1.log..N（logging.keep_files），1–10。热生效。", "Maximum archived journal files kept after rotation, management.1.log..N (logging.keep_files), 1–10. Applies right away.");
    public static string LoggingMirrorToServiceLogHeader => T("镜像写入服务日志", "Mirror to service.log");
    public static string LoggingMirrorToServiceLogDescription => T("将结构化事件日志额外复制一份写入 service.log（logging.mirror_to_service_log）；默认关闭以避免重复占用磁盘。热生效。", "Also copies structured journal lines into service.log (logging.mirror_to_service_log); off by default to avoid duplicate disk writes. Applies right away.");

    // Models and quotas
    public static string ModelAliasesHeader => T("模型别名", "Model aliases");
    public static string ModelAliasesDescription => T("客户端使用的名称到实际模型 ID 的映射（model_aliases），按行添加或修改。", "Names clients use mapped to real model IDs (model_aliases); add or edit rows below.");
    public static string ModelAliasPlaceholder => T("别名，如 gemini-pro", "Alias, e.g. gemini-pro");
    public static string ModelAliasTargetPlaceholder => T("目标模型，如 gemini-2.5-pro(high)", "Target model, e.g. gemini-2.5-pro(high)");
    public static string AddModelAlias => T("添加别名", "Add alias");
    public static string RemoveModelAlias => T("删除别名", "Remove alias");
    public static string ModelAliasesEmptyHint => T("暂未配置模型别名。", "No model aliases configured.");
    public static string ModelAliasDuplicateError(string alias) => T($"模型别名重复：{alias}", $"Duplicate model alias: {alias}");
    public static string ModelAliasEmptyRowError => T("别名和目标模型都不能为空。", "Both alias and target model are required.");
    public static string ModelDefaultsHeader => T("模型默认参数", "Model defaults");
    public static string ModelDefaultsDescription => T("按模型 ID 补充默认生成参数（model_defaults），JSON 对象；键 \"*\" 表示全局默认，具体模型键优先级更高。", "Default generation parameters per model ID (model_defaults), a JSON object. Use \"*\" for global defaults; exact model keys take precedence.");
    public static string ConfiguredModelsHeader => T("备用模型", "Fallback models");
    public static string ConfiguredModelsDescription => T("没有发现结果时列出的模型（configured_models），JSON 数组。", "Models listed when there are no discovery results (configured_models), a JSON array.");
    public static string TierQuotasHeader => T("每日额度覆盖", "Daily quota overrides");
    public static string TierQuotasDescription => T("按模型替换或补充订阅等级的每日额度（tier_quotas），JSON 对象。", "Replaces or adds plans' daily quotas per model (tier_quotas), a JSON object.");

    // Saving
    public static string CloseRemoteAdminTitle => T("确认关闭远程网页与管理端口", "Close the remote web and admin port?");
    public static string CloseRemoteAdminMessage => T("当前通过远程连接管理此网关。将 admin_http_enabled 设为 false 后，WebUI、/api/admin/v1 及远程 /api/acp/v1 将立即关闭，后续只能在本机通过系统管道管理。确定继续吗？", "You're managing this gateway over a remote connection. With admin_http_enabled set to false, the WebUI, /api/admin/v1 and remote /api/acp/v1 close right away, and the gateway can only be managed on its own device through the system pipe. Continue?");
    public static string CloseRemoteAdminConfirm => T("确认关闭", "Close it");
    public static string ConfigRestartRequired => T("部分重启敏感设置需重启服务后生效。", "Some restart-sensitive settings take effect after a restart.");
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
