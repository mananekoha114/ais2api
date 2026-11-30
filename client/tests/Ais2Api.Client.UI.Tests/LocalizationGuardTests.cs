// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// Keeps user-visible Chinese text in the string tables. Markup (AXAML and Android resources) must not
/// contain Chinese at all outside comments; C# string literals outside the <c>Localization</c> folders
/// must either be an argument of <c>Locale.T(zh, en)</c>, be followed by their English counterpart
/// (<c>new("中文", "English")</c>, <c>(1.0, "秒", "second")</c>), or carry an <c>// i18n-ok</c> comment
/// on the same line for Chinese-only forms such as the 万 and 亿 number units.
/// </summary>
public sealed partial class LocalizationGuardTests
{
    private const string AllowMarker = "// i18n-ok";

    /// <summary>CJK punctuation, CJK unified ideographs and full-width forms such as （）and ：.</summary>
    [GeneratedRegex(@"[\p{IsCJKSymbolsandPunctuation}\p{IsCJKUnifiedIdeographs}\p{IsHalfwidthandFullwidthForms}]")]
    private static partial Regex ChinesePattern();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex XmlCommentPattern();

    [Fact]
    public void Markup_HasNoChineseOutsideComments()
    {
        var violations = new List<string>();
        foreach (string file in SourceFiles("*.axaml").Concat(SourceFiles("*.xml")))
        {
            string text = File.ReadAllText(file);

            // Blank out comments but keep their line breaks, so offsets still map to the right lines.
            string stripped = XmlCommentPattern().Replace(text, static m => Regex.Replace(m.Value, @"[^\n]", " "));
            foreach (Match match in ChinesePattern().Matches(stripped))
            {
                violations.Add($"{Relative(file)}:{LineOf(text, match.Index)}: {LineText(text, match.Index)}");
            }
        }

        Assert.True(violations.Count == 0, "Chinese text in markup; use {x:Static l:Tr.X}:" + Environment.NewLine + string.Join(Environment.NewLine, violations.Distinct()));
    }

