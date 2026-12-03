// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Ais2Api.Client.UI;
using Ais2Api.Client.UI.Themes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Xunit;

namespace Ais2Api.Client.Desktop.Tests;

/// <summary>
/// Headless Avalonia host with Skia rendering enabled so <see cref="TrayIconBadgeRenderer"/>
/// produces real rasterized PNG bitmaps for pixel-level assertions.
/// </summary>
public static class SkiaBadgeTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ais2ApiApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
                ShouldRenderOnUIThread = true,
            });
}

public sealed class SkiaBadgeSessionFixture : IDisposable
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(SkiaBadgeTestApp));

    public void Dispose() => Session.Dispose();
}

/// <summary>
/// Isolated non-parallel collection so the Skia headless session never overlaps with
/// <see cref="TrayServiceTests"/> on Avalonia's process-wide application state.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SkiaBadgeCollection : ICollectionFixture<SkiaBadgeSessionFixture>
{
    public const string Name = "skia-badge-headless";
}

[Collection(SkiaBadgeCollection.Name)]
public sealed class TrayIconBadgeRendererSkiaTests(SkiaBadgeSessionFixture fixture)
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly TrayBadgeKind[] AllKinds =
    [
        TrayBadgeKind.Ready,
        TrayBadgeKind.Generating,
        TrayBadgeKind.NotReady,
        TrayBadgeKind.Stopped,
    ];

    private static readonly int[] TargetSizes = [16, 24, 32, 64];

    [Fact]
    public Task RendersValidPngAndWindowIconForAllFourStatesAndSizes() =>
        fixture.Session.Dispatch(() =>
        {
            foreach (int size in TargetSizes)
            {
                foreach (TrayBadgeKind kind in AllKinds)
                {
                    byte[]? png = TrayIconBadgeRenderer.TryRenderPng(kind, size);
                    Assert.NotNull(png);
                    Assert.True(png.Length > 32, $"{kind}@{size}: PNG unexpectedly small ({png.Length} bytes).");
                    Assert.Equal(PngSignature, png[..8]);

                    // PNG IHDR width and height live at byte offsets 16..20 and 20..24 (big-endian).
                    int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
                    int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
                    Assert.Equal(size, width);
                    Assert.Equal(size, height);

                    WindowIcon? windowIcon = TrayIconBadgeRenderer.TryCreateWindowIcon(kind, size);
                    Assert.NotNull(windowIcon);
                }
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task CachesRenderedPngBytesByStateAndPixelSize() =>
        fixture.Session.Dispatch(() =>
        {
            byte[]? firstReady64 = TrayIconBadgeRenderer.TryRenderPng(TrayBadgeKind.Ready, 64);
            byte[]? secondReady64 = TrayIconBadgeRenderer.TryRenderPng(TrayBadgeKind.Ready, 64);
            byte[]? ready32 = TrayIconBadgeRenderer.TryRenderPng(TrayBadgeKind.Ready, 32);
            byte[]? stopped64 = TrayIconBadgeRenderer.TryRenderPng(TrayBadgeKind.Stopped, 64);

            Assert.NotNull(firstReady64);
            Assert.Same(firstReady64, secondReady64);
            Assert.NotNull(ready32);
            Assert.NotSame(firstReady64, ready32);
            Assert.NotNull(stopped64);
            Assert.NotSame(firstReady64, stopped64);

            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    [InlineData(64)]
    public Task BottomRightBadgePixelsDifferAcrossAllFourStates(int size) =>
        fixture.Session.Dispatch(() =>
        {
            var badgeRegions = new Dictionary<TrayBadgeKind, byte[]>(AllKinds.Length);
            var topLeftRegions = new Dictionary<TrayBadgeKind, byte[]>(AllKinds.Length);

            foreach (TrayBadgeKind kind in AllKinds)
            {
                byte[]? png = TrayIconBadgeRenderer.TryRenderPng(kind, size);
                Assert.NotNull(png);

                DecodedImage decoded = DecodePng(png);
                Assert.Equal(size, decoded.Width);
                Assert.Equal(size, decoded.Height);

                badgeRegions[kind] = ExtractRegionRgba(decoded, size / 2, size / 2, size - (size / 2), size - (size / 2));
                topLeftRegions[kind] = ExtractRegionRgba(decoded, 0, 0, size / 2, size / 2);
            }

            // Every pair of states must produce distinct bottom-right badge pixels.
            for (int i = 0; i < AllKinds.Length; i++)
            {
                for (int j = i + 1; j < AllKinds.Length; j++)
                {
                    TrayBadgeKind a = AllKinds[i];
                    TrayBadgeKind b = AllKinds[j];
                    Assert.False(
                        badgeRegions[a].AsSpan().SequenceEqual(badgeRegions[b]),
                        $"Badge pixels for {a} and {b} at {size}px were unexpectedly identical.");
                }
            }

            // Top-left brand quadrant stays identical across all 4 states.
            byte[] referenceTopLeft = topLeftRegions[TrayBadgeKind.Ready];
            foreach (TrayBadgeKind kind in AllKinds)
            {
                Assert.True(
                    referenceTopLeft.AsSpan().SequenceEqual(topLeftRegions[kind]),
                    $"Top-left brand pixels differed for {kind} at {size}px.");
            }

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task BadgeCenterPixelsMatchExpectedHueAt64Px() =>
        fixture.Session.Dispatch(() =>
        {
            const int size = 64;
            int cx = (int)Math.Round(size - (size * 0.235) - Math.Max(0.5, size * 0.02));
            int cy = cx;

            (byte r, byte g, byte b, byte a) ready = SampleCenterPixel(TrayBadgeKind.Ready, size, cx, cy);
            Assert.True(ready.a > 240 && ready.g > ready.r + 60 && ready.g > ready.b + 40, $"Ready pixel unexpected: {ready}");

            (byte r, byte g, byte b, byte a) generating = SampleCenterPixel(TrayBadgeKind.Generating, size, cx, cy);
            Assert.True(generating.a > 240 && generating.b > generating.r + 80 && generating.g > generating.r + 60, $"Generating pixel unexpected: {generating}");

            (byte r, byte g, byte b, byte a) notReady = SampleCenterPixel(TrayBadgeKind.NotReady, size, cx, cy);
            Assert.True(notReady.a > 240 && notReady.r > notReady.g + 40 && notReady.g > notReady.b + 80, $"NotReady pixel unexpected: {notReady}");

            (byte r, byte g, byte b, byte a) stopped = SampleCenterPixel(TrayBadgeKind.Stopped, size, cx, cy);
            Assert.True(
                stopped.a > 240 && Math.Abs(stopped.r - stopped.g) < 25 && Math.Abs(stopped.g - stopped.b) < 25,
                $"Stopped pixel unexpected: {stopped}");

            return true;
        }, CancellationToken.None);

    [Fact]
    public Task InvalidArgumentsReturnNullUnderSkiaToo() =>
        fixture.Session.Dispatch(() =>
        {
            Assert.Null(TrayIconBadgeRenderer.TryRenderPng(TrayBadgeKind.Ready, 0));
            Assert.Null(TrayIconBadgeRenderer.TryRenderPng(TrayBadgeKind.Ready, -8));
            Assert.Null(TrayIconBadgeRenderer.TryRenderPng(TrayBadgeKind.Ready, 1024));
            Assert.Null(TrayIconBadgeRenderer.TryRenderPng((TrayBadgeKind)42, 64));
            Assert.Null(TrayIconBadgeRenderer.TryCreateWindowIcon((TrayBadgeKind)42, 64));
            return true;
        }, CancellationToken.None);

    private static (byte R, byte G, byte B, byte A) SampleCenterPixel(TrayBadgeKind kind, int size, int x, int y)
    {
        byte[]? png = TrayIconBadgeRenderer.TryRenderPng(kind, size);
        Assert.NotNull(png);
        DecodedImage decoded = DecodePng(png);
        return decoded.GetRgba(x, y);
    }

    private static DecodedImage DecodePng(byte[] pngBytes)
    {
        using var stream = new MemoryStream(pngBytes, writable: false);
        using WriteableBitmap bitmap = WriteableBitmap.Decode(stream);
        using ILockedFramebuffer fb = bitmap.Lock();
        byte[] raw = new byte[fb.RowBytes * fb.Size.Height];
        Marshal.Copy(fb.Address, raw, 0, raw.Length);
        return new DecodedImage(fb.Size.Width, fb.Size.Height, fb.RowBytes, fb.Format, raw);
    }

    private static byte[] ExtractRegionRgba(DecodedImage image, int startX, int startY, int width, int height)
    {
        byte[] result = new byte[width * height * 4];
        int offset = 0;
        for (int y = startY; y < startY + height; y++)
        {
            for (int x = startX; x < startX + width; x++)
            {
                (byte r, byte g, byte b, byte a) = image.GetRgba(x, y);
                result[offset++] = r;
                result[offset++] = g;
                result[offset++] = b;
                result[offset++] = a;
            }
        }

        return result;
    }

    private sealed record DecodedImage(int Width, int Height, int RowBytes, PixelFormat Format, byte[] Buffer)
    {
        public (byte R, byte G, byte B, byte A) GetRgba(int x, int y)
        {
            int idx = (y * RowBytes) + (x * 4);
            if (Format == PixelFormats.Bgra8888)
            {
                return (Buffer[idx + 2], Buffer[idx + 1], Buffer[idx], Buffer[idx + 3]);
            }

            if (Format == PixelFormats.Rgba8888)
            {
                return (Buffer[idx], Buffer[idx + 1], Buffer[idx + 2], Buffer[idx + 3]);
            }

            throw new NotSupportedException($"Unexpected decoded pixel format: {Format}.");
        }
    }
}
