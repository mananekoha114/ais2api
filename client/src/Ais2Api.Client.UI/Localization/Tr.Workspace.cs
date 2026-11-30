// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Localization;

/// <summary>The workspace page: local and remote gateway profiles and connections.</summary>
public static partial class Tr
{
    public static string WorkspaceTitle => T("工作区与连接", "Workspace and connections");
    public static string WorkspaceHeading => T("工作区与多网关连接", "Workspace and gateway connections");
    public static string LocalGatewaySection => T("本机托管网关（系统管道 / Unix 套接字免密直连）", "Local gateway (system pipe or Unix socket, no password)");
    public static string GatewayNamePlaceholder => T("网关名称", "Gateway name");
    public static string GatewayDataDirPlaceholder => T("网关数据目录（包含 acp.endpoint.json）", "Gateway data folder (contains acp.endpoint.json)");
    public static string ConnectLocalGateway => T("一键免密连接本机网关", "Connect to the local gateway");
    public static string RemoteGatewaySection => T("远程 WSS 网关（/api/acp/v1 HMAC 挑战应答）", "Remote WSS gateway (/api/acp/v1 HMAC challenge)");
    public static string RemoteProfileNamePlaceholder => T("远程档案名称", "Remote profile name");
    public static string AdminKeyPlaceholder => T("管理密钥（admin_key）", "Admin key (admin_key)");
    public static string RememberAdminKey => T("在系统凭据库中记住管理密钥（取消则仅本次会话有效）", "Remember the admin key in the system credential store (otherwise only for this session)");
    public static string AddAndConnectRemote => T("添加并连接远程网关", "Add and connect the remote gateway");
    public static string ConfiguredGateways => T("已配置网关实例", "Configured gateways");
    public static string Connect => T("连接", "Connect");
    public static string Disconnect => T("断开", "Disconnect");
    public static string Remove => T("移除", "Remove");
    public static string LocalIpcKind => T("本机 IPC（免密）", "Local IPC (no password)");
    public static string RemoteWssKind => T("远程 WSS", "Remote WSS");
    public static string DefaultLocalProfileName => T("本机托管网关", "Local gateway");
    public static string DefaultRemoteProfileName => T("远程网关", "Remote gateway");
    public static string MacOsRemoteOnly => T("macOS 仅支持远程 WSS 网关模式。", "macOS supports remote WSS gateways only.");
    public static string EnterLocalDataDir => T("请填写本机网关数据目录。", "Enter the local gateway's data folder.");
    public static string ConnectedLocalIpc => T("已通过本机 IPC 免密连接", "Connected over local IPC");
    public static string EnterRemoteAddress => T("请输入有效的远程 WSS / HTTP(S) 网关地址。", "Enter a valid remote WSS or HTTP(S) gateway address.");
    public static string RemoteNeedsAdminKey => T("远程连接必须提供管理密钥。", "A remote connection needs the admin key.");
    public static string RemoteConnected => T("已连接远程网关", "Connected to the remote gateway");
    public static string GatewayConnectedOk => T("网关连接成功", "Gateway connected");
    public static string Disconnected => T("已断开连接", "Disconnected");
    public static string ProfileRemoved => T("已移除网关档案", "Gateway profile removed");
}
