// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Ais2Api.Client.UI.Views;

/// <summary>
/// Holds the <see cref="MainShellView"/> and builds it again after a language switch: views read their
/// texts once, with <c>{x:Static}</c>, when they load. The shell view model stays; it refreshes the texts
/// it keeps first (<see cref="MainShellViewModel.ApplyLanguage"/>). The main window's content and the
/// Android main view.
/// </summary>
public sealed class ShellHostView : Decorator
{
    /// <summary>Passed on to <see cref="MainShellView.TitleBarInset"/>, also after a rebuild.</summary>
    public static readonly StyledProperty<Thickness> TitleBarInsetProperty =
        AvaloniaProperty.Register<ShellHostView, Thickness>(nameof(TitleBarInset));

    private readonly Func<TopLevel, IShellInsetsSource>? _insetsSourceFactory;

    public ShellHostView()
        : this(null)
    {
    }

    public ShellHostView(Func<TopLevel, IShellInsetsSource>? insetsSourceFactory)
    {
        _insetsSourceFactory = insetsSourceFactory;
        // MainShellView owns safe-area and input-pane insets so backgrounds, bottom tabs,
        // and full-screen scrims stay edge-to-edge without TopLevel adding a second padding layer.
        TopLevel.SetAutoSafeAreaPadding(this, false);
        Shell = new MainShellView(_insetsSourceFactory);
        Child = Shell;
    }

    /// <summary>The current shell view; replaced by <see cref="Rebuild"/>.</summary>
    public MainShellView Shell { get; private set; }

    /// <summary>Raised after <see cref="Shell"/> was replaced, for the window to restyle it.</summary>
    public event EventHandler? ShellRebuilt;

    public Thickness TitleBarInset
    {
        get => GetValue(TitleBarInsetProperty);
        set => SetValue(TitleBarInsetProperty, value);
    }

    /// <summary>Refreshes the shell view model's texts and replaces the shell view; UI thread only.</summary>
    public void Rebuild()
    {
        (DataContext as MainShellViewModel)?.ApplyLanguage();
        Shell = new MainShellView(_insetsSourceFactory) { TitleBarInset = TitleBarInset };
        Child = Shell;
        ShellRebuilt?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleBarInsetProperty)
        {
            Shell.TitleBarInset = TitleBarInset;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Locale.Changed += OnLanguageChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Locale.Changed -= OnLanguageChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Rebuild();
        }
        else
        {
            Dispatcher.UIThread.Post(Rebuild);
        }
    }
}
