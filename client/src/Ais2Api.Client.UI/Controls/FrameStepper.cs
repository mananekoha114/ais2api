// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Turns the timestamps of <c>TopLevel.RequestAnimationFrame</c> callbacks, which arrive once per
/// display refresh, into animation time steps. A step is at most <see cref="MaxStep"/>: after the UI
/// thread stalls (a page laid out for the first time, a large list rebuilt), an animation continues
/// from where it was instead of jumping to its end.
/// </summary>
internal struct FrameStepper
{
    /// <summary>The longest step one frame may advance an animation: two frames at 60 Hz.</summary>
    public static readonly TimeSpan MaxStep = TimeSpan.FromMilliseconds(33);

    private TimeSpan? _last;

    /// <summary>Whether a frame has been seen since the last <see cref="Reset"/>.</summary>
    public readonly bool IsRunning => _last is not null;

    /// <summary>The step since the previous frame; <paramref name="firstStep"/> for the first frame after <see cref="Reset"/>.</summary>
    public TimeSpan Step(TimeSpan timestamp, TimeSpan firstStep)
    {
        if (_last is not { } last)
        {
            _last = timestamp;
            return firstStep;
        }

        _last = timestamp;
        TimeSpan step = timestamp - last;
        return step <= TimeSpan.Zero ? TimeSpan.Zero : step > MaxStep ? MaxStep : step;
    }

    public void Reset() => _last = null;
}
