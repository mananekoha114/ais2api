// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// The shell's page area. It keeps one view per page model, built once through the data templates
/// (<see cref="AotViewLocator"/>), and switches between them with the <see cref="PageTransitionTimeline"/>
/// fade-through, one step per display frame.
/// </summary>
/// <remarks>
/// Building, styling and laying out a page for the first time takes tens to hundreds of milliseconds;
/// showing a kept page again takes a few. Pages that are not shown stay in the tree, invisible, so they
/// are neither measured nor drawn. A page comes back scrolled to its top, as a newly built one would.
/// </remarks>
public sealed class PageHost : Panel
{
    public static readonly StyledProperty<object?> ContentProperty =
        AvaloniaProperty.Register<PageHost, object?>(nameof(Content));

    /// <summary>
    /// Raised on a page view each time it is shown, the first time included. Views are kept and stay
    /// attached while hidden, so this, not attachment, marks a page coming into view.
    /// </summary>
    public static readonly RoutedEvent<RoutedEventArgs> PageShownEvent =
        RoutedEvent.Register<PageHost, RoutedEventArgs>("PageShown", RoutingStrategies.Direct);

    private readonly Dictionary<object, PageContainer> _pages = new(ReferenceEqualityComparer.Instance);
    private PageContainer? _current;
    private PageContainer? _outgoing;
    private FrameStepper _frames;
    private TimeSpan _elapsed;
    private bool _isTransitioning;
    private bool _frameRequested;

    /// <summary>The page model to show.</summary>
    public object? Content
    {
        get => GetValue(ContentProperty);
        set => SetValue(ContentProperty, value);
    }

    /// <summary>The view of the current page.</summary>
    public Control? CurrentView => _current?.Child;

    /// <summary>Whether a page switch is still being drawn.</summary>
    public bool IsTransitioning => _isTransitioning;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ContentProperty)
        {
            Show(change.NewValue, animate: VisualRoot is not null);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_current is null && Content is not null)
        {
            Show(Content, animate: false);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        FinishTransition();
        base.OnDetachedFromVisualTree(e);
    }

    private void Show(object? content, bool animate)
    {
        PageContainer? next = content is null ? null : GetOrCreate(content);
        if (ReferenceEquals(next, _current))
        {
            return;
        }

        // A switch during a switch starts from where the previous one would have ended.
        FinishTransition();
        PageContainer? previous = _current;
        _current = next;

        if (next is not null)
        {
            if (next.WasShown)
            {
                ScrollToTop(next);
            }

            next.WasShown = true;
            next.ZIndex = 1;
        }

        if (previous is not null)
        {
            previous.ZIndex = 0;
            if (previous.IsKeyboardFocusWithin)
            {
                // Keys must not go to a page that is leaving; a newly built page started without focus too.
                TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            }
        }

        if (!animate || !MotionPreferences.EffectivePageTransitionsEnabled || previous is null || next is null || TopLevel.GetTopLevel(this) is null)
        {
            if (previous is not null)
            {
                previous.IsVisible = false;
            }

            if (next is not null)
            {
                next.IsVisible = true;
                RaisePageShown(next);
            }

            return;
        }

        // The first frame still shows the old page; the new one is drawn from the next frame on.
        _outgoing = previous;
        _outgoing.IsHitTestVisible = false;
        next.RenderTransform = next.Translate;
        Apply(PageTransitionTimeline.Evaluate(TimeSpan.Zero));
        next.IsVisible = true;
        RaisePageShown(next);
        _elapsed = TimeSpan.Zero;
        _frames.Reset();
        _isTransitioning = true;
        RequestFrame();
    }

    private PageContainer GetOrCreate(object content)
    {
        if (_pages.TryGetValue(content, out PageContainer? container))
        {
            return container;
        }

        Control view = this.FindDataTemplate(content)?.Build(content)
            ?? new TextBlock { Text = content.ToString() };
        view.DataContext = content;
        container = new PageContainer { Child = view, IsVisible = false };
        _pages.Add(content, container);
        Children.Add(container);
        return container;
    }

    private void RequestFrame()
    {
        if (_frameRequested)
        {
            return;
        }

        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            FinishTransition();
            return;
        }

        _frameRequested = true;
        topLevel.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan timestamp)
    {
        _frameRequested = false;
        if (!_isTransitioning)
        {
            return;
        }

        _elapsed += _frames.Step(timestamp, firstStep: TimeSpan.Zero);
        PageTransitionFrame frame = PageTransitionTimeline.Evaluate(_elapsed);
        if (frame.IsComplete)
        {
            FinishTransition();
            return;
        }

        Apply(frame);
        RequestFrame();
    }

    private void Apply(PageTransitionFrame frame)
    {
        if (_outgoing is { } outgoing)
        {
            if (frame.OutgoingOpacity <= 0)
            {
                Retire(outgoing);
                _outgoing = null;
            }
            else
            {
                outgoing.Opacity = frame.OutgoingOpacity;
            }
        }

        if (_current is { } incoming)
        {
            incoming.Opacity = frame.IncomingOpacity;
            incoming.Translate.Y = frame.IncomingOffsetY;
        }
    }

    /// <summary>Puts the pages where the running switch would leave them, in this frame.</summary>
    private void FinishTransition()
    {
        if (!_isTransitioning)
        {
            return;
        }

        _isTransitioning = false;
        if (_outgoing is { } outgoing)
        {
            Retire(outgoing);
            _outgoing = null;
        }

        if (_current is { } current)
        {
            current.Opacity = 1;
            current.Translate.Y = 0;
            current.RenderTransform = null;
        }
    }

    private static void RaisePageShown(PageContainer page) =>
        page.Child?.RaiseEvent(new RoutedEventArgs(PageShownEvent, page.Child));

    private static void Retire(PageContainer page)
    {
        page.IsVisible = false;
        page.Opacity = 1;
        page.IsHitTestVisible = true;
    }

    /// <summary>Scrolls the page's outermost scroll viewers (not the lists inside them) back to the top.</summary>
    private static void ScrollToTop(Visual visual)
    {
        foreach (Visual child in visual.GetVisualChildren())
        {
            if (child is ScrollViewer scrollViewer)
            {
                scrollViewer.Offset = default;
            }
            else
            {
                ScrollToTop(child);
            }
        }
    }

    /// <summary>Holds one page view; the switch animates the container, never the view.</summary>
    private sealed class PageContainer : Decorator
    {
        public TranslateTransform Translate { get; } = new();

        public bool WasShown { get; set; }
    }
}
