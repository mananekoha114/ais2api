// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Themes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;

namespace Ais2Api.Client.Shots;

/// <summary>Renders every generated icon with its name, to review new or regenerated icons.</summary>
internal static class IconSheet
{
    private const int CellWidth = 128;
    private const int CellHeight = 64;
    private const int Columns = 10;

    public static async Task<int> RenderAsync(ShotOptions options, ShotLogSink logSink)
    {
        string[] keys = [.. FindIconKeys().Order(StringComparer.Ordinal)];
        if (keys.Length == 0)
        {
            Console.Error.WriteLine("No icon resources found.");
            return 1;
        }

        int rows = (keys.Length + Columns - 1) / Columns;
        var size = new ShotSize(CellWidth * Columns + 32, Math.Max(320, (CellHeight * rows) + 32));
        foreach (string theme in options.Themes)
        {
            Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            string path = Path.Combine(options.OutputDirectory, $"icons-{theme}.png");
            await ShotRunner.CaptureAsync(BuildSheet(keys), size, options.Scale, path);
            Console.WriteLine(path);
        }

        foreach (string message in logSink.Messages)
        {
            Console.Error.WriteLine($"avalonia: {message}");
        }

        Console.WriteLine($"{keys.Length} icons rendered");
        return 0;
    }

    // Compiled XAML inlines same-assembly includes as dictionaries; runtime includes expose Loaded.
    private static IEnumerable<string> FindIconKeys() =>
        Application.Current!.Resources.MergedDictionaries
            .Select(static provider => provider switch
            {
                ResourceInclude include => include.Loaded,
                IResourceDictionary dictionary => dictionary,
                _ => null,
            })
            .SelectMany(static dictionary => dictionary?.Keys ?? [])
            .OfType<string>()
            .Where(static key => key.StartsWith(IconGeometry.KeyPrefix, StringComparison.Ordinal));

    private static Control BuildSheet(IEnumerable<string> keys)
    {
        var panel = new WrapPanel { Margin = new Thickness(16) };
        foreach (string key in keys)
        {
            panel.Children.Add(new StackPanel
            {
                Width = CellWidth,
                Height = CellHeight,
                Spacing = 6,
                Children =
                {
                    new FluentIcon
                    {
                        Width = 20,
                        Height = 20,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Icon = IconName(key),
                        IsFilled = key.EndsWith(IconGeometry.FilledSuffix, StringComparison.Ordinal),
                    },
                    new TextBlock
                    {
                        Text = key[IconGeometry.KeyPrefix.Length..],
                        FontSize = 10,
                        TextAlignment = TextAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                },
            });
        }

        return new Border { Child = panel };
    }

    private static string IconName(string key)
    {
        string name = key[IconGeometry.KeyPrefix.Length..];
        return name.EndsWith(IconGeometry.FilledSuffix, StringComparison.Ordinal) ? name[..^IconGeometry.FilledSuffix.Length] : name;
    }
}
