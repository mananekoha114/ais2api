// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Logging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// The shell view after the Windows 11 Settings app: a clean title bar with the back button, the gateway
/// card heading the pane, and the platform back requests.
/// </summary>
[Collection(HeadlessCollection.Name)]
public sealed class ShellViewTests(HeadlessSessionFixture fixture)
{
    [Fact]
    public Task GatewayCard_OpensTheGatewayFlyout_WithWorkingBindings() =>
        fixture.Session.Dispatch(async () =>
        {
            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Shell view tests never open a transport."));
            foreach (string id in new[] { "remote-a", "remote-b" })
            {
                ctx.Workspace.AddProfile(new GatewayProfile
                {
                    Id = id,
                    Name = $"demo-{id}",
                    Kind = GatewayProfileKind.RemoteWss,
                    RemoteEndpoint = $"wss://{id}.example.com/api/acp/v1",
                    AutoConnect = false,
                });
            }

            var shell = new MainShellViewModel(ctx);
            var view = new MainShellView { DataContext = shell };
            var window = new Window { Width = 1280, Height = 800, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Button card = view.FindControl<Button>("GatewayCard")!;
            var flyout = (Flyout)card.Flyout!;
            flyout.ShowAt(card);
            Dispatcher.UIThread.RunJobs();

            var content = (Control)flyout.Content!;
            Button[] items = content.GetVisualDescendants().OfType<Button>()
                .Where(b => b.DataContext is GatewaySwitcherItemViewModel)
                .ToArray();
            Assert.Equal(2, items.Length);
            Assert.All(items, b => Assert.Same(shell.SelectGatewayCommand, b.Command));

            // Choosing another gateway activates it and closes the flyout.
            Button other = items.Single(b => !((GatewaySwitcherItemViewModel)b.DataContext!).IsActive);
            string otherId = ((GatewaySwitcherItemViewModel)other.DataContext!).Id;
            other.Command!.Execute(other.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(otherId, ctx.Workspace.ActiveGatewayId);
            Assert.False(flyout.IsOpen);

            window.Close();
            await shell.DisposeAsync();
            Logger.Sink = null;
            Assert.True(sink.Events.Count == 0, string.Join(Environment.NewLine, sink.Events));
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task TitleBar_ShowsBackOnlyOnSubPages_AndPlatformBackRequestsLeaveThem() =>
        fixture.Session.Dispatch(async () =>
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Shell view tests never open a transport."));
            var shell = new MainShellViewModel(ctx);
            var view = new MainShellView { DataContext = shell };
            var window = new Window { Width = 1280, Height = 800, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // Health lives on the gateway card at the top of the pane, not in the title bar.
            Grid titleBar = view.FindControl<Grid>("TitleBarContent")!;
            Assert.Empty(titleBar.GetVisualDescendants().OfType<HealthPill>());
            Assert.True(view.FindControl<Button>("GatewayCard")!.IsEffectivelyVisible);
            Assert.False(view.FindControl<Button>("GatewaySwitcher")!.IsVisible);

            Button back = view.FindControl<Button>("BackButton")!;
            Assert.False(back.IsVisible);

            var page = new ShellTests.DrillInPage(ctx);
            shell.CurrentPage = page;
            page.IsInSubPage = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(back.IsVisible);

            // The mouse back button arrives as BackRequested.
            window.MouseDown(new Point(640, 400), MouseButton.XButton1);
            window.MouseUp(new Point(640, 400), MouseButton.XButton1);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, page.BackCount);
            Assert.False(back.IsVisible);

            // So does the Android back key.
            page.IsInSubPage = true;
            var request = new RoutedEventArgs(TopLevel.BackRequestedEvent);
            window.RaiseEvent(request);
            Assert.True(request.Handled);
            Assert.Equal(2, page.BackCount);

            // With nothing to leave the request stays unhandled, so Android can close the app.
            request = new RoutedEventArgs(TopLevel.BackRequestedEvent);
            window.RaiseEvent(request);
            Assert.False(request.Handled);
            Assert.Equal(2, page.BackCount);

            // The narrow layout has no pane; the title bar's gateway button takes the card's place.
            window.Width = 412;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsMinimalMode);
            Assert.True(view.FindControl<Button>("GatewaySwitcher")!.IsEffectivelyVisible);
            Assert.False(view.FindControl<Button>("GatewayCard")!.IsEffectivelyVisible);

            window.Close();
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task ShellHostView_DisablesAutoSafeAreaPadding_AndKeepsHostPaddingZero() =>
        fixture.Session.Dispatch(async () =>
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Shell view tests never open a transport."));
            var shell = new MainShellViewModel(ctx);
            var source = new FakeShellInsetsSource(new Thickness(0, 45, 0, 21));
            var host = new ShellHostView(_ => source) { DataContext = shell };
            var window = new Window { Width = 412, Height = 915, Content = host };

            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.False(TopLevel.GetAutoSafeAreaPadding(host));
            Assert.Equal(default, host.Padding);

            window.Close();
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task MainShellView_RefreshesSafeAreaWhenInsetsSourceUpdatesAfterScaling() =>
        fixture.Session.Dispatch(async () =>
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Shell view tests never open a transport."));
            var shell = new MainShellViewModel(ctx);
            var source = new FakeShellInsetsSource(new Thickness(0, 118, 0, 56));
            var host = new ShellHostView(_ => source);
            var window = new Window { Width = 412, Height = 915, Content = host };

            // Attach the visual tree before assigning DataContext to verify post-attach DataContext sync.
            window.Show();
            Dispatcher.UIThread.RunJobs();

            host.DataContext = shell;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Grid shellRoot = host.Shell.FindControl<Grid>("ShellRoot")!;
            Border bottomTabs = host.Shell.FindControl<Border>("BottomTabs")!;

            Assert.Equal(new Thickness(0, 118, 0, 56), shell.SafeAreaPadding);
            Assert.Equal(new Thickness(0, 118, 0, 0), shell.RootPadding);
            Assert.Equal(new Thickness(0, 0, 0, 56), shell.BottomTabsPadding);
            Assert.Equal(new Thickness(0, 118, 0, 0), shellRoot.Margin);
            Assert.Equal(new Thickness(0, 0, 0, 56), bottomTabs.Padding);
            Assert.Equal(default, host.Padding);

            // Simulate TopLevel.ScalingChanged updating safe-area padding from raw px to DIPs.
            source.Update(new Thickness(0, 45, 0, 21));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(new Thickness(0, 45, 0, 21), shell.SafeAreaPadding);
            Assert.Equal(new Thickness(0, 45, 0, 0), shell.RootPadding);
            Assert.Equal(new Thickness(0, 0, 0, 21), shell.BottomTabsPadding);
            Assert.Equal(new Thickness(0, 45, 0, 0), shellRoot.Margin);
            Assert.Equal(new Thickness(0, 0, 0, 21), bottomTabs.Padding);
            Assert.Equal(default, host.Padding);

            window.Close();
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task ShellHostView_Rebuild_DisposesPreviousInsetsSource_AndKeepsAutoSafeAreaDisabled() =>
        fixture.Session.Dispatch(async () =>
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("Shell view tests never open a transport."));
            var shell = new MainShellViewModel(ctx);
            var created = new List<FakeShellInsetsSource>();
            Thickness nextInitial = new(0, 45, 0, 21);

            var host = new ShellHostView(_ =>
            {
                var source = new FakeShellInsetsSource(nextInitial);
                created.Add(source);
                return source;
            })
            {
                DataContext = shell,
            };
            var window = new Window { Width = 412, Height = 915, Content = host };

            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.Single(created);
            Assert.False(created[0].IsDisposed);
            Assert.Equal(new Thickness(0, 45, 0, 21), shell.SafeAreaPadding);
            Assert.False(TopLevel.GetAutoSafeAreaPadding(host));

            nextInitial = new Thickness(0, 32, 0, 18);
            host.Rebuild();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(2, created.Count);
            Assert.True(created[0].IsDisposed);
            Assert.False(created[1].IsDisposed);
            Assert.Equal(new Thickness(0, 32, 0, 18), shell.SafeAreaPadding);
            Assert.False(TopLevel.GetAutoSafeAreaPadding(host));

            // Updates on the rebuilt source propagate; the old detached source no longer affects the shell.
            created[0].Update(new Thickness(0, 99, 0, 99));
            Assert.Equal(new Thickness(0, 32, 0, 18), shell.SafeAreaPadding);

            created[1].Update(new Thickness(0, 40, 0, 20));
            Assert.Equal(new Thickness(0, 40, 0, 20), shell.SafeAreaPadding);

            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(created[1].IsDisposed);

            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task TopLevelShellInsetsSource_AttachesAndDisposesCleanly_OnDesktopWindow() =>
        fixture.Session.Dispatch(() =>
        {
            var window = new Window { Width = 800, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var source = new TopLevelShellInsetsSource(window);
            Assert.Equal(default, source.SafeAreaPadding);
            Assert.Equal(0.0, source.InputPaneBottomInset);

            source.Dispose();
            source.Dispose();

            window.Close();
            return true;
        }, CancellationToken.None);

    private sealed class FakeShellInsetsSource(Thickness initialSafeArea, double initialInputPaneBottomInset = 0.0)
        : IShellInsetsSource
    {
        public Thickness SafeAreaPadding { get; private set; } = initialSafeArea;

        public double InputPaneBottomInset { get; private set; } = initialInputPaneBottomInset;

        public bool IsDisposed { get; private set; }

        public event EventHandler? Changed;

        public void Update(Thickness safeAreaPadding, double inputPaneBottomInset = 0.0)
        {
            SafeAreaPadding = safeAreaPadding;
            InputPaneBottomInset = inputPaneBottomInset;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose() => IsDisposed = true;
    }
}
