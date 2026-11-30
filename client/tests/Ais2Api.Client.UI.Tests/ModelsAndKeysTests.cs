// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The models page's search and the API keys page's sample model, new key dialog and failures.</summary>
public sealed class ModelsAndKeysTests
{
    private static readonly ModelCatalogDto TwoModels = new()
    {
        Source = "saved",
        Models =
        [
            new ModelDto { Name = "models/gemini-3.1-flash-lite", DisplayName = "Flash Lite", OutputTokenLimit = 65536 },
            new ModelDto { Name = "models/gemini-3.1-pro", DisplayName = "Pro", OutputTokenLimit = 65536 },
        ],
    };

    private static readonly KeyListDto OneKey = new()
    {
        ConfigKeyConfigured = false,
        Keys = [new KeyDto { Id = "demo-key-1", Name = "Demo key", Source = "managed", Created = 1800000000 }],
    };

    [Fact]
    public async Task ModelSearch_FiltersByIdOrName_AndReportsNoMatch()
    {
        await using Harness h = await Harness.StartAsync(catalogFails: false, createFails: false);
        ModelsViewModel models = h.Shell.Models;
        await models.RefreshAsync();
        Assert.True(models.HasModels);
        Assert.Equal(2, models.Models.Count);
        Assert.Equal("65,536", models.Models[0].OutputLimitText);

        models.SearchQuery = "pro";
        Assert.Equal("gemini-3.1-pro", Assert.Single(models.Models).StrippedId);
        Assert.False(models.HasNoMatch);

        models.SearchQuery = "flash lite";
        Assert.Equal("gemini-3.1-flash-lite", Assert.Single(models.Models).StrippedId);

        models.SearchQuery = "nothing-matches";
        Assert.Empty(models.Models);
        Assert.True(models.HasNoMatch);

        models.SearchQuery = string.Empty;
        Assert.Equal(2, models.Models.Count);
        Assert.False(models.HasNoMatch);
    }

    [Fact]
    public async Task SampleModel_ComesFromTheCatalog_AndRebuildsEveryExample()
    {
        await using Harness h = await Harness.StartAsync(catalogFails: false, createFails: false);
        KeysViewModel keys = h.Shell.Keys;
        await keys.RefreshAsync();
        Assert.Equal(["gemini-3.1-flash-lite", "gemini-3.1-pro"], keys.SampleModelOptions);
        Assert.True(keys.HasKeys);
        Assert.Equal("托管密钥 · 创建于 " + keys.Keys[0].CreatedText, keys.Keys[0].Description);
        Assert.Same(keys, keys.Keys[0].Owner);
        Assert.False(keys.RestartRequired);
        Assert.False(keys.CanLocalHotRestart);
        Assert.All(keys.Snippets, s => Assert.Contains(KeysViewModel.DefaultSampleModel, s.Snippet, StringComparison.Ordinal));

        keys.SnippetSampleModel = "gemini-3.1-pro";
        Assert.Equal(4, keys.Snippets.Count);
        Assert.All(keys.Snippets, s => Assert.Contains("gemini-3.1-pro", s.Snippet, StringComparison.Ordinal));

        // Refreshing rebuilds the options but keeps the chosen model.
        await keys.RefreshAsync();
        Assert.Equal("gemini-3.1-pro", keys.SnippetSampleModel);
        Assert.Equal(2, keys.SampleModelOptions.Count);
    }

    [Fact]
    public async Task SampleModel_KeepsTheDefault_WhenTheCatalogFails()
    {
        await using Harness h = await Harness.StartAsync(catalogFails: true, createFails: false);
        KeysViewModel keys = h.Shell.Keys;
        await keys.RefreshAsync();
        Assert.False(keys.HasError);
        Assert.Equal([KeysViewModel.DefaultSampleModel], keys.SampleModelOptions);
        Assert.Equal(KeysViewModel.DefaultSampleModel, keys.SnippetSampleModel);
        Assert.Single(keys.Keys);
    }

    [Fact]
    public async Task CreateKey_ShowsNoDialog_WhenTheNameIsMissingOrTheGatewayRefuses()
    {
        await using Harness h = await Harness.StartAsync(catalogFails: false, createFails: true);
        KeysViewModel keys = h.Shell.Keys;
        await keys.RefreshAsync();

        keys.NewKeyName = "   ";
        await keys.CreateKeyAsync();
        Assert.True(keys.HasError);
        Assert.DoesNotContain(h.Dialogs.Requests, r => r.Content is CreatedKeyViewModel);

        keys.NewKeyName = "Demo app";
        await keys.CreateKeyAsync();
        Assert.True(keys.HasError);
        Assert.DoesNotContain(h.Dialogs.Requests, r => r.Content is CreatedKeyViewModel);
        Assert.Equal(string.Empty, keys.LastCreatedSecret);
        Assert.Equal("Demo app", keys.NewKeyName);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private MockAcpServer? _server;

        public MainShellViewModel Shell { get; private set; } = null!;

        public FakeDialogService Dialogs { get; private set; } = null!;

        public static async Task<Harness> StartAsync(bool catalogFails, bool createFails)
        {
            (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
            var server = new MockAcpServer(serverT, (method, _, _, _) =>
            {
                AcpRpcResponseEnvelope response = method switch
                {
                    AcpMethods.ModelsCatalog when catalogFails => Refused("catalog unavailable"),
                    AcpMethods.ModelsCatalog => MockAcpServer.Ok(TwoModels, AcpJsonContext.Default.ModelCatalogDto),
                    AcpMethods.KeysList => MockAcpServer.Ok(OneKey, AcpJsonContext.Default.KeyListDto),
                    AcpMethods.KeysCreate when createFails => Refused("key store is read-only"),
                    AcpMethods.ConfigGet => MockAcpServer.Ok(
                        new ConfigViewDto { Config = new GatewayConfigDto { Bind = "127.0.0.1", Port = 18451 } },
                        AcpJsonContext.Default.ConfigViewDto),
                    _ => MockAcpServer.OkJson("{}"),
                };
                return Task.FromResult<AcpRpcResponseEnvelope?>(response);
            });
            await server.StartAsync();

            var (ctx, dialogs, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
            var shell = new MainShellViewModel(ctx);
            await shell.WorkspaceConnect.AttachLocalIpcAsync();
            return new Harness { _server = server, Shell = shell, Dialogs = dialogs };
        }

        public async ValueTask DisposeAsync()
        {
            await Shell.DisposeAsync();
            if (_server is not null)
            {
                await _server.DisposeAsync();
            }
        }

        private static AcpRpcResponseEnvelope Refused(string message) => new()
        {
            Ok = false,
            Error = new AcpErrorPayload { Status = 503, Code = "unavailable", Message = message },
        };
    }
}
