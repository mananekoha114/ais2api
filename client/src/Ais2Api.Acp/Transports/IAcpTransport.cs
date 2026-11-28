// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Protocol;

namespace Ais2Api.Acp.Transports;

/// <summary>
/// Abstraction over an underlying bidirectional ACP v2 frame transport.
/// </summary>
public interface IAcpTransport : IAsyncDisposable
{
    /// <summary>
    /// Logical transport kind: <c>"ipc"</c> or <c>"ws"</c>.
    /// </summary>
    string TransportKind { get; }

    /// <summary>
    /// Whether the transport is currently open and connected.
    /// </summary>
    bool IsConnected { get; }

    ValueTask ConnectAsync(CancellationToken cancellationToken = default);
    ValueTask<AcpFrame?> ReadFrameAsync(CancellationToken cancellationToken = default);
    ValueTask WriteFrameAsync(AcpFrame frame, CancellationToken cancellationToken = default);
    ValueTask CloseAsync(CancellationToken cancellationToken = default);
}
