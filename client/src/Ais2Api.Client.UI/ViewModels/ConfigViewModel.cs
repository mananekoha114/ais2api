// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Validation;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Serialization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>Validation messages keyed by setting, for bindings such as <c>FieldErrors[limits_relay_bytes]</c>.</summary>
/// <remarks>Keys are the validator's field paths with the dots replaced by underscores.</remarks>
public sealed class ConfigFieldErrors : INotifyPropertyChanged
{
    private Dictionary<string, string> _messages = new(StringComparer.Ordinal);

    public event PropertyChangedEventHandler? PropertyChanged;

    public string? this[string key] => _messages.TryGetValue(key, out string? message) ? message : null;

    public int Count => _messages.Count;

    public static string KeyOf(string field) => field.Replace('.', '_');

    public void Set(IEnumerable<ConfigValidationIssue> issues)
    {
        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ConfigValidationIssue issue in issues)
        {
            string key = KeyOf(issue.Field);
            next[key] = next.TryGetValue(key, out string? earlier) ? earlier + "\n" + issue.Message : issue.Message;
        }

        _messages = next;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
    }
}

/// <summary>
/// The configuration page: every gateway setting with live local validation through
/// <see cref="ConfigValidator"/> (each problem shown under its setting), the remote lockout guard for
/// <c>admin_http_enabled</c>, the config folder and the local hot restart. Saving sends a sparse diff
/// patch so unchanged and redacted fields (such as credentials in <c>proxy</c>) are preserved.
/// </summary>
public sealed partial class ConfigViewModel : ModuleViewModelBase, IRefreshable
{
    // Changes of these properties revalidate the draft once a configuration is loaded.
    private static readonly HashSet<string> DraftProperties = new(StringComparer.Ordinal)
    {
        nameof(Bind), nameof(Port), nameof(DataDir), nameof(AdminOriginsText), nameof(AdminHttpEnabled),
        nameof(ApiKey), nameof(CookieImportKey), nameof(CookieImportMaxAccounts), nameof(CookieImportTimeoutSeconds),
        nameof(BrowserExecutable), nameof(Proxy), nameof(BrowserProxyRelay), nameof(Headless), nameof(BrowserIdleSeconds),
        nameof(IgnoreUnsupportedParameters), nameof(SearchModelDropFunctions), nameof(ContinuationRetryEnabled),
        nameof(NonstreamKeepaliveSeconds), nameof(RequestRetentionDays), nameof(RequestBytes), nameof(ObjectBytes),
        nameof(RelayBytes), nameof(QueueSize), nameof(QueueSeconds), nameof(ResponseHeaderSeconds),
        nameof(GenerationSeconds), nameof(StreamIdleSeconds), nameof(MaxAttempts), nameof(MaxContinuationRetries),
        nameof(CooldownEnabled), nameof(CooldownRateLimitMinuteSeconds), nameof(CooldownRateLimitModelSeconds),
        nameof(CooldownRateLimitDaySeconds), nameof(CooldownDailyResetEnabled), nameof(CooldownPermissionSeconds),
        nameof(CooldownAuthSeconds), nameof(CooldownRespectRetryAfter), nameof(CooldownProbeIntervalSeconds),
        nameof(CooldownCongestionWindowSeconds),
        nameof(ModelAliasesJson), nameof(ConfiguredModelsJson), nameof(TierQuotasJson),
    };

    private GatewayConfigDto? _loadedConfig;
    private bool _applying;

    public ConfigViewModel(UiAppContext context)
        : base(context, NavigationModule.Config)
    {
    }

    public override string Title => Tr.ConfigTitle;

    public ObservableCollection<ConfigValidationIssue> ValidationIssues { get; } = [];

    public ConfigFieldErrors FieldErrors { get; } = new();

    // Network
    [ObservableProperty] private string _configFilePath = string.Empty;
    [ObservableProperty] private string _bind = GatewayConfigDefaults.Bind;
    [ObservableProperty] private int _port = GatewayConfigDefaults.Port;
    [ObservableProperty] private string _proxy = string.Empty;
    [ObservableProperty] private bool _browserProxyRelay = GatewayConfigDefaults.BrowserProxyRelay;

    // Security and access
    [ObservableProperty] private bool _adminHttpEnabled = GatewayConfigDefaults.AdminHttpEnabled;
    [ObservableProperty] private string _apiKey = string.Empty;
    [ObservableProperty] private string _cookieImportKey = string.Empty;
    [ObservableProperty] private bool _hasConfiguredApiKey;
    [ObservableProperty] private bool _hasConfiguredCookieImportKey;
    [ObservableProperty] private bool _clearApiKey;
    [ObservableProperty] private bool _clearCookieImportKey;
    [ObservableProperty] private string _adminOriginsText = string.Empty;

    // Browser
    [ObservableProperty] private bool _headless = GatewayConfigDefaults.Headless;
    [ObservableProperty] private string _browserExecutable = string.Empty;
    [ObservableProperty] private string _dataDir = string.Empty;
    [ObservableProperty] private int _browserIdleSeconds = GatewayConfigDefaults.BrowserIdleSeconds;

