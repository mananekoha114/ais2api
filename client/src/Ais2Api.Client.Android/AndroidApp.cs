// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Android.Platform;
using Ais2Api.Client.Core.Abstractions;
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
/// to the application class, so bundled notices, the system CA bundle export and the shared shell
/// factory are prepared here before any activity attaches.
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
        platformPaths.ExtractBundledNotices(Assets);

        try
        {
            AndroidCaBundleExporter.EnsureExported(platformPaths.CaBundleFile);
        }
        catch
        {
            // Retry during GatewayForegroundService startup if early export fails.
        }

        Ais2ApiApp.DefaultShellFactory = () => CreateAndroidShell(platformPaths);

        return base.CustomizeAppBuilder(builder)
            .LogToTrace();
    }

    private MainShellViewModel CreateAndroidShell(AndroidPlatformPaths platformPaths)
    {
        PlatformPaths resolved = platformPaths.Resolve();
        Directory.CreateDirectory(resolved.ClientStateDir);
        Directory.CreateDirectory(resolved.DataDir);

        ICredentialVault vault = new AndroidKeystoreCredentialVault(resolved.ClientStateDir);
        var workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: false);
        var host = new AndroidGatewayProcessHost(this, platformPaths);
        IClientSettingsService settings = ClientSettingsService.ForStore(new ClientSettingsStore(resolved.ClientStateDir));
        IWorkspaceStateService workspaceState = WorkspaceStateService.ForStore(new WorkspaceStore(resolved.ClientStateDir), workspace);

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
        };

        // The saved language and theme apply before the shell builds its texts and views.
        ClientBootstrap.Apply(ctx);
        var shell = new MainShellViewModel(ctx);
        // Default to narrow mobile width until the first Avalonia layout pass reports actual width.
        shell.UpdateViewportWidth(412.0);
        return shell;
    }
}
