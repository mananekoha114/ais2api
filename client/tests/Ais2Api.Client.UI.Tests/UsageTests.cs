// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The usage page: range and custom dates, the trend, the token share, the details dialog and the CSV export.</summary>
public sealed class UsageTests
{
    [Fact]
    public async Task ChangingTheRange_ReloadsWithItsBounds()
    {
        await using Harness h = await Harness.StartAsync(SevenModels());
        StatsViewModel stats = h.Shell.Stats;
        await stats.RefreshAsync();
        Assert.Equal(UsageRange.Today, stats.SelectedRange);
        Assert.Equal(0, stats.SelectedRangeIndex);
        Assert.Equal(6, stats.RangeOptions.Count);
        int before = h.Queries.Count;

        // Picking a range reloads by itself; the explicit refresh waits for that load to finish.
        stats.SelectedRangeIndex = 1;
        Assert.Equal(UsageRange.Yesterday, stats.SelectedRange);
        await stats.RefreshAsync();
        UsageBounds yesterday = GatewayFormatters.ComputeUsageBounds(UsageRange.Yesterday);
        Assert.Equal(2, h.Queries.Count - before);
        Assert.All(h.Queries.Skip(before), q => Assert.Equal((yesterday.FromMs, yesterday.ToMs), q));

        // A combo box resetting its selection (-1) leaves the range alone.
        stats.SelectedRangeIndex = -1;
        Assert.Equal(UsageRange.Yesterday, stats.SelectedRange);

        stats.SelectedRange = UsageRange.All;
        await stats.RefreshAsync();
        Assert.Equal(((long?)null, (long?)null), h.Queries[^1]);
    }

    [Fact]
    public async Task CustomRange_StartsFromTheLastWeek_AndSkipsInvalidDates()
    {
        await using Harness h = await Harness.StartAsync(SevenModels());
        StatsViewModel stats = h.Shell.Stats;
        await stats.RefreshAsync();

        stats.SelectedRange = UsageRange.Custom;
        Assert.True(stats.IsCustomRange);
        DateTime today = DateTime.Today;
        Assert.Equal(today.AddDays(-6), stats.CustomStartPick);
        Assert.Equal(today, stats.CustomEndPick);
        Assert.False(stats.HasCustomDateError);
        await stats.RefreshAsync();
        UsageBounds week = GatewayFormatters.ComputeUsageBounds(UsageRange.Custom, start: stats.CustomStartDate, end: stats.CustomEndDate);
        Assert.Equal((week.FromMs, week.ToMs), h.Queries[^1]);

        // An end before the start shows the error in the dates card and sends nothing.
        int before = h.Queries.Count;
        stats.CustomEndPick = today.AddDays(-10);
        Assert.Equal(Tr.EndBeforeStart, stats.CustomDateError);
        stats.CustomStartDate = string.Empty;
        Assert.Equal(Tr.PickBothDates, stats.CustomDateError);
        await stats.RefreshAsync();
        Assert.Equal(before, h.Queries.Count);
        Assert.False(stats.HasError);

        stats.CustomStartDate = "2026-11-01";
        stats.CustomEndDate = "2026-11-03";
        await stats.RefreshAsync();
        Assert.False(stats.HasCustomDateError);
        UsageBounds custom = GatewayFormatters.ComputeUsageBounds(UsageRange.Custom, start: "2026-11-01", end: "2026-11-03");
        Assert.Equal((custom.FromMs, custom.ToMs), h.Queries[^1]);

        // Leaving the custom range clears its error.
        stats.CustomEndDate = string.Empty;
        Assert.True(stats.HasCustomDateError);
        stats.SelectedRange = UsageRange.Month;
        Assert.False(stats.HasCustomDateError);
        await stats.RefreshAsync();
    }

