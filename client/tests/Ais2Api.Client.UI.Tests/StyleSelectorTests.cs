// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// Avalonia matches a descendant selector such as <c>.narrow TextBlock</c> by walking up every
/// ancestor of every TextBlock and watching the classes of each one that has the ancestor's type.
/// Without a type (<c>.narrow</c>, <c>:is(Control)</c>), that is every ancestor: two such styles made
/// each control of the app about 7 KB heavier and the configuration page 5 MB larger. The ancestor part
/// of a descendant selector must therefore start with a type (or <c>^</c>, the type of the enclosing
/// control theme or style). Narrow layouts test the inherited <c>Adaptive.IsNarrow</c> instead.
/// </summary>
public sealed partial class StyleSelectorTests
{
    [GeneratedRegex(@"Selector=""(?<selector>[^""]+)""")]
    private static partial Regex SelectorPattern();

    // Spaces inside (...) and [...] are not combinators.
    [GeneratedRegex(@"\s+(?=[^\(\[]*[\)\]])")]
    private static partial Regex BracketSpacePattern();

    [GeneratedRegex(@"^(\^|[A-Za-z_][\w]*\|?[A-Za-z_])")]
    private static partial Regex TypedSegmentPattern();

    [Fact]
    public void AncestorPartsOfDescendantSelectorsNameAType()
    {
        string uiProjectDir = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(ThisFilePath())!, "..", "..", "src", "Ais2Api.Client.UI"));
        var offenders = new List<string>();
        int checkedSelectors = 0;
        foreach (string file in Directory.EnumerateFiles(uiProjectDir, "*.axaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (Match match in SelectorPattern().Matches(File.ReadAllText(file)))
            {
                foreach (string alternative in match.Groups["selector"].Value.Split(','))
                {
                    checkedSelectors++;
                    string[] parts = BracketSpacePattern().Replace(alternative.Trim(), string.Empty)
                        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i + 1 < parts.Length; i++)
                    {
                        bool descendant = !IsCombinator(parts[i]) && !IsCombinator(parts[i + 1]);
                        if (descendant && !TypedSegmentPattern().IsMatch(parts[i]))
                        {
                            offenders.Add($"{Path.GetRelativePath(uiProjectDir, file)}: {alternative.Trim()}");
                        }
                    }
                }
            }
        }

        Assert.True(checkedSelectors > 100, $"Only {checkedSelectors} selectors found under {uiProjectDir}.");
        Assert.True(offenders.Count == 0, "Descendant selectors whose ancestor has no type:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    private static bool IsCombinator(string part) => part is ">" or "/template/";

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}
