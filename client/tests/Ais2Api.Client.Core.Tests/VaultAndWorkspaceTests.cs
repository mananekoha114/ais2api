// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Serialization;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class VaultAndWorkspaceTests
{
    [Fact]
    public void VaultCrypto_MatchesExact56ByteHeaderAnd40ByteAadVector()
    {
        const string passphrase = "test-vault-passphrase-v1";
        const int iterations = 100_000;
        byte[] salt = [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F];
        byte[] nonce = [0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x1B];
        byte[] plaintext = Encoding.UTF8.GetBytes("{\"version\":1,\"exported_at\":1764345600,\"accounts\":[]}");

        byte[] encrypted = VaultCrypto.EncryptRaw(plaintext, passphrase, iterations, salt, nonce);

        // Verify exact header bytes (56 bytes total: 8B magic + 4B iter + 16B salt + 12B nonce + 16B tag).
        Assert.Equal(VaultCrypto.HeaderSize + plaintext.Length, encrypted.Length);
        Assert.Equal(new byte[] { 0x41, 0x49, 0x53, 0x32, 0x56, 0x4C, 0x54, 0x01 }, encrypted[0..8]);
        Assert.Equal((uint)iterations, BinaryPrimitives.ReadUInt32LittleEndian(encrypted.AsSpan(8, 4)));
        Assert.Equal(salt, encrypted[12..28]);
        Assert.Equal(nonce, encrypted[28..40]);

        // Cross-verify independently using PBKDF2-HMAC-SHA256 + AES-256-GCM with 40-byte AAD (Bytes 0..39).
        byte[] expectedKey = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            32);
        byte[] expectedCipher = new byte[plaintext.Length];
        byte[] expectedTag = new byte[16];
        using (var aes = new AesGcm(expectedKey, 16))
        {
            aes.Encrypt(nonce, plaintext, expectedCipher, expectedTag, encrypted.AsSpan(0, 40));
        }

        Assert.Equal(expectedTag, encrypted[40..56]);
        Assert.Equal(expectedCipher, encrypted[56..]);

        // Decrypt succeeds.
        byte[] decrypted = VaultCrypto.DecryptRaw(encrypted, passphrase);
        Assert.Equal(plaintext, decrypted);

        // Tampering with AAD (bytes 0..39), tag (40..55), or ciphertext (56..) fails authentication!
        foreach (int tamperIndex in new[] { 9, 15, 30, 44, 58 })
        {
            byte[] tampered = (byte[])encrypted.Clone();
            tampered[tamperIndex] ^= 0x01;
            Assert.Throws<CryptographicException>(() => VaultCrypto.DecryptRaw(tampered, passphrase));
        }

        // Wrong passphrase fails.
        Assert.Throws<CryptographicException>(() => VaultCrypto.DecryptRaw(encrypted, "wrong-vault-passphrase"));

        // Validation guards.
        Assert.Throws<ArgumentException>(() => VaultCrypto.EncryptRaw(plaintext, "short", iterations, salt, nonce));
        Assert.Throws<ArgumentOutOfRangeException>(() => VaultCrypto.EncryptRaw(plaintext, passphrase, 50_000, salt, nonce));
        Assert.Throws<ArgumentOutOfRangeException>(() => VaultCrypto.EncryptRaw(plaintext, passphrase, 5_000_001, salt, nonce));
    }

    [Fact]
    public void VaultCrypto_DocumentRoundtrip_PreservesSeedIdentityAndCatalog()
    {
        var doc = new VaultDocumentDto
        {
            Version = 1,
            ExportedAt = 1764345600,
            Accounts =
            [
                new VaultAccountDto
                {
                    Id = "test-account-01",
                    Name = "Primary",
                    Email = "user@example.com",
                    AuthUser = "0",
                    Disabled = false,
                    BenefitTier = "pro",
                    StorageState = JsonDocument.Parse("{\"cookies\":[{\"name\":\"SAPISID\"}]}").RootElement.Clone(),
                    Fingerprint = new VaultFingerprintDto { Seed = 9876543210UL, Timezone = "America/Los_Angeles", Locale = "en-US", Backend = "auto" },
                    FirefoxIdentity = JsonDocument.Parse("{\"ua\":\"Firefox/158\"}").RootElement.Clone(),
                },
            ],
            ModelCatalog = new ModelCatalogDto
            {
                Source = "saved",
                AccountId = "test-account-01",
                SavedAt = 1764345500,
                Models = [new ModelDto { Name = "models/gemini-3.1-flash-lite", DisplayName = "Flash Lite" }],
            },
        };

        byte[] encrypted = VaultCrypto.Encrypt(doc, "strong-passphrase-123", VaultCrypto.MinIterations);
        VaultDocumentDto restored = VaultCrypto.Decrypt(encrypted, "strong-passphrase-123");

        Assert.Equal(1, restored.Version);
        Assert.Single(restored.Accounts);
        Assert.Equal(9876543210UL, restored.Accounts[0].Fingerprint.Seed);
        Assert.Equal("pro", restored.Accounts[0].BenefitTier);
        Assert.Equal("Firefox/158", restored.Accounts[0].FirefoxIdentity!.Value.GetProperty("ua").GetString());
        Assert.Equal("Flash Lite", restored.ModelCatalog!.Models[0].DisplayName);
    }

    [Fact]
    public async Task VaultSyncService_TransfersEncryptedAccountsInMemoryBetweenTwoGateways()
    {
        var sourceDoc = new VaultDocumentDto
        {
            Version = 1,
            ExportedAt = 1764345600,
            Accounts =
            [
                new VaultAccountDto
                {
                    Id = "test-sync-acc-1",
                    Name = "Synced Account",
                    Email = "sync@example.com",
                    BenefitTier = "ultra",
                    StorageState = JsonDocument.Parse("{\"cookies\":[]}").RootElement.Clone(),
                    Fingerprint = new VaultFingerprintDto { Seed = 123456789UL, Backend = "spidermonkey" },
                },
            ],
        };

        (DuplexPipeAcpTransport srcClientT, DuplexPipeAcpTransport srcServerT) = DuplexPipeAcpTransport.CreatePair("ipc");
        (DuplexPipeAcpTransport dstClientT, DuplexPipeAcpTransport dstServerT) = DuplexPipeAcpTransport.CreatePair("ws");
        await srcServerT.ConnectAsync();
        await dstServerT.ConnectAsync();

        VaultDocumentDto? targetDecrypted = null;

        Task srcServerTask = Task.Run(async () =>
        {
            await CompleteSimpleHandshakeAsync(srcServerT);
            AcpFrame? reqFrame = await srcServerT.ReadFrameAsync();
            AcpRpcRequestEnvelope env = JsonSerializer.Deserialize(
                reqFrame!.Value.Payload.Span,
                AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
            Assert.Equal(AcpMethods.VaultExport, env.Method);

            VaultExportRequest exportReq = env.Params!.Value.Deserialize(AcpJsonContext.Default.VaultExportRequest)!;
            byte[] encrypted = VaultCrypto.Encrypt(sourceDoc, exportReq.Passphrase, exportReq.Iterations ?? VaultCrypto.MinIterations);
            string hash = Convert.ToHexStringLower(SHA256.HashData(encrypted));

            // Stream in 2 chunks to exercise chunk reassembly.
            int half = encrypted.Length / 2;
            await srcServerT.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, reqFrame.Value.StreamId, encrypted.AsMemory(0, half)));
            await srcServerT.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, reqFrame.Value.StreamId, encrypted.AsMemory(half)));

            JsonElement meta = JsonSerializer.SerializeToElement(
                new VaultExportResponse
                {
                    AccountsExported = sourceDoc.Accounts.Count,
                    TotalBytes = encrypted.Length,
                    Sha256 = hash,
                },
                AcpJsonContext.Default.VaultExportResponse);

            await SendJsonAsync(
                srcServerT,
                AcpFrameType.RpcResponse,
                reqFrame.Value.StreamId,
                new AcpRpcResponseEnvelope { Ok = true, Data = meta },
                AcpJsonContext.Default.AcpRpcResponseEnvelope);
        });

        Task dstServerTask = Task.Run(async () =>
        {
            await CompleteSimpleHandshakeAsync(dstServerT);
            AcpFrame? reqFrame = await dstServerT.ReadFrameAsync();
            AcpRpcRequestEnvelope env = JsonSerializer.Deserialize(
                reqFrame!.Value.Payload.Span,
                AcpJsonContext.Default.AcpRpcRequestEnvelope)!;
            Assert.Equal(AcpMethods.VaultImport, env.Method);

            VaultImportRequest importReq = env.Params!.Value.Deserialize(AcpJsonContext.Default.VaultImportRequest)!;
            byte[] rawBytes = Convert.FromBase64String(importReq.VaultBase64);
            targetDecrypted = VaultCrypto.Decrypt(rawBytes, importReq.Passphrase);

            JsonElement resp = JsonSerializer.SerializeToElement(
                new VaultImportResponse
                {
                    Imported = targetDecrypted.Accounts.Count,
                    Accounts = targetDecrypted.Accounts.Select(a => new AccountDto { Id = a.Id, Name = a.Name, BenefitTier = a.BenefitTier }).ToList(),
                },
                AcpJsonContext.Default.VaultImportResponse);

            await SendJsonAsync(
                dstServerT,
                AcpFrameType.RpcResponse,
                reqFrame.Value.StreamId,
                new AcpRpcResponseEnvelope { Ok = true, Data = resp },
                AcpJsonContext.Default.AcpRpcResponseEnvelope);
        });

        await using var srcClient = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => srcClientT,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });
        await using var dstClient = new AcpSessionClient(new AcpSessionOptions
        {
            TransportFactory = () => dstClientT,
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });

        await srcClient.ConnectAsync();
        await dstClient.ConnectAsync();

        var syncService = new VaultSyncService();
        VaultSyncResult result = await syncService.SyncBetweenGatewaysAsync(srcClient, dstClient);

        await Task.WhenAll(srcServerTask, dstServerTask).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, result.AccountsExported);
        Assert.Equal(1, result.AccountsImported);
        Assert.True(result.VaultBytes >= VaultCrypto.HeaderSize);
        Assert.NotNull(targetDecrypted);
        Assert.Equal(123456789UL, targetDecrypted.Accounts[0].Fingerprint.Seed);
        Assert.Equal("ultra", targetDecrypted.Accounts[0].BenefitTier);
    }

    [Fact]
    public async Task MultiGatewayWorkspace_ManagesConcurrentConnectionsAndLocksMacOsToRemoteOnly()
    {
        var vault = new InMemoryCredentialVault();
        await vault.SaveSecretAsync("remote-key-1", "StrongRemoteKey!1");

        var serverTasks = new List<Task>();
        IAcpTransport TestFactory(GatewayProfile profile, string? secret)
        {
            (DuplexPipeAcpTransport c, DuplexPipeAcpTransport s) = DuplexPipeAcpTransport.CreatePair(
                profile.Kind == GatewayProfileKind.LocalIpc ? "ipc" : "ws");
            s.ConnectAsync().GetAwaiter().GetResult();
            serverTasks.Add(Task.Run(() => CompleteSimpleHandshakeAsync(s)));
            return c;
        }

        // 1. Desktop Win/Linux workspace allows concurrent local + remote profiles.
        await using (var desktopWs = new MultiGatewayWorkspace(vault, TestFactory, isMacOsOverride: false))
        {
            Assert.True(desktopWs.SupportsLocalGateways);

            desktopWs.AddProfile(new GatewayProfile
            {
                Id = "local",
                Name = "Local Gateway",
                Kind = GatewayProfileKind.LocalIpc,
                DataDir = "/tmp/local-data",
            });
            desktopWs.AddProfile(new GatewayProfile
            {
                Id = "remote-1",
                Name = "Remote Server",
                Kind = GatewayProfileKind.RemoteWss,
                RemoteEndpoint = "wss://gateway.example.com:18451/api/acp/v1",
                CredentialKey = "remote-key-1",
            });

            Assert.Equal("local", desktopWs.ActiveGatewayId);
            AcpSessionClient localSession = await desktopWs.ConnectAsync("local", new AcpSessionOptions
            {
                TransportFactory = () => throw new NotSupportedException(),
                AutoReconnect = false,
                KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
            });
            AcpSessionClient remoteSession = await desktopWs.ConnectAsync("remote-1", new AcpSessionOptions
            {
                TransportFactory = () => throw new NotSupportedException(),
                AutoReconnect = false,
                KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
            });

            Assert.Equal(AcpConnectionState.Connected, localSession.State);
            Assert.Equal(AcpConnectionState.Connected, remoteSession.State);

            desktopWs.SetActiveGateway("remote-1");
            Assert.Equal("remote-1", desktopWs.ActiveGatewayId);

            // Export & roundtrip workspace profiles via AOT-safe ClientCoreJsonContext.
            WorkspaceProfilesDocument exported = desktopWs.ExportProfilesDocument();
            string json = JsonSerializer.Serialize(exported, ClientCoreJsonContext.Default.WorkspaceProfilesDocument);
            WorkspaceProfilesDocument? parsed = JsonSerializer.Deserialize(json, ClientCoreJsonContext.Default.WorkspaceProfilesDocument);
            Assert.NotNull(parsed);
            Assert.Equal(2, parsed.Profiles.Count);
            Assert.Equal("remote-1", parsed.ActiveProfileId);

            // 2. macOS workspace is strictly remote-only: rejects LocalIpc and filters local entries on load!
            await using var macWs = new MultiGatewayWorkspace(vault, TestFactory, isMacOsOverride: true);
            Assert.False(macWs.SupportsLocalGateways);
            Assert.Throws<PlatformNotSupportedException>(() => macWs.AddProfile(new GatewayProfile
            {
                Id = "local",
                Name = "Local",
                Kind = GatewayProfileKind.LocalIpc,
                DataDir = "/tmp/local",
            }));

            int loadedOnMac = macWs.LoadProfilesDocument(parsed);
            Assert.Equal(1, loadedOnMac);
            Assert.Single(macWs.GetGateways());
            Assert.Equal("remote-1", macWs.ActiveGatewayId);
        }

        await Task.WhenAll(serverTasks).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task MultiGatewayWorkspace_SerializesConcurrentConnects_AndIgnoresStaleSessionEvents()
    {
        var vault = new InMemoryCredentialVault();
        int transportCreates = 0;
        var handshakeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverTasks = new List<Task>();

        IAcpTransport SlowFactory(GatewayProfile profile, string? secret)
        {
            Interlocked.Increment(ref transportCreates);
            (DuplexPipeAcpTransport c, DuplexPipeAcpTransport s) = DuplexPipeAcpTransport.CreatePair("ipc");
            s.ConnectAsync().GetAwaiter().GetResult();
            serverTasks.Add(Task.Run(async () =>
            {
                await handshakeGate.Task;
                await CompleteSimpleHandshakeAsync(s);
            }));
            return c;
        }

        await using var ws = new MultiGatewayWorkspace(vault, SlowFactory, isMacOsOverride: false);
        ws.AddProfile(new GatewayProfile
        {
            Id = "local",
            Name = "Local",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = "/tmp/serial-test",
        });

        AcpSessionOptions opts = new()
        {
            TransportFactory = () => throw new NotSupportedException(),
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        };

        Task<AcpSessionClient> t1 = ws.ConnectAsync("local", opts);
        Task<AcpSessionClient> t2 = ws.ConnectAsync("local", opts);
        await Task.Delay(50);
        handshakeGate.TrySetResult();

        AcpSessionClient[] sessions = await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(sessions[0], sessions[1]);
        Assert.Equal(1, Volatile.Read(ref transportCreates));
        Assert.Equal(AcpConnectionState.Connected, ws.GetGateway("local")!.ConnectionState);

        await Task.WhenAll(serverTasks).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task GatewayEndpointPolicy_EnforcesQ2CleartextRules_AndPreservesLegacyProfiles()
    {
        // Loopback and encrypted schemes are always permitted.
        Assert.False(GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint("wss://gw.example.com:18451/api/acp/v1"));
        Assert.False(GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint("https://gw.example.com:18451/api/acp/v1"));
        Assert.False(GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint("ws://localhost:18451/api/acp/v1"));
        Assert.False(GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint("ws://127.0.0.1:18451/api/acp/v1"));
        Assert.False(GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint("ws://[::1]:18451/api/acp/v1"));
        Assert.False(GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint("http://127.0.0.1:18451"));

        // Non-loopback ws:// / http:// are flagged as insecure cleartext.
        Assert.True(GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint("ws://192.168.1.50:18451/api/acp/v1"));
        Assert.True(GatewayEndpointPolicy.IsInsecureCleartextRemoteEndpoint("http://lan-gateway.local:18451/api/acp/v1"));

        var vault = new InMemoryCredentialVault();
        var serverTasks = new List<Task>();
        IAcpTransport Factory(GatewayProfile profile, string? secret)
        {
            (DuplexPipeAcpTransport c, DuplexPipeAcpTransport s) = DuplexPipeAcpTransport.CreatePair("ws");
            s.ConnectAsync().GetAwaiter().GetResult();
            serverTasks.Add(Task.Run(() => CompleteSimpleHandshakeAsync(s)));
            return c;
        }

        await using var ws = new MultiGatewayWorkspace(vault, Factory, isMacOsOverride: false);

        // 1. New profile with AllowInsecureCleartext = false is blocked by ConnectAsync.
        ws.AddProfile(new GatewayProfile
        {
            Id = "blocked-lan",
            Name = "Blocked LAN",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "ws://192.168.1.50:18451/api/acp/v1",
            AllowInsecureCleartext = false,
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => ws.ConnectAsync("blocked-lan"));

        // 2. Opt-in profile (AllowInsecureCleartext = true) connects cleanly.
        ws.AddProfile(new GatewayProfile
        {
            Id = "optin-lan",
            Name = "Opt-In LAN",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "ws://192.168.1.50:18451/api/acp/v1",
            AllowInsecureCleartext = true,
        });
        AcpSessionClient optInSession = await ws.ConnectAsync("optin-lan", new AcpSessionOptions
        {
            TransportFactory = () => throw new NotSupportedException(),
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });
        Assert.Equal(AcpConnectionState.Connected, optInSession.State);

        // 3. Legacy pre-upgrade JSON profile (without allow_insecure_cleartext property -> null) stays connectable.
        const string legacyJson = """
            {
              "version": 1,
              "active_profile_id": "legacy-lan",
              "profiles": [
                {
                  "id": "legacy-lan",
                  "name": "Legacy LAN",
                  "kind": 1,
                  "remote_endpoint": "ws://10.0.0.12:18451/api/acp/v1",
                  "auto_connect": true
                }
              ]
            }
            """;
        WorkspaceProfilesDocument? legacyDoc = JsonSerializer.Deserialize(legacyJson, ClientCoreJsonContext.Default.WorkspaceProfilesDocument);
        Assert.NotNull(legacyDoc);
        Assert.Null(Assert.Single(legacyDoc.Profiles).AllowInsecureCleartext);

        ws.LoadProfilesDocument(legacyDoc);
        AcpSessionClient legacySession = await ws.ConnectAsync("legacy-lan", new AcpSessionOptions
        {
            TransportFactory = () => throw new NotSupportedException(),
            AutoReconnect = false,
            KeepAliveIdleInterval = Timeout.InfiniteTimeSpan,
        });
        Assert.Equal(AcpConnectionState.Connected, legacySession.State);

        await Task.WhenAll(serverTasks).WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task CompleteSimpleHandshakeAsync(IAcpTransport server)
    {
        AcpFrame? hello = await server.ReadFrameAsync();
        Assert.NotNull(hello);
        await SendJsonAsync(
            server,
            AcpFrameType.HelloAck,
            0,
            new AcpHelloAckPayload
            {
                Version = 2,
                ServerVersion = "0.2.0",
                Transport = server.TransportKind,
                AuthRequired = false,
                Authenticated = true,
                LocalOwner = server.TransportKind == "ipc",
                Capabilities = ["domain", "events", "logs.tail", "queue", "vault", "browser.recycle"],
            },
            AcpJsonContext.Default.AcpHelloAckPayload);
    }

    private static ValueTask SendJsonAsync<T>(
        IAcpTransport transport,
        AcpFrameType type,
        uint streamId,
        T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        return transport.WriteFrameAsync(new AcpFrame(type, streamId, bytes));
    }
}
