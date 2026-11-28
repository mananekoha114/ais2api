// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Transports;

namespace Ais2Api.Acp.Client;

public enum AcpConnectionState
{
    Disconnected,
    Connecting,
    Handshaking,
    Connected,
    Reconnecting,
    Closed,
}

/// <summary>
/// Configuration options for <see cref="AcpSessionClient"/>.
/// </summary>
public sealed class AcpSessionOptions
{
    public static readonly TimeSpan[] DefaultReconnectDelays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
    ];

    public required Func<IAcpTransport> TransportFactory { get; init; }
    public string? AdminKey { get; set; }
    public string ClientName { get; init; } = AcpProtocolConstants.DefaultClientName;
    public string ClientVersion { get; init; } = AcpProtocolConstants.DefaultClientVersion;
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan RpcTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan KeepAliveIdleInterval { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan KeepAliveTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public bool AutoReconnect { get; init; } = true;
    public IReadOnlyList<TimeSpan> ReconnectDelays { get; init; } = DefaultReconnectDelays;
}
