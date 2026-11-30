// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Localization;

/// <summary>The API keys page: managed keys, the config key, connection examples and the new key dialog.</summary>
public static partial class Tr
{
    public static string KeysTitle => T("API 密钥", "API keys");
    public static string RestartPendingTitle => T("配置待重启生效", "Restart pending");
    public static string RestartPendingMessage => T(
        "网关配置有改动，重启网关后才会生效。",
        "Some configuration changes take effect after the gateway restarts.");
    public static string HotRestartLocal => T("热重启本机网关", "Restart the local gateway");
    public static string ManagedKeysSection => T("托管密钥", "Managed keys");
    public static string CreateKeyHeader => T("创建密钥", "Create a key");
    public static string CreateKeyDescription => T("密钥只在创建后显示一次。", "The key is shown only once, right after it is created.");
    public static string NewKeyNamePlaceholder => T("名称", "Name");
    public static string NewKeyName => T("新密钥名称", "Name of the new key");
    public static string CreateKey => T("创建", "Create");
    public static string KeyList => T("密钥列表", "Key list");
    public static string NoManagedKeys => T("还没有托管密钥。", "No managed keys yet.");
    public static string Revoke => T("吊销", "Revoke");
    public static string ConfigKeyHeader => T("配置文件密钥", "Config file key");
    public static string ConfigKeyConfigured => T("已在配置文件里设置 api_key。", "api_key is set in the config file.");
    public static string ConfigKeyNotConfigured => T(
        "配置文件里没有 api_key，只用托管密钥，或不鉴权。",
        "api_key is not set in the config file; only managed keys work, or no authentication.");
    public static string ManagedKey => T("托管密钥", "Managed key");
    public static string ConfigKey => T("配置密钥", "Config key");
    public static string SnippetsSection => T("接入示例", "Connection examples");
    public static string BaseUrlHeader => T("接入地址", "Base URL");
    public static string CopyAddress => T("复制地址", "Copy address");
    public static string SampleModelHeader => T("示例模型", "Sample model");
    public static string SampleModelDescription => T("示例代码里使用的模型。", "The model the examples use.");
    public static string CopyCode => T("复制代码", "Copy code");
    public static string CopyAndClose => T("复制并关闭", "Copy and close");
    public static string NewKeyWarning => T(
        "这是唯一一次显示完整密钥，关闭后无法再查看。请复制并妥善保存。",
        "This is the only time the full key is shown. Copy it and keep it safe.");
    public static string NewKeyLabel => T("密钥", "Key");
    public static string KeyCopied => T("已复制密钥", "Key copied");
    public static string EnterKeyName => T("请输入密钥名称。", "Enter a key name.");
    public static string KeyCreated => T("已创建新 API 密钥", "API key created");
    public static string RenameKeyTitle => T("重命名 API 密钥", "Rename API key");
    public static string KeyRenamed => T("密钥名称已更新", "Key renamed");
    public static string RevokeKeyTitle => T("吊销 API 密钥", "Revoke API key");
    public static string KeyRevoked => T("密钥已吊销", "Key revoked");
    public static string HotRestartUnsupported => T("当前平台不支持本机服务热重启。", "This platform can't restart the local service.");
    public static string LocalServiceRestartedApplied => T("本机服务已重启并应用配置", "Local service restarted with the new configuration");

    public static string KeyDescription(string source, string created) =>
        T($"{source} · 创建于 {created}", $"{source} · created {created}");

    public static string RenameKeyMessage(string name) =>
        T($"请输入密钥 {name} 的新名称：", $"New name for the key {name}:");

    public static string RevokeKeyMessage(string name) =>
        T($"确定要吊销密钥 {name} 吗？", $"Revoke the key {name}?");
}
