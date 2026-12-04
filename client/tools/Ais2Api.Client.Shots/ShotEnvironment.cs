// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.Tests;
using Ais2Api.Client.UI.ViewModels;

namespace Ais2Api.Client.Shots;

/// <summary>
/// Builds the <see cref="UiAppContext"/> for screenshots: real Avalonia dispatcher, theme service and
/// dialog overlay, harness fakes for files and system integration, and neutral synthetic paths.
/// </summary>
internal static class ShotEnvironment
{
    public const string SyntheticAppDir = SyntheticGateway.SyntheticAppDir;
    public const string SyntheticDataDir = SyntheticGateway.SyntheticDataDir;
    public const string SyntheticConfigFile = SyntheticGateway.SyntheticConfigFile;

    public static PlatformPaths SyntheticPaths { get; } = new()
    {
        AppDir = SyntheticAppDir,
        IsPortable = true,
        ConfigFile = SyntheticConfigFile,
        DataDir = SyntheticDataDir,
        ClientStateDir = SyntheticDataDir + @"\client",
        ServiceLogFile = SyntheticDataDir + @"\service.log",
        ServiceLogRotatedFile = SyntheticDataDir + @"\service.1.log",
        SupportsLocalGatewayHost = true,
    };

    public static UiAppContext CreateContext(DuplexPipeAcpTransport clientTransport, IGatewayProcessHost localHost)
    {
        var vault = new InMemoryCredentialVault();
        return new UiAppContext
        {
            // Only the local profile reaches the synthetic gateway; the remote demo profiles fail to connect.
            Workspace = new MultiGatewayWorkspace(
                vault,
                (profile, _) => profile.Kind == GatewayProfileKind.LocalIpc
                    ? clientTransport
                    : throw new IOException("Connection refused (demo)"),
                isMacOsOverride: false),
            CredentialVault = vault,
            PlatformPaths = new ShotPlatformPaths(),
            SystemIntegration = new FakeSystemIntegration(),
            VaultSync = new VaultSyncService(),
            Dialogs = new AvaloniaDialogService(),
            Files = new FakeFileTransferService(),
            Theme = new AvaloniaThemeService(),
            Notifications = new InlineNotificationService(),
            Dispatcher = new AvaloniaUiDispatcher(),
            LocalGatewayHost = localHost,
        };
    }

    private sealed class ShotPlatformPaths : IPlatformPaths
    {
        public bool SupportsLocalGatewayHost => true;

        public PlatformPaths Resolve() => SyntheticPaths;

        public string? FindServiceExecutable(string? explicitOverride = null) => SyntheticAppDir + @"\ais2api.exe";

        public string? FindBundledNoticesDirectory() => null;
    }
}

/// <summary>Local gateway host stand-in that reports a running, client-owned gateway.</summary>
internal sealed class ShotGatewayHost : IGatewayProcessHost
{
    private static readonly JsonElement OkResult = JsonDocument.Parse("""{"ok":true}""").RootElement.Clone();

    // What the doctor reports for the bundled runtime, without any paths.
    private static readonly JsonElement DoctorResult = JsonDocument.Parse("""
        {"browser_backend":"auto","browser_configured":true,"browser_exists":true,
         "camoufox":{"source":"bundle","pinned":"158.0.1-beta.41","state":"installed","setup_needed":false},
         "spidermonkey":{"available":true,"state":"ready","setup_needed":false}}
        """).RootElement.Clone();

    private static readonly string[] SetupLines =
    [
        "camoufox: using the bundled 158.0.1-beta.41",
        "camoufox: verifying 412 files",
        "camoufox: all files match",
        "fpgen: embedded model-2/2026",
    ];

    public bool IsSupported => true;

    public PlatformPaths Paths => ShotEnvironment.SyntheticPaths;

    public GatewayHostState CurrentState { get; private set; } = new() { Running = false };

    public event Action<GatewayHostState>? StateChanged;

    public Task<JsonElement> InitAsync(CancellationToken cancellationToken = default) => Task.FromResult(OkResult);

    public Task<JsonElement> DoctorAsync(CancellationToken cancellationToken = default) => Task.FromResult(DoctorResult);

    public Task<JsonElement> DiagnosticsReportAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(JsonDocument.Parse("""{"report":"ais2api-diagnostics","format":2,"version":"0.2.0","service":{"running":false}}""").RootElement.Clone());

    public Task<JsonElement> RunSetupAsync(string? backend = null, Action<string>? onProgressLine = null, CancellationToken cancellationToken = default)
    {
        foreach (string line in SetupLines)
        {
            onProgressLine?.Invoke(line);
        }

        return Task.FromResult(OkResult);
    }

    public Task<GatewayBootstrapResult> StartOrAttachAsync(CancellationToken cancellationToken = default)
    {
        SetState(new GatewayHostState { Running = true, OwnedProcessId = 4242, Status = new StatusDto { Running = true, Ready = true, Version = "0.2.0" } });
        return Task.FromResult(new GatewayBootstrapResult { LocalBaseUrl = "http://127.0.0.1:18451", DataDir = Paths.DataDir });
    }

    public Task StopOwnedAsync(CancellationToken cancellationToken = default)
    {
        SetState(new GatewayHostState { Running = false });
        return Task.CompletedTask;
    }

    public Task StopExternalAsync(CancellationToken cancellationToken = default) => StopOwnedAsync(cancellationToken);

    public Task RestartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private void SetState(GatewayHostState state)
    {
        CurrentState = state;
        StateChanged?.Invoke(state);
    }
}
