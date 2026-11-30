// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Text;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record OssLicenseNotice(string Component, string License, string Notes);

public sealed record MplSourceOfferNotice(
    string Component,
    string VersionTag,
    string RepositoryUrl,
    string Instructions);

/// <summary>
/// Module 10: Client preferences (theme, minimize-to-tray, auto-start), local credential vault cleanup,
/// MPL-2.0 source code offers, and open-source license notices.
/// </summary>
public sealed partial class SettingsViewModel : ModuleViewModelBase
{
    public SettingsViewModel(UiAppContext context)
        : base(context, NavigationModule.Settings, "客户端设置")
    {
        SelectedThemeMode = context.Theme.CurrentMode;
        CloseToTray = context.SystemIntegration.SupportsTray;

        MplSourceOffers.Add(new MplSourceOfferNotice(
            "ais2api & ais2api-client",
            "MPL-2.0 (v0.2.0)",
            "https://github.com/mananekoha114/ais2api",
            "克隆仓库并检出与客户端一致的版本标签（或从对应 GitHub Release 下载源码归档）。"));
        MplSourceOffers.Add(new MplSourceOfferNotice(
            "SpiderMonkey 158.0.1 (含嵌入补丁)",
            "MPL-2.0 (spidermonkey-158.0.1-r2)",
            "https://github.com/mananekoha114/ais2api-spidermonkey",
            "包含构建脚本与 0001-aistudio2api-embedding.patch（亦同步于主仓 tools/spidermonkey/），配合 Mozilla 官方 Firefox 158.0.1 源码包复现。"));
        MplSourceOffers.Add(new MplSourceOfferNotice(
            "Camoufox 浏览器运行时",
            "MPL-2.0 (v158.0.1-beta.41)",
            "https://github.com/daijro/camoufox",
            "桌面端随包置于 bin/camoufox-runtime/（仅解包剔除 addons/UBO 与冗余字体，未修改二进制）；检出官方原仓库对应标签并配合 Firefox 158.0.1 官方源码即可获取完整源码。"));

        OssNotices.Add(new OssLicenseNotice("ais2api & ais2api-client", "MPL-2.0", "Core C++ gateway & cross-platform Avalonia client."));
        OssNotices.Add(new OssLicenseNotice("SpiderMonkey 158.0.1 & ICU", "MPL-2.0 / Unicode-3.0", "Embedded Firefox JavaScript engine and Unicode runtime."));
        OssNotices.Add(new OssLicenseNotice("Camoufox 158.0.1-beta.41 & Camoufox Launcher", "MPL-2.0 / MIT", "Bundled anti-fingerprint Firefox browser runtime & launcher."));
        OssNotices.Add(new OssLicenseNotice("fpgen & Embedded Model (model-2/2026)", "Apache-2.0", "Browser fingerprint generator and embedded statistical model."));
        OssNotices.Add(new OssLicenseNotice("curl-impersonate / BoringSSL / nghttp2 / brotli", "curl / MIT / Apache-2.0 / OpenSSL / ISC", "Firefox TLS/HTTP2 network fingerprint stack."));
        OssNotices.Add(new OssLicenseNotice("Gemma 4 Tokenizer", "Apache-2.0", "Local prompt token counting tokenizer."));
        OssNotices.Add(new OssLicenseNotice("AIStudio2API WAA Port", "MIT", "WAA runtime compatibility layer."));
        OssNotices.Add(new OssLicenseNotice("Boost / OpenSSL / SQLite / libarchive / zstd / ada-url", "BSL-1.0 / Apache-2.0 / Public Domain / BSD", "Core C++ networking, cryptography, storage, archive, and URL libraries."));
        OssNotices.Add(new OssLicenseNotice("Avalonia UI", "MIT", "Cross-platform .NET UI framework & Fluent2Theme."));
        OssNotices.Add(new OssLicenseNotice(".NET 10 Runtime & BCL", "MIT", ".NET 10 NativeAOT runtime, System.IO.Pipelines, System.Text.Json."));
        OssNotices.Add(new OssLicenseNotice("CommunityToolkit.Mvvm", "MIT", "Source-generated AOT-compatible MVVM toolkit."));
        OssNotices.Add(new OssLicenseNotice("SkiaSharp & HarfBuzzSharp & ANGLE", "MIT / BSD-3-Clause", "2D rendering, text shaping, and OpenGL ES translation layer."));
        OssNotices.Add(new OssLicenseNotice("Tmds.DBus.Protocol", "MIT", "Linux D-Bus protocol library for desktop integration & Secret Service."));
        OssNotices.Add(new OssLicenseNotice("Fluent System Icons", "MIT", "Microsoft icon set shared with the WebUI, embedded as vector paths."));
        if (OperatingSystem.IsAndroid())
        {
            OssNotices.Add(new OssLicenseNotice("AndroidX / Kotlin / kotlinx / Guava ListenableFuture / JSpecify / JetBrains Annotations", "Apache-2.0", "Android support libraries bundled in the APK."));
            OssNotices.Add(new OssLicenseNotice(".NET for Android bindings (Xamarin.*)", "MIT", "Managed bindings for the bundled Android libraries."));
        }
    }

