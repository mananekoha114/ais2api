// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Diagnostics;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class DiagnosticsBundleBuilderTests
{
    private static readonly DiagnosticsRedactor Redactor = new("PlantedUser", "PLANTED-PC", @"C:\Users\PlantedUser");
    private static readonly DateTimeOffset At = new(2026, 12, 4, 13, 5, 0, TimeSpan.Zero);

    [Fact]
    public void Build_PutsReadmeAndManifestFirst_AndListsEverySectionWithItsStatus()
    {
        var builder = new DiagnosticsBundleBuilder(Redactor, At);
        builder.AddJson("gateway/report.json", """{"format":2}""", 1024);
        builder.Skip("logs/service-stderr.log", "not_selected");
        builder.Fail("logs/camoufox-latest.log", "timeout");
        builder.AddText("client/events.jsonl", "{\"event\":\"a\"}\n{\"event\":\"b\"}", 1024);

        Dictionary<string, string> zip = ReadZip(builder.Build("0.2.0", null));

        Assert.Equal(["README.txt", "manifest.json", "gateway/report.json", "client/events.jsonl"], zip.Keys);
        Assert.Contains("ais2api", zip["README.txt"], StringComparison.Ordinal);
        using JsonDocument manifest = JsonDocument.Parse(zip["manifest.json"]);
        JsonElement root = manifest.RootElement;
        Assert.Equal(DiagnosticsBundleBuilder.Format, root.GetProperty("format").GetInt32());
        Assert.Equal("2026-12-04T13:05:00Z", root.GetProperty("generated_at").GetString());
        Assert.Equal("0.2.0", root.GetProperty("client_version").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("gateway_version").ValueKind);
        Assert.Equal(
            [("gateway/report.json", "ok"), ("logs/service-stderr.log", "skipped:not_selected"),
             ("logs/camoufox-latest.log", "error:timeout"), ("client/events.jsonl", "ok")],
            root.GetProperty("sections").EnumerateArray().Select(static s => (s.GetProperty("path").GetString()!, s.GetProperty("status").GetString()!)));
        Assert.Equal("{\"event\":\"a\"}\n{\"event\":\"b\"}\n", zip["client/events.jsonl"]);
    }

    [Fact]
    public void AddText_RedactsEachLineUnlessAskedNotTo()
    {
        var builder = new DiagnosticsBundleBuilder(Redactor, At);
        builder.AddText("a.txt", "mail planted@example.com\r\nhome C:\\Users\\PlantedUser\\data", 1024);
        builder.AddText("b.txt", "mail planted@example.com", 1024, redact: false);

        Dictionary<string, string> zip = ReadZip(builder.Build("0.2.0", "0.2.0"));

        Assert.Equal("mail <email>\nhome ~\\data\n", zip["a.txt"]);
        Assert.Equal("mail planted@example.com", zip["b.txt"]);
    }

    [Fact]
    public void LargeParts_KeepTheirLastLines_OrAreLeftOut()
    {
        var builder = new DiagnosticsBundleBuilder(Redactor, At);
        string lines = string.Join('\n', Enumerable.Range(0, 100).Select(static i => $"line {i:D3}"));
        builder.AddText("long.txt", lines, 64);
        builder.AddJson("big.json", "[" + new string('1', 200) + "]", 64);

        Dictionary<string, string> zip = ReadZip(builder.Build("0.2.0", null));

        Assert.True(Encoding.UTF8.GetByteCount(zip["long.txt"]) <= 64);
        Assert.StartsWith("line ", zip["long.txt"], StringComparison.Ordinal);
        Assert.EndsWith("line 099\n", zip["long.txt"], StringComparison.Ordinal);
        Assert.DoesNotContain("big.json", zip.Keys);
        Assert.Equal(
            [("long.txt", "ok:truncated"), ("big.json", "skipped:too_large")],
            builder.Sections.Select(static s => (s.Path, s.Status)));
    }

    [Fact]
    public void TheWholeBundle_StaysUnderItsSizeLimit()
    {
        var builder = new DiagnosticsBundleBuilder(Redactor, At);
        string chunk = string.Join('\n', Enumerable.Repeat(new string('a', 1000), 900));
        builder.AddText("one.txt", chunk, int.MaxValue, redact: false);
        builder.AddText("two.txt", chunk, int.MaxValue, redact: false);
        builder.AddText("three.txt", chunk, int.MaxValue, redact: false);

        Assert.Equal(["ok", "ok", "skipped:size_limit"], builder.Sections.Select(static s => s.Status));
    }

    [Fact]
    public void WithHosts_MasksKnownHostsWithoutAScheme_AndKeepsLoopbackAndGoogle()
    {
        DiagnosticsRedactor redactor = Redactor.WithHosts(["planted-gateway.example.net", "127.0.0.1", "aistudio.google.com", "ab", null]);

        Assert.Equal("TLS failed for <host> (port 443)", redactor.Scrub("TLS failed for planted-gateway.example.net (port 443)"));
        Assert.Equal("wss://<host>/api/acp/v1", redactor.Scrub("wss://planted-gateway.example.net/api/acp/v1"));
        Assert.Equal("sub.planted-gateway.example.net is another host", redactor.Scrub("sub.planted-gateway.example.net is another host"));
        Assert.Equal("aistudio.google.com and 127.0.0.1", redactor.Scrub("aistudio.google.com and 127.0.0.1"));
        Assert.Equal("planted-gateway.example.net", Redactor.Scrub("planted-gateway.example.net"));
    }

    [Fact]
    public void Redactor_MasksSapisidHashHeadersProxyCredsQueryKeyBase64AndJwt_WithoutManglingPaths()
    {
        const string sapisidHash = "SAPISIDHASH 1764583200_a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2";
        const string sapisid1p = "SAPISID1PHASH 1764583200_deadbeef0123456789abcdef0123456789abcdef";
        const string sapisid3p = "SAPISID3PHASH 1764583200_cafebabe0123456789abcdef0123456789abcdef";
        const string jwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U";
        const string base64Secret = "YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY3ODkw+/==";
        const string sample =
            $"Authorization: {sapisidHash} {sapisid1p} {sapisid3p}\n" +
            "X-Goog-Api-Key: secretGoogKey999 X-Api-Key: secretApiKey888 X-Cookie-Import-Key=secretImport777\n" +
            "Proxy-Authorization: Basic dXNlcjpwYXNz\n" +
            "proxy=socks5://alice:s3cr3tPass@proxy.corp.example:1080\n" +
            "GET /v1beta/models/gemini:generateContent?key=MyRawQueryKey123&alt=sse\n" +
            $"jwt={jwt} b64={base64Secret}\n" +
            "path=/usr/local/lib/ais2api-0.3.0/service.log version=Firefox/158.0.1.41";

        string scrubbed = Redactor.Scrub(sample);

        Assert.DoesNotContain("a1b2c3d4e5f6", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("deadbeef0123", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("cafebabe0123", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("secretGoogKey999", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("secretApiKey888", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("secretImport777", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("dXNlcjpwYXNz", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3tPass", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("MyRawQueryKey123", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("YWJjZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXoxMjM0NTY3ODkw", scrubbed, StringComparison.Ordinal);

        Assert.Contains("SAPISIDHASH ***", scrubbed, StringComparison.Ordinal);
        Assert.Contains("SAPISID1PHASH ***", scrubbed, StringComparison.Ordinal);
        Assert.Contains("SAPISID3PHASH ***", scrubbed, StringComparison.Ordinal);
        Assert.Contains("/usr/local/lib/ais2api-0.3.0/service.log", scrubbed, StringComparison.Ordinal);
        Assert.Contains("Firefox/158.0.1.41", scrubbed, StringComparison.Ordinal);
    }

    [Fact]
    public void LogRedactionExporter_RedactsSecretArraysObjectsPrimitives_AndPreservesSafeCookieConfigKeys()
    {
        const string jsonLine =
            """{"cookies":["SID=secret1","SAPISID=secret2"],"authorization":{"scheme":"Bearer","value":"abc"},"thought_signature":{"blob":"raw"},"x-goog-api-key":"goog123","session_token":987654,"cookie_import_max_accounts":8,"cookie_import_timeout_seconds":45}""";

        string redacted = LogRedactionExporter.RedactToString([jsonLine], isJsonLines: true, Redactor).Trim();
        using JsonDocument doc = JsonDocument.Parse(redacted);
        JsonElement root = doc.RootElement;

        Assert.Equal("<redacted>", root.GetProperty("cookies").GetString());
        Assert.Equal("<redacted>", root.GetProperty("authorization").GetString());
        Assert.Equal("<redacted>", root.GetProperty("thought_signature").GetString());
        Assert.Equal("<redacted>", root.GetProperty("x-goog-api-key").GetString());
        Assert.Equal("<redacted>", root.GetProperty("session_token").GetString());
        Assert.Equal(8, root.GetProperty("cookie_import_max_accounts").GetInt32());
        Assert.Equal(45, root.GetProperty("cookie_import_timeout_seconds").GetInt32());
    }

    [Fact]
    public void AddText_TruncatesOnUtf8Boundaries_WithoutCorruptingMultibyteCharacters()
    {
        // A single long line of 3-byte UTF-8 CJK characters (no newlines) sliced at non-multiple-of-3 byte limit.
        string singleLineCjk = string.Concat(Enumerable.Repeat("中文日志测试", 40)); // 240 chars = 720 UTF-8 bytes.
        var builder = new DiagnosticsBundleBuilder(Redactor, At);
        builder.AddText("cjk.log", singleLineCjk, maxBytes: 50, redact: true);

        Dictionary<string, string> zip = ReadZip(builder.Build("0.3.0", null));
        string content = zip["cjk.log"];
        byte[] utf8 = Encoding.UTF8.GetBytes(content);

        Assert.True(utf8.Length <= 50, $"Expected <= 50 bytes, got {utf8.Length}.");
        Assert.DoesNotContain('\uFFFD', content);
        Assert.Equal("ok:truncated", Assert.Single(builder.Sections).Status);

        // Also test expansion during redaction: short emails ("a@b.co" = 6B) expand to "<email>" (7B),
        // requiring UTF-8-safe re-bounding after redaction.
        string expanding = string.Join(' ', Enumerable.Repeat("a@b.co", 10)); // 69B -> redacted ~79B.
        var builder2 = new DiagnosticsBundleBuilder(Redactor, At);
        builder2.AddText("expand.log", expanding, maxBytes: 70, redact: true);
        Dictionary<string, string> zip2 = ReadZip(builder2.Build("0.3.0", null));
        Assert.True(Encoding.UTF8.GetByteCount(zip2["expand.log"]) <= 70);
        Assert.DoesNotContain('\uFFFD', zip2["expand.log"]);
        Assert.Equal("ok:truncated", Assert.Single(builder2.Sections).Status);
    }

    [Fact]
    public void Build_IncludesAllowlistedDebugLoggingMetadata_InManifest()
    {
        var builder = new DiagnosticsBundleBuilder(Redactor, At);
        builder.SetDebugLogging(new DebugLoggingStateDto
        {
            Active = true,
            StartedAtMs = 1764345600000,
            ExpiresAtMs = 1764346200000,
            DurationSeconds = 600,
            RemainingSeconds = 420,
            EffectiveLevel = "debug",
            ConfiguredLevel = "info",
            EffectiveHttpAudit = "all",
            ConfiguredHttpAudit = "errors",
        });

        Dictionary<string, string> zip = ReadZip(builder.Build("0.3.0", "0.3.0"));
        using JsonDocument manifest = JsonDocument.Parse(zip["manifest.json"]);
        JsonElement dbg = manifest.RootElement.GetProperty("debug_logging");
        Assert.True(dbg.GetProperty("active").GetBoolean());
        Assert.Equal(1764345600000L, dbg.GetProperty("started_at_ms").GetInt64());
        Assert.Equal(1764346200000L, dbg.GetProperty("expires_at_ms").GetInt64());
        Assert.Equal(600L, dbg.GetProperty("duration_seconds").GetInt64());
        Assert.Equal(420L, dbg.GetProperty("remaining_seconds").GetInt64());
        Assert.Equal("debug", dbg.GetProperty("effective_level").GetString());
        Assert.Equal("info", dbg.GetProperty("configured_level").GetString());
        Assert.Equal("all", dbg.GetProperty("effective_http_audit").GetString());
        Assert.Equal("errors", dbg.GetProperty("configured_http_audit").GetString());

        // Non-allowlisted values are blanked so unexpected strings cannot leak into manifest.json.
        var builder2 = new DiagnosticsBundleBuilder(Redactor, At);
        byte[] zip2Bytes = builder2.Build("0.3.0", "0.3.0", new DebugLoggingStateDto
        {
            Active = false,
            EffectiveLevel = "planted-secret-level",
            ConfiguredLevel = "info",
            EffectiveHttpAudit = "planted-secret-audit",
            ConfiguredHttpAudit = "off",
        });
        Dictionary<string, string> zip2 = ReadZip(zip2Bytes);
        Assert.DoesNotContain("planted-secret", zip2["manifest.json"], StringComparison.Ordinal);
        using JsonDocument manifest2 = JsonDocument.Parse(zip2["manifest.json"]);
        JsonElement dbg2 = manifest2.RootElement.GetProperty("debug_logging");
        Assert.Equal(string.Empty, dbg2.GetProperty("effective_level").GetString());
        Assert.Equal("info", dbg2.GetProperty("configured_level").GetString());
        Assert.Equal(string.Empty, dbg2.GetProperty("effective_http_audit").GetString());
        Assert.Equal("off", dbg2.GetProperty("configured_http_audit").GetString());
    }

    private static Dictionary<string, string> ReadZip(byte[] bytes)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            entries.Add(entry.FullName, reader.ReadToEnd());
        }

        return entries;
    }
}

public sealed class LogTailReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ais2api-tail-{Guid.NewGuid():N}");

    public LogTailReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void SplitLines_DropsThePartialFirstLine_JsonRecordsAndBlankLines()
    {
        byte[] data = Encoding.UTF8.GetBytes("tial line\r\n{\"event\":\"x\"}\n\nfirst\nsecond\n");

        Assert.Equal(["first", "second"], LogTailReader.SplitLines(data, startsMidFile: true, nonJsonOnly: true));
        Assert.Equal(["tial line", "{\"event\":\"x\"}", "first", "second"], LogTailReader.SplitLines(data, startsMidFile: false));
        Assert.Equal(["second"], LogTailReader.SplitLines(data, startsMidFile: false, maxLines: 1));
    }

    [Fact]
    public void ReadFile_ReadsOnlyTheEndOfALargeFile_AndNullForAMissingOne()
    {
        string path = Path.Combine(_dir, "service.log");
        var text = new StringBuilder();
        for (int i = 0; text.Length < LogTailReader.MaxTailBytes * 2; i++)
        {
            text.Append("line ").Append(i).Append(' ').Append('x', 100).Append('\n');
        }

        text.Append("the last line\n");
        File.WriteAllText(path, text.ToString());

        IReadOnlyList<string> lines = LogTailReader.ReadFile(path, maxLines: 5)!;
        Assert.Equal(5, lines.Count);
        Assert.Equal("the last line", lines[^1]);
        Assert.Null(LogTailReader.ReadFile(Path.Combine(_dir, "missing.log")));
    }

    [Fact]
    public void FindNewestBrowserLog_PicksTheLastWritten_AndIgnoresOtherFiles()
    {
        string logs = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(logs);
        string older = Path.Combine(logs, "camoufox-2.log");
        string newer = Path.Combine(logs, "browser-1.log");
        File.WriteAllText(older, "a");
        File.WriteAllText(newer, "b");
        File.WriteAllText(Path.Combine(logs, "camoufox-3-refused.json"), "c");
        File.WriteAllText(Path.Combine(logs, "other.log"), "d");
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddHours(-1));

        Assert.Equal(newer, LogTailReader.FindNewestBrowserLog(_dir));
        Assert.Null(LogTailReader.FindNewestBrowserLog(Path.Combine(_dir, "nowhere")));
        Assert.True(LogTailReader.IsBrowserLogName("camoufox-20261204.log"));
        Assert.False(LogTailReader.IsBrowserLogName("camoufox-1-refused.png"));
    }
}
