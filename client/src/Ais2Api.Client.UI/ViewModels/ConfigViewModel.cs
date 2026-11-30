// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Validation;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Serialization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// Module 8: All 7 gateway configuration groups with instant local validation via
/// <see cref="ConfigValidator"/>, Zero-HTTP Admin (<c>admin_http_enabled</c>) lockout guard,
/// config folder opening, and local hot-restart support.
/// </summary>
public sealed partial class ConfigViewModel : ModuleViewModelBase
{
    private GatewayConfigDto? _loadedConfig;

    public ConfigViewModel(UiAppContext context)
        : base(context, NavigationModule.Config)
    {
    }

    public override string Title => Tr.ConfigTitle;

    public ObservableCollection<ConfigValidationIssue> ValidationIssues { get; } = [];

    // Group 1: Network & Paths
    [ObservableProperty] private string _configFilePath = string.Empty;
    [ObservableProperty] private string _bind = "127.0.0.1";
    [ObservableProperty] private int _port = 18451;
    [ObservableProperty] private string _dataDir = string.Empty;
    [ObservableProperty] private string _adminOriginsText = string.Empty;

    // Group 2: Security & Zero-HTTP Admin
    [ObservableProperty] private bool _adminHttpEnabled = true;
    [ObservableProperty] private string _apiKey = string.Empty;
    [ObservableProperty] private string _cookieImportKey = string.Empty;
    [ObservableProperty] private int _cookieImportMaxAccounts = 8;
    [ObservableProperty] private int _cookieImportTimeoutSeconds = 60;

    // Group 3: Browser & Proxy
    [ObservableProperty] private string _browserExecutable = string.Empty;
    [ObservableProperty] private string _proxy = string.Empty;
    [ObservableProperty] private bool _browserProxyRelay;
    [ObservableProperty] private bool _headless = true;
    [ObservableProperty] private int _browserIdleSeconds = 300;

    // Group 4: Compatibility & Reliability
    [ObservableProperty] private bool _ignoreUnsupportedParameters = true;
    [ObservableProperty] private bool _searchModelDropFunctions;
    [ObservableProperty] private bool _continuationRetryEnabled = true;
    [ObservableProperty] private int _nonstreamKeepaliveSeconds;
    [ObservableProperty] private int _requestRetentionDays = 30;

    // Group 5: Resource & Timeout Limits
    [ObservableProperty] private ulong _requestBytes = 64UL * 1024UL * 1024UL;
    [ObservableProperty] private ulong _objectBytes = 32UL * 1024UL * 1024UL;
    [ObservableProperty] private ulong _relayBytes = 16UL * 1024UL * 1024UL;
    [ObservableProperty] private int _queueSize = 64;
    [ObservableProperty] private int _queueSeconds = 60;
    [ObservableProperty] private int _responseHeaderSeconds = 60;
    [ObservableProperty] private int _generationSeconds = 600;
    [ObservableProperty] private int _streamIdleSeconds = 120;
    [ObservableProperty] private int _maxAttempts = 4;
    [ObservableProperty] private int _maxContinuationRetries = 3;

    // Group 6 & 7: Model Aliases, Configured Models, and Tier Quotas (JSON editors)
    [ObservableProperty] private string _modelAliasesJson = "{}";
    [ObservableProperty] private string _configuredModelsJson = "[]";
    [ObservableProperty] private string _tierQuotasJson = "{}";

    [ObservableProperty] private bool _restartRequired;

    public bool HasValidationIssues => ValidationIssues.Count > 0;
    public bool CanLocalHotRestart => RestartRequired && Context.LocalGatewayHost is { IsSupported: true };

