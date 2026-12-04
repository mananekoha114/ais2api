// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;

namespace Ais2Api.Client.Desktop.Platform.MacOs;

/// <summary>
/// Sends macOS notifications via <c>/usr/bin/osascript</c>, passing title and message through
/// <c>argv</c> so arbitrary quotes, backslashes, and newlines are never interpolated into
/// AppleScript source code.
/// </summary>
public sealed class MacOsNotificationSender
{
    private const string DefaultOsascriptPath = "/usr/bin/osascript";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    private readonly string _osascriptPath;
    private readonly TimeSpan _timeout;

    public MacOsNotificationSender(
        string? osascriptPathOverride = null,
        TimeSpan? timeout = null)
    {
        _osascriptPath = string.IsNullOrWhiteSpace(osascriptPathOverride)
            ? DefaultOsascriptPath
            : osascriptPathOverride;
        _timeout = timeout is { Ticks: > 0 } t ? t : DefaultTimeout;
    }

    internal static IReadOnlyList<string> BuildArguments(string title, string message) =>
    [
        "-e",
        "on run argv",
        "-e",
        "display notification (item 2 of argv) with title (item 1 of argv)",
        "-e",
        "end run",
        "--",
        title ?? string.Empty,
        message ?? string.Empty,
    ];

    public async ValueTask<bool> ShowNotificationAsync(
        string title,
        string message,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_osascriptPath))
        {
            return false;
        }

        var psi = new ProcessStartInfo
        {
            FileName = _osascriptPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (string arg in BuildArguments(title, message))
        {
            psi.ArgumentList.Add(arg);
        }

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            Task<string> stdoutDrain = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            Task<string> stderrDrain = process.StandardError.ReadToEndAsync(CancellationToken.None);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_timeout);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(process);
                return false;
            }

            await Task.WhenAll(stdoutDrain, stderrDrain).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch
        {
            if (process is not null)
            {
                TryKillProcess(process);
            }

            return false;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process exited concurrently.
        }
    }
}
