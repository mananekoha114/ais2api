// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Localization;

/// <summary>The workspace page and the "add gateway" dialog: local and remote gateway profiles and connections.</summary>
public static partial class Tr
{
    public static string WorkspaceTitle => T("工作区", "Workspace");
    public static string GatewaysSection => T("网关", "Gateways");
    public static string GatewayList => T("网关列表", "Gateway list");
    public static string AddGateway => T("添加网关", "Add gateway");
    public static string AddAndConnect => T("添加并连接", "Add and connect");
    public static string EditRemoteGateway => T("编辑远程网关", "Edit remote gateway");
    public static string EditProfile => T("编辑与重新鉴权", "Edit & re-authenticate");
    public static string SaveAndReconnect => T("验证并保存", "Verify and save");
    public static string EditRemoteGatewayHint => T(
        "修改名称、地址或管理密钥。将先验证新连接再更新档案与凭据，验证失败时原档案保持不变。",
        "Update the name, address, or admin key. The new connection is verified before saving; on failure the existing profile stays unchanged.");
    public static string KeepRemoteAdminKeyPlaceholder => T("留空则保留已保存的管理密钥", "Leave empty to keep the saved admin key");
    public static string RemoteProfileUpdated => T("远程网关档案已更新并重连", "Remote gateway updated and reconnected");
    public static string GatewayKind => T("网关类型", "Gateway type");
    public static string GatewayKindLocal => T("本机", "Local");
    public static string GatewayKindRemote => T("远程", "Remote");
    public static string LocalGatewayHint => T(
        "经系统管道或 Unix 套接字连接这台设备上的网关，不需要密码。",
        "Connects to the gateway on this device over a system pipe or Unix socket, without a password.");
    public static string RemoteGatewayHint => T(
        "经 WSS 连接远程网关的 /api/acp/v1，用管理密钥应答它的挑战。",
        "Connects to a remote gateway's /api/acp/v1 over WSS, answering its challenge with the admin key.");
    public static string GatewayNameLabel => T("名称", "Name");
    public static string GatewayDataDirLabel => T("数据目录", "Data folder");
    public static string GatewayDataDirHint => T("包含 acp.endpoint.json 的目录。", "The folder that contains acp.endpoint.json.");
    public static string GatewayAddressLabel => T("地址", "Address");
    public static string AdminKeyLabel => T("管理密钥", "Admin key");
    public static string RememberAdminKey => T("在系统凭据库中记住管理密钥（取消则仅本次会话有效）", "Remember the admin key in the system credential store (otherwise only for this session)");
    public static string InsecureCleartextWarningTitle => T("不安全的明文连接", "Insecure cleartext connection");
    public static string InsecureCleartextWarningMessage => T(
        "非本机地址使用 ws:// 或 http:// 时，管理会话与数据不会经过 TLS 加密。建议改用 wss:// 或 https://；仅在可信局域网或 VPN 中勾选下方允许。",
        "Using ws:// or http:// for a non-loopback host sends management traffic without TLS encryption. Prefer wss:// or https://; only opt in below on a trusted LAN or VPN.");
    public static string AllowInsecureCleartextOption => T(
        "允许不安全明文连接（仅用于可信局域网 / VPN）",
        "Allow insecure cleartext connection (trusted LAN / VPN only)");
    public static string InsecureCleartextBlocked => T(
        "已拦截非本机明文连接（ws:// / http://）。请改用 wss:// / https://，或勾选“允许不安全明文连接（仅用于可信局域网 / VPN）”。",
        "Blocked insecure cleartext connection (ws:// / http://) to a non-loopback host. Use wss:// / https:// or check \"Allow insecure cleartext connection (trusted LAN / VPN only)\".");
    public static string InsecureCleartextBadge => T("明文连接", "Cleartext");
    public static string InsecureCleartextTooltip => T(
        "此远程档案使用未加密的明文协议（ws:// / http://），仅建议用于可信局域网或 VPN。",
        "This remote profile uses unencrypted cleartext transport (ws:// / http://); use only on a trusted LAN or VPN.");
    public static string ConnectingGateway => T("正在连接…", "Connecting…");
    public static string CurrentGateway => T("当前", "Current");
    public static string Connect => T("连接", "Connect");
    public static string Disconnect => T("断开", "Disconnect");
    public static string ConnectOnStartup => T("启动时自动连接", "Connect on startup");
    public static string Remove => T("移除", "Remove");
    public static string RemoveGatewayTitle(string name) => T($"移除网关“{name}”？", $"Remove the gateway “{name}”?");
    public static string RemoveGatewayMessage => T(
        "只移除这个档案和记住的管理密钥，网关本身不受影响。",
        "Only the profile and its remembered admin key are removed; the gateway itself is not affected.");
    public static string NoGatewaysTitle => T("还没有网关", "No gateways yet");
    public static string NoGatewaysMessage => T(
        "添加本机或远程网关后，就可以管理它的账号、密钥和用量。",
        "Add a local or remote gateway to manage its accounts, keys and usage.");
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
