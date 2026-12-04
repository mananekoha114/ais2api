// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Logging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// Unit tests for account multi-select, batch commands, progress, partial failure recovery,
/// vault export, and cross-gateway batch sync using <see cref="MockAcpServer"/>.
/// </summary>
public sealed class AccountsBatchTests
{
    [Fact]
    public async Task MultiSelect_RangeToggleSelectAllClearAndRefreshPreservation()
    {
        List<AccountDto> accountsData =
        [
            new AccountDto { Id = "demo-01", Name = "Demo One", Email = "one@example.com" },
            new AccountDto { Id = "demo-02", Name = "Demo Two", Email = "two@example.com", Disabled = true },
            new AccountDto { Id = "demo-03", Name = "Demo Three", Email = "three@example.com" },
            new AccountDto { Id = "demo-04", Name = "Demo Four", Email = "four@example.com" },
        ];

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, (method, _, _, _) =>
            Task.FromResult<AcpRpcResponseEnvelope?>(method == AcpMethods.AccountsList
                ? MockAcpServer.Ok(new AccountsListResponse { Accounts = [.. accountsData] }, AcpJsonContext.Default.AccountsListResponse)
                : MockAcpServer.OkJson("{}")));
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        AccountsViewModel vm = shell.Accounts;
        await vm.RefreshAsync();

        // Batch selection is completely separate from IsSelectedForSync.
        vm.Accounts[0].IsSelectedForSync = true;
        Assert.Equal(0, vm.SelectedBatchCount);
        Assert.False(vm.HasBatchSelection);
        Assert.False(vm.ShowBatchBar);

        // Shift without a prior anchor falls back to toggling the clicked row and sets anchor.
        vm.HandleRowSelectionClick(vm.Accounts[0], shift: true, toggle: false);
        Assert.Equal(1, vm.SelectedBatchCount);
        Assert.True(vm.Accounts[0].IsSelectedForBatch);
        Assert.True(vm.HasBatchSelection);
        Assert.True(vm.ShowBatchBar);

        // Filter to available accounts (hiding demo-02); Shift-click on demo-04 selects only visible range.
        vm.StatusFilter = "available";
        Assert.Equal(["demo-01", "demo-03", "demo-04"], vm.Accounts.Select(static r => r.Id).ToArray());
        vm.HandleRowSelectionClick(vm.Accounts[2], shift: true, toggle: false);
        Assert.Equal(3, vm.SelectedBatchCount);
        Assert.False(vm.AllAccounts.Single(static r => r.Id == "demo-02").IsSelectedForBatch);

        // Ctrl/Cmd toggle unselects a single row and moves anchor.
        vm.HandleRowSelectionClick(vm.Accounts[1], shift: false, toggle: true);
        Assert.False(vm.Accounts[1].IsSelectedForBatch);
        Assert.Equal(2, vm.SelectedBatchCount);

        // SelectAllVisible selects only visible accounts; ClearBatchSelection clears across all accounts.
        vm.SelectAllVisibleCommand.Execute(null);
        Assert.Equal(3, vm.SelectedBatchCount);
        Assert.False(vm.AllAccounts.Single(static r => r.Id == "demo-02").IsSelectedForBatch);

        // Refresh preserves IsSelectedForBatch for surviving IDs and drops deleted IDs.
        accountsData.RemoveAll(static a => a.Id == "demo-04");
        await vm.RefreshAsync();
        Assert.Equal(2, vm.SelectedBatchCount);
        Assert.Equal(["demo-01", "demo-03"], vm.AllAccounts.Where(static r => r.IsSelectedForBatch).Select(static r => r.Id).ToArray());
        Assert.True(vm.AllAccounts.Single(static r => r.Id == "demo-01").IsSelectedForSync);