    [Fact]
    public void CSharpSources_KeepChineseLiteralsPairedWithEnglish()
    {
        var violations = new List<string>();
        int scanned = 0;
        foreach (string file in SourceFiles("*.cs"))
        {
            if (file.Split(Path.DirectorySeparatorChar).Contains("Localization", StringComparer.Ordinal))
            {
                continue;
            }

            scanned++;
            string source = File.ReadAllText(file);
            CSharpLexer.Result lexed = CSharpLexer.Lex(source);
            for (int i = 0; i < lexed.Literals.Count; i++)
            {
                CSharpLexer.Literal literal = lexed.Literals[i];
                if (!ChinesePattern().IsMatch(literal.Text) ||
                    LineText(source, literal.Start).Contains(AllowMarker, StringComparison.Ordinal) ||
                    EnclosingCall(source, lexed.IsCode, literal.Start) == "Locale.T" ||
                    IsFollowedByEnglish(source, lexed.Literals, i))
                {
                    continue;
                }

                violations.Add($"{Relative(file)}:{LineOf(source, literal.Start)}: {LineText(source, literal.Start)}");
            }
        }

        Assert.True(scanned > 50, $"Only {scanned} C# files were scanned; is the source root right?");
        Assert.True(violations.Count == 0, "Chinese literals without English; move them to Tr or use Locale.T:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("""var a = Locale.T("中文", "Chinese");""", true)]
    [InlineData("var a = Locale.T(\n    $\"共 {n} 个\",\n    $\"{n} total\");", true)]
    [InlineData("""var a = new("中文", "Chinese");""", true)]
    [InlineData("""var a = (1.0, "秒", "second");""", true)]
    [InlineData("""var a = "中文"; // i18n-ok: reason""", true)]
    [InlineData("""// var a = "中文";""", true)]
    [InlineData("""/* "中文" */ var a = 1;""", true)]
    [InlineData("""var a = "中文";""", false)]
    [InlineData("""var a = $"{n} 个";""", false)]
    [InlineData("""var a = Show("中文", "另一个");""", false)]
    [InlineData("""var a = Locale.T("a", "b") + "中文";""", false)]
    [InlineData("""var a = $"{(ok ? "是" : "no")}";""", false)]
    [InlineData("""var a = @"引号""中文";""", false)]
    [InlineData("""var a = '"'; var b = "中文";""", false)]
    public void CSharpRule_AcceptsOnlyPairedLiterals(string source, bool accepted)
    {
        CSharpLexer.Result lexed = CSharpLexer.Lex(source);
        bool allAccepted = true;
        for (int i = 0; i < lexed.Literals.Count; i++)
        {
            CSharpLexer.Literal literal = lexed.Literals[i];
            if (ChinesePattern().IsMatch(literal.Text) &&
                !LineText(source, literal.Start).Contains(AllowMarker, StringComparison.Ordinal) &&
                EnclosingCall(source, lexed.IsCode, literal.Start) != "Locale.T" &&
                !IsFollowedByEnglish(source, lexed.Literals, i))
            {
                allAccepted = false;
            }
        }

        Assert.Equal(accepted, allAccepted);
    }

    /// <summary>The name before the innermost open parenthesis around <paramref name="position"/>, such as <c>Locale.T</c>.</summary>
    private static string? EnclosingCall(string source, bool[] isCode, int position)
    {
        int depth = 0;
        for (int i = position - 1; i >= 0; i--)
        {
            if (!isCode[i])
            {
                continue;
            }

            char c = source[i];
            if (c == ')')
            {
                depth++;
            }
            else if (c == '(')
            {
                if (depth == 0)
                {
                    int start = i;
                    while (start > 0 && (char.IsLetterOrDigit(source[start - 1]) || source[start - 1] is '_' or '.'))
                    {
                        start--;
                    }

                    return source[start..i];
                }

                depth--;
            }
            else if (depth == 0 && c is ';' or '{' or '}')
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Whether the next token after the literal is a comma and then a literal without Chinese.</summary>
    private static bool IsFollowedByEnglish(string source, IReadOnlyList<CSharpLexer.Literal> literals, int index)
    {
        CSharpLexer.Literal literal = literals[index];
        for (int i = index + 1; i < literals.Count; i++)
        {
            // Literals inside the holes of an interpolated string start before it ends; skip them.
            CSharpLexer.Literal next = literals[i];
            if (next.Start >= literal.End)
            {
                return source[literal.End..next.Start].Trim() == "," && !ChinesePattern().IsMatch(next.Text);
            }
        }

        return false;
    }

    private static IEnumerable<string> SourceFiles(string pattern)
    {
        string root = SourceRoot();
        return Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(static file =>
            {
                string[] parts = file.Split(Path.DirectorySeparatorChar);
                return !parts.Contains("obj", StringComparer.Ordinal) && !parts.Contains("bin", StringComparer.Ordinal);
            })
            .Order(StringComparer.Ordinal);
    }

    private static string SourceRoot([CallerFilePath] string path = "")
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "src"));
        Assert.True(Directory.Exists(root), $"Client sources not found at {root}.");
        return root;
    }

    private static string Relative(string file) => Path.GetRelativePath(SourceRoot(), file).Replace('\\', '/');

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    private static string LineText(string text, int index)
    {
        int start = text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        int end = text.IndexOf('\n', index);
        return text[start..(end < 0 ? text.Length : end)].Trim();
    }
}

/// <summary>
/// A small C# lexer for the guard: finds string and character literals (with the text of every part of
/// an interpolated string, holes excluded) and marks which characters are code rather than comments or
/// literals. Raw string literals are read whole, holes included; the client sources keep no Chinese in them.
/// </summary>
internal static class CSharpLexer
{
    /// <param name="Start">Index of the literal's first character, its <c>$</c> or <c>@</c> prefix included.</param>
    /// <param name="End">Index just after the closing quote.</param>
    internal readonly record struct Literal(int Start, int End, string Text);

    internal sealed record Result(IReadOnlyList<Literal> Literals, bool[] IsCode);

