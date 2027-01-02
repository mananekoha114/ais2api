// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>Today's usage of one model by an account.</summary>
public sealed record DailyQuotaRowViewModel(
    string Model,
    string RequestsCell,
    string TokensCell,
    bool Exhausted,
    bool HasLimits)
{
    public string StatusText => Exhausted ? Tr.UsedUp : HasLimits ? Tr.QuotaAvailable : Tr.NoKnownLimit;

    public string UsageText => Tr.RequestsAndTokens(RequestsCell, TokensCell);
}

/// <summary>One cooldown of an account (WebUI cooldown table row).</summary>
public sealed record CooldownRowViewModel(
    string AccountId,
    string Model,
    string ModelText,
    string Reason,
    int Count,
    bool Indefinite,
    bool Ended,
    string UntilText,
    string UntilTitle)
{
    public string DetailText => Tr.ReasonAndCount(Reason, Count);
}

/// <summary>A segment of the account status filter with its live count.</summary>
public sealed partial class AccountFilterOption : ObservableObject
{
    private readonly Func<string> _label;
    private int? _count;

    /// <param name="label">Reads the label in the current language.</param>
    public AccountFilterOption(string key, Func<string> label)
    {
        Key = key;
        _label = label ?? throw new ArgumentNullException(nameof(label));
        _text = label();
    }

    public string Key { get; }

    public string Label => _label();

    [ObservableProperty]
    private string _text;

    public void SetCount(int count)
    {
        _count = count;
        Text = $"{Label} {count.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Reads the label again after the language changed.</summary>
    public void RefreshLabel()
    {
        OnPropertyChanged(nameof(Label));
        if (_count is int count)
        {
            SetCount(count);
        }
        else
        {
            Text = Label;
        }
    }
}

/// <summary>A segment with an icon, such as an import mode.</summary>
public sealed record SegmentOption(string Label, string Icon);

/// <summary>Another connected gateway that accounts can be synchronized to.</summary>
public sealed record SyncTargetOption(string Id, string Name);

/// <summary>One selectable proxy exit option for an account.</summary>
public sealed record ProxyExitChoice(string Key, string Label, string Hint, bool IsMissing = false);

/// <summary>One account that failed during a batch operation.</summary>
public sealed record AccountBatchFailure(string AccountId, string DisplayName, string Error);

/// <summary>The sub page the accounts page shows over its list.</summary>
public enum AccountsSubPage
{
    None,
    Details,
    Transfer,
}

public sealed partial class AccountRowViewModel : ObservableObject
{
    public AccountRowViewModel(
        AccountsViewModel owner,
        AccountDto dto,
        bool isPreferred,
        bool isActiveGeneration,
        long nowSeconds,
        IReadOnlyDictionary<string, ProxyNodeStatusDto>? proxyNodesById = null)
    {
        Owner = owner;
        Id = dto.Id;
        UpdateFrom(dto, isPreferred, isActiveGeneration, nowSeconds, proxyNodesById);
    }

    /// <summary>The page, for the row menu commands.</summary>
    public AccountsViewModel Owner { get; }

    public string Id { get; }

    [ObservableProperty]
    private AccountDto _dto = null!;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _initial = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmailText))]
    private string _email = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AuthUserText))]
    private string _authUser = string.Empty;

    /// <summary>The email, or the ID when the email is unknown.</summary>
    [ObservableProperty]
    private string _caption = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPrefer))]
    [NotifyPropertyChangedFor(nameof(ToggleDisableText))]
    [NotifyPropertyChangedFor(nameof(ToggleDisableIcon))]
    private bool _disabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPrefer))]
    private bool _isPreferred;

    [ObservableProperty]
    private bool _isActiveGeneration;

    [ObservableProperty]
    private string _stateText = string.Empty;

    [ObservableProperty]
    private SemanticTone _stateTone;

    [ObservableProperty]
    private string _stateIcon = string.Empty;

    [ObservableProperty]
    private bool _isAvailable;

    [ObservableProperty]
    private string _tierText = string.Empty;

    [ObservableProperty]
    private bool _tierKnown;

    [ObservableProperty]
    private string _tierTitle = string.Empty;

    [ObservableProperty]
    private string _backendText = string.Empty;

    [ObservableProperty]
    private string _backendTitle = string.Empty;

    [ObservableProperty]
    private bool _hasProxyInfo;

    [ObservableProperty]
    private string _proxyExitText = string.Empty;

    [ObservableProperty]
    private string _proxyExitTitle = string.Empty;

    [ObservableProperty]
    private SemanticTone _proxyStatusTone = SemanticTone.Neutral;

    [ObservableProperty]
    private string _proxyStatusText = string.Empty;

    [ObservableProperty]
    private string _seedText = "—";

    [ObservableProperty]
    private string _fingerprintTitle = string.Empty;

    [ObservableProperty]
    private double _quotaRatio;

    [ObservableProperty]
    private string _quotaText = string.Empty;

    [ObservableProperty]
    private string _quotaTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExhausted))]
    [NotifyPropertyChangedFor(nameof(ExhaustedText))]
    private int _exhaustedCount;

    public bool HasExhausted => ExhaustedCount > 0;
    public string ExhaustedText => Tr.ModelsUsedUp(ExhaustedCount);

    [ObservableProperty]
    private string _exhaustedTitle = string.Empty;

    [ObservableProperty]
    private bool _canClearCooldowns;

    public bool CanPrefer => !IsPreferred && !Disabled;
    public string ToggleDisableText => Disabled ? Tr.EnableAccount : Tr.DisableAccount;
    public string ToggleDisableIcon => Disabled ? "person_available" : "person_prohibited";
    public string EmailText => Email.Length > 0 ? Email : "—";
    public string AuthUserText => AuthUser.Length > 0 ? AuthUser : "—";

    public ObservableCollection<DailyQuotaRowViewModel> DailyQuotas { get; } = [];
    public bool HasDailyQuotas => DailyQuotas.Count > 0;

    public ObservableCollection<CooldownRowViewModel> Cooldowns { get; } = [];
    public bool HasCooldowns => Cooldowns.Count > 0;

    /// <summary>Checked on the backup and sync page to export or sync only some accounts.</summary>
    [ObservableProperty]
    private bool _isSelectedForSync;

    partial void OnIsSelectedForSyncChanged(bool value) => Owner.NotifySyncSelectionChanged();

    /// <summary>Checked on the accounts list for batch operations.</summary>
    [ObservableProperty]
    private bool _isSelectedForBatch;

    partial void OnIsSelectedForBatchChanged(bool value) => Owner.NotifyBatchSelectionChanged(this);

    internal void UpdateFrom(
        AccountDto dto,
        bool isPreferred,
        bool isActiveGeneration,
        long nowSeconds,
        IReadOnlyDictionary<string, ProxyNodeStatusDto>? proxyNodesById = null)
    {
        Dto = dto;
        DisplayName = GatewayFormatters.AccountLabel(dto, dto.Id);
        Initial = GatewayFormatters.AccountInitial(DisplayName);
        Email = dto.Email ?? string.Empty;
        AuthUser = dto.AuthUser ?? string.Empty;
        Caption = Email.Length > 0 ? Email : Id;
        Disabled = dto.Disabled;
        IsPreferred = isPreferred;
        IsActiveGeneration = isActiveGeneration;

        AccountStateDisplay state = GatewayFormatters.GetAccountState(dto, nowSeconds);
        StateText = state.Text;
        StateTone = state.Tone;
        StateIcon = state.Icon;
        IsAvailable = state.Available;

        TierBadgeDisplay tier = GatewayFormatters.GetTierBadge(dto);
        TierText = tier.Text;
        TierKnown = tier.Known;
        TierTitle = tier.Title;

        AccountBackendSummary backend = GatewayFormatters.GetAccountBackendSummary(dto, nowSeconds);
        BackendText = backend.Text;
        BackendTitle = dto.BackendSwitchedUntil is long until && until > nowSeconds
            ? Tr.UntilTime(backend.Title, GatewayFormatters.FormatTimestamp(until))
            : backend.Title;

        AccountProxyDisplay proxyDisplay = GatewayFormatters.FormatAccountProxy(dto, proxyNodesById);
        HasProxyInfo = proxyDisplay.HasProxyInfo;
        ProxyExitText = proxyDisplay.Label;
        ProxyExitTitle = proxyDisplay.Detail;
        ProxyStatusTone = proxyDisplay.Tone;
        ProxyStatusText = GatewayFormatters.ProxyStatus(dto.ProxyStatus).Text;

        if (dto.Fingerprint is AccountFingerprintSummaryDto fingerprint)
        {
            string seed = fingerprint.Seed.ToString(CultureInfo.InvariantCulture);
            SeedText = $"#{seed}";
            FingerprintTitle = Tr.FingerprintSummary(seed, OrHost(fingerprint.Timezone), OrHost(fingerprint.Locale));
        }
        else
        {
            SeedText = "—";
            FingerprintTitle = string.Empty;
        }

        DailyQuotaSummary quota = GatewayFormatters.GetDailyQuotaSummary(dto);
        QuotaRatio = quota.Ratio;
        QuotaText = quota.Text;
        QuotaTitle = quota.Title.Length > 0 ? quota.Title : Tr.NotUsedThroughServiceToday;
        ExhaustedCount = quota.ExhaustedCount;

        List<string> exhaustedModels = [];
        List<DailyQuotaRowViewModel> nextDailyQuotas = [];
        foreach (DailyUsageDto row in dto.DailyUsage ?? [])
        {
            string model = GatewayFormatters.ModelId(row.Model);
            nextDailyQuotas.Add(new DailyQuotaRowViewModel(
                model,
                GatewayFormatters.QuotaRequestsCell(row.Requests, row.RequestLimit),
                GatewayFormatters.QuotaTokensCell(row.Tokens, row.TokenLimit),
                row.Exhausted,
                row.RequestLimit is > 0 || row.TokenLimit is > 0));
            if (row.Exhausted)
            {
                exhaustedModels.Add(model);
            }
        }

        if (!DailyQuotas.SequenceEqual(nextDailyQuotas))
        {
            DailyQuotas.Clear();
            foreach (DailyQuotaRowViewModel q in nextDailyQuotas)
            {
                DailyQuotas.Add(q);
            }

            OnPropertyChanged(nameof(HasDailyQuotas));
        }

        ExhaustedTitle = Tr.QuotaUsedUpFor(exhaustedModels);

        List<CooldownRowViewModel> nextCooldowns = [];
        foreach (CooldownDto failure in dto.Failures ?? [])
        {
            bool indefinite = GatewayFormatters.IsIndefinite(failure.Until);
            bool ended = !indefinite && failure.Until <= nowSeconds;
            nextCooldowns.Add(new CooldownRowViewModel(
                dto.Id,
                failure.Model,
                failure.Model == "*" ? Tr.GlobalAllModels : failure.Model,
                GatewayFormatters.CooldownReason(failure.Kind),
                failure.Count,
                indefinite,
                ended,
                indefinite ? Tr.ClearManually : ended ? Tr.Ended : GatewayFormatters.FormatRelative(failure.Until, nowSeconds),
                indefinite ? Tr.PermissionFailuresStay : GatewayFormatters.FormatTimestamp(failure.Until)));
        }

        if (!Cooldowns.SequenceEqual(nextCooldowns))
        {
            Cooldowns.Clear();
            foreach (CooldownRowViewModel c in nextCooldowns)
            {
                Cooldowns.Add(c);
            }

            OnPropertyChanged(nameof(HasCooldowns));
        }

        CanClearCooldowns = Cooldowns.Count > 0 || dto.BackendSwitchedUntil > nowSeconds;
    }

    internal void RefreshLocalizedTexts(long nowSeconds, IReadOnlyDictionary<string, ProxyNodeStatusDto>? proxyNodesById = null)
    {
        UpdateFrom(Dto, IsPreferred, IsActiveGeneration, nowSeconds, proxyNodesById);
        OnPropertyChanged(nameof(ExhaustedText));
        OnPropertyChanged(nameof(ToggleDisableText));
    }

    private static string OrHost(string? value) => string.IsNullOrEmpty(value) ? Tr.FollowHost : value;
}

