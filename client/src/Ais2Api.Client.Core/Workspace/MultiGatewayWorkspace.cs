// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Net;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.Core.Workspace;

public enum GatewayProfileKind
{
    LocalIpc,
    RemoteWss,
}

public sealed record GatewayProfile
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required GatewayProfileKind Kind { get; init; }
    public string? DataDir { get; init; }
    public string? RemoteEndpoint { get; init; }
    public string? CredentialKey { get; init; }
    public bool AutoConnect { get; set; } = true;

    /// <summary>
    /// Whether this profile explicitly permits non-loopback cleartext (<c>ws://</c> / <c>http://</c>)
    /// transport. <see langword="null"/> denotes a pre-upgrade legacy profile (kept connectable for
    /// backward compatibility, still flagged with a cleartext warning in the UI).
    /// </summary>
    public bool? AllowInsecureCleartext { get; init; }
}

/// <summary>
/// Endpoint transport security rules shared by Desktop and Android workspaces.
/// </summary>
public static class GatewayEndpointPolicy
{
    public static bool IsLoopbackHost(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (uri.IsLoopback)
        {
            return true;
        }

        string host = uri.Host.Trim('[', ']');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out IPAddress? ip) && IPAddress.IsLoopback(ip);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="endpoint"/> is an absolute cleartext
    /// <c>ws://</c> or <c>http://</c> URI targeting a non-loopback host.
    /// </summary>
    public static bool IsInsecureCleartextRemoteEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) ||
            !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        bool isCleartextScheme = string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase);
        return isCleartextScheme && !IsLoopbackHost(uri);
    }

    /// <summary>
    /// Returns <see langword="true"/> when a profile is blocked by the cleartext policy:
    /// non-loopback <c>ws://</c>/<c>http://</c> with <see cref="GatewayProfile.AllowInsecureCleartext"/>
    /// explicitly set to <see langword="false"/>. Pre-upgrade profiles (<see langword="null"/>) remain allowed.
    /// </summary>
    public static bool IsCleartextBlocked(GatewayProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.Kind == GatewayProfileKind.RemoteWss &&
               IsInsecureCleartextRemoteEndpoint(profile.RemoteEndpoint) &&
               profile.AllowInsecureCleartext == false;
    }
}

public sealed record WorkspaceProfilesDocument
{
    public int Version { get; set; } = 1;
    public string? ActiveProfileId { get; set; }
    public List<GatewayProfile> Profiles { get; set; } = [];
}

public sealed class GatewayWorkspaceEntry
{
    public GatewayProfile Profile { get; internal set; }
    public AcpSessionClient? Session { get; internal set; }
    public AcpConnectionState ConnectionState { get; internal set; } = AcpConnectionState.Disconnected;
    public StatusDto? LastStatus { get; internal set; }
    public string? LastError { get; internal set; }

    public GatewayWorkspaceEntry(GatewayProfile profile)
    {
        Profile = profile;
    }
}

/// <summary>
/// Manages concurrent local IPC and remote WSS gateway connections within a single client workspace.
/// On macOS (<c>isMacOs == true</c>), local gateway hosting is permanently disabled and the workspace
/// operates in remote-only mode.
/// </summary>
public sealed class MultiGatewayWorkspace : IAsyncDisposable
{
    private readonly ICredentialVault _credentialVault;
    private readonly Func<GatewayProfile, string?, IAcpTransport> _transportFactory;
    private readonly bool _isMacOs;
    private readonly ConcurrentDictionary<string, GatewayWorkspaceEntry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _profileLocks = new(StringComparer.Ordinal);
    private readonly Lock _orderLock = new();
    private readonly List<string> _profileOrder = [];
    private string? _activeGatewayId;
    private int _disposed;

    public MultiGatewayWorkspace(
        ICredentialVault credentialVault,
        Func<GatewayProfile, string?, IAcpTransport>? transportFactory = null,
        bool? isMacOsOverride = null)
    {
        _credentialVault = credentialVault ?? throw new ArgumentNullException(nameof(credentialVault));
        _transportFactory = transportFactory ?? CreateDefaultTransport;
        _isMacOs = isMacOsOverride ?? OperatingSystem.IsMacOS();
    }

