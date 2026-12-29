// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.UI.Localization;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.OS;
using AndroidContext = Android.Content.Context;
using SysEnvironment = System.Environment;
using SysOperationCanceledException = System.OperationCanceledException;
using SysProcess = System.Diagnostics.Process;
using SysProcessStartInfo = System.Diagnostics.ProcessStartInfo;

namespace Ais2Api.Client.Android.Platform;

/// <summary>The process's event log, shared by the activity and <see cref="GatewayForegroundService"/>.</summary>
internal static class AndroidClientDiagnostics
{
    /// <summary>Opened by <see cref="AndroidApp"/>; drops events until then.</summary>
    public static IClientEventLog Events { get; set; } = ClientEventLog.Null;
}

/// <summary>
/// In-process state bus synchronizing <see cref="GatewayForegroundService"/> lifecycle
/// transitions with <see cref="AndroidGatewayProcessHost"/>.
/// </summary>
internal static class AndroidGatewayStateBus
{
    private static GatewayHostState _current = new();
    private static readonly object LockObj = new();

    public static GatewayHostState Current
    {
        get
        {
            lock (LockObj)
            {
                return _current;
            }
        }
    }

    public static event Action<GatewayHostState>? StateChanged;

    public static void Publish(GatewayHostState next)
    {
        lock (LockObj)
        {
            _current = next;
        }

        StateChanged?.Invoke(next);
    }
}

/// <summary>
/// Android <c>FOREGROUND_SERVICE_SPECIAL_USE</c> service hosting the embedded
/// <c>libais2api_exec.so</c> local gateway process, holding a partial <see cref="PowerManager.WakeLock"/>,
/// rotating <c>service.log</c> at 8 MiB, watching <c>&lt;FilesDir&gt;/data/acp.sock</c> for live
/// notification status updates, and exposing quick actions ("切换下一账号" / "停止服务").
/// </summary>
[Service(
    Name = "io.github.mananekoha114.ais2api.GatewayForegroundService",
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeSpecialUse)]
public sealed class GatewayForegroundService : Service
{
    public const string ChannelId = "ais2api_gateway";
    public const int NotificationId = 18451;

    public const string ActionStart = "io.github.mananekoha114.ais2api.action.START_GATEWAY";
    public const string ActionStop = "io.github.mananekoha114.ais2api.action.STOP_GATEWAY";
    public const string ActionRestart = "io.github.mananekoha114.ais2api.action.RESTART_GATEWAY";
    public const string ActionRotateNext = "io.github.mananekoha114.ais2api.action.ROTATE_NEXT";
    public const string ActionUpdateWakeLockMode = "io.github.mananekoha114.ais2api.action.UPDATE_WAKELOCK_MODE";
    public const string ExtraWakeLockMode = "wake_lock_mode";

    private const int RequestCodeOpenApp = 18450;
    private const int RequestCodeRotateNext = 18451;
    private const int RequestCodeStop = 18452;
    private const long StatusRefreshMinIntervalMs = 500;

    private static readonly SemaphoreSlim LifecycleGate = new(1, 1);

    private readonly Lock _logWriterLock = new();
    private readonly Lock _notificationLock = new();
    private readonly Lock _statusRefreshLock = new();
    private readonly Lock _wakeLockLock = new();
    private readonly CancellationTokenSource _serviceCts = new();
    private AndroidPlatformPaths? _platformPaths;
    private PlatformPaths? _resolvedPaths;
    private PowerManager.WakeLock? _wakeLock;
    private WakeLockLeaseController? _wakeLockController;
    private SysProcess? _ownedProcess;
    private StreamWriter? _logWriter;
    private string? _activeDataDir;
    private readonly GatewayOutputTail _outputTail = new();
    private volatile SysProcess? _stopRequestedFor;
    private CancellationTokenSource? _watcherCts;
    private Task? _watcherTask;
    private int _latestStartId;
    private int _destroying;
    private bool _statusRefreshInFlight;
    private bool _statusRefreshPending;
    private long _lastStatusRefreshTick;
    private GatewayNotificationContent? _lastNotificationContent;
    private ClientLanguage? _lastNotificationLanguage;
    private string _localBaseUrl = "http://127.0.0.1:18451";
    private int _activeRequests;
    private int _queuedRequests;
    private bool _gatewayRunning;

    public override IBinder? OnBind(Intent? intent) => null;

