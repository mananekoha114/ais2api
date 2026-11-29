// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;

namespace Ais2Api.Acp.Protocol;

/// <summary>
/// 12-byte little-endian binary header for an ACP v2 frame.
/// </summary>
public readonly record struct AcpFrameHeader(AcpFrameType Type, uint StreamId, uint PayloadLength)
{
    public static bool IsKnownFrameType(byte rawType) => rawType switch
    {
        (byte)AcpFrameType.Hello or
        (byte)AcpFrameType.HelloAck or
        (byte)AcpFrameType.Auth or
        (byte)AcpFrameType.AuthAck or
        (byte)AcpFrameType.RpcRequest or
        (byte)AcpFrameType.RpcResponse or
        (byte)AcpFrameType.StreamChunk or
        (byte)AcpFrameType.EventPush or
        (byte)AcpFrameType.CancelStream or
        (byte)AcpFrameType.Ping or
        (byte)AcpFrameType.Pong => true,
        _ => false,
    };

    public static AcpFrameHeader Parse(ReadOnlySpan<byte> headerBytes)
    {
        if (headerBytes.Length < AcpProtocolConstants.HeaderSize)
        {
            throw new AcpProtocolException("acp_header_truncated", "ACP frame header requires 12 bytes.");
        }

        if (headerBytes[0] != AcpProtocolConstants.Magic0 || headerBytes[1] != AcpProtocolConstants.Magic1)
        {
            throw new AcpProtocolException(
                "acp_invalid_magic",
                $"Invalid ACP frame magic: 0x{headerBytes[0]:X2} 0x{headerBytes[1]:X2}.");
        }

        if (headerBytes[2] != AcpProtocolConstants.Version)
        {
            throw new AcpProtocolException(
                "acp_unsupported_version",
                $"Unsupported ACP frame version: {headerBytes[2]}.");
        }

        byte rawType = headerBytes[3];
        if (!IsKnownFrameType(rawType))
        {
            throw new AcpProtocolException(
                "acp_unknown_frame_type",
                $"Unknown ACP frame type: 0x{rawType:X2}.");
        }

        uint streamId = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(4, 4));
        uint payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.Slice(8, 4));

        if (payloadLength > AcpProtocolConstants.MaxPayloadBytes)
        {
            throw new AcpProtocolException(
                "acp_payload_too_large",
                $"ACP frame payload length {payloadLength} exceeds maximum {AcpProtocolConstants.MaxPayloadBytes} bytes.");
        }

        var frameType = (AcpFrameType)rawType;
        if ((frameType is AcpFrameType.Ping or AcpFrameType.Pong) &&
            payloadLength > AcpProtocolConstants.MaxPingPayloadBytes)
        {
            throw new AcpProtocolException(
                "acp_ping_too_large",
                $"ACP ping/pong payload length {payloadLength} exceeds {AcpProtocolConstants.MaxPingPayloadBytes} bytes.");
        }

        return new AcpFrameHeader(frameType, streamId, payloadLength);
    }

    public void WriteTo(Span<byte> destination)
    {
        if (destination.Length < AcpProtocolConstants.HeaderSize)
        {
            throw new ArgumentException("Destination buffer must be at least 12 bytes.", nameof(destination));
        }

        if (PayloadLength > AcpProtocolConstants.MaxPayloadBytes)
        {
            throw new AcpProtocolException(
                "acp_payload_too_large",
                $"ACP frame payload length {PayloadLength} exceeds maximum {AcpProtocolConstants.MaxPayloadBytes} bytes.");
        }

        if ((Type is AcpFrameType.Ping or AcpFrameType.Pong) &&
            PayloadLength > AcpProtocolConstants.MaxPingPayloadBytes)
        {
            throw new AcpProtocolException(
                "acp_ping_too_large",
                $"ACP ping/pong payload length {PayloadLength} exceeds {AcpProtocolConstants.MaxPingPayloadBytes} bytes.");
        }

        destination[0] = AcpProtocolConstants.Magic0;
        destination[1] = AcpProtocolConstants.Magic1;
        destination[2] = AcpProtocolConstants.Version;
        destination[3] = (byte)Type;
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4, 4), StreamId);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(8, 4), PayloadLength);
    }
}

/// <summary>
/// Complete ACP v2 frame consisting of header metadata and payload bytes.
/// </summary>
public readonly record struct AcpFrame(AcpFrameType Type, uint StreamId, ReadOnlyMemory<byte> Payload)
{
    public AcpFrameHeader Header => new(Type, StreamId, checked((uint)Payload.Length));
}
