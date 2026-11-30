// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Services;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The settings page: appearance, system behavior, Android background and open source notices.</summary>
public static partial class Tr
{
    public static string SettingsTitle => T("客户端设置", "Client settings");
    public static string SettingsHeading => T("客户端设置与开源许可", "Client settings and open source licenses");
    public static string BasicAppearance => T("基础外观（内置 Fluent2Theme）", "Appearance (built-in Fluent2Theme)");
    public static string FollowSystem => T("跟随系统", "Use system setting");
    public static string LightMode => T("浅色模式", "Light");
    public static string DarkMode => T("深色模式", "Dark");
    public static string SystemAndVault => T("系统行为与凭据库", "System behavior and credential vault");
    public static string CloseToTray => T("关闭主窗口时最小化到系统托盘", "Minimize to the system tray when the window closes");
    public static string StartAtLogin => T("随系统登录自动启动", "Start when I sign in");
    public static string ApplyAutoStart => T("应用自启设置", "Apply startup setting");
    public static string OpenClientStateFolder => T("打开客户端状态目录", "Open client state folder");
    public static string ClearCredentialVault => T("清空本地凭据库", "Clear local credential vault");
    public static string AndroidBackground => T("Android 后台常驻保活", "Keep running in the background on Android");
    public static string RequestIgnoreBatteryOptimizations => T("请求忽略电池优化（后台常驻保活）", "Ask to ignore battery optimization (keeps running in the background)");
    public static string CopySourceOffers => T("复制源码仓库与获取说明", "Copy source repositories and instructions");
    public static string OpenBundledLicenses => T("打开本地随包许可证目录", "Open bundled licenses folder");
    public static string MplSourceOffersHeading => T("MPL-2.0 覆盖软件源代码仓库与获取方式", "Source code of the MPL-2.0 software and how to get it");
    public static string OssNoticesHeading => T("开源许可声明", "Open source notices");

    // Appearance and system groups
    public static string AppearanceSection => T("外观", "Appearance");
    public static string ThemeHeader => T("应用主题", "App theme");
    public static string ThemeDescription => T("跟随系统，或固定使用浅色、深色", "Follow the system, or always use light or dark");
    public static string AccentHeader => T("强调色", "Accent color");
    public static string AccentDescription => T("按钮、选中项和链接使用的颜色", "The color of buttons, selections and links");
    public static string MicaHeader => T("Mica 材质", "Mica");
    public static string MicaDescription => T("让窗口背景透出桌面的色调", "Let the desktop's colors show through the window background");
    public static string LanguageHeader => T("语言", "Language");
    public static string LanguageDescription => T("跟随系统时，中文系统显示中文，其他系统显示英文", "With the system setting, Chinese systems show Chinese and others English");

    /// <summary>The language's own name, the same in every language.</summary>
    public static string LanguageChinese => "中文";

    /// <summary>The language's own name, the same in every language.</summary>
    public static string LanguageEnglish => "English";

    public static string SystemSection => T("系统", "System");
    public static string LicensesSection => T("开源许可", "Open source licenses");
    public static string CloseToTrayDescription => T("网关在后台继续运行，从托盘菜单退出", "The gateway keeps running; quit from the tray menu");
    public static string StartAtLoginDescription => T("改完后点“应用”生效", "Select Apply to save the change");
    public static string ClientStateFolder => T("客户端状态目录", "Client state folder");
    public static string ClearVaultDescription => T("删除这台设备上保存的远程网关管理密钥", "Removes the remote gateway admin keys saved on this device");
    public static string Open => T("打开", "Open");
    public static string Apply => T("应用", "Apply");

    public static string AccentName(ClientAccent accent) => accent switch
    {
        ClientAccent.System => T("系统强调色", "System accent"),
        ClientAccent.Teal => T("青色", "Teal"),
        ClientAccent.Purple => T("紫色", "Purple"),
        ClientAccent.Plum => T("梅红", "Plum"),
        ClientAccent.Slate => T("石板灰", "Slate"),
        _ => T("蓝色", "Blue"),
    };

