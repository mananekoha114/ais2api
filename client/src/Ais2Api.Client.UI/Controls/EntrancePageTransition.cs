// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Styling;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// WinUI page entrance (WebUI <c>.page-enter</c>): the old page leaves at once, the new one fades in
/// while rising <see cref="Offset"/> pixels with the decelerate curve.
/// </summary>
public sealed class EntrancePageTransition : IPageTransition
{
    public const double Offset = 24;

    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(250);

    private static readonly ITransform Lowered = TransformOperations.Parse(FormattableString.Invariant($"translateY({Offset}px)"));
    private static readonly ITransform Settled = TransformOperations.Parse("translateY(0px)");

    private readonly Animation _enter = new()
    {
        Duration = Duration,
        Easing = new SplineEasing { X1 = 0, Y1 = 0, X2 = 0, Y2 = 1 },
        Children =
        {
            new KeyFrame
            {
                Cue = new Cue(0),
                Setters =
                {
                    new Setter(Visual.OpacityProperty, 0d),
                    new Setter(Visual.RenderTransformProperty, Lowered),
                },
            },
            new KeyFrame
            {
                Cue = new Cue(1),
                Setters =
                {
                    new Setter(Visual.OpacityProperty, 1d),
                    new Setter(Visual.RenderTransformProperty, Settled),
                },
            },
        },
    };

    public async Task Start(Visual? from, Visual? to, bool forward, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (from is not null)
        {
            from.IsVisible = false;
        }

        if (to is not null)
        {
            // Hold the first keyframe until the animation ticks, so the page never flashes at rest.
            using IDisposable? hold = to.SetValue(Visual.OpacityProperty, 0d, BindingPriority.Animation);
            to.IsVisible = true;
            await _enter.RunAsync(to, cancellationToken).ConfigureAwait(true);
        }
    }
}
