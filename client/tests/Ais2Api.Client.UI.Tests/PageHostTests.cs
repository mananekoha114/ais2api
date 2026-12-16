// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The shell's page area: switching pages fades through without a blank frame.</summary>
[Collection(HeadlessCollection.Name)]
public sealed class PageHostTests(HeadlessSessionFixture fixture)
{
    /// <summary>The least opacity some page must have in every frame of a page switch.</summary>
    private const double VisibleFloor = 0.3;

    [Fact]
    public Task SwitchingPagesNeverShowsABlankContentArea() =>
        fixture.Session.Dispatch(async () =>
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("The page switch test never opens a transport."));
            var shell = new MainShellViewModel(ctx);
            var view = new MainShellView { DataContext = shell };
            var probe = new FrameProbe();
            var window = new Window { Width = 1280, Height = 800, Content = new Panel { Children = { view, probe } } };
            window.Show();
            Control layer = view.FindControl<Border>("ContentLayer")!;
            await PumpFramesAsync(TimeSpan.FromMilliseconds(100), probe);

            foreach (ModuleViewModelBase next in new ModuleViewModelBase[] { shell.Settings, shell.WorkspaceConnect, shell.Settings })
            {
                // Sampled while each frame renders, after the layout pass and the animations it started.
                var frames = new List<(double Max, double Current)>();
                probe.Rendered = () => frames.Add((VisibleContentOpacity(layer, page: null), VisibleContentOpacity(layer, next)));
                shell.CurrentPage = next;
                await PumpFramesUntilAsync(() => frames.Count >= 3 && frames.TakeLast(3).All(static f => f.Current >= 0.999), probe);
                probe.Rendered = null;

                string trace = string.Join(", ", frames.Select(static f => $"{f.Max:0.00}/{f.Current:0.00}"));
                Assert.All(frames, frame => Assert.True(frame.Max >= VisibleFloor, $"A frame showed no page while switching to {next.GetType().Name}: {trace}"));

                // Once the new page has fully appeared it stays: no blink when the transition ends.
                int settled = frames.FindIndex(static f => f.Current >= 0.999);
                Assert.True(settled >= 0, $"{next.GetType().Name} never became fully opaque: {trace}");
                Assert.All(frames.Skip(settled), frame => Assert.True(frame.Current >= 0.999, $"{next.GetType().Name} blinked after it appeared: {trace}"));
            }

            window.Close();
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    [Fact]
    public void TimelineFadesThroughWithoutABlankFrame()
    {
        PageTransitionFrame start = PageTransitionTimeline.Evaluate(TimeSpan.Zero);
        Assert.Equal((1d, 0d, PageTransitionTimeline.Offset, false), (start.OutgoingOpacity, start.IncomingOpacity, start.IncomingOffsetY, start.IsComplete));
        Assert.Equal(0, PageTransitionTimeline.Evaluate(PageTransitionTimeline.FadeOutDuration).OutgoingOpacity, 9);
        Assert.Equal(0, PageTransitionTimeline.Evaluate(PageTransitionTimeline.FadeInDelay).IncomingOpacity, 9);
        Assert.Equal(TimeSpan.FromMilliseconds(300), PageTransitionTimeline.Duration);

        PageTransitionFrame previous = start;
        for (int ms = 1; ms <= 300; ms++)
        {
            PageTransitionFrame frame = PageTransitionTimeline.Evaluate(TimeSpan.FromMilliseconds(ms));
            Assert.True(frame.OutgoingOpacity <= previous.OutgoingOpacity, $"The old page came back at {ms} ms.");
            Assert.True(frame.IncomingOpacity >= previous.IncomingOpacity, $"The new page faded back at {ms} ms.");
            Assert.True(Math.Max(frame.OutgoingOpacity, frame.IncomingOpacity) >= VisibleFloor, $"Both pages were almost invisible at {ms} ms.");
            Assert.Equal(PageTransitionTimeline.Offset * (1 - frame.IncomingOpacity), frame.IncomingOffsetY, 9);
            previous = frame;
        }

        PageTransitionFrame end = PageTransitionTimeline.Evaluate(PageTransitionTimeline.Duration);
        Assert.Equal((0d, 1d, 0d, true), (end.OutgoingOpacity, end.IncomingOpacity, end.IncomingOffsetY, end.IsComplete));
    }

