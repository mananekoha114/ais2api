// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Ais2Api.Client.Desktop.Platform;

/// <summary>
/// Manages desktop system tray / macOS MenuBar icon, window close-to-tray behavior,
/// and anti-ghost-process lifecycle handling across Windows, Linux, and macOS.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly Window _mainWindow;
    private readonly MainShellViewModel _shell;
    private readonly IClassicDesktopStyleApplicationLifetime _desktopLifetime;
    private TrayIcon? _trayIcon;
    private bool _exitingExplicitly;

    public TrayService(
        Window mainWindow,
        MainShellViewModel shell,
        IClassicDesktopStyleApplicationLifetime desktopLifetime)
    {
        _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _desktopLifetime = desktopLifetime ?? throw new ArgumentNullException(nameof(desktopLifetime));

        _mainWindow.Closing += OnMainWindowClosing;
        InitializeTrayIconIfSupported();
    }

    public void ShowAndActivateWindow()
    {
        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
    }

    public async Task RequestCleanExitAsync()
    {
        _exitingExplicitly = true;
        if (_shell.Context.LocalGatewayHost is { IsSupported: true } host &&
            host.CurrentState.Running &&
            !host.CurrentState.AttachedExternal)
        {
            await host.StopOwnedAsync().ConfigureAwait(true);
        }

        await _shell.DisposeAsync().ConfigureAwait(true);
        _desktopLifetime.Shutdown(0);
    }

    private void InitializeTrayIconIfSupported()
    {
        if (!_shell.Context.SystemIntegration.SupportsTray)
        {
            return;
        }

        _trayIcon = new TrayIcon
        {
            Icon = DesktopIcons.Load(),
            ToolTipText = "ais2api",
            Menu = BuildMenu(),
            IsVisible = true,
        };
        _trayIcon.Clicked += (_, _) => ShowAndActivateWindow();
        RegisterWithApplication(_trayIcon);

        // The menu is built in the current language; build it again after a switch.
        Locale.Changed += OnLanguageChanged;
    }

    /// <summary>
    /// Since Avalonia 12 a <see cref="TrayIcon"/> creates its native icon only when it joins
    /// the application's <see cref="TrayIcon.IconsProperty"/> collection; a standalone instance
    /// never shows. Add it after its properties are set so the native icon starts complete.
    /// </summary>
    private static void RegisterWithApplication(TrayIcon trayIcon)
    {
        Application app = Application.Current
            ?? throw new InvalidOperationException("The tray icon needs a running Avalonia application.");
        TrayIcons? icons = TrayIcon.GetIcons(app);
        if (icons is null)
        {
            icons = [];
            TrayIcon.SetIcons(app, icons);
        }

        icons.Add(trayIcon);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Menu = BuildMenu();
        }
    });

    private NativeMenu BuildMenu()
    {
        var menu = new NativeMenu();

        var toggleItem = new NativeMenuItem(Tr.TrayShowHide);
        toggleItem.Click += (_, _) =>
        {
            if (_mainWindow.IsVisible)
            {
                _mainWindow.Hide();
            }
            else
            {
                ShowAndActivateWindow();
            }
        };
        menu.Items.Add(toggleItem);

        if (_shell.SupportsLocalGatewayHost)
        {
            menu.Items.Add(new NativeMenuItemSeparator());

            var startItem = new NativeMenuItem(Tr.TrayStartLocalService);
            startItem.Click += (_, _) => _ = _shell.StartLocalServiceAsync();
            menu.Items.Add(startItem);

            var stopItem = new NativeMenuItem(Tr.TrayStopLocalService);
            stopItem.Click += (_, _) => _ = _shell.StopLocalServiceAsync();
            menu.Items.Add(stopItem);

            var restartItem = new NativeMenuItem(Tr.TrayRestartLocalService);
            restartItem.Click += (_, _) => _ = _shell.RestartLocalServiceAsync();
            menu.Items.Add(restartItem);
        }

        menu.Items.Add(new NativeMenuItemSeparator());

        var nextAccountItem = new NativeMenuItem(Tr.NextAccount);
        nextAccountItem.Click += (_, _) => _ = _shell.Accounts.RotateNextAsync();
        menu.Items.Add(nextAccountItem);

        var copyV1Item = new NativeMenuItem(Tr.TrayCopyV1Address);
        copyV1Item.Click += (_, _) => _ = _shell.Context.SystemIntegration.CopyTextAsync($"{_shell.Keys.GatewayBaseUrl.TrimEnd('/')}/v1");
        menu.Items.Add(copyV1Item);

        menu.Items.Add(new NativeMenuItemSeparator());

        var exitItem = new NativeMenuItem(Tr.TrayExit);
        exitItem.Click += (_, _) => _ = RequestCleanExitAsync();
        menu.Items.Add(exitItem);
        return menu;
    }

    private void OnMainWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exitingExplicitly)
        {
            return;
        }

        // macOS standard: close button hides window preserving Dock + MenuBar icon.
        if (OperatingSystem.IsMacOS())
        {
            e.Cancel = true;
            _mainWindow.Hide();
            return;
        }

        // Windows & Linux with tray host: minimize to tray when enabled.
        if (_shell.Context.SystemIntegration.SupportsTray && _shell.Context.Settings.Current.CloseToTray)
        {
            e.Cancel = true;
            _mainWindow.Hide();
            return;
        }

        // Anti-ghost-process guard (Linux without tray or CloseToTray disabled):
        // cleanly stop any child gateway process spawned by this client before exiting.
        if (_shell.Context.LocalGatewayHost is { IsSupported: true } host &&
            host.CurrentState.Running &&
            !host.CurrentState.AttachedExternal)
        {
            e.Cancel = true;
            _ = ConfirmAndExitWithoutTrayAsync();
        }
    }

    private async Task ConfirmAndExitWithoutTrayAsync()
    {
        bool stopService = await _shell.Context.Dialogs.ConfirmAsync(
                Tr.ExitClientTitle,
                Tr.ExitClientMessage,
                Tr.StopAndExit,
                Tr.Cancel)
            .ConfigureAwait(true);

        if (stopService)
        {
            await RequestCleanExitAsync().ConfigureAwait(true);
        }
    }

    public void Dispose()
    {
        Locale.Changed -= OnLanguageChanged;
        _mainWindow.Closing -= OnMainWindowClosing;
        if (_trayIcon is not null && Application.Current is { } app)
        {
            // Leaving the collection removes the native icon.
            TrayIcon.GetIcons(app)?.Remove(_trayIcon);
        }

        _trayIcon?.Dispose();
        _trayIcon = null;
    }
}
