// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Client.Core.Billing;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Controls;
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

/// <summary>A choice of the time range picker.</summary>
public sealed record UsageRangeOption(UsageRange Range, string Label);

/// <summary>
/// One group of the share table: raw counts for the CSV export, display texts for the page, and the
/// color slot it has in the proportion bar (<see cref="ProportionSegment.OtherSlot"/> past the top five).
/// </summary>
public sealed record UsageAggregateRowViewModel(
    string GroupKey,
    long Success,
    long Failure,
    long TotalTokens,
    long AmountNano,
    long Priced,
    long PartiallyPriced,
    long Unpriced,
    string TotalTokensText,
    string AmountText,
    string CoverageText,
    int Slot)
{
    public long Requests => Success + Failure;

    public string RequestsText => GatewayFormatters.FormatNumber(Requests);

    public string TotalTokensTitle => GatewayFormatters.FormatNumber(TotalTokens);
}

public sealed record RequestHistoryRowViewModel(
    StatsViewModel Owner,
    string Id,
    string TimeText,
    string EndpointText,
    string Model,
    string Account,
    string StatusText,
    SemanticTone StatusTone,
    string StatusIcon,
    string DurationText,
    string CostText,
    int AttemptCount)
{
    public string AccountText => string.IsNullOrEmpty(Account) ? "—" : Account;

    /// <summary>The second line of a row on narrow pages, where the time, account, duration and cost columns hide.</summary>
    public string CompactDetails => $"{TimeText} · {AccountText} · {DurationText} · {CostText}";
}

/// <summary>How a request status shows: a tone, an icon and a label.</summary>
public readonly record struct RequestStatusDisplay(SemanticTone Tone, string Icon, string Text)
{
    public static RequestStatusDisplay For(string? status, string? error) => new(
        status switch
        {
            "succeeded" => SemanticTone.Success,
            "failed" => SemanticTone.Critical,
            "cancelled" or "interrupted" => SemanticTone.Caution,
            _ => SemanticTone.Neutral,
        },
        status switch
        {
            "succeeded" => "checkmark_circle",
            "failed" => "error_circle",
            "cancelled" or "interrupted" => "warning",
            _ => "clock",
        },
        GatewayFormatters.RequestStatusLabel(status, error));
}

/// <summary>The usage trend of one refresh: local slots, how they group, and the texts around the chart.</summary>
internal sealed record UsageTrendState(IReadOnlyList<UsageSlot> Slots, TrendUnit Unit, TimeZoneInfo TimeZone, string Note, string Message)
{
    public static readonly UsageTrendState Empty = new([], TrendUnit.Hour, TimeZoneInfo.Utc, string.Empty, string.Empty);
}

/// <summary>
/// Module 6: usage over a time range (presets or custom dates), totals, the trend by local hour or
/// day, the token share of the top groups, cursor-paginated request history with a details dialog,
/// pricing and quota refresh, and a UTF-8 BOM CSV export of the share table with raw numbers.
/// </summary>
public sealed partial class StatsViewModel : ModuleViewModelBase, IRefreshable
{
    /// <summary>Order of the range picker.</summary>
    private static readonly UsageRange[] RangeOrder =
    [
        UsageRange.Today,
        UsageRange.Yesterday,
        UsageRange.Week,
        UsageRange.Month,
        UsageRange.All,
        UsageRange.Custom,
    ];

    /// <summary>Order of the trend metric switch.</summary>
    private static readonly TrendMetric[] MetricOrder = [TrendMetric.Requests, TrendMetric.Tokens, TrendMetric.Cost];

    private readonly List<UsageGroupDto> _rawGroups = [];
    private UsageTrendState _trend = UsageTrendState.Empty;
    private long? _nextCursor;
    private long? _snapshot;
    private bool _suppressAutoRefresh;

