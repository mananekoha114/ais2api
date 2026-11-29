// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record DailyQuotaRowViewModel(
    string Model,
    string RequestsCell,
    string TokensCell,
    bool Exhausted);

public sealed partial class AccountRowViewModel : ObservableObject
{
    public AccountRowViewModel(AccountDto dto, bool isPreferred, bool isActiveGeneration)
    {
        Dto = dto;
        Id = dto.Id;
        DisplayName = GatewayFormatters.AccountLabel(dto, dto.Id);
        Email = dto.Email ?? string.Empty;
        Disabled = dto.Disabled;
        IsPreferred = isPreferred;
        IsActiveGeneration = isActiveGeneration;

        AccountStateDisplay state = GatewayFormatters.GetAccountState(dto);
        StateText = state.Text;
        StateTone = state.Tone;
        IsAvailable = state.Available;

        TierBadgeDisplay tier = GatewayFormatters.GetTierBadge(dto);
        TierText = tier.Text;
        TierTitle = tier.Title;

        AccountBackendSummary backend = GatewayFormatters.GetAccountBackendSummary(dto);
        BackendText = backend.Text;
        BackendTitle = backend.Title;

        if (dto.DailyUsage is not null)
        {
            foreach (DailyUsageDto row in dto.DailyUsage)
            {
                DailyQuotas.Add(new DailyQuotaRowViewModel(
                    GatewayFormatters.ModelId(row.Model),
                    GatewayFormatters.QuotaRequestsCell(row.Requests, row.RequestLimit),
                    GatewayFormatters.QuotaTokensCell(row.Tokens, row.TokenLimit),
                    row.Exhausted));
            }
        }
    }

    public AccountDto Dto { get; }
    public string Id { get; }
    public string DisplayName { get; }
    public string Email { get; }
    public bool Disabled { get; }
    public bool IsPreferred { get; }
    public bool IsActiveGeneration { get; }
    public string StateText { get; }
    public SemanticTone StateTone { get; }
    public bool IsAvailable { get; }
    public string TierText { get; }
    public string TierTitle { get; }
    public string BackendText { get; }
    public string BackendTitle { get; }

    [ObservableProperty]
    private bool _isSelectedForSync;

    [ObservableProperty]
    private bool _isQuotaExpanded;

    public ObservableCollection<DailyQuotaRowViewModel> DailyQuotas { get; } = [];
    public bool HasDailyQuotas => DailyQuotas.Count > 0;
}

/// <summary>
/// Module 3: Account pool, Pacific daily quotas, fingerprint/backend controls, Cookie import,
/// <c>.ais2vault</c> encrypted export/import, and cross-gateway one-click account sync.
/// </summary>
public sealed partial class AccountsViewModel : ModuleViewModelBase
{
    private readonly List<AccountRowViewModel> _allAccounts = [];

    public AccountsViewModel(UiAppContext context)
        : base(context, NavigationModule.Accounts, "账号池")
    {
        UpdateQuotaCountdown();
    }

    public ObservableCollection<AccountRowViewModel> Accounts { get; } = [];
    public ObservableCollection<string> SyncTargetGatewayIds { get; } = [];

    [ObservableProperty]
    private AccountRowViewModel? _selectedAccount;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _statusFilter = "all";

    [ObservableProperty]
    private string _quotaResetSummary = string.Empty;

    [ObservableProperty]
    private string _importCookieText = string.Empty;

    [ObservableProperty]
    private string _importAccountName = string.Empty;

    [ObservableProperty]
    private bool _probeOnImport = true;

    [ObservableProperty]
    private string _fingerprintTimezone = string.Empty;

    [ObservableProperty]
    private string _fingerprintLocale = string.Empty;

    [ObservableProperty]
    private string _fingerprintBackend = "auto";

    [ObservableProperty]
    private string _vaultPassphrase = string.Empty;

    [ObservableProperty]
    private bool _vaultIncludeModels = true;

