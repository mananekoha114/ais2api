// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Acp.Protocol;

/// <summary>
/// Base exception for ACP v2 protocol and RPC errors.
/// </summary>
public class AcpException : Exception
{
    public int Status { get; }
    public string Code { get; }

    public AcpException(int status, string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Status = status;
        Code = code;
    }
}

/// <summary>
/// Thrown when an invalid or malformed ACP v2 binary frame is encountered.
/// </summary>
public sealed class AcpProtocolException : AcpException
{
    public AcpProtocolException(string code, string message, Exception? innerException = null)
        : base(400, code, message, innerException)
    {
    }
}

/// <summary>
/// Thrown when ACP v2 handshake authentication fails.
/// </summary>
public sealed class AcpAuthenticationException : AcpException
{
    public AcpAuthenticationException(int status, string code, string message, Exception? innerException = null)
        : base(status, code, message, innerException)
    {
    }
}

/// <summary>
/// Thrown when an ACP v2 RPC method returns an error envelope.
/// </summary>
public sealed class AcpRpcException : AcpException
{
    public string Method { get; }

    public AcpRpcException(string method, int status, string code, string message)
        : base(status, code, message)
    {
        Method = method;
    }
}

/// <summary>
/// Thrown when the underlying ACP v2 transport disconnects while an operation is pending.
/// </summary>
public sealed class AcpDisconnectedException : AcpException
{
    public AcpDisconnectedException(string message, Exception? innerException = null)
        : base(503, "acp_disconnected", message, innerException)
    {
    }
}
