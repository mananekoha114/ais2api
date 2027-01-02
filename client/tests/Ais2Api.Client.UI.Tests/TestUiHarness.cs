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
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;

namespace Ais2Api.Client.UI.Tests;

internal sealed class SyncUiDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}

internal sealed class FakeDialogService : IDialogService
{
    public bool ConfirmResult { get; set; } = true;
    public string? PromptResult { get; set; } = "vault-passphrase-123";
    public List<string> ConfirmTitles { get; } = [];
    public string? LastInfoTitle { get; private set; }
    public string? LastInfoMessage { get; private set; }

    /// <summary>Requests that went through <see cref="ShowAsync"/>, oldest first.</summary>
    public List<DialogRequest> Requests { get; } = [];

    /// <summary>Answers <see cref="ShowAsync"/>; by default prompts return <see cref="PromptResult"/> and other dialogs <see cref="ConfirmResult"/>.</summary>
    public Func<DialogRequest, DialogResult>? ShowHandler { get; set; }

    public Task<DialogResult> ShowAsync(DialogRequest request)
    {
        Requests.Add(request);
        if (ShowHandler is not null)
        {
            return Task.FromResult(ShowHandler(request));
        }

        if (request.Prompt is not null)
        {
            return Task.FromResult(PromptResult is null ? DialogResult.None : new DialogResult(DialogButton.Primary, PromptResult));
        }

        return Task.FromResult(ConfirmResult ? new DialogResult(DialogButton.Primary) : DialogResult.None);
    }

    public Task<bool> ConfirmAsync(string title, string message, string? confirmText = null, string? cancelText = null)
    {
        ConfirmTitles.Add(title);
        return Task.FromResult(ConfirmResult);
    }

    public Task<string?> PromptAsync(string title, string message, string placeholder = "", bool isSecret = false, string? confirmText = null) =>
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

    /// <summary>False acts like a cancelled save dialog: nothing is kept and the call returns false.</summary>
    public bool SaveResult { get; set; } = true;

    public int SaveCount { get; private set; }

    public Task<bool> SaveBytesAsync(string title, string suggestedFileName, string defaultExtension, byte[] content, CancellationToken cancellationToken = default)
    {
        SaveCount++;
        if (!SaveResult)
        {
            return Task.FromResult(false);
        }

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
    public bool LastAutoStartMinimized { get; private set; }

    /// <summary>When set, changing auto-start fails the way a refusing platform does.</summary>
    public bool FailAutoStartChanges { get; set; }

    public int AutoStartChangeCount { get; private set; }
    public string? LastCopiedText { get; private set; }
    public string? LastOpenedDirectory { get; private set; }
    public int BatteryOptimizationRequestCount { get; private set; }

    public ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(AutoStartValue);

    public ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default) =>
        SetAutoStartEnabledAsync(enabled, startMinimized: false, cancellationToken);

    public ValueTask SetAutoStartEnabledAsync(bool enabled, bool startMinimized, CancellationToken cancellationToken = default)
    {
        AutoStartChangeCount++;
        if (FailAutoStartChanges)
        {
            throw new UnauthorizedAccessException("Access to the startup entry is denied.");
        }

        AutoStartValue = enabled;
        LastAutoStartMinimized = startMinimized;
        return ValueTask.CompletedTask;
    }

    public List<(string Title, string Message)> Notifications { get; } = [];
    public bool NotificationResult { get; set; } = true;
    public Exception? NotificationException { get; set; }

