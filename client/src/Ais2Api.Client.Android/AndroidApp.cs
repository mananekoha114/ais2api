// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Android.Platform;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace Ais2Api.Client.Android;

/// <summary>
/// Process-wide Android entry point. Avalonia 12 moved app builder customization from the activity
/// to the application class, so bundled notices and the shared shell factory are prepared here
/// before any activity attaches; CA bundle export runs lazily on a background thread when the
/// local gateway starts.
/// </summary>
[Application]
public sealed class AndroidApp : AvaloniaAndroidApplication<Ais2ApiApp>
{
    public AndroidApp(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        AndroidPlatformPaths platformPaths = new(this);
        StartDiagnostics(platformPaths);
        platformPaths.ExtractBundledNotices(Assets);

        Ais2ApiApp.DefaultShellFactory = () => CreateAndroidShell(platformPaths);

        AppBuilder appBuilder = base.CustomizeAppBuilder(builder);
#if DEBUG
        appBuilder = appBuilder.LogToTrace();
#endif
        return appBuilder;
    }

    /// <summary>
    /// Opens the client's event log, shared with <see cref="GatewayForegroundService"/> in this process,
    /// and records unhandled exceptions. The hooks only record; crash behavior is unchanged.
    /// </summary>
    private static void StartDiagnostics(AndroidPlatformPaths platformPaths)
    {
        try
        {
            PlatformPaths resolved = platformPaths.Resolve();
            var events = new ClientEventLog(resolved.ClientStateDir, AppInfo.Version);
            AndroidClientDiagnostics.Events = events;
            AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
                events.WriteCrashReport(e.Exception, "AndroidEnvironment.UnhandledExceptionRaiser", terminating: !e.Handled);
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                {
                    events.WriteCrashReport(ex, "AppDomain.UnhandledException", e.IsTerminating);
                }
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
                events.RecordException("crash", "unobserved_task_exception", e.Exception);
            events.Record(ClientEventLevel.Info, "client", "client_started", ClientEnvironmentFields.Startup());
        }
        catch
        {
            // Diagnostics are optional; the app starts without them.
        }
    }

    private MainShellViewModel CreateAndroidShell(AndroidPlatformPaths platformPaths)
    {
        PlatformPaths resolved = platformPaths.Resolve();
        Directory.CreateDirectory(resolved.ClientStateDir);
        Directory.CreateDirectory(resolved.DataDir);

        ICredentialVault vault = new AndroidKeystoreCredentialVault(resolved.ClientStateDir);
        var workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: false);
        var host = new AndroidGatewayProcessHost(this, platformPaths);
        IClientEventLog events = AndroidClientDiagnostics.Events;
        IClientSettingsService settings = ClientSettingsService.ForStore(new ClientSettingsStore(resolved.ClientStateDir, events));
        IWorkspaceStateService workspaceState = WorkspaceStateService.ForStore(new WorkspaceStore(resolved.ClientStateDir, events), workspace);

        var ctx = new UiAppContext
        {
            Workspace = workspace,
            CredentialVault = vault,
            PlatformPaths = platformPaths,
            SystemIntegration = new AndroidSystemIntegration(this),
            VaultSync = new VaultSyncService(),
            Dialogs = new AvaloniaDialogService(),
            Files = new AvaloniaFileTransferService(),
            Theme = new AvaloniaThemeService(),
            Notifications = new InlineNotificationService(),
            Dispatcher = new AvaloniaUiDispatcher(),
            LocalGatewayHost = host,
            Settings = settings,
            WorkspaceState = workspaceState,
            Visibility = AndroidVisibilityTracker.Shared,
            Diagnostics = events,
            NotifyAndroidWakeLockModeChanged = mode => GatewayForegroundService.NotifyWakeLockModeChanged(this, mode),
        };

        // The saved language and theme apply before the shell builds its texts and views.
        ClientBootstrap.Apply(ctx);
        var shell = new MainShellViewModel(ctx);
        // Default to narrow mobile width until the first Avalonia layout pass reports actual width.
        shell.UpdateViewportWidth(412.0);
        return shell;
    }
}
