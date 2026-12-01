// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Billing;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.Core.Formatting;

/// <summary>How a usage trend groups time: by local hour (one local day) or by local day.</summary>
public enum TrendUnit
{
    Hour,
    Day,
}

/// <summary>What a usage trend shows: requests, tokens or the known cost in nano-dollars.</summary>
public enum TrendMetric
{
    Requests,
    Tokens,
    Cost,
}

/// <summary>One drawn slot of a usage trend: its local start and end in Unix milliseconds and its totals.</summary>
public sealed record UsageSlot(long StartMs, long EndMs, UsageTotalDto Total);

/// <summary>The span a trend covers, <c>[FromMs, ToMs)</c>, and whether "all" was cut to 366 local days.</summary>
public readonly record struct UsageTrendWindow(long FromMs, long ToMs, bool Clipped);

/// <summary>
/// Turns the gateway's UTC-aligned usage buckets into local hours or days. The time zone is always a
/// parameter, so results don't depend on the machine running them.
/// </summary>
public static class UsageSeries
{
    public const long HourMs = 3_600_000;

    /// <summary>The gateway rejects time series spanning more than 367 days.</summary>
    public const long MaxSpanMs = 367L * 24 * HourMs;

    /// <summary>
    /// The widest bucket (3600, 1800 or 900 seconds) that puts every local hour boundary in
    /// <c>[fromMs, toMs]</c> on a bucket edge: whole-hour offsets take hours, half-hour offsets
    /// (India) half hours, and anything else (Nepal) quarter hours.
    /// </summary>
    public static int ChooseBucketSeconds(long fromMs, long toMs, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        int seconds = 3600;
        for (long t = fromMs; ; t = Math.Min(t + HourMs, toMs))
        {
            double minutes = timeZone.GetUtcOffset(DateTimeOffset.FromUnixTimeMilliseconds(t)).TotalMinutes;
            if (minutes % 30 != 0)
            {
                return 900;
            }

            if (minutes % 60 != 0)
            {
                seconds = 1800;
            }

            if (t >= toMs)
            {
                return seconds;
            }
        }
    }

    /// <summary>One local day, a 25-hour DST day included, goes by hour; anything longer by day.</summary>
    public static TrendUnit UnitFor(long fromMs, long toMs) =>
        toMs - fromMs <= 25 * HourMs ? TrendUnit.Hour : TrendUnit.Day;

    /// <summary>
    /// The span of a trend: explicit bounds as they are; for "all" (no bounds) the retained detail,
    /// from the local day of <paramref name="detailSinceMs"/> to tomorrow, at most 366 local days.
    /// </summary>
    public static UsageTrendWindow Window(UsageBounds bounds, long detailSinceMs, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        if (bounds.FromMs is long from && bounds.ToMs is long to)
        {
            return new UsageTrendWindow(from, to, false);
        }

        DateOnly today = LocalDate(now.ToUnixTimeMilliseconds(), timeZone);
        DateOnly earliest = today.AddDays(-365);
        DateOnly since = LocalDate(Math.Max(0, detailSinceMs), timeZone);
        bool clipped = since < earliest;
        DateOnly start = clipped ? earliest : since > today ? today : since;
        return new UsageTrendWindow(
            GatewayFormatters.LocalMidnightUnixMs(start, timeZone),
            GatewayFormatters.LocalMidnightUnixMs(today.AddDays(1), timeZone),
            clipped);
    }

