// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Text;
using Ais2Api.Acp.Protocol;
using Xunit;

namespace Ais2Api.Acp.Tests;

public sealed class AcpFrameCodecTests
{
    [Theory]
    [InlineData(AcpFrameType.Hello, 0u)]
    [InlineData(AcpFrameType.HelloAck, 0u)]
    [InlineData(AcpFrameType.Auth, 0u)]
    [InlineData(AcpFrameType.AuthAck, 0u)]
    [InlineData(AcpFrameType.RpcRequest, 1u)]
    [InlineData(AcpFrameType.RpcResponse, 1u)]
    [InlineData(AcpFrameType.StreamChunk, 3u)]
    [InlineData(AcpFrameType.EventPush, 0u)]
    [InlineData(AcpFrameType.CancelStream, 3u)]
    [InlineData(AcpFrameType.Ping, 0u)]
    [InlineData(AcpFrameType.Pong, 0u)]
    public void EncodeAndDecodeSingle_Matches12ByteLittleEndianWireFormat(AcpFrameType type, uint streamId)
    {
        byte[] payload = Encoding.UTF8.GetBytes("{\"ok\":true}");
        var frame = new AcpFrame(type, streamId, payload);

        byte[] encoded = AcpFrameCodec.Encode(frame);

        Assert.Equal(12 + payload.Length, encoded.Length);
        Assert.Equal(0xA2, encoded[0]);
        Assert.Equal(0x41, encoded[1]);
        Assert.Equal(0x02, encoded[2]);
        Assert.Equal((byte)type, encoded[3]);
        Assert.Equal(streamId, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(4, 4)));
        Assert.Equal((uint)payload.Length, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(8, 4)));
        Assert.Equal(payload, encoded[12..]);

        AcpFrame decoded = AcpFrameCodec.DecodeSingle(encoded);
        Assert.Equal(type, decoded.Type);
        Assert.Equal(streamId, decoded.StreamId);
        Assert.Equal(payload, decoded.Payload.ToArray());
    }

    [Fact]
    public async Task ReadFrameAsync_HandlesOneByteAtATimeHalfFrames()
    {
        var pipe = new Pipe();
        byte[] payload = Encoding.UTF8.GetBytes("{\"method\":\"domain.status\",\"params\":{}}");
        byte[] wire = AcpFrameCodec.Encode(new AcpFrame(AcpFrameType.RpcRequest, 7, payload));

        Task writerTask = Task.Run(async () =>
        {
            foreach (byte b in wire)
            {
                await pipe.Writer.WriteAsync(new[] { b });
                await Task.Yield();
            }

            await pipe.Writer.CompleteAsync();
        });

        AcpFrame? received = await AcpFrameCodec.ReadFrameAsync(pipe.Reader);
        AcpFrame? eof = await AcpFrameCodec.ReadFrameAsync(pipe.Reader);
        await writerTask;

        Assert.NotNull(received);
        Assert.Equal(AcpFrameType.RpcRequest, received.Value.Type);
        Assert.Equal(7u, received.Value.StreamId);
        Assert.Equal(payload, received.Value.Payload.ToArray());
        Assert.Null(eof);
    }

    [Fact]
    public async Task ReadFrameAsync_HandlesCoalescedMultiFrameBuffer()
    {
        var pipe = new Pipe();
        var f1 = new AcpFrame(AcpFrameType.Ping, 0, "abc"u8.ToArray());
        var f2 = new AcpFrame(AcpFrameType.EventPush, 0, "{\"topic\":\"request.live\",\"seq\":1}"u8.ToArray());
        var f3 = new AcpFrame(AcpFrameType.CancelStream, 11, ReadOnlyMemory<byte>.Empty);

        byte[] combined = [.. AcpFrameCodec.Encode(f1), .. AcpFrameCodec.Encode(f2), .. AcpFrameCodec.Encode(f3)];
        await pipe.Writer.WriteAsync(combined);
        await pipe.Writer.CompleteAsync();

        AcpFrame? r1 = await AcpFrameCodec.ReadFrameAsync(pipe.Reader);
        AcpFrame? r2 = await AcpFrameCodec.ReadFrameAsync(pipe.Reader);
        AcpFrame? r3 = await AcpFrameCodec.ReadFrameAsync(pipe.Reader);
        AcpFrame? r4 = await AcpFrameCodec.ReadFrameAsync(pipe.Reader);

        Assert.Equal(AcpFrameType.Ping, r1!.Value.Type);
        Assert.Equal("abc"u8.ToArray(), r1.Value.Payload.ToArray());

        Assert.Equal(AcpFrameType.EventPush, r2!.Value.Type);
        Assert.Equal(f2.Payload.ToArray(), r2.Value.Payload.ToArray());

        Assert.Equal(AcpFrameType.CancelStream, r3!.Value.Type);
        Assert.Equal(11u, r3.Value.StreamId);
        Assert.True(r3.Value.Payload.IsEmpty);

        Assert.Null(r4);
    }

    [Fact]
    public async Task ReadFrameAsync_RejectsOversizedPayloadImmediately()
    {
        var pipe = new Pipe();
        byte[] badHeader = new byte[12];
        badHeader[0] = 0xA2;
        badHeader[1] = 0x41;
        badHeader[2] = 0x02;
        badHeader[3] = (byte)AcpFrameType.RpcRequest;
        BinaryPrimitives.WriteUInt32LittleEndian(badHeader.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(badHeader.AsSpan(8, 4), AcpProtocolConstants.MaxPayloadBytes + 1);

        await pipe.Writer.WriteAsync(badHeader);

        AcpProtocolException ex = await Assert.ThrowsAsync<AcpProtocolException>(
            async () => await AcpFrameCodec.ReadFrameAsync(pipe.Reader));
        Assert.Equal("acp_payload_too_large", ex.Code);
    }

    [Fact]
    public void HeaderParse_ValidatesMagicVersionTypeAndPingLimit()
    {
        byte[] badMagic = [0x00, 0x41, 0x02, 0x01, 0, 0, 0, 0, 0, 0, 0, 0];
        Assert.Equal("acp_invalid_magic", Assert.Throws<AcpProtocolException>(() => AcpFrameHeader.Parse(badMagic)).Code);

        byte[] badVersion = [0xA2, 0x41, 0x01, 0x01, 0, 0, 0, 0, 0, 0, 0, 0];
        Assert.Equal("acp_unsupported_version", Assert.Throws<AcpProtocolException>(() => AcpFrameHeader.Parse(badVersion)).Code);

        byte[] badType = [0xA2, 0x41, 0x02, 0x99, 0, 0, 0, 0, 0, 0, 0, 0];
        Assert.Equal("acp_unknown_frame_type", Assert.Throws<AcpProtocolException>(() => AcpFrameHeader.Parse(badType)).Code);

        // Ping 64 bytes ok, 65 bytes rejected.
        var okPing = new AcpFrameHeader(AcpFrameType.Ping, 0, 64);
        byte[] pingHeader = new byte[12];
        okPing.WriteTo(pingHeader);
        Assert.Equal(64u, AcpFrameHeader.Parse(pingHeader).PayloadLength);

        byte[] oversizedPing = [0xA2, 0x41, 0x02, 0xFE, 0, 0, 0, 0, 65, 0, 0, 0];
        Assert.Equal("acp_ping_too_large", Assert.Throws<AcpProtocolException>(() => AcpFrameHeader.Parse(oversizedPing)).Code);
    }

    [Fact]
    public async Task ReadFrameAsync_RejectsTruncatedEof()
    {
        var pipe1 = new Pipe();
        await pipe1.Writer.WriteAsync(new byte[] { 0xA2, 0x41, 0x02, 0x01, 0 });
        await pipe1.Writer.CompleteAsync();
        Assert.Equal("acp_frame_truncated", (await Assert.ThrowsAsync<AcpProtocolException>(
            async () => await AcpFrameCodec.ReadFrameAsync(pipe1.Reader))).Code);

        var pipe2 = new Pipe();
        byte[] partialPayload = AcpFrameCodec.Encode(new AcpFrame(AcpFrameType.RpcRequest, 1, "hello world"u8.ToArray()));
        await pipe2.Writer.WriteAsync(partialPayload.AsMemory(0, partialPayload.Length - 3));
        await pipe2.Writer.CompleteAsync();
        Assert.Equal("acp_frame_truncated", (await Assert.ThrowsAsync<AcpProtocolException>(
            async () => await AcpFrameCodec.ReadFrameAsync(pipe2.Reader))).Code);
    }
}
