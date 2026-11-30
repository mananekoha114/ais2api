// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;

namespace Ais2Api.Client.Core.Formatting;

public enum SemanticTone
{
    Success,
    Caution,
    Critical,
    Neutral,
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

    private static readonly Dictionary<string, string> CooldownKinds = new(StringComparer.Ordinal)
    {
        ["auth"] = "认证失败",
        ["login_expired"] = "登录失效",
        ["permission"] = "权限受限（403）",
        ["403"] = "权限受限（403）",
        ["permission_temporary"] = "临时 403",
        ["terms_required"] = "需同意条款",
        ["rate_limit"] = "限流",
        ["429"] = "限流",
        ["rate_limit_minute"] = "每分钟额度",
        ["rate_limit_day"] = "每日额度",
        ["rate_limit_model"] = "模型额度",
    };

    private static readonly Dictionary<string, string> BackendNames = new(StringComparer.Ordinal)
    {
        ["auto"] = "自动（Firefox）",
        ["camoufox"] = "Camoufox",
        ["spidermonkey"] = "SpiderMonkey",
    };

    private static readonly Dictionary<string, string> TierNames = new(StringComparer.Ordinal)
    {
        ["free"] = "Free",
        ["plus"] = "Plus",
        ["pro"] = "Pro",
        ["ultra"] = "Ultra",
    };

    private static readonly Dictionary<string, string> RequestStatuses = new(StringComparer.Ordinal)
    {
        ["queued"] = "排队中",
        ["running"] = "生成中",
        ["finishing"] = "传输中",
        ["succeeded"] = "成功",
        ["failed"] = "失败",
        ["cancelled"] = "已取消",
        ["interrupted"] = "已中断",
    };

    private static readonly Dictionary<string, string> CostReasons = new(StringComparer.Ordinal)
    {
        ["pending"] = "等待请求结束",
        ["missing_usage"] = "缺少完整用量",
        ["invalid_usage"] = "用量格式无效",
        ["inconsistent_usage"] = "用量明细与总量不一致",
        ["incomplete_usage"] = "本轮执行未完整结束",
        ["missing_price"] = "没有对应参考价格",
        ["unsupported_charge_dimensions"] = "包含尚不能完整估算的收费项目",
        ["unsupported_price_tier"] = "暂不支持此价格阶梯",
        ["incomplete_attempts"] = "部分轮次未完整计价",
        ["service_interrupted"] = "服务中断，用量可能不完整",
    };

    private static readonly Dictionary<string, string> CostKinds = new(StringComparer.Ordinal)
    {
        ["input"] = "非缓存输入",
        ["cache_read"] = "缓存读取",
        ["output"] = "输出",
        ["reasoning"] = "思考",
    };

    private static readonly Dictionary<string, string> FinishReasons = new(StringComparer.Ordinal)
    {
        ["STOP"] = "正常结束",
        ["MAX_TOKENS"] = "达到输出上限",
        ["SAFETY"] = "上游内容拦截",
        ["RECITATION"] = "上游引用内容拦截",
        ["BLOCKLIST"] = "上游词表拦截",
        ["PROHIBITED_CONTENT"] = "上游内容拦截",
        ["SPII"] = "上游隐私内容拦截",
        ["IMAGE_SAFETY"] = "上游图片内容拦截",
        ["IMAGE_PROHIBITED_CONTENT"] = "上游图片内容拦截",
        ["IMAGE_RECITATION"] = "上游图片引用拦截",
        ["LANGUAGE"] = "不支持的语言",
        ["MALFORMED_FUNCTION_CALL"] = "工具调用格式错误",
        ["UNEXPECTED_TOOL_CALL"] = "意外的工具调用",
        ["TOO_MANY_TOOL_CALLS"] = "工具调用次数过多",
        ["MISSING_THOUGHT_SIGNATURE"] = "缺少思考签名",
        ["NO_IMAGE"] = "未生成预期图片",
        ["IMAGE_OTHER"] = "图片生成异常",
        ["MALFORMED_RESPONSE"] = "响应格式错误",
        ["PROMPT_FEEDBACK"] = "提示词被上游拦截",
        ["18"] = "响应格式错误",
        ["19"] = "上游内容拦截",
        ["OTHER"] = "其他结束原因",
    };

