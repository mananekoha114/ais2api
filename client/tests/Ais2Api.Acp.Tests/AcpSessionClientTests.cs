// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.IO.Pipes;
using System.IO.Pipelines;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Xunit;

namespace Ais2Api.Acp.Tests;

public sealed class AcpSessionClientTests
{
    [Fact]
    public async Task LocalIpcHandshake_ConcurrentOutOfOrderRpc_AndPingPong()
    {
        (DuplexPipeAcpTransport clientTransport, DuplexPipeAcpTransport serverTransport) =
            DuplexPipeAcpTransport.CreatePair("ipc");
        await serverTransport.ConnectAsync();

        var receivedStreamIds = new ConcurrentBag<uint>();
        var serverDone = Task.Run(async () =>
        {
            // 1. Hello -> HelloAck (IPC passwordless)
            AcpFrame? hello = await serverTransport.ReadFrameAsync();
            Assert.NotNull(hello);
            Assert.Equal(AcpFrameType.Hello, hello.Value.Type);
            Assert.Equal(0u, hello.Value.StreamId);

            await SendJsonAsync(
                serverTransport,
                AcpFrameType.HelloAck,
                0,
                new AcpHelloAckPayload
                {
                    Version = 2,
                    ServerVersion = "0.2.0",
                    Transport = "ipc",
                    AuthRequired = false,
                    Authenticated = true,
                    LocalOwner = true,
                    Capabilities = ["domain", "events", "logs.tail", "queue", "vault", "browser.recycle", "zero_http_admin"],
                },
                AcpJsonContext.Default.AcpHelloAckPayload);

            // 2. Read 3 concurrent RPC requests and answer in reverse order (5, 3, 1)!
            var requests = new List<(uint StreamId, AcpRpcRequestEnvelope Envelope)>();
            for (int i = 0; i < 3; i++)
            {
                AcpFrame? frame = await serverTransport.ReadFrameAsync();
                Assert.NotNull(frame);
                Assert.Equal(AcpFrameType.RpcRequest, frame.Value.Type);
                Assert.True((frame.Value.StreamId & 1u) == 1u);
                receivedStreamIds.Add(frame.Value.StreamId);
                AcpRpcRequestEnvelope env = JsonSerializer.Deserialize(
                    frame.Value.Payload.Span,
                    AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
                requests.Add((frame.Value.StreamId, env));
            }

            requests.Reverse();
            foreach ((uint streamId, AcpRpcRequestEnvelope env) in requests)
            {
                JsonElement data = JsonSerializer.SerializeToElement(
                    new VersionDto { Version = $"resp-{env.Method}-{streamId}" },
                    AcpJsonContext.Default.VersionDto);
                await SendJsonAsync(
                    serverTransport,
                    AcpFrameType.RpcResponse,
                    streamId,
                    new AcpRpcResponseEnvelope { Ok = true, Data = data },
                    AcpJsonContext.Default.AcpRpcResponseEnvelope);
            }

            // 3. Handle explicit Ping -> echo Pong
            AcpFrame? ping = await serverTransport.ReadFrameAsync();
            Assert.NotNull(ping);
            Assert.Equal(AcpFrameType.Ping, ping.Value.Type);
            await serverTransport.WriteFrameAsync(new AcpFrame(AcpFrameType.Pong, 0, ping.Value.Payload));

            // 4. Server-initiated Ping -> verify client echoes Pong
            byte[] serverPingBody = "srv-ping"u8.ToArray();
            await serverTransport.WriteFrameAsync(new AcpFrame(AcpFrameType.Ping, 0, serverPingBody));
            AcpFrame? clientPong = await serverTransport.ReadFrameAsync();
            Assert.NotNull(clientPong);
            Assert.Equal(AcpFrameType.Pong, clientPong.Value.Type);
            Assert.Equal(serverPingBody, clientPong.Value.Payload.ToArray());
        });

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientTransport,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

        await client.ConnectAsync();
        Assert.Equal(AcpConnectionState.Connected, client.State);
        Assert.True(client.IsAuthenticated);
        Assert.True(client.ServerInfo!.LocalOwner);

        Task<VersionDto> t1 = client.CallAsync("m1", AcpJsonContext.Default.VersionDto);
        Task<VersionDto> t2 = client.CallAsync("m2", AcpJsonContext.Default.VersionDto);
        Task<VersionDto> t3 = client.CallAsync("m3", AcpJsonContext.Default.VersionDto);
        VersionDto[] results = await Task.WhenAll(t1, t2, t3);

        Assert.StartsWith("resp-m1-", results[0].Version);
        Assert.StartsWith("resp-m2-", results[1].Version);
        Assert.StartsWith("resp-m3-", results[2].Version);
        Assert.Equal(3, receivedStreamIds.Distinct().Count());
        Assert.All(receivedStreamIds, id => Assert.True((id & 1u) == 1u));

        TimeSpan rtt = await client.PingAsync();
        Assert.True(rtt >= TimeSpan.Zero);

        await serverDone.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task RemoteWssHandshake_VerifiesHmacChallengeAndRejectsInvalidKey()
    {
        const string expectedKey = "StrongRemoteAdminKey!2026";
        const string serverNonce = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const long serverTime = 1764345600L;

        // 1. Valid key succeeds and surfaces password_change_required.
        (DuplexPipeAcpTransport c1, DuplexPipeAcpTransport s1) = DuplexPipeAcpTransport.CreatePair("ws");
        await s1.ConnectAsync();
        Task srv1 = RunAuthServerAsync(s1, expectedKey, serverNonce, serverTime, passwordChangeRequired: true);

        await using (var client1 = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => c1,
            AdminKey = expectedKey,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        }))
        {
            await client1.ConnectAsync();
            Assert.True(client1.IsAuthenticated);
            Assert.True(client1.PasswordChangeRequired);
            await srv1.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // 2. Wrong key fails with AcpAuthenticationException.
        (DuplexPipeAcpTransport c2, DuplexPipeAcpTransport s2) = DuplexPipeAcpTransport.CreatePair("ws");
        await s2.ConnectAsync();
        Task srv2 = RunAuthServerAsync(s2, expectedKey, serverNonce, serverTime, passwordChangeRequired: false);

        await using var client2 = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => c2,
            AdminKey = "wrong-password-123",
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

        AcpAuthenticationException ex = await Assert.ThrowsAsync<AcpAuthenticationException>(() => client2.ConnectAsync());
        Assert.Equal(401, ex.Status);
        Assert.Equal("acp_auth_failed", ex.Code);
        await srv2.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StreamChunk_AndCancelStream_TransmitsCancelFrameWithMatchingStreamId()
    {
        (DuplexPipeAcpTransport clientTransport, DuplexPipeAcpTransport serverTransport) =
            DuplexPipeAcpTransport.CreatePair("ipc");
        await serverTransport.ConnectAsync();

        uint observedCancelStreamId = 0;
        Task serverTask = Task.Run(async () =>
        {
            await CompleteIpcHandshakeAsync(serverTransport);

            AcpFrame? req = await serverTransport.ReadFrameAsync();
            Assert.NotNull(req);
            uint sid = req.Value.StreamId;

            await serverTransport.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, sid, "{\"line\":1}"u8.ToArray()));
            await serverTransport.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, sid, "{\"line\":2}"u8.ToArray()));

            AcpFrame? cancel = await serverTransport.ReadFrameAsync();
            Assert.NotNull(cancel);
            Assert.Equal(AcpFrameType.CancelStream, cancel.Value.Type);
            observedCancelStreamId = cancel.Value.StreamId;
            Assert.Equal(sid, observedCancelStreamId);

            JsonElement data = JsonSerializer.SerializeToElement(
                new AcpCancelStreamResult { Cancelled = true },
                AcpJsonContext.Default.AcpCancelStreamResult);
            await SendJsonAsync(
                serverTransport,
                AcpFrameType.RpcResponse,
                sid,
                new AcpRpcResponseEnvelope { Ok = true, Data = data },
                AcpJsonContext.Default.AcpRpcResponseEnvelope);
        });

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientTransport,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });
        await client.ConnectAsync();

        await using AcpStreamCall stream = await client.TailLogsAsync(new LogsTailRequest { Source = "journal" });
        using var cts = new CancellationTokenSource();
        var chunks = new List<string>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (ReadOnlyMemory<byte> chunk in stream.ReadChunksAsync(cts.Token))
            {
                chunks.Add(Encoding.UTF8.GetString(chunk.Span));
                if (chunks.Count == 2)
                {
                    cts.Cancel();
                }
            }
        });

        AcpRpcResponseEnvelope finalResponse = await stream.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["{\"line\":1}", "{\"line\":2}"], chunks);
        Assert.Equal(stream.StreamId, observedCancelStreamId);
        Assert.True(finalResponse.Ok);
        Assert.True(finalResponse.Data!.Value.GetProperty("cancelled").GetBoolean());
    }

    [Fact]
    public async Task AutoReconnect_RestoresSubscribedEventTopicsAndDeliversEventPush()
    {
        int connectionAttempt = 0;
        var reconnectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventReceivedTcs = new TaskCompletionSource<AcpEventPushEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string>? resubscribedTopics = null;

        DuplexPipeAcpTransport? firstServer = null;
        var secondServerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        IAcpTransport Factory()
        {
            int attempt = Interlocked.Increment(ref connectionAttempt);
            (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
            serverT.ConnectAsync().GetAwaiter().GetResult();

            if (attempt == 1)
            {
                firstServer = serverT;
                _ = Task.Run(async () =>
                {
                    await CompleteIpcHandshakeAsync(serverT);
                    AcpFrame? subReq = await serverT.ReadFrameAsync();
                    JsonElement data = JsonSerializer.SerializeToElement(
                        new EventsSubscriptionResponse { Subscribed = [AcpTopics.RequestLive, AcpTopics.AccountState] },
                        AcpJsonContext.Default.EventsSubscriptionResponse);
                    await SendJsonAsync(
                        serverT,
                        AcpFrameType.RpcResponse,
                        subReq!.Value.StreamId,
                        new AcpRpcResponseEnvelope { Ok = true, Data = data },
                        AcpJsonContext.Default.AcpRpcResponseEnvelope);
                });
            }
            else if (attempt == 2)
            {
                // Simulate transient failure on first reconnect attempt so backoff advances!
                serverT.CloseAsync().GetAwaiter().GetResult();
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    await CompleteIpcHandshakeAsync(serverT);
                    AcpFrame? subReq = await serverT.ReadFrameAsync();
                    AcpRpcRequestEnvelope env = JsonSerializer.Deserialize(
                        subReq!.Value.Payload.Span,
                        AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
                    EventsSubscriptionRequest sub = env.Params!.Value.Deserialize(
                        AcpJsonContext.Default.EventsSubscriptionRequest)!;
                    resubscribedTopics = sub.Topics;

                    JsonElement data = JsonSerializer.SerializeToElement(
                        new EventsSubscriptionResponse { Subscribed = sub.Topics },
                        AcpJsonContext.Default.EventsSubscriptionResponse);
                    await SendJsonAsync(
                        serverT,
                        AcpFrameType.RpcResponse,
                        subReq.Value.StreamId,
                        new AcpRpcResponseEnvelope { Ok = true, Data = data },
                        AcpJsonContext.Default.AcpRpcResponseEnvelope);

                    // Push a live event after re-subscription.
                    await SendJsonAsync(
                        serverT,
                        AcpFrameType.EventPush,
                        0,
                        new AcpEventPushEnvelope
                        {
                            Topic = AcpTopics.RequestLive,
                            Seq = 99,
                            TimestampMs = 1764345600123,
                            Data = JsonDocument.Parse("{\"request_id\":\"live-99\"}").RootElement.Clone(),
                        },
                        AcpJsonContext.Default.AcpEventPushEnvelope);
                    secondServerReady.TrySetResult();
                });
            }

            return clientT;
        }

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = Factory,
            AutoReconnect = true,
            ReconnectDelays = [TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(30)],
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

        client.Reconnected += () => reconnectedTcs.TrySetResult();
        using IDisposable sub = client.OnEvent(AcpTopics.RequestLive, evt => eventReceivedTcs.TrySetResult(evt));

        await client.ConnectAsync();
        EventsSubscriptionResponse initialSub = await client.SubscribeEventsAsync([AcpTopics.RequestLive, AcpTopics.AccountState]);
        Assert.Equal(2, initialSub.Subscribed.Count);

        // Drop first server connection to trigger auto-reconnect.
        await firstServer!.CloseAsync();

        await reconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await secondServerReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        AcpEventPushEnvelope received = await eventReceivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(connectionAttempt >= 3);
        Assert.NotNull(resubscribedTopics);
        Assert.Contains(AcpTopics.RequestLive, resubscribedTopics);
        Assert.Contains(AcpTopics.AccountState, resubscribedTopics);
        Assert.Equal(99, received.Seq);
        Assert.Equal("live-99", received.Data!.Value.GetProperty("request_id").GetString());
    }

    [Fact]
    public async Task RealOsIpcLoopback_NamedPipeOrUnixSocket_CompletesHandshakeAndRpc()
    {
        if (OperatingSystem.IsWindows())
        {
            string pipeName = $"ais2api-acp-test-{Guid.NewGuid():N}";
            string fullEndpoint = $@"\\.\pipe\{pipeName}";

            await using var serverPipe = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);

            Task serverTask = Task.Run(async () =>
            {
                await serverPipe.WaitForConnectionAsync();
                PipeReader reader = PipeReader.Create(serverPipe, new StreamPipeReaderOptions(leaveOpen: true));
                PipeWriter writer = PipeWriter.Create(serverPipe, new StreamPipeWriterOptions(leaveOpen: true));
                await using var srvTransport = new DuplexPipeAcpTransport(reader, writer, "ipc");
                await srvTransport.ConnectAsync();
                await CompleteIpcHandshakeAsync(srvTransport);

                AcpFrame? req = await srvTransport.ReadFrameAsync();
                JsonElement data = JsonSerializer.SerializeToElement(
                    new StatusDto { Running = true, Ready = true, Version = "0.2.0" },
                    AcpJsonContext.Default.StatusDto);
                await SendJsonAsync(
                    srvTransport,
                    AcpFrameType.RpcResponse,
                    req!.Value.StreamId,
                    new AcpRpcResponseEnvelope { Ok = true, Data = data },
                    AcpJsonContext.Default.AcpRpcResponseEnvelope);
            });

            await using var client = new AcpSessionClient(new AcpSessionOptions
            {
                TransportFactory = () => new NamedPipeAcpTransport(string.Empty, TimeSpan.FromSeconds(5), fullEndpoint),
                AutoReconnect = false,
                KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
            });

            await client.ConnectAsync();
            StatusDto status = await client.GetStatusAsync();
            Assert.True(status.Running);
            Assert.Equal("0.2.0", status.Version);
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        else
        {
            string sockPath = Path.Combine(Path.GetTempPath(), $"ais2api-acp-{Guid.NewGuid():N}.sock");
            try
            {
                using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                listener.Bind(new UnixDomainSocketEndPoint(sockPath));
                listener.Listen(1);

                Task serverTask = Task.Run(async () =>
                {
                    using Socket accepted = await listener.AcceptAsync();
                    await using var stream = new NetworkStream(accepted, ownsSocket: false);
                    PipeReader reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
                    PipeWriter writer = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
                    await using var srvTransport = new DuplexPipeAcpTransport(reader, writer, "ipc");
                    await srvTransport.ConnectAsync();
                    await CompleteIpcHandshakeAsync(srvTransport);

                    AcpFrame? req = await srvTransport.ReadFrameAsync();
                    JsonElement data = JsonSerializer.SerializeToElement(
                        new StatusDto { Running = true, Ready = true, Version = "0.2.0" },
                        AcpJsonContext.Default.StatusDto);
                    await SendJsonAsync(
                        srvTransport,
                        AcpFrameType.RpcResponse,
                        req!.Value.StreamId,
                        new AcpRpcResponseEnvelope { Ok = true, Data = data },
                        AcpJsonContext.Default.AcpRpcResponseEnvelope);
                });

                await using var client = new AcpSessionClient(new AcpSessionOptions
                {
                    TransportFactory = () => new UnixSocketAcpTransport(string.Empty, TimeSpan.FromSeconds(5), sockPath),
                    AutoReconnect = false,
                    KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
                });

                await client.ConnectAsync();
                StatusDto status = await client.GetStatusAsync();
                Assert.True(status.Running);
                await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                if (File.Exists(sockPath))
                {
                    File.Delete(sockPath);
                }
            }
        }
    }

    private static async Task CompleteIpcHandshakeAsync(IAcpTransport server)
    {
        AcpFrame? hello = await server.ReadFrameAsync();
        Assert.NotNull(hello);
        Assert.Equal(AcpFrameType.Hello, hello.Value.Type);

        await SendJsonAsync(
            server,
            AcpFrameType.HelloAck,
            0,
            new AcpHelloAckPayload
            {
                Version = 2,
                ServerVersion = "0.2.0",
                Transport = "ipc",
                AuthRequired = false,
                Authenticated = true,
                LocalOwner = true,
                Capabilities = ["domain", "events", "logs.tail", "queue", "vault", "browser.recycle"],
            },
            AcpJsonContext.Default.AcpHelloAckPayload);
    }

    private static async Task RunAuthServerAsync(
        IAcpTransport server,
        string expectedAdminKey,
        string serverNonce,
        long serverTime,
        bool passwordChangeRequired)
    {
        AcpFrame? helloFrame = await server.ReadFrameAsync();
        AcpHelloPayload hello = JsonSerializer.Deserialize(
            helloFrame!.Value.Payload.Span,
            AcpJsonContext.Default.AcpHelloPayload)!;

        await SendJsonAsync(
            server,
            AcpFrameType.HelloAck,
            0,
            new AcpHelloAckPayload
            {
                Version = 2,
                ServerVersion = "0.2.0",
                Transport = "ws",
                AuthRequired = true,
                Authenticated = false,
                LocalOwner = false,
                ServerNonce = serverNonce,
                ServerTime = serverTime,
                PasswordChangeRequired = passwordChangeRequired,
                Capabilities = ["domain", "events", "logs.tail", "queue", "vault", "browser.recycle"],
            },
            AcpJsonContext.Default.AcpHelloAckPayload);

        AcpFrame? authFrame = await server.ReadFrameAsync();
        AcpAuthPayload auth = JsonSerializer.Deserialize(
            authFrame!.Value.Payload.Span,
            AcpJsonContext.Default.AcpAuthPayload)!;

        bool valid = AcpHmacAuth.VerifyHmacHex(expectedAdminKey, serverNonce, serverTime, hello.ClientNonce, auth.Hmac);
        if (valid)
        {
            await SendJsonAsync(
                server,
                AcpFrameType.AuthAck,
                0,
                new AcpAuthAckPayload
                {
                    Ok = true,
                    Authenticated = true,
                    PasswordChangeRequired = passwordChangeRequired,
                },
                AcpJsonContext.Default.AcpAuthAckPayload);
        }
        else
        {
            await SendJsonAsync(
                server,
                AcpFrameType.AuthAck,
                0,
                new AcpAuthAckPayload
                {
                    Ok = false,
                    Authenticated = false,
                    Error = new AcpErrorPayload
                    {
                        Status = 401,
                        Code = "acp_auth_failed",
                        Message = "Invalid HMAC digest.",
                    },
                },
                AcpJsonContext.Default.AcpAuthAckPayload);
            await server.CloseAsync();
        }
    }

    [Fact]
    public async Task DisposeAsync_CancelsPendingReconnectDelayImmediately()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await serverT.ConnectAsync();

        var reconnectingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task serverTask = Task.Run(async () =>
        {
            await CompleteIpcHandshakeAsync(serverT);
        });

        var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientT,
            AutoReconnect = true,
            ReconnectDelays = [TimeSpan.FromSeconds(30)],
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });
        client.StateChanged += state =>
        {
            if (state == AcpConnectionState.Reconnecting)
            {
                reconnectingTcs.TrySetResult();
            }
        };

        await client.ConnectAsync();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));

        // Drop the server connection so ReconnectLoopAsync enters the 30-second Task.Delay.
        await serverT.CloseAsync();
        await reconnectingTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        sw.Stop();

        Assert.Equal(AcpConnectionState.Closed, client.State);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"DisposeAsync took {sw.Elapsed.TotalMilliseconds:F0}ms instead of cancelling immediately.");
    }

    [Fact]
    public async Task ManualConnect_WinsOverBackgroundReconnect_WithoutOverwritingLiveSession()
    {
        int factoryCalls = 0;
        var reconnectingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DuplexPipeAcpTransport? firstServer = null;
        DuplexPipeAcpTransport? secondServer = null;
        var serverTasks = new List<Task>();

        IAcpTransport Factory()
        {
            int call = Interlocked.Increment(ref factoryCalls);
            (DuplexPipeAcpTransport c, DuplexPipeAcpTransport s) = DuplexPipeAcpTransport.CreatePair("ipc");
            s.ConnectAsync().GetAwaiter().GetResult();
            if (call == 1)
            {
                firstServer = s;
            }
            else if (call == 2)
            {
                secondServer = s;
            }

            serverTasks.Add(Task.Run(async () =>
            {
                await CompleteIpcHandshakeAsync(s);
                while (true)
                {
                    AcpFrame? f = await s.ReadFrameAsync();
                    if (f is null)
                    {
                        break;
                    }

                    if (f.Value.Type == AcpFrameType.Ping)
                    {
                        await s.WriteFrameAsync(new AcpFrame(AcpFrameType.Pong, 0, f.Value.Payload));
                    }
                }
            }));
            return c;
        }

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = Factory,
            AutoReconnect = true,
            ReconnectDelays = [TimeSpan.FromMilliseconds(150)],
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });
        client.StateChanged += state =>
        {
            if (state == AcpConnectionState.Reconnecting)
            {
                reconnectingTcs.TrySetResult();
            }
        };

        await client.ConnectAsync();
        await firstServer!.CloseAsync();
        await reconnectingTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Manual ConnectAsync runs before the 150ms auto-reconnect delay elapses.
        await client.ConnectAsync();
        Assert.Equal(AcpConnectionState.Connected, client.State);
        Assert.Equal(2, Volatile.Read(ref factoryCalls));

        // Wait past the background reconnect delay and verify it did NOT create a third transport or replace the live session.
        await Task.Delay(300);
        Assert.Equal(2, Volatile.Read(ref factoryCalls));
        Assert.Equal(AcpConnectionState.Connected, client.State);
        TimeSpan rtt = await client.PingAsync();
        Assert.True(rtt >= TimeSpan.Zero);

        if (secondServer is not null)
        {
            await secondServer.DisposeAsync();
        }
    }

    [Fact]
    public async Task ConcurrentPingAsync_MatchesOutOfOrderPongByUniqueNonce()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await serverT.ConnectAsync();

        const int pingCount = 5;
        Task serverTask = Task.Run(async () =>
        {
            await CompleteIpcHandshakeAsync(serverT);

            var pings = new List<AcpFrame>(pingCount);
            for (int i = 0; i < pingCount; i++)
            {
                AcpFrame? frame = await serverT.ReadFrameAsync();
                Assert.NotNull(frame);
                Assert.Equal(AcpFrameType.Ping, frame.Value.Type);
                pings.Add(frame.Value);
            }

            // Reply in reverse order to ensure each PingAsync matches its own unique nonce.
            for (int i = pings.Count - 1; i >= 0; i--)
            {
                await serverT.WriteFrameAsync(new AcpFrame(AcpFrameType.Pong, 0, pings[i].Payload));
            }
        });

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientT,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

        await client.ConnectAsync();

        Task<TimeSpan>[] tasks = Enumerable.Range(0, pingCount)
            .Select(_ => client.PingAsync())
            .ToArray();

        TimeSpan[] rtts = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(rtts, static rtt => Assert.True(rtt >= TimeSpan.Zero));
        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task WebSocketAcpTransport_CloseAsyncAndDisposeAsync_AreIdempotentAndSafe()
    {
        var transport = new WebSocketAcpTransport(new Uri("ws://127.0.0.1:18451/api/acp/v1"));
        await Task.WhenAll(
            transport.CloseAsync().AsTask(),
            transport.CloseAsync().AsTask(),
            transport.DisposeAsync().AsTask(),
            transport.DisposeAsync().AsTask());

        Assert.False(transport.IsConnected);
        await Assert.ThrowsAsync<AcpDisconnectedException>(() =>
            transport.WriteFrameAsync(new AcpFrame(AcpFrameType.Ping, 0, new byte[] { 1, 2, 3 })).AsTask());
    }

    [Fact]
    public async Task KeepAliveLoop_SleepsRemainingIdleInterval_InsteadOfPollingEverySecond()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await serverT.ConnectAsync();

        int pingCount = 0;
        var firstPingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task serverTask = Task.Run(async () =>
        {
            await CompleteIpcHandshakeAsync(serverT);
            while (true)
            {
                AcpFrame? frame = await serverT.ReadFrameAsync();
                if (frame is null)
                {
                    break;
                }

                if (frame.Value.Type == AcpFrameType.Ping)
                {
                    Interlocked.Increment(ref pingCount);
                    await serverT.WriteFrameAsync(new AcpFrame(AcpFrameType.Pong, 0, frame.Value.Payload));
                    firstPingTcs.TrySetResult();
                }
            }
        });

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientT,
            AutoReconnect = false,
            KeepAliveIdleInterval = TimeSpan.FromMilliseconds(350),
            KeepAliveTimeout = TimeSpan.FromSeconds(2),
        });

        await client.ConnectAsync();
        await firstPingTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(Volatile.Read(ref pingCount) >= 1);
        // Sleeping the remaining idle interval wakes once per idle interval rather than polling at high frequency.
        Assert.InRange(client.KeepAliveLoopIterations, 1, 2);

        await client.DisposeAsync();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        await serverT.DisposeAsync();
    }

    [Fact]
    public async Task SubscribeEventsAsync_DeduplicatesAlreadySubscribedTopics()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await serverT.ConnectAsync();

        var receivedSubscribeBatches = new List<List<string>>();
        Task serverTask = Task.Run(async () =>
        {
            await CompleteIpcHandshakeAsync(serverT);
            while (true)
            {
                AcpFrame? frame = await serverT.ReadFrameAsync();
                if (frame is null)
                {
                    break;
                }

                if (frame.Value.Type == AcpFrameType.RpcRequest)
                {
                    AcpRpcRequestEnvelope req = JsonSerializer.Deserialize(
                        frame.Value.Payload.Span,
                        AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
                    Assert.Equal(AcpMethods.EventsSubscribe, req.Method);
                    EventsSubscriptionRequest subReq = req.Params!.Value.Deserialize(
                        AcpJsonContext.Default.EventsSubscriptionRequest)!;
                    receivedSubscribeBatches.Add(subReq.Topics);

                    var resp = new AcpRpcResponseEnvelope
                    {
                        Ok = true,
                        Data = JsonSerializer.SerializeToElement(
                            new EventsSubscriptionResponse { Subscribed = subReq.Topics },
                            AcpJsonContext.Default.EventsSubscriptionResponse),
                    };
                    await SendJsonAsync(serverT, AcpFrameType.RpcResponse, frame.Value.StreamId, resp, AcpJsonContext.Default.AcpRpcResponseEnvelope);
                }
            }
        });

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientT,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

        await client.ConnectAsync();

        // First call subscribes both topics.
        await client.SubscribeEventsAsync([AcpTopics.ServiceState, AcpTopics.RequestLive]);
        // Duplicate call sends zero RPCs.
        await client.SubscribeEventsAsync([AcpTopics.ServiceState, AcpTopics.RequestLive]);
        // Partial overlap sends only the missing topic.
        await client.SubscribeEventsAsync([AcpTopics.ServiceState, AcpTopics.AccountState]);

        Assert.Equal(2, receivedSubscribeBatches.Count);
        Assert.Equal([AcpTopics.ServiceState, AcpTopics.RequestLive], receivedSubscribeBatches[0]);
        Assert.Equal([AcpTopics.AccountState], receivedSubscribeBatches[1]);

        await client.DisposeAsync();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        await serverT.DisposeAsync();
    }

    [Fact]
    public async Task LogsTailStream_DropsOldestUnderBackpressure_WhileVaultExportStaysLossless()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await serverT.ConnectAsync();

        var logsChunksSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vaultChunksSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task serverTask = Task.Run(async () =>
        {
            await CompleteIpcHandshakeAsync(serverT);
            while (true)
            {
                AcpFrame? frame = await serverT.ReadFrameAsync();
                if (frame is null)
                {
                    break;
                }

                if (frame.Value.Type == AcpFrameType.RpcRequest)
                {
                    AcpRpcRequestEnvelope req = JsonSerializer.Deserialize(
                        frame.Value.Payload.Span,
                        AcpJsonContext.Default.AcpRpcRequestEnvelope)!;

                    if (req.Method is AcpMethods.LogsTail or AcpMethods.VaultExport)
                    {
                        for (int i = 1; i <= 20; i++)
                        {
                            byte[] chunk = Encoding.UTF8.GetBytes($"chunk-{i}");
                            await serverT.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, frame.Value.StreamId, chunk));
                        }

                        var okResp = new AcpRpcResponseEnvelope
                        {
                            Ok = true,
                            Data = JsonSerializer.SerializeToElement(new AcpEmptyParams(), AcpJsonContext.Default.AcpEmptyParams),
                        };
                        await SendJsonAsync(serverT, AcpFrameType.RpcResponse, frame.Value.StreamId, okResp, AcpJsonContext.Default.AcpRpcResponseEnvelope);

                        if (req.Method == AcpMethods.LogsTail)
                        {
                            logsChunksSent.TrySetResult();
                        }
                        else
                        {
                            vaultChunksSent.TrySetResult();
                        }
                    }
                }
                else if (frame.Value.Type == AcpFrameType.Ping)
                {
                    await serverT.WriteFrameAsync(new AcpFrame(AcpFrameType.Pong, 0, frame.Value.Payload));
                }
            }
        });

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientT,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        })
        {
            LogsStreamChannelCapacity = 4,
        };

        await client.ConnectAsync();

        // 1. logs.tail uses bounded drop-oldest channel: 20 chunks into capacity 4 drops 16 oldest without blocking ReadLoopAsync.
        await using AcpStreamCall logsStream = await client.OpenStreamAsync(
            AcpMethods.LogsTail,
            new LogsTailRequest { Source = string.Empty },
            AcpJsonContext.Default.LogsTailRequest);
        await logsChunksSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await logsStream.Completion.WaitAsync(TimeSpan.FromSeconds(5));

        // Prove ReadLoopAsync was never blocked by sending a Ping before reading the logs channel.
        TimeSpan rtt = await client.PingAsync();
        Assert.True(rtt >= TimeSpan.Zero);

        var receivedLogs = new List<string>();
        await foreach (ReadOnlyMemory<byte> chunk in logsStream.ReadChunksAsync())
        {
            receivedLogs.Add(Encoding.UTF8.GetString(chunk.Span));
        }

        Assert.Equal(["chunk-17", "chunk-18", "chunk-19", "chunk-20"], receivedLogs);
        Assert.Equal(16, logsStream.DroppedChunks);
        Assert.Equal(16, client.DroppedStreamChunks);

        // 2. vault.export remains unbounded and lossless (all 20 chunks delivered, 0 dropped).
        await using AcpStreamCall vaultStream = await client.OpenStreamAsync(
            AcpMethods.VaultExport,
            new VaultExportRequest { Passphrase = "test" },
            AcpJsonContext.Default.VaultExportRequest);
        await vaultChunksSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await vaultStream.Completion.WaitAsync(TimeSpan.FromSeconds(5));

        var receivedVault = new List<string>();
        await foreach (ReadOnlyMemory<byte> chunk in vaultStream.ReadChunksAsync())
        {
            receivedVault.Add(Encoding.UTF8.GetString(chunk.Span));
        }

        Assert.Equal(20, receivedVault.Count);
        Assert.Equal("chunk-1", receivedVault[0]);
        Assert.Equal("chunk-20", receivedVault[^1]);
        Assert.Equal(0, vaultStream.DroppedChunks);

        await client.DisposeAsync();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        await serverT.DisposeAsync();
    }

    [Fact]
    public async Task ProxyPoolRpcs_AndAccountProxyUpdate_SendExactParamsAndDecodeResponses()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await serverT.ConnectAsync();
        var recordedCalls = new List<(string Method, string? RawParams)>();

        Task serverTask = Task.Run(async () =>
        {
            await CompleteIpcHandshakeAsync(serverT);
            for (int i = 0; i < 5; i++)
            {
                AcpFrame? frame = await serverT.ReadFrameAsync();
                Assert.NotNull(frame);
                AcpRpcRequestEnvelope req = JsonSerializer.Deserialize(frame.Value.Payload.Span, AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
                recordedCalls.Add((req.Method, req.Params?.GetRawText()));

                AcpRpcResponseEnvelope resp = req.Method switch
                {
                    AcpMethods.ProxiesStatus or AcpMethods.ProxiesCheck => new AcpRpcResponseEnvelope
                    {
                        Ok = true,
                        Data = JsonSerializer.SerializeToElement(
                            new ProxyPoolStatusDto
                            {
                                Enabled = true,
                                FailoverPolicy = "sticky_failover",
                                HealthCheckIntervalSeconds = 300,
                                Proxies =
                                [
                                    new ProxyNodeStatusDto
                                    {
                                        Id = "us-west",
                                        Name = "US West",
                                        UrlRedacted = "socks5://***@us-west.proxy.example.com:1080",
                                        HasCredentials = true,
                                        Enabled = true,
                                        Status = "healthy",
                                        LastLatencyMs = 64,
                                        BoundAccounts = 1,
                                    },
                                ],
                            },
                            AcpJsonContext.Default.ProxyPoolStatusDto),
                    },
                    AcpMethods.AccountsUpdate => new AcpRpcResponseEnvelope
                    {
                        Ok = true,
                        Data = JsonSerializer.SerializeToElement(
                            new AccountDto { Id = "acc-1", Name = "Demo", ProxyId = string.Empty, ProxyPinned = false, ProxyStatus = "unassigned" },
                            AcpJsonContext.Default.AccountDto),
                    },
                    _ => new AcpRpcResponseEnvelope { Ok = true },
                };

                await SendJsonAsync(serverT, AcpFrameType.RpcResponse, frame.Value.StreamId, resp, AcpJsonContext.Default.AcpRpcResponseEnvelope);
            }
        });

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientT,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

        await client.ConnectAsync();

        ProxyPoolStatusDto status = await client.GetProxyPoolStatusAsync();
        Assert.True(status.Enabled);
        Assert.Equal("us-west", Assert.Single(status.Proxies).Id);

        ProxyPoolStatusDto checkedAll = await client.CheckProxiesAsync();
        Assert.Single(checkedAll.Proxies);

        ProxyPoolStatusDto checkedOne = await client.CheckProxiesAsync("us-west");
        Assert.Equal(64L, Assert.Single(checkedOne.Proxies).LastLatencyMs);

        await client.UpdateAccountAsync(new AccountUpdateRequest { Id = "acc-1", Name = "Renamed" });
        await client.UpdateAccountAsync(new AccountUpdateRequest { Id = "acc-1", ProxyId = string.Empty });

        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(5, recordedCalls.Count);
        Assert.Equal(AcpMethods.ProxiesStatus, recordedCalls[0].Method);
        Assert.Equal(AcpMethods.ProxiesCheck, recordedCalls[1].Method);
        Assert.True(recordedCalls[1].RawParams is null or "{}");
        Assert.Equal(AcpMethods.ProxiesCheck, recordedCalls[2].Method);
        Assert.Contains("\"proxy_id\":\"us-west\"", recordedCalls[2].RawParams);
        Assert.Equal(AcpMethods.AccountsUpdate, recordedCalls[3].Method);
        Assert.DoesNotContain("\"proxy_id\"", recordedCalls[3].RawParams ?? string.Empty);
        Assert.Equal(AcpMethods.AccountsUpdate, recordedCalls[4].Method);
        Assert.Contains("\"proxy_id\":\"\"", recordedCalls[4].RawParams);

        await client.DisposeAsync();
        await serverT.DisposeAsync();
    }

    [Fact]
    public async Task CheckProxiesAsync_HonorsTimeoutOverride_ExceedingShortSessionRpcTimeout()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await serverT.ConnectAsync();

        Task serverTask = Task.Run(async () =>
        {
            await CompleteIpcHandshakeAsync(serverT);

            // First call: delay 150ms (exceeds 50ms session RpcTimeout, succeeds under 5s override).
            AcpFrame? first = await serverT.ReadFrameAsync();
            Assert.NotNull(first);
            await Task.Delay(150);
            var okResp = new AcpRpcResponseEnvelope
            {
                Ok = true,
                Data = JsonSerializer.SerializeToElement(
                    new ProxyPoolStatusDto { Enabled = true, FailoverPolicy = "strict", Proxies = [] },
                    AcpJsonContext.Default.ProxyPoolStatusDto),
            };
            await SendJsonAsync(serverT, AcpFrameType.RpcResponse, first.Value.StreamId, okResp, AcpJsonContext.Default.AcpRpcResponseEnvelope);

            // Second call: delay 300ms (exceeds 40ms override -> client times out).
            AcpFrame? second = await serverT.ReadFrameAsync();
            Assert.NotNull(second);
            await Task.Delay(300);
        });

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientT,
            AutoReconnect = false,
            RpcTimeout = TimeSpan.FromMilliseconds(50),
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

        await client.ConnectAsync();

        ProxyPoolStatusDto status = await client.CheckProxiesAsync("us-west", timeout: TimeSpan.FromSeconds(5));
        Assert.True(status.Enabled);

        await Assert.ThrowsAsync<TaskCanceledException>(
            () => client.CheckProxiesAsync("us-west", timeout: TimeSpan.FromMilliseconds(40)));

        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        await client.DisposeAsync();
        await serverT.DisposeAsync();
    }

    [Fact]
    public async Task DebugLoggingRpcAndChangedEvent_QueryEnableDisableAndReceivePush()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await serverT.ConnectAsync();

        string? capturedDisableRaw = null;
        var eventReceived = new TaskCompletionSource<AcpEventPushEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task serverTask = Task.Run(async () =>
        {
            await CompleteIpcHandshakeAsync(serverT);

            // 1. Read-only query (empty params).
            AcpFrame? qFrame = await serverT.ReadFrameAsync();
            AcpRpcRequestEnvelope qEnv = JsonSerializer.Deserialize(qFrame!.Value.Payload.Span, AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
            Assert.Equal(AcpMethods.DiagnosticsDebugLogging, qEnv.Method);
            await SendJsonAsync(serverT, AcpFrameType.RpcResponse, qFrame.Value.StreamId, new AcpRpcResponseEnvelope
            {
                Ok = true,
                Data = JsonSerializer.SerializeToElement(new DebugLoggingStateDto
                {
                    Active = false,
                    EffectiveLevel = "info",
                    ConfiguredLevel = "info",
                    EffectiveHttpAudit = "errors",
                    ConfiguredHttpAudit = "errors",
                }, AcpJsonContext.Default.DebugLoggingStateDto),
            }, AcpJsonContext.Default.AcpRpcResponseEnvelope);

            // 2. Enable for 10 minutes.
            AcpFrame? enableFrame = await serverT.ReadFrameAsync();
            AcpRpcRequestEnvelope enableEnv = JsonSerializer.Deserialize(enableFrame!.Value.Payload.Span, AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
            Assert.Equal(AcpMethods.DiagnosticsDebugLogging, enableEnv.Method);
            Assert.True(enableEnv.Params!.Value.GetProperty("enabled").GetBoolean());
            Assert.Equal(10, enableEnv.Params.Value.GetProperty("duration_minutes").GetInt32());
            Assert.False(enableEnv.Params.Value.TryGetProperty("duration_seconds", out _));
            await SendJsonAsync(serverT, AcpFrameType.RpcResponse, enableFrame.Value.StreamId, new AcpRpcResponseEnvelope
            {
                Ok = true,
                Data = JsonSerializer.SerializeToElement(new DebugLoggingStateDto
                {
                    Active = true,
                    StartedAtMs = 1000,
                    ExpiresAtMs = 601000,
                    DurationSeconds = 600,
                    RemainingSeconds = 600,
                    EffectiveLevel = "debug",
                    ConfiguredLevel = "info",
                    EffectiveHttpAudit = "all",
                    ConfiguredHttpAudit = "errors",
                }, AcpJsonContext.Default.DebugLoggingStateDto),
            }, AcpJsonContext.Default.AcpRpcResponseEnvelope);

            // 3. Disable (must omit duration fields!).
            AcpFrame? disableFrame = await serverT.ReadFrameAsync();
            AcpRpcRequestEnvelope disableEnv = JsonSerializer.Deserialize(disableFrame!.Value.Payload.Span, AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
            capturedDisableRaw = disableEnv.Params!.Value.GetRawText();
            await SendJsonAsync(serverT, AcpFrameType.RpcResponse, disableFrame.Value.StreamId, new AcpRpcResponseEnvelope
            {
                Ok = true,
                Data = JsonSerializer.SerializeToElement(new DebugLoggingStateDto
                {
                    Active = false,
                    EffectiveLevel = "info",
                    ConfiguredLevel = "info",
                    EffectiveHttpAudit = "errors",
                    ConfiguredHttpAudit = "errors",
                }, AcpJsonContext.Default.DebugLoggingStateDto),
            }, AcpJsonContext.Default.AcpRpcResponseEnvelope);

            // 4. Push diagnostics.debug_logging.changed event (expired).
            await SendJsonAsync(serverT, AcpFrameType.EventPush, 0, new AcpEventPushEnvelope
            {
                Topic = AcpTopics.DiagnosticsDebugLoggingChanged,
                Seq = 1,
                TimestampMs = 601000,
                Data = JsonSerializer.SerializeToElement(new DebugLoggingChangedEventDto
                {
                    Active = false,
                    EffectiveLevel = "info",
                    ConfiguredLevel = "info",
                    EffectiveHttpAudit = "errors",
                    ConfiguredHttpAudit = "errors",
                    Reason = "expired",
                }, AcpJsonContext.Default.DebugLoggingChangedEventDto),
            }, AcpJsonContext.Default.AcpEventPushEnvelope);
        });

        await using var client = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => clientT,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

        using IDisposable sub = client.OnEvent(AcpTopics.DiagnosticsDebugLoggingChanged, env => eventReceived.TrySetResult(env));
        await client.ConnectAsync();

        DebugLoggingStateDto initial = await client.GetDebugLoggingAsync();
        Assert.False(initial.Active);
        Assert.Equal("info", initial.EffectiveLevel);

        DebugLoggingStateDto enabled = await client.SetDebugLoggingAsync(new DebugLoggingRequest
        {
            Enabled = true,
            DurationMinutes = 10,
        });
        Assert.True(enabled.Active);
        Assert.Equal(600, enabled.RemainingSeconds);
        Assert.Equal("debug", enabled.EffectiveLevel);
        Assert.Equal("all", enabled.EffectiveHttpAudit);

        DebugLoggingStateDto disabled = await client.SetDebugLoggingAsync(new DebugLoggingRequest { Enabled = false });
        Assert.False(disabled.Active);
        Assert.Equal("{\"enabled\":false}", capturedDisableRaw);

        AcpEventPushEnvelope pushed = await eventReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        DebugLoggingChangedEventDto? evt = pushed.Data!.Value.Deserialize(AcpJsonContext.Default.DebugLoggingChangedEventDto);
        Assert.NotNull(evt);
        Assert.False(evt!.Active);
        Assert.Equal("expired", evt.Reason);

        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        await serverT.DisposeAsync();
    }

    private static ValueTask SendJsonAsync<T>(
        IAcpTransport transport,
        AcpFrameType type,
        uint streamId,
        T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        return transport.WriteFrameAsync(new AcpFrame(type, streamId, bytes));
    }
}
