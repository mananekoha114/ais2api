// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Ais2Api.Acp.Protocol;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Xunit;

namespace Ais2Api.Client.Android.Tests;

public sealed class AndroidPlatformAndMobileUiTests
{
    [Fact]
    public void ResolveAndroidLayout_ResolvesExpectedPaths_AndKeepsUnixSocketUnder104Bytes()
    {
        const string nativeLibDir = "/data/app/~~abc123==/io.github.mananekoha114.ais2api-xyz==/lib/arm64/";
        const string filesDir = "/data/user/0/io.github.mananekoha114.ais2api/files/";

        PlatformPaths paths = PathResolutionRules.ResolveAndroidLayout(nativeLibDir, filesDir);

        Assert.Equal("/data/app/~~abc123==/io.github.mananekoha114.ais2api-xyz==/lib/arm64", paths.AppDir);
        Assert.False(paths.IsPortable);
        Assert.True(paths.SupportsLocalGatewayHost);
        Assert.Equal("/data/user/0/io.github.mananekoha114.ais2api/files/config.json", paths.ConfigFile);
        Assert.Equal("/data/user/0/io.github.mananekoha114.ais2api/files/data", paths.DataDir);
        Assert.Equal("/data/user/0/io.github.mananekoha114.ais2api/files/client", paths.ClientStateDir);
        Assert.Equal("/data/user/0/io.github.mananekoha114.ais2api/files/data/service.log", paths.ServiceLogFile);
        Assert.Equal("/data/user/0/io.github.mananekoha114.ais2api/files/data/service.1.log", paths.ServiceLogRotatedFile);

        string sockPath = $"{paths.DataDir}/{AcpProtocolConstants.UnixSocketFileName}";
        int utf8ByteCount = Encoding.UTF8.GetByteCount(sockPath);
        Assert.True(utf8ByteCount < 104, $"Expected Android acp.sock path < 104 bytes, got {utf8ByteCount}: {sockPath}");
    }

    [Fact]
    public void FindServiceExecutable_FindsLibAis2ApiExecSo()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ais2api-android-exec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string soPath = Path.Combine(tempRoot, PathResolutionRules.AndroidNativeExecutableName);
            File.WriteAllBytes(soPath, [0x7F, (byte)'E', (byte)'L', (byte)'F']);

            string? explicitFound = PathResolutionRules.FindServiceExecutable(
                tempRoot,
                executableName: PathResolutionRules.AndroidNativeExecutableName);
            string? fallbackFound = PathResolutionRules.FindServiceExecutable(tempRoot);

            Assert.Equal(Path.GetFullPath(soPath), explicitFound);
            Assert.Equal(Path.GetFullPath(soPath), fallbackFound);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void PemCertificateFormatter_FormatsDeterministic64ColumnLfPemBundle()
    {
        byte[] cert1 = Enumerable.Range(0, 120).Select(static i => (byte)(i * 3 + 1)).ToArray();
        byte[] cert2 = Enumerable.Range(0, 48).Select(static i => (byte)(255 - i)).ToArray();

        string pemA = PemCertificateFormatter.FormatPemBundle([ReadOnlyMemory<byte>.Empty, cert1, cert2]);
        string pemB = PemCertificateFormatter.FormatPemBundle([cert1, ReadOnlyMemory<byte>.Empty, cert2]);

        Assert.Equal(pemA, pemB);
        Assert.DoesNotContain("\r", pemA, StringComparison.Ordinal);

        string[] lines = pemA.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("-----BEGIN CERTIFICATE-----", lines[0]);
        Assert.Equal("-----END CERTIFICATE-----", lines[^1]);

        foreach (string line in lines)
        {
            if (!line.StartsWith("-----", StringComparison.Ordinal))
            {
                Assert.InRange(line.Length, 1, PemCertificateFormatter.LineWidth);
            }
        }

        // Round-trip both certificates back to original DER bytes.
        var decodedCerts = new List<byte[]>();
        var currentBase64 = new StringBuilder();
        foreach (string line in lines)
        {
            if (line == "-----BEGIN CERTIFICATE-----")
            {
                currentBase64.Clear();
            }
            else if (line == "-----END CERTIFICATE-----")
            {
                decodedCerts.Add(Convert.FromBase64String(currentBase64.ToString()));
            }
            else
            {
                currentBase64.Append(line);
            }
        }

        Assert.Equal(2, decodedCerts.Count);
        Assert.Equal(cert1, decodedCerts[0]);
        Assert.Equal(cert2, decodedCerts[1]);
    }

