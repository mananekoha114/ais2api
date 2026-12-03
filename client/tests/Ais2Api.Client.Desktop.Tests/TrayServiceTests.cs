// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.Desktop.Platform;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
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
            var vault = new InMemoryCredentialVault();
            var paths = new DesktopPlatformPaths();
            var ctx = new UiAppContext
            {
                Workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: false),
                CredentialVault = vault,
                PlatformPaths = paths,
                SystemIntegration = new TrayCapableSystemIntegration(),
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
                using (new TrayService(new Window(), shell, new ClassicDesktopStyleApplicationLifetime()))
                {
                    TrayIcon icon = Assert.Single(TrayIcon.GetIcons(app) ?? []);
                    Assert.Equal("ais2api", icon.ToolTipText);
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

    /// <summary>Reports a tray host on every OS, so the test also runs where no tray is available.</summary>
    private sealed class TrayCapableSystemIntegration : ISystemIntegration
    {
        public bool SupportsTray => true;
        public bool SupportsAutoStart => false;
        public ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask<bool> ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
