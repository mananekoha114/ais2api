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
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record ApiKeyRowViewModel(
    string Id,
    string Name,
    string SourceLabel,
    string CreatedText,
    bool IsManaged);

public sealed record IntegrationSnippetViewModel(string Title, string EndpointPath, string Snippet);

/// <summary>
/// Module 5: Managed and config API key administration, copyable OpenAI / Anthropic / Gemini /
/// Responses integration snippets, and one-click local hot-restart when <c>restart_required</c>.
/// </summary>
public sealed partial class KeysViewModel : ModuleViewModelBase
{
    public KeysViewModel(UiAppContext context)
        : base(context, NavigationModule.Keys)
    {
        RebuildSnippets();
    }

    public override string Title => Tr.KeysTitle;

    public ObservableCollection<ApiKeyRowViewModel> Keys { get; } = [];
    public ObservableCollection<IntegrationSnippetViewModel> Snippets { get; } = [];

    [ObservableProperty]
    private string _configKeySummary = "—";

    [ObservableProperty]
    private string _newKeyName = string.Empty;

    [ObservableProperty]
    private string _lastCreatedSecret = string.Empty;

    [ObservableProperty]
    private string _gatewayBaseUrl = "http://127.0.0.1:18451";

    [ObservableProperty]
    private string _snippetSampleModel = "gemini-3.1-flash-lite";

    [ObservableProperty]
    private bool _restartRequired;

    public bool HasCreatedSecret => !string.IsNullOrEmpty(LastCreatedSecret);
    public bool CanLocalHotRestart => RestartRequired && Context.LocalGatewayHost is { IsSupported: true };

    partial void OnLastCreatedSecretChanged(string value)
    {
        OnPropertyChanged(nameof(HasCreatedSecret));
        RebuildSnippets();
    }

    partial void OnGatewayBaseUrlChanged(string value) => RebuildSnippets();
    partial void OnSnippetSampleModelChanged(string value) => RebuildSnippets();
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

        KeyListDto list = await session.ListKeysAsync().ConfigureAwait(false);
        ConfigViewDto? cfg = null;
        try
        {
            cfg = await session.GetConfigAsync().ConfigureAwait(false);
        }
        catch
        {
            // Keep key list even if config fetch fails.
        }

        Context.Dispatcher.Post(() =>
        {
            ConfigKeySummary = list.ConfigKeyConfigured == true
                ? Tr.ConfigKeyConfigured
                : Tr.ConfigKeyNotConfigured;
            if (cfg is not null)
            {
                RestartRequired = cfg.RestartRequired;
                if (cfg.Config.Port is > 0 and <= 65535)
                {
                    GatewayBaseUrl = PathResolutionRules.BuildLocalBaseUrl(cfg.Config.Bind, (ushort)cfg.Config.Port.Value);
                }
            }

            Keys.Clear();
            foreach (KeyDto key in list.Keys)
            {
                bool isManaged = !string.Equals(key.Source, "config", StringComparison.OrdinalIgnoreCase);
                Keys.Add(new ApiKeyRowViewModel(
                    key.Id,
                    string.IsNullOrEmpty(key.Name) ? key.Id : key.Name,
                    isManaged ? Tr.ManagedKey : Tr.ConfigKey,
                    GatewayFormatters.FormatTimestamp(key.Created),
                    isManaged));
            }
        });
    });

    [RelayCommand]
    public Task CreateKeyAsync() => RunSafelyAsync(async () =>
    {
        string name = NewKeyName.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw new InvalidOperationException(Tr.EnterKeyName);
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        KeyCreatedDto created = await session.CreateKeyAsync(name).ConfigureAwait(false);
        Context.Dispatcher.Post(() =>
        {
            LastCreatedSecret = created.Secret;
            NewKeyName = string.Empty;
        });
        await RefreshAsync().ConfigureAwait(false);
    }, Tr.KeyCreated, Tr.KeyCreatedDetail);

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

        await host.RestartAsync().ConfigureAwait(false);
        RestartRequired = false;
    }, Tr.LocalServiceRestartedApplied);

    public void RebuildSnippets()
    {
        string baseUrl = GatewayBaseUrl.TrimEnd('/');
        string key = string.IsNullOrEmpty(LastCreatedSecret) ? "YOUR_API_KEY" : LastCreatedSecret;
        string model = string.IsNullOrWhiteSpace(SnippetSampleModel) ? "gemini-3.1-flash-lite" : SnippetSampleModel.Trim();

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
