// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.Core.Formatting;

public enum SemanticTone
{
    Success,
    Caution,
    Critical,
    Neutral,
}

public enum LogEventCategory
{
    All,
    Generation,
    Accounts,
    Backend,
    System,
}

public enum UsageRange
{
    All,
    Today,
    Yesterday,
    Week,
    Month,
    Custom,
}

public readonly record struct TokenUsageTotals(long Prompt, long Output, long Thoughts, long Total);

public readonly record struct AccountStateDisplay(SemanticTone Tone, string Text, string Icon, bool Available);

public readonly record struct AccountBackendSummary(string Text, string Title);

public readonly record struct TierBadgeDisplay(string Text, bool Known, string Title);

public readonly record struct SettingDisplayItem(string Key, string Label, string Value);

public readonly record struct UsageBounds(long? FromMs, long? ToMs);

public readonly record struct BrowserStatusDisplay(string Text, SemanticTone Tone);

public readonly record struct ProxyStatusDisplay(string Text, SemanticTone Tone);

public readonly record struct AccountProxyDisplay(string Label, string Detail, SemanticTone Tone, bool HasProxyInfo);

/// <summary>
/// Today's quota use of one account for a list row: the fullest model as a 0 to 1 ratio, a short
/// label, how many models are used up, and one line per model for a tooltip.
/// </summary>
public readonly record struct DailyQuotaSummary(double Ratio, string Text, int ExhaustedCount, bool HasLimits, string Title);

/// <summary>How the client is linked to the active gateway, as input to <see cref="GatewayFormatters.DescribeHealth"/>.</summary>
public enum GatewayLinkState
{
    /// <summary>No gateway is selected, or the selected one was never connected or was disconnected on purpose.</summary>
    NotConnected,

    /// <summary>The first connection or handshake is in progress.</summary>
    Connecting,

    /// <summary>The connection dropped and the client is retrying.</summary>
    Reconnecting,

    /// <summary>Connected and authenticated.</summary>
    Connected,

    /// <summary>The last connection attempt failed, or the connection was lost for good.</summary>
    Unreachable,
}

/// <summary>Short gateway health label and its tone, as shown by the title bar pill.</summary>
public readonly record struct HealthDisplay(SemanticTone Tone, string Text);

/// <summary>
/// Cross-platform formatting, status classification, and calendar range helpers ported from
/// <c>webui/src/utils/*.ts</c> and archived <c>desktop/core/src/formatters.cpp</c>.
/// </summary>
public static class GatewayFormatters
{
    public const long IndefiniteUnixSeconds = 253402300800L;

    private static readonly Dictionary<string, LocalizedText> CooldownKinds = new(StringComparer.Ordinal)
    {
        ["auth"] = new("认证失败", "Authentication failed"),
        ["login_expired"] = new("登录失效", "Login expired"),
        ["permission"] = new("权限受限（403）", "Permission denied (403)"),
        ["403"] = new("权限受限（403）", "Permission denied (403)"),
        ["permission_temporary"] = new("临时 403", "Temporary 403"),
        ["terms_required"] = new("需同意条款", "Terms acceptance required"),
        ["rate_limit"] = new("限流", "Rate limited"),
        ["429"] = new("限流", "Rate limited"),
        ["rate_limit_minute"] = new("每分钟额度", "Per-minute quota"),
        ["rate_limit_day"] = new("每日额度", "Daily quota"),
        ["rate_limit_model"] = new("模型额度", "Model quota"),
        ["upstream_capacity"] = new("上游容量不足", "Upstream capacity exhausted"),
        ["account_unsupported"] = new("账号不受支持", "Account unsupported"),
        ["region_blocked"] = new("地区受限", "Region blocked"),
    };

    private static readonly Dictionary<string, LocalizedText> BackendNames = new(StringComparer.Ordinal)
    {
        ["auto"] = new("自动（Firefox）", "Auto (Firefox)"),
        ["camoufox"] = new("Camoufox", "Camoufox"),
        ["spidermonkey"] = new("SpiderMonkey", "SpiderMonkey"),
    };

    private static readonly Dictionary<string, string> TierNames = new(StringComparer.Ordinal)
    {
        ["free"] = "Free",
        ["plus"] = "Plus",
        ["pro"] = "Pro",
        ["ultra"] = "Ultra",
    };

    private static readonly Dictionary<string, LocalizedText> RequestStatuses = new(StringComparer.Ordinal)
    {
        ["queued"] = new("排队中", "Queued"),
        ["running"] = new("生成中", "Generating"),
        ["finishing"] = new("传输中", "Sending"),
        ["succeeded"] = new("成功", "Succeeded"),
        ["failed"] = new("失败", "Failed"),
        ["cancelled"] = new("已取消", "Cancelled"),
        ["interrupted"] = new("已中断", "Interrupted"),
    };

    private static readonly Dictionary<string, LocalizedText> CostReasons = new(StringComparer.Ordinal)
    {
        ["pending"] = new("等待请求结束", "Waiting for the request to finish"),
        ["missing_usage"] = new("缺少完整用量", "Usage incomplete"),
        ["invalid_usage"] = new("用量格式无效", "Invalid usage format"),
        ["inconsistent_usage"] = new("用量明细与总量不一致", "Usage details do not match the total"),
        ["incomplete_usage"] = new("本轮执行未完整结束", "This run did not finish"),
        ["missing_price"] = new("没有对应参考价格", "No reference price"),
        ["unsupported_charge_dimensions"] = new("包含尚不能完整估算的收费项目", "Includes charges that cannot be fully estimated yet"),
        ["unsupported_price_tier"] = new("暂不支持此价格阶梯", "Price tier not supported yet"),
        ["incomplete_attempts"] = new("部分轮次未完整计价", "Some runs are not fully priced"),
        ["service_interrupted"] = new("服务中断，用量可能不完整", "Service interrupted; usage may be incomplete"),
    };

    private static readonly Dictionary<string, LocalizedText> CostKinds = new(StringComparer.Ordinal)
    {
        ["input"] = new("非缓存输入", "Uncached input"),
        ["cache_read"] = new("缓存读取", "Cache read"),
        ["output"] = new("输出", "Output"),
        ["reasoning"] = new("思考", "Thinking"),
    };

    private static readonly Dictionary<string, LocalizedText> FinishReasons = new(StringComparer.Ordinal)
    {
        ["STOP"] = new("正常结束", "Finished normally"),
        ["MAX_TOKENS"] = new("达到输出上限", "Output limit reached"),
        ["SAFETY"] = new("上游内容拦截", "Blocked by the upstream content filter"),
        ["RECITATION"] = new("上游引用内容拦截", "Blocked by the upstream recitation filter"),
        ["BLOCKLIST"] = new("上游词表拦截", "Blocked by the upstream blocklist"),
        ["PROHIBITED_CONTENT"] = new("上游内容拦截", "Blocked by the upstream content filter"),
        ["SPII"] = new("上游隐私内容拦截", "Blocked by the upstream privacy filter"),
        ["IMAGE_SAFETY"] = new("上游图片内容拦截", "Image blocked by the upstream content filter"),
        ["IMAGE_PROHIBITED_CONTENT"] = new("上游图片内容拦截", "Image blocked by the upstream content filter"),
        ["IMAGE_RECITATION"] = new("上游图片引用拦截", "Image blocked by the upstream recitation filter"),
        ["LANGUAGE"] = new("不支持的语言", "Unsupported language"),
        ["MALFORMED_FUNCTION_CALL"] = new("工具调用格式错误", "Malformed tool call"),
        ["UNEXPECTED_TOOL_CALL"] = new("意外的工具调用", "Unexpected tool call"),
        ["TOO_MANY_TOOL_CALLS"] = new("工具调用次数过多", "Too many tool calls"),
        ["MISSING_THOUGHT_SIGNATURE"] = new("缺少思考签名", "Missing thought signature"),
        ["NO_IMAGE"] = new("未生成预期图片", "Expected image not generated"),
        ["IMAGE_OTHER"] = new("图片生成异常", "Image generation failed"),
        ["MALFORMED_RESPONSE"] = new("响应格式错误", "Malformed response"),
        ["PROMPT_FEEDBACK"] = new("提示词被上游拦截", "Prompt blocked upstream"),
        ["18"] = new("响应格式错误", "Malformed response"),
        ["19"] = new("上游内容拦截", "Blocked by the upstream content filter"),
        ["OTHER"] = new("其他结束原因", "Other finish reason"),
    };

    private static readonly Dictionary<string, LocalizedText> SettingNames = new(StringComparer.Ordinal)
    {
        ["temperature"] = new("温度", "Temperature"),
        ["topP"] = new("核采样概率", "Top P"),
        ["topK"] = new("采样候选数", "Top K"),
        ["candidateCount"] = new("候选回答数", "Candidate count"),
        ["maxOutputTokens"] = new("最大输出 Tokens", "Max output tokens"),
        ["seed"] = new("随机种子", "Seed"),
        ["presencePenalty"] = new("存在惩罚", "Presence penalty"),
        ["frequencyPenalty"] = new("频率惩罚", "Frequency penalty"),
        ["responseMimeType"] = new("输出格式", "Output format"),
        ["thinkingBudget"] = new("思考预算 Tokens", "Thinking budget tokens"),
        ["includeThoughts"] = new("显示思考", "Include thoughts"),
        ["thinkingLevel"] = new("思考等级", "Thinking level"),
    };

    private static readonly Dictionary<string, LocalizedText> SettingValues = new(StringComparer.Ordinal)
    {
        ["LOW"] = new("低", "Low"),
        ["MEDIUM"] = new("中", "Medium"),
        ["HIGH"] = new("高", "High"),
        ["XHIGH"] = new("超高", "Extra high"),
        ["MINIMAL"] = new("最低", "Minimal"),
        ["text/plain"] = new("文本", "Text"),
        ["application/json"] = new("JSON", "JSON"),
    };

    private static readonly Dictionary<string, LocalizedText> AttemptErrors = new(StringComparer.Ordinal)
    {
        ["permission_denied"] = new("权限错误", "permission error"),
        ["upstream_error"] = new("上游错误", "upstream error"),
        ["upstream_capacity"] = new("上游容量不足", "Upstream capacity exhausted"),
        ["cancelled"] = new("请求取消", "request cancelled"),
        ["client_disconnected"] = new("客户端断开", "client disconnected"),
        ["browser_incompatible"] = new("浏览器会话异常", "browser session error"),
        ["transient_rpc_route"] = new("上游路由异常", "upstream routing error"),
        ["upstream_no_content"] = new("上游未返回内容", "no content from upstream"),
        ["session_expired"] = new("会话过期", "session expired"),
        ["terms_required"] = new("需要同意条款", "terms acceptance required"),
        ["account_unsupported"] = new("账号不受支持", "account unsupported"),
        ["cookie_account_unsupported"] = new("账号不受支持", "account unsupported"),
        ["region_blocked"] = new("地区受限", "region blocked"),
        ["cookie_region_blocked"] = new("地区受限", "region blocked"),
        ["proxy_pool_exhausted"] = new("代理池无可用节点", "proxy pool exhausted"),
        ["proxy_check_in_progress"] = new("代理检查进行中", "proxy check in progress"),
        ["invalid_proxy_id"] = new("代理 ID 无效", "invalid proxy ID"),
        ["proxy_not_found"] = new("代理节点不存在", "proxy node not found"),
    };

    private static readonly Dictionary<string, LocalizedText> AttemptKinds = new(StringComparer.Ordinal)
    {
        ["initial"] = new("首轮", "First run"),
        ["retry"] = new("失败重试", "Retry after failure"),
        ["continuation"] = new("自动续接", "Auto continuation"),
        ["continuation_retry"] = new("续接重试", "Continuation retry"),
    };

    private static readonly Dictionary<string, LocalizedText> BrowserPhases = new(StringComparer.Ordinal)
    {
        ["idle"] = new("空闲", "Idle"),
        ["active"] = new("处理中", "Working"),
        ["browser_start"] = new("启动浏览器", "Starting the browser"),
        ["account_identity"] = new("确认账号身份", "Confirming the account identity"),
        ["bootstrap_prepare"] = new("引导：准备页面", "Bootstrap: preparing the page"),
        ["bootstrap_run"] = new("引导：运行", "Bootstrap: running"),
        ["bootstrap_capture"] = new("引导：捕获请求模板", "Bootstrap: capturing the request template"),
        ["bootstrap_finish"] = new("引导：收尾", "Bootstrap: finishing"),
        ["ready"] = new("就绪", "Ready"),
        ["snapshot_ticket"] = new("获取请求快照", "Getting a request snapshot"),
        ["request_authorization"] = new("请求授权", "Authorizing the request"),
        ["generation_upload"] = new("上传请求内容", "Uploading the request"),
        ["generation_start"] = new("开始生成", "Starting generation"),
        ["generation_read"] = new("读取生成输出", "Reading the output"),
        ["generation_complete"] = new("生成完成", "Generation complete"),
    };

