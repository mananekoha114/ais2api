// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Ais2Api.Client.Core.Formatting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;

namespace Ais2Api.Client.UI.Themes;

/// <summary>Visual status badge overlaid onto the tray brand icon.</summary>
public enum TrayBadgeKind
{
    Ready,
    Generating,
    NotReady,
    Stopped,
}

/// <summary>
/// Renders four-state badged tray icons from the embedded brand PNG using Avalonia's
/// <see cref="RenderTargetBitmap"/>, encoding and caching PNG bytes by state and pixel size.
/// </summary>
public static class TrayIconBadgeRenderer
{
    public const int DefaultPixelSize = 64;

    private const int MinPixelSize = 1;
    private const int MaxPixelSize = 512;

    private static readonly Uri BrandPngUri = new("avares://Ais2Api.Client.UI/Assets/ais2api-64.png");
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly Color ReadyColor = Color.FromArgb(0xFF, 0x2C, 0xCB, 0x5A);
    private static readonly Color GeneratingColor = Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8);
    private static readonly Color NotReadyColor = Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B);
    private static readonly Color StoppedColor = Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF);
    private static readonly Color HaloColor = Color.FromArgb(0xE6, 0x14, 0x14, 0x14);
    private static readonly Color InnerStrokeColor = Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF);

    private static readonly IImmutableBrush ReadyBrush = new ImmutableSolidColorBrush(ReadyColor);
    private static readonly IImmutableBrush GeneratingBrush = new ImmutableSolidColorBrush(GeneratingColor);
    private static readonly IImmutableBrush NotReadyBrush = new ImmutableSolidColorBrush(NotReadyColor);
    private static readonly IImmutableBrush StoppedBrush = new ImmutableSolidColorBrush(StoppedColor);
    private static readonly IImmutableBrush HaloBrush = new ImmutableSolidColorBrush(HaloColor);
    private static readonly IImmutableBrush InnerStrokeBrush = new ImmutableSolidColorBrush(InnerStrokeColor);

    private static readonly ConcurrentDictionary<(TrayBadgeKind Kind, int PixelSize), byte[]> PngCache = new();

    /// <summary>Maps a formatted <see cref="TrayVisualState"/> to its badge visual kind.</summary>
    public static TrayBadgeKind ToBadgeKind(TrayVisualState state) => state switch
    {
        TrayVisualState.Ready => TrayBadgeKind.Ready,
        TrayVisualState.Generating => TrayBadgeKind.Generating,
        TrayVisualState.NotReady => TrayBadgeKind.NotReady,
        TrayVisualState.Stopped => TrayBadgeKind.Stopped,
        _ => TrayBadgeKind.Stopped,
    };

    /// <summary>Returns the high-contrast fill color for the given tray badge state.</summary>
    public static Color GetBadgeColor(TrayBadgeKind kind) => kind switch
    {
        TrayBadgeKind.Ready => ReadyColor,
        TrayBadgeKind.Generating => GeneratingColor,
        TrayBadgeKind.NotReady => NotReadyColor,
        TrayBadgeKind.Stopped => StoppedColor,
        _ => StoppedColor,
    };

    /// <summary>Returns the high-contrast fill color for the given tray visual state.</summary>
    public static Color GetBadgeColor(TrayVisualState state) => GetBadgeColor(ToBadgeKind(state));

    /// <summary>
    /// Renders (or retrieves from cache) a PNG byte array containing the brand icon with a
    /// bottom-right status badge dot for the specified <see cref="TrayVisualState"/>.
    /// </summary>
    public static byte[]? TryRenderPng(TrayVisualState state, int pixelSize = DefaultPixelSize) =>
        TryRenderPng(ToBadgeKind(state), pixelSize);

    /// <summary>
    /// Creates an Avalonia <see cref="WindowIcon"/> for the specified <see cref="TrayVisualState"/>.
    /// </summary>
    public static WindowIcon? TryCreateWindowIcon(TrayVisualState state, int pixelSize = DefaultPixelSize) =>
        TryCreateWindowIcon(ToBadgeKind(state), pixelSize);

    /// <summary>
    /// Renders (or retrieves from cache) a PNG byte array containing the brand icon with a
    /// bottom-right status badge dot at the requested square pixel size.
    /// Returns <see langword="null"/> when the current Avalonia platform lacks bitmap rendering
    /// (for example, bare headless tests with <c>UseHeadlessDrawing = true</c>).
    /// </summary>
    public static byte[]? TryRenderPng(TrayBadgeKind kind, int pixelSize = DefaultPixelSize)
    {
        if (!IsKnownKind(kind) || pixelSize is < MinPixelSize or > MaxPixelSize)
        {
            return null;
        }

        var key = (kind, pixelSize);
        if (PngCache.TryGetValue(key, out byte[]? cached))
        {
            return cached;
        }

        byte[]? rendered = RenderPngCore(kind, pixelSize);
        if (rendered is null)
        {
            return null;
        }

        return PngCache.GetOrAdd(key, rendered);
    }

    /// <summary>
    /// Creates an Avalonia <see cref="WindowIcon"/> from the cached badged tray PNG, or returns
    /// <see langword="null"/> when rendering or icon decoding is unsupported in the current environment.
    /// </summary>
    public static WindowIcon? TryCreateWindowIcon(TrayBadgeKind kind, int pixelSize = DefaultPixelSize)
    {
        byte[]? pngBytes = TryRenderPng(kind, pixelSize);
        if (pngBytes is null)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(pngBytes, writable: false);
            return new WindowIcon(stream);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    internal static void ClearCache() => PngCache.Clear();

    private static byte[]? RenderPngCore(TrayBadgeKind kind, int pixelSize)
    {
        try
        {
            using Stream assetStream = AssetLoader.Open(BrandPngUri);
            using var brandBitmap = new Bitmap(assetStream);
            using var target = new RenderTargetBitmap(new PixelSize(pixelSize, pixelSize), new Vector(96, 96));

            using (DrawingContext ctx = target.CreateDrawingContext())
            {
                using (ctx.PushRenderOptions(new RenderOptions
                {
                    BitmapInterpolationMode = BitmapInterpolationMode.HighQuality,
                    EdgeMode = EdgeMode.Antialias,
                }))
                {
                    var destRect = new Rect(0, 0, pixelSize, pixelSize);
                    ctx.DrawImage(brandBitmap, new Rect(brandBitmap.Size), destRect);
                    DrawStatusBadge(ctx, kind, pixelSize);
                }
            }

            using var output = new MemoryStream();
            target.Save(output, PngBitmapEncoderOptions.Default);
            byte[] bytes = output.ToArray();
            return HasPngSignature(bytes) ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static void DrawStatusBadge(DrawingContext ctx, TrayBadgeKind kind, int pixelSize)
    {
        double size = pixelSize;
        double margin = Math.Max(0.5, size * 0.02);
        double haloRadius = Math.Clamp(size * 0.235, 2.5, size * 0.45);
        double haloThickness = Math.Clamp(size * 0.0625, 1.0, haloRadius * 0.4);
        double dotRadius = Math.Max(1.0, haloRadius - haloThickness);
        var center = new Point(size - haloRadius - margin, size - haloRadius - margin);

        // Dark outer halo separates the dot from both the blue brand mark and light/dark taskbars.
        ctx.DrawEllipse(HaloBrush, null, center, haloRadius, haloRadius);

        // Saturated status dot core.
        ctx.DrawEllipse(GetBadgeBrush(kind), null, center, dotRadius, dotRadius);

        // Subtle inner rim sharpens the dot edge against the dark halo.
        double strokeThickness = Math.Max(0.5, size * 0.018);
        double strokeRadius = dotRadius - (strokeThickness * 0.5);
        if (strokeRadius > 0.5)
        {
            var innerPen = new ImmutablePen(InnerStrokeBrush, strokeThickness);
            ctx.DrawEllipse(null, innerPen, center, strokeRadius, strokeRadius);
        }
    }

    private static IBrush GetBadgeBrush(TrayBadgeKind kind) => kind switch
    {
        TrayBadgeKind.Ready => ReadyBrush,
        TrayBadgeKind.Generating => GeneratingBrush,
        TrayBadgeKind.NotReady => NotReadyBrush,
        TrayBadgeKind.Stopped => StoppedBrush,
        _ => StoppedBrush,
    };

    private static bool IsKnownKind(TrayBadgeKind kind) =>
        kind is TrayBadgeKind.Ready or TrayBadgeKind.Generating or TrayBadgeKind.NotReady or TrayBadgeKind.Stopped;

    private static bool HasPngSignature(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= PngSignature.Length && bytes[..PngSignature.Length].SequenceEqual(PngSignature);
}
