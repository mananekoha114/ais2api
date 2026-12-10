// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Desktop.Platform.Linux;
using Ais2Api.Client.Desktop.Platform.MacOs;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;

namespace Ais2Api.Client.Desktop.Platform;

/// <summary>
/// Cross-platform desktop OS integration (Windows Registry autorun + Explorer, Linux DBus
/// <c>StatusNotifierWatcher</c> tray detection + XDG autostart <c>.desktop</c> + <c>xdg-open</c>,
/// macOS MenuBar tray + <c>open</c>, and Avalonia clipboard access).
/// </summary>
public sealed partial class DesktopSystemIntegration : ISystemIntegration, IDisposable
{
    private const string WindowsRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoStartAppName = "ais2api-client";
    public const string MacOsLaunchAgentLabel = "io.github.mananekoha114.ais2api.client";
    public const string MinimizedArgument = "--minimized";

    private readonly string _executablePath;
    private readonly string _linuxAutostartFile;
    private readonly string _macOsLaunchAgentFile;
    private readonly MacOsNotificationSender _macOsNotifier = new();
    private readonly Lock _notifierLock = new();
    private LinuxDbusNotifier? _linuxNotifier;
    private Func<SystemNotificationSeverity, string, string, bool>? _windowsNotifier;
    private bool _disposed;

    public DesktopSystemIntegration(
        string? executablePathOverride = null,
        string? linuxAutostartDirOverride = null,
        bool? linuxTrayProbeOverride = null,
        string? macOsLaunchAgentsDirOverride = null)
    {
        _executablePath = !string.IsNullOrWhiteSpace(executablePathOverride)
            ? Path.GetFullPath(executablePathOverride)
            : (Environment.ProcessPath ?? AppContext.BaseDirectory);

        string autostartDir = !string.IsNullOrWhiteSpace(linuxAutostartDirOverride)
            ? linuxAutostartDirOverride
            : Path.Combine(
                Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
                    ? xdg
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
                "autostart");
        _linuxAutostartFile = Path.Combine(autostartDir, "ais2api-client.desktop");

        string macLaunchAgentsDir = !string.IsNullOrWhiteSpace(macOsLaunchAgentsDirOverride)
            ? macOsLaunchAgentsDirOverride
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");
        _macOsLaunchAgentFile = Path.Combine(macLaunchAgentsDir, $"{MacOsLaunchAgentLabel}.plist");

        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            SupportsTray = true;
        }
        else if (OperatingSystem.IsLinux())
        {
            SupportsTray = linuxTrayProbeOverride ?? ProbeLinuxStatusNotifierWatcher();
        }
        else
        {
            SupportsTray = false;
        }

