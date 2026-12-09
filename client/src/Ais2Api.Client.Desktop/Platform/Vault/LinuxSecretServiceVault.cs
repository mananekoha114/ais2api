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
    private readonly Func<string, string, CancellationToken, Task<bool>> _storePrimaryAsync;
    private readonly Func<string, CancellationToken, Task<string?>> _lookupPrimaryAsync;
    private readonly Func<string, CancellationToken, Task> _clearPrimaryKeyAsync;
    private readonly Func<CancellationToken, Task> _clearPrimaryAllAsync;

    public LinuxSecretServiceVault(string clientStateDir)
        : this(
            clientStateDir,
            secretToolAvailable: OperatingSystem.IsLinux() && ProbeSecretToolAvailable(),
            storePrimaryAsync: TryStoreWithSecretToolAsync,
            lookupPrimaryAsync: TryLookupWithSecretToolAsync,
            clearPrimaryKeyAsync: TryClearWithSecretToolAsync,
            clearPrimaryAllAsync: static ct => TryRunSecretToolAsync(["clear", "service", ServiceAttr], null, ct))
    {
    }

    internal LinuxSecretServiceVault(
        string clientStateDir,
        bool secretToolAvailable,
        Func<string, string, CancellationToken, Task<bool>> storePrimaryAsync,
        Func<string, CancellationToken, Task<string?>> lookupPrimaryAsync,
        Func<string, CancellationToken, Task> clearPrimaryKeyAsync,
        Func<CancellationToken, Task> clearPrimaryAllAsync)
    {
        _fallback = new AesFileCredentialVault(clientStateDir);
        _secretToolAvailable = secretToolAvailable;
        _storePrimaryAsync = storePrimaryAsync;
        _lookupPrimaryAsync = lookupPrimaryAsync;
        _clearPrimaryKeyAsync = clearPrimaryKeyAsync;
        _clearPrimaryAllAsync = clearPrimaryAllAsync;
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
        if (_secretToolAvailable && await _storePrimaryAsync(key, secret, cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await _fallback.DeleteSecretAsync(key, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Primary Secret Service save succeeded; ignore stale fallback cleanup failures.
            }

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
            string? fromKeyring = await _lookupPrimaryAsync(key, cancellationToken).ConfigureAwait(false);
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
            await _clearPrimaryKeyAsync(key, cancellationToken).ConfigureAwait(false);
        }

        await _fallback.DeleteSecretAsync(key, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        _sessionSecrets.Clear();
        if (_secretToolAvailable)
        {
            await _clearPrimaryAllAsync(cancellationToken).ConfigureAwait(false);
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

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

            try
            {
                Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                Task<string> stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

                if (stdinText is not null)
                {
                    await proc.StandardInput.WriteAsync(stdinText.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
                    proc.StandardInput.Close();
                }

                await Task.WhenAll(stdoutTask, stderrTask, proc.WaitForExitAsync(timeoutCts.Token)).ConfigureAwait(false);
                return (proc.ExitCode, await stdoutTask.ConfigureAwait(false));
            }
            catch
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Ignore kill failures if process exited concurrently.
                }

                return (-1, string.Empty);
            }
        }
        catch
        {
            return (-1, string.Empty);
        }
    }
}
