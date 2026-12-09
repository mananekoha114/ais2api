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
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record ModelRowViewModel(
    string StrippedId,
    string RawName,
    string DisplayName,
    string Source,
    string InputLimitText,
    string OutputLimitText,
    string MethodsText)
{
    public string LimitsText => Tr.ModelLimits(InputLimitText, OutputLimitText);
}

public sealed record ModelAliasRowViewModel(string Alias, string Target);

/// <summary>
/// Module 4: Model catalog, alias mappings, stripped ID copy, and zero-polling
/// real-time model discovery via <c>operation.progress</c> push events.
/// </summary>
public sealed partial class ModelsViewModel : ModuleViewModelBase, IRefreshable
{
    private readonly List<ModelRowViewModel> _allModels = [];
    private ModelCatalogDto? _catalog;

    public ModelsViewModel(UiAppContext context)
        : base(context, NavigationModule.Models)
    {
    }

    public override string Title => Tr.ModelsTitle;

    protected override void OnLanguageChanged()
    {
        if (_catalog is not null)
        {
            CatalogSourceText = Tr.CatalogSource(_catalog.Source, _allModels.Count, GatewayFormatters.FormatTimestamp(_catalog.SavedAt));
        }
    }

    public ObservableCollection<ModelRowViewModel> Models { get; } = [];
    public ObservableCollection<ModelAliasRowViewModel> Aliases { get; } = [];

    /// <summary>Whether the catalog has any model, before the search filter.</summary>
    public bool HasModels => _allModels.Count > 0;

    /// <summary>Whether the search hides every model.</summary>
    public bool HasNoMatch => HasModels && Models.Count == 0;

    public string ModelsSectionText => Tr.ModelsSection(Models.Count);

    public bool HasAliases => Aliases.Count > 0;

    public string AliasesDescription => Tr.AliasesDescription(Aliases.Count);