    public ValueTask<bool> ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default)
    {
        if (NotificationException is not null)
        {
            throw NotificationException;
        }

        Notifications.Add((title, message));
        return ValueTask.FromResult(NotificationResult);
    }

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
    public PlatformPaths Paths => PathsOverride ?? new FakePlatformPaths().Resolve();

    /// <summary>Points the host at real folders, for example a temporary data folder with logs.</summary>
    public PlatformPaths? PathsOverride { get; set; }

    /// <summary>What <see cref="DiagnosticsReportAsync"/> returns.</summary>
    public string DiagnosticsReportJson { get; set; } =
        """{"report":"ais2api-diagnostics","format":2,"version":"0.2.0","platform":"windows-x64","service":{"running":false},"accounts":[],"recent":[],"timeline":[]}""";

    /// <summary>When set, <see cref="DiagnosticsReportAsync"/> fails with it.</summary>
    public Exception? DiagnosticsReportError { get; set; }

    public int DiagnosticsReportCount { get; private set; }
    public GatewayHostState CurrentState { get; private set; } = new() { Running = false };
    public int RestartCount { get; private set; }
    public int StartOrAttachCount { get; private set; }
    public int TryAttachCount { get; private set; }
    public bool TryAttachSucceeds { get; set; }
    public Exception? StartOrAttachError { get; set; }
    public Exception? RestartError { get; set; }
    public string? LastSetupBackend { get; private set; } = "unset";

    /// <summary>Makes <see cref="StartOrAttachAsync"/> attach to an instance the client did not start.</summary>
    public bool AttachExternal { get; set; }

    /// <summary>When true, <see cref="RunSetupAsync"/> and <see cref="RestartAsync"/> emit <c>Running: false -&gt; true</c> transitions.</summary>
    public bool SimulateStopAndStartTransitions { get; set; }

    public int StopExternalCount { get; private set; }

    public event Action<GatewayHostState>? StateChanged;

    public Task<JsonElement> InitAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(JsonDocument.Parse("{\"ok\":true}").RootElement.Clone());

    public Task<JsonElement> DoctorAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(JsonDocument.Parse("{\"browser_configured\":true}").RootElement.Clone());

    public Task<JsonElement> DiagnosticsReportAsync(CancellationToken cancellationToken = default)
    {
        DiagnosticsReportCount++;
        return DiagnosticsReportError is not null
            ? Task.FromException<JsonElement>(DiagnosticsReportError)
            : Task.FromResult(JsonDocument.Parse(DiagnosticsReportJson).RootElement.Clone());
    }

    public Task<JsonElement> RunSetupAsync(string? backend = null, Action<string>? onProgressLine = null, CancellationToken cancellationToken = default)
    {
        LastSetupBackend = backend;
        if (SimulateStopAndStartTransitions && CurrentState.Running)
        {
            EmitState(new GatewayHostState { Running = false });
            EmitState(new GatewayHostState { Running = true, OwnedProcessId = 1235 });
        }

        onProgressLine?.Invoke($"setup stage: {backend ?? "auto"}");
        return Task.FromResult(JsonDocument.Parse("{\"ok\":true}").RootElement.Clone());
    }

    public Task<GatewayBootstrapResult> StartOrAttachAsync(CancellationToken cancellationToken = default)
    {
        StartOrAttachCount++;
        if (StartOrAttachError is not null)
        {
            return Task.FromException<GatewayBootstrapResult>(StartOrAttachError);
        }

        CurrentState = AttachExternal
            ? new GatewayHostState { Running = true, AttachedExternal = true }
            : new GatewayHostState { Running = true, OwnedProcessId = 1234 };
        StateChanged?.Invoke(CurrentState);
        return Task.FromResult(new GatewayBootstrapResult
        {
            LocalBaseUrl = "http://127.0.0.1:18451",
            DataDir = Paths.DataDir,
        });
    }

    public Task<GatewayBootstrapResult?> TryAttachAsync(CancellationToken cancellationToken = default)
    {
        TryAttachCount++;
        if (!TryAttachSucceeds)
        {
            return Task.FromResult<GatewayBootstrapResult?>(null);
        }

        CurrentState = new GatewayHostState { Running = true, AttachedExternal = true };
        StateChanged?.Invoke(CurrentState);
        return Task.FromResult<GatewayBootstrapResult?>(new GatewayBootstrapResult
        {
            LocalBaseUrl = "http://127.0.0.1:18451",
            DataDir = Paths.DataDir,
            AttachedExternal = true,
        });
    }

    public Task StopOwnedAsync(CancellationToken cancellationToken = default)
    {
        CurrentState = new GatewayHostState { Running = false };
        StateChanged?.Invoke(CurrentState);
        return Task.CompletedTask;
    }

    public Task StopExternalAsync(CancellationToken cancellationToken = default)
    {
        StopExternalCount++;
        return StopOwnedAsync(cancellationToken);
    }

    public Task RestartAsync(CancellationToken cancellationToken = default)
    {
        RestartCount++;
        if (RestartError is not null)
        {
            return Task.FromException(RestartError);
        }

        if (SimulateStopAndStartTransitions && CurrentState.Running)
        {
            EmitState(new GatewayHostState { Running = false });
            EmitState(new GatewayHostState { Running = true, OwnedProcessId = 1236 });
        }

        return Task.CompletedTask;
    }

    public void EmitState(GatewayHostState state)
    {
        CurrentState = state;
        StateChanged?.Invoke(state);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class MutableVisibilitySource(bool isVisible = true) : IClientVisibilitySource
{
    private bool _isVisible = isVisible;

    public bool IsVisibleInForeground
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value)
            {
                return;
            }

            _isVisible = value;
            VisibilityChanged?.Invoke(value);
        }
    }

    public event Action<bool>? VisibilityChanged;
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

    public static AcpRpcResponseEnvelope Error(string code, string message, int status = 400) =>
        new()
        {
            Ok = false,
            Error = new AcpErrorPayload
            {
                Status = status,
                Code = code,
                Message = message,
            },
        };

    private long _eventSeq;

    public Task PushEventAsync<T>(
        string topic,
        T payload,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken = default)
    {
        var envelope = new AcpEventPushEnvelope
        {
            Topic = topic,
            Seq = Interlocked.Increment(ref _eventSeq),
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Data = JsonSerializer.SerializeToElement(payload, typeInfo),
        };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, AcpJsonContext.Default.AcpEventPushEnvelope);
        return _serverTransport.WriteFrameAsync(new AcpFrame(AcpFrameType.EventPush, 0, bytes), cancellationToken).AsTask();
    }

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

