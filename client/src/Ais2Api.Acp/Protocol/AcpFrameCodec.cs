// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.IO.Pipelines;

namespace Ais2Api.Acp.Protocol;

/// <summary>
/// Allocation-minimized ACP v2 frame reader and writer built on <see cref="System.IO.Pipelines"/>.
/// Handles arbitrary half-frames (including 1-byte chunks) and coalesced multi-frame buffers.
/// </summary>
public static class AcpFrameCodec
{
    /// <summary>
    /// Encodes an ACP v2 frame into a contiguous byte array.
    /// </summary>
    public static byte[] Encode(AcpFrame frame)
    {
        if (frame.Payload.Length > AcpProtocolConstants.MaxPayloadBytes)
        {
            throw new AcpProtocolException(
                "acp_payload_too_large",
                $"ACP frame payload length {frame.Payload.Length} exceeds maximum {AcpProtocolConstants.MaxPayloadBytes} bytes.");
        }

        var buffer = new byte[AcpProtocolConstants.HeaderSize + frame.Payload.Length];
        frame.Header.WriteTo(buffer.AsSpan(0, AcpProtocolConstants.HeaderSize));
        if (!frame.Payload.IsEmpty)
        {
            frame.Payload.Span.CopyTo(buffer.AsSpan(AcpProtocolConstants.HeaderSize));
        }

        return buffer;
    }

    /// <summary>
    /// Decodes a single complete ACP v2 frame from a contiguous byte span.
    /// </summary>
    public static AcpFrame DecodeSingle(ReadOnlySpan<byte> frameBytes)
    {
        var header = AcpFrameHeader.Parse(frameBytes);
        long expectedLength = AcpProtocolConstants.HeaderSize + (long)header.PayloadLength;
        if (frameBytes.Length != expectedLength)
        {
            throw new AcpProtocolException(
                "acp_frame_length_mismatch",
                $"Expected {expectedLength} bytes for ACP frame, but received {frameBytes.Length} bytes.");
        }

        if (header.PayloadLength == 0)
        {
            return new AcpFrame(header.Type, header.StreamId, ReadOnlyMemory<byte>.Empty);
        }

        var payload = new byte[header.PayloadLength];
        frameBytes.Slice(AcpProtocolConstants.HeaderSize, (int)header.PayloadLength).CopyTo(payload);
        return new AcpFrame(header.Type, header.StreamId, payload);
    }

    /// <summary>
    /// Writes a frame to an <see cref="IBufferWriter{T}"/> without intermediate full-frame copies.
    /// </summary>
    public static void WriteFrame(IBufferWriter<byte> writer, AcpFrame frame)
    {
        var header = frame.Header;
        Span<byte> headerSpan = writer.GetSpan(AcpProtocolConstants.HeaderSize);
        header.WriteTo(headerSpan);
        writer.Advance(AcpProtocolConstants.HeaderSize);

        if (!frame.Payload.IsEmpty)
        {
            writer.Write(frame.Payload.Span);
        }
    }

    /// <summary>
    /// Writes and flushes a frame to a <see cref="PipeWriter"/>.
    /// </summary>
    public static async ValueTask WriteFrameAsync(
        PipeWriter writer,
        AcpFrame frame,
        CancellationToken cancellationToken = default)
    {
        WriteFrame(writer, frame);
        FlushResult flush = await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (flush.IsCanceled)
        {
            throw new OperationCanceledException("ACP frame write flush was canceled.", cancellationToken);
        }

        if (flush.IsCompleted)
        {
            throw new AcpDisconnectedException("ACP pipe reader completed while writing frame.");
        }
    }

    /// <summary>
    /// Reads the next complete ACP v2 frame from a <see cref="PipeReader"/>.
    /// Returns <see langword="null"/> on a clean EOF at a frame boundary.
    /// Throws <see cref="AcpProtocolException"/> on invalid header, oversized payload, or truncated EOF.
    /// </summary>
    public static async ValueTask<AcpFrame?> ReadFrameAsync(
        PipeReader reader,
        CancellationToken cancellationToken = default)
    {
        while (true)
        {
            ReadResult result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = result.Buffer;

            if (result.IsCanceled)
            {
                reader.AdvanceTo(buffer.Start);
                throw new OperationCanceledException("ACP frame read was canceled.", cancellationToken);
            }

            if (buffer.Length == 0)
            {
                reader.AdvanceTo(buffer.Start);
                if (result.IsCompleted)
                {
                    return null;
                }

                continue;
            }

            if (buffer.Length < AcpProtocolConstants.HeaderSize)
            {
                if (result.IsCompleted)
                {
                    reader.AdvanceTo(buffer.End);
                    throw new AcpProtocolException(
                        "acp_frame_truncated",
                        $"Unexpected EOF after {buffer.Length} bytes while reading 12-byte ACP header.");
                }

                reader.AdvanceTo(buffer.Start, buffer.End);
                continue;
            }

            AcpFrameHeader header;
            try
            {
                header = ParseHeader(buffer);
            }
            catch
            {
                reader.AdvanceTo(buffer.End);
                throw;
            }

            long totalLength = AcpProtocolConstants.HeaderSize + (long)header.PayloadLength;
            if (buffer.Length < totalLength)
            {
                if (result.IsCompleted)
                {
                    reader.AdvanceTo(buffer.End);
                    throw new AcpProtocolException(
                        "acp_frame_truncated",
                        $"Unexpected EOF after {buffer.Length} bytes while reading {totalLength}-byte ACP frame.");
                }

                reader.AdvanceTo(buffer.Start, buffer.End);
                continue;
            }

            ReadOnlyMemory<byte> payload;
            if (header.PayloadLength == 0)
            {
                payload = ReadOnlyMemory<byte>.Empty;
            }
            else
            {
                var payloadBytes = new byte[header.PayloadLength];
                buffer.Slice(AcpProtocolConstants.HeaderSize, header.PayloadLength).CopyTo(payloadBytes);
                payload = payloadBytes;
            }

            SequencePosition consumed = buffer.GetPosition(totalLength);
            reader.AdvanceTo(consumed);
            return new AcpFrame(header.Type, header.StreamId, payload);
        }
    }

    private static AcpFrameHeader ParseHeader(in ReadOnlySequence<byte> buffer)
    {
        if (buffer.FirstSpan.Length >= AcpProtocolConstants.HeaderSize)
        {
            return AcpFrameHeader.Parse(buffer.FirstSpan);
        }

        Span<byte> stackHeader = stackalloc byte[AcpProtocolConstants.HeaderSize];
        buffer.Slice(0, AcpProtocolConstants.HeaderSize).CopyTo(stackHeader);
        return AcpFrameHeader.Parse(stackHeader);
    }
}
