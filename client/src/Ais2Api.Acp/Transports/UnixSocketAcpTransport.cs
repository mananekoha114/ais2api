// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Pipelines;
using System.Net.Sockets;

namespace Ais2Api.Acp.Transports;

/// <summary>
/// POSIX Unix Domain Socket transport for local passwordless ACP v2 IPC (<c>&lt;data_dir&gt;/acp.sock</c>).
/// </summary>
public sealed class UnixSocketAcpTransport : PipeAcpTransportBase
{
    private readonly string? _dataDir;
    private readonly string? _explicitSocketPath;
    private readonly TimeSpan _connectTimeout;
    private Socket? _socket;
    private NetworkStream? _stream;

    public UnixSocketAcpTransport(
        string dataDir,
        TimeSpan? connectTimeout = null,
        string? explicitSocketPath = null)
    {
        if (string.IsNullOrWhiteSpace(dataDir) && string.IsNullOrWhiteSpace(explicitSocketPath))
        {
            throw new ArgumentException("Either dataDir or explicitSocketPath must be provided.", nameof(dataDir));
        }

        _dataDir = dataDir;
        _explicitSocketPath = explicitSocketPath;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(5);
    }

    public override string TransportKind => "ipc";

    public string? ResolvedSocketPath { get; private set; }

    public override async ValueTask ConnectAsync(CancellationToken cancellationToken = default)
    {
        string socketPath = !string.IsNullOrWhiteSpace(_explicitSocketPath)
            ? _explicitSocketPath
            : AcpEndpointResolver.ResolveUnixSocketPath(_dataDir!);
        ResolvedSocketPath = socketPath;

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_connectTimeout);

        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeoutCts.Token)
                .ConfigureAwait(false);
            var stream = new NetworkStream(socket, ownsSocket: true);
            _socket = socket;
            _stream = stream;
            AttachPipes(
                PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true)),
                PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true)));
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    protected override async ValueTask CloseUnderlyingAsync()
    {
        NetworkStream? stream = Interlocked.Exchange(ref _stream, null);
        Socket? socket = Interlocked.Exchange(ref _socket, null);
        if (stream is not null)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            socket?.Dispose();
        }
    }
}
