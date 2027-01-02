// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Logging;
using Avalonia.Styling;
using Avalonia.Threading;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// Proxy pool configuration editing, active health check &amp; 429 handling, and account proxy routing UI flows.
/// </summary>
public sealed class ProxyPoolUiTests
{
    [Fact]
    public async Task ConfigViewModel_ProxyPoolEdit_RedactedPreservation_CheckAnd429Handling()
    {
        var savedPatches = new List<GatewayConfigDto>();
        var checkCalls = new List<string?>();
        bool failCheckWith429 = false;
        ProxyPoolStatusDto liveStatus = new()
        {
            Enabled = true,
            FailoverPolicy = "strict",
            HealthCheckIntervalSeconds = 300,
            Proxies =
            [
                new ProxyNodeStatusDto
                {
                    Id = "us-west",
                    Name = "US West",
                    UrlRedacted = "socks5://***@us-west.proxy.example.com:1080",
                    HasCredentials = true,
                    Enabled = true,
                    Relay = true,
                    Status = "healthy",
                    LastLatencyMs = 82,
                    BoundAccounts = 2,
                },
            ],
        };

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, (method, p, _, _) =>
        {
            AcpRpcResponseEnvelope resp = method switch
            {
                AcpMethods.ConfigGet => MockAcpServer.Ok(new ConfigViewDto
                {
                    Config = new GatewayConfigDto
                    {
                        DataDir = "/srv/demo",
                        ProxyPool = new ProxyPoolConfigDto
                        {
                            Enabled = true,
                            FailoverPolicy = "strict",
                            HealthCheckIntervalSeconds = 300,
                            HealthCheckTimeoutSeconds = 10,
                            HealthCheckUrl = "https://www.gstatic.com/generate_204",
                            FailureThreshold = 3,
                            RecoverySeconds = 300,
                            Proxies =
                            [
                                new ProxyPoolEntryDto
                                {
                                    Id = "us-west",
                                    Name = "US West",
                                    Url = "socks5://***@us-west.proxy.example.com:1080",
                                    Enabled = true,
                                    Relay = true,
                                },
                            ],
                        },
                    },
                    ConfigFile = "/srv/demo/config.json",
                }, AcpJsonContext.Default.ConfigViewDto),
                AcpMethods.ProxiesStatus => MockAcpServer.Ok(liveStatus, AcpJsonContext.Default.ProxyPoolStatusDto),
                AcpMethods.ProxiesCheck => HandleProxyCheck(p),
                AcpMethods.ConfigValidate => MockAcpServer.OkJson("""{"ok":true}"""),
                AcpMethods.ConfigPatch => HandlePatch(p),
                _ => MockAcpServer.OkJson("{}"),
            };
            return Task.FromResult<AcpRpcResponseEnvelope?>(resp);
        });
        await server.StartAsync();

        AcpRpcResponseEnvelope HandleProxyCheck(JsonElement? p)
        {
            string? id = p is { ValueKind: JsonValueKind.Object } obj &&
                         obj.TryGetProperty("proxy_id", out JsonElement val) &&
                         val.ValueKind == JsonValueKind.String
                ? val.GetString()
                : null;
            checkCalls.Add(id);

            if (failCheckWith429)
            {
                return new AcpRpcResponseEnvelope
                {
                    Ok = false,
                    Error = new AcpErrorPayload
                    {
                        Status = 429,
                        Code = "proxy_check_in_progress",
                        Message = "Proxy health check already running",
                    },
                };
            }

            liveStatus = liveStatus with
            {
                Proxies =
                [
                    liveStatus.Proxies[0] with { Status = "degraded", LastLatencyMs = 420, LastError = "slow response" },
                ],
            };
            return MockAcpServer.Ok(liveStatus, AcpJsonContext.Default.ProxyPoolStatusDto);
        }

        AcpRpcResponseEnvelope HandlePatch(JsonElement? p)
        {
            GatewayConfigDto patch = p!.Value.GetProperty("patch").Deserialize(AcpJsonContext.Default.GatewayConfigDto)!;
            savedPatches.Add(patch);
            return MockAcpServer.Ok(new ConfigSavedDto { Saved = true, Applied = true, RestartRequired = false }, AcpJsonContext.Default.ConfigSavedDto);
        }

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        ConfigViewModel config = shell.Config;
        await config.RefreshAsync();

        // Loaded existing node with redacted credentials & live status.
        Assert.False(config.HasValidationIssues);
        Assert.False(config.HasUnsavedChanges);
        ConfigProxyNodeRowViewModel existing = Assert.Single(config.ProxyPoolRows);
        Assert.Equal("us-west", existing.Id);
        Assert.True(existing.HasLiveStatus);
        Assert.True(existing.CanCheck);
        Assert.True(config.CheckAllProxiesCommand.CanExecute(null));
        Assert.True(existing.HasCredentialHint);
        Assert.Equal(SemanticTone.Success, existing.StatusTone);
        Assert.Equal("82 ms", existing.LatencyText);

        // RelayModeIndex ignores transient out-of-range values such as -1.
        existing.RelayModeIndex = -1;
        Assert.True(existing.Relay);

        // Typing a plaintext credential URL or disabling the node disables per-node Check and Check All.
        existing.Url = "socks5://user:newpass@us-west.proxy.example.com:1080";
        Assert.False(existing.HasLiveStatus);
        Assert.False(existing.CanCheck);
        Assert.False(existing.CheckCommand.CanExecute(null));
        Assert.False(config.CheckAllProxiesCommand.CanExecute(null));
        Assert.Equal(Tr.ProxyPoolNodeUnsaved, existing.StatusText);

        config.RevertChangesCommand.Execute(null);
        existing = Assert.Single(config.ProxyPoolRows);
        Assert.True(existing.HasLiveStatus);
        Assert.True(existing.CanCheck);
        Assert.True(config.CheckAllProxiesCommand.CanExecute(null));