/// <summary>
/// A clock that only moves when <see cref="Advance"/> is called. Due timers fire synchronously on the
/// calling thread, in due order; periodic timers are rescheduled each time.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
    private long _monotonicTicks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _monotonicTicks;
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    /// <summary>Simulates a wall-clock jump (for example NTP step backwards) without rewinding monotonic time.</summary>
    public void SetWallClock(DateTimeOffset utcNow)
    {
        lock (_gate)
        {
            _now = utcNow;
        }
    }

    /// <summary>Timers that are scheduled to fire.</summary>
    public int ScheduledTimerCount
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count(static t => t.DueAt is not null);
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        lock (_gate)
        {
            _timers.Add(timer);
        }

        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        long targetTicks;
        lock (_gate)
        {
            targetTicks = _monotonicTicks + delta.Ticks;
        }

        while (true)
        {
            ManualTimer? next;
            lock (_gate)
            {
                next = _timers.Where(t => t.DueAtTicks <= targetTicks).MinBy(static t => t.DueAtTicks);
                if (next is null)
                {
                    long rem = targetTicks - _monotonicTicks;
                    _monotonicTicks = targetTicks;
                    _now += TimeSpan.FromTicks(rem);
                    return;
                }

                long step = next.DueAtTicks!.Value - _monotonicTicks;
                _monotonicTicks = next.DueAtTicks.Value;
                _now += TimeSpan.FromTicks(step);
                next.DueAtTicks = next.Period > TimeSpan.Zero ? _monotonicTicks + next.Period.Ticks : null;
            }

            next.Fire();
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        public long? DueAtTicks { get; set; }

        public long? DueAt => DueAtTicks;

        public TimeSpan Period { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                if (!owner._timers.Contains(this))
                {
                    return false;
                }

                DueAtTicks = dueTime == Timeout.InfiniteTimeSpan ? null : owner._monotonicTicks + dueTime.Ticks;
                Period = period == Timeout.InfiniteTimeSpan ? TimeSpan.Zero : period;
                return true;
            }
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal static class TestWait
{
    /// <summary>Polls <paramref name="condition"/> until it holds; fails the test after <paramref name="timeout"/>.</summary>
    public static async Task UntilAsync(Func<bool> condition, string because, TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting until {because}.");
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }
}

internal static class TestContextFactory
{
    /// <param name="time">Clock for the shell's polling and the notification timers; the system clock by default.</param>
    /// <param name="dialogs">Replaces the <see cref="FakeDialogService"/> in the context, for example with the real overlay router.</param>
    /// <param name="dispatcher">Replaces the inline <see cref="SyncUiDispatcher"/>, for example with the Avalonia dispatcher when views stay attached while data loads.</param>
    /// <param name="settings">The client settings; fresh in-memory defaults by default.</param>
    /// <param name="diagnostics">The client's event log; drops events by default.</param>
    public static (UiAppContext Context, FakeDialogService Dialogs, FakeFileTransferService Files, InMemoryThemeService Theme, FakeSystemIntegration System, FakeGatewayProcessHost Host) Create(
        Func<GatewayProfile, string?, IAcpTransport> transportFactory,
        bool isMacOs = false,
        TimeProvider? time = null,
        IDialogService? dialogs = null,
        IUiDispatcher? dispatcher = null,
        IClientSettingsService? settings = null,
        IWorkspaceStateService? workspaceState = null,
        IClientVisibilitySource? visibility = null,
        IClientEventLog? diagnostics = null)
    {
        var vault = new InMemoryCredentialVault();
        var workspace = new MultiGatewayWorkspace(vault, transportFactory, isMacOsOverride: isMacOs);
        var fakeDialogs = new FakeDialogService();
        var files = new FakeFileTransferService();
        var theme = new InMemoryThemeService();
        var sys = new FakeSystemIntegration();
        var host = new FakeGatewayProcessHost();

        var ctx = new UiAppContext
        {
            Workspace = workspace,
            CredentialVault = vault,
            PlatformPaths = new FakePlatformPaths(!isMacOs),
            SystemIntegration = sys,
            VaultSync = new VaultSyncService(),
            Dialogs = dialogs ?? fakeDialogs,
            Files = files,
            Theme = theme,
            Notifications = new InlineNotificationService(time),
            Dispatcher = dispatcher ?? new SyncUiDispatcher(),
            LocalGatewayHost = isMacOs ? null : host,
            Time = time ?? TimeProvider.System,
            Visibility = visibility ?? AlwaysVisibleClientVisibility.Instance,
            Settings = settings ?? ClientSettingsService.InMemory(),
            WorkspaceState = workspaceState ?? WorkspaceStateService.InMemory(),
            Diagnostics = diagnostics ?? ClientEventLog.Null,
        };

        return (ctx, fakeDialogs, files, theme, sys, host);
    }
}

/// <summary>Keeps recorded client events in memory so tests can check what was written.</summary>
internal sealed class RecordingClientEventLog : IClientEventLog
{
    private readonly object _lock = new();
    private readonly List<RecordedClientEvent> _events = [];

    public IReadOnlyList<RecordedClientEvent> Events
    {
        get
        {
            lock (_lock)
            {
                return _events.ToArray();
            }
        }
    }

    public string? Directory => null;

    public void Record(ClientEventLevel level, string category, string name, params (string Key, object? Value)[] fields)
    {
        lock (_lock)
        {
            _events.Add(new RecordedClientEvent(level, category, name, null, fields));
        }
    }

    public void RecordException(string category, string name, Exception exception, params (string Key, object? Value)[] fields)
    {
        lock (_lock)
        {
            _events.Add(new RecordedClientEvent(ClientEventLevel.Error, category, name, exception, fields));
        }
    }

    public void WriteCrashReport(Exception exception, string source, bool terminating) =>
        RecordException("crash", "crash_report", exception, ("source", source), ("terminating", terminating));

    public void Clear()
    {
        lock (_lock)
        {
            _events.Clear();
        }
    }

    public IReadOnlyList<string> ReadLines() => [];

    public IReadOnlyList<(string Name, string Text)> ReadCrashReports() => [];
}

internal sealed record RecordedClientEvent(
    ClientEventLevel Level,
    string Category,
    string Name,
    Exception? Exception,
    (string Key, object? Value)[] Fields)
{
    public object? Field(string key) => Fields.FirstOrDefault(f => f.Key == key).Value;
}
