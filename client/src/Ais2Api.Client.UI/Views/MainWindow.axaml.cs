// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering;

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

    /// <summary>Set to <c>1</c> to draw Avalonia's frame rate and layout/render time overlays.</summary>
    public const string RenderOverlayVariable = "AIS2API_CLIENT_RENDER_OVERLAY";

    public const double DefaultWindowWidth = 1180;
    public const double DefaultWindowHeight = 760;

    private readonly IThemeService? _theme;
    private readonly IClientSettingsService? _settings;
    private readonly UiAppContext? _context;
    private readonly KeyModifiers _commandModifiers;
    private IDisposable? _solidBackground;
    private IDisposable? _solidShellBackground;
    private WindowPlacement? _normalBounds;
    private bool _trackingPlacement;
    private bool _suppressPlacementPersist;

    public MainWindow()
    {
        InitializeComponent();
        _commandModifiers = ShellHotkeys.Attach(this, () => DataContext as MainShellViewModel, () => Host.Shell);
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

        // For checking smoothness on a real display: the frame rate and the layout and render time graphs.
        if (Environment.GetEnvironmentVariable(RenderOverlayVariable) == "1")
        {
            RendererDiagnostics.DebugOverlays =
                RendererDebugOverlays.Fps | RendererDebugOverlays.LayoutTimeGraph | RendererDebugOverlays.RenderTimeGraph;
        }
    }

    public MainWindow(MainShellViewModel shell)
        : this(shell, screenWorkAreas: null)
    {
    }

    /// <summary>
    /// Creates the main window for <paramref name="shell"/> and restores its saved bounds against
    /// <paramref name="screenWorkAreas"/> (or the live <see cref="WindowBase.Screens"/> when <c>null</c>).
    /// </summary>
    public MainWindow(MainShellViewModel shell, IReadOnlyList<ScreenWorkArea>? screenWorkAreas)
        : this()
    {
        ArgumentNullException.ThrowIfNull(shell);
        DataContext = shell;
        shell.SetCommandModifiers(_commandModifiers);
        _theme = shell.Context.Theme;
        _settings = shell.Context.Settings;
        _context = shell.Context;
        _theme.Changed += OnThemeChanged;
        _context.WindowPlacementResetRequested += OnWindowPlacementResetRequested;
        ApplyBackdrop();

        ApplySavedPlacement(screenWorkAreas ?? ReadScreenWorkAreas());
        PositionChanged += OnPositionChanged;
    }

    public MainShellView ShellView => Host.Shell;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainShellViewModel shell)
        {
            shell.SetCommandModifiers(_commandModifiers);
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_settings is null)
        {
            return;
        }

        if (_normalBounds is null && WindowState == WindowState.Normal)
        {
            _normalBounds = CaptureCurrentNormalBounds();
        }

        _trackingPlacement = true;
    }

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
        else if (change.Property == ClientSizeProperty || change.Property == BoundsProperty)
        {
            if (_trackingPlacement && !_suppressPlacementPersist && IsVisible && WindowState == WindowState.Normal)
            {
                UpdateNormalBoundsAndPersist();
            }
        }
        else if (change.Property == WindowStateProperty)
        {
            if (_trackingPlacement &&
                !_suppressPlacementPersist &&
                change.NewValue is WindowState nextState &&
                nextState is WindowState.Normal or WindowState.Maximized)
            {
                PersistPlacement();
            }
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_settings is not null && IsVisible)
        {
            if (WindowState == WindowState.Normal)
            {
                WindowPlacement? current = CaptureCurrentNormalBounds();
                if (current is not null)
                {
                    _normalBounds = current;
                }
            }

            PersistPlacement();
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _trackingPlacement = false;
        PositionChanged -= OnPositionChanged;

        if (_theme is not null)
        {
            _theme.Changed -= OnThemeChanged;
        }

        if (_context is not null)
        {
            _context.WindowPlacementResetRequested -= OnWindowPlacementResetRequested;
        }

        base.OnClosed(e);
    }

    private void OnThemeChanged() => ApplyBackdrop();

    private void OnWindowPlacementResetRequested()
    {
        if (_context is null)
        {
            return;
        }

        _context.Dispatcher.Post(ResetPlacementToDefault);
    }

    /// <summary>Resets window bounds to default size, centers on screen if available, and clears persisted placement.</summary>
    public void ResetPlacementToDefault()
    {
        _suppressPlacementPersist = true;
        try
        {
            _normalBounds = null;
            WindowState = WindowState.Normal;
            Width = DefaultWindowWidth;
            Height = DefaultWindowHeight;

            IReadOnlyList<ScreenWorkArea> areas = ReadScreenWorkAreas();
            if (areas.Count > 0)
            {
                ScreenWorkArea work = areas[0];
                double scale = work.Scaling > 0 && double.IsFinite(work.Scaling) ? work.Scaling : 1.0;
                int pixelW = (int)Math.Round(DefaultWindowWidth * scale);
                int pixelH = (int)Math.Round(DefaultWindowHeight * scale);
                int x = work.X + Math.Max(0, (work.Width - pixelW) / 2);
                int y = work.Y + Math.Max(0, (work.Height - pixelH) / 2);
                Position = new PixelPoint(x, y);
            }
        }
        finally
        {
            _suppressPlacementPersist = false;
        }
    }

    private void OnPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (_trackingPlacement && !_suppressPlacementPersist && IsVisible && WindowState == WindowState.Normal)
        {
            UpdateNormalBoundsAndPersist();
        }
    }

    private void ApplySavedPlacement(IReadOnlyList<ScreenWorkArea> areas)
    {
        if (_settings is null)
        {
            return;
        }

        WindowPlacement? clamped = WindowPlacementRules.Clamp(_settings.Current.Window, areas, MinWidth, MinHeight);
        if (clamped is null)
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = clamped.Width;
        Height = clamped.Height;
        Position = new PixelPoint(clamped.X, clamped.Y);
        _normalBounds = clamped with { Maximized = false };

        if (clamped.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private IReadOnlyList<ScreenWorkArea> ReadScreenWorkAreas()
    {
        IReadOnlyList<Screen>? all = Screens?.All;
        if (all is null || all.Count == 0)
        {
            return [];
        }

        var result = new ScreenWorkArea[all.Count];
        for (int i = 0; i < all.Count; i++)
        {
            Screen screen = all[i];
            PixelRect work = screen.WorkingArea;
            result[i] = new ScreenWorkArea(work.X, work.Y, work.Width, work.Height, screen.Scaling);
        }

        return result;
    }

    private void UpdateNormalBoundsAndPersist()
    {
        WindowPlacement? current = CaptureCurrentNormalBounds();
        if (current is null)
        {
            return;
        }

        _normalBounds = current;
        PersistPlacement();
    }

    private void PersistPlacement()
    {
        if (_settings is null)
        {
            return;
        }

        WindowPlacement? placement = BuildPlacement();
        if (placement is null)
        {
            return;
        }

        _settings.Update(s => s with { Window = placement });
    }

    private WindowPlacement? BuildPlacement()
    {
        WindowPlacement? bounds = _normalBounds;
        if (bounds is null && WindowState == WindowState.Normal)
        {
            bounds = CaptureCurrentNormalBounds();
        }

        if (bounds is null)
        {
            return null;
        }

        return bounds with { Maximized = WindowState == WindowState.Maximized };
    }

    private WindowPlacement? CaptureCurrentNormalBounds()
    {
        (double width, double height) = ReadCurrentSize();
        if (width <= 0 || !double.IsFinite(width) || height <= 0 || !double.IsFinite(height))
        {
            return null;
        }

        PixelPoint pos = Position;
        return new WindowPlacement
        {
            X = pos.X,
            Y = pos.Y,
            Width = width,
            Height = height,
            Maximized = false,
        };
    }

    private (double Width, double Height) ReadCurrentSize()
    {
        double width = ClientSize.Width > 0 && double.IsFinite(ClientSize.Width)
            ? ClientSize.Width
            : Bounds.Width > 0 && double.IsFinite(Bounds.Width)
                ? Bounds.Width
                : Width;
        double height = ClientSize.Height > 0 && double.IsFinite(ClientSize.Height)
            ? ClientSize.Height
            : Bounds.Height > 0 && double.IsFinite(Bounds.Height)
                ? Bounds.Height
                : Height;
        return (width, height);
    }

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
