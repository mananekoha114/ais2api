// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// The scroll viewer's content presenter (see the <c>ScrollViewer</c> theme in ControlThemes.axaml):
/// a mouse wheel notch glides the 50 pixels of Avalonia's own wheel step over the following display
/// frames (<see cref="SmoothScrollAnimator"/>) instead of jumping there in one frame.
/// </summary>
/// <remarks>
/// Everything else is left to <see cref="ScrollContentPresenter"/>: fractional deltas (precision touch
/// pads and free-spinning wheels already arrive in small steps), logical scrolling, snap points and all
/// other ways of scrolling. Scroll chaining is kept: a notch the content cannot follow, at its edge,
/// goes on to the enclosing scroll viewer. Changing the offset in any other way ends the glide.
/// </remarks>
public class SmoothScrollContentPresenter : ScrollContentPresenter
{
    /// <summary>Distance of one wheel notch, as in <see cref="ScrollContentPresenter"/>.</summary>
    public const double WheelStep = 50;

    /// <summary>The first frame's step: the glide is already moving in the first frame drawn.</summary>
    private static readonly TimeSpan FirstFrameStep = TimeSpan.FromSeconds(1.0 / 60);

    private readonly SmoothScrollAnimator _animator = new();
    private FrameStepper _frames;
    private bool _frameRequested;
    private bool _writingOffset;

    /// <summary>Whether a wheel glide is under way.</summary>
    public bool IsGliding => _animator.IsActive;

    // Styles written for the base presenter (Fluent2's TextBox, NumericUpDown, AllowAutoHide) still apply.
    protected override Type StyleKeyOverride => typeof(ScrollContentPresenter);

    /// <summary>Whether <paramref name="delta"/> is made of whole wheel notches, as a notched wheel reports them.</summary>
    public static bool IsWholeNotches(Vector delta) =>
        (delta.X != 0 || delta.Y != 0) && IsWholeOrZero(delta.X) && IsWholeOrZero(delta.Y);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        double speed = MotionPreferences.SmoothScrollSpeed;
        bool canGlide = CanGlide(e.Delta);
        if (!canGlide)
        {
            _animator.Stop();
            base.OnPointerWheelChanged(e);
            return;
        }

        if (!MotionPreferences.EffectiveSmoothScrollEnabled)
        {
            _animator.Stop();
            if (Math.Abs(speed - 1.0) < 1e-6)
            {
                base.OnPointerWheelChanged(e);
                return;
            }

            Vector instantDelta = NormalizeWheelDelta(e);
            Vector max = Maximum();
            Size instantExtent = Extent;
            Size instantViewport = Viewport;
            double instantStep = WheelStep * speed;
            var target = new Vector(
                Math.Clamp(Offset.X + (instantExtent.Width > instantViewport.Width ? -instantDelta.X * instantStep : 0), 0, Math.Max(0, max.X)),
                Math.Clamp(Offset.Y + (instantExtent.Height > instantViewport.Height ? -instantDelta.Y * instantStep : 0), 0, Math.Max(0, max.Y)));
            bool moved = target != Offset;
            if (moved)
            {
                WriteOffset(target);
            }

            e.Handled = !IsScrollChainingEnabled || moved;
            return;
        }

        Vector delta = NormalizeWheelDelta(e);
        Size extent = Extent;
        Size viewport = Viewport;
        double wheelStep = WheelStep * speed;
        var step = new Vector(
            extent.Width > viewport.Width ? -delta.X * wheelStep : 0,
            extent.Height > viewport.Height ? -delta.Y * wheelStep : 0);
        bool changed = _animator.AddStep(Offset, step, Maximum());
        if (_animator.IsActive)
        {
            RequestFrame();
        }

        e.Handled = !IsScrollChainingEnabled || changed || _animator.IsActive;
    }

    private Vector NormalizeWheelDelta(PointerWheelEventArgs e)
    {
        // As in ScrollContentPresenter: Shift turns a vertical wheel horizontal; right to left flips X.
        Vector delta = e.Delta;
        if (e.KeyModifiers == KeyModifiers.Shift && Math.Abs(delta.X) < 10 * double.Epsilon)
        {
            delta = new Vector(delta.Y, delta.X);
        }
        else if (FlowDirection == Avalonia.Media.FlowDirection.RightToLeft)
        {
            delta = delta.WithX(-delta.X);
        }

        return delta;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OffsetProperty && !_writingOffset)
        {
            // The scroll bar, the keyboard, BringIntoView or the layout moved the content: theirs wins.
            _animator.Stop();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _animator.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private bool CanGlide(Vector delta)
    {
        Size extent = Extent;
        Size viewport = Viewport;
        return (extent.Height > viewport.Height || extent.Width > viewport.Width)
            && IsWholeNotches(delta)
            && Child is not ILogicalScrollable { IsLogicalScrollEnabled: true }
            && HorizontalSnapPointsType == SnapPointsType.None
            && VerticalSnapPointsType == SnapPointsType.None;
    }

    private Vector Maximum() => new(Extent.Width - Viewport.Width, Extent.Height - Viewport.Height);

    private void RequestFrame()
    {
        if (_frameRequested)
        {
            return;
        }

        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            // Nothing is drawn without a top level: go straight to the end.
            Vector target = _animator.Target;
            _animator.Stop();
            WriteOffset(target);
            return;
        }

        _frameRequested = true;
        topLevel.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan timestamp)
    {
        _frameRequested = false;
        if (!_animator.IsActive)
        {
            _frames.Reset();
            return;
        }

        TimeSpan step = _frames.Step(timestamp, FirstFrameStep);
        WriteOffset(_animator.Advance(Offset, step, Maximum()));
        if (_animator.IsActive)
        {
            RequestFrame();
        }
        else
        {
            _frames.Reset();
        }
    }

    private void WriteOffset(Vector offset)
    {
        _writingOffset = true;
        try
        {
            SetCurrentValue(OffsetProperty, offset);
        }
        finally
        {
            _writingOffset = false;
        }
    }

    private static bool IsWholeOrZero(double value) =>
        value == 0 || (Math.Abs(value) >= 1 - 1e-3 && Math.Abs(value - Math.Round(value)) < 1e-3);
}
