// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Logging;
using Avalonia.Styling;
using Avalonia.Threading;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// Builds the real application (App.axaml styles and resources) on the headless platform.
/// </summary>
public static class HeadlessTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ais2ApiApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
}

public sealed class HeadlessSessionFixture : IDisposable
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));

    public void Dispose() => Session.Dispose();
}

/// <summary>
/// Tests on the one headless Avalonia session. They run alone, after the parallel tests: some switch the
/// process-wide <see cref="Ais2Api.Client.Core.Localization.Locale"/> language, which other tests read.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeadlessCollection : ICollectionFixture<HeadlessSessionFixture>
{
    public const string Name = "headless";
}

/// <summary>
/// Collects Avalonia framework log events at <see cref="LogEventLevel.Warning"/> and above. Avalonia
/// reports missing resources and failed bindings through the logger instead of throwing.
/// </summary>
internal sealed class CollectingLogSink : ILogSink
{
    private readonly List<string> _events = [];

    public IReadOnlyList<string> Events
    {
        get
        {
            lock (_events)
            {
                return [.. _events];
            }
        }
    }

    public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning;

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
        Log(level, area, source, messageTemplate, []);

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
    {
        if (!IsEnabled(level, area))
        {
            return;
        }

        string values = propertyValues.Length == 0 ? string.Empty : $" [{string.Join(" | ", propertyValues)}]";
        lock (_events)
        {
            _events.Add($"{level} {area} ({source?.GetType().Name ?? "-"}): {messageTemplate}{values}");
        }
    }
}

/// <summary>
/// Instantiates the shell and every page view through <see cref="AotViewLocator"/> and runs a full
/// layout pass. Runtime-only XAML failures (missing resources, broken templates, binding errors) are
/// either thrown or logged by Avalonia; both fail the test instead of surfacing on a user's screen.
/// </summary>
[Collection(HeadlessCollection.Name)]
public sealed class ViewRenderSmokeTests(HeadlessSessionFixture fixture)
{
    public static TheoryData<string, double> Variants => new()
    {
        { "Light", 1280 },
        { "Dark", 1280 },
        { "Light", 900 },
        { "Light", 412 },
        { "Dark", 412 },
    };

    [Theory]
    [MemberData(nameof(Variants))]
    public Task ShellAndEveryPageCompleteLayout(string theme, double width) =>
        fixture.Session.Dispatch(async () =>
        {
            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            Application.Current!.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;

            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Render smoke tests never open a transport."));
            var shell = new MainShellViewModel(ctx);
            var locator = new AotViewLocator();

            var onboardingLocal = new OnboardingViewModel(shell, shell.ConfirmModal);
            var onboardingRemote = new OnboardingViewModel(shell, shell.ConfirmModal) { IsRemote = true };
            var onboardingReady = new OnboardingViewModel(shell, shell.ConfirmModal);
            onboardingReady.ShowReadyStep("Local demo gateway", "http://127.0.0.1:18451/v1");

            object[] viewModels =
            [
                shell,
                shell.WorkspaceConnect,
                shell.WorkspaceConnect.AddGateway,
                onboardingLocal,
                onboardingRemote,
                onboardingReady,
                shell.ChangePassword,
                shell.DashboardQueue,
                shell.Accounts,
                shell.Models,
                shell.Keys,
                new CreatedKeyViewModel(ctx, "Demo app", "sk-ais-demo-0123456789abcdef"),
                shell.Stats,
                new RequestDetailsViewModel(ctx, new RequestDetailDto
                {
                    Id = "req-demo-1",
                    Endpoint = "messages",
                    Model = "models/gemini-3.1-flash-lite",
                    Status = "failed",
                    Error = "rate limited by upstream",
                    Attempts =
                    [
                        new RequestAttemptDto { Kind = "initial", Account = "demo-01", Error = "rate limited by upstream", Cost = new RequestCostDto { Reason = "missing_usage" } },
                    ],
                }),
                shell.Logs,
                shell.Config,
                shell.Diagnostics,
                shell.Settings,
                shell.More,
            ];

            foreach (object viewModel in viewModels)
            {
                Control view = locator.Build(viewModel) ?? throw new InvalidOperationException("Locator returned null.");
                Assert.False(view is TextBlock, $"No view registered for {viewModel.GetType().Name}.");

                view.DataContext = viewModel;
                var window = new Window { Width = width, Height = 800, Content = view };
                window.Show();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                Assert.True(
                    view.IsMeasureValid && view.IsArrangeValid,
                    $"{viewModel.GetType().Name} did not complete layout at {width}px ({theme}).");
                window.Close();
                Assert.True(
                    sink.Events.Count == 0,
                    $"{viewModel.GetType().Name} logged at {width}px ({theme}):{Environment.NewLine}{string.Join(Environment.NewLine, sink.Events)}");
            }

            // Also verify the shell with the command palette overlay open.
            shell.OpenCommandPalette();
            Control paletteShellView = locator.Build(shell) ?? throw new InvalidOperationException("Locator returned null.");
            paletteShellView.DataContext = shell;
            var paletteWindow = new Window { Width = width, Height = 800, Content = paletteShellView };
            paletteWindow.Show();
            paletteWindow.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(
                paletteShellView.IsMeasureValid && paletteShellView.IsArrangeValid,
                $"MainShellViewModel (command palette) did not complete layout at {width}px ({theme}).");
            paletteWindow.Close();
            shell.CloseCommandPalette();
            Assert.True(
                sink.Events.Count == 0,
                $"MainShellViewModel (command palette) logged at {width}px ({theme}):{Environment.NewLine}{string.Join(Environment.NewLine, sink.Events)}");

            // Also verify AccountsView with the batch action bar, progress indicator, and failure summary visible.
            shell.Accounts.IsBatchRunning = true;
            shell.Accounts.BatchProgressCount = 1;
            shell.Accounts.BatchProgressTotal = 2;
            shell.Accounts.BatchProgressText = "Enabling accounts (1/2)";
            shell.Accounts.BatchFailureSeverity = NotificationSeverity.Warning;
            shell.Accounts.BatchFailureTitle = "Batch enable partially failed (1 succeeded, 1 failed)";
            shell.Accounts.BatchFailureDetail = "Demo Two: transient error";
            shell.Accounts.HasBatchFailureSummary = true;
            Control batchAccountsView = locator.Build(shell.Accounts) ?? throw new InvalidOperationException("Locator returned null.");
            batchAccountsView.DataContext = shell.Accounts;
            var batchWindow = new Window { Width = width, Height = 800, Content = batchAccountsView };
            batchWindow.Show();
            batchWindow.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(
                batchAccountsView.IsMeasureValid && batchAccountsView.IsArrangeValid,
                $"AccountsViewModel (batch bar + failure summary) did not complete layout at {width}px ({theme}).");
            batchWindow.Close();
            shell.Accounts.IsBatchRunning = false;
            shell.Accounts.DismissBatchFailureSummaryCommand.Execute(null);
            Assert.True(
                sink.Events.Count == 0,
                $"AccountsViewModel (batch bar + failure summary) logged at {width}px ({theme}):{Environment.NewLine}{string.Join(Environment.NewLine, sink.Events)}");

            await shell.DisposeAsync();
            Logger.Sink = null;
            return true;
        }, CancellationToken.None);
}