        // Toggling Enabled off on a saved enabled node disables Check until saved.
        existing.Enabled = false;
        Assert.False(existing.CanCheck);
        Assert.False(existing.CheckCommand.CanExecute(null));
        Assert.False(config.CheckAllProxiesCommand.CanExecute(null));
        existing.Enabled = true;
        Assert.True(existing.CanCheck);

        // Editing proxy_pool is hot-reloadable (DraftRequiresRestart stays false).
        config.ProxyPoolFailoverPolicyIndex = 1; // sticky_failover
        existing.Name = "US West Primary";
        Assert.True(config.HasUnsavedChanges);
        Assert.False(config.DraftRequiresRestart);
        Assert.False(config.HasValidationIssues);
        Assert.False(config.CheckAllProxiesCommand.CanExecute(null));

        // Adding a new node with ***@ is blocked locally.
        config.AddProxyPoolNodeCommand.Execute(null);
        ConfigProxyNodeRowViewModel added = config.ProxyPoolRows[1];
        added.Id = "jp-east";
        added.Name = "JP East";
        added.Url = "http://***@jp.proxy.example.com:8080";
        Assert.True(config.HasValidationIssues);
        Assert.True(added.HasError);

        // Supplying real credentials clears validation and saves cleanly; afterwards the row redacts its URL.
        added.Url = "http://user:secret@jp.proxy.example.com:8080";
        added.RelayModeIndex = 2; // Force Off (false)
        Assert.False(config.HasValidationIssues);
        Assert.False(added.HasError);

        await config.SaveAsync();
        Assert.False(config.HasError, config.ErrorMessage);
        Assert.False(config.HasUnsavedChanges);
        GatewayConfigDto saved = Assert.Single(savedPatches);
        Assert.NotNull(saved.ProxyPool);
        Assert.Equal("sticky_failover", saved.ProxyPool!.FailoverPolicy);
        Assert.Equal(2, saved.ProxyPool.Proxies!.Count);
        Assert.Equal("socks5://***@us-west.proxy.example.com:1080", saved.ProxyPool.Proxies[0].Url);
        Assert.Equal("http://user:secret@jp.proxy.example.com:8080", saved.ProxyPool.Proxies[1].Url);
        Assert.False(saved.ProxyPool.Proxies[1].Relay);
        Assert.Equal("http://***@jp.proxy.example.com:8080", added.Url);
        Assert.True(added.HasCredentialHint);

        // Active check (per-node and check-all) updates live status and emits Warning when degraded.
        await existing.CheckCommand.ExecuteAsync(null);
        Assert.Equal(SemanticTone.Caution, existing.StatusTone);
        Assert.Equal("420 ms", existing.LatencyText);
        Assert.Equal("slow response", existing.LastError);
        Assert.Equal("us-west", Assert.Single(checkCalls));
        Assert.Contains(ctx.Notifications.Active, static n => n.Severity == NotificationSeverity.Warning && n.Title == Tr.ProxyCheckIssuesTitle);

        await config.CheckAllProxiesCommand.ExecuteAsync(null);
        Assert.Equal(2, checkCalls.Count);
        Assert.Null(checkCalls[1]);