    public bool SupportsTray => Context.SystemIntegration.SupportsTray;
    public bool SupportsAutoStart => Context.SystemIntegration.SupportsAutoStart;
    public bool SupportsBatteryOptimizationGuide => Context.SystemIntegration.SupportsBatteryOptimizationGuide;
    public bool IsPersistentVaultAvailable => Context.CredentialVault.IsPersistentStorageAvailable;
    public string ClientStateDir => Context.PlatformPaths.Resolve().ClientStateDir;
    public bool HasBundledNoticesDirectory => !string.IsNullOrWhiteSpace(Context.PlatformPaths.FindBundledNoticesDirectory());

    public ObservableCollection<MplSourceOfferNotice> MplSourceOffers { get; } = [];
    public ObservableCollection<OssLicenseNotice> OssNotices { get; } = [];

    [ObservableProperty]
    private ClientThemeMode _selectedThemeMode = ClientThemeMode.System;

    [ObservableProperty]
    private bool _closeToTray;

    [ObservableProperty]
    private bool _autoStartEnabled;

    [ObservableProperty]
    private bool _isIgnoringBatteryOptimizations = true;

    [ObservableProperty]
    private string _batteryOptimizationStatusText = "后台保活状态：已豁免电池优化";

    partial void OnSelectedThemeModeChanged(ClientThemeMode value)
    {
        Context.Theme.ApplyTheme(value);
    }

    public override async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (SupportsAutoStart)
        {
            try
            {
                AutoStartEnabled = await Context.SystemIntegration.GetAutoStartEnabledAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Ignore platform auto-start read errors.
            }
        }

