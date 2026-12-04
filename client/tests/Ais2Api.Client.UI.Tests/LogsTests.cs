// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The logs page: the source picker, resuming after a pause, tones and the line details.</summary>
public sealed class LogsTests
{
    [Fact]
    public async Task Sources_ComeFromTheGateway_WithTheJournalFirst()
    {
        await using Harness h = await Harness.StartAsync();
        LogsViewModel logs = h.Shell.Logs;
        await logs.RefreshSourcesAsync();

        Assert.Equal(["journal", "service.log", "service.1.log"], logs.Sources.Select(static s => s.Id));
        Assert.Equal(Tr.JournalSourceLabel, logs.Sources[0].Label);
        Assert.Equal(Tr.JournalSourceDetail, logs.Sources[0].Detail);
        Assert.Equal("service.log", logs.Sources[1].Label);
        Assert.Equal(GatewayFormatters.FormatBytes(1_245_184UL), logs.Sources[1].Detail);
        Assert.Equal(0, logs.SelectedSourceIndex);

        logs.SelectedSourceIndex = 2;
        Assert.Equal("service.1.log", logs.SelectedSourceId);

        // A picker resetting its selection while the items are rebuilt leaves the source alone.
        logs.SelectedSourceIndex = -1;
        Assert.Equal("service.1.log", logs.SelectedSourceId);
        await logs.RefreshSourcesAsync();
        Assert.Equal(2, logs.SelectedSourceIndex);

        using (Locale.Override(ClientLanguage.En))
        {
            logs.NotifyLanguageChanged();
            Assert.Equal("Event journal", logs.Sources[0].Label);
        }

        logs.NotifyLanguageChanged();
    }

    [Fact]
    public async Task PausingAndResuming_ContinuesAfterTheLastCursor()
    {
        await using Harness h = await Harness.StartAsync();
        LogsViewModel logs = h.Shell.Logs;
        h.AppendJournal("listening", "maintenance_started", "maintenance_done");

        await logs.StartTailAsync();
        await WaitForAsync(() => logs.VisibleLines.Count == 3);
        Assert.True(logs.IsStreaming);
        await logs.StopTailAsync();
        Assert.False(logs.IsStreaming);

        // New events while paused arrive once on resume, without the earlier lines again.
        h.AppendJournal("http_request", "generation");
        await logs.ToggleTailAsync();
        await WaitForAsync(() => logs.VisibleLines.Count == 5);
        await logs.ToggleTailAsync();
        Assert.False(logs.IsStreaming);

        Assert.Equal(["1", "2", "3", "4", "5"], logs.VisibleLines.Select(static l => l.Cursor));
        Assert.Equal([("", "0"), ("", "3")], h.TailRequests);

        // Clearing keeps the cursor: resuming only brings newer lines.
        logs.ClearBuffer();
        Assert.Empty(logs.VisibleLines);
        Assert.Equal(Tr.NoLogsYet, logs.EmptyText);
        h.AppendJournal("cookie_import");
        await logs.StartTailAsync();
        await WaitForAsync(() => logs.VisibleLines.Count == 1);
        await logs.StopTailAsync();
        Assert.Equal("6", logs.VisibleLines[0].Cursor);
        Assert.Equal(("", "5"), h.TailRequests[^1]);
    }

    [Fact]
    public async Task ChangingTheSource_StartsOverAndMovesARunningStream()
    {
        await using Harness h = await Harness.StartAsync();
        LogsViewModel logs = h.Shell.Logs;
        await logs.RefreshSourcesAsync();
        h.AppendJournal("listening", "generation");

        await logs.StartTailAsync();
        await WaitForAsync(() => logs.VisibleLines.Count == 2);
        logs.SelectedLine = logs.VisibleLines[0];

        logs.SelectedSourceId = "service.log";
        Assert.Null(logs.SelectedLine);
        await WaitForAsync(() => h.TailRequests.Count == 2 && logs.VisibleLines.Count == 2);
        Assert.Equal(("service.log", "0"), h.TailRequests[^1]);
        Assert.All(logs.VisibleLines, static l => Assert.True(l.IsRaw));
        Assert.Equal("2026-12-01 10:00:00 WARN slow upstream", logs.VisibleLines[1].SummaryText);
        await logs.StopTailAsync();
    }