        // 429 proxy_check_in_progress notifies cleanly as a warning without leaving HasError set.
        failCheckWith429 = true;
        await config.CheckAllProxiesCommand.ExecuteAsync(null);
        Assert.False(config.HasError);
        Assert.False(config.IsCheckingProxyPool);
        Assert.Contains(ctx.Notifications.Active, static n => n.Severity == NotificationSeverity.Warning && n.Title == Tr.ProxyCheckBusyTitle);
    }

    [Fact]
    public async Task ConfigViewModel_CheckCommands_HandleRpcTimeoutWithoutCrashingUi()
    {
        var releaseChecks = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ProxyPoolStatusDto liveStatus = new()
        {
            Enabled = true,
            FailoverPolicy = "strict",
            HealthCheckIntervalSeconds = 300,
            Proxies =
            [
                new ProxyNodeStatusDto
                {
                    Id = "us-west",
                    Name = "US West",
                    UrlRedacted = "http://us-west.proxy.example.com:8080",
                    Enabled = true,
                    Status = "healthy",
                    LastLatencyMs = 45,
                },
            ],
        };

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, async (method, _, _, _) =>
        {
            if (method == AcpMethods.ProxiesCheck)
            {
                await releaseChecks.Task.ConfigureAwait(false);
                return MockAcpServer.Ok(liveStatus, AcpJsonContext.Default.ProxyPoolStatusDto);
            }

            return method switch
            {
                AcpMethods.ConfigGet => MockAcpServer.Ok(new ConfigViewDto
                {
                    Config = new GatewayConfigDto
                    {
                        DataDir = "/srv/demo",
                        ProxyPool = new ProxyPoolConfigDto
                        {
                            Enabled = true,
                            FailoverPolicy = "strict",
                            Proxies =
                            [
                                new ProxyPoolEntryDto
                                {
                                    Id = "us-west",
                                    Name = "US West",
                                    Url = "http://us-west.proxy.example.com:8080",
                                    Enabled = true,
                                },
                            ],
                        },
                    },
                    ConfigFile = "/srv/demo/config.json",
                }, AcpJsonContext.Default.ConfigViewDto),
                AcpMethods.ProxiesStatus => MockAcpServer.Ok(liveStatus, AcpJsonContext.Default.ProxyPoolStatusDto),
                _ => MockAcpServer.OkJson("{}"),
            };
        });
        await server.StartAsync();

        try
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
            await using var shell = new MainShellViewModel(ctx);
            await shell.WorkspaceConnect.AttachLocalIpcAsync();
            ConfigViewModel config = shell.Config;
            config.ProxyCheckTimeoutOverride = TimeSpan.FromMilliseconds(50);
            await config.RefreshAsync();

            ConfigProxyNodeRowViewModel row = Assert.Single(config.ProxyPoolRows);
            Assert.True(row.CheckCommand.CanExecute(null));
            Assert.True(config.CheckAllProxiesCommand.CanExecute(null));

            // Both commands catch RPC timeout cleanly without throwing onto the UI thread.
            await row.CheckCommand.ExecuteAsync(null);
            Assert.False(config.IsCheckingProxyPool);
            Assert.False(row.IsChecking);
            Assert.Contains(ctx.Notifications.Active, static n => n.Severity == NotificationSeverity.Warning && n.Title == Tr.ProxyCheckTimedOutTitle);

            await config.CheckAllProxiesCommand.ExecuteAsync(null);
            Assert.False(config.IsCheckingProxyPool);
            Assert.Contains(ctx.Notifications.Active, static n => n.Severity == NotificationSeverity.Warning && n.Title == Tr.ProxyCheckTimedOutTitle);
        }
        finally
        {
            releaseChecks.TrySetResult();
        }
    }

    [Fact]
    public async Task ConfigViewModel_SaveAsync_DoesNotOverwriteUrlEditedWhileInFlight()
    {
        var patchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, async (method, _, _, _) =>
        {
            if (method == AcpMethods.ConfigPatch)
            {
                patchEntered.TrySetResult();
                await releasePatch.Task.ConfigureAwait(false);
                return MockAcpServer.Ok(new ConfigSavedDto { Saved = true, Applied = true }, AcpJsonContext.Default.ConfigSavedDto);
            }

            return method switch
            {
                AcpMethods.ConfigGet => MockAcpServer.Ok(new ConfigViewDto
                {
                    Config = new GatewayConfigDto { DataDir = "/srv/demo" },
                    ConfigFile = "/srv/demo/config.json",
                }, AcpJsonContext.Default.ConfigViewDto),
                AcpMethods.ConfigValidate => MockAcpServer.OkJson("""{"ok":true}"""),
                AcpMethods.ProxiesStatus => MockAcpServer.Ok(new ProxyPoolStatusDto(), AcpJsonContext.Default.ProxyPoolStatusDto),
                _ => MockAcpServer.OkJson("{}"),
            };
        });
        await server.StartAsync();

        try
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
            await using var shell = new MainShellViewModel(ctx);
            await shell.WorkspaceConnect.AttachLocalIpcAsync();
            ConfigViewModel config = shell.Config;
            await config.RefreshAsync();

            config.AddProxyPoolNodeCommand.Execute(null);
            ConfigProxyNodeRowViewModel row = Assert.Single(config.ProxyPoolRows);
            row.Id = "us-west";
            row.Url = "socks5://user:firstpass@us-west.proxy.example.com:1080";

            Task saveTask = config.SaveAsync();
            await patchEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // User edits URL while PatchConfigAsync is in flight.
            row.Url = "socks5://user:secondpass@us-west2.proxy.example.com:1080";
            releasePatch.TrySetResult();
            await saveTask;

            Assert.Equal("socks5://user:secondpass@us-west2.proxy.example.com:1080", row.Url);
            Assert.True(config.HasUnsavedChanges);
        }
        finally
        {
            releasePatch.TrySetResult();
        }
    }

    [Fact]
    public async Task AccountsViewModel_ProxyDisplay_OrphanPreservation_AndBindingUpdates()
    {
        var updatePayloads = new List<string>();
        var currentAccounts = new List<AccountDto>
        {
            new()
            {
                Id = "acc-1",
                Name = "Primary",
                Email = "primary@example.com",
                ProxyId = "us-west",
                ProxyPinned = true,
                EffectiveProxyId = "us-west",
                ProxyStatus = "healthy",
            },
            new()
            {
                Id = "acc-orphan",
                Name = "Orphaned",
                Email = "orphan@example.com",
                ProxyId = "deleted-node",
                ProxyPinned = true,
                EffectiveProxyId = string.Empty,
                ProxyStatus = "missing",
            },
        };

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, (method, p, _, _) =>
        {
            AcpRpcResponseEnvelope resp = method switch
            {
                AcpMethods.AccountsList => MockAcpServer.Ok(
                    new AccountsListResponse { Accounts = currentAccounts, PreferredAccountId = "acc-1" },
                    AcpJsonContext.Default.AccountsListResponse),
                AcpMethods.ProxiesStatus => MockAcpServer.Ok(
                    new ProxyPoolStatusDto
                    {
                        Enabled = true,
                        FailoverPolicy = "strict",
                        HealthCheckIntervalSeconds = 300,
                        Proxies =
                        [
                            new ProxyNodeStatusDto
                            {
                                Id = "us-west",
                                Name = "US West",
                                UrlRedacted = "socks5://***@us-west.proxy.example.com:1080",
                                Enabled = true,
                                Status = "healthy",
                                LastLatencyMs = 75,
                                BoundAccounts = 1,
                            },
                        ],
                    },
                    AcpJsonContext.Default.ProxyPoolStatusDto),
                AcpMethods.AccountsFingerprint => MockAcpServer.Ok(
                    new FingerprintViewDto { Seed = 1001, Backend = "auto", EffectiveBackend = "spidermonkey" },
                    AcpJsonContext.Default.FingerprintViewDto),
                AcpMethods.AccountsUpdate => HandleAccountUpdate(p),
                _ => MockAcpServer.OkJson("{}"),
            };
            return Task.FromResult<AcpRpcResponseEnvelope?>(resp);
        });
        await server.StartAsync();

        AcpRpcResponseEnvelope HandleAccountUpdate(JsonElement? p)
        {
            string raw = p!.Value.GetRawText();
            updatePayloads.Add(raw);
            string id = p.Value.GetProperty("id").GetString()!;
            int idx = currentAccounts.FindIndex(a => a.Id == id);
            AccountDto existing = currentAccounts[idx];
            if (p.Value.TryGetProperty("name", out JsonElement nameEl))
            {
                existing = existing with { Name = nameEl.GetString() };
            }

            if (p.Value.TryGetProperty("proxy_id", out JsonElement proxyEl))
            {
                string nextProxy = proxyEl.GetString() ?? string.Empty;
                existing = existing with
                {
                    ProxyId = nextProxy,
                    ProxyPinned = nextProxy.Length > 0,
                    EffectiveProxyId = nextProxy,
                    ProxyStatus = nextProxy switch
                    {
                        "" => "unassigned",
                        "direct" => "direct",
                        "global" => "global",
                        _ => "healthy",
                    },
                };
            }

            currentAccounts[idx] = existing;
            return MockAcpServer.Ok(existing, AcpJsonContext.Default.AccountDto);
        }

        var (ctx, dialogs, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        dialogs.PromptResult = "Orphaned Renamed";
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        AccountsViewModel accounts = shell.Accounts;
        await accounts.RefreshAsync();

        AccountRowViewModel primary = accounts.Accounts.Single(static r => r.Id == "acc-1");
        Assert.True(primary.HasProxyInfo);
        Assert.Equal("US West", primary.ProxyExitText);
        Assert.Equal(SemanticTone.Success, primary.ProxyStatusTone);

        // Selecting an account with an orphaned bound proxy preserves it in the dropdown without enabling Save.
        AccountRowViewModel orphan = accounts.Accounts.Single(static r => r.Id == "acc-orphan");
        Assert.Equal(SemanticTone.Critical, orphan.ProxyStatusTone);
        accounts.OpenDetailsCommand.Execute(orphan);
        await TestWait.UntilAsync(() => accounts.HasFingerprint, "the fingerprint loaded");
        Assert.Equal("deleted-node", accounts.SelectedAccountProxyId);
        Assert.True(accounts.SelectedAccountProxyChoice!.IsMissing);
        Assert.False(accounts.CanSaveAccountProxy);

        // Renaming the account omits proxy_id on the wire so the bound proxy is not clobbered.
        await accounts.RenameAccountAsync(orphan);
        Assert.DoesNotContain("\"proxy_id\"", updatePayloads[0]);
        Assert.Equal("deleted-node", accounts.SelectedAccountProxyId);

        // Switching to Auto ("") explicitly sends "proxy_id": "" to unpin.
        accounts.SelectedAccountProxyChoice = accounts.AccountProxyChoices.Single(static c => c.Key == string.Empty);
        Assert.True(accounts.CanSaveAccountProxy);
        await accounts.SaveAccountProxyAsync();
        Assert.Contains("\"proxy_id\":\"\"", updatePayloads[1]);
        Assert.False(accounts.IsAccountProxyDirty);
        Assert.False(orphan.Dto.ProxyPinned);

        // Pinning to a configured pool node sends "proxy_id": "us-west".
        accounts.SelectedAccountProxyChoice = accounts.AccountProxyChoices.Single(static c => c.Key == "us-west");
        Assert.True(accounts.CanSaveAccountProxy);
        await accounts.SaveAccountProxyAsync();
        Assert.Contains("\"proxy_id\":\"us-west\"", updatePayloads[2]);
        Assert.True(orphan.Dto.ProxyPinned);
        Assert.Equal("US West", orphan.ProxyExitText);
    }

    [Fact]
    public async Task AccountsViewModel_DegradesGracefully_WhenGatewayLacksProxiesStatus()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, static (method, _, _, _) =>
        {
            AcpRpcResponseEnvelope resp = method switch
            {
                AcpMethods.AccountsList => MockAcpServer.Ok(
                    new AccountsListResponse
                    {
                        Accounts = [new AccountDto { Id = "legacy-1", Name = "Legacy", Email = "legacy@example.com" }],
                    },
                    AcpJsonContext.Default.AccountsListResponse),
                AcpMethods.ProxiesStatus => new AcpRpcResponseEnvelope
                {
                    Ok = false,
                    Error = new AcpErrorPayload { Status = 404, Code = "acp_method_not_found", Message = "Unknown method" },
                },
                _ => MockAcpServer.OkJson("{}"),
            };
            return Task.FromResult<AcpRpcResponseEnvelope?>(resp);
        });
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        AccountsViewModel accounts = shell.Accounts;
        await accounts.RefreshAsync();

        Assert.False(accounts.HasError, accounts.ErrorMessage);
        AccountRowViewModel row = Assert.Single(accounts.Accounts);
        Assert.False(row.HasProxyInfo);
        Assert.Equal(["", "global", "direct"], accounts.AccountProxyChoices.Select(static c => c.Key));
    }

    [Fact]
    public async Task AccountsViewModel_TransientProxyStatusFailure_KeepsLastKnownNodes_AndHandlesUnloadedState()
    {
        bool failProxiesStatus = false;
        ProxyPoolStatusDto poolStatus = new()
        {
            Enabled = true,
            FailoverPolicy = "strict",
            Proxies =
            [
                new ProxyNodeStatusDto
                {
                    Id = "us-west",
                    Name = "US West",
                    UrlRedacted = "http://us-west.proxy.example.com:8080",
                    Enabled = true,
                    Status = "healthy",
                },
                new ProxyNodeStatusDto
                {
                    Id = "eu-central",
                    Name = "EU Central",
                    UrlRedacted = "http://eu-central.proxy.example.com:8080",
                    Enabled = true,
                    Status = "healthy",
                },
            ],
        };

        List<AccountDto> accountList =
        [
            new()
            {
                Id = "acc-1",
                Name = "Primary",
                Email = "primary@example.com",
                ProxyId = "us-west",
                ProxyPinned = true,
                EffectiveProxyId = "us-west",
                ProxyStatus = "healthy",
            },
        ];

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, (method, _, _, _) =>
        {
            AcpRpcResponseEnvelope resp = method switch
            {
                AcpMethods.AccountsList => MockAcpServer.Ok(
                    new AccountsListResponse { Accounts = accountList, PreferredAccountId = "acc-1" },
                    AcpJsonContext.Default.AccountsListResponse),
                AcpMethods.ProxiesStatus => failProxiesStatus
                    ? new AcpRpcResponseEnvelope
                    {
                        Ok = false,
                        Error = new AcpErrorPayload { Status = 503, Code = "transient_error", Message = "Temporary failure" },
                    }
                    : MockAcpServer.Ok(poolStatus, AcpJsonContext.Default.ProxyPoolStatusDto),
                AcpMethods.AccountsFingerprint => MockAcpServer.Ok(
                    new FingerprintViewDto { Seed = 1001, Backend = "auto", EffectiveBackend = "spidermonkey" },
                    AcpJsonContext.Default.FingerprintViewDto),
                _ => MockAcpServer.OkJson("{}"),
            };
            return Task.FromResult<AcpRpcResponseEnvelope?>(resp);
        });
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        AccountsViewModel accounts = shell.Accounts;

        // First load succeeds with us-west and eu-central.
        await accounts.RefreshAsync();
        AccountRowViewModel primary = Assert.Single(accounts.Accounts);
        accounts.OpenDetailsCommand.Execute(primary);
        await TestWait.UntilAsync(() => accounts.HasFingerprint, "the fingerprint loaded");
        Assert.Equal("us-west", accounts.SelectedAccountProxyId);
        Assert.False(accounts.SelectedAccountProxyChoice!.IsMissing);

        // Transient failure on domain.proxies.status keeps last good pool nodes and does NOT mark us-west missing.
        failProxiesStatus = true;
        await accounts.RefreshAsync();
        Assert.Contains(accounts.AccountProxyChoices, static c => c.Key == "us-west" && !c.IsMissing);
        Assert.Contains(accounts.AccountProxyChoices, static c => c.Key == "eu-central" && !c.IsMissing);
        Assert.Equal("us-west", accounts.SelectedAccountProxyChoice!.Key);
        Assert.False(accounts.SelectedAccountProxyChoice.IsMissing);

        // External proxy change on server refreshes selection cleanly instead of appearing locally dirty.
        failProxiesStatus = false;
        accountList =
        [
            accountList[0] with { ProxyId = "eu-central", EffectiveProxyId = "eu-central" },
        ];
        await accounts.RefreshAsync();
        Assert.Equal("eu-central", accounts.SelectedAccountProxyId);
        Assert.False(accounts.IsAccountProxyDirty);

        // Local unsaved selection is preserved on refresh, even if that selected node is removed from the pool.
        accounts.SelectedAccountProxyChoice = accounts.AccountProxyChoices.Single(static c => c.Key == "us-west");
        Assert.True(accounts.IsAccountProxyDirty);
        poolStatus = poolStatus with { Proxies = [poolStatus.Proxies[1]] }; // remove us-west
        await accounts.RefreshAsync();
        Assert.Equal("us-west", accounts.SelectedAccountProxyId);
        Assert.Equal("us-west", accounts.SelectedAccountProxyChoice!.Key);
        Assert.True(accounts.SelectedAccountProxyChoice.IsMissing);
        Assert.False(accounts.CanSaveAccountProxy);
    }

    [Fact]
    public async Task AccountsViewModel_UnloadedProxyPoolStatus_LabelsBoundNodeAsUnknownInsteadOfMissing()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, static (method, _, _, _) =>
        {
            AcpRpcResponseEnvelope resp = method switch
            {
                AcpMethods.AccountsList => MockAcpServer.Ok(
                    new AccountsListResponse
                    {
                        Accounts =
                        [
                            new AccountDto
                            {
                                Id = "acc-1",
                                Name = "Pinned",
                                Email = "pinned@example.com",
                                ProxyId = "us-west",
                                ProxyPinned = true,
                                EffectiveProxyId = "us-west",
                                ProxyStatus = "healthy",
                            },
                        ],
                    },
                    AcpJsonContext.Default.AccountsListResponse),
                AcpMethods.ProxiesStatus => new AcpRpcResponseEnvelope
                {
                    Ok = false,
                    Error = new AcpErrorPayload { Status = 503, Code = "unavailable", Message = "Unavailable" },
                },
                AcpMethods.AccountsFingerprint => MockAcpServer.Ok(
                    new FingerprintViewDto { Seed = 1001, Backend = "auto", EffectiveBackend = "spidermonkey" },
                    AcpJsonContext.Default.FingerprintViewDto),
                _ => MockAcpServer.OkJson("{}"),
            };
            return Task.FromResult<AcpRpcResponseEnvelope?>(resp);
        });
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        AccountsViewModel accounts = shell.Accounts;
        await accounts.RefreshAsync();

        AccountRowViewModel row = Assert.Single(accounts.Accounts);
        accounts.OpenDetailsCommand.Execute(row);
        await TestWait.UntilAsync(() => accounts.HasFingerprint, "the fingerprint loaded");

        Assert.Equal("us-west", accounts.SelectedAccountProxyId);
        Assert.Equal(Tr.ProxyChoiceUnknown("us-west"), accounts.SelectedAccountProxyChoice!.Label);
        Assert.False(accounts.SelectedAccountProxyChoice.IsMissing);
    }

    [Fact]
    public async Task ConfigViewModel_RefreshAndNotFoundRecovery_SwallowProxyStatusTimeout()
    {
        var releaseRefreshStatus = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRecoveryStatus = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool stallStatusDuringRefresh = true;
        bool failCheckWithNotFound = false;

        ProxyPoolStatusDto liveStatus = new()
        {
            Enabled = true,
            FailoverPolicy = "strict",
            HealthCheckIntervalSeconds = 300,
            Proxies =
            [
                new ProxyNodeStatusDto
                {
                    Id = "us-west",
                    Name = "US West",
                    UrlRedacted = "http://us-west.proxy.example.com:8080",
                    Enabled = true,
                    Status = "healthy",
                    LastLatencyMs = 42,
                },
            ],
        };

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, async (method, _, _, _) =>
        {
            if (method == AcpMethods.ProxiesStatus)
            {
                if (stallStatusDuringRefresh)
                {
                    await releaseRefreshStatus.Task.ConfigureAwait(false);
                    return null;
                }

                if (failCheckWithNotFound)
                {
                    await releaseRecoveryStatus.Task.ConfigureAwait(false);
                    return null;
                }

                return MockAcpServer.Ok(liveStatus, AcpJsonContext.Default.ProxyPoolStatusDto);
            }

            if (method == AcpMethods.ProxiesCheck && failCheckWithNotFound)
            {
                return new AcpRpcResponseEnvelope
                {
                    Ok = false,
                    Error = new AcpErrorPayload { Status = 404, Code = "proxy_not_found", Message = "Node removed" },
                };
            }

            return method switch
            {
                AcpMethods.ConfigGet => MockAcpServer.Ok(new ConfigViewDto
                {
                    Config = new GatewayConfigDto
                    {
                        DataDir = "/srv/demo",
                        ProxyPool = new ProxyPoolConfigDto
                        {
                            Enabled = true,
                            FailoverPolicy = "strict",
                            Proxies =
                            [
                                new ProxyPoolEntryDto
                                {
                                    Id = "us-west",
                                    Name = "US West",
                                    Url = "http://us-west.proxy.example.com:8080",
                                    Enabled = true,
                                },
                            ],
                        },
                    },
                    ConfigFile = "/srv/demo/config.json",
                }, AcpJsonContext.Default.ConfigViewDto),
                _ => MockAcpServer.OkJson("{}"),
            };
        });
        await server.StartAsync();

        try
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
            await using var shell = new MainShellViewModel(ctx);
            await shell.WorkspaceConnect.AttachLocalIpcAsync();
            ConfigViewModel config = shell.Config;
            config.ProxyStatusTimeoutOverride = TimeSpan.FromMilliseconds(50);

            // (a) Timing-out domain.proxies.status during RefreshAsync does NOT break config loading.
            await config.RefreshAsync();
            Assert.False(config.HasError, config.ErrorMessage);
            ConfigProxyNodeRowViewModel row = Assert.Single(config.ProxyPoolRows);
            Assert.Equal("us-west", row.Id);

            // Unblock first stalled status and reload cleanly so CheckCommand is enabled.
            stallStatusDuringRefresh = false;
            releaseRefreshStatus.TrySetResult();
            await config.RefreshAsync();
            row = Assert.Single(config.ProxyPoolRows);
            Assert.True(row.CheckCommand.CanExecute(null));

            // (b) Timing-out domain.proxies.status inside proxy_not_found recovery never throws and clears busy flags.
            failCheckWithNotFound = true;
            await row.CheckCommand.ExecuteAsync(null);
            Assert.False(config.IsCheckingProxyPool);
            Assert.False(row.IsChecking);
            Assert.Contains(ctx.Notifications.Active, static n => n.Severity == NotificationSeverity.Warning && n.Title == Tr.ProxyNodeNotFoundTitle);
        }
        finally
        {
            releaseRefreshStatus.TrySetResult();
            releaseRecoveryStatus.TrySetResult();
        }
    }

    [Fact]
    public async Task ConfigViewModel_GatewaySwitchDuringHangingCheck_UnlocksTargetGatewayAndDropsLateResponse()
    {
        var checkAEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCheckA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        ProxyPoolStatusDto statusA = new()
        {
            Enabled = true,
            FailoverPolicy = "strict",
            Proxies =
            [
                new ProxyNodeStatusDto
                {
                    Id = "node-a",
                    Name = "Node A",
                    UrlRedacted = "http://a.proxy.example.com:8080",
                    Enabled = true,
                    Status = "healthy",
                    LastLatencyMs = 55,
                },
            ],
        };
        ProxyPoolStatusDto lateStatusA = statusA with
        {
            Proxies = [statusA.Proxies[0] with { Status = "unhealthy", LastError = "late-a-error" }],
        };
        ProxyPoolStatusDto statusB = new()
        {
            Enabled = true,
            FailoverPolicy = "sticky_failover",
            Proxies =
            [
                new ProxyNodeStatusDto
                {
                    Id = "node-b",
                    Name = "Node B",
                    UrlRedacted = "http://b.proxy.example.com:8080",
                    Enabled = true,
                    Status = "healthy",
                    LastLatencyMs = 31,
                },
            ],
        };

        (DuplexPipeAcpTransport clientA, DuplexPipeAcpTransport serverAT) = DuplexPipeAcpTransport.CreatePair("ipc");
        (DuplexPipeAcpTransport clientB, DuplexPipeAcpTransport serverBT) = DuplexPipeAcpTransport.CreatePair("ipc");

        await using var serverA = new MockAcpServer(serverAT, async (method, _, _, _) =>
        {
            if (method == AcpMethods.ProxiesCheck)
            {
                checkAEntered.TrySetResult();
                await releaseCheckA.Task.ConfigureAwait(false);
                return MockAcpServer.Ok(lateStatusA, AcpJsonContext.Default.ProxyPoolStatusDto);
            }

            return method switch
            {
                AcpMethods.ConfigGet => MockAcpServer.Ok(new ConfigViewDto
                {
                    Config = new GatewayConfigDto
                    {
                        DataDir = "/srv/a",
                        ProxyPool = new ProxyPoolConfigDto
                        {
                            Enabled = true,
                            FailoverPolicy = "strict",
                            Proxies = [new ProxyPoolEntryDto { Id = "node-a", Name = "Node A", Url = "http://a.proxy.example.com:8080", Enabled = true }],
                        },
                    },
                    ConfigFile = "/srv/a/config.json",
                }, AcpJsonContext.Default.ConfigViewDto),
                AcpMethods.ProxiesStatus => MockAcpServer.Ok(statusA, AcpJsonContext.Default.ProxyPoolStatusDto),
                _ => MockAcpServer.OkJson("{}"),
            };
        });
        await using var serverB = new MockAcpServer(serverBT, (method, _, _, _) =>
        {
            AcpRpcResponseEnvelope resp = method switch
            {
                AcpMethods.ConfigGet => MockAcpServer.Ok(new ConfigViewDto
                {
                    Config = new GatewayConfigDto
                    {
                        DataDir = "/srv/b",
                        ProxyPool = new ProxyPoolConfigDto
                        {
                            Enabled = true,
                            FailoverPolicy = "sticky_failover",
                            Proxies = [new ProxyPoolEntryDto { Id = "node-b", Name = "Node B", Url = "http://b.proxy.example.com:8080", Enabled = true }],
                        },
                    },
                    ConfigFile = "/srv/b/config.json",
                }, AcpJsonContext.Default.ConfigViewDto),
                AcpMethods.ProxiesStatus => MockAcpServer.Ok(statusB, AcpJsonContext.Default.ProxyPoolStatusDto),
                _ => MockAcpServer.OkJson("{}"),
            };
            return Task.FromResult<AcpRpcResponseEnvelope?>(resp);
        });
        await serverA.StartAsync();
        await serverB.StartAsync();

        try
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create((profile, _) =>
                string.Equals(profile.Id, "gw-a", StringComparison.Ordinal) ? clientA : clientB);
            await using var shell = new MainShellViewModel(ctx);
            ctx.Workspace.AddProfile(new GatewayProfile { Id = "gw-a", Name = "GW A", Kind = GatewayProfileKind.LocalIpc, DataDir = "/srv/a" });
            ctx.Workspace.AddProfile(new GatewayProfile { Id = "gw-b", Name = "GW B", Kind = GatewayProfileKind.LocalIpc, DataDir = "/srv/b" });
            await ctx.Workspace.ConnectAsync("gw-a");
            await ctx.Workspace.ConnectAsync("gw-b");
            ctx.Workspace.SetActiveGateway("gw-a");

            ConfigViewModel config = shell.Config;
            await config.RefreshAsync();
            Assert.Equal("node-a", Assert.Single(config.ProxyPoolRows).Id);
            Assert.True(config.CheckAllProxiesCommand.CanExecute(null));

            // Start hanging check on gateway A.
            Task checkATask = config.CheckAllProxiesCommand.ExecuteAsync(null);
            await checkAEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(config.IsCheckingProxyPool);

            // Switch to gateway B: check controls unlock immediately, and no timeout warning is shown.
            ctx.Workspace.SetActiveGateway("gw-b");
            Assert.False(config.IsCheckingProxyPool);

            await config.RefreshAsync();
            ConfigProxyNodeRowViewModel rowB = Assert.Single(config.ProxyPoolRows);
            Assert.Equal("node-b", rowB.Id);
            Assert.Equal(SemanticTone.Success, rowB.StatusTone);
            Assert.True(config.CheckAllProxiesCommand.CanExecute(null));
            Assert.True(rowB.CheckCommand.CanExecute(null));

            // Release A's late response and wait for checkATask to finish: B's state is untouched and no timeout toast appears.
            releaseCheckA.TrySetResult();
            await checkATask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal("node-b", Assert.Single(config.ProxyPoolRows).Id);
            Assert.Equal(SemanticTone.Success, rowB.StatusTone);
            Assert.Equal("31 ms", rowB.LatencyText);
            Assert.DoesNotContain(ctx.Notifications.Active, static n => n.Title == Tr.ProxyCheckTimedOutTitle);
            Assert.DoesNotContain(ctx.Notifications.Active, static n => n.Title == Tr.ProxyCheckIssuesTitle);
        }
        finally
        {
            releaseCheckA.TrySetResult();
        }
    }

    [Fact]
    public async Task AccountsViewModel_PendingSaveToken_PreservesOtherAccountEdit_AndGatewaySwitchResetsUnsavedProxy()
    {
        var reloadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int accountsListCallsA = 0;

        List<AccountDto> accountsA =
        [
            new() { Id = "acc-a", Name = "Account A", Email = "a@example.com", ProxyId = string.Empty, ProxyPinned = false, ProxyStatus = "unassigned" },
            new() { Id = "acc-b", Name = "Account B", Email = "b@example.com", ProxyId = "us-west", ProxyPinned = true, EffectiveProxyId = "us-west", ProxyStatus = "healthy" },
        ];
        List<AccountDto> accountsB =
        [
            new() { Id = "acc-b", Name = "Account B on GW2", Email = "b@example.com", ProxyId = "eu-central", ProxyPinned = true, EffectiveProxyId = "eu-central", ProxyStatus = "healthy" },
        ];

        (DuplexPipeAcpTransport clientA, DuplexPipeAcpTransport serverAT) = DuplexPipeAcpTransport.CreatePair("ipc");
        (DuplexPipeAcpTransport clientB, DuplexPipeAcpTransport serverBT) = DuplexPipeAcpTransport.CreatePair("ipc");

        await using var serverA = new MockAcpServer(serverAT, async (method, _, _, _) =>
        {
            if (method == AcpMethods.AccountsList)
            {
                int call = Interlocked.Increment(ref accountsListCallsA);
                if (call == 2)
                {
                    reloadEntered.TrySetResult();
                    await releaseReload.Task.ConfigureAwait(false);
                }

                return MockAcpServer.Ok(
                    new AccountsListResponse { Accounts = accountsA },
                    AcpJsonContext.Default.AccountsListResponse);
            }

            if (method == AcpMethods.AccountsUpdate)
            {
                accountsA =
                [
                    accountsA[0] with { ProxyId = "us-west", ProxyPinned = true, EffectiveProxyId = "us-west", ProxyStatus = "healthy" },
                    accountsA[1],
                ];
                return MockAcpServer.Ok(accountsA[0], AcpJsonContext.Default.AccountDto);
            }

            return method switch
            {
                AcpMethods.ProxiesStatus => MockAcpServer.Ok(
                    new ProxyPoolStatusDto
                    {
                        Enabled = true,
                        FailoverPolicy = "strict",
                        Proxies = [new ProxyNodeStatusDto { Id = "us-west", Name = "US West", Enabled = true, Status = "healthy" }],
                    },
                    AcpJsonContext.Default.ProxyPoolStatusDto),
                AcpMethods.AccountsFingerprint => MockAcpServer.Ok(
                    new FingerprintViewDto { Seed = 1001, Backend = "auto", EffectiveBackend = "spidermonkey" },
                    AcpJsonContext.Default.FingerprintViewDto),
                _ => MockAcpServer.OkJson("{}"),
            };
        });
        await using var serverB = new MockAcpServer(serverBT, (method, _, _, _) =>
        {
            AcpRpcResponseEnvelope resp = method switch
            {
                AcpMethods.AccountsList => MockAcpServer.Ok(
                    new AccountsListResponse { Accounts = accountsB },
                    AcpJsonContext.Default.AccountsListResponse),
                AcpMethods.ProxiesStatus => MockAcpServer.Ok(
                    new ProxyPoolStatusDto
                    {
                        Enabled = true,
                        FailoverPolicy = "strict",
                        Proxies = [new ProxyNodeStatusDto { Id = "eu-central", Name = "EU Central", Enabled = true, Status = "healthy" }],
                    },
                    AcpJsonContext.Default.ProxyPoolStatusDto),
                AcpMethods.AccountsFingerprint => MockAcpServer.Ok(
                    new FingerprintViewDto { Seed = 2002, Backend = "auto", EffectiveBackend = "spidermonkey" },
                    AcpJsonContext.Default.FingerprintViewDto),
                _ => MockAcpServer.OkJson("{}"),
            };
            return Task.FromResult<AcpRpcResponseEnvelope?>(resp);
        });
        await serverA.StartAsync();
        await serverB.StartAsync();

        try
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create((profile, _) =>
                string.Equals(profile.Id, "gw-a", StringComparison.Ordinal) ? clientA : clientB);
            await using var shell = new MainShellViewModel(ctx);
            ctx.Workspace.AddProfile(new GatewayProfile { Id = "gw-a", Name = "GW A", Kind = GatewayProfileKind.LocalIpc, DataDir = "/srv/a" });
            ctx.Workspace.AddProfile(new GatewayProfile { Id = "gw-b", Name = "GW B", Kind = GatewayProfileKind.LocalIpc, DataDir = "/srv/b" });
            await ctx.Workspace.ConnectAsync("gw-a");
            await ctx.Workspace.ConnectAsync("gw-b");
            ctx.Workspace.SetActiveGateway("gw-a");

            AccountsViewModel accounts = shell.Accounts;
            await accounts.RefreshAsync();

            AccountRowViewModel rowA = accounts.Accounts.Single(static r => r.Id == "acc-a");
            AccountRowViewModel rowB = accounts.Accounts.Single(static r => r.Id == "acc-b");
            accounts.OpenDetailsCommand.Execute(rowA);
            await TestWait.UntilAsync(() => accounts.HasFingerprint, "account A fingerprint");

            // Start saving A's proxy; while reload is in flight, switch to B and edit B to "direct".
            accounts.SelectedAccountProxyChoice = accounts.AccountProxyChoices.Single(static c => c.Key == "us-west");
            Task saveATask = accounts.SaveAccountProxyAsync();
            await reloadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            accounts.OpenDetailsCommand.Execute(rowB);
            accounts.SelectedAccountProxyChoice = accounts.AccountProxyChoices.Single(static c => c.Key == "direct");
            Assert.True(accounts.IsAccountProxyDirty);

            releaseReload.TrySetResult();
            await saveATask.WaitAsync(TimeSpan.FromSeconds(5));

            // A's reload must NOT discard B's unsaved "direct" edit.
            Assert.Equal("acc-b", accounts.SelectedAccount!.Id);
            Assert.Equal("direct", accounts.SelectedAccountProxyId);
            Assert.True(accounts.IsAccountProxyDirty);

            // Switching to gateway B resets the unsaved selection so GW A's draft cannot leak onto GW B's acc-b.
            ctx.Workspace.SetActiveGateway("gw-b");
            await accounts.RefreshAsync();
            Assert.Equal("eu-central", accounts.SelectedAccountProxyId);
            Assert.False(accounts.IsAccountProxyDirty);
        }
        finally
        {
            releaseReload.TrySetResult();
        }
    }
}

