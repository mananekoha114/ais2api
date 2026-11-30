// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>A label and value line of the request details.</summary>
public sealed record DetailFieldViewModel(string Label, string Value);

/// <summary>One run of a request (the first one, a retry or a continuation) in the details dialog.</summary>
public sealed record AttemptDetailRowViewModel(
    string Label,
    string Account,
    string FinishText,
    string ErrorText,
    string TokensText,
    string CostText)
{
    public bool HasError => ErrorText.Length > 0;

    public string Description => Tr.AttemptDescription(
        string.IsNullOrEmpty(Account) ? "—" : Account,
        string.IsNullOrEmpty(FinishText) ? "—" : FinishText,
        TokensText);
}

/// <summary>
/// The read-only details of one request: status, model and estimated cost, the overview fields, each
/// run with its account, finish reason, tokens and cost (or why it has no price), and the recorded
/// generation settings. The primary button copies the request ID.
/// </summary>
public sealed partial class RequestDetailsViewModel : ObservableObject, IDialogContent
{
    private readonly UiAppContext _context;

    public RequestDetailsViewModel(UiAppContext context, RequestDetailDto detail)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        ArgumentNullException.ThrowIfNull(detail);

        Id = detail.Id;
        Model = GatewayFormatters.ModelId(detail.Model);
        RequestStatusDisplay status = RequestStatusDisplay.For(detail.Status, detail.Error);
        StatusText = status.Text;
        StatusTone = status.Tone;
        StatusIcon = status.Icon;
        AmountText = GatewayFormatters.EstimateDollars(detail.Cost);
        CoverageText = GatewayFormatters.EstimateCoverage(detail.Cost);

        TokenUsageTotals tokens = GatewayFormatters.ComputeUsageTotals(detail.Usage);
        var fields = new List<DetailFieldViewModel>
        {
            new(Tr.RequestIdLabel, detail.Id),
            new(Tr.EndpointLabel, GatewayFormatters.EndpointLabel(detail.Endpoint)),
        };
        string requested = GatewayFormatters.ModelId(detail.RequestedModel);
        if (requested.Length > 0 && !string.Equals(requested, Model, StringComparison.Ordinal))
        {
            fields.Add(new(Tr.RequestedModelLabel, requested));
        }

        fields.Add(new(Tr.AccountLabel, string.IsNullOrEmpty(detail.Account) ? "—" : detail.Account));
        fields.Add(new(Tr.StartedAtLabel, GatewayFormatters.FormatTimestamp(detail.CreatedAt / 1000L)));
        fields.Add(new(Tr.DurationLabel, StatsViewModel.FormatMilliseconds(detail.DurationMs)));
        fields.Add(new(
            Tr.TokensLabel,
            $"{GatewayFormatters.FormatNumber(tokens.Total)} · {Tr.TokensInOut(GatewayFormatters.FormatNumber(tokens.Prompt), GatewayFormatters.FormatNumber(tokens.Output))}"));
        fields.Add(new(Tr.PricingLabel, CoverageText));
        Fields = fields;

        IReadOnlyList<RequestAttemptDto> attempts = detail.Attempts ?? [];
        AttemptsSummary = GatewayFormatters.AttemptsSummary(attempts);
        var rows = new List<AttemptDetailRowViewModel>(attempts.Count);
        for (int i = 0; i < attempts.Count; i++)
        {
            RequestAttemptDto attempt = attempts[i];
            rows.Add(new AttemptDetailRowViewModel(
                GatewayFormatters.AttemptLabel(attempt.Kind, i),
                attempt.Account,
                GatewayFormatters.FinishLabel(attempt.FinishReason),
                attempt.Error,
                GatewayFormatters.FormatNumber(GatewayFormatters.ComputeUsageTotals(attempt.Usage).Total),
                AttemptCost(attempt.Cost)));
        }

        Attempts = rows;
        Settings = GatewayFormatters.FormatGenerationSettings(detail.Settings ?? []);
    }

    public string Id { get; }

    public string Model { get; }

    public string StatusText { get; }

    public SemanticTone StatusTone { get; }

    public string StatusIcon { get; }

    public string AmountText { get; }

    public string CoverageText { get; }

    public IReadOnlyList<DetailFieldViewModel> Fields { get; }

    public string AttemptsSummary { get; }

    public IReadOnlyList<AttemptDetailRowViewModel> Attempts { get; }

    public bool HasAttempts => Attempts.Count > 0;

    public IReadOnlyList<SettingDisplayItem> Settings { get; }

    public bool HasSettings => Settings.Count > 0;

    public bool CanSubmit => Id.Length > 0;

    public string? SubmitText => Tr.CopyRequestId;

    public bool CanClose => true;

    public async Task<bool> SubmitAsync()
    {
        await _context.SystemIntegration.CopyTextAsync(Id).ConfigureAwait(false);
        _context.Notifications.Notify(NotificationSeverity.Success, Tr.RequestIdCopied, Id);
        return true;
    }

    /// <summary>The run's cost, or why it has none (for example "usage incomplete") instead of a bare "not fully priced".</summary>
    public static string AttemptCost(RequestCostDto cost)
    {
        if (cost.AmountNano.HasValue)
        {
            return GatewayFormatters.FormatDollars(cost.AmountNano);
        }

        return string.IsNullOrEmpty(cost.Reason)
            ? GatewayFormatters.FormatDollars(null)
            : GatewayFormatters.CostReasonLabel(cost.Reason);
    }
}
