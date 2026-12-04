// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Animation.Easings;

namespace Ais2Api.Client.UI.Controls;

/// <summary>One frame of a page switch: how the outgoing and incoming pages are drawn.</summary>
/// <param name="OutgoingOpacity">Opacity of the page being left.</param>
/// <param name="IncomingOpacity">Opacity of the page being opened.</param>
/// <param name="IncomingOffsetY">How far below its place the incoming page is drawn, in pixels.</param>
/// <param name="IsComplete">Whether the switch has ended: the incoming page is at rest.</param>
public readonly record struct PageTransitionFrame(
    double OutgoingOpacity,
    double IncomingOpacity,
    double IncomingOffsetY,
    bool IsComplete);

/// <summary>
/// The fade-through between two pages: the old page fades out quickly with the accelerate curve, the
/// new one rises <see cref="Offset"/> pixels and fades in with the decelerate curve (WebUI
/// <c>.page-enter</c>). The two overlap slightly, so every frame shows one page or a fade of both.
/// </summary>
public static class PageTransitionTimeline
{
    /// <summary>How far below its place the incoming page starts.</summary>
    public const double Offset = 24;

    public static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(90);

    public static readonly TimeSpan FadeInDelay = TimeSpan.FromMilliseconds(50);

    public static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(250);

    /// <summary>The whole switch, from the click to the new page at rest.</summary>
    public static TimeSpan Duration => FadeInDelay + FadeInDuration;

    private static readonly SplineEasing Accelerate = new() { X1 = 0.7, Y1 = 0, X2 = 1, Y2 = 0.5 };

    private static readonly SplineEasing Decelerate = new() { X1 = 0, Y1 = 0, X2 = 0, Y2 = 1 };

    public static PageTransitionFrame Evaluate(TimeSpan elapsed)
    {
        double outgoing = 1 - Accelerate.Ease(Progress(elapsed, TimeSpan.Zero, FadeOutDuration));
        double incoming = Decelerate.Ease(Progress(elapsed, FadeInDelay, FadeInDuration));
        bool complete = elapsed >= Duration;
        return complete
            ? new PageTransitionFrame(0, 1, 0, true)
            : new PageTransitionFrame(outgoing, incoming, Offset * (1 - incoming), false);
    }

    private static double Progress(TimeSpan elapsed, TimeSpan start, TimeSpan duration) =>
        Math.Clamp((elapsed - start).TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
}
