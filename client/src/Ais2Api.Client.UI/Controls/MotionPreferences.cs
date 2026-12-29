// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Settings;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Lightweight lock-free motion and smooth-scroll preferences read directly by <see cref="PageHost"/>
/// and <see cref="SmoothScrollContentPresenter"/>, with a low-frequency <see cref="ReducedMotionChanged"/>
/// notification for live animation controls such as <see cref="ProgressRing"/> and <see cref="SkeletonMotion"/>.
/// </summary>
public static class MotionPreferences
{
    private static int _reducedMotion;
    private static int _pageTransitionsEnabled = 1;
    private static int _smoothScrollEnabled = 1;
    private static double _smoothScrollSpeed = 1.0;

    /// <summary>Raised whenever <see cref="ReducedMotion"/> transitions to a different value.</summary>
    public static event Action? ReducedMotionChanged;

    public static bool ReducedMotion
    {
        get => Volatile.Read(ref _reducedMotion) != 0;
        set
        {
            int next = value ? 1 : 0;
            if (Interlocked.Exchange(ref _reducedMotion, next) != next)
            {
                ReducedMotionChanged?.Invoke();
            }
        }
    }

    public static bool PageTransitionsEnabled
    {
        get => Volatile.Read(ref _pageTransitionsEnabled) != 0;
        set => Volatile.Write(ref _pageTransitionsEnabled, value ? 1 : 0);
    }

    public static bool SmoothScrollEnabled
    {
        get => Volatile.Read(ref _smoothScrollEnabled) != 0;
        set => Volatile.Write(ref _smoothScrollEnabled, value ? 1 : 0);
    }

    public static double SmoothScrollSpeed
    {
        get => Volatile.Read(ref _smoothScrollSpeed);
        set
        {
            double clamped = double.IsFinite(value)
                ? Math.Clamp(value, ClientSettingValues.MinSmoothScrollSpeed, ClientSettingValues.MaxSmoothScrollSpeed)
                : 1.0;
            Volatile.Write(ref _smoothScrollSpeed, clamped);
        }
    }

    public static bool EffectivePageTransitionsEnabled => !ReducedMotion && PageTransitionsEnabled;

    public static bool EffectiveSmoothScrollEnabled => !ReducedMotion && SmoothScrollEnabled;

    public static void Apply(ClientSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ReducedMotion = settings.ReducedMotion;
        PageTransitionsEnabled = settings.PageTransitionsEnabled;
        SmoothScrollEnabled = settings.SmoothScrollEnabled;
        SmoothScrollSpeed = settings.SmoothScrollSpeed;
    }

    public static void ResetToDefaults()
    {
        ReducedMotion = false;
        PageTransitionsEnabled = true;
        SmoothScrollEnabled = true;
        SmoothScrollSpeed = 1.0;
    }
}
