// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.IO.Pipelines;
using System.Net.WebSockets;
using Ais2Api.Acp.Protocol;

namespace Ais2Api.Acp.Transports;

/// <summary>
/// Binary WebSocket transport for remote ACP v2 connections (<c>ws(s)://&lt;host&gt;:&lt;port&gt;/api/acp/v1</c>).
/// Uses a <see cref="Pipe"/> receive buffer so both single-frame binary messages and
/// fragmented or coalesced WebSocket frames decode through <see cref="AcpFrameCodec"/>.
/// </summary>
public sealed class WebSocketAcpTransport : IAcpTransport
{
    private readonly Uri _endpointUri;
    private readonly TimeSpan _connectTimeout;
    private readonly Action<ClientWebSocketOptions>? _configureOptions;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private ClientWebSocket? _socket;
    private Pipe? _receivePipe;
    private CancellationTokenSource? _pumpCts;
    private Task? _receivePumpTask;
    private volatile bool _connected;
    private int _disposed;

    public WebSocketAcpTransport(
        Uri endpointUri,
        TimeSpan? connectTimeout = null,
        Action<ClientWebSocketOptions>? configureOptions = null)
    {
        _endpointUri = NormalizeWebSocketUri(endpointUri ?? throw new ArgumentNullException(nameof(endpointUri)));
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
        _configureOptions = configureOptions;
    }

    public Uri EndpointUri => _endpointUri;
    public string TransportKind => "ws";
    public bool IsConnected => _connected && _socket?.State == WebSocketState.Open && Volatile.Read(ref _disposed) == 0;

    /// <summary>
    /// Normalizes HTTP(S)/WS(S) base URIs to a WebSocket URI ending with <c>/api/acp/v1</c>.
    /// </summary>
    public static Uri NormalizeWebSocketUri(Uri input)
    {
        var builder = new UriBuilder(input);
        builder.Scheme = builder.Scheme.ToLowerInvariant() switch
        {
            "http" => "ws",
            "https" => "wss",
            "ws" => "ws",
            "wss" => "wss",
            _ => throw new ArgumentException($"Unsupported WebSocket scheme '{input.Scheme}'.", nameof(input)),
        };

        if (string.IsNullOrEmpty(builder.Path) || builder.Path == "/")
        {
            builder.Path = AcpProtocolConstants.WebSocketPath;
        }

        return builder.Uri;
    }

    public async ValueTask ConnectAsync(CancellationToken cancellationToken = default)
    {
        var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = Timeout.InfiniteTimeSpan; // ACP manages its own Ping/Pong keepalive.
        _configureOptions?.Invoke(ws.Options);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_connectTimeout);

        try
        {
            await ws.ConnectAsync(_endpointUri, timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            ws.Dispose();
            throw;
        }

        var pipe = new Pipe();
        var pumpCts = new CancellationTokenSource();

        _socket = ws;
        _receivePipe = pipe;
        _pumpCts = pumpCts;
        _connected = true;
        _receivePumpTask = Task.Run(() => PumpWebSocketToPipeAsync(ws, pipe.Writer, pumpCts.Token));
    }

    private async Task PumpWebSocketToPipeAsync(ClientWebSocket ws, PipeWriter writer, CancellationToken ct)
    {
        Exception? completionError = null;
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                Memory<byte> memory = writer.GetMemory(4096);
                ValueWebSocketReceiveResult result = await ws.ReceiveAsync(memory, ct).ConfigureAwait(false);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                if (result.MessageType != WebSocketMessageType.Binary)
                {
                    completionError = new AcpProtocolException(
                        "acp_ws_text_frame",
                        "ACP over WebSocket requires binary frames.");
                    break;
                }

                if (result.Count > 0)
                {
                    writer.Advance(result.Count);
                    FlushResult flush = await writer.FlushAsync(ct).ConfigureAwait(false);
                    if (flush.IsCompleted || flush.IsCanceled)
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal close.
        }
        catch (WebSocketException ex)
        {
            completionError = new AcpDisconnectedException("ACP WebSocket receive failed.", ex);
        }
        catch (Exception ex)
        {
            completionError = ex;
        }
        finally
        {
            _connected = false;
            try
            {
                await writer.CompleteAsync(completionError).ConfigureAwait(false);
            }
            catch
            {
                // Ignore completion errors during shutdown.
            }
        }
    }

