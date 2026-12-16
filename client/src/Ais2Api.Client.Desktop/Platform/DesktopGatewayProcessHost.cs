// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Diagnostics;

namespace Ais2Api.Client.Desktop.Platform;

/// <summary>
/// Desktop local gateway process supervisor for Windows and Linux (disabled on macOS).
/// Handles <c>init</c>, <c>doctor</c>, streaming <c>setup</c>, 8 MiB <c>service.log</c> rotation,
/// attaching to an existing local gateway over ACP IPC, and stopping ONLY child processes owned
/// by this host instance (strictly by owned <see cref="Process"/>/PID, never by process name).
/// </summary>
public sealed class DesktopGatewayProcessHost : IGatewayProcessHost
{
    private readonly IPlatformPaths _platformPaths;
    private readonly PlatformPaths _basePaths;
    private readonly string? _executableOverride;
    private readonly Func<LocalGatewayHostOverrides>? _overridesProvider;
    private readonly TimeSpan _startupTimeout;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _logWriterLock = new();
    private readonly IClientEventLog _events;
    private readonly GatewayOutputTail _outputTail = new();

    private Process? _ownedProcess;
    private volatile Process? _stopRequestedFor;
    private StreamWriter? _stderrWriter;
    private string? _activeDataDir;
    private GatewayHostState _state = new();
    private int _disposed;

    public DesktopGatewayProcessHost(
        IPlatformPaths platformPaths,
        string? executableOverride = null,
        TimeSpan? startupTimeout = null,
        IClientEventLog? events = null,
        Func<LocalGatewayHostOverrides>? overridesProvider = null)
    {
        _platformPaths = platformPaths ?? throw new ArgumentNullException(nameof(platformPaths));
        _executableOverride = executableOverride;
        _overridesProvider = overridesProvider;
        _startupTimeout = startupTimeout ?? TimeSpan.FromSeconds(10);
        _events = events ?? ClientEventLog.Null;
        _basePaths = _platformPaths.Resolve();
    }

    public bool IsSupported => _platformPaths.SupportsLocalGatewayHost && !OperatingSystem.IsMacOS();

    public PlatformPaths Paths
    {
        get
        {
            LocalGatewayHostOverrides? overrides = _overridesProvider?.Invoke();
            string? configOverride = overrides?.ConfigFile?.Trim();
            if (string.IsNullOrEmpty(configOverride))
            {
                return _basePaths;
            }

            string resolvedConfig = Path.GetFullPath(configOverride);
            string resolvedDataDir = PathResolutionRules.ResolveEffectiveDataDir(resolvedConfig, _basePaths.DataDir);
            return _basePaths with
            {
                ConfigFile = resolvedConfig,
                DataDir = resolvedDataDir,
            };
        }
    }

    public GatewayHostState CurrentState => _state;

    public event Action<GatewayHostState>? StateChanged;

    public Task<JsonElement> InitAsync(CancellationToken cancellationToken = default) =>
        RunCliJsonAsync(["init", "--config", Paths.ConfigFile, "--data-dir", Paths.DataDir], null, cancellationToken);

    public Task<JsonElement> DoctorAsync(CancellationToken cancellationToken = default) =>
        RunCliJsonAsync(BuildConfigCliArguments("doctor", Paths.ConfigFile, Paths.DataDir), null, cancellationToken);

    public Task<JsonElement> DiagnosticsReportAsync(CancellationToken cancellationToken = default) =>
        RunCliJsonAsync(BuildConfigCliArguments("diagnostics", Paths.ConfigFile, Paths.DataDir), null, cancellationToken);

    public static IReadOnlyList<string> BuildConfigCliArguments(string command, string configFile, string? fallbackDataDir = null)
    {
        var args = new List<string> { command, "--config", configFile };
        if (!string.IsNullOrWhiteSpace(fallbackDataDir) && !File.Exists(configFile))
        {
            args.Add("--data-dir");
            args.Add(fallbackDataDir);
        }

        return args;
    }

    public static IReadOnlyList<string> BuildSetupArguments(string configFile, string? dataDir, string? backend = null)
    {
        var args = new List<string> { "setup", "--yes", "--config", configFile };
        if (!string.IsNullOrWhiteSpace(dataDir) && !File.Exists(configFile))
        {
            args.Add("--data-dir");
            args.Add(dataDir);
        }

        if (!string.IsNullOrWhiteSpace(backend))
        {
            args.Add("--backend");
            args.Add(backend.Trim());
        }

        return args;
    }

