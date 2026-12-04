// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Client;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Workspace;

namespace Ais2Api.Client.UI.Services;

/// <summary>
/// Records gateway connection changes in the client's event log: connected, disconnected and failed
/// connections with their error. Only the gateway's kind is recorded, never its name or address.
/// </summary>
public sealed class ConnectionDiagnosticsRecorder : IDisposable
{
    private readonly MultiGatewayWorkspace _workspace;
    private readonly IClientEventLog _events;
    private readonly object _lock = new();
    private readonly Dictionary<string, (AcpConnectionState State, string? Error)> _last = new(StringComparer.Ordinal);

    public ConnectionDiagnosticsRecorder(MultiGatewayWorkspace workspace, IClientEventLog events)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _workspace.GatewayStateChanged += OnGatewayStateChanged;
    }

    public void Dispose() => _workspace.GatewayStateChanged -= OnGatewayStateChanged;

    private void OnGatewayStateChanged(GatewayWorkspaceEntry entry)
    {
        AcpConnectionState state = entry.ConnectionState;
        string? error = string.IsNullOrWhiteSpace(entry.LastError) ? null : entry.LastError;
        (AcpConnectionState State, string? Error) previous;
        lock (_lock)
        {
            previous = _last.TryGetValue(entry.Profile.Id, out var seen) ? seen : (AcpConnectionState.Disconnected, null);
            _last[entry.Profile.Id] = (state, error);
        }

        GatewayProfileKind kind = entry.Profile.Kind;
        if (error is not null && !string.Equals(error, previous.Error, StringComparison.Ordinal))
        {
            _events.Record(ClientEventLevel.Warning, "connection", "connection_failed",
                ("kind", kind), ("state", state), ("message", error));
        }

        if (state == previous.State)
        {
            return;
        }

        if (state == AcpConnectionState.Connected)
        {
            _events.Record(ClientEventLevel.Info, "connection", "connected", ("kind", kind));
        }
        else if (previous.State == AcpConnectionState.Connected &&
                 state is AcpConnectionState.Reconnecting or AcpConnectionState.Disconnected or AcpConnectionState.Closed)
        {
            _events.Record(ClientEventLevel.Warning, "connection", "disconnected", ("kind", kind), ("state", state));
        }
    }
}
