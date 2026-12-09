// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record ApiKeyRowViewModel(
    KeysViewModel Owner,
    string Id,
    string Name,
    string SourceLabel,
    string CreatedText,
    bool IsManaged)
{
    public string Description => Tr.KeyDescription(SourceLabel, CreatedText);
}

public sealed record IntegrationSnippetViewModel(string Title, string EndpointPath, string Snippet);

/// <summary>
/// Module 5: Managed and config API key administration, copyable OpenAI / Anthropic / Gemini /
/// Responses integration snippets, and one-click local hot-restart when <c>restart_required</c>.
/// </summary>
public sealed partial class KeysViewModel : ModuleViewModelBase, IRefreshable
{
    /// <summary>Model of the examples until the catalog offers others.</summary>
    public const string DefaultSampleModel = "gemini-3.1-flash-lite";

    private bool _rebuildingSampleModels;
    private bool _configKeyConfigured;

    public KeysViewModel(UiAppContext context)
        : base(context, NavigationModule.Keys)
    {
        RebuildSnippets();
    }

    public override string Title => Tr.KeysTitle;

    protected override void OnLanguageChanged()
    {
        ConfigKeySummary = _configKeyConfigured ? Tr.ConfigKeyConfigured : Tr.ConfigKeyNotConfigured;
    }

    public ObservableCollection<ApiKeyRowViewModel> Keys { get; } = [];
    public ObservableCollection<IntegrationSnippetViewModel> Snippets { get; } = [];

    /// <summary>Models to pick for the examples, from the gateway's catalog.</summary>
    public ObservableCollection<string> SampleModelOptions { get; } = [DefaultSampleModel];

    public bool HasKeys => Keys.Count > 0;

    [ObservableProperty]
    private string _configKeySummary = "—";

    [ObservableProperty]
    private string _newKeyName = string.Empty;

    [ObservableProperty]
    private string _lastCreatedSecret = string.Empty;

    [ObservableProperty]
    private string _gatewayBaseUrl = "http://127.0.0.1:18451";

    [ObservableProperty]
    private string _snippetSampleModel = DefaultSampleModel;

    [ObservableProperty]
    private bool _restartRequired;

    /// <summary>Whether a key created just now is still shown (only while its dialog is open).</summary>
    public bool HasCreatedSecret => !string.IsNullOrEmpty(LastCreatedSecret);
    public bool CanLocalHotRestart => RestartRequired && Context.LocalGatewayHost is { IsSupported: true };

    partial void OnLastCreatedSecretChanged(string value)
    {
        OnPropertyChanged(nameof(HasCreatedSecret));
        RebuildSnippets();
    }

    partial void OnGatewayBaseUrlChanged(string value) => RebuildSnippets();
    partial void OnSnippetSampleModelChanged(string? oldValue, string newValue)
    {
        // Rebuilding the options clears the combo box's selection; keep the model it had.
        if (_rebuildingSampleModels && string.IsNullOrEmpty(newValue) && !string.IsNullOrEmpty(oldValue))
        {
            SnippetSampleModel = oldValue;
            return;
        }

        RebuildSnippets();
    }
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

        Task<KeyListDto> listTask = session.ListKeysAsync();
        Task<ConfigViewDto?> cfgTask = TryGetConfigAsync(session);
        Task<ModelCatalogDto?> catalogTask = TryGetModelCatalogAsync(session);

        await Task.WhenAll(listTask, cfgTask, catalogTask).ConfigureAwait(false);
        KeyListDto list = await listTask.ConfigureAwait(false);
        ConfigViewDto? cfg = await cfgTask.ConfigureAwait(false);
        ModelCatalogDto? catalog = await catalogTask.ConfigureAwait(false);

