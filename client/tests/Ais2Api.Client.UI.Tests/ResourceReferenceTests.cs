// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Styling;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// Avalonia 12 resolves an unknown <c>{StaticResource}</c> or <c>{DynamicResource}</c> key silently
/// (no compile error, no exception, no log), leaving the property unset. This test scans every AXAML
/// file of the UI project and checks that each referenced key resolves from the running application
/// in both theme variants, unless the same file declares it locally.
/// </summary>
[Collection(HeadlessCollection.Name)]
public sealed partial class ResourceReferenceTests(HeadlessSessionFixture fixture)
{
    [GeneratedRegex(@"\{(?:StaticResource|DynamicResource)\s+(?:ResourceKey=)?(?<key>[A-Za-z_][\w.\-]*)\s*\}")]
    private static partial Regex ResourceReferencePattern();

    [GeneratedRegex(@"x:Key=""(?<key>[^""]+)""")]
    private static partial Regex LocalKeyPattern();

    [GeneratedRegex(@"\{DynamicResource\s+(?:ResourceKey=)?(?<key>[A-Za-z_][\w.\-]*)\s*\}")]
    private static partial Regex DynamicResourceReferencePattern();

    [GeneratedRegex(@"<ResourceDictionary\.ThemeDictionaries>[\s\S]*?</ResourceDictionary\.ThemeDictionaries>")]
    private static partial Regex ThemeDictionariesBlockPattern();

    [Fact]
    public void StaticTokensAreNotReferencedWithDynamicResource()
    {
        string uiProjectDir = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(ThisFilePath())!, "..", "..", "src", "Ais2Api.Client.UI"));
        string tokensPath = Path.Combine(uiProjectDir, "Themes", "Tokens.axaml");
        Assert.True(File.Exists(tokensPath), $"Tokens.axaml not found at {tokensPath}.");

        string tokensText = ThemeDictionariesBlockPattern().Replace(File.ReadAllText(tokensPath), string.Empty);
        var staticKeys = LocalKeyPattern().Matches(tokensText)
            .Select(static m => m.Groups["key"].Value)
            .ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(staticKeys);

        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(uiProjectDir, "*.axaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            string text = File.ReadAllText(file);
            foreach (Match match in DynamicResourceReferencePattern().Matches(text))
            {
                string key = match.Groups["key"].Value;
                if (staticKeys.Contains(key))
                {
                    violations.Add($"{Path.GetRelativePath(uiProjectDir, file)}: {key}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Static theme-independent tokens should use {StaticResource} instead of {DynamicResource}:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public Task EveryReferencedResourceKeyResolvesInLightAndDarkThemes()
    {
        string uiProjectDir = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(ThisFilePath())!, "..", "..", "src", "Ais2Api.Client.UI"));
        Assert.True(Directory.Exists(uiProjectDir), $"UI project not found at {uiProjectDir}.");

        var references = new List<(string File, string Key)>();
        foreach (string file in Directory.EnumerateFiles(uiProjectDir, "*.axaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            string text = File.ReadAllText(file);
            var localKeys = LocalKeyPattern().Matches(text).Select(static m => m.Groups["key"].Value).ToHashSet(StringComparer.Ordinal);
            foreach (Match match in ResourceReferencePattern().Matches(text))
            {
                string key = match.Groups["key"].Value;
                if (!localKeys.Contains(key))
                {
                    references.Add((Path.GetRelativePath(uiProjectDir, file), key));
                }
            }
        }

        Assert.NotEmpty(references);

        return fixture.Session.Dispatch(() =>
        {
            Application app = Application.Current!;
            var missing = new List<string>();
            foreach ((string file, string key) in references.Distinct())
            {
                foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    if (!app.TryGetResource(key, variant, out _))
                    {
                        missing.Add($"{file}: {key} ({variant})");
                    }
                }
            }

            Assert.True(missing.Count == 0, "Unresolved resource keys:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
        }, CancellationToken.None);
    }

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}