        if (SupportsBatteryOptimizationGuide)
        {
            await RefreshBatteryOptimizationStatusAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    public Task RequestIgnoreBatteryOptimizationsAsync() => RunSafelyAsync(async () =>
    {
        if (!SupportsBatteryOptimizationGuide)
        {
            return;
        }

        await Context.SystemIntegration.RequestIgnoreBatteryOptimizationsAsync().ConfigureAwait(false);
        await RefreshBatteryOptimizationStatusAsync().ConfigureAwait(false);
    }, "已打开系统电池优化设置");

    private async Task RefreshBatteryOptimizationStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            bool ignoring = await Context.SystemIntegration
                .IsIgnoringBatteryOptimizationsAsync(cancellationToken)
                .ConfigureAwait(false);
            Context.Dispatcher.Post(() =>
            {
                IsIgnoringBatteryOptimizations = ignoring;
                BatteryOptimizationStatusText = ignoring
                    ? "后台保活状态：已豁免电池优化（推荐）"
                    : "后台保活状态：受系统省电限制，建议请求忽略电池优化以防后台网关被系统回收";
            });
        }
        catch
        {
            // Ignore platform battery status query errors.
        }
    }

    [RelayCommand]
    public Task SetThemeModeAsync(ClientThemeMode mode)
    {
        SelectedThemeMode = mode;
        return Task.CompletedTask;
    }

    [RelayCommand]
    public Task ToggleAutoStartAsync() => RunSafelyAsync(async () =>
    {
        if (!SupportsAutoStart)
        {
            throw new PlatformNotSupportedException("当前平台不支持开机自启配置。");
        }

        await Context.SystemIntegration.SetAutoStartEnabledAsync(AutoStartEnabled).ConfigureAwait(false);
    }, AutoStartEnabled ? "已开启开机自启" : "已关闭开机自启");

    [RelayCommand]
    public Task ClearCredentialVaultAsync() => RunSafelyAsync(async () =>
    {
        bool confirmed = await Context.Dialogs.ConfirmAsync(
                "清空本地凭据库",
                "确定要清除本地保存的所有远程网关管理密钥吗？清除后重新连接远程网关需要重新输入密钥。",
                "清空")
            .ConfigureAwait(false);
        if (!confirmed)
        {
            return;
        }

        await Context.CredentialVault.ClearAsync().ConfigureAwait(false);
    }, "本地凭据库已清空");

    [RelayCommand]
    public Task OpenClientStateDirectoryAsync() => RunSafelyAsync(async () =>
    {
        await Context.SystemIntegration.OpenDirectoryAsync(ClientStateDir).ConfigureAwait(false);
    });

    [RelayCommand]
    public Task CopyMplSourceOffersAsync() => RunSafelyAsync(async () =>
    {
        StringBuilder sb = new();
        sb.AppendLine("MPL-2.0 覆盖软件源代码仓库与获取方式：");
        foreach (MplSourceOfferNotice offer in MplSourceOffers)
        {
            sb.AppendLine($"- {offer.Component} [{offer.VersionTag}]");
            sb.AppendLine($"  仓库：{offer.RepositoryUrl}");
            sb.AppendLine($"  说明：{offer.Instructions}");
        }

        await Context.SystemIntegration.CopyTextAsync(sb.ToString().TrimEnd()).ConfigureAwait(false);
    }, "已复制 MPL-2.0 源码获取信息");

    [RelayCommand]
    public Task OpenBundledNoticesDirectoryAsync() => RunSafelyAsync(async () =>
    {
        string? dir = Context.PlatformPaths.FindBundledNoticesDirectory();
        if (string.IsNullOrWhiteSpace(dir))
        {
            throw new DirectoryNotFoundException("当前运行环境未找到随包许可证与源码声明目录（share/doc/ais2api 或 licenses）。");
        }

        try
        {
            await Context.SystemIntegration.OpenDirectoryAsync(dir).ConfigureAwait(false);
        }
        catch (PlatformNotSupportedException)
        {
            string summary = ReadBundledNoticesSummary(dir);
            await Context.Dialogs.ShowInfoAsync("随包许可证与 MPL-2.0 源码声明", summary).ConfigureAwait(false);
        }
    });

    internal static string ReadBundledNoticesSummary(string noticesDir)
    {
        var sb = new StringBuilder();
        sb.Append("随包目录：").AppendLine(noticesDir);

        string sourceOfferPath = Path.Combine(noticesDir, "SOURCE_OFFER.md");
        if (File.Exists(sourceOfferPath))
        {
            sb.AppendLine();
            sb.AppendLine("── SOURCE_OFFER.md ──");
            sb.AppendLine(ReadBoundedText(sourceOfferPath, 6000));
        }

        string noticesPath = Path.Combine(noticesDir, "THIRD_PARTY_NOTICES.md");
        if (File.Exists(noticesPath))
        {
            sb.AppendLine();
            sb.AppendLine("── THIRD_PARTY_NOTICES.md ──");
            sb.AppendLine(ReadBoundedText(noticesPath, 6000));
        }

        if (!File.Exists(sourceOfferPath) && !File.Exists(noticesPath))
        {
            sb.AppendLine();
            sb.AppendLine("目录中未找到 SOURCE_OFFER.md 或 THIRD_PARTY_NOTICES.md。");
        }

        return sb.ToString().TrimEnd();
    }

    private static string ReadBoundedText(string filePath, int maxChars)
    {
        string content = File.ReadAllText(filePath, Encoding.UTF8).Trim();
        if (content.Length <= maxChars)
        {
            return content;
        }

        return string.Concat(content.AsSpan(0, maxChars), "\n…（内容较长，已截断展示）");
    }
}
