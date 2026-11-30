// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

public sealed class ShellAndCoreModulesTests
{
    [Fact]
    public async Task MainShell_SwitchesAdaptiveLayout_AndEnforcesForcedPasswordChange()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ws");
        bool passwordUpdated = false;

        await using var server = new MockAcpServer(
            serverT,
            (method, _, _, _) =>
            {
                if (method == AcpMethods.AuthChangePassword)
                {
                    passwordUpdated = true;
                    return Task.FromResult<AcpRpcResponseEnvelope?>(
                        MockAcpServer.Ok(new ChangePasswordResponse { Changed = true }, AcpJsonContext.Default.ChangePasswordResponse));
                }

                if (method == AcpMethods.DomainStatus)
                {
                    return Task.FromResult<AcpRpcResponseEnvelope?>(
                        MockAcpServer.Ok(new StatusDto { Running = true, Ready = true, Version = "0.2.0" }, AcpJsonContext.Default.StatusDto));
                }

                if (method == AcpMethods.QueueSnapshot)
                {
                    return Task.FromResult<AcpRpcResponseEnvelope?>(
                        MockAcpServer.Ok(new QueueSnapshotDto(), AcpJsonContext.Default.QueueSnapshotDto));
                }

                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
            },
            passwordChangeRequired: true,
            transportKind: "ws");
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT, isMacOs: true);
        await using var shell = new MainShellViewModel(ctx);

        // macOS remote-only checks.
        Assert.False(shell.SupportsLocalGatewayHost);
        Assert.False(shell.WorkspaceConnect.SupportsLocalGateways);

        // Adaptive layout (expanded >= 1008px, compact 641-1007px, minimal <= 640px) + SafeArea.
        shell.UpdateViewportWidth(1024);
        Assert.Equal(ShellLayoutMode.Expanded, shell.LayoutMode);
        Assert.False(shell.IsMinimalMode);

        shell.UpdateViewportWidth(480);
        Assert.Equal(ShellLayoutMode.Minimal, shell.LayoutMode);
        Assert.True(shell.IsMinimalMode);
        shell.UpdateSafeAreaPadding(new Thickness(0, 24, 0, 16));
        Assert.Equal(24, shell.SafeAreaPadding.Top);

        // Connect remote WSS with forced password change -> shell locks to ChangePasswordViewModel.
        AddGatewayViewModel addGateway = shell.WorkspaceConnect.AddGateway;
        Assert.False(addGateway.SupportsLocal);
        Assert.True(addGateway.IsRemote);
        addGateway.RemoteEndpoint = "wss://gateway.example.com:18451/api/acp/v1";
        addGateway.RemoteAdminKey = "admin";
        Assert.True(addGateway.CanSubmit);
        Assert.True(await addGateway.SubmitAsync(), addGateway.Error);
        Assert.Equal(string.Empty, addGateway.RemoteAdminKey);

        Assert.True(shell.IsPasswordChangeLocked);
        Assert.Same(shell.ChangePassword, shell.CurrentPage);

        // Attempt to navigate away is blocked while locked.
        await shell.NavigateToAsync(NavigationModule.Accounts);
        Assert.Same(shell.ChangePassword, shell.CurrentPage);

        // Satisfy 5 rules and submit -> unlocks shell and navigates to DashboardQueue.
        shell.ChangePassword.NewPassword = "StrongNewKey!2026";
        shell.ChangePassword.ConfirmPassword = "StrongNewKey!2026";
        Assert.True(shell.ChangePassword.CanSubmit);
        await shell.ChangePassword.SubmitAsync();

        Assert.True(passwordUpdated);
        Assert.False(shell.IsPasswordChangeLocked);
        Assert.Same(shell.DashboardQueue, shell.CurrentPage);
    }

    [Fact]
    public async Task DashboardQueue_ConsumesLiveEvents_CancelsSingleRequest_AndDrainsQueue()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        string? cancelledId = null;
        bool drained = false;

        await using var server = new MockAcpServer(serverT, (method, p, _, _) =>
        {
            if (method == AcpMethods.EventsSubscribe)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(
                    MockAcpServer.Ok(new EventsSubscriptionResponse { Subscribed = [AcpTopics.RequestLive] }, AcpJsonContext.Default.EventsSubscriptionResponse));
            }

            if (method == AcpMethods.DomainStatus)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(
                    MockAcpServer.Ok(new StatusDto { Running = true, Ready = true, Version = "0.2.0", UptimeSeconds = 3720, Queued = 1, Connections = 3 }, AcpJsonContext.Default.StatusDto));
            }

            if (method == AcpMethods.QueueSnapshot)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new QueueSnapshotDto
                    {
                        Active = new QueueActiveRequestDto
                        {
                            RequestId = "req-active-1",
                            Endpoint = "messages",
                            Model = "models/gemini-3.1-flash-lite",
                            Stream = true,
                            AccountId = "test-acc-1",
                            Backend = "spidermonkey",
                            Attempt = 1,
                            Round = 2,
                            FirstTokenMs = 95,
                            ProducedTokens = 120,
                            TokensPerSecond = 41.5,
                            ElapsedMs = 2800,
                        },
                        Queued = drained
                            ? []
                            : [new QueueWaitingRequestDto { RequestId = "req-wait-2", Endpoint = "chat_completions", Model = "gemini-3.1-flash-lite", Stream = true, WaitMs = 450 }],
                    },
                    AcpJsonContext.Default.QueueSnapshotDto));
            }

            if (method == AcpMethods.QueueCancel)
            {
                cancelledId = p!.Value.GetProperty("request_id").GetString();
                return Task.FromResult<AcpRpcResponseEnvelope?>(
                    MockAcpServer.Ok(new QueueCancelResponse { Cancelled = true, State = "queued" }, AcpJsonContext.Default.QueueCancelResponse));
            }

            if (method == AcpMethods.QueueDrain)
            {
                drained = true;
                return Task.FromResult<AcpRpcResponseEnvelope?>(
                    MockAcpServer.Ok(new QueueDrainResponse { CancelledQueued = 1, CancelledActive = false }, AcpJsonContext.Default.QueueDrainResponse));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        });
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        await shell.DashboardQueue.RefreshAsync();

        Assert.True(string.IsNullOrEmpty(shell.DashboardQueue.ErrorMessage), shell.DashboardQueue.LastException?.ToString());
        Assert.Equal("就绪", shell.DashboardQueue.ServiceStateText);
        Assert.Equal("1 小时 2 分", shell.DashboardQueue.UptimeText);
        Assert.True(shell.DashboardQueue.HasActiveRequest);
        Assert.Equal("41.5", shell.DashboardQueue.ActiveTpsText);
        Assert.Equal("95 ms", shell.DashboardQueue.ActiveTtftText);
        Assert.Equal("120", shell.DashboardQueue.ActiveTokensText);
        Assert.Equal("Anthropic Messages · 流式 · SpiderMonkey · 第 1 次尝试 · 第 2 轮", shell.DashboardQueue.ActiveDetailText);
        Assert.Equal([41.5], shell.DashboardQueue.TokensPerSecondSamples);
        Assert.Equal("1 · 3", shell.DashboardQueue.QueueValueText);
        Assert.Single(shell.DashboardQueue.WaitingRequests);

        await shell.DashboardQueue.CancelRequestAsync("req-wait-2");
        Assert.Equal("req-wait-2", cancelledId);

        await shell.DashboardQueue.DrainWaitingQueueAsync();
        Assert.Empty(shell.DashboardQueue.WaitingRequests);
    }

    [Fact]
    public async Task DashboardQueue_OutOfTheBoxRuntimeAutoCollapsesSetupWizard_AndMapsAutoBackendToNull()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");

        await using var server = new MockAcpServer(serverT, (method, _, _, _) =>
        {
            if (method == AcpMethods.DomainStatus)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(
                    MockAcpServer.Ok(new StatusDto { Running = true, Ready = true, Version = "0.2.0" }, AcpJsonContext.Default.StatusDto));
            }

            if (method == AcpMethods.QueueSnapshot)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(
                    MockAcpServer.Ok(new QueueSnapshotDto(), AcpJsonContext.Default.QueueSnapshotDto));
            }

            if (method == AcpMethods.DiagnosticsSummary)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new DiagnosticsSummaryDto
                {
                    Version = "0.2.0",
                    BuildMode = "release",
                    Runtime = new RuntimeDiagnosticsDto
                    {
                        BuildMode = "release",
                        BrowserConfigured = true,
                        BrowserExists = true,
                        BackendsNeeded = [],
                        FpgenModel = new RuntimeFpgenDto { Tag = "model-2/2026", Source = "embedded", State = "installed" },
                        Camoufox = new RuntimeCamoufoxDto { Source = "bundle", Pinned = "158.0.1-beta.41", State = "installed", SetupNeeded = false },
                        Spidermonkey = new RuntimeSpidermonkeyDto { Available = true, State = "ready", SetupNeeded = false },
                    },
                }, AcpJsonContext.Default.DiagnosticsSummaryDto));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        });
        await server.StartAsync();

        var (ctx, _, _, _, _, host) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        await shell.DashboardQueue.RefreshAsync();

        Assert.True(shell.DashboardQueue.IsRuntimeOutOfTheBox);
        Assert.False(shell.DashboardQueue.IsSetupWizardExpanded);
        Assert.Equal(
            "开箱即用已就绪：SpiderMonkey 内置就绪 · Camoufox 随包内置 (158.0.1-beta.41) · fpgen 已内嵌",
            shell.DashboardQueue.RuntimeEnginesSummaryText);

        Assert.Equal(["auto", "camoufox", "spidermonkey"], shell.DashboardQueue.SetupBackendChoices.Select(static choice => choice.Key));
        Assert.Equal("auto", shell.DashboardQueue.SetupBackend);
        Assert.Same(BackendChoice.Auto, shell.DashboardQueue.SelectedSetupBackend);

        await shell.DashboardQueue.RunLocalSetupAsync();
        Assert.Null(host.LastSetupBackend);

        shell.DashboardQueue.SelectedSetupBackend = BackendChoice.Camoufox;
        Assert.Equal("camoufox", shell.DashboardQueue.SetupBackend);
        await shell.DashboardQueue.RunLocalSetupAsync();
        Assert.Equal("camoufox", host.LastSetupBackend);

        // Auto-expand setup wizard only when runtime reports browser_exists == false.
        shell.DashboardQueue.ApplyRuntime(new DiagnosticsSummaryDto
        {
            Runtime = new RuntimeDiagnosticsDto
            {
                BrowserConfigured = false,
                BrowserExists = false,
                BackendsNeeded = ["camoufox", "spidermonkey"],
                FpgenModel = new RuntimeFpgenDto { Tag = "model-2/2026", Source = "setup", State = "missing" },
                Camoufox = new RuntimeCamoufoxDto { Source = "", State = "missing", SetupNeeded = true },
                Spidermonkey = new RuntimeSpidermonkeyDto { Available = true, State = "needs_fpgen", SetupNeeded = true },
            },
        });
        Assert.False(shell.DashboardQueue.IsRuntimeOutOfTheBox);
        Assert.True(shell.DashboardQueue.IsSetupWizardExpanded);
        Assert.StartsWith("需要运行环境初始化：", shell.DashboardQueue.RuntimeEnginesSummaryText);
        Assert.Contains("fpgen 未安装", shell.DashboardQueue.RuntimeEnginesSummaryText);
        Assert.Contains("Camoufox 待安装", shell.DashboardQueue.RuntimeEnginesSummaryText);

        // Unpinned Camoufox (source="" + state="unpinned") and browser_executable paths render cleanly without "Camoufox ()".
        shell.DashboardQueue.ApplyRuntime(new DiagnosticsSummaryDto
        {
            Runtime = new RuntimeDiagnosticsDto
            {
                BrowserConfigured = true,
                BrowserExists = true,
                FpgenModel = new RuntimeFpgenDto { Tag = "model-2/2026", Source = "embedded", State = "installed" },
                Camoufox = new RuntimeCamoufoxDto { Source = "", State = "unpinned", SetupNeeded = false },
                Spidermonkey = new RuntimeSpidermonkeyDto { Available = true, State = "ready", SetupNeeded = false },
            },
        });
        Assert.Contains("Camoufox 当前平台未固定", shell.DashboardQueue.RuntimeEnginesSummaryText);
        Assert.DoesNotContain("Camoufox ()", shell.DashboardQueue.RuntimeEnginesSummaryText);

        shell.DashboardQueue.ApplyRuntime(new DiagnosticsSummaryDto
        {
            Runtime = new RuntimeDiagnosticsDto
            {
                BrowserConfigured = true,
                BrowserExists = true,
                FpgenModel = new RuntimeFpgenDto { Tag = "model-2/2026", Source = "setup", State = "installed" },
                Camoufox = new RuntimeCamoufoxDto { Source = "browser_executable", State = "installed", SetupNeeded = false },
                Spidermonkey = new RuntimeSpidermonkeyDto { Available = true, State = "ready", SetupNeeded = false },
            },
        });
        Assert.Contains("Camoufox 自定义路径", shell.DashboardQueue.RuntimeEnginesSummaryText);
        Assert.Contains("fpgen 已安装", shell.DashboardQueue.RuntimeEnginesSummaryText);
    }

    [Fact]
    public async Task AccountsViewModel_FiltersAccounts_ExportsVault_AndSyncsAcrossGateways()
    {
        (DuplexPipeAcpTransport srcClientT, DuplexPipeAcpTransport srcServerT) = DuplexPipeAcpTransport.CreatePair("ipc");
        (DuplexPipeAcpTransport dstClientT, DuplexPipeAcpTransport dstServerT) = DuplexPipeAcpTransport.CreatePair("ws");

        var sampleVaultDoc = new VaultDocumentDto
        {
            Version = 1,
            ExportedAt = 1764345600,
            Accounts =
            [
                new VaultAccountDto
                {
                    Id = "test-acc-pro",
                    Name = "Pro Account",
                    Email = "pro@example.com",
                    BenefitTier = "pro",
                    StorageState = JsonDocument.Parse("{\"cookies\":[]}").RootElement.Clone(),
                    Fingerprint = new VaultFingerprintDto { Seed = 777777UL, Backend = "auto" },
                },
            ],
        };

        await using var srcServer = new MockAcpServer(srcServerT, async (method, p, sid, t) =>
        {
            if (method == AcpMethods.AccountsList)
            {
                return MockAcpServer.Ok(new AccountsListResponse
                {
                    PreferredAccountId = "test-acc-pro",
                    Accounts =
                    [
                        new AccountDto
                        {
                            Id = "test-acc-pro",
                            Name = "Pro Account",
                            Email = "pro@example.com",
                            BenefitTier = "pro",
                            Backend = "auto",
                            EffectiveBackend = "spidermonkey",
                            DailyUsage = [new DailyUsageDto { Model = "models/gemini-3.1-flash-lite", Requests = 4, Tokens = 12500, RequestLimit = 50, TokenLimit = 15000000 }],
                        },
                        new AccountDto
                        {
                            Id = "test-acc-disabled",
                            Name = "Disabled Account",
                            Disabled = true,
                        },
                    ],
                }, AcpJsonContext.Default.AccountsListResponse);
            }

            if (method == AcpMethods.VaultExport)
            {
                VaultExportRequest req = p!.Value.Deserialize(AcpJsonContext.Default.VaultExportRequest)!;
                byte[] encrypted = VaultCrypto.Encrypt(sampleVaultDoc, req.Passphrase, VaultCrypto.MinIterations);
                await t.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, sid, encrypted));
                return MockAcpServer.Ok(new VaultExportResponse
                {
                    AccountsExported = 1,
                    TotalBytes = encrypted.Length,
                    Sha256 = Convert.ToHexStringLower(SHA256.HashData(encrypted)),
                }, AcpJsonContext.Default.VaultExportResponse);
            }

            return MockAcpServer.OkJson("{}");
        });

        int dstImportedCount = 0;
        await using var dstServer = new MockAcpServer(dstServerT, (method, p, _, _) =>
        {
            if (method == AcpMethods.VaultImport)
            {
                VaultImportRequest req = p!.Value.Deserialize(AcpJsonContext.Default.VaultImportRequest)!;
                VaultDocumentDto dec = VaultCrypto.Decrypt(Convert.FromBase64String(req.VaultBase64), req.Passphrase);
                dstImportedCount = dec.Accounts.Count;
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new VaultImportResponse { Imported = dstImportedCount },
                    AcpJsonContext.Default.VaultImportResponse));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        }, transportKind: "ws");

        await srcServer.StartAsync();
        await dstServer.StartAsync();

        var (ctx, _, files, _, _, _) = TestContextFactory.Create((profile, _) =>
            profile.Kind == GatewayProfileKind.LocalIpc ? srcClientT : dstClientT);

        await using var shell = new MainShellViewModel(ctx);
        ctx.Workspace.AddProfile(new GatewayProfile { Id = "local-ipc", Name = "Local", Kind = GatewayProfileKind.LocalIpc, DataDir = "/tmp/d" });
        ctx.Workspace.AddProfile(new GatewayProfile { Id = "remote-dst", Name = "Remote Target", Kind = GatewayProfileKind.RemoteWss, RemoteEndpoint = "wss://target.example.com/api/acp/v1" });
        await ctx.Workspace.ConnectAsync("local-ipc");
        await ctx.Workspace.ConnectAsync("remote-dst");
        ctx.Workspace.SetActiveGateway("local-ipc");

        await shell.Accounts.RefreshAsync();
        Assert.Equal(2, shell.Accounts.Accounts.Count);

        shell.Accounts.SearchQuery = "Pro";
        Assert.Single(shell.Accounts.Accounts);
        Assert.Equal("Pro", shell.Accounts.Accounts[0].TierText);
        Assert.Single(shell.Accounts.Accounts[0].DailyQuotas);

        // Export .ais2vault file.
        shell.Accounts.VaultPassphrase = "StrongVaultPass!1";
        await shell.Accounts.ExportVaultToFileAsync();
        Assert.NotNull(files.LastSavedBytes);
        Assert.True(files.LastSavedBytes.Length >= VaultCrypto.HeaderSize);

        // Cross-gateway direct in-memory sync.
        shell.Accounts.SelectedSyncTargetGatewayId = "remote-dst";
        await shell.Accounts.SyncAccountsToTargetGatewayAsync();
        Assert.Equal(1, dstImportedCount);
    }
}