    [Fact]
    public Task KeptPagesAreReusedAndComeBackAtTheirTop() =>
        fixture.Session.Dispatch(async () =>
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("The page host test never opens a transport."));
            var shell = new MainShellViewModel(ctx);
            var view = new MainShellView { DataContext = shell };
            var window = new Window { Width = 1280, Height = 520, Content = view };
            window.Show();
            PageHost host = view.FindControl<PageHost>("PageHost")!;
            Control workspace = host.CurrentView!;

            shell.CurrentPage = shell.Settings;
            await SettleAsync(host);
            Control settings = host.CurrentView!;
            int shown = 0;
            settings.AddHandler(PageHost.PageShownEvent, (_, _) => shown++);
            ScrollViewer scroller = settings.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroller.Offset = new Vector(0, 300);
            window.UpdateLayout();
            Assert.True(scroller.Offset.Y > 0, "The settings page is too short to scroll in this window.");

            shell.CurrentPage = shell.WorkspaceConnect;
            await SettleAsync(host);
            Assert.Same(workspace, host.CurrentView);
            Assert.False(settings.IsEffectivelyVisible);

            shell.CurrentPage = shell.Settings;
            await SettleAsync(host);
            Assert.Same(settings, host.CurrentView);
            Assert.Equal(0, scroller.Offset.Y);
            Assert.Equal(1, shown);
            Assert.False(workspace.IsEffectivelyVisible);
            Assert.Single(view.GetVisualDescendants().OfType<SettingsView>());
            AssertAtRest(host);

            window.Close();
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task SwitchingDuringASwitchEndsWithOnlyTheCurrentPage() =>
        fixture.Session.Dispatch(async () =>
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("The page host test never opens a transport."));
            var shell = new MainShellViewModel(ctx);
            var view = new MainShellView { DataContext = shell };
            var window = new Window { Width = 1280, Height = 800, Content = view };
            window.Show();
            PageHost host = view.FindControl<PageHost>("PageHost")!;

            shell.CurrentPage = shell.Settings;
            await PumpFramesAsync(TimeSpan.FromMilliseconds(40));
            shell.CurrentPage = shell.WorkspaceConnect;
            shell.CurrentPage = shell.Settings;
            await SettleAsync(host);
            Assert.IsType<SettingsView>(host.CurrentView);
            AssertAtRest(host);