    private static readonly Dictionary<string, (LocalizedText Text, SemanticTone Tone)> BrowserStatuses = new(StringComparer.Ordinal)
    {
        ["not_started"] = (new("未启动", "Not started"), SemanticTone.Neutral),
        ["closed"] = (new("已关闭", "Closed"), SemanticTone.Neutral),
        ["idle_closed"] = (new("空闲已回收", "Closed while idle"), SemanticTone.Neutral),
        ["busy"] = (new("忙碌", "Busy"), SemanticTone.Neutral),
        ["browser_ready"] = (new("浏览器已连接", "Browser connected"), SemanticTone.Neutral),
        ["account_ready"] = (new("账号已就绪", "Account ready"), SemanticTone.Neutral),
        ["gateway_ready"] = (new("适配器就绪", "Adapter ready"), SemanticTone.Success),
        ["bootstrap_snapshot_missing"] = (new("未找到快照服务", "Snapshot service not found"), SemanticTone.Critical),
        ["bootstrap_template_missing"] = (new("未捕获请求模板", "Request template not captured"), SemanticTone.Critical),
    };

    private static readonly Dictionary<string, LocalizedText> CookieRefreshLabels = new(StringComparer.Ordinal)
    {
        ["saved"] = new("已写回最新 Cookie", "Latest cookies saved"),
        ["unchanged"] = new("无变化", "No change"),
        ["failed"] = new("写回失败（沿用已保存的 Cookie）", "Saving failed (keeping the saved cookies)"),
        ["not_attempted"] = new("尚未执行", "Not run yet"),
    };

    private static readonly Dictionary<string, LocalizedText> ProxyModeLabels = new(StringComparer.Ordinal)
    {
        ["none"] = new("不使用代理", "No proxy"),
        ["direct"] = new("浏览器直连代理", "Browser connects to the proxy"),
        ["relay"] = new("本机转发代理", "Local relay to the proxy"),
    };

    private static readonly Dictionary<string, LocalizedText> ErrorReasons = new(StringComparer.Ordinal)
    {
        ["admin_disabled"] = new("后端未启用管理 API：请在 config.json 中设置 admin_key 后重启或执行 config reload。", "The admin API is not enabled on the backend: set admin_key in config.json, then restart or run config reload."),
        ["admin_http_disabled"] = new("后端已关闭网页与远程 HTTP 管理端口，仅允许本机 IPC 客户端管理。", "The backend has closed its web and remote HTTP admin port; only local IPC clients can manage it."),
        ["remote_admin_lockout"] = new("禁止在未确认的情况下通过远程连接关闭网页管理端口，以免导致远端管理失联。", "Closing the web admin port over a remote connection needs confirmation, so that remote management is not cut off."),
        ["acp_auth_failed"] = new("ACP 挑战应答认证失败：请检查管理密钥或系统时间偏差。", "ACP challenge-response authentication failed: check the admin key and the system clock."),
        ["admin_origin"] = new("后端拒绝了此来源：请把控制台地址加入 admin_origins，或改用同源代理方式访问。", "The backend rejected this origin: add the console address to admin_origins, or go through a same-origin proxy."),
        ["admin_authentication"] = new("管理密钥无效。", "Invalid admin key."),
        ["restart_required"] = new("配置中包含需要重启才能生效的变更。", "The configuration has changes that take effect after a restart."),
        ["queue_full"] = new("任务队列已满，请稍后再试。", "The task queue is full. Try again later."),
        ["operations_full"] = new("保留的维护任务过多，请稍后再试。", "Too many maintenance tasks are kept. Try again later."),
        ["no_available_account"] = new("没有可用的账号（均已禁用、过期或处于冷却中）。", "No account is available (all are disabled, expired or cooling down)."),
        ["account_not_found"] = new("账号不存在。", "The account does not exist."),
        ["operation_missing"] = new("任务不存在或已过期。", "The task does not exist or has expired."),
        ["log_truncated"] = new("日志文件已被截断，将从头重新读取。", "The log file was truncated; reading again from the start."),
        ["log_missing"] = new("日志源不存在。", "The log source does not exist."),
        ["identity_unverified"] = new("无法确认 Cookie 对应的账号身份。", "Could not confirm which account the cookies belong to."),
        ["cookie_not_authenticated"] = new("Cookie 未登录或已失效。", "The cookies are not signed in or have expired."),
        ["cookie_account_unsupported"] = new("当前 Google 账号不受 AI Studio 支持（例如部分受管 Workspace 账号或年龄受限账号）。", "This Google account is not supported by AI Studio (for example, some managed Workspace or age-restricted accounts)."),
        ["account_unsupported"] = new("该 Google 账号不受 AI Studio 支持。", "This Google account is not supported by AI Studio."),
        ["cookie_region_blocked"] = new("当前地区无法使用 AI Studio。", "AI Studio is not available in the current region."),
        ["region_blocked"] = new("当前地区或代理出口无法使用 AI Studio。", "AI Studio is not available in the current region or proxy exit."),
        ["proxy_pool_exhausted"] = new("代理池中没有可用节点（全部节点不健康或已禁用）。", "No proxy pool node is available (all nodes are unhealthy or disabled)."),
        ["proxy_check_in_progress"] = new("已有代理健康检查正在进行，请稍后再试。", "A proxy health check is already in progress. Try again shortly."),
        ["invalid_proxy_id"] = new("代理节点 ID 无效或不存在。", "The proxy node ID is invalid or does not exist."),
        ["proxy_not_found"] = new("未找到指定的代理节点。", "The specified proxy node was not found."),
        ["cookie_terms_required"] = new("AI Studio 要求该账号同意条款，ais2api 只会自动继续欢迎对话框：请先用此账号在普通浏览器中登录 AI Studio 并同意，再重新导入。", "AI Studio requires this account to accept its terms, and ais2api only continues the welcome dialog automatically: sign in to AI Studio with this account in a regular browser and accept, then import again."),
        ["terms_required"] = new("AI Studio 要求该账号同意条款，ais2api 只会自动继续欢迎对话框：请用此账号在普通浏览器中登录 AI Studio 并同意，然后清除该账号的冷却。", "AI Studio requires this account to accept its terms, and ais2api only continues the welcome dialog automatically: sign in to AI Studio with this account in a regular browser and accept, then clear the account's cooldown."),
        ["cookie_browser_not_configured"] = new("导入需要已配置的浏览器，请运行 ais2api doctor 检查。", "Importing needs a configured browser. Run ais2api doctor to check."),
        ["cookie_browser_launch"] = new("导入用浏览器启动失败，请运行 ais2api doctor 检查。", "The browser for importing failed to start. Run ais2api doctor to check."),
        ["cookie_browser_timeout"] = new("与浏览器通信超时，请检查浏览器及网络。", "Talking to the browser timed out. Check the browser and the network."),
        ["cookie_import_limit"] = new("导入内容超出数量或大小限制。", "The import exceeds the count or size limit."),
        ["invalid_credentials"] = new("导入内容格式无效。", "The import has an invalid format."),
        ["memory_budget"] = new("后端请求内存预算已耗尽，请稍后再试。", "The backend's request memory budget is used up. Try again later."),
        ["backend_unreachable"] = new("代理无法连接到 ais2api 后端。", "The proxy cannot reach the ais2api backend."),
        ["keys_managed_in_config"] = new("该密钥由配置文件管理。", "This key is managed in the configuration file."),
        ["admin_password_change_required"] = new("当前仍在使用默认管理密码，请先修改密码。", "The default admin password is still in use. Change the password first."),
        ["admin_default_password_remote"] = new("默认管理密码 admin 只能在本机或局域网内使用。请在本机或局域网内登录并修改密码，或在 config.json 中直接设置 admin_key。", "The default admin password admin only works on this computer or the local network. Sign in from there and change the password, or set admin_key in config.json."),
        ["admin_password_invalid"] = new("新密码不符合要求：需 8–4096 个可见 ASCII 字符（不含空格），且不能是 admin 或与当前密码相同。", "The new password does not meet the requirements: 8–4096 visible ASCII characters without spaces, not admin, and different from the current password."),
        ["invalid_password"] = new("请求格式无效：只需提供新密码。", "Invalid request: only the new password is needed."),
        ["upstream_capacity"] = new("上游容量不足", "Upstream capacity exhausted"),
    };

    private static readonly Dictionary<string, LocalizedText> EventLabels = new(StringComparer.Ordinal)
    {
        ["listening"] = new("服务开始监听", "Service listening"),
        ["stopped"] = new("服务已停止", "Service stopped"),
        ["http_request"] = new("HTTP 请求", "HTTP request"),
        ["config_saved"] = new("配置已保存", "Configuration saved"),
        ["admin_password_changed"] = new("管理密码已修改", "Admin password changed"),
        ["maintenance_started"] = new("维护任务开始", "Maintenance task started"),
        ["maintenance_done"] = new("维护任务完成", "Maintenance task finished"),
        ["maintenance_failed"] = new("维护任务失败", "Maintenance task failed"),
        ["model_discovery_scheduled"] = new("已调度模型列表刷新", "Model discovery scheduled"),
        ["model_discovery_not_scheduled"] = new("未调度模型列表刷新", "Model discovery not scheduled"),
        ["request_history_error"] = new("请求历史记录异常", "Request history error"),
        ["journal_rotated"] = new("事件日志已轮转", "Event journal rotated"),
        ["debug_logging_changed"] = new("调试日志状态变更", "Debug logging changed"),
        ["generation"] = new("生成完成", "Generation finished"),
        ["generation_attempt"] = new("生成尝试", "Generation attempt"),
        ["generation_attempt_failed"] = new("生成尝试失败", "Generation attempt failed"),
        ["generation_stream_terminal"] = new("流式生成终态", "Stream generation terminal"),
        ["generation_continuation"] = new("自动续接生成", "Generation continuation"),
        ["generation_continuation_retry"] = new("续接重试", "Continuation retry"),
        ["generation_parameters_ignored"] = new("已忽略不支持的参数", "Unsupported parameters ignored"),
        ["output_budget_exceeded"] = new("超出输出预算", "Output budget exceeded"),
        ["upstream_fields_ignored"] = new("已忽略上游不支持的字段", "Unsupported upstream fields ignored"),
        ["anthropic_parts_dropped"] = new("已丢弃不兼容的 Anthropic 内容段", "Incompatible Anthropic parts dropped"),
        ["account_failure"] = new("账号失败并冷却", "Account failed and is cooling down"),
        ["upstream_congestion"] = new("上游模型拥塞，已免除误冷却", "Upstream model congestion; skipped cooldown"),
        ["upstream_retry"] = new("上游退避重试", "Upstream backoff retry"),
        ["cooldown_probe"] = new("冷却探针放行", "Cooldown probe admitted"),
        ["tier_skip"] = new("跳过不匹配的账号层级", "Skipped mismatched account tier"),
        ["session_recovery"] = new("会话就地恢复后重试", "Session recovered in place, retrying"),
        ["browser_failure"] = new("浏览器适配失败", "Browser adapter failed"),
        ["browser_recycled"] = new("浏览器已回收", "Browser recycled"),
        ["browser_idle_released"] = new("空闲浏览器已释放", "Idle browser released"),
        ["template_refresh"] = new("模板刷新", "Template refreshed"),
        ["backend_switch"] = new("自动切换后端", "Backend switched automatically"),
        ["backend_deprecated"] = new("仍在使用已弃用的浏览器后端", "A deprecated browser backend is still in use"),
        ["backend_migrated"] = new("后端配置已迁移", "Backend configuration migrated"),
        ["spidermonkey_vm"] = new("SpiderMonkey 虚拟机", "SpiderMonkey VM"),
        ["spidermonkey_vm_refresh_timeout"] = new("SpiderMonkey 虚拟机刷新超时", "SpiderMonkey VM refresh timed out"),
        ["spidermonkey_redirect"] = new("SpiderMonkey 页面重定向", "SpiderMonkey redirect"),
        ["spidermonkey_interpreter"] = new("SpiderMonkey 解释器", "SpiderMonkey interpreter"),
        ["spidermonkey_identity"] = new("SpiderMonkey 浏览器身份", "SpiderMonkey identity"),
        ["camoufox_identity"] = new("Camoufox 浏览器身份", "Camoufox identity"),
        ["camoufox_properties_dropped"] = new("Camoufox 属性已过滤", "Camoufox properties dropped"),
        ["cookie_import"] = new("Cookie 导入", "Cookie import"),
        ["cookie_import_failed"] = new("Cookie 导入失败", "Cookie import failed"),
        ["setup_stage"] = new("安装阶段", "Setup stage"),
        ["setup_download"] = new("安装下载", "Setup download"),
        ["runtime_leftovers_removed"] = new("已清理残留的临时目录", "Leftover temporary directories removed"),
    };

