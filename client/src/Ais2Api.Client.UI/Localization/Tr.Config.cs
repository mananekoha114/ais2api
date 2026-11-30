// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The configuration page: the seven config groups, validation and saving.</summary>
public static partial class Tr
{
    public static string ConfigTitle => T("服务配置", "Configuration");
    public static string ConfigHeading => T("服务配置（7 大配置组）", "Configuration (7 groups)");
    public static string OpenConfigFolder => T("打开配置目录", "Open config folder");
    public static string Validate => T("校验", "Validate");
    public static string Reload => T("重载", "Reload");
    public static string SaveConfig => T("保存配置", "Save configuration");
    public static string SaveAndHotRestart => T("保存并热重启", "Save and restart");
    public static string ConfigGroupNetwork => T("1. 网络监听与数据目录", "1. Network listener and data folder");
    public static string BindPlaceholder => T("bind（如 127.0.0.1）", "bind (such as 127.0.0.1)");
    public static string AdminOriginsPlaceholder => T("admin_origins（每行一个精确 HTTP(S) Origin）", "admin_origins (one exact HTTP(S) origin per line)");
    public static string ConfigGroupSecurity => T("2. 安全与零 HTTP 管理端口暴露（admin_http_enabled）", "2. Security and the HTTP admin port (admin_http_enabled)");
    public static string AdminHttpToggle => T("开放网页管理端口（HTTP WebUI、/api/admin/v1 与远程 /api/acp/v1；关闭后仅允许本机客户端通过系统管道免密管理，热生效免重启）", "Open the web admin port (HTTP WebUI, /api/admin/v1 and remote /api/acp/v1). When off, only clients on this device can manage the gateway, through the system pipe without a password. Applies without a restart.");
    public static string ApiKeyPlaceholder => T("api_key（留空保持不变或禁用）", "api_key (leave empty to keep or disable)");
    public static string ConfigGroupBrowser => T("3. 浏览器与代理", "3. Browser and proxy");
    public static string BrowserExecutablePlaceholder => T("browser_executable（留空自动查找）", "browser_executable (leave empty to search)");
    public static string ProxyPlaceholder => T("proxy（http:// 或 socks5://）", "proxy (http:// or socks5://)");
    public static string BrowserProxyRelay => T("启用本机代理转发器（browser_proxy_relay）", "Use the local proxy relay (browser_proxy_relay)");
    public static string HeadlessMode => T("无头模式（headless）", "Headless mode (headless)");
    public static string ConfigGroupCompat => T("4. 兼容性、保活与留存", "4. Compatibility, keep-alive and retention");
    public static string IgnoreUnsupportedParameters => T("忽略不支持的参数（ignore_unsupported_parameters）", "Ignore unsupported parameters (ignore_unsupported_parameters)");
    public static string SearchModelDropFunctions => T("搜索模型丢弃工具函数（search_model_drop_functions）", "Drop tool functions for search models (search_model_drop_functions)");
    public static string ContinuationRetry => T("启用自动续接重试（continuation_retry_enabled）", "Retry with automatic continuation (continuation_retry_enabled)");
    public static string ConfigGroupLimits => T("5. 资源上限与超时（64 MiB 请求体、response_header_seconds）", "5. Limits and timeouts (64 MiB request body, response_header_seconds)");
    public static string ConfigGroupModels => T("6. 模型别名与自定义模型（JSON）", "6. Model aliases and custom models (JSON)");
    public static string ModelAliasesJson => T("model_aliases JSON：", "model_aliases JSON:");
    public static string ConfiguredModelsJson => T("configured_models JSON：", "configured_models JSON:");
    public static string ConfigGroupTierQuotas => T("7. 订阅等级每日额度覆写（tier_quotas JSON）", "7. Daily quota overrides per plan (tier_quotas JSON)");
    public static string CloseRemoteAdminTitle => T("确认关闭远程网页与管理端口", "Close the remote web and admin port?");
    public static string CloseRemoteAdminMessage => T("当前通过远程连接管理此网关。将 admin_http_enabled 设为 false 后，WebUI、/api/admin/v1 及远程 /api/acp/v1 将立即关闭，后续只能在本机通过系统管道管理。确定继续吗？", "You're managing this gateway over a remote connection. With admin_http_enabled set to false, the WebUI, /api/admin/v1 and remote /api/acp/v1 close right away, and the gateway can only be managed on its own device through the system pipe. Continue?");
    public static string CloseRemoteAdminConfirm => T("确认关闭", "Close it");
    public static string ConfigRestartRequired => T("部分网络或资源上限配置需重启服务后生效。", "Some network or limit settings take effect after a restart.");
    public static string ConfigAppliedLive => T("配置已热生效，无需重启服务。", "The configuration took effect without a restart.");
    public static string ConfigSaved => T("配置已保存", "Configuration saved");
    public static string LocalServiceRestarted => T("本机服务已重启", "Local service restarted");
    public static string AllNewSettingsApplied => T("所有新配置已生效。", "All new settings are in effect.");
    public static string ConfigReloaded => T("已重载配置文件", "Config file reloaded");

    public static string AdvancedJsonInvalid(string error) =>
        T($"高级 JSON 字段格式错误：{error}", $"An advanced JSON field is invalid: {error}");

    public static string ConfigValidationErrors(int count) =>
        T($"配置存在 {count} 项校验错误，请先修正。",
          $"Fix {Locale.Plural(count, "validation error")} first.");
}
