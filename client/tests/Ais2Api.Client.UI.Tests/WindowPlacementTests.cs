// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Logging;
using Avalonia.Threading;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

[Collection(HeadlessCollection.Name)]
public sealed class WindowPlacementTests(HeadlessSessionFixture fixture)
{
    private static readonly ScreenWorkArea[] PrimaryScreen = [new(0, 0, 1920, 1040, 1.0)];

    [Fact]
    public Task MainWindow_RestoresClampedBoundsAndMaximizedState_WithoutAvaloniaWarnings() =>
        fixture.Session.Dispatch(async () =>
        {
            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            try
            {
                var settings = ClientSettingsService.InMemory(new ClientSettings
                {
                    Window = new WindowPlacement
                    {
                        // Off the left edge of the single screen; must be pulled into [0, 1920).
                        X = -900,
                        Y = 120,
                        Width = 1040,
                        Height = 680,
                        Maximized = true,
                    },
                });
                var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                    static (_, _) => throw new InvalidOperationException("Window placement tests never open a transport."),
                    settings: settings);
                var shell = new MainShellViewModel(ctx);
                var window = new MainWindow(shell, PrimaryScreen);

                Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
                Assert.Equal(1040, window.Width);
                Assert.Equal(680, window.Height);
                Assert.Equal(new PixelPoint(0, 120), window.Position);
                Assert.Equal(WindowState.Maximized, window.WindowState);

                window.Show();
                Dispatcher.UIThread.RunJobs();

                // Closing while maximized preserves the restored normal bounds with Maximized = true.
                window.Close();
                Dispatcher.UIThread.RunJobs();

                WindowPlacement? persisted = ctx.Settings.Current.Window;
                Assert.NotNull(persisted);
                Assert.Equal(0, persisted.X);
                Assert.Equal(120, persisted.Y);
                Assert.Equal(1040, persisted.Width);
                Assert.Equal(680, persisted.Height);
                Assert.True(persisted.Maximized);

                await shell.DisposeAsync();
                Assert.True(sink.Events.Count == 0, string.Join(Environment.NewLine, sink.Events));
                return true;
            }
            finally
            {
                Logger.Sink = null;
            }
        }, CancellationToken.None);

    [Fact]
    public Task MainWindow_MoveResizeThenMaximizeAndClose_SavesNormalBoundsWithMaximizedTrue() =>
        fixture.Session.Dispatch(async () =>
        {
            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            try
            {
                var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                    static (_, _) => throw new InvalidOperationException("Window placement tests never open a transport."));
                var shell = new MainShellViewModel(ctx);
                var window = new MainWindow(shell, PrimaryScreen);

                Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);

                window.Show();
                Dispatcher.UIThread.RunJobs();

                window.Position = new PixelPoint(240, 180);
                window.Width = 980;
                window.Height = 640;
                Dispatcher.UIThread.RunJobs();

                WindowPlacement? afterNormalEdit = ctx.Settings.Current.Window;
                Assert.NotNull(afterNormalEdit);
                Assert.Equal(240, afterNormalEdit.X);
                Assert.Equal(180, afterNormalEdit.Y);
                Assert.Equal(980, afterNormalEdit.Width);
                Assert.Equal(640, afterNormalEdit.Height);
                Assert.False(afterNormalEdit.Maximized);

                // Moving without resizing still updates the saved position immediately.
                window.Position = new PixelPoint(300, 210);
                Dispatcher.UIThread.RunJobs();

                WindowPlacement? afterMoveOnly = ctx.Settings.Current.Window;
                Assert.NotNull(afterMoveOnly);
                Assert.Equal(300, afterMoveOnly.X);
                Assert.Equal(210, afterMoveOnly.Y);
                Assert.Equal(980, afterMoveOnly.Width);
                Assert.Equal(640, afterMoveOnly.Height);
                Assert.False(afterMoveOnly.Maximized);

                // Maximizing must keep the normal bounds and flip Maximized to true, even if the OS
                // subsequently reports maximized coordinates (-8, -8) and full-screen dimensions.
                window.WindowState = WindowState.Maximized;
                window.Position = new PixelPoint(-8, -8);
                window.Width = 1920;
                window.Height = 1040;
                Dispatcher.UIThread.RunJobs();

                // Simulate TrayService cancelling Closing to hide to tray: placement must still save.
                bool cancelledForTray = false;
                window.Closing += (_, e) =>
                {
                    if (!cancelledForTray)
                    {
                        cancelledForTray = true;
                        e.Cancel = true;
                        window.Hide();
                    }
                };

                window.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.True(cancelledForTray);

                WindowPlacement? afterTrayHide = ctx.Settings.Current.Window;
                Assert.NotNull(afterTrayHide);
                Assert.Equal(300, afterTrayHide.X);
                Assert.Equal(210, afterTrayHide.Y);
                Assert.Equal(980, afterTrayHide.Width);
                Assert.Equal(640, afterTrayHide.Height);
                Assert.True(afterTrayHide.Maximized);

                // Minimizing must never overwrite normal bounds or record Minimized as Maximized.
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.WindowState = WindowState.Minimized;
                window.Position = new PixelPoint(-32000, -32000);
                Dispatcher.UIThread.RunJobs();

                window.Close();
                Dispatcher.UIThread.RunJobs();

                WindowPlacement? afterMinimizedClose = ctx.Settings.Current.Window;
                Assert.NotNull(afterMinimizedClose);
                Assert.Equal(300, afterMinimizedClose.X);
                Assert.Equal(210, afterMinimizedClose.Y);
                Assert.Equal(980, afterMinimizedClose.Width);
                Assert.Equal(640, afterMinimizedClose.Height);
                Assert.False(afterMinimizedClose.Maximized);

                await shell.DisposeAsync();
                Assert.True(sink.Events.Count == 0, string.Join(Environment.NewLine, sink.Events));
                return true;
            }
            finally
            {
                Logger.Sink = null;
            }
        }, CancellationToken.None);

    [Fact]
    public Task MainWindow_DefaultConstructorOverload_HandlesHeadlessScreensCleanly() =>
        fixture.Session.Dispatch(async () =>
        {
            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            try
            {
                var settings = ClientSettingsService.InMemory(new ClientSettings
                {
                    Window = new WindowPlacement { X = 120, Y = 80, Width = 1000, Height = 650, Maximized = false },
                });
                var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                    static (_, _) => throw new InvalidOperationException("Window placement tests never open a transport."),
                    settings: settings);
                var shell = new MainShellViewModel(ctx);
                var window = new MainWindow(shell);

                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.Close();
                Dispatcher.UIThread.RunJobs();

                await shell.DisposeAsync();
                Assert.True(sink.Events.Count == 0, string.Join(Environment.NewLine, sink.Events));
                return true;
            }
            finally
            {
                Logger.Sink = null;
            }
        }, CancellationToken.None);
}
