// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Themes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The generated Fluent System Icons resources and the name lookup used by views.</summary>
[Collection(HeadlessCollection.Name)]
public sealed partial class IconTests(HeadlessSessionFixture fixture)
{
    [GeneratedRegex(@"x:Key=""(?<key>Icon\.[^""]+)""")]
    private static partial Regex IconKeyPattern();

    [Fact]
    public Task EveryGeneratedIconParsesInsideTheTwentyPixelGrid() =>
        fixture.Session.Dispatch(() =>
        {
            string iconsFile = Path.GetFullPath(Path.Combine(
                Path.GetDirectoryName(ThisFilePath())!, "..", "..", "src", "Ais2Api.Client.UI", "Themes", "Icons.axaml"));
            string[] keys = [.. IconKeyPattern().Matches(File.ReadAllText(iconsFile)).Select(static m => m.Groups["key"].Value)];
            Assert.True(keys.Length >= 100, $"Only {keys.Length} icons in {iconsFile}.");
            Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());

            foreach (string key in keys)
            {
                Assert.True(Application.Current!.TryGetResource(key, null, out object? value), key);
                Geometry geometry = Assert.IsAssignableFrom<Geometry>(value);
                // Headless drawing tracks segment end points only (not arc extents), so an icon drawn
                // from arcs with aligned end points, such as dark_theme, can be flat in one dimension.
                Rect bounds = geometry.Bounds;
                Assert.True(bounds.Width > 0 || bounds.Height > 0, $"{key} is empty.");
                Assert.True(
                    bounds.X >= -0.01 && bounds.Y >= -0.01 && bounds.Right <= 20.01 && bounds.Bottom <= 20.01,
                    $"{key} leaves the 20x20 grid: {bounds}.");
                if (key.EndsWith(IconGeometry.FilledSuffix, StringComparison.Ordinal))
                {
                    Assert.Contains(key[..^IconGeometry.FilledSuffix.Length], keys);
                }
            }
        }, CancellationToken.None);

    [Fact]
    public Task LookupPrefersFilledIconsAndFallsBackToRegular() =>
        fixture.Session.Dispatch(() =>
        {
            Geometry? home = IconGeometry.Find("home");
            Geometry? homeFilled = IconGeometry.Find("home", filled: true);
            Assert.NotNull(home);
            Assert.NotNull(homeFilled);
            Assert.NotSame(home, homeFilled);

            // "copy" has no filled variant, so the filled lookup returns the regular icon.
            Assert.Same(IconGeometry.Find("copy"), IconGeometry.Find("copy", filled: true));
            Assert.Null(IconGeometry.Find("no_such_icon"));
            Assert.Null(IconGeometry.Find(null));
            Assert.Null(IconGeometry.Find(string.Empty, filled: true));

            Assert.Same(home, IconNameConverter.Regular.Convert("home", typeof(Geometry), null, CultureInfo.InvariantCulture));
            Assert.Same(homeFilled, IconNameConverter.Filled.Convert("home", typeof(Geometry), null, CultureInfo.InvariantCulture));
            Assert.Null(IconNameConverter.Regular.Convert(42, typeof(Geometry), null, CultureInfo.InvariantCulture));

            var icon = new PathIcon { Data = IconGeometry.Find("server", filled: true) };
            var window = new Window { Width = 100, Height = 100, Content = icon };
            window.Show();
            window.UpdateLayout();
            Assert.True(icon.Bounds.Width > 0);
            window.Close();
        }, CancellationToken.None);

    [Fact]
    public Task EveryAccountStateIconExists() =>
        fixture.Session.Dispatch(() =>
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            AccountDto[] accounts =
            [
                new() { Id = "demo-01" },
                new() { Id = "demo-02", Disabled = true },
                new() { Id = "demo-03", Expired = true },
                new() { Id = "demo-04", Failures = [new CooldownDto { Model = "*", Until = now + 600 }] },
                new() { Id = "demo-05", Failures = [new CooldownDto { Model = "gemini-3.8-flash", Until = now + 600 }] },
            ];

            foreach (AccountDto account in accounts)
            {
                string icon = GatewayFormatters.GetAccountState(account, now).Icon;
                Assert.True(IconGeometry.Find(icon) is not null, $"{account.Id}: no icon resource for '{icon}'.");
            }
        }, CancellationToken.None);

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}