        SupportsAutoStart = OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
    }

    public bool SupportsTray { get; }
    public bool SupportsAutoStart { get; }
    public string LinuxAutostartFilePath => _linuxAutostartFile;
    public string MacOsLaunchAgentFilePath => _macOsLaunchAgentFile;

    public ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows())
        {
            return ValueTask.FromResult(WindowsRegistryHasAutoStart(WindowsRunSubKey, AutoStartAppName));
        }

        if (OperatingSystem.IsLinux())
        {
            return ValueTask.FromResult(File.Exists(_linuxAutostartFile));
        }

        if (OperatingSystem.IsMacOS())
        {
            return ValueTask.FromResult(File.Exists(_macOsLaunchAgentFile));
        }

        return ValueTask.FromResult(false);
    }

    public ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default) =>
        SetAutoStartEnabledAsync(enabled, startMinimized: false, cancellationToken);

    public ValueTask SetAutoStartEnabledAsync(bool enabled, bool startMinimized, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows())
        {
            string? commandLine = enabled ? BuildWindowsAutostartCommandLine(_executablePath, startMinimized) : null;
            WindowsRegistrySetAutoStart(WindowsRunSubKey, AutoStartAppName, commandLine);
            return ValueTask.CompletedTask;
        }

        if (OperatingSystem.IsLinux())
        {
            WriteLinuxAutostartEntry(_linuxAutostartFile, _executablePath, enabled, startMinimized);
            return ValueTask.CompletedTask;
        }

        if (OperatingSystem.IsMacOS())
        {
            WriteMacOsLaunchAgent(_macOsLaunchAgentFile, _executablePath, enabled, startMinimized);
            return ValueTask.CompletedTask;
        }

        throw new PlatformNotSupportedException("Auto-start toggle is supported on Windows, Linux, and macOS.");
    }

    internal void SetWindowsNotificationHandler(Func<SystemNotificationSeverity, string, string, bool>? handler)
    {
        Volatile.Write(ref _windowsNotifier, handler);
    }

    public ValueTask<bool> ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default) =>
        ShowNotificationAsync(title, message, SystemNotificationSeverity.Info, cancellationToken);

    public ValueTask<bool> ShowNotificationAsync(
        string title,
        string message,
        SystemNotificationSeverity severity,
        CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows())
        {
            Func<SystemNotificationSeverity, string, string, bool>? handler = Volatile.Read(ref _windowsNotifier);
            return ValueTask.FromResult(handler is not null && handler(severity, title, message));
        }

        if (OperatingSystem.IsLinux())
        {
            LinuxDbusNotifier? linuxNotifier = GetOrCreateLinuxNotifier();
            return linuxNotifier is not null
                ? linuxNotifier.ShowNotificationAsync(title, message, cancellationToken)
                : ValueTask.FromResult(false);
        }

        if (OperatingSystem.IsMacOS())
        {
            return _macOsNotifier.ShowNotificationAsync(title, message, cancellationToken);
        }

        return ValueTask.FromResult(false);
    }

    private LinuxDbusNotifier? GetOrCreateLinuxNotifier()
    {
        lock (_notifierLock)
        {
            if (_disposed)
            {
                return null;
            }

            _linuxNotifier ??= new LinuxDbusNotifier();
            return _linuxNotifier;
        }
    }

    public void Dispose()
    {
        LinuxDbusNotifier? linuxNotifier;
        lock (_notifierLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            linuxNotifier = _linuxNotifier;
            _linuxNotifier = null;
        }

        Volatile.Write(ref _windowsNotifier, null);
        linuxNotifier?.Dispose();
    }

    public ValueTask OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        string full = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(full))
        {
            Directory.CreateDirectory(full);
        }

        string tool = OperatingSystem.IsWindows()
            ? "explorer.exe"
            : OperatingSystem.IsMacOS() ? "open" : "xdg-open";

        var psi = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(full);
        Process.Start(psi)?.Dispose();
        return ValueTask.CompletedTask;
    }

    public async ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        TopLevel? topLevel = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.Clipboard is not null)
        {
            await topLevel.Clipboard.SetTextAsync(text).ConfigureAwait(false);
        }
    }

    public static string BuildWindowsAutostartCommandLine(string executablePath, bool startMinimized = false) =>
        startMinimized ? $"\"{executablePath}\" {MinimizedArgument}" : $"\"{executablePath}\"";

    public static void WriteLinuxAutostartEntry(string desktopFilePath, string executablePath, bool enabled) =>
        WriteLinuxAutostartEntry(desktopFilePath, executablePath, enabled, startMinimized: false);

    public static void WriteLinuxAutostartEntry(string desktopFilePath, string executablePath, bool enabled, bool startMinimized)
    {
        if (!enabled)
        {
            if (File.Exists(desktopFilePath))
            {
                File.Delete(desktopFilePath);
            }

            return;
        }

        string? dir = Path.GetDirectoryName(desktopFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string execLine = startMinimized
            ? $"Exec=\"{executablePath}\" {MinimizedArgument}\n"
            : $"Exec=\"{executablePath}\"\n";
        string content =
            "[Desktop Entry]\n" +
            "Type=Application\n" +
            "Name=ais2api\n" +
            "Comment=ais2api Cross-Platform Desktop Client\n" +
            execLine +
            "Terminal=false\n" +
            "X-GNOME-Autostart-enabled=true\n";
        File.WriteAllText(desktopFilePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public static void WriteMacOsLaunchAgent(string plistFilePath, string executablePath, bool enabled, bool startMinimized = false)
    {
        if (!enabled)
        {
            if (File.Exists(plistFilePath))
            {
                File.Delete(plistFilePath);
            }

            return;
        }

        string? dir = Path.GetDirectoryName(plistFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string escapedExe = EscapeXml(executablePath);
        string minimizedArgXml = startMinimized
            ? $"    <string>{MinimizedArgument}</string>\n"
            : string.Empty;
        string content =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
            "<plist version=\"1.0\">\n" +
            "<dict>\n" +
            "  <key>Label</key>\n" +
            $"  <string>{MacOsLaunchAgentLabel}</string>\n" +
            "  <key>ProgramArguments</key>\n" +
            "  <array>\n" +
            $"    <string>{escapedExe}</string>\n" +
            minimizedArgXml +
            "  </array>\n" +
            "  <key>RunAtLoad</key>\n" +
            "  <true/>\n" +
            "</dict>\n" +
            "</plist>\n";
        File.WriteAllText(plistFilePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string EscapeXml(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);

    /// <summary>
    /// Probes the Linux session DBus bus for <c>org.kde.StatusNotifierWatcher</c> so environments
    /// without a system tray (such as stock GNOME) automatically disable close-to-tray.
    /// </summary>
    public static bool ProbeLinuxStatusNotifierWatcher()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")))
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo("dbus-send")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--session");
            psi.ArgumentList.Add("--dest=org.freedesktop.DBus");
            psi.ArgumentList.Add("--type=method_call");
            psi.ArgumentList.Add("--print-reply");
            psi.ArgumentList.Add("/org/freedesktop/DBus");
            psi.ArgumentList.Add("org.freedesktop.DBus.NameHasOwner");
            psi.ArgumentList.Add("string:org.kde.StatusNotifierWatcher");

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            if (!proc.WaitForExit(1500))
            {
                try { proc.Kill(); } catch { }
                return false;
            }

            string output = proc.StandardOutput.ReadToEnd();
            return proc.ExitCode == 0 && output.Contains("boolean true", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    public static bool WindowsRegistryHasAutoStart(string subKey, string valueName)
    {
        const uint KeyRead = 0x20019;
        IntPtr hkcu = new(unchecked((int)0x80000001));
        if (RegOpenKeyExW(hkcu, subKey, 0, KeyRead, out IntPtr hKey) != 0)
        {
            return false;
        }

        try
        {
            uint type = 0;
            uint size = 0;
            return RegQueryValueExW(hKey, valueName, IntPtr.Zero, ref type, IntPtr.Zero, ref size) == 0 && size > 0;
        }
        finally
        {
            RegCloseKey(hKey);
        }
    }

    [SupportedOSPlatform("windows")]
    public static void WindowsRegistrySetAutoStart(string subKey, string valueName, string? commandLine)
    {
        const uint KeyWrite = 0x20006;
        const uint RegSz = 1;
        IntPtr hkcu = new(unchecked((int)0x80000001));
        if (RegCreateKeyExW(hkcu, subKey, 0, null, 0, KeyWrite, IntPtr.Zero, out IntPtr hKey, out _) != 0)
        {
            throw new InvalidOperationException($"Cannot open HKCU\\{subKey} for write.");
        }

        try
        {
            if (commandLine is null)
            {
                RegDeleteValueW(hKey, valueName);
                return;
            }

            byte[] utf16 = Encoding.Unicode.GetBytes(commandLine + "\0");
            unsafe
            {
                fixed (byte* pData = utf16)
                {
                    int rc = RegSetValueExW(hKey, valueName, 0, RegSz, (IntPtr)pData, (uint)utf16.Length);
                    if (rc != 0)
                    {
                        throw new InvalidOperationException($"RegSetValueExW failed with error {rc}.");
                    }
                }
            }
        }
        finally
        {
            RegCloseKey(hKey);
        }
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegOpenKeyExW(IntPtr hKey, string lpSubKey, uint ulOptions, uint samDesired, out IntPtr phkResult);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegCreateKeyExW(
        IntPtr hKey,
        string lpSubKey,
        uint reserved,
        string? lpClass,
        uint dwOptions,
        uint samDesired,
        IntPtr lpSecurityAttributes,
        out IntPtr phkResult,
        out uint lpdwDisposition);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegQueryValueExW(
        IntPtr hKey,
        string lpValueName,
        IntPtr lpReserved,
        ref uint lpType,
        IntPtr lpData,
        ref uint lpcbData);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegSetValueExW(
        IntPtr hKey,
        string lpValueName,
        uint reserved,
        uint dwType,
        IntPtr lpData,
        uint cbData);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegDeleteValueW(IntPtr hKey, string lpValueName);

    [LibraryImport("advapi32.dll")]
    private static partial int RegCloseKey(IntPtr hKey);
}
