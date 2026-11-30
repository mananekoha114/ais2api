// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Localization;

/// <summary>The API keys page: managed keys, the config key and connection snippets.</summary>
public static partial class Tr
{
    public static string KeysTitle => T("API 密钥", "API keys");
    public static string KeysHeading => T("API 密钥与接入代码", "API keys and connection code");
    public static string HotRestartLocal => T("本机一键热重启生效", "Restart the local gateway to apply");
    public static string NewKeyNamePlaceholder => T("新托管密钥名称", "Name of the new managed key");
    public static string CreateKey => T("创建密钥", "Create key");
    public static string CopyPlaintextKey => T("复制明文密钥", "Copy key");
    public static string NewKeyShownOnce => T("新创建的明文密钥（仅显示一次）：", "New key (shown only once):");
    public static string NameColumn => T("名称", "Name");
    public static string SourceColumn => T("来源", "Source");
    public static string CreatedColumn => T("创建时间", "Created");
    public static string KeyActionsColumn => T("操作", "Actions");
    public static string Revoke => T("吊销", "Revoke");
    public static string SnippetPresets => T("接入代码预设（OpenAI / Anthropic / Responses / Gemini）", "Connection code presets (OpenAI / Anthropic / Responses / Gemini)");
    public static string CopyCode => T("复制代码", "Copy code");
    public static string ConfigKeyConfigured => T("配置文件 api_key：已配置", "Config file api_key: set");
    public static string ConfigKeyNotConfigured => T("配置文件 api_key：未配置（仅使用托管密钥或免鉴权）", "Config file api_key: not set (managed keys or no authentication only)");
    public static string ManagedKey => T("托管密钥", "Managed key");
    public static string ConfigKey => T("配置密钥", "Config key");
    public static string EnterKeyName => T("请输入密钥名称。", "Enter a key name.");
    public static string KeyCreated => T("已创建新 API 密钥", "API key created");
    public static string KeyCreatedDetail => T("明文密钥仅显示一次，请及时复制保存。", "The key is shown only once. Copy it now.");
    public static string RenameKeyTitle => T("重命名 API 密钥", "Rename API key");
    public static string KeyRenamed => T("密钥名称已更新", "Key renamed");
    public static string RevokeKeyTitle => T("吊销 API 密钥", "Revoke API key");
    public static string KeyRevoked => T("密钥已吊销", "Key revoked");
    public static string HotRestartUnsupported => T("当前平台不支持本机服务热重启。", "This platform can't restart the local service.");
    public static string LocalServiceRestartedApplied => T("本机服务已重启并应用配置", "Local service restarted with the new configuration");

    public static string RenameKeyMessage(string name) =>
        T($"请输入密钥 {name} 的新名称：", $"New name for the key {name}:");

    public static string RevokeKeyMessage(string name) =>
        T($"确定要吊销密钥 {name} 吗？", $"Revoke the key {name}?");
}
