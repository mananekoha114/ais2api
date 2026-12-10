// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Ais2Api.Client.UI.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>Mouse wheel scrolling: a notch glides over the following frames instead of jumping.</summary>
[Collection(HeadlessCollection.Name)]
public sealed class SmoothScrollTests(HeadlessSessionFixture fixture)
{
    /// <summary>Distance of one wheel notch, as in Avalonia's own wheel handling.</summary>
    private const double Notch = 50;

    private static readonly Point Center = new(200, 150);

    [Fact]
    public Task WheelNotchGlidesInsteadOfJumping() =>
        fixture.Session.Dispatch(async () =>
        {
            (Window window, ScrollViewer page, FrameProbe probe) = ShowLongPage();
            await PageHostTests.PumpFramesAsync(TimeSpan.FromMilliseconds(50));

            window.MouseWheel(Center, new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();
            Assert.True(page.Offset.Y < Notch, $"The page jumped to {page.Offset.Y} at once.");

            var offsets = new List<double>();
            probe.Rendered = () => offsets.Add(page.Offset.Y);
            await PageHostTests.PumpFramesUntilAsync(() => page.Offset.Y >= Notch, probe);
            await PageHostTests.PumpFramesAsync(TimeSpan.FromMilliseconds(100), probe);
            string trace = string.Join(", ", offsets.Select(static y => y.ToString("0.0", CultureInfo.InvariantCulture)));
            Assert.True(offsets.Count(static y => y is > 0 and < Notch) >= 2, $"No frames between the start and the end: {trace}");
            Assert.Equal(offsets.Order(), offsets);
            Assert.Equal(Notch, page.Offset.Y);
            Assert.False(Presenter(page).IsGliding);
            window.Close();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task MotionPreferences_DisableSmoothScroll_AndScaleWheelSpeed() =>
        fixture.Session.Dispatch(async () =>
        {
            MotionPreferences.ResetToDefaults();
            try
            {
                (Window window, ScrollViewer page, _) = ShowLongPage();
                await PageHostTests.PumpFramesAsync(TimeSpan.FromMilliseconds(50));

                // 2.0x speed glides to 2 * Notch.
                MotionPreferences.SmoothScrollSpeed = 2.0;
                window.MouseWheel(Center, new Vector(0, -1));
                Dispatcher.UIThread.RunJobs();
                Assert.True(Presenter(page).IsGliding);
                await PageHostTests.PumpFramesUntilAsync(() => !Presenter(page).IsGliding);
                Assert.Equal(2 * Notch, page.Offset.Y);

                // Disabling smooth scroll (or enabling ReducedMotion) jumps in one step at configured speed.
                MotionPreferences.SmoothScrollEnabled = false;
                MotionPreferences.SmoothScrollSpeed = 1.5;
                window.MouseWheel(Center, new Vector(0, -1));
                Dispatcher.UIThread.RunJobs();
                Assert.False(Presenter(page).IsGliding);
                Assert.Equal(3.5 * Notch, page.Offset.Y);

                MotionPreferences.SmoothScrollEnabled = true;
                MotionPreferences.ReducedMotion = true;
                MotionPreferences.SmoothScrollSpeed = 1.0;
                window.MouseWheel(Center, new Vector(0, -1));
                Dispatcher.UIThread.RunJobs();
                Assert.False(Presenter(page).IsGliding);
                Assert.Equal(4.5 * Notch, page.Offset.Y);

                window.Close();
            }
            finally
            {
                MotionPreferences.ResetToDefaults();
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task NotchesDuringAGlideAddUp() =>
        fixture.Session.Dispatch(async () =>
        {
            (Window window, ScrollViewer page, _) = ShowLongPage();
            window.MouseWheel(Center, new Vector(0, -1));
            await PageHostTests.PumpFramesAsync(TimeSpan.FromMilliseconds(1));
            window.MouseWheel(Center, new Vector(0, -2));
            await PageHostTests.PumpFramesUntilAsync(() => !Presenter(page).IsGliding);
            Assert.Equal(3 * Notch, page.Offset.Y);
            window.Close();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task FractionalDeltasScrollAtOnce() =>
        fixture.Session.Dispatch(() =>
        {
            // Precision touch pads and free-spinning wheels report small steps of their own.
            (Window window, ScrollViewer page, _) = ShowLongPage();
            window.MouseWheel(Center, new Vector(0, -0.25));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.25 * Notch, page.Offset.Y);
            Assert.False(Presenter(page).IsGliding);
            window.Close();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task ShiftTurnsTheWheelHorizontal() =>
        fixture.Session.Dispatch(async () =>
        {
            var page = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = new Border { Width = 3000, Height = 3000 },
            };
            var window = new Window { Width = 400, Height = 300, Content = page };
            window.Show();
            window.UpdateLayout();

            window.MouseWheel(Center, new Vector(0, -1), RawInputModifiers.Shift);
            await PageHostTests.PumpFramesUntilAsync(() => !Presenter(page).IsGliding);
            Assert.Equal(new Vector(Notch, 0), page.Offset);
            window.Close();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task SettingTheOffsetDuringAGlideEndsIt() =>
        fixture.Session.Dispatch(async () =>
        {
            (Window window, ScrollViewer page, _) = ShowLongPage();
            window.MouseWheel(Center, new Vector(0, -4));
            await PageHostTests.PumpFramesAsync(TimeSpan.FromMilliseconds(1));
            Assert.True(Presenter(page).IsGliding);

            page.Offset = new Vector(0, 10);
            await PageHostTests.PumpFramesAsync(TimeSpan.FromMilliseconds(200));
            Assert.False(Presenter(page).IsGliding);
            Assert.Equal(10, page.Offset.Y);
            window.Close();
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task AListAtItsEdgeLetsTheWheelScrollThePage() =>
        fixture.Session.Dispatch(async () =>
        {
            var list = new ScrollViewer { Height = 100, Content = new Border { Height = 400 } };
            var page = new ScrollViewer
            {
                Content = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Top,
                    Children = { list, new Border { Height = 3000 } },
                },
            };
            var window = new Window { Width = 400, Height = 300, Content = page };
            window.Show();
            window.UpdateLayout();
            var overList = new Point(200, 50);

            // Inside its range the list takes the notch and the page stays put.
            window.MouseWheel(overList, new Vector(0, -1));
            await PageHostTests.PumpFramesUntilAsync(() => !Presenter(list).IsGliding);
            Assert.Equal(Notch, list.Offset.Y);
            Assert.Equal(0, page.Offset.Y);

            // At its end the list passes the notch on.
            list.Offset = new Vector(0, 300);
            window.UpdateLayout();
            window.MouseWheel(overList, new Vector(0, -1));
            await PageHostTests.PumpFramesUntilAsync(() => !Presenter(page).IsGliding);
            Assert.Equal(300, list.Offset.Y);
            Assert.Equal(Notch, page.Offset.Y);
            window.Close();
            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(0, -3, true)]
    [InlineData(-1, 0, true)]
    [InlineData(0, 0.25, false)]
    [InlineData(0, 1.5, false)]
    [InlineData(0.1, 1, false)]
    [InlineData(0, 0, false)]
    public void OnlyWholeNotchesGlide(double x, double y, bool expected) =>
        Assert.Equal(expected, SmoothScrollContentPresenter.IsWholeNotches(new Vector(x, y)));

    [Fact]
    public void GlideApproachesTheTargetAndEndsOnIt()
    {
        var animator = new SmoothScrollAnimator();
        var maximum = new Vector(0, 1000);
        Assert.True(animator.AddStep(default, new Vector(0, Notch), maximum));

        var offset = default(Vector);
        var offsets = new List<double>();
        for (int frame = 0; frame < 60 && animator.IsActive; frame++)
        {
            offset = animator.Advance(offset, TimeSpan.FromMilliseconds(16), maximum);
            offsets.Add(offset.Y);
        }

        Assert.False(animator.IsActive);
        Assert.Equal(Notch, offset.Y);
        Assert.Equal(offsets.Order(), offsets);
        Assert.Equal(offsets.Count, offsets.Distinct().Count());
        Assert.InRange(offsets.Count, 5, 20);
    }

    [Fact]
    public void NotchesDuringAGlideStartFromItsTarget()
    {
        var animator = new SmoothScrollAnimator();
        var maximum = new Vector(0, 1000);
        animator.AddStep(default, new Vector(0, Notch), maximum);
        Vector offset = animator.Advance(default, TimeSpan.FromMilliseconds(16), maximum);

        Assert.True(animator.AddStep(offset, new Vector(0, Notch), maximum));
        Assert.Equal(new Vector(0, 2 * Notch), animator.Target);
    }

    [Fact]
    public void StepsStopAtTheEdges()
    {
        var animator = new SmoothScrollAnimator();
        var maximum = new Vector(0, 1000);

        Assert.False(animator.AddStep(default, new Vector(0, -Notch), maximum));
        Assert.False(animator.IsActive);

        Assert.True(animator.AddStep(new Vector(0, 980), new Vector(0, Notch), maximum));
        Assert.Equal(new Vector(0, 1000), animator.Target);
        Assert.False(animator.AddStep(new Vector(0, 990), new Vector(0, Notch), maximum));
        Assert.True(animator.IsActive);
    }

    [Fact]
    public void ShorterContentEndsTheGlideAtItsNewEnd()
    {
        var animator = new SmoothScrollAnimator();
        animator.AddStep(new Vector(0, 100), new Vector(0, 400), new Vector(0, 1000));

        var shorter = new Vector(0, 200);
        Vector offset = new(0, 100);
        for (int frame = 0; frame < 60 && animator.IsActive; frame++)
        {
            offset = animator.Advance(offset, TimeSpan.FromMilliseconds(16), shorter);
            Assert.InRange(offset.Y, 100, 200);
        }

        Assert.Equal(shorter, offset);
    }

    [Fact]
    public void TheGlideDoesNotDependOnTheFrameRate()
    {
        static double OffsetAfter48Milliseconds(int frameMilliseconds)
        {
            var animator = new SmoothScrollAnimator();
            var maximum = new Vector(0, 1000);
            animator.AddStep(default, new Vector(0, 4 * Notch), maximum);
            var offset = default(Vector);
            for (int elapsed = 0; elapsed < 48; elapsed += frameMilliseconds)
            {
                offset = animator.Advance(offset, TimeSpan.FromMilliseconds(frameMilliseconds), maximum);
            }

            return offset.Y;
        }

        double at60Hz = OffsetAfter48Milliseconds(16);
        Assert.Equal(at60Hz, OffsetAfter48Milliseconds(8), 6);
        Assert.Equal(at60Hz, OffsetAfter48Milliseconds(4), 6);
        Assert.Equal(at60Hz, OffsetAfter48Milliseconds(24), 6);
    }

    private static SmoothScrollContentPresenter Presenter(ScrollViewer scrollViewer) =>
        Assert.IsType<SmoothScrollContentPresenter>(scrollViewer.Presenter);

    private static (Window Window, ScrollViewer Page, FrameProbe Probe) ShowLongPage()
    {
        var page = new ScrollViewer { Content = new StackPanel { Children = { new Border { Height = 3000 } } } };
        var probe = new FrameProbe();
        var window = new Window { Width = 400, Height = 300, Content = new Panel { Children = { page, probe } } };
        window.Show();
        window.UpdateLayout();
        return (window, page, probe);
    }
}
