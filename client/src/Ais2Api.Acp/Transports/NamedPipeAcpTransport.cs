// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Pipes;
using System.IO.Pipelines;

namespace Ais2Api.Acp.Transports;

/// <summary>
/// Windows Named Pipe transport for local passwordless ACP v2 IPC.
/// Reads <c>&lt;data_dir&gt;/acp.endpoint.json</c> first and falls back to the deterministic
/// SID + SHA-256 pipe path matching <c>src/control.cpp</c>.
/// </summary>
public sealed class NamedPipeAcpTransport : PipeAcpTransportBase
{
    private readonly string? _dataDir;
    private readonly string? _explicitPipeEndpoint;
    private readonly TimeSpan _connectTimeout;
    private NamedPipeClientStream? _pipeStream;

    public NamedPipeAcpTransport(
        string dataDir,
        TimeSpan? connectTimeout = null,
        string? explicitPipeEndpoint = null)
    {
        if (string.IsNullOrWhiteSpace(dataDir) && string.IsNullOrWhiteSpace(explicitPipeEndpoint))
        {
            throw new ArgumentException("Either dataDir or explicitPipeEndpoint must be provided.", nameof(dataDir));
        }

        _dataDir = dataDir;
        _explicitPipeEndpoint = explicitPipeEndpoint;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(5);
    }

    public override string TransportKind => "ipc";

    public string? ResolvedPipeEndpoint { get; private set; }

    public override async ValueTask ConnectAsync(CancellationToken cancellationToken = default)
    {
        string endpoint = !string.IsNullOrWhiteSpace(_explicitPipeEndpoint)
            ? _explicitPipeEndpoint
            : AcpEndpointResolver.ResolveWindowsPipeEndpoint(_dataDir!);
        ResolvedPipeEndpoint = endpoint;

        string pipeName = AcpEndpointResolver.ExtractWindowsPipeName(endpoint);
        System.IO.Pipes.PipeOptions options = System.IO.Pipes.PipeOptions.Asynchronous;
        if (OperatingSystem.IsWindows())
        {
            options |= System.IO.Pipes.PipeOptions.CurrentUserOnly;
        }

        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, options);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_connectTimeout);

        try
        {
            await pipe.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _pipeStream = pipe;
        AttachPipes(
            PipeReader.Create(pipe, new StreamPipeReaderOptions(leaveOpen: true)),
            PipeWriter.Create(pipe, new StreamPipeWriterOptions(leaveOpen: true)));
    }

    protected override async ValueTask CloseUnderlyingAsync()
    {
        NamedPipeClientStream? pipe = Interlocked.Exchange(ref _pipeStream, null);
        if (pipe is not null)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }
}