        // ClearBatchSelection clears hidden selections too.
        vm.StatusFilter = "unavailable";
        Assert.Single(vm.Accounts);
        vm.ClearBatchSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedBatchCount);
        Assert.False(vm.ShowBatchBar);
        Assert.True(vm.AllAccounts.Single(static r => r.Id == "demo-01").IsSelectedForSync);
    }

    [Fact]
    public async Task BatchCommands_AllSevenSendExactRpcBodiesAndHandleDeleteCancel()
    {
        var accountsData = new List<AccountDto>
        {
            new() { Id = "demo-01", Name = "Demo One", Email = "one@example.com", Disabled = true },
            new() { Id = "demo-02", Name = "Demo Two", Email = "two@example.com", Disabled = true },
            new() { Id = "demo-03", Name = "Demo Three", Email = "three@example.com" },
        };

        var updateBodies = new List<string>();
        var clearCooldownIds = new List<string>();
        var fingerprintBodies = new List<string>();
        var deleteIds = new List<string>();
        var vaultExportRequests = new List<VaultExportRequest>();

        var sampleVaultDoc = new VaultDocumentDto
        {
            Version = 1,
            ExportedAt = 1764345600,
            Accounts =
            [
                new VaultAccountDto
                {
                    Id = "demo-01",
                    Name = "Demo One",
                    Email = "one@example.com",
                    StorageState = JsonDocument.Parse("{\"cookies\":[]}").RootElement.Clone(),
                    Fingerprint = new VaultFingerprintDto { Seed = 1001UL, Backend = "auto" },
                },
                new VaultAccountDto
                {
                    Id = "demo-02",
                    Name = "Demo Two",
                    Email = "two@example.com",
                    StorageState = JsonDocument.Parse("{\"cookies\":[]}").RootElement.Clone(),
                    Fingerprint = new VaultFingerprintDto { Seed = 1002UL, Backend = "auto" },
                },
            ],
        };

        (DuplexPipeAcpTransport srcClientT, DuplexPipeAcpTransport srcServerT) = DuplexPipeAcpTransport.CreatePair("ipc");
        (DuplexPipeAcpTransport dstClientT, DuplexPipeAcpTransport dstServerT) = DuplexPipeAcpTransport.CreatePair("ws");

        await using var srcServer = new MockAcpServer(srcServerT, async (method, p, sid, t) =>
        {
            if (method == AcpMethods.AccountsList)
            {
                return MockAcpServer.Ok(
                    new AccountsListResponse { Accounts = [.. accountsData] },
                    AcpJsonContext.Default.AccountsListResponse);
            }

            if (method == AcpMethods.AccountsUpdate)
            {
                updateBodies.Add(p!.Value.GetRawText());
                return MockAcpServer.OkJson("{}");
            }

            if (method == AcpMethods.RotationClear)
            {
                clearCooldownIds.Add(p!.Value.GetProperty("id").GetString()!);
                return MockAcpServer.OkJson("{}");
            }

            if (method == AcpMethods.AccountsFingerprintUpdate)
            {
                fingerprintBodies.Add(p!.Value.GetRawText());
                return MockAcpServer.Ok(new FingerprintViewDto { Backend = "camoufox" }, AcpJsonContext.Default.FingerprintViewDto);
            }

            if (method == AcpMethods.AccountsDelete)
            {
                string id = p!.Value.GetProperty("id").GetString()!;
                deleteIds.Add(id);
                accountsData.RemoveAll(a => a.Id == id);
                return MockAcpServer.OkJson("{}");
            }

            if (method == AcpMethods.VaultExport)
            {
                VaultExportRequest req = p!.Value.Deserialize(AcpJsonContext.Default.VaultExportRequest)!;
                vaultExportRequests.Add(req);
                byte[] encrypted = VaultCrypto.Encrypt(sampleVaultDoc, req.Passphrase, VaultCrypto.MinIterations);
                await t.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, sid, encrypted));
                return MockAcpServer.Ok(new VaultExportResponse
                {
                    AccountsExported = req.AccountIds?.Count ?? sampleVaultDoc.Accounts.Count,
                    TotalBytes = encrypted.Length,
                    Sha256 = Convert.ToHexStringLower(SHA256.HashData(encrypted)),
                }, AcpJsonContext.Default.VaultExportResponse);
            }

            return MockAcpServer.OkJson("{}");
        });

        List<string> importedIds = [];
        await using var dstServer = new MockAcpServer(dstServerT, (method, p, _, _) =>
        {
            if (method == AcpMethods.VaultImport)
            {
                VaultImportRequest req = p!.Value.Deserialize(AcpJsonContext.Default.VaultImportRequest)!;
                VaultDocumentDto dec = VaultCrypto.Decrypt(Convert.FromBase64String(req.VaultBase64), req.Passphrase);
                importedIds = dec.Accounts.Select(static a => a.Id).ToList();
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new VaultImportResponse { Imported = dec.Accounts.Count },
                    AcpJsonContext.Default.VaultImportResponse));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        }, transportKind: "ws");

        await srcServer.StartAsync();
        await dstServer.StartAsync();

        var (ctx, dialogs, files, _, _, _) = TestContextFactory.Create((profile, _) =>
            profile.Kind == GatewayProfileKind.LocalIpc ? srcClientT : dstClientT);
        await using var shell = new MainShellViewModel(ctx);
        ctx.Workspace.AddProfile(new GatewayProfile { Id = "local-ipc", Name = "Local", Kind = GatewayProfileKind.LocalIpc, DataDir = "/tmp/d" });
        ctx.Workspace.AddProfile(new GatewayProfile { Id = "remote-dst", Name = "Remote Target", Kind = GatewayProfileKind.RemoteWss, RemoteEndpoint = "wss://target.example.com/api/acp/v1" });
        await ctx.Workspace.ConnectAsync("local-ipc");
        await ctx.Workspace.ConnectAsync("remote-dst");
        ctx.Workspace.SetActiveGateway("local-ipc");

        AccountsViewModel vm = shell.Accounts;
        await vm.RefreshAsync();

        void SelectFirstTwo()
        {
            vm.AllAccounts.Single(static r => r.Id == "demo-01").IsSelectedForBatch = true;
            vm.AllAccounts.Single(static r => r.Id == "demo-02").IsSelectedForBatch = true;
        }

        // 1. BatchEnable
        SelectFirstTwo();
        await vm.BatchEnableCommand.ExecuteAsync(null);
        Assert.Equal(2, updateBodies.Count);
        using (JsonDocument d0 = JsonDocument.Parse(updateBodies[0]))
        using (JsonDocument d1 = JsonDocument.Parse(updateBodies[1]))
        {
            Assert.Equal("demo-01", d0.RootElement.GetProperty("id").GetString());
            Assert.False(d0.RootElement.GetProperty("disabled").GetBoolean());
            Assert.Equal("demo-02", d1.RootElement.GetProperty("id").GetString());
            Assert.False(d1.RootElement.GetProperty("disabled").GetBoolean());
        }
        Assert.Equal(0, vm.SelectedBatchCount);
        Assert.False(vm.HasBatchFailureSummary);

        // 2. BatchDisable
        updateBodies.Clear();
        SelectFirstTwo();
        await vm.BatchDisableCommand.ExecuteAsync(null);
        Assert.Equal(2, updateBodies.Count);
        using (JsonDocument d0 = JsonDocument.Parse(updateBodies[0]))
        using (JsonDocument d1 = JsonDocument.Parse(updateBodies[1]))
        {
            Assert.Equal("demo-01", d0.RootElement.GetProperty("id").GetString());
            Assert.True(d0.RootElement.GetProperty("disabled").GetBoolean());
            Assert.Equal("demo-02", d1.RootElement.GetProperty("id").GetString());
            Assert.True(d1.RootElement.GetProperty("disabled").GetBoolean());
        }
        Assert.Equal(0, vm.SelectedBatchCount);

        // 3. BatchClearCooldowns
        SelectFirstTwo();
        await vm.BatchClearCooldownsCommand.ExecuteAsync(null);
        Assert.Equal(["demo-01", "demo-02"], clearCooldownIds);
        Assert.Equal(0, vm.SelectedBatchCount);

        // 4. BatchSetBackend (timezone and locale must remain null/omitted)
        SelectFirstTwo();
        await vm.BatchSetBackendCommand.ExecuteAsync("camoufox");
        Assert.Equal(2, fingerprintBodies.Count);
        foreach ((string body, string expectedId) in fingerprintBodies.Zip(["demo-01", "demo-02"]))
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            Assert.Equal(expectedId, doc.RootElement.GetProperty("id").GetString());
            Assert.Equal("camoufox", doc.RootElement.GetProperty("backend").GetString());
            Assert.False(doc.RootElement.TryGetProperty("timezone", out _));
            Assert.False(doc.RootElement.TryGetProperty("locale", out _));
        }
        Assert.Equal(0, vm.SelectedBatchCount);

        // 5. BatchExportVault
        SelectFirstTwo();
        dialogs.PromptResult = "short";
        await vm.BatchExportVaultCommand.ExecuteAsync(null);
        Assert.Empty(vaultExportRequests);
        Assert.True(vm.HasError);

        dialogs.PromptResult = "strong-vault-passphrase-1";
        await vm.BatchExportVaultCommand.ExecuteAsync(null);
        VaultExportRequest exportReq = Assert.Single(vaultExportRequests);
        Assert.Equal(["demo-01", "demo-02"], exportReq.AccountIds);
        Assert.Equal(vm.VaultIncludeModels, exportReq.IncludeModels);
        Assert.NotNull(files.LastSavedBytes);
        Assert.Contains(Notifications(ctx), n => n.Title == Tr.VaultExported);

        // 6. BatchSyncToGateway
        vaultExportRequests.Clear();
        await vm.BatchSyncToGatewayCommand.ExecuteAsync("remote-dst");
        VaultExportRequest syncExportReq = Assert.Single(vaultExportRequests);
        Assert.Equal(["demo-01", "demo-02"], syncExportReq.AccountIds);
        Assert.Equal(["demo-01", "demo-02"], importedIds);
        Assert.Contains(Notifications(ctx), n => n.Title == Tr.AccountsSynced);

        // 7. BatchDelete: cancel first, then confirm
        dialogs.ConfirmResult = false;
        await vm.BatchDeleteCommand.ExecuteAsync(null);
        Assert.Empty(deleteIds);
        DialogRequest cancelReq = dialogs.Requests[^1];
        Assert.True(cancelReq.IsDanger);
        Assert.Contains("2", cancelReq.Message);
        Assert.Equal(2, vm.SelectedBatchCount);

        dialogs.ConfirmResult = true;
        await vm.BatchDeleteCommand.ExecuteAsync(null);
        Assert.Equal(["demo-01", "demo-02"], deleteIds);
        Assert.Equal(0, vm.SelectedBatchCount);
        Assert.Single(vm.AllAccounts);
        Assert.Equal("demo-03", vm.AllAccounts[0].Id);
    }

    [Fact]
    public async Task BatchRunner_PartialAndTotalFailuresContinueKeepFailedSelectedAndSummarize()
    {
        var accountsData = new List<AccountDto>
        {
            new() { Id = "demo-01", Name = "Demo One", Email = "one@example.com" },
            new() { Id = "demo-02", Name = "Demo Two", Email = "two@example.com" },
            new() { Id = "demo-03", Name = "Demo Three", Email = "three@example.com" },
        };
        var attemptedIds = new List<string>();
        var progressSnapshots = new List<(int Count, int Total, double Ratio)>();

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, (method, p, _, _) =>
        {
            if (method == AcpMethods.AccountsList)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new AccountsListResponse { Accounts = [.. accountsData] },
                    AcpJsonContext.Default.AccountsListResponse));
            }

            if (method == AcpMethods.AccountsUpdate)
            {
                string id = p!.Value.GetProperty("id").GetString()!;
                attemptedIds.Add(id);
                if (id == "demo-02")
                {
                    return Task.FromResult<AcpRpcResponseEnvelope?>(ErrorResponse("simulated account lock"));
                }

                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        });
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        AccountsViewModel vm = shell.Accounts;
        await vm.RefreshAsync();

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AccountsViewModel.BatchProgressCount) && vm.IsBatchRunning)
            {
                progressSnapshots.Add((vm.BatchProgressCount, vm.BatchProgressTotal, vm.BatchProgressRatio));
            }
        };

        // Partial failure: 2 succeed, 1 fails (middle item must not abort remaining item).
        vm.SelectAllVisibleCommand.Execute(null);
        await vm.BatchDisableCommand.ExecuteAsync(null);

        Assert.Equal(["demo-01", "demo-02", "demo-03"], attemptedIds);
        Assert.False(vm.IsBatchRunning);
        Assert.Contains(progressSnapshots, static s => s.Total == 3 && s.Count == 3 && Math.Abs(s.Ratio - 1.0) < 0.001);

        // Only the failed account stays selected.
        Assert.Equal(1, vm.SelectedBatchCount);
        Assert.Equal(["demo-02"], vm.AllAccounts.Where(static r => r.IsSelectedForBatch).Select(static r => r.Id).ToArray());

        // Failure summary is populated with Warning severity.
        Assert.True(vm.HasBatchFailureSummary);
        Assert.Equal(NotificationSeverity.Warning, vm.BatchFailureSeverity);
        AccountBatchFailure failure = Assert.Single(vm.LastBatchFailures);
        Assert.Equal("demo-02", failure.AccountId);
        Assert.Equal("Demo Two", failure.DisplayName);
        Assert.Contains("simulated account lock", failure.Error);
        Assert.Equal($"Demo Two: {failure.Error}", vm.BatchFailureDetail);

        // Retrying the remaining failed item alone produces Error severity (all failed).
        attemptedIds.Clear();
        await vm.BatchDisableCommand.ExecuteAsync(null);
        Assert.Equal(["demo-02"], attemptedIds);
        Assert.True(vm.HasBatchFailureSummary);
        Assert.Equal(NotificationSeverity.Error, vm.BatchFailureSeverity);
        Assert.Equal(1, vm.SelectedBatchCount);

        // Dismiss clears the summary.
        vm.DismissBatchFailureSummaryCommand.Execute(null);
        Assert.False(vm.HasBatchFailureSummary);
        Assert.Empty(vm.LastBatchFailures);
        Assert.Equal(string.Empty, vm.BatchFailureDetail);
    }

    private static IReadOnlyList<NotificationMessage> Notifications(UiAppContext context) =>
        ((InlineNotificationService)context.Notifications).Active;

    private static AcpRpcResponseEnvelope ErrorResponse(string message) =>
        new() { Ok = false, Error = new AcpErrorPayload { Code = "internal_error", Message = message } };
}

