// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Diagnostics;
using Ais2Api.Client.Core.Abstractions;

namespace Ais2Api.Client.Desktop.Platform.Vault;

/// <summary>
/// Linux credential vault preferring DBus Secret Service (<c>secret-tool</c>) when a session bus
/// and keyring host are available, with automatic fallback to <see cref="AesFileCredentialVault"/>
/// (<c>chmod 0600</c> keyfile + AES-256-GCM <c>vault.enc</c>).
/// </summary>
public sealed class LinuxSecretServiceVault : ICredentialVault
{
    private const string ServiceAttr = "ais2api-client";

    private readonly AesFileCredentialVault _fallback;
    private readonly ConcurrentDictionary<string, string> _sessionSecrets = new(StringComparer.Ordinal);
    private readonly bool _secretToolAvailable;

    public LinuxSecretServiceVault(string clientStateDir)
    {
        _fallback = new AesFileCredentialVault(clientStateDir);
        _secretToolAvailable = OperatingSystem.IsLinux() && ProbeSecretToolAvailable();
    }

    public bool IsSecretServiceAvailable => _secretToolAvailable;
    public bool IsPersistentStorageAvailable => true;

    public async ValueTask SaveSecretAsync(
        string key,
        string secret,
        bool sessionOnly = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(secret);

        if (sessionOnly)
        {
            _sessionSecrets[key] = secret;
            return;
        }

        _sessionSecrets.TryRemove(key, out _);
        if (_secretToolAvailable && await TryStoreWithSecretToolAsync(key, secret, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await _fallback.SaveSecretAsync(key, secret, sessionOnly: false, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<string?> LoadSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (_sessionSecrets.TryGetValue(key, out string? sessionSecret))
        {
            return sessionSecret;
        }

        if (_secretToolAvailable)
        {
            string? fromKeyring = await TryLookupWithSecretToolAsync(key, cancellationToken).ConfigureAwait(false);
            if (fromKeyring is not null)
            {
                return fromKeyring;
            }
        }

        return await _fallback.LoadSecretAsync(key, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _sessionSecrets.TryRemove(key, out _);

        if (_secretToolAvailable)
        {
            await TryClearWithSecretToolAsync(key, cancellationToken).ConfigureAwait(false);
        }

        await _fallback.DeleteSecretAsync(key, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        _sessionSecrets.Clear();
        if (_secretToolAvailable)
        {
            await TryRunSecretToolAsync(["clear", "service", ServiceAttr], null, cancellationToken).ConfigureAwait(false);
        }

        await _fallback.ClearAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool ProbeSecretToolAvailable()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")))
        {
            return false;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return false;
        }

        foreach (string dir in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (File.Exists(Path.Combine(dir, "secret-tool")))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<bool> TryStoreWithSecretToolAsync(string key, string secret, CancellationToken ct)
    {
        (int code, _) = await TryRunSecretToolAsync(
            ["store", "--label=ais2api", "service", ServiceAttr, "account", key],
            secret,
            ct).ConfigureAwait(false);
        return code == 0;
    }

    private static async Task<string?> TryLookupWithSecretToolAsync(string key, CancellationToken ct)
    {
        (int code, string stdout) = await TryRunSecretToolAsync(
            ["lookup", "service", ServiceAttr, "account", key],
            null,
            ct).ConfigureAwait(false);
        return code == 0 ? stdout.TrimEnd('\r', '\n') : null;
    }

    private static Task TryClearWithSecretToolAsync(string key, CancellationToken ct) =>
        TryRunSecretToolAsync(["clear", "service", ServiceAttr, "account", key], null, ct);

    private static async Task<(int ExitCode, string Stdout)> TryRunSecretToolAsync(
        string[] args,
        string? stdinText,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("secret-tool")
            {
                RedirectStandardInput = stdinText is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (-1, string.Empty);
            }

            if (stdinText is not null)
            {
                await proc.StandardInput.WriteAsync(stdinText).ConfigureAwait(false);
                proc.StandardInput.Close();
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            string stdout = await proc.StandardOutput.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return (proc.ExitCode, stdout);
        }
        catch
        {
            return (-1, string.Empty);
        }
    }
}
