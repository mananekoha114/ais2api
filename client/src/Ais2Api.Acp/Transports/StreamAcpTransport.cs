// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Pipelines;
using Ais2Api.Acp.Protocol;

namespace Ais2Api.Acp.Transports;

/// <summary>
/// Base ACP v2 transport backed by <see cref="PipeReader"/> and <see cref="PipeWriter"/>.
/// </summary>
public abstract class PipeAcpTransportBase : IAcpTransport
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private PipeReader? _reader;
    private PipeWriter? _writer;
    private volatile bool _connected;
    private int _disposed;

    public abstract string TransportKind { get; }
    public bool IsConnected => _connected && Volatile.Read(ref _disposed) == 0;

    protected void AttachPipes(PipeReader reader, PipeWriter writer)
    {
        _reader = reader;
        _writer = writer;
        _connected = true;
    }

    protected void MarkDisconnected()
    {
        _connected = false;
    }

    public abstract ValueTask ConnectAsync(CancellationToken cancellationToken = default);

    public async ValueTask<AcpFrame?> ReadFrameAsync(CancellationToken cancellationToken = default)
    {
        PipeReader? reader = _reader;
        if (reader is null || !_connected)
        {
            throw new AcpDisconnectedException("ACP transport is not connected.");
        }

        try
        {
            AcpFrame? frame = await AcpFrameCodec.ReadFrameAsync(reader, cancellationToken).ConfigureAwait(false);
            if (frame is null)
            {
                _connected = false;
            }

            return frame;
        }
        catch (IOException ex)
        {
            _connected = false;
            throw new AcpDisconnectedException("ACP transport read failed.", ex);
        }
        catch (ObjectDisposedException ex)
        {
            _connected = false;
            throw new AcpDisconnectedException("ACP transport was closed.", ex);
        }
        catch (InvalidOperationException ex) when (!_connected || Volatile.Read(ref _disposed) != 0)
        {
            _connected = false;
            throw new AcpDisconnectedException("ACP transport was closed.", ex);
        }
    }

    public async ValueTask WriteFrameAsync(AcpFrame frame, CancellationToken cancellationToken = default)
    {
        PipeWriter? writer = _writer;
        if (writer is null || !_connected)
        {
            throw new AcpDisconnectedException("ACP transport is not connected.");
        }

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_connected || _writer is null)
            {
                throw new AcpDisconnectedException("ACP transport is not connected.");
            }

            await AcpFrameCodec.WriteFrameAsync(_writer, frame, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            _connected = false;
            throw new AcpDisconnectedException("ACP transport write failed.", ex);
        }
        catch (ObjectDisposedException ex)
        {
            _connected = false;
            throw new AcpDisconnectedException("ACP transport was closed.", ex);
        }
        catch (InvalidOperationException ex) when (!_connected || Volatile.Read(ref _disposed) != 0)
        {
            _connected = false;
            throw new AcpDisconnectedException("ACP transport was closed.", ex);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public virtual async ValueTask CloseAsync(CancellationToken cancellationToken = default)
    {
        _connected = false;
        PipeWriter? writer = Interlocked.Exchange(ref _writer, null);
        PipeReader? reader = Interlocked.Exchange(ref _reader, null);

        if (writer is not null)
        {
            try
            {
                await writer.CompleteAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort pipe completion during close.
            }
        }

        if (reader is not null)
        {
            try
            {
                await reader.CompleteAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort pipe completion during close.
            }
        }

        await CloseUnderlyingAsync().ConfigureAwait(false);
    }

    protected virtual ValueTask CloseUnderlyingAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await CloseAsync().ConfigureAwait(false);
        _writeLock.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// In-memory duplex ACP transport backed by paired <see cref="Pipe"/> instances,
/// useful for deterministic unit testing and in-process loops.
/// </summary>
public sealed class DuplexPipeAcpTransport : PipeAcpTransportBase
{
    private readonly PipeReader _input;
    private readonly PipeWriter _output;

    public DuplexPipeAcpTransport(PipeReader input, PipeWriter output, string transportKind = "ipc")
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        TransportKind = transportKind;
    }

    public override string TransportKind { get; }

    public override ValueTask ConnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AttachPipes(_input, _output);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Creates a connected pair of in-memory <see cref="DuplexPipeAcpTransport"/> endpoints (client and server).
    /// </summary>
    public static (DuplexPipeAcpTransport Client, DuplexPipeAcpTransport Server) CreatePair(string transportKind = "ipc")
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        var client = new DuplexPipeAcpTransport(serverToClient.Reader, clientToServer.Writer, transportKind);
        var server = new DuplexPipeAcpTransport(clientToServer.Reader, serverToClient.Writer, transportKind);
        return (client, server);
    }
}