    // Compatibility and continuation
    [ObservableProperty] private bool _ignoreUnsupportedParameters = GatewayConfigDefaults.IgnoreUnsupportedParameters;
    [ObservableProperty] private bool _searchModelDropFunctions = GatewayConfigDefaults.SearchModelDropFunctions;
    [ObservableProperty] private bool _continuationRetryEnabled = GatewayConfigDefaults.ContinuationRetryEnabled;
    [ObservableProperty] private int _maxContinuationRetries = GatewayConfigDefaults.MaxContinuationRetries;
    [ObservableProperty] private int _nonstreamKeepaliveSeconds = GatewayConfigDefaults.NonstreamKeepaliveSeconds;

    // Queue and timeouts
    [ObservableProperty] private int _queueSize = GatewayConfigDefaults.QueueSize;
    [ObservableProperty] private int _queueSeconds = GatewayConfigDefaults.QueueSeconds;
    [ObservableProperty] private int _responseHeaderSeconds = GatewayConfigDefaults.ResponseHeaderSeconds;
    [ObservableProperty] private int _generationSeconds = GatewayConfigDefaults.GenerationSeconds;
    [ObservableProperty] private int _streamIdleSeconds = GatewayConfigDefaults.StreamIdleSeconds;
    [ObservableProperty] private int _maxAttempts = GatewayConfigDefaults.MaxAttempts;

    // Account cooldown
    [ObservableProperty] private bool _cooldownEnabled = GatewayConfigDefaults.CooldownEnabled;
    [ObservableProperty] private int _cooldownRateLimitMinuteSeconds = GatewayConfigDefaults.CooldownRateLimitMinuteSeconds;
    [ObservableProperty] private int _cooldownRateLimitModelSeconds = GatewayConfigDefaults.CooldownRateLimitModelSeconds;
    [ObservableProperty] private int _cooldownRateLimitDaySeconds = GatewayConfigDefaults.CooldownRateLimitDaySeconds;
    [ObservableProperty] private bool _cooldownDailyResetEnabled = GatewayConfigDefaults.CooldownDailyResetEnabled;
    [ObservableProperty] private int _cooldownPermissionSeconds = GatewayConfigDefaults.CooldownPermissionSeconds;
    [ObservableProperty] private int _cooldownAuthSeconds = GatewayConfigDefaults.CooldownAuthSeconds;
    [ObservableProperty] private bool _cooldownRespectRetryAfter = GatewayConfigDefaults.CooldownRespectRetryAfter;
    [ObservableProperty] private int _cooldownProbeIntervalSeconds = GatewayConfigDefaults.CooldownProbeIntervalSeconds;
    [ObservableProperty] private int _cooldownCongestionWindowSeconds = GatewayConfigDefaults.CooldownCongestionWindowSeconds;

