// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// The logs page: source picker (hiding duplicate raw_journal, offline client_events),
/// tail/tail_bytes startup &amp; cursor resume, stateful UTF-8 chunk decoding, log_truncated recovery,
/// multi-dimensional filtering, trace focus, redacted export, and cross-page deep links.
/// </summary>
public sealed class LogsTests
{
    [Fact]
    public async Task Sources_ComeFromTheGateway_WithJournalFirst_HidesRawJournal_AndIncludesClientEvents()
    {
        await using Harness h = await Harness.StartAsync();
        LogsViewModel logs = h.Shell.Logs;
        await logs.RefreshSourcesAsync();

        Assert.Equal(["journal", "service.log", "service.1.log", "client_events"], logs.Sources.Select(static s => s.Id));
        Assert.Equal(Tr.JournalSourceLabel, logs.Sources[0].Label);
        Assert.Equal(Tr.JournalSourceDetail, logs.Sources[0].Detail);
        Assert.Equal("service.log", logs.Sources[1].Label);
        Assert.Equal(GatewayFormatters.FormatBytes(1_245_184UL), logs.Sources[1].Detail);
        Assert.Equal(Tr.ClientEventsSourceLabel, logs.Sources[3].Label);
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
            Assert.Equal("Client events", logs.Sources[3].Label);
        }

