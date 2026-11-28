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
        : base(context, NavigationModule.Keys, "API 密钥")
    {
        RebuildSnippets();
    }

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
                ? "配置文件 api_key：已配置"
                : "配置文件 api_key：未配置（仅使用托管密钥或免鉴权）";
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
                    isManaged ? "托管密钥" : "配置密钥",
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
            throw new InvalidOperationException("请输入密钥名称。");
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        KeyCreatedDto created = await session.CreateKeyAsync(name).ConfigureAwait(false);
        Context.Dispatcher.Post(() =>
        {
            LastCreatedSecret = created.Secret;
            NewKeyName = string.Empty;
        });
        await RefreshAsync().ConfigureAwait(false);
    }, "已创建新 API 密钥", "明文密钥仅显示一次，请及时复制保存。");

    [RelayCommand]
    public Task RenameKeyAsync(ApiKeyRowViewModel? item) => RunSafelyAsync(async () =>
    {
        if (item is null || !item.IsManaged)
        {
            return;
        }

        string? nextName = await Context.Dialogs.PromptAsync("重命名 API 密钥", $"请输入密钥 {item.Name} 的新名称：", item.Name)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(nextName))
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.RenameKeyAsync(item.Id, nextName.Trim()).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }, "密钥名称已更新");

    [RelayCommand]
    public Task RevokeKeyAsync(ApiKeyRowViewModel? item) => RunSafelyAsync(async () =>
    {
        if (item is null || !item.IsManaged)
        {
            return;
        }

        bool ok = await Context.Dialogs.ConfirmAsync("吊销 API 密钥", $"确定要吊销密钥 {item.Name} 吗？", "吊销")
            .ConfigureAwait(false);
        if (!ok)
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        await session.RevokeKeyAsync(item.Id).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }, "密钥已吊销");

    [RelayCommand]
    public async Task CopyTextAsync(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        await Context.SystemIntegration.CopyTextAsync(text).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Info, "已复制到剪贴板");
    }

    [RelayCommand]
    public Task LocalHotRestartAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException("当前平台不支持本机服务热重启。");
        }

        await host.RestartAsync().ConfigureAwait(false);
        RestartRequired = false;
    }, "本机服务已重启并应用配置");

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