/// <summary>Headless Avalonia layout checks for the proxy pool sections on Config, Accounts, and Diagnostics.</summary>
[Collection(HeadlessCollection.Name)]
public sealed class ProxyPoolHeadlessRenderTests(HeadlessSessionFixture fixture)
{
    [Theory]
    [InlineData(1280)]
    [InlineData(412)]
    public Task ProxyPoolViews_CompleteLayoutWithoutWarnings(double width) =>
        fixture.Session.Dispatch(async () =>
        {
            await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                (_, _) => gateway.ClientTransport,
                time: new ManualTimeProvider(),
                dialogs: new AvaloniaDialogService(),
                dispatcher: new AvaloniaUiDispatcher());
            var shell = new MainShellViewModel(ctx);
            await PumpTaskAsync(shell.WorkspaceConnect.AttachLocalIpcAsync());
            await PumpTaskAsync(shell.Config.RefreshAsync());
            await PumpTaskAsync(shell.Accounts.RefreshAsync());
            await PumpTaskAsync(shell.Diagnostics.RefreshAsync());

            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            var view = new MainShellView { DataContext = shell };
            var window = new Window { Width = width, Height = 800, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            await PumpTaskAsync(shell.NavigateToAsync(NavigationModule.Config));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(shell.Config.ProxyPoolRows);

            await PumpTaskAsync(shell.NavigateToAsync(NavigationModule.Accounts));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            shell.Accounts.OpenDetailsCommand.Execute(shell.Accounts.Accounts.First());
            await PumpUntilAsync(() => shell.Accounts.HasFingerprint, "the fingerprint loaded");
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.Accounts.AccountProxyChoices.Count >= 4);

            await PumpTaskAsync(shell.NavigateToAsync(NavigationModule.Diagnostics));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.Diagnostics.HasProxyPoolDiagnostics);

            window.Close();
            Logger.Sink = null;
            await shell.DisposeAsync();

            Assert.Empty(sink.Events);
            Assert.Empty(gateway.UnhandledMethods);
            return true;
        }, CancellationToken.None);

    private static async Task PumpTaskAsync(Task task)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, timeout.Token);
        }

        await task;
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task PumpUntilAsync(Func<bool> condition, string what)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (timeout.IsCancellationRequested)
            {
                throw new TimeoutException($"Timed out waiting for {what}.");
            }

            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, timeout.Token);
        }

        Dispatcher.UIThread.RunJobs();
    }
}