    private static readonly Dictionary<string, string> SettingNames = new(StringComparer.Ordinal)
    {
        ["temperature"] = "温度",
        ["topP"] = "核采样概率",
        ["topK"] = "采样候选数",
        ["candidateCount"] = "候选回答数",
        ["maxOutputTokens"] = "最大输出 Tokens",
        ["seed"] = "随机种子",
        ["presencePenalty"] = "存在惩罚",
        ["frequencyPenalty"] = "频率惩罚",
        ["responseMimeType"] = "输出格式",
        ["thinkingBudget"] = "思考预算 Tokens",
        ["includeThoughts"] = "显示思考",
        ["thinkingLevel"] = "思考等级",
    };

    private static readonly Dictionary<string, string> SettingValues = new(StringComparer.Ordinal)
    {
        ["LOW"] = "低",
        ["MEDIUM"] = "中",
        ["HIGH"] = "高",
        ["XHIGH"] = "超高",
        ["MINIMAL"] = "最低",
        ["text/plain"] = "文本",
        ["application/json"] = "JSON",
    };

    private static readonly Dictionary<string, string> AttemptErrors = new(StringComparer.Ordinal)
    {
        ["permission_denied"] = "权限错误",
        ["upstream_error"] = "上游错误",
        ["cancelled"] = "请求取消",
        ["client_disconnected"] = "客户端断开",
        ["browser_incompatible"] = "浏览器会话异常",
        ["transient_rpc_route"] = "上游路由异常",
        ["upstream_no_content"] = "上游未返回内容",
        ["session_expired"] = "会话过期",
        ["terms_required"] = "需要同意条款",
    };

    private static readonly Dictionary<string, string> AttemptKinds = new(StringComparer.Ordinal)
    {
        ["initial"] = "首轮",
        ["retry"] = "失败重试",
        ["continuation"] = "自动续接",
        ["continuation_retry"] = "续接重试",
    };

    private static readonly Dictionary<string, string> BrowserPhases = new(StringComparer.Ordinal)
    {
        ["idle"] = "空闲",
        ["active"] = "处理中",
        ["browser_start"] = "启动浏览器",
        ["account_identity"] = "确认账号身份",
        ["bootstrap_prepare"] = "引导：准备页面",
        ["bootstrap_run"] = "引导：运行",
        ["bootstrap_capture"] = "引导：捕获请求模板",
        ["bootstrap_finish"] = "引导：收尾",
        ["ready"] = "就绪",
        ["snapshot_ticket"] = "获取请求快照",
        ["request_authorization"] = "请求授权",
        ["generation_upload"] = "上传请求内容",
        ["generation_start"] = "开始生成",
        ["generation_read"] = "读取生成输出",
        ["generation_complete"] = "生成完成",
    };

    private static readonly Dictionary<string, BrowserStatusDisplay> BrowserStatuses = new(StringComparer.Ordinal)
    {
        ["not_started"] = new("未启动", SemanticTone.Neutral),
        ["closed"] = new("已关闭", SemanticTone.Neutral),
        ["idle_closed"] = new("空闲已回收", SemanticTone.Neutral),
        ["busy"] = new("忙碌", SemanticTone.Neutral),
        ["browser_ready"] = new("浏览器已连接", SemanticTone.Neutral),
        ["account_ready"] = new("账号已就绪", SemanticTone.Neutral),
        ["gateway_ready"] = new("适配器就绪", SemanticTone.Success),
        ["bootstrap_snapshot_missing"] = new("未找到快照服务", SemanticTone.Critical),
        ["bootstrap_template_missing"] = new("未捕获请求模板", SemanticTone.Critical),
    };

