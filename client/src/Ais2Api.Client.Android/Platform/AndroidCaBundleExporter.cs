// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text;
using Ais2Api.Client.Core.Formatting;
using Android.OS;
using Java.Security;
using Java.Util;
using SysEnvironment = System.Environment;
using X509Cert = Java.Security.Cert.X509Certificate;

namespace Ais2Api.Client.Android.Platform;

/// <summary>
/// Exports trusted root certificates from Android's <c>AndroidCAStore</c> into a PEM bundle
/// (<c>&lt;FilesDir&gt;/cacerts.pem</c>, mode <c>0600</c>) for the embedded native gateway
/// via <c>AIS2API_CA_BUNDLE</c> and <c>SSL_CERT_FILE</c>.
/// </summary>
public static class AndroidCaBundleExporter
{
    private static readonly TimeSpan MaxCacheAge = TimeSpan.FromHours(24);
    private static readonly string[] WatchedCertDirectories =
    [
        "/system/etc/security/cacerts",
        "/apex/com.android.conscrypt/cacerts",
        "/data/misc/user/0/cacerts-added",
    ];

    private static readonly object SyncLock = new();
    private static string? _cachedPath;
    private static string? _cachedFingerprint;
    private static DateTimeOffset _cachedExportedAtUtc;

    public static string EnsureExported(string targetPemPath, bool forceRefresh = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPemPath);

        lock (SyncLock)
        {
            string? parentDir = Path.GetDirectoryName(targetPemPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            string currentFingerprint = ComputeStoreFingerprint();

            if (!forceRefresh && IsExistingBundleFresh(targetPemPath, currentFingerprint, nowUtc))
            {
                return targetPemPath;
            }

            List<ReadOnlyMemory<byte>> derCerts = ReadSystemRootCertificates();
            if (derCerts.Count == 0 && File.Exists(targetPemPath))
            {
                return targetPemPath;
            }

            string pem = PemCertificateFormatter.FormatPemBundle(derCerts);
            byte[] utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(pem);

            WriteAtomic0600(targetPemPath, utf8);
            TryWriteMetadataSidecar(targetPemPath, currentFingerprint, nowUtc);

            _cachedPath = targetPemPath;
            _cachedFingerprint = currentFingerprint;
            _cachedExportedAtUtc = nowUtc;
            return targetPemPath;
        }
    }

    private static bool IsExistingBundleFresh(string targetPemPath, string currentFingerprint, DateTimeOffset nowUtc)
    {
        try
        {
            var info = new FileInfo(targetPemPath);
            if (!info.Exists || info.Length == 0)
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        if (string.Equals(_cachedPath, targetPemPath, StringComparison.Ordinal) &&
            string.Equals(_cachedFingerprint, currentFingerprint, StringComparison.Ordinal) &&
            nowUtc >= _cachedExportedAtUtc &&
            nowUtc - _cachedExportedAtUtc < MaxCacheAge)
        {
            return true;
        }

        string metaPath = GetMetadataPath(targetPemPath);
        if (!TryReadMetadataSidecar(metaPath, out string? savedFingerprint, out DateTimeOffset exportedAtUtc))
        {
            return false;
        }

        if (!string.Equals(savedFingerprint, currentFingerprint, StringComparison.Ordinal) ||
            nowUtc < exportedAtUtc ||
            nowUtc - exportedAtUtc >= MaxCacheAge)
        {
            return false;
        }

        _cachedPath = targetPemPath;
        _cachedFingerprint = currentFingerprint;
        _cachedExportedAtUtc = exportedAtUtc;
        return true;
    }

    private static string ComputeStoreFingerprint()
    {
        var sb = new StringBuilder(128);
        sb.Append("patch=").Append(Build.VERSION.SecurityPatch ?? string.Empty);
        foreach (string dir in WatchedCertDirectories)
        {
            sb.Append('|').Append(dir).Append('=');
            try
            {
                if (Directory.Exists(dir))
                {
                    sb.Append(Directory.GetLastWriteTimeUtc(dir).Ticks.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append("missing");
                }
            }
            catch
            {
                sb.Append("err");
            }
        }

        return sb.ToString();
    }

    private static string GetMetadataPath(string targetPemPath) => $"{targetPemPath}.meta";

    private static bool TryReadMetadataSidecar(
        string metaPath,
        out string? fingerprint,
        out DateTimeOffset exportedAtUtc)
    {
        fingerprint = null;
        exportedAtUtc = default;
        try
        {
            if (!File.Exists(metaPath))
            {
                return false;
            }

            string[] lines = File.ReadAllLines(metaPath, Encoding.UTF8);
            if (lines.Length < 2)
            {
                return false;
            }

            if (!long.TryParse(lines[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks) ||
                ticks <= 0)
            {
                return false;
            }

            exportedAtUtc = new DateTimeOffset(ticks, TimeSpan.Zero);
            fingerprint = lines[1].Trim();
            return !string.IsNullOrEmpty(fingerprint);
        }
        catch
        {
            return false;
        }
    }

    private static void TryWriteMetadataSidecar(string targetPemPath, string fingerprint, DateTimeOffset exportedAtUtc)
    {
        try
        {
            string payload = $"{exportedAtUtc.UtcTicks.ToString(CultureInfo.InvariantCulture)}\n{fingerprint}\n";
            byte[] utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(payload);
            WriteAtomic0600(GetMetadataPath(targetPemPath), utf8);
        }
        catch
        {
            // Sidecar metadata is an optimization; ignore write errors.
        }
    }

    private static void WriteAtomic0600(string targetPath, byte[] bytes)
    {
        string tempPath = $"{targetPath}.tmp.{SysEnvironment.ProcessId}.{Guid.NewGuid():N}";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            };
            using (var fs = new FileStream(tempPath, options))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: false);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            File.SetUnixFileMode(targetPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore best-effort temporary file cleanup errors.
            }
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