/// <summary>
/// Headless UI tests for <see cref="AccountsView"/> batch bar layout (Light/Dark, 1280/900/412,
/// Chinese/English) and pointer selection interactions (checkbox, plain click, Ctrl/Cmd, Shift range).
/// </summary>
[Collection(HeadlessCollection.Name)]
public sealed partial class AccountsBatchViewTests(HeadlessSessionFixture fixture)
{
    [GeneratedRegex(@"[\p{IsCJKSymbolsandPunctuation}\p{IsCJKUnifiedIdeographs}\p{IsHalfwidthandFullwidthForms}]")]
    private static partial Regex ChinesePattern();

    public static TheoryData<string, double, ClientLanguage> LayoutVariants => new()
    {
        { "Light", 1280, ClientLanguage.ZhCn },
        { "Dark", 900, ClientLanguage.ZhCn },
        { "Light", 412, ClientLanguage.En },
        { "Dark", 1280, ClientLanguage.En },
    };

    [Theory]
    [MemberData(nameof(LayoutVariants))]
    public Task BatchBarAndFailureSummary_CompleteLayoutWithZeroWarnings(string theme, double width, ClientLanguage language) =>
        fixture.Session.Dispatch(async () =>
        {
            Locale.Set(language);
            try
            {
                (DuplexPipeAcpTransport srcClientT, DuplexPipeAcpTransport srcServerT) = DuplexPipeAcpTransport.CreatePair("ipc");
                (DuplexPipeAcpTransport dstClientT, DuplexPipeAcpTransport dstServerT) = DuplexPipeAcpTransport.CreatePair("ws");

                await using var srcServer = new MockAcpServer(srcServerT, static (method, p, _, _) =>
                    Task.FromResult<AcpRpcResponseEnvelope?>(method switch
                    {
                        AcpMethods.AccountsList => MockAcpServer.Ok(DemoAccounts(), AcpJsonContext.Default.AccountsListResponse),
                        AcpMethods.AccountsUpdate when p!.Value.GetProperty("id").GetString() == "demo-02" =>
                            new AcpRpcResponseEnvelope { Ok = false, Error = new AcpErrorPayload { Code = "internal_error", Message = "simulated failure" } },
                        _ => MockAcpServer.OkJson("{}"),
                    }));
                await using var dstServer = new MockAcpServer(dstServerT, static (_, _, _, _) =>
                    Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}")), transportKind: "ws");
                await srcServer.StartAsync();
                await dstServer.StartAsync();

                var (ctx, _, _, _, _, _) = TestContextFactory.Create((profile, _) =>
                    profile.Kind == GatewayProfileKind.LocalIpc ? srcClientT : dstClientT,
                    time: new ManualTimeProvider(),
                    dialogs: new AvaloniaDialogService(),
                    dispatcher: new AvaloniaUiDispatcher());
                var shell = new MainShellViewModel(ctx);
                ctx.Workspace.AddProfile(new GatewayProfile { Id = "local-ipc", Name = "Local", Kind = GatewayProfileKind.LocalIpc, DataDir = "/tmp/d" });
                ctx.Workspace.AddProfile(new GatewayProfile { Id = "remote-dst", Name = "Remote Target", Kind = GatewayProfileKind.RemoteWss, RemoteEndpoint = "wss://target.example.com/api/acp/v1" });
                await ctx.Workspace.ConnectAsync("local-ipc");
                ctx.Workspace.SetActiveGateway("local-ipc");

                AccountsViewModel accounts = shell.Accounts;
                await shell.NavigateToAsync(NavigationModule.Accounts);
                await PumpUntilAsync(() => accounts.HasLoaded && !accounts.IsLoading, "the accounts loaded");

                // Trigger a partial failure so both the batch action bar and the failure InfoBar are visible.
                accounts.SelectAllVisibleCommand.Execute(null);
                await accounts.BatchDisableCommand.ExecuteAsync(null);
                await PumpUntilAsync(() => !accounts.IsBatchRunning && accounts.HasBatchFailureSummary, "the batch finished");
                Assert.True(accounts.ShowBatchBar);
                Assert.True(accounts.HasBatchFailureSummary);

                var sink = new CollectingLogSink();
                Logger.Sink = sink;
                Application.Current!.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                var view = new MainShellView { DataContext = shell };
                var window = new Window { Width = width, Height = 800, Content = view };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                var page = view.GetVisualDescendants().OfType<AccountsView>().Single();
                AssertLaidOut(view, sink, $"batch bar at {width}px ({theme}, {language})");

                Assert.NotNull(page.FindControl<TextBox>("PageSearchBox"));
                Border batchBar = page.FindControl<Border>("BatchActionBar")!;
                Assert.True(batchBar.IsEffectivelyVisible);
                InfoBar failureBar = page.FindControl<InfoBar>("BatchFailureInfoBar")!;
                Assert.True(failureBar.IsEffectivelyVisible);

                // Without another connected gateway, BatchSyncButton is disabled with Tr.NoOtherGateways tooltip.
                Button syncButton = page.FindControl<Button>("BatchSyncButton")!;
                Assert.False(syncButton.IsEnabled);
                Assert.Equal(Tr.NoOtherGateways, ToolTip.GetTip(syncButton));

                // Connect the second gateway and verify the sync MenuFlyout populates dynamically.
                await ctx.Workspace.ConnectAsync("remote-dst");
                await PumpUntilAsync(() => accounts.HasSyncTargets, "the second gateway synced");
                Assert.True(syncButton.IsEnabled);
                var flyout = Assert.IsType<MenuFlyout>(syncButton.Flyout);
                MenuItem targetItem = Assert.Single(flyout.Items.OfType<MenuItem>());
                Assert.Equal("Remote Target", targetItem.Header);
                Assert.Equal("remote-dst", targetItem.CommandParameter);

                if (language == ClientLanguage.En)
                {
                    foreach (TextBlock textBlock in batchBar.GetVisualDescendants().OfType<TextBlock>())
                    {
                        if (!string.IsNullOrEmpty(textBlock.Text))
                        {
                            Assert.False(ChinesePattern().IsMatch(textBlock.Text), $"Unexpected Chinese text in batch bar: {textBlock.Text}");
                        }
                    }

                    Assert.False(ChinesePattern().IsMatch(failureBar.Title ?? string.Empty), $"Unexpected Chinese title: {failureBar.Title}");
                    Assert.False(ChinesePattern().IsMatch(failureBar.Message ?? string.Empty), $"Unexpected Chinese message: {failureBar.Message}");
                }

                window.Close();
                Logger.Sink = null;
                await shell.DisposeAsync();
                return true;
            }
            finally
            {
                Locale.Set(ClientLanguage.ZhCn);
            }
        }, CancellationToken.None);

