// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Abstractions;
using Android.Content.Res;
using AndroidContext = Android.Content.Context;

namespace Ais2Api.Client.Android.Platform;

/// <summary>
/// Android all-in-one path resolver mapping <c>NativeLibraryDir</c> (<c>libais2api_exec.so</c>)
/// and app-private <c>FilesDir</c> (<c>config.json</c>, <c>data/acp.sock</c>, <c>client/</c>, <c>notices/</c>).
/// </summary>
public sealed class AndroidPlatformPaths : IPlatformPaths
{
    private readonly string _filesDir;
    private readonly PlatformPaths _resolved;

    public AndroidPlatformPaths(AndroidContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        string nativeLibDir = context.ApplicationInfo?.NativeLibraryDir
            ?? throw new InvalidOperationException("Android ApplicationInfo.NativeLibraryDir is unavailable.");
        string filesDir = context.FilesDir?.AbsolutePath
            ?? throw new InvalidOperationException("Android Context.FilesDir is unavailable.");

        _filesDir = filesDir;
        _resolved = PathResolutionRules.ResolveAndroidLayout(nativeLibDir, filesDir);
    }

    public bool SupportsLocalGatewayHost => true;

    public string FilesDir => _filesDir;

    public string CaBundleFile => Path.Combine(_filesDir, "cacerts.pem");

    public string NoticesRootDir => Path.Combine(_filesDir, "notices");

    public PlatformPaths Resolve() => _resolved;

    public string? FindServiceExecutable(string? explicitOverride = null) =>
        PathResolutionRules.FindServiceExecutable(
            _resolved.AppDir,
            explicitOverride,
            PathResolutionRules.AndroidNativeExecutableName);

    public string? FindBundledNoticesDirectory() =>
        PathResolutionRules.FindBundledNoticesDirectory(NoticesRootDir);

    /// <summary>
    /// Extracts bundled license and MPL-2.0 source offer assets from APK <c>assets/notices/</c>
    /// into app-private <c>&lt;FilesDir&gt;/notices/</c> so the UI and offline viewer can read them.
    /// </summary>
    public void ExtractBundledNotices(AssetManager? assets)
    {
        if (assets is null)
        {
            return;
        }

        try
        {
            CopyAssetTree(assets, "notices", NoticesRootDir);
        }
        catch
        {
            // Non-fatal: notices extraction will be retried on next launch.
        }
    }

    private static void CopyAssetTree(AssetManager assets, string assetPath, string destinationPath)
    {
        string[]? children = assets.List(assetPath);
        if (children is null || children.Length == 0)
        {
            CopyAssetFile(assets, assetPath, destinationPath);
            return;
        }

        Directory.CreateDirectory(destinationPath);
        foreach (string child in children)
        {
            if (string.IsNullOrWhiteSpace(child))
            {
                continue;
            }

            string childAssetPath = $"{assetPath}/{child}";
            string childDestPath = Path.Combine(destinationPath, child);
            CopyAssetTree(assets, childAssetPath, childDestPath);
        }
    }

    private static void CopyAssetFile(AssetManager assets, string assetPath, string destinationFile)
    {
        string? parentDir = Path.GetDirectoryName(destinationFile);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        using Stream input = assets.Open(assetPath);
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        byte[] bytes = buffer.ToArray();

        if (File.Exists(destinationFile))
        {
            var existingInfo = new FileInfo(destinationFile);
            if (existingInfo.Length == bytes.Length)
            {
                return;
            }
        }

        string tempPath = $"{destinationFile}.tmp.{Environment.ProcessId}";
        File.WriteAllBytes(tempPath, bytes);
        File.Move(tempPath, destinationFile, overwrite: true);
    }
}
