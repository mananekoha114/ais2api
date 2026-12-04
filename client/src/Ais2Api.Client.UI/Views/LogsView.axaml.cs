// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Specialized;
using System.ComponentModel;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Ais2Api.Client.UI.Views;

/// <summary>
/// The logs page. While <see cref="LogsViewModel.IsFollowing"/> is on, the list keeps its newest line
/// in view: a batch of added lines queues one scroll, run after the layout pass. The shell keeps the
/// view, attached and hidden, while other pages are shown; each time the page is shown again it
/// scrolls to the newest line as well.
/// </summary>
public partial class LogsView : UserControl
{
    private LogsViewModel? _viewModel;
    private bool _scrollQueued;

    public LogsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(VisualRoot is null ? null : DataContext as LogsViewModel);
        AddHandler(PageHost.PageShownEvent, (_, _) => QueueScrollToEnd());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach(DataContext as LogsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // The page model outlives the view; stop listening so a closed view is not kept alive.
        Attach(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Attach(LogsViewModel? viewModel)
    {
        if (ReferenceEquals(_viewModel, viewModel))
        {
            return;
        }

        if (_viewModel is not null)
        {
            _viewModel.VisibleLines.CollectionChanged -= OnLinesChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.VisibleLines.CollectionChanged += OnLinesChanged;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            QueueScrollToEnd();
        }
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)
        {
            QueueScrollToEnd();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LogsViewModel.IsFollowing))
        {
            QueueScrollToEnd();
        }
    }

    private void QueueScrollToEnd()
    {
        if (_scrollQueued || _viewModel is not { IsFollowing: true })
        {
            return;
        }

        _scrollQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollQueued = false;
            if (_viewModel is { IsFollowing: true, VisibleLines.Count: > 0 } viewModel)
            {
                LogList.ScrollIntoView(viewModel.VisibleLines.Count - 1);
            }
        }, DispatcherPriority.Background);
    }
}