    partial void OnRestartRequiredChanged(bool value) => OnPropertyChanged(nameof(CanLocalHotRestart));

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        ConfigViewDto view = await session.GetConfigAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() => ApplyConfigView(view));
    });

    public void ApplyConfigView(ConfigViewDto view)
    {
        GatewayConfigDto c = view.SavedConfig ?? view.Config;
        _loadedConfig = c;
        ConfigFilePath = view.ConfigFile;
        RestartRequired = view.RestartRequired;

        Bind = c.Bind ?? "127.0.0.1";
        Port = c.Port ?? 18451;
        DataDir = c.DataDir ?? string.Empty;
        AdminOriginsText = c.AdminOrigins is { Count: > 0 } ? string.Join(Environment.NewLine, c.AdminOrigins) : string.Empty;

        AdminHttpEnabled = c.AdminHttpEnabled ?? true;
        ApiKey = string.Equals(c.ApiKey, "***", StringComparison.Ordinal) ? string.Empty : (c.ApiKey ?? string.Empty);
        CookieImportKey = string.Equals(c.CookieImportKey, "***", StringComparison.Ordinal) ? string.Empty : (c.CookieImportKey ?? string.Empty);
        CookieImportMaxAccounts = c.CookieImportMaxAccounts ?? 8;
        CookieImportTimeoutSeconds = c.CookieImportTimeoutSeconds ?? 60;

        BrowserExecutable = c.BrowserExecutable ?? string.Empty;
        Proxy = c.Proxy ?? string.Empty;
        BrowserProxyRelay = c.BrowserProxyRelay ?? false;
        Headless = c.Headless ?? true;
        BrowserIdleSeconds = c.BrowserIdleSeconds ?? 300;

        IgnoreUnsupportedParameters = c.IgnoreUnsupportedParameters ?? true;
        SearchModelDropFunctions = c.SearchModelDropFunctions ?? false;
        ContinuationRetryEnabled = c.ContinuationRetryEnabled ?? true;
        NonstreamKeepaliveSeconds = c.NonstreamKeepaliveSeconds ?? 0;
        RequestRetentionDays = c.RequestRetentionDays ?? 30;

        LimitsDto l = c.Limits ?? new LimitsDto();
        RequestBytes = l.RequestBytes ?? (64UL * 1024UL * 1024UL);
        ObjectBytes = l.ObjectBytes ?? (32UL * 1024UL * 1024UL);
        RelayBytes = l.RelayBytes ?? (16UL * 1024UL * 1024UL);
        QueueSize = l.QueueSize ?? 64;
        QueueSeconds = l.QueueSeconds ?? 60;
        ResponseHeaderSeconds = l.ResponseHeaderSeconds ?? 60;
        GenerationSeconds = l.GenerationSeconds ?? 600;
        StreamIdleSeconds = l.StreamIdleSeconds ?? 120;
        MaxAttempts = l.MaxAttempts ?? 4;
        MaxContinuationRetries = l.MaxContinuationRetries ?? 3;

        ModelAliasesJson = c.ModelAliases is not null
            ? JsonSerializer.Serialize(c.ModelAliases, UiJsonContext.Default.DictionaryStringString)
            : "{}";
        ConfiguredModelsJson = c.ConfiguredModels is not null
            ? JsonSerializer.Serialize(c.ConfiguredModels, UiJsonContext.Default.ListJsonElement)
            : "[]";
        TierQuotasJson = c.TierQuotas is not null
            ? JsonSerializer.Serialize(c.TierQuotas, UiJsonContext.Default.DictionaryStringDictionaryStringTierLimitDto)
            : "{}";

        ValidateLocally();
    }

    public GatewayConfigDto BuildDraftConfig()
    {
        List<string> origins = AdminOriginsText
            .Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        Dictionary<string, string>? aliases = null;
        if (!string.IsNullOrWhiteSpace(ModelAliasesJson))
        {
            aliases = JsonSerializer.Deserialize(ModelAliasesJson, UiJsonContext.Default.DictionaryStringString);
        }

        List<JsonElement>? configuredModels = null;
        if (!string.IsNullOrWhiteSpace(ConfiguredModelsJson))
        {
            configuredModels = JsonSerializer.Deserialize(ConfiguredModelsJson, UiJsonContext.Default.ListJsonElement);
        }

        Dictionary<string, Dictionary<string, TierLimitDto?>>? tierQuotas = null;
        if (!string.IsNullOrWhiteSpace(TierQuotasJson))
        {
            tierQuotas = JsonSerializer.Deserialize(
                TierQuotasJson,
                UiJsonContext.Default.DictionaryStringDictionaryStringTierLimitDto);
        }

        return new GatewayConfigDto
        {
            Bind = Bind.Trim(),
            Port = Port,
            DataDir = DataDir.Trim(),
            AdminOrigins = origins,
            AdminHttpEnabled = AdminHttpEnabled,
            ApiKey = string.IsNullOrEmpty(ApiKey) ? null : ApiKey,
            CookieImportKey = string.IsNullOrEmpty(CookieImportKey) ? null : CookieImportKey,
            CookieImportMaxAccounts = CookieImportMaxAccounts,
            CookieImportTimeoutSeconds = CookieImportTimeoutSeconds,
            BrowserExecutable = BrowserExecutable.Trim(),
            Proxy = Proxy.Trim(),
            BrowserProxyRelay = BrowserProxyRelay,
            Headless = Headless,
            BrowserIdleSeconds = BrowserIdleSeconds,
            IgnoreUnsupportedParameters = IgnoreUnsupportedParameters,
            SearchModelDropFunctions = SearchModelDropFunctions,
            ContinuationRetryEnabled = ContinuationRetryEnabled,
            NonstreamKeepaliveSeconds = NonstreamKeepaliveSeconds,
            RequestRetentionDays = RequestRetentionDays,
            ModelAliases = aliases,
            ConfiguredModels = configuredModels,
            TierQuotas = tierQuotas,
            Limits = new LimitsDto
            {
                RequestBytes = RequestBytes,
                ObjectBytes = ObjectBytes,
                RelayBytes = RelayBytes,
                QueueSize = QueueSize,
                QueueSeconds = QueueSeconds,
                ResponseHeaderSeconds = ResponseHeaderSeconds,
                GenerationSeconds = GenerationSeconds,
                StreamIdleSeconds = StreamIdleSeconds,
                MaxAttempts = MaxAttempts,
                MaxContinuationRetries = MaxContinuationRetries,
            },
        };
    }

    [RelayCommand]
    private void RunLocalValidation() => ValidateLocally();

    public bool ValidateLocally()
    {
        ValidationIssues.Clear();
        try
        {
            GatewayConfigDto draft = BuildDraftConfig();
            ConfigValidationResult result = ConfigValidator.Validate(draft);
            foreach (ConfigValidationIssue issue in result.Issues)
            {
                ValidationIssues.Add(issue);
            }

            if (_loadedConfig is not null)
            {
                RestartRequired = ConfigValidator.RequiresRestart(_loadedConfig, draft);
            }
        }
        catch (JsonException ex)
        {
            ValidationIssues.Add(new ConfigValidationIssue("json", Tr.AdvancedJsonInvalid(ex.Message)));
        }

        OnPropertyChanged(nameof(HasValidationIssues));
        return ValidationIssues.Count == 0;
    }

    [RelayCommand]
    public Task SaveAsync() => RunSafelyAsync(async () =>
    {
        if (!ValidateLocally())
        {
            throw new InvalidOperationException(Tr.ConfigValidationErrors(ValidationIssues.Count));
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        GatewayConfigDto draft = BuildDraftConfig();

        bool? confirmRemoteLockout = null;
        bool isRemoteSession = Context.ActiveGateway?.Profile.Kind == GatewayProfileKind.RemoteWss ||
                               session.ServerInfo?.LocalOwner == false;

        if (draft.AdminHttpEnabled == false && isRemoteSession)
        {
            bool confirmed = await Context.Dialogs.ConfirmAsync(
                    Tr.CloseRemoteAdminTitle,
                    Tr.CloseRemoteAdminMessage,
                    Tr.CloseRemoteAdminConfirm,
                    Tr.Cancel)
                .ConfigureAwait(false);
            if (!confirmed)
            {
                return;
            }

            confirmRemoteLockout = true;
        }

        JsonElement patch = JsonSerializer.SerializeToElement(draft, AcpJsonContext.Default.GatewayConfigDto);
        await session.ValidateConfigAsync(patch).ConfigureAwait(false);
        ConfigSavedDto saved = await session.PatchConfigAsync(patch, confirmRemoteLockout).ConfigureAwait(false);

        Context.Dispatcher.Post(() =>
        {
            _loadedConfig = draft;
            RestartRequired = saved.RestartRequired;
        });

        string detail = saved.RestartRequired
            ? Tr.ConfigRestartRequired
            : Tr.ConfigAppliedLive;
        Context.Notifications.Notify(NotificationSeverity.Success, Tr.ConfigSaved, detail);
    });

    [RelayCommand]
    public Task SaveAndHotRestartAsync() => RunSafelyAsync(async () =>
    {
        await SaveAsync().ConfigureAwait(false);
        if (HasError || HasValidationIssues)
        {
            return;
        }

        if (Context.LocalGatewayHost is { IsSupported: true } host)
        {
            await host.RestartAsync().ConfigureAwait(false);
            RestartRequired = false;
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.LocalServiceRestarted, Tr.AllNewSettingsApplied);
        }
    });

    [RelayCommand]
    public Task ReloadAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        await session.ReloadConfigAsync().ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }, Tr.ConfigReloaded);

    [RelayCommand]
    public Task OpenConfigDirectoryAsync() => RunSafelyAsync(async () =>
    {
        string? dir = !string.IsNullOrWhiteSpace(ConfigFilePath)
            ? Path.GetDirectoryName(ConfigFilePath)
            : Path.GetDirectoryName(Context.PlatformPaths.Resolve().ConfigFile);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return;
        }

        await Context.SystemIntegration.OpenDirectoryAsync(dir).ConfigureAwait(false);
    });
}