    [Fact]
    public async Task Share_NamesTheTopFiveByTokens_AndMergesTheRestIntoOther()
    {
        await using Harness h = await Harness.StartAsync(SevenModels());
        StatsViewModel stats = h.Shell.Stats;
        await stats.RefreshAsync();

        Assert.Equal(7, stats.AggregateRows.Count);
        Assert.Equal(["m-a", "m-b", "m-c", "m-d", "m-e", "m-f", "m-g"], stats.AggregateRows.Select(static r => r.GroupKey));
        Assert.Equal([0, 1, 2, 3, 4, -1, -1], stats.AggregateRows.Select(static r => r.Slot));

        Assert.True(stats.HasProportion);
        Assert.Equal(6, stats.ProportionSegments.Count);
        ProportionSegment other = stats.ProportionSegments[^1];
        Assert.True(other.IsOther);
        Assert.Equal(Tr.OtherGroup, other.Label);
        Assert.Equal(300 + 100, other.Value);
        Assert.Equal(1.0, stats.ProportionSegments.Sum(static s => s.Share), 6);
        Assert.Equal("40%", stats.ProportionSegments[0].ShareText);
        Assert.Contains("m-a 40%", stats.ProportionSummary, StringComparison.Ordinal);

        // Grouping by account folds the models into two groups, both named.
        stats.DimensionIndex = 1;
        Assert.Equal(StatsGroupingDimension.Account, stats.SelectedDimension);
        Assert.Equal(Tr.DimensionAccount, stats.GroupColumnText);
        Assert.Equal(["demo-01", "demo-02"], stats.AggregateRows.Select(static r => r.GroupKey));
        Assert.DoesNotContain(stats.ProportionSegments, static s => s.IsOther);
    }

    [Fact]
    public async Task Share_IsEmpty_WhenTheRangeHasNoTokens()
    {
        UsageSummaryDto empty = new()
        {
            Records = [new UsageGroupDto { Account = "demo-01", Model = "models/m-a", Failure = 2 }],
            Totals = new UsageTotalDto { Failure = 2 },
        };
        await using Harness h = await Harness.StartAsync(empty);
        StatsViewModel stats = h.Shell.Stats;
        await stats.RefreshAsync();

        Assert.True(stats.HasAggregates);
        Assert.False(stats.HasProportion);
        Assert.Equal(Tr.NoUsageInRange, stats.ProportionSummary);
        Assert.Equal(ProportionSegment.OtherSlot, Assert.Single(stats.AggregateRows).Slot);
        Assert.Equal("2", stats.TotalRequestsText);
        Assert.Equal("—", stats.CoverageValueText);
    }

    [Fact]
    public async Task RequestDetails_ShowEveryRun_TheSettings_AndWhyARunHasNoPrice()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        var (ctx, dialogs, _, _, sys, _) = TestContextFactory.Create((_, _) => gateway.ClientTransport);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        StatsViewModel stats = shell.Stats;
        stats.SelectedRange = UsageRange.All;
        await stats.RefreshAsync();

        RequestHistoryRowViewModel failed = stats.Requests.Single(static r => r.Id == "req-demo-7f36");
        Assert.Equal(SemanticTone.Critical, failed.StatusTone);
        Assert.Equal("31.2 s", failed.DurationText);
        Assert.Same(stats, failed.Owner);
        await stats.InspectRequestAsync(failed);

        DialogRequest request = dialogs.Requests[^1];
        Assert.True(request.IsWide);
        Assert.Equal(Tr.RequestDetailsTitle, request.Title);
        var details = Assert.IsType<RequestDetailsViewModel>(request.Content);
        Assert.Equal("gemini-3.8-flash", details.Model);
        Assert.Equal(SemanticTone.Critical, details.StatusTone);
        Assert.Contains(details.Fields, static f => f.Label == Tr.RequestIdLabel && f.Value == "req-demo-7f36");
        Assert.Equal(3, details.Attempts.Count);
        Assert.All(details.Attempts, static a => Assert.True(a.HasError));
        Assert.All(details.Attempts, static a => Assert.Equal(GatewayFormatters.CostReasonLabel("missing_usage"), a.CostText));
        Assert.Equal(4, details.Settings.Count);
        Assert.True(details.HasSettings);

        Assert.True(await details.SubmitAsync());
        Assert.Equal("req-demo-7f36", sys.LastCopiedText);