    /// <summary>
    /// Folds the buckets into local hours or days of <c>[fromMs, toMs)</c>. Missing slots are zero,
    /// slots starting after <paramref name="nowMs"/> are left out (today stops at the current hour),
    /// and a DST day has 23 or 25 hourly slots. Buckets outside the span are ignored.
    /// </summary>
    public static IReadOnlyList<UsageSlot> Merge(
        IEnumerable<UsageBucketDto> buckets,
        long fromMs,
        long toMs,
        int bucketSeconds,
        TrendUnit unit,
        TimeZoneInfo timeZone,
        long nowMs)
    {
        ArgumentNullException.ThrowIfNull(buckets);
        ArgumentNullException.ThrowIfNull(timeZone);
        if (bucketSeconds is not (900 or 1800 or 3600))
        {
            throw new ArgumentOutOfRangeException(nameof(bucketSeconds), bucketSeconds, "Buckets are 900, 1800 or 3600 seconds.");
        }

        ArgumentOutOfRangeException.ThrowIfGreaterThan(toMs - fromMs, MaxSpanMs, nameof(toMs));
        long step = bucketSeconds * 1000L;
        var starts = new List<long>();
        var slotOf = new Dictionary<long, int>();
        long end = toMs;
        int previousDay = -1;
        for (long t = Math.DivRem(fromMs, step, out long rest) * step - (rest < 0 ? step : 0); t < toMs; t += step)
        {
            DateTime local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(t), timeZone).DateTime;
            int day = (local.Year * 10000) + (local.Month * 100) + local.Day;
            bool boundary = starts.Count == 0 || (unit == TrendUnit.Hour ? local.Minute == 0 : day != previousDay);
            previousDay = day;
            if (boundary)
            {
                if (t > nowMs)
                {
                    end = t;
                    break;
                }

                starts.Add(t);
            }

            slotOf[t] = starts.Count - 1;
        }

        var groups = new List<UsageTotalDto>?[starts.Count];
        foreach (UsageBucketDto bucket in buckets)
        {
            if (slotOf.TryGetValue(bucket.Start, out int index))
            {
                (groups[index] ??= []).Add(bucket);
            }
        }

        var slots = new UsageSlot[starts.Count];
        for (int i = 0; i < slots.Length; i++)
        {
            slots[i] = new UsageSlot(starts[i], i + 1 < starts.Count ? starts[i + 1] : end, BillingCalculator.AggregateGroups(groups[i] ?? []));
        }

        return slots;
    }

    /// <summary>The value a slot shows for a metric: success plus failure, total tokens, or known nano-dollars.</summary>
    public static long Value(UsageTotalDto total, TrendMetric metric)
    {
        ArgumentNullException.ThrowIfNull(total);
        return metric switch
        {
            TrendMetric.Tokens => GatewayFormatters.ComputeUsageTotals(total.Usage).Total,
            TrendMetric.Cost => total.KnownAmountNano,
            _ => total.Success + total.Failure,
        };
    }

    /// <summary>The axis label of a slot: <c>HH:00</c> by hour, <c>M/d</c> by day.</summary>
    public static string AxisLabel(long startMs, TrendUnit unit, TimeZoneInfo timeZone)
    {
        DateTime local = Local(startMs, timeZone);
        return unit == TrendUnit.Hour
            ? local.ToString("HH:00", CultureInfo.InvariantCulture)
            : local.ToString("M/d", CultureInfo.InvariantCulture);
    }

    /// <summary>The period of a slot in words: <c>10:00–11:00</c> by hour, the full local date by day.</summary>
    public static string PeriodText(UsageSlot slot, TrendUnit unit, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(slot);
        DateTime start = Local(slot.StartMs, timeZone);
        if (unit == TrendUnit.Hour)
        {
            DateTime end = Local(slot.EndMs, timeZone);
            return string.Create(CultureInfo.InvariantCulture, $"{start:HH:mm}–{end:HH:mm}");
        }

        return start.ToString(Locale.T("yyyy年M月d日 ddd", "ddd, MMM d, yyyy"), Locale.Culture);
    }

    /// <summary>The IANA name of a time zone (Asia/Tokyo) where one is known, as the WebUI shows it.</summary>
    public static string ZoneName(TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        return !timeZone.HasIanaId && TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZone.Id, out string? iana) ? iana : timeZone.Id;
    }

    private static DateTime Local(long ms, TimeZoneInfo timeZone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), timeZone).DateTime;

    private static DateOnly LocalDate(long ms, TimeZoneInfo timeZone) => DateOnly.FromDateTime(Local(ms, timeZone));
}
