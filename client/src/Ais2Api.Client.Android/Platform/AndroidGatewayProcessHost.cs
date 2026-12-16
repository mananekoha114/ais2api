// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Abstractions;
using Android.Content;
using AndroidContext = Android.Content.Context;
using SysProcess = System.Diagnostics.Process;
using SysProcessStartInfo = System.Diagnostics.ProcessStartInfo;

namespace Ais2Api.Client.Android.Platform;

/// <summary>
/// <see cref="IGatewayProcessHost"/> implementation delegating background supervision to
/// <see cref="GatewayForegroundService"/> while running short-lived CLI commands (<c>init</c>,
/// <c>doctor</c>, <c>setup</c>) directly with exported Android system CA roots.
/// </summary>
public sealed class AndroidGatewayProcessHost : IGatewayProcessHost
{
    private readonly AndroidContext _context;
    private readonly AndroidPlatformPaths _platformPaths;
    private readonly TimeSpan _startupTimeout;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    public AndroidGatewayProcessHost(
        AndroidContext context,
        AndroidPlatformPaths platformPaths,
        TimeSpan? startupTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context.ApplicationContext ?? context;
        _platformPaths = platformPaths ?? throw new ArgumentNullException(nameof(platformPaths));
        _startupTimeout = startupTimeout ?? TimeSpan.FromSeconds(15);
        Paths = _platformPaths.Resolve();

        AndroidGatewayStateBus.StateChanged += OnBusStateChanged;
    }

    public bool IsSupported => true;
    public PlatformPaths Paths { get; }
    public GatewayHostState CurrentState => AndroidGatewayStateBus.Current;

    public event Action<GatewayHostState>? StateChanged;

    public Task<JsonElement> InitAsync(CancellationToken cancellationToken = default) =>
        RunCliJsonAsync(["init", "--config", Paths.ConfigFile, "--data-dir", Paths.DataDir], null, cancellationToken);

    public Task<JsonElement> DoctorAsync(CancellationToken cancellationToken = default) =>
        RunCliJsonAsync(BuildConfigCliArguments("doctor"), null, cancellationToken);

    public Task<JsonElement> DiagnosticsReportAsync(CancellationToken cancellationToken = default) =>
        RunCliJsonAsync(BuildConfigCliArguments("diagnostics"), null, cancellationToken);

    private IReadOnlyList<string> BuildConfigCliArguments(string command)
    {
        var args = new List<string> { command, "--config", Paths.ConfigFile };
        if (!File.Exists(Paths.ConfigFile))
        {
            args.Add("--data-dir");
            args.Add(Paths.DataDir);
        }

        return args;
    }

    private string EffectiveDataDir() =>
        PathResolutionRules.ResolveEffectiveDataDir(Paths.ConfigFile, Paths.DataDir);

    public async Task<JsonElement> RunSetupAsync(
        string? backend = null,
        Action<string>? onProgressLine = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool restartAfter = CurrentState.Running && !CurrentState.AttachedExternal;
            if (restartAfter)
            {
                await StopOwnedLockedAsync(cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var args = new List<string> { "setup", "--yes", "--config", Paths.ConfigFile };
                if (!File.Exists(Paths.ConfigFile))
                {
                    args.Add("--data-dir");
                    args.Add(Paths.DataDir);
                }

                if (!string.IsNullOrWhiteSpace(backend))
                {
                    args.Add("--backend");
                    args.Add(backend.Trim());
                }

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
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string effectiveDataDir = EffectiveDataDir();
            StatusDto? status = await GatewayForegroundService
                .TryProbeLocalIpcStatusAsync(effectiveDataDir, cancellationToken)
                .ConfigureAwait(false);
            if (status is not { Running: true })
            {
                return null;
            }

            return new GatewayBootstrapResult
            {
                LocalBaseUrl = GatewayForegroundService.ReadLocalBaseUrl(Paths.ConfigFile),
                DataDir = effectiveDataDir,
                InitializedNow = false,
                AttachedExternal = CurrentState.AttachedExternal,
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<GatewayBootstrapResult> StartOrAttachLockedAsync(CancellationToken cancellationToken)
    {
        bool existedBefore = File.Exists(Paths.ConfigFile);

        var intent = new Intent(_context, typeof(GatewayForegroundService));
        intent.SetAction(GatewayForegroundService.ActionStart);
        _context.StartForegroundService(intent);

        long deadline = Environment.TickCount64 + (long)_startupTimeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string effectiveDataDir = EffectiveDataDir();
            StatusDto? status = await GatewayForegroundService
                .TryProbeLocalIpcStatusAsync(effectiveDataDir, cancellationToken)
                .ConfigureAwait(false);

            if (status is { Running: true })
            {
                GatewayHostState current = CurrentState;
                return new GatewayBootstrapResult
                {
                    LocalBaseUrl = GatewayForegroundService.ReadLocalBaseUrl(Paths.ConfigFile),
                    DataDir = effectiveDataDir,
                    InitializedNow = !existedBefore,
                    AttachedExternal = current.AttachedExternal,
                };
            }

            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException(
            $"Timed out waiting {_startupTimeout.TotalSeconds:0}s for Android GatewayForegroundService startup.");
    }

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

    private async Task StopOwnedLockedAsync(CancellationToken cancellationToken)
    {
        var intent = new Intent(_context, typeof(GatewayForegroundService));
        intent.SetAction(GatewayForegroundService.ActionStop);
        _context.StartService(intent);

        long deadline = Environment.TickCount64 + 6000;
        while (Environment.TickCount64 < deadline && CurrentState.Running)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(120, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task StopExternalAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await GatewayForegroundService.TrySendAcpServiceStopAsync(EffectiveDataDir(), cancellationToken)
                .ConfigureAwait(false);
            AndroidGatewayStateBus.Publish(new GatewayHostState
            {
                Running = false,
                AttachedExternal = false,
                OwnedProcessId = null,
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentState.AttachedExternal)
        {
            await StopExternalAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await StopOwnedAsync(cancellationToken).ConfigureAwait(false);
        }

        await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        await StartOrAttachAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonElement> RunCliJsonAsync(
        IReadOnlyList<string> args,
        Action<string>? onLine,
        CancellationToken ct)
    {
        string exe = _platformPaths.FindServiceExecutable()
            ?? throw new FileNotFoundException("Cannot locate embedded libais2api_exec.so.");
        string caBundlePath = AndroidCaBundleExporter.EnsureExported(_platformPaths.CaBundleFile);

        Directory.CreateDirectory(Path.GetDirectoryName(Paths.ConfigFile)!);
        Directory.CreateDirectory(Paths.DataDir);

        SysProcessStartInfo psi = GatewayForegroundService.CreateGatewayProcessStartInfo(
            exe,
            Paths.AppDir,
            caBundlePath,
            args);

        using SysProcess proc = SysProcess.Start(psi)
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
                        string msg = errEl.TryGetProperty("message", out JsonElement m)
                            ? m.GetString() ?? "CLI failed"
                            : "CLI failed";
                        throw new InvalidOperationException(msg);
                    }

                    return doc.RootElement.Clone();
                }
                catch (JsonException)
                {
                    // Continue scanning upward for the final JSON status object.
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

    private void OnBusStateChanged(GatewayHostState state) => StateChanged?.Invoke(state);

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        AndroidGatewayStateBus.StateChanged -= OnBusStateChanged;
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