        // A request that continued after MAX_TOKENS lists both runs with their prices.
        await stats.InspectRequestAsync(stats.Requests.Single(static r => r.Id == "req-demo-7f34"));
        var continued = Assert.IsType<RequestDetailsViewModel>(dialogs.Requests[^1].Content);
        Assert.Equal(2, continued.Attempts.Count);
        Assert.Equal(GatewayFormatters.FinishLabel("MAX_TOKENS"), continued.Attempts[0].FinishText);
        Assert.All(continued.Attempts, static a => Assert.StartsWith("$", a.CostText, StringComparison.Ordinal));
    }

    [Fact]
    public void Csv_HasRawNumbers_NineDecimalDollars_CrlfAndABom()
    {
        UsageAggregateRowViewModel row = new("demo-01 × gemini, \"x\"", 3, 1, 1_234_567, 1_250_000_000, 2, 1, 2, "1.2M", "$1.25", "—", 0);
        byte[] bytes = StatsViewModel.BuildUtf8BomCsvBytes([row]);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        string text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Equal(
            "Group,Requests,Success,Failure,TotalTokens,AmountUSD,Priced,PartiallyPriced,Unpriced\r\n" +
            "\"demo-01 × gemini, \"\"x\"\"\",4,3,1,1234567,1.250000000,2,1,2\r\n",
            text);
    }

    [Theory]
    [InlineData(0L, "0.000000000")]
    [InlineData(1L, "0.000000001")]
    [InlineData(16_420_000_000L, "16.420000000")]
    [InlineData(-5L, "-0.000000005")]
    public void NanoDollars_KeepEveryDigit(long nano, string expected) =>
        Assert.Equal(expected, StatsViewModel.FormatNanoUsd(nano));

    [Theory]
    [InlineData(0.0, "0%")]
    [InlineData(0.0004, "<0.1%")]
    [InlineData(0.046, "4.6%")]
    [InlineData(0.4, "40%")]
    [InlineData(1.0, "100%")]
    public void Shares_RoundByMagnitude(double share, string expected) =>
        Assert.Equal(expected, StatsViewModel.FormatShare(share));

    [Theory]
    [InlineData(null, "—")]
    [InlineData(640L, "640 ms")]
    [InlineData(21_380L, "21.4 s")]
    public void Durations_ReadNaturally(long? ms, string expected) =>
        Assert.Equal(expected, StatsViewModel.FormatMilliseconds(ms));

    [Fact]
    public void ProportionBarLayout_SplitsTheWidthWithGaps_AndSkipsZeroParts()
    {
        ProportionSegment[] segments =
        [
            new("a", 3, "3", 0.6, "60%", 0),
            new("b", 1, "1", 0.2, "20%", 1),
            new("zero", 0, "0", 0, "0%", 2),
            new("c", 1, "1", 0.2, "20%", ProportionSegment.OtherSlot),
        ];

        IReadOnlyList<(double X, double Width)> layout = ProportionBar.Layout(segments, 104);
        Assert.Equal((0d, 60d), layout[0]);
        Assert.Equal((62d, 20d), layout[1]);
        Assert.Equal(0, layout[2].Width);
        Assert.Equal((84d, 20d), layout[3]);
        Assert.Equal("Ais.Series1Brush", ProportionSegment.BrushKey(0));
        Assert.Equal("Ais.SeriesOtherBrush", ProportionSegment.BrushKey(ProportionSegment.OtherSlot));
        Assert.Equal("a · 3 · 60%", ProportionBar.TipText(segments[0]));
        Assert.All(ProportionBar.Layout(segments, 0), static part => Assert.Equal(0, part.Width));
    }

    [Fact]
    public async Task Trend_AsksForTheRangeWithTheLocalBucket_AndSwitchesMetricsWithoutAsking()
    {
        await using Harness h = await Harness.StartAsync(SevenModels());
        StatsViewModel stats = h.Shell.Stats;
        UsageBounds today = GatewayFormatters.ComputeUsageBounds(UsageRange.Today);
        h.Series = new UsageTimeseriesDto
        {
            BucketSeconds = 3600,
            Buckets =
            [
                new UsageBucketDto { Start = today.FromMs!.Value, Success = 4, Failure = 1, Priced = 4, KnownAmountNano = 5000, Usage = new() { ["totalTokenCount"] = 900 } },
            ],
        };
        await stats.RefreshAsync();

        (long? from, long? to, long? bucket) = h.TrendQueries[^1];
        Assert.Equal((today.FromMs, today.ToMs), (from, to));
        Assert.Equal(UsageSeries.ChooseBucketSeconds(today.FromMs.Value, today.ToMs!.Value, TimeZoneInfo.Local), bucket);
        Assert.True(stats.HasTrend);
        Assert.False(stats.HasTrendNote);
        Assert.Equal(TrendValueFormat.Count, stats.TrendValueFormat);
        Assert.Equal(5, stats.TrendPoints[0].Value);
        Assert.Equal("00:00", stats.TrendPoints[0].AxisLabel);
        Assert.StartsWith(Tr.TrendRequestsValue(5) + "\n", stats.TrendPoints[0].TipText, StringComparison.Ordinal);
        Assert.Contains(Tr.SucceededAndFailed(4, 1), stats.TrendPoints[0].TipText, StringComparison.Ordinal);
        Assert.StartsWith(Tr.TrendByHour, stats.TrendCaption, StringComparison.Ordinal);
        Assert.Contains(Tr.TrendRequests, stats.TrendSummary, StringComparison.Ordinal);
        Assert.Equal(3, stats.TrendMetricOptions.Count);

        int calls = h.TrendQueries.Count;
        stats.TrendMetricIndex = 2;
        Assert.Equal(TrendMetric.Cost, stats.SelectedTrendMetric);
        Assert.Equal(TrendValueFormat.NanoDollars, stats.TrendValueFormat);
        Assert.Equal(5000, stats.TrendPoints[0].Value);
        stats.TrendMetricIndex = 1;
        Assert.Equal(900, stats.TrendPoints[0].Value);
        stats.TrendMetricIndex = -1;
        Assert.Equal(TrendMetric.Tokens, stats.SelectedTrendMetric);
        Assert.Equal(calls, h.TrendQueries.Count);
    }

    [Fact]
    public async Task Trend_ForAll_StartsAtTheDetail_AndAnOldGatewayKeepsTheRestOfThePage()
    {
        long detailSince = DateTimeOffset.UtcNow.AddDays(-3).ToUnixTimeMilliseconds();
        await using Harness h = await Harness.StartAsync(SevenModels() with { DetailSince = detailSince });
        StatsViewModel stats = h.Shell.Stats;
        stats.SelectedRange = UsageRange.All;
        await stats.RefreshAsync();

        UsageTrendWindow window = UsageSeries.Window(default, detailSince, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        Assert.Equal((window.FromMs, window.ToMs), (h.TrendQueries[^1].From, h.TrendQueries[^1].To));
        Assert.StartsWith(Tr.TrendByDay, stats.TrendCaption, StringComparison.Ordinal);
        Assert.False(stats.HasTrend);
        Assert.Equal(Tr.NoUsageInRange, stats.TrendMessage);

        // A gateway from before the trend answers "method not found": the rest of the page loads.
        h.TrendErrorCode = "acp_method_not_found";
        await stats.RefreshAsync();
        Assert.False(stats.HasError);
        Assert.False(stats.HasTrend);
        Assert.Equal(Tr.TrendUnavailable, stats.TrendMessage);
        Assert.Equal("7", stats.TotalRequestsText);
        Assert.Equal(7, stats.AggregateRows.Count);
    }

    [Fact]
    public async Task Trend_NotesAClippedAllRange_AndSkipsRangesTooLongToDraw()
    {
        await using Harness h = await Harness.StartAsync(SevenModels());
        StatsViewModel stats = h.Shell.Stats;
        stats.SelectedRange = UsageRange.All;
        UsageTrendWindow window = UsageSeries.Window(default, 0, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        h.Series = new UsageTimeseriesDto { Buckets = [new UsageBucketDto { Start = window.FromMs, Success = 2 }] };
        await stats.RefreshAsync();
        Assert.True(window.Clipped);
        Assert.True(stats.HasTrend);
        Assert.Equal(Tr.TrendClipped, stats.TrendNote);
        Assert.Equal(2, stats.TrendPoints[0].Value);

        stats.SelectedRange = UsageRange.Custom;
        stats.CustomStartDate = "2024-01-01";
        stats.CustomEndDate = "2025-06-30";
        await stats.RefreshAsync();
        long longFrom = GatewayFormatters.ComputeUsageBounds(UsageRange.Custom, start: "2024-01-01", end: "2025-06-30").FromMs!.Value;
        Assert.DoesNotContain(h.TrendQueries, q => q.From == longFrom);
        Assert.All(h.TrendQueries, static q => Assert.True(q.To - q.From <= UsageSeries.MaxSpanMs));
        Assert.False(stats.HasTrend);
        Assert.False(stats.HasTrendNote);
        Assert.Equal(Tr.TrendTooLong, stats.TrendMessage);
    }

    /// <summary>Seven models over two accounts; tokens 4000, 2000, 1500, 1200, 1000, 300, 100.</summary>
    private static UsageSummaryDto SevenModels()
    {
        (string Account, string Model, long Tokens)[] rows =
        [
            ("demo-01", "m-a", 4000), ("demo-01", "m-b", 2000), ("demo-02", "m-c", 1500), ("demo-02", "m-d", 1200),
            ("demo-01", "m-e", 1000), ("demo-02", "m-f", 300), ("demo-02", "m-g", 100),
        ];
        List<UsageGroupDto> records = [.. rows.Select(static r => new UsageGroupDto
        {
            Account = r.Account,
            Model = "models/" + r.Model,
            Success = 1,
            Priced = 1,
            AmountNano = r.Tokens * 1000,
            Usage = new() { ["totalTokenCount"] = r.Tokens },
        })];
        return new UsageSummaryDto
        {
            Records = records,
            Totals = new UsageTotalDto
            {
                Success = records.Count,
                Priced = records.Count,
                AmountNano = records.Sum(static r => r.AmountNano),
                Usage = new() { ["totalTokenCount"] = rows.Sum(static r => r.Tokens) },
            },
        };
    }

    private sealed class Harness : IAsyncDisposable
    {
        private MockAcpServer? _server;

        public MainShellViewModel Shell { get; private set; } = null!;

        /// <summary>The bounds of every usage.summary call, oldest first.</summary>
        public List<(long? From, long? To)> Queries => [.. _queries];

        /// <summary>The span and bucket width of every usage.timeseries call, oldest first.</summary>
        public List<(long? From, long? To, long? Bucket)> TrendQueries => [.. _trendQueries];

        /// <summary>The usage.timeseries answer.</summary>
        public UsageTimeseriesDto Series { get; set; } = new();

        /// <summary>When set, usage.timeseries fails with this error code instead.</summary>
        public string? TrendErrorCode { get; set; }

        private readonly ConcurrentQueue<(long? From, long? To)> _queries = new();
        private readonly ConcurrentQueue<(long? From, long? To, long? Bucket)> _trendQueries = new();

        public static async Task<Harness> StartAsync(UsageSummaryDto summary)
        {
            var harness = new Harness();
            (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
            harness._server = new MockAcpServer(serverT, (method, p, _, _) =>
            {
                AcpRpcResponseEnvelope response;
                if (method == AcpMethods.UsageSummary)
                {
                    harness._queries.Enqueue((ReadLong(p, "from_ms"), ReadLong(p, "to_ms")));
                    response = MockAcpServer.Ok(summary, AcpJsonContext.Default.UsageSummaryDto);
                }
                else if (method == AcpMethods.UsageRequests)
                {
                    response = MockAcpServer.Ok(new RequestPageDto(), AcpJsonContext.Default.RequestPageDto);
                }
                else if (method == AcpMethods.UsageTimeseries)
                {
                    harness._trendQueries.Enqueue((ReadLong(p, "from_ms"), ReadLong(p, "to_ms"), ReadLong(p, "bucket_seconds")));
                    response = harness.TrendErrorCode is { } code
                        ? new AcpRpcResponseEnvelope { Ok = false, Error = new AcpErrorPayload { Status = 404, Code = code, Message = "Unknown ACP method" } }
                        : MockAcpServer.Ok(harness.Series, AcpJsonContext.Default.UsageTimeseriesDto);
                }
                else
                {
                    response = MockAcpServer.OkJson("{}");
                }

                return Task.FromResult<AcpRpcResponseEnvelope?>(response);
            });
            await harness._server.StartAsync();

            var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
            harness.Shell = new MainShellViewModel(ctx);
            await harness.Shell.WorkspaceConnect.AttachLocalIpcAsync();
            return harness;
        }

        public async ValueTask DisposeAsync()
        {
            await Shell.DisposeAsync();
            if (_server is not null)
            {
                await _server.DisposeAsync();
            }
        }

        private static long? ReadLong(JsonElement? parameters, string name) =>
            parameters is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
                ? value.GetInt64()
                : null;
    }
}
