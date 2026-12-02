// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Settings;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class WindowPlacementRulesTests
{
    private static readonly ScreenWorkArea Primary1080 = new(0, 0, 1920, 1040, 1.0);

    [Fact]
    public void Clamp_InBoundsOnSingleMonitor_PreservesPlacement()
    {
        var saved = new WindowPlacement { X = 220, Y = 140, Width = 1180, Height = 760, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [Primary1080]);

        Assert.Equal(saved, clamped);
    }

    [Fact]
    public void Clamp_NegativeCoordinatesOnSecondaryMonitor_ArePreserved()
    {
        var leftMonitor = new ScreenWorkArea(-1920, 0, 1920, 1040, 1.0);
        var saved = new WindowPlacement { X = -1600, Y = 120, Width = 1000, Height = 700, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [Primary1080, leftMonitor]);

        Assert.Equal(saved, clamped);
    }

    [Fact]
    public void Clamp_SpanningTwoMonitors_PicksScreenWithLargestIntersection()
    {
        var rightMonitor = new ScreenWorkArea(1920, 0, 1920, 1040, 1.0);
        // 200px wide on primary (1720..1920), 800px wide on right monitor (1920..2720).
        var saved = new WindowPlacement { X = 1720, Y = 100, Width = 1000, Height = 700, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [Primary1080, rightMonitor]);

        Assert.NotNull(clamped);
        Assert.Equal(1920, clamped.X);
        Assert.Equal(100, clamped.Y);
        Assert.Equal(1000, clamped.Width);
        Assert.Equal(700, clamped.Height);
    }

    [Fact]
    public void Clamp_UnpluggedSecondaryMonitor_PullsWindowOntoPrimaryWorkArea()
    {
        var saved = new WindowPlacement { X = -1500, Y = 150, Width = 1000, Height = 700, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [Primary1080]);

        Assert.NotNull(clamped);
        Assert.Equal(0, clamped.X);
        Assert.Equal(150, clamped.Y);
        Assert.Equal(1000, clamped.Width);
        Assert.Equal(700, clamped.Height);
    }

    [Fact]
    public void Clamp_DisconnectedAboveMultipleMonitors_PicksClosestScreenCenter()
    {
        var rightMonitor = new ScreenWorkArea(1920, 0, 1920, 1040, 1.0);
        // Far to the right of rightMonitor, no overlap with either screen.
        var saved = new WindowPlacement { X = 4200, Y = 120, Width = 1000, Height = 700, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [Primary1080, rightMonitor]);

        Assert.NotNull(clamped);
        Assert.Equal(1920 + 1920 - 1000, clamped.X);
        Assert.Equal(120, clamped.Y);
    }

    [Fact]
    public void Clamp_OffTopTitleBar_ClampsToWorkAreaTop()
    {
        var withTopBar = new ScreenWorkArea(0, 40, 1920, 1000, 1.0);
        var saved = new WindowPlacement { X = 200, Y = -60, Width = 1000, Height = 700, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [withTopBar]);

        Assert.NotNull(clamped);
        Assert.Equal(200, clamped.X);
        Assert.Equal(40, clamped.Y);
        Assert.Equal(1000, clamped.Width);
        Assert.Equal(700, clamped.Height);
    }

    [Fact]
    public void Clamp_OversizedWindow_ShrinksToWorkAreaDipsAndFitsOrigin()
    {
        var smallScreen = new ScreenWorkArea(0, 0, 1280, 720, 1.0);
        var saved = new WindowPlacement { X = 100, Y = 80, Width = 1600, Height = 1000, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [smallScreen]);

        Assert.NotNull(clamped);
        Assert.Equal(0, clamped.X);
        Assert.Equal(0, clamped.Y);
        Assert.Equal(1280, clamped.Width);
        Assert.Equal(720, clamped.Height);
    }

    [Fact]
    public void Clamp_UndersizedWindow_RaisesToMinSizeBoundedByWorkArea()
    {
        var saved = new WindowPlacement { X = 100, Y = 100, Width = 200, Height = 300, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [Primary1080], minWidth: 420, minHeight: 520);

        Assert.NotNull(clamped);
        Assert.Equal(420, clamped.Width);
        Assert.Equal(520, clamped.Height);

        // When the work area itself is smaller than minWidth/minHeight, clamp to the work area cleanly.
        var tinyScreen = new ScreenWorkArea(0, 0, 360, 480, 1.0);
        WindowPlacement? tinyClamped = WindowPlacementRules.Clamp(saved, [tinyScreen], minWidth: 420, minHeight: 520);

        Assert.NotNull(tinyClamped);
        Assert.Equal(0, tinyClamped.X);
        Assert.Equal(0, tinyClamped.Y);
        Assert.Equal(360, tinyClamped.Width);
        Assert.Equal(480, tinyClamped.Height);
    }

    [Fact]
    public void Clamp_HiDpi150Percent_ConvertsWorkAreaToDipsAndClampsPixels()
    {
        // 2880x1620 physical pixels at 150% scaling = 1920x1080 DIPs.
        var hiDpi150 = new ScreenWorkArea(0, 0, 2880, 1620, 1.5);
        var saved = new WindowPlacement { X = 1500, Y = 1000, Width = 1200, Height = 800, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [hiDpi150]);

        Assert.NotNull(clamped);
        // 1200 * 1.5 = 1800 px -> maxX = 2880 - 1800 = 1080.
        // 800 * 1.5 = 1200 px -> maxY = 1620 - 1200 = 420.
        Assert.Equal(1080, clamped.X);
        Assert.Equal(420, clamped.Y);
        Assert.Equal(1200, clamped.Width);
        Assert.Equal(800, clamped.Height);
    }

    [Fact]
    public void Clamp_HiDpi200Percent_ShrinksOversizedDipsAndClampsPosition()
    {
        // 2560x1600 physical pixels at 200% scaling = 1280x800 DIPs.
        var hiDpi200 = new ScreenWorkArea(0, 48, 2560, 1552, 2.0);
        var saved = new WindowPlacement { X = 500, Y = 100, Width = 1500, Height = 900, Maximized = false };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [hiDpi200]);

        Assert.NotNull(clamped);
        Assert.Equal(1280, clamped.Width);
        Assert.Equal(776, clamped.Height);
        Assert.Equal(0, clamped.X);
        Assert.Equal(48, clamped.Y);
    }

    [Fact]
    public void Clamp_MaximizedFlag_IsPreserved()
    {
        var saved = new WindowPlacement { X = 120, Y = 90, Width = 1180, Height = 760, Maximized = true };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [Primary1080]);

        Assert.NotNull(clamped);
        Assert.True(clamped.Maximized);
        Assert.Equal(saved, clamped);
    }

    [Theory]
    [InlineData(0, 760)]
    [InlineData(-100, 760)]
    [InlineData(double.NaN, 760)]
    [InlineData(double.PositiveInfinity, 760)]
    [InlineData(1180, 0)]
    [InlineData(1180, -20)]
    [InlineData(1180, double.NaN)]
    [InlineData(1180, double.NegativeInfinity)]
    public void Clamp_InvalidSavedSize_ReturnsNull(double width, double height)
    {
        var saved = new WindowPlacement { X = 100, Y = 100, Width = width, Height = height };

        Assert.Null(WindowPlacementRules.Clamp(saved, [Primary1080]));
    }

    [Fact]
    public void Clamp_NullSavedOrNoUsableScreens_ReturnsNull()
    {
        var valid = new WindowPlacement { X = 100, Y = 100, Width = 1000, Height = 700 };

        Assert.Null(WindowPlacementRules.Clamp(null, [Primary1080]));
        Assert.Null(WindowPlacementRules.Clamp(valid, []));
        Assert.Null(WindowPlacementRules.Clamp(valid, [new ScreenWorkArea(0, 0, 0, 1080), new ScreenWorkArea(0, 0, 1920, -10)]));
    }

    [Fact]
    public void Clamp_NonPositiveOrNonFiniteScaling_FallsBackToOne()
    {
        var badScaleScreen = new ScreenWorkArea(0, 0, 1920, 1040, 0.0);
        var saved = new WindowPlacement { X = 100, Y = 120, Width = 1000, Height = 700 };

        WindowPlacement? clamped = WindowPlacementRules.Clamp(saved, [badScaleScreen]);

        Assert.Equal(saved, clamped);
    }
}