    [ObservableProperty]
    private string? _selectedSyncTargetGatewayId;

    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnStatusFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedAccountChanged(AccountRowViewModel? value)
    {
        if (value is null)
        {
            return;
        }

        FingerprintTimezone = value.Dto.Fingerprint?.Timezone ?? string.Empty;
        FingerprintLocale = value.Dto.Fingerprint?.Locale ?? string.Empty;
        FingerprintBackend = string.IsNullOrEmpty(value.Dto.Backend) ? "auto" : value.Dto.Backend;
    }

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    public void UpdateQuotaCountdown(long? serverResetsAt = null)
    {
        if (serverResetsAt is > 0)
        {
            QuotaResetSummary = GatewayFormatters.QuotaResetText(serverResetsAt);
            return;
        }

        PacificQuotaResetInfo info = PacificQuotaClock.ComputeResetInfo(DateTimeOffset.UtcNow);
        QuotaResetSummary = $"太平洋每日额度重置倒计时：{PacificQuotaClock.FormatCountdown(DateTimeOffset.UtcNow)}（当日时长 {info.QuotaDayLength.TotalHours:0} 小时）";
    }

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        AccountsListResponse list = await session.ListAccountsAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() =>
        {
            _allAccounts.Clear();
            foreach (AccountDto acc in list.Accounts)
            {
                bool preferred = string.Equals(acc.Id, list.PreferredAccountId, StringComparison.Ordinal);
                bool activeGen = string.Equals(acc.Id, list.ActiveGenerationAccountId, StringComparison.Ordinal);
                _allAccounts.Add(new AccountRowViewModel(acc, preferred, activeGen));
            }

            UpdateQuotaCountdown(list.QuotaResetsAt);
            RefreshSyncTargets();
            ApplyFilter();
        });
    });

    public void RefreshSyncTargets()
    {
        string? activeId = Context.Workspace.ActiveGatewayId;
        SyncTargetGatewayIds.Clear();
        foreach (GatewayWorkspaceEntry entry in Context.Workspace.GetGateways())
        {
            if (!string.Equals(entry.Profile.Id, activeId, StringComparison.Ordinal) &&
                entry.ConnectionState == AcpConnectionState.Connected)
            {
                SyncTargetGatewayIds.Add(entry.Profile.Id);
            }
        }

        if (SelectedSyncTargetGatewayId is null || !SyncTargetGatewayIds.Contains(SelectedSyncTargetGatewayId))
        {
            SelectedSyncTargetGatewayId = SyncTargetGatewayIds.FirstOrDefault();
        }
    }

    private void ApplyFilter()
    {
        string query = SearchQuery.Trim();
        string? previousId = SelectedAccount?.Id;
        Accounts.Clear();

        foreach (AccountRowViewModel row in _allAccounts)
        {
            if (StatusFilter == "available" && !row.IsAvailable) continue;
            if (StatusFilter == "disabled" && !row.Disabled) continue;
            if (StatusFilter == "cooling" && (row.Disabled || row.IsAvailable)) continue;

            if (!string.IsNullOrEmpty(query) &&
                !row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.Email.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.Id.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.TierText.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Accounts.Add(row);
        }

        SelectedAccount = (previousId is not null
            ? Accounts.FirstOrDefault(a => string.Equals(a.Id, previousId, StringComparison.Ordinal))
            : null) ?? Accounts.FirstOrDefault();
    }

    [RelayCommand]
    public Task SelectActiveAccountAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.SelectAccountAsync(target.Id).ConfigureAwait(false);
        await RefreshCoreAsync(session).ConfigureAwait(false);
    }, "已切换优先账号");

    [RelayCommand]
    public Task RotateNextAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.RotateNextAsync().ConfigureAwait(false);
        await RefreshCoreAsync(session).ConfigureAwait(false);
    }, "已轮换到下一个可用账号");

    [RelayCommand]
    public Task ClearCooldownsAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.ClearRotationCooldownsAsync(item?.Id ?? SelectedAccount?.Id).ConfigureAwait(false);
        await RefreshCoreAsync(session).ConfigureAwait(false);
    }, "已清除账号冷却");

    [RelayCommand]
    public Task ToggleDisableAccountAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.UpdateAccountAsync(new AccountUpdateRequest { Id = target.Id, Disabled = !target.Disabled })
            .ConfigureAwait(false);
        await RefreshCoreAsync(session).ConfigureAwait(false);
    }, "已更新账号启用状态");

    [RelayCommand]
    public Task DeleteAccountAsync(AccountRowViewModel? item) => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = item ?? SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
        bool confirmed = await Context.Dialogs.ConfirmAsync(
                "删除账号",
                $"确定要删除账号 {target.DisplayName} 吗？该操作不可撤销。",
                "删除")
            .ConfigureAwait(false);
        if (!confirmed)
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.DeleteAccountAsync(target.Id).ConfigureAwait(false);
        await RefreshCoreAsync(session).ConfigureAwait(false);
    }, "账号已删除");

    [RelayCommand]
    public Task UpdateFingerprintAsync() => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.UpdateAccountFingerprintAsync(new FingerprintUpdateRequest
        {
            Id = target.Id,
            Timezone = FingerprintTimezone.Trim(),
            Locale = FingerprintLocale.Trim(),
            Backend = FingerprintBackend,
        }).ConfigureAwait(false);
        await RefreshCoreAsync(session).ConfigureAwait(false);
    }, "指纹与后端设置已更新");

    [RelayCommand]
    public Task RegenerateFingerprintAsync() => RunSafelyAsync(async () =>
    {
        AccountRowViewModel target = SelectedAccount ?? throw new InvalidOperationException("请先选择账号。");
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.RegenerateAccountFingerprintAsync(target.Id).ConfigureAwait(false);
        await RefreshCoreAsync(session).ConfigureAwait(false);
    }, "已重新生成浏览器指纹");

    [RelayCommand]
    public Task SetAllAccountsBackendAsync(string backend) => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.SetAllAccountsBackendAsync(backend).ConfigureAwait(false);
        await RefreshCoreAsync(session).ConfigureAwait(false);
    }, $"已将全部账号切换为 {GatewayFormatters.BackendLabel(backend)}");

    [RelayCommand]
    public Task ImportCookieFromTextAsync() => RunSafelyAsync(async () =>
    {
        string raw = ImportCookieText.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            throw new InvalidOperationException("请粘贴 Cookie JSON 或 Netscape 格式内容。");
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        JsonElement input = ParseCookieInputElement(raw);
        var req = new AccountImportRequest
        {
            Input = input,
            Name = string.IsNullOrWhiteSpace(ImportAccountName) ? null : ImportAccountName.Trim(),
        };

        if (ProbeOnImport)
        {
            await session.ProbeImportAccountAsync(req).ConfigureAwait(false);
        }
        else
        {
            await session.ImportAccountAsync(req).ConfigureAwait(false);
        }

        ImportCookieText = string.Empty;
        ImportAccountName = string.Empty;
        await RefreshCoreAsync(session).ConfigureAwait(false);
    }, "Cookie 导入请求已提交");

    [RelayCommand]
    public Task ImportCookieFromFileAsync() => RunSafelyAsync(async () =>
    {
        string? content = await Context.Files.OpenTextFileAsync("选择 Cookie 文件", ["json", "txt"])
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        ImportCookieText = content;
    });

    /// <summary>
    /// ACP-exclusive: Exports selected (or all) accounts to an encrypted <c>.ais2vault</c> v1 file.
    /// </summary>
    [RelayCommand]
    public Task ExportVaultToFileAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        string passphrase = VaultPassphrase;
        if (string.IsNullOrEmpty(passphrase))
        {
            passphrase = await Context.Dialogs.PromptAsync(
                    "导出加密 .ais2vault",
                    "请输入至少 8 字节的加密口令（用于 PBKDF2-HMAC-SHA256 + AES-256-GCM 加密）：",
                    "至少 8 位口令",
                    isSecret: true)
                .ConfigureAwait(false) ?? string.Empty;
        }

        if (System.Text.Encoding.UTF8.GetByteCount(passphrase) < VaultCrypto.MinPassphraseBytes)
        {
            throw new InvalidOperationException("加密口令长度至少需要 8 字节。");
        }

        List<string> selectedIds = _allAccounts.Where(static a => a.IsSelectedForSync).Select(static a => a.Id).ToList();
        (byte[] vaultBytes, VaultExportResponse meta) = await Context.VaultSync.ExportBytesAsync(
                session,
                passphrase,
                selectedIds.Count > 0 ? selectedIds : null,
                VaultIncludeModels)
            .ConfigureAwait(false);

        bool saved = await Context.Files.SaveBytesAsync(
                "保存 .ais2vault 加密账号包",
                $"ais2api-accounts-{DateTimeOffset.UtcNow:yyyyMMdd}.ais2vault",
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
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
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
                    "请输入该加密账号包的解密口令：",
                    "输入口令",
                    isSecret: true)
                .ConfigureAwait(false) ?? string.Empty;
        }

        VaultImportResponse imported = await Context.VaultSync.ImportBytesAsync(session, vaultBytes, passphrase)
            .ConfigureAwait(false);
        VaultPassphrase = string.Empty;
        await RefreshCoreAsync(session).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Success, "已导入 .ais2vault", $"成功合并 {imported.Imported} 个账号。");
    });

    /// <summary>
    /// ACP-exclusive: One-click in-memory encrypted sync of selected (or all) accounts to another connected gateway.
    /// </summary>
    [RelayCommand]
    public Task SyncAccountsToTargetGatewayAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient source = GetConnectedSession() ?? throw new InvalidOperationException("当前网关未连接。");
        if (string.IsNullOrWhiteSpace(SelectedSyncTargetGatewayId))
        {
            throw new InvalidOperationException("请先在工作区连接另一个目标网关实例。");
        }

        GatewayWorkspaceEntry? targetEntry = Context.Workspace.GetGateway(SelectedSyncTargetGatewayId);
        AcpSessionClient? target = targetEntry?.Session;
        if (target is null || target.State != AcpConnectionState.Connected)
        {
            throw new InvalidOperationException($"目标网关 '{SelectedSyncTargetGatewayId}' 未处于已连接状态。");
        }

        List<string> selectedIds = _allAccounts.Where(static a => a.IsSelectedForSync).Select(static a => a.Id).ToList();
        VaultSyncResult result = await Context.VaultSync.SyncBetweenGatewaysAsync(
                source,
                target,
                selectedIds.Count > 0 ? selectedIds : null,
                VaultIncludeModels)
            .ConfigureAwait(false);

        Context.Notifications.Notify(
            NotificationSeverity.Success,
            "跨网关直推同步完成",
            $"已安全加密同步 {result.AccountsImported} 个账号至 {targetEntry!.Profile.Name}（全程零明文落盘）。");
    });

    private async Task RefreshCoreAsync(AcpSessionClient session)
    {
        AccountsListResponse list = await session.ListAccountsAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() =>
        {
            _allAccounts.Clear();
            foreach (AccountDto acc in list.Accounts)
            {
                bool preferred = string.Equals(acc.Id, list.PreferredAccountId, StringComparison.Ordinal);
                bool activeGen = string.Equals(acc.Id, list.ActiveGenerationAccountId, StringComparison.Ordinal);
                _allAccounts.Add(new AccountRowViewModel(acc, preferred, activeGen));
            }

            UpdateQuotaCountdown(list.QuotaResetsAt);
            RefreshSyncTargets();
            ApplyFilter();
        });
    }

    private static JsonElement ParseCookieInputElement(string raw)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                writer.WriteStringValue(raw);
            }

            using JsonDocument strDoc = JsonDocument.Parse(ms.ToArray());
            return strDoc.RootElement.Clone();
        }
    }
}
