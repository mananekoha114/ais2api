// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Media;

namespace Ais2Api.Client.UI.Views;

/// <summary>
/// Desktop window around <see cref="MainShellView"/>, held by a <see cref="ShellHostView"/> that builds it
/// again after a language switch. On Windows the shell's 48px title bar replaces
/// the system one, with the caption buttons drawn over its right end, and the window uses the Mica
/// backdrop when the platform and the user allow it. macOS keeps its traffic lights over the extended
/// title bar; Linux keeps the system title bar above the shell.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>Windows caption button width, as in WinUI.</summary>
    public const double CaptionButtonWidth = 46;

    /// <summary>Gap between the drawn caption buttons in the Fluent window decorations.</summary>
    public const double CaptionButtonSpacing = 2;

    /// <summary>Room for the macOS traffic lights at the left of the title bar.</summary>
    public const double TrafficLightsWidth = 72;

    private readonly IThemeService? _theme;
    private IDisposable? _solidBackground;
    private IDisposable? _solidShellBackground;

    public MainWindow()
    {
        InitializeComponent();
        Host.ShellRebuilt += (_, _) => UpdateBackground();

        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            double titleBarHeight = Application.Current?.TryFindResource("Ais.TitleBarHeight", out object? height) == true && height is double h ? h : 48;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = titleBarHeight;
            if (OperatingSystem.IsWindows())
            {
                // The shell draws the title and the app icon itself; keep only the caption buttons,
                // sized like WinUI's tall title bar, over a transparent title bar.
                WindowDrawnDecorations.SetTitleBarDecorations(
                    this,
                    TitleBarDecorations.MinimizeButton | TitleBarDecorations.MaximizeButton | TitleBarDecorations.CloseButton);
                Resources["CaptionButtonWidth"] = CaptionButtonWidth;
                Resources["CaptionButtonHeight"] = titleBarHeight;
                Resources["TitleBarBackgroundBrush"] = Brushes.Transparent;
            }
        }

        UpdateTitleBarInset();
        ApplyBackdrop();
    }

    public MainWindow(MainShellViewModel shell)
        : this()
    {
        ArgumentNullException.ThrowIfNull(shell);
        DataContext = shell;
        _theme = shell.Context.Theme;
        _theme.Changed += OnThemeChanged;
        ApplyBackdrop();
    }

    public MainShellView ShellView => Host.Shell;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsExtendedIntoWindowDecorationsProperty)
        {
            UpdateTitleBarInset();
        }
        else if (change.Property == ActualTransparencyLevelProperty)
        {
            UpdateBackground();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_theme is not null)
        {
            _theme.Changed -= OnThemeChanged;
        }

        base.OnClosed(e);
    }

    private void OnThemeChanged() => ApplyBackdrop();

    private void UpdateTitleBarInset()
    {
        Thickness inset = default;
        if (IsExtendedIntoWindowDecorations)
        {
            if (OperatingSystem.IsWindows())
            {
                inset = new Thickness(0, 0, (3 * CaptionButtonWidth) + (2 * CaptionButtonSpacing), 0);
            }
            else if (OperatingSystem.IsMacOS())
            {
                inset = new Thickness(TrafficLightsWidth, 0, 0, 0);
            }
        }

        Host.TitleBarInset = inset;
    }

    /// <summary>Asks for Mica on Windows when enabled; Windows 10 and remote sessions fall back to a solid color.</summary>
    private void ApplyBackdrop()
    {
        bool mica = OperatingSystem.IsWindows() && (_theme?.BackdropEnabled ?? true);
        TransparencyLevelHint = mica
            ? [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None]
            : [WindowTransparencyLevel.None];
        UpdateBackground();
    }

    private void UpdateBackground()
    {
        _solidBackground?.Dispose();
        _solidShellBackground?.Dispose();
        _solidBackground = null;
        _solidShellBackground = null;

        if (ActualTransparencyLevel == WindowTransparencyLevel.Mica)
        {
            Background = Brushes.Transparent;
            Host.Shell.Background = Brushes.Transparent;
        }
        else
        {
            _solidBackground = Bind(BackgroundProperty, this.GetResourceObservable("Ais.SolidBaseBrush"));
            MainShellView shell = Host.Shell;
            _solidShellBackground = shell.Bind(BackgroundProperty, shell.GetResourceObservable("Ais.SolidBaseBrush"));
        }
    }
}
