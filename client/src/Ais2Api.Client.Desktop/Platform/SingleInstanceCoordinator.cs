// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Ais2Api.Acp.Transports;

namespace Ais2Api.Client.Desktop.Platform;

/// <summary>
/// Single-instance coordinator using a user-scoped Named Pipe on Windows and a Unix Domain Socket
/// (<c>&lt;client_dir&gt;/instance.sock</c>) on Linux and macOS. Duplicate launches transmit
/// <c>ACTIVATE</c> to wake the primary instance and exit cleanly.
/// </summary>
public sealed class SingleInstanceCoordinator : IAsyncDisposable
{
    private static readonly byte[] ActivateBytes = "ACTIVATE\n"u8.ToArray();

    private readonly string _clientStateDir;
    private readonly string _windowsPipeName;
    private readonly string _unixSocketPath;
    private readonly CancellationTokenSource _cts = new();

    private Socket? _unixListener;
    private Task? _listenTask;
    private bool _isPrimary;
    private int _disposed;

    public SingleInstanceCoordinator(string clientStateDir, string? instanceKeyOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientStateDir);
        _clientStateDir = Path.GetFullPath(clientStateDir);

        string hashInput = !string.IsNullOrWhiteSpace(instanceKeyOverride)
            ? instanceKeyOverride
            : _clientStateDir.ToLowerInvariant();
        string hashHex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)))[..24];
        _unixSocketPath = ResolveUnixSocketPath(_clientStateDir, hashHex);
        string sid = OperatingSystem.IsWindows() ? AcpEndpointResolver.GetCurrentWindowsUserSid() : "posix";
        _windowsPipeName = $"ais2api-client-inst-{sid}-{hashHex}";
    }

    /// <summary>
    /// Resolves the POSIX instance socket path, falling back to a short temp path whenever
    /// <c>&lt;client_dir&gt;/instance.sock</c> reaches 100 UTF-8 bytes (macOS <c>sun_path</c> is 104 bytes).
    /// </summary>
    public static string ResolveUnixSocketPath(string clientStateDir, string hashHex)
    {
        string candidate = Path.Combine(clientStateDir, "instance.sock");
        if (Encoding.UTF8.GetByteCount(candidate) >= 100)
        {
            return Path.Combine(Path.GetTempPath(), $"ais2api-inst-{hashHex}.sock");
        }

        return candidate;
    }

    public bool IsPrimary => _isPrimary;
    public string WindowsPipeName => _windowsPipeName;
    public string UnixSocketPath => _unixSocketPath;

    public event Action? ActivationRequested;

    /// <summary>
    /// Attempts to claim primary ownership. Returns <see langword="true"/> if this process is the
    /// primary instance, or <see langword="false"/> if an existing instance was signaled with <c>ACTIVATE</c>.
    /// </summary>
    public async Task<bool> TryAcquireOrActivateExistingAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_clientStateDir);

        if (OperatingSystem.IsWindows())
        {
            if (await TrySignalWindowsPrimaryAsync(cancellationToken).ConfigureAwait(false))
            {
                _isPrimary = false;
                return false;
            }

            _isPrimary = true;
            _listenTask = Task.Run(() => RunWindowsPipeListenerAsync(_cts.Token));
            return true;
        }

        if (await TrySignalUnixPrimaryAsync(cancellationToken).ConfigureAwait(false))
        {
            _isPrimary = false;
            return false;
        }

        // Remove stale socket file if no live process accepted the connection.
        if (File.Exists(_unixSocketPath))
        {
            try { File.Delete(_unixSocketPath); } catch { }
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(_unixSocketPath));
        listener.Listen(4);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(_unixSocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // Best-effort permission hardening.
            }
        }

        _unixListener = listener;
        _isPrimary = true;
        _listenTask = Task.Run(() => RunUnixSocketListenerAsync(listener, _cts.Token));
        return true;
    }

    private async Task<bool> TrySignalWindowsPrimaryAsync(CancellationToken ct)
    {
        try
        {
            System.IO.Pipes.PipeOptions opts = System.IO.Pipes.PipeOptions.Asynchronous;
            if (OperatingSystem.IsWindows())
            {
                opts |= System.IO.Pipes.PipeOptions.CurrentUserOnly;
            }

            await using var client = new NamedPipeClientStream(".", _windowsPipeName, PipeDirection.Out, opts);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(250));
            await client.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);
            await client.WriteAsync(ActivateBytes, timeoutCts.Token).ConfigureAwait(false);
            await client.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> TrySignalUnixPrimaryAsync(CancellationToken ct)
    {
        if (!File.Exists(_unixSocketPath))
        {
            return false;
        }

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(250));
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_unixSocketPath), timeoutCts.Token)
                .ConfigureAwait(false);
            await socket.SendAsync(ActivateBytes, SocketFlags.None, timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task RunWindowsPipeListenerAsync(CancellationToken ct)
    {
        System.IO.Pipes.PipeOptions opts = System.IO.Pipes.PipeOptions.Asynchronous;
        if (OperatingSystem.IsWindows())
        {
            opts |= System.IO.Pipes.PipeOptions.CurrentUserOnly;
        }

        byte[] buf = new byte[64];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _windowsPipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    opts);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                int read = await server.ReadAsync(buf, ct).ConfigureAwait(false);
                if (read > 0 && Encoding.ASCII.GetString(buf, 0, read).Contains("ACTIVATE", StringComparison.Ordinal))
                {
                    ActivationRequested?.Invoke();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task RunUnixSocketListenerAsync(Socket listener, CancellationToken ct)
    {
        byte[] buf = new byte[64];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using Socket client = await listener.AcceptAsync(ct).ConfigureAwait(false);
                int read = await client.ReceiveAsync(buf, SocketFlags.None, ct).ConfigureAwait(false);
                if (read > 0 && Encoding.ASCII.GetString(buf, 0, read).Contains("ACTIVATE", StringComparison.Ordinal))
                {
                    ActivationRequested?.Invoke();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        Socket? listener = Interlocked.Exchange(ref _unixListener, null);
        listener?.Dispose();

        if (_listenTask is not null)
        {
            try { await _listenTask.ConfigureAwait(false); } catch { }
        }

        if (_isPrimary && !OperatingSystem.IsWindows() && File.Exists(_unixSocketPath))
        {
            try { File.Delete(_unixSocketPath); } catch { }
        }

        _cts.Dispose();
    }
}
