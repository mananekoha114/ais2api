// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Ais2Api.Client.UI.Views;

public partial class MainShellView : UserControl
{
    /// <summary>
    /// Space the title bar leaves for window controls drawn over it: the caption buttons on the right
    /// on Windows, the traffic lights on the left on macOS. Set by the hosting window.
    /// </summary>
    public static readonly StyledProperty<Thickness> TitleBarInsetProperty =
        AvaloniaProperty.Register<MainShellView, Thickness>(nameof(TitleBarInset));

    private static readonly Thickness TitleBarPadding = new(4, 0, 12, 0);

    private TopLevel? _topLevel;
    private IInsetsManager? _insetsManager;
    private IInputPane? _inputPane;
    private MainShellViewModel? _viewModel;
    private IInputElement? _focusBeforeDialog;
    private IInputElement? _focusBeforePalette;

    public MainShellView()
    {
        InitializeComponent();
        SizeChanged += OnShellSizeChanged;
        PaneDismiss.PointerPressed += OnPaneDismissPressed;
        CommandPaletteLayer.PointerPressed += OnCommandPaletteBackdropPressed;
        CommandPaletteCard.AddHandler(KeyDownEvent, OnCommandPaletteKeyDown, RoutingStrategies.Tunnel);
    }

    public Thickness TitleBarInset
    {
        get => GetValue(TitleBarInsetProperty);
        set => SetValue(TitleBarInsetProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleBarInsetProperty)
        {
            Thickness inset = TitleBarInset;
            TitleBarContent.Margin = new Thickness(
                TitleBarPadding.Left + inset.Left,
                TitleBarPadding.Top,
                TitleBarPadding.Right + inset.Right,
                TitleBarPadding.Bottom);
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as MainShellViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            if (Bounds.Width > 0)
            {
                _viewModel.UpdateViewportWidth(Bounds.Width);
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (Bounds.Width > 0 && DataContext is MainShellViewModel vm)
        {
            vm.UpdateViewportWidth(Bounds.Width);
        }

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        DetachTopLevel();

        // The Android back key, the mouse back button and the platform back hotkey (Alt+Left on
        // Windows) all arrive as BackRequested and leave the current sub page like the title bar button.
        _topLevel = topLevel;
        _topLevel.BackRequested += OnBackRequested;

        _insetsManager = topLevel.InsetsManager;
        if (_insetsManager is not null)
        {
            _insetsManager.SafeAreaChanged += OnSafeAreaChanged;
            ApplySafeArea(_insetsManager.SafeAreaPadding);
        }

        _inputPane = topLevel.InputPane;
        if (_inputPane is not null)
        {
            _inputPane.StateChanged += OnInputPaneStateChanged;
            ApplyInputPane(_inputPane.State, _inputPane.OccludedRect);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachTopLevel();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainShellViewModel.CurrentPage):
            case nameof(MainShellViewModel.SelectedGateway):
                // A choice made in the gateway flyout closes it.
                GatewaySwitcher.Flyout?.Hide();
                GatewayCard.Flyout?.Hide();
                break;

            case nameof(MainShellViewModel.IsModalOpen):
                // A dialog opened from the gateway flyout ("add gateway") replaces it.
                GatewaySwitcher.Flyout?.Hide();
                GatewayCard.Flyout?.Hide();
                Dispatcher.UIThread.Post(UpdateDialogFocus, DispatcherPriority.Loaded);
                break;

            case nameof(MainShellViewModel.IsCommandPaletteOpen):
                GatewaySwitcher.Flyout?.Hide();
                GatewayCard.Flyout?.Hide();
                Dispatcher.UIThread.Post(UpdateCommandPaletteFocus, DispatcherPriority.Loaded);
                break;
        }
    }

    private void UpdateCommandPaletteFocus()
    {
        if (_viewModel is null || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        if (_viewModel.IsCommandPaletteOpen)
        {
            IInputElement? focused = topLevel.FocusManager?.GetFocusedElement();
            if (focused is not Visual visual || !CommandPaletteLayer.IsVisualAncestorOf(visual))
            {
                _focusBeforePalette = focused;
            }

            CommandPaletteInput.Focus(NavigationMethod.Tab);
            CommandPaletteInput.SelectAll();
            ScrollSelectedPaletteItemIntoView();
        }
        else if (_focusBeforePalette is { } previous)
        {
            _focusBeforePalette = null;
            if (!_viewModel.IsModalOpen && previous is Visual { IsEffectivelyVisible: true })
            {
                previous.Focus();
            }
        }
    }

    private void OnCommandPaletteBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source &&
            (ReferenceEquals(source, CommandPaletteCard) || CommandPaletteCard.IsVisualAncestorOf(source)))
        {
            return;
        }

        _viewModel?.CloseCommandPalette();
        e.Handled = true;
    }