    public StatsViewModel(UiAppContext context)
        : base(context, NavigationModule.Stats)
    {
        RangeOptions = BuildRangeOptions();
        DimensionOptions = BuildDimensionOptions();
        TrendMetricOptions = BuildTrendMetricOptions();
    }

    public override string Title => Tr.UsageTitle;

    protected override void OnLanguageChanged()
    {
        RangeOptions = BuildRangeOptions();
        DimensionOptions = BuildDimensionOptions();
        TrendMetricOptions = BuildTrendMetricOptions();
        OnPropertyChanged(nameof(SelectedRangeIndex));
        OnPropertyChanged(nameof(DimensionIndex));
        OnPropertyChanged(nameof(TrendMetricIndex));
        OnPropertyChanged(nameof(GroupColumnText));
        ValidateCustomRange();
        RebuildTrend();
    }

    public ObservableCollection<UsageAggregateRowViewModel> AggregateRows { get; } = [];
    public ObservableCollection<RequestHistoryRowViewModel> Requests { get; } = [];

    [ObservableProperty]
    private IReadOnlyList<UsageRangeOption> _rangeOptions = [];

    [ObservableProperty]
    private IReadOnlyList<SegmentOption> _dimensionOptions = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedRangeIndex), nameof(IsCustomRange))]
    private UsageRange _selectedRange = UsageRange.Today;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomStartPick))]
    private string _customStartDate = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomEndPick))]
    private string _customEndDate = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomDateError))]
    private string _customDateError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DimensionIndex), nameof(GroupColumnText))]
    private StatsGroupingDimension _selectedDimension = StatsGroupingDimension.Model;

    [ObservableProperty]
    private string _totalRequestsText = "0";

    [ObservableProperty]
    private string _requestsCaption = string.Empty;

    [ObservableProperty]
    private string _totalTokensText = "0";

    [ObservableProperty]
    private string _tokensCaption = string.Empty;

    [ObservableProperty]
    private string _totalAmountText = "$0";

    [ObservableProperty]
    private string _coverageValueText = "—";

    [ObservableProperty]
    private string _pricingCoverageText = "—";

    [ObservableProperty]
    private string _quotaSourceSummary = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProportion))]
    private IReadOnlyList<ProportionSegment> _proportionSegments = [];

    [ObservableProperty]
    private string _proportionSummary = string.Empty;

    [ObservableProperty]
    private bool _hasMoreRequests;

    [ObservableProperty]
    private IReadOnlyList<SegmentOption> _trendMetricOptions = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrendMetricIndex), nameof(TrendValueFormat))]
    private TrendMetric _selectedTrendMetric = TrendMetric.Requests;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrend))]
    private IReadOnlyList<TrendPoint> _trendPoints = [];

    /// <summary>"By hour · time zone" or "By day · time zone".</summary>
    [ObservableProperty]
    private string _trendCaption = string.Empty;

    /// <summary>A line under the chart, such as "All" being cut to 366 days.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrendNote))]
    private string _trendNote = string.Empty;

    /// <summary>Shown instead of the chart: no usage, a range too long, or a gateway without trends.</summary>
    [ObservableProperty]
    private string _trendMessage = string.Empty;

    /// <summary>The chart read out: metric, slots, total and peak.</summary>
    [ObservableProperty]
    private string _trendSummary = string.Empty;

    /// <summary>Whether the chart has anything to draw (a slot with requests, tokens or cost).</summary>
    public bool HasTrend => TrendPoints.Count > 0;

    public bool HasTrendNote => TrendNote.Length > 0;

    public TrendValueFormat TrendValueFormat => SelectedTrendMetric == TrendMetric.Cost ? TrendValueFormat.NanoDollars : TrendValueFormat.Count;

    /// <summary>Position of <see cref="SelectedTrendMetric"/> in <see cref="TrendMetricOptions"/>.</summary>
    public int TrendMetricIndex
    {
        get => Array.IndexOf(MetricOrder, SelectedTrendMetric);
        set
        {
            if (value >= 0 && value < MetricOrder.Length)
            {
                SelectedTrendMetric = MetricOrder[value];
            }
        }
    }

    /// <summary>Position of <see cref="SelectedRange"/> in <see cref="RangeOptions"/>; -1 (a combo box resetting) is ignored.</summary>
    public int SelectedRangeIndex
    {
        get => Array.IndexOf(RangeOrder, SelectedRange);
        set
        {
            if (value >= 0 && value < RangeOrder.Length)
            {
                SelectedRange = RangeOrder[value];
            }
        }
    }

    public bool IsCustomRange => SelectedRange == UsageRange.Custom;

    public bool HasCustomDateError => CustomDateError.Length > 0;

    /// <summary>The custom start date for the date picker; it writes <see cref="CustomStartDate"/> as yyyy-MM-dd.</summary>
    public DateTime? CustomStartPick
    {
        get => ParseDate(CustomStartDate);
        set => CustomStartDate = FormatDate(value);
    }

    /// <summary>The custom end date for the date picker; it writes <see cref="CustomEndDate"/> as yyyy-MM-dd.</summary>
    public DateTime? CustomEndPick
    {
        get => ParseDate(CustomEndDate);
        set => CustomEndDate = FormatDate(value);
    }

    /// <summary>Position of <see cref="SelectedDimension"/> in <see cref="DimensionOptions"/>.</summary>
    public int DimensionIndex
    {
        get => (int)SelectedDimension;
        set
        {
            if (value is >= 0 and <= (int)StatsGroupingDimension.AccountAndModel)
            {
                SelectedDimension = (StatsGroupingDimension)value;
            }
        }
    }

    /// <summary>Heading of the share table's name column, after the grouping.</summary>
    public string GroupColumnText => SelectedDimension switch
    {
        StatsGroupingDimension.Account => Tr.DimensionAccount,
        StatsGroupingDimension.AccountAndModel => Tr.DimensionAccountModel,
        _ => Tr.DimensionModel,
    };

    public bool HasProportion => ProportionSegments.Count > 0;

    public bool HasAggregates => AggregateRows.Count > 0;

    public bool HasRequests => Requests.Count > 0;

    partial void OnSelectedDimensionChanged(StatsGroupingDimension value) => RebuildAggregates();

    // A new metric redraws the loaded slots; it does not ask the gateway again.
    partial void OnSelectedTrendMetricChanged(TrendMetric value) => RebuildTrend();

    partial void OnSelectedRangeChanged(UsageRange value)
    {
        if (value == UsageRange.Custom && CustomStartDate.Length == 0 && CustomEndDate.Length == 0)
        {
            // Start the custom range from the last seven days instead of two empty pickers.
            DateTime today = Context.Time.GetLocalNow().Date;
            _suppressAutoRefresh = true;
            try
            {
                CustomStartPick = today.AddDays(-6);
                CustomEndPick = today;
            }
            finally
            {
                _suppressAutoRefresh = false;
            }
        }

        ValidateCustomRange();
        RefreshAfterChange();
    }

    partial void OnCustomStartDateChanged(string value) => OnCustomDateChanged();

    partial void OnCustomEndDateChanged(string value) => OnCustomDateChanged();

    private void OnCustomDateChanged()
    {
        ValidateCustomRange();
        if (IsCustomRange)
        {
            RefreshAfterChange();
        }
    }

    private void RefreshAfterChange()
    {
        if (!_suppressAutoRefresh && GetConnectedSession() is not null)
        {
            _ = RefreshAsync();
        }
    }

    /// <summary>Checks the custom dates; true when the range can be queried (always true for presets).</summary>
    private bool ValidateCustomRange()
    {
        if (!IsCustomRange)
        {
            CustomDateError = string.Empty;
            return true;
        }

        DateTime? start = ParseDate(CustomStartDate);
        DateTime? end = ParseDate(CustomEndDate);
        CustomDateError = start is null || end is null
            ? Tr.PickBothDates
            : end < start ? Tr.EndBeforeStart : string.Empty;
        return CustomDateError.Length == 0;
    }

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null || !ValidateCustomRange())
        {
            return;
        }

        UsageBounds bounds = CurrentBounds();
        Task<UsageSummaryDto> summaryTask = session.GetUsageSummaryAsync(
            new UsageSummaryQuery { FromMs = bounds.FromMs, ToMs = bounds.ToMs });
        Task<RequestPageDto> pageTask = session.GetUsageRequestsAsync(
            new UsageRequestsQuery { FromMs = bounds.FromMs, ToMs = bounds.ToMs, Limit = 50 });
        Task<QuotaStatusDto?> quotasTask = TryGetQuotasStatusAsync(session);

        UsageSummaryDto summary;
        try
        {
            summary = await summaryTask.ConfigureAwait(false);
        }
        catch
        {
            _ = pageTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }

        Task<UsageTrendState> trendTask = LoadTrendAsync(session, bounds, summary.DetailSince);
        await Task.WhenAll(pageTask, quotasTask, trendTask).ConfigureAwait(false);

        RequestPageDto page = await pageTask.ConfigureAwait(false);
        QuotaStatusDto? quotas = await quotasTask.ConfigureAwait(false);
        UsageTrendState trend = await trendTask.ConfigureAwait(false);

        Context.Dispatcher.Post(() =>
        {
            _rawGroups.Clear();
            _rawGroups.AddRange(summary.Records ?? []);

            UsageTotalDto totals = summary.Totals ?? new UsageTotalDto();
            TokenUsageTotals tokens = GatewayFormatters.ComputeUsageTotals(totals.Usage);
            TotalRequestsText = GatewayFormatters.FormatNumber(totals.Success + totals.Failure);
            RequestsCaption = Tr.SucceededAndFailed(totals.Success, totals.Failure);
            TotalTokensText = GatewayFormatters.FormatCompact(tokens.Total);
            TokensCaption = Tr.TokensInOut(GatewayFormatters.FormatCompact(tokens.Prompt), GatewayFormatters.FormatCompact(tokens.Output));
            TotalAmountText = GatewayFormatters.FormatDollars(totals.AmountNano);
            long counted = totals.Priced + totals.Unpriced;
            CoverageValueText = counted > 0 ? FormatShare((double)totals.Priced / counted) : "—";
            PricingCoverageText = GatewayFormatters.PricingCoverage(totals);
            QuotaSourceSummary = Tr.QuotaTableCaption(GatewayFormatters.QuotaSourceText(quotas));

            RebuildAggregates();
            _trend = trend;
            RebuildTrend();

            Requests.Clear();
            AppendRequestPage(page);
        });
    });

    private static async Task<QuotaStatusDto?> TryGetQuotasStatusAsync(AcpSessionClient session)
    {
        try
        {
            return await session.GetQuotasStatusAsync().ConfigureAwait(false);
        }
        catch
        {
            // Keep usage view functional if quota status call is unavailable.
            return null;
        }
    }

    /// <summary>
    /// Asks for the time series of the range ("all" covers retained detail, at most 366 days) with
    /// the widest bucket that fits the local time zone, then folds it into local hours or days. An
    /// older gateway without the method, or a failed call, leaves a message in place of the chart and
    /// the rest of the page as it is.
    /// </summary>
    private async Task<UsageTrendState> LoadTrendAsync(AcpSessionClient session, UsageBounds bounds, long detailSince)
    {
        TimeZoneInfo zone = Context.Time.LocalTimeZone;
        DateTimeOffset now = Context.Time.GetUtcNow();
        UsageTrendWindow window = UsageSeries.Window(bounds, detailSince, now, zone);
        TrendUnit unit = UsageSeries.UnitFor(window.FromMs, window.ToMs);
        if (window.ToMs - window.FromMs > UsageSeries.MaxSpanMs)
        {
            return UsageTrendState.Empty with { Unit = unit, TimeZone = zone, Message = Tr.TrendTooLong };
        }

        int bucket = UsageSeries.ChooseBucketSeconds(window.FromMs, window.ToMs, zone);
        UsageTimeseriesDto series;
        try
        {
            series = await session.GetUsageTimeseriesAsync(new UsageTimeseriesQuery
            {
                FromMs = window.FromMs,
                ToMs = window.ToMs,
                BucketSeconds = bucket,
            }).ConfigureAwait(false);
        }
        catch (AcpRpcException ex)
        {
            string message = ex.Code == "acp_method_not_found" ? Tr.TrendUnavailable : FormatException(ex);
            return UsageTrendState.Empty with { Unit = unit, TimeZone = zone, Message = message };
        }

        IReadOnlyList<UsageSlot> slots = UsageSeries.Merge(series.Buckets ?? [], window.FromMs, window.ToMs, bucket, unit, zone, now.ToUnixTimeMilliseconds());
        string note = window.Clipped ? Tr.TrendClipped : bounds.FromMs is long start && detailSince > start ? Tr.TrendBeforeDetail : string.Empty;
        return new UsageTrendState(slots, unit, zone, note, string.Empty);
    }

    /// <summary>Redraws the trend for the selected metric and language from the loaded slots.</summary>
    private void RebuildTrend()
    {
        UsageTrendState trend = _trend;
        bool any = trend.Slots.Any(static s => s.Total.Success + s.Total.Failure > 0 || UsageSeries.Value(s.Total, TrendMetric.Tokens) > 0 || s.Total.KnownAmountNano > 0);
        TrendCaption = Tr.TrendCaption(trend.Unit == TrendUnit.Hour, UsageSeries.ZoneName(trend.TimeZone));
        TrendNote = any ? trend.Note : string.Empty;
        TrendMessage = trend.Message.Length > 0 ? trend.Message : Tr.NoUsageInRange;
        if (!any)
        {
            TrendPoints = [];
            TrendSummary = string.Empty;
            return;
        }

        TrendMetric metric = SelectedTrendMetric;
        var points = new TrendPoint[trend.Slots.Count];
        long total = 0;
        long peakValue = -1;
        int peak = 0;
        for (int i = 0; i < points.Length; i++)
        {
            UsageSlot slot = trend.Slots[i];
            long value = UsageSeries.Value(slot.Total, metric);
            total = checked(total + value);
            if (value > peakValue)
            {
                peak = i;
                peakValue = value;
            }

            string period = UsageSeries.PeriodText(slot, trend.Unit, trend.TimeZone);
            points[i] = new TrendPoint(
                UsageSeries.AxisLabel(slot.StartMs, trend.Unit, trend.TimeZone),
                string.Join('\n', TrendValueText(value, metric), period, TrendDetailText(slot.Total, metric)),
                value);
        }

        TrendPoints = points;
        TrendSummary = Tr.TrendSummary(
            MetricLabel(metric),
            points.Length,
            TrendValueText(total, metric),
            TrendValueText(peakValue, metric),
            UsageSeries.PeriodText(trend.Slots[peak], trend.Unit, trend.TimeZone));
    }

    private static string TrendValueText(long value, TrendMetric metric) => metric switch
    {
        TrendMetric.Tokens => Tr.TokensValue(GatewayFormatters.FormatNumber(value)),
        TrendMetric.Cost => GatewayFormatters.FormatDollars(value),
        _ => Tr.TrendRequestsValue(value),
    };

    private static string TrendDetailText(UsageTotalDto total, TrendMetric metric)
    {
        if (metric == TrendMetric.Tokens)
        {
            TokenUsageTotals tokens = GatewayFormatters.ComputeUsageTotals(total.Usage);
            return Tr.TokensInOut(GatewayFormatters.FormatNumber(tokens.Prompt), GatewayFormatters.FormatNumber(tokens.Output));
        }

        return metric == TrendMetric.Cost ? GatewayFormatters.PricingCoverage(total) : Tr.SucceededAndFailed(total.Success, total.Failure);
    }

    private static string MetricLabel(TrendMetric metric) => metric switch
    {
        TrendMetric.Tokens => Tr.TrendTokens,
        TrendMetric.Cost => Tr.TrendCost,
        _ => Tr.TrendRequests,
    };

    [RelayCommand]
    public Task LoadMoreRequestsAsync() => RunSafelyAsync(async () =>
    {
        if (!_nextCursor.HasValue || !ValidateCustomRange())
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        UsageBounds bounds = CurrentBounds();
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

    /// <summary>Loads a request's runs, settings and billing, then shows them in the details dialog.</summary>
    [RelayCommand]
    public async Task InspectRequestAsync(RequestHistoryRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        RequestDetailDto? detail = null;
        await RunSafelyAsync(async () =>
        {
            AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
            detail = await session.GetUsageRequestDetailAsync(row.Id).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if (detail is null)
        {
            return;
        }

        DialogResult result = await Context.Dialogs.ShowAsync(new DialogRequest(Tr.RequestDetailsTitle, string.Empty)
        {
            Content = new RequestDetailsViewModel(Context, detail),
            PrimaryText = Tr.CopyRequestId,
            SecondaryText = Tr.ViewLogs,
            CloseText = Tr.Close,
            IsWide = true,
        }).ConfigureAwait(false);

        if (result.Button == DialogButton.Secondary && !string.IsNullOrEmpty(detail.Id))
        {
            RequestLogTrace(requestId: detail.Id);
        }
    }

    /// <summary>Jumps to the logs page focused on the given request's <c>request_id</c>.</summary>
    [RelayCommand]
    public void ViewRequestLogs(RequestHistoryRowViewModel? row)
    {
        if (row is not null && !string.IsNullOrEmpty(row.Id))
        {
            RequestLogTrace(requestId: row.Id);
        }
    }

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
        Context.Dispatcher.Post(() => QuotaSourceSummary = Tr.QuotaTableCaption(GatewayFormatters.QuotaSourceText(status)));
    }, Tr.QuotasRefreshed);

    [RelayCommand]
    public Task ResetStatsAsync() => RunSafelyAsync(async () =>
    {
        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(Tr.ResetStatsTitle, Tr.ResetStatsMessage)
        {
            PrimaryText = Tr.ClearAll,
            IsDanger = true,
        }).ConfigureAwait(false);
        if (answer.Button != DialogButton.Primary)
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        await session.ResetStatsAsync().ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }, Tr.StatsCleared);

    /// <summary>
    /// Exports the share table as UTF-8 with BOM CSV via <see cref="IFileTransferService"/>.
    /// </summary>
    [RelayCommand]
    public Task ExportCsvAsync() => RunSafelyAsync(async () =>
    {
        byte[] csvBytes = BuildUtf8BomCsvBytes(AggregateRows);
        DateTimeOffset now = Context.Time.GetLocalNow();
        bool saved = await Context.Files.SaveBytesAsync(
                Tr.ExportUsageCsv,
                $"ais2api-usage-{GatewayFormatters.UsageRangeKey(SelectedRange)}-{now:yyyyMMdd}.csv",
                "csv",
                csvBytes)
            .ConfigureAwait(false);

        if (saved)
        {
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.CsvExported, Tr.CsvExportedDetail(AggregateRows.Count));
        }
    });

    /// <summary>
    /// The share table as CSV for spreadsheets: raw integers for counts and tokens, US dollars with
    /// nine decimals (exact nano-dollars), CRLF line ends (RFC 4180) and a UTF-8 BOM.
    /// </summary>
    public static byte[] BuildUtf8BomCsvBytes(IEnumerable<UsageAggregateRowViewModel> rows)
    {
        const string Crlf = "\r\n";
        var sb = new StringBuilder();
        sb.Append("Group,Requests,Success,Failure,TotalTokens,AmountUSD,Priced,PartiallyPriced,Unpriced").Append(Crlf);
        foreach (UsageAggregateRowViewModel r in rows)
        {
            sb.Append(EscapeCsv(r.GroupKey)).Append(',')
              .Append(r.Requests.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.Success.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.Failure.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.TotalTokens.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(FormatNanoUsd(r.AmountNano)).Append(',')
              .Append(r.Priced.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.PartiallyPriced.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.Unpriced.ToString(CultureInfo.InvariantCulture)).Append(Crlf);
        }

        byte[] bom = Encoding.UTF8.GetPreamble();
        byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
        byte[] output = new byte[bom.Length + body.Length];
        bom.CopyTo(output, 0);
        body.CopyTo(output, bom.Length);
        return output;
    }

    /// <summary>Nano-dollars as a plain decimal with nine places, e.g. 1250000000 → 1.250000000.</summary>
    public static string FormatNanoUsd(long nano)
    {
        string sign = nano < 0 ? "-" : string.Empty;
        ulong magnitude = nano < 0 ? (ulong)(-(nano + 1)) + 1 : (ulong)nano;
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{magnitude / 1_000_000_000UL}.{magnitude % 1_000_000_000UL:D9}");
    }

    /// <summary>A share as a percentage: whole numbers from 10%, one decimal below, "&lt;0.1%" for tiny shares.</summary>
    public static string FormatShare(double share)
    {
        if (share <= 0)
        {
            return "0%";
        }

        if (share < 0.001)
        {
            return "<0.1%";
        }

        return share >= 0.1
            ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(share * 100):0}%")
            : string.Create(CultureInfo.InvariantCulture, $"{share * 100:0.0}%");
    }

    /// <summary>A duration in milliseconds: "640 ms", "21.4 s", then minutes and seconds.</summary>
    public static string FormatMilliseconds(long? ms)
    {
        if (ms is not long value || value < 0)
        {
            return "—";
        }

        if (value < 1000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{value} ms");
        }

        return value < 60_000
            ? string.Create(CultureInfo.InvariantCulture, $"{value / 1000.0:0.0} s")
            : GatewayFormatters.FormatDuration(value / 1000);
    }

    /// <summary>
    /// The groups of the current dimension, largest token count first, and the proportion bar: the
    /// top five by tokens in the five color slots, the rest merged into "Other".
    /// </summary>
    private void RebuildAggregates()
    {
        IEnumerable<IGrouping<string, UsageGroupDto>> grouped = SelectedDimension switch
        {
            StatsGroupingDimension.Account => _rawGroups.GroupBy(static g => string.IsNullOrEmpty(g.Account) ? "—" : g.Account, StringComparer.Ordinal),
            StatsGroupingDimension.AccountAndModel => _rawGroups.GroupBy(static g => $"{(string.IsNullOrEmpty(g.Account) ? "—" : g.Account)} × {GatewayFormatters.ModelId(g.Model)}", StringComparer.Ordinal),
            _ => _rawGroups.GroupBy(static g => GatewayFormatters.ModelId(g.Model), StringComparer.Ordinal),
        };

        var buckets = grouped
            .Select(static bucket =>
            {
                UsageTotalDto sum = BillingCalculator.AggregateGroups(bucket);
                return (Key: bucket.Key, Sum: sum, Tokens: GatewayFormatters.ComputeUsageTotals(sum.Usage).Total);
            })
            .OrderByDescending(static b => b.Tokens)
            .ThenByDescending(static b => b.Sum.AmountNano)
            .ThenBy(static b => b.Key, StringComparer.Ordinal)
            .ToList();

        long totalTokens = buckets.Sum(static b => Math.Max(0, b.Tokens));
        AggregateRows.Clear();
        var segments = new List<ProportionSegment>();
        long otherTokens = 0;
        for (int i = 0; i < buckets.Count; i++)
        {
            (string key, UsageTotalDto sum, long tokens) = buckets[i];
            bool named = i < ProportionSegment.SlotCount && tokens > 0;
            int slot = named ? i : ProportionSegment.OtherSlot;
            AggregateRows.Add(new UsageAggregateRowViewModel(
                key,
                sum.Success,
                sum.Failure,
                tokens,
                sum.AmountNano,
                sum.Priced,
                sum.PartiallyPriced,
                sum.Unpriced,
                GatewayFormatters.FormatCompact(tokens),
                GatewayFormatters.FormatDollars(sum.AmountNano),
                GatewayFormatters.PricingCoverage(sum),
                slot));

            if (named)
            {
                segments.Add(Segment(key, tokens, totalTokens, slot));
            }
            else
            {
                otherTokens += Math.Max(0, tokens);
            }
        }

        if (otherTokens > 0)
        {
            segments.Add(Segment(Tr.OtherGroup, otherTokens, totalTokens, ProportionSegment.OtherSlot));
        }

        ProportionSegments = totalTokens > 0 ? segments : [];
        ProportionSummary = totalTokens > 0
            ? Tr.ShareSummary(string.Join(Tr.ListSeparator, segments.Select(static s => $"{s.Label} {s.ShareText}")))
            : Tr.NoUsageInRange;
        OnPropertyChanged(nameof(HasAggregates));
    }

    private static ProportionSegment Segment(string label, long tokens, long total, int slot)
    {
        double share = total > 0 ? (double)tokens / total : 0;
        return new ProportionSegment(
            label,
            tokens,
            Tr.TokensValue(GatewayFormatters.FormatCompact(tokens)),
            share,
            FormatShare(share),
            slot);
    }

    private void AppendRequestPage(RequestPageDto page)
    {
        _nextCursor = page.NextCursor;
        _snapshot = page.Snapshot;
        HasMoreRequests = _nextCursor.HasValue;

        foreach (RequestRecordDto r in page.Records ?? [])
        {
            RequestStatusDisplay status = RequestStatusDisplay.For(r.Status, r.Error);
            Requests.Add(new RequestHistoryRowViewModel(
                this,
                r.Id,
                GatewayFormatters.FormatTimestamp(r.CreatedAt / 1000L),
                GatewayFormatters.EndpointLabel(r.Endpoint),
                GatewayFormatters.ModelId(r.Model),
                r.Account,
                status.Text,
                status.Tone,
                status.Icon,
                FormatMilliseconds(r.DurationMs),
                GatewayFormatters.EstimateDollars(r.Cost),
                r.AttemptCount));
        }

        OnPropertyChanged(nameof(HasRequests));
    }

    private UsageBounds CurrentBounds() => GatewayFormatters.ComputeUsageBounds(
        SelectedRange,
        DateOnly.FromDateTime(Context.Time.GetLocalNow().DateTime),
        Context.Time.LocalTimeZone,
        CustomStartDate,
        CustomEndDate);

    private static IReadOnlyList<UsageRangeOption> BuildRangeOptions() =>
        [.. RangeOrder.Select(static range => new UsageRangeOption(range, GatewayFormatters.UsageRangeLabel(range)))];

    private static IReadOnlyList<SegmentOption> BuildTrendMetricOptions() =>
        [.. MetricOrder.Select(static metric => new SegmentOption(MetricLabel(metric), string.Empty))];

    private static IReadOnlyList<SegmentOption> BuildDimensionOptions() =>
    [
        new(Tr.DimensionModel, string.Empty),
        new(Tr.DimensionAccount, string.Empty),
        new(Tr.DimensionAccountModel, string.Empty),
    ];

    private static DateTime? ParseDate(string text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date)
            ? date
            : null;

    private static string FormatDate(DateTime? date) =>
        date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return value;
    }
}
