// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ais2Api.Client.Core.Diagnostics;

/// <summary>
/// Exports journal JSONL or raw log lines with privacy redaction: reuses <see cref="DiagnosticsRedactor"/>
/// for emails, cookies, keys, IPs, URLs and local paths, and deterministically maps account IDs to
/// <c>account-N</c> and request IDs to <c>rN</c> within a single export so traces remain correlatable.
/// </summary>
public static partial class LogRedactionExporter
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly HashSet<string> AccountKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "account_id",
        "account",
    };

    private static readonly HashSet<string> RequestKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "request_id",
        "request",
    };

    private static readonly HashSet<string> EmailKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "email",
        "user_email",
    };

    private static readonly HashSet<string> SafeCookieConfigKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "cookie_import_max_accounts",
        "cookie_import_timeout_seconds",
    };

    private static readonly HashSet<string> SecretKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "cookie",
        "cookies",
        "authorization",
        "proxy-authorization",
        "proxy_authorization",
        "api_key",
        "apikey",
        "x-api-key",
        "x-goog-api-key",
        "x-cookie-import-key",
        "admin_key",
        "cookie_import_key",
        "access_token",
        "accesstoken",
        "refresh_token",
        "refreshtoken",
        "token",
        "password",
        "passphrase",
        "secret",
        "thoughtsignature",
        "thought_signature",
    };

    private static readonly string[] SecretKeyFragments =
    [
        "password",
        "passphrase",
        "secret",
        "cookie",
        "authorization",
        "api_key",
        "api-key",
        "apikey",
        "admin_key",
        "admin-key",
        "thoughtsignature",
        "thought_signature",
    ];

    internal static bool IsSecretPropertyName(string propertyName)
    {
        if (string.IsNullOrEmpty(propertyName) || SafeCookieConfigKeys.Contains(propertyName))
        {
            return false;
        }

        if (SecretKeys.Contains(propertyName))
        {
            return true;
        }

        string lower = propertyName.ToLowerInvariant();
        if (lower.EndsWith("_token", StringComparison.Ordinal) || lower.EndsWith("-token", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (string fragment in SecretKeyFragments)
        {
            if (lower.Contains(fragment, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Redacts <paramref name="lines"/> and joins them with LF line endings.
    /// </summary>
    public static string RedactToString(
        IEnumerable<string> lines,
        bool isJsonLines,
        DiagnosticsRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        DiagnosticsRedactor effectiveRedactor = redactor ?? DiagnosticsRedactor.Default;
        var accounts = new Dictionary<string, string>(StringComparer.Ordinal);
        var requests = new Dictionary<string, string>(StringComparer.Ordinal);
        var sb = new StringBuilder();

        foreach (string line in lines)
        {
            string redacted = isJsonLines
                ? RedactJsonLine(line, effectiveRedactor, accounts, requests)
                : RedactRawLine(line, effectiveRedactor, accounts);
            sb.Append(redacted).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Redacts <paramref name="lines"/> into UTF-8 bytes (without BOM) with LF line endings.
    /// </summary>
    public static byte[] RedactToUtf8Bytes(
        IEnumerable<string> lines,
        bool isJsonLines,
        DiagnosticsRedactor? redactor = null) =>
        Encoding.UTF8.GetBytes(RedactToString(lines, isJsonLines, redactor));

    private static string RedactJsonLine(
        string line,
        DiagnosticsRedactor redactor,
        Dictionary<string, string> accounts,
        Dictionary<string, string> requests)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return RedactRawLine(line, redactor, accounts);
            }

            var buffer = new ArrayBufferWriter<byte>(Math.Max(128, line.Length));
            using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            {
                WriteRedactedElement(writer, doc.RootElement, propertyName: null, redactor, accounts, requests);
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        catch (JsonException)
        {
            return RedactRawLine(line, redactor, accounts);
        }
    }

    private static void WriteRedactedElement(
        Utf8JsonWriter writer,
        JsonElement element,
        string? propertyName,
        DiagnosticsRedactor redactor,
        Dictionary<string, string> accounts,
        Dictionary<string, string> requests)
    {
        if (!string.IsNullOrEmpty(propertyName) && IsSecretPropertyName(propertyName))
        {
            writer.WriteStringValue("<redacted>");
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty prop in element.EnumerateObject())
                {
                    writer.WritePropertyName(prop.Name);
                    WriteRedactedElement(writer, prop.Value, prop.Name, redactor, accounts, requests);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    WriteRedactedElement(writer, item, propertyName: null, redactor, accounts, requests);
                }

                writer.WriteEndArray();
                break;

            case JsonValueKind.String:
                string raw = element.GetString() ?? string.Empty;
                writer.WriteStringValue(RedactPropertyString(propertyName, raw, redactor, accounts, requests));
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static string RedactPropertyString(
        string? propertyName,
        string value,
        DiagnosticsRedactor redactor,
        Dictionary<string, string> accounts,
        Dictionary<string, string> requests)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        if (!string.IsNullOrEmpty(propertyName))
        {
            if (AccountKeys.Contains(propertyName))
            {
                return MapAccount(value, accounts);
            }

            if (RequestKeys.Contains(propertyName))
            {
                return MapRequest(value, requests);
            }

            if (EmailKeys.Contains(propertyName))
            {
                return "<email>";
            }

            if (IsSecretPropertyName(propertyName))
            {
                return "<redacted>";
            }
        }

        return RedactRawLine(value, redactor, accounts);
    }

    private static string RedactRawLine(
        string line,
        DiagnosticsRedactor redactor,
        Dictionary<string, string> accounts)
    {
        if (string.IsNullOrEmpty(line))
        {
            return string.Empty;
        }

        string withAccounts = EmbeddedAccountIdRegex().Replace(line, m => MapAccount(m.Value, accounts));
        return redactor.Scrub(withAccounts);
    }

    private static string MapAccount(string raw, Dictionary<string, string> accounts)
    {
        if (AlreadyAnonymizedAccountRegex().IsMatch(raw))
        {
            return raw;
        }

        if (!accounts.TryGetValue(raw, out string? mapped))
        {
            mapped = string.Concat("account-", (accounts.Count + 1).ToString(CultureInfo.InvariantCulture));
            accounts[raw] = mapped;
        }

        return mapped;
    }

    private static string MapRequest(string raw, Dictionary<string, string> requests)
    {
        if (AlreadyAnonymizedRequestRegex().IsMatch(raw))
        {
            return raw;
        }

        if (!requests.TryGetValue(raw, out string? mapped))
        {
            mapped = string.Concat("r", (requests.Count + 1).ToString(CultureInfo.InvariantCulture));
            requests[raw] = mapped;
        }

        return mapped;
    }

    [GeneratedRegex(@"\bacc_[0-9a-fA-F]{6,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex EmbeddedAccountIdRegex();

    [GeneratedRegex(@"^account-\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex AlreadyAnonymizedAccountRegex();

    [GeneratedRegex(@"^r\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex AlreadyAnonymizedRequestRegex();
}
