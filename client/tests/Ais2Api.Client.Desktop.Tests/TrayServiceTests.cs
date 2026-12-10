// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.Desktop.Platform;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using Xunit;

namespace Ais2Api.Client.Desktop.Tests;

/// <summary>A bare application on the headless platform; the tray only needs <see cref="Application.Current"/>.</summary>
public static class TrayTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class TraySessionFixture : IDisposable
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(TrayTestApp));

    public void Dispose() => Session.Dispose();
}

public sealed class TrayServiceTests(TraySessionFixture fixture) : IClassFixture<TraySessionFixture>
{
    // Since Avalonia 12 a TrayIcon creates its native icon only inside the application's
    // TrayIcon.Icons collection; a standalone instance never reaches the system tray.
    [Fact]
    public Task TrayIcon_JoinsTheApplicationTrayIcons_AndLeavesOnDispose() =>
        fixture.Session.Dispatch(async () =>
        {
            Application app = Application.Current!;
            (MainShellViewModel shell, _, _) = CreateShell();
            try
            {
                using (new TrayService(
                    new Window(),
                    shell,
                    new ClassicDesktopStyleApplicationLifetime(),
                    static (cb, status, menu) => new AvaloniaTrayPeer(cb, status, menu)))
                {
                    TrayIcon icon = Assert.Single(TrayIcon.GetIcons(app) ?? []);
                    Assert.NotNull(icon.ToolTipText);
                    Assert.StartsWith("ais2api", icon.ToolTipText, StringComparison.Ordinal);
                    Assert.True(icon.ToolTipText.Length <= GatewayNotificationFormatter.MaxTrayTooltipLength);
                    Assert.True(icon.IsVisible);
                    Assert.NotNull(icon.Menu);
                }

                Assert.Empty(TrayIcon.GetIcons(app) ?? []);
            }
            finally
            {
                await shell.DisposeAsync();
            }

            // Returning a value selects the Func<Task<TResult>> overload, which awaits this lambda;
            // a lambda without one binds to Func<TResult> and its failures are never observed.
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task TrayPrimaryClick_RespectsActivateAndTogglePreference() =>
        fixture.Session.Dispatch(async () =>
        {
            (MainShellViewModel shell, _, _) = CreateShell();
            try
            {
                var window = new Window { Width = 320, Height = 240 };
                var lifetime = new ClassicDesktopStyleApplicationLifetime();
                using var tray = new TrayService(
                    window,
                    shell,
                    lifetime,
                    static (_, _, _) => new CountingTrayPeer());

                // Starting minimized (lifetime.MainWindow == null): primary click attaches & shows window.
                Assert.Null(lifetime.MainWindow);
                tray.HandlePrimaryTrayClick();
                Assert.Same(window, lifetime.MainWindow);
                Assert.True(window.IsVisible);

                // Default 'activate' keeps the visible window visible on subsequent click.
                tray.HandlePrimaryTrayClick();
                Assert.True(window.IsVisible);

                // 'toggle' hides the visible window and shows it again on the next click.
                shell.Context.Settings.Update(s => s with { TrayLeftClickAction = ClientSettingValues.TrayLeftClickToggle });
                tray.HandlePrimaryTrayClick();
                Assert.False(window.IsVisible);

                tray.HandlePrimaryTrayClick();
                Assert.True(window.IsVisible);
                window.Close();
            }
            finally
            {
                await shell.DisposeAsync();
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task AvaloniaTrayPeer_UpdatesMenuLanguageAndLocalServiceEnabledStates() =>
        fixture.Session.Dispatch(async () =>
        {
            Application app = Application.Current!;
            ClientLanguage originalLanguage = Locale.Current;
            var host = new FakeLocalGatewayHost();
            (MainShellViewModel shell, _, _) = CreateShell(localHost: host);
            try
            {
                Locale.Set(ClientLanguage.ZhCn);
                using var tray = new TrayService(
                    new Window(),
                    shell,
                    new ClassicDesktopStyleApplicationLifetime(),
                    static (cb, status, menu) => new AvaloniaTrayPeer(cb, status, menu));

                Dispatcher.UIThread.RunJobs();
                TrayIcon icon = Assert.Single(TrayIcon.GetIcons(app) ?? []);
                List<NativeMenuItem> items = GetMenuItems(icon);

                NativeMenuItem startItem = Assert.Single(items, i => i.Header == Tr.TrayStartLocalService);
                NativeMenuItem stopItem = Assert.Single(items, i => i.Header == Tr.TrayStopLocalService);
                NativeMenuItem restartItem = Assert.Single(items, i => i.Header == Tr.TrayRestartLocalService);
                NativeMenuItem nextItem = Assert.Single(items, i => i.Header == Tr.NextAccount);
                Assert.True(startItem.IsEnabled);
                Assert.False(stopItem.IsEnabled);
                Assert.False(restartItem.IsEnabled);
                Assert.False(nextItem.IsEnabled);

                // Transition local service to running -> Start disables, Stop & Restart enable.
                host.SetRunning(true);
                Dispatcher.UIThread.RunJobs();

                items = GetMenuItems(icon);
                Assert.False(Assert.Single(items, i => i.Header == Tr.TrayStartLocalService).IsEnabled);
                Assert.True(Assert.Single(items, i => i.Header == Tr.TrayStopLocalService).IsEnabled);
                Assert.True(Assert.Single(items, i => i.Header == Tr.TrayRestartLocalService).IsEnabled);

                // Switch locale to English -> menu headers and tooltip update dynamically.
                Locale.Set(ClientLanguage.En);
                Dispatcher.UIThread.RunJobs();

                items = GetMenuItems(icon);
                Assert.Contains(items, i => i.Header == "Show or hide the window");
                Assert.Contains(items, i => i.Header == "Start the local service");
                Assert.Contains(items, i => i.Header == "Copy the /v1 address");
                Assert.Contains(items, i => i.Header == "Exit");
                Assert.NotNull(icon.ToolTipText);
                Assert.StartsWith("ais2api", icon.ToolTipText, StringComparison.Ordinal);
                Assert.True(icon.ToolTipText.Length <= GatewayNotificationFormatter.MaxTrayTooltipLength);
            }
            finally
            {
                Locale.Set(originalLanguage);
                await shell.DisposeAsync();
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task ResolveCopyV1Address_UsesActiveRemoteGatewayHttpBaseUrl() =>
        fixture.Session.Dispatch(async () =>
        {
            (MainShellViewModel shell, TrayCapableSystemIntegration systemIntegration, _) = CreateShell();
            try
            {
                var remote = new GatewayProfile
                {
                    Id = "remote-prod",
                    Name = "Remote Prod",
                    Kind = GatewayProfileKind.RemoteWss,
                    RemoteEndpoint = "wss://gw.example.com:8443/api/acp/v1",
                };
                shell.Context.Workspace.AddProfile(remote);
                shell.Context.Workspace.SetActiveGateway(remote.Id);
                Dispatcher.UIThread.RunJobs();

                using var tray = new TrayService(
                    new Window(),
                    shell,
                    new ClassicDesktopStyleApplicationLifetime(),
                    static (cb, status, menu) => new AvaloniaTrayPeer(cb, status, menu));

                Assert.Equal("https://gw.example.com:8443/v1", tray.ResolveCopyV1Address());
                Assert.Null(systemIntegration.LastCopiedText);
            }
            finally
            {
                await shell.DisposeAsync();
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task DesktopWindowVisibilitySource_TracksVisibilityAndMinimizedState() =>
        fixture.Session.Dispatch(() =>
        {
            var window = new Window { Width = 320, Height = 240 };
            using var visibility = new DesktopWindowVisibilitySource();
            visibility.Attach(window);

            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(visibility.IsVisibleInForeground);

            window.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.False(visibility.IsVisibleInForeground);

            window.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            Assert.True(visibility.IsVisibleInForeground);

            window.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.False(visibility.IsVisibleInForeground);

            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(visibility.IsVisibleInForeground);

            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(visibility.IsVisibleInForeground);

            return Task.FromResult(true);
        }, CancellationToken.None);

    [Fact]
    public Task WindowsDefaultTrayService_UsesWin32PeerWithoutRegisteringAvaloniaTrayIcon() =>
        fixture.Session.Dispatch(async () =>
        {
            if (!OperatingSystem.IsWindows())
            {
                return true;
            }

            Application app = Application.Current!;
            var vault = new InMemoryCredentialVault();
            var paths = new DesktopPlatformPaths();
            using var systemIntegration = new DesktopSystemIntegration();
            var ctx = new UiAppContext
            {
                Workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: false),
                CredentialVault = vault,
                PlatformPaths = paths,
                SystemIntegration = systemIntegration,
                VaultSync = new VaultSyncService(),
                Dialogs = new AvaloniaDialogService(),
                Files = new AvaloniaFileTransferService(),
                Theme = new InMemoryThemeService(),
                Notifications = new InlineNotificationService(),
                Dispatcher = new AvaloniaUiDispatcher(),
                LocalGatewayHost = null,
            };
            var shell = new MainShellViewModel(ctx);
            try
            {
                // Default TrayService on Windows creates Win32TrayPeer and must NOT add an
                // Avalonia TrayIcon to TrayIcon.Icons (preventing duplicate tray icons).
                using (new TrayService(new Window(), shell, new ClassicDesktopStyleApplicationLifetime()))
                {
                    Assert.Empty(TrayIcon.GetIcons(app) ?? []);
                }

                // After TrayService is disposed, Windows notification routing detaches cleanly.
                Assert.False(await systemIntegration.ShowNotificationAsync("title", "body", SystemNotificationSeverity.Warning));
            }
            finally
            {
                await shell.DisposeAsync();
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task OnMainWindowClosing_AllowsOSShutdownApplicationShutdownAndProgrammaticClose() =>
        fixture.Session.Dispatch(async () =>
        {
            var host = new FakeLocalGatewayHost();
            host.SetRunning(true);
            (MainShellViewModel shell, _, _) = CreateShell(localHost: host);
            try
            {
                shell.Context.Settings.Update(s => s with { CloseToTray = true });
                var window = new Window();
                using var tray = new TrayService(
                    window,
                    shell,
                    new ClassicDesktopStyleApplicationLifetime(),
                    static (cb, status, menu) => new AvaloniaTrayPeer(cb, status, menu));

                Assert.False(tray.HandleMainWindowClosing(WindowCloseReason.OSShutdown, isProgrammatic: false));
                Assert.False(tray.HandleMainWindowClosing(WindowCloseReason.ApplicationShutdown, isProgrammatic: false));
                Assert.False(tray.HandleMainWindowClosing(WindowCloseReason.WindowClosing, isProgrammatic: true));

                // User close with CloseToTray enabled still cancels and hides to tray.
                Assert.True(tray.HandleMainWindowClosing(WindowCloseReason.WindowClosing, isProgrammatic: false));
            }
            finally
            {
                await shell.DisposeAsync();
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task ConfirmAndExitWithoutTray_AndRequestCleanExit_GuardReentrancy_AndShellDisposeIsIdempotent() =>
        fixture.Session.Dispatch(async () =>
        {
            var host = new FakeLocalGatewayHost();
            host.SetRunning(true);
            var confirmGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int confirmCalls = 0;

            var vault = new InMemoryCredentialVault();
            var paths = new DesktopPlatformPaths();
            var integration = new TrayCapableSystemIntegration();
            var dialogs = new CountingConfirmDialogService(() =>
            {
                Interlocked.Increment(ref confirmCalls);
                return confirmGate.Task;
            });
            var ctx = new UiAppContext
            {
                Workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: false),
                CredentialVault = vault,
                PlatformPaths = paths,
                SystemIntegration = integration,
                VaultSync = new VaultSyncService(),
                Dialogs = dialogs,
                Files = new AvaloniaFileTransferService(),
                Theme = new InMemoryThemeService(),
                Notifications = new InlineNotificationService(),
                Dispatcher = new AvaloniaUiDispatcher(),
                LocalGatewayHost = host,
            };
            var shell = new MainShellViewModel(ctx);
            try
            {
                using var tray = new TrayService(
                    new Window(),
                    shell,
                    new ClassicDesktopStyleApplicationLifetime(),
                    static (cb, status, menu) => new AvaloniaTrayPeer(cb, status, menu));

                // Re-entrant ConfirmAndExitWithoutTrayAsync opens only a single confirm dialog.
                Task t1 = tray.ConfirmAndExitWithoutTrayAsync();
                Task t2 = tray.ConfirmAndExitWithoutTrayAsync();
                Assert.Equal(1, Volatile.Read(ref confirmCalls));
                confirmGate.TrySetResult(false);
                await Task.WhenAll(t1, t2);

                // Re-entrant RequestCleanExitAsync stops the owned host only once.
                await Task.WhenAll(tray.RequestCleanExitAsync(), tray.RequestCleanExitAsync());
                Assert.Equal(1, host.StopOwnedCalls);

                // MainShellViewModel.DisposeAsync is idempotent (second call is a no-op).
                await shell.DisposeAsync();
            }
            finally
            {
                await shell.DisposeAsync();
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task TrayService_SkipsRebuildMenuWhenStateAndLanguageAreUnchanged() =>
        fixture.Session.Dispatch(async () =>
        {
            var host = new FakeLocalGatewayHost();
            (MainShellViewModel shell, _, _) = CreateShell(localHost: host);
            ClientLanguage originalLanguage = Locale.Current;
            var fakePeer = new CountingTrayPeer();
            try
            {
                using var tray = new TrayService(
                    new Window(),
                    shell,
                    new ClassicDesktopStyleApplicationLifetime(),
                    (_, _, _) => fakePeer);

                Assert.Equal(0, fakePeer.RebuildMenuCalls);

                // Status refreshes that do not alter menu state or language must skip RebuildMenu.
                tray.OnTrayStatusChanged(new TrayStatusSnapshot(TrayVisualState.Ready, "Ready", "http://127.0.0.1:18451"));
                tray.OnTrayStatusChanged(new TrayStatusSnapshot(TrayVisualState.Generating, "Generating (2 queued)", "http://127.0.0.1:18451"));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, fakePeer.RebuildMenuCalls);
                Assert.Equal(2, fakePeer.UpdateStateCalls);

                // Changing local service running state alters CanStart/CanStop/CanRestart -> triggers 1 rebuild.
                host.SetRunning(true);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, fakePeer.RebuildMenuCalls);

                // Changing language triggers 1 rebuild so menu labels re-localize.
                ClientLanguage switched = originalLanguage == ClientLanguage.En
                    ? ClientLanguage.ZhCn
                    : ClientLanguage.En;
                Locale.Set(switched);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, fakePeer.RebuildMenuCalls);
            }
            finally
            {
                Locale.Set(originalLanguage);
                await shell.DisposeAsync();
            }

            return true;
        }, CancellationToken.None);

    private sealed class CountingConfirmDialogService(Func<Task<bool>> onConfirm) : IDialogService
    {
        public Task<DialogResult> ShowAsync(DialogRequest request) => Task.FromResult(DialogResult.None);
        public Task<bool> ConfirmAsync(string title, string message, string? confirmText = null, string? cancelText = null) => onConfirm();
        public Task<string?> PromptAsync(string title, string message, string placeholder = "", bool isSecret = false, string? confirmText = null) => Task.FromResult<string?>(null);
        public Task ShowInfoAsync(string title, string message) => Task.CompletedTask;
    }

    private static List<NativeMenuItem> GetMenuItems(TrayIcon icon) =>
        icon.Menu?.Items.OfType<NativeMenuItem>().ToList() ?? [];

    private static (MainShellViewModel Shell, TrayCapableSystemIntegration Integration, FakeLocalGatewayHost? Host) CreateShell(
        FakeLocalGatewayHost? localHost = null)
    {
        var vault = new InMemoryCredentialVault();
        var paths = new DesktopPlatformPaths();
        var integration = new TrayCapableSystemIntegration();
        var ctx = new UiAppContext
        {
            Workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: false),
            CredentialVault = vault,
            PlatformPaths = paths,
            SystemIntegration = integration,
            VaultSync = new VaultSyncService(),
            Dialogs = new AvaloniaDialogService(),
            Files = new AvaloniaFileTransferService(),
            Theme = new InMemoryThemeService(),
            Notifications = new InlineNotificationService(),
            Dispatcher = new AvaloniaUiDispatcher(),
            LocalGatewayHost = localHost,
        };
        return (new MainShellViewModel(ctx), integration, localHost);
    }

    /// <summary>Reports a tray host on every OS, so the test also runs where no tray is available.</summary>
    private sealed class TrayCapableSystemIntegration : ISystemIntegration
    {
        public string? LastCopiedText { get; private set; }
        public bool SupportsTray => true;
        public bool SupportsAutoStart => false;
        public ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask<bool> ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default)
        {
            LastCopiedText = text;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeLocalGatewayHost : IGatewayProcessHost
    {
        public bool IsSupported => true;
        public PlatformPaths Paths { get; } = new DesktopPlatformPaths().Resolve();
        public GatewayHostState CurrentState { get; private set; } = new() { Running = false };
        public event Action<GatewayHostState>? StateChanged;

        public void SetRunning(bool running)
        {
            CurrentState = new GatewayHostState { Running = running, OwnedProcessId = running ? 4242 : null };
            StateChanged?.Invoke(CurrentState);
        }

        public Task<JsonElement> InitAsync(CancellationToken cancellationToken = default) => Task.FromResult(default(JsonElement));
        public Task<JsonElement> DoctorAsync(CancellationToken cancellationToken = default) => Task.FromResult(default(JsonElement));
        public Task<JsonElement> DiagnosticsReportAsync(CancellationToken cancellationToken = default) => Task.FromResult(default(JsonElement));

        public Task<JsonElement> RunSetupAsync(
            string? backend = null,
            Action<string>? onProgressLine = null,
            CancellationToken cancellationToken = default) => Task.FromResult(default(JsonElement));

        public Task<GatewayBootstrapResult> StartOrAttachAsync(CancellationToken cancellationToken = default)
        {
            SetRunning(true);
            return Task.FromResult(new GatewayBootstrapResult
            {
                LocalBaseUrl = "http://127.0.0.1:18451",
                DataDir = Paths.DataDir,
            });
        }

        public int StopOwnedCalls { get; private set; }

        public Task StopOwnedAsync(CancellationToken cancellationToken = default)
        {
            StopOwnedCalls++;
            SetRunning(false);
            return Task.CompletedTask;
        }

        public Task StopExternalAsync(CancellationToken cancellationToken = default)
        {
            SetRunning(false);
            return Task.CompletedTask;
        }

        public Task RestartAsync(CancellationToken cancellationToken = default)
        {
            SetRunning(true);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CountingTrayPeer : ITrayPeer
    {
        public int UpdateStateCalls { get; private set; }
        public int RebuildMenuCalls { get; private set; }

        public void UpdateState(TrayStatusSnapshot snapshot) => UpdateStateCalls++;
        public void RebuildMenu(TrayMenuState menuState) => RebuildMenuCalls++;
        public bool ShowNotification(SystemNotificationSeverity severity, string title, string message) => false;
        public void Dispose() { }
    }
}