    /// <summary>
    /// <see langword="false"/> on macOS where only remote WSS gateways are allowed.
    /// </summary>
    public bool SupportsLocalGateways => !_isMacOs;

    public string? ActiveGatewayId => Volatile.Read(ref _activeGatewayId);

    public event Action<GatewayWorkspaceEntry>? GatewayAdded;
    public event Action<string>? GatewayRemoved;
    public event Action<GatewayWorkspaceEntry>? GatewayUpdated;
    public event Action<string?>? ActiveGatewayChanged;
    public event Action<GatewayWorkspaceEntry>? GatewayStateChanged;

    public IReadOnlyList<GatewayWorkspaceEntry> GetGateways()
    {
        lock (_orderLock)
        {
            var list = new List<GatewayWorkspaceEntry>(_profileOrder.Count);
            foreach (string id in _profileOrder)
            {
                if (_entries.TryGetValue(id, out GatewayWorkspaceEntry? entry))
                {
                    list.Add(entry);
                }
            }

            return list;
        }
    }

    public GatewayWorkspaceEntry? GetGateway(string profileId) =>
        _entries.TryGetValue(profileId, out GatewayWorkspaceEntry? entry) ? entry : null;

    public GatewayWorkspaceEntry? GetActiveGateway()
    {
        string? activeId = ActiveGatewayId;
        return activeId is not null ? GetGateway(activeId) : null;
    }

    public GatewayWorkspaceEntry AddProfile(GatewayProfile profile)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ValidateProfile(profile);

        var entry = new GatewayWorkspaceEntry(profile);
        if (!_entries.TryAdd(profile.Id, entry))
        {
            throw new InvalidOperationException($"A gateway profile with id '{profile.Id}' already exists.");
        }

        bool becameActive = false;
        lock (_orderLock)
        {
            _profileOrder.Add(profile.Id);
            if (_activeGatewayId is null)
            {
                _activeGatewayId = profile.Id;
                becameActive = true;
            }
        }

        GatewayAdded?.Invoke(entry);
        if (becameActive)
        {
            ActiveGatewayChanged?.Invoke(profile.Id);
        }

