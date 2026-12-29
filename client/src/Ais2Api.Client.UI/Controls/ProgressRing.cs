// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Indeterminate spinning arc (WebUI ProgressRing), 16px and accent colored by default. It draws
/// while <see cref="IsActive"/> is true and animates only while attached, effectively visible,
/// unminimized, and not suppressed by <see cref="MotionPreferences.ReducedMotion"/>.
/// </summary>
[PseudoClasses(ActivePseudoClass)]
public class ProgressRing : TemplatedControl
{
    private const string ActivePseudoClass = ":active";

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<ProgressRing, bool>(nameof(IsActive), true);

    public static readonly StyledProperty<double> RingThicknessProperty =
        AvaloniaProperty.Register<ProgressRing, double>(nameof(RingThickness), 1.5);

    private readonly List<Visual> _watchedAncestors = [];
    private Window? _hostWindow;
    private bool _isAttachedToVisualTree;
    private bool _subscribedReducedMotion;

    public ProgressRing() => UpdateActivePseudoClass();

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public double RingThickness
    {
        get => GetValue(RingThicknessProperty);
        set => SetValue(RingThicknessProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttachedToVisualTree = true;
        SubscribeVisualTree();
        UpdateActivePseudoClass();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttachedToVisualTree = false;
        UnsubscribeVisualTree();
        base.OnDetachedFromVisualTree(e);
        UpdateActivePseudoClass();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty || change.Property == IsVisibleProperty)
        {
            UpdateActivePseudoClass();
        }
    }

    private void SubscribeVisualTree()
    {
        UnsubscribeVisualTree();
        foreach (Visual ancestor in this.GetVisualAncestors())
        {
            ancestor.PropertyChanged += OnAncestorPropertyChanged;
            _watchedAncestors.Add(ancestor);
        }

        if (TopLevel.GetTopLevel(this) is Window hostWindow)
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

    private void OnAncestorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
        {
            UpdateActivePseudoClass();
        }
    }

    private void OnHostWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty)
        {
            UpdateActivePseudoClass();
        }
    }

    private void OnReducedMotionChanged()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            UpdateActivePseudoClass();
            return;
        }

        Dispatcher.UIThread.Post(UpdateActivePseudoClass);
    }

    private void UpdateActivePseudoClass()
    {
        bool shouldAnimate = _isAttachedToVisualTree
            && IsActive
            && IsEffectivelyVisible
            && (_hostWindow is null || _hostWindow.WindowState != WindowState.Minimized)
            && !MotionPreferences.ReducedMotion;
        PseudoClasses.Set(ActivePseudoClass, shouldAnimate);
    }
}
