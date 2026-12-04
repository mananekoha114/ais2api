// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Localization;

/// <summary>The shell: navigation, the gateway card and flyout, the More page, the local service and the password change.</summary>
public static partial class Tr
{
    // Navigation
    public static string NavOverview => T("概览", "Overview");
    public static string NavAccounts => T("账号", "Accounts");
    public static string NavModels => T("模型", "Models");
    public static string NavKeys => T("API 密钥", "API keys");
    public static string NavKeysShort => T("密钥", "Keys");
    public static string NavUsage => T("用量统计", "Usage");
    public static string NavUsageShort => T("用量", "Usage");
    public static string NavLogs => T("日志", "Logs");
    public static string NavConfig => T("服务配置", "Configuration");
    public static string NavConfigShort => T("配置", "Config");
    public static string NavDiagnostics => T("诊断", "Diagnostics");
    public static string NavWorkspace => T("工作区", "Workspace");
    public static string NavSettings => T("设置", "Settings");
    public static string NavMore => T("更多", "More");
    public static string Navigation => T("导航", "Navigation");

    // Gateway card and flyout
    public static string GatewayConnected => T("已连接", "Connected");
    public static string GatewayConnecting => T("连接中", "Connecting");
    public static string GatewayReconnecting => T("正在重连", "Reconnecting");
    public static string NoGatewaySelected => T("未选择网关", "No gateway selected");
    public static string LocalGatewayIpc => T("本机网关 · IPC", "Local gateway · IPC");
    public static string RemoteGatewayWss => T("远程网关 · WSS", "Remote gateway · WSS");
    public static string SwitchGateway => T("切换网关", "Switch gateway");
    public static string NoGatewaysYet => T("还没有添加网关。", "No gateways added yet.");
    public static string ManageWorkspace => T("管理工作区", "Manage workspace");

    // More page
    public static string MorePages => T("页面", "Pages");
    public static string MoreGateway => T("网关", "Gateway");
    public static string GatewayStatusFailed => T("网关状态读取失败", "Couldn't read the gateway status");
    public static string LocalService => T("本机服务", "Local service");
    public static string SwitchOrAddGateway => T("切换或添加网关", "Switch or add a gateway");

    // Local service
    public static string LocalServiceAttached => T("本机服务：已附着外部实例", "Local service: attached to a running instance");
    public static string LocalServiceStopped => T("本机服务：已停止", "Local service: stopped");
    public static string LocalServiceNotStarted => T("本机服务：未启动", "Local service: not started");
    public static string LocalGatewayStarted => T("本机网关已启动", "Local gateway started");
    public static string LocalGatewayStartFailed => T("启动本机网关失败", "Couldn't start the local gateway");
    public static string LocalGatewayStopped => T("本机网关已停止", "Local gateway stopped");
    public static string LocalGatewayStopFailed => T("停止本机网关失败", "Couldn't stop the local gateway");
    public static string LocalGatewayRestarted => T("本机网关已重启", "Local gateway restarted");
    public static string LocalGatewayRestartFailed => T("重启本机网关失败", "Couldn't restart the local gateway");
    public static string StopExternalServiceTitle => T("停止外部本机服务", "Stop the external local service");
    public static string StopExternalServiceMessage => T("当前附着的是外部已运行的 ais2api 实例，确定要发送优雅停止指令吗？", "The client is attached to an ais2api instance that was already running. Ask it to shut down gracefully?");

    // Password change
    public static string ChangePasswordTitle => T("修改管理密码", "Change admin password");
    public static string DefaultPasswordTitle => T("仍在使用默认密码", "Still using the default password");
    public static string NewPasswordSection => T("新密码", "New password");
    public static string PasswordRulesSection => T("密码要求", "Requirements");
    public static string DefaultPasswordWarning => T("当前仍在使用公开的默认密码 admin，必须修改后才能继续管理此网关。", "This gateway still uses the public default password admin. Change it to keep managing the gateway.");
    public static string NewAdminPassword => T("新管理密码", "New admin password");
    public static string NewPasswordPlaceholder => T("输入新密码", "Enter a new password");
    public static string ConfirmNewPassword => T("确认新密码", "Confirm the new password");
    public static string ConfirmNewPasswordPlaceholder => T("再次输入新密码", "Enter the new password again");
    public static string SaveNewAdminPassword => T("保存新管理密码", "Save new admin password");
    public static string PasswordRulesNotMet => T("新密码尚未满足全部 5 项安全要求。", "The new password doesn't meet all 5 requirements yet.");
    public static string AdminPasswordChanged => T("管理密码已修改", "Admin password changed");
    public static string AdminPasswordChangedDetail => T("旧密码已立即失效，其他设备会话需使用新密码重新连接。", "The old password stopped working right away. Other devices need to reconnect with the new password.");

    public static string LocalServiceRunning(int? processId) =>
        T($"本机服务：运行中 (PID {processId})", $"Local service: running (PID {processId})");

    // Command palette
    public static string SearchOrRunCommand => T("搜索页面或运行命令...", "Search pages or run commands...");
    public static string CommandPaletteTitle => T("命令面板", "Command palette");
    public static string CommandPaletteTooltip => T("打开命令面板", "Open command palette");
    public static string CommandPalettePlaceholder => T("输入命令、页面或关键词（支持中英文）...", "Type a command, page, or keyword...");
    public static string CommandPaletteEmptyTitle => T("没有匹配的命令", "No matching commands");
    public static string CommandPaletteEmptyMessage => T("试试输入其他中英文关键词。", "Try a different keyword.");
    public static string CommandPaletteFooterHint => T("↑↓ 选择 · Enter 执行 · Esc 关闭", "Up/Down select · Enter run · Esc close");
    public static string V1AddressCopied => T("已复制 /v1 接入地址", "Copied /v1 endpoint address");
    public static string CommandFailed => T("命令执行失败", "Command failed");
}
