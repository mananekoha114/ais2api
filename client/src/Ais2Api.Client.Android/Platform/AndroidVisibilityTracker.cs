// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Services;

namespace Ais2Api.Client.Android.Platform;

/// <summary>
/// Tracks whether <see cref="MainActivity"/> is currently started in the foreground
/// (<c>OnStart</c>.. <c>OnStop</c>) so <see cref="ClientNotificationCenter"/> routes
/// foreground alerts to the in-app InfoBar and background alerts to Android notifications.
/// </summary>
public sealed class AndroidVisibilityTracker : IClientVisibilitySource
{
    private int _startedActivities;

    public static AndroidVisibilityTracker Shared { get; } = new();

    public bool IsVisibleInForeground => Volatile.Read(ref _startedActivities) > 0;

    public void OnActivityStarted()
    {
        Interlocked.Increment(ref _startedActivities);
    }

    public void OnActivityStopped()
    {
        while (true)
        {
            int current = Volatile.Read(ref _startedActivities);
            if (current <= 0)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _startedActivities, current - 1, current) == current)
            {
                return;
            }
        }
    }
}
