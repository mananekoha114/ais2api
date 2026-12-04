// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Windows.Input;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Input;

namespace Ais2Api.Client.UI.Views;

/// <summary>
/// Builds and attaches cross-platform shell keyboard shortcuts driven by
/// <see cref="Avalonia.Input.Platform.PlatformHotkeyConfiguration.CommandModifiers"/>
/// (<c>Ctrl</c> on Windows/Linux, <c>Cmd</c>/<see cref="KeyModifiers.Meta"/> on macOS).
/// Routes dynamically to the live <see cref="MainShellView"/> so language switches that rebuild
/// <see cref="ShellHostView.Shell"/> never leave stale view references.
/// </summary>
public static class ShellHotkeys
{
    public static KeyModifiers ResolveCommandModifiers(KeyModifiers? overrideModifiers = null) =>
        overrideModifiers
        ?? Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers
        ?? (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    public static string FormatCommandShortcut(KeyModifiers commandModifiers, string keyLabel) =>
        CommandPaletteViewModel.FormatCommandShortcut(commandModifiers, keyLabel);

    public static IReadOnlyList<KeyBinding> CreateBindings(
        Func<MainShellViewModel?> shellProvider,
        Func<MainShellView?> viewProvider,
        KeyModifiers? commandModifiersOverride = null)
    {
        ArgumentNullException.ThrowIfNull(shellProvider);
        ArgumentNullException.ThrowIfNull(viewProvider);

        KeyModifiers cmd = ResolveCommandModifiers(commandModifiersOverride);
        var bindings = new List<KeyBinding>(16)
        {
            // Cmd/Ctrl+K: toggle command palette
            new()
            {
                Gesture = new KeyGesture(Key.K, cmd),
                Command = new DelegateCommand(
                    () => shellProvider()?.ToggleCommandPalette(),
                    () => shellProvider() is { } s && (s.IsCommandPaletteOpen || (!s.IsModalOpen && !s.IsPasswordChangeLocked))),
            },
        };

        // Cmd/Ctrl+1..9: jump to the first 9 navigation modules
        for (int index = 1; index <= 9; index++)
        {
            int capturedIndex = index;
            Key digitKey = (Key)((int)Key.D1 + (index - 1));
            bindings.Add(new KeyBinding
            {
                Gesture = new KeyGesture(digitKey, cmd),
                Command = new DelegateCommand(
                    () => _ = shellProvider()?.NavigateByShortcutIndexAsync(capturedIndex),
                    () => shellProvider() is { IsModalOpen: false, IsPasswordChangeLocked: false }),
            });
        }

        // Cmd/Ctrl+,: jump to settings
        bindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.OemComma, cmd),
            Command = new DelegateCommand(
                () => _ = shellProvider()?.NavigateToSettingsByShortcutAsync(),
                () => shellProvider() is { IsModalOpen: false, IsPasswordChangeLocked: false }),
        });

        // F5 and Cmd/Ctrl+R: refresh current page
        var refreshCommand = new DelegateCommand(
            () => _ = shellProvider()?.RefreshCurrentPageAsync(),
            () => shellProvider() is { CanRefreshCurrentPage: true });
        bindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.F5, KeyModifiers.None),
            Command = refreshCommand,
        });
        bindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.R, cmd),
            Command = refreshCommand,
        });

        // Cmd/Ctrl+F: focus search box in palette or current page
        bindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.F, cmd),
            Command = new DelegateCommand(
                () => viewProvider()?.TryFocusPageSearch(),
                () => shellProvider() is { IsModalOpen: false }),
        });

        // Escape: close top-most overlay or go back
        bindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.Escape, KeyModifiers.None),
            Command = new DelegateCommand(
                () =>
                {
                    if (viewProvider() is { } view)
                    {
                        view.TryHandleEscape();
                    }
                    else
                    {
                        shellProvider()?.HandleEscape();
                    }
                },
                () => viewProvider() is { } view
                    ? view.CanHandleEscape()
                    : shellProvider() is { } s && (s.IsCommandPaletteOpen || s.IsModalOpen || s.IsPaneOverlayOpen || s.CanGoBack)),
        });

        // Alt+Left: go back when no overlay is open
        bindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.Left, KeyModifiers.Alt),
            Command = new DelegateCommand(
                () =>
                {
                    if (viewProvider() is { } view)
                    {
                        view.TryGoBackWithoutOverlays();
                    }
                    else if (shellProvider() is { IsCommandPaletteOpen: false, IsModalOpen: false, IsPaneOverlayOpen: false } s)
                    {
                        s.TryGoBack();
                    }
                },
                () => viewProvider() is { } view
                    ? view.CanGoBackWithoutOverlays()
                    : shellProvider() is { IsCommandPaletteOpen: false, IsModalOpen: false, IsPaneOverlayOpen: false, CanGoBack: true }),
        });

        return bindings;
    }

    public static KeyModifiers Attach(
        InputElement target,
        Func<MainShellViewModel?> shellProvider,
        Func<MainShellView?> viewProvider,
        KeyModifiers? commandModifiersOverride = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        KeyModifiers modifiers = ResolveCommandModifiers(commandModifiersOverride);
        foreach (KeyBinding binding in CreateBindings(shellProvider, viewProvider, modifiers))
        {
            target.KeyBindings.Add(binding);
        }

        shellProvider()?.SetCommandModifiers(modifiers);
        return modifiers;
    }

    private sealed class DelegateCommand(Action execute, Func<bool>? canExecute = null) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

        public void Execute(object? parameter) => execute();
    }
}
