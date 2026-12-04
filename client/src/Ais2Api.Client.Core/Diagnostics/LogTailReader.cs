// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;

namespace Ais2Api.Client.Core.Diagnostics;

/// <summary>
/// Reads the last lines of a gateway log for the diagnostics bundle, from disk or from bytes the
/// gateway sent. Lines come back raw; the bundle redacts them.
/// </summary>
public static class LogTailReader
{
    /// <summary>How much of the end of a log is read.</summary>
    public const int MaxTailBytes = 256 * 1024;

    /// <summary>How many lines of each log go into the bundle.</summary>
    public const int DefaultMaxLines = 200;

    /// <summary>
    /// The last <paramref name="maxLines"/> lines of the file; null when it is missing, a link or
    /// cannot be read.
    /// </summary>
    public static IReadOnlyList<string>? ReadFile(string path, int maxLines = DefaultMaxLines, bool nonJsonOnly = false)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, stream.Length - MaxTailBytes);
            stream.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[stream.Length - start];
            int read = 0;
            while (read < buffer.Length)
            {
                int n = stream.Read(buffer, read, buffer.Length - read);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            return SplitLines(buffer.AsSpan(0, read), startsMidFile: start > 0, maxLines, nonJsonOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Splits UTF-8 bytes into lines and keeps the last <paramref name="maxLines"/>. When the bytes
    /// start inside the file, the first, partial line is dropped. Blank lines are skipped, and JSON
    /// records too when <paramref name="nonJsonOnly"/> is set.
    /// </summary>
    public static IReadOnlyList<string> SplitLines(ReadOnlySpan<byte> data, bool startsMidFile, int maxLines = DefaultMaxLines, bool nonJsonOnly = false)
    {
        string text = Encoding.UTF8.GetString(data);
        string[] parts = text.Split('\n');
        var lines = new List<string>();
        for (int i = startsMidFile ? 1 : 0; i < parts.Length; i++)
        {
            string line = parts[i].TrimEnd('\r');
            if (line.Length == 0 || (nonJsonOnly && GatewayOutputTail.IsJsonRecord(line)))
            {
                continue;
            }

            lines.Add(line);
        }

        return lines.Count > maxLines ? lines.GetRange(lines.Count - maxLines, maxLines) : lines;
    }

    /// <summary>Whether a log source name is a browser log (<c>camoufox-*.log</c> or <c>browser-*.log</c>).</summary>
    public static bool IsBrowserLogName(string name) =>
        (name.StartsWith("camoufox-", StringComparison.Ordinal) || name.StartsWith("browser-", StringComparison.Ordinal)) &&
        name.EndsWith(".log", StringComparison.Ordinal);

    /// <summary>The most recently written browser log under <c>&lt;dataDir&gt;/logs</c>, skipping links; null when there is none.</summary>
    public static string? FindNewestBrowserLog(string dataDir)
    {
        try
        {
            var folder = new DirectoryInfo(Path.Combine(dataDir, "logs"));
            if (!folder.Exists || folder.LinkTarget is not null)
            {
                return null;
            }

            return folder.EnumerateFiles("*.log")
                .Where(static f => IsBrowserLogName(f.Name) && f.LinkTarget is null)
                .OrderByDescending(static f => f.LastWriteTimeUtc)
                .ThenByDescending(static f => f.Name, StringComparer.Ordinal)
                .FirstOrDefault()?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
