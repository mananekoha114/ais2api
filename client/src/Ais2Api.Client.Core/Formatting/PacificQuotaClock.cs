// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.Core.Formatting;

public readonly record struct PacificQuotaResetInfo(
    DateOnly PacificQuotaDate,
    DateTimeOffset NextResetUtc,
    long NextResetUnixSeconds,
    TimeSpan Remaining,
    TimeSpan QuotaDayLength);

/// <summary>
/// Cross-platform Pacific Time daily quota reset calculator supporting both IANA
/// (<c>America/Los_Angeles</c>) and Windows (<c>Pacific Standard Time</c>) time zone IDs,
/// accurately handling 23-hour spring-forward and 25-hour fall-back DST transition days.
/// </summary>
public static class PacificQuotaClock
{
    private static readonly Lazy<TimeZoneInfo> PacificZoneLazy = new(ResolvePacificTimeZone);

    public static TimeZoneInfo PacificTimeZone => PacificZoneLazy.Value;

    public static TimeZoneInfo ResolvePacificTimeZone()
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById("America/Los_Angeles", out TimeZoneInfo? iana))
        {
            return iana;
        }

        if (TimeZoneInfo.TryFindSystemTimeZoneById("Pacific Standard Time", out TimeZoneInfo? windows))
        {
            return windows;
        }

        // Fixed PST (-08:00) emergency fallback if OS tzdata is completely absent.
        return TimeZoneInfo.CreateCustomTimeZone("America/Los_Angeles", TimeSpan.FromHours(-8), "Pacific Time", "PST");
    }

    /// <summary>
    /// Computes the next midnight Pacific Time reset instant and current Pacific quota day length
    /// (23h on spring forward, 24h normally, 25h on fall back).
    /// </summary>
    public static PacificQuotaResetInfo ComputeResetInfo(DateTimeOffset utcNow, TimeZoneInfo? pacificZoneOverride = null)
    {
        TimeZoneInfo tz = pacificZoneOverride ?? PacificTimeZone;
        DateTimeOffset utc = utcNow.ToUniversalTime();
        DateTimeOffset pacificNow = TimeZoneInfo.ConvertTime(utc, tz);
        DateOnly currentDate = DateOnly.FromDateTime(pacificNow.DateTime);

        DateTimeOffset startOfDayUtc = ResolvePacificMidnightUtc(currentDate, tz);
        DateTimeOffset nextResetUtc = ResolvePacificMidnightUtc(currentDate.AddDays(1), tz);

        TimeSpan remaining = nextResetUtc - utc;
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        return new PacificQuotaResetInfo(
            PacificQuotaDate: currentDate,
            NextResetUtc: nextResetUtc,
            NextResetUnixSeconds: nextResetUtc.ToUnixTimeSeconds(),
            Remaining: remaining,
            QuotaDayLength: nextResetUtc - startOfDayUtc);
    }

    /// <summary>
    /// Formats a human-readable countdown to the next midnight Pacific quota reset.
    /// </summary>
    public static string FormatCountdown(DateTimeOffset utcNow, TimeZoneInfo? pacificZoneOverride = null)
    {
        PacificQuotaResetInfo info = ComputeResetInfo(utcNow, pacificZoneOverride);
        long remainingSeconds = (long)Math.Ceiling(info.Remaining.TotalSeconds);
        return GatewayFormatters.FormatDuration(remainingSeconds);
    }

    private static DateTimeOffset ResolvePacificMidnightUtc(DateOnly pacificDate, TimeZoneInfo tz)
    {
        DateTime localMidnight = pacificDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        TimeSpan offset = tz.GetUtcOffset(localMidnight);
        return new DateTimeOffset(localMidnight, offset).ToUniversalTime();
    }
}
