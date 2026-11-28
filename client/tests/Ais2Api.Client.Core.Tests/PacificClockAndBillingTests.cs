// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Billing;
using Ais2Api.Client.Core.Formatting;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class PacificClockAndBillingTests
{
    [Fact]
    public void PacificQuotaClock_HandlesNormal24h_Spring23h_AndFallBack25hDstDays()
    {
        // Standard winter day (PST, UTC-8): 2026-01-15 10:00 PST = 18:00 UTC -> next midnight is 2026-01-16 08:00 UTC.
        var winterUtc = new DateTimeOffset(2026, 1, 15, 18, 0, 0, TimeSpan.Zero);
        PacificQuotaResetInfo winterInfo = PacificQuotaClock.ComputeResetInfo(winterUtc);
        Assert.Equal(new DateOnly(2026, 1, 15), winterInfo.PacificQuotaDate);
        Assert.Equal(TimeSpan.FromHours(24), winterInfo.QuotaDayLength);
        Assert.Equal(TimeSpan.FromHours(14), winterInfo.Remaining);
        Assert.Equal(new DateTimeOffset(2026, 1, 16, 8, 0, 0, TimeSpan.Zero), winterInfo.NextResetUtc);

        // Spring forward DST day (2026-03-08 in America/Los_Angeles -> 23 hours long).
        // 2026-03-08 00:30 PST = 2026-03-08 08:30 UTC; next midnight 2026-03-09 00:00 PDT = 2026-03-09 07:00 UTC.
        var springUtc = new DateTimeOffset(2026, 3, 8, 8, 30, 0, TimeSpan.Zero);
        PacificQuotaResetInfo springInfo = PacificQuotaClock.ComputeResetInfo(springUtc);
        Assert.Equal(new DateOnly(2026, 3, 8), springInfo.PacificQuotaDate);
        Assert.Equal(TimeSpan.FromHours(23), springInfo.QuotaDayLength);
        Assert.Equal(TimeSpan.FromHours(22.5), springInfo.Remaining);

        // Fall back DST day (2026-11-01 in America/Los_Angeles -> 25 hours long!).
        // 2026-11-01 00:30 PDT = 2026-11-01 07:30 UTC; next midnight 2026-11-02 00:00 PST = 2026-11-02 08:00 UTC.
        var fallUtc = new DateTimeOffset(2026, 11, 1, 7, 30, 0, TimeSpan.Zero);
        PacificQuotaResetInfo fallInfo = PacificQuotaClock.ComputeResetInfo(fallUtc);
        Assert.Equal(new DateOnly(2026, 11, 1), fallInfo.PacificQuotaDate);
        Assert.Equal(TimeSpan.FromHours(25), fallInfo.QuotaDayLength);
        Assert.Equal(TimeSpan.FromHours(24.5), fallInfo.Remaining);

        string countdown = PacificQuotaClock.FormatCountdown(fallUtc);
        Assert.Equal("1 天 0 小时", countdown);
    }

    [Fact]
    public void BillingCalculator_ComputesExactPicoToNanoUsdWithoutFloatDrift()
    {
        // $0.15 / 1M tokens = 150,000 pico-USD per token.
        // 1,000,000 tokens * 150,000 pico/token = 150,000,000,000 pico = 150,000,000 nano = $0.15.
        Assert.Equal(150_000_000L, BillingCalculator.ComputeLineNano(1_000_000, 150_000));
        Assert.Equal(1L, BillingCalculator.ComputeLineNano(1, 500)); // Half-up rounding
        Assert.Equal(0L, BillingCalculator.ComputeLineNano(1, 499));

        var quote = new PriceQuoteDto
        {
            Model = "gemini-2.5-pro",
            Supported = true,
            Tiers =
            [
                new PriceTierDto { AboveTokens = 0, InputPico = 1_250_000, OutputPico = 10_000_000, CachePico = 312_500 },
                new PriceTierDto { AboveTokens = 200_000, InputPico = 2_500_000, OutputPico = 15_000_000, CachePico = 625_000 },
            ],
        };

        // Low tier (<= 200,000 prompt tokens).
        RequestCostDto lowCost = BillingCalculator.PriceAttempt(quote, nonCachedInputTokens: 100_000, cachedInputTokens: 50_000, outputTokens: 10_000, reasoningTokens: 5_000);
        Assert.Equal("priced", lowCost.Status);
        Assert.Equal(0L, lowCost.AboveTokens);
        // 100k*1.25M/1000 = 125M nano + 50k*312.5k/1000 = 15.625M nano + 10k*10M/1000 = 100M nano + 5k*10M/1000 = 50M nano = 290,625,000 nano ($0.290625)
        Assert.Equal(290_625_000L, lowCost.AmountNano);
        Assert.Equal("$0.290625", GatewayFormatters.FormatDollars(lowCost.AmountNano));

        // High tier (> 200,000 prompt tokens).
        RequestCostDto highCost = BillingCalculator.PriceAttempt(quote, nonCachedInputTokens: 250_000, cachedInputTokens: 0, outputTokens: 1_000);
        Assert.Equal("priced", highCost.Status);
        Assert.Equal(200_000L, highCost.AboveTokens);
        Assert.Equal(640_000_000L, highCost.AmountNano);

        // Partial attempt aggregation.
        RequestEstimateDto partial = BillingCalculator.AggregateAttempts([
            lowCost,
            new RequestCostDto { Status = "unpriced", Reason = "incomplete_usage" },
        ]);
        Assert.Equal("unpriced", partial.Status);
        Assert.Equal("incomplete_attempts", partial.Reason);
        Assert.Equal(290_625_000L, partial.KnownAmountNano);
        Assert.Equal(1L, partial.UnpricedAttempts);

        // Group aggregation.
        UsageTotalDto combined = BillingCalculator.AggregateGroups([
            new UsageGroupDto { Account = "a1", Model = "m1", Success = 2, Failure = 1, Priced = 2, Unpriced = 1, AmountNano = 100, KnownAmountNano = 100, Usage = new() { ["promptTokenCount"] = 500 } },
            new UsageGroupDto { Account = "a2", Model = "m1", Success = 3, Failure = 0, Priced = 3, Unpriced = 0, AmountNano = 250, KnownAmountNano = 250, Usage = new() { ["promptTokenCount"] = 700 } },
        ]);
        Assert.Equal(5, combined.Success);
        Assert.Equal(350, combined.AmountNano);
        Assert.Equal(1200, combined.Usage["promptTokenCount"]);
    }
}