    public static Result Lex(string source)
    {
        var lexer = new Lexer(source);
        lexer.LexCode(0, stopAtBrace: false);
        return new Result([.. lexer.Literals.OrderBy(static l => l.Start)], lexer.IsCode);
    }

    private sealed class Lexer(string source)
    {
        public List<Literal> Literals { get; } = [];

        public bool[] IsCode { get; } = new bool[source.Length];

        private char At(int index) => index < source.Length ? source[index] : '\0';

        /// <summary>Reads code from <paramref name="i"/>; inside an interpolation hole, stops after its closing brace.</summary>
        public int LexCode(int i, bool stopAtBrace)
        {
            int depth = 0;
            while (i < source.Length)
            {
                char c = source[i];
                if (c == '/' && At(i + 1) == '/')
                {
                    int end = source.IndexOf('\n', i);
                    i = end < 0 ? source.Length : end;
                    continue;
                }

                if (c == '/' && At(i + 1) == '*')
                {
                    int end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? source.Length : end + 2;
                    continue;
                }

                if (c is '"' or '$' or '@' && TryStringStart(i, out int quote, out int dollars, out bool verbatim))
                {
                    i = LexString(i, quote, dollars, verbatim);
                    continue;
                }

                if (c == '\'')
                {
                    int j = i + 1;
                    while (j < source.Length && source[j] != '\'' && source[j] != '\n')
                    {
                        j += source[j] == '\\' ? 2 : 1;
                    }

                    Literals.Add(new Literal(i, Math.Min(j + 1, source.Length), source[(i + 1)..Math.Min(j, source.Length)]));
                    i = j + 1;
                    continue;
                }

                if (stopAtBrace)
                {
                    if (c == '{')
                    {
                        depth++;
                    }
                    else if (c == '}')
                    {
                        if (depth == 0)
                        {
                            return i + 1;
                        }

                        depth--;
                    }
                }

                IsCode[i] = true;
                i++;
            }

            return i;
        }

        private bool TryStringStart(int i, out int quote, out int dollars, out bool verbatim)
        {
            dollars = 0;
            verbatim = false;
            int j = i;
            while (At(j) is '$' or '@')
            {
                if (At(j) == '$')
                {
                    dollars++;
                }
                else
                {
                    verbatim = true;
                }

                j++;
            }

            quote = j;
            return At(j) == '"';
        }

        private int LexString(int start, int quote, int dollars, bool verbatim)
        {
            int quotes = 0;
            while (At(quote + quotes) == '"')
            {
                quotes++;
            }

            if (!verbatim && quotes >= 3)
            {
                string fence = new('"', quotes);
                int close = source.IndexOf(fence, quote + quotes, StringComparison.Ordinal);
                int contentEnd = close < 0 ? source.Length : close;
                int end = close < 0 ? source.Length : close + quotes;
                Literals.Add(new Literal(start, end, source[(quote + quotes)..contentEnd]));
                return end;
            }

            if (!verbatim && quotes == 2)
            {
                Literals.Add(new Literal(start, quote + 2, string.Empty));
                return quote + 2;
            }

            var text = new StringBuilder();
            int i = quote + 1;
            while (i < source.Length)
            {
                char c = source[i];
                if (verbatim && c == '"' && At(i + 1) == '"')
                {
                    text.Append('"');
                    i += 2;
                }
                else if (!verbatim && c == '\\')
                {
                    text.Append(c).Append(At(i + 1));
                    i += 2;
                }
                else if (c == '"')
                {
                    Literals.Add(new Literal(start, i + 1, text.ToString()));
                    return i + 1;
                }
                else if (dollars > 0 && c == '{' && At(i + 1) == '{')
                {
                    text.Append('{');
                    i += 2;
                }
                else if (dollars > 0 && c == '{')
                {
                    // A hole is code; strings inside it are literals of their own.
                    text.Append(' ');
                    i = LexCode(i + 1, stopAtBrace: true);
                }
                else
                {
                    text.Append(c);
                    i++;
                }
            }

            Literals.Add(new Literal(start, source.Length, text.ToString()));
            return source.Length;
        }
    }
}
