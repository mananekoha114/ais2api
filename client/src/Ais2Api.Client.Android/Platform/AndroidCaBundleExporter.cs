// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Ais2Api.Client.Core.Formatting;
using Java.Security;
using Java.Util;
using X509Cert = Java.Security.Cert.X509Certificate;

namespace Ais2Api.Client.Android.Platform;

/// <summary>
/// Exports trusted root certificates from Android's <c>AndroidCAStore</c> into a PEM bundle
/// (<c>&lt;FilesDir&gt;/cacerts.pem</c>, mode <c>0600</c>) for the embedded native gateway
/// via <c>AIS2API_CA_BUNDLE</c> and <c>SSL_CERT_FILE</c>.
/// </summary>
public static class AndroidCaBundleExporter
{
    private static readonly object SyncLock = new();

    public static string EnsureExported(string targetPemPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPemPath);

        lock (SyncLock)
        {
            string? parentDir = Path.GetDirectoryName(targetPemPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            List<ReadOnlyMemory<byte>> derCerts = ReadSystemRootCertificates();
            if (derCerts.Count == 0 && File.Exists(targetPemPath))
            {
                return targetPemPath;
            }

            string pem = PemCertificateFormatter.FormatPemBundle(derCerts);
            byte[] utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(pem);

            string tempPath = $"{targetPemPath}.tmp.{Environment.ProcessId}";
            File.WriteAllBytes(tempPath, utf8);
            File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tempPath, targetPemPath, overwrite: true);
            File.SetUnixFileMode(targetPemPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return targetPemPath;
        }
    }

    private static List<ReadOnlyMemory<byte>> ReadSystemRootCertificates()
    {
        var results = new List<ReadOnlyMemory<byte>>();
        KeyStore? keyStore = KeyStore.GetInstance("AndroidCAStore");
        if (keyStore is null)
        {
            return results;
        }

        keyStore.Load(null, null);
        IEnumeration? aliasesEnum = keyStore.Aliases();
        if (aliasesEnum is null)
        {
            return results;
        }

        var aliases = new List<string>();
        while (aliasesEnum.HasMoreElements)
        {
            if (aliasesEnum.NextElement()?.ToString() is { Length: > 0 } alias)
            {
                aliases.Add(alias);
            }
        }

        aliases.Sort(StringComparer.Ordinal);
        foreach (string alias in aliases)
        {
            try
            {
                if (keyStore.GetCertificate(alias) is X509Cert cert)
                {
                    byte[]? encoded = cert.GetEncoded();
                    if (encoded is { Length: > 0 })
                    {
                        results.Add(encoded);
                    }
                }
            }
            catch
            {
                // Skip malformed individual certificate entries without aborting the bundle export.
            }
        }

        return results;
    }
}