    public async ValueTask<AcpFrame?> ReadFrameAsync(CancellationToken cancellationToken = default)
    {
        Pipe? pipe = _receivePipe;
        if (pipe is null)
        {
            throw new AcpDisconnectedException("ACP WebSocket transport is not connected.");
        }

        AcpFrame? frame = await AcpFrameCodec.ReadFrameAsync(pipe.Reader, cancellationToken).ConfigureAwait(false);
        if (frame is null)
        {
            _connected = false;
        }

        return frame;
    }

    public async ValueTask WriteFrameAsync(AcpFrame frame, CancellationToken cancellationToken = default)
    {
        ClientWebSocket? ws = _socket;
        if (ws is null || !_connected)
        {
            throw new AcpDisconnectedException("ACP WebSocket transport is not connected.");
        }

        byte[] encoded = AcpFrameCodec.Encode(frame);

        bool lockAcquired = false;
        try
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockAcquired = true;

            if (!_connected || _socket is null || _socket.State != WebSocketState.Open)
            {
                throw new AcpDisconnectedException("ACP WebSocket transport is not connected.");
            }

            await _socket.SendAsync(
                    new ReadOnlyMemory<byte>(encoded),
                    WebSocketMessageType.Binary,
                    endOfMessage: true,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (WebSocketException ex)
        {
            _connected = false;
            throw new AcpDisconnectedException("ACP WebSocket send failed.", ex);
        }
        catch (ObjectDisposedException ex)
        {
            _connected = false;
            throw new AcpDisconnectedException("ACP WebSocket transport was closed.", ex);
        }
        finally
        {
            if (lockAcquired)
            {
                try
                {
                    _writeLock.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Transport disposed concurrently while exiting send.
                }
            }
        }
    }

    public async ValueTask CloseAsync(CancellationToken cancellationToken = default)
    {
        _connected = false;

        CancellationTokenSource? pumpCts = Interlocked.Exchange(ref _pumpCts, null);
        if (pumpCts is not null)
        {
            try
            {
                await pumpCts.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancel errors.
            }
        }

        Task? pumpTask = Interlocked.Exchange(ref _receivePumpTask, null);
        if (pumpTask is not null)
        {
            try
            {
                await pumpTask.ConfigureAwait(false);
            }
            catch
            {
                // Ignore pump shutdown exceptions.
            }
        }

        ClientWebSocket? ws = Interlocked.Exchange(ref _socket, null);
        if (ws is not null)
        {
            bool writeLockAcquired = false;
            try
            {
                using var closeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                closeCts.CancelAfter(TimeSpan.FromSeconds(2));

                try
                {
                    await _writeLock.WaitAsync(closeCts.Token).ConfigureAwait(false);
                    writeLockAcquired = true;
                }
                catch (ObjectDisposedException)
                {
                    // Lock already disposed during teardown; abort socket directly below.
                }

                if (writeLockAcquired && ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Client closing", closeCts.Token)
                        .ConfigureAwait(false);
                }
                else if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived or WebSocketState.CloseSent)
                {
                    ws.Abort();
                }
            }
            catch
            {
                ws.Abort();
            }
            finally
            {
                if (writeLockAcquired)
                {
                    try
                    {
                        _writeLock.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Ignore if disposed concurrently.
                    }
                }

                ws.Dispose();
            }
        }

        Pipe? pipe = Interlocked.Exchange(ref _receivePipe, null);
        if (pipe is not null)
        {
            try
            {
                await pipe.Reader.CompleteAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore reader completion errors.
            }
        }

        pumpCts?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await CloseAsync().ConfigureAwait(false);
        _writeLock.Dispose();
    }
}