    // Source offers
    public static string SourceOfferClientInstructions => T("克隆仓库并检出与客户端一致的版本标签（或从对应 GitHub Release 下载源码归档）。", "Clone the repository and check out the tag of this client's version, or download the source archive of the matching GitHub release.");
    public static string SpiderMonkeyComponent => T("SpiderMonkey 158.0.1 (含嵌入补丁)", "SpiderMonkey 158.0.1 (with the embedding patch)");
    public static string SourceOfferSpiderMonkeyInstructions => T("包含构建脚本与 0001-aistudio2api-embedding.patch（亦同步于主仓 tools/spidermonkey/），配合 Mozilla 官方 Firefox 158.0.1 源码包复现。", "Contains the build scripts and 0001-aistudio2api-embedding.patch (also in tools/spidermonkey/ of the main repository); apply them to Mozilla's Firefox 158.0.1 source package.");
    public static string CamoufoxComponent => T("Camoufox 浏览器运行时", "Camoufox browser runtime");
    public static string SourceOfferCamoufoxInstructions => T("桌面端随包置于 bin/camoufox-runtime/（仅解包剔除 addons/UBO 与冗余字体，未修改二进制）；检出官方原仓库对应标签并配合 Firefox 158.0.1 官方源码即可获取完整源码。", "Bundled with the desktop client in bin/camoufox-runtime/ (unpacked without addons/UBO and extra fonts; binaries unchanged). Check out the matching tag of the upstream repository and use it with the Firefox 158.0.1 source for the full source code.");

    // Messages
    public static string BatteryExempt => T("后台保活状态：已豁免电池优化（推荐）", "Background: exempt from battery optimization (recommended)");
    public static string BatteryRestricted => T("后台保活状态：受系统省电限制，建议请求忽略电池优化以防后台网关被系统回收", "Background: limited by battery saving. Ask to ignore battery optimization so the system doesn't stop the gateway.");
    public static string BatterySettingsOpened => T("已打开系统电池优化设置", "Opened the battery optimization settings");
    public static string AutoStartUnsupported => T("当前平台不支持开机自启配置。", "This platform doesn't support starting at sign-in.");
    public static string AutoStartEnabled => T("已开启开机自启", "Starts at sign-in");
    public static string AutoStartDisabled => T("已关闭开机自启", "Doesn't start at sign-in");
    public static string ClearVaultMessage => T("确定要清除本地保存的所有远程网关管理密钥吗？清除后重新连接远程网关需要重新输入密钥。", "Clear all remote gateway admin keys saved on this device? You'll need to enter them again to reconnect.");
    public static string VaultCleared => T("本地凭据库已清空", "Local credential vault cleared");
    public static string SourceOffersCopyHeading => T("MPL-2.0 覆盖软件源代码仓库与获取方式：", "Source code of the MPL-2.0 software and how to get it:");
    public static string SourceOffersCopied => T("已复制 MPL-2.0 源码获取信息", "Copied the MPL-2.0 source information");
    public static string BundledNoticesNotFound => T("当前运行环境未找到随包许可证与源码声明目录（share/doc/ais2api 或 licenses）。", "The bundled licenses and source notices folder (share/doc/ais2api or licenses) wasn't found.");
    public static string BundledNoticesTitle => T("随包许可证与 MPL-2.0 源码声明", "Bundled licenses and MPL-2.0 source notice");
    public static string BundledFolderLabel => T("随包目录：", "Bundled folder: ");
    public static string NoticeFilesMissing => T("目录中未找到 SOURCE_OFFER.md 或 THIRD_PARTY_NOTICES.md。", "SOURCE_OFFER.md and THIRD_PARTY_NOTICES.md weren't found in the folder.");
    public static string TextTruncated => T("\n…（内容较长，已截断展示）", "\n… (truncated)");

    public static string SourceOfferRepository(string url) => T($"  仓库：{url}", $"  Repository: {url}");

    public static string SourceOfferInstructions(string text) => T($"  说明：{text}", $"  Instructions: {text}");
}