    public async Task<JsonElement> RunSetupAsync(
        string? backend = null,
        Action<string>? onProgressLine = null,
        CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool restartAfter = _ownedProcess is { HasExited: false };
            if (restartAfter)
            {
                await StopOwnedLockedAsync(cancellationToken).ConfigureAwait(false);
            }

            try
            {
                IReadOnlyList<string> args = BuildSetupArguments(Paths.ConfigFile, Paths.DataDir, backend);
                return await RunCliJsonAsync(args, onProgressLine, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (restartAfter && Volatile.Read(ref _disposed) == 0 && !cancellationToken.IsCancellationRequested)
                {
                    await StartOrAttachLockedAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GatewayBootstrapResult> StartOrAttachAsync(CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await StartOrAttachLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GatewayBootstrapResult?> TryAttachAsync(CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string effectiveDataDir = EffectiveDataDir();
            if (_ownedProcess is { HasExited: false })
            {
                return BuildBootstrapResult(_activeDataDir ?? effectiveDataDir, initializedNow: false, attachedExternal: false);
            }

            StatusDto? externalStatus = await TryProbeLocalIpcStatusAsync(effectiveDataDir, cancellationToken).ConfigureAwait(false);
            if (externalStatus is not { Running: true })
            {
                return null;
            }

            _activeDataDir = effectiveDataDir;
            UpdateState(new GatewayHostState
            {
                Running = true,
                AttachedExternal = true,
                OwnedProcessId = null,
                Status = externalStatus,
            });
            return BuildBootstrapResult(effectiveDataDir, initializedNow: false, attachedExternal: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<GatewayBootstrapResult> StartOrAttachLockedAsync(CancellationToken cancellationToken)
    {
        string effectiveDataDir = EffectiveDataDir();

        // 1. If our owned child is already alive, return immediately.
        if (_ownedProcess is { HasExited: false })
        {
            return BuildBootstrapResult(_activeDataDir ?? effectiveDataDir, initializedNow: false, attachedExternal: false);
        }

        // 2. Probe whether an external local gateway is already listening on ACP IPC.
        StatusDto? externalStatus = await TryProbeLocalIpcStatusAsync(effectiveDataDir, cancellationToken).ConfigureAwait(false);
        if (externalStatus is { Running: true })
        {
            _activeDataDir = effectiveDataDir;
            UpdateState(new GatewayHostState
            {
                Running = true,
                AttachedExternal = true,
                OwnedProcessId = null,
                Status = externalStatus,
            });
            return BuildBootstrapResult(effectiveDataDir, initializedNow: false, attachedExternal: true);
        }

        string stage = "init";
        try
        {
            return await SpawnOwnedLockedAsync(s => stage = s, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _events.RecordException("gateway", "gateway_start_failed", ex, ("stage", stage));
            throw;
        }
    }

    /// <summary>Runs <c>init</c> when needed, spawns <c>serve</c> and waits for it; the caller holds the gate.</summary>
    private async Task<GatewayBootstrapResult> SpawnOwnedLockedAsync(Action<string> reportStage, CancellationToken cancellationToken)
    {
        // 3. Ensure config.json exists via `ais2api init`.
        bool initializedNow = false;
        if (!File.Exists(Paths.ConfigFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Paths.ConfigFile)!);
            Directory.CreateDirectory(Paths.DataDir);
            await RunCliJsonAsync(["init", "--config", Paths.ConfigFile, "--data-dir", Paths.DataDir], null, cancellationToken)
                .ConfigureAwait(false);
            initializedNow = true;
        }

        reportStage("spawn");

        string effectiveDataDir = EffectiveDataDir();
        string serviceLogFile = Path.Combine(effectiveDataDir, "service.log");
        string serviceLogRotatedFile = Path.Combine(effectiveDataDir, "service.1.log");

        // 4. Rotate service.log if >= 8 MiB and spawn `ais2api serve` without overriding config.json data_dir.
        Directory.CreateDirectory(effectiveDataDir);
        RotateServiceLogIfNeeded(serviceLogFile, serviceLogRotatedFile);

        string exe = ResolveExecutableOrThrow();
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Paths.AppDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("serve");
        psi.ArgumentList.Add("--config");
        psi.ArgumentList.Add(Paths.ConfigFile);
        ApplyExtraEnvironment(psi);

        var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start local gateway executable '{exe}'.");
        int pid = proc.Id;

        ReplaceStderrWriter(serviceLogFile);

        _outputTail.Clear();
        long startedAt = Environment.TickCount64;
        proc.OutputDataReceived += (_, e) => OnChildOutput(e.Data);
        proc.ErrorDataReceived += (_, e) => OnChildOutput(e.Data);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        proc.EnableRaisingEvents = true;
        proc.Exited += (_, _) =>
        {
            if (ReferenceEquals(_ownedProcess, proc))
            {
                UpdateState(new GatewayHostState { Running = false, AttachedExternal = false, OwnedProcessId = null });
            }

            RecordExit(proc, pid, startedAt);
        };

        _ownedProcess = proc;
        _activeDataDir = effectiveDataDir;

        // 5. Wait for ACP IPC handshake readiness; terminate and clean up on failure so no orphan remains.
        reportStage("ready");
        StatusDto? readyStatus;
        try
        {
            readyStatus = await WaitForLocalIpcReadyAsync(proc, effectiveDataDir, _startupTimeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            await CleanupFailedSpawnLockedAsync(proc).ConfigureAwait(false);
            throw;
        }

        UpdateState(new GatewayHostState
        {
            Running = true,
            AttachedExternal = false,
            OwnedProcessId = proc.Id,
            Status = readyStatus,
        });

        // The pid tells two starts apart; without it a quick restart that took the same
        // milliseconds would read as a repeat and be counted instead of written.
        _events.Record(ClientEventLevel.Info, "gateway", "gateway_started",
            ("pid", pid),
            ("initialized_now", initializedNow),
            ("startup_ms", Environment.TickCount64 - startedAt));
        return BuildBootstrapResult(effectiveDataDir, initializedNow, attachedExternal: false);
    }

    /// <summary>
    /// Stops ONLY a child process spawned by this host instance (never touches external instances).
    /// </summary>
    public async Task StopOwnedAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopOwnedLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Gracefully requests shutdown of an attached external gateway over ACP <c>service.stop</c>
    /// (never kills an external process by PID).
    /// </summary>
    public async Task StopExternalAsync(CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await TrySendAcpServiceStopAsync(_activeDataDir ?? EffectiveDataDir(), cancellationToken).ConfigureAwait(false);
            _activeDataDir = null;
            UpdateState(new GatewayHostState { Running = false, AttachedExternal = false, OwnedProcessId = null });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        EnsureSupported();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_state.AttachedExternal)
            {
                await TrySendAcpServiceStopAsync(_activeDataDir ?? EffectiveDataDir(), cancellationToken).ConfigureAwait(false);
                _activeDataDir = null;
                UpdateState(new GatewayHostState { Running = false, AttachedExternal = false, OwnedProcessId = null });
            }
            else
            {
                await StopOwnedLockedAsync(cancellationToken).ConfigureAwait(false);
            }

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            await StartOrAttachLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Rotates <paramref name="logFile"/> to <paramref name="rotatedFile"/> when its size reaches
    /// <see cref="PlatformPaths.ServiceLogRotateBytes"/> (8 MiB), rejecting symlinks.
    /// </summary>
    public static void RotateServiceLogIfNeeded(string logFile, string rotatedFile)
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

    private async Task StopOwnedLockedAsync(CancellationToken ct)
    {
        Process? proc = _ownedProcess;
        if (proc is null)
        {
            return;
        }

        string stopDataDir = _activeDataDir ?? EffectiveDataDir();
        _stopRequestedFor = proc;
        try
        {
            if (!proc.HasExited)
            {
                await TrySendAcpServiceStopAsync(stopDataDir, ct).ConfigureAwait(false);
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Fall through to exact-PID termination of our own spawned process only.
                }

                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _ownedProcess = null;
            _activeDataDir = null;
            proc.Dispose();
            DisposeStderrWriter();
            UpdateState(new GatewayHostState { Running = false, AttachedExternal = false, OwnedProcessId = null });
        }
    }

    private async Task CleanupFailedSpawnLockedAsync(Process proc)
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
            if (ReferenceEquals(_ownedProcess, proc))
            {
                _ownedProcess = null;
                _activeDataDir = null;
            }

            proc.Dispose();
            DisposeStderrWriter();
            UpdateState(new GatewayHostState { Running = false, AttachedExternal = false, OwnedProcessId = null });
        }
    }

    private async Task<JsonElement> RunCliJsonAsync(
        IReadOnlyList<string> args,
        Action<string>? onLine,
        CancellationToken ct)
    {
        EnsureSupported();
        string exe = ResolveExecutableOrThrow();

        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Paths.AppDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        ApplyExtraEnvironment(psi);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Cannot launch '{exe}'.");

        var stdoutLines = new List<string>();
        var stderrBuilder = new StringBuilder();

        using CancellationTokenRegistration cancelReg = ct.Register(() =>
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore race when process already exited.
            }
        });

        Task readOut = Task.Run(async () =>
        {
            while (await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is string line)
            {
                stdoutLines.Add(line);
                onLine?.Invoke(line);
            }
        }, ct);

        Task readErr = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync(ct).ConfigureAwait(false) is string line)
            {
                stderrBuilder.AppendLine(line);
                onLine?.Invoke(line);
            }
        }, ct);

        await Task.WhenAll(readOut, readErr, proc.WaitForExitAsync(ct)).ConfigureAwait(false);

        for (int i = stdoutLines.Count - 1; i >= 0; i--)
        {
            string line = stdoutLines[i].Trim();
            if (line.StartsWith('{') && line.EndsWith('}'))
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    if (proc.ExitCode != 0 && doc.RootElement.TryGetProperty("error", out JsonElement errEl))
                    {
                        string msg = errEl.TryGetProperty("message", out JsonElement m) ? m.GetString() ?? "CLI failed" : "CLI failed";
                        throw new InvalidOperationException(msg);
                    }

                    return doc.RootElement.Clone();
                }
                catch (JsonException)
                {
                    // Keep scanning upward for final JSON line.
                }
            }
        }

