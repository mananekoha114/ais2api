// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Indeterminate spinning arc (WebUI ProgressRing), 16px and accent colored by default. It animates
/// only while <see cref="IsActive"/> is true and draws nothing otherwise.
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
    private bool _isAttachedToVisualTree;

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
        SubscribeAncestors();
        UpdateActivePseudoClass();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttachedToVisualTree = false;
        UnsubscribeAncestors();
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

    private void SubscribeAncestors()
    {
        UnsubscribeAncestors();
        foreach (Visual ancestor in this.GetVisualAncestors())
        {
            ancestor.PropertyChanged += OnAncestorPropertyChanged;
            _watchedAncestors.Add(ancestor);
        }
    }

    private void UnsubscribeAncestors()
    {
        foreach (Visual ancestor in _watchedAncestors)
        {
            ancestor.PropertyChanged -= OnAncestorPropertyChanged;
        }

        _watchedAncestors.Clear();
    }

    private void OnAncestorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
        {
            UpdateActivePseudoClass();
        }
    }

    private void UpdateActivePseudoClass()
    {
        bool shouldAnimate = _isAttachedToVisualTree && IsActive && IsEffectivelyVisible;
        PseudoClasses.Set(ActivePseudoClass, shouldAnimate);
    }
}