        Context.Dispatcher.Post(() =>
        {
            _configKeyConfigured = list.ConfigKeyConfigured == true;
            ConfigKeySummary = _configKeyConfigured
                ? Tr.ConfigKeyConfigured
                : Tr.ConfigKeyNotConfigured;
            ApplySampleModels(catalog);
            if (cfg is not null)
            {
                RestartRequired = cfg.RestartRequired;
            }

            GatewayProfile? activeProfile = Context.ActiveGateway?.Profile;
            if (activeProfile?.Kind == GatewayProfileKind.RemoteWss || cfg?.Config.Port is > 0 and <= 65535)
            {
                GatewayBaseUrl = PathResolutionRules.ResolveGatewayHttpBaseUrl(
                    activeProfile,
                    cfg?.Config.Bind,
                    cfg?.Config.Port);
            }

            Keys.Clear();
            foreach (KeyDto key in list.Keys ?? [])
            {
                bool isManaged = !string.Equals(key.Source, "config", StringComparison.OrdinalIgnoreCase);
                Keys.Add(new ApiKeyRowViewModel(
                    this,
                    key.Id,
                    string.IsNullOrEmpty(key.Name) ? key.Id : key.Name,
                    isManaged ? Tr.ManagedKey : Tr.ConfigKey,
                    GatewayFormatters.FormatTimestamp(key.Created),
                    isManaged));
            }

            OnPropertyChanged(nameof(HasKeys));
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
            // Keep key list even if config fetch fails.
            return null;
        }
    }

    private static async Task<ModelCatalogDto?> TryGetModelCatalogAsync(AcpSessionClient session)
    {
        try
        {
            return await session.GetModelCatalogAsync().ConfigureAwait(false);
        }
        catch
        {
            // The examples keep the default model without a catalog.
            return null;
        }
    }

    private void ApplySampleModels(ModelCatalogDto? catalog)
    {
        var ids = new List<string>();
        foreach (ModelDto model in catalog?.Models ?? [])
        {
            string id = GatewayFormatters.ModelId(model.Name ?? string.Empty);
            if (id.Length > 0 && !ids.Contains(id, StringComparer.Ordinal))
            {
                ids.Add(id);
            }
        }

        string current = string.IsNullOrWhiteSpace(SnippetSampleModel) ? DefaultSampleModel : SnippetSampleModel;
        if (!ids.Contains(current, StringComparer.Ordinal))
        {
            ids.Insert(0, current);
        }

        _rebuildingSampleModels = true;
        try
        {
            SampleModelOptions.Clear();
            foreach (string id in ids)
            {
                SampleModelOptions.Add(id);
            }
        }
        finally
        {
            _rebuildingSampleModels = false;
        }

        if (!string.Equals(SnippetSampleModel, current, StringComparison.Ordinal))
        {
            SnippetSampleModel = current;
        }
    }

    /// <summary>Creates a managed key, then shows it once in a dialog; closing the dialog forgets it.</summary>
    [RelayCommand]
    public async Task CreateKeyAsync()
    {
        KeyCreatedDto? created = null;
        await RunSafelyAsync(async () =>
        {
            string name = NewKeyName.Trim();
            if (string.IsNullOrEmpty(name))
            {
                throw new InvalidOperationException(Tr.EnterKeyName);
            }

            AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
            created = await session.CreateKeyAsync(name).ConfigureAwait(false);
            Context.Dispatcher.Post(() => NewKeyName = string.Empty);
            await RefreshAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);

        if (created is null || string.IsNullOrEmpty(created.Secret))
        {
            return;
        }

        Context.Dispatcher.Post(() => LastCreatedSecret = created.Secret);
        try
        {
            await Context.Dialogs.ShowAsync(new DialogRequest(Tr.KeyCreated, string.Empty)
            {
                Content = new CreatedKeyViewModel(Context, created.Name, created.Secret),
                PrimaryText = Tr.CopyAndClose,
                CloseText = Tr.Done,
                IsWide = true,
            }).ConfigureAwait(false);
        }
        finally
        {
            Context.Dispatcher.Post(() => LastCreatedSecret = string.Empty);
        }
    }

    [RelayCommand]
    public Task RenameKeyAsync(ApiKeyRowViewModel? item) => RunSafelyAsync(async () =>
    {
        if (item is null || !item.IsManaged)
        {
            return;
        }

        string? nextName = await Context.Dialogs.PromptAsync(Tr.RenameKeyTitle, Tr.RenameKeyMessage(item.Name), item.Name)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(nextName))
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        await session.RenameKeyAsync(item.Id, nextName.Trim()).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }, Tr.KeyRenamed);

