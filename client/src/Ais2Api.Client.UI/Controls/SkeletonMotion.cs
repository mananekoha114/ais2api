// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Attached motion guard for skeleton loading placeholders (<c>Border.skeleton</c>). Applies the
/// <see cref="PulsingClass"/> style class only while the control is attached to a visual tree,
/// effectively visible, hosted in a non-minimized window (when desktop-hosted), and allowed by
/// <see cref="MotionPreferences.ReducedMotion"/>.
/// </summary>
public static class SkeletonMotion
{
    public const string PulsingClass = "pulsing";

    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Enabled", typeof(SkeletonMotion));

    private static readonly AttachedProperty<Watcher?> WatcherProperty =
        AvaloniaProperty.RegisterAttached<Control, Watcher?>("Watcher", typeof(SkeletonMotion));

    static SkeletonMotion()
    {
        EnabledProperty.Changed.AddClassHandler<Control>(OnEnabledChanged);
    }

    public static bool GetEnabled(Control control) => control.GetValue(EnabledProperty);

    public static void SetEnabled(Control control, bool value) => control.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.GetNewValue<bool>())
        {
            if (control.GetValue(WatcherProperty) is null)
            {
                var watcher = new Watcher(control);
                control.SetValue(WatcherProperty, watcher);
                watcher.Start();
            }
        }
        else
        {
            Watcher? existing = control.GetValue(WatcherProperty);
            if (existing is not null)
            {
                control.ClearValue(WatcherProperty);
                existing.Dispose();
            }
            else
            {
                control.Classes.Set(PulsingClass, false);
            }
        }
    }

    private sealed class Watcher(Control control) : IDisposable
    {
        private readonly List<Visual> _watchedAncestors = [];
        private Window? _hostWindow;
        private bool _isAttached;
        private bool _subscribedReducedMotion;
        private bool _disposed;

        public void Start()
        {
            control.AttachedToVisualTree += OnAttachedToVisualTree;
            control.DetachedFromVisualTree += OnDetachedFromVisualTree;
            control.PropertyChanged += OnControlPropertyChanged;

            if (control.IsAttachedToVisualTree())
            {
                _isAttached = true;
                SubscribeVisualTree();
            }

            Update();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isAttached = false;

            control.AttachedToVisualTree -= OnAttachedToVisualTree;
            control.DetachedFromVisualTree -= OnDetachedFromVisualTree;
            control.PropertyChanged -= OnControlPropertyChanged;

            UnsubscribeVisualTree();
            control.Classes.Set(PulsingClass, false);
        }

        private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
        {
            if (_disposed)
            {
                return;
            }

            _isAttached = true;
            SubscribeVisualTree();
            Update();
        }

        private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
        {
            _isAttached = false;
            UnsubscribeVisualTree();
            if (!_disposed)
            {
                control.Classes.Set(PulsingClass, false);
            }
        }

        private void OnControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty)
            {
                Update();
            }
        }

        private void OnAncestorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty)
            {
                Update();
            }
        }

        private void OnHostWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Window.WindowStateProperty)
            {
                Update();
            }
        }

        private void OnReducedMotionChanged()
        {
            if (_disposed)
            {
                return;
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                Update();
                return;
            }

            Dispatcher.UIThread.Post(Update);
        }

        private void SubscribeVisualTree()
        {
            UnsubscribeVisualTree();

            foreach (Visual ancestor in control.GetVisualAncestors())
            {
                ancestor.PropertyChanged += OnAncestorPropertyChanged;
                _watchedAncestors.Add(ancestor);
            }

            if (TopLevel.GetTopLevel(control) is Window hostWindow)
            {
                _hostWindow = hostWindow;
                _hostWindow.PropertyChanged += OnHostWindowPropertyChanged;
            }

            MotionPreferences.ReducedMotionChanged += OnReducedMotionChanged;
            _subscribedReducedMotion = true;
        }

        private void UnsubscribeVisualTree()
        {
            foreach (Visual ancestor in _watchedAncestors)
            {
                ancestor.PropertyChanged -= OnAncestorPropertyChanged;
            }

            _watchedAncestors.Clear();

            if (_hostWindow is not null)
            {
                _hostWindow.PropertyChanged -= OnHostWindowPropertyChanged;
                _hostWindow = null;
            }

            if (_subscribedReducedMotion)
            {
                MotionPreferences.ReducedMotionChanged -= OnReducedMotionChanged;
                _subscribedReducedMotion = false;
            }
        }

        private void Update()
        {
            if (_disposed)
            {
                return;
            }

            bool shouldPulse = _isAttached
                && control.IsEffectivelyVisible
                && (_hostWindow is null || _hostWindow.WindowState != WindowState.Minimized)
                && !MotionPreferences.ReducedMotion;
            control.Classes.Set(PulsingClass, shouldPulse);
        }
    }
}