            window.Close();
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task FocusLeavesAPageThatIsSwitchedAway() =>
        fixture.Session.Dispatch(async () =>
        {
            var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                static (_, _) => throw new InvalidOperationException("The page host test never opens a transport."));
            var shell = new MainShellViewModel(ctx);
            var view = new MainShellView { DataContext = shell };
            var window = new Window { Width = 1280, Height = 800, Content = view };
            window.Show();
            PageHost host = view.FindControl<PageHost>("PageHost")!;
            shell.CurrentPage = shell.Settings;
            await SettleAsync(host);

            Control settings = host.CurrentView!;
            Control field = settings.GetVisualDescendants().OfType<Control>()
                .First(static c => c is Button or ComboBox or ToggleSwitch && c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled);
            Assert.True(field.Focus());
            Assert.True(settings.IsKeyboardFocusWithin);

            shell.CurrentPage = shell.WorkspaceConnect;
            Dispatcher.UIThread.RunJobs();
            Assert.False(settings.IsKeyboardFocusWithin);
            Assert.False(window.FocusManager?.GetFocusedElement() is Visual focused && settings.IsVisualAncestorOf(focused));

            window.Close();
            await shell.DisposeAsync();
            return true;
        }, CancellationToken.None);

    /// <summary>Only the current page is visible, fully opaque and in place; kept pages are hidden.</summary>
    private static void AssertAtRest(PageHost host)
    {
        Assert.False(host.IsTransitioning);
        Control current = host.CurrentView!;
        foreach (Control container in host.Children)
        {
            bool isCurrent = ReferenceEquals(container.GetVisualChildren().SingleOrDefault(), current);
            Assert.Equal(isCurrent, container.IsVisible);
            Assert.Equal(1, container.Opacity);
            Assert.True(container.IsHitTestVisible);
            if (isCurrent)
            {
                Assert.Null(container.RenderTransform);
            }
        }
    }

    /// <summary>Renders frames until the running page switch has ended.</summary>
    private static async Task SettleAsync(PageHost host)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        do
        {
            await PumpFramesAsync(TimeSpan.FromMilliseconds(50));
        }
        while (host.IsTransitioning && DateTime.UtcNow < deadline);

        Assert.False(host.IsTransitioning, "The page switch never ended.");
    }

    /// <summary>
    /// The highest opacity of a visible page root (the topmost control bound to a page model) under
    /// <paramref name="layer"/>, multiplied up to the layer; only <paramref name="page"/>'s root when given.
    /// </summary>
    internal static double VisibleContentOpacity(Control layer, ModuleViewModelBase? page)
    {
        double max = 0;
        foreach (Control control in layer.GetVisualDescendants().OfType<Control>())
        {
            if (control.DataContext is not ModuleViewModelBase model ||
                (page is not null && !ReferenceEquals(model, page)) ||
                (control.GetVisualParent() is Control parent && ReferenceEquals(parent.DataContext, model)) ||
                !control.IsEffectivelyVisible)
            {
                continue;
            }

            double opacity = 1;
            for (Visual? visual = control; visual is not null && !ReferenceEquals(visual, layer); visual = visual.GetVisualParent())
            {
                opacity *= visual.Opacity;
            }

            max = Math.Max(max, opacity);
        }

        return max;
    }

    /// <summary>
    /// Runs dispatcher jobs and render ticks for <paramref name="duration"/>; <paramref name="probe"/>,
    /// when given, renders in every frame.
    /// </summary>
    internal static async Task PumpFramesAsync(TimeSpan duration, FrameProbe? probe = null)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (elapsed.Elapsed < duration)
        {
            probe?.InvalidateVisual();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(8);
        }
    }

    /// <summary>Like <see cref="PumpFramesAsync"/>, until <paramref name="done"/> holds or a few seconds passed.</summary>
    internal static async Task PumpFramesUntilAsync(Func<bool> done, FrameProbe? probe = null)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!done() && DateTime.UtcNow < deadline)
        {
            await PumpFramesAsync(TimeSpan.FromMilliseconds(1), probe);
        }
    }

    [Fact]
    public Task ReducedMotionOrDisabledTransitions_SwitchImmediatelyWithoutAnimating() =>
        fixture.Session.Dispatch(async () =>
        {
            MotionPreferences.ResetToDefaults();
            try
            {
                var (ctx, _, _, _, _, _) = TestContextFactory.Create(
                    static (_, _) => throw new InvalidOperationException("No transport expected."));
                var shell = new MainShellViewModel(ctx);
                var view = new MainShellView { DataContext = shell };
                var window = new Window { Width = 1280, Height = 800, Content = view };
                window.Show();
                PageHost host = view.FindControl<PageHost>("PageHost")!;

                MotionPreferences.PageTransitionsEnabled = false;
                shell.CurrentPage = shell.Settings;
                Assert.False(host.IsTransitioning);

                MotionPreferences.PageTransitionsEnabled = true;
                MotionPreferences.ReducedMotion = true;
                shell.CurrentPage = shell.WorkspaceConnect;
                Assert.False(host.IsTransitioning);

                window.Close();
                await shell.DisposeAsync();
            }
            finally
            {
                MotionPreferences.ResetToDefaults();
            }

            return true;
        }, CancellationToken.None);
}

/// <summary>
/// An invisible control that reports each frame it renders in: what it reads then is what the frame
/// shows, after the layout pass and after the animations started in it took their first step.
/// </summary>
internal sealed class FrameProbe : Control
{
    public FrameProbe()
    {
        IsHitTestVisible = false;
    }

    public Action? Rendered { get; set; }

    public override void Render(Avalonia.Media.DrawingContext context) => Rendered?.Invoke();
}
