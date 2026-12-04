// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Logging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// The accounts page with data: the list of cards, the details and backup sub pages and the import
/// dialog all complete layout without binding errors, which the empty render smoke test cannot reach.
/// </summary>
[Collection(HeadlessCollection.Name)]
public sealed class AccountsViewTests(HeadlessSessionFixture fixture)
{
    private static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static TheoryData<string, double> Variants => new()
    {
        { "Light", 1280 },
        { "Dark", 900 },
        { "Light", 412 },
    };

    [Theory]
    [MemberData(nameof(Variants))]
    public Task ListSubPagesAndImportDialog_CompleteLayout(string theme, double width) =>
        fixture.Session.Dispatch(async () =>
        {
            (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
            await using var server = new MockAcpServer(serverT, static (method, _, _, _) =>
                Task.FromResult<AcpRpcResponseEnvelope?>(method switch
                {
                    AcpMethods.AccountsList => MockAcpServer.Ok(DemoAccounts(), AcpJsonContext.Default.AccountsListResponse),
                    AcpMethods.AccountsFingerprint => MockAcpServer.Ok(DemoFingerprint(), AcpJsonContext.Default.FingerprintViewDto),
                    _ => MockAcpServer.OkJson("{}"),
                }));
            await server.StartAsync();

            // A frozen clock keeps the shell from polling while views are attached; the data loads
            // before any view exists, as the synchronous test dispatcher would update bound views
            // from the transport's thread.
            var router = new AvaloniaDialogService();
            var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT, time: new ManualTimeProvider(), dialogs: router);
            var shell = new MainShellViewModel(ctx);
            await shell.WorkspaceConnect.AttachLocalIpcAsync();
            AccountsViewModel accounts = shell.Accounts;
            await shell.NavigateToAsync(NavigationModule.Accounts);
            await TestWait.UntilAsync(() => accounts.HasLoaded && !accounts.IsLoading, "the accounts loaded");
            accounts.OpenDetailsCommand.Execute(accounts.Accounts.Single(static row => row.Id == "demo-03"));
            await TestWait.UntilAsync(() => accounts.HasFingerprint, "the fingerprint loaded");

            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            Application.Current!.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            var view = new MainShellView { DataContext = shell };
            var window = new Window { Width = width, Height = 800, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var page = view.GetVisualDescendants().OfType<AccountsView>().Single();

            // Details: the header card and every group, expanded.
            AssertLaidOut(view, sink, $"details at {width}px ({theme})");
            Assert.True(page.FindControl<ScrollViewer>("DetailsScroller")!.IsVisible);
            Assert.Contains(page.GetVisualDescendants().OfType<SettingsCard>(), static card => card.DataContext is CooldownRowViewModel && card.IsEffectivelyVisible);
            Assert.Contains(page.GetVisualDescendants().OfType<SettingsCard>(), static card => card.DataContext is DailyQuotaRowViewModel && card.IsEffectivelyVisible);

            // Backup and sync, with its account list expanded.
            accounts.OpenTransferCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            foreach (SettingsExpander expander in page.FindControl<ScrollViewer>("TransferScroller")!.GetVisualDescendants().OfType<SettingsExpander>())
            {
                expander.IsExpanded = true;
            }

            AssertLaidOut(view, sink, $"backup and sync at {width}px ({theme})");
            Assert.Equal(3, page.GetVisualDescendants().OfType<CheckBox>().Count(static box => box.DataContext is AccountRowViewModel && box.IsEffectivelyVisible));

            // The list: one clickable card per account that opens its details.
            Assert.True(shell.TryGoBack());
            AssertLaidOut(view, sink, $"list at {width}px ({theme})");
            SettingsCard[] rows = page.GetVisualDescendants().OfType<SettingsCard>()
                .Where(static card => card.DataContext is AccountRowViewModel && card.IsClickEnabled && card.IsEffectivelyVisible)
                .ToArray();
            Assert.Equal(3, rows.Length);
            Assert.All(rows, row => Assert.Same(accounts.OpenDetailsCommand, row.Command));

            // The import dialog hosts its form in the shell overlay.
            accounts.OpenImportCommand.Execute(null);
            accounts.Import.IsVerify = true;
            AssertLaidOut(view, sink, $"import dialog at {width}px ({theme})");
            ContentControl dialogContent = view.FindControl<ContentControl>("DialogContent")!;
            Assert.True(dialogContent.IsEffectivelyVisible);
            Assert.IsType<AccountImportView>(dialogContent.GetVisualDescendants().OfType<AccountImportView>().Single());
            Assert.False(shell.IsModalPrimaryEnabled);
            accounts.Import.CookieText = "SID=demo";
            Assert.True(shell.IsModalPrimaryEnabled);
            Assert.Equal("验证并导入", shell.ModalConfirmText);

            // Closing completes the dialog on another thread; detach the views first.
            window.Close();
            Logger.Sink = null;
            shell.CancelModal();
            await TestWait.UntilAsync(() => !shell.IsModalOpen, "the dialog closed");
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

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
        ActiveGenerationAccountId = "demo-01",
        Accounts =
        [
            new AccountDto { Id = "demo-01", Name = "Demo One", Email = "one@example.com", AuthUser = "0", BenefitTier = "pro" },
            new AccountDto { Id = "demo-02", Name = "Demo Two", Email = "two@example.com", Disabled = true },
            new AccountDto
            {
                Id = "demo-03",
                Name = "Demo Three",
                Email = "three@example.com",
                Failures =
                [
                    new CooldownDto { Model = "*", Until = Now + 600, Count = 2, Kind = "rate_limit" },
                    new CooldownDto { Model = "models/gemini-3.1-pro", Until = 0, Count = 1, Kind = "permission" },
                ],
                DailyUsage =
                [
                    new DailyUsageDto { Model = "models/gemini-3.1-pro", Requests = 50, Tokens = 10, RequestLimit = 50, Exhausted = true },
                    new DailyUsageDto { Model = "models/gemini-3.1-flash-lite", Requests = 3, Tokens = 1200, RequestLimit = 1000 },
                ],
            },
        ],
    };

    private static FingerprintViewDto DemoFingerprint() => new()
    {
        Seed = 424242,
        Platform = "windows",
        Backend = "auto",
        EffectiveBackend = "camoufox",
        Identity = "firefox",
        SpidermonkeyAvailable = false,
        Timezone = string.Empty,
        Locale = string.Empty,
        EffectiveTimezone = "Asia/Shanghai",
        EffectiveLocale = "en-US",
        HostTimezone = "Asia/Shanghai",
        HostLocale = "en-US",
    };
}
