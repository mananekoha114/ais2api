// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.Core.Settings;

/// <summary>
/// Exponential reconnect backoff policy for the Android foreground service's local ACP watcher loop.
/// Prevents tight spin loops when the local gateway drops connections shortly after accepting them.
/// </summary>
public struct WatcherReconnectBackoff
{
    /// <summary>Minimum connected duration required to treat a session as stable and reset backoff.</summary>
    public static readonly TimeSpan StableSessionThreshold = TimeSpan.FromSeconds(10);

    /// <summary>Minimum reconnect delay applied even after a stable session disconnects cleanly.</summary>
    public static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>Upper bound for reconnect backoff after repeated fast disconnects or failures.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(5);

    private int _consecutiveFastDisconnects;

    public readonly int ConsecutiveFastDisconnects => _consecutiveFastDisconnects;

    /// <summary>
    /// Computes the reconnect delay for a given consecutive fast-disconnect count:
    /// 0 or 1 -&gt; 500ms, 2 -&gt; 1s, 3 -&gt; 2s, 4+ -&gt; 5s.
    /// </summary>
    public static TimeSpan ComputeDelay(int consecutiveFastDisconnects) => consecutiveFastDisconnects switch
    {
        <= 1 => BaseDelay,
        2 => TimeSpan.FromSeconds(1),
        3 => TimeSpan.FromSeconds(2),
        _ => MaxDelay,
    };

    /// <summary>
    /// Records a disconnect after a session that stayed connected for <paramref name="sessionDuration"/>
    /// and returns the delay to wait before reconnecting.
    /// </summary>
    public TimeSpan NextDelayAfterDisconnect(TimeSpan sessionDuration)
    {
        if (sessionDuration >= StableSessionThreshold)
        {
            _consecutiveFastDisconnects = 0;
            return BaseDelay;
        }

        if (_consecutiveFastDisconnects < int.MaxValue)
        {
            _consecutiveFastDisconnects++;
        }

        return ComputeDelay(_consecutiveFastDisconnects);
    }

    /// <summary>
    /// Records a connection or watcher loop failure and returns the delay to wait before retrying.
    /// </summary>
    public TimeSpan NextDelayAfterFailure() => NextDelayAfterDisconnect(TimeSpan.Zero);

    public void Reset() => _consecutiveFastDisconnects = 0;
}