        if (proc.ExitCode != 0)
        {
            string errText = stderrBuilder.ToString().Trim();
            throw new InvalidOperationException(
                string.IsNullOrEmpty(errText) ? $"ais2api exited with code {proc.ExitCode}." : errText);
        }

        return JsonDocument.Parse("{\"ok\":true}").RootElement.Clone();
    }

    private async Task<StatusDto?> TryProbeLocalIpcStatusAsync(string dataDir, CancellationToken ct)
    {
        try
        {
            await using var client = new AcpSessionClient(new AcpSessionOptions
            {
                TransportFactory = () => CreateLocalIpcTransport(dataDir),
                HandshakeTimeout = TimeSpan.FromSeconds(2),
                RpcTimeout = TimeSpan.FromSeconds(2),
                AutoReconnect = false,
                KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
            });
            await client.ConnectAsync(ct).ConfigureAwait(false);
            return await client.GetStatusAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private async Task<StatusDto?> WaitForLocalIpcReadyAsync(Process proc, string dataDir, TimeSpan timeout, CancellationToken ct)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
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

        throw new TimeoutException($"Timed out waiting {timeout.TotalSeconds:0}s for local gateway ACP IPC readiness.");
    }

    private async Task TrySendAcpServiceStopAsync(string dataDir, CancellationToken ct)
    {
        try
        {
            await using var client = new AcpSessionClient(new AcpSessionOptions
            {
                TransportFactory = () => CreateLocalIpcTransport(dataDir),
                HandshakeTimeout = TimeSpan.FromSeconds(2),
                RpcTimeout = TimeSpan.FromSeconds(3),
                AutoReconnect = false,
                KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
            });
            await client.ConnectAsync(ct).ConfigureAwait(false);
            await client.StopServiceAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort graceful ACP stop.
        }
    }

    private string EffectiveDataDir() =>
        PathResolutionRules.ResolveEffectiveDataDir(Paths.ConfigFile, Paths.DataDir);

    private static IAcpTransport CreateLocalIpcTransport(string dataDir) =>
        OperatingSystem.IsWindows()
            ? new NamedPipeAcpTransport(dataDir, TimeSpan.FromSeconds(2))
            : new UnixSocketAcpTransport(dataDir, TimeSpan.FromSeconds(2));

    private GatewayBootstrapResult BuildBootstrapResult(string effectiveDataDir, bool initializedNow, bool attachedExternal)
    {
        string bind = "127.0.0.1";
        ushort port = 18451;
        try
        {
            if (File.Exists(Paths.ConfigFile))
            {
                GatewayConfigDto? cfg = JsonSerializer.Deserialize(
                    File.ReadAllBytes(Paths.ConfigFile),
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
            // Keep default loopback URL fallback.
        }

        return new GatewayBootstrapResult
        {
            LocalBaseUrl = PathResolutionRules.BuildLocalBaseUrl(bind, port),
            DataDir = effectiveDataDir,
            InitializedNow = initializedNow,
            AttachedExternal = attachedExternal,
        };
    }

    private string ResolveExecutableOrThrow()
    {
        string? configured = _overridesProvider?.Invoke().ExecutablePath?.Trim();
        string? effectiveOverride = !string.IsNullOrEmpty(configured) ? configured : _executableOverride;
        return _platformPaths.FindServiceExecutable(effectiveOverride)
            ?? throw new FileNotFoundException("Cannot locate local ais2api gateway binary.");
    }

    private void ApplyExtraEnvironment(ProcessStartInfo psi)
    {
        IReadOnlyDictionary<string, string>? extraEnv = _overridesProvider?.Invoke().ExtraEnvironment;
        if (extraEnv is null || extraEnv.Count == 0)
        {
            return;
        }

        foreach ((string key, string value) in extraEnv)
        {
            if (Ais2Api.Client.Core.Settings.ClientSettingValues.IsValidEnvVarName(key))
            {
                psi.Environment[key] = value ?? string.Empty;
            }
        }
    }

    private void EnsureSupported()
    {
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException("Local gateway hosting is disabled on this platform.");
        }
    }

    private void ReplaceStderrWriter(string serviceLogFile)
    {
        lock (_logWriterLock)
        {
            _stderrWriter?.Dispose();
            var logStream = new FileStream(serviceLogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _stderrWriter = new StreamWriter(logStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
        }
    }

    private void DisposeStderrWriter()
    {
        lock (_logWriterLock)
        {
            _stderrWriter?.Dispose();
            _stderrWriter = null;
        }
    }

    private void WriteLogLineSafe(string? line)
    {
        if (line is null) return;
        lock (_logWriterLock)
        {
            try { _stderrWriter?.WriteLine(line); } catch { }
        }
    }

    private void OnChildOutput(string? line)
    {
        WriteLogLineSafe(line);
        _outputTail.Add(line);
    }

    /// <summary>
    /// Records how the owned gateway ended: its pid and exit code, whether this host asked it to stop,
    /// how long it ran and, for an unexpected exit, the last lines it wrote.
    /// </summary>
    private void RecordExit(Process proc, int pid, long startedAt)
    {
        int? exitCode = null;
        try
        {
            exitCode = proc.ExitCode;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
        }

        bool intentional = ReferenceEquals(_stopRequestedFor, proc);
        long uptimeMs = Environment.TickCount64 - startedAt;
        if (intentional)
        {
            _events.Record(ClientEventLevel.Info, "gateway", "gateway_exited",
                ("pid", pid), ("exit_code", exitCode), ("intentional", true), ("uptime_ms", uptimeMs));
            return;
        }

        // Exited can run before the last output lines are handled; the parameterless WaitForExit
        // waits for the redirected streams to end, bounded in case another process holds them open.
        try
        {
            Task.Run(proc.WaitForExit).Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is AggregateException or InvalidOperationException or ObjectDisposedException)
        {
        }

        _events.Record(ClientEventLevel.Error, "gateway", "gateway_exited",
            ("pid", pid), ("exit_code", exitCode), ("intentional", false), ("uptime_ms", uptimeMs),
            ("output_tail", _outputTail.Snapshot(20)));
    }

    private void UpdateState(GatewayHostState next)
    {
        _state = next;
        StateChanged?.Invoke(next);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopOwnedAsync(CancellationToken.None).ConfigureAwait(false);
        _gate.Dispose();
    }
}
