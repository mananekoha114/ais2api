// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.Desktop.Platform;
using Ais2Api.Client.Desktop.Platform.Vault;
using Ais2Api.Client.Desktop.Serialization;
using Ais2Api.Client.UI;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

namespace Ais2Api.Client.Desktop;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // 1. Handle --headless-smoke BEFORE touching any GUI / display server (safe in CI & WSL without $DISPLAY).
        if (args.Any(static a => string.Equals(a, "--headless-smoke", StringComparison.OrdinalIgnoreCase)))
        {
            return RunHeadlessSmoke();
        }

        bool startMinimized = args.Any(static a => string.Equals(a, DesktopSystemIntegration.MinimizedArgument, StringComparison.OrdinalIgnoreCase));

        // 2. Enforce single-instance per client state directory; wake existing window if duplicate launch.
        var paths = new DesktopPlatformPaths();
        PlatformPaths resolved = paths.Resolve();
        var singleInstance = new SingleInstanceCoordinator(resolved.ClientStateDir);
        bool isPrimary = singleInstance.TryAcquireOrActivateExistingAsync().GetAwaiter().GetResult();
        if (!isPrimary)
        {
            singleInstance.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return 0;
        }

        // 3. Open the client's event log and record unhandled exceptions (recording only).
        IClientEventLog events = StartDiagnostics(resolved.ClientStateDir);

        // 4. Boot the Avalonia desktop shell (Fluent2Theme).
        TrayService? trayService = null;
        MainShellViewModel? desktopShell = null;
        using var systemIntegration = new DesktopSystemIntegration();
        using var visibilitySource = new DesktopWindowVisibilitySource();
        try
        {
            AppBuilder builder = BuildAvaloniaApp(
                paths,
                resolved,
                singleInstance,
                systemIntegration,
                visibilitySource,
                events,
                startMinimized,
                ts => trayService = ts,
                sh => desktopShell = sh);
            return builder.StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            trayService?.Dispose();
            if (desktopShell is not null)
            {
                try
                {
                    if (desktopShell.Context.LocalGatewayHost is { IsSupported: true } host)
                    {
                        if (host.CurrentState.Running && !host.CurrentState.AttachedExternal)
                        {
                            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            using (desktopShell.NotificationCenter.BeginIntentionalLocalLifecycle())
                            {
                                host.StopOwnedAsync(stopCts.Token).GetAwaiter().GetResult();
                            }
                        }

                        host.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    }
                }
                catch
                {
                    // Best-effort local host cleanup during desktop exit.
                }

                try
                {
                    desktopShell.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch
                {
                    // Best-effort shell cleanup during desktop exit.
                }
            }

            singleInstance.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Self-tests reflection-free JSON contexts, ACP binary frame codec, <c>.ais2vault</c> v1 crypto,
    /// desktop platform path resolution, and <see cref="MainShellViewModel"/> construction without
    /// initializing a display server.
    /// </summary>
    public static int RunHeadlessSmoke(TextWriter? output = null)
    {
        TextWriter writer = output ?? Console.Out;
        try
        {
            // 1. ACP frame codec round-trip.
            byte[] helloPayload = JsonSerializer.SerializeToUtf8Bytes(
                new AcpHelloPayload { Version = 2, Client = AcpProtocolConstants.DefaultClientName, ClientVersion = AcpProtocolConstants.DefaultClientVersion, ClientNonce = AcpHmacAuth.GenerateNonceHex() },
                AcpJsonContext.Default.AcpHelloPayload);
            byte[] wire = AcpFrameCodec.Encode(new AcpFrame(AcpFrameType.Hello, 0, helloPayload));
            AcpFrame decoded = AcpFrameCodec.DecodeSingle(wire);
            bool frameOk = decoded.Type == AcpFrameType.Hello && decoded.Payload.Span.SequenceEqual(helloPayload);

            // 2. AcpJsonContext round-trip.
            var cfg = new GatewayConfigDto { Bind = "127.0.0.1", Port = 18451, AdminHttpEnabled = false };
            string cfgJson = JsonSerializer.Serialize(cfg, AcpJsonContext.Default.GatewayConfigDto);
            GatewayConfigDto? decodedCfg = JsonSerializer.Deserialize(cfgJson, AcpJsonContext.Default.GatewayConfigDto);
            bool jsonOk = decodedCfg is { Port: 18451, AdminHttpEnabled: false };

            // 3. .ais2vault v1 crypto round-trip.
            byte[] plain = Encoding.UTF8.GetBytes("{\"version\":1,\"exported_at\":1764345600,\"accounts\":[]}");
            byte[] vaultBytes = VaultCrypto.EncryptRaw(plain, "smoke-passphrase-2026", VaultCrypto.MinIterations);
            byte[] decrypted = VaultCrypto.DecryptRaw(vaultBytes, "smoke-passphrase-2026");
            bool vaultOk = decrypted.AsSpan().SequenceEqual(plain);

            // 4. DesktopPlatformPaths & MainShellViewModel construction (also exercises UiJsonContext via ConfigViewModel).
            var paths = new DesktopPlatformPaths();
            PlatformPaths resolved = paths.Resolve();
            var inMemVault = new InMemoryCredentialVault();
            var workspace = new MultiGatewayWorkspace(inMemVault, isMacOsOverride: !paths.SupportsLocalGatewayHost);
            var uiCtx = new UiAppContext
            {
                Workspace = workspace,
                CredentialVault = inMemVault,
                PlatformPaths = paths,
                SystemIntegration = new HeadlessSystemIntegration(),
                VaultSync = new VaultSyncService(),
                Dialogs = new HeadlessDialogService(),
                Files = new HeadlessFileTransferService(),
                Theme = new InMemoryThemeService(),
                Notifications = new InlineNotificationService(),
                Dispatcher = new HeadlessDispatcher(),
                LocalGatewayHost = null,
            };

            var shell = new MainShellViewModel(uiCtx);
            bool shellOk;
            int modulesCount;
            try
            {
                shell.Config.ApplyConfigView(new ConfigViewDto { Config = cfg, ConfigFile = resolved.ConfigFile });
                shellOk = shell.NavigationItems.Count == 10 && shell.Config.AdminHttpEnabled == false;
                modulesCount = shell.NavigationItems.Count;
            }
            finally
            {
                shell.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }

            if (!frameOk || !jsonOk || !vaultOk || !shellOk)
            {
                writer.WriteLine("{\"status\":\"error\",\"mode\":\"headless-smoke\",\"message\":\"self-test assertion failed\"}");
                return 1;
            }

            var report = new HeadlessSmokeReport
            {
                Status = "ok",
                Mode = "headless-smoke",
                Platform = paths.OsKind.ToString().ToLowerInvariant(),
                SupportsLocalGatewayHost = paths.SupportsLocalGatewayHost,
                AcpFrameOk = frameOk,
                AcpJsonOk = jsonOk,
                VaultCryptoOk = vaultOk,
                ShellViewModelOk = shellOk,
                ModulesCount = modulesCount,
            };

            writer.WriteLine(JsonSerializer.Serialize(report, DesktopJsonContext.Default.HeadlessSmokeReport));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"headless-smoke failed: {ex}");
            return 1;
        }
    }

    /// <summary>
    /// Opens the client's event log and hooks unhandled exceptions. The hooks write a crash report or an
    /// event and change nothing else: a crash still ends the process as before.
    /// </summary>
    private static IClientEventLog StartDiagnostics(string clientStateDir)
    {
        try
        {
            var events = new ClientEventLog(clientStateDir, AppInfo.Version);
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
            return events;
        }
        catch
        {
            return ClientEventLog.Null;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<Ais2ApiApp>()
            .UsePlatformDetect();
#if DEBUG
        builder = builder.LogToTrace();
#endif
        return builder;
    }

    private static AppBuilder BuildAvaloniaApp(
        DesktopPlatformPaths paths,
        PlatformPaths resolved,
        SingleInstanceCoordinator singleInstance,
        DesktopSystemIntegration systemIntegration,
        DesktopWindowVisibilitySource visibilitySource,
        IClientEventLog events,
        bool startMinimized,
        Action<TrayService> onTrayCreated,
        Action<MainShellViewModel> onShellCreated)
    {
        AppBuilder builder = AppBuilder.Configure(() =>
            {
                var app = new Ais2ApiApp
                {
                    StartMinimized = startMinimized,
                    ShellFactory = () =>
                    {
                        MainShellViewModel shell = CreateDesktopShell(paths, resolved, systemIntegration, visibilitySource, events);
                        onShellCreated(shell);
                        return shell;
                    },
                    ConfigureDesktopWindow = (window, shell) =>
                    {
                        window.Icon = DesktopIcons.Load();
                        visibilitySource.Attach(window);
                        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                        {
                            var tray = new TrayService(window, shell, desktop);
                            onTrayCreated(tray);
                            desktop.Exit += (_, _) =>
                            {
                                shell.Context.Settings.Flush();
                                shell.Context.WorkspaceState.SaveNow();
                            };
                            singleInstance.ActivationRequested += () =>
                                shell.Context.Dispatcher.Post(tray.ShowAndActivateWindow);
                        }
                    },
                };
                return app;
            })
            .UsePlatformDetect();
#if DEBUG
        builder = builder.LogToTrace();
#endif
        return builder;
    }

    private static MainShellViewModel CreateDesktopShell(
        DesktopPlatformPaths paths,
        PlatformPaths resolved,
        DesktopSystemIntegration systemIntegration,
        IClientVisibilitySource visibilitySource,
        IClientEventLog events)
    {
        ICredentialVault vault = DesktopCredentialVaultFactory.Create(resolved.ClientStateDir);
        var workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: !paths.SupportsLocalGatewayHost);
        IClientSettingsService settings = ClientSettingsService.ForStore(new ClientSettingsStore(resolved.ClientStateDir, events));
        IGatewayProcessHost? host = paths.SupportsLocalGatewayHost
            ? new DesktopGatewayProcessHost(
                paths,
                events: events,
                overridesProvider: () =>
                {
                    ClientSettings current = settings.Current;
                    return new LocalGatewayHostOverrides(
                        current.LocalGatewayExecutableOverride,
                        current.LocalGatewayConfigFileOverride,
                        current.LocalGatewayExtraEnv);
                })
            : null;
        IWorkspaceStateService workspaceState = WorkspaceStateService.ForStore(new WorkspaceStore(resolved.ClientStateDir, events), workspace);

        var ctx = new UiAppContext
        {
            Workspace = workspace,
            CredentialVault = vault,
            PlatformPaths = paths,
            SystemIntegration = systemIntegration,
            VaultSync = new VaultSyncService(),
            Dialogs = new AvaloniaDialogService(),
            Files = new AvaloniaFileTransferService(),
            Theme = new AvaloniaThemeService(),
            Notifications = new InlineNotificationService(),
            Dispatcher = new AvaloniaUiDispatcher(),
            LocalGatewayHost = host,
            Settings = settings,
            WorkspaceState = workspaceState,
            Visibility = visibilitySource,
            Diagnostics = events,
        };

        // The saved language and theme apply before the shell builds its texts and views.
        ClientBootstrap.Apply(ctx);
        return new MainShellViewModel(ctx);
    }

    private sealed class HeadlessDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    private sealed class HeadlessDialogService : IDialogService
    {
        public Task<DialogResult> ShowAsync(DialogRequest request) => Task.FromResult(DialogResult.None);
        public Task<bool> ConfirmAsync(string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
        public Task<string?> PromptAsync(string title, string message, string placeholder = "", bool isSecret = false, string? confirmText = null) => Task.FromResult<string?>(null);
        public Task ShowInfoAsync(string title, string message) => Task.CompletedTask;
    }

    private sealed class HeadlessFileTransferService : IFileTransferService
    {
        public Task<bool> SaveBytesAsync(string title, string suggestedFileName, string defaultExtension, byte[] content, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<string?> OpenTextFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<byte[]?> OpenBinaryFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);
    }

    private sealed class HeadlessSystemIntegration : ISystemIntegration
    {
        public bool SupportsTray => false;
        public bool SupportsAutoStart => false;
        public ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask<bool> ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