    [Fact]
    public void GatewayNotificationFormatter_FormatsAllLifecycleStates()
    {
        GatewayNotificationContent starting = GatewayNotificationFormatter.Format("http://127.0.0.1:18451", isRunning: false);
        Assert.Equal("ais2api 本地网关", starting.Title);
        Assert.Contains("正在启动", starting.Body);

        GatewayNotificationContent ready = GatewayNotificationFormatter.Format("http://127.0.0.1:18451/", isRunning: true);
        Assert.Equal("127.0.0.1:18451 · 就绪", ready.Body);

        GatewayNotificationContent active = GatewayNotificationFormatter.Format("http://127.0.0.1:18451", isRunning: true, activeRequests: 2);
        Assert.Equal("127.0.0.1:18451 · 活跃生成 2", active.Body);

        GatewayNotificationContent queued = GatewayNotificationFormatter.Format("http://127.0.0.1:18451", isRunning: true, activeRequests: 1, queuedRequests: 3);
        Assert.Equal("127.0.0.1:18451 · 活跃生成 1 · 排队 3", queued.Body);
    }

    [Fact]
    public async Task AvaloniaDialogService_UnderSingleViewLifetime_DelegatesConfirmPromptAndInfoToShellModalHost()
    {
        var dialogService = new AvaloniaDialogService(ownerWindowProvider: static () => null);
        await using MainShellViewModel shell = CreateMobileShell(dialogService, out _);

        // 1. ConfirmAsync -> accept & cancel.
        Task<bool> confirmYesTask = dialogService.ConfirmAsync("停止服务", "确定停止本地网关？", "停止", "返回");
        Assert.True(shell.IsModalOpen);
        Assert.Equal("停止服务", shell.ModalTitle);
        Assert.Equal("确定停止本地网关？", shell.ModalMessage);
        Assert.False(shell.IsModalPromptVisible);
        Assert.True(shell.IsModalCancelVisible);
        shell.ConfirmModal();
        Assert.True(await confirmYesTask);
        Assert.False(shell.IsModalOpen);

        Task<bool> confirmNoTask = dialogService.ConfirmAsync("清空凭据", "确定清空？");
        Assert.True(shell.IsModalOpen);
        shell.CancelModal();
        Assert.False(await confirmNoTask);
        Assert.False(shell.IsModalOpen);

        // 2. PromptAsync with password masking -> accept & cancel.
        Task<string?> promptTask = dialogService.PromptAsync("解锁保险箱", "输入 .ais2vault 密码", "至少 8 位", isSecret: true, confirmText: "解锁");
        Assert.True(shell.IsModalOpen);
        Assert.True(shell.IsModalPromptVisible);
        Assert.Equal('●', shell.ModalPasswordChar);
        Assert.Equal("至少 8 位", shell.ModalPromptPlaceholder);
        shell.ModalPromptText = "SecretVault#2026";
        shell.ConfirmModal();
        Assert.Equal("SecretVault#2026", await promptTask);
        Assert.False(shell.IsModalOpen);
        Assert.Equal(string.Empty, shell.ModalPromptText);

        Task<string?> cancelledPromptTask = dialogService.PromptAsync("输入名称", "请输入配置名称");
        Assert.True(shell.IsModalOpen);
        Assert.Equal('\0', shell.ModalPasswordChar);
        shell.CancelModal();
        Assert.Null(await cancelledPromptTask);

        // 3. ShowInfoAsync -> single close button.
        Task infoTask = dialogService.ShowInfoAsync("许可声明", "MPL-2.0 Source Offer");
        Assert.True(shell.IsModalOpen);
        Assert.False(shell.IsModalCancelVisible);
        Assert.False(shell.IsModalPromptVisible);
        Assert.Equal("MPL-2.0 Source Offer", shell.ModalMessage);
        shell.ConfirmModal();
        await infoTask;
        Assert.False(shell.IsModalOpen);
    }

    [Fact]
    public async Task MainShellViewModel_CombinesSafeAreaAndInputPaneInsets_AndSwitchesNarrowLayout()
    {
        var dialogService = new AvaloniaDialogService(ownerWindowProvider: static () => null);
        await using MainShellViewModel shell = CreateMobileShell(dialogService, out _);

        shell.UpdateViewportWidth(412.0);
        Assert.True(shell.IsNarrowMode);
        Assert.False(shell.IsDesktopMode);

        shell.UpdateSafeAreaPadding(new Thickness(0, 36, 0, 24));
        Assert.Equal(new Thickness(0, 36, 0, 24), shell.EffectiveShellPadding);

        // Soft keyboard opens (310px): bottom uses max(24, 310) without double-counting nav bar.
        shell.UpdateInputPaneBottomInset(310.0);
        Assert.Equal(new Thickness(0, 36, 0, 310), shell.EffectiveShellPadding);

        // Invalid / closed keyboard restores SafeArea bottom inset.
        shell.UpdateInputPaneBottomInset(double.NaN);
        Assert.Equal(new Thickness(0, 36, 0, 24), shell.EffectiveShellPadding);

        // Wide tablet/desktop viewport switches back to desktop layout.
        shell.UpdateViewportWidth(960.0);
        Assert.False(shell.IsNarrowMode);
        Assert.True(shell.IsDesktopMode);
    }

