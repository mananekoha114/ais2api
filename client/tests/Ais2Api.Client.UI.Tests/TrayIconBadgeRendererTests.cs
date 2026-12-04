// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Themes;
using Avalonia.Controls;
using Avalonia.Media;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// Verifies badge palette definitions, argument validation, and graceful fallback when running
/// under Avalonia's bare headless drawing stub (<c>UseHeadlessDrawing = true</c>, no Skia backend).
/// Full Skia pixel-level assertions live in <c>Ais2Api.Client.Desktop.Tests</c>.
/// </summary>
[Collection(HeadlessCollection.Name)]
public sealed class TrayIconBadgeRendererTests(HeadlessSessionFixture fixture)
{
    private static readonly TrayBadgeKind[] AllKinds =
    [
        TrayBadgeKind.Ready,
        TrayBadgeKind.Generating,
        TrayBadgeKind.NotReady,
        TrayBadgeKind.Stopped,
    ];

    private static readonly int[] TargetSizes = [16, 24, 32, 64];

    [Fact]
    public void GetBadgeColor_ReturnsDistinctHighContrastColorsForAllFourStates()
    {
        Assert.Equal(Color.FromArgb(0xFF, 0x2C, 0xCB, 0x5A), TrayIconBadgeRenderer.GetBadgeColor(TrayBadgeKind.Ready));
        Assert.Equal(Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8), TrayIconBadgeRenderer.GetBadgeColor(TrayBadgeKind.Generating));
        Assert.Equal(Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B), TrayIconBadgeRenderer.GetBadgeColor(TrayBadgeKind.NotReady));
        Assert.Equal(Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF), TrayIconBadgeRenderer.GetBadgeColor(TrayBadgeKind.Stopped));

        Color[] colors = [.. AllKinds.Select(TrayIconBadgeRenderer.GetBadgeColor)];
        Assert.Equal(4, colors.Distinct().Count());
    }

    [Fact]
    public Task BareHeadlessDrawing_DoesNotThrowAndReturnsNullOrValidPng() =>
        fixture.Session.Dispatch(() =>
        {
            foreach (TrayBadgeKind kind in AllKinds)
            {
                foreach (int size in TargetSizes)
                {
                    byte[]? png = TrayIconBadgeRenderer.TryRenderPng(kind, size);
                    // Under UseHeadlessDrawing = true there is no Skia encoder, so TryRenderPng
                    // must fail gracefully with null instead of throwing or returning corrupt bytes.
                    Assert.Null(png);

                    WindowIcon? icon = TrayIconBadgeRenderer.TryCreateWindowIcon(kind, size);
                    Assert.Null(icon);
                }
            }

            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData(0)]
    [InlineData(-16)]
    [InlineData(1024)]
    public Task InvalidPixelSize_ReturnsNullSafely(int pixelSize) =>
        fixture.Session.Dispatch(() =>
        {
            Assert.Null(TrayIconBadgeRenderer.TryRenderPng(TrayBadgeKind.Ready, pixelSize));
            Assert.Null(TrayIconBadgeRenderer.TryCreateWindowIcon(TrayBadgeKind.Ready, pixelSize));
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task UnknownBadgeKind_ReturnsNullSafely() =>
        fixture.Session.Dispatch(() =>
        {
            var unknown = (TrayBadgeKind)999;
            Assert.Null(TrayIconBadgeRenderer.TryRenderPng(unknown, 64));
            Assert.Null(TrayIconBadgeRenderer.TryCreateWindowIcon(unknown, 64));
            return true;
        }, CancellationToken.None);
}
