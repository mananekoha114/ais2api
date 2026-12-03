// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using Ais2Api.Acp.Client;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.Themes;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Ais2Api.Client.Desktop.Platform;

internal readonly record struct TrayMenuState(
    bool SupportsLocalGatewayHost,
    bool CanStartLocalService,
    bool CanStopLocalService,
    bool CanRestartLocalService,
    bool CanRotateNextAccount);

internal sealed record TrayPeerCallbacks(
    Action OnActivateWindow,
    Action OnToggleWindowVisibility,
    Action OnStartLocalService,
    Action OnStopLocalService,
    Action OnRestartLocalService,
    Action OnRotateNextAccount,
    Action OnCopyV1Address,
    Action OnExit);

internal interface ITrayPeer : IDisposable
{
    void UpdateState(TrayStatusSnapshot snapshot);
    void RebuildMenu(TrayMenuState menuState);
    bool ShowNotification(NotificationSeverity severity, string title, string message);
}

/// <summary>
/// Avalonia <see cref="TrayIcon"/> peer used on Linux and macOS (and as the default cross-platform peer).
/// </summary>
internal sealed class AvaloniaTrayPeer : ITrayPeer
{
    private readonly TrayPeerCallbacks _callbacks;
    private TrayIcon? _trayIcon;
    private TrayVisualState? _lastState;

    public AvaloniaTrayPeer(
        TrayPeerCallbacks callbacks,
        TrayStatusSnapshot initialSnapshot,
        TrayMenuState initialMenuState)
    {
        _callbacks = callbacks ?? throw new ArgumentNullException(nameof(callbacks));
        _lastState = initialSnapshot.State;
        _trayIcon = new TrayIcon
        {
            Icon = ResolveWindowIcon(initialSnapshot.State),
            ToolTipText = NormalizeTooltip(initialSnapshot.Tooltip),
            Menu = BuildNativeMenu(initialMenuState),
            IsVisible = true,
        };
        _trayIcon.Clicked += (_, _) => _callbacks.OnActivateWindow();
        RegisterWithApplication(_trayIcon);
    }

    public void UpdateState(TrayStatusSnapshot snapshot)
    {
        if (_trayIcon is null)
        {
            return;
        }

        _trayIcon.ToolTipText = NormalizeTooltip(snapshot.Tooltip);
        if (_lastState != snapshot.State)
        {
            _lastState = snapshot.State;
            _trayIcon.Icon = ResolveWindowIcon(snapshot.State);
        }
    }

    public void RebuildMenu(TrayMenuState menuState)
    {
        if (_trayIcon is null)
        {
            return;
        }

        _trayIcon.Menu = BuildNativeMenu(menuState);
    }

    public bool ShowNotification(NotificationSeverity severity, string title, string message) => false;

    public void Dispose()
    {
        if (_trayIcon is not null && Application.Current is { } app)
        {
            // Leaving the collection removes the native icon.
            TrayIcon.GetIcons(app)?.Remove(_trayIcon);
        }

        _trayIcon?.Dispose();
        _trayIcon = null;
    }

