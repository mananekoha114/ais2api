// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;

namespace Ais2Api.Client.UI.Tests;

internal sealed class SyncUiDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}

internal sealed class FakeThemeService : IThemeService
{
    public ClientThemeMode CurrentMode { get; private set; } = ClientThemeMode.System;
    public void ApplyTheme(ClientThemeMode mode) => CurrentMode = mode;
}

internal sealed class FakeDialogService : IDialogService
{
    public bool ConfirmResult { get; set; } = true;
    public string? PromptResult { get; set; } = "vault-passphrase-123";
    public List<string> ConfirmTitles { get; } = [];
    public string? LastInfoTitle { get; private set; }
    public string? LastInfoMessage { get; private set; }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "确认", string cancelText = "取消")
    {
        ConfirmTitles.Add(title);
        return Task.FromResult(ConfirmResult);
    }

    public Task<string?> PromptAsync(string title, string message, string placeholder = "", bool isSecret = false, string confirmText = "确定") =>
        Task.FromResult(PromptResult);

    public Task ShowInfoAsync(string title, string message)
    {
        LastInfoTitle = title;
        LastInfoMessage = message;
        return Task.CompletedTask;
    }
}

internal sealed class FakeFileTransferService : IFileTransferService
{
    public byte[]? LastSavedBytes { get; private set; }
    public string? LastSavedFileName { get; private set; }
    public string? NextTextToOpen { get; set; }
    public byte[]? NextBinaryToOpen { get; set; }

    public Task<bool> SaveBytesAsync(string title, string suggestedFileName, string defaultExtension, byte[] content, CancellationToken cancellationToken = default)
    {
        LastSavedFileName = suggestedFileName;
        LastSavedBytes = content;
        return Task.FromResult(true);
    }

    public Task<string?> OpenTextFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken = default) =>
        Task.FromResult(NextTextToOpen);

    public Task<byte[]?> OpenBinaryFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken = default) =>
        Task.FromResult(NextBinaryToOpen);
}

internal sealed class FakePlatformPaths : IPlatformPaths
{
    public FakePlatformPaths(bool supportsLocal = true)
    {
        SupportsLocalGatewayHost = supportsLocal;
    }

    public bool SupportsLocalGatewayHost { get; }
    public string? BundledNoticesDirectory { get; set; }

    public PlatformPaths Resolve() => new()
    {
        AppDir = "/tmp/ais2api-ui-test",
        IsPortable = true,
        ConfigFile = "/tmp/ais2api-ui-test/config.json",
        DataDir = "/tmp/ais2api-ui-test/data",
        ClientStateDir = "/tmp/ais2api-ui-test/data/client",
        ServiceLogFile = "/tmp/ais2api-ui-test/data/service.log",
        ServiceLogRotatedFile = "/tmp/ais2api-ui-test/data/service.1.log",
        SupportsLocalGatewayHost = SupportsLocalGatewayHost,
    };

    public string? FindServiceExecutable(string? explicitOverride = null) => "/tmp/ais2api-ui-test/bin/ais2api";

    public string? FindBundledNoticesDirectory() => BundledNoticesDirectory;
}

internal sealed class FakeSystemIntegration : ISystemIntegration
{
    public bool SupportsTray { get; set; } = true;
    public bool SupportsAutoStart { get; set; } = true;
    public bool SupportsBatteryOptimizationGuide { get; set; }
    public bool IsIgnoringBatteryOptimizations { get; set; } = true;
    public bool ThrowPlatformNotSupportedOnOpenDirectory { get; set; }
    public bool AutoStartValue { get; set; }
    public string? LastCopiedText { get; private set; }
    public string? LastOpenedDirectory { get; private set; }
    public int BatteryOptimizationRequestCount { get; private set; }

    public ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(AutoStartValue);

