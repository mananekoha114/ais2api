// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;

namespace Ais2Api.Client.Core.Abstractions;

public sealed record GatewayHostState
{
    public bool Running { get; init; }
    public bool AttachedExternal { get; init; }
    public int? OwnedProcessId { get; init; }
    public StatusDto? Status { get; init; }

    /// <summary>
    /// True when a host-driven stop or restart (for example an Android notification quick action)
    /// is user-initiated and should not trigger an unexpected service-down alert.
    /// </summary>
    public bool IntentionalStop { get; init; }
}

public sealed record GatewayBootstrapResult
{
    public required string LocalBaseUrl { get; init; }
    public required string DataDir { get; init; }
    public bool InitializedNow { get; init; }
    public bool AttachedExternal { get; init; }
}

/// <summary>
/// Platform abstraction for hosting or attaching to a local <c>ais2api</c> gateway process/service
/// (Desktop Win/Linux child process in M4, Android ForegroundService in M5; unsupported on macOS).
/// Implementations MUST only terminate processes they started themselves (by owned PID) unless
/// the user explicitly invokes <see cref="StopExternalAsync"/>.
/// </summary>
public interface IGatewayProcessHost : IAsyncDisposable
{
    bool IsSupported { get; }
    PlatformPaths Paths { get; }
    GatewayHostState CurrentState { get; }

    event Action<GatewayHostState>? StateChanged;

    Task<JsonElement> InitAsync(CancellationToken cancellationToken = default);
    Task<JsonElement> DoctorAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The gateway's allowlisted diagnostics report (<c>ais2api diagnostics</c>): from the running
    /// service, or built from the local data when it is stopped.
    /// </summary>
    Task<JsonElement> DiagnosticsReportAsync(CancellationToken cancellationToken = default);

    Task<JsonElement> RunSetupAsync(
        string? backend = null,
        Action<string>? onProgressLine = null,
        CancellationToken cancellationToken = default);

    Task<GatewayBootstrapResult> StartOrAttachAsync(CancellationToken cancellationToken = default);
    Task StopOwnedAsync(CancellationToken cancellationToken = default);
    Task StopExternalAsync(CancellationToken cancellationToken = default);
    Task RestartAsync(CancellationToken cancellationToken = default);
}