    [Fact]
    public Task PointerInteractions_CheckboxPlainClickCtrlAndShiftRange() =>
        fixture.Session.Dispatch(async () =>
        {
            (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
            await using var server = new MockAcpServer(serverT, static (method, _, _, _) =>
                Task.FromResult<AcpRpcResponseEnvelope?>(method switch
                {
                    AcpMethods.AccountsList => MockAcpServer.Ok(DemoAccounts(), AcpJsonContext.Default.AccountsListResponse),
                    AcpMethods.AccountsFingerprint => MockAcpServer.Ok(new FingerprintViewDto { Backend = "auto" }, AcpJsonContext.Default.FingerprintViewDto),
                    _ => MockAcpServer.OkJson("{}"),
                }));
            await server.StartAsync();

            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                (_, _) => clientT,
                time: new ManualTimeProvider(),
                dialogs: new AvaloniaDialogService());
            var shell = new MainShellViewModel(ctx);
            await shell.WorkspaceConnect.AttachLocalIpcAsync();
            AccountsViewModel accounts = shell.Accounts;
            await shell.NavigateToAsync(NavigationModule.Accounts);
            await TestWait.UntilAsync(() => accounts.HasLoaded && !accounts.IsLoading, "the accounts loaded");

            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            var view = new MainShellView { DataContext = shell };
            var window = new Window { Width = 1280, Height = 800, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var page = view.GetVisualDescendants().OfType<AccountsView>().Single();
            AssertLaidOut(view, sink, "pointer interaction setup");

            SettingsCard[] Cards() => page.FindControl<ItemsControl>("AccountList")!
                .GetVisualDescendants()
                .OfType<SettingsCard>()
                .Where(static c => c.DataContext is AccountRowViewModel && c.IsEffectivelyVisible)
                .ToArray();

            SettingsCard[] cards = Cards();
            Assert.Equal(3, cards.Length);

            // 1. Clicking the checkbox selects demo-01 without opening Details.
            CheckBox firstBox = cards[0].GetVisualDescendants().OfType<CheckBox>().Single();
            Click(window, firstBox, RawInputModifiers.None);
            Assert.True(accounts.Accounts[0].IsSelectedForBatch);
            Assert.Equal(1, accounts.SelectedBatchCount);
            Assert.False(accounts.IsDetailsOpen);

            // 2. Shift-clicking the third card selects the inclusive range (demo-01..demo-03) without opening Details.
            TextBlock thirdTitle = cards[2].GetVisualDescendants().OfType<TextBlock>().First(static t => t.Text == "Demo Three");
            Click(window, thirdTitle, RawInputModifiers.Shift);
            Assert.Equal(3, accounts.SelectedBatchCount);
            Assert.All(accounts.Accounts, static row => Assert.True(row.IsSelectedForBatch));
            Assert.False(accounts.IsDetailsOpen);

            // 3. Ctrl-clicking the second card toggles demo-02 off without opening Details.
            TextBlock secondTitle = cards[1].GetVisualDescendants().OfType<TextBlock>().First(static t => t.Text == "Demo Two");
            Click(window, secondTitle, RawInputModifiers.Control);
            Assert.Equal(2, accounts.SelectedBatchCount);
            Assert.False(accounts.Accounts[1].IsSelectedForBatch);
            Assert.False(accounts.IsDetailsOpen);

            // 4. Meta-clicking the second card toggles demo-02 back on without opening Details.
            Click(window, secondTitle, RawInputModifiers.Meta);
            Assert.Equal(3, accounts.SelectedBatchCount);
            Assert.True(accounts.Accounts[1].IsSelectedForBatch);
            Assert.False(accounts.IsDetailsOpen);

            // 5. Plain left-click on the first card still opens Details.
            TextBlock firstTitle = cards[0].GetVisualDescendants().OfType<TextBlock>().First(static t => t.Text == "Demo One");
            Click(window, firstTitle, RawInputModifiers.None);
            Assert.True(accounts.IsDetailsOpen);
            Assert.Equal("demo-01", accounts.SelectedAccount?.Id);

            Assert.Empty(sink.Events);
            window.Close();
            Logger.Sink = null;
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    private static async Task PumpUntilAsync(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail($"Timed out waiting for {what}.");
            }

            await Task.Delay(10);
        }
    }

    private static void Click(Window window, Control control, RawInputModifiers modifiers)
    {
        Point point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertLaidOut(Control view, CollectingLogSink sink, string what)
    {
        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.IsMeasureValid && view.IsArrangeValid, $"The accounts {what} did not complete layout.");
        Assert.True(sink.Events.Count == 0, $"The accounts {what} logged:{Environment.NewLine}{string.Join(Environment.NewLine, sink.Events)}");
    }

    private static AccountsListResponse DemoAccounts() => new()
    {
        PreferredAccountId = "demo-01",
        Accounts =
        [
            new AccountDto { Id = "demo-01", Name = "Demo One", Email = "one@example.com", AuthUser = "0", BenefitTier = "pro" },
            new AccountDto { Id = "demo-02", Name = "Demo Two", Email = "two@example.com", Disabled = true },
            new AccountDto { Id = "demo-03", Name = "Demo Three", Email = "three@example.com" },
        ],
    };
}
