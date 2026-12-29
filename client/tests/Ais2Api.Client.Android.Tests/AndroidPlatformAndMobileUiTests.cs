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
        var dialogService = new AvaloniaDialogService();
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
        var dialogService = new AvaloniaDialogService();
        await using MainShellViewModel shell = CreateMobileShell(dialogService, out _);

        shell.UpdateViewportWidth(412.0);
        Assert.Equal(ShellLayoutMode.Minimal, shell.LayoutMode);
        Assert.True(shell.AreBottomTabsVisible);

        shell.UpdateSafeAreaPadding(new Thickness(0, 36, 0, 24));
        Assert.Equal(new Thickness(0, 36, 0, 24), shell.EffectiveShellPadding);

        // Soft keyboard opens (310px): bottom uses max(24, 310) without double-counting nav bar.
        shell.UpdateInputPaneBottomInset(310.0);
        Assert.Equal(new Thickness(0, 36, 0, 310), shell.EffectiveShellPadding);

        // Invalid / closed keyboard restores SafeArea bottom inset.
        shell.UpdateInputPaneBottomInset(double.NaN);
        Assert.Equal(new Thickness(0, 36, 0, 24), shell.EffectiveShellPadding);

        // A tablet-width viewport switches to the icon rail; bottom tabs go away.
        shell.UpdateViewportWidth(960.0);
        Assert.Equal(ShellLayoutMode.Compact, shell.LayoutMode);
        Assert.False(shell.AreBottomTabsVisible);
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

            var dialogService = new AvaloniaDialogService();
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
            Theme = new InMemoryThemeService(),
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

        public ValueTask<bool> ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);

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

    [Fact]
    public void WakeLockLeaseController_AutoRenews_SwitchesModesLive_AndReleasesOnStop()
    {
        var clock = new TestManualTimeProvider();
        var acquisitions = new List<TimeSpan>();
        int releases = 0;

        using var controller = new Ais2Api.Client.Core.Settings.WakeLockLeaseController(
            duration => acquisitions.Add(duration),
            () => releases++,
            clock);

        // Default auto_renew: acquires 60m lease immediately and renews every 45m (past 6h without dropping).
        controller.Start(Ais2Api.Client.Core.Settings.ClientSettingValues.WakeLockAutoRenew);
        Assert.Single(acquisitions);
        Assert.Equal(TimeSpan.FromMinutes(60), acquisitions[0]);
        Assert.Equal(0, releases);

        clock.Advance(TimeSpan.FromMinutes(44));
        Assert.Single(acquisitions);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, acquisitions.Count);
        Assert.Equal(TimeSpan.FromMinutes(60), acquisitions[1]);

        // Advance across 7 hours (10 renewals total) to prove no 6h truncation occurs.
        for (int i = 0; i < 8; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(45));
        }

        Assert.Equal(10, acquisitions.Count);

        // Live switch to timed_6h: single 6h lease, no further periodic renewals.
        controller.SetMode(Ais2Api.Client.Core.Settings.ClientSettingValues.WakeLockTimed6h);
        Assert.Equal(11, acquisitions.Count);
        Assert.Equal(TimeSpan.FromHours(6), acquisitions[10]);

        clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(11, acquisitions.Count);

        // Live switch to off: immediately releases WakeLock and stays idle.
        controller.SetMode(Ais2Api.Client.Core.Settings.ClientSettingValues.WakeLockOff);
        Assert.Equal(1, releases);
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(11, acquisitions.Count);

        // Live switch back to auto_renew: re-acquires and resumes 45m renewals.
        controller.SetMode(Ais2Api.Client.Core.Settings.ClientSettingValues.WakeLockAutoRenew);
        Assert.Equal(12, acquisitions.Count);
        Assert.Equal(TimeSpan.FromMinutes(60), acquisitions[11]);

        clock.Advance(TimeSpan.FromMinutes(45));
        Assert.Equal(13, acquisitions.Count);

        // Stop releases and halts all future renewals.
        controller.Stop();
        Assert.Equal(2, releases);
        clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(13, acquisitions.Count);
    }

    [Fact]
    public void WatcherReconnectBackoff_BacksOffOnFastDisconnectsAndResetsAfterStableSession()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(500), Ais2Api.Client.Core.Settings.WatcherReconnectBackoff.ComputeDelay(0));
        Assert.Equal(TimeSpan.FromMilliseconds(500), Ais2Api.Client.Core.Settings.WatcherReconnectBackoff.ComputeDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(1), Ais2Api.Client.Core.Settings.WatcherReconnectBackoff.ComputeDelay(2));
        Assert.Equal(TimeSpan.FromSeconds(2), Ais2Api.Client.Core.Settings.WatcherReconnectBackoff.ComputeDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(5), Ais2Api.Client.Core.Settings.WatcherReconnectBackoff.ComputeDelay(4));
        Assert.Equal(TimeSpan.FromSeconds(5), Ais2Api.Client.Core.Settings.WatcherReconnectBackoff.ComputeDelay(10));
        Assert.Equal(TimeSpan.FromSeconds(5), Ais2Api.Client.Core.Settings.WatcherReconnectBackoff.ComputeDelay(int.MaxValue));

        var backoff = new Ais2Api.Client.Core.Settings.WatcherReconnectBackoff();
        Assert.Equal(0, backoff.ConsecutiveFastDisconnects);

        // Repeated fast disconnects (< 10s) ramp 500ms -> 1s -> 2s -> 5s and stay capped at 5s.
        Assert.Equal(TimeSpan.FromMilliseconds(500), backoff.NextDelayAfterDisconnect(TimeSpan.FromMilliseconds(200)));
        Assert.Equal(1, backoff.ConsecutiveFastDisconnects);

        Assert.Equal(TimeSpan.FromSeconds(1), backoff.NextDelayAfterDisconnect(TimeSpan.FromSeconds(9.9)));
        Assert.Equal(2, backoff.ConsecutiveFastDisconnects);

        Assert.Equal(TimeSpan.FromSeconds(2), backoff.NextDelayAfterFailure());
        Assert.Equal(3, backoff.ConsecutiveFastDisconnects);

        Assert.Equal(TimeSpan.FromSeconds(5), backoff.NextDelayAfterDisconnect(TimeSpan.Zero));
        Assert.Equal(4, backoff.ConsecutiveFastDisconnects);

        Assert.Equal(TimeSpan.FromSeconds(5), backoff.NextDelayAfterFailure());
        Assert.Equal(5, backoff.ConsecutiveFastDisconnects);

        // A stable session (>= 10s) resets the counter and still observes the 500ms floor delay.
        Assert.Equal(TimeSpan.FromMilliseconds(500), backoff.NextDelayAfterDisconnect(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, backoff.ConsecutiveFastDisconnects);

        Assert.Equal(TimeSpan.FromMilliseconds(500), backoff.NextDelayAfterDisconnect(TimeSpan.FromMinutes(2)));
        Assert.Equal(0, backoff.ConsecutiveFastDisconnects);

        // A fast disconnect after reset starts again from 500ms -> 1s.
        Assert.Equal(TimeSpan.FromMilliseconds(500), backoff.NextDelayAfterDisconnect(TimeSpan.FromMilliseconds(50)));
        Assert.Equal(1, backoff.ConsecutiveFastDisconnects);

        Assert.Equal(TimeSpan.FromSeconds(1), backoff.NextDelayAfterFailure());
        Assert.Equal(2, backoff.ConsecutiveFastDisconnects);

        backoff.Reset();
        Assert.Equal(0, backoff.ConsecutiveFastDisconnects);
    }

    private sealed class TestManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        private readonly List<ManualTimer> _timers = [];

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            DateTimeOffset target = _utcNow + delta;
            while (true)
            {
                ManualTimer? next = null;
                foreach (ManualTimer timer in _timers)
                {
                    if (!timer.Disposed && timer.NextFireAt <= target && (next is null || timer.NextFireAt < next.NextFireAt))
                    {
                        next = timer;
                    }
                }

                if (next is null)
                {
                    break;
                }

                _utcNow = next.NextFireAt;
                next.Fire();
            }

            _utcNow = target;
        }

        private sealed class ManualTimer : ITimer
        {
            private readonly TestManualTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private TimeSpan _period;

            public ManualTimer(TestManualTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                _period = period;
                NextFireAt = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : owner._utcNow + dueTime;
            }

            public DateTimeOffset NextFireAt { get; private set; }
            public bool Disposed { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed)
                {
                    return false;
                }

                _period = period;
                NextFireAt = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : _owner._utcNow + dueTime;
                return true;
            }

            public void Fire()
            {
                NextFireAt = _period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero
                    ? DateTimeOffset.MaxValue
                    : NextFireAt + _period;
                _callback(_state);
            }

            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}