    private void OnCommandPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsCommandPaletteOpen)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                _viewModel.CommandPalette.MoveSelection(1);
                ScrollSelectedPaletteItemIntoView();
                e.Handled = true;
                break;

            case Key.Up:
                _viewModel.CommandPalette.MoveSelection(-1);
                ScrollSelectedPaletteItemIntoView();
                e.Handled = true;
                break;

            case Key.Enter:
                if (_viewModel.CommandPalette.SelectedItem is { IsAvailable: true } selected)
                {
                    _ = _viewModel.ExecutePaletteItemAsync(selected);
                }

                e.Handled = true;
                break;

            case Key.Escape:
                _viewModel.CloseCommandPalette();
                e.Handled = true;
                break;
        }
    }

    private void ScrollSelectedPaletteItemIntoView()
    {
        if (_viewModel?.CommandPalette.SelectedItem is { } selected)
        {
            CommandPaletteList.ScrollIntoView(selected);
        }
    }

    /// <summary>
    /// Focuses the command palette search input if open, otherwise the current page's visible
    /// <c>PageSearchBox</c> <see cref="TextBox"/>, selecting any existing text.
    /// </summary>
    public bool TryFocusPageSearch()
    {
        if (_viewModel is null || _viewModel.IsModalOpen)
        {
            return false;
        }

        if (_viewModel.IsCommandPaletteOpen)
        {
            CommandPaletteInput.Focus(NavigationMethod.Tab);
            CommandPaletteInput.SelectAll();
            return true;
        }

        // Kept pages stay in the tree while hidden; only the current one is searched.
        TextBox? searchBox = PageHost.CurrentView?
            .GetVisualDescendants()
            .OfType<TextBox>()
            .FirstOrDefault(static box =>
                string.Equals(box.Name, "PageSearchBox", StringComparison.Ordinal) &&
                box.IsEffectivelyVisible &&
                box.IsEffectivelyEnabled);
        if (searchBox is null)
        {
            return false;
        }

        searchBox.Focus(NavigationMethod.Tab);
        searchBox.SelectAll();
        return true;
    }

    public bool HasOpenGatewayFlyout() =>
        (GatewayCard.Flyout?.IsOpen ?? false) ||
        (GatewaySwitcher.Flyout?.IsOpen ?? false);

    /// <summary>Whether <see cref="TryHandleEscape"/> currently has an overlay or sub page to dismiss.</summary>
    public bool CanHandleEscape() =>
        _viewModel is not null &&
        (_viewModel.IsCommandPaletteOpen ||
         _viewModel.IsModalOpen ||
         HasOpenGatewayFlyout() ||
         _viewModel.IsPaneOverlayOpen ||
         _viewModel.CanGoBack);

    /// <summary>
    /// Dismisses the top-most shell overlay (command palette, modal dialog, open gateway flyout,
    /// compact pane overlay) or navigates back out of a sub page.
    /// </summary>
    public bool TryHandleEscape()
    {
        if (_viewModel is null)
        {
            return false;
        }

        if (_viewModel.IsCommandPaletteOpen)
        {
            _viewModel.CloseCommandPalette();
            return true;
        }

        if (_viewModel.IsModalOpen)
        {
            _viewModel.EscapeModal();
            return true;
        }

        if (GatewayCard.Flyout is { IsOpen: true } cardFlyout)
        {
            cardFlyout.Hide();
            return true;
        }

        if (GatewaySwitcher.Flyout is { IsOpen: true } switcherFlyout)
        {
            switcherFlyout.Hide();
            return true;
        }

        return _viewModel.HandleEscape();
    }

    public bool CanGoBackWithoutOverlays() =>
        _viewModel is not null &&
        !_viewModel.IsCommandPaletteOpen &&
        !_viewModel.IsModalOpen &&
        !HasOpenGatewayFlyout() &&
        !_viewModel.IsPaneOverlayOpen &&
        _viewModel.CanGoBack;

    public bool TryGoBackWithoutOverlays() =>
        CanGoBackWithoutOverlays() && _viewModel!.TryGoBack();

    /// <summary>Moves focus into an opened dialog and gives it back to the page afterwards.</summary>
    private void UpdateDialogFocus()
    {
        if (_viewModel is null || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        if (_viewModel.IsModalOpen)
        {
            IInputElement? focused = topLevel.FocusManager?.GetFocusedElement();
            if (focused is not Visual visual || !DialogLayer.IsVisualAncestorOf(visual))
            {
                _focusBeforeDialog = focused;
            }

            if (_viewModel.IsModalPromptVisible)
            {
                DialogPrompt.Focus(NavigationMethod.Tab);
                DialogPrompt.SelectAll();
            }
            else if (_viewModel.HasModalContent &&
                     DialogContent.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(static box => box.IsEffectivelyEnabled) is { } field)
            {
                // A form starts in its first text field.
                field.Focus(NavigationMethod.Tab);
            }
            else
            {
                DialogPrimary.Focus(NavigationMethod.Tab);
            }
        }
        else if (_focusBeforeDialog is { } previous)
        {
            _focusBeforeDialog = null;
            if (previous is Visual { IsEffectivelyVisible: true })
            {
                previous.Focus();
            }
        }
    }

    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (TryGoBackWithoutOverlays())
        {
            e.Handled = true;
        }
    }

    private void OnPaneDismissPressed(object? sender, PointerPressedEventArgs e)
    {
        _viewModel?.ClosePaneOverlay();
        e.Handled = true;
    }

    private void OnShellSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is MainShellViewModel vm)
        {
            vm.UpdateViewportWidth(e.NewSize.Width);
        }
    }

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) =>
        ApplySafeArea(e.SafeAreaPadding);

    private void OnInputPaneStateChanged(object? sender, InputPaneStateEventArgs e) =>
        ApplyInputPane(e.NewState, e.EndRect);

    private void ApplySafeArea(Thickness padding)
    {
        if (DataContext is MainShellViewModel vm)
        {
            vm.UpdateSafeAreaPadding(padding);
        }
    }

    private void ApplyInputPane(InputPaneState state, Rect occludedRect)
    {
        if (DataContext is MainShellViewModel vm)
        {
            double bottomInset = state == InputPaneState.Open ? occludedRect.Height : 0.0;
            vm.UpdateInputPaneBottomInset(bottomInset);
        }
    }

    private void DetachTopLevel()
    {
        if (_topLevel is not null)
        {
            _topLevel.BackRequested -= OnBackRequested;
            _topLevel = null;
        }

        if (_insetsManager is not null)
        {
            _insetsManager.SafeAreaChanged -= OnSafeAreaChanged;
            _insetsManager = null;
        }

        if (_inputPane is not null)
        {
            _inputPane.StateChanged -= OnInputPaneStateChanged;
            _inputPane = null;
        }
    }
}
