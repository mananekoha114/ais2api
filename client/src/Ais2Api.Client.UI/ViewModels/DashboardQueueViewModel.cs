// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record WaitingRequestItemViewModel(
    string RequestId,
    string EndpointLabel,
    string Model,
    bool Stream,
    string WaitDisplay)
{
    public string StreamLabel => Stream ? Tr.Streaming : Tr.NonStreaming;
}

/// <summary>
/// A Firefox backend choice with its label and explanation (WebUI FingerprintDialog); both are read in
/// the current language.
/// </summary>
public sealed class BackendChoice
{
    private readonly Func<string> _label;
    private readonly Func<string> _hint;

    private BackendChoice(string key, Func<string> label, Func<string> hint)
    {
        Key = key;
        _label = label;
        _hint = hint;
    }

    public static BackendChoice Auto { get; } = new("auto", static () => Tr.BackendAuto, static () => Tr.BackendAutoHint);

    public static BackendChoice Camoufox { get; } = new("camoufox", static () => "Camoufox", static () => Tr.BackendCamoufoxHint);

    public static BackendChoice SpiderMonkey { get; } = new("spidermonkey", static () => Tr.BackendSpiderMonkey, static () => Tr.BackendSpiderMonkeyHint);

    public string Key { get; }

    public string Label => _label();

    public string Hint => _hint();

    public static IReadOnlyList<BackendChoice> All { get; } = [Auto, Camoufox, SpiderMonkey];

    public static BackendChoice Find(string? key) =>
        All.FirstOrDefault(choice => string.Equals(choice.Key, key, StringComparison.Ordinal)) ?? Auto;
}

/// <summary>One row of the dashboard account health list.</summary>
public sealed record AccountHealthItemViewModel(
    string Id,
    string Label,
    string Caption,
    bool IsPreferred,
    string StateText,
    SemanticTone StateTone,
    string StateIcon,
    string TierText,
    bool TierKnown,
    string TierTitle,
    long Success,
    long Failure);

/// <summary>
/// Dashboard (WebUI DashboardView): service and account KPIs, the live request with its tok/s trend
/// and the waiting queue (<c>request.live</c>, <c>queue.*</c>), account routing, quick actions,
/// account health and, for a local gateway, the first-run setup.
/// </summary>
public sealed partial class DashboardQueueViewModel : ModuleViewModelBase, IRefreshable
{
    /// <summary>Samples kept for the tok/s sparkline, about ten seconds of live events.</summary>
    public const int SparklineCapacity = 40;

    /// <summary>Generation time below which tok/s is noise (one push interval); the speed shows "—" until then.</summary>
    private const long MinRateWindowMs = 250;

    private readonly Dictionary<string, AccountDto> _accountsById = new(StringComparer.Ordinal);
    private StatusDto? _status;
    private int? _keyCount;
    private int? _accountCount;
    private int _availableCount;
    private long _lastSampleTokens;
    private long _lastSampleElapsedMs;

