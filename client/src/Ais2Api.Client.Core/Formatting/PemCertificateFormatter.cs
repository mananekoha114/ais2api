// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;

namespace Ais2Api.Client.Core.Formatting;

/// <summary>
/// Deterministic, reflection-free RFC 7468 PEM certificate bundle formatter (64-column Base64 with LF line endings).
/// Used by Android CA bundle export (<c>AndroidCAStore</c> -&gt; <c>cacerts.pem</c>) and unit tests.
/// </summary>
public static class PemCertificateFormatter
{
    public const int LineWidth = 64;
    private const string BeginMarker = "-----BEGIN CERTIFICATE-----";
    private const string EndMarker = "-----END CERTIFICATE-----";

    public static string FormatPemBundle(IEnumerable<ReadOnlyMemory<byte>> derCerts)
    {
        ArgumentNullException.ThrowIfNull(derCerts);

        var sb = new StringBuilder();
        foreach (ReadOnlyMemory<byte> der in derCerts)
        {
            if (der.IsEmpty)
            {
                continue;
            }

            AppendCertificate(sb, der.Span);
        }

        return sb.ToString();
    }

    public static string FormatCertificate(ReadOnlySpan<byte> der)
    {
        if (der.IsEmpty)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        AppendCertificate(sb, der);
        return sb.ToString();
    }

    private static void AppendCertificate(StringBuilder sb, ReadOnlySpan<byte> der)
    {
        string base64 = Convert.ToBase64String(der);
        sb.Append(BeginMarker).Append('\n');
        for (int offset = 0; offset < base64.Length; offset += LineWidth)
        {
            int count = Math.Min(LineWidth, base64.Length - offset);
            sb.Append(base64, offset, count).Append('\n');
        }

        sb.Append(EndMarker).Append('\n');
    }
}
