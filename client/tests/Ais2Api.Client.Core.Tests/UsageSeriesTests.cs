// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

/// <summary>The usage trend: bucket widths per time zone, local slots across DST, the "all" window and labels.</summary>
public sealed partial class UsageSeriesTests
{
    private const long Minute = 60_000;
    private const long Hour = UsageSeries.HourMs;

    private static readonly TimeZoneInfo NewYork = Zone("America/New_York", "Eastern Standard Time");
    private static readonly TimeZoneInfo Kolkata = Zone("Asia/Kolkata", "India Standard Time");
    private static readonly TimeZoneInfo Kathmandu = Zone("Asia/Kathmandu", "Nepal Standard Time");
    private static readonly TimeZoneInfo LordHowe = Zone("Australia/Lord_Howe", "Lord Howe Standard Time");

    [GeneratedRegex(@"\p{IsCJKUnifiedIdeographs}")]
    private static partial Regex Chinese();

    [Fact]
    public void BucketWidth_KeepsEveryLocalHourOnABucketEdge()
    {
        foreach ((TimeZoneInfo zone, int seconds) in new[] { (NewYork, 3600), (Kolkata, 1800), (Kathmandu, 900), (TimeZoneInfo.Utc, 3600) })
        {
            (long from, long to) = Day(new DateOnly(2026, 11, 29), zone);
            Assert.Equal(seconds, UsageSeries.ChooseBucketSeconds(from, to, zone));
            Assert.Equal(0, from % (seconds * 1000L));
        }

        long yearFrom = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        long yearTo = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.Equal(3600, UsageSeries.ChooseBucketSeconds(yearFrom, yearTo, NewYork));

        // Lord Howe Island switches between +10:30 and +11:00, so a whole year needs half-hour buckets.
        Assert.Equal(1800, UsageSeries.ChooseBucketSeconds(yearFrom, yearTo, LordHowe));
    }

    [Fact]
    public void Merge_FoldsBucketsIntoLocalHours_AcrossBothDstChanges()
    {
        IReadOnlyList<UsageSlot> Hours(DateOnly date)
        {
            (long from, long to) = Day(date, NewYork);
            Assert.Equal(TrendUnit.Hour, UsageSeries.UnitFor(from, to));
            return UsageSeries.Merge([], from, to, UsageSeries.ChooseBucketSeconds(from, to, NewYork), TrendUnit.Hour, NewYork, long.MaxValue);
        }

        Assert.Equal(23, Hours(new DateOnly(2026, 3, 8)).Count);
        Assert.Equal(24, Hours(new DateOnly(2026, 11, 2)).Count);
        IReadOnlyList<UsageSlot> fallBack = Hours(new DateOnly(2026, 11, 1));
        Assert.Equal(25, fallBack.Count);
        Assert.Equal([0, 1, 1, 2], fallBack.Take(4).Select(s => LocalHour(s.StartMs, NewYork)));
        Assert.All(fallBack, static s => Assert.Equal(Hour, s.EndMs - s.StartMs));

        (long india, long indiaEnd) = Day(new DateOnly(2026, 11, 29), Kolkata);
        IReadOnlyList<UsageSlot> halves = UsageSeries.Merge(
            [Bucket(india, 1), Bucket(india + (30 * Minute), 2), Bucket(india + (90 * Minute), 4)],
            india, indiaEnd, 1800, TrendUnit.Hour, Kolkata, long.MaxValue);
        Assert.Equal(24, halves.Count);
        Assert.Equal([3L, 4L, 0L], halves.Take(3).Select(static s => s.Total.Success));
        Assert.Equal(3000, halves[0].Total.KnownAmountNano);
        Assert.Equal(30, halves[0].Total.Usage["totalTokenCount"]);
        Assert.Equal(india + Hour, halves[0].EndMs);

        (long nepal, long nepalEnd) = Day(new DateOnly(2026, 11, 29), Kathmandu);
        IReadOnlyList<UsageSlot> quarters = UsageSeries.Merge(
            [Bucket(nepal + (45 * Minute), 1), Bucket(nepal + Hour, 2), Bucket(nepalEnd, 9)],
            nepal, nepalEnd, 900, TrendUnit.Hour, Kathmandu, long.MaxValue);
        Assert.Equal(24, quarters.Count);
        Assert.Equal([1L, 2L], quarters.Take(2).Select(static s => s.Total.Success));
        Assert.Equal(3, quarters.Sum(static s => s.Total.Success));
    }

