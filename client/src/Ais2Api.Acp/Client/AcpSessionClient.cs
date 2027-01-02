// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;

namespace Ais2Api.Acp.Client;

/// <summary>
/// Represents an active streaming ACP v2 RPC (such as <c>logs.tail</c> or <c>vault.export</c>).
/// </summary>
public sealed class AcpStreamCall : IAsyncDisposable
{
    private readonly AcpSessionClient _client;
    private readonly ChannelReader<ReadOnlyMemory<byte>> _chunks;
    private readonly Task<AcpRpcResponseEnvelope> _completion;
    private readonly Func<long>? _droppedChunksReader;
    private int _cancelSent;

    internal AcpStreamCall(
        AcpSessionClient client,
        uint streamId,
        ChannelReader<ReadOnlyMemory<byte>> chunks,
        Task<AcpRpcResponseEnvelope> completion,
        Func<long>? droppedChunksReader = null)
    {
        _client = client;
        StreamId = streamId;
        _chunks = chunks;
        _completion = completion;
        _droppedChunksReader = droppedChunksReader;
    }

    public uint StreamId { get; }
    public Task<AcpRpcResponseEnvelope> Completion => _completion;
    public long DroppedChunks => _droppedChunksReader?.Invoke() ?? 0;

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunksAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using CancellationTokenRegistration reg = cancellationToken.Register(static state =>
        {
            var self = (AcpStreamCall)state!;
            _ = self.CancelAsync();
        }, this);

