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
}