    public static void NotifyWakeLockModeChanged(AndroidContext context, string mode)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!AndroidGatewayStateBus.Current.Running)
        {
            return;
        }

        try
        {
            var intent = new Intent(context, typeof(GatewayForegroundService));
            intent.SetAction(ActionUpdateWakeLockMode);
            intent.PutExtra(ExtraWakeLockMode, WakeLockLeasePolicy.NormalizeMode(mode));
            context.StartService(intent);
        }
        catch
        {
            // Service may have stopped between state read and intent delivery.
        }
    }

    public override void OnCreate()
    {
        base.OnCreate();
        _platformPaths = new AndroidPlatformPaths(this);
        _resolvedPaths = _platformPaths.Resolve();
        _wakeLockController = new WakeLockLeaseController(
            AcquireWakeLockLease,
            ReleaseWakeLock,
            onError: ex => AndroidClientDiagnostics.Events.RecordException("gateway", "wakelock_error", ex));
        EnsureNotificationChannel();
        Locale.Changed += OnLanguageChanged;
    }

    /// <summary>Renames the channel (same ID) and posts the notification again in the new language.</summary>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        lock (_notificationLock)
        {
            _lastNotificationContent = null;
            _lastNotificationLanguage = null;
        }

        EnsureNotificationChannel();
        if (_gatewayRunning)
        {
            UpdateNotificationSafe();
        }
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        Volatile.Write(ref _latestStartId, startId);
        string action = intent?.Action ?? ActionStart;

        // Satisfy Android's 5-second foreground service contract immediately before any async work.
        GatewayNotificationContent initialContent =
            GatewayNotificationFormatter.Format(_localBaseUrl, _gatewayRunning, _activeRequests, _queuedRequests);
        lock (_notificationLock)
        {
            _lastNotificationContent = initialContent;
            _lastNotificationLanguage = Locale.Current;
        }

        PromoteToForeground(BuildNotification(initialContent));

        switch (action)
        {
            case ActionStop:
                _ = Task.Run(() => StopGatewayAndSelfAsync(startId));
                return StartCommandResult.NotSticky;

            case ActionRotateNext:
                _ = Task.Run(() => RotateNextAccountAsync(_serviceCts.Token));
                return StartCommandResult.Sticky;

            case ActionRestart:
                _ = Task.Run(() => RestartGatewayAsync(_serviceCts.Token));
                return StartCommandResult.Sticky;

            case ActionUpdateWakeLockMode:
                string nextMode = intent?.GetStringExtra(ExtraWakeLockMode) ?? ReadConfiguredWakeLockMode();
                _wakeLockController?.SetMode(nextMode);
                return StartCommandResult.Sticky;

            case ActionStart:
            default:
                _ = Task.Run(() => StartOrEnsureGatewayAsync(_serviceCts.Token));
                return StartCommandResult.Sticky;
        }
    }

    public override void OnDestroy()
    {
        Volatile.Write(ref _destroying, 1);
        Locale.Changed -= OnLanguageChanged;

        try
        {
            _serviceCts.Cancel();
        }
        catch
        {
            // Best-effort cancellation on service destruction.
        }

        StopAcpWatcher();
        _wakeLockController?.Dispose();
        _wakeLockController = null;
        ReleaseWakeLock();

        // Never synchronously block the Android main thread waiting on LifecycleGate or a 5s graceful stop
        // (which triggers ANR). Capture the owned process and tear it down asynchronously with a tight bound.
        SysProcess? owned = Interlocked.Exchange(ref _ownedProcess, null);
        string? activeDataDir = _activeDataDir;
        _activeDataDir = null;
        _gatewayRunning = false;
        _activeRequests = 0;
        _queuedRequests = 0;
        lock (_notificationLock)
        {
            _lastNotificationContent = null;
            _lastNotificationLanguage = null;
        }

        _ = Task.Run(() => TeardownOnDestroyAsync(owned, activeDataDir));
        base.OnDestroy();
    }

    private async Task TeardownOnDestroyAsync(SysProcess? proc, string? activeDataDir)
    {
        try
        {
            AndroidGatewayStateBus.Publish(new GatewayHostState
            {
                Running = false,
                AttachedExternal = false,
                OwnedProcessId = null,
                IntentionalStop = true,
            });

            if (proc is not null)
            {
                _stopRequestedFor = proc;
                try
                {
                    if (!proc.HasExited)
                    {
                        using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                        if (!string.IsNullOrWhiteSpace(activeDataDir))
                        {
                            await TrySendAcpServiceStopAsync(activeDataDir, stopCts.Token).ConfigureAwait(false);
                        }

                        try
                        {
                            await proc.WaitForExitAsync(stopCts.Token).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Fall through to fast owned-process termination.
                        }

                        if (!proc.HasExited)
                        {
                            proc.Kill(entireProcessTree: true);
                        }
                    }
                }
                catch
                {
                    // Best-effort process cleanup on service destroy.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        finally
        {
            DisposeLogWriter();
            // Do not dispose _serviceCts while in-flight Start/Restart tasks may still link against its token;
            // Cancel() above already released all callbacks and no timer/WaitHandle is allocated on _serviceCts.
        }
    }

    /// <summary>
    /// Records how the owned gateway ended; see <c>DesktopGatewayProcessHost</c>. The pid keeps two
    /// exits with the same fields from reading as one repeated event.
    /// </summary>
    private void RecordExit(SysProcess proc, int pid, long startedAt)
    {
        int? exitCode = null;
        try
        {
            exitCode = proc.ExitCode;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
        }

        long uptimeMs = SysEnvironment.TickCount64 - startedAt;
        if (ReferenceEquals(_stopRequestedFor, proc))
        {
            AndroidClientDiagnostics.Events.Record(ClientEventLevel.Info, "gateway", "gateway_exited",
                ("pid", pid), ("exit_code", exitCode), ("intentional", true), ("uptime_ms", uptimeMs));
            return;
        }

        // Wait, bounded, for the redirected streams to end so the tail holds the last lines.
        try
        {
            Task.Run(proc.WaitForExit).Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is AggregateException or InvalidOperationException or ObjectDisposedException)
        {
        }

        AndroidClientDiagnostics.Events.Record(ClientEventLevel.Error, "gateway", "gateway_exited",
            ("pid", pid), ("exit_code", exitCode), ("intentional", false), ("uptime_ms", uptimeMs),
            ("output_tail", _outputTail.Snapshot(20)));
    }

    private async Task StartOrEnsureGatewayAsync(CancellationToken ct)
    {
        try
        {
            await LifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when ((ex is SysOperationCanceledException or ObjectDisposedException) &&
                                   (ct.IsCancellationRequested || Volatile.Read(ref _destroying) != 0))
        {
            return;
        }

        try
        {
            await StartGatewayLockedAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when ((ex is SysOperationCanceledException or ObjectDisposedException) &&
                                   (ct.IsCancellationRequested || Volatile.Read(ref _destroying) != 0))
        {
            // Service destroyed while starting.
        }
        catch (Exception ex)
        {
            AndroidClientDiagnostics.Events.RecordException("gateway", "gateway_start_failed", ex, ("source", "service_start"));
            _gatewayRunning = false;
            AndroidGatewayStateBus.Publish(new GatewayHostState { Running = false, AttachedExternal = false, OwnedProcessId = null });
            UpdateNotificationSafe();
        }
        finally
        {
            LifecycleGate.Release();
        }
    }

    private async Task RestartGatewayAsync(CancellationToken ct)
    {
        try
        {
            await LifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when ((ex is SysOperationCanceledException or ObjectDisposedException) &&
                                   (ct.IsCancellationRequested || Volatile.Read(ref _destroying) != 0))
        {
            return;
        }

        try
        {
            await StopGatewayLockedAsync(ct).ConfigureAwait(false);
            await Task.Delay(250, ct).ConfigureAwait(false);
            await StartGatewayLockedAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when ((ex is SysOperationCanceledException or ObjectDisposedException) &&
                                   (ct.IsCancellationRequested || Volatile.Read(ref _destroying) != 0))
        {
            // Service destroyed while restarting.
        }
        catch (Exception ex)
        {
            AndroidClientDiagnostics.Events.RecordException("gateway", "gateway_start_failed", ex, ("source", "service_restart"));
            _gatewayRunning = false;
            AndroidGatewayStateBus.Publish(new GatewayHostState { Running = false, AttachedExternal = false, OwnedProcessId = null });
            UpdateNotificationSafe();
        }
        finally
        {
            LifecycleGate.Release();
        }
    }

    private async Task StopGatewayAndSelfAsync(int stopStartId)
    {
        try
        {
            await StopGatewayInternalAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            // Only remove foreground notification and stop the service if no newer start command arrived.
            if (Volatile.Read(ref _latestStartId) == stopStartId)
            {
                _wakeLockController?.Stop();
                StopForeground(StopForegroundFlags.Remove);
                StopSelfResult(stopStartId);
            }
        }
    }

    private async Task StopGatewayInternalAsync(CancellationToken ct)
    {
        await LifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopGatewayLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            LifecycleGate.Release();
        }
    }

    private async Task StartGatewayLockedAsync(CancellationToken ct)
    {
        AndroidPlatformPaths platformPaths = _platformPaths ??= new AndroidPlatformPaths(this);
        PlatformPaths paths = _resolvedPaths ??= platformPaths.Resolve();

        _wakeLockController?.Start(ReadConfiguredWakeLockMode());

        // 1. If our owned process is still alive, refresh status and return.
        if (_ownedProcess is { HasExited: false })
        {
            _localBaseUrl = ReadLocalBaseUrl(paths.ConfigFile);
            _gatewayRunning = true;
            UpdateNotificationSafe();
            return;
        }

        // 2. Check if another local instance is already serving on effective <dataDir>/acp.sock.
        string effectiveDataDir = PathResolutionRules.ResolveEffectiveDataDir(paths.ConfigFile, paths.DataDir);
        StatusDto? externalStatus = await TryProbeLocalIpcStatusAsync(effectiveDataDir, ct).ConfigureAwait(false);
        if (externalStatus is { Running: true })
        {
            _activeDataDir = effectiveDataDir;
            _localBaseUrl = ReadLocalBaseUrl(paths.ConfigFile);
            _gatewayRunning = true;
            _activeRequests = externalStatus.Active == true ? 1 : 0;
            _queuedRequests = Math.Max(0, externalStatus.Queued ?? 0);
            AndroidGatewayStateBus.Publish(new GatewayHostState
            {
                Running = true,
                AttachedExternal = true,
                OwnedProcessId = null,
                Status = externalStatus,
            });
            UpdateNotificationSafe();
            StartAcpWatcher(effectiveDataDir);
            return;
        }

        // 3. Export trusted Android system CAs for non-Termux curl/BoringSSL TLS verification.
        string caBundlePath = AndroidCaBundleExporter.EnsureExported(platformPaths.CaBundleFile);
        string exe = platformPaths.FindServiceExecutable()
            ?? throw new FileNotFoundException("Cannot locate embedded libais2api_exec.so in NativeLibraryDir.");

        Directory.CreateDirectory(Path.GetDirectoryName(paths.ConfigFile)!);
        Directory.CreateDirectory(paths.DataDir);
        Directory.CreateDirectory(paths.ClientStateDir);

        // 4. First-run initialization (`ais2api init`) if config.json does not exist yet.
        if (!File.Exists(paths.ConfigFile))
        {
            await RunOneShotCliAsync(
                exe,
                paths.AppDir,
                caBundlePath,
                ["init", "--config", paths.ConfigFile, "--data-dir", paths.DataDir],
                ct).ConfigureAwait(false);
        }

        effectiveDataDir = PathResolutionRules.ResolveEffectiveDataDir(paths.ConfigFile, paths.DataDir);
        Directory.CreateDirectory(effectiveDataDir);
        _localBaseUrl = ReadLocalBaseUrl(paths.ConfigFile);

        // 5. Rotate service.log at 8 MiB and spawn `libais2api_exec.so serve` without overriding config.json data_dir.
        string serviceLogFile = Path.Combine(effectiveDataDir, "service.log");
        string serviceLogRotatedFile = Path.Combine(effectiveDataDir, "service.1.log");
        RotateServiceLogIfNeeded(serviceLogFile, serviceLogRotatedFile);

        var psi = CreateGatewayProcessStartInfo(
            exe,
            paths.AppDir,
            caBundlePath,
            ["serve", "--config", paths.ConfigFile]);

        SysProcess proc = SysProcess.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start local gateway '{exe}'.");
        int pid = proc.Id;

        ReplaceLogWriter(serviceLogFile);

        _outputTail.Clear();
        long startedAt = SysEnvironment.TickCount64;
        proc.OutputDataReceived += (_, e) =>
        {
            WriteLogLineSafe(e.Data);
            _outputTail.Add(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            WriteLogLineSafe(e.Data);
            _outputTail.Add(e.Data);
        };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        proc.EnableRaisingEvents = true;
        proc.Exited += (_, _) =>
        {
            if (ReferenceEquals(_ownedProcess, proc))
            {
                _gatewayRunning = false;
                _activeRequests = 0;
                _queuedRequests = 0;
                AndroidGatewayStateBus.Publish(new GatewayHostState
                {
                    Running = false,
                    AttachedExternal = false,
                    OwnedProcessId = null,
                });
                UpdateNotificationSafe();
            }

            RecordExit(proc, pid, startedAt);
        };

        _ownedProcess = proc;
        _activeDataDir = effectiveDataDir;

        // 6. Wait for local Unix socket ACP readiness; terminate and clean up on failure to prevent orphan processes.
        StatusDto? readyStatus;
        try
        {
            readyStatus = await WaitForLocalIpcReadyAsync(proc, effectiveDataDir, TimeSpan.FromSeconds(12), ct)
                .ConfigureAwait(false);
        }
        catch
        {
            await CleanupFailedSpawnLockedAsync(proc).ConfigureAwait(false);
            throw;
        }

        _gatewayRunning = true;
        _activeRequests = readyStatus?.Active == true ? 1 : 0;
        _queuedRequests = Math.Max(0, readyStatus?.Queued ?? 0);

        AndroidGatewayStateBus.Publish(new GatewayHostState
        {
            Running = true,
            AttachedExternal = false,
            OwnedProcessId = proc.Id,
            Status = readyStatus,
        });
        UpdateNotificationSafe();
        StartAcpWatcher(effectiveDataDir);
    }

    private async Task CleanupFailedSpawnLockedAsync(SysProcess proc)
    {
        _stopRequestedFor = proc;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                using var killWait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    await proc.WaitForExitAsync(killWait.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort wait after kill.
                }
            }
        }
        catch
        {
            // Ignore kill races if process already exited.
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _ownedProcess, null, proc), proc))
            {
                _activeDataDir = null;
            }

            proc.Dispose();
            DisposeLogWriter();
            _gatewayRunning = false;
            _activeRequests = 0;
            _queuedRequests = 0;
        }
    }

    private async Task StopGatewayLockedAsync(CancellationToken ct)
    {
        // Signal intentional teardown before sending ACP service.stop so ClientNotificationCenter
        // suppresses false ServiceDown alerts when stopped/restarted from the notification shade.
        AndroidGatewayStateBus.Publish(new GatewayHostState
        {
            Running = _gatewayRunning,
            AttachedExternal = false,
            OwnedProcessId = _ownedProcess is { HasExited: false } activeProc ? activeProc.Id : null,
            IntentionalStop = true,
        });

        StopAcpWatcher();

        SysProcess? proc = Interlocked.Exchange(ref _ownedProcess, null);
        PlatformPaths? paths = _resolvedPaths;
        string? stopDataDir = _activeDataDir ?? (paths is not null
            ? PathResolutionRules.ResolveEffectiveDataDir(paths.ConfigFile, paths.DataDir)
            : null);
        _activeDataDir = null;
        _stopRequestedFor = proc;

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    if (!string.IsNullOrWhiteSpace(stopDataDir))
                    {
                        await TrySendAcpServiceStopAsync(stopDataDir, ct).ConfigureAwait(false);
                    }

                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    waitCts.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                    }
                    catch (SysOperationCanceledException)
                    {
                        // Fall through to owned-process-only kill.
                    }

                    if (!proc.HasExited)
                    {
                        // Only terminates the child process spawned and owned by this service.
                        proc.Kill(entireProcessTree: true);
                        await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                proc.Dispose();
                DisposeLogWriter();
            }
        }

        _gatewayRunning = false;
        _activeRequests = 0;
        _queuedRequests = 0;
        lock (_notificationLock)
        {
            _lastNotificationContent = null;
            _lastNotificationLanguage = null;
        }
        AndroidGatewayStateBus.Publish(new GatewayHostState
        {
            Running = false,
            AttachedExternal = false,
            OwnedProcessId = null,
            IntentionalStop = true,
        });
        UpdateNotificationSafe();
    }

    private async Task RotateNextAccountAsync(CancellationToken ct)
    {
        PlatformPaths? paths = _resolvedPaths ?? _platformPaths?.Resolve();
        if (paths is null)
        {
            return;
        }

        string effectiveDataDir = _activeDataDir ?? PathResolutionRules.ResolveEffectiveDataDir(paths.ConfigFile, paths.DataDir);
        try
        {
            await using var client = CreateLocalAcpClient(effectiveDataDir);
            await client.ConnectAsync(ct).ConfigureAwait(false);
            await client.RotateNextAsync(ct).ConfigureAwait(false);
            StatusDto status = await client.GetStatusAsync(ct).ConfigureAwait(false);
            ApplyStatusToNotification(status);
        }
        catch
        {
            // Ignore transient rotation errors when gateway is not running.
        }
    }

    private void StartAcpWatcher(string dataDir)
    {
        StopAcpWatcher();

        var cts = new CancellationTokenSource();
        _watcherCts = cts;
        _watcherTask = Task.Run(() => RunAcpWatcherLoopAsync(dataDir, cts.Token), cts.Token);
    }

    private void StopAcpWatcher()
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref _watcherCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        _watcherTask = null;
    }

    private async Task RunAcpWatcherLoopAsync(string dataDir, CancellationToken ct)
    {
        var reconnectBackoff = new WatcherReconnectBackoff();

        while (!ct.IsCancellationRequested && _gatewayRunning)
        {
            TimeSpan? reconnectDelay = null;
            try
            {
                await using var client = new AcpSessionClient(new AcpSessionOptions
                {
                    TransportFactory = () => new UnixSocketAcpTransport(dataDir, TimeSpan.FromSeconds(2)),
                    HandshakeTimeout = TimeSpan.FromSeconds(3),
                    RpcTimeout = TimeSpan.FromSeconds(3),
                    AutoReconnect = false,
                    KeepAliveIdleInterval = TimeSpan.FromSeconds(25),
                });

                using var disconnected = new SemaphoreSlim(0, 1);
                client.StateChanged += state =>
                {
                    if (state is AcpConnectionState.Disconnected or AcpConnectionState.Closed)
                    {
                        try { disconnected.Release(); } catch { }
                    }
                };

                await client.ConnectAsync(ct).ConfigureAwait(false);
                long connectedAtMs = SysEnvironment.TickCount64;

                using IDisposable sub = client.OnEvent("*", envelope =>
                {
                    if (ShouldTriggerStatusRefresh(envelope))
                    {
                        ScheduleCoalescedStatusRefresh(client, ct);
                    }
                });

                await client.SubscribeEventsAsync([AcpTopics.ServiceState, AcpTopics.RequestLive], ct)
                    .ConfigureAwait(false);

                await RefreshStatusFromWatcherAsync(client, ct).ConfigureAwait(false);
                await disconnected.WaitAsync(ct).ConfigureAwait(false);

                if (!ct.IsCancellationRequested && _gatewayRunning)
                {
                    TimeSpan sessionDuration = TimeSpan.FromMilliseconds(
                        Math.Max(0L, SysEnvironment.TickCount64 - connectedAtMs));
                    reconnectDelay = reconnectBackoff.NextDelayAfterDisconnect(sessionDuration);
                }
            }
            catch (SysOperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                if (!ct.IsCancellationRequested && _gatewayRunning)
                {
                    reconnectDelay = reconnectBackoff.NextDelayAfterFailure();
                }
            }

            if (reconnectDelay is { } delay && !ct.IsCancellationRequested && _gatewayRunning)
            {
                try
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                catch (SysOperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    internal static bool ShouldTriggerStatusRefresh(AcpEventPushEnvelope envelope)
    {
        if (string.Equals(envelope.Topic, AcpTopics.ServiceState, StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.Equals(envelope.Topic, AcpTopics.RequestLive, StringComparison.Ordinal))
        {
            return false;
        }

        if (envelope.Data is not { ValueKind: JsonValueKind.Object } data ||
            !data.TryGetProperty("phase", out JsonElement phaseProp) ||
            phaseProp.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? phase = phaseProp.GetString();
        return string.Equals(phase, "queued", StringComparison.OrdinalIgnoreCase)
            || string.Equals(phase, "started", StringComparison.OrdinalIgnoreCase)
            || string.Equals(phase, "attempt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(phase, "finished", StringComparison.OrdinalIgnoreCase)
            || string.Equals(phase, "failed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(phase, "cancelled", StringComparison.OrdinalIgnoreCase);
    }

    private void ScheduleCoalescedStatusRefresh(AcpSessionClient client, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || Volatile.Read(ref _destroying) != 0)
        {
            return;
        }

        lock (_statusRefreshLock)
        {
            if (_statusRefreshInFlight)
            {
                _statusRefreshPending = true;
                return;
            }

            _statusRefreshInFlight = true;
            _statusRefreshPending = false;
        }

        _ = Task.Run(() => RunCoalescedStatusRefreshLoopAsync(client, ct));
    }

    private async Task RunCoalescedStatusRefreshLoopAsync(AcpSessionClient client, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref _destroying) == 0)
            {
                long elapsedMs = SysEnvironment.TickCount64 - Volatile.Read(ref _lastStatusRefreshTick);
                long remainingMs = StatusRefreshMinIntervalMs - elapsedMs;
                if (remainingMs > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(remainingMs), ct).ConfigureAwait(false);
                }

                await RefreshStatusFromWatcherAsync(client, ct).ConfigureAwait(false);

                lock (_statusRefreshLock)
                {
                    if (!_statusRefreshPending || ct.IsCancellationRequested || Volatile.Read(ref _destroying) != 0)
                    {
                        _statusRefreshInFlight = false;
                        _statusRefreshPending = false;
                        return;
                    }

                    _statusRefreshPending = false;
                }
            }
        }
        catch (SysOperationCanceledException)
        {
            // Normal shutdown or watcher disconnect.
        }
        finally
        {
            lock (_statusRefreshLock)
            {
                _statusRefreshInFlight = false;
                _statusRefreshPending = false;
            }
        }
    }

    private async Task RefreshStatusFromWatcherAsync(AcpSessionClient client, CancellationToken ct)
    {
        try
        {
            Volatile.Write(ref _lastStatusRefreshTick, SysEnvironment.TickCount64);
            StatusDto status = await client.GetStatusAsync(ct).ConfigureAwait(false);
            ApplyStatusToNotification(status);
        }
        catch
        {
            // Ignore transient poll errors while session reconnects.
        }
    }

    private void ApplyStatusToNotification(StatusDto status)
    {
        _gatewayRunning = status.Running ?? _gatewayRunning;
        _activeRequests = status.Active == true ? 1 : 0;
        _queuedRequests = Math.Max(0, status.Queued ?? 0);

        GatewayHostState current = AndroidGatewayStateBus.Current;
        AndroidGatewayStateBus.Publish(current with
        {
            Running = _gatewayRunning,
            Status = status,
        });
        UpdateNotificationSafe();
    }

    private void PromoteToForeground(Notification notification)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            StartForeground(NotificationId, notification, ForegroundService.TypeSpecialUse);
        }
        else
        {
            StartForeground(NotificationId, notification);
        }
    }

    private void UpdateNotificationSafe()
    {
        try
        {
            if (GetSystemService(AndroidContext.NotificationService) is NotificationManager nm)
            {
                ClientLanguage language = Locale.Current;
                GatewayNotificationContent content = GatewayNotificationFormatter.Format(
                    _localBaseUrl,
                    _gatewayRunning,
                    _activeRequests,
                    _queuedRequests);
                lock (_notificationLock)
                {
                    if (_lastNotificationContent == content && _lastNotificationLanguage == language)
                    {
                        return;
                    }

                    _lastNotificationContent = content;
                    _lastNotificationLanguage = language;
                }

                nm.Notify(NotificationId, BuildNotification(content));
            }
        }
        catch
        {
            // Ignore notification update errors during shutdown.
        }
    }

    private Notification BuildNotification(GatewayNotificationContent content)
    {
        PendingIntentFlags piFlags = PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent;

        var openIntent = new Intent(this, typeof(MainActivity));
        openIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        PendingIntent? openPi = PendingIntent.GetActivity(this, RequestCodeOpenApp, openIntent, piFlags);

        var rotateIntent = new Intent(this, typeof(GatewayForegroundService));
        rotateIntent.SetAction(ActionRotateNext);
        PendingIntent? rotatePi = PendingIntent.GetService(this, RequestCodeRotateNext, rotateIntent, piFlags);

        var stopIntent = new Intent(this, typeof(GatewayForegroundService));
        stopIntent.SetAction(ActionStop);
        PendingIntent? stopPi = PendingIntent.GetService(this, RequestCodeStop, stopIntent, piFlags);

        Icon? actionIcon = Icon.CreateWithResource(this, Resource.Drawable.ic_stat_gateway);

        using var builder = new Notification.Builder(this, ChannelId)
            .SetSmallIcon(Resource.Drawable.ic_stat_gateway)
            .SetContentTitle(content.Title)
            .SetContentText(content.Body)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetCategory(Notification.CategoryService);

        if (openPi is not null)
        {
            builder.SetContentIntent(openPi);
        }

        if (rotatePi is not null)
        {
            using var rotateAction = new Notification.Action.Builder(actionIcon, Tr.NextAccount, rotatePi).Build();
            builder.AddAction(rotateAction);
        }

        if (stopPi is not null)
        {
            using var stopAction = new Notification.Action.Builder(actionIcon, Tr.StopService, stopPi).Build();
            builder.AddAction(stopAction);
        }

        return builder.Build();
    }

    private void EnsureNotificationChannel()
    {
        if (GetSystemService(AndroidContext.NotificationService) is not NotificationManager nm)
        {
            return;
        }

        var channel = new NotificationChannel(ChannelId, Tr.GatewayChannelName, NotificationImportance.Low)
        {
            Description = Tr.GatewayChannelDescription,
        };
        channel.SetShowBadge(false);
        nm.CreateNotificationChannel(channel);
    }

    private string ReadConfiguredWakeLockMode()
    {
        try
        {
            PlatformPaths paths = _resolvedPaths ?? (_platformPaths ??= new AndroidPlatformPaths(this)).Resolve();
            var store = new ClientSettingsStore(paths.ClientStateDir);
            return WakeLockLeasePolicy.NormalizeMode(store.Load().AndroidWakeLockMode);
        }
        catch
        {
            return ClientSettingValues.WakeLockAutoRenew;
        }
    }

    private void AcquireWakeLockLease(TimeSpan duration)
    {
        long timeoutMs = Math.Max(1000L, (long)Math.Ceiling(duration.TotalMilliseconds));
        lock (_wakeLockLock)
        {
            if (_wakeLock is null)
            {
                if (GetSystemService(AndroidContext.PowerService) is not PowerManager pm)
                {
                    return;
                }

                _wakeLock = pm.NewWakeLock(WakeLockFlags.Partial, "ais2api:gateway");
                _wakeLock?.SetReferenceCounted(false);
            }

            _wakeLock?.Acquire(timeoutMs);
        }
    }

    private void ReleaseWakeLock()
    {
        lock (_wakeLockLock)
        {
            try
            {
                if (_wakeLock is { IsHeld: true })
                {
                    _wakeLock.Release();
                }
            }
            catch
            {
                // Ignore release races.
            }
            finally
            {
                _wakeLock?.Dispose();
                _wakeLock = null;
            }
        }
    }

    private void ReplaceLogWriter(string serviceLogFile)
    {
        lock (_logWriterLock)
        {
            _logWriter?.Dispose();
            var logStream = new FileStream(serviceLogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _logWriter = new StreamWriter(logStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
        }
    }

    private void DisposeLogWriter()
    {
        lock (_logWriterLock)
        {
            _logWriter?.Dispose();
            _logWriter = null;
        }
    }

    private void WriteLogLineSafe(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_logWriterLock)
        {
            try { _logWriter?.WriteLine(line); } catch { }
        }
    }

    internal static SysProcessStartInfo CreateGatewayProcessStartInfo(
        string exe,
        string workingDirectory,
        string caBundlePath,
        IReadOnlyList<string> args)
    {
        var psi = new SysProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        psi.Environment["AIS2API_CA_BUNDLE"] = caBundlePath;
        psi.Environment["SSL_CERT_FILE"] = caBundlePath;

        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }

    internal static void RotateServiceLogIfNeeded(string logFile, string rotatedFile)
    {
        if (!File.Exists(logFile))
        {
            return;
        }

        var info = new FileInfo(logFile);
        if (info.LinkTarget is not null)
        {
            throw new InvalidOperationException("Service log file cannot be a symbolic link.");
        }

        if ((ulong)info.Length < PlatformPaths.ServiceLogRotateBytes)
        {
            return;
        }

        if (File.Exists(rotatedFile) && new FileInfo(rotatedFile).LinkTarget is not null)
        {
            throw new InvalidOperationException("Rotated service log file cannot be a symbolic link.");
        }

        File.Move(logFile, rotatedFile, overwrite: true);
    }

    internal static string ReadLocalBaseUrl(string configFile)
    {
        string bind = "127.0.0.1";
        ushort port = 18451;
        try
        {
            if (File.Exists(configFile))
            {
                GatewayConfigDto? cfg = JsonSerializer.Deserialize(
                    File.ReadAllBytes(configFile),
                    AcpJsonContext.Default.GatewayConfigDto);
                if (cfg is not null)
                {
                    if (!string.IsNullOrWhiteSpace(cfg.Bind)) bind = cfg.Bind;
                    if (cfg.Port is > 0 and <= 65535) port = (ushort)cfg.Port.Value;
                }
            }
        }
        catch
        {
            // Keep loopback fallback.
        }

        return PathResolutionRules.BuildLocalBaseUrl(bind, port);
    }

    internal static AcpSessionClient CreateLocalAcpClient(string dataDir) =>
        new(new AcpSessionOptions
        {
            TransportFactory = () => new UnixSocketAcpTransport(dataDir, TimeSpan.FromSeconds(2)),
            HandshakeTimeout = TimeSpan.FromSeconds(2),
            RpcTimeout = TimeSpan.FromSeconds(3),
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

    internal static async Task<StatusDto?> TryProbeLocalIpcStatusAsync(string dataDir, CancellationToken ct)
    {
        try
        {
            await using var client = CreateLocalAcpClient(dataDir);
            await client.ConnectAsync(ct).ConfigureAwait(false);
            return await client.GetStatusAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    internal static async Task TrySendAcpServiceStopAsync(string dataDir, CancellationToken ct)
    {
        try
        {
            await using var client = CreateLocalAcpClient(dataDir);
            await client.ConnectAsync(ct).ConfigureAwait(false);
            await client.StopServiceAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort graceful ACP stop.
        }
    }

    private static async Task<StatusDto?> WaitForLocalIpcReadyAsync(
        SysProcess proc,
        string dataDir,
        TimeSpan timeout,
        CancellationToken ct)
    {
        long deadline = SysEnvironment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (SysEnvironment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (proc.HasExited)
            {
                throw new InvalidOperationException($"Local gateway exited prematurely with code {proc.ExitCode}.");
            }

            StatusDto? status = await TryProbeLocalIpcStatusAsync(dataDir, ct).ConfigureAwait(false);
            if (status is { Running: true })
            {
                return status;
            }

            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        throw new TimeoutException($"Timed out waiting {timeout.TotalSeconds:0}s for Android gateway ACP readiness.");
    }

    private static async Task RunOneShotCliAsync(
        string exe,
        string workingDirectory,
        string caBundlePath,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        SysProcessStartInfo psi = CreateGatewayProcessStartInfo(exe, workingDirectory, caBundlePath, args);
        using SysProcess proc = SysProcess.Start(psi)
            ?? throw new InvalidOperationException($"Cannot launch '{exe}'.");

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(stdoutTask, stderrTask, proc.WaitForExitAsync(ct)).ConfigureAwait(false);

        if (proc.ExitCode != 0)
        {
            string err = (await stderrTask.ConfigureAwait(false)).Trim();
            throw new InvalidOperationException(
                string.IsNullOrEmpty(err) ? $"ais2api exited with code {proc.ExitCode}." : err);
        }
    }
}
