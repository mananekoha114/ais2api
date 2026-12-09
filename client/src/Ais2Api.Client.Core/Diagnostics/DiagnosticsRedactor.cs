// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.RegularExpressions;

namespace Ais2Api.Client.Core.Diagnostics;

/// <summary>
/// Masks what a bug report must not carry in free text: cookies, keys and tokens, emails, account ids,
/// hosts and IP addresses, account indexes in Google URLs, and the user's home folder, name and computer
/// name. Pattern based and best effort, for text with no structure to allowlist: exception messages,
/// process output and log lines. Structured data should be allowlisted instead.
/// </summary>
public sealed partial class DiagnosticsRedactor
{
    /// <summary>The longest line kept; longer ones are cut and end with an ellipsis.</summary>
    public const int MaxLineLength = 512;

    private static readonly string[] KeptHostSuffixes =
    [
        "google.com", "googleapis.com", "gstatic.com", "googleusercontent.com", "github.com", "mozilla.org",
    ];

    private readonly Regex? _localNames;
    private readonly Regex? _knownHosts;

    /// <summary>A redactor that also replaces this machine's user name, computer name and home folder.</summary>
    public static DiagnosticsRedactor Default { get; } = new(
        SafeRead(() => Environment.UserName),
        SafeRead(() => Environment.MachineName),
        SafeRead(() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

    /// <summary>
    /// Creates a redactor that also replaces the given local names wherever they appear. Names shorter than
    /// four characters are ignored, so a short user name doesn't mangle ordinary words.
    /// </summary>
    public DiagnosticsRedactor(string? userName = null, string? machineName = null, string? homeDirectory = null)
    {
        var alternatives = new List<string>();
        if (!string.IsNullOrWhiteSpace(homeDirectory) && homeDirectory.Length >= 4)
        {
            // As written, JSON-escaped and with forward slashes.
            string trimmed = homeDirectory.TrimEnd('\\', '/');
            alternatives.Add(Regex.Escape(trimmed));
            alternatives.Add(Regex.Escape(trimmed.Replace("\\", "\\\\", StringComparison.Ordinal)));
            alternatives.Add(Regex.Escape(trimmed.Replace('\\', '/')));
        }

        foreach (string? name in new[] { userName, machineName })
        {
            if (!string.IsNullOrWhiteSpace(name) && name.Trim().Length >= 4)
            {
                alternatives.Add(Regex.Escape(name.Trim()));
            }
        }

        if (alternatives.Count > 0)
        {
            // Longest first, so a home folder is replaced before the user name inside it.
            alternatives.Sort((a, b) => b.Length.CompareTo(a.Length));
            _localNames = new Regex(
                $"(?<![A-Za-z0-9])(?:{string.Join('|', alternatives.Distinct(StringComparer.Ordinal))})(?![A-Za-z0-9])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }

    private DiagnosticsRedactor(Regex? localNames, Regex? knownHosts)
    {
        _localNames = localNames;
        _knownHosts = knownHosts;
    }

    /// <summary>
    /// A copy that also replaces these host names wherever they appear, even without a scheme, for
    /// example in "TLS failed for gateway.example.net". For hosts the client knows, such as its saved
    /// remote gateways; loopback and kept hosts and names shorter than four characters are ignored.
    /// </summary>
    public DiagnosticsRedactor WithHosts(IEnumerable<string?> hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        string[] names = hosts
            .Select(static h => h?.Trim().Trim('[', ']').TrimEnd('.') ?? string.Empty)
            .Where(static h => h.Length >= 4 && !KeepHost(h))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(static h => h.Length)
            .Select(static h => Regex.Escape(h))
            .ToArray();
        Regex? known = names.Length == 0
            ? _knownHosts
            : new Regex(
                $"(?<![A-Za-z0-9.-])(?:{string.Join('|', names)})(?![A-Za-z0-9-])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return new DiagnosticsRedactor(_localNames, known);
    }

    /// <summary>Masks one piece of text; null stays empty.</summary>
    public string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string result = text;
        if (_localNames is not null)
        {
            result = _localNames.Replace(result, static m => LooksLikePath(m.Value) ? "~" : "<local>");
        }

        result = CookiePairRegex().Replace(result, static m => m.Groups["name"].Value + "=***");
        result = AuthorizationRegex().Replace(result, static m => m.Groups["scheme"].Value + " ***");
        result = SapisidHashRegex().Replace(result, static m => m.Groups["scheme"].Value + " ***");
        result = SecretHeaderRegex().Replace(result, static m => m.Groups["key"].Value + m.Groups["sep"].Value + "***");
        result = QuerySecretRegex().Replace(result, static m => m.Groups["prefix"].Value + "***");
        result = SecretKeyRegex().Replace(result, static m => m.Groups["prefix"].Value + "***");
        result = SecretAssignmentRegex().Replace(result, static m => m.Groups["key"].Value + m.Groups["sep"].Value + "***");
        result = ProxyCredsRegex().Replace(result, static m => m.Groups["scheme"].Value + "***@");
        result = UrlRegex().Replace(result, ScrubUrl);
        result = EmailRegex().Replace(result, "<email>");
        if (_knownHosts is not null)
        {
            result = _knownHosts.Replace(result, "<host>");
        }

        result = AccountIdRegex().Replace(result, "<account>");
        result = AccountIndexRegex().Replace(result, "/u/<n>");
        result = WindowsHomeRegex().Replace(result, "~");
        result = UnixHomeRegex().Replace(result, "~");
        result = AndroidAppDataRegex().Replace(result, "<app-data>");
        result = Ipv4Regex().Replace(result, static m => KeepIpv4(m.Value) ? m.Value : "<ip>");
        result = Ipv6Regex().Replace(result, static m => m.Value == "::1" ? m.Value : "<ip>");
        result = JwtRegex().Replace(result, "<token>");
        result = Base64TokenRegex().Replace(result, "<token>");
        result = LongTokenRegex().Replace(result, "<token>");
        return result;
    }

    /// <summary>Masks one line and cuts it to <see cref="MaxLineLength"/> characters.</summary>
    public string ScrubLine(string? line, int maxLength = MaxLineLength)
    {
        string scrubbed = Scrub(line?.ReplaceLineEndings(" "));
        return scrubbed.Length <= maxLength ? scrubbed : string.Concat(scrubbed.AsSpan(0, Math.Max(0, maxLength - 1)), "…");
    }

    /// <summary>Masks each line; see <see cref="ScrubLine"/>.</summary>
    public IReadOnlyList<string> ScrubLines(IEnumerable<string> lines, int maxLength = MaxLineLength) =>
        lines.Select(line => ScrubLine(line, maxLength)).ToList();

    /// <summary>Masks multi-line text such as a stack trace, keeping its lines.</summary>
    public string ScrubMultiline(string? text, int maxLineLength = 4 * MaxLineLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            builder.Append(ScrubLine(line, maxLineLength)).Append('\n');
        }

        return builder.ToString().TrimEnd('\n');
    }

    private static string ScrubUrl(Match match)
    {
        string scheme = match.Groups["scheme"].Value;
        string authority = match.Groups["authority"].Value;
        string path = match.Groups["path"].Value;

        string userInfo = string.Empty;
        int at = authority.LastIndexOf('@');
        if (at >= 0)
        {
            userInfo = "***@";
            authority = authority[(at + 1)..];
        }

        string host = authority;
        string port = string.Empty;
        if (host.StartsWith('['))
        {
            int close = host.IndexOf(']');
            if (close > 0)
            {
                port = host[(close + 1)..];
                host = host[..(close + 1)];
            }
        }
        else
        {
            int colon = host.LastIndexOf(':');
            if (colon >= 0 && host.IndexOf(':') == colon)
            {
                port = host[colon..];
                host = host[..colon];
            }
        }

        string keptHost = KeepHost(host) ? host : "<host>";
        string query = match.Groups["query"].Success || match.Groups["fragment"].Success ? "?…" : string.Empty;
        return $"{scheme}://{userInfo}{keptHost}{port}{path}{query}";
    }

    private static bool KeepHost(string host)
    {
        string bare = host.Trim('[', ']').TrimEnd('.');
        if (bare.Length == 0 ||
            bare.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            bare == "::1" || bare == "0.0.0.0" || bare.StartsWith("127.", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (string suffix in KeptHostSuffixes)
        {
            if (bare.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
                bare.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool KeepIpv4(string address) =>
        address.StartsWith("127.", StringComparison.Ordinal) || address == "0.0.0.0";

    private static bool LooksLikePath(string value) => value.Contains('\\') || value.Contains('/');

    private static string? SafeRead(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    // Google session cookies and any __Secure-/__Host- cookie, as name=value.
    [GeneratedRegex(@"(?<![A-Za-z0-9_-])(?<name>SAPISID|APISID|HSID|SSID|SID|NID|SIDCC|OSID|LSID|AEC|__Secure-[A-Za-z0-9_-]+|__Host-[A-Za-z0-9_-]+)=(?<value>[^;\s""',&]+)", RegexOptions.CultureInvariant)]
    private static partial Regex CookiePairRegex();

    [GeneratedRegex(@"(?<scheme>\b(?:Bearer|Basic))\s+[A-Za-z0-9._~+/=-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthorizationRegex();

    [GeneratedRegex(@"(?<scheme>\b(?:SAPISID|SAPISID1P|SAPISID3P)HASH)\s+[A-Za-z0-9._~+/=:-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SapisidHashRegex();

    [GeneratedRegex(@"(?<key>\b(?:x-goog-api-key|x-api-key|x-cookie-import-key|proxy-authorization)\b)(?<sep>[""']?\s*[:=]\s*[""']?)(?<value>[^\s""',;&\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretHeaderRegex();

    [GeneratedRegex(@"(?<prefix>[?&](?:key|api[_-]?key|access[_-]?token|token)=)(?<value>[^&\s""'#<>]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuerySecretRegex();

    [GeneratedRegex(@"(?<scheme>\b(?:https?|socks4a?|socks5h?)://)(?<creds>[^\s/@""'<>]+)@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProxyCredsRegex();

    // OpenAI-style keys (including the gateway's sk-ais2api-...) and Google API keys.
    [GeneratedRegex(@"(?<prefix>\bsk-|\bAIza)[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex SecretKeyRegex();

    [GeneratedRegex(@"(?<key>\b(?:api[_-]?key|admin[_-]?key|cookie[_-]?import[_-]?key|access[_-]?token|refresh[_-]?token|token|password|passphrase|secret)\b)(?<sep>[""']?\s*[:=]\s*[""']?)(?<value>[^\s""',;&]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretAssignmentRegex();

    [GeneratedRegex(@"\b(?<scheme>[A-Za-z][A-Za-z0-9+.-]{1,15})://(?<authority>[^\s/?#""'<>]*)(?<path>[^\s?#""'<>]*)(?<query>\?[^\s#""'<>]*)?(?<fragment>#[^\s""'<>]*)?", RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\bacc_[0-9a-fA-F]{6,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex AccountIdRegex();

    [GeneratedRegex(@"/u/\d+(?=/|\b)", RegexOptions.CultureInvariant)]
    private static partial Regex AccountIndexRegex();

    // C:\Users\<name>, C:/Users/<name> and JSON-escaped C:\\Users\\<name>; a name may hold spaces.
    [GeneratedRegex(@"\b[A-Za-z]:(?:\\{1,2}|/)(?:Users|Documents and Settings)(?:\\{1,2}|/)[^\\/""'<>|:*?\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsHomeRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9._-])/(?:home|Users)/[^/\s""'<>:]+|(?<![A-Za-z0-9._-])/root(?=/|\b)", RegexOptions.CultureInvariant)]
    private static partial Regex UnixHomeRegex();

    [GeneratedRegex(@"/data/(?:data|user/\d+)/[A-Za-z0-9._]+|/storage/emulated/\d+", RegexOptions.CultureInvariant)]
    private static partial Regex AndroidAppDataRegex();

    // A run after a letter or slash is a version (v1.2.3.4, Firefox/158.0.1.41), not an address.
    [GeneratedRegex(@"(?<![\d./A-Za-z])(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?:\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)){3}(?![\d.])", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4Regex();

    // Five or more groups (times such as 12:34:56 have three), or a :: form with two or more groups.
    [GeneratedRegex(@"(?<![0-9A-Fa-f:])(?:(?:[0-9A-Fa-f]{1,4}:){4,7}[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:)+:(?:[0-9A-Fa-f]{1,4}:)*[0-9A-Fa-f]{1,4}|::1)(?![0-9A-Fa-f:])", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv6Regex();

    // JWTs (three base64url segments separated by dots) and other long 3-segment dotted tokens.
    [GeneratedRegex(@"(?<![A-Za-z0-9_.-])(?:eyJ[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{6,}|(?=[A-Za-z0-9_.-]*\d)[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,})(?![A-Za-z0-9_.-])", RegexOptions.CultureInvariant)]
    private static partial Regex JwtRegex();

    // Base64-encoded secrets containing '+', '/', or '=' padding without matching Unix file paths.
    [GeneratedRegex(@"(?<![A-Za-z0-9_+/=.-])(?:(?=[A-Za-z0-9+/]*[A-Z])(?=[A-Za-z0-9+/]*[a-z])(?=[A-Za-z0-9+/]*\d)(?=[A-Za-z0-9+/]*[+/])[A-Za-z0-9+/]{32,}={0,2}|(?=[A-Za-z0-9+/]*\d)[A-Za-z0-9+/]{31,}={1,2})(?![A-Za-z0-9_+/=.-])", RegexOptions.CultureInvariant)]
    private static partial Regex Base64TokenRegex();

    // Long random-looking runs with a digit: keys, tokens, signatures and blobs.
    [GeneratedRegex(@"(?<![A-Za-z0-9_-])(?=[A-Za-z0-9_-]*\d)[A-Za-z0-9_-]{32,}(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant)]
    private static partial Regex LongTokenRegex();
}
