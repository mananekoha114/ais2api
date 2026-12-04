// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Moves a scroll offset toward a target with an exponential approach: each step covers the fraction
/// <c>1 − e^(−dt/τ)</c> of the remaining distance, so the motion starts fast, settles gently and ends
/// at the same place whatever the frame rate. A wheel notch during the glide moves the target on, and
/// the glide bends toward it without stopping.
/// </summary>
public sealed class SmoothScrollAnimator
{
    /// <summary>τ: about 95% of a step is covered after three of these.</summary>
    public static readonly TimeSpan TimeConstant = TimeSpan.FromMilliseconds(50);

    /// <summary>Closer than this on both axes, the offset lands on the target and the glide ends.</summary>
    public const double SnapDistance = 0.5;

    /// <summary>Whether a glide is under way.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Where the glide ends.</summary>
    public Vector Target { get; private set; }

    /// <summary>
    /// Moves the target by <paramref name="step"/>, from the current target during a glide and from
    /// <paramref name="offset"/> otherwise, kept within [0, <paramref name="maximum"/>].
    /// </summary>
    /// <returns>Whether the target moved; false at the edge the step points to.</returns>
    public bool AddStep(Vector offset, Vector step, Vector maximum)
    {
        Vector from = IsActive ? Target : offset;
        Vector target = Clamp(from + step, maximum);
        if (target == from)
        {
            return false;
        }

        Target = target;
        IsActive = target != offset;
        return true;
    }

    /// <summary>
    /// The offset one frame of <paramref name="elapsed"/> later. The target is first kept within
    /// [0, <paramref name="maximum"/>], so content that became shorter ends the glide at its new end.
    /// </summary>
    public Vector Advance(Vector offset, TimeSpan elapsed, Vector maximum)
    {
        if (!IsActive)
        {
            return offset;
        }

        Target = Clamp(Target, maximum);
        double fraction = elapsed <= TimeSpan.Zero ? 0 : 1 - Math.Exp(-elapsed / TimeConstant);
        Vector next = offset + ((Target - offset) * fraction);
        if (Math.Abs(Target.X - next.X) < SnapDistance && Math.Abs(Target.Y - next.Y) < SnapDistance)
        {
            IsActive = false;
            return Target;
        }

        return next;
    }

    /// <summary>Ends the glide where it is.</summary>
    public void Stop() => IsActive = false;

    private static Vector Clamp(Vector value, Vector maximum) => new(
        Math.Clamp(value.X, 0, Math.Max(0, maximum.X)),
        Math.Clamp(value.Y, 0, Math.Max(0, maximum.Y)));
}
