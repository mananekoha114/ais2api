// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.Desktop.Platform;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.Desktop.Tests;

public sealed class LiveCppGatewayInteropTests
{
    private const string EnvVarName = "AIS2API_LIVE_SERVER_EXE";

    /// <summary>The gateway's time series span limit, 367 days.</summary>
    private const long UsageSeriesSpanLimitMs = 367L * 24 * 3_600_000;

    [Fact]
    public async Task LiveCppGateway_EndToEnd_Ipc_Wss_AllDomainDtos_LogsTail_AndVaultSync()
    {
        string? serverExe = Environment.GetEnvironmentVariable(EnvVarName);
        if (string.IsNullOrWhiteSpace(serverExe) || !File.Exists(serverExe))
        {
            // Opt-in live integration test; skipped cleanly during normal offline dotnet test runs.
            return;
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), $"ais2api-live-{Guid.NewGuid():N}"[..24]);
        string appDirA = Path.Combine(tempRoot, "gwA");
        string appDirB = Path.Combine(tempRoot, "gwB");
        Directory.CreateDirectory(appDirA);
        Directory.CreateDirectory(appDirB);

        int? pidA = null;
        int? pidB = null;

        try
        {
            // Mark both dirs as portable so DesktopPlatformPaths isolates config.json + data/ inside tempRoot.
            File.WriteAllText(Path.Combine(appDirA, "portable.flag"), string.Empty);
            File.WriteAllText(Path.Combine(appDirB, "portable.flag"), string.Empty);

            ushort portA = ReserveLoopbackPort();
            ushort portB = ReserveLoopbackPort();

            var pathsA = new DesktopPlatformPaths(appDirA);
            var pathsB = new DesktopPlatformPaths(appDirB);

            await using var hostA = new DesktopGatewayProcessHost(pathsA, serverExe, TimeSpan.FromSeconds(15));
            await using var hostB = new DesktopGatewayProcessHost(pathsB, serverExe, TimeSpan.FromSeconds(15));

            // Initialize both gateways and assign ephemeral loopback ports.
            await hostA.InitAsync();
            await hostB.InitAsync();
            PatchPortInConfig(pathsA.Resolve().ConfigFile, portA);
            PatchPortInConfig(pathsB.Resolve().ConfigFile, portB);

            GatewayBootstrapResult bootA = await hostA.StartOrAttachAsync();
            GatewayBootstrapResult bootB = await hostB.StartOrAttachAsync();
            pidA = hostA.CurrentState.OwnedProcessId;
            pidB = hostB.CurrentState.OwnedProcessId;

            Assert.True(hostA.CurrentState.Running);
            Assert.True(hostB.CurrentState.Running);
            Assert.False(bootA.AttachedExternal);
            Assert.False(bootB.AttachedExternal);
            Assert.NotNull(pidA);
            Assert.NotNull(pidB);

            // 1. Connect via real local IPC transport (NamedPipe on Windows / UnixSocket on POSIX) to both gateways.
            await using var clientA = new AcpSessionClient(new AcpSessionOptions
            {
                TransportFactory = () => CreateLocalIpc(pathsA.Resolve().DataDir),
                AutoReconnect = false,
                KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
            });
            await using var clientB = new AcpSessionClient(new AcpSessionOptions
            {
                TransportFactory = () => CreateLocalIpc(pathsB.Resolve().DataDir),
                AutoReconnect = false,
                KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
            });

            await clientA.ConnectAsync();
            await clientB.ConnectAsync();
            Assert.True(clientA.IsAuthenticated);
            Assert.True(clientA.ServerInfo!.LocalOwner);

            // 2. Core domain DTOs.
            StatusDto status = await clientA.GetStatusAsync();
            Assert.True(status.Running);

            VersionDto version = await clientA.GetVersionAsync();
            Assert.False(string.IsNullOrWhiteSpace(version.Version));

            CapabilitiesDto caps = await clientA.GetCapabilitiesAsync();
            Assert.NotNull(caps);

            // 3. Accounts import (synthetic .google.com cookies + example.com email) + list + fingerprint update.
            string syntheticStorageJson = """
            {
              "cookies": [
                {"name": "SID", "value": "demo-sid-value", "domain": ".google.com", "path": "/", "secure": true, "httpOnly": false},
                {"name": "SAPISID", "value": "demo-sapisid-value", "domain": ".google.com", "path": "/", "secure": true, "httpOnly": false}
              ]
            }
            """;
            using JsonDocument cookieDoc = JsonDocument.Parse(syntheticStorageJson);
            await clientA.ImportAccountAsync(new AccountImportRequest
            {
                Input = cookieDoc.RootElement.Clone(),
                Name = "Interop Test Account",
            });

            AccountsListResponse accountsA = await clientA.ListAccountsAsync();
            Assert.Single(accountsA.Accounts);
            string importedAccountId = accountsA.Accounts[0].Id;

            FingerprintViewDto fp = await clientA.UpdateAccountFingerprintAsync(new FingerprintUpdateRequest
            {
                Id = importedAccountId,
                Timezone = "America/Los_Angeles",
                Locale = "en-US",
                Backend = "spidermonkey",
            });
            Assert.Equal("America/Los_Angeles", fp.Timezone);
            Assert.Equal("spidermonkey", fp.Backend);

            // 4. Models catalog.
            ModelCatalogDto catalog = await clientA.GetModelCatalogAsync();
            Assert.NotNull(catalog.Models);

            // 5. Keys list + create + revoke.
            KeyListDto keysBefore = await clientA.ListKeysAsync();
            Assert.NotNull(keysBefore.Keys);
            KeyCreatedDto createdKey = await clientA.CreateKeyAsync("InteropKey");
            Assert.False(string.IsNullOrWhiteSpace(createdKey.Id));
            Assert.False(string.IsNullOrWhiteSpace(createdKey.Secret));
            await clientA.RevokeKeyAsync(createdKey.Id);

            // 6. Usage summary + requests (with from_ms, to_ms, cursor).
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            UsageSummaryDto usageSummary = await clientA.GetUsageSummaryAsync(new UsageSummaryQuery
            {
                FromMs = nowMs - 86_400_000L,
                ToMs = nowMs + 60_000L,
            });
            Assert.NotNull(usageSummary.Totals);

            RequestPageDto reqPage = await clientA.GetUsageRequestsAsync(new UsageRequestsQuery
            {
                FromMs = nowMs - 86_400_000L,
                ToMs = nowMs + 60_000L,
                Limit = 10,
            });
            Assert.NotNull(reqPage.Records);

            // The time series echoes the span and bucket width; an empty store has no buckets.
            UsageTimeseriesDto series = await clientA.GetUsageTimeseriesAsync(new UsageTimeseriesQuery
            {
                FromMs = nowMs - 86_400_000L,
                ToMs = nowMs + 60_000L,
                BucketSeconds = 1800,
            });
            Assert.Equal(1800, series.BucketSeconds);
            Assert.Equal(nowMs - 86_400_000L, series.From);
            Assert.Equal(nowMs + 60_000L, series.To);
            Assert.True(series.DetailSince > 0);
            Assert.All(series.Buckets, static b => Assert.Equal(0, b.Start % 1_800_000));
            AcpRpcException tooLong = await Assert.ThrowsAsync<AcpRpcException>(() => clientA.GetUsageTimeseriesAsync(new UsageTimeseriesQuery
            {
                FromMs = 1,
                ToMs = 1 + UsageSeriesSpanLimitMs + 1,
            }));
            Assert.Equal("invalid_request_query", tooLong.Code);

            // 7. Config get + patch (admin_http_enabled=false over IPC, then re-enable + strong admin_key for WSS).
            ConfigViewDto cfgView = await clientA.GetConfigAsync();
            Assert.Equal(portA, cfgView.Config.Port);

            using JsonDocument disableHttpPatch = JsonDocument.Parse("{\"admin_http_enabled\":false}");
            ConfigSavedDto disableSaved = await clientA.PatchConfigAsync(disableHttpPatch.RootElement.Clone());
            Assert.True(disableSaved.Saved);
            Assert.False(disableSaved.RestartRequired);

            string strongKey = SecretKeyGenerator.GenerateAdminKey();
            using JsonDocument enableWssPatch = JsonDocument.Parse(
                $"{{\"admin_http_enabled\":true,\"admin_key\":\"{strongKey}\"}}");
            ConfigSavedDto enableSaved = await clientA.PatchConfigAsync(enableWssPatch.RootElement.Clone());
            Assert.True(enableSaved.Saved);

            // 8. Real C# WebSocketAcpTransport + Nonce/Timestamp/HMAC-SHA256 challenge-response + 409 lockout guard!
            await using var wsClient = new AcpSessionClient(new AcpSessionOptions
            {
                TransportFactory = () => new WebSocketAcpTransport(new Uri($"ws://127.0.0.1:{portA}/api/acp/v1")),
                AdminKey = strongKey,
                AutoReconnect = false,
                KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
            });
            await wsClient.ConnectAsync();
            Assert.True(wsClient.IsAuthenticated);
            Assert.False(wsClient.ServerInfo!.LocalOwner);

            StatusDto wsStatus = await wsClient.GetStatusAsync();
            Assert.True(wsStatus.Running);

            AcpRpcException lockoutEx = await Assert.ThrowsAsync<AcpRpcException>(() =>
                wsClient.PatchConfigAsync(disableHttpPatch.RootElement.Clone(), confirmRemoteLockout: null));
            Assert.Equal(409, lockoutEx.Status);
            Assert.Equal("remote_admin_lockout", lockoutEx.Code);

            // 9. Diagnostics summary, queue snapshot, browser recycle.
            DiagnosticsSummaryDto diag = await clientA.GetDiagnosticsSummaryAsync();
            Assert.NotNull(diag);
            Assert.NotNull(diag.Runtime);
            Assert.NotNull(diag.Runtime.FpgenModel);
            Assert.NotNull(diag.Runtime.Camoufox);
            Assert.NotNull(diag.Runtime.Spidermonkey);

            QueueSnapshotDto queueSnap = await clientA.GetQueueSnapshotAsync();
            Assert.NotNull(queueSnap.Queued);

            BrowserRecycleResponse recycle = await clientA.RecycleBrowserAsync(force: false);
            Assert.False(recycle.Busy);

            // 10. logs.tail streaming + CancelStream cleanly returns terminal RpcResponse.
            await using (AcpStreamCall logStream = await clientA.TailLogsAsync(new LogsTailRequest { Source = string.Empty, Cursor = "0", Limit = 20 }))
            {
                using var tailCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                try
                {
                    await foreach (ReadOnlyMemory<byte> _ in logStream.ReadChunksAsync(tailCts.Token))
                    {
                        tailCts.Cancel();
                    }
                }
                catch (OperationCanceledException)
                {
                    // Expected cancellation triggers CancelStream frame.
                }

                AcpRpcResponseEnvelope tailDone = await logStream.Completion.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(tailDone.Ok);
            }

            // 11. VaultSyncService in-memory encrypted sync from Gateway A -> Gateway B!
            var syncService = new VaultSyncService();
            VaultSyncResult syncResult = await syncService.SyncBetweenGatewaysAsync(clientA, clientB);
            Assert.Equal(1, syncResult.AccountsExported);
            Assert.Equal(1, syncResult.AccountsImported);

            AccountsListResponse accountsB = await clientB.ListAccountsAsync();
            Assert.Single(accountsB.Accounts);
            Assert.Equal(importedAccountId, accountsB.Accounts[0].Id);
            Assert.Equal(fp.Seed, accountsB.Accounts[0].Fingerprint!.Seed);
            Assert.Equal("America/Los_Angeles", accountsB.Accounts[0].Fingerprint!.Timezone);
            Assert.Equal("spidermonkey", accountsB.Accounts[0].Backend);

            // Explicitly stop both owned hosts and verify processes exit cleanly.
            await hostA.StopOwnedAsync();
            await hostB.StopOwnedAsync();
        }
        finally
        {
            if (pidA.HasValue) AssertProcessExited(pidA.Value);
            if (pidB.HasValue) AssertProcessExited(pidB.Value);

            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task LiveCppGateway_OwnedChildExits_AreRecordedWithExitCode()
    {
        string? serverExe = Environment.GetEnvironmentVariable(EnvVarName);
        if (string.IsNullOrWhiteSpace(serverExe) || !File.Exists(serverExe))
        {
            return;
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), $"ais2api-live-{Guid.NewGuid():N}"[..24]);
        string appDir = Path.Combine(tempRoot, "gw");
        string clientStateDir = Path.Combine(tempRoot, "client");
        Directory.CreateDirectory(appDir);
        int? firstPid = null;
        int? secondPid = null;

        try
        {
            File.WriteAllText(Path.Combine(appDir, "portable.flag"), string.Empty);
            var paths = new DesktopPlatformPaths(appDir);
            var events = new ClientEventLog(clientStateDir, "0.0.0-test");
            await using var host = new DesktopGatewayProcessHost(paths, serverExe, TimeSpan.FromSeconds(15), events);
            await host.InitAsync();
            PatchPortInConfig(paths.Resolve().ConfigFile, ReserveLoopbackPort());

            // A stop the client asked for is recorded as intentional.
            await host.StartOrAttachAsync();
            firstPid = host.CurrentState.OwnedProcessId;
            Assert.NotNull(firstPid);
            await host.StopOwnedAsync();
            JsonElement stopped = await WaitForEventAsync(events, "gateway_exited", 1);
            Assert.Equal("info", stopped.GetProperty("level").GetString());
            Assert.True(stopped.GetProperty("intentional").GetBoolean());
            Assert.Equal(firstPid.Value, stopped.GetProperty("pid").GetInt32());

            // The owned child ending on its own is an error with its exit code.
            await host.StartOrAttachAsync();
            secondPid = host.CurrentState.OwnedProcessId;
            Assert.NotNull(secondPid);
            using (Process child = Process.GetProcessById(secondPid.Value))
            {
                child.Kill();
                await child.WaitForExitAsync();
            }

            JsonElement crashed = await WaitForEventAsync(events, "gateway_exited", 2);
            Assert.Equal("error", crashed.GetProperty("level").GetString());
            Assert.False(crashed.GetProperty("intentional").GetBoolean());
            Assert.Equal(JsonValueKind.Number, crashed.GetProperty("exit_code").ValueKind);
            Assert.NotEqual(0, crashed.GetProperty("exit_code").GetInt32());
            Assert.Equal(JsonValueKind.Array, crashed.GetProperty("output_tail").ValueKind);
            Assert.Equal(secondPid.Value, crashed.GetProperty("pid").GetInt32());

            // Each start is written with its own pid, even when both took the same milliseconds.
            int[] startedPids = [.. events.ReadLines()
                .Select(static line => JsonDocument.Parse(line).RootElement.Clone())
                .Where(static e => e.GetProperty("event").GetString() == "gateway_started")
                .Select(static e => e.GetProperty("pid").GetInt32())];
            Assert.Equal(new[] { firstPid.Value, secondPid.Value }, startedPids);
            Assert.DoesNotContain(events.ReadLines(), l => l.Contains(tempRoot, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (firstPid.HasValue) AssertProcessExited(firstPid.Value);
            if (secondPid.HasValue) AssertProcessExited(secondPid.Value);
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task LiveCppGateway_DiagnosticsReport_OverAcpAndFromTheCommandLine_WithAndWithoutTheService()
    {
        string? serverExe = Environment.GetEnvironmentVariable(EnvVarName);
        if (string.IsNullOrWhiteSpace(serverExe) || !File.Exists(serverExe))
        {
            return;
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), $"ais2api-live-{Guid.NewGuid():N}"[..24]);
        string appDir = Path.Combine(tempRoot, "gw");
        Directory.CreateDirectory(appDir);
        int? pid = null;

        try
        {
            File.WriteAllText(Path.Combine(appDir, "portable.flag"), string.Empty);
            var paths = new DesktopPlatformPaths(appDir);
            await using var host = new DesktopGatewayProcessHost(paths, serverExe, TimeSpan.FromSeconds(15));
            await host.InitAsync();
            PatchPortInConfig(paths.Resolve().ConfigFile, ReserveLoopbackPort());
            await host.StartOrAttachAsync();
            pid = host.CurrentState.OwnedProcessId;

            await using (var client = new AcpSessionClient(new AcpSessionOptions
            {
                TransportFactory = () => CreateLocalIpc(paths.Resolve().DataDir),
                AutoReconnect = false,
                KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
            }))
            {
                await client.ConnectAsync();
                JsonElement exported = await client.ExportDiagnosticsAsync();
                Assert.Equal(2, exported.GetProperty("format").GetInt32());
                Assert.Equal(JsonValueKind.Array, exported.GetProperty("timeline").ValueKind);
                Assert.Contains(exported.GetProperty("timeline").EnumerateArray(), static e => e.GetProperty("event").GetString() == "listening");

                LogSourcesResponse sources = await client.GetLogSourcesAsync();
                LogSourceDto management = Assert.Single(sources.Sources, static s => s.Id == "management");
                Assert.NotNull(management.Modified);
                Assert.InRange(management.Modified!.Value, DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds(), DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds());
            }

            // The command line asks the running service.
            JsonElement running = await host.DiagnosticsReportAsync();
            Assert.True(running.GetProperty("service").GetProperty("running").GetBoolean());
            Assert.Equal(JsonValueKind.Array, running.GetProperty("timeline").ValueKind);

            // With the service stopped it builds the report from the local data.
            await host.StopOwnedAsync();
            JsonElement offline = await host.DiagnosticsReportAsync();
            Assert.False(offline.GetProperty("service").GetProperty("running").GetBoolean());
            Assert.Contains(offline.GetProperty("timeline").EnumerateArray(), static e => e.GetProperty("event").GetString() == "listening");
            string raw = offline.GetRawText();
            Assert.DoesNotContain(tempRoot, raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(tempRoot.Replace(@"\", @"\\", StringComparison.Ordinal), raw, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (pid.HasValue) AssertProcessExited(pid.Value);
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task LiveCppGateway_DiagnosticsBundle_ConnectedAndOffline_HoldsNoLocalNamesOrPaths()
    {
        string? serverExe = Environment.GetEnvironmentVariable(EnvVarName);
        if (string.IsNullOrWhiteSpace(serverExe) || !File.Exists(serverExe))
        {
            return;
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), $"ais2api-live-{Guid.NewGuid():N}"[..24]);
        string appDir = Path.Combine(tempRoot, "gw");
        Directory.CreateDirectory(appDir);
        int? pid = null;

        try
        {
            File.WriteAllText(Path.Combine(appDir, "portable.flag"), string.Empty);
            var paths = new DesktopPlatformPaths(appDir);
            PlatformPaths resolved = paths.Resolve();
            var events = new ClientEventLog(resolved.ClientStateDir, "0.0.0-test");
            await using var host = new DesktopGatewayProcessHost(paths, serverExe, TimeSpan.FromSeconds(15), events);
            await host.InitAsync();
            PatchPortInConfig(resolved.ConfigFile, ReserveLoopbackPort());
            await host.StartOrAttachAsync();
            pid = host.CurrentState.OwnedProcessId;

            var vault = new InMemoryCredentialVault();
            await using var workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: false);
            workspace.AddProfile(new GatewayProfile { Id = "local", Name = "Local", Kind = GatewayProfileKind.LocalIpc, DataDir = resolved.DataDir });
            workspace.SetActiveGateway("local");
            await workspace.ConnectAsync("local");

            var ctx = new UiAppContext
            {
                Workspace = workspace,
                CredentialVault = vault,
                PlatformPaths = paths,
                SystemIntegration = new NoSystemIntegration(),
                VaultSync = new VaultSyncService(),
                Dialogs = new AvaloniaDialogService(),
                Files = new AvaloniaFileTransferService(),
                Theme = new InMemoryThemeService(),
                Notifications = new InlineNotificationService(),
                Dispatcher = new InlineDispatcher(),
                LocalGatewayHost = host,
                Diagnostics = events,
            };
            var service = new DiagnosticsBundleService(ctx);

            DiagnosticsBundleMaterial connected = await service.CollectAsync();
            Assert.Equal(DiagnosticsReportSource.Connection, connected.GatewayReportSource);
            Assert.Equal("ok", connected.GatewayReportStatus);
            byte[] connectedZip = service.BuildZip(connected, includeLogs: true, "live connected export");

            await workspace.DisconnectAsync("local");
            await host.StopOwnedAsync();
            DiagnosticsBundleMaterial offline = await service.CollectAsync();
            Assert.Equal(DiagnosticsReportSource.LocalCli, offline.GatewayReportSource);
            Assert.Equal("ok", offline.GatewayReportStatus);
            byte[] offlineZip = service.BuildZip(offline, includeLogs: true, null);

            string[] privateValues =
            [
                tempRoot,
                tempRoot.Replace(@"\", @"\\", StringComparison.Ordinal),
                tempRoot.Replace('\\', '/'),
                Environment.UserName,
                Environment.MachineName,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ];
            foreach ((string label, byte[] zip) in new[] { ("connected", connectedZip), ("offline", offlineZip) })
            {
                Dictionary<string, string> entries = ReadZip(zip);
                using (JsonDocument report = JsonDocument.Parse(entries["gateway/report.json"]))
                {
                    Assert.Equal(JsonValueKind.Array, report.RootElement.GetProperty("timeline").ValueKind);
                }

                Assert.Contains("gateway_started", entries["client/events.jsonl"], StringComparison.Ordinal);
                foreach ((string name, string text) in entries)
                {
                    foreach (string value in privateValues.Where(static v => v.Trim().Length >= 4))
                    {
                        Assert.False(text.Contains(value, StringComparison.OrdinalIgnoreCase), $"{label} {name} holds a local name or path.");
                    }
                }

                // For a manual look at real bundles: AIS2API_LIVE_BUNDLE_DIR keeps a copy of each.
                if (Environment.GetEnvironmentVariable("AIS2API_LIVE_BUNDLE_DIR") is { Length: > 0 } keep)
                {
                    Directory.CreateDirectory(keep);
                    File.WriteAllBytes(Path.Combine(keep, $"live-{label}.zip"), zip);
                }
            }
        }
        finally
        {
            if (pid.HasValue) AssertProcessExited(pid.Value);
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
    }

    private static Dictionary<string, string> ReadZip(byte[] bytes)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            entries.Add(entry.FullName, reader.ReadToEnd());
        }

        return entries;
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    [Fact]
    public async Task LiveCppGateway_SparseConfigPatch_PreservesProxyCredentialsAndClearsApiKey()
    {
        string? serverExe = Environment.GetEnvironmentVariable(EnvVarName);
        if (string.IsNullOrWhiteSpace(serverExe) || !File.Exists(serverExe))
        {
            return;
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), $"ais2api-live-cfg-{Guid.NewGuid():N}"[..24]);
        string appDir = Path.Combine(tempRoot, "gw");
        Directory.CreateDirectory(appDir);
        int? pid = null;

        try
        {
            File.WriteAllText(Path.Combine(appDir, "portable.flag"), string.Empty);
            var paths = new DesktopPlatformPaths(appDir);
            PlatformPaths resolved = paths.Resolve();
            await using var host = new DesktopGatewayProcessHost(paths, serverExe, TimeSpan.FromSeconds(15));
            await host.InitAsync();
            PatchPortInConfig(resolved.ConfigFile, ReserveLoopbackPort());

            GatewayBootstrapResult boot = await host.StartOrAttachAsync();
            pid = host.CurrentState.OwnedProcessId;
            Assert.NotNull(pid);

            var vault = new InMemoryCredentialVault();
            var workspace = new MultiGatewayWorkspace(vault, isMacOsOverride: false);
            workspace.AddProfile(new GatewayProfile
            {
                Id = WorkspaceConnectViewModel.LocalProfileId,
                Name = "Local",
                Kind = GatewayProfileKind.LocalIpc,
                DataDir = boot.DataDir,
            });
            workspace.SetActiveGateway(WorkspaceConnectViewModel.LocalProfileId);
            AcpSessionClient session = await workspace.ConnectAsync(WorkspaceConnectViewModel.LocalProfileId);

            // Seed a proxy with credentials and an api_key on the live gateway.
            const string seededProxy = "http://proxyuser:proxypass@127.0.0.1:8888";
            using (JsonDocument seedPatch = JsonDocument.Parse(
                $"{{\"proxy\":\"{seededProxy}\",\"api_key\":\"sk-live-seed-key-1234\"}}"))
            {
                ConfigSavedDto seeded = await session.PatchConfigAsync(seedPatch.RootElement.Clone());
                Assert.True(seeded.Saved);
            }

            var uiCtx = new UiAppContext
            {
                Workspace = workspace,
                CredentialVault = vault,
                PlatformPaths = paths,
                SystemIntegration = new NoSystemIntegration(),
                VaultSync = new VaultSyncService(),
                Dialogs = new NoDialogService(),
                Files = new NoFileTransferService(),
                Theme = new InMemoryThemeService(),
                Notifications = new InlineNotificationService(),
                Dispatcher = new InlineDispatcher(),
                LocalGatewayHost = host,
            };

            var configVm = new ConfigViewModel(uiCtx);
            await configVm.RefreshAsync();
            Assert.Equal("http://***@127.0.0.1:8888", configVm.Proxy);
            Assert.True(configVm.HasConfiguredApiKey);

            // Save an unrelated setting: proxy credentials in config.json MUST remain intact!
            configVm.QueueSize = 24;
            await configVm.SaveAsync();
            Assert.False(configVm.HasError, configVm.ErrorMessage);

            using (JsonDocument onDisk1 = JsonDocument.Parse(File.ReadAllText(resolved.ConfigFile)))
            {
                Assert.Equal(seededProxy, onDisk1.RootElement.GetProperty("proxy").GetString());
                Assert.Equal(24, onDisk1.RootElement.GetProperty("limits").GetProperty("queue_size").GetInt32());
                Assert.Equal("sk-live-seed-key-1234", onDisk1.RootElement.GetProperty("api_key").GetString());
            }

            // Explicitly clear api_key: config.json api_key MUST become empty string!
            configVm.ClearApiKey = true;
            await configVm.SaveAsync();
            Assert.False(configVm.HasError, configVm.ErrorMessage);
            Assert.False(configVm.ClearApiKey);
            Assert.False(configVm.HasConfiguredApiKey);

            using (JsonDocument onDisk2 = JsonDocument.Parse(File.ReadAllText(resolved.ConfigFile)))
            {
                Assert.Equal(string.Empty, onDisk2.RootElement.GetProperty("api_key").GetString());
                Assert.Equal(seededProxy, onDisk2.RootElement.GetProperty("proxy").GetString());
            }

            await workspace.DisposeAsync();
            await host.StopOwnedAsync();
        }
        finally
        {
            if (pid.HasValue) AssertProcessExited(pid.Value);
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
    }

    private sealed class NoDialogService : IDialogService
    {
        public Task<DialogResult> ShowAsync(DialogRequest request) => Task.FromResult(DialogResult.None);
        public Task<bool> ConfirmAsync(string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
        public Task<string?> PromptAsync(string title, string message, string placeholder = "", bool isSecret = false, string? confirmText = null) => Task.FromResult<string?>(null);
        public Task ShowInfoAsync(string title, string message) => Task.CompletedTask;
    }

    private sealed class NoFileTransferService : IFileTransferService
    {
        public Task<bool> SaveBytesAsync(string title, string suggestedFileName, string defaultExtension, byte[] content, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<string?> OpenTextFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<byte[]?> OpenBinaryFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);
    }

    private sealed class NoSystemIntegration : ISystemIntegration
    {
        public bool SupportsTray => false;
        public bool SupportsAutoStart => false;
        public ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask<bool> ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    /// <summary>Waits until the event log holds <paramref name="count"/> events named <paramref name="name"/> and returns the last.</summary>
    private static async Task<JsonElement> WaitForEventAsync(ClientEventLog events, string name, int count)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            JsonElement[] matches = [.. events.ReadLines()
                .Select(static line => JsonDocument.Parse(line).RootElement.Clone())
                .Where(e => e.GetProperty("event").GetString() == name)];
            if (matches.Length >= count)
            {
                return matches[count - 1];
            }

            Assert.True(DateTime.UtcNow < deadline, $"The event log has {matches.Length} of {count} '{name}' events.");
            await Task.Delay(100);
        }
    }

    private static IAcpTransport CreateLocalIpc(string dataDir) =>
        OperatingSystem.IsWindows()
            ? new NamedPipeAcpTransport(dataDir, TimeSpan.FromSeconds(5))
            : new UnixSocketAcpTransport(dataDir, TimeSpan.FromSeconds(5));

    private static ushort ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        ushort port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void PatchPortInConfig(string configFile, ushort port)
    {
        string raw = File.ReadAllText(configFile);
        using JsonDocument doc = JsonDocument.Parse(raw);
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name == "port")
                {
                    writer.WriteNumber("port", port);
                }
                else if (prop.Name == "bind")
                {
                    writer.WriteString("bind", "127.0.0.1");
                }
                else
                {
                    prop.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        File.WriteAllBytes(configFile, ms.ToArray());
    }

    private static void AssertProcessExited(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            Assert.True(p.HasExited, $"Owned gateway PID {pid} is still running after StopOwnedAsync.");
        }
        catch (ArgumentException)
        {
            // Process already gone — expected.
        }
    }
}
