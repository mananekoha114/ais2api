// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json.Nodes;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Xunit;

namespace Ais2Api.Client.Core.Tests;

public sealed class WorkspaceStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ais2api-workspace-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsDocumentAtomically()
    {
        var store = new WorkspaceStore(_dir);
        var saved = new WorkspaceDocument
        {
            Version = 1,
            ActiveProfileId = "remote-demo",
            OnboardingCompleted = true,
            Profiles =
            [
                new GatewayProfile
                {
                    Id = "local-ipc",
                    Name = "Local demo gateway",
                    Kind = GatewayProfileKind.LocalIpc,
                    DataDir = "/var/lib/ais2api/data",
                    AutoConnect = true,
                },
                new GatewayProfile
                {
                    Id = "remote-demo",
                    Name = "Remote demo",
                    Kind = GatewayProfileKind.RemoteWss,
                    RemoteEndpoint = "wss://gateway.example.com:18451/api/acp/v1",
                    CredentialKey = "gateway:remote-demo:admin_key",
                    AutoConnect = false,
                },
            ],
        };

        store.Save(saved);

        WorkspaceDocument loaded = store.Load();
        Assert.Equal(1, loaded.Version);
        Assert.Equal("remote-demo", loaded.ActiveProfileId);
        Assert.True(loaded.OnboardingCompleted);
        Assert.Equal(2, loaded.Profiles.Count);
        Assert.Equal(saved.Profiles[0], loaded.Profiles[0]);
        Assert.Equal(saved.Profiles[1], loaded.Profiles[1]);
        Assert.Equal([WorkspaceStore.FileName], Directory.GetFiles(_dir).Select(Path.GetFileName));

        JsonObject json = JsonNode.Parse(File.ReadAllText(store.FilePath))!.AsObject();
        Assert.Equal(1, (int)json["version"]!);
        Assert.Equal("remote-demo", (string)json["active_profile_id"]!);
        Assert.True((bool)json["onboarding_completed"]!);
    }

    [Fact]
    public void Load_WithoutFile_ReturnsEmptyDefaults()
    {
        var store = new WorkspaceStore(_dir);

        WorkspaceDocument loaded = store.Load();

        Assert.Equal(WorkspaceDocument.CurrentVersion, loaded.Version);
        Assert.Null(loaded.ActiveProfileId);
        Assert.False(loaded.OnboardingCompleted);
        Assert.Empty(loaded.Profiles);
    }

    [Fact]
    public void Load_WhenAutoConnectFieldOmitted_DefaultsToTrue()
    {
        Directory.CreateDirectory(_dir);
        var store = new WorkspaceStore(_dir);
        File.WriteAllText(store.FilePath, """
        {
          "version": 1,
          "active_profile_id": "remote-1",
          "onboarding_completed": true,
          "profiles": [
            {
              "id": "remote-1",
              "name": "Demo remote",
              "kind": "RemoteWss",
              "remote_endpoint": "wss://demo.example.com/api/acp/v1"
            }
          ]
        }
        """);

        WorkspaceDocument loaded = store.Load();

        GatewayProfile profile = Assert.Single(loaded.Profiles);
        Assert.True(profile.AutoConnect);
        Assert.True(loaded.OnboardingCompleted);
    }

    [Fact]
    public void Load_CorruptJson_MovesFileToBadAndReturnsDefaults()
    {
        Directory.CreateDirectory(_dir);
        var store = new WorkspaceStore(_dir);
        File.WriteAllText(store.FilePath, "{ not valid json");

        WorkspaceDocument loaded = store.Load();

        Assert.Empty(loaded.Profiles);
        Assert.False(loaded.OnboardingCompleted);
        Assert.False(File.Exists(store.FilePath));
        Assert.True(File.Exists(store.CorruptFilePath));
    }

    [Theory]
    [InlineData("""{"version":1,"profiles":[{"id":"","name":"Bad","kind":"RemoteWss","remote_endpoint":"wss://demo.example.com/api/acp/v1"}]}""")]
    [InlineData("""{"version":1,"profiles":[{"id":"r1","name":"Bad","kind":"RemoteWss","remote_endpoint":"not-a-uri"}]}""")]
    [InlineData("""{"version":1,"profiles":[{"id":"l1","name":"Bad","kind":"LocalIpc","data_dir":""}]}""")]
    [InlineData("""{"version":1,"profiles":[{"id":"dup","name":"One","kind":"RemoteWss","remote_endpoint":"wss://a.example.com/api/acp/v1"},{"id":"dup","name":"Two","kind":"RemoteWss","remote_endpoint":"wss://b.example.com/api/acp/v1"}]}""")]
    public void Load_InvalidOrDuplicateProfiles_MovesFileToBadAndReturnsDefaults(string json)
    {
        Directory.CreateDirectory(_dir);
        var store = new WorkspaceStore(_dir);
        File.WriteAllText(store.FilePath, json);

        WorkspaceDocument loaded = store.Load();

        Assert.Empty(loaded.Profiles);
        Assert.False(File.Exists(store.FilePath));
        Assert.True(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public async Task LoadIntoMacOsWorkspace_FiltersLocalIpcAndKeepsRemoteProfiles()
    {
        var store = new WorkspaceStore(_dir);
        store.Save(new WorkspaceDocument
        {
            ActiveProfileId = "remote-1",
            OnboardingCompleted = true,
            Profiles =
            [
                new GatewayProfile
                {
                    Id = "local-ipc",
                    Name = "Local",
                    Kind = GatewayProfileKind.LocalIpc,
                    DataDir = "/tmp/demo-data",
                },
                new GatewayProfile
                {
                    Id = "remote-1",
                    Name = "Remote",
                    Kind = GatewayProfileKind.RemoteWss,
                    RemoteEndpoint = "wss://demo.example.com/api/acp/v1",
                },
            ],
        });

        WorkspaceDocument loaded = store.Load();
        await using var macWorkspace = new MultiGatewayWorkspace(new InMemoryCredentialVault(), isMacOsOverride: true);
        int count = macWorkspace.LoadProfilesDocument(loaded.ToProfilesDocument());

        Assert.Equal(1, count);
        Assert.Equal("remote-1", macWorkspace.ActiveGatewayId);
        GatewayWorkspaceEntry only = Assert.Single(macWorkspace.GetGateways());
        Assert.Equal("remote-1", only.Profile.Id);
        Assert.True(loaded.OnboardingCompleted);
    }

    [Fact]
    public async Task FromWorkspace_AndUpdateProfile_PreserveStateAndRaiseEvent()
    {
        await using var workspace = new MultiGatewayWorkspace(new InMemoryCredentialVault(), isMacOsOverride: false);
        workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-1",
            Name = "Demo Remote",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://demo.example.com:18451/api/acp/v1",
            AutoConnect = true,
        });

        GatewayWorkspaceEntry? updatedEvent = null;
        workspace.GatewayUpdated += entry => updatedEvent = entry;

        GatewayWorkspaceEntry entry = workspace.GetGateway("remote-1")!;
        workspace.UpdateProfile(entry.Profile with { AutoConnect = false });

        Assert.NotNull(updatedEvent);
        Assert.Same(entry, updatedEvent);
        Assert.False(entry.Profile.AutoConnect);

        WorkspaceDocument doc = WorkspaceDocument.FromWorkspace(workspace, onboardingCompleted: true);
        Assert.Equal("remote-1", doc.ActiveProfileId);
        Assert.True(doc.OnboardingCompleted);
        Assert.False(Assert.Single(doc.Profiles).AutoConnect);

        Assert.Throws<KeyNotFoundException>(() => workspace.UpdateProfile(new GatewayProfile
        {
            Id = "missing",
            Name = "Missing",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://demo.example.com/api/acp/v1",
        }));
    }

    [Theory]
    [InlineData("wss://api.example.com/api/acp/v1", "https://api.example.com")]
    [InlineData("wss://api.example.com:443/api/acp/v1", "https://api.example.com")]
    [InlineData("wss://api.example.com:8443/api/acp/v1", "https://api.example.com:8443")]
    [InlineData("wss://api.example.com/prefix/api/acp/v1/", "https://api.example.com/prefix")]
    [InlineData("ws://demo.example.com/api/acp/v1", "http://demo.example.com")]
    [InlineData("ws://demo.example.com:18451/sub/api/acp/v1", "http://demo.example.com:18451/sub")]
    [InlineData("https://api.example.com/gateway/", "https://api.example.com/gateway")]
    [InlineData("wss://[::1]:18451/api/acp/v1", "https://[::1]:18451")]
    public void ResolveGatewayHttpBaseUrl_RemoteWss_ConvertsToHttpBase(string remoteEndpoint, string expected)
    {
        var profile = new GatewayProfile
        {
            Id = "remote-1",
            Name = "Demo",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = remoteEndpoint,
        };

        string resolved = PathResolutionRules.ResolveGatewayHttpBaseUrl(profile, "127.0.0.1", 18451);

        Assert.Equal(expected, resolved);
    }

    [Fact]
    public void ResolveGatewayHttpBaseUrl_LocalIpc_UsesBindAndPort()
    {
        var profile = new GatewayProfile
        {
            Id = "local-ipc",
            Name = "Local",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = "/tmp/demo-data",
        };

        Assert.Equal("http://127.0.0.1:19000", PathResolutionRules.ResolveGatewayHttpBaseUrl(profile, "0.0.0.0", 19000));
        Assert.Equal("http://127.0.0.1:18451", PathResolutionRules.ResolveGatewayHttpBaseUrl(profile, null, null));
        Assert.Equal("http://127.0.0.2:18452", PathResolutionRules.ResolveGatewayHttpBaseUrl(null, "127.0.0.2", 18452));
    }
}
