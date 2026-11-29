// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;

namespace Ais2Api.Client.Core.Billing;

/// <summary>
/// Exact integer pico-USD / nano-USD billing calculator and usage aggregator.
/// Avoids floating-point drift by using 128-bit integer arithmetic:
/// <c>1 USD = 10^9 nano-USD = 10^12 pico-USD</c>; rates are expressed in pico-USD per token
/// (numerically equal to micro-USD per million tokens).
/// </summary>
public static class BillingCalculator
{
    public const long PicoPerNano = 1_000L;
    public const long NanoPerUsd = 1_000_000_000L;

    /// <summary>
    /// Computes exact line cost in nano-USD from token count and pico-USD per token rate
    /// using half-up integer rounding (<c>(tokens * ratePico + 500) / 1000</c>).
    /// </summary>
    public static long ComputeLineNano(long tokens, long ratePico)
    {
        if (tokens <= 0 || ratePico <= 0)
        {
            return 0;
        }

        Int128 picoTotal = (Int128)tokens * (Int128)ratePico;
        Int128 roundedNano = (picoTotal + (PicoPerNano / 2)) / PicoPerNano;
        return checked((long)roundedNano);
    }

    /// <summary>
    /// Selects the highest matching pricing tier whose <see cref="PriceTierDto.AboveTokens"/>
    /// threshold is satisfied by <paramref name="promptTokens"/>.
    /// </summary>
    public static PriceTierDto? SelectTier(PriceQuoteDto quote, long promptTokens)
    {
        if (!quote.Supported || quote.Tiers.Count == 0)
        {
            return null;
        }

        PriceTierDto? selected = null;
        foreach (PriceTierDto tier in quote.Tiers)
        {
            if (tier.AboveTokens == 0 || promptTokens > tier.AboveTokens)
            {
                if (selected is null || tier.AboveTokens >= selected.AboveTokens)
                {
                    selected = tier;
                }
            }
        }

        return selected;
    }

    /// <summary>
    /// Estimates a single attempt's cost from token breakdown and a <see cref="PriceQuoteDto"/>.
    /// </summary>
    public static RequestCostDto PriceAttempt(
        PriceQuoteDto? quote,
        long nonCachedInputTokens,
        long cachedInputTokens,
        long outputTokens,
        long reasoningTokens = 0)
    {
        if (quote is null || !quote.Supported)
        {
            return new RequestCostDto { Status = "unpriced", Reason = "missing_price" };
        }

        long totalPrompt = nonCachedInputTokens + cachedInputTokens;
        PriceTierDto? tier = SelectTier(quote, totalPrompt);
        if (tier is null)
        {
            return new RequestCostDto { Status = "unpriced", Reason = "unsupported_price_tier", Quote = quote };
        }

        var lines = new List<RequestCostLineDto>();
        long totalNano = 0;

        if (nonCachedInputTokens > 0)
        {
            if (!tier.InputPico.HasValue)
            {
                return new RequestCostDto { Status = "unpriced", Reason = "missing_price", Quote = quote, AboveTokens = tier.AboveTokens };
            }

            long nano = ComputeLineNano(nonCachedInputTokens, tier.InputPico.Value);
            totalNano = checked(totalNano + nano);
            lines.Add(new RequestCostLineDto { Kind = "input", Tokens = nonCachedInputTokens, RatePico = tier.InputPico, AmountNano = nano });
        }

        if (cachedInputTokens > 0)
        {
            if (!tier.CachePico.HasValue)
            {
                return new RequestCostDto { Status = "unpriced", Reason = "missing_price", Quote = quote, AboveTokens = tier.AboveTokens };
            }

            long nano = ComputeLineNano(cachedInputTokens, tier.CachePico.Value);
            totalNano = checked(totalNano + nano);
            lines.Add(new RequestCostLineDto { Kind = "cache_read", Tokens = cachedInputTokens, RatePico = tier.CachePico, AmountNano = nano });
        }

        if (outputTokens > 0)
        {
            if (!tier.OutputPico.HasValue)
            {
                return new RequestCostDto { Status = "unpriced", Reason = "missing_price", Quote = quote, AboveTokens = tier.AboveTokens };
            }

            long nano = ComputeLineNano(outputTokens, tier.OutputPico.Value);
            totalNano = checked(totalNano + nano);
            lines.Add(new RequestCostLineDto { Kind = "output", Tokens = outputTokens, RatePico = tier.OutputPico, AmountNano = nano });
        }

        if (reasoningTokens > 0)
        {
            if (!tier.OutputPico.HasValue)
            {
                return new RequestCostDto { Status = "unpriced", Reason = "missing_price", Quote = quote, AboveTokens = tier.AboveTokens };
            }

            long nano = ComputeLineNano(reasoningTokens, tier.OutputPico.Value);
            totalNano = checked(totalNano + nano);
            lines.Add(new RequestCostLineDto { Kind = "reasoning", Tokens = reasoningTokens, RatePico = tier.OutputPico, AmountNano = nano });
        }

        return new RequestCostDto
        {
            Status = "priced",
            Reason = string.Empty,
            AmountNano = totalNano,
            Currency = quote.Currency,
            Quote = quote,
            AboveTokens = tier.AboveTokens,
            Lines = lines,
        };
    }

