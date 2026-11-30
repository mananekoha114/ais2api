// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Text;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Billing;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public enum StatsGroupingDimension
{
    Model,
    Account,
    AccountAndModel,
}

public sealed record UsageAggregateRowViewModel(
    string GroupKey,
    long Success,
    long Failure,
    string TotalTokensText,
    string AmountText,
    string CoverageText);

public sealed record RequestHistoryRowViewModel(
    string Id,
    string TimeText,
    string EndpointText,
    string Model,
    string Account,
    string StatusText,
    string DurationText,
    string CostText,
    int AttemptCount);

public sealed record AttemptDetailRowViewModel(
    string Label,
    string Account,
    string FinishText,
    string ErrorText,
    string TokensText,
    string CostText);

/// <summary>
/// Module 6: Multi-dimensional usage statistics, nano-USD billing, cursor-paginated request history,
/// multi-attempt detail inspection, pricing/quota refresh, and UTF-8 BOM CSV export.
/// </summary>
public sealed partial class StatsViewModel : ModuleViewModelBase
{
    private readonly List<UsageGroupDto> _rawGroups = [];
    private long? _nextCursor;
    private long? _snapshot;

    public StatsViewModel(UiAppContext context)
        : base(context, NavigationModule.Stats)
    {
    }

    public override string Title => Tr.UsageTitle;

    public ObservableCollection<UsageAggregateRowViewModel> AggregateRows { get; } = [];
    public ObservableCollection<RequestHistoryRowViewModel> Requests { get; } = [];
    public ObservableCollection<AttemptDetailRowViewModel> SelectedRequestAttempts { get; } = [];
    public ObservableCollection<SettingDisplayItem> SelectedRequestSettings { get; } = [];

    [ObservableProperty]
    private UsageRange _selectedRange = UsageRange.Today;

    [ObservableProperty]
    private string _customStartDate = string.Empty;

    [ObservableProperty]
    private string _customEndDate = string.Empty;

    [ObservableProperty]
    private StatsGroupingDimension _selectedDimension = StatsGroupingDimension.Model;

    [ObservableProperty]
    private string _totalRequestsText = "0";

    [ObservableProperty]
    private string _totalTokensText = "0";

    [ObservableProperty]
    private string _totalAmountText = "$0";

    [ObservableProperty]
    private string _pricingCoverageText = "—";

    [ObservableProperty]
    private string _quotaSourceSummary = "—";

    [ObservableProperty]
    private string _selectedRequestHeader = Tr.SelectRequestHint;

    [ObservableProperty]
    private string _selectedRequestAttemptsSummary = string.Empty;

    [ObservableProperty]
    private bool _hasMoreRequests;

    partial void OnSelectedDimensionChanged(StatsGroupingDimension value) => RebuildAggregates();

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        UsageBounds bounds = GatewayFormatters.ComputeUsageBounds(
            SelectedRange,
            start: CustomStartDate,
            end: CustomEndDate);

        UsageSummaryDto summary = await session.GetUsageSummaryAsync(
                new UsageSummaryQuery { FromMs = bounds.FromMs, ToMs = bounds.ToMs })
            .ConfigureAwait(false);

        RequestPageDto page = await session.GetUsageRequestsAsync(
                new UsageRequestsQuery { FromMs = bounds.FromMs, ToMs = bounds.ToMs, Limit = 50 })
            .ConfigureAwait(false);

        QuotaStatusDto? quotas = null;
        try
        {
            quotas = await session.GetQuotasStatusAsync().ConfigureAwait(false);
        }
        catch
        {
            // Keep usage view functional if quota status call is unavailable.
        }