    private static readonly Dictionary<string, string> CookieRefreshLabels = new(StringComparer.Ordinal)
    {
        ["saved"] = "已写回最新 Cookie",
        ["unchanged"] = "无变化",
        ["failed"] = "写回失败（沿用已保存的 Cookie）",
        ["not_attempted"] = "尚未执行",
    };

    private static readonly Dictionary<string, string> ProxyModeLabels = new(StringComparer.Ordinal)
    {
        ["none"] = "不使用代理",
        ["direct"] = "浏览器直连代理",
        ["relay"] = "本机转发代理",
    };

    private static readonly Dictionary<string, string> ErrorReasons = new(StringComparer.Ordinal)
    {
        ["admin_disabled"] = "后端未启用管理 API：请在 config.json 中设置 admin_key 后重启或执行 config reload。",
        ["admin_http_disabled"] = "后端已关闭网页与远程 HTTP 管理端口，仅允许本机 IPC 客户端管理。",
        ["remote_admin_lockout"] = "禁止在未确认的情况下通过远程连接关闭网页管理端口，以免导致远端管理失联。",
        ["acp_auth_failed"] = "ACP 挑战应答认证失败：请检查管理密钥或系统时间偏差。",
        ["admin_origin"] = "后端拒绝了此来源：请把控制台地址加入 admin_origins，或改用同源代理方式访问。",
        ["admin_authentication"] = "管理密钥无效。",
        ["restart_required"] = "配置中包含需要重启才能生效的变更。",
        ["queue_full"] = "任务队列已满，请稍后再试。",
        ["operations_full"] = "保留的维护任务过多，请稍后再试。",
        ["no_available_account"] = "没有可用的账号（均已禁用、过期或处于冷却中）。",
        ["account_not_found"] = "账号不存在。",
        ["operation_missing"] = "任务不存在或已过期。",
        ["log_truncated"] = "日志文件已被截断，将从头重新读取。",
        ["log_missing"] = "日志源不存在。",
        ["identity_unverified"] = "无法确认 Cookie 对应的账号身份。",
        ["cookie_not_authenticated"] = "Cookie 未登录或已失效。",
        ["cookie_region_blocked"] = "当前地区无法使用 AI Studio。",
        ["cookie_terms_required"] = "AI Studio 要求该账号同意条款，ais2api 只会自动继续欢迎对话框：请先用此账号在普通浏览器中登录 AI Studio 并同意，再重新导入。",
        ["terms_required"] = "AI Studio 要求该账号同意条款，ais2api 只会自动继续欢迎对话框：请用此账号在普通浏览器中登录 AI Studio 并同意，然后清除该账号的冷却。",
        ["cookie_browser_not_configured"] = "导入需要已配置的浏览器，请运行 ais2api doctor 检查。",
        ["cookie_browser_launch"] = "导入用浏览器启动失败，请运行 ais2api doctor 检查。",
        ["cookie_browser_timeout"] = "与浏览器通信超时，请检查浏览器及网络。",
        ["cookie_import_limit"] = "导入内容超出数量或大小限制。",
        ["invalid_credentials"] = "导入内容格式无效。",
        ["memory_budget"] = "后端请求内存预算已耗尽，请稍后再试。",
        ["backend_unreachable"] = "代理无法连接到 ais2api 后端。",
        ["keys_managed_in_config"] = "该密钥由配置文件管理。",
        ["admin_password_change_required"] = "当前仍在使用默认管理密码，请先修改密码。",
        ["admin_default_password_remote"] = "默认管理密码 admin 只能在本机或局域网内使用。请在本机或局域网内登录并修改密码，或在 config.json 中直接设置 admin_key。",
        ["admin_password_invalid"] = "新密码不符合要求：需 8–4096 个可见 ASCII 字符（不含空格），且不能是 admin 或与当前密码相同。",
        ["invalid_password"] = "请求格式无效：只需提供新密码。",
    };