    private static readonly Dictionary<string, LocalizedText> DecisionActions = new(StringComparer.Ordinal)
    {
        ["retry"] = new("重试", "retry"),
        ["retry_same"] = new("同账号重试", "retry same account"),
        ["switch_account"] = new("切换账号", "switch account"),
        ["cool_and_switch"] = new("冷却并切换账号", "cool down and switch account"),
        ["cooldown"] = new("冷却账号", "cooldown account"),
        ["abort"] = new("中止", "abort"),
        ["fail"] = new("返回失败", "fail"),
        ["cancelled"] = new("已取消", "cancelled"),
        ["session_rebuild"] = new("重建会话", "rebuild session"),
        ["rebuild_session"] = new("重建会话", "rebuild session"),
        ["refresh_template"] = new("刷新模板", "refresh template"),
        ["browser_restart"] = new("重启浏览器", "restart browser"),
        ["restart_browser"] = new("重启浏览器", "restart browser"),
        ["backend_switch"] = new("切换后端", "switch backend"),
        ["tier_skip"] = new("跳过不匹配层级", "skip mismatched tier"),
        ["backoff"] = new("退避重试", "backoff retry"),
    };

    private static readonly Dictionary<string, (LocalizedText Label, LocalizedText Hint)> BackendEvents = new(StringComparer.Ordinal)
    {
        ["permission_denied"] = (new("403（Code 7）", "403 (Code 7)"), new(
            "上游以 permission_denied 拒绝了生成，包括随后被就地重建救回的",
            "Upstream refused generation with permission_denied, including attempts later rescued by an in-place rebuild")),
        ["login_redirect"] = (new("跳转登录页", "Redirected to sign-in"), new(
            "页面被重定向到 Google 登录，Cookie 可能已失效",
            "The page was redirected to Google sign-in; the cookies may have expired")),
        ["auth_cooldown"] = (new("认证冷却", "Authentication cooldown"), new(
            "账号因认证失败进入冷却",
            "The account is cooling down after an authentication failure")),
        ["permission_cooldown"] = (new("403 冷却", "403 cooldown"), new(
            "账号因重复的 403 进入冷却",
            "The account is cooling down after repeated 403s")),
        ["login_expired"] = (new("登录失效", "Login expired"), new(
            "账号被标记为需要重新登录",
            "The account was marked as needing to sign in again")),
        ["terms_required"] = (new("需要同意条款", "Terms acceptance required"), new(
            "AI Studio 要求账号同意条款；ais2api 只会自动继续欢迎对话框",
            "AI Studio requires the account to accept its terms; ais2api only continues the welcome dialog automatically")),
        ["session_rebuild"] = (new("就地重建会话", "Session rebuilt in place"), new(
            "失败后在同一浏览器内重建页面会话",
            "After a failure, the page session was rebuilt in the same browser")),
        ["browser_restart"] = (new("重启浏览器", "Browser restarted"), new(
            "失败后重启了整个浏览器进程",
            "After a failure, the whole browser process was restarted")),
        ["backend_switch"] = (new("自动切换后端", "Backend switched automatically"), new(
            "自动后端账号在就地重建会话后仍遇 403，已临时切换到另一 Firefox 后端 6 小时",
            "An account on the auto backend still hit 403 after an in-place session rebuild, so it switched to the other Firefox backend for 6 hours")),
    };

    public static string ToneName(SemanticTone tone) => tone switch
    {
        SemanticTone.Success => "success",
        SemanticTone.Caution => "caution",
        SemanticTone.Critical => "critical",
        _ => "neutral",
    };

    public static string FormatNumber(long value) =>
        value.ToString("#,0", CultureInfo.InvariantCulture);

    public static string FormatNumber(long? value) =>
        value.HasValue ? FormatNumber(value.Value) : "—";

    public static string FormatCompact(long value)
    {
        if (value is > -10000 and < 10000)
        {
            return FormatNumber(value);
        }

        bool neg = value < 0;
        double absVal = neg
            ? (double)((ulong)(-(value + 1)) + 1UL)
            : value;

        // Chinese groups by ten thousands (万, 亿, 万亿), English by thousands (K, M, B, T).
        bool english = Locale.IsEnglish;
        (double Divisor, string Suffix)[] tiers = english
            ? [(1e12, "T"), (1e9, "B"), (1e6, "M"), (1e3, "K")]
            : [(1e12, "万亿"), (1e8, "亿"), (1e4, "万")]; // i18n-ok: Chinese-only units
        double rollover = english ? 1000.0 : 10000.0;

        int idx = 0;
        while (idx < tiers.Length - 1 && absVal < tiers[idx].Divisor)
        {
            idx++;
        }

        double scaled = Math.Round((absVal / tiers[idx].Divisor) * 10.0, MidpointRounding.AwayFromZero) / 10.0;
        if (scaled >= rollover && idx > 0)
        {
            idx--;
            scaled = Math.Round((absVal / tiers[idx].Divisor) * 10.0, MidpointRounding.AwayFromZero) / 10.0;
        }

        long roundedTenths = (long)Math.Round(scaled * 10.0, MidpointRounding.AwayFromZero);
        string num = roundedTenths % 10 == 0
            ? (roundedTenths / 10).ToString(CultureInfo.InvariantCulture)
            : (roundedTenths / 10.0).ToString("0.0", CultureInfo.InvariantCulture);

        return (neg ? "-" : string.Empty) + num + tiers[idx].Suffix;
    }

    public static string FormatCompact(long? value) =>
        value.HasValue ? FormatCompact(value.Value) : "—";

    public static string FormatBytes(ulong bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024.0 && unit < units.Length - 1)
        {
            value /= 1024.0;
            unit++;
        }

        if (unit == 0)
        {
            return $"{bytes.ToString(CultureInfo.InvariantCulture)} B";
        }