    private NativeMenu BuildNativeMenu(TrayMenuState menuState)
    {
        var menu = new NativeMenu();

        var toggleItem = new NativeMenuItem(Tr.TrayShowHide);
        toggleItem.Click += (_, _) => _callbacks.OnToggleWindowVisibility();
        menu.Items.Add(toggleItem);

        if (menuState.SupportsLocalGatewayHost)
        {
            menu.Items.Add(new NativeMenuItemSeparator());

            var startItem = new NativeMenuItem(Tr.TrayStartLocalService)
            {
                IsEnabled = menuState.CanStartLocalService,
            };
            startItem.Click += (_, _) => _callbacks.OnStartLocalService();
            menu.Items.Add(startItem);

            var stopItem = new NativeMenuItem(Tr.TrayStopLocalService)
            {
                IsEnabled = menuState.CanStopLocalService,
            };
            stopItem.Click += (_, _) => _callbacks.OnStopLocalService();
            menu.Items.Add(stopItem);

            var restartItem = new NativeMenuItem(Tr.TrayRestartLocalService)
            {
                IsEnabled = menuState.CanRestartLocalService,
            };
            restartItem.Click += (_, _) => _callbacks.OnRestartLocalService();
            menu.Items.Add(restartItem);
        }

        menu.Items.Add(new NativeMenuItemSeparator());

        var nextAccountItem = new NativeMenuItem(Tr.NextAccount)
        {
            IsEnabled = menuState.CanRotateNextAccount,
        };
        nextAccountItem.Click += (_, _) => _callbacks.OnRotateNextAccount();
        menu.Items.Add(nextAccountItem);

        var copyV1Item = new NativeMenuItem(Tr.TrayCopyV1Address);
        copyV1Item.Click += (_, _) => _callbacks.OnCopyV1Address();
        menu.Items.Add(copyV1Item);

        menu.Items.Add(new NativeMenuItemSeparator());

        var exitItem = new NativeMenuItem(Tr.TrayExit);
        exitItem.Click += (_, _) => _callbacks.OnExit();
        menu.Items.Add(exitItem);
        return menu;
    }

    private static WindowIcon? ResolveWindowIcon(TrayVisualState state) =>
        TrayIconBadgeRenderer.TryCreateWindowIcon(state) ?? DesktopIcons.Load();

    private static string NormalizeTooltip(string? tooltip)
    {
        string normalized = GatewayNotificationFormatter.TruncateUtf16(
            tooltip,
            GatewayNotificationFormatter.MaxTrayTooltipLength);
        return string.IsNullOrEmpty(normalized) ? "ais2api" : normalized;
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
}

/// <summary>
/// Manages desktop system tray / macOS MenuBar icon, four-state icon and tooltip updates,
/// window close-to-tray behavior, and anti-ghost-process lifecycle handling across Windows, Linux, and macOS.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly Window _mainWindow;
    private readonly MainShellViewModel _shell;
    private readonly IClassicDesktopStyleApplicationLifetime _desktopLifetime;
    private ITrayPeer? _peer;
    private bool _exitingExplicitly;
    private bool _disposed;

    public TrayService(
        Window mainWindow,
        MainShellViewModel shell,
        IClassicDesktopStyleApplicationLifetime desktopLifetime)
        : this(mainWindow, shell, desktopLifetime, peerFactory: null)
    {
    }

    internal TrayService(
        Window mainWindow,
        MainShellViewModel shell,
        IClassicDesktopStyleApplicationLifetime desktopLifetime,
        Func<TrayPeerCallbacks, TrayStatusSnapshot, TrayMenuState, ITrayPeer>? peerFactory)
    {
        _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _desktopLifetime = desktopLifetime ?? throw new ArgumentNullException(nameof(desktopLifetime));

        _mainWindow.Closing += OnMainWindowClosing;
        InitializeTrayPeerIfSupported(peerFactory);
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

    public bool ShowNotification(NotificationSeverity severity, string title, string message) =>
        _peer?.ShowNotification(severity, title, message) ?? false;

    public async Task RequestCleanExitAsync()
    {
        _exitingExplicitly = true;
        using (_shell.NotificationCenter.BeginIntentionalLocalLifecycle())
        {
            if (_shell.Context.LocalGatewayHost is { IsSupported: true } host &&
                host.CurrentState.Running &&
                !host.CurrentState.AttachedExternal)
            {
                await host.StopOwnedAsync().ConfigureAwait(true);
            }
        }

        await _shell.DisposeAsync().ConfigureAwait(true);
        _desktopLifetime.Shutdown(0);
    }

    internal TrayMenuState BuildMenuState()
    {
        bool supportsLocal = _shell.SupportsLocalGatewayHost;
        bool localRunning = _shell.IsLocalServiceRunning;
        GatewayWorkspaceEntry? active = _shell.Context.ActiveGateway;
        bool canRotate = active?.Session is
        {
            State: AcpConnectionState.Connected,
            PasswordChangeRequired: false,
        };

        return new TrayMenuState(
            SupportsLocalGatewayHost: supportsLocal,
            CanStartLocalService: supportsLocal && !localRunning,
            CanStopLocalService: supportsLocal && localRunning,
            CanRestartLocalService: supportsLocal && localRunning,
            CanRotateNextAccount: canRotate);
    }

    internal string ResolveCopyV1Address()
    {
        string? baseUrl = _shell.TrayStatus.BaseUrl;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            GatewayWorkspaceEntry? active = _shell.Context.ActiveGateway;
            baseUrl = active is not null
                ? PathResolutionRules.ResolveGatewayHttpBaseUrl(active.Profile, null, null)
                : _shell.Keys.GatewayBaseUrl;
        }

        return $"{baseUrl.TrimEnd('/')}/v1";
    }

