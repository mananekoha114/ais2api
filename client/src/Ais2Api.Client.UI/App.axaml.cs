// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Themes;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Ais2Api.Client.UI;

/// <summary>
/// Shared cross-platform Avalonia <see cref="Application"/> shell consumed by Desktop (M4) and Android (M5).
/// </summary>
public partial class Ais2ApiApp : Application
{
    public static Func<MainShellViewModel>? DefaultShellFactory { get; set; }

    public Func<MainShellViewModel>? ShellFactory { get; set; }
    public Action<Window, MainShellViewModel>? ConfigureDesktopWindow { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // Accent colors are computed from a palette, so they are written here instead of in Tokens.axaml.
        // Blue is the default until the theme service applies the saved choice.
        AccentResources.Apply(Resources, AccentPalette.Blue);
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
                    var window = new Window
                    {
                        Title = "ais2api",
                        Width = 1180,
                        Height = 760,
                        MinWidth = 420,
                        MinHeight = 520,
                        Content = new MainShellView { DataContext = shellVm },
                    };
                    ConfigureDesktopWindow?.Invoke(window, shellVm);
                    desktop.MainWindow = window;
                    break;
                }

                case IActivityApplicationLifetime activity:
                {
                    // Android (Avalonia 12): the framework may initialize for a service-only process,
                    // so the shell is created on first view request and reused when the activity is recreated.
                    MainShellViewModel? shellVm = null;
                    activity.MainViewFactory = () => new MainShellView { DataContext = shellVm ??= factory() };
                    break;
                }

                case ISingleViewApplicationLifetime singleView:
                    singleView.MainView = new MainShellView { DataContext = factory() };
                    break;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