    [Fact]
    public void Merge_ZeroFillsLocalDays_AndStopsAtTheCurrentSlot()
    {
        var today = new DateOnly(2026, 11, 29);
        long now = Local(today, 10, 20, NewYork);
        (long from, long to) = Day(today, NewYork);
        IReadOnlyList<UsageSlot> hours = UsageSeries.Merge([Bucket(from + (10 * Hour), 1)], from, to, 3600, TrendUnit.Hour, NewYork, now);
        Assert.Equal(11, hours.Count);
        Assert.Equal(Local(today, 10, 0, NewYork), hours[^1].StartMs);
        Assert.Equal(Local(today, 11, 0, NewYork), hours[^1].EndMs);
        Assert.Equal(1, hours[^1].Total.Success);

        UsageBounds week = GatewayFormatters.ComputeUsageBounds(UsageRange.Week, today, NewYork);
        Assert.Equal(TrendUnit.Day, UsageSeries.UnitFor(week.FromMs!.Value, week.ToMs!.Value));
        IReadOnlyList<UsageSlot> days = UsageSeries.Merge(
            [Bucket(week.FromMs.Value + (5 * Hour), 2), Bucket(Local(new DateOnly(2026, 11, 28), 23, 0, NewYork), 3)],
            week.FromMs.Value, week.ToMs.Value, 3600, TrendUnit.Day, NewYork, now);
        Assert.Equal([23, 24, 25, 26, 27, 28, 29], days.Select(s => LocalDay(s.StartMs, NewYork)));
        Assert.Equal([2L, 0, 0, 0, 0, 3, 0], days.Select(static s => s.Total.Success));

        UsageBounds month = GatewayFormatters.ComputeUsageBounds(UsageRange.Month, today, NewYork);
        IReadOnlyList<UsageSlot> monthDays = UsageSeries.Merge([], month.FromMs!.Value, month.ToMs!.Value, 3600, TrendUnit.Day, NewYork, now);
        Assert.Equal(29, monthDays.Count);
        Assert.Equal(25 * Hour, monthDays[0].EndMs - monthDays[0].StartMs);

        Assert.Throws<ArgumentOutOfRangeException>(() => UsageSeries.Merge([], from, to, 60, TrendUnit.Hour, NewYork, now));
        Assert.Throws<ArgumentOutOfRangeException>(() => UsageSeries.Merge([], 0, UsageSeries.MaxSpanMs + 1, 3600, TrendUnit.Day, NewYork, now));
    }

    [Fact]
    public void Window_CoversRetainedDetail_UpTo366LocalDays()
    {
        var today = new DateOnly(2026, 11, 29);
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(Local(today, 10, 0, NewYork));
        Assert.Equal(new UsageTrendWindow(1, 2, false), UsageSeries.Window(new UsageBounds(1, 2), 0, now, NewYork));

        long tomorrow = Day(today.AddDays(1), NewYork).From;
        Assert.Equal(
            new UsageTrendWindow(Day(new DateOnly(2026, 11, 20), NewYork).From, tomorrow, false),
            UsageSeries.Window(default, Local(new DateOnly(2026, 11, 20), 15, 0, NewYork), now, NewYork));
        Assert.Equal(Day(today, NewYork).From, UsageSeries.Window(default, Local(new DateOnly(2026, 12, 3), 0, 0, NewYork), now, NewYork).FromMs);

        UsageTrendWindow all = UsageSeries.Window(default, 1, now, NewYork);
        Assert.Equal(new UsageTrendWindow(Day(new DateOnly(2025, 11, 29), NewYork).From, tomorrow, true), all);
        Assert.True(all.ToMs - all.FromMs <= UsageSeries.MaxSpanMs);
        Assert.Equal(TrendUnit.Day, UsageSeries.UnitFor(all.FromMs, all.ToMs));
        int bucket = UsageSeries.ChooseBucketSeconds(all.FromMs, all.ToMs, NewYork);
        Assert.Equal(366, UsageSeries.Merge([], all.FromMs, all.ToMs, bucket, TrendUnit.Day, NewYork, long.MaxValue).Count);
    }