    private void InitializeTrayPeerIfSupported(
        Func<TrayPeerCallbacks, TrayStatusSnapshot, TrayMenuState, ITrayPeer>? peerFactory)
    {
        if (!_shell.Context.SystemIntegration.SupportsTray)
        {
            return;
        }

        var callbacks = new TrayPeerCallbacks(
            OnActivateWindow: ShowAndActivateWindow,
            OnToggleWindowVisibility: ToggleWindowVisibility,
            OnStartLocalService: () => _ = _shell.StartLocalServiceAsync(),
            OnStopLocalService: () => _ = _shell.StopLocalServiceAsync(),
            OnRestartLocalService: () => _ = _shell.RestartLocalServiceAsync(),
            OnRotateNextAccount: () => _ = _shell.Accounts.RotateNextAsync(),
            OnCopyV1Address: () => _ = _shell.Context.SystemIntegration.CopyTextAsync(ResolveCopyV1Address()),
            OnExit: () => _ = RequestCleanExitAsync());

        TrayStatusSnapshot initialStatus = _shell.TrayStatus;
        TrayMenuState initialMenu = BuildMenuState();
        _peer = peerFactory is not null
            ? peerFactory(callbacks, initialStatus, initialMenu)
            : new AvaloniaTrayPeer(callbacks, initialStatus, initialMenu);

        _shell.TrayStatusChanged += OnTrayStatusChanged;
        _shell.PropertyChanged += OnShellPropertyChanged;
        Locale.Changed += OnLanguageChanged;
    }

    private void ToggleWindowVisibility()
    {
        if (_mainWindow.IsVisible)
        {
            _mainWindow.Hide();
        }
        else
        {
            ShowAndActivateWindow();
        }
    }

    private void OnTrayStatusChanged(TrayStatusSnapshot snapshot) => PostOnUiThread(() =>
    {
        if (_disposed || _peer is null)
        {
            return;
        }

        _peer.UpdateState(snapshot);
        _peer.RebuildMenu(BuildMenuState());
    });

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MainShellViewModel.IsLocalServiceRunning)
            or nameof(MainShellViewModel.SupportsLocalGatewayHost)
            or nameof(MainShellViewModel.HasActiveGateway)))
        {
            return;
        }

        PostOnUiThread(() =>
        {
            if (_disposed || _peer is null)
            {
                return;
            }

            _peer.RebuildMenu(BuildMenuState());
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => PostOnUiThread(() =>
    {
        if (_disposed || _peer is null)
        {
            return;
        }

        _peer.UpdateState(_shell.TrayStatus);
        _peer.RebuildMenu(BuildMenuState());
    });

    private static void PostOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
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
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Locale.Changed -= OnLanguageChanged;
        _shell.PropertyChanged -= OnShellPropertyChanged;
        _shell.TrayStatusChanged -= OnTrayStatusChanged;
        _mainWindow.Closing -= OnMainWindowClosing;
        _peer?.Dispose();
        _peer = null;
    }
}