/// <summary>
/// Accounts page: the account list with search and status filter; drill-in sub pages for the details
/// of an account (fingerprint, backend, quotas, cooldowns, maintenance) and for encrypted
/// <c>.ais2vault</c> backup and sync to other connected gateways; Cookie import in direct or verified
/// mode as a dialog (<see cref="AccountImportViewModel"/>).
/// </summary>
public sealed partial class AccountsViewModel : ModuleViewModelBase, IRefreshable
{
    private const int OperationTimeoutMinutes = 10;

    private readonly ObservableCollection<AccountRowViewModel> _allAccounts = [];
    private FingerprintViewDto? _fingerprint;
    private QuotaStatusDto? _quotas;
    private ProxyPoolStatusDto? _proxyPoolStatus;
    private Dictionary<string, ProxyNodeStatusDto> _proxyNodesById = new(StringComparer.Ordinal);
    private string? _proxyPoolGatewayId;
    private bool _proxyPoolLoaded;
    private (string AccountId, string SubmittedKey)? _pendingSavedAccountProxy;
    private bool _selectionGuard;
    private bool _batchSelectionGuard;
    private string? _lastBatchAnchorId;
    private int _fingerprintRequest;
    private long? _serverQuotaResetsAt;

    public AccountsViewModel(UiAppContext context)
        : base(context, NavigationModule.Accounts)
    {
        FilterOptions = [new("all", static () => Tr.FilterAll), new("available", static () => Tr.FilterAvailable), new("unavailable", static () => Tr.FilterUnavailable)];
        Import = new AccountImportViewModel(context, GetConnectedSession, RefreshAsync);
        _proxyPoolGatewayId = context.Workspace.ActiveGatewayId;
        context.Workspace.ActiveGatewayChanged += OnWorkspaceActiveGatewayChanged;
        context.Workspace.GatewayStateChanged += OnWorkspaceGatewayStateChanged;
        _accountProxyChoices = BuildProxyChoices(null);
        UpdateQuotaCountdown();
    }

    public override string Title => Tr.AccountsTitle;

    /// <summary>The rows that pass the search and the filter.</summary>
    public ObservableCollection<AccountRowViewModel> Accounts { get; } = [];

    /// <summary>Every account, for the backup and sync selection.</summary>
    public IReadOnlyList<AccountRowViewModel> AllAccounts => _allAccounts;

    /// <summary>Form of the import dialog.</summary>
    public AccountImportViewModel Import { get; }

    public IReadOnlyList<AccountFilterOption> FilterOptions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private AccountRowViewModel? _selectedAccount;

    public bool HasSelection => SelectedAccount is not null;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    /// <summary>all, available or unavailable; disabled and cooling also work for callers.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedFilterOption))]
    private string _statusFilter = "all";

