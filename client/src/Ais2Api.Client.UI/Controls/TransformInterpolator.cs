// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Animation;
using Avalonia.Media;
using Avalonia.Media.Transformation;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Keyframe animator for <see cref="ITransform"/> properties such as <c>RenderTransform</c>. Avalonia
/// 12 registers no animator for them, so a keyframe like <c>translateY(16px)</c> throws "No animator
/// registered for the property RenderTransform"; this one interpolates <see cref="TransformOperations"/>
/// the way <see cref="TransformOperationsTransition"/> does.
/// </summary>
public sealed class TransformInterpolator : InterpolatingAnimator<ITransform>
{
    private static int s_registered;

    /// <summary>Registers the animator once per process; call before any styles with transform keyframes apply.</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref s_registered, 1) == 0)
        {
            Animation.RegisterCustomAnimator<ITransform, TransformInterpolator>();
        }
    }

    /// <summary>Values other than <see cref="TransformOperations"/> count as the identity, as in Avalonia's own transition.</summary>
    public override ITransform Interpolate(double progress, ITransform oldValue, ITransform newValue) =>
        TransformOperations.Interpolate(AsOperations(oldValue), AsOperations(newValue), progress);

    private static TransformOperations AsOperations(ITransform? value) =>
        value as TransformOperations ?? TransformOperations.Identity;
}
