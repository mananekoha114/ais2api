// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.Core.Settings;

/// <summary>
/// Lease timings and normalization rules for the Android foreground service's partial WakeLock.
/// </summary>
public static class WakeLockLeasePolicy
{
    /// <summary>Bounded lease held per renewal tick in <c>auto_renew</c> mode (60 minutes).</summary>
    public static readonly TimeSpan AutoRenewLeaseDuration = TimeSpan.FromMinutes(60);

    /// <summary>Renewal cadence in <c>auto_renew</c> mode (45 minutes, leaving a 15-minute overlap margin).</summary>
    public static readonly TimeSpan AutoRenewInterval = TimeSpan.FromMinutes(45);

    /// <summary>Single bounded lease held in <c>timed_6h</c> mode (6 hours).</summary>
    public static readonly TimeSpan Timed6hLeaseDuration = TimeSpan.FromHours(6);

    public static string NormalizeMode(string? mode) => ClientSettingValues.NormalizeWakeLockMode(mode);

    /// <summary>Returns the initial/renewal lease duration for <paramref name="mode"/>, or <see langword="null"/> for <c>off</c>.</summary>
    public static TimeSpan? GetLeaseDuration(string? mode) => NormalizeMode(mode) switch
    {
        ClientSettingValues.WakeLockAutoRenew => AutoRenewLeaseDuration,
        ClientSettingValues.WakeLockTimed6h => Timed6hLeaseDuration,
        _ => null,
    };

    /// <summary>Returns the renewal timer period for <paramref name="mode"/>, or <see langword="null"/> when periodic renewal is disabled.</summary>
    public static TimeSpan? GetRenewalInterval(string? mode) => NormalizeMode(mode) switch
    {
        ClientSettingValues.WakeLockAutoRenew => AutoRenewInterval,
        _ => null,
    };
}

/// <summary>
/// Platform-independent state machine managing bounded WakeLock acquisition, periodic renewal
/// in <c>auto_renew</c> mode, live mode switching, and clean release on stop/disposal.
/// </summary>
public sealed class WakeLockLeaseController : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Action<TimeSpan> _acquireLease;
    private readonly Action _releaseLease;
    private readonly Action<Exception>? _onError;
    private readonly TimeProvider _time;

    private ITimer? _renewalTimer;
    private string _mode = ClientSettingValues.WakeLockAutoRenew;
    private bool _active;
    private bool _disposed;

    public WakeLockLeaseController(
        Action<TimeSpan> acquireLease,
        Action releaseLease,
        TimeProvider? timeProvider = null,
        Action<Exception>? onError = null)
    {
        _acquireLease = acquireLease ?? throw new ArgumentNullException(nameof(acquireLease));
        _releaseLease = releaseLease ?? throw new ArgumentNullException(nameof(releaseLease));
        _time = timeProvider ?? TimeProvider.System;
        _onError = onError;
    }

    public string CurrentMode
    {
        get
        {
            lock (_gate)
            {
                return _mode;
            }
        }
    }

    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _active;
            }
        }
    }

    /// <summary>Activates lease management using <paramref name="mode"/> (defaults to <c>auto_renew</c>).</summary>
    public void Start(string? mode)
    {
        string normalized = WakeLockLeasePolicy.NormalizeMode(mode);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _mode = normalized;
            _active = true;
            ApplyActiveModeLocked(normalized);
        }
    }

    /// <summary>
    /// Updates the configured mode. When the controller is active, immediately acquires, re-arms,
    /// or releases the WakeLock without restarting the hosted service.
    /// </summary>
    public void SetMode(string? mode)
    {
        string normalized = WakeLockLeasePolicy.NormalizeMode(mode);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _mode = normalized;
            if (_active)
            {
                ApplyActiveModeLocked(normalized);
            }
        }
    }

    /// <summary>Stops periodic renewal and releases any held WakeLock.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (!_active && _renewalTimer is null)
            {
                return;
            }

            _active = false;
            DisposeTimerLocked();
            InvokeReleaseSafe();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _active = false;
            DisposeTimerLocked();
            InvokeReleaseSafe();
        }
    }

    private void ApplyActiveModeLocked(string mode)
    {
        DisposeTimerLocked();

        TimeSpan? duration = WakeLockLeasePolicy.GetLeaseDuration(mode);
        if (duration is null)
        {
            InvokeReleaseSafe();
            return;
        }

        InvokeAcquireSafe(duration.Value);

        TimeSpan? interval = WakeLockLeasePolicy.GetRenewalInterval(mode);
        if (interval is { } period)
        {
            _renewalTimer = _time.CreateTimer(
                static state => ((WakeLockLeaseController)state!).OnRenewalTick(),
                this,
                period,
                period);
        }
    }

    private void OnRenewalTick()
    {
        lock (_gate)
        {
            if (_disposed || !_active)
            {
                return;
            }

            TimeSpan? duration = WakeLockLeasePolicy.GetLeaseDuration(_mode);
            if (duration is null || WakeLockLeasePolicy.GetRenewalInterval(_mode) is null)
            {
                return;
            }

            InvokeAcquireSafe(duration.Value);
        }
    }

    private void DisposeTimerLocked()
    {
        _renewalTimer?.Dispose();
        _renewalTimer = null;
    }

    private void InvokeAcquireSafe(TimeSpan duration)
    {
        try
        {
            _acquireLease(duration);
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
        }
    }

    private void InvokeReleaseSafe()
    {
        try
        {
            _releaseLease();
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
        }
    }
}