        logs.NotifyLanguageChanged();
    }

    [Fact]
    public async Task PausingAndResuming_StartsWithTail500_AndContinuesAfterTheLastCursor()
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
        Assert.Equal(2, h.TailRequests.Count);
        Assert.Equal((string.Empty, string.Empty, LogsViewModel.DefaultJournalTail, (int?)null), h.TailRequests[0]);
        Assert.Equal((string.Empty, "3", (int?)null, (int?)null), h.TailRequests[1]);

        // Clearing keeps the cursor: resuming only brings newer lines.
        logs.ClearBuffer();
        Assert.Empty(logs.VisibleLines);
        Assert.Equal(Tr.NoLogsYet, logs.EmptyText);
        h.AppendJournal("cookie_import");
        await logs.StartTailAsync();
        await WaitForAsync(() => logs.VisibleLines.Count == 1);
        await logs.StopTailAsync();
        Assert.Equal("6", logs.VisibleLines[0].Cursor);
        Assert.Equal((string.Empty, "5", (int?)null, (int?)null), h.TailRequests[^1]);
    }

    [Fact]
    public async Task ChangingTheSource_StartsOverWithTailBytesAndMovesARunningStream()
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
        Assert.Equal(("service.log", string.Empty, (int?)null, LogsViewModel.DefaultRawTailBytes), h.TailRequests[^1]);
        Assert.All(logs.VisibleLines, static l => Assert.True(l.IsRaw));
        Assert.Equal("2026-12-01 10:00:00 WARN slow upstream", logs.VisibleLines[1].SummaryText);
        await logs.StopTailAsync();
    }

    [Fact]
    public void RawBase64Chunks_PreserveMultibyteUtf8AndSplitLinesAcrossChunkBoundaries()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var logs = new LogsViewModel(ctx);
        logs.SelectedSourceId = "service.log";

        // Construct two lines containing multi-byte Chinese characters and a 4-byte emoji.
        const string line1 = "2026-12-08 INFO 启动完成：中文日志 🚀";
        const string line2 = "2026-12-08 WARN 上游响应缓慢，正在重试";
        byte[] full = Encoding.UTF8.GetBytes(line1 + "\r\n" + line2 + "\n");

        // Split right inside a 3-byte UTF-8 character ("中") AND inside the second line before '\n'.
        int split1 = Encoding.UTF8.GetByteCount("2026-12-08 INFO 启动完成：") + 1;
        int split2 = Encoding.UTF8.GetByteCount(line1 + "\r\n2026-12-08 WARN 上游");

        logs.IngestStreamChunk(RawPage("service.log", full[..split1], nextCursor: split1.ToString(CultureInfo.InvariantCulture)));
        Assert.Empty(logs.VisibleLines); // First line is not terminated by '\n' yet.

        logs.IngestStreamChunk(RawPage("service.log", full[split1..split2], nextCursor: split2.ToString(CultureInfo.InvariantCulture)));
        Assert.Single(logs.VisibleLines);
        Assert.Equal(line1, logs.VisibleLines[0].SummaryText);
        Assert.DoesNotContain('\uFFFD', logs.VisibleLines[0].SummaryText);

        logs.IngestStreamChunk(RawPage("service.log", full[split2..], nextCursor: full.Length.ToString(CultureInfo.InvariantCulture)));
        Assert.Equal(2, logs.VisibleLines.Count);
        Assert.Equal(line1, logs.VisibleLines[0].SummaryText);
        Assert.Equal(line2, logs.VisibleLines[1].SummaryText);
        Assert.DoesNotContain('\uFFFD', logs.VisibleLines[1].SummaryText);
    }

    [Fact]
    public async Task LogTruncatedError_AutoResetsCursorClearsBufferShowsNoticeAndRestartsTail()
    {
        await using Harness h = await Harness.StartAsync();
        LogsViewModel logs = h.Shell.Logs;
        await logs.RefreshSourcesAsync();
        logs.SelectedSourceId = "service.log";
        h.TruncateOnNextTail = true;

        await logs.StartTailAsync();
        await WaitForAsync(() => h.TailRequests.Count >= 2 && logs.VisibleLines.Count == 2);

        Assert.True(logs.IsStreaming);
        Assert.Equal(string.Empty, logs.ErrorMessage);
        Assert.Equal(Tr.LogTruncatedNotice, logs.NoticeMessage);
        Assert.True(logs.HasNotice);
        Assert.Equal(("service.log", string.Empty, (int?)null, LogsViewModel.DefaultRawTailBytes), h.TailRequests[^1]);
        await logs.StopTailAsync();
    }

    [Fact]
    public async Task ClientEventsSource_WorksOfflineWithEventsAndCrashReports()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ais2api-client-events-{Guid.NewGuid():N}");
        try
        {
            var eventLog = new ClientEventLog(tempDir, "0.3.0");
            eventLog.Record(ClientEventLevel.Info, "gateway", "gateway_started", ("pid", 1234));
            eventLog.Record(ClientEventLevel.Warning, "connection", "reconnect_scheduled", ("attempt", 2));
            eventLog.WriteCrashReport(new InvalidOperationException("boom in ui"), "AppDomain", terminating: false);

            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new NotSupportedException(),
                diagnostics: eventLog);
            var logs = new LogsViewModel(ctx);

            // Disconnected activation & source refresh must succeed and expose client_events.
            await logs.ActivateAsync();
            Assert.Equal(string.Empty, logs.ErrorMessage);
            Assert.Contains(logs.Sources, static s => s.Id == LogsViewModel.ClientEventsSourceId);

            logs.SelectedSourceId = LogsViewModel.ClientEventsSourceId;
            Assert.True(logs.IsLocalSource);
            Assert.False(logs.CanToggleTail);
            Assert.Equal(string.Empty, logs.ErrorMessage);

            // 3 JSONL events (started, reconnect, unhandled_exception) + 1 crash report summary.
            Assert.Equal(4, logs.VisibleLines.Count);
            Assert.Contains(logs.VisibleLines, static l => l.EventText == "gateway/gateway_started" && l.SummaryText.Contains("pid=1234"));
            Assert.Contains(logs.VisibleLines, static l => l.EventText == "connection/reconnect_scheduled" && l.Tone == SemanticTone.Caution);
            Assert.Contains(logs.VisibleLines, static l => l.EventText == Tr.CrashReportEvent && l.Tone == SemanticTone.Critical);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MultiDimensionalFilters_AndTraceFocus_WorkAcrossRingBufferAndHistory()
    {
        await using Harness h = await Harness.StartAsync();
        LogsViewModel logs = h.Shell.Logs;

        // Seed history that lives outside the live ring buffer (will be fetched by ReadLogsAsync).
        h.AddHistoryRecord(10, """{"timestamp":1764583100,"level":"info","event":"generation_attempt","request_id":"req-trace-1","account_id":"acc_11112222","model":"gemini-3.1-flash-lite","backend":"spidermonkey","attempt":1}""");
        h.AddHistoryRecord(11, """{"timestamp":1764583105,"level":"warn","event":"generation_attempt_failed","request_id":"req-trace-1","account_id":"acc_11112222","model":"gemini-3.1-flash-lite","backend":"spidermonkey","code":"permission_denied","status":403,"rpc_code":7,"action":"switch_account"}""");
        h.AddHistoryRecord(12, """{"timestamp":1764583110,"level":"info","event":"http_request","request_id":"req-trace-1","method":"POST","route":"/v1/chat/completions","status":200,"elapsed_ms":1200}""");

        // Ingest live lines into the ring buffer.
        logs.IngestStreamChunk(JournalPage(
            (20, """{"timestamp":1764583200,"level":"info","event":"http_request","method":"GET","route":"/v1/models","status":200,"elapsed_ms":4}"""),
            (21, """{"timestamp":1764583201,"level":"warn","event":"account_failure","account_id":"acc_11112222","model":"gemini-3.1-pro","status":429,"cooldown_seconds":60}"""),
            (22, """{"timestamp":1764583202,"level":"error","event":"browser_failure","request_id":"req-trace-1","account_id":"acc_33334444","backend":"camoufox","code":"waa_timeout"}"""),
            (23, """{"timestamp":1764583203,"level":"info","event":"generation","request_id":"req-other-2","account_id":"acc_33334444","model":"gemini-3.1-flash-lite","backend":"spidermonkey","elapsed_ms":800}"""),
            (24, """{"timestamp":1764583204,"level":"info","event":"http_request","category":"admin","method":"PATCH","route":"/api/admin/v1/config","status":200,"elapsed_ms":12}""")));

        // HideRoutineHttp defaults to true: GET /v1/models 200 (cursor 20) is hidden,
        // while admin write audit PATCH /api/admin/v1/config 200 (cursor 24) stays visible.
        Assert.True(logs.HideRoutineHttp);
        Assert.Equal(["21", "22", "23", "24"], logs.VisibleLines.Select(static l => l.Cursor));
        Assert.Equal(1, logs.WarnCount);
        Assert.Equal(1, logs.ErrorCount);
        Assert.Equal(2, logs.WarnAndErrorCount);

        logs.HideRoutineHttp = false;
        Assert.Equal(5, logs.VisibleLines.Count);
        logs.HideRoutineHttp = true;

        // Level filtering.
        logs.SelectedLevelFilter = LogLevelFilter.WarnAndError;
        Assert.Equal(["21", "22"], logs.VisibleLines.Select(static l => l.Cursor));
        logs.SelectedLevelFilter = LogLevelFilter.ErrorOnly;
        Assert.Equal(["22"], logs.VisibleLines.Select(static l => l.Cursor));
        logs.SelectedLevelFilter = LogLevelFilter.All;

        // Category filtering.
        logs.SelectedCategory = LogEventCategory.Accounts;
        Assert.Equal(["21"], logs.VisibleLines.Select(static l => l.Cursor));
        logs.SelectedCategory = LogEventCategory.Backend;
        Assert.Equal(["22"], logs.VisibleLines.Select(static l => l.Cursor));
        logs.SelectedCategory = LogEventCategory.Generation;
        Assert.Equal(["23"], logs.VisibleLines.Select(static l => l.Cursor));
        logs.SelectedCategory = LogEventCategory.System;
        Assert.Equal(["24"], logs.VisibleLines.Select(static l => l.Cursor));
        logs.SelectedCategory = LogEventCategory.All;

        // One-click Trace Focus from selected line fetches matching history via ReadLogsAsync using tail=500.
        logs.SelectedLine = logs.VisibleLines.Single(static l => l.Cursor == "22");
        Assert.True(logs.CanFocusSelectedRequest);
        Assert.True(logs.CanFocusSelectedAccount);

        await logs.FocusSelectedRequestAsync();
        Assert.True(logs.HasActiveFocus);
        Assert.Equal("req-trace-1", logs.FocusedRequestId);
        Assert.Equal(Tr.TraceFocusRequest("req-trace-1"), logs.ActiveFocusText);
        // Includes historical 10, 11, 12 (even http_request 200 during request trace) + live 22.
        Assert.Equal(["10", "11", "12", "22"], logs.VisibleLines.Select(static l => l.Cursor));
        Assert.Contains(h.ReadRequests, static r =>
            r.RequestId == "req-trace-1" &&
            r.Tail == LogsViewModel.TraceQueryLimit &&
            r.Cursor is null &&
            r.Limit is null);

        // Clear focus restores full buffered view.
        logs.ClearFocus();
        Assert.False(logs.HasActiveFocus);
        Assert.True(logs.VisibleLines.Count >= 5);
    }

    [Fact]
    public async Task RedactedExport_AnonymizesIdsAndScrubsSecrets_AlongsideRawExport()
    {
        var (ctx, _, files, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var logs = new LogsViewModel(ctx);
        logs.IngestStreamChunk(JournalPage(
            (1, """{"timestamp":1764583200,"level":"warn","event":"account_failure","request_id":"req-secret-1","account_id":"acc_aabbccdd","email":"user@example.com","error":"SAPISID=topsecret"}""")));

        await logs.ExportRedactedLogsAsync();
        Assert.NotNull(files.LastSavedBytes);
        string redacted = Encoding.UTF8.GetString(files.LastSavedBytes);
        Assert.Contains("\"request_id\":\"r1\"", redacted);
        Assert.Contains("\"account_id\":\"account-1\"", redacted);
        Assert.DoesNotContain("acc_aabbccdd", redacted);
        Assert.DoesNotContain("req-secret-1", redacted);
        Assert.DoesNotContain("user@example.com", redacted);
        Assert.DoesNotContain("topsecret", redacted);

        await logs.ExportLogsAsync();
        string raw = Encoding.UTF8.GetString(files.LastSavedBytes!);
        Assert.Contains("acc_aabbccdd", raw);
        Assert.Contains("req-secret-1", raw);
    }

    [Fact]
    public async Task DeepLinks_FromUsageAndAccounts_NavigateToLogsAndFocusTrace()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => gateway.ClientTransport);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();

        // Usage request history -> View logs focuses request_id.
        await shell.NavigateToAsync(NavigationModule.Stats);
        await WaitForAsync(() => shell.Stats.Requests.Count > 0);
        RequestHistoryRowViewModel targetReq = shell.Stats.Requests.First(static r => r.Id == "req-demo-7f36");
        shell.Stats.ViewRequestLogsCommand.Execute(targetReq);

        await WaitForAsync(() =>
            ReferenceEquals(shell.CurrentPage, shell.Logs) &&
            shell.Logs.FocusedRequestId == "req-demo-7f36" &&
            shell.Logs.VisibleLines.Count >= 3);
        await shell.Logs.StopTailAsync();
        Assert.All(shell.Logs.VisibleLines.ToArray(), static l => Assert.Equal("req-demo-7f36", l.RequestId));

        // Accounts -> View logs focuses account_id.
        await shell.NavigateToAsync(NavigationModule.Accounts);
        await WaitForAsync(() => shell.Accounts.Accounts.Count > 0);
        AccountRowViewModel targetAccount = shell.Accounts.Accounts.First(static a => a.Id == "demo-04");
        shell.Accounts.ViewAccountLogsCommand.Execute(targetAccount);

        await WaitForAsync(() =>
            ReferenceEquals(shell.CurrentPage, shell.Logs) &&
            shell.Logs.FocusedAccountId == "demo-04" &&
            shell.Logs.VisibleLines.Count >= 3);
        await shell.Logs.StopTailAsync();
        Assert.All(shell.Logs.VisibleLines.ToArray(), static l => Assert.Equal("demo-04", l.AccountId));
        Assert.Empty(gateway.UnhandledMethods);
    }

    [Fact]
    public void Tones_ColorTheStripeAndTheEvent()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var logs = new LogsViewModel(ctx) { HideRoutineHttp = false };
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
        logs.FlushKeywordFilter();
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

    [Fact]
    public async Task TimedDebugLogging_EnableCountdownDisableEventSync_AndZeroIdleTimers()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        var time = new ManualTimeProvider();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => gateway.ClientTransport, time: time);
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = WorkspaceConnectViewModel.LocalProfileId,
            Name = "Local",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = "/synthetic-data",
        });
        ctx.Workspace.SetActiveGateway(WorkspaceConnectViewModel.LocalProfileId);
        await ctx.Workspace.ConnectAsync(WorkspaceConnectViewModel.LocalProfileId);

        await using var logs = new LogsViewModel(ctx);
        Assert.False(logs.DebugLogging.IsActive);
        Assert.Equal(0, time.ScheduledTimerCount);

        // Initial query stays inactive with 0 scheduled timers.
        await logs.DebugLogging.RefreshAsync();
        Assert.False(logs.DebugLogging.IsActive);
        Assert.Equal(0, time.ScheduledTimerCount);
        Assert.Contains("level=info", logs.DebugLogging.EffectiveSummaryText);
        Assert.Contains("http_audit=errors", logs.DebugLogging.EffectiveSummaryText);

        // Enable 5 min -> active, countdown starts, 1 timer scheduled.
        await logs.DebugLogging.Enable5MinutesAsync();
        ctx.Notifications.DismissAll();
        Assert.True(logs.DebugLogging.IsActive);
        Assert.Equal(300L, logs.DebugLogging.RemainingSeconds);
        Assert.Equal("05:00", logs.DebugLogging.CountdownText);
        Assert.Equal("debug", logs.DebugLogging.EffectiveLevel);
        Assert.Equal("all", logs.DebugLogging.EffectiveHttpAudit);
        Assert.True(logs.DebugLogging.IsCountdownTimerRunning);
        Assert.Equal(1, time.ScheduledTimerCount);

        // Advance 15 seconds -> countdown decrements to 04:45.
        time.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(285L, logs.DebugLogging.RemainingSeconds);
        Assert.Equal("04:45", logs.DebugLogging.CountdownText);

        // Deactivate page -> timer stops immediately (0% idle CPU off-page).
        await logs.DeactivateAsync();
        Assert.False(logs.DebugLogging.IsCountdownTimerRunning);
        Assert.Equal(0, time.ScheduledTimerCount);

        // Re-show page -> timer resumes with elapsed time accounted for.
        logs.DebugLogging.SetPageVisible(true);
        Assert.True(logs.DebugLogging.IsCountdownTimerRunning);
        Assert.Equal(1, time.ScheduledTimerCount);

        // Extend to 30 min.
        await logs.DebugLogging.Enable30MinutesAsync();
        ctx.Notifications.DismissAll();
        Assert.Equal(1800L, logs.DebugLogging.RemainingSeconds);
        Assert.Equal("30:00", logs.DebugLogging.CountdownText);

        // Disable immediately -> sends {"enabled":false} without null duration fields, stops timer.
        await logs.DebugLogging.DisableAsync();
        ctx.Notifications.DismissAll();
        Assert.False(logs.DebugLogging.IsActive);
        Assert.Equal(0L, logs.DebugLogging.RemainingSeconds);
        Assert.False(logs.DebugLogging.IsCountdownTimerRunning);
        Assert.Equal(0, time.ScheduledTimerCount);
        Assert.False(logs.DebugLogging.HasError);

        // ACP event push enables and expires cleanly.
        logs.HandleDebugLoggingChangedEvent(new AcpEventPushEnvelope
        {
            Topic = AcpTopics.DiagnosticsDebugLoggingChanged,
            Seq = 1,
            TimestampMs = 1000,
            Data = JsonSerializer.SerializeToElement(new DebugLoggingChangedEventDto
            {
                Active = true,
                DurationSeconds = 600,
                RemainingSeconds = 600,
                EffectiveLevel = "debug",
                ConfiguredLevel = "info",
                EffectiveHttpAudit = "all",
                ConfiguredHttpAudit = "errors",
                Reason = "manual",
            }, AcpJsonContext.Default.DebugLoggingChangedEventDto),
        });
        Assert.True(logs.DebugLogging.IsActive);
        Assert.Equal("10:00", logs.DebugLogging.CountdownText);
        Assert.Equal(1, time.ScheduledTimerCount);

        logs.HandleDebugLoggingChangedEvent(new AcpEventPushEnvelope
        {
            Topic = AcpTopics.DiagnosticsDebugLoggingChanged,
            Seq = 2,
            TimestampMs = 601000,
            Data = JsonSerializer.SerializeToElement(new DebugLoggingChangedEventDto
            {
                Active = false,
                DurationSeconds = 0,
                RemainingSeconds = 0,
                EffectiveLevel = "info",
                ConfiguredLevel = "info",
                EffectiveHttpAudit = "errors",
                ConfiguredHttpAudit = "errors",
                Reason = "expired",
            }, AcpJsonContext.Default.DebugLoggingChangedEventDto),
        });
        Assert.False(logs.DebugLogging.IsActive);
        Assert.False(logs.DebugLogging.IsCountdownTimerRunning);
        Assert.Equal(0, time.ScheduledTimerCount);
        Assert.Empty(gateway.UnhandledMethods);
        await ctx.Workspace.DisposeAsync();
    }

    [Fact]
    public async Task TimedDebugLogging_LegacyGatewayTopicRejection_RetainsCoreTopicsAcrossReconnect()
    {
        var serverSubscribedBatches = new List<string[]>();
        int connectionCount = 0;
        MockAcpServer? activeServer = null;

        async Task<AcpRpcResponseEnvelope?> HandleLegacy(string method, JsonElement? parameters, uint _, DuplexPipeAcpTransport __)
        {
            if (method == AcpMethods.EventsSubscribe)
            {
                string[] topics = parameters is { ValueKind: JsonValueKind.Object } obj &&
                                  obj.TryGetProperty("topics", out JsonElement t) &&
                                  t.ValueKind == JsonValueKind.Array
                    ? [.. t.EnumerateArray().Select(static e => e.GetString() ?? string.Empty)]
                    : [];
                if (topics.Contains(AcpTopics.DiagnosticsDebugLoggingChanged, StringComparer.Ordinal))
                {
                    return MockAcpServer.Error("invalid_topic", "unknown event topic", 400);
                }

                lock (serverSubscribedBatches)
                {
                    serverSubscribedBatches.Add(topics);
                }

                return MockAcpServer.Ok(new EventsSubscriptionResponse { Subscribed = [.. topics] }, AcpJsonContext.Default.EventsSubscriptionResponse);
            }

            return MockAcpServer.OkJson("{}");
        }

        IAcpTransport CreateTransport()
        {
            var (client, server) = DuplexPipeAcpTransport.CreatePair();
            var mock = new MockAcpServer(server, HandleLegacy);
            activeServer = mock;
            Interlocked.Increment(ref connectionCount);
            _ = mock.StartAsync();
            return client;
        }

        await using var session = new AcpSessionClient(
            new AcpSessionOptions
            {
                TransportFactory = CreateTransport,
                AutoReconnect = true,
                ReconnectDelays = [TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(50)],
            });
        await session.ConnectAsync();

        await ClientNotificationCenter.SubscribeStandardTopicsSafeAsync(session);

        // Verify all 5 core topics were recorded locally despite the optional debug_logging topic returning 400 invalid_topic.
        EventsSubscriptionResponse current = await session.SubscribeEventsAsync([]);
        Assert.Contains(AcpTopics.ServiceState, current.Subscribed);
        Assert.Contains(AcpTopics.RequestLive, current.Subscribed);
        Assert.Contains(AcpTopics.AccountState, current.Subscribed);
        Assert.Contains(AcpTopics.OperationProgress, current.Subscribed);
        Assert.Contains(AcpTopics.ConfigChanged, current.Subscribed);
        Assert.DoesNotContain(AcpTopics.DiagnosticsDebugLoggingChanged, current.Subscribed);

        // Drop the first server transport to force reconnect -> all 5 core topics must be re-subscribed automatically.
        await activeServer!.DisposeAsync();
        await TestWait.UntilAsync(
            () =>
            {
                if (Volatile.Read(ref connectionCount) < 2 || session.State != AcpConnectionState.Connected)
                {
                    return false;
                }

                lock (serverSubscribedBatches)
                {
                    return serverSubscribedBatches.Count >= 2;
                }
            },
            "reconnected session should automatically re-subscribe all 5 core topics");

        string[] reconnectedBatch;
        lock (serverSubscribedBatches)
        {
            reconnectedBatch = serverSubscribedBatches[^1];
        }

        Assert.Contains(AcpTopics.ServiceState, reconnectedBatch);
        Assert.Contains(AcpTopics.AccountState, reconnectedBatch);
        Assert.Contains(AcpTopics.ConfigChanged, reconnectedBatch);
    }

    [Fact]
    public async Task TimedDebugLogging_LegacyGatewayMethodNotFound_ClearsStateAndHidesQuietly()
    {
        var (client, server) = DuplexPipeAcpTransport.CreatePair();
        await using var mock = new MockAcpServer(server, (method, _, _, _) =>
        {
            if (method == AcpMethods.DiagnosticsDebugLogging)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(
                    MockAcpServer.Error("acp_method_not_found", "method not found", 404));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        });
        await mock.StartAsync();

        var time = new ManualTimeProvider();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => client, time: time);
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = WorkspaceConnectViewModel.LocalProfileId,
            Name = "Legacy",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = "/legacy-data",
        });
        ctx.Workspace.SetActiveGateway(WorkspaceConnectViewModel.LocalProfileId);
        await ctx.Workspace.ConnectAsync(WorkspaceConnectViewModel.LocalProfileId);

        await using var logs = new LogsViewModel(ctx);
        // Seed a stale active state first to ensure acp_method_not_found clears it and stops its timer.
        logs.DebugLogging.ApplyState(new DebugLoggingStateDto
        {
            Active = true,
            DurationSeconds = 300,
            RemainingSeconds = 300,
            EffectiveLevel = "debug",
            ConfiguredLevel = "info",
            EffectiveHttpAudit = "all",
            ConfiguredHttpAudit = "errors",
        });
        Assert.True(logs.DebugLogging.IsActive);
        Assert.Equal(1, time.ScheduledTimerCount);

        await logs.DebugLogging.RefreshAsync();

        Assert.False(logs.DebugLogging.IsSupported);
        Assert.False(logs.DebugLogging.HasError);
        Assert.False(logs.DebugLogging.HasState);
        Assert.False(logs.DebugLogging.IsActive);
        Assert.False(logs.DebugLogging.CanEnable);
        Assert.False(logs.DebugLogging.CanDisable);
        Assert.Equal(0, time.ScheduledTimerCount);
        await ctx.Workspace.DisposeAsync();
    }

    [Fact]
    public async Task TimedDebugLogging_RpcTimeoutDoesNotCrash_AndLogsActivateStartsTailFirst()
    {
        // Part 1: real AcpSessionClient RPC timeout throws TaskCanceledException -> Enable/Disable/Refresh catch and report timeout.
        var (client, server) = DuplexPipeAcpTransport.CreatePair();
        await using var slowMock = new MockAcpServer(server, async (method, _, _, _) =>
        {
            if (method == AcpMethods.DiagnosticsDebugLogging)
            {
                await Task.Delay(500);
                return MockAcpServer.OkJson("{}");
            }

            return MockAcpServer.OkJson("{}");
        });
        await slowMock.StartAsync();

        await using var timeoutSession = new AcpSessionClient(
            new AcpSessionOptions
            {
                TransportFactory = () => client,
                RpcTimeout = TimeSpan.FromMilliseconds(60),
                AutoReconnect = false,
            });
        await timeoutSession.ConnectAsync();

        var (ctx1, _, _, _, _, _) = TestContextFactory.Create((_, _) => throw new InvalidOperationException());
        using var vm = new DebugLoggingControlViewModel(ctx1, () => timeoutSession);

        await vm.RefreshAsync();
        Assert.True(vm.HasError);
        Assert.Equal(Tr.DebugLoggingTimeoutError, vm.ErrorMessage);

        await vm.Enable5MinutesAsync();
        Assert.True(vm.HasError);
        Assert.Equal(Tr.DebugLoggingTimeoutError, vm.ErrorMessage);
        Assert.False(vm.IsBusy);

        vm.ApplyState(new DebugLoggingStateDto
        {
            Active = true,
            DurationSeconds = 300,
            RemainingSeconds = 300,
            EffectiveLevel = "debug",
            ConfiguredLevel = "info",
            EffectiveHttpAudit = "all",
            ConfiguredHttpAudit = "errors",
        });
        await vm.DisableAsync();
        Assert.True(vm.HasError);
        Assert.Equal(Tr.DebugLoggingTimeoutError, vm.ErrorMessage);
        Assert.False(vm.IsBusy);

        // Part 2: LogsViewModel.ActivateAsync starts log tail BEFORE optional debug_logging query returns.
        var debugGate = new TaskCompletionSource<AcpRpcResponseEnvelope?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (client2, server2) = DuplexPipeAcpTransport.CreatePair();
        await using var tailMock = new MockAcpServer(server2, (method, _, _, _) =>
        {
            if (method == AcpMethods.LogsSources)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new LogSourcesResponse { Sources = [] }, AcpJsonContext.Default.LogSourcesResponse));
            }

            if (method == AcpMethods.LogsTail)
            {
                // Stream stays open (returning null avoids sending a closing RpcResponse frame).
                return Task.FromResult<AcpRpcResponseEnvelope?>(null);
            }

            if (method == AcpMethods.DiagnosticsDebugLogging)
            {
                return debugGate.Task;
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        });
        await tailMock.StartAsync();

        var (ctx2, _, _, _, _, _) = TestContextFactory.Create((_, _) => client2);
        ctx2.Workspace.AddProfile(new GatewayProfile
        {
            Id = WorkspaceConnectViewModel.LocalProfileId,
            Name = "Local",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = "/tail-first-data",
        });
        ctx2.Workspace.SetActiveGateway(WorkspaceConnectViewModel.LocalProfileId);
        await ctx2.Workspace.ConnectAsync(WorkspaceConnectViewModel.LocalProfileId);

        await using var logs = new LogsViewModel(ctx2);
        Task activateTask = logs.ActivateAsync();
        await TestWait.UntilAsync(() => logs.IsStreaming, "log tail should start before debug_logging query resolves");
        debugGate.TrySetResult(MockAcpServer.Error("acp_method_not_found", "not found", 404));
        await activateTask;
        Assert.True(logs.IsStreaming);
        await ctx2.Workspace.DisposeAsync();
    }

    [Fact]
    public async Task TimedDebugLogging_GatewaySwitchClearsStateAndIgnoresStaleResponsesFromPreviousGateway()
    {
        var staleGateA = new TaskCompletionSource<AcpRpcResponseEnvelope?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int queryCountA = 0;

        var activeStateA = new DebugLoggingStateDto
        {
            Active = true,
            DurationSeconds = 600,
            RemainingSeconds = 600,
            EffectiveLevel = "debug",
            ConfiguredLevel = "info",
            EffectiveHttpAudit = "all",
            ConfiguredHttpAudit = "errors",
        };
        var inactiveStateB = new DebugLoggingStateDto
        {
            Active = false,
            DurationSeconds = 0,
            RemainingSeconds = 0,
            EffectiveLevel = "warn",
            ConfiguredLevel = "warn",
            EffectiveHttpAudit = "off",
            ConfiguredHttpAudit = "off",
        };

        var (clientA, serverA) = DuplexPipeAcpTransport.CreatePair();
        await using var mockA = new MockAcpServer(serverA, (method, _, _, _) =>
        {
            if (method == AcpMethods.DiagnosticsDebugLogging)
            {
                int call = Interlocked.Increment(ref queryCountA);
                if (call == 1)
                {
                    return Task.FromResult<AcpRpcResponseEnvelope?>(
                        MockAcpServer.Ok(activeStateA, AcpJsonContext.Default.DebugLoggingStateDto));
                }

                return staleGateA.Task;
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        });
        await mockA.StartAsync();

        var (clientB, serverB) = DuplexPipeAcpTransport.CreatePair();
        await using var mockB = new MockAcpServer(serverB, (method, _, _, _) =>
        {
            if (method == AcpMethods.DiagnosticsDebugLogging)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(
                    MockAcpServer.Ok(inactiveStateB, AcpJsonContext.Default.DebugLoggingStateDto));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        });
        await mockB.StartAsync();

        var time = new ManualTimeProvider();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((profile, _) => profile.Id == "gw-a" ? clientA : clientB, time: time);
        ctx.Workspace.AddProfile(new GatewayProfile { Id = "gw-a", Name = "Gateway A", Kind = GatewayProfileKind.LocalIpc, DataDir = "/gw-a" });
        ctx.Workspace.AddProfile(new GatewayProfile { Id = "gw-b", Name = "Gateway B", Kind = GatewayProfileKind.LocalIpc, DataDir = "/gw-b" });
        ctx.Workspace.SetActiveGateway("gw-a");
        await ctx.Workspace.ConnectAsync("gw-a");
        await ctx.Workspace.ConnectAsync("gw-b");
        AcpSessionClient sessionA = ctx.Workspace.GetGateway("gw-a")!.Session!;

        await using var logs = new LogsViewModel(ctx);
        await logs.DebugLogging.RefreshAsync();
        Assert.True(logs.DebugLogging.IsActive);
        Assert.Equal("debug", logs.DebugLogging.EffectiveLevel);
        Assert.Equal(1, time.ScheduledTimerCount);

        // Start a slow refresh on gateway A, then switch to connected gateway B.
        Task staleRefreshA = logs.DebugLogging.RefreshAsync();
        ctx.Workspace.SetActiveGateway("gw-b");

        await TestWait.UntilAsync(
            () => logs.DebugLogging.HasState && logs.DebugLogging.EffectiveLevel == "warn" && !logs.DebugLogging.IsActive,
            "switching to gateway B should clear A's state and load B's inactive state");
        Assert.Equal(0, time.ScheduledTimerCount);

        // Now resolve the stale in-flight RPC and send a stale event from A -> must NOT overwrite B!
        staleGateA.TrySetResult(MockAcpServer.Ok(activeStateA, AcpJsonContext.Default.DebugLoggingStateDto));
        await staleRefreshA;
        logs.HandleDebugLoggingChangedEvent(
            new AcpEventPushEnvelope
            {
                Topic = AcpTopics.DiagnosticsDebugLoggingChanged,
                Seq = 99,
                TimestampMs = 2000,
                Data = JsonSerializer.SerializeToElement(new DebugLoggingChangedEventDto
                {
                    Active = true,
                    DurationSeconds = 600,
                    RemainingSeconds = 600,
                    EffectiveLevel = "debug",
                    ConfiguredLevel = "info",
                    EffectiveHttpAudit = "all",
                    ConfiguredHttpAudit = "errors",
                    Reason = "manual",
                }, AcpJsonContext.Default.DebugLoggingChangedEventDto),
            },
            sessionA);

        Assert.False(logs.DebugLogging.IsActive);
        Assert.Equal("warn", logs.DebugLogging.EffectiveLevel);
        Assert.Equal(0, time.ScheduledTimerCount);
        await ctx.Workspace.DisposeAsync();
    }

    [Fact]
    public async Task TimedDebugLogging_ReconnectRefreshesActiveState_MonotonicClockAndHiddenWindowAndExpiryRetryWork()
    {
        bool failExpiryQueries = false;
        int debugCalls = 0;
        var activeState = new DebugLoggingStateDto
        {
            Active = true,
            DurationSeconds = 300,
            RemainingSeconds = 300,
            EffectiveLevel = "debug",
            ConfiguredLevel = "info",
            EffectiveHttpAudit = "all",
            ConfiguredHttpAudit = "errors",
        };
        var shortActiveState = new DebugLoggingStateDto
        {
            Active = true,
            DurationSeconds = 300,
            RemainingSeconds = 2,
            EffectiveLevel = "debug",
            ConfiguredLevel = "info",
            EffectiveHttpAudit = "all",
            ConfiguredHttpAudit = "errors",
        };

        var activeServers = new List<MockAcpServer>();
        IAcpTransport MakeTransport(GatewayProfile profile, string? key)
        {
            var (client, server) = DuplexPipeAcpTransport.CreatePair();
            var mock = new MockAcpServer(server, (method, _, _, _) =>
            {
                if (method == AcpMethods.DiagnosticsDebugLogging)
                {
                    Interlocked.Increment(ref debugCalls);
                    if (failExpiryQueries)
                    {
                        return Task.FromResult<AcpRpcResponseEnvelope?>(
                            MockAcpServer.Error("internal_error", "temporary failure", 500));
                    }

                    return Task.FromResult<AcpRpcResponseEnvelope?>(
                        MockAcpServer.Ok(activeState, AcpJsonContext.Default.DebugLoggingStateDto));
                }

                if (method == AcpMethods.LogsSources)
                {
                    return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                        new LogSourcesResponse { Sources = [] }, AcpJsonContext.Default.LogSourcesResponse));
                }

                if (method == AcpMethods.LogsTail)
                {
                    return Task.FromResult<AcpRpcResponseEnvelope?>(null);
                }

                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
            });
            activeServers.Add(mock);
            _ = mock.StartAsync();
            return client;
        }

        var time = new ManualTimeProvider();
        var visibility = new MutableVisibilitySource(isVisible: false);
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(MakeTransport, time: time, visibility: visibility);
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = WorkspaceConnectViewModel.LocalProfileId,
            Name = "Local",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = "/reconnect-data",
        });
        ctx.Workspace.SetActiveGateway(WorkspaceConnectViewModel.LocalProfileId);
        await ctx.Workspace.ConnectAsync(WorkspaceConnectViewModel.LocalProfileId);

        await using var logs = new LogsViewModel(ctx);
        // P2-2: activating while window is hidden must NOT start a countdown timer even when gateway is active.
        await logs.ActivateAsync();
        Assert.True(logs.DebugLogging.IsActive);
        Assert.Equal(0, time.ScheduledTimerCount);

        // Bringing window to foreground starts the countdown timer.
        visibility.IsVisibleInForeground = true;
        logs.DebugLogging.SetPageVisible(true);
        Assert.Equal(1, time.ScheduledTimerCount);

        // P2-1: wall-clock rewind (e.g. NTP step -1 hour) must NOT freeze countdown.
        time.SetWallClock(time.GetUtcNow() - TimeSpan.FromHours(1));
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(290L, logs.DebugLogging.RemainingSeconds);

        // P1-5: disconnect clears state & timer; reconnect while page is visible automatically re-queries and restores active state.
        await ctx.Workspace.DisconnectAsync(WorkspaceConnectViewModel.LocalProfileId);
        Assert.False(logs.DebugLogging.IsConnected);
        Assert.False(logs.DebugLogging.IsActive);
        Assert.Equal(0, time.ScheduledTimerCount);

        await ctx.Workspace.ConnectAsync(WorkspaceConnectViewModel.LocalProfileId);
        await TestWait.UntilAsync(
            () => logs.DebugLogging.IsConnected &&
                  logs.DebugLogging.IsActive &&
                  logs.DebugLogging.RemainingSeconds == 300 &&
                  logs.DebugLogging.IsCountdownTimerRunning,
            "reconnecting while visible should automatically refresh and restore active debug logging");
        Assert.Equal(1, time.ScheduledTimerCount);

        // P2-3: expiry sync failing repeatedly performs bounded 3 retries (2s apart), marks uncertain, and leaves 0 timers.
        failExpiryQueries = true;
        int callsBeforeExpiry = Volatile.Read(ref debugCalls);
        logs.DebugLogging.ApplyState(shortActiveState);
        time.Advance(TimeSpan.FromSeconds(2));
        await TestWait.UntilAsync(() => Volatile.Read(ref debugCalls) >= callsBeforeExpiry + 1, "initial expiry sync");

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            await TestWait.UntilAsync(() => time.ScheduledTimerCount == 1, $"expiry retry {attempt} timer scheduled");
            int expected = callsBeforeExpiry + 1 + attempt;
            time.Advance(TimeSpan.FromSeconds(2));
            await TestWait.UntilAsync(() => Volatile.Read(ref debugCalls) >= expected, $"expiry retry {attempt}");
        }

        await TestWait.UntilAsync(() => logs.DebugLogging.IsSyncUncertain, "retries exhausted marks sync uncertain");
        Assert.Equal(Tr.DebugLoggingUncertainBadge, logs.DebugLogging.StatusBadgeText);
        Assert.Equal(0, time.ScheduledTimerCount);

        // Advancing further produces no additional polling.
        int callsAfterExhausted = Volatile.Read(ref debugCalls);
        time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(callsAfterExhausted, Volatile.Read(ref debugCalls));

        await ctx.Workspace.DisposeAsync();
        foreach (MockAcpServer s in activeServers)
        {
            await s.DisposeAsync();
        }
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

    private static byte[] RawPage(string source, byte[] payload, string nextCursor) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new RawLogPageDto
            {
                Source = source,
                NextCursor = nextCursor,
                Encoding = "base64",
                Data = Convert.ToBase64String(payload),
            },
            AcpJsonContext.Default.RawLogPageDto);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    [Fact]
    public async Task RapidConcurrentStartAndStopTail_DoesNotThrowObjectDisposedException()
    {
        await using Harness h = await Harness.StartAsync();
        LogsViewModel logs = h.Shell.Logs;
        await logs.ActivateAsync();

        var ops = new List<Task>();
        for (int i = 0; i < 12; i++)
        {
            ops.Add(logs.StartTailAsync());
            ops.Add(logs.StopTailAsync());
        }

        await Task.WhenAll(ops).WaitAsync(TimeSpan.FromSeconds(10));
        await logs.StopTailAsync();
        Assert.False(logs.IsStreaming);
    }

    [Fact]
    public async Task RingOverflow_MaintainsExactIncrementalCountsAndEvictsFilteredVisibleLines()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        await using var logs = new LogsViewModel(ctx) { HideRoutineHttp = false };

        static byte[] BuildChunk(int startCursor, int count)
        {
            var entries = new List<JournalEntryDto>(count);
            for (int i = 0; i < count; i++)
            {
                int c = startCursor + i;
                string lvl = (c % 10) switch
                {
                    0 => "error",
                    1 or 2 => "warn",
                    _ => "info",
                };
                string recJson = $$"""{"timestamp":1764583200,"level":"{{lvl}}","event":"sample","request_id":"req-{{c}}"}""";
                entries.Add(new JournalEntryDto
                {
                    Cursor = c.ToString(CultureInfo.InvariantCulture),
                    Record = JsonSerializer.Deserialize(recJson, AcpJsonContext.Default.DictionaryStringJsonElement)!,
                });
            }

            return JsonSerializer.SerializeToUtf8Bytes(new LogPageDto
            {
                Entries = entries,
                NextCursor = (startCursor + count - 1).ToString(CultureInfo.InvariantCulture),
            }, AcpJsonContext.Default.LogPageDto);
        }

        // Fill ring buffer to exact capacity (20,000 lines: 2,000 errors, 4,000 warns).
        for (int i = 0; i < 200; i++)
        {
            logs.IngestStreamChunk(BuildChunk((i * 100) + 1, 100));
        }

        Assert.Equal(LogsViewModel.MaxRingLines, logs.BufferedLineCount);
        Assert.Equal(4_000, logs.WarnCount);
        Assert.Equal(2_000, logs.ErrorCount);

        // Activate ErrorOnly filter (2,000 visible < 20,000 cap).
        logs.SelectedLevelFilter = LogLevelFilter.ErrorOnly;
        Assert.Equal(2_000, logs.VisibleLines.Count);
        Assert.Equal("10", logs.VisibleLines[0].Cursor);

        // Overflow ring with 100 pure info lines (evicting cursors 1..100, which include 10 errors and 20 warns).
        var infoEntries = Enumerable.Range(20_001, 100).Select(c => new JournalEntryDto
        {
            Cursor = c.ToString(CultureInfo.InvariantCulture),
            Record = JsonSerializer.Deserialize(
                """{"timestamp":1764583200,"level":"info","event":"sample"}""",
                AcpJsonContext.Default.DictionaryStringJsonElement)!,
        }).ToList();
        logs.IngestStreamChunk(JsonSerializer.SerializeToUtf8Bytes(
            new LogPageDto { Entries = infoEntries, NextCursor = "20100" },
            AcpJsonContext.Default.LogPageDto));

        Assert.Equal(LogsViewModel.MaxRingLines, logs.BufferedLineCount);
        Assert.Equal(3_980, logs.WarnCount);
        Assert.Equal(1_990, logs.ErrorCount);
        // Active-filter eviction must remove the 10 evicted error rows from VisibleLines with zero drift.
        Assert.Equal(1_990, logs.VisibleLines.Count);
        Assert.Equal("110", logs.VisibleLines[0].Cursor);
    }

    [Fact]
    public async Task KeywordFilter_DebouncesRapidTyping150msAndFlushesImmediatelyOnClear()
    {
        var time = new ManualTimeProvider();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException(), time: time);
        await using var logs = new LogsViewModel(ctx) { HideRoutineHttp = false };

        logs.IngestStreamChunk(Encoding.UTF8.GetBytes("alpha first\nbeta second\nalpha beta third\n"));
        Assert.Equal(3, logs.VisibleLines.Count);

        int rebuildEvents = 0;
        logs.VisibleLines.CollectionChanged += (_, _) => rebuildEvents++;

        // Rapid typing within 150ms coalesces without rebuilding yet.
        logs.KeywordFilter = "a";
        time.Advance(TimeSpan.FromMilliseconds(50));
        logs.KeywordFilter = "al";
        time.Advance(TimeSpan.FromMilliseconds(50));
        logs.KeywordFilter = "alpha";
        Assert.Equal(0, rebuildEvents);
        Assert.Equal(3, logs.VisibleLines.Count);

        // Once 150ms elapses after the last keystroke, a single Reset notification updates VisibleLines.
        time.Advance(TimeSpan.FromMilliseconds(150));
        Assert.Equal(1, rebuildEvents);
        Assert.Equal(2, logs.VisibleLines.Count);

        // Clearing search flushes immediately without waiting 150ms.
        logs.KeywordFilter = string.Empty;
        Assert.Equal(2, rebuildEvents);
        Assert.Equal(3, logs.VisibleLines.Count);
    }

    [Fact]
    public async Task EnqueueStreamChunk_CoalescesBurstIntoSingleBatchAfter50ms()
    {
        var time = new ManualTimeProvider();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException(), time: time);
        await using var logs = new LogsViewModel(ctx) { HideRoutineHttp = false };

        int ccEvents = 0;
        logs.VisibleLines.CollectionChanged += (_, _) => ccEvents++;

        for (int i = 1; i <= 5; i++)
        {
            logs.EnqueueStreamChunk(JournalPage((i, $$"""{"timestamp":1764583200,"level":"info","event":"burst_{{i}}"}""")), 0);
        }

        // Before the 50ms coalescing window expires, nothing has been pushed to VisibleLines.
        Assert.Equal(0, ccEvents);
        Assert.Empty(logs.VisibleLines);

        // Advancing 50ms flushes all 5 chunks in a single batched Add notification.
        time.Advance(TimeSpan.FromMilliseconds(50));
        Assert.Equal(1, ccEvents);
        Assert.Equal(5, logs.VisibleLines.Count);
    }

    /// <summary>
    /// A gateway whose <c>logs.tail</c> and <c>logs.read</c> simulate the frozen P2 ACP contract:
    /// <c>tail</c>, <c>tail_bytes</c>, <c>request_id</c>/<c>account_id</c> filtering, and optional
    /// <c>log_truncated</c> injection.
    /// </summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly ConcurrentQueue<(string Source, string Cursor, int? Tail, int? TailBytes)> _tailRequests = new();
        private readonly ConcurrentQueue<LogsReadRequest> _readRequests = new();
        private readonly List<string> _journal = [];
        private readonly List<(int Cursor, string Json)> _history = [];
        private MockAcpServer? _server;

        public MainShellViewModel Shell { get; private set; } = null!;
        public bool TruncateOnNextTail { get; set; }

        public List<(string Source, string Cursor, int? Tail, int? TailBytes)> TailRequests => [.. _tailRequests];
        public List<LogsReadRequest> ReadRequests => [.. _readRequests];

        public void AppendJournal(params string[] events)
        {
            lock (_journal)
            {
                _journal.AddRange(events);
            }
        }

        public void AddHistoryRecord(int cursor, string json)
        {
            lock (_history)
            {
                _history.Add((cursor, json));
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
                        new LogSourceDto { Id = "management", Bytes = 4096, Kind = "raw_journal" },
                        new LogSourceDto { Id = "service.log", Bytes = 1_245_184, Kind = "service" },
                        new LogSourceDto { Id = "service.1.log", Bytes = 5_242_880, Kind = "service" },
                    ],
                }, AcpJsonContext.Default.LogSourcesResponse);
            }

            if (method == AcpMethods.LogsRead)
            {
                LogsReadRequest req = p is { ValueKind: JsonValueKind.Object }
                    ? p.Value.Deserialize(AcpJsonContext.Default.LogsReadRequest) ?? new LogsReadRequest()
                    : new LogsReadRequest();
                _readRequests.Enqueue(req);

                List<(int Cursor, string Json)> snapshot;
                lock (_history)
                {
                    snapshot = [.. _history];
                }

                List<JournalEntryDto> entries = [];
                foreach ((int cursor, string json) in snapshot)
                {
                    Dictionary<string, JsonElement> rec = JsonSerializer.Deserialize(json, AcpJsonContext.Default.DictionaryStringJsonElement)!;
                    if (!string.IsNullOrEmpty(req.RequestId) &&
                        (!rec.TryGetValue("request_id", out JsonElement rEl) || rEl.GetString() != req.RequestId))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(req.AccountId) &&
                        (!rec.TryGetValue("account_id", out JsonElement aEl) || aEl.GetString() != req.AccountId))
                    {
                        continue;
                    }

                    entries.Add(new JournalEntryDto
                    {
                        Cursor = cursor.ToString(CultureInfo.InvariantCulture),
                        Record = rec,
                    });
                }

                if (req.Tail is > 0 && string.IsNullOrEmpty(req.Cursor) && entries.Count > req.Tail.Value)
                {
                    entries = entries.GetRange(entries.Count - req.Tail.Value, req.Tail.Value);
                }

                return MockAcpServer.Ok(new LogPageDto
                {
                    Entries = entries,
                    NextCursor = entries.Count > 0 ? entries[^1].Cursor : "0",
                    OldestCursor = entries.Count > 0 ? entries[0].Cursor : null,
                }, AcpJsonContext.Default.LogPageDto);
            }

            if (method != AcpMethods.LogsTail)
            {
                return MockAcpServer.OkJson("{}");
            }

            string source = ReadString(p, "source");
            string cursorStr = ReadString(p, "cursor");
            int? tail = ReadInt(p, "tail");
            int? tailBytes = ReadInt(p, "tail_bytes");
            _tailRequests.Enqueue((source, cursorStr, tail, tailBytes));

            if (TruncateOnNextTail)
            {
                TruncateOnNextTail = false;
                return new AcpRpcResponseEnvelope
                {
                    Ok = false,
                    Error = new AcpErrorPayload
                    {
                        Status = 409,
                        Code = "log_truncated",
                        Message = "log file was rotated",
                    },
                };
            }

            byte[] chunk;
            if (source.Length == 0)
            {
                int from = int.TryParse(cursorStr, CultureInfo.InvariantCulture, out int c) ? c : 0;
                List<string> events;
                lock (_journal)
                {
                    events = [.. _journal];
                }

                (int Cursor, string Record)[] records = [.. events
                    .Select(static (ev, index) => (Cursor: index + 1, Record: $$"""{"timestamp":1764583200,"event":"{{ev}}"}"""))
                    .Where(r => r.Cursor > from)];
                if (tail is > 0 && string.IsNullOrEmpty(cursorStr) && records.Length > tail.Value)
                {
                    records = records[^tail.Value..];
                }

                if (records.Length == 0)
                {
                    return null;
                }

                chunk = JournalPage(records);
            }
            else
            {
                chunk = JsonSerializer.SerializeToUtf8Bytes(new RawLogPageDto
                {
                    Source = source,
                    Cursor = cursorStr,
                    NextCursor = "64",
                    Data = Convert.ToBase64String("2026-12-01 09:59:58 INFO started\n2026-12-01 10:00:00 WARN slow upstream\n"u8.ToArray()),
                }, AcpJsonContext.Default.RawLogPageDto);
            }

            await t.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, sid, chunk));
            return null;
        }

        private static string ReadString(JsonElement? p, string name) =>
            p is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? string.Empty
                : string.Empty;

        private static int? ReadInt(JsonElement? p, string name) =>
            p is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int val)
                ? val
                : null;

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