        await foreach (ReadOnlyMemory<byte> chunk in _chunks.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return chunk;
        }
    }

    public ValueTask CancelAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _cancelSent, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        return _client.SendCancelStreamAsync(StreamId, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_completion.IsCompleted)
        {
            await CancelAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Multiplexed ACP v2 session client supporting concurrent odd <c>stream_id</c> RPCs,
/// streaming <c>StreamChunk</c> / <c>CancelStream</c>, <c>EventPush</c> topic subscriptions,
/// 15-second idle <c>Ping</c>/<c>Pong</c> keepalive, and exponential-backoff auto-reconnect.
/// </summary>
public sealed class AcpSessionClient : IAsyncDisposable
{
    public const int DefaultLogsStreamChannelCapacity = 512;

    private static readonly ReadOnlyMemory<byte> EmptyJsonObjectBytes = "{}"u8.ToArray();

    private sealed class PendingCall
    {
        private long _droppedChunks;

        public string Method { get; }
        public TaskCompletionSource<AcpRpcResponseEnvelope> ResponseTcs { get; }
        public Channel<ReadOnlyMemory<byte>>? StreamChannel { get; }
        public long DroppedChunks => Volatile.Read(ref _droppedChunks);

        public PendingCall(string method, bool isStream, int logsStreamCapacity = DefaultLogsStreamChannelCapacity, Action? onStreamChunkDropped = null)
        {
            Method = method;
            ResponseTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (isStream)
            {
                if (string.Equals(method, AcpMethods.LogsTail, StringComparison.Ordinal))
                {
                    int capacity = Math.Max(1, logsStreamCapacity);
                    StreamChannel = Channel.CreateBounded<ReadOnlyMemory<byte>>(
                        new BoundedChannelOptions(capacity)
                        {
                            SingleReader = true,
                            SingleWriter = true,
                            FullMode = BoundedChannelFullMode.DropOldest,
                        },
                        _ =>
                        {
                            Interlocked.Increment(ref _droppedChunks);
                            onStreamChunkDropped?.Invoke();
                        });
                }
                else
                {
                    StreamChannel = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(new UnboundedChannelOptions
                    {
                        SingleReader = true,
                        SingleWriter = true,
                    });
                }
            }
        }
    }

    private readonly AcpSessionOptions _options;
    private readonly ConcurrentDictionary<uint, PendingCall> _pendingCalls = new();
    private readonly Lock _subscriptionLock = new();
    private readonly HashSet<string> _subscribedTopics = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activeTransportSubscribedTopics = new(StringComparer.Ordinal);
    private readonly List<(string Topic, Action<AcpEventPushEnvelope> Handler)> _eventHandlers = [];
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pendingPongs = new(StringComparer.Ordinal);

    private IAcpTransport? _transport;
    private CancellationTokenSource? _sessionCts;
    private Task? _readLoopTask;
    private Task? _keepAliveTask;
    private Task? _reconnectTask;
    private long _pingSequence;
    private long _nextStreamId = -1;
    private long _lastActivityTick;
    private long _droppedStreamChunks;
    private int _keepAliveLoopIterations;
    private int _reconnecting;
    private int _disposed;
    private volatile AcpConnectionState _state = AcpConnectionState.Disconnected;

    public AcpSessionClient(AcpSessionOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _lastActivityTick = Environment.TickCount64;
    }

    public AcpConnectionState State => _state;
    public AcpHelloAckPayload? ServerInfo { get; private set; }
    public bool IsAuthenticated { get; private set; }
    public bool PasswordChangeRequired { get; private set; }
    public long DroppedStreamChunks => Volatile.Read(ref _droppedStreamChunks);
    internal int LogsStreamChannelCapacity { get; set; } = DefaultLogsStreamChannelCapacity;
    internal int KeepAliveLoopIterations => Volatile.Read(ref _keepAliveLoopIterations);

    public event Action<AcpConnectionState>? StateChanged;
    public event Action<AcpEventPushEnvelope>? EventReceived;
    public event Action? Reconnected;
    public event Action<Exception>? ReconnectFailed;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        await _lifecycleLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_state == AcpConnectionState.Connected && _transport is { IsConnected: true })
            {
                return;
            }

            await ConnectCoreAsync(isReconnect: false, linkedCts.Token).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task ConnectCoreAsync(bool isReconnect, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        SetState(isReconnect ? AcpConnectionState.Reconnecting : AcpConnectionState.Connecting);

        IAcpTransport transport = _options.TransportFactory();
        try
        {
            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            handshakeCts.CancelAfter(_options.HandshakeTimeout);

            await transport.ConnectAsync(handshakeCts.Token).ConfigureAwait(false);
            SetState(AcpConnectionState.Handshaking);

            // 1. Send Hello (0x01, stream_id=0)
            string clientNonce = AcpHmacAuth.GenerateNonceHex();
            var hello = new AcpHelloPayload
            {
                Version = AcpProtocolConstants.Version,
                Client = _options.ClientName,
                ClientVersion = _options.ClientVersion,
                ClientNonce = clientNonce,
            };

            byte[] helloBytes = JsonSerializer.SerializeToUtf8Bytes(hello, AcpJsonContext.Default.AcpHelloPayload);
            await transport.WriteFrameAsync(new AcpFrame(AcpFrameType.Hello, 0, helloBytes), handshakeCts.Token)
                .ConfigureAwait(false);

            // 2. Read HelloAck (0x02, stream_id=0)
            AcpFrame? helloAckFrame = await transport.ReadFrameAsync(handshakeCts.Token).ConfigureAwait(false);
            if (helloAckFrame is null)
            {
                throw new AcpDisconnectedException("Connection closed before HelloAck was received.");
            }

            if (helloAckFrame.Value.Type != AcpFrameType.HelloAck || helloAckFrame.Value.StreamId != 0)
            {
                throw new AcpProtocolException(
                    "acp_unexpected_handshake_frame",
                    $"Expected HelloAck on stream 0, received {helloAckFrame.Value.Type} on stream {helloAckFrame.Value.StreamId}.");
            }

            AcpHelloAckPayload helloAck = JsonSerializer.Deserialize(
                helloAckFrame.Value.Payload.Span,
                AcpJsonContext.Default.AcpHelloAckPayload)
                ?? throw new AcpProtocolException("acp_invalid_hello_ack", "HelloAck JSON payload was null.");

            if (helloAck.Version != AcpProtocolConstants.Version)
            {
                throw new AcpProtocolException(
                    "acp_version_mismatch",
                    $"Server reported ACP version {helloAck.Version}, expected {AcpProtocolConstants.Version}.");
            }

            ServerInfo = helloAck;
            IsAuthenticated = helloAck.Authenticated;
            PasswordChangeRequired = helloAck.PasswordChangeRequired;

            // 3. Challenge-response Auth if required (remote WSS)
            if (helloAck.AuthRequired && !helloAck.Authenticated)
            {
                if (string.IsNullOrEmpty(_options.AdminKey))
                {
                    throw new AcpAuthenticationException(
                        401,
                        "acp_auth_required",
                        "Remote ACP server requires an admin_key for HMAC authentication.");
                }

                if (string.IsNullOrEmpty(helloAck.ServerNonce) || helloAck.ServerTime is null)
                {
                    throw new AcpProtocolException(
                        "acp_missing_challenge",
                        "HelloAck requested authentication without server_nonce or server_time.");
                }

                string hmac = AcpHmacAuth.ComputeHmacHex(
                    _options.AdminKey,
                    helloAck.ServerNonce,
                    helloAck.ServerTime.Value,
                    clientNonce);

                byte[] authBytes = JsonSerializer.SerializeToUtf8Bytes(
                    new AcpAuthPayload { Hmac = hmac },
                    AcpJsonContext.Default.AcpAuthPayload);

                await transport.WriteFrameAsync(new AcpFrame(AcpFrameType.Auth, 0, authBytes), handshakeCts.Token)
                    .ConfigureAwait(false);

                AcpFrame? authAckFrame = await transport.ReadFrameAsync(handshakeCts.Token).ConfigureAwait(false);
                if (authAckFrame is null)
                {
                    throw new AcpAuthenticationException(401, "acp_auth_failed", "Server closed connection during authentication.");
                }

                if (authAckFrame.Value.Type != AcpFrameType.AuthAck || authAckFrame.Value.StreamId != 0)
                {
                    throw new AcpProtocolException(
                        "acp_unexpected_auth_frame",
                        $"Expected AuthAck on stream 0, received {authAckFrame.Value.Type}.");
                }

                AcpAuthAckPayload authAck = JsonSerializer.Deserialize(
                    authAckFrame.Value.Payload.Span,
                    AcpJsonContext.Default.AcpAuthAckPayload)
                    ?? throw new AcpProtocolException("acp_invalid_auth_ack", "AuthAck JSON payload was null.");

                if (!authAck.Ok || !authAck.Authenticated)
                {
                    int status = authAck.Error?.Status is > 0 ? authAck.Error.Status : 401;
                    string code = !string.IsNullOrWhiteSpace(authAck.Error?.Code) ? authAck.Error.Code : "acp_auth_failed";
                    string message = !string.IsNullOrWhiteSpace(authAck.Error?.Message)
                        ? authAck.Error.Message
                        : "ACP authentication failed.";
                    throw new AcpAuthenticationException(status, code, message);
                }

                IsAuthenticated = true;
                PasswordChangeRequired = authAck.PasswordChangeRequired;
            }

            if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            _transport = transport;
            if (Volatile.Read(ref _disposed) != 0)
            {
                if (ReferenceEquals(Interlocked.CompareExchange(ref _transport, null, transport), transport))
                {
                    await transport.DisposeAsync().ConfigureAwait(false);
                }

                throw new ObjectDisposedException(nameof(AcpSessionClient));
            }

            lock (_subscriptionLock)
            {
                _activeTransportSubscribedTopics.Clear();
            }

            TouchActivity();
            var sessionCts = new CancellationTokenSource();
            _sessionCts = sessionCts;
            _readLoopTask = Task.Run(() => ReadLoopAsync(transport, sessionCts.Token));
            _keepAliveTask = Task.Run(() => KeepAliveLoopAsync(transport, sessionCts.Token));
            SetState(AcpConnectionState.Connected);
        }
        catch
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _transport, null, transport), transport) || !ReferenceEquals(_transport, transport))
            {
                await transport.DisposeAsync().ConfigureAwait(false);
            }

            if (!isReconnect && Volatile.Read(ref _disposed) == 0)
            {
                SetState(AcpConnectionState.Disconnected);
            }

            throw;
        }
    }

    /// <summary>
    /// Invokes a standard single-response ACP v2 RPC method with source-generated serialization.
    /// </summary>
    public async Task<TResult> CallAsync<TParams, TResult>(
        string method,
        TParams? parameters,
        JsonTypeInfo<TParams>? paramsTypeInfo,
        JsonTypeInfo<TResult> resultTypeInfo,
        CancellationToken cancellationToken = default,
        TimeSpan? timeoutOverride = null)
    {
        AcpRpcResponseEnvelope envelope = await CallRawAsync(method, parameters, paramsTypeInfo, cancellationToken, timeoutOverride)
            .ConfigureAwait(false);

        if (envelope.Data is null || envelope.Data.Value.ValueKind == JsonValueKind.Null)
        {
            throw new AcpProtocolException(
                "acp_empty_rpc_data",
                $"RPC method '{method}' returned ok=true with missing data payload.");
        }

        TResult? decoded = envelope.Data.Value.Deserialize(resultTypeInfo);
        if (decoded is null)
        {
            throw new AcpProtocolException(
                "acp_decode_failed",
                $"Failed to deserialize response for RPC method '{method}'.");
        }

        return decoded;
    }

    /// <summary>
    /// Invokes a parameterless ACP v2 RPC method and deserializes the response data.
    /// </summary>
    public Task<TResult> CallAsync<TResult>(
        string method,
        JsonTypeInfo<TResult> resultTypeInfo,
        CancellationToken cancellationToken = default,
        TimeSpan? timeoutOverride = null)
    {
        return CallAsync<AcpEmptyParams, TResult>(method, null, null, resultTypeInfo, cancellationToken, timeoutOverride);
    }

    /// <summary>
    /// Invokes an ACP v2 RPC method and returns the raw validated <see cref="AcpRpcResponseEnvelope"/>.
    /// </summary>
    public async Task<AcpRpcResponseEnvelope> CallRawAsync<TParams>(
        string method,
        TParams? parameters,
        JsonTypeInfo<TParams>? paramsTypeInfo,
        CancellationToken cancellationToken = default,
        TimeSpan? timeoutOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        IAcpTransport transport = EnsureConnectedTransport();

        uint streamId = AllocateOddStreamId();
        var pending = new PendingCall(method, isStream: false);
        _pendingCalls[streamId] = pending;

        try
        {
            byte[] payload = SerializeRpcRequest(method, parameters, paramsTypeInfo);
            await transport.WriteFrameAsync(new AcpFrame(AcpFrameType.RpcRequest, streamId, payload), cancellationToken)
                .ConfigureAwait(false);
            TouchActivity();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            TimeSpan effectiveTimeout = timeoutOverride ?? _options.RpcTimeout;
            if (effectiveTimeout > TimeSpan.Zero && effectiveTimeout != Timeout.InfiniteTimeSpan)
            {
                timeoutCts.CancelAfter(effectiveTimeout);
            }

            AcpRpcResponseEnvelope response = await pending.ResponseTcs.Task
                .WaitAsync(timeoutCts.Token)
                .ConfigureAwait(false);

            ThrowIfRpcError(method, response);
            return response;
        }
        finally
        {
            _pendingCalls.TryRemove(streamId, out _);
        }
    }

    /// <summary>
    /// Opens a streaming ACP v2 RPC (such as <c>logs.tail</c> or <c>vault.export</c>).
    /// </summary>
    public async Task<AcpStreamCall> OpenStreamAsync<TParams>(
        string method,
        TParams? parameters,
        JsonTypeInfo<TParams>? paramsTypeInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        IAcpTransport transport = EnsureConnectedTransport();

        uint streamId = AllocateOddStreamId();
        var pending = new PendingCall(
            method,
            isStream: true,
            logsStreamCapacity: LogsStreamChannelCapacity,
            onStreamChunkDropped: () => Interlocked.Increment(ref _droppedStreamChunks));
        _pendingCalls[streamId] = pending;

        try
        {
            byte[] payload = SerializeRpcRequest(method, parameters, paramsTypeInfo);
            await transport.WriteFrameAsync(new AcpFrame(AcpFrameType.RpcRequest, streamId, payload), cancellationToken)
                .ConfigureAwait(false);
            TouchActivity();

            return new AcpStreamCall(this, streamId, pending.StreamChannel!.Reader, pending.ResponseTcs.Task, () => pending.DroppedChunks);
        }
        catch
        {
            _pendingCalls.TryRemove(streamId, out _);
            pending.StreamChannel?.Writer.TryComplete();
            throw;
        }
    }

    /// <summary>
    /// Convenience <see cref="IAsyncEnumerable{T}"/> wrapper for streaming RPCs that sends
    /// <see cref="AcpFrameType.CancelStream"/> automatically when <paramref name="cancellationToken"/> fires.
    /// </summary>
    public async IAsyncEnumerable<ReadOnlyMemory<byte>> CallStreamAsync<TParams>(
        string method,
        TParams? parameters,
        JsonTypeInfo<TParams>? paramsTypeInfo,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using AcpStreamCall stream = await OpenStreamAsync(method, parameters, paramsTypeInfo, cancellationToken)
            .ConfigureAwait(false);

        await foreach (ReadOnlyMemory<byte> chunk in stream.ReadChunksAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return chunk;
        }
    }

    /// <summary>
    /// Sends an explicit <c>Ping</c> frame and waits for the matching <c>Pong</c> echo.
    /// </summary>
    public async Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default)
    {
        IAcpTransport transport = EnsureConnectedTransport();
        byte[] nonce = new byte[16];
        long startTick = Environment.TickCount64;
        long sequence = Interlocked.Increment(ref _pingSequence);
        BinaryPrimitives.WriteInt64LittleEndian(nonce.AsSpan(0, 8), startTick);
        BinaryPrimitives.WriteInt64LittleEndian(nonce.AsSpan(8, 8), sequence);
        string nonceKey = Convert.ToHexString(nonce);

        var pongTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingPongs[nonceKey] = pongTcs;

        try
        {
            await transport.WriteFrameAsync(new AcpFrame(AcpFrameType.Ping, 0, nonce), cancellationToken)
                .ConfigureAwait(false);
            TouchActivity();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
            timeoutCts.CancelAfter(_options.KeepAliveTimeout);

            string echoedKey = await pongTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!string.Equals(echoedKey, nonceKey, StringComparison.Ordinal))
            {
                throw new AcpProtocolException("acp_pong_mismatch", "Received Pong payload did not match Ping payload.");
            }

            long elapsedMs = Math.Max(0, Environment.TickCount64 - startTick);
            return TimeSpan.FromMilliseconds(elapsedMs);
        }
        finally
        {
            _pendingPongs.TryRemove(new KeyValuePair<string, TaskCompletionSource<string>>(nonceKey, pongTcs));
        }
    }

    /// <summary>
    /// Subscribes to one or more <c>EventPush</c> topics. Active topics are automatically re-subscribed on reconnect.
    /// </summary>
    public async Task<EventsSubscriptionResponse> SubscribeEventsAsync(
        IEnumerable<string> topics,
        CancellationToken cancellationToken = default)
    {
        List<string> list = topics.Where(static t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count == 0)
        {
            return new EventsSubscriptionResponse { Subscribed = GetSubscribedTopicsSnapshot() };
        }

        _ = EnsureConnectedTransport();

        List<string> missing;
        lock (_subscriptionLock)
        {
            missing = new List<string>(list.Count);
            foreach (string topic in list)
            {
                if (!_activeTransportSubscribedTopics.Contains(topic))
                {
                    missing.Add(topic);
                }
            }

            if (missing.Count == 0)
            {
                return new EventsSubscriptionResponse { Subscribed = [.. _subscribedTopics] };
            }
        }

        EventsSubscriptionResponse response = await CallAsync(
                AcpMethods.EventsSubscribe,
                new EventsSubscriptionRequest { Topics = missing },
                AcpJsonContext.Default.EventsSubscriptionRequest,
                AcpJsonContext.Default.EventsSubscriptionResponse,
                cancellationToken)
            .ConfigureAwait(false);

        lock (_subscriptionLock)
        {
            foreach (string topic in missing)
            {
                _subscribedTopics.Add(topic);
                _activeTransportSubscribedTopics.Add(topic);
            }
        }

        return response;
    }

    /// <summary>
    /// Unsubscribes from one or more <c>EventPush</c> topics.
    /// </summary>
    public async Task<EventsSubscriptionResponse> UnsubscribeEventsAsync(
        IEnumerable<string> topics,
        CancellationToken cancellationToken = default)
    {
        List<string> list = topics.Where(static t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count == 0)
        {
            return new EventsSubscriptionResponse { Subscribed = GetSubscribedTopicsSnapshot() };
        }

        lock (_subscriptionLock)
        {
            foreach (string topic in list)
            {
                _subscribedTopics.Remove(topic);
                _activeTransportSubscribedTopics.Remove(topic);
            }
        }

        return await CallAsync(
                AcpMethods.EventsUnsubscribe,
                new EventsSubscriptionRequest { Topics = list },
                AcpJsonContext.Default.EventsSubscriptionRequest,
                AcpJsonContext.Default.EventsSubscriptionResponse,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Registers an in-process listener for a specific <c>EventPush</c> topic (or <c>"*"</c> for all topics).
    /// </summary>
    public IDisposable OnEvent(string topic, Action<AcpEventPushEnvelope> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentNullException.ThrowIfNull(handler);

        var entry = (topic, handler);
        lock (_subscriptionLock)
        {
            _eventHandlers.Add(entry);
        }

        return new EventSubscriptionDisposable(this, entry);
    }

    internal async ValueTask SendCancelStreamAsync(uint streamId, CancellationToken cancellationToken = default)
    {
        IAcpTransport? transport = _transport;
        if (transport is null || !transport.IsConnected)
        {
            return;
        }

        try
        {
            await transport.WriteFrameAsync(
                    new AcpFrame(AcpFrameType.CancelStream, streamId, EmptyJsonObjectBytes),
                    cancellationToken)
                .ConfigureAwait(false);
            TouchActivity();
        }
        catch
        {
            // Ignore write errors if connection already dropped.
        }
    }

    private async Task ReadLoopAsync(IAcpTransport transport, CancellationToken ct)
    {
        Exception? disconnectReason = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                AcpFrame? maybeFrame = await transport.ReadFrameAsync(ct).ConfigureAwait(false);
                if (maybeFrame is null)
                {
                    disconnectReason = new AcpDisconnectedException("ACP server closed the connection.");
                    break;
                }

                TouchActivity();
                await DispatchInboundFrameAsync(transport, maybeFrame.Value, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            disconnectReason = ex;
        }

        if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        FailAllPending(disconnectReason ?? new AcpDisconnectedException("ACP connection lost."));
        await HandleUnexpectedDisconnectAsync(transport).ConfigureAwait(false);
    }

    private async Task DispatchInboundFrameAsync(IAcpTransport transport, AcpFrame frame, CancellationToken ct)
    {
        switch (frame.Type)
        {
            case AcpFrameType.RpcResponse:
                HandleRpcResponse(frame);
                break;

            case AcpFrameType.StreamChunk:
                if (_pendingCalls.TryGetValue(frame.StreamId, out PendingCall? streamCall) &&
                    streamCall.StreamChannel is not null)
                {
                    streamCall.StreamChannel.Writer.TryWrite(frame.Payload);
                }
                break;

            case AcpFrameType.EventPush:
                HandleEventPush(frame);
                break;

            case AcpFrameType.Ping:
                await transport.WriteFrameAsync(new AcpFrame(AcpFrameType.Pong, 0, frame.Payload), ct)
                    .ConfigureAwait(false);
                TouchActivity();
                break;

            case AcpFrameType.Pong:
                string pongKey = Convert.ToHexString(frame.Payload.Span);
                if (_pendingPongs.TryRemove(pongKey, out TaskCompletionSource<string>? waiter))
                {
                    waiter.TrySetResult(pongKey);
                }
                break;
        }
    }

    private void HandleRpcResponse(AcpFrame frame)
    {
        if (!_pendingCalls.TryRemove(frame.StreamId, out PendingCall? pending))
        {
            return;
        }

        try
        {
            AcpRpcResponseEnvelope envelope = JsonSerializer.Deserialize(
                frame.Payload.Span,
                AcpJsonContext.Default.AcpRpcResponseEnvelope)
                ?? throw new AcpProtocolException("acp_invalid_rpc_response", "RpcResponse JSON payload was null.");

            if (!envelope.Ok)
            {
                var rpcEx = CreateRpcException(pending.Method, envelope.Error);
                pending.StreamChannel?.Writer.TryComplete(rpcEx);
            }
            else
            {
                pending.StreamChannel?.Writer.TryComplete();
            }

            pending.ResponseTcs.TrySetResult(envelope);
        }
        catch (Exception ex)
        {
            pending.StreamChannel?.Writer.TryComplete(ex);
            pending.ResponseTcs.TrySetException(ex);
        }
    }

    private void HandleEventPush(AcpFrame frame)
    {
        AcpEventPushEnvelope? evt;
        try
        {
            evt = JsonSerializer.Deserialize(frame.Payload.Span, AcpJsonContext.Default.AcpEventPushEnvelope);
        }
        catch
        {
            return;
        }

        if (evt is null)
        {
            return;
        }

        try
        {
            EventReceived?.Invoke(evt);
        }
        catch
        {
            // Subscriber exceptions must not break the protocol read loop.
        }

        List<Action<AcpEventPushEnvelope>>? matched = null;
        lock (_subscriptionLock)
        {
            foreach ((string topic, Action<AcpEventPushEnvelope> handler) in _eventHandlers)
            {
                if (topic == "*" || string.Equals(topic, evt.Topic, StringComparison.Ordinal))
                {
                    matched ??= [];
                    matched.Add(handler);
                }
            }
        }

        if (matched is not null)
        {
            foreach (Action<AcpEventPushEnvelope> handler in matched)
            {
                try
                {
                    handler(evt);
                }
                catch
                {
                    // Subscriber exceptions must not break the protocol read loop.
                }
            }
        }
    }

    private async Task KeepAliveLoopAsync(IAcpTransport transport, CancellationToken ct)
    {
        if (_options.KeepAliveIdleInterval <= TimeSpan.Zero ||
            _options.KeepAliveIdleInterval == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        long idleIntervalMs = Math.Max(1, (long)_options.KeepAliveIdleInterval.TotalMilliseconds);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                long idleMs = Environment.TickCount64 - Volatile.Read(ref _lastActivityTick);
                long remainingMs = idleIntervalMs - idleMs;
                if (remainingMs > 0)
                {
                    long delayMs = idleIntervalMs >= 100
                        ? Math.Max(100, remainingMs)
                        : remainingMs;
                    await Task.Delay(TimeSpan.FromMilliseconds(delayMs), ct).ConfigureAwait(false);
                    Interlocked.Increment(ref _keepAliveLoopIterations);

                    if (!ReferenceEquals(_transport, transport) || !transport.IsConnected)
                    {
                        return;
                    }

                    idleMs = Environment.TickCount64 - Volatile.Read(ref _lastActivityTick);
                    if (idleMs < idleIntervalMs)
                    {
                        continue;
                    }
                }
                else if (!ReferenceEquals(_transport, transport) || !transport.IsConnected)
                {
                    return;
                }

                try
                {
                    await PingAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch
                {
                    await transport.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private async Task HandleUnexpectedDisconnectAsync(IAcpTransport droppedTransport)
    {
        CancellationTokenSource? oldCts = Interlocked.Exchange(ref _sessionCts, null);
        if (oldCts is not null)
        {
            try
            {
                await oldCts.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancel errors.
            }

            oldCts.Dispose();
        }

        if (ReferenceEquals(_transport, droppedTransport))
        {
            _transport = null;
        }

        await droppedTransport.DisposeAsync().ConfigureAwait(false);

        if (!_options.AutoReconnect || Volatile.Read(ref _disposed) != 0)
        {
            SetState(AcpConnectionState.Disconnected);
            return;
        }

        if (Interlocked.CompareExchange(ref _reconnecting, 1, 0) == 0)
        {
            _reconnectTask = Task.Run(ReconnectLoopAsync);
        }
    }

    private async Task ReconnectLoopAsync()
    {
        CancellationToken disposeCt = _disposeCts.Token;
        bool stoppedOnAuth = false;
        bool ownsReconnectFlag = true;

        try
        {
            while (Volatile.Read(ref _disposed) == 0 && !disposeCt.IsCancellationRequested)
            {
                SetState(AcpConnectionState.Reconnecting);

                IReadOnlyList<TimeSpan> delays = _options.ReconnectDelays.Count > 0
                    ? _options.ReconnectDelays
                    : AcpSessionOptions.DefaultReconnectDelays;

                int attempt = 0;
                bool reconnected = false;
                while (Volatile.Read(ref _disposed) == 0 && !disposeCt.IsCancellationRequested)
                {
                    TimeSpan delay = delays[Math.Min(attempt, delays.Count - 1)];
                    attempt++;

                    try
                    {
                        await Task.Delay(delay, disposeCt).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    if (Volatile.Read(ref _disposed) != 0 || disposeCt.IsCancellationRequested)
                    {
                        return;
                    }

                    try
                    {
                        await _lifecycleLock.WaitAsync(disposeCt).ConfigureAwait(false);
                        try
                        {
                            if (Volatile.Read(ref _disposed) != 0 || disposeCt.IsCancellationRequested)
                            {
                                return;
                            }

                            if (_state == AcpConnectionState.Connected && _transport is { IsConnected: true })
                            {
                                // A manual ConnectAsync already restored a live session; exit without replacing it.
                                return;
                            }

                            await ConnectCoreAsync(isReconnect: true, disposeCt).ConfigureAwait(false);
                        }
                        finally
                        {
                            _lifecycleLock.Release();
                        }

                        // Automatically restore previously subscribed topics.
                        List<string> topics = GetSubscribedTopicsSnapshot();
                        if (topics.Count > 0)
                        {
                            await CallAsync(
                                    AcpMethods.EventsSubscribe,
                                    new EventsSubscriptionRequest { Topics = topics },
                                    AcpJsonContext.Default.EventsSubscriptionRequest,
                                    AcpJsonContext.Default.EventsSubscriptionResponse,
                                    disposeCt)
                                .ConfigureAwait(false);

                            lock (_subscriptionLock)
                            {
                                foreach (string topic in topics)
                                {
                                    _activeTransportSubscribedTopics.Add(topic);
                                }
                            }
                        }

                        Reconnected?.Invoke();
                        reconnected = true;
                        break;
                    }
                    catch (OperationCanceledException) when (disposeCt.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
                    {
                        return;
                    }
                    catch (AcpAuthenticationException authEx)
                    {
                        stoppedOnAuth = true;
                        SetState(AcpConnectionState.Disconnected);
                        ReconnectFailed?.Invoke(authEx);
                        return;
                    }
                    catch
                    {
                        // Continue exponential backoff until reconnected or disposed.
                    }
                }

                if (!reconnected)
                {
                    return;
                }

                // Release single-flight flag and double-check that the newly established transport did not
                // already drop while we were finishing resubscription/notification.
                ownsReconnectFlag = false;
                Volatile.Write(ref _reconnecting, 0);
                if (stoppedOnAuth
                    || !_options.AutoReconnect
                    || Volatile.Read(ref _disposed) != 0
                    || disposeCt.IsCancellationRequested
                    || _transport is not null)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _reconnecting, 1, 0) != 0)
                {
                    return;
                }

                ownsReconnectFlag = true;
            }
        }
        finally
        {
            if (ownsReconnectFlag)
            {
                Volatile.Write(ref _reconnecting, 0);
            }
        }
    }

    private void FailAllPending(Exception exception)
    {
        foreach (KeyValuePair<string, TaskCompletionSource<string>> pair in _pendingPongs)
        {
            if (_pendingPongs.TryRemove(pair.Key, out TaskCompletionSource<string>? pongWaiter))
            {
                pongWaiter.TrySetException(exception);
            }
        }

        foreach (KeyValuePair<uint, PendingCall> pair in _pendingCalls)
        {
            if (_pendingCalls.TryRemove(pair.Key, out PendingCall? pending))
            {
                pending.StreamChannel?.Writer.TryComplete(exception);
                pending.ResponseTcs.TrySetException(exception);
            }
        }
    }

    private IAcpTransport EnsureConnectedTransport()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        IAcpTransport? transport = _transport;
        if (transport is null || !transport.IsConnected || _state != AcpConnectionState.Connected)
        {
            throw new AcpDisconnectedException("ACP session is not connected.");
        }

        return transport;
    }

    private uint AllocateOddStreamId()
    {
        while (true)
        {
            long next = Interlocked.Add(ref _nextStreamId, 2);
            uint candidate = unchecked((uint)next);
            if (candidate == 0 || (candidate & 1u) == 0)
            {
                Interlocked.Exchange(ref _nextStreamId, 1);
                candidate = 1;
            }

            if (!_pendingCalls.ContainsKey(candidate))
            {
                return candidate;
            }
        }
    }

    private static byte[] SerializeRpcRequest<TParams>(
        string method,
        TParams? parameters,
        JsonTypeInfo<TParams>? paramsTypeInfo)
    {
        JsonElement? paramsElement = null;
        if (parameters is not null && paramsTypeInfo is not null)
        {
            paramsElement = JsonSerializer.SerializeToElement(parameters, paramsTypeInfo);
        }

        var envelope = new AcpRpcRequestEnvelope
        {
            Method = method,
            Params = paramsElement,
        };

        return JsonSerializer.SerializeToUtf8Bytes(envelope, AcpJsonContext.Default.AcpRpcRequestEnvelope);
    }

    private static void ThrowIfRpcError(string method, AcpRpcResponseEnvelope response)
    {
        if (!response.Ok)
        {
            throw CreateRpcException(method, response.Error);
        }
    }

    private static AcpRpcException CreateRpcException(string method, AcpErrorPayload? error)
    {
        int status = error?.Status is > 0 ? error.Status : 500;
        string code = !string.IsNullOrWhiteSpace(error?.Code) ? error.Code : "acp_rpc_error";
        string message = !string.IsNullOrWhiteSpace(error?.Message)
            ? error.Message
            : $"RPC method '{method}' failed.";
        return new AcpRpcException(method, status, code, message);
    }

    private List<string> GetSubscribedTopicsSnapshot()
    {
        lock (_subscriptionLock)
        {
            return [.. _subscribedTopics];
        }
    }

    private void RemoveEventHandler((string Topic, Action<AcpEventPushEnvelope> Handler) entry)
    {
        lock (_subscriptionLock)
        {
            _eventHandlers.Remove(entry);
        }
    }

    private void TouchActivity()
    {
        Volatile.Write(ref _lastActivityTick, Environment.TickCount64);
    }

    private void SetState(AcpConnectionState next)
    {
        if (Volatile.Read(ref _disposed) != 0 && next != AcpConnectionState.Closed)
        {
            return;
        }

        if (_state == next)
        {
            return;
        }

        _state = next;
        StateChanged?.Invoke(next);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        SetState(AcpConnectionState.Closed);

        try
        {
            await _disposeCts.CancelAsync().ConfigureAwait(false);
        }
        catch
        {
            // Best-effort cancellation during dispose.
        }

        CancellationTokenSource? sessionCts = Interlocked.Exchange(ref _sessionCts, null);
        if (sessionCts is not null)
        {
            try
            {
                await sessionCts.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort cancellation during dispose.
            }
        }

        IAcpTransport? transport = Interlocked.Exchange(ref _transport, null);
        if (transport is not null)
        {
            await transport.DisposeAsync().ConfigureAwait(false);
        }

        FailAllPending(new AcpDisconnectedException("ACP session client disposed."));

        if (_readLoopTask is not null)
        {
            try { await _readLoopTask.ConfigureAwait(false); } catch { }
        }

        if (_keepAliveTask is not null)
        {
            try { await _keepAliveTask.ConfigureAwait(false); } catch { }
        }

        if (_reconnectTask is not null)
        {
            try { await _reconnectTask.ConfigureAwait(false); } catch { }
        }

        sessionCts?.Dispose();
        _disposeCts.Dispose();
        _lifecycleLock.Dispose();
    }

    private sealed class EventSubscriptionDisposable : IDisposable
    {
        private AcpSessionClient? _owner;
        private readonly (string Topic, Action<AcpEventPushEnvelope> Handler) _entry;

        public EventSubscriptionDisposable(
            AcpSessionClient owner,
            (string Topic, Action<AcpEventPushEnvelope> Handler) entry)
        {
            _owner = owner;
            _entry = entry;
        }

        public void Dispose()
        {
            AcpSessionClient? owner = Interlocked.Exchange(ref _owner, null);
            owner?.RemoveEventHandler(_entry);
        }
    }
}
