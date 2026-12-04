// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Localization;

/// <summary>Platform hosts: the desktop tray menu and exit prompt, Android notifications and platform errors.</summary>
public static partial class Tr
{
    // Desktop tray
    public static string TrayShowHide => T("显示 / 隐藏主窗口", "Show or hide the window");
    public static string TrayStartLocalService => T("启动本机服务", "Start the local service");
    public static string TrayStopLocalService => T("停止本机服务", "Stop the local service");
    public static string TrayRestartLocalService => T("重启本机服务", "Restart the local service");
    public static string NextAccount => T("切换下一账号", "Next account");
    public static string TrayCopyV1Address => T("复制 /v1 接入地址", "Copy the /v1 address");
    public static string TrayExit => T("退出程序", "Exit");
    public static string ExitClientTitle => T("退出 ais2api 客户端", "Exit the ais2api client");
    public static string ExitClientMessage => T("当前由本客户端拉起的本机网关仍在运行。点击「停止并退出」将优雅关闭本机服务并退出；点击「取消」返回主窗口。", "The local gateway this client started is still running. Stop and exit shuts it down gracefully and exits; Cancel returns to the window.");
    public static string StopAndExit => T("停止并退出", "Stop and exit");

    // Android
    public static string StopService => T("停止服务", "Stop service");
    public static string GatewayChannelName => T("本地网关服务", "Local gateway service");
    public static string GatewayChannelDescription => T("ais2api 本地 API 网关常驻后台运行状态", "Status of the ais2api local API gateway running in the background");
    public static string AlertsChannelName => T("客户端通知", "Client notifications");
    public static string AlertsChannelDescription => T("账号额度、登录失效、后端切换与网关异常提醒", "Alerts for account quota, sign-in expiry, backend switches, and gateway issues");
    public static string AndroidNoAutoStart => T("Android 不支持桌面式随登录自启配置。", "Android doesn't support starting at sign-in like a desktop.");
    public static string AndroidCannotOpenPrivateFolder => T("Android 应用私有目录无法直接通过外部文件管理器打开。", "Android can't open the app's private folder in a file manager.");
}
