// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Desktop.Platform;
using Ais2Api.Client.Desktop.Platform.Vault;
using Ais2Api.Client.Desktop.Serialization;
using Xunit;

namespace Ais2Api.Client.Desktop.Tests;

public sealed class DesktopPlatformTests
{
    [Fact]
    public void DesktopPlatformPaths_ResolvesWindowsLinuxAndMacOsLayoutsCorrectly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ais2api-desk-paths-{Guid.NewGuid():N}");
        string appDir = Path.Combine(tempRoot, "app");
        string localAppData = Path.Combine(tempRoot, "LocalAppData");
        string xdgCfg = Path.Combine(tempRoot, "xdg-cfg");
        string xdgData = Path.Combine(tempRoot, "xdg-data");
        string homeDir = Path.Combine(tempRoot, "home");
        Directory.CreateDirectory(appDir);

        try
        {
            // Windows installed mode.
            var winPaths = new DesktopPlatformPaths(appDir, DesktopOsKind.Windows, localAppDataOverride: localAppData);
            PlatformPaths win = winPaths.Resolve();
            Assert.True(win.SupportsLocalGatewayHost);
            Assert.False(win.IsPortable);
            Assert.Equal(Path.GetFullPath(Path.Combine(localAppData, "ais2api", "config.json")), win.ConfigFile);

            // Linux XDG installed mode.
            var linuxPaths = new DesktopPlatformPaths(appDir, DesktopOsKind.Linux, xdgConfigHomeOverride: xdgCfg, xdgDataHomeOverride: xdgData);
            PlatformPaths linux = linuxPaths.Resolve();
            Assert.True(linux.SupportsLocalGatewayHost);
            Assert.Equal(Path.GetFullPath(Path.Combine(xdgCfg, "ais2api", "config.json")), linux.ConfigFile);
            Assert.Equal(Path.GetFullPath(Path.Combine(xdgData, "ais2api", "data")), linux.DataDir);

            // macOS remote-only mode (even when portable.flag is present).
            File.WriteAllText(Path.Combine(appDir, "portable.flag"), string.Empty);
            var macPaths = new DesktopPlatformPaths(appDir, DesktopOsKind.MacOs, homeDirOverride: homeDir);
            PlatformPaths mac = macPaths.Resolve();
            Assert.False(macPaths.SupportsLocalGatewayHost);
            Assert.False(mac.SupportsLocalGatewayHost);
            Assert.False(mac.IsPortable);
            Assert.Null(macPaths.FindServiceExecutable());
            Assert.Contains(Path.Combine("Library", "Application Support", "ais2api", "client"), mac.ClientStateDir);

            // Windows portable mode via portable.flag.
            PlatformPaths winPortable = winPaths.Resolve();
            Assert.True(winPortable.IsPortable);
            Assert.Equal(Path.GetFullPath(Path.Combine(appDir, "data")), winPortable.DataDir);

            // Bundled notices directory discovery.
            Assert.Null(winPaths.FindBundledNoticesDirectory());
            string bundledDocDir = Path.Combine(appDir, "share", "doc", "ais2api");
            Directory.CreateDirectory(bundledDocDir);
            Assert.Equal(Path.GetFullPath(bundledDocDir), winPaths.FindBundledNoticesDirectory());
            Assert.Equal(Path.GetFullPath(bundledDocDir), macPaths.FindBundledNoticesDirectory());
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AesFileAndWindowsDpapiVaults_PersistEncryptAndIsolateSessionSecrets()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ais2api-vault-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Cross-platform AES-256-GCM file vault (Linux/macOS fallback).
            var aesVault = new AesFileCredentialVault(Path.Combine(tempDir, "aes"));
            await aesVault.SaveSecretAsync("remote-1", "SecretKey!2026", sessionOnly: false);
            await aesVault.SaveSecretAsync("ephemeral-1", "SessionOnly!1", sessionOnly: true);

            Assert.Equal("SecretKey!2026", await aesVault.LoadSecretAsync("remote-1"));
            Assert.Equal("SessionOnly!1", await aesVault.LoadSecretAsync("ephemeral-1"));
            Assert.True(File.Exists(aesVault.VaultFilePath));
            Assert.True(File.Exists(aesVault.KeyFilePath));

            // Plaintext secret must NOT appear verbatim in vault.enc.
            byte[] rawVault = File.ReadAllBytes(aesVault.VaultFilePath);
            Assert.DoesNotContain("SecretKey!2026", Encoding.UTF8.GetString(rawVault));

            // New instance sees persisted secret, does NOT see session-only secret.
            var aesVaultReloaded = new AesFileCredentialVault(Path.Combine(tempDir, "aes"));
            Assert.Equal("SecretKey!2026", await aesVaultReloaded.LoadSecretAsync("remote-1"));
            Assert.Null(await aesVaultReloaded.LoadSecretAsync("ephemeral-1"));

            await aesVaultReloaded.ClearAsync();
            Assert.Null(await aesVaultReloaded.LoadSecretAsync("remote-1"));

            // 2. Windows DPAPI credential vault (native crypt32.dll P/Invoke).
            if (OperatingSystem.IsWindows())
            {
                byte[] sample = "dpapi-roundtrip-secret"u8.ToArray();
                byte[] protectedBytes = WindowsDpapiCredentialVault.ProtectBytes(sample);
                Assert.NotEqual(sample, protectedBytes);
                Assert.Equal(sample, WindowsDpapiCredentialVault.UnprotectBytes(protectedBytes));

                var dpapiVault = new WindowsDpapiCredentialVault(Path.Combine(tempDir, "dpapi"));
                await dpapiVault.SaveSecretAsync("gw-remote", "AdminKey!DPAPI", sessionOnly: false);
                Assert.True(File.Exists(dpapiVault.DpapiFilePath));

                var dpapiReloaded = new WindowsDpapiCredentialVault(Path.Combine(tempDir, "dpapi"));
                Assert.Equal("AdminKey!DPAPI", await dpapiReloaded.LoadSecretAsync("gw-remote"));
                await dpapiReloaded.DeleteSecretAsync("gw-remote");
                Assert.Null(await dpapiReloaded.LoadSecretAsync("gw-remote"));
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SingleInstanceCoordinator_WakesPrimaryInstanceOnDuplicateLaunch()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ais2api-inst-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var activatedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var primary = new SingleInstanceCoordinator(tempDir, $"test-{Guid.NewGuid():N}");
            primary.ActivationRequested += () => activatedTcs.TrySetResult();

            Assert.True(await primary.TryAcquireOrActivateExistingAsync());
            Assert.True(primary.IsPrimary);

            // Give listener a moment to start accepting.
            await Task.Delay(50);

            await using var secondary = new SingleInstanceCoordinator(tempDir, primary.WindowsPipeName);
            // Match exact key by using the same tempDir and no custom key override:
            await using var primary2 = new SingleInstanceCoordinator(Path.Combine(tempDir, "pair"));
            var activated2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            primary2.ActivationRequested += () => activated2.TrySetResult();
            Assert.True(await primary2.TryAcquireOrActivateExistingAsync());
            await Task.Delay(50);

            await using var duplicate = new SingleInstanceCoordinator(Path.Combine(tempDir, "pair"));
            Assert.False(await duplicate.TryAcquireOrActivateExistingAsync());
            Assert.False(duplicate.IsPrimary);

            await activated2.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ServiceLogRotation_LinuxAutostart_AndHeadlessSmoke_WorkCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ais2api-misc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Service log rotation at 8 MiB threshold.
            string logFile = Path.Combine(tempDir, "service.log");
            string rotatedFile = Path.Combine(tempDir, "service.1.log");
            File.WriteAllBytes(logFile, new byte[1024]);
            DesktopGatewayProcessHost.RotateServiceLogIfNeeded(logFile, rotatedFile);
            Assert.True(File.Exists(logFile));
            Assert.False(File.Exists(rotatedFile));

            using (var fs = new FileStream(logFile, FileMode.Create, FileAccess.Write))
            {
                fs.SetLength((long)PlatformPaths.ServiceLogRotateBytes);
            }

            DesktopGatewayProcessHost.RotateServiceLogIfNeeded(logFile, rotatedFile);
            Assert.False(File.Exists(logFile));
            Assert.True(File.Exists(rotatedFile));

            // 2. Linux XDG autostart .desktop writer.
            string desktopFile = Path.Combine(tempDir, "autostart", "ais2api-client.desktop");
            DesktopSystemIntegration.WriteLinuxAutostartEntry(desktopFile, "/usr/bin/ais2api-client", enabled: true);
            Assert.True(File.Exists(desktopFile));
            Assert.Contains("Exec=\"/usr/bin/ais2api-client\"", File.ReadAllText(desktopFile));
            DesktopSystemIntegration.WriteLinuxAutostartEntry(desktopFile, "/usr/bin/ais2api-client", enabled: false);
            Assert.False(File.Exists(desktopFile));

            // 3. Setup CLI arguments use --yes and --backend <name> (matching src/main.cpp).
            IReadOnlyList<string> setupArgs = DesktopGatewayProcessHost.BuildSetupArguments("/cfg/config.json", "/cfg/data", "camoufox");
            Assert.Equal(["setup", "--yes", "--config", "/cfg/config.json", "--data-dir", "/cfg/data", "--backend", "camoufox"], setupArgs);

            // 4. Long macOS/POSIX paths (>= 100 UTF-8 bytes) fall back to short temp socket path (< 104B sun_path).
            string longClientDir = "/Users/" + new string('a', 60) + "/Library/Application Support/ais2api/client";
            string resolvedSock = SingleInstanceCoordinator.ResolveUnixSocketPath(longClientDir, "0123456789abcdef01234567");
            Assert.EndsWith("ais2api-inst-0123456789abcdef01234567.sock", resolvedSock);
            Assert.NotEqual(Path.Combine(longClientDir, "instance.sock"), resolvedSock);

            // 5. --headless-smoke self-test emits valid JSON with status=ok.
            using var sw = new StringWriter();
            int exitCode = Program.RunHeadlessSmoke(sw);
            Assert.Equal(0, exitCode);
            HeadlessSmokeReport? report = JsonSerializer.Deserialize(
                sw.ToString().Trim(),
                DesktopJsonContext.Default.HeadlessSmokeReport);
            Assert.NotNull(report);
            Assert.Equal("ok", report.Status);
            Assert.Equal("headless-smoke", report.Mode);
            Assert.True(report.AcpFrameOk);
            Assert.True(report.AcpJsonOk);
            Assert.True(report.VaultCryptoOk);
            Assert.True(report.ShellViewModelOk);
            Assert.Equal(10, report.ModulesCount);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BuildSetupAndConfigCliArguments_OmitDataDir_WhenConfigFileExists()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ais2api-cliargs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string cfgFile = Path.Combine(tempDir, "config.json");
        string fallbackDataDir = Path.Combine(tempDir, "data");

        try
        {
            // When config.json does not exist yet, --data-dir is passed as fallback.
            Assert.Equal(
                ["setup", "--yes", "--config", cfgFile, "--data-dir", fallbackDataDir, "--backend", "camoufox"],
                DesktopGatewayProcessHost.BuildSetupArguments(cfgFile, fallbackDataDir, "camoufox"));
            Assert.Equal(
                ["doctor", "--config", cfgFile, "--data-dir", fallbackDataDir],
                DesktopGatewayProcessHost.BuildConfigCliArguments("doctor", cfgFile, fallbackDataDir));

            // Once config.json exists, --data-dir is omitted so config.json's data_dir takes effect.
            File.WriteAllText(cfgFile, "{\"data_dir\":\"custom-data\"}");
            Assert.Equal(
                ["setup", "--yes", "--config", cfgFile, "--backend", "camoufox"],
                DesktopGatewayProcessHost.BuildSetupArguments(cfgFile, fallbackDataDir, "camoufox"));
            Assert.Equal(
                ["doctor", "--config", cfgFile],
                DesktopGatewayProcessHost.BuildConfigCliArguments("doctor", cfgFile, fallbackDataDir));
            Assert.Equal(
                ["diagnostics", "--config", cfgFile],
                DesktopGatewayProcessHost.BuildConfigCliArguments("diagnostics", cfgFile, fallbackDataDir));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CredentialVaults_RefuseToWipeCorruptFilesOnWrite_AndCleanStaleFallback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ais2api-vault-hardening-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. AesFileCredentialVault: corrupt vault.enc -> Load returns null, Save/Delete throw without wiping file.
            string aesDir = Path.Combine(tempDir, "aes");
            var aes = new AesFileCredentialVault(aesDir);
            await aes.SaveSecretAsync("gw-1", "secret-1");
            await aes.SaveSecretAsync("gw-2", "secret-2");
            Assert.Equal("secret-1", await aes.LoadSecretAsync("gw-1"));

            byte[] corruptPayload = "CORRUPTED_VAULT_DATA_DO_NOT_WIPE"u8.ToArray();
            File.WriteAllBytes(aes.VaultFilePath, corruptPayload);

            Assert.Null(await aes.LoadSecretAsync("gw-1"));
            await Assert.ThrowsAnyAsync<Exception>(() => aes.SaveSecretAsync("gw-3", "secret-3").AsTask());
            await Assert.ThrowsAnyAsync<Exception>(() => aes.DeleteSecretAsync("gw-1").AsTask());
            Assert.Equal(corruptPayload, File.ReadAllBytes(aes.VaultFilePath));

            // 2. AesFileCredentialVault: corrupt vault.key length -> refuses to overwrite existing keyfile.
            string badKeyDir = Path.Combine(tempDir, "aes-badkey");
            Directory.CreateDirectory(badKeyDir);
            var badKeyVault = new AesFileCredentialVault(badKeyDir);
            byte[] badKey = [1, 2, 3, 4];
            File.WriteAllBytes(badKeyVault.KeyFilePath, badKey);
            await Assert.ThrowsAsync<CryptographicException>(() => badKeyVault.SaveSecretAsync("k", "v").AsTask());
            Assert.Equal(badKey, File.ReadAllBytes(badKeyVault.KeyFilePath));

            // 3. WindowsDpapiCredentialVault (on Windows): corrupt credentials.dpapi -> Load returns null, Save/Delete throw without wiping.
            if (OperatingSystem.IsWindows())
            {
                string dpapiDir = Path.Combine(tempDir, "dpapi");
                var dpapi = new WindowsDpapiCredentialVault(dpapiDir);
                await dpapi.SaveSecretAsync("gw-1", "dpapi-secret-1");
                Assert.Equal("dpapi-secret-1", await dpapi.LoadSecretAsync("gw-1"));

                byte[] corruptDpapi = "CORRUPT_DPAPI_BLOB"u8.ToArray();
                File.WriteAllBytes(dpapi.DpapiFilePath, corruptDpapi);
                Assert.Null(await dpapi.LoadSecretAsync("gw-1"));
                await Assert.ThrowsAnyAsync<Exception>(async () =>
                {
                    if (OperatingSystem.IsWindows())
                    {
                        await dpapi.SaveSecretAsync("gw-2", "dpapi-secret-2");
                    }
                });
                await Assert.ThrowsAnyAsync<Exception>(async () =>
                {
                    if (OperatingSystem.IsWindows())
                    {
                        await dpapi.DeleteSecretAsync("gw-1");
                    }
                });
                Assert.Equal(corruptDpapi, File.ReadAllBytes(dpapi.DpapiFilePath));
            }

            // 4. LinuxSecretServiceVault: saving to primary clears stale fallback entry.
            string linuxDir = Path.Combine(tempDir, "linux-fallback");
            var linuxFallback = new AesFileCredentialVault(linuxDir);
            await linuxFallback.SaveSecretAsync("gw-stale", "old-fallback-secret");
            var primaryStore = new Dictionary<string, string>(StringComparer.Ordinal);
            var linuxVault = new LinuxSecretServiceVault(
                linuxDir,
                secretToolAvailable: true,
                storePrimaryAsync: (k, s, _) => { primaryStore[k] = s; return Task.FromResult(true); },
                lookupPrimaryAsync: (k, _) => Task.FromResult(primaryStore.TryGetValue(k, out string? v) ? v : null),
                clearPrimaryKeyAsync: (k, _) => { primaryStore.Remove(k); return Task.CompletedTask; },
                clearPrimaryAllAsync: _ => { primaryStore.Clear(); return Task.CompletedTask; });

            await linuxVault.SaveSecretAsync("gw-stale", "new-primary-secret");
            Assert.Equal("new-primary-secret", primaryStore["gw-stale"]);
            Assert.Null(await linuxFallback.LoadSecretAsync("gw-stale"));

            // 5. MacOsKeychainVault: saving to primary clears stale fallback entry.
            string macDir = Path.Combine(tempDir, "mac-fallback");
            var macFallback = new AesFileCredentialVault(macDir);
            await macFallback.SaveSecretAsync("gw-stale", "old-mac-fallback");
            var macPrimary = new Dictionary<string, string>(StringComparer.Ordinal);
#pragma warning disable CA1416
            var macVault = new MacOsKeychainVault(
                macDir,
                primarySave: (k, s) => { macPrimary[k] = s; return true; },
                primaryLoad: k => macPrimary.TryGetValue(k, out string? v) ? (true, v) : (false, null),
                primaryDelete: k => macPrimary.Remove(k),
                primaryClearAll: () => macPrimary.Clear());

            await macVault.SaveSecretAsync("gw-stale", "new-mac-primary");
#pragma warning restore CA1416
            Assert.Equal("new-mac-primary", macPrimary["gw-stale"]);
            Assert.Null(await macFallback.LoadSecretAsync("gw-stale"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AutostartMinimized_MacOsLaunchAgent_AndHostOverridesTryAttach_Work()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ais2api-d5-desktop-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Windows command line, Linux .desktop, and macOS LaunchAgent .plist with --minimized.
            Assert.Equal("\"C:\\app\\ais2api-client.exe\"", DesktopSystemIntegration.BuildWindowsAutostartCommandLine(@"C:\app\ais2api-client.exe", startMinimized: false));
            Assert.Equal("\"C:\\app\\ais2api-client.exe\" --minimized", DesktopSystemIntegration.BuildWindowsAutostartCommandLine(@"C:\app\ais2api-client.exe", startMinimized: true));

            string desktopFile = Path.Combine(tempDir, "autostart", "ais2api-client.desktop");
            DesktopSystemIntegration.WriteLinuxAutostartEntry(desktopFile, "/opt/ais2api/ais2api-client", enabled: true, startMinimized: true);
            Assert.Contains("Exec=\"/opt/ais2api/ais2api-client\" --minimized", File.ReadAllText(desktopFile), StringComparison.Ordinal);
            DesktopSystemIntegration.WriteLinuxAutostartEntry(desktopFile, "/opt/ais2api/ais2api-client", enabled: false, startMinimized: true);
            Assert.False(File.Exists(desktopFile));

            string plistFile = Path.Combine(tempDir, "LaunchAgents", $"{DesktopSystemIntegration.MacOsLaunchAgentLabel}.plist");
            DesktopSystemIntegration.WriteMacOsLaunchAgent(plistFile, "/Applications/ais2api & Co.app/Contents/MacOS/ais2api-client", enabled: true, startMinimized: true);
            string plist = File.ReadAllText(plistFile);
            Assert.Contains(DesktopSystemIntegration.MacOsLaunchAgentLabel, plist, StringComparison.Ordinal);
            Assert.Contains("/Applications/ais2api &amp; Co.app/Contents/MacOS/ais2api-client", plist, StringComparison.Ordinal);
            Assert.Contains("<string>--minimized</string>", plist, StringComparison.Ordinal);
            Assert.Contains("<key>RunAtLoad</key>", plist, StringComparison.Ordinal);

            DesktopSystemIntegration.WriteMacOsLaunchAgent(plistFile, "/Applications/ais2api.app/Contents/MacOS/ais2api-client", enabled: true, startMinimized: false);
            Assert.DoesNotContain("--minimized", File.ReadAllText(plistFile), StringComparison.Ordinal);

            DesktopSystemIntegration.WriteMacOsLaunchAgent(plistFile, "/Applications/ais2api.app/Contents/MacOS/ais2api-client", enabled: false);
            Assert.False(File.Exists(plistFile));

            // 2. DesktopGatewayProcessHost dynamic config override and TryAttachAsync when nothing is listening.
            string customConfigDir = Path.Combine(tempDir, "custom");
            Directory.CreateDirectory(customConfigDir);
            string customConfig = Path.Combine(customConfigDir, "config.json");
            File.WriteAllText(customConfig, """{"data_dir":"./custom-data"}""");

            var paths = new DesktopPlatformPaths(appDir: tempDir, localAppDataOverride: tempDir);
            await using var host = new DesktopGatewayProcessHost(
                paths,
                overridesProvider: () => new LocalGatewayHostOverrides(
                    ExecutablePath: null,
                    ConfigFile: customConfig,
                    ExtraEnvironment: new Dictionary<string, string> { ["AIS2API_CONSOLE_FORMAT"] = "json" }));

            Assert.Equal(Path.GetFullPath(customConfig), host.Paths.ConfigFile);
            Assert.Equal(Path.GetFullPath(Path.Combine(customConfigDir, "custom-data")), host.Paths.DataDir);
            Assert.Null(await host.TryAttachAsync());
            Assert.False(host.CurrentState.Running);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
