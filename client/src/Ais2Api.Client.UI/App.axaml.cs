// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Themes;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Ais2Api.Client.UI;

/// <summary>
/// Shared cross-platform Avalonia <see cref="Application"/> shell consumed by Desktop (M4) and Android (M5).
/// </summary>
public partial class Ais2ApiApp : Application
{
    public static Func<MainShellViewModel>? DefaultShellFactory { get; set; }

    public Func<MainShellViewModel>? ShellFactory { get; set; }
    public Action<Window, MainShellViewModel>? ConfigureDesktopWindow { get; set; }

    /// <summary>When true on desktop, creates the shell and tray without showing the main window on launch.</summary>
    public bool StartMinimized { get; set; }

    public override void Initialize()
    {
        // Styles animate RenderTransform (toasts, dialogs, the navigation indicator, page entrance).
        TransformInterpolator.Register();
        AvaloniaXamlLoader.Load(this);

        // Accent colors are computed from a palette, so they are written here instead of in Tokens.axaml.
        // Blue is the default until the theme service applies the saved choice.
        AccentResources.Apply(Resources, AccentPalette.Blue);

        // Texts that styles read as dynamic resources follow the language.
        UiStringResources.Apply(Resources);
        Locale.Changed += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            UiStringResources.Apply(Resources);
        }
        else
        {
            Dispatcher.UIThread.Post(() => UiStringResources.Apply(Resources));
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Func<MainShellViewModel>? factory = ShellFactory ?? DefaultShellFactory;
        if (factory is not null)
        {
            switch (ApplicationLifetime)
            {
                case IClassicDesktopStyleApplicationLifetime desktop:
                {
                    MainShellViewModel shellVm = factory();
                    var window = new MainWindow(shellVm);
                    ConfigureDesktopWindow?.Invoke(window, shellVm);
                    window.Opened += (_, _) => _ = shellVm.RunStartupAsync();
                    if (StartMinimized && shellVm.Context.SystemIntegration.SupportsTray)
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                        _ = shellVm.RunStartupAsync();
                    }
                    else
                    {
                        desktop.MainWindow = window;
                    }

                    break;
                }

                case IActivityApplicationLifetime activity:
                {
                    // Android (Avalonia 12): the framework may initialize for a service-only process,
                    // so the shell is created on first view request and reused when the activity is recreated.
                    MainShellViewModel? shellVm = null;
                    activity.MainViewFactory = () =>
                    {
                        bool firstView = shellVm is null;
                        MainShellViewModel vm = shellVm ??= factory();
                        var hostView = new ShellHostView { DataContext = vm };
                        if (firstView)
                        {
                            void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
                            {
                                hostView.AttachedToVisualTree -= OnAttached;
                                _ = vm.RunStartupAsync();
                            }

                            hostView.AttachedToVisualTree += OnAttached;
                        }

                        return hostView;
                    };
                    break;
                }

                case ISingleViewApplicationLifetime singleView:
                {
                    MainShellViewModel shellVm = factory();
                    var hostView = new ShellHostView { DataContext = shellVm };
                    void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
                    {
                        hostView.AttachedToVisualTree -= OnAttached;
                        _ = shellVm.RunStartupAsync();
                    }

                    hostView.AttachedToVisualTree += OnAttached;
                    singleView.MainView = hostView;
                    break;
                }
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
