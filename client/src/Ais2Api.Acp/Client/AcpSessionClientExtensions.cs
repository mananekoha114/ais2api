// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;

namespace Ais2Api.Acp.Client;

/// <summary>
/// Strongly-typed, reflection-free RPC helpers over <see cref="AcpSessionClient"/>.
/// </summary>
public static class AcpSessionClientExtensions
{
    public static Task<StatusDto> GetStatusAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.DomainStatus, AcpJsonContext.Default.StatusDto, ct);

    public static Task<VersionDto> GetVersionAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.DomainVersion, AcpJsonContext.Default.VersionDto, ct);

    public static Task<CapabilitiesDto> GetCapabilitiesAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.DomainCapabilities, AcpJsonContext.Default.CapabilitiesDto, ct);

    public static Task<ChangePasswordResponse> ChangePasswordAsync(
        this AcpSessionClient client,
        string newPassword,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AuthChangePassword,
            new ChangePasswordRequest { Password = newPassword },
            AcpJsonContext.Default.ChangePasswordRequest,
            AcpJsonContext.Default.ChangePasswordResponse,
            ct);

    public static Task<ServiceStopResponse> StopServiceAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.ServiceStop, AcpJsonContext.Default.ServiceStopResponse, ct);

    public static Task<AccountsListResponse> ListAccountsAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.AccountsList, AcpJsonContext.Default.AccountsListResponse, ct);

    public static Task<RotationDto> GetActiveRotationAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.AccountsActive, AcpJsonContext.Default.RotationDto, ct);

    public static Task<AccountImportResponse> ImportAccountAsync(
        this AcpSessionClient client,
        AccountImportRequest request,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsImport,
            request,
            AcpJsonContext.Default.AccountImportRequest,
            AcpJsonContext.Default.AccountImportResponse,
            ct);

    /// <summary>Verifies the Google identity in a browser before saving; answers when the import finishes.</summary>
    public static Task<AccountProbeImportResponse> ProbeImportAccountAsync(
        this AcpSessionClient client,
        AccountProbeImportRequest request,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsProbeImport,
            request,
            AcpJsonContext.Default.AccountProbeImportRequest,
            AcpJsonContext.Default.AccountProbeImportResponse,
            ct);

    public static Task<AccountDto> UpdateAccountAsync(
        this AcpSessionClient client,
        AccountUpdateRequest request,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsUpdate,
            request,
            AcpJsonContext.Default.AccountUpdateRequest,
            AcpJsonContext.Default.AccountDto,
            ct);

    public static Task<RotationDto> SelectAccountAsync(
        this AcpSessionClient client,
        string accountId,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsSelect,
            new AccountIdRequest { Id = accountId },
            AcpJsonContext.Default.AccountIdRequest,
            AcpJsonContext.Default.RotationDto,
            ct);

    public static Task<AccountDto> ResetAccountAsync(
        this AcpSessionClient client,
        string accountId,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsReset,
            new AccountIdRequest { Id = accountId },
            AcpJsonContext.Default.AccountIdRequest,
            AcpJsonContext.Default.AccountDto,
            ct);

    public static Task<JsonElement> DeleteAccountAsync(
        this AcpSessionClient client,
        string accountId,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsDelete,
            new AccountIdRequest { Id = accountId },
            AcpJsonContext.Default.AccountIdRequest,
            AcpJsonContext.Default.JsonElement,
            ct);

    public static Task<OperationDto> ProbeAccountsAsync(
        this AcpSessionClient client,
        string? accountId = null,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsProbe,
            new AccountOptionalIdRequest { Id = accountId },
            AcpJsonContext.Default.AccountOptionalIdRequest,
            AcpJsonContext.Default.OperationDto,
            ct);

    public static Task<FingerprintViewDto> GetAccountFingerprintAsync(
        this AcpSessionClient client,
        string accountId,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsFingerprint,
            new AccountIdRequest { Id = accountId },
            AcpJsonContext.Default.AccountIdRequest,
            AcpJsonContext.Default.FingerprintViewDto,
            ct);

    public static Task<FingerprintViewDto> UpdateAccountFingerprintAsync(
        this AcpSessionClient client,
        FingerprintUpdateRequest request,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsFingerprintUpdate,
            request,
            AcpJsonContext.Default.FingerprintUpdateRequest,
            AcpJsonContext.Default.FingerprintViewDto,
            ct);

    public static Task<FingerprintViewDto> RegenerateAccountFingerprintAsync(
        this AcpSessionClient client,
        string accountId,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsFingerprintRegenerate,
            new AccountIdRequest { Id = accountId },
            AcpJsonContext.Default.AccountIdRequest,
            AcpJsonContext.Default.FingerprintViewDto,
            ct);

    public static Task<JsonElement> SetAllAccountsBackendAsync(
        this AcpSessionClient client,
        string backend,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.AccountsBackendAll,
            new AccountsBackendAllRequest { Backend = backend },
            AcpJsonContext.Default.AccountsBackendAllRequest,
            AcpJsonContext.Default.JsonElement,
            ct);

    public static Task<RotationDto> RotateNextAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.RotationNext, AcpJsonContext.Default.RotationDto, ct);

    public static Task<RotationDto> ClearRotationCooldownsAsync(
        this AcpSessionClient client,
        string? accountId = null,
        string? model = null,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.RotationClear,
            new RotationClearRequest { Id = accountId, Model = model },
            AcpJsonContext.Default.RotationClearRequest,
            AcpJsonContext.Default.RotationDto,
            ct);

    public static Task<ModelCatalogDto> GetModelCatalogAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.ModelsCatalog, AcpJsonContext.Default.ModelCatalogDto, ct);

    public static Task<OperationDto> DiscoverModelsAsync(
        this AcpSessionClient client,
        string? accountId = null,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.ModelsDiscover,
            new AccountOptionalIdRequest { Id = accountId },
            AcpJsonContext.Default.AccountOptionalIdRequest,
            AcpJsonContext.Default.OperationDto,
            ct);

    public static Task<OperationDto> GetOperationAsync(
        this AcpSessionClient client,
        string operationId,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.OperationsGet,
            new AccountIdRequest { Id = operationId },
            AcpJsonContext.Default.AccountIdRequest,
            AcpJsonContext.Default.OperationDto,
            ct);

    public static Task<KeyListDto> ListKeysAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.KeysList, AcpJsonContext.Default.KeyListDto, ct);

    public static Task<KeyCreatedDto> CreateKeyAsync(
        this AcpSessionClient client,
        string name,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.KeysCreate,
            new KeyCreateRequest { Name = name },
            AcpJsonContext.Default.KeyCreateRequest,
            AcpJsonContext.Default.KeyCreatedDto,
            ct);

    public static Task<KeyDto> RenameKeyAsync(
        this AcpSessionClient client,
        string id,
        string name,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.KeysRename,
            new KeyRenameRequest { Id = id, Name = name },
            AcpJsonContext.Default.KeyRenameRequest,
            AcpJsonContext.Default.KeyDto,
            ct);

    public static Task<JsonElement> RevokeKeyAsync(
        this AcpSessionClient client,
        string id,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.KeysRevoke,
            new AccountIdRequest { Id = id },
            AcpJsonContext.Default.AccountIdRequest,
            AcpJsonContext.Default.JsonElement,
            ct);

    public static Task<UsageSummaryDto> GetUsageSummaryAsync(
        this AcpSessionClient client,
        UsageSummaryQuery? query = null,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.UsageSummary,
            query,
            query is null ? null : AcpJsonContext.Default.UsageSummaryQuery,
            AcpJsonContext.Default.UsageSummaryDto,
            ct);

    /// <summary>Usage of terminal requests in UTC-aligned buckets, for the trend chart.</summary>
    public static Task<UsageTimeseriesDto> GetUsageTimeseriesAsync(
        this AcpSessionClient client,
        UsageTimeseriesQuery query,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.UsageTimeseries,
            query,
            AcpJsonContext.Default.UsageTimeseriesQuery,
            AcpJsonContext.Default.UsageTimeseriesDto,
            ct);

    public static Task<RequestPageDto> GetUsageRequestsAsync(
        this AcpSessionClient client,
        UsageRequestsQuery? query = null,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.UsageRequests,
            query,
            query is null ? null : AcpJsonContext.Default.UsageRequestsQuery,
            AcpJsonContext.Default.RequestPageDto,
            ct);

    public static Task<RequestDetailDto> GetUsageRequestDetailAsync(
        this AcpSessionClient client,
        string requestId,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.UsageRequest,
            new UsageRequestIdQuery { Id = requestId },
            AcpJsonContext.Default.UsageRequestIdQuery,
            AcpJsonContext.Default.RequestDetailDto,
            ct);

    public static Task<JsonElement> ResetStatsAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.StatsReset, AcpJsonContext.Default.JsonElement, ct);

    public static Task<PriceStatusDto> GetPricingStatusAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.PricingStatus, AcpJsonContext.Default.PriceStatusDto, ct);

    public static Task<PriceStatusDto> RefreshPricingAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.PricingRefresh, AcpJsonContext.Default.PriceStatusDto, ct);

    public static Task<QuotaStatusDto> GetQuotasStatusAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.QuotasStatus, AcpJsonContext.Default.QuotaStatusDto, ct);

    public static Task<QuotaStatusDto> RefreshQuotasAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.QuotasRefresh, AcpJsonContext.Default.QuotaStatusDto, ct);

    public static Task<LogSourcesResponse> GetLogSourcesAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.LogsSources, AcpJsonContext.Default.LogSourcesResponse, ct);

    public static Task<JsonElement> ReadLogsAsync(
        this AcpSessionClient client,
        LogsReadRequest request,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.LogsRead,
            request,
            AcpJsonContext.Default.LogsReadRequest,
            AcpJsonContext.Default.JsonElement,
            ct);

    public static Task<AcpStreamCall> TailLogsAsync(
        this AcpSessionClient client,
        LogsTailRequest? request = null,
        CancellationToken ct = default) =>
        client.OpenStreamAsync(
            AcpMethods.LogsTail,
            request ?? new LogsTailRequest(),
            AcpJsonContext.Default.LogsTailRequest,
            ct);

    public static Task<ConfigViewDto> GetConfigAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.ConfigGet, AcpJsonContext.Default.ConfigViewDto, ct);

    public static Task<JsonElement> ValidateConfigAsync(
        this AcpSessionClient client,
        JsonElement patch,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.ConfigValidate,
            new ConfigValidateRequest { Patch = patch },
            AcpJsonContext.Default.ConfigValidateRequest,
            AcpJsonContext.Default.JsonElement,
            ct);

    public static Task<ConfigSavedDto> PatchConfigAsync(
        this AcpSessionClient client,
        JsonElement patch,
        bool? confirmRemoteLockout = null,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.ConfigPatch,
            new ConfigPatchRequest { Patch = patch, ConfirmRemoteLockout = confirmRemoteLockout },
            AcpJsonContext.Default.ConfigPatchRequest,
            AcpJsonContext.Default.ConfigSavedDto,
            ct);

    public static Task<JsonElement> ReloadConfigAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.ConfigReload, AcpJsonContext.Default.JsonElement, ct);

    public static Task<DiagnosticsSummaryDto> GetDiagnosticsSummaryAsync(
        this AcpSessionClient client,
        CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.DiagnosticsSummary, AcpJsonContext.Default.DiagnosticsSummaryDto, ct);

    public static Task<JsonElement> ExportDiagnosticsAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.DiagnosticsExport, AcpJsonContext.Default.JsonElement, ct);

    public static Task<DebugLoggingStateDto> GetDebugLoggingAsync(
        this AcpSessionClient client,
        CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.DiagnosticsDebugLogging, AcpJsonContext.Default.DebugLoggingStateDto, ct);

    public static Task<DebugLoggingStateDto> SetDebugLoggingAsync(
        this AcpSessionClient client,
        DebugLoggingRequest request,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.DiagnosticsDebugLogging,
            request,
            AcpJsonContext.Default.DebugLoggingRequest,
            AcpJsonContext.Default.DebugLoggingStateDto,
            ct);

    public static readonly TimeSpan DefaultSingleProxyCheckTimeout = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan DefaultFullProxyCheckTimeout = TimeSpan.FromSeconds(1020);

    public static Task<ProxyPoolStatusDto> GetProxyPoolStatusAsync(
        this AcpSessionClient client,
        CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.ProxiesStatus, AcpJsonContext.Default.ProxyPoolStatusDto, ct);

    public static Task<ProxyPoolStatusDto> CheckProxiesAsync(
        this AcpSessionClient client,
        string? proxyId = null,
        CancellationToken ct = default,
        TimeSpan? timeout = null)
    {
        TimeSpan effectiveTimeout = timeout ?? (string.IsNullOrEmpty(proxyId)
            ? DefaultFullProxyCheckTimeout
            : DefaultSingleProxyCheckTimeout);
        return string.IsNullOrEmpty(proxyId)
            ? client.CallAsync(AcpMethods.ProxiesCheck, AcpJsonContext.Default.ProxyPoolStatusDto, ct, effectiveTimeout)
            : client.CallAsync(
                AcpMethods.ProxiesCheck,
                new ProxyCheckRequest { ProxyId = proxyId },
                AcpJsonContext.Default.ProxyCheckRequest,
                AcpJsonContext.Default.ProxyPoolStatusDto,
                ct,
                effectiveTimeout);
    }

    public static Task<QueueSnapshotDto> GetQueueSnapshotAsync(this AcpSessionClient client, CancellationToken ct = default) =>
        client.CallAsync(AcpMethods.QueueSnapshot, AcpJsonContext.Default.QueueSnapshotDto, ct);

    public static Task<QueueCancelResponse> CancelQueueRequestAsync(
        this AcpSessionClient client,
        string requestId,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.QueueCancel,
            new QueueCancelRequest { RequestId = requestId },
            AcpJsonContext.Default.QueueCancelRequest,
            AcpJsonContext.Default.QueueCancelResponse,
            ct);

    public static Task<QueueDrainResponse> DrainQueueAsync(
        this AcpSessionClient client,
        bool includeActive = false,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.QueueDrain,
            new QueueDrainRequest { IncludeActive = includeActive },
            AcpJsonContext.Default.QueueDrainRequest,
            AcpJsonContext.Default.QueueDrainResponse,
            ct);

    public static Task<VaultExportResponse> ExportVaultInlineAsync(
        this AcpSessionClient client,
        VaultExportRequest request,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.VaultExport,
            request with { Inline = true },
            AcpJsonContext.Default.VaultExportRequest,
            AcpJsonContext.Default.VaultExportResponse,
            ct);

    public static Task<AcpStreamCall> ExportVaultStreamAsync(
        this AcpSessionClient client,
        VaultExportRequest request,
        CancellationToken ct = default) =>
        client.OpenStreamAsync(
            AcpMethods.VaultExport,
            request with { Inline = false },
            AcpJsonContext.Default.VaultExportRequest,
            ct);

    public static Task<VaultImportResponse> ImportVaultAsync(
        this AcpSessionClient client,
        VaultImportRequest request,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.VaultImport,
            request,
            AcpJsonContext.Default.VaultImportRequest,
            AcpJsonContext.Default.VaultImportResponse,
            ct);

    public static Task<BrowserRecycleResponse> RecycleBrowserAsync(
        this AcpSessionClient client,
        bool force = false,
        CancellationToken ct = default) =>
        client.CallAsync(
            AcpMethods.BrowserRecycle,
            new BrowserRecycleRequest { Force = force },
            AcpJsonContext.Default.BrowserRecycleRequest,
            AcpJsonContext.Default.BrowserRecycleResponse,
            ct);
}
