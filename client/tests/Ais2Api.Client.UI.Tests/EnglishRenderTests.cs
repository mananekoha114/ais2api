// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections;
using System.Text.RegularExpressions;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// Renders the shell and every page in English against the demo gateway (ASCII names and data only)
/// and fails on any Chinese text the views show: text blocks and their runs, placeholders, tool tips,
/// menu items, string content and headers, and string items of lists. Also switches the language of
/// a running shell, which rebuilds the views and loads the current page again.
/// </summary>
[Collection(HeadlessCollection.Name)]
public sealed partial class EnglishRenderTests(HeadlessSessionFixture fixture)
{
    private static readonly NavigationModule[] Modules =
    [
        NavigationModule.WorkspaceConnect,
        NavigationModule.DashboardQueue,
        NavigationModule.Accounts,
        NavigationModule.Models,
        NavigationModule.Keys,
        NavigationModule.Stats,
        NavigationModule.Logs,
        NavigationModule.Config,
        NavigationModule.Diagnostics,
        NavigationModule.Settings,
        NavigationModule.ChangePassword,
        NavigationModule.More,
    ];

    [GeneratedRegex(@"[\p{IsCJKSymbolsandPunctuation}\p{IsCJKUnifiedIdeographs}\p{IsHalfwidthandFullwidthForms}]")]
    private static partial Regex ChinesePattern();