    [RelayCommand]
    public Task RevokeKeyAsync(ApiKeyRowViewModel? item) => RunSafelyAsync(async () =>
    {
        if (item is null || !item.IsManaged)
        {
            return;
        }

        bool ok = await Context.Dialogs.ConfirmAsync(Tr.RevokeKeyTitle, Tr.RevokeKeyMessage(item.Name), Tr.Revoke)
            .ConfigureAwait(false);
        if (!ok)
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        await session.RevokeKeyAsync(item.Id).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }, Tr.KeyRevoked);

    [RelayCommand]
    public async Task CopyTextAsync(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        await Context.SystemIntegration.CopyTextAsync(text).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Info, Tr.CopiedToClipboard);
    }

    [RelayCommand]
    public Task LocalHotRestartAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException(Tr.HotRestartUnsupported);
        }

        using (Context.BeginIntentionalLocalLifecycle())
        {
            await host.RestartAsync().ConfigureAwait(false);
        }

        RestartRequired = false;
    }, Tr.LocalServiceRestartedApplied);

    public void RebuildSnippets()
    {
        string baseUrl = GatewayBaseUrl.TrimEnd('/');
        string key = string.IsNullOrEmpty(LastCreatedSecret) ? "YOUR_API_KEY" : LastCreatedSecret;
        string model = string.IsNullOrWhiteSpace(SnippetSampleModel) ? DefaultSampleModel : SnippetSampleModel.Trim();

        Snippets.Clear();
        Snippets.Add(new IntegrationSnippetViewModel(
            "OpenAI Chat Completions",
            $"{baseUrl}/v1/chat/completions",
            $"curl -s {baseUrl}/v1/chat/completions \\\n  -H \"Authorization: Bearer {key}\" \\\n  -H \"Content-Type: application/json\" \\\n  -d '{{\"model\":\"{model}\",\"messages\":[{{\"role\":\"user\",\"content\":\"Hello\"}}]}}'"));
        Snippets.Add(new IntegrationSnippetViewModel(
            "Anthropic Messages",
            $"{baseUrl}/v1/messages",
            $"curl -s {baseUrl}/v1/messages \\\n  -H \"x-api-key: {key}\" \\\n  -H \"anthropic-version: 2023-06-01\" \\\n  -H \"Content-Type: application/json\" \\\n  -d '{{\"model\":\"{model}\",\"max_tokens\":1024,\"messages\":[{{\"role\":\"user\",\"content\":\"Hello\"}}]}}'"));
        Snippets.Add(new IntegrationSnippetViewModel(
            "OpenAI Responses",
            $"{baseUrl}/v1/responses",
            $"curl -s {baseUrl}/v1/responses \\\n  -H \"Authorization: Bearer {key}\" \\\n  -H \"Content-Type: application/json\" \\\n  -d '{{\"model\":\"{model}\",\"input\":\"Hello\"}}'"));
        Snippets.Add(new IntegrationSnippetViewModel(
            "Gemini Native",
            $"{baseUrl}/v1beta/models/{model}:generateContent",
            $"curl -s {baseUrl}/v1beta/models/{model}:generateContent \\\n  -H \"x-goog-api-key: {key}\" \\\n  -H \"Content-Type: application/json\" \\\n  -d '{{\"contents\":[{{\"parts\":[{{\"text\":\"Hello\"}}]}}]}}'"));
    }
}
