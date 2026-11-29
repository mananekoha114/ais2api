// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Ais2Api.Client.UI.Themes;

/// <summary>
/// Finds the Fluent System Icons generated into Icons.axaml by name, such as <c>timer</c> or
/// <c>home</c>. Names are the WebUI names (<c>webui/src/icons.ts</c>), which view models also use.
/// </summary>
public static class IconGeometry
{
    public const string KeyPrefix = "Icon.";
    public const string FilledSuffix = ".filled";

    /// <summary>
    /// Returns the icon, or <see langword="null"/> for an unknown name. A filled request falls back
    /// to the regular style when the icon has no filled variant.
    /// </summary>
    public static Geometry? Find(string? name, bool filled = false)
    {
        if (string.IsNullOrEmpty(name) || Application.Current is not { } app)
        {
            return null;
        }

        if (filled && app.TryGetResource(KeyPrefix + name + FilledSuffix, null, out object? filledIcon) &&
            filledIcon is Geometry filledGeometry)
        {
            return filledGeometry;
        }

        return app.TryGetResource(KeyPrefix + name, null, out object? icon) ? icon as Geometry : null;
    }
}

/// <summary>
/// Converts an icon name to its geometry for <see cref="Avalonia.Controls.PathIcon.Data"/>, for example
/// <c>Data="{Binding Icon, Converter={x:Static t:IconNameConverter.Regular}}"</c>.
/// </summary>
public sealed class IconNameConverter : IValueConverter
{
    private readonly bool _filled;

    private IconNameConverter(bool filled) => _filled = filled;

    public static IconNameConverter Regular { get; } = new(filled: false);

    /// <summary>Prefers the filled style, as used for selected navigation items.</summary>
    public static IconNameConverter Filled { get; } = new(filled: true);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        IconGeometry.Find(value as string, _filled);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