    private static readonly Dictionary<string, string> EventLabels = new(StringComparer.Ordinal)
    {
        ["listening"] = "服务开始监听",
        ["stopped"] = "服务已停止",
        ["http_request"] = "HTTP 请求",
        ["config_saved"] = "配置已保存",
        ["maintenance_started"] = "维护任务开始",
        ["maintenance_done"] = "维护任务完成",
        ["maintenance_failed"] = "维护任务失败",
        ["generation"] = "生成完成",
        ["generation_attempt"] = "生成尝试",
        ["generation_parameters_ignored"] = "已忽略不支持的参数",
        ["account_failure"] = "账号失败并冷却",
        ["session_recovery"] = "会话就地恢复后重试",
        ["browser_failure"] = "浏览器适配失败",
        ["cookie_import"] = "Cookie 导入",
        ["cookie_import_failed"] = "Cookie 导入失败",
        ["setup_stage"] = "安装阶段",
        ["setup_download"] = "安装下载",
        ["runtime_leftovers_removed"] = "已清理残留的临时目录",
        ["backend_deprecated"] = "仍在使用已弃用的浏览器后端",
    };

    private static readonly Dictionary<string, (string Label, string Hint)> BackendEvents = new(StringComparer.Ordinal)
    {
        ["permission_denied"] = ("403（Code 7）", "上游以 permission_denied 拒绝了生成，包括随后被就地重建救回的"),
        ["login_redirect"] = ("跳转登录页", "页面被重定向到 Google 登录，Cookie 可能已失效"),
        ["auth_cooldown"] = ("认证冷却", "账号因认证失败进入冷却"),
        ["permission_cooldown"] = ("403 冷却", "账号因重复的 403 进入冷却"),
        ["login_expired"] = ("登录失效", "账号被标记为需要重新登录"),
        ["terms_required"] = ("需要同意条款", "AI Studio 要求账号同意条款；ais2api 只会自动继续欢迎对话框"),
        ["session_rebuild"] = ("就地重建会话", "失败后在同一浏览器内重建页面会话"),
        ["browser_restart"] = ("重启浏览器", "失败后重启了整个浏览器进程"),
        ["backend_switch"] = ("自动切换后端", "自动后端账号在就地重建会话后仍遇 403，已临时切换到另一 Firefox 后端 6 小时"),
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

        (double Divisor, string Suffix)[] tiers =
        [
            (1e12, "万亿"),
            (1e8, "亿"),
            (1e4, "万"),
        ];

        int idx = absVal >= 1e12 ? 0 : absVal >= 1e8 ? 1 : 2;
        double scaled = Math.Round((absVal / tiers[idx].Divisor) * 10.0, MidpointRounding.AwayFromZero) / 10.0;
        if (scaled >= 10000.0 && idx > 0)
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
            return $"{d} 天 {h} 小时";
        }

        if (h > 0)
        {
            return $"{h} 小时 {m} 分";
        }

        if (m > 0)
        {
            return $"{m} 分 {s % 60} 秒";
        }

