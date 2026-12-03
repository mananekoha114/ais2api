// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.Versioning;
using Ais2Api.Client.Desktop.Platform.Linux;
using Ais2Api.Client.Desktop.Platform.MacOs;
using Ais2Api.Client.Desktop.Platform.Windows;
using Xunit;

namespace Ais2Api.Client.Desktop.Tests;

public sealed class PlatformNotificationAndWin32Tests
{
    // Minimal valid 1x1 RGBA PNG (67 bytes) for deterministic HICON decoding without external files.
    private static readonly byte[] MinimalValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    [SupportedOSPlatform("windows")]
    public void NotifyIconDataW_HasExactWin32X64SizeAndFieldOffsets()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (IntPtr.Size == 8)
        {
            Assert.Equal(976, Win32TrayIcon.GetNotifyIconDataWSize());

            Win32TrayIcon.NotifyIconDataWOffsets offsets = Win32TrayIcon.GetNotifyIconDataWOffsets();
            Assert.Equal(0, offsets.CbSize);
            Assert.Equal(8, offsets.HWnd);
            Assert.Equal(16, offsets.UId);
            Assert.Equal(20, offsets.UFlags);
            Assert.Equal(24, offsets.UCallbackMessage);
            Assert.Equal(32, offsets.HIcon);
            Assert.Equal(40, offsets.SzTip);
            Assert.Equal(296, offsets.DwState);
            Assert.Equal(300, offsets.DwStateMask);
            Assert.Equal(304, offsets.SzInfo);
            Assert.Equal(816, offsets.UTimeoutOrVersion);
            Assert.Equal(820, offsets.SzInfoTitle);
            Assert.Equal(948, offsets.DwInfoFlags);
            Assert.Equal(952, offsets.GuidItem);
            Assert.Equal(968, offsets.HBalloonIcon);
        }
        else
        {
            Assert.True(Win32TrayIcon.GetNotifyIconDataWSize() > 0);
        }
    }

    [Theory]
    [InlineData(64, 63)]
    [InlineData(128, 127)]
    [InlineData(256, 255)]
    [SupportedOSPlatform("windows")]
    public void CopyUtf16Truncated_HandlesCjkAndEmojiSurrogatePairsAtExactBoundaries(int bufferLength, int maxChars)
    {
        // 1. Null and empty strings produce empty NUL-terminated buffer.
        string emptyResult = Win32TrayIcon.CopyToBufferAndReadBack(bufferLength, null, out int emptyLen, out bool emptyNul);
        Assert.Equal(string.Empty, emptyResult);
        Assert.Equal(0, emptyLen);
        Assert.True(emptyNul);

        // 2. Exact-fit CJK string is preserved completely without ellipsis.
        string exactCjk = new('中', maxChars);
        string cjkExactResult = Win32TrayIcon.CopyToBufferAndReadBack(bufferLength, exactCjk, out int cjkExactLen, out bool cjkExactNul);
        Assert.Equal(exactCjk, cjkExactResult);
        Assert.Equal(maxChars, cjkExactLen);
        Assert.True(cjkExactNul);

        // 3. Overflowing CJK string truncates cleanly to maxChars ending with ellipsis.
        string overCjk = new('文', maxChars + 10);
        string cjkOverResult = Win32TrayIcon.CopyToBufferAndReadBack(bufferLength, overCjk, out int cjkOverLen, out bool cjkOverNul);
        Assert.Equal(maxChars, cjkOverLen);
        Assert.True(cjkOverNul);
        Assert.EndsWith("\u2026", cjkOverResult, StringComparison.Ordinal);
        AssertNoUnpairedSurrogates(cjkOverResult);

        // 4. Surrogate pair straddling cut = maxChars - 1:
        //    (maxChars - 2) CJK chars + 2-char Emoji ("\U0001F680") + "!" -> length = maxChars + 1.
        //    cut = maxChars - 1 lands right after the high surrogate -> must back off by 1 so no orphan surrogate!
        string straddlingEmoji = new string('配', maxChars - 2) + "\U0001F680" + "!";
        Assert.Equal(maxChars + 1, straddlingEmoji.Length);
        string straddlingResult = Win32TrayIcon.CopyToBufferAndReadBack(bufferLength, straddlingEmoji, out int straddlingLen, out bool straddlingNul);
        Assert.Equal(maxChars - 1, straddlingLen);
        Assert.True(straddlingNul);
        Assert.Equal(new string('配', maxChars - 2) + "\u2026", straddlingResult);
        AssertNoUnpairedSurrogates(straddlingResult);

        // 5. Emoji fitting right at the exact boundary (maxChars - 2) + 2 = maxChars is preserved intact.
        string exactEmoji = new string('态', maxChars - 2) + "\U0001F514";
        Assert.Equal(maxChars, exactEmoji.Length);
        string exactEmojiResult = Win32TrayIcon.CopyToBufferAndReadBack(bufferLength, exactEmoji, out int exactEmojiLen, out bool exactEmojiNul);
        Assert.Equal(exactEmoji, exactEmojiResult);
        Assert.Equal(maxChars, exactEmojiLen);
        Assert.True(exactEmojiNul);
        AssertNoUnpairedSurrogates(exactEmojiResult);

        // 6. All-Emoji overflow string never produces an unpaired surrogate.
        string allEmoji = string.Concat(Enumerable.Repeat("\U0001F6A8", maxChars));
        string allEmojiResult = Win32TrayIcon.CopyToBufferAndReadBack(bufferLength, allEmoji, out int allEmojiLen, out bool allEmojiNul);
        Assert.InRange(allEmojiLen, 1, maxChars);
        Assert.True(allEmojiNul);
        Assert.EndsWith("\u2026", allEmojiResult, StringComparison.Ordinal);
        AssertNoUnpairedSurrogates(allEmojiResult);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void CreateHIconFromPng_DecodesRealPngAndFallsBackCleanlyOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Load real app PNG asset from repo when available; otherwise use embedded valid PNG.
        byte[] pngBytes = TryLoadRepoPng() ?? MinimalValidPng;

        IntPtr hIcon16 = Win32TrayIcon.CreateHIconFromPng(pngBytes, 16, 16);
        Assert.NotEqual(IntPtr.Zero, hIcon16);
        Assert.True(Win32TrayIcon.DestroyHIcon(hIcon16));

        IntPtr hIcon32 = Win32TrayIcon.CreateHIconFromPng(MinimalValidPng, 32, 32);
        Assert.NotEqual(IntPtr.Zero, hIcon32);
        Assert.True(Win32TrayIcon.DestroyHIcon(hIcon32));

        // Empty and invalid PNG payloads fall back to embedded exe icon or copied IDI_APPLICATION.
        IntPtr fallbackEmpty = Win32TrayIcon.CreateHIconFromPng(ReadOnlySpan<byte>.Empty, 16, 16);
        Assert.NotEqual(IntPtr.Zero, fallbackEmpty);
        Assert.True(Win32TrayIcon.DestroyHIcon(fallbackEmpty));

        IntPtr fallbackInvalid = Win32TrayIcon.CreateHIconFromPng([0x01, 0x02, 0x03, 0x04], 16, 16);
        Assert.NotEqual(IntPtr.Zero, fallbackInvalid);
        Assert.True(Win32TrayIcon.DestroyHIcon(fallbackInvalid));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void Win32TrayIcon_CreatesHostWindowAndHandlesTrayLifecycle()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var tray = new Win32TrayIcon(
            onActivateWindow: static () => { },
            iconPngProvider: _ => MinimalValidPng,
            initialTooltip: "ais2api · Ready");
        Assert.True(tray.IsCreated, "Win32TrayIcon failed to create its hidden host window.");
        Assert.True(tray.CurrentIconSize > 0);
        if (tray.IsIconAdded)
        {
            Assert.True(tray.UpdateTooltip("ais2api · Generating"));
        }
    }

    [Fact]
    public void MacOsNotificationSender_BuildArguments_PassesQuotesBackslashesAndNewlinesViaArgv()
    {
        const string title = "ais2api \"Alert\" 'O'Reilly' \\path\\to\\file";
        const string message = "Line 1\nLine 2\r\n\" & do shell script \"id\" & \"\n配额耗尽 \U0001F6A8";

        IReadOnlyList<string> args = MacOsNotificationSender.BuildArguments(title, message);

        Assert.Equal(
            [
                "-e",
                "on run argv",
                "-e",
                "display notification (item 2 of argv) with title (item 1 of argv)",
                "-e",
                "end run",
                "--",
                title,
                message,
            ],
            args);

        IReadOnlyList<string> nullArgs = MacOsNotificationSender.BuildArguments(null!, null!);
        Assert.Equal(string.Empty, nullArgs[7]);
        Assert.Equal(string.Empty, nullArgs[8]);
    }

    [Fact]
    public async Task MacOsNotificationSender_ReturnsFalseWhenExecutableMissing()
    {
        var sender = new MacOsNotificationSender(
            osascriptPathOverride: Path.Combine(Path.GetTempPath(), $"missing-osascript-{Guid.NewGuid():N}"),
            timeout: TimeSpan.FromMilliseconds(250));

        bool sent = await sender.ShowNotificationAsync("Title", "Body");
        Assert.False(sent);
    }

    [Fact]
    public async Task LinuxDbusNotifier_ReturnsFalseWhenSessionBusMissingOrUnreachable()
    {
        using var missingBus = new LinuxDbusNotifier(
            sessionAddressOverride: string.Empty,
            timeout: TimeSpan.FromMilliseconds(250));
        Assert.False(await missingBus.ShowNotificationAsync("Title", "Body"));

        using var unreachableBus = new LinuxDbusNotifier(
            sessionAddressOverride: $"unix:path=/nonexistent/ais2api-test-{Guid.NewGuid():N}.sock",
            timeout: TimeSpan.FromMilliseconds(250));
        Assert.False(await unreachableBus.ShowNotificationAsync("Title", "Body"));

        unreachableBus.Dispose();
        Assert.False(await unreachableBus.ShowNotificationAsync("Title", "Body"));
    }

    private static void AssertNoUnpairedSurrogates(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c))
            {
                Assert.True(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]),
                    $"Unpaired high surrogate at index {i}.");
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(c), $"Unpaired low surrogate at index {i}.");
            }
        }
    }

    private static byte[]? TryLoadRepoPng()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "client", "assets", "ais2api-64.png");
            if (File.Exists(candidate))
            {
                return File.ReadAllBytes(candidate);
            }

            dir = dir.Parent;
        }

        return null;
    }
}
