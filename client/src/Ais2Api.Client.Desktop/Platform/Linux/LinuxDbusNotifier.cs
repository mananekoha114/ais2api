// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Tmds.DBus.Protocol;

namespace Ais2Api.Client.Desktop.Platform.Linux;

/// <summary>
/// Sends Linux desktop notifications via <c>org.freedesktop.Notifications.Notify</c> over the
/// D-Bus session bus using <see cref="Tmds.DBus.Protocol"/> with lazy connection caching,
/// automatic reconnect, and a 3-second timeout.
/// </summary>
public sealed class LinuxDbusNotifier : IDisposable
{
    private const string NotificationsDestination = "org.freedesktop.Notifications";
    private const string NotificationsPath = "/org/freedesktop/Notifications";
    private const string NotificationsInterface = "org.freedesktop.Notifications";
    private const string NotifyMember = "Notify";
    private const string NotifySignature = "susssasa{sv}i";
    private const string AppName = "ais2api";
    private const string AppIcon = "ais2api-client";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string? _sessionAddressOverride;
    private readonly TimeSpan _timeout;

    private DBusConnection? _connection;
    private string? _connectedAddress;
    private bool _disposed;

    public LinuxDbusNotifier(
        string? sessionAddressOverride = null,
        TimeSpan? timeout = null)
    {
        _sessionAddressOverride = sessionAddressOverride;
        _timeout = timeout is { Ticks: > 0 } t ? t : DefaultTimeout;
    }

    public async ValueTask<bool> ShowNotificationAsync(
        string title,
        string message,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed))
        {
            return false;
        }

        string? address = _sessionAddressOverride is not null
            ? _sessionAddressOverride
            : DBusAddress.Session;
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        CancellationToken effectiveToken = timeoutCts.Token;

        bool acquired = false;
        try
        {
            await _gate.WaitAsync(effectiveToken).ConfigureAwait(false);
            acquired = true;

            if (_disposed)
            {
                return false;
            }

            bool reusedExisting = _connection is not null &&
                string.Equals(_connectedAddress, address, StringComparison.Ordinal) &&
                !_connection.DisconnectedAsync().IsCompleted;

            try
            {
                DBusConnection conn = await EnsureConnectedAsync(address, effectiveToken).ConfigureAwait(false);
                await SendNotifyAsync(conn, title, message, effectiveToken).ConfigureAwait(false);
                return true;
            }
            catch when (reusedExisting && !effectiveToken.IsCancellationRequested)
            {
                ResetConnectionLocked();
                DBusConnection conn = await EnsureConnectedAsync(address, effectiveToken).ConfigureAwait(false);
                await SendNotifyAsync(conn, title, message, effectiveToken).ConfigureAwait(false);
                return true;
            }
        }
        catch
        {
            if (acquired)
            {
                ResetConnectionLocked();
            }

            return false;
        }
        finally
        {
            if (acquired)
            {
                _gate.Release();
            }
        }
    }

    private async Task<DBusConnection> EnsureConnectedAsync(string address, CancellationToken cancellationToken)
    {
        if (_connection is not null &&
            string.Equals(_connectedAddress, address, StringComparison.Ordinal) &&
            !_connection.DisconnectedAsync().IsCompleted)
        {
            return _connection;
        }

        ResetConnectionLocked();

        var options = new DBusConnectionOptions(address)
        {
            AutoConnect = false,
        };
        var connection = new DBusConnection(options);
        try
        {
            await connection.ConnectAsync().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
            _connection = connection;
            _connectedAddress = address;
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static async Task SendNotifyAsync(
        DBusConnection connection,
        string title,
        string message,
        CancellationToken cancellationToken)
    {
        MessageBuffer buffer;
        using (MessageWriter writer = connection.GetMessageWriter())
        {
            writer.WriteMethodCallHeader(
                destination: NotificationsDestination,
                path: NotificationsPath,
                @interface: NotificationsInterface,
                member: NotifyMember,
                signature: NotifySignature,
                flags: MessageFlags.None);
            writer.WriteString(AppName);
            writer.WriteUInt32(0);
            writer.WriteString(AppIcon);
            writer.WriteString(title ?? string.Empty);
            writer.WriteString(message ?? string.Empty);
            writer.WriteArray(Array.Empty<string>());
            writer.WriteDictionary(Array.Empty<KeyValuePair<string, VariantValue>>());
            writer.WriteInt32(-1);
            buffer = writer.CreateMessage();
        }

        await connection.CallMethodAsync(buffer).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void ResetConnectionLocked()
    {
        DBusConnection? old = _connection;
        _connection = null;
        _connectedAddress = null;
        old?.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
        {
            return;
        }

        if (_gate.Wait(TimeSpan.FromMilliseconds(250)))
        {
            try
            {
                ResetConnectionLocked();
            }
            finally
            {
                _gate.Release();
            }
        }
        else
        {
            _connection?.Dispose();
            _connection = null;
            _connectedAddress = null;
        }

        _gate.Dispose();
    }
}