    [Fact]
    public void ValuesAndLabels_FollowTheMetricAndLanguage()
    {
        var total = new UsageTotalDto
        {
            Success = 2,
            Failure = 1,
            KnownAmountNano = 7,
            Usage = new() { ["promptTokenCount"] = 4, ["candidatesTokenCount"] = 1 },
        };
        Assert.Equal(3, UsageSeries.Value(total, TrendMetric.Requests));
        Assert.Equal(5, UsageSeries.Value(total, TrendMetric.Tokens));
        Assert.Equal(7, UsageSeries.Value(total, TrendMetric.Cost));

        var date = new DateOnly(2026, 11, 27);
        long start = Local(date, 10, 0, NewYork);
        var hourSlot = new UsageSlot(start, start + Hour, total);
        var daySlot = new UsageSlot(Day(date, NewYork).From, Day(date, NewYork).To, total);
        Assert.Equal("America/New_York", UsageSeries.ZoneName(NewYork));
        Assert.Equal("Asia/Kathmandu", UsageSeries.ZoneName(Kathmandu));
        Assert.Equal("10:00", UsageSeries.AxisLabel(start, TrendUnit.Hour, NewYork));
        Assert.Equal("11/27", UsageSeries.AxisLabel(daySlot.StartMs, TrendUnit.Day, NewYork));
        Assert.Equal("10:00–11:00", UsageSeries.PeriodText(hourSlot, TrendUnit.Hour, NewYork));
        Assert.Equal("2026年11月27日 周五", UsageSeries.PeriodText(daySlot, TrendUnit.Day, NewYork));
        using (Locale.Override(ClientLanguage.En))
        {
            string english = UsageSeries.PeriodText(daySlot, TrendUnit.Day, NewYork);
            Assert.Equal("Fri, Nov 27, 2026", english);
            Assert.DoesNotMatch(Chinese(), english);
        }
    }

    private static UsageBucketDto Bucket(long start, long success) => new()
    {
        Start = start,
        Success = success,
        KnownAmountNano = success * 1000,
        Usage = new() { ["totalTokenCount"] = success * 10 },
    };

    private static (long From, long To) Day(DateOnly date, TimeZoneInfo zone)
    {
        UsageBounds bounds = GatewayFormatters.ComputeUsageBounds(UsageRange.Today, date, zone);
        return (bounds.FromMs!.Value, bounds.ToMs!.Value);
    }

    private static long Local(DateOnly date, int hour, int minute, TimeZoneInfo zone)
    {
        DateTime local = date.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUnixTimeMilliseconds();
    }

    private static int LocalHour(long ms, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).Hour;

    private static int LocalDay(long ms, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).Day;

    /// <summary>The IANA zone, or its Windows name where ICU is missing; fails rather than skips when neither exists.</summary>
    private static TimeZoneInfo Zone(string iana, string windows) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(iana, out TimeZoneInfo? zone) || TimeZoneInfo.TryFindSystemTimeZoneById(windows, out zone)
            ? zone
            : throw new InvalidOperationException($"Time zone {iana} ({windows}) is not available.");
}
