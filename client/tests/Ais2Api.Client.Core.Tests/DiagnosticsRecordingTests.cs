// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Protocol;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class DiagnosticsRedactorTests
{
    private static readonly DiagnosticsRedactor Redactor = new(
        userName: "PlantedUser",
        machineName: "PLANTED-PC",
        homeDirectory: @"C:\Users\Planted Person");

    [Theory]
    [InlineData("Cookie: SAPISID=planted-sapisid-value; __Secure-3PSID=planted3psid", "planted")]
    [InlineData("Authorization: Bearer plantedBearerToken.abc", "plantedBearer")]
    [InlineData("key sk-ais2api-0123456789abcdef0123456789abcdef refused", "0123456789abcdef")]
    [InlineData("google key AIzaSyPlantedPlantedPlantedPlanted0", "AIzaSyPlanted")]
    [InlineData("admin_key=planted-admin-secret was wrong", "planted-admin-secret")]
    [InlineData("\"password\": \"planted-password\"", "planted-password")]
    [InlineData("login as planted.person@example.com failed", "planted.person")]
    [InlineData("account acc_0123abcd4567ef89 is cooling", "acc_0123")]
    [InlineData("socks5://planted-user:planted-pass@proxy.planted.net:1080 refused", "planted")]
    [InlineData("connect to https://gateway.planted.net:8443/api/acp/v1?token=abc failed", "planted")]
    [InlineData("ws://203.0.113.7:18451/api/acp/v1", "203.0.113.7")]
    [InlineData("peer 198.51.100.23 reset the connection", "198.51.100.23")]
    [InlineData("bound to 2001:db8:85a3:0:0:8a2e:370:7334", "2001:db8")]
    [InlineData("bound to fe80::1ff:fe23:4567:890a", "fe80")]
    [InlineData("https://aistudio.google.com/u/3/prompts", "/u/3/")]
    [InlineData(@"C:\Users\Someone Else\AppData\Local\ais2api\data", "Someone")]
    [InlineData(@"{""path"":""C:\\Users\\Someone Else\\data""}", "Someone")]
    [InlineData("/home/plantedlinux/.local/share/ais2api", "plantedlinux")]
    [InlineData("/Users/plantedmac/Library/Application Support/ais2api", "plantedmac")]
    [InlineData("/data/user/0/io.github.planted.app/files/data", "io.github.planted")]
    [InlineData(@"C:\Users\Planted Person\Documents\file.txt", "Planted Person")]
    [InlineData("started by PlantedUser on PLANTED-PC", "Planted")]
    [InlineData("signature 9f8e7d6c5b4a39281706f5e4d3c2b1a0ffeeddccbbaa", "9f8e7d6c5b4a3928")]
    public void Scrub_RemovesPlantedSecret(string input, string planted)
    {
        string scrubbed = Redactor.Scrub(input);
        Assert.DoesNotContain(planted, scrubbed, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("model gemini-3.1-flash-lite answered in 12:34:56.789")]
    [InlineData("listening on http://127.0.0.1:18451/v1")]
    [InlineData("ws://localhost:18451/api/acp/v1")]
    [InlineData("https://aistudio.google.com/prompts/new_chat")]
    [InlineData("Firefox/158.0.1.41 started")]
    [InlineData("exit code 3221225477 after 4.2 s")]
    [InlineData("System.InvalidOperationException: Sequence contains no elements")]
    [InlineData("max_tokens=8192 and token_count=12")]
    public void Scrub_KeepsOrdinaryText(string input)
    {
        Assert.Equal(input, Redactor.Scrub(input));
    }

    [Fact]
    public void ScrubLine_CutsLongLinesAndJoinsLineBreaks()
    {
        string line = Redactor.ScrubLine("first\nsecond " + new string('x', 2000), 64);
        Assert.Equal(64, line.Length);
        Assert.StartsWith("first second ", line);
        Assert.EndsWith("…", line);
    }

    [Fact]
    public void Scrub_ReplacesHomeFolderWithTilde()
    {
        Assert.Equal(@"~\AppData\Local", Redactor.Scrub(@"C:\Users\Planted Person\AppData\Local"));
    }
}

public sealed class ClientEventLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ais2api-events-{Guid.NewGuid():N}");
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private ClientEventLog Create() =>
        new(_dir, "0.2.0", new DiagnosticsRedactor("PlantedUser", "PLANTED-PC", @"C:\Users\PlantedUser"), _clock);

    [Fact]
    public void Record_WritesOneRedactedJsonLine()
    {
        ClientEventLog log = Create();
        log.Record(ClientEventLevel.Warning, "connection", "connection_failed",
            ("kind", GatewayProfileKind.RemoteWss),
            ("attempt", 2),
            ("message", "wss://planted.example.net/api/acp/v1 refused planted@example.com"),
            ("lines", new[] { @"C:\Users\PlantedUser\data\service.log", "SAPISID=planted" }));

        string line = Assert.Single(log.ReadLines());
        using JsonDocument doc = JsonDocument.Parse(line);
        JsonElement root = doc.RootElement;
        Assert.Equal("2026-12-04T08:00:00.000Z", root.GetProperty("ts").GetString());
        Assert.Equal("warning", root.GetProperty("level").GetString());
        Assert.Equal("connection", root.GetProperty("category").GetString());
        Assert.Equal("connection_failed", root.GetProperty("event").GetString());
        Assert.Equal("RemoteWss", root.GetProperty("kind").GetString());
        Assert.Equal(2, root.GetProperty("attempt").GetInt32());
        Assert.DoesNotContain("planted", line, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(@"~\data\service.log", root.GetProperty("lines")[0].GetString());
        Assert.True(File.Exists(Path.Combine(_dir, "diagnostics", "events.jsonl")));
    }

    [Fact]
    public void RecordException_AddsTypeAcpCodeAndInnerException()
    {
        ClientEventLog log = Create();
        var ex = new AcpRpcException("domain.status", 503, "service_unavailable", "planted@example.com is busy");
        log.RecordException("operation", "operation_failed", ex, ("page", "Accounts"));
        log.RecordException("operation", "operation_failed", new InvalidOperationException("outer", new TimeoutException("inner")));

        IReadOnlyList<string> lines = log.ReadLines();
        Assert.Equal(2, lines.Count);
        using JsonDocument first = JsonDocument.Parse(lines[0]);
        Assert.Equal("Ais2Api.Acp.Protocol.AcpRpcException", first.RootElement.GetProperty("exception").GetString());
        Assert.Equal(503, first.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("service_unavailable", first.RootElement.GetProperty("code").GetString());
        Assert.Equal("<email> is busy", first.RootElement.GetProperty("message").GetString());
        Assert.Equal("error", first.RootElement.GetProperty("level").GetString());
        using JsonDocument second = JsonDocument.Parse(lines[1]);
        Assert.Equal("System.TimeoutException", second.RootElement.GetProperty("inner_exception").GetString());
    }

    [Fact]
    public void Record_CountsRepeatsWithinTheWindowInsteadOfWritingThem()
    {
        ClientEventLog log = Create();
        for (int i = 0; i < 5; i++)
        {
            log.Record(ClientEventLevel.Error, "operation", "operation_failed", ("message", "same"));
            _clock.Advance(TimeSpan.FromSeconds(5));
        }

        Assert.Single(log.ReadLines());
        _clock.Advance(ClientEventLog.RepeatWindow);
        log.Record(ClientEventLevel.Error, "operation", "operation_failed", ("message", "same"));
        IReadOnlyList<string> lines = log.ReadLines();
        Assert.Equal(2, lines.Count);
        using JsonDocument doc = JsonDocument.Parse(lines[1]);
        Assert.Equal(4, doc.RootElement.GetProperty("repeats").GetInt32());
    }

    [Fact]
    public void Record_TwoGatewayStartsWithTheSameTiming_AreOneRepeat_UnlessThePidDiffers()
    {
        // Startup times come from Environment.TickCount64, which moves in ~15.6 ms steps on
        // Windows, so two quick restarts often report the same startup_ms.
        ClientEventLog log = Create();
        log.Record(ClientEventLevel.Info, "gateway", "gateway_started", ("initialized_now", false), ("startup_ms", 1016L));
        _clock.Advance(TimeSpan.FromSeconds(3));
        log.Record(ClientEventLevel.Info, "gateway", "gateway_started", ("initialized_now", false), ("startup_ms", 1016L));
        Assert.Single(log.ReadLines());

        log.Clear();
        log.Record(ClientEventLevel.Info, "gateway", "gateway_started", ("pid", 4100), ("initialized_now", false), ("startup_ms", 1016L));
        _clock.Advance(TimeSpan.FromSeconds(3));
        log.Record(ClientEventLevel.Info, "gateway", "gateway_started", ("pid", 4188), ("initialized_now", false), ("startup_ms", 1016L));
        int[] pids = [.. log.ReadLines().Select(static line => JsonDocument.Parse(line).RootElement.GetProperty("pid").GetInt32())];
        Assert.Equal(new[] { 4100, 4188 }, pids);
    }

    [Fact]
    public void Record_RotatesAndKeepsBothFilesInOrder()
    {
        ClientEventLog log = Create();
        string filler = new('x', 900);
        int written = 0;
        while (!File.Exists(log.RotatedFilePath))
        {
            log.Record(ClientEventLevel.Info, "test", "filler", ("sequence", written++), ("text", filler));
        }

        log.Record(ClientEventLevel.Info, "test", "after_rotation", ("sequence", written));
        Assert.True(new FileInfo(log.RotatedFilePath).Length <= ClientEventLog.RotateBytes);
        IReadOnlyList<string> lines = log.ReadLines();
        Assert.Equal(written + 1, lines.Count);
        Assert.Contains("\"after_rotation\"", lines[^1], StringComparison.Ordinal);
        Assert.Contains("\"sequence\":0", lines[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Record_NeverThrowsWhenTheFolderCannotBeCreated()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "diagnostics"), "a file where the folder should be");
        ClientEventLog log = Create();

        log.Record(ClientEventLevel.Error, "test", "unwritable");
        log.WriteCrashReport(new InvalidOperationException("boom"), "test", terminating: true);
        Assert.Empty(log.ReadLines());
        Assert.Empty(log.ReadCrashReports());
    }

    [Fact]
    public void WriteCrashReport_KeepsTheNewestFiveAndRedactsThem()
    {
        ClientEventLog log = Create();
        for (int i = 0; i < 7; i++)
        {
            Exception ex;
            try
            {
                throw new InvalidOperationException($"crash {i} at C:\\Users\\PlantedUser\\x for planted@example.com");
            }
            catch (InvalidOperationException caught)
            {
                ex = caught;
            }

            log.WriteCrashReport(ex, "AppDomain.UnhandledException", terminating: true);
            _clock.Advance(TimeSpan.FromSeconds(61));
        }

        IReadOnlyList<(string Name, string Text)> reports = log.ReadCrashReports();
        Assert.Equal(ClientEventLog.MaxCrashReports, reports.Count);
        Assert.Contains("crash 6", reports[0].Text, StringComparison.Ordinal);
        Assert.Contains("version: 0.2.0", reports[0].Text, StringComparison.Ordinal);
        Assert.Contains("source: AppDomain.UnhandledException (terminating)", reports[0].Text, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException", reports[0].Text, StringComparison.Ordinal);
        Assert.Contains(nameof(WriteCrashReport_KeepsTheNewestFiveAndRedactsThem), reports[0].Text, StringComparison.Ordinal);
        Assert.All(reports, r => Assert.DoesNotContain("planted", r.Text, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(log.ReadLines(), l => l.Contains("\"unhandled_exception\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Clear_DeletesEventsAndCrashReports()
    {
        ClientEventLog log = Create();
        log.Record(ClientEventLevel.Info, "test", "something");
        log.WriteCrashReport(new InvalidOperationException("boom"), "test", terminating: false);
        log.Clear();
        Assert.Empty(log.ReadLines());
        Assert.Empty(log.ReadCrashReports());
        log.Record(ClientEventLevel.Info, "test", "something");
        Assert.Single(log.ReadLines());
    }

    [Fact]
    public void CorruptSettingsAndWorkspaceFilesAreRecorded()
    {
        ClientEventLog log = Create();
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, ClientSettingsStore.FileName), "{ not json");
        File.WriteAllText(Path.Combine(_dir, WorkspaceStore.FileName), "{ not json");

        new ClientSettingsStore(_dir, log).Load();
        new WorkspaceStore(_dir, log).Load();

        IReadOnlyList<string> lines = log.ReadLines();
        Assert.Contains(lines, l => l.Contains("\"settings_file_unreadable\"", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("\"workspace_file_unreadable\"", StringComparison.Ordinal));
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}

public sealed class GatewayOutputTailTests
{
    [Fact]
    public void Add_SkipsJsonRecordsAndBlankLinesAndKeepsTheLast()
    {
        var tail = new GatewayOutputTail(capacity: 3);
        tail.Add("{\"event\":\"listening\",\"port\":18451}");
        tail.Add("   ");
        tail.Add(null);
        for (int i = 0; i < 5; i++)
        {
            tail.Add($"line {i}");
        }

        Assert.Equal(["line 2", "line 3", "line 4"], tail.Snapshot());
        Assert.Equal(["line 4"], tail.Snapshot(1));
        tail.Clear();
        Assert.Empty(tail.Snapshot());
    }
}
