// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.ViewModels;

namespace Ais2Api.Client.UI.Services;

/// <summary>The client's preferences while it runs; changes are saved shortly after they happen.</summary>
public interface IClientSettingsService
{
    ClientSettings Current { get; }

    /// <summary>Raised after <see cref="Current"/> changed, on the thread that changed it.</summary>
    event Action? Changed;

    /// <summary>Applies <paramref name="change"/> now and saves after a short pause, so a burst of changes writes once.</summary>
    void Update(Func<ClientSettings, ClientSettings> change);

    /// <summary>Saves a pending change now, for example before the app exits.</summary>
    void Flush();
}

/// <summary>
/// Keeps <see cref="ClientSettings"/> in memory and hands changes to a save action
/// <see cref="SaveDelay"/> after the last one, on the <see cref="TimeProvider"/>'s timer. Without a save
/// action (<see cref="InMemory"/>) changes only live until the app exits, for tests and headless runs.
/// </summary>
public sealed class ClientSettingsService : IClientSettingsService, IDisposable
{
    public static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);

    private readonly Lock _gate = new();
    private readonly Lock _saveGate = new();
    private readonly Action<ClientSettings>? _save;
    private readonly ITimer? _timer;
    private ClientSettings _current;
    private bool _dirty;

    public ClientSettingsService(ClientSettings initial, Action<ClientSettings>? save, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(initial);
        _current = initial;
        _save = save;
        if (save is not null)
        {
            _timer = (time ?? TimeProvider.System).CreateTimer(
                static state => ((ClientSettingsService)state!).Flush(),
                this,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
        }
    }

    public event Action? Changed;

    public ClientSettings Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Why the last save failed; <c>null</c> once a save succeeds. A failed change is tried again with the next one.</summary>
    public Exception? LastSaveError { get; private set; }

    /// <summary>Reads the settings file now and saves changes back to it.</summary>
    public static ClientSettingsService ForStore(ClientSettingsStore store, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        return new ClientSettingsService(store.Load(), store.Save, time);
    }

    public static ClientSettingsService InMemory(ClientSettings? initial = null) =>
        new(initial ?? new ClientSettings(), save: null);

    public void Update(Func<ClientSettings, ClientSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            ClientSettings next = change(_current) ?? throw new InvalidOperationException("A settings change returned null.");
            if (next == _current)
            {
                return;
            }

            // Keep legacy AutoStartLocalGateway and three-state LocalGatewayStartupMode synchronized
            // regardless of which field a caller updated.
            bool modeChanged = !string.Equals(next.LocalGatewayStartupMode, _current.LocalGatewayStartupMode, StringComparison.Ordinal);
            bool boolChanged = next.AutoStartLocalGateway != _current.AutoStartLocalGateway;
            if (boolChanged && !modeChanged)
            {
                next = next.WithLocalGatewayStartupMode(next.AutoStartLocalGateway
                    ? ClientSettingValues.StartupStartOrAttach
                    : ClientSettingValues.StartupManual);
            }
            else if (modeChanged && !boolChanged)
            {
                next = next.WithLocalGatewayStartupMode(next.LocalGatewayStartupMode);
            }

            if (next == _current)
            {
                return;
            }

            _current = next;
            _dirty = true;
            _timer?.Change(SaveDelay, Timeout.InfiniteTimeSpan);
        }

        Changed?.Invoke();
    }

    public void Flush()
    {
        if (_save is null)
        {
            return;
        }

        lock (_saveGate)
        {
            ClientSettings snapshot;
            lock (_gate)
            {
                if (!_dirty)
                {
                    return;
                }

                _dirty = false;
                snapshot = _current;
            }

            try
            {
                _save(snapshot);
                LastSaveError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastSaveError = ex;
                lock (_gate)
                {
                    _dirty = true;
                }
            }
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        Flush();
    }
}

/// <summary>Turns the strings of <see cref="ClientSettings"/> into the UI's choices and back.</summary>
public static class ClientSettingsMapping
{
    public const string MicaBackdrop = "mica";
    public const string SolidBackdrop = "solid";

    public static ClientThemeMode ParseTheme(string? value) =>
        Enum.TryParse(value, ignoreCase: true, out ClientThemeMode mode) && Enum.IsDefined(mode) && !IsNumber(value)
            ? mode
            : ClientThemeMode.System;

    public static string FormatTheme(ClientThemeMode mode) => mode.ToString().ToLowerInvariant();

    public static ClientAccent ParseAccent(string? value) =>
        Enum.TryParse(value, ignoreCase: true, out ClientAccent accent) && Enum.IsDefined(accent) && !IsNumber(value)
            ? accent
            : ClientAccent.Blue;

    public static string FormatAccent(ClientAccent accent) => accent.ToString().ToLowerInvariant();

    /// <summary>Whether the window may use Mica; only <c>solid</c> turns it off.</summary>
    public static bool ParseBackdrop(string? value) =>
        !string.Equals(value?.Trim(), SolidBackdrop, StringComparison.OrdinalIgnoreCase);

    public static string FormatBackdrop(bool enabled) => enabled ? MicaBackdrop : SolidBackdrop;

    private static bool IsNumber(string? value) => value?.Trim() is { Length: > 0 } text && (char.IsDigit(text[0]) || text[0] is '-' or '+');
}

/// <summary>Startup steps the desktop and Android hosts share.</summary>
public static class ClientBootstrap
{
    /// <summary>
    /// Applies the saved language, theme, accent and backdrop. Call it on the UI thread before the shell
    /// view model exists, so the shell starts out in the saved language.
    /// </summary>
    public static void Apply(UiAppContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ClientSettings settings = context.Settings.Current;
        Locale.Set(ClientSettingValues.ParseLanguage(settings.Language));
        context.Theme.ApplyTheme(ClientSettingsMapping.ParseTheme(settings.Theme));
        context.Theme.ApplyAccent(ClientSettingsMapping.ParseAccent(settings.Accent));
        context.Theme.ApplyBackdrop(ClientSettingsMapping.ParseBackdrop(settings.Backdrop));
        MotionPreferences.Apply(settings);
    }
}
