// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>Texts shared by several pages: buttons, states and the text box menu.</summary>
public static partial class Tr
{
    // Buttons
    public static string Ok => T("确定", "OK");
    public static string Confirm => T("确认", "Confirm");
    public static string Cancel => T("取消", "Cancel");
    public static string Close => T("关闭", "Close");
    public static string Back => T("返回", "Back");
    public static string Start => T("启动", "Start");
    public static string Stop => T("停止", "Stop");
    public static string Restart => T("重启", "Restart");
    public static string Refresh => T("刷新", "Refresh");
    public static string Save => T("保存", "Save");
    public static string Delete => T("删除", "Delete");
    public static string Retry => T("重试", "Retry");
    public static string Clear => T("清除", "Clear");
    public static string Edit => T("编辑", "Edit");
    public static string Add => T("添加", "Add");
    public static string Import => T("导入", "Import");
    public static string Export => T("导出", "Export");
    public static string Rename => T("重命名", "Rename");
    public static string ClearAll => T("清空", "Clear");
    public static string MoreActions => T("更多操作", "More actions");

    // Toggle switch and text box menu (UiStringResources)
    public static string On => T("开", "On");
    public static string Off => T("关", "Off");
    public static string Cut => T("剪切", "Cut");
    public static string Copy => T("复制", "Copy");
    public static string Paste => T("粘贴", "Paste");
    public static string CopyId => T("复制 ID", "Copy ID");
    public static string Done => T("完成", "Done");
    public static string GoToConfig => T("前往服务配置", "Open configuration");

    // Gateway facts
    public static string Version => T("版本", "Version");
    public static string Uptime => T("运行时长", "Uptime");
    public static string Address => T("地址", "Address");
    public static string NotConnected => T("未连接", "Not connected");
    public static string NotConnectedToGateway => T("未连接网关。", "Not connected to a gateway.");
    public static string NoConnectedSession => T("当前没有已连接的网关会话。", "No gateway session is connected.");
    public static string CurrentlyNotConnected => T("当前未连接网关。", "Not connected to a gateway.");
    public static string CopiedToClipboard => T("已复制到剪贴板", "Copied to the clipboard");

    /// <summary>"Text: detail", with the colon of each language.</summary>
    public static string WithDetail(string text, string detail) =>
        Locale.IsEnglish ? $"{text}: {detail}" : $"{text}：{detail}";

    /// <summary>Success meter tooltip.</summary>
    public static string SuccessAndFailures(long success, long failure) =>
        T($"成功 {success} · 失败 {failure}", $"{success} succeeded · {failure} failed");
}