    [Theory]
    [InlineData(1280)]
    [InlineData(412)]
    public Task EveryPageShowsOnlyEnglish(double width) =>
        fixture.Session.Dispatch(async () =>
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            Locale.Set(ClientLanguage.En);
            var violations = new List<string>();
            try
            {
                await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();

                // The Avalonia dispatcher brings loaded data to the UI thread; the frozen clock keeps the shell from polling.
                var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                    (_, _) => gateway.ClientTransport,
                    time: new ManualTimeProvider(),
                    dialogs: new AvaloniaDialogService(),
                    dispatcher: new AvaloniaUiDispatcher());
                var shell = new MainShellViewModel(ctx);
                await ConnectAsync(shell);
                Assert.False(shell.WorkspaceConnect.HasError, shell.WorkspaceConnect.ErrorMessage);
                shell.Logs.IngestStreamChunk(gateway.BuildJournalChunk());

                foreach (NavigationModule module in Modules)
                {
                    await NavigateAsync(shell, module);
                    Collect(shell, width, module.ToString(), violations);
                }

                // The command palette overlay (populated list and empty state).
                await NavigateAsync(shell, NavigationModule.DashboardQueue);
                shell.OpenCommandPalette();
                Collect(shell, width, "command palette", violations);
                shell.CommandPalette.Query = "zzz-no-match";
                Collect(shell, width, "command palette (empty)", violations);
                shell.CloseCommandPalette();

                // The accounts batch bar, failure summary, sub pages, and the import dialog.
                AccountsViewModel accounts = shell.Accounts;
                await NavigateAsync(shell, NavigationModule.Accounts);
                await PumpUntilAsync(() => accounts.HasLoaded, "the accounts loaded");
                foreach (AccountRowViewModel row in accounts.Accounts.Take(2))
                {
                    row.IsSelectedForBatch = true;
                }

                accounts.BatchFailureSeverity = NotificationSeverity.Warning;
                accounts.BatchFailureTitle = Localization.Tr.BatchPartialFailureTitle(Localization.Tr.BatchOpEnable, 1, 1);
                accounts.BatchFailureDetail = "demo-02: transient failure";
                accounts.HasBatchFailureSummary = true;
                accounts.IsBatchRunning = true;
                accounts.BatchProgressCount = 1;
                accounts.BatchProgressTotal = 2;
                accounts.BatchProgressText = Localization.Tr.BatchProgress(Localization.Tr.BatchEnabling, 1, 2);
                Collect(shell, width, "accounts batch bar and failure summary", violations);
                accounts.IsBatchRunning = false;
                accounts.DismissBatchFailureSummaryCommand.Execute(null);
                accounts.ClearBatchSelectionCommand.Execute(null);

                accounts.OpenDetailsCommand.Execute(accounts.Accounts.Single(static row => row.Id == "demo-03"));
                await PumpUntilAsync(() => accounts.HasFingerprint, "the fingerprint loaded");
                Collect(shell, width, "account details", violations);

                accounts.OpenTransferCommand.Execute(null);
                Collect(shell, width, "backup and sync", violations);
                Assert.True(shell.TryGoBack());

                accounts.OpenImportCommand.Execute(null);
                await PumpUntilAsync(() => shell.IsModalOpen, "the import dialog opened");
                accounts.Import.IsVerify = true;
                Collect(shell, width, "import dialog", violations);
                shell.CancelModal();
                await PumpUntilAsync(() => !shell.IsModalOpen, "the dialog closed");

                // The "add gateway" dialog, in both modes.
                shell.WorkspaceConnect.OpenAddGatewayCommand.Execute(null);
                await PumpUntilAsync(() => shell.IsModalOpen, "the add gateway dialog opened");
                Collect(shell, width, "add gateway dialog (local)", violations);
                shell.WorkspaceConnect.AddGateway.KindIndex = 1;
                Collect(shell, width, "add gateway dialog (remote)", violations);
                shell.CancelModal();
                await PumpUntilAsync(() => !shell.IsModalOpen, "the dialog closed");

                // The onboarding dialog: local setup, remote setup, and ready next steps.
                var onboarding = new OnboardingViewModel(shell, shell.ConfirmModal);
                Task onboardingDialog = shell.Context.Dialogs.ShowAsync(new DialogRequest(Localization.Tr.OnboardingTitle, string.Empty)
                {
                    Content = onboarding,
                    PrimaryText = Localization.Tr.StartAndConnect,
                    CloseText = Localization.Tr.Skip,
                    IsWide = true,
                });
                await PumpUntilAsync(() => shell.IsModalOpen, "the onboarding dialog opened", onboardingDialog);
                Collect(shell, width, "onboarding dialog (local)", violations);
                onboarding.ModeIndex = 1;
                Collect(shell, width, "onboarding dialog (remote)", violations);
                onboarding.ShowReadyStep("Demo gateway", "http://127.0.0.1:18451/v1");
                Collect(shell, width, "onboarding dialog (ready)", violations);
                shell.ConfirmModal();
                await onboardingDialog;
                await PumpUntilAsync(() => !shell.IsModalOpen, "the onboarding dialog closed");

                // The one-time dialog of a new API key.
                await NavigateAsync(shell, NavigationModule.Keys);
                shell.Keys.NewKeyName = "Demo app";
                Task created = shell.Keys.CreateKeyAsync();
                await PumpUntilAsync(
                    () => shell.IsModalOpen,
                    "the new key dialog opened",
                    created,
                    () => $"Keys.IsBusy={shell.Keys.IsBusy}, Keys.ErrorMessage='{shell.Keys.ErrorMessage}', LastException={shell.Keys.LastException}");
                Collect(shell, width, "new key dialog", violations);
                shell.CancelModal();
                await created;
                await PumpUntilAsync(() => !shell.IsModalOpen, "the new key dialog closed");
                Assert.Equal(string.Empty, shell.Keys.LastCreatedSecret);

                // The usage page with custom dates, then a request's details.
                await NavigateAsync(shell, NavigationModule.Stats);
                shell.Stats.SelectedRange = Ais2Api.Client.Core.Formatting.UsageRange.Custom;
                shell.Stats.CustomEndDate = "2000-01-01";
                Collect(shell, width, "usage custom range", violations);
                shell.Stats.SelectedRange = Ais2Api.Client.Core.Formatting.UsageRange.All;
                await PumpUntilAsync(() => shell.Stats.HasRequests && !shell.Stats.IsBusy, "the requests loaded");
                Task inspect = shell.Stats.InspectRequestAsync(shell.Stats.Requests.First(static r => r.Id == "req-demo-7f36"));
                await PumpUntilAsync(
                    () => shell.IsModalOpen,
                    "the request details opened",
                    inspect,
                    () => $"Stats.IsBusy={shell.Stats.IsBusy}, Stats.ErrorMessage='{shell.Stats.ErrorMessage}'");
                Collect(shell, width, "request details dialog", violations);
                shell.CancelModal();
                await inspect;
                await PumpUntilAsync(() => !shell.IsModalOpen, "the request details closed");

                // The logs page with the details of a line.
                await NavigateAsync(shell, NavigationModule.Logs);
                shell.Logs.SelectedLine = shell.Logs.VisibleLines.Last(static line => line.IsCritical);
                Collect(shell, width, "log line details", violations);

                // The diagnostics page with the doctor result and the maintenance log open.
                await NavigateAsync(shell, NavigationModule.Diagnostics);
                await shell.Diagnostics.RunLocalDoctorAsync();
                await shell.Diagnostics.MaintainCamoufoxRuntimeAsync();
                await PumpUntilAsync(() => shell.Diagnostics.HasMaintenanceLog && shell.Diagnostics.IsDoctorExpanded, "the maintenance ran");
                Collect(shell, width, "diagnostics maintenance", violations);

                // The settings page with both license groups open.
                await NavigateAsync(shell, NavigationModule.Settings);
                shell.Settings.IsSourceOffersExpanded = true;
                shell.Settings.IsNoticesExpanded = true;
                Collect(shell, width, "settings licenses", violations);

                // The configuration page with a problem under a setting, and the forced password page.
                await NavigateAsync(shell, NavigationModule.Config);
                await PumpUntilAsync(() => shell.Config.ConfigFilePath.Length > 0, "the configuration loaded");
                shell.Config.Port = 0;
                Assert.NotNull(shell.Config.FieldErrors["port"]);
                Collect(shell, width, "configuration problem", violations);
                await NavigateAsync(shell, NavigationModule.ChangePassword);
                shell.ChangePassword.Configure(forced: true);
                Collect(shell, width, "forced password change", violations);

                await shell.DisposeAsync();
            }
            finally
            {
                Locale.Set(ClientLanguage.ZhCn);
            }

