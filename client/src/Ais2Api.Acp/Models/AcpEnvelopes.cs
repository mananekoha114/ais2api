// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Protocol;

namespace Ais2Api.Acp.Models;

public sealed record AcpEndpointDiscovery
{
    public int Version { get; init; }
    public string Transport { get; init; } = string.Empty;
    public string Endpoint { get; init; } = string.Empty;
    public int Pid { get; init; }
}

public sealed record AcpHelloPayload
{
    public int Version { get; init; } = 2;
    public string Client { get; init; } = AcpProtocolConstants.DefaultClientName;
    public string ClientVersion { get; init; } = AcpProtocolConstants.DefaultClientVersion;
    public string ClientNonce { get; init; } = string.Empty;
}

public sealed record AcpHelloAckPayload
{
    public int Version { get; init; }
    public string ServerVersion { get; init; } = string.Empty;
    public string Transport { get; init; } = string.Empty;
    public bool AuthRequired { get; init; }
    public bool Authenticated { get; init; }
    public bool LocalOwner { get; init; }
    public string? ServerNonce { get; init; }
    public long? ServerTime { get; init; }
    public bool PasswordChangeRequired { get; init; }
    public List<string> Capabilities { get; init; } = [];
}

public sealed record AcpAuthPayload
{
    public string Hmac { get; init; } = string.Empty;
}

public sealed record AcpErrorPayload
{
    public int Status { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed record AcpAuthAckPayload
{
    public bool Ok { get; init; }
    public bool Authenticated { get; init; }
    public bool PasswordChangeRequired { get; init; }
    public AcpErrorPayload? Error { get; init; }
}

public sealed record AcpRpcRequestEnvelope
{
    public string Method { get; init; } = string.Empty;
    public JsonElement? Params { get; init; }
}

public sealed record AcpRpcResponseEnvelope
{
    public bool Ok { get; init; }
    public JsonElement? Data { get; init; }
    public AcpErrorPayload? Error { get; init; }
}

public sealed record AcpEventPushEnvelope
{
    public string Topic { get; init; } = string.Empty;
    public long Seq { get; init; }
    public long TimestampMs { get; init; }
    public JsonElement? Data { get; init; }
}

public sealed record AcpEmptyParams;

public sealed record AcpCancelStreamResult
{
    public bool Cancelled { get; init; }
}