    public AccountFilterOption? SelectedFilterOption
    {
        get => FilterOptions.FirstOrDefault(option => option.Key == StatusFilter);
        set
        {
            if (value is not null)
            {
                StatusFilter = value.Key;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ShowNoMatch), nameof(IsLoading))]
    private bool _hasLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ShowNoMatch), nameof(CanProbeAll))]
    private bool _hasAnyAccounts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoMatch))]
    private bool _hasVisibleAccounts;

    [ObservableProperty]
    private bool _canRotate;

    public bool IsLoading => !HasLoaded;
    public bool ShowEmpty => HasLoaded && !HasAnyAccounts;
    public bool ShowNoMatch => HasLoaded && HasAnyAccounts && !HasVisibleAccounts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanProbeAll))]
    private bool _isProbingAll;

    public bool CanProbeAll => HasAnyAccounts && !IsProbingAll;

    // ---- Daily quotas ----

    [ObservableProperty]
    private string _quotaResetSummary = string.Empty;

    [ObservableProperty]
    private string _quotaSourceText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuotaProblem))]
    private string _quotaProblemText = string.Empty;

    public bool HasQuotaProblem => QuotaProblemText.Length > 0;

    [ObservableProperty]
    private bool _isRefreshingQuotas;

    // ---- Sub pages ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListVisible), nameof(IsDetailsOpen), nameof(IsTransferOpen), nameof(SubPageTitle))]
    private AccountsSubPage _subPage;

    public bool IsListVisible => SubPage == AccountsSubPage.None;
    public bool IsDetailsOpen => SubPage == AccountsSubPage.Details;
    public bool IsTransferOpen => SubPage == AccountsSubPage.Transfer;

    /// <summary>Last segment of the breadcrumb: the account name, or the backup page.</summary>
    public string SubPageTitle => SubPage switch
    {
        AccountsSubPage.Details => SelectedAccount?.DisplayName ?? string.Empty,
        AccountsSubPage.Transfer => Tr.EncryptedBackup,
        _ => string.Empty,
    };

    public override bool CanGoBack => SubPage != AccountsSubPage.None;

    public override void GoBack() => ShowSubPage(AccountsSubPage.None);

    partial void OnSubPageChanged(AccountsSubPage value) => NotifyCanGoBackChanged();

    // ---- Fingerprint and backend of the selected account ----

    [ObservableProperty]
    private bool _isFingerprintLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFingerprintError))]
    private string _fingerprintError = string.Empty;

    public bool HasFingerprintError => FingerprintError.Length > 0;

    [ObservableProperty]
    private bool _hasFingerprint;

    [ObservableProperty]
    private string _fingerprintSeedText = "—";

    [ObservableProperty]
    private string _fingerprintIdentityText = "—";

    [ObservableProperty]
    private string _fingerprintEffectiveText = "—";

    [ObservableProperty]
    private string _timezoneWatermark = Tr.FollowHost;

    [ObservableProperty]
    private string _localeWatermark = Tr.FollowHost;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackendSwitchNotice))]
    private string _backendSwitchNotice = string.Empty;

    [ObservableProperty]
    private string _backendSwitchTitle = string.Empty;

    public bool HasBackendSwitchNotice => BackendSwitchNotice.Length > 0;

    /// <summary>SpiderMonkey is offered only by builds that include it, or when an account already uses it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedBackendChoice))]
    private IReadOnlyList<BackendChoice> _backendChoices = BackendChoice.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedBackendChoice), nameof(IsFingerprintDirty), nameof(CanSaveFingerprint))]
    private string _fingerprintBackend = "auto";

    public BackendChoice SelectedBackendChoice
    {
        get => BackendChoice.Find(FingerprintBackend);
        set => FingerprintBackend = value?.Key ?? "auto";
    }

    /// <summary>IANA zone name; empty follows the gateway host.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFingerprintDirty), nameof(CanSaveFingerprint), nameof(FingerprintValidationText), nameof(HasFingerprintValidationError))]
    private string _fingerprintTimezone = string.Empty;

    /// <summary>BCP 47 tag; empty follows the gateway host.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFingerprintDirty), nameof(CanSaveFingerprint), nameof(FingerprintValidationText), nameof(HasFingerprintValidationError))]
    private string _fingerprintLocale = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveFingerprint))]
    private bool _isSavingFingerprint;

    public string FingerprintValidationText
    {
        get
        {
            string timezone = FingerprintTimezone.Trim();
            if (timezone.Length > 0 && (!TimezonePattern().IsMatch(timezone) || timezone.Contains("//", StringComparison.Ordinal)))
            {
                return Tr.EnterIanaTimeZone;
            }

            string locale = FingerprintLocale.Trim();
            return locale.Length > 0 && !LocalePattern().IsMatch(locale)
                ? Tr.EnterLanguageTag
                : string.Empty;
        }
    }

    public bool HasFingerprintValidationError => FingerprintValidationText.Length > 0;

    private bool RegionDirty => _fingerprint is not null &&
        (FingerprintTimezone.Trim() != (_fingerprint.Timezone ?? string.Empty) ||
         FingerprintLocale.Trim() != (_fingerprint.Locale ?? string.Empty));

    private bool BackendDirty => _fingerprint is not null &&
        FingerprintBackend != (string.IsNullOrEmpty(_fingerprint.Backend) ? "auto" : _fingerprint.Backend);

    public bool IsFingerprintDirty => RegionDirty || BackendDirty;

    public bool CanSaveFingerprint => IsFingerprintDirty && !HasFingerprintValidationError && !IsSavingFingerprint;

    // ---- Proxy routing of the selected account ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedAccountProxyChoice), nameof(CanSaveAccountProxy), nameof(AccountProxyDescription))]
    private IReadOnlyList<ProxyExitChoice> _accountProxyChoices = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedAccountProxyChoice), nameof(IsAccountProxyDirty), nameof(CanSaveAccountProxy), nameof(AccountProxyDescription))]
    private string _selectedAccountProxyId = string.Empty;

    public ProxyExitChoice? SelectedAccountProxyChoice
    {
        get => AccountProxyChoices.FirstOrDefault(c => string.Equals(c.Key, SelectedAccountProxyId, StringComparison.Ordinal))
            ?? AccountProxyChoices.FirstOrDefault();
        set
        {
            if (value is not null)
            {
                SelectedAccountProxyId = value.Key;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveAccountProxy))]
    private bool _isSavingAccountProxy;

    public bool IsAccountProxyDirty =>
        SelectedAccount is { } selected &&
        !string.Equals(SelectedAccountProxyId, CurrentPinnedProxyKey(selected.Dto), StringComparison.Ordinal);

    public bool CanSaveAccountProxy =>
        IsAccountProxyDirty &&
        !IsSavingAccountProxy &&
        SelectedAccountProxyChoice is { IsMissing: false };

    public string AccountProxyDescription
    {
        get
        {
            ProxyExitChoice? choice = SelectedAccountProxyChoice;
            if (choice is not null &&
                string.IsNullOrEmpty(choice.Key) &&
                SelectedAccount?.Dto is { ProxyPinned: false } dto &&
                !string.IsNullOrEmpty(dto.EffectiveProxyId))
            {
                return Tr.AccountProxyAutoCurrent(
                    GatewayFormatters.ProxyTargetLabel(dto.EffectiveProxyId, _proxyNodesById),
                    GatewayFormatters.ProxyStatus(dto.ProxyStatus).Text);
            }

            return choice?.Hint ?? Tr.ProxyChoiceAutoHint;
        }
    }

    // ---- Backup and sync ----

    public ObservableCollection<string> SyncTargetGatewayIds { get; } = [];

    public ObservableCollection<SyncTargetOption> SyncTargets { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBatchSyncToGateway), nameof(BatchSyncTooltip))]
    private bool _hasSyncTargets;

    [ObservableProperty]
    private string _vaultPassphrase = string.Empty;

    [ObservableProperty]
    private bool _vaultIncludeModels = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSyncTarget))]
    private string? _selectedSyncTargetGatewayId;

    public SyncTargetOption? SelectedSyncTarget
    {
        get => SyncTargets.FirstOrDefault(target => target.Id == SelectedSyncTargetGatewayId);
        set => SelectedSyncTargetGatewayId = value?.Id;
    }

    public string SyncSelectionText
    {
        get
        {
            int selected = _allAccounts.Count(static row => row.IsSelectedForSync);
            return selected == 0
                ? Tr.SyncAllAccounts(_allAccounts.Count)
                : Tr.SyncSelectedAccounts(selected);
        }
    }

    internal void NotifySyncSelectionChanged() => OnPropertyChanged(nameof(SyncSelectionText));

    // ---- Batch multi-select, progress and failure summary ----

    public int SelectedBatchCount => _allAccounts.Count(static row => row.IsSelectedForBatch);

    public bool HasBatchSelection => SelectedBatchCount > 0;

    public bool ShowBatchBar => HasBatchSelection || IsBatchRunning;

    public string BatchSelectedText => Tr.BatchSelectedCount(SelectedBatchCount);

    public bool CanRunBatchActions => HasBatchSelection && !IsBatchRunning;

    public bool CanBatchSyncToGateway => CanRunBatchActions && HasSyncTargets;

    public string? BatchSyncTooltip => HasSyncTargets ? null : Tr.NoOtherGateways;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBatchBar), nameof(CanRunBatchActions), nameof(CanBatchSyncToGateway))]
    private bool _isBatchRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BatchProgressRatio))]
    private int _batchProgressCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BatchProgressRatio))]
    private int _batchProgressTotal;

    public double BatchProgressRatio => BatchProgressTotal > 0
        ? Math.Clamp((double)BatchProgressCount / BatchProgressTotal, 0, 1)
        : 0;

    [ObservableProperty]
    private string _batchProgressText = string.Empty;

    public ObservableCollection<AccountBatchFailure> LastBatchFailures { get; } = [];

    [ObservableProperty]
    private bool _hasBatchFailureSummary;

    [ObservableProperty]
    private NotificationSeverity _batchFailureSeverity = NotificationSeverity.Warning;

    [ObservableProperty]
    private string _batchFailureTitle = string.Empty;

    [ObservableProperty]
    private string _batchFailureDetail = string.Empty;

    internal void NotifyBatchSelectionChanged(AccountRowViewModel row)
    {
        if (_batchSelectionGuard)
        {
            return;
        }

        _lastBatchAnchorId = row.Id;
        NotifyBatchSelectionStateChanged();
    }

    private void NotifyBatchSelectionStateChanged()
    {
        OnPropertyChanged(nameof(SelectedBatchCount));
        OnPropertyChanged(nameof(HasBatchSelection));
        OnPropertyChanged(nameof(ShowBatchBar));
        OnPropertyChanged(nameof(BatchSelectedText));
        OnPropertyChanged(nameof(CanRunBatchActions));
        OnPropertyChanged(nameof(CanBatchSyncToGateway));
    }

    /// <summary>
    /// Handles a modified pointer click on a visible account card: Shift extends the selection
    /// across the currently visible list from the last anchor; Ctrl/Cmd toggles the clicked row.
    /// </summary>
    public void HandleRowSelectionClick(AccountRowViewModel row, bool shift, bool toggle)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!shift && !toggle)
        {
            return;
        }

        if (shift && !string.IsNullOrEmpty(_lastBatchAnchorId))
        {
            int anchorIndex = -1;
            int targetIndex = -1;
            for (int i = 0; i < Accounts.Count; i++)
            {
                if (string.Equals(Accounts[i].Id, _lastBatchAnchorId, StringComparison.Ordinal))
                {
                    anchorIndex = i;
                }

                if (ReferenceEquals(Accounts[i], row) || string.Equals(Accounts[i].Id, row.Id, StringComparison.Ordinal))
                {
                    targetIndex = i;
                }
            }

            if (anchorIndex >= 0 && targetIndex >= 0)
            {
                int start = Math.Min(anchorIndex, targetIndex);
                int end = Math.Max(anchorIndex, targetIndex);
                _batchSelectionGuard = true;
                try
                {
                    for (int i = start; i <= end; i++)
                    {
                        Accounts[i].IsSelectedForBatch = true;
                    }
                }
                finally
                {
                    _batchSelectionGuard = false;
                }

                NotifyBatchSelectionStateChanged();
                return;
            }
        }

        _batchSelectionGuard = true;
        try
        {
            row.IsSelectedForBatch = !row.IsSelectedForBatch;
            _lastBatchAnchorId = row.Id;
        }
        finally
        {
            _batchSelectionGuard = false;
        }

        NotifyBatchSelectionStateChanged();
    }

    [RelayCommand]
    public void SelectAllVisible()
    {
        _batchSelectionGuard = true;
        try
        {
            foreach (AccountRowViewModel row in Accounts)
            {
                row.IsSelectedForBatch = true;
            }
        }
        finally
        {
            _batchSelectionGuard = false;
        }

        NotifyBatchSelectionStateChanged();
    }

    [RelayCommand]
    public void ClearBatchSelection()
    {
        _batchSelectionGuard = true;
        try
        {
            foreach (AccountRowViewModel row in _allAccounts)
            {
                row.IsSelectedForBatch = false;
            }

            _lastBatchAnchorId = null;
        }
        finally
        {
            _batchSelectionGuard = false;
        }

        NotifyBatchSelectionStateChanged();
    }

    [RelayCommand]
    public void DismissBatchFailureSummary()
    {
        LastBatchFailures.Clear();
        HasBatchFailureSummary = false;
        BatchFailureTitle = string.Empty;
        BatchFailureDetail = string.Empty;
    }

    private void SetBatchSelection(IReadOnlySet<string> selectedIds)
    {
        _batchSelectionGuard = true;
        try
        {
            foreach (AccountRowViewModel row in _allAccounts)
            {
                row.IsSelectedForBatch = selectedIds.Contains(row.Id);
            }

            if (selectedIds.Count == 0)
            {
                _lastBatchAnchorId = null;
            }
            else if (_lastBatchAnchorId is not null && !selectedIds.Contains(_lastBatchAnchorId))
            {
                _lastBatchAnchorId = _allAccounts.FirstOrDefault(static row => row.IsSelectedForBatch)?.Id;
            }
        }
        finally
        {
            _batchSelectionGuard = false;
        }

        NotifyBatchSelectionStateChanged();
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnStatusFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedAccountChanged(AccountRowViewModel? oldValue, AccountRowViewModel? newValue)
    {
        OnPropertyChanged(nameof(SubPageTitle));
        if (_selectionGuard)
        {
            return;
        }

        if (newValue is null)
        {
            if (SubPage == AccountsSubPage.Details)
            {
                SubPage = AccountsSubPage.None;
            }

            return;
        }

        SubPage = AccountsSubPage.Details;
        if (oldValue?.Id != newValue.Id)
        {
            SyncSelectedAccountProxy(newValue, resetSelection: true);
            _ = LoadFingerprintAsync(newValue.Id);
        }
    }

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    protected override void OnLanguageChanged()
    {
        foreach (AccountFilterOption option in FilterOptions)
        {
            option.RefreshLabel();
        }

        long now = NowSeconds();
        foreach (AccountRowViewModel row in _allAccounts)
        {
            row.RefreshLocalizedTexts(now, _proxyNodesById);
        }

        UpdateQuotaCountdown(_serverQuotaResetsAt);
        UpdateFingerprintTexts();
        SyncSelectedAccountProxy(SelectedAccount, resetSelection: false);
        OnPropertyChanged(nameof(SyncSelectionText));
        OnPropertyChanged(nameof(BatchSelectedText));
        OnPropertyChanged(nameof(BatchSyncTooltip));
    }

    public void UpdateQuotaCountdown(long? serverResetsAt = null)
    {
        _serverQuotaResetsAt = serverResetsAt;
        if (serverResetsAt is > 0)
        {
            QuotaResetSummary = GatewayFormatters.QuotaResetText(serverResetsAt, NowSeconds());
            return;
        }

        DateTimeOffset now = Context.Time.GetUtcNow();
        PacificQuotaResetInfo info = PacificQuotaClock.ComputeResetInfo(now);
        QuotaResetSummary = Tr.QuotaResetsAtPacificMidnight(PacificQuotaClock.FormatCountdown(now), info.QuotaDayLength.TotalHours);
    }

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        await LoadAsync(session).ConfigureAwait(false);
        if (SubPage == AccountsSubPage.Details)
        {
            await ReloadSelectedFingerprintAsync().ConfigureAwait(false);
        }
    });

    private void OnWorkspaceActiveGatewayChanged(string? gatewayId) =>
        Context.Dispatcher.Post(() =>
        {
            if (!string.Equals(_proxyPoolGatewayId, gatewayId, StringComparison.Ordinal))
            {
                ResetProxyPoolState(gatewayId);
                SyncSelectedAccountProxy(SelectedAccount, resetSelection: true);
            }
        });

    private void OnWorkspaceGatewayStateChanged(GatewayWorkspaceEntry entry)
    {
        if (entry.ConnectionState == AcpConnectionState.Disconnected &&
            string.Equals(entry.Profile.Id, _proxyPoolGatewayId, StringComparison.Ordinal))
        {
            Context.Dispatcher.Post(() =>
            {
                ResetProxyPoolState(_proxyPoolGatewayId);
                SyncSelectedAccountProxy(SelectedAccount, resetSelection: false);
            });
        }
    }

    private void ResetProxyPoolState(string? gatewayId)
    {
        _proxyPoolGatewayId = gatewayId;
        _proxyPoolLoaded = false;
        _proxyPoolStatus = null;
        _proxyNodesById = new Dictionary<string, ProxyNodeStatusDto>(StringComparer.Ordinal);
    }

    private async Task LoadAsync(AcpSessionClient session, IReadOnlySet<string>? batchSelectionOverride = null)
    {
        string? requestGatewayId = Context.Workspace.ActiveGatewayId;
        Task<AccountsListResponse> list = session.ListAccountsAsync();
        Task quotas = LoadQuotasAsync(session, refresh: false);
        Task<(bool Success, ProxyPoolStatusDto? Status)> proxyPool = LoadProxyPoolStatusAsync(session);
        await Task.WhenAll(list, quotas, proxyPool).ConfigureAwait(false);
        AccountsListResponse result = list.Result;
        (bool proxySuccess, ProxyPoolStatusDto? poolStatus) = proxyPool.Result;
        Context.Dispatcher.Post(() =>
        {
            if (!string.Equals(_proxyPoolGatewayId, requestGatewayId, StringComparison.Ordinal))
            {
                ResetProxyPoolState(requestGatewayId);
                SyncSelectedAccountProxy(SelectedAccount, resetSelection: true);
            }

            if (proxySuccess)
            {
                _proxyPoolLoaded = true;
                ApplyProxyPoolStatus(poolStatus);
            }

            ApplyAccounts(result, batchSelectionOverride);
        });
    }

    private static async Task<(bool Success, ProxyPoolStatusDto? Status)> LoadProxyPoolStatusAsync(AcpSessionClient session)
    {
        try
        {
            ProxyPoolStatusDto status = await session.GetProxyPoolStatusAsync().ConfigureAwait(false);
            return (true, status);
        }
        catch (Exception)
        {
            return (false, null);
        }
    }

    private void ApplyProxyPoolStatus(ProxyPoolStatusDto? status)
    {
        _proxyPoolStatus = status;
        var next = new Dictionary<string, ProxyNodeStatusDto>(StringComparer.Ordinal);
        foreach (ProxyNodeStatusDto node in status?.Proxies ?? [])
        {
            if (!string.IsNullOrEmpty(node.Id))
            {
                next[node.Id] = node;
            }
        }

        _proxyNodesById = next;
    }

    private static string CurrentPinnedProxyKey(AccountDto dto) =>
        dto.ProxyPinned && !string.IsNullOrEmpty(dto.ProxyId) ? dto.ProxyId : string.Empty;

    private IReadOnlyList<ProxyExitChoice> BuildProxyChoices(AccountDto? account, string? selectedKey = null)
    {
        var list = new List<ProxyExitChoice>
        {
            new(string.Empty, Tr.ProxyChoiceAuto, Tr.ProxyChoiceAutoHint),
            new("global", Tr.ProxyChoiceGlobal, Tr.ProxyChoiceGlobalHint),
            new("direct", Tr.ProxyChoiceDirect, Tr.ProxyChoiceDirectHint),
        };

        var knownKeys = new HashSet<string>(StringComparer.Ordinal) { string.Empty, "global", "direct" };
        foreach (ProxyNodeStatusDto node in _proxyPoolStatus?.Proxies ?? [])
        {
            if (string.IsNullOrEmpty(node.Id) || !knownKeys.Add(node.Id))
            {
                continue;
            }

            string baseLabel = string.IsNullOrWhiteSpace(node.Name) ? node.Id : $"{node.Name} ({node.Id})";
            string label = node.Enabled ? baseLabel : baseLabel + Tr.ProxyNodeDisabledSuffix;
            string statusText = GatewayFormatters.ProxyStatus(node.Status).Text;
            string hint = string.IsNullOrWhiteSpace(node.UrlRedacted)
                ? statusText
                : $"{statusText} · {node.UrlRedacted}";
            list.Add(new ProxyExitChoice(node.Id, label, hint));
        }

        void AddFallbackChoice(string key)
        {
            if (string.IsNullOrEmpty(key) || !knownKeys.Add(key))
            {
                return;
            }

            if (_proxyPoolLoaded)
            {
                list.Add(new ProxyExitChoice(key, Tr.ProxyChoiceMissing(key), Tr.ProxyChoiceMissingHint, IsMissing: true));
            }
            else
            {
                list.Add(new ProxyExitChoice(key, Tr.ProxyChoiceUnknown(key), Tr.ProxyChoiceUnknownHint, IsMissing: false));
            }
        }

        if (account is not null)
        {
            AddFallbackChoice(CurrentPinnedProxyKey(account));
        }

        if (!string.IsNullOrEmpty(selectedKey))
        {
            AddFallbackChoice(selectedKey);
        }

        return list;
    }

    private void SyncSelectedAccountProxy(AccountRowViewModel? account, bool resetSelection)
    {
        string targetSelection = resetSelection
            ? (account is null ? string.Empty : CurrentPinnedProxyKey(account.Dto))
            : SelectedAccountProxyId;
        AccountProxyChoices = BuildProxyChoices(account?.Dto, targetSelection);
        if (resetSelection)
        {
            SelectedAccountProxyId = targetSelection;
        }

        OnPropertyChanged(nameof(SelectedAccountProxyChoice));
        OnPropertyChanged(nameof(IsAccountProxyDirty));
        OnPropertyChanged(nameof(CanSaveAccountProxy));
        OnPropertyChanged(nameof(AccountProxyDescription));
    }

    private async Task LoadQuotasAsync(AcpSessionClient session, bool refresh)
    {
        try
        {
            QuotaStatusDto status = refresh
                ? await session.RefreshQuotasAsync().ConfigureAwait(false)
                : await session.GetQuotasStatusAsync().ConfigureAwait(false);
            Context.Dispatcher.Post(() => ApplyQuotas(status, null));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The table keeps the saved quota data; the expander reports the failure.
            string formatted = FormatException(ex);
            Context.Dispatcher.Post(() => ApplyQuotas(_quotas, formatted));
        }
    }

    private void ApplyQuotas(QuotaStatusDto? status, string? error)
    {
        _quotas = status;
        QuotaProblemText = GatewayFormatters.QuotaProblem(status, error);
        QuotaSourceText = GatewayFormatters.QuotaSourceText(status);
        IsRefreshingQuotas = status?.Refreshing == true;
    }

    private void ApplyAccounts(AccountsListResponse list, IReadOnlySet<string>? batchSelectionOverride = null)
    {
        bool wasProxyDirty = IsAccountProxyDirty;
        long now = NowSeconds();
        var existingById = new Dictionary<string, AccountRowViewModel>(_allAccounts.Count, StringComparer.Ordinal);
        foreach (AccountRowViewModel existing in _allAccounts)
        {
            existingById[existing.Id] = existing;
        }

        HashSet<string> checkedIds = _allAccounts.Where(static row => row.IsSelectedForSync).Select(static row => row.Id).ToHashSet(StringComparer.Ordinal);
        IReadOnlySet<string> batchSelectedIds = batchSelectionOverride
            ?? _allAccounts.Where(static row => row.IsSelectedForBatch).Select(static row => row.Id).ToHashSet(StringComparer.Ordinal);
        _batchSelectionGuard = true;
        try
        {
            List<AccountRowViewModel> ordered = [];
            int available = 0;
            // An absent list arrives as null (generated JSON metadata ignores initializers of init-only properties).
            foreach (AccountDto account in list.Accounts ?? [])
            {
                bool isPreferred = string.Equals(account.Id, list.PreferredAccountId, StringComparison.Ordinal);
                bool isActiveGeneration = string.Equals(account.Id, list.ActiveGenerationAccountId, StringComparison.Ordinal);
                if (existingById.TryGetValue(account.Id, out AccountRowViewModel? row))
                {
                    row.UpdateFrom(account, isPreferred, isActiveGeneration, now, _proxyNodesById);
                }
                else
                {
                    row = new AccountRowViewModel(this, account, isPreferred, isActiveGeneration, now, _proxyNodesById);
                }

                row.IsSelectedForSync = checkedIds.Contains(account.Id);
                row.IsSelectedForBatch = batchSelectedIds.Contains(account.Id);
                available += row.IsAvailable ? 1 : 0;
                ordered.Add(row);
            }

            SyncCollectionInPlace(_allAccounts, ordered);

            if (_lastBatchAnchorId is not null && !_allAccounts.Any(row => string.Equals(row.Id, _lastBatchAnchorId, StringComparison.Ordinal)))
            {
                _lastBatchAnchorId = null;
            }
            else if (batchSelectionOverride is not null)
            {
                _lastBatchAnchorId = batchSelectedIds.Count == 0
                    ? null
                    : _allAccounts.FirstOrDefault(static row => row.IsSelectedForBatch)?.Id;
            }

            FilterOptions[0].SetCount(_allAccounts.Count);
            FilterOptions[1].SetCount(available);
            FilterOptions[2].SetCount(_allAccounts.Count - available);
            HasAnyAccounts = _allAccounts.Count > 0;
            CanRotate = available > 0;
            UpdateQuotaCountdown(list.QuotaResetsAt);
            RefreshSyncTargets();
            ApplyFilter();
        }
        finally
        {
            _batchSelectionGuard = false;
        }

        NotifySyncSelectionChanged();
        NotifyBatchSelectionStateChanged();
        (string AccountId, string SubmittedKey)? pendingSaved = _pendingSavedAccountProxy;
        _pendingSavedAccountProxy = null;
        bool matchesPendingSave = pendingSaved is { } saved &&
                                  SelectedAccount is { } currentSelected &&
                                  string.Equals(currentSelected.Id, saved.AccountId, StringComparison.Ordinal) &&
                                  string.Equals(SelectedAccountProxyId, saved.SubmittedKey, StringComparison.Ordinal);
        bool shouldResetProxy = matchesPendingSave || !wasProxyDirty;
        SyncSelectedAccountProxy(SelectedAccount, resetSelection: shouldResetProxy);
        HasLoaded = true;
    }

    public void RefreshSyncTargets()
    {
        string? activeId = Context.Workspace.ActiveGatewayId;
        SyncTargetGatewayIds.Clear();
        SyncTargets.Clear();
        foreach (GatewayWorkspaceEntry entry in Context.Workspace.GetGateways())
        {
            if (!string.Equals(entry.Profile.Id, activeId, StringComparison.Ordinal) &&
                entry.ConnectionState == AcpConnectionState.Connected)
            {
                SyncTargetGatewayIds.Add(entry.Profile.Id);
                SyncTargets.Add(new SyncTargetOption(entry.Profile.Id, Tr.GatewayName(entry.Profile.Name)));
            }
        }

        HasSyncTargets = SyncTargets.Count > 0;
        if (SelectedSyncTargetGatewayId is null || !SyncTargetGatewayIds.Contains(SelectedSyncTargetGatewayId))
        {
            SelectedSyncTargetGatewayId = SyncTargetGatewayIds.FirstOrDefault();
        }

        OnPropertyChanged(nameof(SelectedSyncTarget));
    }

    /// <summary>
    /// Rebuilds the visible rows. The details page follows its account to the new row, even when the
    /// filter now hides it, and closes only when the account is gone.
    /// </summary>
    private void ApplyFilter()
    {
        string query = SearchQuery.Trim();
        string? selectedId = SelectedAccount?.Id;
        AccountRowViewModel? reselected = selectedId is null ? null : _allAccounts.FirstOrDefault(row => row.Id == selectedId);

        _selectionGuard = true;
        try
        {
            var desired = new List<AccountRowViewModel>(_allAccounts.Count);
            foreach (AccountRowViewModel row in _allAccounts)
            {
                if (MatchesFilter(row) && MatchesQuery(row, query))
                {
                    desired.Add(row);
                }
            }

            SyncCollectionInPlace(Accounts, desired);
            SelectedAccount = reselected;
        }
        finally
        {
            _selectionGuard = false;
        }

        HasVisibleAccounts = Accounts.Count > 0;
        if (selectedId is not null && reselected is null && SubPage == AccountsSubPage.Details)
        {
            // The account was deleted.
            SubPage = AccountsSubPage.None;
        }
    }

    private static void SyncCollectionInPlace(
        ObservableCollection<AccountRowViewModel> target,
        List<AccountRowViewModel> desired)
    {
        var desiredSet = new HashSet<AccountRowViewModel>(desired, ReferenceEqualityComparer.Instance);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (int i = 0; i < desired.Count; i++)
        {
            AccountRowViewModel row = desired[i];
            if (i < target.Count && ReferenceEquals(target[i], row))
            {
                continue;
            }

            int existingIndex = target.IndexOf(row);
            if (existingIndex >= 0)
            {
                target.Move(existingIndex, i);
            }
            else
            {
                target.Insert(i, row);
            }
        }
    }

    private bool MatchesFilter(AccountRowViewModel row) => StatusFilter switch
    {
        "available" => row.IsAvailable,
        "unavailable" => !row.IsAvailable,
        "disabled" => row.Disabled,
        "cooling" => !row.Disabled && !row.IsAvailable,
        _ => true,
    };

    private static bool MatchesQuery(AccountRowViewModel row, string query) =>
        query.Length == 0 ||
        row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.Email.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.AuthUser.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.TierText.Contains(query, StringComparison.OrdinalIgnoreCase);

    // ---- Sub pages and the import dialog ----

    /// <summary>Opens the details sub page of an account.</summary>
    [RelayCommand]
    private void OpenDetails(AccountRowViewModel? item)
    {
        if (item is not null)
        {
            SelectedAccount = item;
        }
    }

    [RelayCommand]
    private void OpenImport()
    {
        Import.Reset();
        _ = ShowImportDialogAsync(Tr.ImportAccounts);
    }

    /// <summary>Verified import prefilled with the account's index and email, which updates the same account.</summary>
    [RelayCommand]
    private void OpenReimport(AccountRowViewModel? item)
    {
        AccountRowViewModel? target = item ?? SelectedAccount;
        Import.Reset(verify: true, authUser: target?.AuthUser ?? string.Empty, email: target?.Email ?? string.Empty);
        _ = ShowImportDialogAsync(Tr.ReimportCookies);
    }

    private Task<DialogResult> ShowImportDialogAsync(string title) =>
        Context.Dialogs.ShowAsync(new DialogRequest(title, string.Empty)
        {
            Content = Import,
            PrimaryText = Tr.Import,
            IsWide = true,
        });

    [RelayCommand]
    private void OpenTransfer() => ShowSubPage(AccountsSubPage.Transfer);

    /// <summary>Shows a sub page, or the list; leaving the details clears the selection.</summary>
    private void ShowSubPage(AccountsSubPage page)
    {
        _selectionGuard = true;
        try
        {
            SelectedAccount = page == AccountsSubPage.Details ? SelectedAccount : null;
        }
        finally
        {
            _selectionGuard = false;
        }

        SubPage = page;
    }

    [RelayCommand]
    public async Task CopyAccountIdAsync(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        await Context.SystemIntegration.CopyTextAsync(id).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Info, Tr.AccountIdCopied);
    }

    /// <summary>Jumps to the logs page focused on the given account's <c>account_id</c>.</summary>
    [RelayCommand]
    public void ViewAccountLogs(AccountRowViewModel? item)
    {
        AccountRowViewModel? target = item ?? SelectedAccount;
        if (target is not null && !string.IsNullOrEmpty(target.Id))
        {
            RequestLogTrace(accountId: target.Id);
        }
    }

    // ---- Page commands ----

    [RelayCommand]
    public async Task ProbeAllAsync()
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null || IsProbingAll)
        {
            return;
        }

        // Probing takes minutes; it runs outside the page's operation lock so the page stays usable.
        IsProbingAll = true;
        try
        {
            OperationDto operation = await WaitForOperationAsync(session, await session.ProbeAccountsAsync().ConfigureAwait(false))
                .ConfigureAwait(false);
            List<ProbeOutcome> outcomes = ReadProbeOutcomes(operation.Result);
            int failed = outcomes.Count(static outcome => !outcome.Ready);
            Context.Notifications.Notify(
                failed > 0 ? NotificationSeverity.Warning : NotificationSeverity.Success,
                failed > 0 ? Tr.ProbeFinishedWithFailures(failed) : Tr.AllAccountsConfirmed,
                string.Join("\n", outcomes.Where(static outcome => !outcome.Ready).Select(outcome => Tr.WithDetail(LabelOf(outcome.AccountId), outcome.Text))));
            await RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Context.Notifications.Notify(NotificationSeverity.Error, Tr.ProbeFailed, FormatException(ex));
        }
        finally
        {
            IsProbingAll = false;
        }
    }

    [RelayCommand]
    public Task RotateNextAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = RequireSession();
        RotationDto rotation = await session.RotateNextAsync().ConfigureAwait(false);
        await LoadAsync(session).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Success, Tr.PreferredAccountSwitched, LabelOf(rotation.PreferredAccountId));
    });

    [RelayCommand]
    public Task RefreshQuotasAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = RequireSession();
        IsRefreshingQuotas = true;
        await LoadQuotasAsync(session, refresh: true).ConfigureAwait(false);
    });

    [RelayCommand]
    public Task SetAllAccountsBackendAsync(string backend) => RunSafelyAsync(async () =>
    {
        string label = BackendChoice.Find(backend).Label;
        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(
                Tr.UseBackendForAllTitle(label),
                Tr.UseBackendForAllMessage(label))
            {
                PrimaryText = Tr.Switch,
            })
            .ConfigureAwait(false);
        if (answer.Button != DialogButton.Primary)
        {
            return;
        }

        AcpSessionClient session = RequireSession();
        await session.SetAllAccountsBackendAsync(backend).ConfigureAwait(false);
        await LoadAsync(session).ConfigureAwait(false);
        await ReloadSelectedFingerprintAsync().ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Success, Tr.AllAccountsSwitchedTo(label), Tr.TakesEffectNextUseEach);
    });

    // ---- Account commands; a null item means the selected account ----

    [RelayCommand]
    public Task SelectActiveAccountAsync(AccountRowViewModel? item) => RunAccountAsync(item, async (session, target) =>
    {
        await session.SelectAccountAsync(target.Id).ConfigureAwait(false);
        return Tr.PreferredAccountSet(target.DisplayName);
    });

    [RelayCommand]
    public Task ToggleDisableAccountAsync(AccountRowViewModel? item) => RunAccountAsync(item, async (session, target) =>
    {
        await session.UpdateAccountAsync(new AccountUpdateRequest { Id = target.Id, Disabled = !target.Disabled })
            .ConfigureAwait(false);
        return target.Disabled ? Tr.AccountEnabled : Tr.AccountDisabled;
    });

    [RelayCommand]
    public Task ResetAccountAsync(AccountRowViewModel? item) => RunAccountAsync(item, async (session, target) =>
    {
        await session.ResetAccountAsync(target.Id).ConfigureAwait(false);
        return Tr.FailuresReset;
    });

    [RelayCommand]
    public Task ClearCooldownsAsync(AccountRowViewModel? item) => RunAccountAsync(item, async (session, target) =>
    {
        await session.ClearRotationCooldownsAsync(target.Id).ConfigureAwait(false);
        return Tr.AllCooldownsCleared;
    });

    [RelayCommand]
    public Task ClearCooldownAsync(CooldownRowViewModel? cooldown) => RunSafelyAsync(async () =>
    {
        if (cooldown is null)
        {
            return;
        }

        AcpSessionClient session = RequireSession();
        await session.ClearRotationCooldownsAsync(cooldown.AccountId, cooldown.Model).ConfigureAwait(false);
        await LoadAsync(session).ConfigureAwait(false);
        Context.Notifications.Notify(
            NotificationSeverity.Success,
            Tr.CooldownCleared(cooldown.Model == "*" ? Tr.GlobalScope : cooldown.Model),
            string.Empty);
    });

    [RelayCommand]
    public Task ProbeAccountAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException(Tr.SelectAccountFirst);
        AcpSessionClient session = RequireSession();
        OperationDto operation = await WaitForOperationAsync(session, await session.ProbeAccountsAsync(target.Id).ConfigureAwait(false))
            .ConfigureAwait(false);
        List<ProbeOutcome> outcomes = ReadProbeOutcomes(operation.Result);
        ProbeOutcome? outcome = outcomes.FirstOrDefault(entry => entry.AccountId == target.Id) ?? outcomes.FirstOrDefault();
        if (outcome is { Ready: true })
        {
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.IdentityConfirmed, outcome.Email);
        }
        else
        {
            Context.Notifications.Notify(NotificationSeverity.Warning, Tr.IdentityNotConfirmed, outcome?.Text ?? Tr.NoResultReturned);
        }

        await LoadAsync(session).ConfigureAwait(false);
    });

    [RelayCommand]
    public Task RenameAccountAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException(Tr.SelectAccountFirst);
        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(Tr.RenameAccount, Tr.RenameAccountHint)
            {
                PrimaryText = Tr.Save,
                Prompt = new DialogPrompt(Tr.AccountNamePlaceholder, InitialText: target.Dto.Name ?? string.Empty),
            })
            .ConfigureAwait(false);
        if (answer.Button != DialogButton.Primary)
        {
            return;
        }

        AcpSessionClient session = RequireSession();
        await session.UpdateAccountAsync(new AccountUpdateRequest { Id = target.Id, Name = (answer.InputText ?? string.Empty).Trim() })
            .ConfigureAwait(false);
        await LoadAsync(session).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Success, Tr.NameUpdated, string.Empty);
    });

    [RelayCommand]
    public Task SaveAccountProxyAsync()
    {
        AccountRowViewModel? target = SelectedAccount;
        if (target is null || !CanSaveAccountProxy)
        {
            return Task.CompletedTask;
        }

        return SetAccountProxyAsync(target, SelectedAccountProxyId);
    }

    public Task SetAccountProxyAsync(AccountRowViewModel? item, string proxyId) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException(Tr.SelectAccountFirst);
        AcpSessionClient session = RequireSession();
        IsSavingAccountProxy = true;
        try
        {
            string normalized = (proxyId ?? string.Empty).Trim();
            await session.UpdateAccountAsync(new AccountUpdateRequest
            {
                Id = target.Id,
                ProxyId = normalized,
            }).ConfigureAwait(false);
            _pendingSavedAccountProxy = (target.Id, normalized);
            try
            {
                await LoadAsync(session).ConfigureAwait(false);
            }
            finally
            {
                _pendingSavedAccountProxy = null;
            }

            Context.Notifications.Notify(NotificationSeverity.Success, Tr.AccountProxySaved, Tr.TakesEffectNextUse);
        }
        finally
        {
            Context.Dispatcher.Post(() => IsSavingAccountProxy = false);
        }
    });

    [RelayCommand]
    public Task DeleteAccountAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException(Tr.SelectAccountFirst);
        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(
                Tr.DeleteAccount,
                Tr.DeleteAccountMessage(target.DisplayName))
            {
                PrimaryText = Tr.Delete,
                IsDanger = true,
            })
            .ConfigureAwait(false);
        if (answer.Button != DialogButton.Primary)
        {
            return;
        }

        AcpSessionClient session = RequireSession();
        await session.DeleteAccountAsync(target.Id).ConfigureAwait(false);
        await LoadAsync(session).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Success, Tr.AccountDeleted, target.DisplayName);
    });

    private Task RunAccountAsync(AccountRowViewModel? item, Func<AcpSessionClient, AccountRowViewModel, Task<string>> action) =>
        RunSafelyAsync(async () =>
        {
            AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException(Tr.SelectAccountFirst);
            AcpSessionClient session = RequireSession();
            string success = await action(session, target).ConfigureAwait(false);
            await LoadAsync(session).ConfigureAwait(false);
            Context.Notifications.Notify(NotificationSeverity.Success, success, string.Empty);
        });

    // ---- Fingerprint ----

    private async Task LoadFingerprintAsync(string accountId)
    {
        int request = Interlocked.Increment(ref _fingerprintRequest);
        _fingerprint = null;
        HasFingerprint = false;
        FingerprintError = string.Empty;
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        IsFingerprintLoading = true;
        try
        {
            FingerprintViewDto view = await session.GetAccountFingerprintAsync(accountId).ConfigureAwait(false);
            if (request == Volatile.Read(ref _fingerprintRequest))
            {
                Context.Dispatcher.Post(() => AdoptFingerprint(view));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (request == Volatile.Read(ref _fingerprintRequest))
            {
                FingerprintError = FormatException(ex);
            }
        }
        finally
        {
            if (request == Volatile.Read(ref _fingerprintRequest))
            {
                IsFingerprintLoading = false;
            }
        }
    }

    /// <summary>Texts derived from the loaded fingerprint; again after a language switch.</summary>
    private void UpdateFingerprintTexts()
    {
        if (_fingerprint is not { } view)
        {
            return;
        }

        string backend = string.IsNullOrEmpty(view.Backend) ? "auto" : view.Backend;
        FingerprintIdentityText = $"{IdentityLabel(view.Identity)} · {PlatformLabel(view.Platform)}";
        FingerprintEffectiveText = $"{view.EffectiveTimezone} · {view.EffectiveLocale}";
        TimezoneWatermark = Tr.FollowHostValue(view.HostTimezone);
        LocaleWatermark = Tr.FollowHostValue(view.HostLocale);

        bool switched = backend == BackendChoice.Auto.Key && view.BackendSwitchedUntil is long until && until > NowSeconds();
        string effective = GatewayFormatters.BackendLabel(view.EffectiveBackend);
        BackendSwitchTitle = switched ? Tr.BackendSwitchedTo(effective) : string.Empty;
        BackendSwitchNotice = switched
            ? Tr.BackendSwitchNotice(GatewayFormatters.FormatTimestamp(view.BackendSwitchedUntil), effective)
            : string.Empty;
    }

    private Task ReloadSelectedFingerprintAsync() =>
        SelectedAccount is { } selected ? LoadFingerprintAsync(selected.Id) : Task.CompletedTask;

    private void AdoptFingerprint(FingerprintViewDto view)
    {
        string backend = string.IsNullOrEmpty(view.Backend) ? "auto" : view.Backend;
        _fingerprint = view;
        FingerprintSeedText = view.Seed.ToString(CultureInfo.InvariantCulture);
        BackendChoices = view.SpidermonkeyAvailable == true || backend == BackendChoice.SpiderMonkey.Key
            ? BackendChoice.All
            : [BackendChoice.Auto, BackendChoice.Camoufox];
        FingerprintBackend = backend;
        FingerprintTimezone = view.Timezone ?? string.Empty;
        FingerprintLocale = view.Locale ?? string.Empty;
        UpdateFingerprintTexts();
        HasFingerprint = true;
        OnPropertyChanged(nameof(IsFingerprintDirty));
        OnPropertyChanged(nameof(CanSaveFingerprint));
    }

    [RelayCommand]
    public Task SaveFingerprintAsync() => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = SelectedAccount ?? throw new InvalidOperationException(Tr.SelectAccountFirst);
        if (!CanSaveFingerprint)
        {
            return;
        }

        bool regionDirty = RegionDirty;
        bool switching = BackendDirty;
        AcpSessionClient session = RequireSession();
        IsSavingFingerprint = true;
        try
        {
            // An empty timezone or locale restores the host default; omitted fields stay unchanged.
            FingerprintViewDto view = await session.UpdateAccountFingerprintAsync(new FingerprintUpdateRequest
            {
                Id = target.Id,
                Timezone = regionDirty ? FingerprintTimezone.Trim() : null,
                Locale = regionDirty ? FingerprintLocale.Trim() : null,
                Backend = switching ? FingerprintBackend : null,
            }).ConfigureAwait(false);
            Context.Dispatcher.Post(() => AdoptFingerprint(view));
            Context.Notifications.Notify(
                NotificationSeverity.Success,
                switching ? Tr.FingerprintAndBackendSaved : Tr.RegionSaved,
                Tr.TakesEffectNextUse);
            await LoadAsync(session).ConfigureAwait(false);
        }
        finally
        {
            IsSavingFingerprint = false;
        }
    });

    [RelayCommand]
    public Task RegenerateFingerprintAsync() => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = SelectedAccount ?? throw new InvalidOperationException(Tr.SelectAccountFirst);
        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(
                Tr.RegenerateFingerprintTitle,
                Tr.RegenerateFingerprintMessage)
            {
                PrimaryText = Tr.ConfirmRegenerate,
                IsDanger = true,
            })
            .ConfigureAwait(false);
        if (answer.Button != DialogButton.Primary)
        {
            return;
        }

        AcpSessionClient session = RequireSession();
        FingerprintViewDto view = await session.RegenerateAccountFingerprintAsync(target.Id).ConfigureAwait(false);
        Context.Dispatcher.Post(() => AdoptFingerprint(view));
        await LoadAsync(session).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Success, Tr.FingerprintRegenerated, Tr.FingerprintRegeneratedDetail);
    });

    private static string PlatformLabel(string? platform) => platform switch
    {
        "macos" => "macOS",
        "windows" => "Windows",
        "linux" => "Linux",
        null or "" => "—",
        _ => platform,
    };

    private static string IdentityLabel(string? identity) => identity == "firefox" ? "Firefox" : "—";

    // ---- Backup and sync ----

    /// <summary>
    /// ACP-exclusive: Exports selected (or all) accounts to an encrypted <c>.ais2vault</c> v1 file.
    /// </summary>
    [RelayCommand]
    public Task ExportVaultToFileAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = RequireSession();
        string passphrase = VaultPassphrase;
        if (string.IsNullOrEmpty(passphrase))
        {
            passphrase = await Context.Dialogs.PromptAsync(
                    Tr.ExportVaultTitle,
                    Tr.ExportVaultMessage,
                    Tr.AtLeast8Bytes,
                    isSecret: true)
                .ConfigureAwait(false) ?? string.Empty;
        }

        if (System.Text.Encoding.UTF8.GetByteCount(passphrase) < VaultCrypto.MinPassphraseBytes)
        {
            throw new InvalidOperationException(Tr.PassphraseTooShort);
        }

        List<string> selectedIds = SelectedSyncIds();
        (byte[] vaultBytes, VaultExportResponse meta) = await Context.VaultSync.ExportBytesAsync(
                session,
                passphrase,
                selectedIds.Count > 0 ? selectedIds : null,
                VaultIncludeModels)
            .ConfigureAwait(false);

        bool saved = await Context.Files.SaveBytesAsync(
                Tr.SaveVaultTitle,
                $"ais2api-accounts-{Context.Time.GetUtcNow():yyyyMMdd}.ais2vault",
                "ais2vault",
                vaultBytes)
            .ConfigureAwait(false);

        VaultPassphrase = string.Empty;
        if (saved)
        {
            Context.Notifications.Notify(
                NotificationSeverity.Success,
                Tr.VaultExported,
                Tr.VaultExportedDetail(meta.AccountsExported, GatewayFormatters.FormatBytes((ulong)vaultBytes.Length)));
        }
    });

    /// <summary>
    /// ACP-exclusive: Imports an encrypted <c>.ais2vault</c> v1 file preserving account seeds and identities.
    /// </summary>
    [RelayCommand]
    public Task ImportVaultFromFileAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = RequireSession();
        byte[]? vaultBytes = await Context.Files.OpenBinaryFileAsync(Tr.ChooseVaultFile, ["ais2vault"])
            .ConfigureAwait(false);
        if (vaultBytes is null || vaultBytes.Length == 0)
        {
            return;
        }

        string passphrase = VaultPassphrase;
        if (string.IsNullOrEmpty(passphrase))
        {
            passphrase = await Context.Dialogs.PromptAsync(
                    Tr.ImportVaultTitle,
                    Tr.ImportVaultMessage,
                    Tr.PassphrasePlaceholder,
                    isSecret: true)
                .ConfigureAwait(false) ?? string.Empty;
        }

        VaultImportResponse imported = await Context.VaultSync.ImportBytesAsync(session, vaultBytes, passphrase)
            .ConfigureAwait(false);
        VaultPassphrase = string.Empty;
        await LoadAsync(session).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Success, Tr.VaultImported, Tr.VaultImportedDetail(imported.Imported));
    });

    /// <summary>
    /// ACP-exclusive: In-memory encrypted sync of selected (or all) accounts to another connected gateway.
    /// </summary>
    [RelayCommand]
    public Task SyncAccountsToTargetGatewayAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient source = RequireSession();
        if (string.IsNullOrWhiteSpace(SelectedSyncTargetGatewayId))
        {
            throw new InvalidOperationException(Tr.ConnectAnotherGatewayFirst);
        }

        GatewayWorkspaceEntry? targetEntry = Context.Workspace.GetGateway(SelectedSyncTargetGatewayId);
        AcpSessionClient? target = targetEntry?.Session;
        if (target is null || target.State != AcpConnectionState.Connected)
        {
            throw new InvalidOperationException(Tr.TargetGatewayNotConnected(targetEntry is null ? SelectedSyncTargetGatewayId ?? string.Empty : Tr.GatewayName(targetEntry.Profile.Name)));
        }

        List<string> selectedIds = SelectedSyncIds();
        VaultSyncResult result = await Context.VaultSync.SyncBetweenGatewaysAsync(
                source,
                target,
                selectedIds.Count > 0 ? selectedIds : null,
                VaultIncludeModels)
            .ConfigureAwait(false);

        Context.Notifications.Notify(
            NotificationSeverity.Success,
            Tr.AccountsSynced,
            Tr.AccountsSyncedDetail(result.AccountsImported, Tr.GatewayName(targetEntry!.Profile.Name)));
    });

    private List<string> SelectedSyncIds() =>
        _allAccounts.Where(static row => row.IsSelectedForSync).Select(static row => row.Id).ToList();

    private List<AccountRowViewModel> SelectedBatchRows() =>
        _allAccounts.Where(static row => row.IsSelectedForBatch).ToList();

    private List<string> SelectedBatchIds() =>
        _allAccounts.Where(static row => row.IsSelectedForBatch).Select(static row => row.Id).ToList();

    // ---- Batch actions ----

    [RelayCommand]
    public Task BatchEnableAsync() => RunBatchPerAccountAsync(
        SelectedBatchRows(),
        Tr.BatchEnabling,
        Tr.BatchOpEnable,
        static (session, row) => session.UpdateAccountAsync(new AccountUpdateRequest { Id = row.Id, Disabled = false }),
        Tr.BatchEnabledTitle);

    [RelayCommand]
    public Task BatchDisableAsync() => RunBatchPerAccountAsync(
        SelectedBatchRows(),
        Tr.BatchDisabling,
        Tr.BatchOpDisable,
        static (session, row) => session.UpdateAccountAsync(new AccountUpdateRequest { Id = row.Id, Disabled = true }),
        Tr.BatchDisabledTitle);

    [RelayCommand]
    public Task BatchClearCooldownsAsync() => RunBatchPerAccountAsync(
        SelectedBatchRows(),
        Tr.BatchClearingCooldowns,
        Tr.BatchOpClearCooldowns,
        static (session, row) => session.ClearRotationCooldownsAsync(row.Id),
        Tr.BatchCooldownsClearedTitle);

    [RelayCommand]
    public Task BatchSetBackendAsync(string backend)
    {
        if (string.IsNullOrWhiteSpace(backend))
        {
            return Task.CompletedTask;
        }

        string label = BackendChoice.Find(backend).Label;
        return RunBatchPerAccountAsync(
            SelectedBatchRows(),
            Tr.BatchSettingBackend(label),
            Tr.BatchOpSetBackend,
            (session, row) => session.UpdateAccountFingerprintAsync(new FingerprintUpdateRequest { Id = row.Id, Backend = backend }),
            count => Tr.BatchBackendUpdatedTitle(count, label),
            Tr.TakesEffectNextUseEach);
    }

    [RelayCommand]
    public async Task BatchDeleteAsync()
    {
        if (IsBatchRunning)
        {
            return;
        }

        List<AccountRowViewModel> targets = SelectedBatchRows();
        if (targets.Count == 0)
        {
            return;
        }

        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(
                Tr.BatchDeleteTitle,
                Tr.BatchDeleteMessage(targets.Count))
            {
                PrimaryText = Tr.Delete,
                IsDanger = true,
            })
            .ConfigureAwait(false);
        if (answer.Button != DialogButton.Primary)
        {
            return;
        }

        await RunBatchPerAccountAsync(
                targets,
                Tr.BatchDeleting,
                Tr.BatchOpDelete,
                static (session, row) => session.DeleteAccountAsync(row.Id),
                Tr.BatchDeletedTitle)
            .ConfigureAwait(false);
    }

    [RelayCommand]
    public Task BatchExportVaultAsync() => RunSafelyAsync(async () =>
    {
        if (IsBatchRunning)
        {
            return;
        }

        List<string> selectedIds = SelectedBatchIds();
        if (selectedIds.Count == 0)
        {
            return;
        }

        AcpSessionClient session = RequireSession();
        string? passphrase = await Context.Dialogs.PromptAsync(
                Tr.ExportVaultTitle,
                Tr.ExportVaultMessage,
                Tr.AtLeast8Bytes,
                isSecret: true)
            .ConfigureAwait(false);
        if (passphrase is null)
        {
            return;
        }

        if (System.Text.Encoding.UTF8.GetByteCount(passphrase) < VaultCrypto.MinPassphraseBytes)
        {
            throw new InvalidOperationException(Tr.PassphraseTooShort);
        }

        Context.Dispatcher.Post(() =>
        {
            IsBatchRunning = true;
            BatchProgressTotal = selectedIds.Count;
            BatchProgressCount = 0;
            BatchProgressText = Tr.BatchProgress(Tr.BatchExportingVault, 0, selectedIds.Count);
        });
        try
        {
            (byte[] vaultBytes, VaultExportResponse meta) = await Context.VaultSync.ExportBytesAsync(
                    session,
                    passphrase,
                    selectedIds,
                    VaultIncludeModels)
                .ConfigureAwait(false);

            Context.Dispatcher.Post(() =>
            {
                BatchProgressCount = selectedIds.Count;
                BatchProgressText = Tr.BatchProgress(Tr.BatchExportingVault, selectedIds.Count, selectedIds.Count);
            });

            bool saved = await Context.Files.SaveBytesAsync(
                    Tr.SaveVaultTitle,
                    $"ais2api-accounts-{Context.Time.GetUtcNow():yyyyMMdd}.ais2vault",
                    "ais2vault",
                    vaultBytes)
                .ConfigureAwait(false);

            if (saved)
            {
                Context.Notifications.Notify(
                    NotificationSeverity.Success,
                    Tr.VaultExported,
                    Tr.VaultExportedDetail(meta.AccountsExported, GatewayFormatters.FormatBytes((ulong)vaultBytes.Length)));
            }
        }
        finally
        {
            Context.Dispatcher.Post(() =>
            {
                IsBatchRunning = false;
                BatchProgressCount = 0;
                BatchProgressTotal = 0;
                BatchProgressText = string.Empty;
            });
        }
    });

    [RelayCommand]
    public Task BatchSyncToGatewayAsync(string? targetGatewayId = null) => RunSafelyAsync(async () =>
    {
        if (IsBatchRunning)
        {
            return;
        }

        List<string> selectedIds = SelectedBatchIds();
        if (selectedIds.Count == 0)
        {
            return;
        }

        AcpSessionClient source = RequireSession();
        RefreshSyncTargets();
        string? resolvedTargetId = string.IsNullOrWhiteSpace(targetGatewayId)
            ? SelectedSyncTargetGatewayId
            : targetGatewayId;
        if (string.IsNullOrWhiteSpace(resolvedTargetId))
        {
            throw new InvalidOperationException(Tr.ConnectAnotherGatewayFirst);
        }

        GatewayWorkspaceEntry? targetEntry = Context.Workspace.GetGateway(resolvedTargetId);
        AcpSessionClient? target = targetEntry?.Session;
        if (target is null || target.State != AcpConnectionState.Connected)
        {
            throw new InvalidOperationException(
                Tr.TargetGatewayNotConnected(targetEntry is null ? resolvedTargetId : Tr.GatewayName(targetEntry.Profile.Name)));
        }

        string gatewayName = Tr.GatewayName(targetEntry!.Profile.Name);
        string actionLabel = Tr.BatchSyncingToGateway(gatewayName);
        Context.Dispatcher.Post(() =>
        {
            IsBatchRunning = true;
            BatchProgressTotal = selectedIds.Count;
            BatchProgressCount = 0;
            BatchProgressText = Tr.BatchProgress(actionLabel, 0, selectedIds.Count);
        });
        try
        {
            VaultSyncResult result = await Context.VaultSync.SyncBetweenGatewaysAsync(
                    source,
                    target,
                    selectedIds,
                    VaultIncludeModels)
                .ConfigureAwait(false);

            Context.Dispatcher.Post(() =>
            {
                BatchProgressCount = selectedIds.Count;
                BatchProgressText = Tr.BatchProgress(actionLabel, selectedIds.Count, selectedIds.Count);
            });

            Context.Notifications.Notify(
                NotificationSeverity.Success,
                Tr.AccountsSynced,
                Tr.AccountsSyncedDetail(result.AccountsImported, gatewayName));
        }
        finally
        {
            Context.Dispatcher.Post(() =>
            {
                IsBatchRunning = false;
                BatchProgressCount = 0;
                BatchProgressTotal = 0;
                BatchProgressText = string.Empty;
            });
        }
    });

    private Task RunBatchPerAccountAsync(
        IReadOnlyList<AccountRowViewModel> targets,
        string progressAction,
        string operationTitle,
        Func<AcpSessionClient, AccountRowViewModel, Task> perAccountAction,
        Func<int, string> successTitle,
        string? successDetail = null)
    {
        if (IsBatchRunning || targets.Count == 0)
        {
            return Task.CompletedTask;
        }

        return RunSafelyAsync(async () =>
        {
            AcpSessionClient session = RequireSession();
            int total = targets.Count;
            var failures = new List<AccountBatchFailure>();
            var failedIds = new HashSet<string>(StringComparer.Ordinal);

            Context.Dispatcher.Post(() =>
            {
                IsBatchRunning = true;
                BatchProgressTotal = total;
                BatchProgressCount = 0;
                BatchProgressText = Tr.BatchProgress(progressAction, 0, total);
            });

            try
            {
                int completed = 0;
                foreach (AccountRowViewModel row in targets)
                {
                    int before = completed;
                    Context.Dispatcher.Post(() =>
                    {
                        BatchProgressCount = before;
                        BatchProgressText = Tr.BatchProgress(progressAction, before, total);
                    });

                    try
                    {
                        await perAccountAction(session, row).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failures.Add(new AccountBatchFailure(row.Id, row.DisplayName, FormatException(ex)));
                        failedIds.Add(row.Id);
                    }

                    completed++;
                    int after = completed;
                    Context.Dispatcher.Post(() =>
                    {
                        BatchProgressCount = after;
                        BatchProgressText = Tr.BatchProgress(progressAction, after, total);
                    });
                }

                try
                {
                    await LoadAsync(session, failedIds).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Context.Dispatcher.Post(() => SetBatchSelection(failedIds));
                    ErrorMessage = FormatException(ex);
                }

                if (failures.Count == 0)
                {
                    Context.Dispatcher.Post(DismissBatchFailureSummary);
                    Context.Notifications.Notify(
                        NotificationSeverity.Success,
                        successTitle(total),
                        successDetail ?? string.Empty);
                }
                else
                {
                    int succeeded = total - failures.Count;
                    NotificationSeverity severity = succeeded > 0
                        ? NotificationSeverity.Warning
                        : NotificationSeverity.Error;
                    string title = succeeded > 0
                        ? Tr.BatchPartialFailureTitle(operationTitle, succeeded, failures.Count)
                        : Tr.BatchAllFailedTitle(operationTitle, failures.Count);
                    string detail = string.Join("\n", failures.Select(static failure => $"{failure.DisplayName}: {failure.Error}"));

                    Context.Dispatcher.Post(() =>
                    {
                        LastBatchFailures.Clear();
                        foreach (AccountBatchFailure failure in failures)
                        {
                            LastBatchFailures.Add(failure);
                        }

                        BatchFailureSeverity = severity;
                        BatchFailureTitle = title;
                        BatchFailureDetail = detail;
                        HasBatchFailureSummary = true;
                    });

                    Context.Notifications.Notify(severity, title, detail);
                }
            }
            finally
            {
                Context.Dispatcher.Post(() =>
                {
                    IsBatchRunning = false;
                    BatchProgressCount = 0;
                    BatchProgressTotal = 0;
                    BatchProgressText = string.Empty;
                });
            }
        });
    }

    // ---- Helpers ----

    private AcpSessionClient RequireSession() =>
        GetConnectedSession() ?? throw new InvalidOperationException(Tr.CurrentlyNotConnected);

    private long NowSeconds() => Context.Time.GetUtcNow().ToUnixTimeSeconds();

    private string LabelOf(string? accountId) =>
        _allAccounts.FirstOrDefault(row => row.Id == accountId)?.DisplayName ?? GatewayFormatters.AccountLabel(null, accountId);

    /// <summary>Polls a maintenance operation (browser probes) until it is done or failed.</summary>
    private async Task<OperationDto> WaitForOperationAsync(AcpSessionClient session, OperationDto operation)
    {
        DateTimeOffset deadline = Context.Time.GetUtcNow().AddMinutes(OperationTimeoutMinutes);
        TimeSpan delay = TimeSpan.FromMilliseconds(600);
        while (operation.Status is not ("done" or "failed"))
        {
            if (Context.Time.GetUtcNow() > deadline)
            {
                throw new TimeoutException(Tr.OperationTimedOut);
            }

            await Task.Delay(delay, Context.Time).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 1.4, 2500));
            operation = await session.GetOperationAsync(operation.OperationId).ConfigureAwait(false);
        }

        if (operation.Status == "failed")
        {
            throw new InvalidOperationException(
                string.IsNullOrEmpty(operation.Error?.Message) ? Tr.OperationFailed : operation.Error.Message);
        }

        return operation;
    }

    private sealed record ProbeOutcome(string AccountId, bool Ready, string Text, string Email);

    /// <summary>Reads the <c>accounts</c> list of a probe result (WebUI probeText).</summary>
    private static List<ProbeOutcome> ReadProbeOutcomes(JsonElement? result)
    {
        var outcomes = new List<ProbeOutcome>();
        if (result is not { ValueKind: JsonValueKind.Object } root ||
            !root.TryGetProperty("accounts", out JsonElement accounts) ||
            accounts.ValueKind != JsonValueKind.Array)
        {
            return outcomes;
        }

        foreach (JsonElement entry in accounts.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string status = ReadString(entry, "status");
            string email = ReadString(entry, "email");
            outcomes.Add(new ProbeOutcome(ReadString(entry, "account_id"), status == "ready", DescribeProbe(entry, status, email), email));
        }

        return outcomes;
    }

    private static string DescribeProbe(JsonElement entry, string status, string email)
    {
        if (entry.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object)
        {
            string message = ReadString(error, "message");
            string code = ReadString(error, "code");
            string? known = GatewayFormatters.ErrorReasonDescription(code);
            return known ?? (message.Length > 0 ? message : code.Length > 0 ? code : Tr.ProbeFailed);
        }

        if (ReadTrue(entry, "login"))
        {
            return Tr.SignInNeeded;
        }

        if (ReadTrue(entry, "accountUnsupported"))
        {
            return Tr.AccountUnsupported;
        }

        if (ReadTrue(entry, "regionBlocked"))
        {
            return Tr.RegionBlocked;
        }

        if (ReadTrue(entry, "identityAmbiguous"))
        {
            return Tr.IdentityAmbiguous;
        }

        return status == "ready" ? Tr.ConfirmedAs(email) : Tr.IdentityUnconfirmed;
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool ReadTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9/_+-]{0,63}$")]
    private static partial Regex TimezonePattern();

    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$")]
    private static partial Regex LocalePattern();
}