        return entry;
    }

    /// <summary>
    /// Replaces an existing profile's saved metadata in place without disconnecting its live session.
    /// </summary>
    public GatewayWorkspaceEntry UpdateProfile(GatewayProfile profile)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ValidateProfile(profile);

        if (!_entries.TryGetValue(profile.Id, out GatewayWorkspaceEntry? entry))
        {
            throw new KeyNotFoundException($"Gateway profile '{profile.Id}' not found.");
        }

        entry.Profile = profile;
        GatewayUpdated?.Invoke(entry);
        return entry;
    }

    /// <summary>Records or clears the last error message for a gateway profile and notifies listeners.</summary>
    public void SetGatewayError(string profileId, string? error)
    {
        if (_entries.TryGetValue(profileId, out GatewayWorkspaceEntry? entry))
        {
            entry.LastError = string.IsNullOrWhiteSpace(error) ? null : error;
            GatewayStateChanged?.Invoke(entry);
        }
    }

    public void SetActiveGateway(string profileId)
    {
        if (!_entries.ContainsKey(profileId))
        {
            throw new KeyNotFoundException($"Gateway profile '{profileId}' not found.");
        }

        string? previous = Interlocked.Exchange(ref _activeGatewayId, profileId);
        if (!string.Equals(previous, profileId, StringComparison.Ordinal))
        {
            ActiveGatewayChanged?.Invoke(profileId);
        }
    }

    private SemaphoreSlim GetProfileLock(string profileId) =>
        _profileLocks.GetOrAdd(profileId, static _ => new SemaphoreSlim(1, 1));

    public async Task<AcpSessionClient> ConnectAsync(
        string profileId,
        AcpSessionOptions? optionOverrides = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        SemaphoreSlim profileLock = GetProfileLock(profileId);
        await profileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (!_entries.TryGetValue(profileId, out GatewayWorkspaceEntry? entry))
            {
                throw new KeyNotFoundException($"Gateway profile '{profileId}' not found.");
            }

            if (entry.Profile.Kind == GatewayProfileKind.LocalIpc && !SupportsLocalGateways)
            {
                throw new PlatformNotSupportedException("Local gateway hosting is disabled on macOS (remote-only mode).");
            }

            if (GatewayEndpointPolicy.IsCleartextBlocked(entry.Profile))
            {
                throw new InvalidOperationException(Locale.T(
                    "已拦截非本机明文连接（ws:// / http://）。请改用 wss:// / https://，或在可信局域网 / VPN 环境中显式允许明文连接。",
                    "Blocked insecure cleartext connection (ws:// / http://) to a non-loopback host. Use wss:// / https:// or explicitly allow cleartext for a trusted LAN/VPN."));
            }

            if (entry.Session is { State: AcpConnectionState.Connected } existing)
            {
                return existing;
            }

            if (entry.Session is not null)
            {
                AcpSessionClient stale = entry.Session;
                entry.Session = null;
                await stale.DisposeAsync().ConfigureAwait(false);
            }

            string? secret = null;
            if (entry.Profile.Kind == GatewayProfileKind.RemoteWss &&
                !string.IsNullOrWhiteSpace(entry.Profile.CredentialKey))
            {
                secret = await _credentialVault.LoadSecretAsync(entry.Profile.CredentialKey, cancellationToken)
                    .ConfigureAwait(false);
            }

            var options = new AcpSessionOptions
            {
                TransportFactory = () => _transportFactory(entry.Profile, secret),
                AdminKey = optionOverrides?.AdminKey ?? secret,
                ClientName = optionOverrides?.ClientName ?? Acp.Protocol.AcpProtocolConstants.DefaultClientName,
                ClientVersion = optionOverrides?.ClientVersion ?? Acp.Protocol.AcpProtocolConstants.DefaultClientVersion,
                HandshakeTimeout = optionOverrides?.HandshakeTimeout ?? TimeSpan.FromSeconds(10),
                RpcTimeout = optionOverrides?.RpcTimeout ?? TimeSpan.FromSeconds(30),
                KeepAliveIdleInterval = optionOverrides?.KeepAliveIdleInterval ?? TimeSpan.FromSeconds(15),
                KeepAliveTimeout = optionOverrides?.KeepAliveTimeout ?? TimeSpan.FromSeconds(10),
                AutoReconnect = optionOverrides?.AutoReconnect ?? true,
                ReconnectDelays = optionOverrides?.ReconnectDelays ?? AcpSessionOptions.DefaultReconnectDelays,
            };

            var session = new AcpSessionClient(options);
            session.StateChanged += state =>
            {
                if (!ReferenceEquals(entry.Session, session))
                {
                    return;
                }

                entry.ConnectionState = state;
                GatewayStateChanged?.Invoke(entry);
            };

            entry.Session = session;
            entry.LastError = null;

            try
            {
                await session.ConnectAsync(cancellationToken).ConfigureAwait(false);
                if (ReferenceEquals(entry.Session, session))
                {
                    entry.ConnectionState = session.State;
                    GatewayStateChanged?.Invoke(entry);
                }

                return session;
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(entry.Session, session))
                {
                    entry.LastError = ex.Message;
                    entry.ConnectionState = AcpConnectionState.Disconnected;
                    entry.Session = null;
                    GatewayStateChanged?.Invoke(entry);
                }

                await session.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            profileLock.Release();
        }
    }

    /// <summary>
    /// Verifies a connection against <paramref name="updatedProfile"/> and <paramref name="adminKey"/>
    /// before mutating the stored profile, credential vault, or active session. If verification fails,
    /// the existing profile, credential, and session stay completely untouched.
    /// </summary>
    public async Task<AcpSessionClient> UpdateAndReconnectRemoteProfileAsync(
        GatewayProfile updatedProfile,
        string adminKey,
        bool rememberCredential,
        AcpSessionOptions? optionOverrides = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updatedProfile);
        ArgumentException.ThrowIfNullOrEmpty(adminKey);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ValidateProfile(updatedProfile);

        if (updatedProfile.Kind != GatewayProfileKind.RemoteWss)
        {
            throw new InvalidOperationException("Only remote WSS profiles can be updated and re-authenticated.");
        }

        if (GatewayEndpointPolicy.IsCleartextBlocked(updatedProfile))
        {
            throw new InvalidOperationException(Locale.T(
                "已拦截非本机明文连接（ws:// / http://）。请改用 wss:// / https://，或在可信局域网 / VPN 环境中显式允许明文连接。",
                "Blocked insecure cleartext connection (ws:// / http://) to a non-loopback host. Use wss:// / https:// or explicitly allow cleartext for a trusted LAN/VPN."));
        }

        SemaphoreSlim profileLock = GetProfileLock(updatedProfile.Id);
        await profileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (!_entries.TryGetValue(updatedProfile.Id, out GatewayWorkspaceEntry? entry))
            {
                throw new KeyNotFoundException($"Gateway profile '{updatedProfile.Id}' not found.");
            }

            if (entry.Profile.Kind != GatewayProfileKind.RemoteWss)
            {
                throw new InvalidOperationException($"Gateway profile '{updatedProfile.Id}' is not a remote WSS profile.");
            }

            string credKey = !string.IsNullOrWhiteSpace(updatedProfile.CredentialKey)
                ? updatedProfile.CredentialKey
                : (!string.IsNullOrWhiteSpace(entry.Profile.CredentialKey)
                    ? entry.Profile.CredentialKey
                    : $"gateway:{updatedProfile.Id}:admin_key");
            GatewayProfile finalProfile = updatedProfile with { CredentialKey = credKey };

            var options = new AcpSessionOptions
            {
                TransportFactory = () => _transportFactory(finalProfile, adminKey),
                AdminKey = optionOverrides?.AdminKey ?? adminKey,
                ClientName = optionOverrides?.ClientName ?? Acp.Protocol.AcpProtocolConstants.DefaultClientName,
                ClientVersion = optionOverrides?.ClientVersion ?? Acp.Protocol.AcpProtocolConstants.DefaultClientVersion,
                HandshakeTimeout = optionOverrides?.HandshakeTimeout ?? TimeSpan.FromSeconds(10),
                RpcTimeout = optionOverrides?.RpcTimeout ?? TimeSpan.FromSeconds(30),
                KeepAliveIdleInterval = optionOverrides?.KeepAliveIdleInterval ?? TimeSpan.FromSeconds(15),
                KeepAliveTimeout = optionOverrides?.KeepAliveTimeout ?? TimeSpan.FromSeconds(10),
                AutoReconnect = optionOverrides?.AutoReconnect ?? true,
                ReconnectDelays = optionOverrides?.ReconnectDelays ?? AcpSessionOptions.DefaultReconnectDelays,
            };

            var nextSession = new AcpSessionClient(options);
            try
            {
                await nextSession.ConnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await nextSession.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            // Verification succeeded; atomically commit credential, profile, and live session.
            try
            {
                await _credentialVault.SaveSecretAsync(credKey, adminKey, sessionOnly: !rememberCredential, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                await nextSession.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            nextSession.StateChanged += state =>
            {
                if (!ReferenceEquals(entry.Session, nextSession))
                {
                    return;
                }

                entry.ConnectionState = state;
                GatewayStateChanged?.Invoke(entry);
            };

            AcpSessionClient? oldSession = entry.Session;
            entry.Profile = finalProfile;
            entry.Session = nextSession;
            entry.LastError = null;
            entry.ConnectionState = nextSession.State;

            if (oldSession is not null)
            {
                try
                {
                    await oldSession.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Old session disposal must not undo the committed update.
                }
            }

            GatewayUpdated?.Invoke(entry);
            GatewayStateChanged?.Invoke(entry);
            return nextSession;
        }
        finally
        {
            profileLock.Release();
        }
    }

    public async Task DisconnectAsync(string profileId)
    {
        SemaphoreSlim profileLock = GetProfileLock(profileId);
        await profileLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_entries.TryGetValue(profileId, out GatewayWorkspaceEntry? entry))
            {
                return;
            }

            AcpSessionClient? session = entry.Session;
            entry.Session = null;
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }

            entry.ConnectionState = AcpConnectionState.Disconnected;
            GatewayStateChanged?.Invoke(entry);
        }
        finally
        {
            profileLock.Release();
        }
    }

    public async Task<bool> RemoveProfileAsync(string profileId)
    {
        SemaphoreSlim profileLock = GetProfileLock(profileId);
        await profileLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_entries.TryRemove(profileId, out GatewayWorkspaceEntry? entry))
            {
                return false;
            }

            AcpSessionClient? session = entry.Session;
            entry.Session = null;
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }

            string? nextActive = null;
            bool activeChanged = false;
            lock (_orderLock)
            {
                _profileOrder.Remove(profileId);
                if (string.Equals(_activeGatewayId, profileId, StringComparison.Ordinal))
                {
                    _activeGatewayId = _profileOrder.Count > 0 ? _profileOrder[0] : null;
                    nextActive = _activeGatewayId;
                    activeChanged = true;
                }
            }

            GatewayRemoved?.Invoke(profileId);
            if (activeChanged)
            {
                ActiveGatewayChanged?.Invoke(nextActive);
            }

            return true;
        }
        finally
        {
            profileLock.Release();
        }
    }

    public WorkspaceProfilesDocument ExportProfilesDocument()
    {
        return new WorkspaceProfilesDocument
        {
            Version = 1,
            ActiveProfileId = ActiveGatewayId,
            Profiles = GetGateways().Select(static e => e.Profile).ToList(),
        };
    }

    /// <summary>
    /// Loads profiles from a persisted document, automatically filtering out <see cref="GatewayProfileKind.LocalIpc"/>
    /// entries on macOS.
    /// </summary>
    public int LoadProfilesDocument(WorkspaceProfilesDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        int loaded = 0;

        foreach (GatewayProfile profile in document.Profiles ?? [])
        {
            if (profile is null)
            {
                continue;
            }

            if (profile.Kind == GatewayProfileKind.LocalIpc && !SupportsLocalGateways)
            {
                continue;
            }

            if (!_entries.ContainsKey(profile.Id))
            {
                AddProfile(profile);
                loaded++;
            }
        }

        if (!string.IsNullOrEmpty(document.ActiveProfileId) && _entries.ContainsKey(document.ActiveProfileId))
        {
            SetActiveGateway(document.ActiveProfileId);
        }

        return loaded;
    }

    private void ValidateProfile(GatewayProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.Id))
        {
            throw new ArgumentException("Profile Id is required.", nameof(profile));
        }

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            throw new ArgumentException("Profile Name is required.", nameof(profile));
        }

        if (profile.Kind == GatewayProfileKind.LocalIpc)
        {
            if (!SupportsLocalGateways)
            {
                throw new PlatformNotSupportedException("Local IPC gateway profiles are disabled on macOS.");
            }

            if (string.IsNullOrWhiteSpace(profile.DataDir))
            {
                throw new ArgumentException("Local IPC profile requires DataDir.", nameof(profile));
            }
        }
        else if (profile.Kind == GatewayProfileKind.RemoteWss)
        {
            if (string.IsNullOrWhiteSpace(profile.RemoteEndpoint) ||
                !Uri.TryCreate(profile.RemoteEndpoint, UriKind.Absolute, out _))
            {
                throw new ArgumentException("Remote WSS profile requires a valid absolute RemoteEndpoint URI.", nameof(profile));
            }
        }
    }

    private static IAcpTransport CreateDefaultTransport(GatewayProfile profile, string? secret)
    {
        if (profile.Kind == GatewayProfileKind.LocalIpc)
        {
            return OperatingSystem.IsWindows()
                ? new NamedPipeAcpTransport(profile.DataDir!)
                : new UnixSocketAcpTransport(profile.DataDir!);
        }

        return new WebSocketAcpTransport(new Uri(profile.RemoteEndpoint!, UriKind.Absolute));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (GatewayWorkspaceEntry entry in _entries.Values)
        {
            if (entry.Session is not null)
            {
                await entry.Session.DisposeAsync().ConfigureAwait(false);
                entry.Session = null;
            }
        }

        _entries.Clear();
        lock (_orderLock)
        {
            _profileOrder.Clear();
        }
    }
}