        string fmt = value < 10.0 ? "0.00" : "0.0";
        return $"{value.ToString(fmt, CultureInfo.InvariantCulture)} {units[unit]}";
    }

    public static string FormatBytes(ulong? bytes) =>
        bytes.HasValue ? FormatBytes(bytes.Value) : "—";

    public static string FormatDuration(long seconds)
    {
        long s = Math.Max(0, seconds);
        long d = s / 86400;
        long h = (s % 86400) / 3600;
        long m = (s % 3600) / 60;
        if (d > 0)
        {
            return Locale.T($"{d} 天 {h} 小时", $"{d}d {h}h");
        }

        if (h > 0)
        {
            return Locale.T($"{h} 小时 {m} 分", $"{h}h {m}m");
        }

        if (m > 0)
        {
            return Locale.T($"{m} 分 {s % 60} 秒", $"{m}m {s % 60}s");
        }

        return Locale.T($"{s} 秒", $"{s}s");
    }

    public static string FormatDuration(long? seconds) =>
        seconds.HasValue ? FormatDuration(seconds.Value) : "—";

    public static bool IsIndefinite(long unixSeconds) => unixSeconds >= IndefiniteUnixSeconds;

    public static string FormatTimestamp(long? unixSeconds, TimeZoneInfo? timeZone = null)
    {
        if (!unixSeconds.HasValue || unixSeconds.Value == 0)
        {
            return "—";
        }

        if (IsIndefinite(unixSeconds.Value))
        {
            return Locale.T("无限期", "Indefinite");
        }

        if (unixSeconds.Value < 0)
        {
            return "—";
        }

        try
        {
            DateTimeOffset dto = DateTimeOffset.FromUnixTimeSeconds(unixSeconds.Value);
            DateTimeOffset local = TimeZoneInfo.ConvertTime(dto, timeZone ?? TimeZoneInfo.Local);
            return local.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        catch
        {
            return "—";
        }
    }

    public static string FormatTime(long? unixSeconds, TimeZoneInfo? timeZone = null)
    {
        if (!unixSeconds.HasValue || unixSeconds.Value == 0)
        {
            return "—";
        }

        if (IsIndefinite(unixSeconds.Value))
        {
            return Locale.T("无限期", "Indefinite");
        }

        if (unixSeconds.Value < 0)
        {
            return "—";
        }

        try
        {
            DateTimeOffset dto = DateTimeOffset.FromUnixTimeSeconds(unixSeconds.Value);
            DateTimeOffset local = TimeZoneInfo.ConvertTime(dto, timeZone ?? TimeZoneInfo.Local);
            return local.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }
        catch
        {
            return "—";
        }
    }

    public static string FormatRelative(long? unixSeconds, double? nowSeconds = null)
    {
        if (!unixSeconds.HasValue || unixSeconds.Value == 0)
        {
            return "—";
        }

        if (IsIndefinite(unixSeconds.Value))
        {
            return Locale.T("无限期", "Indefinite");
        }

        double now = nowSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        double diff = unixSeconds.Value - now;
        double absDiff = Math.Abs(diff);
        (double unitSeconds, string zhUnit, string enUnit) = absDiff switch
        {
            < 60.0 => (1.0, "秒", "second"),
            < 3600.0 => (60.0, "分钟", "minute"),
            < 86400.0 => (3600.0, "小时", "hour"),
            _ => (86400.0, "天", "day"),
        };
        long amount = (long)Math.Floor(absDiff / unitSeconds + 0.5);
        string en = Locale.Plural(amount, enUnit);
        return diff >= 0.0
            ? Locale.T($"{amount} {zhUnit}后", $"in {en}")
            : Locale.T($"{amount} {zhUnit}前", $"{en} ago");
    }

    public static double Percent(double value, double total) => total > 0.0 ? value / total : 0.0;

    public static string FormatPercent(double ratio)
    {
        if (ratio == 0.0)
        {
            return "0%";
        }

        return ratio >= 0.995
            ? $"{(ratio * 100.0).ToString("0", CultureInfo.InvariantCulture)}%"
            : $"{(ratio * 100.0).ToString("0.0", CultureInfo.InvariantCulture)}%";
    }

    public static string ModelId(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return string.Empty;
        }

        const string prefix = "models/";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name;
    }

    public static TokenUsageTotals ComputeUsageTotals(IReadOnlyDictionary<string, long>? usage)
    {
        if (usage is null || usage.Count == 0)
        {
            return default;
        }

        long Read(string key) => usage.TryGetValue(key, out long val) ? val : 0;

        long prompt = Read("promptTokenCount");
        if (prompt == 0) prompt = Read("prompt_tokens");
        if (prompt == 0) prompt = Read("input_tokens");

        long output = Read("candidatesTokenCount");
        if (output == 0) output = Read("completion_tokens");
        if (output == 0) output = Read("output_tokens");

        long thoughts = Read("thoughtsTokenCount");

        long total = Read("totalTokenCount");
        if (total == 0) total = Read("total_tokens");
        if (total == 0) total = prompt + output + Read("toolUsePromptTokenCount");

        return new TokenUsageTotals(prompt, output, thoughts, total);
    }

    public static TokenUsageTotals ComputeUsageTotals(IReadOnlyDictionary<string, JsonElement>? usage)
    {
        if (usage is null || usage.Count == 0)
        {
            return default;
        }

        var map = new Dictionary<string, long>(usage.Count, StringComparer.Ordinal);
        foreach ((string key, JsonElement el) in usage)
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v))
            {
                map[key] = v;
            }
        }

        return ComputeUsageTotals(map);
    }

    public static List<CooldownDto> ActiveCooldowns(AccountDto account, long? atUnixSeconds = null)
    {
        long at = atUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var result = new List<CooldownDto>();
        if (account.Failures is null)
        {
            return result;
        }

        foreach (CooldownDto f in account.Failures)
        {
            if (f.Until > at)
            {
                result.Add(f);
            }
        }

        return result;
    }

    public static AccountStateDisplay GetAccountState(AccountDto account, long? atUnixSeconds = null)
    {
        if (account.Disabled)
        {
            return new AccountStateDisplay(SemanticTone.Neutral, Locale.T("已禁用", "Disabled"), "person_prohibited", false);
        }

        if (account.Expired)
        {
            return new AccountStateDisplay(SemanticTone.Critical, Locale.T("登录过期", "Login expired"), "error_circle", false);
        }

        List<CooldownDto> cooling = ActiveCooldowns(account, atUnixSeconds);
        CooldownDto? global = cooling.FirstOrDefault(static f => f.Model == "*");
        if (global is not null && IsIndefinite(global.Until))
        {
            return new AccountStateDisplay(SemanticTone.Critical, Locale.T("权限受限", "Permission denied"), "person_prohibited", false);
        }

        if (global is not null && string.Equals(global.Kind, "terms_required", StringComparison.Ordinal))
        {
            return new AccountStateDisplay(SemanticTone.Critical, Locale.T("需同意条款", "Terms required"), "error_circle", false);
        }

        if (global is not null)
        {
            return new AccountStateDisplay(SemanticTone.Caution, Locale.T("冷却中", "Cooling down"), "timer", false);
        }

        if (cooling.Count > 0)
        {
            return new AccountStateDisplay(
                SemanticTone.Caution,
                Locale.T($"{cooling.Count} 个模型冷却", $"{Locale.Plural(cooling.Count, "model")} cooling down"),
                "timer",
                true);
        }

        return new AccountStateDisplay(SemanticTone.Success, Locale.T("可用", "Available"), "checkmark_circle", true);
    }

    public static string BackendLabel(string? backend)
    {
        if (string.IsNullOrEmpty(backend))
        {
            return "—";
        }

        return BackendNames.TryGetValue(backend, out LocalizedText label) ? label.Value : backend;
    }

    public static AccountBackendSummary GetAccountBackendSummary(AccountDto account, long? atUnixSeconds = null)
    {
        if (string.IsNullOrEmpty(account.Backend))
        {
            return new AccountBackendSummary("—", string.Empty);
        }

        long at = atUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string stored = BackendLabel(account.Backend);
        if (!string.Equals(account.Backend, "auto", StringComparison.Ordinal) ||
            string.IsNullOrEmpty(account.EffectiveBackend))
        {
            return new AccountBackendSummary(stored, Locale.T($"浏览器后端：{stored}", $"Browser backend: {stored}"));
        }

        string active = BackendLabel(account.EffectiveBackend);
        if (account.BackendSwitchedUntil.HasValue && account.BackendSwitchedUntil.Value > at)
        {
            return new AccountBackendSummary(
                $"{stored} → {active}",
                Locale.T($"浏览器后端：{stored}（已临时切换至 {active}）", $"Browser backend: {stored} (temporarily switched to {active})"));
        }

        return new AccountBackendSummary(
            Locale.T($"{stored}（{active}）", $"{stored} ({active})"),
            Locale.T($"浏览器后端：{stored}，当前生效：{active}", $"Browser backend: {stored}, in effect: {active}"));
    }

    public static TierBadgeDisplay GetTierBadge(AccountDto account)
    {
        if (!string.IsNullOrEmpty(account.BenefitTier) &&
            TierNames.TryGetValue(account.BenefitTier, out string? name))
        {
            string note = string.Equals(account.BenefitTier, "plus", StringComparison.Ordinal)
                ? Locale.T("；额度与 Free 相同", "; same quota as Free")
                : string.Empty;
            return new TierBadgeDisplay(name, true, Locale.T($"Google AI 订阅等级：{name}{note}", $"Google AI plan: {name}{note}"));
        }

        return new TierBadgeDisplay(
            Locale.T("等级未知", "Unknown plan"),
            false,
            Locale.T("订阅等级尚未确认：账号被使用或检测一次后显示", "Plan not confirmed yet: shown after the account is used or checked once"));
    }

    /// <summary>Token counts in ten thousands (万) in Chinese; in English the compact K/M form.</summary>
    public static string FormatTokensWan(long tokens)
    {
        if (tokens < 10000)
        {
            return FormatNumber(tokens);
        }

        if (Locale.IsEnglish)
        {
            return FormatCompact(tokens);
        }

        long tenths = (tokens + 500) / 1000;
        long whole = tenths / 10;
        long frac = tenths % 10;
        return frac == 0
            ? $"{FormatNumber(whole)} 万" // i18n-ok: Chinese-only unit
            : $"{FormatNumber(whole)}.{frac.ToString(CultureInfo.InvariantCulture)} 万"; // i18n-ok: Chinese-only unit
    }

    public static string QuotaRequestsCell(long used, long? limit) =>
        limit is > 0
            ? $"{FormatNumber(used)} / {FormatNumber(limit.Value)}"
            : FormatNumber(used);

    public static string QuotaTokensCell(long used, long? limit) =>
        limit is > 0
            ? $"{FormatTokensWan(used)} / {FormatTokensWan(limit.Value)}"
            : FormatTokensWan(used);

    public static List<DailyUsageDto> ExhaustedModels(AccountDto account)
    {
        if (account.DailyUsage is null)
        {
            return [];
        }

        return account.DailyUsage.Where(static r => r.Exhausted).ToList();
    }

    public static string QuotaResetText(long? resetsAt, long? atUnixSeconds = null, TimeZoneInfo? timeZone = null)
    {
        if (!resetsAt.HasValue || resetsAt.Value <= 0)
        {
            return string.Empty;
        }

        long at = atUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string when = FormatTimestamp(resetsAt.Value, timeZone);
        string relative = FormatRelative(resetsAt.Value, at);
        return Locale.T($"下次重置 {when}（{relative}）", $"Resets {when} ({relative})");
    }

    public static string QuotaProblem(QuotaStatusDto? status, string? requestError = null)
    {
        if (!string.IsNullOrEmpty(requestError))
        {
            return requestError;
        }

        if (status is null)
        {
            return string.Empty;
        }

        if (!string.IsNullOrEmpty(status.Error))
        {
            return status.Error;
        }

        return status.Source?.Error ?? string.Empty;
    }

    public static long? ParseIso8601Unix(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            iso,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset dto)
            ? dto.ToUnixTimeSeconds()
            : null;
    }

    public static string QuotaSourceText(QuotaStatusDto? status, TimeZoneInfo? timeZone = null)
    {
        if (status?.Source is not QuotaSourceDto src)
        {
            return Locale.T("正在读取额度数据…", "Reading quota data…");
        }

        string versionPart = Locale.T("暂无额度数据", "No quota data");
        if (!string.IsNullOrEmpty(src.PublishedAt))
        {
            long? pubSec = ParseIso8601Unix(src.PublishedAt);
            string version = pubSec.HasValue ? FormatTimestamp(pubSec.Value, timeZone) : src.PublishedAt;
            versionPart = Locale.T($"数据版本 {version}", $"Data version {version}");
        }

        string modelsPart = Locale.T($"{FormatNumber(src.Models)} 个模型", Locale.Plural(src.Models, "model"));
        string fetched = FormatTimestamp(src.FetchedAt, timeZone);
        string originPart = src.Embedded
            ? Locale.T("内置快照", "Built-in snapshot")
            : Locale.T($"GitHub 获取于 {fetched}", $"Fetched from GitHub {fetched}");
        string attempted = FormatTimestamp(src.AttemptedAt, timeZone);
        string checkPart = src.AttemptedAt > 0
            ? Locale.T($"上次检查 {attempted}", $"Last checked {attempted}")
            : Locale.T("尚未联网检查", "Not checked online yet");

        return $"{versionPart} · {modelsPart} · {originPart} · {checkPart}";
    }

    public static string CooldownReason(string? kind)
    {
        if (string.IsNullOrEmpty(kind))
        {
            return "—";
        }

        return CooldownKinds.TryGetValue(kind, out LocalizedText label) ? label.Value : kind;
    }

    public static string AccountLabel(AccountDto? account, string? fallbackId = null)
    {
        if (account is not null)
        {
            if (!string.IsNullOrEmpty(account.Name)) return account.Name;
            if (!string.IsNullOrEmpty(account.Email)) return account.Email;
            return account.Id;
        }

        return string.IsNullOrEmpty(fallbackId) ? "—" : fallbackId;
    }

    public static string UsageRangeLabel(UsageRange range) => range switch
    {
        UsageRange.Today => Locale.T("今天", "Today"),
        UsageRange.Yesterday => Locale.T("昨天", "Yesterday"),
        UsageRange.Week => Locale.T("近 7 天", "Last 7 days"),
        UsageRange.Month => Locale.T("本月", "This month"),
        UsageRange.Custom => Locale.T("自定义", "Custom"),
        _ => Locale.T("累计", "All time"),
    };

    public static string UsageRangeKey(UsageRange range) => range switch
    {
        UsageRange.Today => "today",
        UsageRange.Yesterday => "yesterday",
        UsageRange.Week => "week",
        UsageRange.Month => "month",
        UsageRange.Custom => "custom",
        _ => "all",
    };

    public static string EndpointLabel(string? endpoint) => endpoint switch
    {
        null or "" => "—",
        "chat_completions" => "Chat Completions",
        "responses" => "Responses",
        "messages" => "Anthropic Messages",
        "gemini" => "Gemini",
        _ => endpoint,
    };

    public static bool IsActiveRequest(string? status) =>
        status is "queued" or "running" or "finishing";

    public static string RequestStatusLabel(string? status, string? error = null)
    {
        if (string.Equals(status, "failed", StringComparison.Ordinal) &&
            string.Equals(error, "content_filter", StringComparison.Ordinal))
        {
            return Locale.T("失败 · 上游内容拦截", "Failed · blocked by the upstream content filter");
        }

        if (!string.IsNullOrEmpty(status) && RequestStatuses.TryGetValue(status, out LocalizedText label))
        {
            return label.Value;
        }

        return status ?? string.Empty;
    }

    public static string RequestStatusLabel(RequestRecordDto record) =>
        RequestStatusLabel(record.Status, record.Error);

    public static string RequestStatusLabel(RequestDetailDto detail) =>
        RequestStatusLabel(detail.Status, detail.Error);

    public static string FormatDollars(long? nano)
    {
        if (!nano.HasValue)
        {
            return Locale.T("未完整计价", "Not fully priced");
        }

        if (nano.Value == 0)
        {
            return "$0";
        }

        return "$" + FormatScaledDecimal(nano.Value, 1_000_000_000L, 9);
    }

    public static string FormatRateDollars(long? pico)
    {
        if (!pico.HasValue)
        {
            return Locale.T("缺价", "No price");
        }

        return "$" + FormatScaledDecimal(pico.Value, 1_000_000L, 6) + Locale.T(" / 百万 Tokens", " / 1M tokens");
    }

    public static string CostReasonLabel(string? reason) =>
        !string.IsNullOrEmpty(reason) && CostReasons.TryGetValue(reason, out LocalizedText label) ? label.Value : reason ?? string.Empty;

    public static string CostKindLabel(string? kind) =>
        !string.IsNullOrEmpty(kind) && CostKinds.TryGetValue(kind, out LocalizedText label) ? label.Value : kind ?? string.Empty;

    public static string FinishLabel(string? reason) =>
        !string.IsNullOrEmpty(reason) && FinishReasons.TryGetValue(reason, out LocalizedText label) ? label.Value : reason ?? string.Empty;

    public static string EstimateDollars(RequestEstimateDto cost)
    {
        if (string.Equals(cost.Status, "priced", StringComparison.Ordinal))
        {
            return FormatDollars(cost.AmountNano);
        }

        if (!cost.KnownAmountNano.HasValue)
        {
            return Locale.T("暂无可估算金额", "No estimate available");
        }

        return Locale.T("已知 ", "Known ") + FormatDollars(cost.KnownAmountNano);
    }

    public static string EstimateCoverage(RequestEstimateDto cost)
    {
        if (string.Equals(cost.Status, "priced", StringComparison.Ordinal))
        {
            return Locale.T("完整计价", "Fully priced");
        }

        if (!cost.KnownAmountNano.HasValue)
        {
            return CostReasonLabel(cost.Reason);
        }

        if (cost.UnpricedAttempts > 0)
        {
            return Locale.T(
                $"部分计价 · {FormatNumber(cost.UnpricedAttempts)} 轮未完整计价",
                $"Partially priced · {Locale.Plural(cost.UnpricedAttempts, "run")} not fully priced");
        }

        string reason = CostReasonLabel(cost.Reason);
        return Locale.T($"部分计价 · {reason}", $"Partially priced · {reason}");
    }

    public static string PricingCoverage(UsageTotalDto total)
    {
        string full = FormatNumber(total.Priced);
        string partial = FormatNumber(total.PartiallyPriced);
        string unknown = FormatNumber(total.Unpriced - total.PartiallyPriced);
        return Locale.T($"完整 {full} 次 · 部分 {partial} 次 · 未知 {unknown} 次", $"Full {full} · partial {partial} · unknown {unknown}");
    }

    public static List<SettingDisplayItem> FormatGenerationSettings(IReadOnlyDictionary<string, JsonElement> settings)
    {
        var items = new List<SettingDisplayItem>();
        foreach ((string key, JsonElement value) in settings)
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty nested in value.EnumerateObject())
                {
                    items.Add(new SettingDisplayItem(
                        $"{key}.{nested.Name}",
                        SettingLabelFor(nested.Name),
                        FormatSettingScalar(nested.Value)));
                }
            }
            else
            {
                items.Add(new SettingDisplayItem(key, SettingLabelFor(key), FormatSettingScalar(value)));
            }
        }

        return items;
    }

    public static string AttemptLabel(string? kind, int index)
    {
        if (!string.IsNullOrEmpty(kind))
        {
            string mapped = AttemptKinds.TryGetValue(kind, out LocalizedText label) ? label.Value : kind;
            return Locale.T($"第 {index + 1} 次执行 · {mapped}", $"Run {index + 1} · {mapped}");
        }

        return Locale.T($"尝试 {index + 1}", $"Attempt {index + 1}");
    }

    public static string AttemptsSummary(IReadOnlyList<RequestAttemptDto> attempts)
    {
        bool hasKind = false;
        int retries = 0;
        int continuations = 0;
        int continuationRetries = 0;

        foreach (RequestAttemptDto attempt in attempts)
        {
            if (!string.IsNullOrEmpty(attempt.Kind))
            {
                hasKind = true;
                switch (attempt.Kind)
                {
                    case "retry": retries++; break;
                    case "continuation": continuations++; break;
                    case "continuation_retry": continuationRetries++; break;
                }
            }
        }

        if (hasKind)
        {
            var sb = new StringBuilder();
            sb.Append(Locale.T($"共 {attempts.Count} 次执行", Locale.Plural(attempts.Count, "run")));
            if (retries > 0) sb.Append(Locale.T($" · {retries} 次失败重试", $" · {Locale.Plural(retries, "retry", "retries")}"));
            if (continuations > 0) sb.Append(Locale.T($" · {continuations} 次自动续接", $" · {Locale.Plural(continuations, "auto continuation")}"));
            if (continuationRetries > 0) sb.Append(Locale.T($" · {continuationRetries} 次续接重试", $" · {Locale.Plural(continuationRetries, "continuation retry", "continuation retries")}"));
            return sb.ToString();
        }

        var legacy = new StringBuilder();
        legacy.Append(Locale.T($"共 {attempts.Count} 次尝试", Locale.Plural(attempts.Count, "attempt")));
        if (attempts.Count > 1 && !string.IsNullOrEmpty(attempts[0].Error))
        {
            string mapped = AttemptErrors.TryGetValue(attempts[0].Error, out LocalizedText errLabel)
                ? errLabel.Value
                : attempts[0].Error;
            legacy.Append(Locale.T($" · 首次{mapped}，随后再次执行", $" · first: {mapped}, then ran again"));
        }

        return legacy.ToString();
    }

    /// <summary>
    /// Computes local-calendar half-open bounds <c>[from_ms, to_ms)</c> in Unix milliseconds,
    /// accurately accounting for 23-hour spring-forward and 25-hour fall-back DST days.
    /// </summary>
    public static UsageBounds ComputeUsageBounds(
        UsageRange range,
        DateOnly? nowLocalDate = null,
        TimeZoneInfo? timeZone = null,
        string? start = null,
        string? end = null)
    {
        if (range == UsageRange.All)
        {
            return default;
        }

        TimeZoneInfo tz = timeZone ?? TimeZoneInfo.Local;
        DateOnly today = nowLocalDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz));

        long fromMs;
        long toMs;

        switch (range)
        {
            case UsageRange.Today:
                fromMs = LocalMidnightUnixMs(today, tz);
                toMs = LocalMidnightUnixMs(today.AddDays(1), tz);
                break;

            case UsageRange.Yesterday:
                fromMs = LocalMidnightUnixMs(today.AddDays(-1), tz);
                toMs = LocalMidnightUnixMs(today, tz);
                break;

            case UsageRange.Week:
                fromMs = LocalMidnightUnixMs(today.AddDays(-6), tz);
                toMs = LocalMidnightUnixMs(today.AddDays(1), tz);
                break;

            case UsageRange.Month:
                fromMs = LocalMidnightUnixMs(new DateOnly(today.Year, today.Month, 1), tz);
                toMs = LocalMidnightUnixMs(today.AddDays(1), tz);
                break;

            case UsageRange.Custom:
                DateOnly s = ParseIsoDate(start);
                DateOnly e = ParseIsoDate(end);
                fromMs = LocalMidnightUnixMs(s, tz);
                toMs = LocalMidnightUnixMs(e.AddDays(1), tz);
                break;

            default:
                return default;
        }

        if (fromMs >= toMs)
        {
            throw new ArgumentException(Locale.T("结束日期不能早于开始日期。", "The end date cannot be before the start date."));
        }

        return new UsageBounds(fromMs, toMs);
    }

    public static string BrowserPhase(string? phase) =>
        string.IsNullOrEmpty(phase)
            ? "—"
            : BrowserPhases.TryGetValue(phase, out LocalizedText label) ? label.Value : phase;

    /// <summary>
    /// Title bar health of the active gateway. The connected states follow the WebUI AppShell
    /// (logging backlog, generating, ready, not ready); the others describe the client's link.
    /// </summary>
    public static HealthDisplay DescribeHealth(GatewayLinkState link, StatusDto? status, bool passwordChangeRequired = false) => link switch
    {
        GatewayLinkState.NotConnected => new HealthDisplay(SemanticTone.Neutral, Locale.T("未连接", "Not connected")),
        GatewayLinkState.Connecting => new HealthDisplay(SemanticTone.Neutral, Locale.T("连接中", "Connecting")),
        GatewayLinkState.Reconnecting => new HealthDisplay(SemanticTone.Caution, Locale.T("正在重连", "Reconnecting")),
        GatewayLinkState.Unreachable => new HealthDisplay(SemanticTone.Critical, Locale.T("无法连接", "Unreachable")),
        _ when passwordChangeRequired => new HealthDisplay(SemanticTone.Caution, Locale.T("需修改密码", "Password change required")),
        _ when status is null => new HealthDisplay(SemanticTone.Neutral, Locale.T("连接中", "Connecting")),
        _ when status.LoggingHealthy == false => new HealthDisplay(SemanticTone.Caution, Locale.T("日志积压", "Log backlog")),
        _ when status.Ready == true => new HealthDisplay(
            SemanticTone.Success,
            status.Active == true ? Locale.T("生成中", "Generating") : Locale.T("就绪", "Ready")),
        _ => new HealthDisplay(SemanticTone.Caution, Locale.T("未就绪", "Not ready")),
    };

    /// <summary>
    /// Average output speed of a running request, as the service computes it for queue snapshots:
    /// tokens over the time since the first token (or since the start before it arrives).
    /// </summary>
    public static double TokensPerSecond(long producedTokens, long elapsedMs, long? firstTokenMs)
    {
        if (producedTokens <= 0 || elapsedMs <= 0)
        {
            return 0;
        }

        long generationMs = firstTokenMs is long ttft ? Math.Max(1, elapsedMs - ttft) : elapsedMs;
        return producedTokens * 1000.0 / generationMs;
    }

    /// <summary>
    /// Why the service is not ready, in the WebUI order: API keys, accounts, then the browser, which
    /// is the remaining prerequisite when the first two are met. Null counts mean "not loaded".
    /// </summary>
    public static IReadOnlyList<string> DescribeReadinessIssues(int? keyCount, int? accountCount, int availableAccounts, bool localSetupAvailable)
    {
        var issues = new List<string>();
        if (keyCount == 0)
        {
            issues.Add(Locale.T("尚未配置任何 API 密钥", "No API keys configured yet"));
        }

        if (accountCount is int accounts && availableAccounts == 0)
        {
            issues.Add(accounts > 0
                ? Locale.T("没有可用账号（禁用、过期或冷却中）", "No available accounts (disabled, expired or cooling down)")
                : Locale.T("尚未导入账号", "No accounts imported yet"));
        }

        if (issues.Count == 0)
        {
            issues.Add(localSetupAvailable
                ? Locale.T("浏览器运行环境未就绪，可在下方“本机初始化”中准备", "The browser runtime is not ready; prepare it under “Local setup” below")
                : Locale.T("浏览器不可用或未配置，请在服务器上运行 ais2api doctor 检查", "The browser is unavailable or not configured; run ais2api doctor on the server to check"));
        }

        return issues;
    }

    public static DailyQuotaSummary GetDailyQuotaSummary(AccountDto account)
    {
        List<DailyUsageDto> rows = account.DailyUsage ?? [];
        double ratio = 0;
        int exhausted = 0;
        bool hasLimits = false;
        var title = new StringBuilder();
        foreach (DailyUsageDto row in rows)
        {
            double rowRatio = row.Exhausted ? 1 : 0;
            if (row.RequestLimit is > 0)
            {
                rowRatio = Math.Max(rowRatio, (double)row.Requests / row.RequestLimit.Value);
                hasLimits = true;
            }

            if (row.TokenLimit is > 0)
            {
                rowRatio = Math.Max(rowRatio, (double)row.Tokens / row.TokenLimit.Value);
                hasLimits = true;
            }

            if (row.Exhausted)
            {
                exhausted++;
                hasLimits = true;
            }

            ratio = Math.Max(ratio, rowRatio);
            if (title.Length > 0)
            {
                title.Append('\n');
            }

            title.Append(ModelId(row.Model))
                .Append(Locale.T("：次数 ", ": requests ")).Append(QuotaRequestsCell(row.Requests, row.RequestLimit))
                .Append(Locale.T(" · Token ", " · tokens ")).Append(QuotaTokensCell(row.Tokens, row.TokenLimit))
                .Append(row.Exhausted ? Locale.T("（已用完）", " (used up)") : string.Empty);
        }

        string text = exhausted > 0
            ? Locale.T($"{exhausted} 个模型用完", $"{Locale.Plural(exhausted, "model")} used up")
            : hasLimits ? FormatPercent(Math.Min(1, ratio))
            : rows.Count > 0 ? Locale.T("无已知上限", "No known limit") : Locale.T("今日未使用", "Not used today");
        return new DailyQuotaSummary(Math.Min(1, ratio), text, exhausted, hasLimits, title.ToString());
    }

    /// <summary>First letter of an account label for its avatar, upper-cased; "?" for an empty label.</summary>
    public static string AccountInitial(string? label)
    {
        string trimmed = (label ?? string.Empty).Trim();
        return trimmed.Length == 0
            ? "?"
            : StringInfo.GetNextTextElement(trimmed).ToUpperInvariant();
    }

    /// <summary>Notes for a finished verified import, as in the WebUI import dialog.</summary>
    public static string DescribeProbeImport(AccountProbeImportResponse result)
    {
        AccountProbeImportDetailsDto details = result.Details ?? new AccountProbeImportDetailsDto();
        string note = details.DeadlineReached == true
            ? Locale.T(
                "已接近导入超时，剩余账号索引未检查，可指定账号索引单独导入。",
                "The import neared its time limit, so the remaining account indexes were not checked; import them one at a time by account index.")
            : details.Truncated == true
                ? Locale.T(
                    "已达到单次探测上限，可能还有更多账号索引未检查。",
                    "The probe limit for one run was reached; more account indexes may be unchecked.")
                : Locale.T(
                    "仅验证了浏览器登录身份，生成能力需另行确认。",
                    "Only the browser sign-in identity was verified; generation still needs to be confirmed.");
        return details.DiscardedOrigins is long discarded and > 0
            ? Locale.T(
                $"{note}已丢弃 {FormatNumber(discarded)} 个来源的 localStorage，仅导入 Cookie。",
                $"{note} Discarded localStorage from {Locale.Plural(discarded, "origin")}; only the cookies were imported.")
            : note;
    }

    public static BrowserStatusDisplay BrowserStatus(string? status)
    {
        if (string.IsNullOrEmpty(status))
        {
            return new BrowserStatusDisplay("—", SemanticTone.Neutral);
        }

        if (BrowserStatuses.TryGetValue(status, out (LocalizedText Text, SemanticTone Tone) entry))
        {
            return new BrowserStatusDisplay(entry.Text.Value, entry.Tone);
        }

        return new BrowserStatusDisplay(
            status,
            status.EndsWith("_missing", StringComparison.Ordinal) ? SemanticTone.Critical : SemanticTone.Neutral);
    }

    public static string ProxyModeLabel(string? mode) =>
        string.IsNullOrEmpty(mode)
            ? "—"
            : ProxyModeLabels.TryGetValue(mode, out LocalizedText label) ? label.Value : mode;

    public static ProxyStatusDisplay ProxyStatus(string? status) => status switch
    {
        "healthy" => new(Locale.T("健康", "Healthy"), SemanticTone.Success),
        "degraded" => new(Locale.T("降级", "Degraded"), SemanticTone.Caution),
        "unhealthy" => new(Locale.T("异常", "Unhealthy"), SemanticTone.Critical),
        "disabled" => new(Locale.T("已禁用", "Disabled"), SemanticTone.Neutral),
        "missing" => new(Locale.T("节点缺失", "Missing"), SemanticTone.Critical),
        "direct" => new(Locale.T("直连", "Direct"), SemanticTone.Neutral),
        "global" => new(Locale.T("全局代理", "Global proxy"), SemanticTone.Neutral),
        "unassigned" => new(Locale.T("未分配", "Unassigned"), SemanticTone.Neutral),
        null or "" or "unknown" => new(Locale.T("未检测", "Unknown"), SemanticTone.Neutral),
        _ => new(status, SemanticTone.Neutral),
    };

    public static string ProxyFailoverPolicyLabel(string? policy) => policy switch
    {
        "strict" => Locale.T("严格固定（故障不切换）", "Strict (fail closed)"),
        "sticky_failover" => Locale.T("粘性容灾（故障临时切换）", "Sticky failover (temporary switch)"),
        null or "" => "—",
        _ => policy,
    };

    public static string ProxyFailoverPolicyShortLabel(string? policy) => policy switch
    {
        "strict" => Locale.T("严格固定", "Strict"),
        "sticky_failover" => Locale.T("粘性容灾", "Sticky failover"),
        null or "" => "—",
        _ => policy,
    };

    public static string FormatProxyLatency(long? latencyMs)
    {
        if (latencyMs is null or <= 0)
        {
            return "—";
        }

        return latencyMs.Value < 1000
            ? $"{latencyMs.Value} ms"
            : string.Format(CultureInfo.InvariantCulture, "{0:0.00} s", latencyMs.Value / 1000.0);
    }

    public static string ProxyTargetLabel(string? targetId, IReadOnlyDictionary<string, ProxyNodeStatusDto>? nodesById = null)
    {
        if (string.IsNullOrEmpty(targetId))
        {
            return Locale.T("自动分配", "Auto");
        }

        if (string.Equals(targetId, "direct", StringComparison.Ordinal))
        {
            return Locale.T("直连", "Direct");
        }

        if (string.Equals(targetId, "global", StringComparison.Ordinal))
        {
            return Locale.T("全局代理", "Global proxy");
        }

        if (nodesById is not null &&
            nodesById.TryGetValue(targetId, out ProxyNodeStatusDto? node) &&
            !string.IsNullOrWhiteSpace(node.Name))
        {
            return node.Name;
        }

        return targetId;
    }

    public static AccountProxyDisplay FormatAccountProxy(
        AccountDto account,
        IReadOnlyDictionary<string, ProxyNodeStatusDto>? nodesById = null)
    {
        ArgumentNullException.ThrowIfNull(account);

        string bound = account.ProxyId ?? string.Empty;
        string effective = account.EffectiveProxyId ?? string.Empty;
        string status = account.ProxyStatus ?? string.Empty;
        bool pinned = account.ProxyPinned;

        if (!pinned && bound.Length == 0 && effective.Length == 0 && status.Length == 0)
        {
            return new AccountProxyDisplay(string.Empty, string.Empty, SemanticTone.Neutral, false);
        }

        ProxyStatusDisplay statusDisplay = ProxyStatus(status);
        bool boundIsPoolNode = bound.Length > 0 &&
                               !string.Equals(bound, "global", StringComparison.Ordinal) &&
                               !string.Equals(bound, "direct", StringComparison.Ordinal);
        bool effectiveIsBuiltIn = string.Equals(effective, "global", StringComparison.Ordinal) ||
                                  string.Equals(effective, "direct", StringComparison.Ordinal);
        bool poolDisabledFallback = boundIsPoolNode &&
                                    (effectiveIsBuiltIn ||
                                     string.Equals(status, "global", StringComparison.Ordinal) ||
                                     string.Equals(status, "direct", StringComparison.Ordinal));
        bool failoverActive = boundIsPoolNode &&
                              effective.Length > 0 &&
                              !effectiveIsBuiltIn &&
                              !string.Equals(bound, effective, StringComparison.Ordinal);

        string label;
        if (poolDisabledFallback)
        {
            string boundLabel = ProxyTargetLabel(bound, nodesById);
            bool isDirectFallback = string.Equals(effective, "direct", StringComparison.Ordinal) ||
                                    string.Equals(status, "direct", StringComparison.Ordinal);
            label = isDirectFallback
                ? Locale.T($"直连（池未启用，已绑定 {boundLabel}）", $"Direct (pool disabled, bound: {boundLabel})")
                : Locale.T($"全局代理（池未启用，已绑定 {boundLabel}）", $"Global proxy (pool disabled, bound: {boundLabel})");
        }
        else if (effective.Length > 0)
        {
            string effLabel = ProxyTargetLabel(effective, nodesById);
            label = failoverActive
                ? Locale.T($"{effLabel}（容灾）", $"{effLabel} (failover)")
                : effLabel;
        }
        else if (bound.Length > 0)
        {
            label = ProxyTargetLabel(bound, nodesById);
        }
        else
        {
            label = statusDisplay.Text;
        }

        var parts = new List<string>(4)
        {
            pinned ? Locale.T("固定出口", "Pinned exit") : Locale.T("自动粘性", "Auto sticky"),
        };

        if (poolDisabledFallback)
        {
            string boundLabel = ProxyTargetLabel(bound, nodesById);
            bool isDirectFallback = string.Equals(effective, "direct", StringComparison.Ordinal) ||
                                    string.Equals(status, "direct", StringComparison.Ordinal);
            parts.Add(isDirectFallback
                ? Locale.T($"代理池未启用，沿用直连（保留绑定：{boundLabel}）", $"Proxy pool disabled, using direct (bound: {boundLabel})")
                : Locale.T($"代理池未启用，沿用全局代理（保留绑定：{boundLabel}）", $"Proxy pool disabled, using global proxy (bound: {boundLabel})"));
        }
        else if (failoverActive)
        {
            string boundLabel = ProxyTargetLabel(bound, nodesById);
            string effLabel = ProxyTargetLabel(effective, nodesById);
            parts.Add(Locale.T($"原绑定 {boundLabel} → 当前容灾 {effLabel}", $"Bound {boundLabel} -> failover {effLabel}"));
        }
        else if (effective.Length > 0)
        {
            parts.Add(Locale.T($"出口：{ProxyTargetLabel(effective, nodesById)}", $"Exit: {ProxyTargetLabel(effective, nodesById)}"));
        }
        else if (bound.Length > 0)
        {
            parts.Add(Locale.T($"绑定：{ProxyTargetLabel(bound, nodesById)}", $"Bound: {ProxyTargetLabel(bound, nodesById)}"));
        }

        parts.Add(Locale.T($"状态：{statusDisplay.Text}", $"Status: {statusDisplay.Text}"));

        if (effective.Length > 0 &&
            nodesById is not null &&
            nodesById.TryGetValue(effective, out ProxyNodeStatusDto? effNode) &&
            effNode.LastLatencyMs > 0)
        {
            parts.Add(FormatProxyLatency(effNode.LastLatencyMs));
        }

        return new AccountProxyDisplay(label, string.Join(" · ", parts), statusDisplay.Tone, true);
    }

    public static string CookieRefreshLabel(string? value) =>
        string.IsNullOrEmpty(value)
            ? "—"
            : CookieRefreshLabels.TryGetValue(value, out LocalizedText label) ? label.Value : value;

    public static string ModelDiscoveryLabel(string? value) => value switch
    {
        null or "" => "—",
        "live_rpc" => Locale.T("已完成实时发现", "Live discovery done"),
        "not_loaded" => Locale.T("尚未加载", "Not loaded yet"),
        _ => value,
    };

    public static string? ErrorReasonDescription(string? reason) =>
        !string.IsNullOrEmpty(reason) && ErrorReasons.TryGetValue(reason, out LocalizedText desc) ? desc.Value : null;

    public static string DescribeError(int status, string? reason, string? message)
    {
        if (string.Equals(reason, "cancelled", StringComparison.Ordinal))
        {
            return Locale.T("请求已取消", "Request cancelled");
        }

        string? known = ErrorReasonDescription(reason);
        if (known is not null)
        {
            return known;
        }

        if (status == 0)
        {
            return message ?? string.Empty;
        }

        if (!string.IsNullOrEmpty(message))
        {
            return string.IsNullOrEmpty(reason)
                ? Locale.T($"{message}（HTTP {status}）", $"{message} (HTTP {status})")
                : Locale.T($"{message}（HTTP {status} · {reason}）", $"{message} (HTTP {status} · {reason})");
        }

        return $"HTTP {status}";
    }

    public static string? EventLabel(string? eventName) =>
        !string.IsNullOrEmpty(eventName) && EventLabels.TryGetValue(eventName, out LocalizedText label) ? label.Value : null;

    /// <summary>
    /// Dynamic display label for a structured journal record: failed or cancelled <c>generation</c>
    /// records show failure/cancellation instead of "Generation finished".
    /// </summary>
    public static string EventDisplayLabel(IReadOnlyDictionary<string, JsonElement> record)
    {
        string ev = ReadString(record, "event");
        if (string.Equals(ev, "generation", StringComparison.Ordinal))
        {
            string err = ReadString(record, "error");
            if (string.Equals(err, "cancelled", StringComparison.OrdinalIgnoreCase))
            {
                return Locale.T("生成已取消", "Generation cancelled");
            }

            if (!string.IsNullOrEmpty(err))
            {
                return Locale.T("生成失败", "Generation failed");
            }
        }

        return EventLabel(ev) ?? ev;
    }

    /// <summary>
    /// Normalized severity level (<c>debug</c>, <c>info</c>, <c>warn</c>, or <c>error</c>) preferring
    /// explicit <c>record["level"]</c> and falling back to <see cref="JournalTone"/> for legacy records.
    /// </summary>
    public static string JournalLevel(IReadOnlyDictionary<string, JsonElement> record)
    {
        string explicitLevel = ReadString(record, "level");
        if (!string.IsNullOrEmpty(explicitLevel))
        {
            if (explicitLevel.Equals("error", StringComparison.OrdinalIgnoreCase))
            {
                return "error";
            }

            if (explicitLevel.Equals("warn", StringComparison.OrdinalIgnoreCase) ||
                explicitLevel.Equals("warning", StringComparison.OrdinalIgnoreCase))
            {
                return "warn";
            }

            if (explicitLevel.Equals("debug", StringComparison.OrdinalIgnoreCase))
            {
                return "debug";
            }

            if (explicitLevel.Equals("info", StringComparison.OrdinalIgnoreCase))
            {
                return "info";
            }
        }

        return JournalTone(record) switch
        {
            SemanticTone.Critical => "error",
            SemanticTone.Caution => "warn",
            _ => "info",
        };
    }

    public static LogEventCategory JournalCategory(string? eventName)
    {
        if (string.IsNullOrEmpty(eventName))
        {
            return LogEventCategory.System;
        }

        return eventName switch
        {
            "generation" or "generation_attempt" or "generation_attempt_failed"
                or "generation_stream_terminal" or "generation_continuation"
                or "generation_continuation_retry" or "generation_parameters_ignored"
                or "output_budget_exceeded" or "upstream_fields_ignored"
                or "anthropic_parts_dropped" or "upstream_retry" => LogEventCategory.Generation,
            "account_failure" or "upstream_congestion" or "cooldown_probe"
                or "tier_skip" or "cookie_import" or "cookie_import_failed" => LogEventCategory.Accounts,
            "browser_failure" or "browser_recycled" or "browser_idle_released"
                or "session_recovery" or "template_refresh" or "backend_switch"
                or "backend_deprecated" or "backend_migrated" or "setup_stage"
                or "setup_download" or "runtime_leftovers_removed" => LogEventCategory.Backend,
            _ when eventName.StartsWith("spidermonkey_", StringComparison.Ordinal)
                || eventName.StartsWith("camoufox_", StringComparison.Ordinal) => LogEventCategory.Backend,
            _ => LogEventCategory.System,
        };
    }

    /// <summary>
    /// Returns <see langword="true"/> for routine <c>http_request</c> records (&lt;400, no error) that
    /// should be hidden when the "Hide routine HTTP" filter is active. Management write audits
    /// (<c>POST</c>/<c>PUT</c>/<c>PATCH</c>/<c>DELETE</c> outside <c>api</c>/<c>/v1*</c>) stay visible.
    /// </summary>
    public static bool IsRoutineHttpRequest(IReadOnlyDictionary<string, JsonElement> record)
    {
        if (!string.Equals(ReadString(record, "event"), "http_request", StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(ReadString(record, "error")))
        {
            return false;
        }

        long? status = ReadInt64(record, "status");
        if (status is not (>= 100 and < 400) || JournalTone(record) != SemanticTone.Neutral)
        {
            return false;
        }

        string method = ReadString(record, "method");
        bool isWriteVerb =
            method.Equals("POST", StringComparison.OrdinalIgnoreCase) ||
            method.Equals("PUT", StringComparison.OrdinalIgnoreCase) ||
            method.Equals("PATCH", StringComparison.OrdinalIgnoreCase) ||
            method.Equals("DELETE", StringComparison.OrdinalIgnoreCase);

        if (!isWriteVerb)
        {
            return true;
        }

        string category = ReadString(record, "category");
        string route = ReadString(record, "route");
        if (string.IsNullOrEmpty(route))
        {
            route = ReadString(record, "path");
        }

        bool isDataPlaneApi =
            category.Equals("api", StringComparison.OrdinalIgnoreCase) ||
            route.StartsWith("/v1", StringComparison.OrdinalIgnoreCase);

        return isDataPlaneApi;
    }

    public static SemanticTone JournalTone(IReadOnlyDictionary<string, JsonElement> record)
    {
        string explicitLevel = ReadString(record, "level");
        if (!string.IsNullOrEmpty(explicitLevel))
        {
            if (explicitLevel.Equals("error", StringComparison.OrdinalIgnoreCase))
            {
                return SemanticTone.Critical;
            }

            if (explicitLevel.Equals("warn", StringComparison.OrdinalIgnoreCase) ||
                explicitLevel.Equals("warning", StringComparison.OrdinalIgnoreCase))
            {
                return SemanticTone.Caution;
            }

            if (explicitLevel.Equals("info", StringComparison.OrdinalIgnoreCase) ||
                explicitLevel.Equals("debug", StringComparison.OrdinalIgnoreCase))
            {
                return SemanticTone.Neutral;
            }
        }

        string ev = ReadString(record, "event");
        long status = ReadInt64(record, "status") ?? ReadInt64(record, "http_status") ?? 0;

        if (string.Equals(ev, "generation", StringComparison.Ordinal))
        {
            string err = ReadString(record, "error");
            if (string.Equals(err, "cancelled", StringComparison.OrdinalIgnoreCase))
            {
                return SemanticTone.Caution;
            }

            if (!string.IsNullOrEmpty(err))
            {
                return SemanticTone.Critical;
            }
        }

        if (string.Equals(ev, "account_failure", StringComparison.Ordinal))
        {
            return SemanticTone.Caution;
        }

        if (ev.Contains("fail", StringComparison.Ordinal) ||
            ev.Contains("error", StringComparison.Ordinal) ||
            status >= 500)
        {
            return SemanticTone.Critical;
        }

        if (status >= 400 ||
            ev.Contains("ignored", StringComparison.Ordinal) ||
            ev.Contains("cooldown", StringComparison.Ordinal) ||
            ev.Contains("congestion", StringComparison.Ordinal) ||
            ev.Contains("retry", StringComparison.Ordinal) ||
            ev.Contains("expired", StringComparison.Ordinal) ||
            ev.Contains("recovery", StringComparison.Ordinal) ||
            ev.Contains("dropped", StringComparison.Ordinal) ||
            ev.Contains("timeout", StringComparison.Ordinal) ||
            ev.Contains("exceeded", StringComparison.Ordinal) ||
            ev.Contains("switch", StringComparison.Ordinal))
        {
            return SemanticTone.Caution;
        }

        return SemanticTone.Neutral;
    }

    public static string SummarizeJournal(IReadOnlyDictionary<string, JsonElement> record)
    {
        string ev = ReadString(record, "event");
        string? structured = ev switch
        {
            "generation" => SummarizeGeneration(record),
            "generation_attempt" => SummarizeGenerationAttempt(record),
            "generation_attempt_failed" => SummarizeGenerationAttemptFailed(record),
            "generation_stream_terminal" => SummarizeStreamTerminal(record),
            "generation_continuation" or "generation_continuation_retry" => SummarizeContinuation(record),
            "http_request" => SummarizeHttpRequest(record),
            "account_failure" => SummarizeAccountFailure(record),
            "upstream_congestion" => SummarizeUpstreamCongestion(record),
            "upstream_retry" => SummarizeUpstreamRetry(record),
            "cooldown_probe" => SummarizeCooldownProbe(record),
            "browser_failure" => SummarizeBrowserFailure(record),
            "session_recovery" => SummarizeSessionRecovery(record),
            "backend_switch" or "backend_migrated" => SummarizeBackendTransition(record),
            "tier_skip" => SummarizeTierSkip(record),
            "output_budget_exceeded" => SummarizeOutputBudget(record),
            "cookie_import" or "cookie_import_failed" => SummarizeCookieImport(record),
            "listening" => SummarizeListening(record),
            "journal_rotated" => SummarizeJournalRotated(record),
            "debug_logging_changed" => SummarizeDebugLoggingChanged(record),
            _ => null,
        };

        if (!string.IsNullOrEmpty(structured))
        {
            return structured;
        }

        return SummarizeJournalFallback(record);
    }

    private static string? SummarizeGeneration(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(8);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        string backend = FormatShortBackend(ReadString(record, "backend"));
        if (!string.IsNullOrEmpty(backend))
        {
            parts.Add(backend);
        }

        string err = ReadString(record, "error");
        long? elapsedMs = ReadInt64(record, "elapsed_ms") ?? ReadInt64(record, "duration_ms");
        if (!elapsedMs.HasValue)
        {
            long? genMs = ReadInt64(record, "generation_ms");
            if (genMs.HasValue)
            {
                elapsedMs = genMs.Value + (ReadInt64(record, "normalize_ms") ?? 0);
            }
        }

        if (!string.IsNullOrEmpty(err))
        {
            parts.Add(FormatErrorToken(err));
            AppendUpstreamCodes(parts, record);
            AppendPhaseAndNetwork(parts, record);
            if (elapsedMs is > 0)
            {
                parts.Add(FormatShortLatency(elapsedMs.Value));
            }
        }
        else
        {
            long? ttft = ReadInt64(record, "ttft_ms");
            if (ttft is > 0)
            {
                parts.Add($"TTFT {FormatShortLatency(ttft.Value)}");
            }

            if (elapsedMs is > 0)
            {
                parts.Add(FormatShortLatency(elapsedMs.Value));
            }

            long? inTok = ReadInt64(record, "input_tokens");
            long? outTok = ReadInt64(record, "output_tokens");
            long? thoughtTok = ReadInt64(record, "thought_tokens");
            if (inTok.HasValue || outTok.HasValue)
            {
                string tok = inTok.HasValue && outTok.HasValue
                    ? $"{FormatNumber(inTok.Value)}→{FormatNumber(outTok.Value)}"
                    : FormatNumber(outTok ?? inTok ?? 0);
                if (thoughtTok is > 0)
                {
                    tok += $" (+{FormatNumber(thoughtTok.Value)})";
                }

                parts.Add($"{tok} tokens");
            }

            string finish = ReadString(record, "finish_reason");
            if (!string.IsNullOrEmpty(finish))
            {
                parts.Add(FinishLabel(finish));
            }

            long? rounds = ReadInt64(record, "rounds");
            if (rounds is > 1)
            {
                parts.Add(Locale.T($"{rounds.Value} 轮", $"{rounds.Value} rounds"));
            }
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeGenerationAttempt(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(5);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        string backend = FormatShortBackend(ReadString(record, "backend"));
        if (!string.IsNullOrEmpty(backend))
        {
            parts.Add(backend);
        }

        long? attempt = ReadInt64(record, "attempt");
        if (attempt is > 0)
        {
            parts.Add(Locale.T($"第 {attempt.Value} 次", $"attempt #{attempt.Value}"));
        }

        string probedKind = ReadString(record, "probed");
        if (!string.IsNullOrEmpty(probedKind))
        {
            string reason = CooldownReason(probedKind);
            parts.Add(Locale.T($"探针 ({reason})", $"probe ({reason})"));
        }
        else if (ReadBool(record, "probed") == true)
        {
            parts.Add(Locale.T("探针", "probe"));
        }

        string account = ReadAccountRef(record);
        if (!string.IsNullOrEmpty(account))
        {
            parts.Add(account);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeGenerationAttemptFailed(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(8);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        string backend = FormatShortBackend(ReadString(record, "backend"));
        if (!string.IsNullOrEmpty(backend))
        {
            parts.Add(backend);
        }

        string code = ReadString(record, "code");
        if (string.IsNullOrEmpty(code))
        {
            code = ReadString(record, "error");
        }

        if (!string.IsNullOrEmpty(code))
        {
            parts.Add(FormatErrorToken(code));
        }

        AppendUpstreamCodes(parts, record);
        AppendPhaseAndNetwork(parts, record);

        string action = ReadString(record, "action");
        if (!string.IsNullOrEmpty(action))
        {
            string actionLabel = DecisionActions.TryGetValue(action, out LocalizedText localized) ? localized.Value : action;
            parts.Add(Locale.T($"决策：{actionLabel}", $"action: {actionLabel}"));
        }

        long? elapsedMs = ReadInt64(record, "elapsed_ms");
        if (elapsedMs is > 0)
        {
            parts.Add(FormatShortLatency(elapsedMs.Value));
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeStreamTerminal(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(5);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        string finish = ReadString(record, "finish_reason");
        if (!string.IsNullOrEmpty(finish))
        {
            parts.Add(FinishLabel(finish));
        }

        string code = ReadString(record, "code");
        if (!string.IsNullOrEmpty(code))
        {
            parts.Add(FormatErrorToken(code));
        }

        AppendUpstreamCodes(parts, record);
        long? elapsedMs = ReadInt64(record, "elapsed_ms");
        if (elapsedMs is > 0)
        {
            parts.Add(FormatShortLatency(elapsedMs.Value));
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeContinuation(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(5);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        long? round = ReadInt64(record, "round");
        if (round is > 0)
        {
            parts.Add(Locale.T($"第 {round.Value} 轮", $"round {round.Value}"));
        }

        long? attempt = ReadInt64(record, "attempt");
        if (attempt is > 0)
        {
            parts.Add(Locale.T($"第 {attempt.Value} 次", $"attempt #{attempt.Value}"));
        }

        string reason = ReadString(record, "reason");
        if (string.IsNullOrEmpty(reason))
        {
            reason = ReadString(record, "error");
        }

        if (!string.IsNullOrEmpty(reason))
        {
            parts.Add(FormatErrorToken(reason));
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeHttpRequest(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(5);
        string method = ReadString(record, "method");
        string route = ReadString(record, "route");
        if (string.IsNullOrEmpty(route))
        {
            route = ReadString(record, "path");
        }

        if (!string.IsNullOrEmpty(method) && !string.IsNullOrEmpty(route))
        {
            parts.Add($"{method} {route}");
        }
        else if (!string.IsNullOrEmpty(route))
        {
            parts.Add(route);
        }

        long? status = ReadInt64(record, "status");
        if (status is > 0)
        {
            parts.Add($"HTTP {status.Value}");
        }

        long? elapsedMs = ReadInt64(record, "elapsed_ms") ?? ReadInt64(record, "duration_ms");
        if (elapsedMs is >= 0)
        {
            parts.Add(FormatShortLatency(elapsedMs.Value));
        }

        string err = ReadString(record, "error");
        if (!string.IsNullOrEmpty(err))
        {
            parts.Add(err);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeAccountFailure(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(6);
        string kind = ReadString(record, "kind");
        if (!string.IsNullOrEmpty(kind))
        {
            parts.Add(CooldownReason(kind));
        }
        else
        {
            string code = ReadString(record, "code");
            if (!string.IsNullOrEmpty(code))
            {
                parts.Add(FormatErrorToken(code));
            }
        }

        long? status = ReadInt64(record, "status");
        if (status is > 0)
        {
            parts.Add($"HTTP {status.Value}");
        }

        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        long? cooldownSec = ReadInt64(record, "cooldown_seconds") ?? ReadInt64(record, "retry_after");
        if (cooldownSec is > 0)
        {
            parts.Add(Locale.T($"冷却 {FormatDuration(cooldownSec.Value)}", $"cooldown {FormatDuration(cooldownSec.Value)}"));
        }

        string account = ReadAccountRef(record);
        if (!string.IsNullOrEmpty(account))
        {
            parts.Add(account);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeUpstreamCongestion(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(5);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        long? status = ReadInt64(record, "status");
        if (status is > 0)
        {
            parts.Add($"HTTP {status.Value}");
        }

        long? accounts = ReadInt64(record, "reverted_accounts")
            ?? ReadInt64(record, "affected_accounts")
            ?? ReadInt64(record, "accounts");
        if (accounts is > 0)
        {
            parts.Add(Locale.T($"{accounts.Value} 个账号受影响", $"{accounts.Value} accounts affected"));
        }

        long? windowSec = ReadInt64(record, "window_seconds");
        if (windowSec is > 0)
        {
            parts.Add(Locale.T($"窗口 {FormatDuration(windowSec.Value)}", $"window {FormatDuration(windowSec.Value)}"));
        }

        string action = ReadString(record, "action");
        if (!string.IsNullOrEmpty(action))
        {
            parts.Add(DecisionActions.TryGetValue(action, out LocalizedText localized) ? localized.Value : action);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeUpstreamRetry(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(5);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        long? status = ReadInt64(record, "status");
        if (status is > 0)
        {
            parts.Add($"HTTP {status.Value}");
        }

        long? attempt = ReadInt64(record, "attempt");
        if (attempt is > 0)
        {
            parts.Add(Locale.T($"第 {attempt.Value} 次重试", $"retry #{attempt.Value}"));
        }

        long? delayMs = ReadInt64(record, "delay_ms") ?? ReadInt64(record, "wait_ms");
        if (delayMs is > 0)
        {
            parts.Add(Locale.T($"等待 {FormatShortLatency(delayMs.Value)}", $"wait {FormatShortLatency(delayMs.Value)}"));
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeCooldownProbe(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(4);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        string kind = ReadString(record, "kind");
        if (!string.IsNullOrEmpty(kind))
        {
            parts.Add(CooldownReason(kind));
        }

        string account = ReadAccountRef(record);
        if (!string.IsNullOrEmpty(account))
        {
            parts.Add(account);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeBrowserFailure(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(6);
        string code = ReadString(record, "code");
        if (!string.IsNullOrEmpty(code))
        {
            parts.Add(FormatErrorToken(code));
        }

        string err = ReadString(record, "error");
        if (!string.IsNullOrEmpty(err) && !string.Equals(err, code, StringComparison.Ordinal))
        {
            parts.Add(err);
        }

        string backend = FormatShortBackend(ReadString(record, "backend"));
        if (!string.IsNullOrEmpty(backend))
        {
            parts.Add(backend);
        }

        AppendPhaseAndNetwork(parts, record);
        long? status = ReadInt64(record, "status");
        if (status is > 0)
        {
            parts.Add($"HTTP {status.Value}");
        }

        string account = ReadAccountRef(record);
        if (!string.IsNullOrEmpty(account))
        {
            parts.Add(account);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeSessionRecovery(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(5);
        string backend = FormatShortBackend(ReadString(record, "backend"));
        if (!string.IsNullOrEmpty(backend))
        {
            parts.Add(backend);
        }

        string reason = ReadString(record, "reason");
        if (!string.IsNullOrEmpty(reason))
        {
            parts.Add(FormatErrorToken(reason));
        }

        string action = ReadString(record, "action");
        if (!string.IsNullOrEmpty(action))
        {
            parts.Add(DecisionActions.TryGetValue(action, out LocalizedText localized) ? localized.Value : action);
        }

        string account = ReadAccountRef(record);
        if (!string.IsNullOrEmpty(account))
        {
            parts.Add(account);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeBackendTransition(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(5);
        string from = ReadString(record, "from_backend");
        if (string.IsNullOrEmpty(from))
        {
            from = ReadString(record, "from");
        }

        string to = ReadString(record, "to_backend");
        if (string.IsNullOrEmpty(to))
        {
            to = ReadString(record, "to");
        }

        from = FormatShortBackend(from);
        to = FormatShortBackend(to);
        if (!string.IsNullOrEmpty(from) && !string.IsNullOrEmpty(to))
        {
            parts.Add($"{from} → {to}");
        }

        string reason = ReadString(record, "reason");
        if (!string.IsNullOrEmpty(reason))
        {
            parts.Add(FormatErrorToken(reason));
        }

        long? durationSec = ReadInt64(record, "duration_seconds") ?? ReadInt64(record, "ttl_seconds");
        if (durationSec is > 0)
        {
            parts.Add(FormatDuration(durationSec.Value));
        }

        string account = ReadAccountRef(record);
        if (!string.IsNullOrEmpty(account))
        {
            parts.Add(account);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeTierSkip(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(4);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        string tier = ReadString(record, "tier");
        string required = ReadString(record, "required_tier");
        if (!string.IsNullOrEmpty(tier) && !string.IsNullOrEmpty(required))
        {
            parts.Add($"{tier} < {required}");
        }
        else if (!string.IsNullOrEmpty(tier))
        {
            parts.Add(tier);
        }

        string account = ReadAccountRef(record);
        if (!string.IsNullOrEmpty(account))
        {
            parts.Add(account);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeOutputBudget(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(4);
        string model = ModelId(ReadString(record, "model"));
        if (!string.IsNullOrEmpty(model))
        {
            parts.Add(model);
        }

        long? outTok = ReadInt64(record, "output_tokens");
        long? budget = ReadInt64(record, "budget") ?? ReadInt64(record, "limit");
        if (outTok.HasValue && budget.HasValue)
        {
            parts.Add($"{FormatNumber(outTok.Value)} / {FormatNumber(budget.Value)} tokens");
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeCookieImport(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(4);
        string account = ReadAccountRef(record);
        if (!string.IsNullOrEmpty(account))
        {
            parts.Add(account);
        }

        long? count = ReadInt64(record, "accounts");
        if (count is > 0)
        {
            parts.Add(Locale.T($"{count.Value} 个账号", Locale.Plural(count.Value, "account")));
        }

        string err = ReadString(record, "error");
        if (!string.IsNullOrEmpty(err))
        {
            parts.Add(err);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeListening(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(4);
        string bind = ReadString(record, "bind");
        long? port = ReadInt64(record, "port");
        if (!string.IsNullOrEmpty(bind) && port is > 0)
        {
            parts.Add($"{bind}:{port.Value}");
        }
        else
        {
            string address = ReadString(record, "address");
            if (!string.IsNullOrEmpty(address))
            {
                parts.Add(address);
            }
        }

        string version = ReadString(record, "version");
        if (!string.IsNullOrEmpty(version))
        {
            parts.Add($"v{version}");
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeJournalRotated(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(3);
        long? bytes = ReadInt64(record, "bytes");
        if (bytes is > 0)
        {
            parts.Add(FormatBytes((ulong)bytes.Value));
        }

        string file = ReadString(record, "file");
        if (!string.IsNullOrEmpty(file))
        {
            parts.Add(file);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SummarizeDebugLoggingChanged(IReadOnlyDictionary<string, JsonElement> record)
    {
        var parts = new List<string>(3);
        bool? active = ReadBool(record, "active");
        if (active == true)
        {
            parts.Add(Locale.T("已开启", "Enabled"));
            long? durationSec = ReadInt64(record, "duration_seconds");
            if (durationSec is > 0)
            {
                parts.Add(FormatDuration(durationSec.Value));
            }
        }
        else if (active == false)
        {
            parts.Add(Locale.T("已关闭", "Disabled"));
        }

        string reason = ReadString(record, "reason");
        if (string.Equals(reason, "expired", StringComparison.Ordinal))
        {
            parts.Add(Locale.T("到期自动关闭", "Auto-expired"));
        }
        else if (string.Equals(reason, "manual", StringComparison.Ordinal))
        {
            parts.Add(Locale.T("手动操作", "Manual"));
        }
        else if (!string.IsNullOrEmpty(reason))
        {
            parts.Add(reason);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string SummarizeJournalFallback(IReadOnlyDictionary<string, JsonElement> record)
    {
        var sb = new StringBuilder();
        foreach ((string key, JsonElement value) in record)
        {
            if (key is "timestamp" or "event" or "id" or "level")
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(value.GetString()))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append("  ");
            }

            sb.Append(key);
            sb.Append('=');
            sb.Append(value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText());
        }

        return sb.ToString();
    }

    private static void AppendUpstreamCodes(List<string> parts, IReadOnlyDictionary<string, JsonElement> record)
    {
        long? httpStatus = ReadInt64(record, "http_status") ?? ReadInt64(record, "status");
        if (httpStatus is > 0)
        {
            parts.Add($"HTTP {httpStatus.Value}");
        }

        long? upstreamStatus = ReadInt64(record, "upstream_status");
        if (upstreamStatus is > 0 && upstreamStatus != httpStatus)
        {
            parts.Add(Locale.T($"上游 {upstreamStatus.Value}", $"upstream {upstreamStatus.Value}"));
        }

        long? rpcCode = ReadInt64(record, "rpc_code");
        if (rpcCode is > 0)
        {
            parts.Add($"RPC {rpcCode.Value}");
        }
    }

    private static void AppendPhaseAndNetwork(List<string> parts, IReadOnlyDictionary<string, JsonElement> record)
    {
        string phase = ReadString(record, "phase");
        if (!string.IsNullOrEmpty(phase))
        {
            parts.Add(phase);
        }

        string netDetail = ReadString(record, "network_detail");
        if (!string.IsNullOrEmpty(netDetail))
        {
            parts.Add(netDetail);
        }
    }

    private static string FormatShortBackend(string backend) => backend switch
    {
        "spidermonkey" => "SpiderMonkey",
        "camoufox" => "Camoufox",
        "auto" => "Auto",
        _ => backend,
    };

    private static string FormatErrorToken(string code) =>
        AttemptErrors.TryGetValue(code, out LocalizedText localized) ? localized.Value : code;

    private static string FormatShortLatency(long ms) =>
        ms < 1000
            ? $"{ms}ms"
            : string.Format(CultureInfo.InvariantCulture, "{0:0.0}s", ms / 1000.0);

    private static string ReadAccountRef(IReadOnlyDictionary<string, JsonElement> record)
    {
        string id = ReadString(record, "account_id");
        return !string.IsNullOrEmpty(id) ? id : ReadString(record, "account");
    }

    private static string ReadString(IReadOnlyDictionary<string, JsonElement> record, string key) =>
        record.TryGetValue(key, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : string.Empty;

    private static long? ReadInt64(IReadOnlyDictionary<string, JsonElement> record, string key) =>
        record.TryGetValue(key, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v)
            ? v
            : null;

    private static bool? ReadBool(IReadOnlyDictionary<string, JsonElement> record, string key) =>
        record.TryGetValue(key, out JsonElement el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? el.GetBoolean()
            : null;

    public static string StripAnsi(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('\x1b'))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '\x1b' && i + 1 < text.Length && text[i + 1] == '[')
            {
                int j = i + 2;
                while (j < text.Length && ((text[j] >= '0' && text[j] <= '9') || text[j] == ';'))
                {
                    j++;
                }

                if (j < text.Length && ((text[j] >= 'A' && text[j] <= 'Z') || (text[j] >= 'a' && text[j] <= 'z')))
                {
                    i = j + 1;
                    continue;
                }
            }

            sb.Append(text[i]);
            i++;
        }

        return sb.ToString();
    }

    public static SemanticTone RawTone(string text)
    {
        if (ContainsCaseInsensitiveWord(text, ["error", "fatal", "fail", "failed", "failure"]))
        {
            return SemanticTone.Critical;
        }

        if (ContainsCaseInsensitiveWord(text, ["warn", "warning"]))
        {
            return SemanticTone.Caution;
        }

        return SemanticTone.Neutral;
    }

    public static string BackendEventLabel(string eventName) =>
        BackendEvents.TryGetValue(eventName, out (LocalizedText Label, LocalizedText Hint) info) ? info.Label.Value : eventName;

    public static string BackendEventHint(string eventName) =>
        BackendEvents.TryGetValue(eventName, out (LocalizedText Label, LocalizedText Hint) info) ? info.Hint.Value : string.Empty;

    internal static string FormatScaledDecimal(long value, long scale, int fracDigits)
    {
        bool neg = value < 0;
        ulong absVal = neg
            ? (ulong)(-(value + 1)) + 1UL
            : (ulong)value;
        ulong uScale = (ulong)scale;
        ulong whole = absVal / uScale;
        ulong rem = absVal % uScale;

        var sb = new StringBuilder();
        if (neg)
        {
            sb.Append('-');
        }

        sb.Append(whole.ToString(CultureInfo.InvariantCulture));
        if (rem == 0)
        {
            return sb.ToString();
        }

        string frac = rem.ToString(CultureInfo.InvariantCulture).PadLeft(fracDigits, '0').TrimEnd('0');
        if (frac.Length > 0)
        {
            sb.Append('.');
            sb.Append(frac);
        }

        return sb.ToString();
    }

    private static string SettingLabelFor(string name) =>
        SettingNames.TryGetValue(name, out LocalizedText label) ? label.Value : name;

    private static string FormatSettingScalar(JsonElement item)
    {
        return item.ValueKind switch
        {
            JsonValueKind.True => Locale.T("开启", "On"),
            JsonValueKind.False => Locale.T("关闭", "Off"),
            JsonValueKind.Number when item.TryGetInt64(out long i64) => FormatNumber(i64),
            JsonValueKind.Number when item.TryGetUInt64(out ulong u64) => u64.ToString("#,0", CultureInfo.InvariantCulture),
            JsonValueKind.Number => item.GetDouble().ToString("G", CultureInfo.InvariantCulture),
            JsonValueKind.String => FormatSettingString(item.GetString() ?? string.Empty),
            _ => item.GetRawText(),
        };
    }

    private static string FormatSettingString(string value) =>
        SettingValues.TryGetValue(value, out LocalizedText mapped) ? mapped.Value : value;

    private static DateOnly ParseIsoDate(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 10 || value[4] != '-' || value[7] != '-')
        {
            throw new ArgumentException(Locale.T("请选择完整的起止日期。", "Choose both a start and an end date."));
        }

        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            throw new ArgumentException(Locale.T("日期无效。", "Invalid date."));
        }

        return date;
    }

    internal static long LocalMidnightUnixMs(DateOnly date, TimeZoneInfo tz)
    {
        DateTime localMidnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (tz.IsInvalidTime(localMidnight))
        {
            localMidnight = localMidnight.AddHours(1);
        }

        TimeSpan offset = tz.GetUtcOffset(localMidnight);
        return new DateTimeOffset(localMidnight, offset).ToUnixTimeMilliseconds();
    }

    private static bool ContainsCaseInsensitiveWord(string text, ReadOnlySpan<string> words)
    {
        for (int i = 0; i < text.Length;)
        {
            if (!IsWordChar(text[i]))
            {
                i++;
                continue;
            }

            int j = i;
            while (j < text.Length && IsWordChar(text[j]))
            {
                j++;
            }

            ReadOnlySpan<char> token = text.AsSpan(i, j - i);
            foreach (string word in words)
            {
                if (token.Equals(word.AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            i = j;
        }

        return false;
    }

    private static bool IsWordChar(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
}
