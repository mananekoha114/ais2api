// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.Core.Diagnostics;

/// <summary>One file of the bundle and what happened to it: <c>ok</c>, <c>ok:truncated</c>, <c>skipped:&lt;reason&gt;</c> or <c>error:&lt;code&gt;</c>.</summary>
public sealed record DiagnosticsBundleSection(string Path, string Status)
{
    public bool IsIncluded => Status.StartsWith("ok", StringComparison.Ordinal);
}

/// <summary>
/// Builds the diagnostics zip: <c>README.txt</c>, <c>manifest.json</c> and the files added, in order.
/// Text is redacted again line by line as a second line of defense; JSON that is already built from
/// allowlisted fields goes in as it is. Each file and the whole bundle have a size limit.
/// </summary>
public sealed class DiagnosticsBundleBuilder
{
    public const int Format = 1;

    /// <summary>Limit of the uncompressed files together.</summary>
    public const int MaxTotalBytes = 2 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly DiagnosticsRedactor _redactor;
    private readonly DateTimeOffset _generatedAt;
    private readonly List<(string Path, byte[] Content)> _files = [];
    private readonly List<DiagnosticsBundleSection> _sections = [];
    private DebugLoggingStateDto? _debugLogging;
    private long _totalBytes;

    public DiagnosticsBundleBuilder(DiagnosticsRedactor redactor, DateTimeOffset generatedAt)
    {
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        _generatedAt = generatedAt;
    }

    public IReadOnlyList<DiagnosticsBundleSection> Sections => _sections;

    /// <summary>
    /// Adds a text file. Each line is redacted unless <paramref name="redact"/> is false; text over
    /// <paramref name="maxBytes"/> keeps its last lines.
    /// </summary>
    public void AddText(string path, string text, int maxBytes, bool redact = true)
    {
        byte[] bytes = Utf8.GetBytes(text);
        bool truncated = false;
        if (bytes.Length > maxBytes)
        {
            bytes = KeepLastLines(bytes, maxBytes);
            truncated = true;
        }

        if (redact)
        {
            string body = RedactLines(Utf8.GetString(bytes));
            bytes = Utf8.GetBytes(body);
            if (bytes.Length > maxBytes)
            {
                bytes = KeepLastLines(bytes, maxBytes);
                truncated = true;
            }
        }

        Add(path, bytes, truncated ? "ok:truncated" : "ok");
    }

    /// <summary>Adds JSON that is already safe to share, for example the gateway's allowlisted report; skipped when over <paramref name="maxBytes"/>.</summary>
    public void AddJson(string path, string json, int maxBytes)
    {
        byte[] bytes = Utf8.GetBytes(json);
        if (bytes.Length > maxBytes)
        {
            Skip(path, "too_large");
            return;
        }

        Add(path, bytes, "ok");
    }

    public void Skip(string path, string reason) => _sections.Add(new DiagnosticsBundleSection(path, "skipped:" + reason));

    public void Fail(string path, string code) => _sections.Add(new DiagnosticsBundleSection(path, "error:" + code));

    /// <summary>Records allowlisted gateway debug-logging metadata in <c>manifest.json</c>.</summary>
    public void SetDebugLogging(DebugLoggingStateDto? state) => _debugLogging = state;

    /// <summary>The zip's bytes; README and manifest come first.</summary>
    public byte[] Build(string clientVersion, string? gatewayVersion, DebugLoggingStateDto? debugLogging = null)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "README.txt", Utf8.GetBytes(DiagnosticsBundleText.Readme));
            Write(zip, "manifest.json", BuildManifest(clientVersion, gatewayVersion, debugLogging ?? _debugLogging));
            foreach ((string path, byte[] content) in _files)
            {
                Write(zip, path, content);
            }
        }

        return output.ToArray();
    }

    private void Add(string path, byte[] bytes, string status)
    {
        if (_totalBytes + bytes.Length > MaxTotalBytes)
        {
            Skip(path, "size_limit");
            return;
        }

        _totalBytes += bytes.Length;
        _files.Add((path, bytes));
        _sections.Add(new DiagnosticsBundleSection(path, status));
    }

    private string RedactLines(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            builder.Append(_redactor.Scrub(line)).Append('\n');
        }

        return builder.ToString().TrimEnd('\n') + "\n";
    }

    internal static byte[] KeepLastLines(byte[] bytes, int maxBytes)
    {
        if (maxBytes <= 0 || bytes.Length == 0)
        {
            return [];
        }

        if (bytes.Length <= maxBytes)
        {
            return bytes;
        }

        int start = bytes.Length - maxBytes;
        if (start > 0 && bytes[start - 1] == (byte)'\n')
        {
            return bytes[start..];
        }

        int newline = Array.IndexOf(bytes, (byte)'\n', start);
        if (newline >= 0 && newline + 1 < bytes.Length)
        {
            start = newline + 1;
        }
        else
        {
            // Slicing mid-line: advance past UTF-8 continuation bytes (10xxxxxx) so we never split a code point.
            while (start < bytes.Length && (bytes[start] & 0xC0) == 0x80)
            {
                start++;
            }
        }

        return bytes[start..];
    }

    private byte[] BuildManifest(string clientVersion, string? gatewayVersion, DebugLoggingStateDto? debugLogging)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("bundle", "ais2api-client-diagnostics");
            writer.WriteNumber("format", Format);
            writer.WriteString("generated_at", _generatedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteString("client_version", clientVersion);
            if (gatewayVersion is null)
            {
                writer.WriteNull("gateway_version");
            }
            else
            {
                writer.WriteString("gateway_version", gatewayVersion);
            }

            if (debugLogging is not null)
            {
                writer.WritePropertyName("debug_logging");
                writer.WriteStartObject();
                writer.WriteBoolean("active", debugLogging.Active);
                writer.WriteNumber("started_at_ms", Math.Max(0L, debugLogging.StartedAtMs));
                writer.WriteNumber("expires_at_ms", Math.Max(0L, debugLogging.ExpiresAtMs));
                writer.WriteNumber("duration_seconds", Math.Max(0L, debugLogging.DurationSeconds));
                writer.WriteNumber("remaining_seconds", Math.Max(0L, debugLogging.RemainingSeconds));
                writer.WriteString("effective_level", AllowlistedLogLevel(debugLogging.EffectiveLevel));
                writer.WriteString("configured_level", AllowlistedLogLevel(debugLogging.ConfiguredLevel));
                writer.WriteString("effective_http_audit", AllowlistedHttpAudit(debugLogging.EffectiveHttpAudit));
                writer.WriteString("configured_http_audit", AllowlistedHttpAudit(debugLogging.ConfiguredHttpAudit));
                writer.WriteEndObject();
            }

            writer.WriteStartArray("sections");
            foreach (DiagnosticsBundleSection section in _sections)
            {
                writer.WriteStartObject();
                writer.WriteString("path", section.Path);
                writer.WriteString("status", section.Status);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private static string AllowlistedLogLevel(string? value) =>
        value is "debug" or "info" or "warn" or "error" ? value : string.Empty;

    private static string AllowlistedHttpAudit(string? value) =>
        value is "off" or "errors" or "all" ? value : string.Empty;

    private void Write(ZipArchive zip, string path, byte[] content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        DateTimeOffset stamp = _generatedAt.Year < 1980 ? new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero) : _generatedAt;
        entry.LastWriteTime = stamp;
        using Stream stream = entry.Open();
        stream.Write(content);
    }
}