        Context.Dispatcher.Post(() =>
        {
            _rawGroups.Clear();
            _rawGroups.AddRange(summary.Records);

            TokenUsageTotals totals = GatewayFormatters.ComputeUsageTotals(summary.Totals.Usage);
            TotalRequestsText = Tr.SucceededAndFailed(summary.Totals.Success, summary.Totals.Failure);
            TotalTokensText = GatewayFormatters.FormatCompact(totals.Total);
            TotalAmountText = GatewayFormatters.FormatDollars(summary.Totals.AmountNano);
            PricingCoverageText = GatewayFormatters.PricingCoverage(summary.Totals);
            QuotaSourceSummary = GatewayFormatters.QuotaSourceText(quotas);

            RebuildAggregates();

            Requests.Clear();
            AppendRequestPage(page);
        });
    });

    [RelayCommand]
    public Task LoadMoreRequestsAsync() => RunSafelyAsync(async () =>
    {
        if (!_nextCursor.HasValue)
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        UsageBounds bounds = GatewayFormatters.ComputeUsageBounds(
            SelectedRange,
            start: CustomStartDate,
            end: CustomEndDate);

        RequestPageDto page = await session.GetUsageRequestsAsync(new UsageRequestsQuery
        {
            FromMs = bounds.FromMs,
            ToMs = bounds.ToMs,
            Cursor = _nextCursor,
            Snapshot = _snapshot,
            Limit = 50,
        }).ConfigureAwait(false);

        Context.Dispatcher.Post(() => AppendRequestPage(page));
    });

    [RelayCommand]
    public Task InspectRequestAsync(RequestHistoryRowViewModel? row) => RunSafelyAsync(async () =>
    {
        if (row is null)
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        RequestDetailDto detail = await session.GetUsageRequestDetailAsync(row.Id).ConfigureAwait(false);

        Context.Dispatcher.Post(() =>
        {
            SelectedRequestHeader =
                $"{detail.Id} · {GatewayFormatters.EndpointLabel(detail.Endpoint)} · {GatewayFormatters.ModelId(detail.Model)} · {GatewayFormatters.RequestStatusLabel(detail)} · {GatewayFormatters.EstimateDollars(detail.Cost)} ({GatewayFormatters.EstimateCoverage(detail.Cost)})";
            SelectedRequestAttemptsSummary = GatewayFormatters.AttemptsSummary(detail.Attempts);

            SelectedRequestAttempts.Clear();
            for (int i = 0; i < detail.Attempts.Count; i++)
            {
                RequestAttemptDto att = detail.Attempts[i];
                TokenUsageTotals usage = GatewayFormatters.ComputeUsageTotals(att.Usage);
                SelectedRequestAttempts.Add(new AttemptDetailRowViewModel(
                    GatewayFormatters.AttemptLabel(att.Kind, i),
                    att.Account,
                    GatewayFormatters.FinishLabel(att.FinishReason),
                    att.Error,
                    GatewayFormatters.FormatNumber(usage.Total),
                    GatewayFormatters.FormatDollars(att.Cost.AmountNano)));
            }

            SelectedRequestSettings.Clear();
            foreach (SettingDisplayItem setting in GatewayFormatters.FormatGenerationSettings(detail.Settings))
            {
                SelectedRequestSettings.Add(setting);
            }
        });
    });

    [RelayCommand]
    public Task RefreshPricingAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        await session.RefreshPricingAsync().ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }, Tr.PricingRefreshed);

    [RelayCommand]
    public Task RefreshQuotasAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        QuotaStatusDto status = await session.RefreshQuotasAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() => QuotaSourceSummary = GatewayFormatters.QuotaSourceText(status));
    }, Tr.QuotasRefreshed);

    [RelayCommand]
    public Task ResetStatsAsync() => RunSafelyAsync(async () =>
    {
        bool ok = await Context.Dialogs.ConfirmAsync(Tr.ResetStatsTitle, Tr.ResetStatsMessage, Tr.ClearAll)
            .ConfigureAwait(false);
        if (!ok)
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        await session.ResetStatsAsync().ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }, Tr.StatsCleared);

    /// <summary>
    /// Exports current aggregate usage rows as UTF-8 with BOM CSV via <see cref="IFileTransferService"/>.
    /// </summary>
    [RelayCommand]
    public Task ExportCsvAsync() => RunSafelyAsync(async () =>
    {
        byte[] csvBytes = BuildUtf8BomCsvBytes(AggregateRows);
        bool saved = await Context.Files.SaveBytesAsync(
                Tr.ExportUsageCsv,
                $"ais2api-usage-{GatewayFormatters.UsageRangeKey(SelectedRange)}-{DateTimeOffset.UtcNow:yyyyMMdd}.csv",
                "csv",
                csvBytes)
            .ConfigureAwait(false);

        if (saved)
        {
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.CsvExported, Tr.CsvExportedDetail(AggregateRows.Count));
        }
    });

    public static byte[] BuildUtf8BomCsvBytes(IEnumerable<UsageAggregateRowViewModel> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Group,Success,Failure,TotalTokens,AmountUSD,PricingCoverage");
        foreach (UsageAggregateRowViewModel r in rows)
        {
            sb.Append(EscapeCsv(r.GroupKey)).Append(',')
              .Append(r.Success).Append(',')
              .Append(r.Failure).Append(',')
              .Append(EscapeCsv(r.TotalTokensText)).Append(',')
              .Append(EscapeCsv(r.AmountText)).Append(',')
              .AppendLine(EscapeCsv(r.CoverageText));
        }

        byte[] bom = Encoding.UTF8.GetPreamble();
        byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
        byte[] output = new byte[bom.Length + body.Length];
        bom.CopyTo(output, 0);
        body.CopyTo(output, bom.Length);
        return output;
    }

    private void RebuildAggregates()
    {
        AggregateRows.Clear();
        IEnumerable<IGrouping<string, UsageGroupDto>> grouped = SelectedDimension switch
        {
            StatsGroupingDimension.Account => _rawGroups.GroupBy(static g => string.IsNullOrEmpty(g.Account) ? "—" : g.Account, StringComparer.Ordinal),
            StatsGroupingDimension.AccountAndModel => _rawGroups.GroupBy(static g => $"{(string.IsNullOrEmpty(g.Account) ? "—" : g.Account)} × {GatewayFormatters.ModelId(g.Model)}", StringComparer.Ordinal),
            _ => _rawGroups.GroupBy(static g => GatewayFormatters.ModelId(g.Model), StringComparer.Ordinal),
        };

        foreach (IGrouping<string, UsageGroupDto> bucket in grouped.OrderByDescending(static b => b.Sum(x => x.AmountNano)))
        {
            UsageTotalDto sum = BillingCalculator.AggregateGroups(bucket);
            TokenUsageTotals tok = GatewayFormatters.ComputeUsageTotals(sum.Usage);
            AggregateRows.Add(new UsageAggregateRowViewModel(
                bucket.Key,
                sum.Success,
                sum.Failure,
                GatewayFormatters.FormatCompact(tok.Total),
                GatewayFormatters.FormatDollars(sum.AmountNano),
                GatewayFormatters.PricingCoverage(sum)));
        }
    }

    private void AppendRequestPage(RequestPageDto page)
    {
        _nextCursor = page.NextCursor;
        _snapshot = page.Snapshot;
        HasMoreRequests = _nextCursor.HasValue;

        foreach (RequestRecordDto r in page.Records)
        {
            Requests.Add(new RequestHistoryRowViewModel(
                r.Id,
                GatewayFormatters.FormatTimestamp(r.CreatedAt / 1000L),
                GatewayFormatters.EndpointLabel(r.Endpoint),
                GatewayFormatters.ModelId(r.Model),
                r.Account,
                GatewayFormatters.RequestStatusLabel(r),
                r.DurationMs.HasValue ? $"{r.DurationMs.Value} ms" : "—",
                GatewayFormatters.EstimateDollars(r.Cost),
                r.AttemptCount));
        }
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return value;
    }
}