        return $"{s} 秒";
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
            return "无限期";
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
            return "无限期";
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
            return "无限期";
        }

        double now = nowSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        double diff = unixSeconds.Value - now;
        double absDiff = Math.Abs(diff);
        string text;
        if (absDiff < 60.0)
        {
            text = $"{(long)Math.Floor(absDiff + 0.5)} 秒";
        }
        else if (absDiff < 3600.0)
        {
            text = $"{(long)Math.Floor(absDiff / 60.0 + 0.5)} 分钟";
        }
        else if (absDiff < 86400.0)
        {
            text = $"{(long)Math.Floor(absDiff / 3600.0 + 0.5)} 小时";
        }
        else
        {
            text = $"{(long)Math.Floor(absDiff / 86400.0 + 0.5)} 天";
        }

        return text + (diff >= 0.0 ? "后" : "前");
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
            return new AccountStateDisplay(SemanticTone.Neutral, "已禁用", "person_prohibited", false);
        }

        if (account.Expired)
        {
            return new AccountStateDisplay(SemanticTone.Critical, "登录过期", "error_circle", false);
        }

        List<CooldownDto> cooling = ActiveCooldowns(account, atUnixSeconds);
        CooldownDto? global = cooling.FirstOrDefault(static f => f.Model == "*");
        if (global is not null && IsIndefinite(global.Until))
        {
            return new AccountStateDisplay(SemanticTone.Critical, "权限受限", "person_prohibited", false);
        }

        if (global is not null && string.Equals(global.Kind, "terms_required", StringComparison.Ordinal))
        {
            return new AccountStateDisplay(SemanticTone.Critical, "需同意条款", "error_circle", false);
        }

        if (global is not null)
        {
            return new AccountStateDisplay(SemanticTone.Caution, "冷却中", "timer", false);
        }

        if (cooling.Count > 0)
        {
            return new AccountStateDisplay(SemanticTone.Caution, $"{cooling.Count} 个模型冷却", "timer", true);
        }

        return new AccountStateDisplay(SemanticTone.Success, "可用", "checkmark_circle", true);
    }

    public static string BackendLabel(string? backend)
    {
        if (string.IsNullOrEmpty(backend))
        {
            return "—";
        }

        return BackendNames.TryGetValue(backend, out string? label) ? label : backend;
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
            return new AccountBackendSummary(stored, $"浏览器后端：{stored}");
        }

        string active = BackendLabel(account.EffectiveBackend);
        if (account.BackendSwitchedUntil.HasValue && account.BackendSwitchedUntil.Value > at)
        {
            return new AccountBackendSummary(
                $"{stored} → {active}",
                $"浏览器后端：{stored}（已临时切换至 {active}）");
        }

        return new AccountBackendSummary(
            $"{stored}（{active}）",
            $"浏览器后端：{stored}，当前生效：{active}");
    }

    public static TierBadgeDisplay GetTierBadge(AccountDto account)
    {
        if (!string.IsNullOrEmpty(account.BenefitTier) &&
            TierNames.TryGetValue(account.BenefitTier, out string? name))
        {
            string note = string.Equals(account.BenefitTier, "plus", StringComparison.Ordinal)
                ? "；额度与 Free 相同"
                : string.Empty;
            return new TierBadgeDisplay(name, true, $"Google AI 订阅等级：{name}{note}");
        }

        return new TierBadgeDisplay(
            "等级未知",
            false,
            "订阅等级尚未确认：账号被使用或检测一次后显示");
    }

    public static string FormatTokensWan(long tokens)
    {
        if (tokens < 10000)
        {
            return FormatNumber(tokens);
        }

        long tenths = (tokens + 500) / 1000;
        long whole = tenths / 10;
        long frac = tenths % 10;
        return frac == 0
            ? $"{FormatNumber(whole)} 万"
            : $"{FormatNumber(whole)}.{frac.ToString(CultureInfo.InvariantCulture)} 万";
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
        return $"下次重置 {FormatTimestamp(resetsAt.Value, timeZone)}（{FormatRelative(resetsAt.Value, at)}）";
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
            return "正在读取额度数据…";
        }

        string versionPart = "暂无额度数据";
        if (!string.IsNullOrEmpty(src.PublishedAt))
        {
            long? pubSec = ParseIso8601Unix(src.PublishedAt);
            versionPart = pubSec.HasValue
                ? $"数据版本 {FormatTimestamp(pubSec.Value, timeZone)}"
                : $"数据版本 {src.PublishedAt}";
        }

        string modelsPart = $"{FormatNumber(src.Models)} 个模型";
        string originPart = src.Embedded
            ? "内置快照"
            : $"GitHub 获取于 {FormatTimestamp(src.FetchedAt, timeZone)}";
        string checkPart = src.AttemptedAt > 0
            ? $"上次检查 {FormatTimestamp(src.AttemptedAt, timeZone)}"
            : "尚未联网检查";

        return $"{versionPart} · {modelsPart} · {originPart} · {checkPart}";
    }

    public static string CooldownReason(string? kind)
    {
        if (string.IsNullOrEmpty(kind))
        {
            return "—";
        }

        return CooldownKinds.TryGetValue(kind, out string? label) ? label : kind;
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
        UsageRange.Today => "今天",
        UsageRange.Yesterday => "昨天",
        UsageRange.Week => "近 7 天",
        UsageRange.Month => "本月",
        UsageRange.Custom => "自定义",
        _ => "累计",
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
            return "失败 · 上游内容拦截";
        }

        if (!string.IsNullOrEmpty(status) && RequestStatuses.TryGetValue(status, out string? label))
        {
            return label;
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
            return "未完整计价";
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
            return "缺价";
        }

        return "$" + FormatScaledDecimal(pico.Value, 1_000_000L, 6) + " / 百万 Tokens";
    }

    public static string CostReasonLabel(string? reason) =>
        !string.IsNullOrEmpty(reason) && CostReasons.TryGetValue(reason, out string? label) ? label : reason ?? string.Empty;

    public static string CostKindLabel(string? kind) =>
        !string.IsNullOrEmpty(kind) && CostKinds.TryGetValue(kind, out string? label) ? label : kind ?? string.Empty;

    public static string FinishLabel(string? reason) =>
        !string.IsNullOrEmpty(reason) && FinishReasons.TryGetValue(reason, out string? label) ? label : reason ?? string.Empty;

    public static string EstimateDollars(RequestEstimateDto cost)
    {
        if (string.Equals(cost.Status, "priced", StringComparison.Ordinal))
        {
            return FormatDollars(cost.AmountNano);
        }

        if (!cost.KnownAmountNano.HasValue)
        {
            return "暂无可估算金额";
        }

        return "已知 " + FormatDollars(cost.KnownAmountNano);
    }

    public static string EstimateCoverage(RequestEstimateDto cost)
    {
        if (string.Equals(cost.Status, "priced", StringComparison.Ordinal))
        {
            return "完整计价";
        }

        if (!cost.KnownAmountNano.HasValue)
        {
            return CostReasonLabel(cost.Reason);
        }

        if (cost.UnpricedAttempts > 0)
        {
            return $"部分计价 · {FormatNumber(cost.UnpricedAttempts)} 轮未完整计价";
        }

        return $"部分计价 · {CostReasonLabel(cost.Reason)}";
    }

    public static string PricingCoverage(UsageTotalDto total) =>
        $"完整 {FormatNumber(total.Priced)} 次 · 部分 {FormatNumber(total.PartiallyPriced)} 次 · 未知 {FormatNumber(total.Unpriced - total.PartiallyPriced)} 次";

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
            string mapped = AttemptKinds.TryGetValue(kind, out string? label) ? label : kind;
            return $"第 {index + 1} 次执行 · {mapped}";
        }

        return $"尝试 {index + 1}";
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
            sb.Append($"共 {attempts.Count} 次执行");
            if (retries > 0) sb.Append($" · {retries} 次失败重试");
            if (continuations > 0) sb.Append($" · {continuations} 次自动续接");
            if (continuationRetries > 0) sb.Append($" · {continuationRetries} 次续接重试");
            return sb.ToString();
        }

        var legacy = new StringBuilder();
        legacy.Append($"共 {attempts.Count} 次尝试");
        if (attempts.Count > 1 && !string.IsNullOrEmpty(attempts[0].Error))
        {
            string mapped = AttemptErrors.TryGetValue(attempts[0].Error, out string? errLabel)
                ? errLabel
                : attempts[0].Error;
            legacy.Append($" · 首次{mapped}，随后再次执行");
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
            throw new ArgumentException("结束日期不能早于开始日期。");
        }

        return new UsageBounds(fromMs, toMs);
    }

    public static string BrowserPhase(string? phase) =>
        string.IsNullOrEmpty(phase)
            ? "—"
            : BrowserPhases.TryGetValue(phase, out string? label) ? label : phase;

    /// <summary>
    /// Title bar health of the active gateway. The connected states follow the WebUI AppShell
    /// (logging backlog, generating, ready, not ready); the others describe the client's link.
    /// </summary>
    public static HealthDisplay DescribeHealth(GatewayLinkState link, StatusDto? status, bool passwordChangeRequired = false) => link switch
    {
        GatewayLinkState.NotConnected => new HealthDisplay(SemanticTone.Neutral, "未连接"),
        GatewayLinkState.Connecting => new HealthDisplay(SemanticTone.Neutral, "连接中"),
        GatewayLinkState.Reconnecting => new HealthDisplay(SemanticTone.Caution, "正在重连"),
        GatewayLinkState.Unreachable => new HealthDisplay(SemanticTone.Critical, "无法连接"),
        _ when passwordChangeRequired => new HealthDisplay(SemanticTone.Caution, "需修改密码"),
        _ when status is null => new HealthDisplay(SemanticTone.Neutral, "连接中"),
        _ when status.LoggingHealthy == false => new HealthDisplay(SemanticTone.Caution, "日志积压"),
        _ when status.Ready == true => new HealthDisplay(SemanticTone.Success, status.Active == true ? "生成中" : "就绪"),
        _ => new HealthDisplay(SemanticTone.Caution, "未就绪"),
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
            issues.Add("尚未配置任何 API 密钥");
        }

        if (accountCount is int accounts && availableAccounts == 0)
        {
            issues.Add(accounts > 0 ? "没有可用账号（禁用、过期或冷却中）" : "尚未导入账号");
        }

        if (issues.Count == 0)
        {
            issues.Add(localSetupAvailable
                ? "浏览器运行环境未就绪，可在下方“本机初始化”中准备"
                : "浏览器不可用或未配置，请在服务器上运行 ais2api doctor 检查");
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
                .Append("：次数 ").Append(QuotaRequestsCell(row.Requests, row.RequestLimit))
                .Append(" · Token ").Append(QuotaTokensCell(row.Tokens, row.TokenLimit))
                .Append(row.Exhausted ? "（已用完）" : string.Empty);
        }

        string text = exhausted > 0
            ? $"{exhausted} 个模型用完"
            : hasLimits ? FormatPercent(Math.Min(1, ratio))
            : rows.Count > 0 ? "无已知上限" : "今日未使用";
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
            ? "已接近导入超时，剩余账号索引未检查，可指定账号索引单独导入。"
            : details.Truncated == true
                ? "已达到单次探测上限，可能还有更多账号索引未检查。"
                : "仅验证了浏览器登录身份，生成能力需另行确认。";
        return details.DiscardedOrigins is > 0
            ? $"{note}已丢弃 {FormatNumber(details.DiscardedOrigins.Value)} 个来源的 localStorage，仅导入 Cookie。"
            : note;
    }

    public static BrowserStatusDisplay BrowserStatus(string? status)
    {
        if (string.IsNullOrEmpty(status))
        {
            return new BrowserStatusDisplay("—", SemanticTone.Neutral);
        }

        if (BrowserStatuses.TryGetValue(status, out BrowserStatusDisplay entry))
        {
            return entry;
        }

        return new BrowserStatusDisplay(
            status,
            status.EndsWith("_missing", StringComparison.Ordinal) ? SemanticTone.Critical : SemanticTone.Neutral);
    }

    public static string ProxyModeLabel(string? mode) =>
        string.IsNullOrEmpty(mode)
            ? "—"
            : ProxyModeLabels.TryGetValue(mode, out string? label) ? label : mode;

    public static string CookieRefreshLabel(string? value) =>
        string.IsNullOrEmpty(value)
            ? "—"
            : CookieRefreshLabels.TryGetValue(value, out string? label) ? label : value;

    public static string ModelDiscoveryLabel(string? value) => value switch
    {
        null or "" => "—",
        "live_rpc" => "已完成实时发现",
        "not_loaded" => "尚未加载",
        _ => value,
    };

    public static string? ErrorReasonDescription(string? reason) =>
        !string.IsNullOrEmpty(reason) && ErrorReasons.TryGetValue(reason, out string? desc) ? desc : null;

    public static string DescribeError(int status, string? reason, string? message)
    {
        if (string.Equals(reason, "cancelled", StringComparison.Ordinal))
        {
            return "请求已取消";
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
                ? $"{message}（HTTP {status}）"
                : $"{message}（HTTP {status} · {reason}）";
        }

        return $"HTTP {status}";
    }

    public static string? EventLabel(string? eventName) =>
        !string.IsNullOrEmpty(eventName) && EventLabels.TryGetValue(eventName, out string? label) ? label : null;

    public static SemanticTone JournalTone(IReadOnlyDictionary<string, JsonElement> record)
    {
        string ev = record.TryGetValue("event", out JsonElement evEl) && evEl.ValueKind == JsonValueKind.String
            ? evEl.GetString() ?? string.Empty
            : string.Empty;
        long status = record.TryGetValue("status", out JsonElement stEl) && stEl.ValueKind == JsonValueKind.Number && stEl.TryGetInt64(out long s)
            ? s
            : 0;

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
            ev.Contains("retry", StringComparison.Ordinal) ||
            ev.Contains("expired", StringComparison.Ordinal) ||
            ev.Contains("recovery", StringComparison.Ordinal))
        {
            return SemanticTone.Caution;
        }

        return SemanticTone.Neutral;
    }

    public static string SummarizeJournal(IReadOnlyDictionary<string, JsonElement> record)
    {
        var sb = new StringBuilder();
        foreach ((string key, JsonElement value) in record)
        {
            if (key is "timestamp" or "event" or "id")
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
        BackendEvents.TryGetValue(eventName, out (string Label, string Hint) info) ? info.Label : eventName;

    public static string BackendEventHint(string eventName) =>
        BackendEvents.TryGetValue(eventName, out (string Label, string Hint) info) ? info.Hint : string.Empty;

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
        SettingNames.TryGetValue(name, out string? label) ? label : name;

    private static string FormatSettingScalar(JsonElement item)
    {
        return item.ValueKind switch
        {
            JsonValueKind.True => "开启",
            JsonValueKind.False => "关闭",
            JsonValueKind.Number when item.TryGetInt64(out long i64) => FormatNumber(i64),
            JsonValueKind.Number when item.TryGetUInt64(out ulong u64) => u64.ToString("#,0", CultureInfo.InvariantCulture),
            JsonValueKind.Number => item.GetDouble().ToString("G", CultureInfo.InvariantCulture),
            JsonValueKind.String => FormatSettingString(item.GetString() ?? string.Empty),
            _ => item.GetRawText(),
        };
    }

    private static string FormatSettingString(string value) =>
        SettingValues.TryGetValue(value, out string? mapped) ? mapped : value;

    private static DateOnly ParseIsoDate(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 10 || value[4] != '-' || value[7] != '-')
        {
            throw new ArgumentException("请选择完整的起止日期。");
        }

        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            throw new ArgumentException("日期无效。");
        }

        return date;
    }

    private static long LocalMidnightUnixMs(DateOnly date, TimeZoneInfo tz)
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
