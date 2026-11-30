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
    public string StatusText => Exhausted ? "已用完" : HasLimits ? "可用" : "无已知上限";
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
    string UntilTitle);

/// <summary>A segment of the account status filter with its live count.</summary>
public sealed partial class AccountFilterOption : ObservableObject
{
    public AccountFilterOption(string key, string label)
    {
        Key = key;
        Label = label;
        _text = label;
    }

    public string Key { get; }

    public string Label { get; }

    [ObservableProperty]
    private string _text;

    public void SetCount(int count) => Text = $"{Label} {count.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>A segment with an icon, such as an import mode.</summary>
public sealed record SegmentOption(string Label, string Icon);

/// <summary>Another connected gateway that accounts can be synchronized to.</summary>
public sealed record SyncTargetOption(string Id, string Name);

/// <summary>What the accounts side panel shows.</summary>
public enum AccountsPanel
{
    None,
    Details,
    Import,
    Transfer,
}

public sealed partial class AccountRowViewModel : ObservableObject
{
    public AccountRowViewModel(AccountsViewModel owner, AccountDto dto, bool isPreferred, bool isActiveGeneration, long nowSeconds)
    {
        Owner = owner;
        Dto = dto;
        Id = dto.Id;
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
            ? $"{backend.Title}，至 {GatewayFormatters.FormatTimestamp(until)}"
            : backend.Title;

        if (dto.Fingerprint is AccountFingerprintSummaryDto fingerprint)
        {
            string seed = fingerprint.Seed.ToString(CultureInfo.InvariantCulture);
            SeedText = $"#{seed}";
            FingerprintTitle = $"浏览器指纹种子 {seed}；时区 {OrHost(fingerprint.Timezone)}；语言 {OrHost(fingerprint.Locale)}";
        }

        DailyQuotaSummary quota = GatewayFormatters.GetDailyQuotaSummary(dto);
        QuotaRatio = quota.Ratio;
        QuotaText = quota.Text;
        QuotaTitle = quota.Title.Length > 0 ? quota.Title : "今日尚未经本服务使用";
        ExhaustedCount = quota.ExhaustedCount;

        List<string> exhaustedModels = [];
        foreach (DailyUsageDto row in dto.DailyUsage ?? [])
        {
            string model = GatewayFormatters.ModelId(row.Model);
            DailyQuotas.Add(new DailyQuotaRowViewModel(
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

        ExhaustedTitle = $"今日额度已用完：{string.Join("、", exhaustedModels)}";

        foreach (CooldownDto failure in dto.Failures ?? [])
        {
            bool indefinite = GatewayFormatters.IsIndefinite(failure.Until);
            bool ended = !indefinite && failure.Until <= nowSeconds;
            Cooldowns.Add(new CooldownRowViewModel(
                dto.Id,
                failure.Model,
                failure.Model == "*" ? "全局（所有模型）" : failure.Model,
                GatewayFormatters.CooldownReason(failure.Kind),
                failure.Count,
                indefinite,
                ended,
                indefinite ? "需手动清除" : ended ? "已结束" : GatewayFormatters.FormatRelative(failure.Until, nowSeconds),
                indefinite ? "权限类失败不会自动解除" : GatewayFormatters.FormatTimestamp(failure.Until)));
        }

        CanClearCooldowns = Cooldowns.Count > 0 || dto.BackendSwitchedUntil > nowSeconds;
    }

    /// <summary>The page, for the row menu commands.</summary>
    public AccountsViewModel Owner { get; }

    public AccountDto Dto { get; }
    public string Id { get; }
    public string DisplayName { get; }
    public string Initial { get; }
    public string Email { get; }
    public string AuthUser { get; }

    /// <summary>The email, or the ID when the email is unknown.</summary>
    public string Caption { get; }

    public bool Disabled { get; }
    public bool IsPreferred { get; }
    public bool IsActiveGeneration { get; }
    public string StateText { get; }
    public SemanticTone StateTone { get; }
    public string StateIcon { get; }
    public bool IsAvailable { get; }
    public string TierText { get; }
    public bool TierKnown { get; }
    public string TierTitle { get; }
    public string BackendText { get; }
    public string BackendTitle { get; }
    public string SeedText { get; } = "—";
    public string FingerprintTitle { get; } = string.Empty;
    public double QuotaRatio { get; }
    public string QuotaText { get; }
    public string QuotaTitle { get; }
    public int ExhaustedCount { get; }
    public bool HasExhausted => ExhaustedCount > 0;
    public string ExhaustedText => $"{ExhaustedCount.ToString(CultureInfo.InvariantCulture)} 个模型额度用完";
    public string ExhaustedTitle { get; }
    public bool CanClearCooldowns { get; }

    public bool CanPrefer => !IsPreferred && !Disabled;
    public string ToggleDisableText => Disabled ? "启用账号" : "禁用账号";
    public string ToggleDisableIcon => Disabled ? "person_available" : "person_prohibited";
    public string EmailText => Email.Length > 0 ? Email : "—";
    public string AuthUserText => AuthUser.Length > 0 ? AuthUser : "—";

    public ObservableCollection<DailyQuotaRowViewModel> DailyQuotas { get; } = [];
    public bool HasDailyQuotas => DailyQuotas.Count > 0;

    public ObservableCollection<CooldownRowViewModel> Cooldowns { get; } = [];
    public bool HasCooldowns => Cooldowns.Count > 0;

    /// <summary>Checked in the backup and sync panel to export or sync only some accounts.</summary>
    [ObservableProperty]
    private bool _isSelectedForSync;

    partial void OnIsSelectedForSyncChanged(bool value) => Owner.NotifySyncSelectionChanged();

    private static string OrHost(string? value) => string.IsNullOrEmpty(value) ? "跟随本机" : value;
}

/// <summary>
/// Accounts page (WebUI AccountsView): the account list with search and status filter, a side panel
/// with the details of the selected account (fingerprint, backend, quotas, cooldowns, maintenance),
/// Cookie import in direct or verified mode, and encrypted <c>.ais2vault</c> backup and sync to other
/// connected gateways.
/// </summary>
public sealed partial class AccountsViewModel : ModuleViewModelBase
{
    private const int OperationTimeoutMinutes = 10;

    private readonly List<AccountRowViewModel> _allAccounts = [];
    private FingerprintViewDto? _fingerprint;
    private QuotaStatusDto? _quotas;
    private bool _selectionGuard;
    private int _fingerprintRequest;

    public AccountsViewModel(UiAppContext context)
        : base(context, NavigationModule.Accounts, "账号")
    {
        FilterOptions = [new("all", "全部"), new("available", "可用"), new("unavailable", "不可用")];
        UpdateQuotaCountdown();
    }

    public ObservableCollection<AccountRowViewModel> Accounts { get; } = [];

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

    // ---- Side panel ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPanelOpen), nameof(IsDetailsOpen), nameof(IsImportOpen), nameof(IsTransferOpen), nameof(PanelTitle))]
    private AccountsPanel _panel;

    public bool IsPanelOpen => Panel != AccountsPanel.None;
    public bool IsDetailsOpen => Panel == AccountsPanel.Details;
    public bool IsImportOpen => Panel == AccountsPanel.Import;
    public bool IsTransferOpen => Panel == AccountsPanel.Transfer;

    public string PanelTitle => Panel switch
    {
        AccountsPanel.Details => "账号详情",
        AccountsPanel.Import => "导入账号",
        AccountsPanel.Transfer => "加密备份与同步",
        _ => string.Empty,
    };

    // ---- Import ----

    /// <summary>Verified import: the backend confirms the Google identity in a browser before saving.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportModeIndex), nameof(ImportDescription), nameof(ImportNameLabel), nameof(ImportSubmitText), nameof(ImportBusyText))]
    private bool _isVerifyImport;

    public IReadOnlyList<SegmentOption> ImportModes { get; } =
        [new SegmentOption("直接导入", "arrow_upload"), new SegmentOption("验证后导入", "shield")];

    public int ImportModeIndex
    {
        get => IsVerifyImport ? 1 : 0;
        set => IsVerifyImport = value == 1;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmitImport))]
    private string _importCookieText = string.Empty;

    [ObservableProperty]
    private string _importAccountName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImportAuthUserInvalid), nameof(CanSubmitImport))]
    private string _importAuthUser = string.Empty;

    [ObservableProperty]
    private string _importEmail = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmitImport), nameof(CanEditImport))]
    private bool _isImporting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportError))]
    private string _importError = string.Empty;

    public bool HasImportError => ImportError.Length > 0;
    public bool CanEditImport => !IsImporting;

    public bool IsImportAuthUserInvalid =>
        IsVerifyImport && ImportAuthUser.Trim().Length > 0 && !AuthUserPattern().IsMatch(ImportAuthUser.Trim());

    public bool CanSubmitImport => ImportCookieText.Trim().Length > 0 && !IsImporting && !IsImportAuthUserInvalid;

    public string ImportDescription => IsVerifyImport
        ? "后端会启动浏览器确认 Google 账号身份后再保存；重复导入会更新同一账号。未指定账号索引时依次探测 0–7，单个索引未登录会继续，连续三次失败后停止，最长可能需要数分钟。storage state 中的 localStorage 会被丢弃，仅保留 Cookie。"
        : "支持 Cookie 请求头、Netscape Cookie 文本、Cookie JSON、storage state 和凭据包。凭据保存在后端数据库，不会出现在列表中。";

    public string ImportNameLabel => IsVerifyImport ? "名称前缀（可选）" : "名称（可选）";
    public string ImportSubmitText => IsVerifyImport ? "验证并导入" : "导入";
    public string ImportBusyText => IsVerifyImport ? "正在启动浏览器验证身份，请稍候…" : "正在导入…";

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
    private string _timezoneWatermark = "跟随本机";

    [ObservableProperty]
    private string _localeWatermark = "跟随本机";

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
                return "请输入 IANA 时区名，例如 Asia/Shanghai";
            }

            string locale = FingerprintLocale.Trim();
            return locale.Length > 0 && !LocalePattern().IsMatch(locale)
                ? "请输入语言标签，例如 zh-CN、en-US"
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

    // ---- Backup and sync ----

    public ObservableCollection<string> SyncTargetGatewayIds { get; } = [];

    public ObservableCollection<SyncTargetOption> SyncTargets { get; } = [];

    [ObservableProperty]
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
                ? $"将处理全部 {_allAccounts.Count.ToString(CultureInfo.InvariantCulture)} 个账号；在列表中勾选账号可只处理所选账号。"
                : $"已选择 {selected.ToString(CultureInfo.InvariantCulture)} 个账号。";
        }
    }

    internal void NotifySyncSelectionChanged() => OnPropertyChanged(nameof(SyncSelectionText));

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnStatusFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedAccountChanged(AccountRowViewModel? oldValue, AccountRowViewModel? newValue)
    {
        if (_selectionGuard)
        {
            return;
        }

        if (newValue is null)
        {
            if (Panel == AccountsPanel.Details)
            {
                Panel = AccountsPanel.None;
            }

            return;
        }

        Panel = AccountsPanel.Details;
        if (oldValue?.Id != newValue.Id)
        {
            _ = LoadFingerprintAsync(newValue.Id);
        }
    }

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    public void UpdateQuotaCountdown(long? serverResetsAt = null)
    {
        if (serverResetsAt is > 0)
        {
            QuotaResetSummary = GatewayFormatters.QuotaResetText(serverResetsAt, NowSeconds());
            return;
        }

        DateTimeOffset now = Context.Time.GetUtcNow();
        PacificQuotaResetInfo info = PacificQuotaClock.ComputeResetInfo(now);
        QuotaResetSummary = $"太平洋时间零点重置，还有 {PacificQuotaClock.FormatCountdown(now)}（当日 {info.QuotaDayLength.TotalHours:0} 小时）";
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
    });

    private async Task LoadAsync(AcpSessionClient session)
    {
        Task<AccountsListResponse> list = session.ListAccountsAsync();
        Task quotas = LoadQuotasAsync(session, refresh: false);
        await Task.WhenAll(list, quotas).ConfigureAwait(false);
        AccountsListResponse result = list.Result;
        Context.Dispatcher.Post(() => ApplyAccounts(result));
    }

    private async Task LoadQuotasAsync(AcpSessionClient session, bool refresh)
    {
        try
        {
            QuotaStatusDto status = refresh
                ? await session.RefreshQuotasAsync().ConfigureAwait(false)
                : await session.GetQuotasStatusAsync().ConfigureAwait(false);
            ApplyQuotas(status, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The table keeps the saved quota data; the expander reports the failure.
            ApplyQuotas(_quotas, FormatException(ex));
        }
    }

    private void ApplyQuotas(QuotaStatusDto? status, string? error)
    {
        _quotas = status;
        QuotaProblemText = GatewayFormatters.QuotaProblem(status, error);
        QuotaSourceText = GatewayFormatters.QuotaSourceText(status);
        IsRefreshingQuotas = status?.Refreshing == true;
    }

    private void ApplyAccounts(AccountsListResponse list)
    {
        long now = NowSeconds();
        HashSet<string> checkedIds = _allAccounts.Where(static row => row.IsSelectedForSync).Select(static row => row.Id).ToHashSet(StringComparer.Ordinal);
        _allAccounts.Clear();
        int available = 0;
        // An absent list arrives as null (generated JSON metadata ignores initializers of init-only properties).
        foreach (AccountDto account in list.Accounts ?? [])
        {
            var row = new AccountRowViewModel(
                this,
                account,
                string.Equals(account.Id, list.PreferredAccountId, StringComparison.Ordinal),
                string.Equals(account.Id, list.ActiveGenerationAccountId, StringComparison.Ordinal),
                now);
            row.IsSelectedForSync = checkedIds.Contains(account.Id);
            available += row.IsAvailable ? 1 : 0;
            _allAccounts.Add(row);
        }

        FilterOptions[0].SetCount(_allAccounts.Count);
        FilterOptions[1].SetCount(available);
        FilterOptions[2].SetCount(_allAccounts.Count - available);
        HasAnyAccounts = _allAccounts.Count > 0;
        CanRotate = available > 0;
        UpdateQuotaCountdown(list.QuotaResetsAt);
        RefreshSyncTargets();
        ApplyFilter();
        NotifySyncSelectionChanged();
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
                SyncTargets.Add(new SyncTargetOption(entry.Profile.Id, entry.Profile.Name));
            }
        }

        HasSyncTargets = SyncTargets.Count > 0;
        if (SelectedSyncTargetGatewayId is null || !SyncTargetGatewayIds.Contains(SelectedSyncTargetGatewayId))
        {
            SelectedSyncTargetGatewayId = SyncTargetGatewayIds.FirstOrDefault();
        }

        OnPropertyChanged(nameof(SelectedSyncTarget));
    }

    /// <summary>Rebuilds the visible rows; the selection follows the selected account to its new row.</summary>
    private void ApplyFilter()
    {
        string query = SearchQuery.Trim();
        string? selectedId = SelectedAccount?.Id;
        AccountRowViewModel? reselected = null;

        _selectionGuard = true;
        try
        {
            Accounts.Clear();
            foreach (AccountRowViewModel row in _allAccounts)
            {
                if (!MatchesFilter(row) || !MatchesQuery(row, query))
                {
                    continue;
                }

                Accounts.Add(row);
                if (row.Id == selectedId)
                {
                    reselected = row;
                }
            }

            SelectedAccount = reselected;
        }
        finally
        {
            _selectionGuard = false;
        }

        HasVisibleAccounts = Accounts.Count > 0;
        if (selectedId is not null && reselected is null && Panel == AccountsPanel.Details)
        {
            // The selected account was deleted or filtered out.
            Panel = AccountsPanel.None;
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

    // ---- Panel ----

    [RelayCommand]
    private void OpenImport()
    {
        ResetImportForm();
        ShowPanel(AccountsPanel.Import);
    }

    /// <summary>Verified import prefilled with the account's index and email, which updates the same account.</summary>
    [RelayCommand]
    private void OpenReimport(AccountRowViewModel? item)
    {
        AccountRowViewModel? target = item ?? SelectedAccount;
        ResetImportForm();
        IsVerifyImport = true;
        if (target is not null)
        {
            ImportAuthUser = target.AuthUser;
            ImportEmail = target.Email;
        }

        ShowPanel(AccountsPanel.Import);
    }

    [RelayCommand]
    private void OpenTransfer() => ShowPanel(AccountsPanel.Transfer);

    [RelayCommand]
    private void ClosePanel()
    {
        if (IsImporting)
        {
            return;
        }

        ShowPanel(AccountsPanel.None);
    }

    /// <summary>Shows a panel other than the details, clearing the list selection without closing it.</summary>
    private void ShowPanel(AccountsPanel panel)
    {
        _selectionGuard = true;
        try
        {
            SelectedAccount = null;
        }
        finally
        {
            _selectionGuard = false;
        }

        Panel = panel;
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
                failed > 0 ? $"探测完成，{failed.ToString(CultureInfo.InvariantCulture)} 个账号未通过" : "全部账号身份已确认",
                string.Join("\n", outcomes.Where(static outcome => !outcome.Ready).Select(outcome => $"{LabelOf(outcome.AccountId)}：{outcome.Text}")));
            await RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Context.Notifications.Notify(NotificationSeverity.Error, "探测失败", FormatException(ex));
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
        Context.Notifications.Notify(NotificationSeverity.Success, "已切换首选账号", LabelOf(rotation.PreferredAccountId));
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
                $"全部账号使用 {label}",
                $"将所有账号的浏览器后端设为“{label}”，下次使用各账号时生效。")
            {
                PrimaryText = "切换",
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
        Context.Notifications.Notify(NotificationSeverity.Success, $"已将全部账号切换为 {label}", "下次使用各账号时生效。");
    });

    // ---- Account commands; a null item means the selected account ----

    [RelayCommand]
    public Task SelectActiveAccountAsync(AccountRowViewModel? item) => RunAccountAsync(item, async (session, target) =>
    {
        await session.SelectAccountAsync(target.Id).ConfigureAwait(false);
        return $"已将「{target.DisplayName}」设为首选账号";
    });

    [RelayCommand]
    public Task ToggleDisableAccountAsync(AccountRowViewModel? item) => RunAccountAsync(item, async (session, target) =>
    {
        await session.UpdateAccountAsync(new AccountUpdateRequest { Id = target.Id, Disabled = !target.Disabled })
            .ConfigureAwait(false);
        return target.Disabled ? "账号已启用" : "账号已禁用";
    });

    [RelayCommand]
    public Task ResetAccountAsync(AccountRowViewModel? item) => RunAccountAsync(item, async (session, target) =>
    {
        await session.ResetAccountAsync(target.Id).ConfigureAwait(false);
        return "已重置失败与禁用状态";
    });

    [RelayCommand]
    public Task ClearCooldownsAsync(AccountRowViewModel? item) => RunAccountAsync(item, async (session, target) =>
    {
        await session.ClearRotationCooldownsAsync(target.Id).ConfigureAwait(false);
        return "已清除全部冷却";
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
            $"已清除 {(cooldown.Model == "*" ? "全局" : cooldown.Model)} 冷却",
            string.Empty);
    });

    [RelayCommand]
    public Task ProbeAccountAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
        AcpSessionClient session = RequireSession();
        OperationDto operation = await WaitForOperationAsync(session, await session.ProbeAccountsAsync(target.Id).ConfigureAwait(false))
            .ConfigureAwait(false);
        List<ProbeOutcome> outcomes = ReadProbeOutcomes(operation.Result);
        ProbeOutcome? outcome = outcomes.FirstOrDefault(entry => entry.AccountId == target.Id) ?? outcomes.FirstOrDefault();
        if (outcome is { Ready: true })
        {
            Context.Notifications.Notify(NotificationSeverity.Success, "身份已确认", outcome.Email);
        }
        else
        {
            Context.Notifications.Notify(NotificationSeverity.Warning, "未能确认身份", outcome?.Text ?? "没有返回结果");
        }

        await LoadAsync(session).ConfigureAwait(false);
    });

    [RelayCommand]
    public Task RenameAccountAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest("重命名账号", "留空则显示邮箱或 ID。")
            {
                PrimaryText = "保存",
                Prompt = new DialogPrompt("名称", InitialText: target.Dto.Name ?? string.Empty),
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
        Context.Notifications.Notify(NotificationSeverity.Success, "名称已更新", string.Empty);
    });

    [RelayCommand]
    public Task DeleteAccountAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(
                "删除账号",
                $"将从数据库中永久删除「{target.DisplayName}」及其凭据。此操作无法撤销。")
            {
                PrimaryText = "删除",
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
        Context.Notifications.Notify(NotificationSeverity.Success, "账号已删除", target.DisplayName);
    });

    private Task RunAccountAsync(AccountRowViewModel? item, Func<AcpSessionClient, AccountRowViewModel, Task<string>> action) =>
        RunSafelyAsync(async () =>
        {
            AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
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

    private Task ReloadSelectedFingerprintAsync() =>
        SelectedAccount is { } selected ? LoadFingerprintAsync(selected.Id) : Task.CompletedTask;

    private void AdoptFingerprint(FingerprintViewDto view)
    {
        string backend = string.IsNullOrEmpty(view.Backend) ? "auto" : view.Backend;
        _fingerprint = view;
        FingerprintSeedText = view.Seed.ToString(CultureInfo.InvariantCulture);
        FingerprintIdentityText = $"{IdentityLabel(view.Identity)} · {PlatformLabel(view.Platform)}";
        FingerprintEffectiveText = $"{view.EffectiveTimezone} · {view.EffectiveLocale}";
        TimezoneWatermark = string.IsNullOrEmpty(view.HostTimezone) ? "跟随本机" : $"跟随本机（{view.HostTimezone}）";
        LocaleWatermark = string.IsNullOrEmpty(view.HostLocale) ? "跟随本机" : $"跟随本机（{view.HostLocale}）";
        BackendChoices = view.SpidermonkeyAvailable == true || backend == BackendChoice.SpiderMonkey.Key
            ? BackendChoice.All
            : [BackendChoice.Auto, BackendChoice.Camoufox];
        FingerprintBackend = backend;
        FingerprintTimezone = view.Timezone ?? string.Empty;
        FingerprintLocale = view.Locale ?? string.Empty;

        bool switched = backend == BackendChoice.Auto.Key && view.BackendSwitchedUntil is long until && until > NowSeconds();
        string effective = GatewayFormatters.BackendLabel(view.EffectiveBackend);
        BackendSwitchTitle = switched ? $"已临时切换至 {effective}" : string.Empty;
        BackendSwitchNotice = switched
            ? $"原后端重复返回 403，当前账号在 {GatewayFormatters.FormatTimestamp(view.BackendSwitchedUntil)} 前临时使用 {effective}。手动改选后端、清除冷却或重置账号会提前解除。"
            : string.Empty;
        HasFingerprint = true;
        OnPropertyChanged(nameof(IsFingerprintDirty));
        OnPropertyChanged(nameof(CanSaveFingerprint));
    }

    [RelayCommand]
    public Task SaveFingerprintAsync() => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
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
                switching ? "浏览器指纹与后端已保存" : "浏览器时区与语言已保存",
                "下次使用该账号时生效。");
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
        AccountRowViewModel target = SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
        DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(
                "重新生成指纹？",
                "Google 会把该账号视为在一台新设备上登录，可能触发额外的安全验证。此操作无法撤销。")
            {
                PrimaryText = "确认重新生成",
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
        Context.Notifications.Notify(NotificationSeverity.Success, "已生成新的浏览器指纹", "下次使用该账号时浏览器会以新指纹重启。");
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

    // ---- Import ----

    private void ResetImportForm()
    {
        IsVerifyImport = false;
        ImportCookieText = string.Empty;
        ImportAccountName = string.Empty;
        ImportAuthUser = string.Empty;
        ImportEmail = string.Empty;
        ImportError = string.Empty;
    }

    [RelayCommand]
    public async Task SubmitImportAsync()
    {
        string raw = ImportCookieText.Trim();
        if (raw.Length == 0 || IsImporting)
        {
            return;
        }

        if (IsImportAuthUserInvalid)
        {
            ImportError = "账号索引 authuser 应为一到两位数字。";
            return;
        }

        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            ImportError = "当前未连接网关。";
            return;
        }

        ImportError = string.Empty;
        IsImporting = true;
        try
        {
            string? name = string.IsNullOrWhiteSpace(ImportAccountName) ? null : ImportAccountName.Trim();
            JsonElement input = ParseCredentialInput(raw);
            if (IsVerifyImport)
            {
                // The server takes Cookie input or a storage state, never both.
                bool storageState = input.ValueKind == JsonValueKind.Object &&
                    (input.TryGetProperty("origins", out _) || input.TryGetProperty("cookies", out _));
                string authUser = ImportAuthUser.Trim();
                string email = ImportEmail.Trim();
                AccountProbeImportResponse result = await session.ProbeImportAccountAsync(new AccountProbeImportRequest
                {
                    StorageState = storageState ? input : null,
                    Cookies = storageState ? null : input,
                    AuthUser = authUser.Length > 0 ? authUser : null,
                    Email = email.Length > 0 ? email : null,
                    NamePrefix = name,
                }).ConfigureAwait(false);
                Context.Notifications.Notify(
                    NotificationSeverity.Success,
                    $"已验证并导入 {result.ImportedCount.ToString(CultureInfo.InvariantCulture)} 个账号",
                    GatewayFormatters.DescribeProbeImport(result));
            }
            else
            {
                AccountImportResponse result = await session.ImportAccountAsync(new AccountImportRequest { Input = input, Name = name })
                    .ConfigureAwait(false);
                Context.Notifications.Notify(
                    NotificationSeverity.Success,
                    $"已导入 {result.Imported.ToString(CultureInfo.InvariantCulture)} 个账号",
                    "建议随后执行一次账号探测以确认登录状态。");
            }

            IsImporting = false;
            Context.Dispatcher.Post(() =>
            {
                ResetImportForm();
                Panel = AccountsPanel.None;
            });
            await RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ImportError = FormatException(ex);
        }
        finally
        {
            IsImporting = false;
        }
    }

    [RelayCommand]
    public Task ImportCookieFromFileAsync() => RunSafelyAsync(async () =>
    {
        string? content = await Context.Files.OpenTextFileAsync("选择凭据文件", ["json", "txt"])
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        if (content.Length > 1024 * 1024)
        {
            ImportError = "文件超过 1 MiB。";
            return;
        }

        ImportCookieText = content;
    });

    /// <summary>JSON text becomes the JSON value; anything else (Cookie header, Netscape text) a JSON string.</summary>
    private static JsonElement ParseCredentialInput(string raw)
    {
        if (raw.StartsWith('[') || raw.StartsWith('{'))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(raw);
                return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                // Not JSON after all: send it as Cookie text.
            }
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStringValue(raw);
        }

        using JsonDocument text = JsonDocument.Parse(buffer.ToArray());
        return text.RootElement.Clone();
    }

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
                    "导出加密 .ais2vault",
                    "请输入至少 8 个字节的加密口令，导入时需要同一口令。",
                    "至少 8 个字节",
                    isSecret: true)
                .ConfigureAwait(false) ?? string.Empty;
        }

        if (System.Text.Encoding.UTF8.GetByteCount(passphrase) < VaultCrypto.MinPassphraseBytes)
        {
            throw new InvalidOperationException("加密口令长度至少需要 8 个字节。");
        }

        List<string> selectedIds = SelectedSyncIds();
        (byte[] vaultBytes, VaultExportResponse meta) = await Context.VaultSync.ExportBytesAsync(
                session,
                passphrase,
                selectedIds.Count > 0 ? selectedIds : null,
                VaultIncludeModels)
            .ConfigureAwait(false);

        bool saved = await Context.Files.SaveBytesAsync(
                "保存 .ais2vault 加密账号包",
                $"ais2api-accounts-{Context.Time.GetUtcNow():yyyyMMdd}.ais2vault",
                "ais2vault",
                vaultBytes)
            .ConfigureAwait(false);

        VaultPassphrase = string.Empty;
        if (saved)
        {
            Context.Notifications.Notify(
                NotificationSeverity.Success,
                "已导出 .ais2vault",
                $"已加密导出 {meta.AccountsExported} 个账号（{GatewayFormatters.FormatBytes((ulong)vaultBytes.Length)}）。");
        }
    });

    /// <summary>
    /// ACP-exclusive: Imports an encrypted <c>.ais2vault</c> v1 file preserving account seeds and identities.
    /// </summary>
    [RelayCommand]
    public Task ImportVaultFromFileAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = RequireSession();
        byte[]? vaultBytes = await Context.Files.OpenBinaryFileAsync("选择 .ais2vault 文件", ["ais2vault"])
            .ConfigureAwait(false);
        if (vaultBytes is null || vaultBytes.Length == 0)
        {
            return;
        }

        string passphrase = VaultPassphrase;
        if (string.IsNullOrEmpty(passphrase))
        {
            passphrase = await Context.Dialogs.PromptAsync(
                    "导入加密 .ais2vault",
                    "请输入该加密账号包的口令。",
                    "口令",
                    isSecret: true)
                .ConfigureAwait(false) ?? string.Empty;
        }

        VaultImportResponse imported = await Context.VaultSync.ImportBytesAsync(session, vaultBytes, passphrase)
            .ConfigureAwait(false);
        VaultPassphrase = string.Empty;
        await LoadAsync(session).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Success, "已导入 .ais2vault", $"已合并 {imported.Imported} 个账号。");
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
            throw new InvalidOperationException("请先在工作区连接另一个网关。");
        }

        GatewayWorkspaceEntry? targetEntry = Context.Workspace.GetGateway(SelectedSyncTargetGatewayId);
        AcpSessionClient? target = targetEntry?.Session;
        if (target is null || target.State != AcpConnectionState.Connected)
        {
            throw new InvalidOperationException($"目标网关“{targetEntry?.Profile.Name ?? SelectedSyncTargetGatewayId}”未连接。");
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
            "账号同步完成",
            $"已加密同步 {result.AccountsImported} 个账号到“{targetEntry!.Profile.Name}”，凭据不落盘。");
    });

    private List<string> SelectedSyncIds() =>
        _allAccounts.Where(static row => row.IsSelectedForSync).Select(static row => row.Id).ToList();

    // ---- Helpers ----

    private AcpSessionClient RequireSession() =>
        GetConnectedSession() ?? throw new InvalidOperationException("当前未连接网关。");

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
                throw new TimeoutException("等待后台任务超时。");
            }

            await Task.Delay(delay, Context.Time).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 1.4, 2500));
            operation = await session.GetOperationAsync(operation.OperationId).ConfigureAwait(false);
        }

        if (operation.Status == "failed")
        {
            throw new InvalidOperationException(
                string.IsNullOrEmpty(operation.Error?.Message) ? "后台任务失败。" : operation.Error.Message);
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
            return message.Length > 0 ? message : code.Length > 0 ? code : "探测失败";
        }

        if (ReadTrue(entry, "login"))
        {
            return "需要重新登录（Cookie 已失效）";
        }

        if (ReadTrue(entry, "regionBlocked"))
        {
            return "当前地区无法使用 AI Studio";
        }

        if (ReadTrue(entry, "identityAmbiguous"))
        {
            return "页面上存在多个账号，无法确定身份";
        }

        return status == "ready" ? $"已确认：{email}" : "身份未确认（页面尚未加载出邮箱）";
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

    [GeneratedRegex(@"^\d{1,2}$")]
    private static partial Regex AuthUserPattern();
}
