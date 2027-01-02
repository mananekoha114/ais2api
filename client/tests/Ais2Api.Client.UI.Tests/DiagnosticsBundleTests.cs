// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The one-click diagnostics bundle: what it collects with and without a connection, and what it never holds.</summary>
public sealed class DiagnosticsBundleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ais2api-bundle-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Connected_BundleHoldsTheReportAndTheEndsOfTheGatewayLogs()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        // A service log over the read window: the first, partial line is dropped and JSON records are left out.
        var service = new StringBuilder();
        for (int i = 0; service.Length < LogTailReader.MaxTailBytes + 64 * 1024; i++)
        {
            service.Append("filler line ").Append(i).Append(' ').Append('x', 80).Append('\n');
            service.Append("{\"timestamp\":1,\"event\":\"http_request\",\"status\":200}\n");
        }

        service.Append("FATAL: worker crashed while serving planted.person@example.com\n");
        gateway.RawLogs["service"] = (Encoding.UTF8.GetBytes(service.ToString()), 1_796_000_000);
        gateway.RawLogs["camoufox-older.log"] = (Encoding.UTF8.GetBytes("older browser log\n"), 1_796_000_000);
        gateway.RawLogs["camoufox-newer.log"] = (Encoding.UTF8.GetBytes("newer browser log\nproxy 203.0.113.9 refused\n"), 1_796_000_500);

        var (ctx, _, files, _, _, host) = TestContextFactory.Create((_, _) => gateway.ClientTransport);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();

        var dialog = new DiagnosticsBundleDialogViewModel(ctx);
        Assert.False(dialog.CanSubmit);
        await dialog.PrepareAsync();
        Assert.True(dialog.CanSubmit);
        Assert.Equal(DiagnosticsReportSource.Connection, dialog.Material!.GatewayReportSource);
        Assert.Equal(0, host.DiagnosticsReportCount);
        Assert.Equal(Tr.BundleViaConnection, dialog.Sections[0].Status);

        Assert.True(await dialog.SubmitAsync());
        Assert.EndsWith(".zip", files.LastSavedFileName, StringComparison.Ordinal);
        Assert.StartsWith("ais2api-diagnostics-", files.LastSavedFileName, StringComparison.Ordinal);
        Assert.Contains(ctx.Notifications.Active, static n => n.Title == Tr.DiagnosticsBundleSaved);

        Dictionary<string, string> zip = ReadZip(files.LastSavedBytes!);
        Assert.Equal("README.txt", zip.Keys.First());
        Assert.Contains("gateway/report.json", zip.Keys);
        Assert.Contains("client/environment.json", zip.Keys);
        Assert.Contains("client/settings.json", zip.Keys);
        Assert.Contains("client/workspace.json", zip.Keys);
        Assert.DoesNotContain("description.txt", zip.Keys);

        using JsonDocument report = JsonDocument.Parse(zip["gateway/report.json"]);
        Assert.Equal(2, report.RootElement.GetProperty("format").GetInt32());
        Assert.Equal(3, report.RootElement.GetProperty("timeline").GetArrayLength());

        string[] serviceLines = zip[DiagnosticsBundleService.ServiceLogPath].TrimEnd('\n').Split('\n');
        Assert.Equal(LogTailReader.DefaultMaxLines, serviceLines.Length);
        Assert.All(serviceLines, static line => Assert.False(line.StartsWith('{')));
        Assert.Equal("FATAL: worker crashed while serving <email>", serviceLines[^1]);
        Assert.True(gateway.RawLogReads > 2, "The service log is read in several chunks.");

        Assert.Equal("newer browser log\nproxy <ip> refused\n", zip[DiagnosticsBundleService.BrowserLogPath]);

        Dictionary<string, string> manifest = Manifest(zip);
        Assert.Equal("ok", manifest["gateway/report.json"]);
        Assert.Equal("ok", manifest[DiagnosticsBundleService.ServiceLogPath]);
        Assert.Equal("ok", manifest[DiagnosticsBundleService.BrowserLogPath]);
        Assert.Equal("skipped:empty", manifest[DiagnosticsBundleService.EventsPath]);

        using JsonDocument manifestDoc = JsonDocument.Parse(zip["manifest.json"]);
        JsonElement dbgMeta = manifestDoc.RootElement.GetProperty("debug_logging");
        Assert.False(dbgMeta.GetProperty("active").GetBoolean());
        Assert.Equal("info", dbgMeta.GetProperty("effective_level").GetString());
        Assert.Equal("errors", dbgMeta.GetProperty("configured_http_audit").GetString());
    }

    [Fact]
    public async Task OfflineLocal_UsesTheCommandLineAndReadsTheLogsFromDisk()
    {
        PlatformPaths paths = CreateLocalTree();
        File.WriteAllText(paths.ServiceLogFile, "{\"event\":\"listening\"}\nfatal: bind failed\n");
        Directory.CreateDirectory(Path.Combine(paths.DataDir, "logs"));
        string older = Path.Combine(paths.DataDir, "logs", "camoufox-1.log");
        string newer = Path.Combine(paths.DataDir, "logs", "camoufox-2.log");
        File.WriteAllText(older, "older\n");
        File.WriteAllText(newer, "newer\n");
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddHours(-1));

        var (ctx, _, files, _, _, host) = TestContextFactory.Create(static (_, _) => throw new InvalidOperationException("offline"));
        host.PathsOverride = paths;

        var dialog = new DiagnosticsBundleDialogViewModel(ctx);
        await dialog.PrepareAsync();

        Assert.Equal(1, host.DiagnosticsReportCount);
        Assert.Equal(DiagnosticsReportSource.LocalCli, dialog.Material!.GatewayReportSource);
        Assert.Equal(Tr.BundleViaLocalCli, dialog.Sections[0].Status);
        Assert.True(await dialog.SubmitAsync());

        Dictionary<string, string> zip = ReadZip(files.LastSavedBytes!);
        Assert.Contains("\"ais2api-diagnostics\"", zip["gateway/report.json"], StringComparison.Ordinal);
        Assert.Equal("fatal: bind failed\n", zip[DiagnosticsBundleService.ServiceLogPath]);
        Assert.Equal("newer\n", zip[DiagnosticsBundleService.BrowserLogPath]);
    }

    [Fact]
    public async Task OfflineRemote_SkipsTheGatewayWithAReason()
    {
        var (ctx, _, files, _, _, host) = TestContextFactory.Create(static (_, _) => throw new InvalidOperationException("offline"));
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-1",
            Name = "Remote",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://remote.example.com/api/acp/v1",
        });
        ctx.Workspace.SetActiveGateway("remote-1");

        var dialog = new DiagnosticsBundleDialogViewModel(ctx);
        await dialog.PrepareAsync();

        Assert.Equal(0, host.DiagnosticsReportCount);
        Assert.Equal("skipped:remote_not_connected", dialog.Material!.GatewayReportStatus);
        Assert.Equal(Tr.BundleSkipRemoteNotConnected, dialog.Sections[0].Status);
        Assert.True(await dialog.SubmitAsync());

        Dictionary<string, string> zip = ReadZip(files.LastSavedBytes!);
        Assert.DoesNotContain("gateway/report.json", zip.Keys);
        Dictionary<string, string> manifest = Manifest(zip);
        Assert.Equal("skipped:remote_not_connected", manifest["gateway/report.json"]);
        Assert.Equal("skipped:remote_not_connected", manifest[DiagnosticsBundleService.ServiceLogPath]);
        Assert.Contains(Tr.SummaryGatewayMissing(Tr.BundleSkipRemoteNotConnected), zip["summary.txt"], StringComparison.Ordinal);
        Assert.DoesNotContain("remote.example.com", string.Concat(zip.Values), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailedReport_IsShownWithItsRedactedReason_AndTheRestIsStillSaved()
    {
        var (ctx, _, files, _, _, host) = TestContextFactory.Create(static (_, _) => throw new InvalidOperationException("offline"));
        host.PathsOverride = CreateLocalTree();
        host.DiagnosticsReportError = new InvalidOperationException("cannot open /home/plantedlinux/data/state.sqlite3");

        var dialog = new DiagnosticsBundleDialogViewModel(ctx);
        await dialog.PrepareAsync();

        Assert.Equal("error:failed", dialog.Material!.GatewayReportStatus);
        Assert.Equal(Tr.BundleCollectFailed("cannot open ~/data/state.sqlite3"), dialog.Sections[0].Status);
        Assert.True(await dialog.SubmitAsync());
        Assert.Equal("error:failed", Manifest(ReadZip(files.LastSavedBytes!))["gateway/report.json"]);
    }

    [Fact]
    public async Task CancellingTheSaveDialog_KeepsTheDialogOpenWithoutANotification()
    {
        var (ctx, _, files, _, _, host) = TestContextFactory.Create(static (_, _) => throw new InvalidOperationException("offline"));
        host.PathsOverride = CreateLocalTree();
        files.SaveResult = false;

        var dialog = new DiagnosticsBundleDialogViewModel(ctx);
        await dialog.PrepareAsync();

        Assert.False(await dialog.SubmitAsync());
        Assert.Equal(1, files.SaveCount);
        Assert.Empty(ctx.Notifications.Active);
        Assert.True(dialog.CanSubmit);
    }

    [Fact]
    public async Task WithoutLogExcerpts_TheZipHasNoLogs_AndTheDescriptionGoesInAsWritten()
    {
        PlatformPaths paths = CreateLocalTree();
        File.WriteAllText(paths.ServiceLogFile, "fatal: bind failed\n");
        var (ctx, _, files, _, _, host) = TestContextFactory.Create(static (_, _) => throw new InvalidOperationException("offline"));
        host.PathsOverride = paths;

        var dialog = new DiagnosticsBundleDialogViewModel(ctx) { IncludeLogs = false, Description = "  Export fails after login.  " };
        await dialog.PrepareAsync();
        Assert.True(await dialog.SubmitAsync());

        Dictionary<string, string> zip = ReadZip(files.LastSavedBytes!);
        Assert.DoesNotContain(zip.Keys, static name => name.StartsWith("logs/", StringComparison.Ordinal));
        Assert.Equal("skipped:not_selected", Manifest(zip)[DiagnosticsBundleService.ServiceLogPath]);
        Assert.Equal("Export fails after login.\n", zip["description.txt"]);
        Assert.Contains(Tr.SummaryDescription("Export fails after login."), zip["summary.txt"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopySummary_HoldsVersionsConnectionAccountsAndRecentFailures()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        var (ctx, _, _, _, sys, _) = TestContextFactory.Create((_, _) => gateway.ClientTransport);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();

        var dialog = new DiagnosticsBundleDialogViewModel(ctx);
        Assert.False(dialog.CopySummaryCommand.CanExecute(null));
        await dialog.PrepareAsync();
        Assert.True(dialog.CopySummaryCommand.CanExecute(null));
        await dialog.CopySummaryCommand.ExecuteAsync(null);

        string summary = sys.LastCopiedText!;
        string[] lines = summary.TrimEnd('\n').Split('\n');
        Assert.StartsWith(Tr.SummaryClient(AppInfo.Version), lines[1], StringComparison.Ordinal);
        Assert.Equal(Tr.SummaryGateway($"0.2.0 · windows-x64 · {Tr.SummaryServiceRunning} · {Tr.SummaryBackend("auto")}"), lines[2]);
        Assert.Equal(Tr.SummaryConnection(Tr.LocalGatewayIpc, Tr.GatewayConnected), lines[3]);
        Assert.Equal(Tr.SummaryAccounts(3, 1, 1), lines[4]);
        Assert.Equal(Tr.SummaryGatewayFailures, lines[5]);
        Assert.EndsWith("browser_failure page_crashed account-3", lines[6], StringComparison.Ordinal);
        Assert.EndsWith("account_failure 429 gemini-3.1-pro-preview account-3", lines[7], StringComparison.Ordinal);
        Assert.Equal(Tr.SummaryClientErrors, lines[8]);
        Assert.Equal(Tr.SummaryNone, lines[9]);
        Assert.Contains(ctx.Notifications.Active, static n => n.Title == Tr.SummaryCopied);
    }

    [Fact]
    public async Task ThePageButtonOpensTheDialog_WithoutAConnection()
    {
        var (ctx, dialogs, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new InvalidOperationException("offline"));
        dialogs.ConfirmResult = false;
        var diagnostics = new DiagnosticsViewModel(ctx);

        await diagnostics.ExportDiagnosticsAsync();

        DialogRequest request = Assert.Single(dialogs.Requests);
        Assert.IsType<DiagnosticsBundleDialogViewModel>(request.Content);
        Assert.Equal(Tr.SaveBundle, request.PrimaryText);
        Assert.False(diagnostics.HasError);
    }

    [Fact]
    public async Task Settings_ClearsTheDiagnosticRecordsAfterConfirming()
    {
        var events = new RecordingClientEventLog();
        events.Record(ClientEventLevel.Info, "client", "client_started");
        var (ctx, dialogs, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new InvalidOperationException("offline"), diagnostics: events);
        var settings = new SettingsViewModel(ctx);

        dialogs.ConfirmResult = false;
        await settings.ClearDiagnosticRecordsAsync();
        Assert.Single(events.Events);

        dialogs.ConfirmResult = true;
        await settings.ClearDiagnosticRecordsAsync();
        Assert.Empty(events.Events);
        Assert.Equal([Tr.ClearDiagnosticRecords, Tr.ClearDiagnosticRecords], dialogs.ConfirmTitles);
        Assert.Contains(ctx.Notifications.Active, static n => n.Title == Tr.DiagnosticRecordsCleared);
    }

    [Fact]
    public async Task PlantedSecretsAndPrivateFiles_NeverReachTheZip()
    {
        // A local install full of things that must stay out: credentials, raw configuration,
        // databases, refused-page captures, and logs and records with secrets in them.
        PlatformPaths paths = CreateLocalTree();
        string[] forbiddenFiles =
        [
            Path.Combine(paths.ClientStateDir, "credentials.dpapi"),
            Path.Combine(paths.ClientStateDir, "vault.enc"),
            Path.Combine(paths.ClientStateDir, "vault.key"),
            Path.Combine(paths.ClientStateDir, "vault.keystore.json"),
            Path.Combine(paths.ClientStateDir, "workspace.json"),
            Path.Combine(paths.DataDir, "state.sqlite3"),
            Path.Combine(paths.DataDir, "usage.sqlite3"),
            Path.Combine(paths.DataDir, "logs", "camoufox-1-refused.json"),
            Path.Combine(paths.DataDir, "logs", "camoufox-1-refused.png"),
        ];
        Directory.CreateDirectory(Path.Combine(paths.DataDir, "logs"));
        foreach (string file in forbiddenFiles)
        {
            File.WriteAllText(file, "planted-private-file-content");
        }

        File.WriteAllText(paths.ConfigFile, """{"api_key":"sk-plantedConfigKey0123456789","admin_key":"planted-admin-key"}""");
        File.WriteAllText(paths.ServiceLogFile, string.Join('\n',
            "login failed for planted.person@example.com",
            "cookie SAPISID=planted-sapisid-value; __Secure-3PSID=planted-3psid-value",
            @"cannot open C:\Users\PlantedUser\AppData\Local\ais2api\data\state.sqlite3",
            "upstream https://planted-proxy.example.net:8443/relay?token=planted-query-token failed",
            "account acc_0123abcd4567ef89 refused") + "\n");
        File.WriteAllText(Path.Combine(paths.DataDir, "logs", "camoufox-1.log"),
            "Authorization: Bearer planted-bearer-token\nconnecting to 198.51.100.77 from PLANTED-PC\n");

        var redactor = new DiagnosticsRedactor("PlantedUser", "PLANTED-PC", @"C:\Users\PlantedUser");
        var events = new ClientEventLog(paths.ClientStateDir, "0.0.0-test", redactor);
        events.Record(ClientEventLevel.Warning, "connection", "connection_failed",
            ("message", "wss://planted-gateway.example.net:18451 refused planted.person@example.com"));
        events.RecordException("operation", "operation_failed",
            new InvalidOperationException(@"token=planted-exception-token at C:\Users\PlantedUser\Desktop"));
        events.WriteCrashReport(new InvalidOperationException("password=planted-crash-password"), "test", terminating: false);

        var (ctx, _, files, _, _, host) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("offline"),
            diagnostics: events);
        host.PathsOverride = paths;
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = WorkspaceConnectViewModel.LocalProfileId,
            Name = "Planted Local Name",
            Kind = GatewayProfileKind.LocalIpc,
            DataDir = paths.DataDir,
        });
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-1",
            Name = "Planted Remote Name",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://planted-gateway.example.net/api/acp/v1",
        });
        ctx.Workspace.SetGatewayError("remote-1", "TLS failed for planted-gateway.example.net (planted.person@example.com)");
        ctx.Workspace.SetActiveGateway(WorkspaceConnectViewModel.LocalProfileId);

        var dialog = new DiagnosticsBundleDialogViewModel(ctx, new DiagnosticsBundleService(ctx, redactor))
        {
            Description = "Happens every time.",
        };
        await dialog.PrepareAsync();
        Assert.True(await dialog.SubmitAsync());

        Dictionary<string, string> zip = ReadZip(files.LastSavedBytes!);
        string[] allowed =
        [
            "README.txt", "manifest.json", "summary.txt", "description.txt", "gateway/report.json",
            "client/environment.json", "client/settings.json", "client/workspace.json", "client/events.jsonl",
            DiagnosticsBundleService.ServiceLogPath, DiagnosticsBundleService.BrowserLogPath,
        ];
        Assert.All(zip.Keys, name => Assert.True(
            allowed.Contains(name) || (name.StartsWith("client/crashes/crash-", StringComparison.Ordinal) && name.EndsWith(".txt", StringComparison.Ordinal)),
            $"Unexpected file in the bundle: {name}"));
        Assert.Single(zip.Keys, static name => name.StartsWith("client/crashes/", StringComparison.Ordinal));

        string[] planted =
        [
            "planted-private-file-content", "plantedConfigKey", "planted-admin-key", "planted.person",
            "planted-sapisid-value", "planted-3psid-value", "PlantedUser", "planted-proxy", "planted-query-token",
            "acc_0123abcd", "planted-bearer-token", "198.51.100.77", "PLANTED-PC", "planted-gateway",
            "planted-exception-token", "planted-crash-password", "Planted Local Name", "Planted Remote Name",
        ];
        foreach ((string name, string text) in zip)
        {
            foreach (string secret in planted)
            {
                Assert.False(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{name} holds '{secret}':\n{text}");
            }
        }

        // The redacted lines are still there to read.
        Assert.Contains("login failed for <email>", zip[DiagnosticsBundleService.ServiceLogPath], StringComparison.Ordinal);
        Assert.Contains("SAPISID=***", zip[DiagnosticsBundleService.ServiceLogPath], StringComparison.Ordinal);
        Assert.Contains("connection_failed", zip["client/events.jsonl"], StringComparison.Ordinal);
        Assert.Contains("\"remote_wss\"", zip["client/workspace.json"], StringComparison.Ordinal);
        Assert.Equal("Happens every time.\n", zip["description.txt"]);
    }

    [Fact]
    public async Task SettingsExport_RedactsHostOverridePathsAndSecretExtraEnvValues()
    {
        PlatformPaths paths = CreateLocalTree();
        var redactor = new DiagnosticsRedactor("PlantedUser", "PLANTED-PC", @"C:\Users\PlantedUser");
        var (ctx, _, files, _, _, host) = TestContextFactory.Create(
            static (_, _) => throw new InvalidOperationException("offline"));
        host.PathsOverride = paths;
        ctx.Settings.Update(s => s with
        {
            LocalGatewayExecutableOverride = @"C:\Users\PlantedUser\secret-bin\ais2api.exe",
            LocalGatewayConfigFileOverride = @"C:\Users\PlantedUser\secret-cfg\config.json",
            LocalGatewayExtraEnv = new Dictionary<string, string>
            {
                ["AIS2API_CONSOLE_FORMAT"] = "json",
                ["AIS2API_API_KEY"] = "planted-extra-env-secret",
                ["HTTPS_PROXY"] = "http://user:pass@proxy.internal:8080",
            },
        });

        var dialog = new DiagnosticsBundleDialogViewModel(ctx, new DiagnosticsBundleService(ctx, redactor));
        await dialog.PrepareAsync();
        Assert.True(await dialog.SubmitAsync());

        Dictionary<string, string> zip = ReadZip(files.LastSavedBytes!);
        string settingsJson = zip["client/settings.json"];

        Assert.DoesNotContain("secret-bin", settingsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-cfg", settingsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("planted-extra-env-secret", settingsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("user:pass", settingsJson, StringComparison.Ordinal);
        Assert.Contains("\"has_local_gateway_executable_override\": true", settingsJson, StringComparison.Ordinal);
        Assert.Contains("\"has_local_gateway_config_file_override\": true", settingsJson, StringComparison.Ordinal);
        Assert.Contains("\"AIS2API_CONSOLE_FORMAT\": \"json\"", settingsJson, StringComparison.Ordinal);
        Assert.Contains("\"AIS2API_API_KEY\": \"[REDACTED]\"", settingsJson, StringComparison.Ordinal);
        Assert.Contains("\"HTTPS_PROXY\": \"[REDACTED]\"", settingsJson, StringComparison.Ordinal);
    }

    private PlatformPaths CreateLocalTree()
    {
        string app = Path.Combine(_root, "app");
        string data = Path.Combine(app, "data");
        string client = Path.Combine(data, "client");
        Directory.CreateDirectory(client);
        return new PlatformPaths
        {
            AppDir = app,
            IsPortable = true,
            ConfigFile = Path.Combine(app, "config.json"),
            DataDir = data,
            ClientStateDir = client,
            ServiceLogFile = Path.Combine(data, "service.log"),
            ServiceLogRotatedFile = Path.Combine(data, "service.1.log"),
            SupportsLocalGatewayHost = true,
        };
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

    private static Dictionary<string, string> Manifest(Dictionary<string, string> zip)
    {
        using JsonDocument manifest = JsonDocument.Parse(zip["manifest.json"]);
        return manifest.RootElement.GetProperty("sections").EnumerateArray()
            .ToDictionary(static s => s.GetProperty("path").GetString()!, static s => s.GetProperty("status").GetString()!, StringComparer.Ordinal);
    }
}