    public ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        AutoStartValue = enabled;
        return ValueTask.CompletedTask;
    }

    public ValueTask ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    public ValueTask OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        if (ThrowPlatformNotSupportedOnOpenDirectory)
        {
            throw new PlatformNotSupportedException("External file manager unavailable.");
        }

        LastOpenedDirectory = directoryPath;
        return ValueTask.CompletedTask;
    }

    public ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        LastCopiedText = text;
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> IsIgnoringBatteryOptimizationsAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(IsIgnoringBatteryOptimizations);

    public ValueTask RequestIgnoreBatteryOptimizationsAsync(CancellationToken cancellationToken = default)
    {
        BatteryOptimizationRequestCount++;
        IsIgnoringBatteryOptimizations = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeGatewayProcessHost : IGatewayProcessHost
{
    public bool IsSupported => true;
    public PlatformPaths Paths => new FakePlatformPaths().Resolve();
    public GatewayHostState CurrentState { get; private set; } = new() { Running = false };
    public int RestartCount { get; private set; }
    public string? LastSetupBackend { get; private set; } = "unset";

    public event Action<GatewayHostState>? StateChanged;

    public Task<JsonElement> InitAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(JsonDocument.Parse("{\"ok\":true}").RootElement.Clone());

    public Task<JsonElement> DoctorAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(JsonDocument.Parse("{\"browser_configured\":true}").RootElement.Clone());

    public Task<JsonElement> RunSetupAsync(string? backend = null, Action<string>? onProgressLine = null, CancellationToken cancellationToken = default)
    {
        LastSetupBackend = backend;
        onProgressLine?.Invoke($"setup stage: {backend ?? "auto"}");
        return Task.FromResult(JsonDocument.Parse("{\"ok\":true}").RootElement.Clone());
    }

    public Task<GatewayBootstrapResult> StartOrAttachAsync(CancellationToken cancellationToken = default)
    {
        CurrentState = new GatewayHostState { Running = true, OwnedProcessId = 1234 };
        StateChanged?.Invoke(CurrentState);
        return Task.FromResult(new GatewayBootstrapResult
        {
            LocalBaseUrl = "http://127.0.0.1:18451",
            DataDir = Paths.DataDir,
        });
    }

    public Task StopOwnedAsync(CancellationToken cancellationToken = default)
    {
        CurrentState = new GatewayHostState { Running = false };
        StateChanged?.Invoke(CurrentState);
        return Task.CompletedTask;
    }

    public Task StopExternalAsync(CancellationToken cancellationToken = default) => StopOwnedAsync(cancellationToken);

    public Task RestartAsync(CancellationToken cancellationToken = default)
    {
        RestartCount++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// Programmable in-memory ACP v2 server for fast, deterministic ViewModel integration tests.
/// </summary>
internal sealed class MockAcpServer : IAsyncDisposable
{
    private readonly DuplexPipeAcpTransport _serverTransport;
    private readonly Func<string, JsonElement?, uint, DuplexPipeAcpTransport, Task<AcpRpcResponseEnvelope?>> _handler;
    private readonly bool _passwordChangeRequired;
    private readonly string _transportKind;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;

    public MockAcpServer(
        DuplexPipeAcpTransport serverTransport,
        Func<string, JsonElement?, uint, DuplexPipeAcpTransport, Task<AcpRpcResponseEnvelope?>> handler,
        bool passwordChangeRequired = false,
        string transportKind = "ipc")
    {
        _serverTransport = serverTransport;
        _handler = handler;
        _passwordChangeRequired = passwordChangeRequired;
        _transportKind = transportKind;
    }

    public DuplexPipeAcpTransport Transport => _serverTransport;

    public async Task StartAsync()
    {
        await _serverTransport.ConnectAsync().ConfigureAwait(false);
        _loopTask = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        try
        {
            AcpFrame? hello = await _serverTransport.ReadFrameAsync(_cts.Token).ConfigureAwait(false);
            if (hello is null) return;

            byte[] ackBytes = JsonSerializer.SerializeToUtf8Bytes(
                new AcpHelloAckPayload
                {
                    Version = 2,
                    ServerVersion = "0.2.0",
                    Transport = _transportKind,
                    AuthRequired = false,
                    Authenticated = true,
                    LocalOwner = _transportKind == "ipc",
                    PasswordChangeRequired = _passwordChangeRequired,
                    Capabilities = ["domain", "events", "logs.tail", "queue", "vault", "browser.recycle"],
                },
                AcpJsonContext.Default.AcpHelloAckPayload);
            await _serverTransport.WriteFrameAsync(new AcpFrame(AcpFrameType.HelloAck, 0, ackBytes), _cts.Token)
                .ConfigureAwait(false);

            while (!_cts.IsCancellationRequested)
            {
                AcpFrame? frame = await _serverTransport.ReadFrameAsync(_cts.Token).ConfigureAwait(false);
                if (frame is null) break;

                if (frame.Value.Type == AcpFrameType.RpcRequest)
                {
                    AcpRpcRequestEnvelope env = JsonSerializer.Deserialize(
                        frame.Value.Payload.Span,
                        AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
                    AcpRpcResponseEnvelope? resp = await _handler(env.Method, env.Params, frame.Value.StreamId, _serverTransport)
                        .ConfigureAwait(false);
                    if (resp is not null)
                    {
                        byte[] respBytes = JsonSerializer.SerializeToUtf8Bytes(resp, AcpJsonContext.Default.AcpRpcResponseEnvelope);
                        await _serverTransport.WriteFrameAsync(
                                new AcpFrame(AcpFrameType.RpcResponse, frame.Value.StreamId, respBytes),
                                _cts.Token)
                            .ConfigureAwait(false);
                    }
                }
            }
        }
        catch
        {
            // Normal test teardown.
        }
    }

    public static AcpRpcResponseEnvelope Ok<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) =>
        new() { Ok = true, Data = JsonSerializer.SerializeToElement(value, typeInfo) };

    public static AcpRpcResponseEnvelope OkJson(string rawJson) =>
        new() { Ok = true, Data = JsonDocument.Parse(rawJson).RootElement.Clone() };

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        await _serverTransport.DisposeAsync().ConfigureAwait(false);
        if (_loopTask is not null)
        {
            try { await _loopTask.ConfigureAwait(false); } catch { }
        }

        _cts.Dispose();
    }
}

internal static class TestContextFactory
{
    public static (UiAppContext Context, FakeDialogService Dialogs, FakeFileTransferService Files, FakeThemeService Theme, FakeSystemIntegration System, FakeGatewayProcessHost Host) Create(
        Func<GatewayProfile, string?, IAcpTransport> transportFactory,
        bool isMacOs = false)
    {
        var vault = new InMemoryCredentialVault();
        var workspace = new MultiGatewayWorkspace(vault, transportFactory, isMacOsOverride: isMacOs);
        var dialogs = new FakeDialogService();
        var files = new FakeFileTransferService();
        var theme = new FakeThemeService();
        var sys = new FakeSystemIntegration();
        var host = new FakeGatewayProcessHost();

        var ctx = new UiAppContext
        {
            Workspace = workspace,
            CredentialVault = vault,
            PlatformPaths = new FakePlatformPaths(!isMacOs),
            SystemIntegration = sys,
            VaultSync = new VaultSyncService(),
            Dialogs = dialogs,
            Files = files,
            Theme = theme,
            Notifications = new InlineNotificationService(),
            Dispatcher = new SyncUiDispatcher(),
            LocalGatewayHost = isMacOs ? null : host,
        };

        return (ctx, dialogs, files, theme, sys, host);
    }
}