    [Fact]
    public void Tones_ColorTheStripeAndTheEvent()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var logs = new LogsViewModel(ctx);
        logs.IngestStreamChunk(JournalPage(
            (1, """{"timestamp":1764583200,"event":"account_failure","account":"demo-03","status":429}"""),
            (2, """{"timestamp":1764583201,"event":"browser_failure","account":"demo-04","error":"page crashed"}"""),
            (3, """{"timestamp":1764583202,"event":"http_request","method":"GET","path":"/v1/models","status":200}""")));
        logs.IngestStreamChunk(Encoding.UTF8.GetBytes("WARN slow upstream\nplain line\n"));

        Assert.Equal(
            [SemanticTone.Caution, SemanticTone.Critical, SemanticTone.Neutral, SemanticTone.Caution, SemanticTone.Neutral],
            logs.VisibleLines.Select(static l => l.Tone));
        Assert.True(logs.VisibleLines[0].IsCaution);
        Assert.True(logs.VisibleLines[1].IsCritical);
        Assert.False(logs.VisibleLines[2].IsCaution || logs.VisibleLines[2].IsCritical);
        Assert.True(logs.VisibleLines[3].IsRaw);
        Assert.False(logs.VisibleLines[3].IsEvent);
        Assert.True(logs.VisibleLines[0].IsEvent);
        Assert.Equal(Tr.LogLineCount(5, 5), logs.LineCountSummary);

