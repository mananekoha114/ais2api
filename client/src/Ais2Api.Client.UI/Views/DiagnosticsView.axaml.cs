// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Specialized;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Ais2Api.Client.UI.Views;

/// <summary>
/// The diagnostics page. The maintenance log keeps its newest line in view while lines arrive: a batch
/// of added lines queues one scroll, run after the layout pass.
/// </summary>
public partial class DiagnosticsView : UserControl
{
    private DiagnosticsViewModel? _viewModel;
    private bool _scrollQueued;

    public DiagnosticsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(VisualRoot is null ? null : DataContext as DiagnosticsViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach(DataContext as DiagnosticsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // The page model outlives the view; stop listening so a closed view is not kept alive.
        Attach(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Attach(DiagnosticsViewModel? viewModel)
    {
        if (ReferenceEquals(_viewModel, viewModel))
        {
            return;
        }

        if (_viewModel is not null)
        {
            _viewModel.MaintenanceLogLines.CollectionChanged -= OnLogLinesChanged;
        }

        _viewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.MaintenanceLogLines.CollectionChanged += OnLogLinesChanged;
        }
    }

    private void OnLogLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || _scrollQueued)
        {
            return;
        }

        _scrollQueued = true;
        Dispatcher.UIThread.Post(
            () =>
            {
                _scrollQueued = false;
                if (_viewModel is { MaintenanceLogLines.Count: > 0 } vm)
                {
                    MaintenanceLogList.ScrollIntoView(vm.MaintenanceLogLines.Count - 1);
                }
            },
            DispatcherPriority.Background);
    }
}
