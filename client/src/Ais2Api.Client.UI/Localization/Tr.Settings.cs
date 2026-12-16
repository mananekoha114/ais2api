// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Services;

namespace Ais2Api.Client.UI.Localization;

/// <summary>The settings page: appearance, system behavior, data, about and open source notices.</summary>
public static partial class Tr
{
    public static string SettingsTitle => T("客户端设置", "Client settings");
    public static string FollowSystem => T("跟随系统", "Use system setting");
    public static string CloseToTray => T("关闭主窗口时最小化到系统托盘", "Minimize to the system tray when the window closes");
    public static string StartAtLogin => T("随系统登录自动启动", "Start when I sign in");
    public static string ClearCredentialVault => T("清空本地凭据库", "Clear local credential vault");
    public static string AndroidBackground => T("Android 后台常驻保活", "Keep running in the background on Android");
    public static string RequestIgnoreBatteryOptimizations => T("请求忽略电池优化（后台常驻保活）", "Ask to ignore battery optimization (keeps running in the background)");
    public static string CopySourceOffers => T("复制全部", "Copy all");
    public static string OpenBundledLicenses => T("打开许可目录", "Open licenses folder");
    public static string MplSourceOffersHeading => T("MPL-2.0 源码获取", "MPL-2.0 source code");
    public static string MplSourceOffersDescription => T("以 MPL-2.0 发布的组件，以及获取其源码的仓库", "Components released under MPL-2.0 and the repositories with their source");
    public static string CopyRepositoryUrl => T("复制仓库地址", "Copy the repository address");
    public static string OssNoticesHeading => T("第三方许可", "Third-party licenses");
    public static string OssNoticesDescription => T("客户端与网关使用的开源组件", "Open source components of the client and the gateway");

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
    public static string NotificationsSection => T("通知", "Notifications");
    public static string NotificationsMuted => T("全局免打扰", "Do not disturb");
    public static string NotificationsMutedDescription => T("静音全部网关与后台告警通知，同时保留下方分类选择以便随时恢复", "Mutes all gateway and background alert notifications while preserving category switches below");
    public static string MotionAndReadingSection => T("动效与阅读", "Motion and reading");
    public static string ReducedMotionHeader => T("减少动态效果", "Reduce motion");
    public static string ReducedMotionDescription => T("关闭页面切换动画与滚轮平滑缓动，立即生效", "Disables page transition animations and smooth wheel gliding immediately");
    public static string PageTransitionsHeader => T("页面切换动画", "Page transitions");
    public static string PageTransitionsDescription => T("在模块之间切换时使用淡入淡出过渡", "Fades between pages when navigating between sections");
    public static string SmoothScrollHeader => T("滚轮平滑滚动", "Smooth wheel scrolling");
    public static string SmoothScrollDescription => T("让鼠标滚轮按帧平滑滑动而非单帧跳转；关闭或开启减少动态效果后直接跳转", "Glides notched mouse wheel steps smoothly across frames; jumps directly when off or reduced motion is on");
    public static string SmoothScrollSpeedHeader => T("滚轮滚动速度", "Wheel scroll speed");
    public static string SmoothScrollSpeedDescription => T("调整单格鼠标滚轮的滚动距离倍率（0.5×–3.0×）", "Multiplier for distance scrolled per mouse wheel notch (0.5×–3.0×)");
    public static string LogWrapLinesHeader => T("日志自动换行", "Wrap log lines");
    public static string LogWrapLinesDescription => T("在日志页中自动折行显示长条目，同时可在日志页工具栏随时切换", "Wraps long lines in the logs viewer; also toggleable directly from the logs toolbar");
    public static string LogFontSizeHeader => T("日志字号", "Log font size");
    public static string LogFontSizeDescription => T("调整日志列表与详情面板的等宽字体大小（10–20 px）", "Monospace font size for the log list and details pane (10–20 px)");
    public static string AndroidWakeLockHeader => T("Android 后台唤醒锁模式", "Android background WakeLock mode");
    public static string AndroidWakeLockDescription => T("控制前台服务保活策略：自动续期（每 45 分钟续约 60 分钟锁，推荐）、单次 6 小时或关闭省电；运行中切换立即生效", "Controls foreground service WakeLock strategy: auto-renew (60m lease renewed every 45m, recommended), timed 6h, or off; applies live while running");
    public static string WakeLockModeAutoRenew => T("自动续期（推荐，60 分钟租约每 45 分钟续期）", "Auto-renew (recommended, 60m lease renewed every 45m)");
    public static string WakeLockModeTimed6h => T("单次定时 6 小时", "Timed 6 hours");
    public static string WakeLockModeOff => T("关闭唤醒锁（最省电）", "Off (maximum battery saving)");
    public static string NotifyQuotaExhausted => T("账号每日额度耗尽", "Account daily quota exhausted");
    public static string NotifyQuotaExhaustedDescription => T("账号触发每日限额冷却时提醒", "Notify when an account enters daily quota cooldown");
    public static string NotifyAccountInvalid => T("账号失效或需要重新登录", "Account expired or needs sign-in");
    public static string NotifyAccountInvalidDescription => T("账号登录过期、认证失败或需同意条款时提醒", "Notify when sign-in expires, authentication fails, or terms acceptance is required");
    public static string NotifyBackendSwitched => T("浏览器后端自动切换", "Browser backend switched");
    public static string NotifyBackendSwitchedDescription => T("账号临时切换浏览器后端时提醒", "Notify when an account temporarily switches browser backends");
    public static string NotifyServiceDown => T("网关停止或连接中断", "Gateway stopped or disconnected");
    public static string NotifyServiceDownDescription => T("网关意外停止或与客户端断开连接时提醒", "Notify when a gateway stops or disconnects unexpectedly");
    public static string NotifyLocalGatewayFailed => T("本机网关启动失败", "Local gateway failed to start");
    public static string NotifyLocalGatewayFailedDescription => T("本机网关启动或重启失败时提醒", "Notify when starting or restarting the local gateway fails");
    public static string LicensesSection => T("开源许可", "Open source licenses");
    public static string AutoStartLocalGateway => T("启动客户端时自动拉起并连接本机网关", "Start and connect the local gateway on launch");
    public static string AutoStartLocalGatewayDescription => T("打开客户端时自动启动这台设备上的网关并通过本机 IPC 连接", "Starts the gateway on this device and connects over local IPC when the client opens");
    public static string LocalGatewayStartupModeHeader => T("启动时本机网关策略", "Local gateway on launch");
    public static string LocalGatewayStartupModeDescription => T("决定打开客户端时如何处理本机网关：自动拉起或附着、仅附着已有本机进程，或保持手动", "Choose whether launching the client starts or attaches to the local gateway, attaches only, or stays manual");
    public static string StartupModeStartOrAttach => T("自动拉起并附着（默认）", "Start or attach automatically (default)");
    public static string StartupModeAttachOnly => T("仅附着已有本机网关", "Attach to running gateway only");
    public static string StartupModeManual => T("手动控制", "Manual");
    public static string StartMinimizedHeader => T("自启时静默最小化到托盘", "Start minimized to tray at sign-in");
    public static string StartMinimizedDescription => T("开启开机自启时附加 --minimized 参数，登录后无窗驻留托盘并照常连接网关", "Adds --minimized to the sign-in entry so the client launches quietly in the tray while running startup connections");
    public static string TrayLeftClickHeader => T("托盘左键点击行为", "Tray icon left-click action");
    public static string TrayLeftClickDescription => T("单击系统托盘图标时是仅唤起主窗口，还是在显示与隐藏之间切换", "Choose whether clicking the tray icon always activates the window or toggles visibility");
    public static string TrayActionActivate => T("显示并激活主窗口（默认）", "Show and activate window (default)");
    public static string TrayActionToggle => T("切换显示或隐藏主窗口", "Toggle show / hide window");
    public static string LocalGatewayOverridesHeading => T("本机网关高级覆盖", "Advanced local gateway overrides");
    public static string LocalGatewayOverridesDescription => T("可选自定义网关二进制路径、配置文件与额外环境变量；留空使用默认设置，下次启动或重启本机网关生效", "Optional custom binary path, config file, and extra environment variables; empty uses defaults and applies on next gateway start");
    public static string LocalGatewayExeOverrideHeader => T("自定义网关可执行文件", "Custom gateway executable");
    public static string LocalGatewayExeOverrideDescription => T("指定外部 ais2api 可执行文件完整路径；留空自动使用内置或 PATH 中的网关", "Full path to a custom ais2api binary; leave empty to use the bundled or PATH binary");
    public static string LocalGatewayConfigOverrideHeader => T("自定义网关配置文件", "Custom gateway config file");
    public static string LocalGatewayConfigOverrideDescription => T("指定要传递给 --config 的 config.json 路径；留空使用客户端默认目录", "Path passed to --config; leave empty to use the default client config file");
    public static string LocalGatewayExtraEnvHeader => T("额外环境变量", "Extra environment variables");
    public static string LocalGatewayExtraEnvDescription => T("每行一条 KEY=VALUE（支持 # 注释），传给本机托管网关；诊断导出时含密钥关键字的变量会自动脱敏", "One KEY=VALUE per line (# comments allowed) passed to the hosted gateway; secret-like keys are redacted in diagnostics");
    public static string LocalGatewayExtraEnvInvalidLine(string line) => T($"环境变量格式无效（需 KEY=VALUE）：{line}", $"Invalid environment variable line (expected KEY=VALUE): {line}");
    public static string ResetWindowPlacementHeader => T("重置窗口位置与大小", "Reset window position and size");
    public static string ResetWindowPlacementDescription => T("清除已记住的窗口坐标，立即恢复默认尺寸并居中显示", "Clears saved window bounds, restores the default size, and centers the window");
    public static string ResetWindowPlacementButton => T("重置位置", "Reset bounds");
    public static string WindowPlacementReset => T("窗口位置与大小已重置", "Window position and size reset");
    public static string ResetClientSettingsHeader => T("重置客户端默认设置", "Reset client settings to defaults");
    public static string ResetClientSettingsDescription => T("恢复外观、语言、系统、动效、通知和本机覆盖为默认值；已保存的网关档案与凭据库密钥不受影响", "Restores appearance, language, system, motion, notification, and local override preferences while keeping gateway profiles and credentials");
    public static string ResetClientSettingsButton => T("重置设置", "Reset defaults");
    public static string ResetClientSettingsMessage => T("确定要将全部客户端偏好恢复为默认值吗？已保存的网关档案和凭据库密钥将被保留。", "Reset all client preferences to their defaults? Saved gateway profiles and credential vault secrets will be kept.");
    public static string ClientSettingsReset => T("客户端设置已恢复为默认值", "Client settings reset to defaults");
    public static string CloseToTrayDescription => T("网关在后台继续运行，从托盘菜单退出", "The gateway keeps running; quit from the tray menu");
    public static string StartAtLoginDescription => T("登录系统时自动打开客户端", "Opens the client when you sign in");
    public static string ClientStateFolder => T("客户端状态目录", "Client state folder");
    public static string ClearVaultDescription => T("删除这台设备上保存的远程网关管理密钥", "Removes the remote gateway admin keys saved on this device");
    public static string Open => T("打开", "Open");