        logs.KeywordFilter = "nothing matches this";
        Assert.False(logs.HasVisibleLines);
        Assert.Equal(Tr.NoMatchingLines, logs.EmptyText);
        Assert.Equal(Tr.LogLineCount(0, 5), logs.LineCountSummary);
    }

    [Fact]
    public void SelectedLine_ShowsIndentedJsonOrTheRawText()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var logs = new LogsViewModel(ctx);
        logs.IngestStreamChunk(JournalPage(
            (7, """{"timestamp":1764583200,"event":"browser_failure","account":"demo-04","error":"页面崩溃","retry":{"attempt":2,"of":[1,2]}}""")));
        logs.IngestStreamChunk(Encoding.UTF8.GetBytes("ERROR upstream boom\n"));
        Assert.False(logs.HasSelectedLine);

        logs.SelectedLine = logs.VisibleLines[0];
        Assert.True(logs.HasSelectedLine);
        Assert.Equal(logs.VisibleLines[0].EventText, logs.SelectedLineTitle);
        Assert.Equal(logs.VisibleLines[0].TimestampText, logs.SelectedLineTime);
        Assert.Equal(
            """
            {
              "timestamp": 1764583200,
              "event": "browser_failure",
              "account": "demo-04",
              "error": "页面崩溃",
              "retry": {
                "attempt": 2,
                "of": [
                  1,
                  2
                ]
              }
            }
            """.ReplaceLineEndings("\n"),
            logs.ExpandedJsonText);

        logs.SelectedLine = logs.VisibleLines[1];
        Assert.Equal("ERROR upstream boom", logs.ExpandedJsonText);
        Assert.Equal(Tr.RawLineEvent, logs.SelectedLineTitle);
        Assert.Equal(string.Empty, logs.SelectedLineTime);

        logs.CloseDetailsCommand.Execute(null);
        Assert.False(logs.HasSelectedLine);
        Assert.Equal(string.Empty, logs.ExpandedJsonText);

        Assert.Equal("not json", LogsViewModel.IndentJson("not json"));
    }

    private static byte[] JournalPage(params (int Cursor, string Record)[] records) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new LogPageDto
            {
                Entries = [.. records.Select(static r => new JournalEntryDto
                {
                    Cursor = r.Cursor.ToString(CultureInfo.InvariantCulture),
                    Record = JsonSerializer.Deserialize(r.Record, AcpJsonContext.Default.DictionaryStringJsonElement)!,
                })],
                NextCursor = records[^1].Cursor.ToString(CultureInfo.InvariantCulture),
            },
            AcpJsonContext.Default.LogPageDto);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    /// <summary>
    /// A gateway whose <c>logs.tail</c> sends, like the real one, the journal entries after the requested
    /// cursor as one page and keeps the stream open; raw sources send two lines.
    /// </summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly ConcurrentQueue<(string Source, string Cursor)> _tailRequests = new();
        private readonly List<string> _journal = [];
        private MockAcpServer? _server;

        public MainShellViewModel Shell { get; private set; } = null!;

        /// <summary>The source and cursor of every <c>logs.tail</c> call, oldest first.</summary>
        public List<(string Source, string Cursor)> TailRequests => [.. _tailRequests];

        public void AppendJournal(params string[] events)
        {
            lock (_journal)
            {
                _journal.AddRange(events);
            }
        }

        public static async Task<Harness> StartAsync()
        {
            var harness = new Harness();
            (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
            harness._server = new MockAcpServer(serverT, harness.HandleAsync);
            await harness._server.StartAsync();

            var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
            harness.Shell = new MainShellViewModel(ctx);
            await harness.Shell.WorkspaceConnect.AttachLocalIpcAsync();
            return harness;
        }

        private async Task<AcpRpcResponseEnvelope?> HandleAsync(string method, JsonElement? p, uint sid, DuplexPipeAcpTransport t)
        {
            if (method == AcpMethods.LogsSources)
            {
                return MockAcpServer.Ok(new LogSourcesResponse
                {
                    Sources =
                    [
                        new LogSourceDto { Id = "journal" },
                        new LogSourceDto { Id = "service.log", Bytes = 1_245_184 },
                        new LogSourceDto { Id = "service.1.log", Bytes = 5_242_880 },
                    ],
                }, AcpJsonContext.Default.LogSourcesResponse);
            }

            if (method != AcpMethods.LogsTail)
            {
                return MockAcpServer.OkJson("{}");
            }

            string source = Read(p, "source");
            string cursor = Read(p, "cursor");
            _tailRequests.Enqueue((source, cursor));
            byte[] chunk;
            if (source.Length == 0)
            {
                int from = int.Parse(cursor, CultureInfo.InvariantCulture);
                List<string> events;
                lock (_journal)
                {
                    events = [.. _journal];
                }

                (int Cursor, string Record)[] records = [.. events
                    .Select(static (ev, index) => (Cursor: index + 1, Record: $$"""{"timestamp":1764583200,"event":"{{ev}}"}"""))
                    .Where(r => r.Cursor > from)];
                if (records.Length == 0)
                {
                    return null; // Nothing new yet; the real gateway also stays quiet.
                }

                chunk = JournalPage(records);
            }
            else
            {
                chunk = JsonSerializer.SerializeToUtf8Bytes(new RawLogPageDto
                {
                    Source = source,
                    Cursor = cursor,
                    NextCursor = "64",
                    Data = Convert.ToBase64String("2026-12-01 09:59:58 INFO started\n2026-12-01 10:00:00 WARN slow upstream\n"u8.ToArray()),
                }, AcpJsonContext.Default.RawLogPageDto);
            }

            await t.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, sid, chunk));
            return null; // The stream stays open until the client cancels it.
        }

        private static string Read(JsonElement? p, string name) =>
            p is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? string.Empty
                : string.Empty;

        public async ValueTask DisposeAsync()
        {
            await Shell.DisposeAsync();
            if (_server is not null)
            {
                await _server.DisposeAsync();
            }
        }
    }
}