    /// <summary>
    /// Aggregates attempt costs into a <see cref="RequestEstimateDto"/> preserving partial pricing details.
    /// </summary>
    public static RequestEstimateDto AggregateAttempts(IReadOnlyList<RequestCostDto> attemptCosts)
    {
        if (attemptCosts.Count == 0)
        {
            return new RequestEstimateDto { Status = "unpriced", Reason = "pending" };
        }

        long pricedSum = 0;
        int pricedCount = 0;
        int unpricedCount = 0;
        string? firstUnpricedReason = null;

        foreach (RequestCostDto cost in attemptCosts)
        {
            if (string.Equals(cost.Status, "priced", StringComparison.Ordinal) && cost.AmountNano.HasValue)
            {
                pricedSum = checked(pricedSum + cost.AmountNano.Value);
                pricedCount++;
            }
            else
            {
                unpricedCount++;
                firstUnpricedReason ??= cost.Reason;
            }
        }

        if (unpricedCount == 0)
        {
            return new RequestEstimateDto
            {
                Status = "priced",
                Reason = string.Empty,
                AmountNano = pricedSum,
                KnownAmountNano = pricedSum,
                UnpricedAttempts = 0,
            };
        }

        return new RequestEstimateDto
        {
            Status = "unpriced",
            Reason = pricedCount > 0 ? "incomplete_attempts" : (firstUnpricedReason ?? "missing_usage"),
            AmountNano = null,
            KnownAmountNano = pricedCount > 0 ? pricedSum : null,
            UnpricedAttempts = unpricedCount,
        };
    }

    /// <summary>
    /// Aggregates multiple <see cref="UsageGroupDto"/> rows into a combined <see cref="UsageTotalDto"/>.
    /// </summary>
    public static UsageTotalDto AggregateGroups(IEnumerable<UsageTotalDto> groups)
    {
        long success = 0;
        long failure = 0;
        long priced = 0;
        long unpriced = 0;
        long amountNano = 0;
        long knownAmountNano = 0;
        long partiallyPriced = 0;
        var usage = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (UsageTotalDto g in groups)
        {
            success += g.Success;
            failure += g.Failure;
            priced += g.Priced;
            unpriced += g.Unpriced;
            amountNano = checked(amountNano + g.AmountNano);
            knownAmountNano = checked(knownAmountNano + g.KnownAmountNano);
            partiallyPriced += g.PartiallyPriced;

            foreach ((string key, long val) in g.Usage)
            {
                usage[key] = usage.TryGetValue(key, out long existing) ? existing + val : val;
            }
        }

        return new UsageTotalDto
        {
            Success = success,
            Failure = failure,
            Priced = priced,
            Unpriced = unpriced,
            AmountNano = amountNano,
            KnownAmountNano = knownAmountNano,
            PartiallyPriced = partiallyPriced,
            Usage = usage,
        };
    }
}