    /// <summary>Severity of the discovery InfoBar: informational while running, then success or error.</summary>
    [ObservableProperty]
    private NotificationSeverity _discoverySeverity = NotificationSeverity.Info;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _catalogSourceText = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiscoveryClosable))]
    private bool _isDiscovering;

    [ObservableProperty]
    private string _activeDiscoveryOperationId = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiscoveryStatus))]
    private string _discoveryStatusText = string.Empty;

    public bool HasDiscoveryStatus => DiscoveryStatusText.Length > 0;

    /// <summary>The finished discovery's InfoBar can be closed; the running one cannot.</summary>
    public bool IsDiscoveryClosable => !IsDiscovering;

    [RelayCommand]
    private void DismissDiscoveryStatus() => DiscoveryStatusText = string.Empty;

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        Task<ModelCatalogDto> catalogTask = session.GetModelCatalogAsync();
        Task<ConfigViewDto?> cfgTask = TryGetConfigAsync(session);

        await Task.WhenAll(catalogTask, cfgTask).ConfigureAwait(false);
        ModelCatalogDto catalog = await catalogTask.ConfigureAwait(false);
        ConfigViewDto? cfg = await cfgTask.ConfigureAwait(false);

        Context.Dispatcher.Post(() =>
        {
            ApplyCatalog(catalog);
            Aliases.Clear();
            if (cfg?.Config.ModelAliases is not null)
            {
                foreach ((string alias, string target) in cfg.Config.ModelAliases.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
                {
                    Aliases.Add(new ModelAliasRowViewModel(alias, target));
                }
            }

            OnPropertyChanged(nameof(HasAliases));
            OnPropertyChanged(nameof(AliasesDescription));
        });
    });

    private static async Task<ConfigViewDto?> TryGetConfigAsync(AcpSessionClient session)
    {
        try
        {
            return await session.GetConfigAsync().ConfigureAwait(false);
        }
        catch
        {
            // Config aliases are supplemental; keep model catalog even if config fetch fails.
            return null;
        }
    }

    private void ApplyCatalog(ModelCatalogDto catalog)
    {
        _catalog = catalog;
        _allModels.Clear();
        foreach (ModelDto m in catalog.Models ?? [])
        {
            string rawName = m.Name ?? string.Empty;
            string id = GatewayFormatters.ModelId(rawName);
            _allModels.Add(new ModelRowViewModel(
                id,
                rawName,
                string.IsNullOrEmpty(m.DisplayName) ? id : m.DisplayName,
                m.Source ?? catalog.Source,
                GatewayFormatters.FormatNumber(m.InputTokenLimit),
                GatewayFormatters.FormatNumber(m.OutputTokenLimit),
                m.SupportedGenerationMethods is { Count: > 0 } ? string.Join(", ", m.SupportedGenerationMethods) : "—"));
        }

        CatalogSourceText = Tr.CatalogSource(catalog.Source, _allModels.Count, GatewayFormatters.FormatTimestamp(catalog.SavedAt));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string q = SearchQuery.Trim();
        Models.Clear();
        foreach (ModelRowViewModel item in _allModels)
        {
            if (!string.IsNullOrEmpty(q) &&
                !item.StrippedId.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Models.Add(item);
        }

        OnPropertyChanged(nameof(HasModels));
        OnPropertyChanged(nameof(HasNoMatch));
        OnPropertyChanged(nameof(ModelsSectionText));
    }

    [RelayCommand]
    public async Task CopyModelIdAsync(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return;
        }

        await Context.SystemIntegration.CopyTextAsync(modelId).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Info, Tr.ModelIdCopied, modelId);
    }

    [RelayCommand]
    public Task DiscoverModelsAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        OperationDto op = await session.DiscoverModelsAsync().ConfigureAwait(false);
        ActiveDiscoveryOperationId = op.OperationId;
        IsDiscovering = op.Status == "queued";
        DiscoverySeverity = op.Status == "failed" ? NotificationSeverity.Error : NotificationSeverity.Info;
        DiscoveryStatusText = op.Status == "queued"
            ? Tr.DiscoveryStarted(op.OperationId)
            : Tr.DiscoveryOperationStatus(op.Status);

        if (op.Status == "done")
        {
            await RefreshAsync().ConfigureAwait(false);
        }
    });

    /// <summary>
    /// Handles <c>operation.progress</c> push events to complete discovery with zero HTTP polling.
    /// </summary>
    public void HandleOperationProgressEvent(AcpEventPushEnvelope envelope)
    {
        if (envelope.Data is null || envelope.Data.Value.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        JsonElement data = envelope.Data.Value;
        string opId = data.TryGetProperty("operation_id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String
            ? idEl.GetString() ?? string.Empty
            : string.Empty;

        if (!string.IsNullOrEmpty(ActiveDiscoveryOperationId) &&
            !string.IsNullOrEmpty(opId) &&
            !string.Equals(opId, ActiveDiscoveryOperationId, StringComparison.Ordinal))
        {
            return;
        }

        string status = data.TryGetProperty("status", out JsonElement stEl) && stEl.ValueKind == JsonValueKind.String
            ? stEl.GetString() ?? string.Empty
            : string.Empty;

        Context.Dispatcher.Post(() =>
        {
            if (status == "done")
            {
                IsDiscovering = false;
                DiscoverySeverity = NotificationSeverity.Success;
                DiscoveryStatusText = Tr.DiscoveryDone;
                ActiveDiscoveryOperationId = string.Empty;
                _ = RefreshAsync();
            }
            else if (status == "failed")
            {
                IsDiscovering = false;
                DiscoverySeverity = NotificationSeverity.Error;
                string err = data.TryGetProperty("error", out JsonElement errEl) ? errEl.GetRawText() : Tr.DiscoveryFailedFallback;
                DiscoveryStatusText = Tr.DiscoveryFailed(err);
                ActiveDiscoveryOperationId = string.Empty;
            }
            else if (!string.IsNullOrEmpty(status))
            {
                DiscoveryStatusText = Tr.DiscoveryProgress(status);
            }
        });
    }
}