    // Data and about groups
    public static string DataSection => T("数据", "Data");
    public static string VaultHeader => T("凭据库", "Credential vault");
    public static string VaultPersistent => T("远程网关的管理密钥保存在系统凭据库中", "Remote gateway admin keys are kept in the system credential store");
    public static string VaultMemoryOnly => T("这台设备没有可用的系统凭据库，管理密钥只保存在内存中，退出后需要重新输入", "No system credential store is available: admin keys stay in memory and must be entered again after quitting");
    public static string AboutSection => T("关于", "About");
    public static string AppName => T("ais2api 客户端", "ais2api client");

    public static string AppVersionLine(string version) => T($"版本 {version} · MPL-2.0 许可", $"Version {version} · MPL-2.0 license");

    public static string ThemeModeName(ClientThemeMode mode) => mode switch
    {
        ClientThemeMode.Light => T("浅色", "Light"),
        ClientThemeMode.Dark => T("深色", "Dark"),
        _ => T("跟随系统", "System"),
    };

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

    // What each open source component does
    public static string OssNoteAis2Api => T("C++ 网关与跨平台 Avalonia 客户端", "The C++ gateway and the cross-platform Avalonia client");
    public static string OssNoteSpiderMonkey => T("内嵌的 Firefox JavaScript 引擎与 Unicode 运行库", "The embedded Firefox JavaScript engine and Unicode runtime");
    public static string OssNoteCamoufox => T("随包的防指纹 Firefox 浏览器运行时与启动器", "The bundled anti-fingerprinting Firefox runtime and its launcher");
    public static string OssNoteFpgen => T("浏览器指纹生成器与内嵌的统计模型", "The browser fingerprint generator and its embedded statistical model");
    public static string OssNoteCurlImpersonate => T("Firefox 的 TLS 与 HTTP/2 网络指纹栈", "The Firefox TLS and HTTP/2 network fingerprint stack");
    public static string OssNoteTokenizer => T("在本机统计提示词 Token 数的分词器", "The tokenizer that counts prompt tokens locally");
    public static string OssNoteWaaPort => T("WAA 运行时兼容层", "The WAA runtime compatibility layer");
    public static string OssNoteCppLibraries => T("C++ 网络、加密、存储、归档与 URL 库", "C++ networking, cryptography, storage, archive and URL libraries");
    public static string OssNoteAvalonia => T("跨平台 .NET 界面框架与 Fluent2 主题", "The cross-platform .NET UI framework and its Fluent2 theme");
    public static string OssNoteDotNet => T(".NET 10 NativeAOT 运行时、System.IO.Pipelines 与 System.Text.Json", "The .NET 10 NativeAOT runtime, System.IO.Pipelines and System.Text.Json");
    public static string OssNoteMvvmToolkit => T("源码生成、兼容 AOT 的 MVVM 工具包", "The source-generated, AOT-compatible MVVM toolkit");
    public static string OssNoteSkia => T("2D 渲染、文字排版与 OpenGL ES 转换层", "2D rendering, text shaping and the OpenGL ES translation layer");
    public static string OssNoteDBus => T("Linux 桌面集成与 Secret Service 使用的 D-Bus 协议库", "The D-Bus protocol library for Linux desktop integration and the Secret Service");
    public static string OssNoteFluentIcons => T("与 WebUI 共用的 Microsoft 图标集，以矢量路径内嵌", "Microsoft's icon set, shared with the WebUI and embedded as vector paths");
    public static string OssNoteAndroidX => T("APK 中随附的 Android 支持库", "The Android support libraries bundled in the APK");
    public static string OssNoteAndroidBindings => T("随附 Android 库的托管绑定", "Managed bindings for the bundled Android libraries");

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