    [Fact]
    public async Task SettingsViewModel_AndroidBatteryGuide_AndNoticesModalFallback()
    {
        string tempNoticesDir = Path.Combine(Path.GetTempPath(), $"ais2api-android-notices-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempNoticesDir);
        try
        {
            File.WriteAllText(Path.Combine(tempNoticesDir, "SOURCE_OFFER.md"), "# Source Offer\nMPL-2.0 repo link");
            File.WriteAllText(Path.Combine(tempNoticesDir, "THIRD_PARTY_NOTICES.md"), "# Third-Party Notices\nAvalonia MIT");

            var dialogService = new AvaloniaDialogService(ownerWindowProvider: static () => null);
            await using MainShellViewModel shell = CreateMobileShell(dialogService, out StubAndroidSystemIntegration sys, tempNoticesDir);

            Assert.True(shell.Settings.SupportsBatteryOptimizationGuide);
            Assert.True(shell.Settings.HasBundledNoticesDirectory);

            await shell.Settings.ActivateAsync();
            Assert.False(shell.Settings.IsIgnoringBatteryOptimizations);
            Assert.Contains("省电限制", shell.Settings.BatteryOptimizationStatusText);

            await shell.Settings.RequestIgnoreBatteryOptimizationsAsync();
            Assert.Equal(1, sys.BatteryRequestCount);
            Assert.True(shell.Settings.IsIgnoringBatteryOptimizations);
            Assert.Contains("已豁免", shell.Settings.BatteryOptimizationStatusText);

            // Opening bundled notices on Android throws PlatformNotSupportedException -> falls back to modal ShowInfoAsync.
            Task openNoticesTask = shell.Settings.OpenBundledNoticesDirectoryAsync();
            Assert.True(shell.IsModalOpen);
            Assert.Equal("随包许可证与 MPL-2.0 源码声明", shell.ModalTitle);
            Assert.Contains("MPL-2.0 repo link", shell.ModalMessage);
            Assert.Contains("Avalonia MIT", shell.ModalMessage);
            Assert.Contains(tempNoticesDir, shell.ModalMessage);
            shell.ConfirmModal();
            await openNoticesTask;
            Assert.False(shell.IsModalOpen);
        }
        finally
        {
            Directory.Delete(tempNoticesDir, recursive: true);
        }
    }

    private static MainShellViewModel CreateMobileShell(
        AvaloniaDialogService dialogs,
        out StubAndroidSystemIntegration systemIntegration,
        string? noticesDir = null)
    {
        var vault = new InMemoryCredentialVault();
        var workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: false);
        systemIntegration = new StubAndroidSystemIntegration();
        var ctx = new UiAppContext
        {
            Workspace = workspace,
            CredentialVault = vault,
            PlatformPaths = new StubAndroidPaths(noticesDir),
            SystemIntegration = systemIntegration,
            VaultSync = new VaultSyncService(),
            Dialogs = dialogs,
            Files = new StubFileTransferService(),
            Theme = new StubThemeService(),
            Notifications = new InlineNotificationService(),
            Dispatcher = new SyncDispatcher(),
            LocalGatewayHost = null,
        };

        return new MainShellViewModel(ctx);
    }

    private sealed class SyncDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    private sealed class StubThemeService : IThemeService
    {
        public ClientThemeMode CurrentMode { get; private set; } = ClientThemeMode.System;
        public void ApplyTheme(ClientThemeMode mode) => CurrentMode = mode;
    }

    private sealed class StubFileTransferService : IFileTransferService
    {
        public Task<bool> SaveBytesAsync(string title, string suggestedFileName, string defaultExtension, byte[] content, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<string?> OpenTextFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<byte[]?> OpenBinaryFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken = default) =>
            Task.FromResult<byte[]?>(null);
    }

    private sealed class StubAndroidPaths(string? noticesDir) : IPlatformPaths
    {
        public bool SupportsLocalGatewayHost => true;

        public PlatformPaths Resolve() =>
            PathResolutionRules.ResolveAndroidLayout(
                "/data/app/io.github.mananekoha114.ais2api/lib/arm64",
                "/data/user/0/io.github.mananekoha114.ais2api/files");

        public string? FindServiceExecutable(string? explicitOverride = null) =>
            "/data/app/io.github.mananekoha114.ais2api/lib/arm64/libais2api_exec.so";

        public string? FindBundledNoticesDirectory() => noticesDir;
    }

    private sealed class StubAndroidSystemIntegration : ISystemIntegration
    {
        public bool SupportsTray => false;
        public bool SupportsAutoStart => false;
        public bool SupportsBatteryOptimizationGuide => true;
        public bool IgnoringBatteryOptimizations { get; set; }
        public int BatteryRequestCount { get; private set; }

        public ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);

        public ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default) =>
            throw new PlatformNotSupportedException();

        public ValueTask ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            throw new PlatformNotSupportedException("Android internal storage cannot be opened externally.");

        public ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask<bool> IsIgnoringBatteryOptimizationsAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(IgnoringBatteryOptimizations);

        public ValueTask RequestIgnoreBatteryOptimizationsAsync(CancellationToken cancellationToken = default)
        {
            BatteryRequestCount++;
            IgnoringBatteryOptimizations = true;
            return ValueTask.CompletedTask;
        }
    }
}