            Assert.True(violations.Count == 0, $"Chinese text in the English UI at {width}px:{Environment.NewLine}{string.Join(Environment.NewLine, violations.Distinct())}");
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task LanguageSwitch_RebuildsTheShellAndReloadsTheCurrentPage() =>
        fixture.Session.Dispatch(async () =>
        {
            int accountLoads = 0;
            (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
            await using var server = new MockAcpServer(serverT, (method, _, _, _) =>
            {
                if (method != AcpMethods.AccountsList)
                {
                    return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
                }

                Interlocked.Increment(ref accountLoads);
                var accounts = new AccountsListResponse
                {
                    Accounts = [new AccountDto { Id = "demo-01", Name = "Demo One", Email = "one@example.com" }],
                };
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(accounts, AcpJsonContext.Default.AccountsListResponse));
            });
            await server.StartAsync();

            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                (_, _) => clientT,
                time: new ManualTimeProvider(),
                dispatcher: new AvaloniaUiDispatcher());
            var shell = new MainShellViewModel(ctx);
            await ConnectAsync(shell);
            await NavigateAsync(shell, NavigationModule.Accounts);
            await PumpUntilAsync(() => shell.Accounts.HasLoaded, "the accounts loaded");
            int loadsBefore = Volatile.Read(ref accountLoads);

            var host = new ShellHostView { DataContext = shell };
            var window = new Window { Width = 1280, Height = 800, Content = host };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            MainShellView chineseShell = host.Shell;
            Assert.Contains("概览", Texts(host));
            Assert.Equal("账号", shell.CurrentPage.Title);

            try
            {
                Locale.Set(ClientLanguage.En);
                Dispatcher.UIThread.RunJobs();
                Assert.NotSame(chineseShell, host.Shell);
                Assert.Same(host.Shell, host.Child);
                Assert.Same(shell, host.Shell.DataContext);
                Assert.Equal("Accounts", shell.CurrentPage.Title);
                Assert.Equal("On", Application.Current!.Resources["Ais.Str.On"]);

                // The current page loads again, so the texts it keeps follow the new language too.
                await PumpUntilAsync(() => Volatile.Read(ref accountLoads) > loadsBefore && shell.Accounts.HasLoaded && !shell.Accounts.IsBusy, "the accounts loaded again");
                host.Shell.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                List<string> english = Texts(host);
                Assert.Contains("Overview", english);
                Assert.Contains("Demo One", english);
                Assert.DoesNotContain(english, text => ChinesePattern().IsMatch(text));
            }
            finally
            {
                Locale.Set(ClientLanguage.ZhCn);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Contains("概览", Texts(host));
            Assert.Equal("开", Application.Current!.Resources["Ais.Str.On"]);
            window.Close();
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    /// <summary>Shows the shell at <paramref name="width"/>, with every expander open, and records Chinese texts.</summary>
    private static void Collect(MainShellViewModel shell, double width, string what, List<string> violations)
    {
        var view = new MainShellView { DataContext = shell };
        var window = new Window { Width = width, Height = 800, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        foreach (Expander expander in view.GetVisualDescendants().OfType<Expander>())
        {
            expander.IsExpanded = true;
        }

        foreach (SettingsExpander expander in view.GetVisualDescendants().OfType<SettingsExpander>())
        {
            expander.IsExpanded = true;
        }

        view.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        List<string> texts = Texts(view);
        Assert.True(texts.Count >= 20, $"Only {texts.Count} texts found on {what} at {width}px.");
        violations.AddRange(texts.Where(static text => ChinesePattern().IsMatch(text)).Select(text => $"{what}: {text}"));

        // Closing a dialog completes it on another thread; the views are detached first.
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Texts a user can see or reach from <paramref name="root"/>, including closed menus and tool tips.</summary>
    private static List<string> Texts(Visual root)
    {
        var texts = new List<string>();
        foreach (Visual visual in root.GetSelfAndVisualDescendants())
        {
            switch (visual)
            {
                case TextBlock block:
                    Add(texts, block.Text);
                    if (block.Inlines is { } inlines)
                    {
                        foreach (Run run in inlines.OfType<Run>())
                        {
                            Add(texts, run.Text);
                        }
                    }

                    break;
                case TextBox box:
                    Add(texts, box.PlaceholderText);
                    Add(texts, box.Text);
                    break;
            }

            if (visual is not Control control)
            {
                continue;
            }

            Add(texts, ToolTip.GetTip(control) as string);
            if (control is ContentControl { Content: string content })
            {
                Add(texts, content);
            }

            if (control is HeaderedContentControl { Header: string header })
            {
                Add(texts, header);
            }

            if (control is ItemsControl { ItemsSource: IEnumerable items })
            {
                foreach (object? item in items)
                {
                    Add(texts, item as string);
                }
            }

            AddMenu(texts, (control as Button)?.Flyout);
            AddMenu(texts, control.ContextFlyout);
            if (control.ContextMenu is { } contextMenu)
            {
                AddMenuItems(texts, contextMenu.Items);
            }
        }

        return texts;
    }

    private static void AddMenu(List<string> texts, FlyoutBase? flyout)
    {
        if (flyout is MenuFlyout menu)
        {
            AddMenuItems(texts, menu.Items);
        }
    }

    private static void AddMenuItems(List<string> texts, IEnumerable items)
    {
        foreach (MenuItem item in items.OfType<MenuItem>())
        {
            Add(texts, item.Header as string);
            Add(texts, ToolTip.GetTip(item) as string);
            AddMenuItems(texts, item.Items);
        }
    }

    private static void Add(List<string> texts, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            texts.Add(text);
        }
    }

    /// <summary>Attaches the local gateway and waits for the overview the shell opens after connecting.</summary>
    private static async Task ConnectAsync(MainShellViewModel shell)
    {
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        await PumpUntilAsync(
            () => shell.CurrentPage.Module == NavigationModule.DashboardQueue && !shell.CurrentPage.IsBusy,
            "the overview opened after connecting");
    }

    /// <summary>Opens <paramref name="module"/>; the shell switches pages through the dispatcher.</summary>
    private static async Task NavigateAsync(MainShellViewModel shell, NavigationModule module)
    {
        await shell.NavigateToAsync(module);
        await PumpUntilAsync(() => shell.CurrentPage.Module == module && !shell.CurrentPage.IsBusy, $"{module} loaded");
    }

    /// <summary>Runs UI jobs until <paramref name="condition"/> holds; data loaded on other threads arrives through the dispatcher.</summary>
    private static async Task PumpUntilAsync(
        Func<bool> condition,
        string because,
        Task? watchedTask = null,
        Func<string>? describeState = null)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            if (watchedTask is { IsCompleted: true })
            {
                Dispatcher.UIThread.RunJobs();
                if (condition())
                {
                    return;
                }

                string detail = describeState?.Invoke() ?? string.Empty;
                if (watchedTask.IsFaulted)
                {
                    throw new InvalidOperationException($"Watched task faulted before {because}. {detail}", watchedTask.Exception);
                }

                throw new InvalidOperationException($"Watched task completed ({watchedTask.Status}) before {because}. {detail}");
            }

            if (DateTime.UtcNow > deadline)
            {
                string detail = describeState?.Invoke() ?? string.Empty;
                throw new TimeoutException($"Timed out waiting until {because}. {detail}");
            }

            await Task.Delay(10);
        }
    }
}