    public DashboardQueueViewModel(UiAppContext context)
        : base(context, NavigationModule.DashboardQueue)
    {
        SetupProgressLines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasSetupProgress));
        TokensPerSecondSamples.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTokensPerSecondTrend));
    }

    public override string Title => Tr.DashboardTitle;

    public bool HasLocalGatewayHost => Context.LocalGatewayHost is { IsSupported: true };

    // ---- Service ----

    [ObservableProperty]
    private string _serviceStateText = Tr.NotConnected;

    [ObservableProperty]
    private string _serviceCaption = string.Empty;

    [ObservableProperty]
    private string _serviceBadgeText = string.Empty;

    [ObservableProperty]
    private SemanticTone _serviceBadgeTone = SemanticTone.Neutral;

    [ObservableProperty]
    private string _serviceBadgeIcon = string.Empty;

    [ObservableProperty]
    private string _versionText = "—";

    [ObservableProperty]
    private string _uptimeText = "—";

    [ObservableProperty]
    private string _queueValueText = "—";

    [ObservableProperty]
    private string _queuedCountText = "0";

    [ObservableProperty]
    private string _connectionsCountText = "0";

    [ObservableProperty]
    private bool _isNotReady;

    [ObservableProperty]
    private string _readinessText = string.Empty;

    [ObservableProperty]
    private bool _isLoggingBacklogged;

    [ObservableProperty]
    private string _loggingBacklogText = string.Empty;

    [ObservableProperty]
    private string _footerText = string.Empty;

    // ---- Accounts and usage ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoAccounts))]
    private bool _hasLoaded;

    [ObservableProperty]
    private string _accountsValueText = "—";

    [ObservableProperty]
    private string _accountsCaption = string.Empty;

    [ObservableProperty]
    private string _requestsValueText = "—";

    [ObservableProperty]
    private string _requestsCaption = string.Empty;

    [ObservableProperty]
    private string _tokensValueText = "—";

    [ObservableProperty]
    private bool _hasPreferredAccount;

    [ObservableProperty]
    private string _preferredAccountText = Tr.NotSet;

    [ObservableProperty]
    private string _nextAccountText = Tr.NoAvailableAccount;

    [ObservableProperty]
    private bool _isGenerating;

    [ObservableProperty]
    private string _generatingAccountText = Tr.NoGenerationInProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoAccounts))]
    private bool _hasAccounts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartProbe))]
    private bool _canProbeAccounts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartRotate))]
    private bool _canRotateAccounts;

    [ObservableProperty]
    private string _modelCountCaption = string.Empty;

    /// <summary>Quick action in progress: probe, rotate, models or reload; null when idle.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProbing), nameof(IsRotating), nameof(IsRefreshingModels), nameof(IsReloading))]
    [NotifyPropertyChangedFor(nameof(CanStartAction), nameof(CanStartProbe), nameof(CanStartRotate))]
    private string? _runningAction;

    public bool IsProbing => RunningAction == "probe";
    public bool IsRotating => RunningAction == "rotate";
    public bool IsRefreshingModels => RunningAction == "models";
    public bool IsReloading => RunningAction == "reload";
    public bool CanStartAction => RunningAction is null;
    public bool CanStartProbe => CanProbeAccounts && RunningAction is null;
    public bool CanStartRotate => CanRotateAccounts && RunningAction is null;

    /// <summary>The account list loaded and is empty.</summary>
    public bool ShowNoAccounts => HasLoaded && !HasAccounts;

    public ObservableCollection<AccountHealthItemViewModel> AccountHealth { get; } = [];

    // ---- Live request and queue ----

    [ObservableProperty]
    private bool _hasActiveRequest;

    [ObservableProperty]
    private string _activeRequestId = string.Empty;

    [ObservableProperty]
    private string _activeAccountText = "—";

    [ObservableProperty]
    private string _activeModelText = string.Empty;

    [ObservableProperty]
    private string _activeDetailText = string.Empty;

    [ObservableProperty]
    private string _activeElapsedText = "—";

    [ObservableProperty]
    private string _activeTtftText = "—";

    [ObservableProperty]
    private string _activeTpsText = "—";

    [ObservableProperty]
    private string _activeTokensText = "—";

    [ObservableProperty]
    private bool _hasWaitingRequests;

    /// <summary>Recent tok/s between live events, for the sparkline; cleared when the request changes.</summary>
    public ObservableCollection<double> TokensPerSecondSamples { get; } = [];

    /// <summary>A line needs two points; until then the sparkline would only be an empty gap.</summary>
    public bool HasTokensPerSecondTrend => TokensPerSecondSamples.Count >= 2;

    public ObservableCollection<WaitingRequestItemViewModel> WaitingRequests { get; } = [];

    // ---- Local setup ----

    [ObservableProperty]
    private string _runtimeEnginesSummaryText = "—";

    [ObservableProperty]
    private bool _isRuntimeOutOfTheBox;

    [ObservableProperty]
    private bool _isSetupWizardExpanded;

    public IReadOnlyList<BackendChoice> SetupBackendChoices => BackendChoice.All;

    /// <summary>Backend passed to <c>ais2api setup</c>; "auto" prepares what the configuration needs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSetupBackend))]
    private string _setupBackend = "auto";

    public BackendChoice SelectedSetupBackend
    {
        get => BackendChoice.Find(SetupBackend);
        set => SetupBackend = value?.Key ?? "auto";
    }

    [ObservableProperty]
    private bool _isSetupRunning;

    public ObservableCollection<string> SetupProgressLines { get; } = [];

    public bool HasSetupProgress => SetupProgressLines.Count > 0;

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            Context.Dispatcher.Post(() => ServiceStateText = Tr.NotConnected);
            return;
        }

        Task<StatusDto> status = session.GetStatusAsync();
        Task<QueueSnapshotDto> queue = session.GetQueueSnapshotAsync();
        Task<RotationDto> rotation = session.GetActiveRotationAsync();
        Task<UsageSummaryDto> usage = session.GetUsageSummaryAsync();
        Task<KeyListDto> keys = session.ListKeysAsync();
        Task<ModelCatalogDto> catalog = session.GetModelCatalogAsync();
        Task<DiagnosticsSummaryDto?> diagnostics = TryGetDiagnosticsAsync(session);
        await Task.WhenAll(status, queue, rotation, usage, keys, catalog, diagnostics).ConfigureAwait(false);

        Context.Dispatcher.Post(() =>
        {
            ApplyOverview(rotation.Result, usage.Result, keys.Result, catalog.Result);
            ApplyStatus(status.Result);
            ApplyQueueSnapshot(queue.Result);
            ApplyRuntime(diagnostics.Result);
            HasLoaded = true;
        });
    });

    private static async Task<DiagnosticsSummaryDto?> TryGetDiagnosticsAsync(AcpSessionClient session)
    {
        try
        {
            return await session.GetDiagnosticsSummaryAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The setup card only needs it; older gateways and minimal stubs may not answer.
            return null;
        }
    }

    public void ApplyStatus(StatusDto status)
    {
        _status = status;
        bool ready = status.Ready == true;
        ServiceStateText = ready ? Tr.Ready : (status.Running == false ? Tr.Stopped : Tr.NotReady);
        VersionText = string.IsNullOrEmpty(status.Version) ? "—" : status.Version;
        UptimeText = GatewayFormatters.FormatDuration(status.UptimeSeconds);
        ServiceCaption = status.UptimeSeconds is long ? Tr.RunningFor(UptimeText) : string.Empty;
        ServiceBadgeText = ready ? (status.Active == true ? Tr.GeneratingNow : Tr.Idle) : Tr.CheckPrerequisites;
        ServiceBadgeTone = ready ? SemanticTone.Success : SemanticTone.Caution;
        ServiceBadgeIcon = ready ? "checkmark_circle" : "warning";

        QueuedCountText = GatewayFormatters.FormatNumber(status.Queued ?? 0);
        ConnectionsCountText = GatewayFormatters.FormatNumber(status.Connections ?? 0);
        QueueValueText = $"{QueuedCountText} · {ConnectionsCountText}";

        IsLoggingBacklogged = status.LoggingHealthy == false;
        LoggingBacklogText = Tr.LoggingBacklog(status.PendingLogs ?? 0);

        bool dev = string.Equals(status.BuildMode, "dev", StringComparison.Ordinal);
        FooterText = Tr.DashboardFooter(VersionText, dev, IsLoggingBacklogged);

        string? generating = status.ActiveGenerationAccountId;
        IsGenerating = !string.IsNullOrEmpty(generating);
        GeneratingAccountText = IsGenerating ? LabelOf(generating) : Tr.NoGenerationInProgress;
        UpdateReadiness();
    }

    /// <summary>
    /// Accounts, usage, keys and models: the KPIs, routing, quick actions and health list. Lists may be
    /// null: the generated JSON metadata leaves an absent init-only property null despite its initializer.
    /// </summary>
    public void ApplyOverview(RotationDto rotation, UsageSummaryDto usage, KeyListDto keys, ModelCatalogDto catalog)
    {
        List<AccountDto> accounts = rotation.Accounts ?? [];
        UsageTotalDto totals = usage.Totals ?? new UsageTotalDto();
        _accountsById.Clear();
        foreach (AccountDto account in accounts)
        {
            _accountsById[account.Id] = account;
        }

        var perAccount = new Dictionary<string, (long Success, long Failure)>(StringComparer.Ordinal);
        foreach (UsageGroupDto group in usage.Records ?? [])
        {
            perAccount.TryGetValue(group.Account, out (long Success, long Failure) entry);
            perAccount[group.Account] = (entry.Success + group.Success, entry.Failure + group.Failure);
        }

        int available = 0;
        AccountHealth.Clear();
        foreach (AccountDto account in accounts)
        {
            AccountStateDisplay state = GatewayFormatters.GetAccountState(account);
            TierBadgeDisplay tier = GatewayFormatters.GetTierBadge(account);
            available += state.Available ? 1 : 0;
            perAccount.TryGetValue(account.Id, out (long Success, long Failure) counts);
            AccountHealth.Add(new AccountHealthItemViewModel(
                account.Id,
                GatewayFormatters.AccountLabel(account),
                string.IsNullOrEmpty(account.Email) ? account.Id : account.Email,
                string.Equals(account.Id, rotation.PreferredAccountId, StringComparison.Ordinal),
                state.Text,
                state.Tone,
                state.Icon,
                tier.Text,
                tier.Known,
                tier.Title,
                counts.Success,
                counts.Failure));
        }

        _accountCount = accounts.Count;
        _availableCount = available;
        _keyCount = keys.Keys?.Count;
        HasAccounts = accounts.Count > 0;
        CanProbeAccounts = accounts.Count > 0;
        CanRotateAccounts = available > 0;
        AccountsValueText = $"{available} / {accounts.Count}";
        AccountsCaption = accounts.Count == 0
            ? Tr.NoAccountsImported
            : available == accounts.Count ? Tr.AllAvailable : Tr.UnavailableAccounts(accounts.Count - available);

        long success = totals.Success;
        long failure = totals.Failure;
        long requests = success + failure;
        RequestsValueText = GatewayFormatters.FormatCompact(requests);
        RequestsCaption = requests == 0
            ? Tr.NoRequestsYet
            : Tr.SuccessRateAndFailures(GatewayFormatters.FormatPercent(GatewayFormatters.Percent(success, requests)), GatewayFormatters.FormatNumber(failure));
        TokensValueText = GatewayFormatters.FormatCompact(GatewayFormatters.ComputeUsageTotals(totals.Usage).Total);

        HasPreferredAccount = !string.IsNullOrEmpty(rotation.PreferredAccountId);
        PreferredAccountText = HasPreferredAccount ? LabelOf(rotation.PreferredAccountId) : Tr.NotSet;
        NextAccountText = string.IsNullOrEmpty(rotation.NextAccountId) ? Tr.NoAvailableAccount : LabelOf(rotation.NextAccountId);
        ModelCountCaption = Tr.ModelsCached(catalog.Models?.Count ?? 0);
        if (_status is not null)
        {
            GeneratingAccountText = IsGenerating ? LabelOf(_status.ActiveGenerationAccountId) : Tr.NoGenerationInProgress;
        }

        UpdateReadiness();
    }

    private void UpdateReadiness()
    {
        IsNotReady = _status is { Ready: false };
        ReadinessText = Tr.Sentence(GatewayFormatters.DescribeReadinessIssues(_keyCount, _accountCount, _availableCount, HasLocalGatewayHost));
    }

    private string LabelOf(string? accountId) =>
        accountId is not null && _accountsById.TryGetValue(accountId, out AccountDto? account)
            ? GatewayFormatters.AccountLabel(account)
            : GatewayFormatters.AccountLabel(null, accountId);

    public void ApplyRuntime(DiagnosticsSummaryDto? diagnostics)
    {
        RuntimeDiagnosticsDto? runtime = diagnostics?.Runtime;
        if (runtime is null)
        {
            RuntimeEnginesSummaryText = "—";
            IsRuntimeOutOfTheBox = false;
            IsSetupWizardExpanded = false;
            return;
        }

        bool ready = runtime.BrowserExists;
        IsRuntimeOutOfTheBox = ready;
        IsSetupWizardExpanded = !ready;

        List<string> parts = [];
        if (runtime.Spidermonkey is RuntimeSpidermonkeyDto sm)
        {
            if (sm.Available)
            {
                bool smReady = string.Equals(sm.State, "ready", StringComparison.OrdinalIgnoreCase) || !sm.SetupNeeded;
                parts.Add(smReady ? Tr.SpiderMonkeyReadyPart : Tr.SpiderMonkeyNeedsSetupPart);
            }
            else
            {
                parts.Add(Tr.SpiderMonkeyNotBuiltPart);
            }
        }

        string camoufoxSource = runtime.Camoufox?.Source ?? string.Empty;
        if (runtime.Camoufox is RuntimeCamoufoxDto cam)
        {
            string pinned = !string.IsNullOrWhiteSpace(cam.Pinned) ? $" ({cam.Pinned})" : string.Empty;
            string camPart;
            if (string.Equals(camoufoxSource, "bundle", StringComparison.OrdinalIgnoreCase))
            {
                camPart = Tr.CamoufoxBundledPart + pinned;
            }
            else if (string.Equals(camoufoxSource, "setup", StringComparison.OrdinalIgnoreCase))
            {
                camPart = cam.SetupNeeded ? Tr.CamoufoxNeedsUpdatePart : Tr.CamoufoxInstalledPart + pinned;
            }
            else if (string.Equals(camoufoxSource, "browser_executable", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(camoufoxSource, "custom", StringComparison.OrdinalIgnoreCase))
            {
                camPart = string.Equals(cam.State, "installed", StringComparison.OrdinalIgnoreCase)
                    ? Tr.CamoufoxCustomPathPart + pinned
                    : Tr.CamoufoxCustomPathMissingPart;
            }
            else if (string.Equals(cam.State, "unpinned", StringComparison.OrdinalIgnoreCase))
            {
                camPart = Tr.CamoufoxUnpinnedPart;
            }
            else if (string.IsNullOrWhiteSpace(camoufoxSource))
            {
                camPart = cam.SetupNeeded ? Tr.CamoufoxNeedsInstallPart : Tr.CamoufoxNotInstalledPart;
            }
            else
            {
                camPart = cam.SetupNeeded ? Tr.CamoufoxNeedsInstallPart : $"Camoufox ({camoufoxSource}){pinned}";
            }

            parts.Add(camPart);
        }

        string fpgenSource = runtime.FpgenModel?.Source ?? string.Empty;
        if (runtime.FpgenModel is RuntimeFpgenDto fpgen)
        {
            string fpgenPart;
            if (string.Equals(fpgenSource, "embedded", StringComparison.OrdinalIgnoreCase))
            {
                fpgenPart = Tr.FpgenEmbeddedPart;
            }
            else if (string.Equals(fpgenSource, "setup", StringComparison.OrdinalIgnoreCase))
            {
                fpgenPart = string.Equals(fpgen.State, "installed", StringComparison.OrdinalIgnoreCase)
                    ? Tr.FpgenInstalledPart
                    : Tr.FpgenNotInstalledPart;
            }
            else
            {
                fpgenPart = string.Equals(fpgen.State, "installed", StringComparison.OrdinalIgnoreCase)
                            && !string.IsNullOrWhiteSpace(fpgenSource)
                    ? $"fpgen ({fpgenSource})"
                    : Tr.FpgenNotInstalledPart;
            }

            parts.Add(fpgenPart);
        }

        string prefix;
        if (ready)
        {
            prefix = string.Equals(camoufoxSource, "bundle", StringComparison.OrdinalIgnoreCase)
                     && string.Equals(fpgenSource, "embedded", StringComparison.OrdinalIgnoreCase)
                ? Tr.ReadyOutOfTheBoxPrefix
                : Tr.RuntimeReadyPrefix;
        }
        else
        {
            prefix = Tr.RuntimeSetupNeededPrefix;
        }

        RuntimeEnginesSummaryText = parts.Count > 0
            ? prefix + string.Join(" · ", parts)
            : (ready ? Tr.RuntimeReady : Tr.RuntimeSetupNeeded);
    }

    public void ApplyQueueSnapshot(QueueSnapshotDto snapshot)
    {
        if (snapshot.Active is QueueActiveRequestDto active)
        {
            bool changed = BeginActiveRequest(active.RequestId);
            ActiveAccountText = LabelOf(active.AccountId);
            ActiveModelText = GatewayFormatters.ModelId(active.Model);
            ActiveDetailText = string.Join(" · ", new[]
            {
                GatewayFormatters.EndpointLabel(active.Endpoint),
                active.Stream ? Tr.Streaming : Tr.NonStreaming,
                GatewayFormatters.BackendLabel(active.Backend),
                AttemptText(active.Attempt, active.Round),
            }.Where(static part => !string.IsNullOrEmpty(part) && part != "—"));
            ApplyProgress(active.ElapsedMs, active.FirstTokenMs, active.ProducedTokens);
            long generationMs = active.FirstTokenMs is long ttft ? active.ElapsedMs - ttft : active.ElapsedMs;
            bool measurable = generationMs >= MinRateWindowMs;
            ActiveTpsText = measurable ? FormatTps(active.TokensPerSecond) : "—";
            if (changed || TokensPerSecondSamples.Count == 0)
            {
                if (measurable)
                {
                    AddSample(active.TokensPerSecond);
                }

                _lastSampleTokens = active.ProducedTokens;
                _lastSampleElapsedMs = active.ElapsedMs;
            }
        }
        else
        {
            EndActiveRequest();
        }

        WaitingRequests.Clear();
        foreach (QueueWaitingRequestDto q in snapshot.Queued ?? [])
        {
            WaitingRequests.Add(new WaitingRequestItemViewModel(
                q.RequestId,
                GatewayFormatters.EndpointLabel(q.Endpoint),
                GatewayFormatters.ModelId(q.Model),
                q.Stream,
                Tr.WaitedFor(FormatMilliseconds(q.WaitMs))));
        }

        HasWaitingRequests = WaitingRequests.Count > 0;
    }

    /// <summary>
    /// Handles <c>request.live</c> pushes. Streaming progress updates the live request in place and
    /// adds a tok/s sample; queue changes (queued, attempt, finished, cancelled) reload the snapshot,
    /// since those events carry only the request they are about.
    /// </summary>
    public void HandleRequestLiveEvent(AcpEventPushEnvelope envelope)
    {
        if (envelope.Data is not { ValueKind: JsonValueKind.Object } data)
        {
            return;
        }

        if (data.TryGetProperty("queued", out _) || data.TryGetProperty("active", out _))
        {
            QueueSnapshotDto? snapshot = data.Deserialize(AcpJsonContext.Default.QueueSnapshotDto);
            if (snapshot is not null)
            {
                Context.Dispatcher.Post(() => ApplyQueueSnapshot(snapshot));
            }

            return;
        }

        string phase = ReadString(data, "phase");
        string requestId = ReadString(data, "request_id");
        if (phase is "first_token" or "streaming" && requestId.Length > 0)
        {
            long elapsedMs = ReadLong(data, "elapsed_ms") ?? 0;
            long? firstTokenMs = ReadLong(data, "first_token_ms");
            long tokens = ReadLong(data, "produced_tokens") ?? 0;
            string accountId = ReadString(data, "account_id");
            string model = ReadString(data, "model");
            Context.Dispatcher.Post(() => ApplyLiveProgress(requestId, accountId, model, elapsedMs, firstTokenMs, tokens));
            return;
        }

        if (phase is "continuation" or "continuation_retry")
        {
            return;
        }

        _ = ReloadQueueAsync();
    }

    private void ApplyLiveProgress(string requestId, string accountId, string model, long elapsedMs, long? firstTokenMs, long tokens)
    {
        if (BeginActiveRequest(requestId))
        {
            // A request we have not seen in a snapshot: show what the event carries, then load the rest.
            ActiveAccountText = LabelOf(accountId);
            ActiveModelText = GatewayFormatters.ModelId(model);
            ActiveDetailText = string.Empty;
            _ = ReloadQueueAsync();
        }

        ApplyProgress(elapsedMs, firstTokenMs, tokens);
        long generationMs = firstTokenMs is long ttft ? elapsedMs - ttft : elapsedMs;
        bool measurable = generationMs >= MinRateWindowMs;
        double average = GatewayFormatters.TokensPerSecond(tokens, elapsedMs, firstTokenMs);
        ActiveTpsText = measurable ? FormatTps(average) : "—";

        // The trend uses the speed since the previous event, so stalls show as dips.
        long deltaMs = elapsedMs - _lastSampleElapsedMs;
        if (TokensPerSecondSamples.Count == 0 || deltaMs <= 0)
        {
            if (measurable)
            {
                AddSample(average);
            }
        }
        else
        {
            AddSample(Math.Max(0, tokens - _lastSampleTokens) * 1000.0 / deltaMs);
        }

        _lastSampleTokens = tokens;
        _lastSampleElapsedMs = elapsedMs;
    }

    /// <summary>Marks a request as the live one; true when it differs from the request shown so far.</summary>
    private bool BeginActiveRequest(string requestId)
    {
        bool changed = !HasActiveRequest || !string.Equals(ActiveRequestId, requestId, StringComparison.Ordinal);
        if (changed)
        {
            TokensPerSecondSamples.Clear();
            _lastSampleTokens = 0;
            _lastSampleElapsedMs = 0;
        }

        HasActiveRequest = true;
        ActiveRequestId = requestId;
        return changed;
    }

    private void EndActiveRequest()
    {
        HasActiveRequest = false;
        ActiveRequestId = string.Empty;
        ActiveAccountText = "—";
        ActiveModelText = string.Empty;
        ActiveDetailText = string.Empty;
        ActiveElapsedText = "—";
        ActiveTtftText = "—";
        ActiveTpsText = "—";
        ActiveTokensText = "—";
        TokensPerSecondSamples.Clear();
    }

    private void ApplyProgress(long elapsedMs, long? firstTokenMs, long tokens)
    {
        ActiveElapsedText = FormatMilliseconds(elapsedMs);
        ActiveTtftText = firstTokenMs is long ttft ? FormatMilliseconds(ttft) : Tr.WaitingForFirstToken;
        ActiveTokensText = GatewayFormatters.FormatNumber(tokens);
    }

    private void AddSample(double value)
    {
        TokensPerSecondSamples.Add(double.IsFinite(value) ? Math.Max(0, value) : 0);
        while (TokensPerSecondSamples.Count > SparklineCapacity)
        {
            TokensPerSecondSamples.RemoveAt(0);
        }
    }

    private async Task ReloadQueueAsync()
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        try
        {
            QueueSnapshotDto snapshot = await session.GetQueueSnapshotAsync().ConfigureAwait(false);
            Context.Dispatcher.Post(() => ApplyQueueSnapshot(snapshot));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A missed live update is corrected by the next event or refresh; no notification.
        }
    }

    private static string AttemptText(int attempt, int round) =>
        attempt <= 1 && round <= 1
            ? string.Empty
            : round > 1 ? Tr.AttemptAndRound(attempt, round) : Tr.AttemptNumber(attempt);

    private static string FormatTps(double tps) =>
        tps > 0 ? tps.ToString("0.0", CultureInfo.InvariantCulture) : "—";

    private static string FormatMilliseconds(long ms) =>
        ms < 1000
            ? $"{ms.ToString(CultureInfo.InvariantCulture)} ms"
            : ms < 60_000
                ? Tr.SecondsValue((ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture))
                : GatewayFormatters.FormatDuration(ms / 1000);

    private static string ReadString(JsonElement data, string name) =>
        data.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static long? ReadLong(JsonElement data, string name) =>
        data.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)
            ? number
            : null;

    [RelayCommand]
    public Task CancelActiveRequestAsync() => CancelRequestAsync(ActiveRequestId);

    [RelayCommand]
    public Task CancelRequestAsync(string? requestId) => RunSafelyAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession()
            ?? throw new InvalidOperationException(Tr.CurrentlyNotConnected);

        QueueCancelResponse res = await session.CancelQueueRequestAsync(requestId).ConfigureAwait(false);
        QueueSnapshotDto updated = await session.GetQueueSnapshotAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() => ApplyQueueSnapshot(updated));

        if (!res.Cancelled)
        {
            Context.Notifications.Notify(NotificationSeverity.Warning, Tr.CancelRequest, Tr.RequestState(requestId, res.State));
        }
    }, Tr.CancellationSent);

    [RelayCommand]
    public Task DrainWaitingQueueAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession()
            ?? throw new InvalidOperationException(Tr.CurrentlyNotConnected);

        QueueDrainResponse res = await session.DrainQueueAsync(includeActive: false).ConfigureAwait(false);
        QueueSnapshotDto updated = await session.GetQueueSnapshotAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() => ApplyQueueSnapshot(updated));
        Context.Notifications.Notify(NotificationSeverity.Info, Tr.WaitingQueueCleared, Tr.QueuedRequestsCancelled(res.CancelledQueued));
    });

    [RelayCommand]
    public Task ProbeAllAccountsAsync() => RunActionAsync(
        "probe",
        static session => session.ProbeAccountsAsync(),
        Tr.ProbeAllStarted,
        Tr.ProbeAllStartedDetail);

    [RelayCommand]
    public Task RotateNextAsync() => RunActionAsync(
        "rotate",
        static session => session.RotateNextAsync(),
        Tr.SwitchedToNextAccount);

    [RelayCommand]
    public Task RefreshModelsAsync() => RunActionAsync(
        "models",
        static session => session.DiscoverModelsAsync(),
        Tr.ModelRefreshStarted,
        Tr.ModelRefreshStartedDetail);

    [RelayCommand]
    public Task ReloadConfigAsync() => RunActionAsync(
        "reload",
        static session => session.ReloadConfigAsync(),
        Tr.ConfigReloadedNow);

    private Task RunActionAsync(string name, Func<AcpSessionClient, Task> action, string successTitle, string? successDetail = null) =>
        RunSafelyAsync(async () =>
        {
            AcpSessionClient session = GetConnectedSession()
                ?? throw new InvalidOperationException(Tr.CurrentlyNotConnected);
            Context.Dispatcher.Post(() => RunningAction = name);
            try
            {
                await action(session).ConfigureAwait(false);
            }
            finally
            {
                Context.Dispatcher.Post(() => RunningAction = null);
            }

            await RefreshAsync().ConfigureAwait(false);
        }, successTitle, successDetail);

    [RelayCommand]
    public Task RunLocalSetupAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException(Tr.LocalSetupUnsupported);
        }

        IsSetupRunning = true;
        Context.Dispatcher.Post(() => SetupProgressLines.Clear());
        try
        {
            using (Context.BeginIntentionalLocalLifecycle())
            {
                await host.InitAsync().ConfigureAwait(false);
                string? backendArg = string.IsNullOrWhiteSpace(SetupBackend)
                    || string.Equals(SetupBackend, "auto", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : SetupBackend;
                await host.RunSetupAsync(
                    backendArg,
                    line => Context.Dispatcher.Post(() => SetupProgressLines.Add(GatewayFormatters.StripAnsi(line))))
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            IsSetupRunning = false;
        }
    }, Tr.LocalRuntimeReady);
}