    // Transfer limits
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RequestBytesText))] private ulong _requestBytes = GatewayConfigDefaults.RequestBytes;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ObjectBytesText))] private ulong _objectBytes = GatewayConfigDefaults.ObjectBytes;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RelayBytesText))] private ulong _relayBytes = GatewayConfigDefaults.RelayBytes;

    // Cookie import and storage
    [ObservableProperty] private int _cookieImportMaxAccounts = GatewayConfigDefaults.CookieImportMaxAccounts;
    [ObservableProperty] private int _cookieImportTimeoutSeconds = GatewayConfigDefaults.CookieImportTimeoutSeconds;
    [ObservableProperty] private int _requestRetentionDays = GatewayConfigDefaults.RequestRetentionDays;

    // Models and quotas (JSON editors)
    [ObservableProperty] private string _modelAliasesJson = "{}";
    [ObservableProperty] private string _configuredModelsJson = "[]";
    [ObservableProperty] private string _tierQuotasJson = "{}";

    /// <summary>The gateway saved settings that wait for a restart (from <c>config.get</c> or the last save).</summary>
    [ObservableProperty] private bool _restartRequired;

    public bool HasValidationIssues => ValidationIssues.Count > 0;
    public string ValidationSummary => Tr.ConfigIssueCount(ValidationIssues.Count);

    /// <summary>Whether the page manages the gateway this device runs, which it can restart.</summary>
    public bool IsLocalGateway =>
        Context.LocalGatewayHost is { IsSupported: true } &&
        Context.ActiveGateway?.Profile.Kind == GatewayProfileKind.LocalIpc;

    public bool CanLocalHotRestart => RestartRequired && IsLocalGateway;

    public string RequestBytesText => Tr.BytesEquals(GatewayFormatters.FormatBytes(RequestBytes));
    public string ObjectBytesText => Tr.BytesEquals(GatewayFormatters.FormatBytes(ObjectBytes));
    public string RelayBytesText => Tr.BytesEquals(GatewayFormatters.FormatBytes(RelayBytes));

    partial void OnRestartRequiredChanged(bool value) => OnPropertyChanged(nameof(CanLocalHotRestart));

    partial void OnApiKeyChanged(string value)
    {
        if (!string.IsNullOrEmpty(value) && ClearApiKey)
        {
            ClearApiKey = false;
        }
    }

    partial void OnClearApiKeyChanged(bool value)
    {
        if (value && !string.IsNullOrEmpty(ApiKey))
        {
            ApiKey = string.Empty;
        }
    }

    partial void OnCookieImportKeyChanged(string value)
    {
        if (!string.IsNullOrEmpty(value) && ClearCookieImportKey)
        {
            ClearCookieImportKey = false;
        }
    }

    partial void OnClearCookieImportKeyChanged(bool value)
    {
        if (value && !string.IsNullOrEmpty(CookieImportKey))
        {
            CookieImportKey = string.Empty;
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_applying && _loadedConfig is not null && e.PropertyName is { } name && DraftProperties.Contains(name))
        {
            ValidateLocally();
        }
    }

    public override Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        OnPropertyChanged(nameof(IsLocalGateway));
        OnPropertyChanged(nameof(CanLocalHotRestart));
        return RefreshAsync();
    }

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
        _applying = true;
        try
        {
            ApplyConfig(c);
        }
        finally
        {
            _applying = false;
        }

        _loadedConfig = c;
        ConfigFilePath = view.ConfigFile;
        RestartRequired = view.RestartRequired;
        OnPropertyChanged(nameof(IsLocalGateway));
        OnPropertyChanged(nameof(CanLocalHotRestart));
        ValidateLocally();
    }

    private void ApplyConfig(GatewayConfigDto c)
    {
        Bind = c.Bind ?? GatewayConfigDefaults.Bind;
        Port = c.Port ?? GatewayConfigDefaults.Port;
        DataDir = c.DataDir ?? string.Empty;
        AdminOriginsText = c.AdminOrigins is { Count: > 0 } ? string.Join(Environment.NewLine, c.AdminOrigins) : string.Empty;

        AdminHttpEnabled = c.AdminHttpEnabled ?? GatewayConfigDefaults.AdminHttpEnabled;
        HasConfiguredApiKey = !string.IsNullOrEmpty(c.ApiKey);
        HasConfiguredCookieImportKey = !string.IsNullOrEmpty(c.CookieImportKey);
        ClearApiKey = false;
        ClearCookieImportKey = false;
        ApiKey = string.Equals(c.ApiKey, "***", StringComparison.Ordinal) ? string.Empty : (c.ApiKey ?? string.Empty);
        CookieImportKey = string.Equals(c.CookieImportKey, "***", StringComparison.Ordinal) ? string.Empty : (c.CookieImportKey ?? string.Empty);
        CookieImportMaxAccounts = c.CookieImportMaxAccounts ?? GatewayConfigDefaults.CookieImportMaxAccounts;
        CookieImportTimeoutSeconds = c.CookieImportTimeoutSeconds ?? GatewayConfigDefaults.CookieImportTimeoutSeconds;

        BrowserExecutable = c.BrowserExecutable ?? string.Empty;
        Proxy = c.Proxy ?? string.Empty;
        BrowserProxyRelay = c.BrowserProxyRelay ?? GatewayConfigDefaults.BrowserProxyRelay;
        Headless = c.Headless ?? GatewayConfigDefaults.Headless;
        BrowserIdleSeconds = c.BrowserIdleSeconds ?? GatewayConfigDefaults.BrowserIdleSeconds;

        IgnoreUnsupportedParameters = c.IgnoreUnsupportedParameters ?? GatewayConfigDefaults.IgnoreUnsupportedParameters;
        SearchModelDropFunctions = c.SearchModelDropFunctions ?? GatewayConfigDefaults.SearchModelDropFunctions;
        ContinuationRetryEnabled = c.ContinuationRetryEnabled ?? GatewayConfigDefaults.ContinuationRetryEnabled;
        NonstreamKeepaliveSeconds = c.NonstreamKeepaliveSeconds ?? GatewayConfigDefaults.NonstreamKeepaliveSeconds;
        RequestRetentionDays = c.RequestRetentionDays ?? GatewayConfigDefaults.RequestRetentionDays;

        LimitsDto l = c.Limits ?? new LimitsDto();
        RequestBytes = l.RequestBytes ?? GatewayConfigDefaults.RequestBytes;
        ObjectBytes = l.ObjectBytes ?? GatewayConfigDefaults.ObjectBytes;
        RelayBytes = l.RelayBytes ?? GatewayConfigDefaults.RelayBytes;
        QueueSize = l.QueueSize ?? GatewayConfigDefaults.QueueSize;
        QueueSeconds = l.QueueSeconds ?? GatewayConfigDefaults.QueueSeconds;
        ResponseHeaderSeconds = l.ResponseHeaderSeconds ?? GatewayConfigDefaults.ResponseHeaderSeconds;
        GenerationSeconds = l.GenerationSeconds ?? GatewayConfigDefaults.GenerationSeconds;
        StreamIdleSeconds = l.StreamIdleSeconds ?? GatewayConfigDefaults.StreamIdleSeconds;
        MaxAttempts = l.MaxAttempts ?? GatewayConfigDefaults.MaxAttempts;
        MaxContinuationRetries = l.MaxContinuationRetries ?? GatewayConfigDefaults.MaxContinuationRetries;

        CooldownConfigDto cd = c.Cooldown ?? new CooldownConfigDto();
        CooldownEnabled = cd.Enabled ?? GatewayConfigDefaults.CooldownEnabled;
        CooldownRateLimitMinuteSeconds = cd.RateLimitMinuteSeconds ?? GatewayConfigDefaults.CooldownRateLimitMinuteSeconds;
        CooldownRateLimitModelSeconds = cd.RateLimitModelSeconds ?? GatewayConfigDefaults.CooldownRateLimitModelSeconds;
        CooldownRateLimitDaySeconds = cd.RateLimitDaySeconds ?? GatewayConfigDefaults.CooldownRateLimitDaySeconds;
        CooldownDailyResetEnabled = cd.DailyResetCooldownEnabled ?? GatewayConfigDefaults.CooldownDailyResetEnabled;
        CooldownPermissionSeconds = cd.PermissionSeconds ?? GatewayConfigDefaults.CooldownPermissionSeconds;
        CooldownAuthSeconds = cd.AuthSeconds ?? GatewayConfigDefaults.CooldownAuthSeconds;
        CooldownRespectRetryAfter = cd.RespectRetryAfter ?? GatewayConfigDefaults.CooldownRespectRetryAfter;
        CooldownProbeIntervalSeconds = cd.ProbeIntervalSeconds ?? GatewayConfigDefaults.CooldownProbeIntervalSeconds;
        CooldownCongestionWindowSeconds = cd.CongestionWindowSeconds ?? GatewayConfigDefaults.CooldownCongestionWindowSeconds;

        ModelAliasesJson = c.ModelAliases is not null
            ? JsonSerializer.Serialize(c.ModelAliases, UiJsonContext.Default.DictionaryStringString)
            : "{}";
        ConfiguredModelsJson = c.ConfiguredModels is not null
            ? JsonSerializer.Serialize(c.ConfiguredModels, UiJsonContext.Default.ListJsonElement)
            : "[]";
        TierQuotasJson = c.TierQuotas is not null
            ? JsonSerializer.Serialize(c.TierQuotas, UiJsonContext.Default.DictionaryStringDictionaryStringTierLimitDto)
            : "{}";
    }

    /// <summary>The configuration the page would save.</summary>
    /// <exception cref="JsonException">A JSON editor holds invalid JSON.</exception>
    public GatewayConfigDto BuildDraftConfig()
    {
        List<string> origins = AdminOriginsText
            .Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        Dictionary<string, string>? aliases = ParseAliases();
        List<JsonElement>? configuredModels = ParseConfiguredModels();
        Dictionary<string, Dictionary<string, TierLimitDto?>>? tierQuotas = ParseTierQuotas();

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
            Cooldown = new CooldownConfigDto
            {
                Enabled = CooldownEnabled,
                RateLimitMinuteSeconds = CooldownRateLimitMinuteSeconds,
                RateLimitModelSeconds = CooldownRateLimitModelSeconds,
                RateLimitDaySeconds = CooldownRateLimitDaySeconds,
                DailyResetCooldownEnabled = CooldownDailyResetEnabled,
                PermissionSeconds = CooldownPermissionSeconds,
                AuthSeconds = CooldownAuthSeconds,
                RespectRetryAfter = CooldownRespectRetryAfter,
                ProbeIntervalSeconds = CooldownProbeIntervalSeconds,
                CongestionWindowSeconds = CooldownCongestionWindowSeconds,
            },
        };
    }

    /// <summary>
    /// Builds a sparse diff <see cref="GatewayConfigDto"/> containing only fields that changed relative
    /// to the last loaded snapshot, omitting unaltered or redacted <c>proxy</c> values and emitting
    /// <c>""</c> for <c>api_key</c> / <c>cookie_import_key</c> when explicitly cleared.
    /// </summary>
    public GatewayConfigDto BuildPatchDto()
    {
        GatewayConfigDto draft = BuildDraftConfig();
        GatewayConfigDto? loaded = _loadedConfig;

        string? apiKeyPatch = ClearApiKey
            ? string.Empty
            : (!string.IsNullOrEmpty(ApiKey) ? ApiKey : null);
        string? cookieImportKeyPatch = ClearCookieImportKey
            ? string.Empty
            : (!string.IsNullOrEmpty(CookieImportKey) ? CookieImportKey : null);

        string draftProxy = draft.Proxy ?? string.Empty;
        string? proxyPatch;
        if (IsRedactedProxy(draftProxy))
        {
            proxyPatch = null;
        }
        else if (loaded is null)
        {
            proxyPatch = draftProxy;
        }
        else
        {
            string loadedProxy = (loaded.Proxy ?? string.Empty).Trim();
            proxyPatch = string.Equals(draftProxy, loadedProxy, StringComparison.Ordinal) ? null : draftProxy;
        }

        if (loaded is null)
        {
            return draft with
            {
                ApiKey = apiKeyPatch,
                CookieImportKey = cookieImportKeyPatch,
                Proxy = proxyPatch,
            };
        }

        string loadedBind = (loaded.Bind ?? GatewayConfigDefaults.Bind).Trim();
        int loadedPort = loaded.Port ?? GatewayConfigDefaults.Port;
        string loadedDataDir = (loaded.DataDir ?? string.Empty).Trim();
        IReadOnlyList<string> loadedOrigins = loaded.AdminOrigins ?? [];
        bool loadedAdminHttp = loaded.AdminHttpEnabled ?? GatewayConfigDefaults.AdminHttpEnabled;
        int loadedCookieMaxAccounts = loaded.CookieImportMaxAccounts ?? GatewayConfigDefaults.CookieImportMaxAccounts;
        int loadedCookieTimeout = loaded.CookieImportTimeoutSeconds ?? GatewayConfigDefaults.CookieImportTimeoutSeconds;
        string loadedBrowserExe = (loaded.BrowserExecutable ?? string.Empty).Trim();
        bool loadedProxyRelay = loaded.BrowserProxyRelay ?? GatewayConfigDefaults.BrowserProxyRelay;
        bool loadedHeadless = loaded.Headless ?? GatewayConfigDefaults.Headless;
        int loadedBrowserIdle = loaded.BrowserIdleSeconds ?? GatewayConfigDefaults.BrowserIdleSeconds;
        bool loadedIgnoreUnsupported = loaded.IgnoreUnsupportedParameters ?? GatewayConfigDefaults.IgnoreUnsupportedParameters;
        bool loadedSearchDropFunctions = loaded.SearchModelDropFunctions ?? GatewayConfigDefaults.SearchModelDropFunctions;
        bool loadedContinuationRetry = loaded.ContinuationRetryEnabled ?? GatewayConfigDefaults.ContinuationRetryEnabled;
        int loadedKeepalive = loaded.NonstreamKeepaliveSeconds ?? GatewayConfigDefaults.NonstreamKeepaliveSeconds;
        int loadedRetention = loaded.RequestRetentionDays ?? GatewayConfigDefaults.RequestRetentionDays;

        LimitsDto? limitsPatch = BuildLimitsPatch(draft.Limits, loaded.Limits);
        CooldownConfigDto? cooldownPatch = BuildCooldownPatch(draft.Cooldown, loaded.Cooldown);

        return new GatewayConfigDto
        {
            Bind = string.Equals(draft.Bind, loadedBind, StringComparison.Ordinal) ? null : draft.Bind,
            Port = draft.Port == loadedPort ? null : draft.Port,
            DataDir = string.Equals(draft.DataDir, loadedDataDir, StringComparison.Ordinal) ? null : draft.DataDir,
            AdminOrigins = SequencesEqual(draft.AdminOrigins ?? [], loadedOrigins) ? null : draft.AdminOrigins,
            AdminHttpEnabled = draft.AdminHttpEnabled == loadedAdminHttp ? null : draft.AdminHttpEnabled,
            ApiKey = apiKeyPatch,
            CookieImportKey = cookieImportKeyPatch,
            CookieImportMaxAccounts = draft.CookieImportMaxAccounts == loadedCookieMaxAccounts ? null : draft.CookieImportMaxAccounts,
            CookieImportTimeoutSeconds = draft.CookieImportTimeoutSeconds == loadedCookieTimeout ? null : draft.CookieImportTimeoutSeconds,
            BrowserExecutable = string.Equals(draft.BrowserExecutable, loadedBrowserExe, StringComparison.Ordinal) ? null : draft.BrowserExecutable,
            Proxy = proxyPatch,
            BrowserProxyRelay = draft.BrowserProxyRelay == loadedProxyRelay ? null : draft.BrowserProxyRelay,
            Headless = draft.Headless == loadedHeadless ? null : draft.Headless,
            BrowserIdleSeconds = draft.BrowserIdleSeconds == loadedBrowserIdle ? null : draft.BrowserIdleSeconds,
            IgnoreUnsupportedParameters = draft.IgnoreUnsupportedParameters == loadedIgnoreUnsupported ? null : draft.IgnoreUnsupportedParameters,
            SearchModelDropFunctions = draft.SearchModelDropFunctions == loadedSearchDropFunctions ? null : draft.SearchModelDropFunctions,
            ContinuationRetryEnabled = draft.ContinuationRetryEnabled == loadedContinuationRetry ? null : draft.ContinuationRetryEnabled,
            NonstreamKeepaliveSeconds = draft.NonstreamKeepaliveSeconds == loadedKeepalive ? null : draft.NonstreamKeepaliveSeconds,
            RequestRetentionDays = draft.RequestRetentionDays == loadedRetention ? null : draft.RequestRetentionDays,
            ModelAliases = JsonEquals(
                draft.ModelAliases ?? [],
                loaded.ModelAliases ?? [],
                UiJsonContext.Default.DictionaryStringString)
                ? null
                : (draft.ModelAliases ?? []),
            ConfiguredModels = JsonEquals(
                draft.ConfiguredModels ?? [],
                loaded.ConfiguredModels ?? [],
                UiJsonContext.Default.ListJsonElement)
                ? null
                : (draft.ConfiguredModels ?? []),
            TierQuotas = JsonEquals(
                draft.TierQuotas ?? [],
                loaded.TierQuotas ?? [],
                UiJsonContext.Default.DictionaryStringDictionaryStringTierLimitDto)
                ? null
                : (draft.TierQuotas ?? []),
            Limits = limitsPatch,
            Cooldown = cooldownPatch,
        };
    }

    internal static bool IsRedactedProxy(string? proxy)
    {
        if (string.IsNullOrWhiteSpace(proxy))
        {
            return false;
        }

        ReadOnlySpan<char> span = proxy.AsSpan().Trim();
        int schemeEnd = span.IndexOf("://", StringComparison.Ordinal);
        ReadOnlySpan<char> authority = schemeEnd >= 0 ? span[(schemeEnd + 3)..] : span;
        int pathStart = authority.IndexOfAny('/', '?', '#');
        if (pathStart >= 0)
        {
            authority = authority[..pathStart];
        }

        return authority.StartsWith("***@", StringComparison.Ordinal);
    }

    private static LimitsDto? BuildLimitsPatch(LimitsDto? draft, LimitsDto? loaded)
    {
        if (draft is null)
        {
            return null;
        }

        ulong loadedRequestBytes = loaded?.RequestBytes ?? GatewayConfigDefaults.RequestBytes;
        ulong loadedObjectBytes = loaded?.ObjectBytes ?? GatewayConfigDefaults.ObjectBytes;
        ulong loadedRelayBytes = loaded?.RelayBytes ?? GatewayConfigDefaults.RelayBytes;
        int loadedQueueSize = loaded?.QueueSize ?? GatewayConfigDefaults.QueueSize;
        int loadedQueueSeconds = loaded?.QueueSeconds ?? GatewayConfigDefaults.QueueSeconds;
        int loadedResponseHeaderSeconds = loaded?.ResponseHeaderSeconds ?? GatewayConfigDefaults.ResponseHeaderSeconds;
        int loadedGenerationSeconds = loaded?.GenerationSeconds ?? GatewayConfigDefaults.GenerationSeconds;
        int loadedStreamIdleSeconds = loaded?.StreamIdleSeconds ?? GatewayConfigDefaults.StreamIdleSeconds;
        int loadedMaxAttempts = loaded?.MaxAttempts ?? GatewayConfigDefaults.MaxAttempts;
        int loadedMaxContinuationRetries = loaded?.MaxContinuationRetries ?? GatewayConfigDefaults.MaxContinuationRetries;

        var patch = new LimitsDto
        {
            RequestBytes = draft.RequestBytes == loadedRequestBytes ? null : draft.RequestBytes,
            ObjectBytes = draft.ObjectBytes == loadedObjectBytes ? null : draft.ObjectBytes,
            RelayBytes = draft.RelayBytes == loadedRelayBytes ? null : draft.RelayBytes,
            QueueSize = draft.QueueSize == loadedQueueSize ? null : draft.QueueSize,
            QueueSeconds = draft.QueueSeconds == loadedQueueSeconds ? null : draft.QueueSeconds,
            ResponseHeaderSeconds = draft.ResponseHeaderSeconds == loadedResponseHeaderSeconds ? null : draft.ResponseHeaderSeconds,
            GenerationSeconds = draft.GenerationSeconds == loadedGenerationSeconds ? null : draft.GenerationSeconds,
            StreamIdleSeconds = draft.StreamIdleSeconds == loadedStreamIdleSeconds ? null : draft.StreamIdleSeconds,
            MaxAttempts = draft.MaxAttempts == loadedMaxAttempts ? null : draft.MaxAttempts,
            MaxContinuationRetries = draft.MaxContinuationRetries == loadedMaxContinuationRetries ? null : draft.MaxContinuationRetries,
        };

        return patch.RequestBytes is null &&
               patch.ObjectBytes is null &&
               patch.RelayBytes is null &&
               patch.QueueSize is null &&
               patch.QueueSeconds is null &&
               patch.ResponseHeaderSeconds is null &&
               patch.GenerationSeconds is null &&
               patch.StreamIdleSeconds is null &&
               patch.MaxAttempts is null &&
               patch.MaxContinuationRetries is null
            ? null
            : patch;
    }

    private static CooldownConfigDto? BuildCooldownPatch(CooldownConfigDto? draft, CooldownConfigDto? loaded)
    {
        if (draft is null)
        {
            return null;
        }

        bool loadedEnabled = loaded?.Enabled ?? GatewayConfigDefaults.CooldownEnabled;
        int loadedMinute = loaded?.RateLimitMinuteSeconds ?? GatewayConfigDefaults.CooldownRateLimitMinuteSeconds;
        int loadedModel = loaded?.RateLimitModelSeconds ?? GatewayConfigDefaults.CooldownRateLimitModelSeconds;
        int loadedDay = loaded?.RateLimitDaySeconds ?? GatewayConfigDefaults.CooldownRateLimitDaySeconds;
        bool loadedDailyReset = loaded?.DailyResetCooldownEnabled ?? GatewayConfigDefaults.CooldownDailyResetEnabled;
        int loadedPermission = loaded?.PermissionSeconds ?? GatewayConfigDefaults.CooldownPermissionSeconds;
        int loadedAuth = loaded?.AuthSeconds ?? GatewayConfigDefaults.CooldownAuthSeconds;
        bool loadedRetryAfter = loaded?.RespectRetryAfter ?? GatewayConfigDefaults.CooldownRespectRetryAfter;
        int loadedProbe = loaded?.ProbeIntervalSeconds ?? GatewayConfigDefaults.CooldownProbeIntervalSeconds;
        int loadedCongestion = loaded?.CongestionWindowSeconds ?? GatewayConfigDefaults.CooldownCongestionWindowSeconds;

        var patch = new CooldownConfigDto
        {
            Enabled = draft.Enabled == loadedEnabled ? null : draft.Enabled,
            RateLimitMinuteSeconds = draft.RateLimitMinuteSeconds == loadedMinute ? null : draft.RateLimitMinuteSeconds,
            RateLimitModelSeconds = draft.RateLimitModelSeconds == loadedModel ? null : draft.RateLimitModelSeconds,
            RateLimitDaySeconds = draft.RateLimitDaySeconds == loadedDay ? null : draft.RateLimitDaySeconds,
            DailyResetCooldownEnabled = draft.DailyResetCooldownEnabled == loadedDailyReset ? null : draft.DailyResetCooldownEnabled,
            PermissionSeconds = draft.PermissionSeconds == loadedPermission ? null : draft.PermissionSeconds,
            AuthSeconds = draft.AuthSeconds == loadedAuth ? null : draft.AuthSeconds,
            RespectRetryAfter = draft.RespectRetryAfter == loadedRetryAfter ? null : draft.RespectRetryAfter,
            ProbeIntervalSeconds = draft.ProbeIntervalSeconds == loadedProbe ? null : draft.ProbeIntervalSeconds,
            CongestionWindowSeconds = draft.CongestionWindowSeconds == loadedCongestion ? null : draft.CongestionWindowSeconds,
        };

        return patch.Enabled is null &&
               patch.RateLimitMinuteSeconds is null &&
               patch.RateLimitModelSeconds is null &&
               patch.RateLimitDaySeconds is null &&
               patch.DailyResetCooldownEnabled is null &&
               patch.PermissionSeconds is null &&
               patch.AuthSeconds is null &&
               patch.RespectRetryAfter is null &&
               patch.ProbeIntervalSeconds is null &&
               patch.CongestionWindowSeconds is null
            ? null
            : patch;
    }

    private static bool SequencesEqual(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool JsonEquals<T>(T left, T right, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        string leftJson = JsonSerializer.Serialize(left, typeInfo);
        string rightJson = JsonSerializer.Serialize(right, typeInfo);
        return string.Equals(leftJson, rightJson, StringComparison.Ordinal);
    }

    private static GatewayConfigDto MergeLoadedConfig(
        GatewayConfigDto? previous,
        GatewayConfigDto draft,
        GatewayConfigDto patch)
    {
        string? nextApiKey = patch.ApiKey switch
        {
            null => previous?.ApiKey,
            "" => null,
            _ => "***",
        };
        string? nextCookieImportKey = patch.CookieImportKey switch
        {
            null => previous?.CookieImportKey,
            "" => null,
            _ => "***",
        };
        string? nextProxy = patch.Proxy ?? previous?.Proxy;

        return draft with
        {
            ApiKey = nextApiKey,
            CookieImportKey = nextCookieImportKey,
            Proxy = nextProxy,
        };
    }

    private Dictionary<string, string>? ParseAliases() =>
        string.IsNullOrWhiteSpace(ModelAliasesJson)
            ? null
            : JsonSerializer.Deserialize(ModelAliasesJson, UiJsonContext.Default.DictionaryStringString);

    private List<JsonElement>? ParseConfiguredModels() =>
        string.IsNullOrWhiteSpace(ConfiguredModelsJson)
            ? null
            : JsonSerializer.Deserialize(ConfiguredModelsJson, UiJsonContext.Default.ListJsonElement);

    private Dictionary<string, Dictionary<string, TierLimitDto?>>? ParseTierQuotas() =>
        string.IsNullOrWhiteSpace(TierQuotasJson)
            ? null
            : JsonSerializer.Deserialize(TierQuotasJson, UiJsonContext.Default.DictionaryStringDictionaryStringTierLimitDto);

    [RelayCommand]
    private void RunLocalValidation() => ValidateLocally();

    /// <summary>Validates the draft, filling <see cref="ValidationIssues"/> and <see cref="FieldErrors"/>; returns whether it is valid.</summary>
    public bool ValidateLocally()
    {
        var issues = new List<ConfigValidationIssue>();

        // Each JSON editor reports its own syntax errors; the rest is checked once all of them parse.
        CheckJson("model_aliases", () => ParseAliases(), issues);
        CheckJson("configured_models", () => ParseConfiguredModels(), issues);
        CheckJson("tier_quotas", () => ParseTierQuotas(), issues);
        if (issues.Count == 0)
        {
            issues.AddRange(ConfigValidator.Validate(BuildDraftConfig()).Issues);
        }

        ValidationIssues.Clear();
        foreach (ConfigValidationIssue issue in issues)
        {
            ValidationIssues.Add(issue);
        }

        FieldErrors.Set(issues);
        OnPropertyChanged(nameof(HasValidationIssues));
        OnPropertyChanged(nameof(ValidationSummary));
        return issues.Count == 0;
    }

    private static void CheckJson(string field, Func<object?> parse, List<ConfigValidationIssue> issues)
    {
        try
        {
            parse();
        }
        catch (JsonException ex)
        {
            issues.Add(new ConfigValidationIssue(field, Tr.JsonInvalid(ex.Message)));
        }
    }

    [RelayCommand]
    public Task SaveAsync() => RunSafelyAsync(async () =>
    {
        if (!ValidateLocally())
        {
            // The problems show under their settings; a notification says why nothing was saved.
            Context.Notifications.Notify(NotificationSeverity.Error, Tr.ConfigTitle, Tr.ConfigValidationErrors(ValidationIssues.Count));
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        GatewayConfigDto draft = BuildDraftConfig();
        GatewayConfigDto patchDto = BuildPatchDto();

        bool? confirmRemoteLockout = null;
        bool isRemoteSession = Context.ActiveGateway?.Profile.Kind == GatewayProfileKind.RemoteWss ||
                               session.ServerInfo?.LocalOwner == false;

        if (draft.AdminHttpEnabled == false && isRemoteSession)
        {
            DialogResult answer = await Context.Dialogs.ShowAsync(new DialogRequest(Tr.CloseRemoteAdminTitle, Tr.CloseRemoteAdminMessage)
            {
                PrimaryText = Tr.CloseRemoteAdminConfirm,
                CloseText = Tr.Cancel,
                IsDanger = true,
            }).ConfigureAwait(false);
            if (answer.Button != DialogButton.Primary)
            {
                return;
            }

            confirmRemoteLockout = true;
        }

        JsonElement patch = JsonSerializer.SerializeToElement(patchDto, AcpJsonContext.Default.GatewayConfigDto);
        await session.ValidateConfigAsync(patch).ConfigureAwait(false);
        ConfigSavedDto saved = await session.PatchConfigAsync(patch, confirmRemoteLockout).ConfigureAwait(false);

        Context.Dispatcher.Post(() =>
        {
            GatewayConfigDto nextLoaded = MergeLoadedConfig(_loadedConfig, draft, patchDto);
            _applying = true;
            try
            {
                _loadedConfig = nextLoaded;
                HasConfiguredApiKey = !string.IsNullOrEmpty(nextLoaded.ApiKey);
                HasConfiguredCookieImportKey = !string.IsNullOrEmpty(nextLoaded.CookieImportKey);
                ClearApiKey = false;
                ClearCookieImportKey = false;
                ApiKey = string.Empty;
                CookieImportKey = string.Empty;
                RestartRequired = saved.RestartRequired;
            }
            finally
            {
                _applying = false;
            }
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
        if (LastException is not null || HasError || HasValidationIssues)
        {
            return;
        }

        await RestartLocalGatewayAsync().ConfigureAwait(false);
    });

    /// <summary>Restarts the local gateway so the saved settings that wait for a restart take effect.</summary>
    [RelayCommand]
    public Task HotRestartLocalAsync() => RunSafelyAsync(RestartLocalGatewayAsync);

    private async Task RestartLocalGatewayAsync()
    {
        if (Context.LocalGatewayHost is { IsSupported: true } host && IsLocalGateway)
        {
            using (Context.BeginIntentionalLocalLifecycle())
            {
                await host.RestartAsync().ConfigureAwait(false);
            }

            string effectiveDataDir = PathResolutionRules.ResolveEffectiveDataDir(host.Paths.ConfigFile, host.Paths.DataDir);
            GatewayWorkspaceEntry? localEntry = Context.Workspace.GetGateway(WorkspaceConnectViewModel.LocalProfileId);
            if (localEntry is not null &&
                !string.Equals(localEntry.Profile.DataDir, effectiveDataDir, StringComparison.Ordinal))
            {
                bool shouldReconnect = localEntry.Session is not null ||
                    string.Equals(Context.Workspace.ActiveGatewayId, WorkspaceConnectViewModel.LocalProfileId, StringComparison.Ordinal);
                Context.Workspace.UpdateProfile(localEntry.Profile with { DataDir = effectiveDataDir });
                if (shouldReconnect)
                {
                    await Context.Workspace.DisconnectAsync(WorkspaceConnectViewModel.LocalProfileId).ConfigureAwait(false);
                    await Context.Workspace.ConnectAsync(WorkspaceConnectViewModel.LocalProfileId).ConfigureAwait(false);
                }
            }

            Context.Dispatcher.Post(() => RestartRequired = false);
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.LocalServiceRestarted, Tr.AllNewSettingsApplied);
        }
    }

    [RelayCommand]
    public Task ReloadAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        await session.ReloadConfigAsync().ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }, Tr.ConfigReloaded);

    protected override void OnLanguageChanged()
    {
        // Validator messages are in the client language.
        if (_loadedConfig is not null)
        {
            ValidateLocally();
        }
    }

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
