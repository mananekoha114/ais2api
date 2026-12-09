// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

public sealed class RemainingModulesTests
{
    [Fact]
    public async Task ModelsAndKeysViewModels_HandleZeroPollingDiscoverySnippetsAndLocalHotRestart()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");

        await using var server = new MockAcpServer(serverT, (method, _, _, _) =>
        {
            if (method == AcpMethods.ModelsCatalog)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new ModelCatalogDto
                {
                    Source = "saved",
                    Models = [new ModelDto { Name = "models/gemini-3.1-flash-lite", DisplayName = "Flash Lite", InputTokenLimit = 1048576 }],
                }, AcpJsonContext.Default.ModelCatalogDto));
            }

            if (method == AcpMethods.ModelsDiscover)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new OperationDto { OperationId = "op-disc-1", Status = "queued" },
                    AcpJsonContext.Default.OperationDto));
            }

            if (method == AcpMethods.KeysList)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new KeyListDto
                {
                    ConfigKeyConfigured = true,
                    Keys = [new KeyDto { Id = "k1", Name = "CI Key", Source = "managed", Created = 1800000000 }],
                }, AcpJsonContext.Default.KeyListDto));
            }

            if (method == AcpMethods.KeysCreate)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new KeyCreatedDto { Id = "k2", Name = "App Key", Secret = "sk-ais-secret-demo", Created = 1800000100 },
                    AcpJsonContext.Default.KeyCreatedDto));
            }

            if (method == AcpMethods.ConfigGet)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new ConfigViewDto
                {
                    Config = new GatewayConfigDto
                    {
                        Bind = "0.0.0.0",
                        Port = 18451,
                        ModelAliases = new() { ["fast"] = "gemini-3.1-flash-lite" },
                    },
                    RestartRequired = true,
                }, AcpJsonContext.Default.ConfigViewDto));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        });
        await server.StartAsync();

        var (ctx, dialogs, _, _, sys, host) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();

        // Models: load, copy stripped ID, start discovery, complete via operation.progress push event.
        await shell.Models.RefreshAsync();
        Assert.Single(shell.Models.Models);
        Assert.Equal("gemini-3.1-flash-lite", shell.Models.Models[0].StrippedId);
        Assert.Single(shell.Models.Aliases);

        await shell.Models.CopyModelIdAsync(shell.Models.Models[0].StrippedId);
        Assert.Equal("gemini-3.1-flash-lite", sys.LastCopiedText);

        await shell.Models.DiscoverModelsAsync();
        Assert.True(shell.Models.IsDiscovering);
        shell.Models.HandleOperationProgressEvent(new AcpEventPushEnvelope
        {
            Topic = AcpTopics.OperationProgress,
            Seq = 1,
            Data = JsonDocument.Parse("{\"operation_id\":\"op-disc-1\",\"status\":\"done\"}").RootElement.Clone(),
        });
        Assert.False(shell.Models.IsDiscovering);

        // Keys: snippets (including Anthropic /v1/messages), create key, hot restart.
        await shell.Keys.RefreshAsync();
        Assert.Equal(4, shell.Keys.Snippets.Count);
        Assert.Contains(shell.Keys.Snippets, s => s.EndpointPath.EndsWith("/v1/messages", StringComparison.Ordinal));
        Assert.True(shell.Keys.CanLocalHotRestart);

        Assert.Equal(["gemini-3.1-flash-lite"], shell.Keys.SampleModelOptions);
        Assert.True(shell.Keys.RestartRequired);
        Assert.Equal(KeysViewModel.DefaultSampleModel, shell.Keys.SnippetSampleModel);

        // A new key is shown once in a dialog, and nothing keeps it after the dialog closes.
        string? secretWhileOpen = null;
        dialogs.ShowHandler = request =>
        {
            secretWhileOpen = shell.Keys.LastCreatedSecret;
            return new DialogResult(DialogButton.Primary);
        };
        shell.Keys.NewKeyName = "App Key";
        await shell.Keys.CreateKeyAsync();
        var created = Assert.IsType<CreatedKeyViewModel>(dialogs.Requests[^1].Content);
        Assert.Equal("sk-ais-secret-demo", created.Secret);
        Assert.Equal("App Key", created.Name);
        Assert.True(dialogs.Requests[^1].IsWide);
        Assert.Equal("sk-ais-secret-demo", secretWhileOpen);
        Assert.Equal(string.Empty, shell.Keys.LastCreatedSecret);
        Assert.False(shell.Keys.HasCreatedSecret);
        Assert.Equal(string.Empty, shell.Keys.NewKeyName);

        // The dialog's primary button copies the key.
        Assert.True(await created.SubmitAsync());
        Assert.Equal("sk-ais-secret-demo", sys.LastCopiedText);
        dialogs.ShowHandler = null;

        await shell.Keys.LocalHotRestartAsync();
        Assert.Equal(1, host.RestartCount);
    }

    [Fact]
    public async Task StatsAndLogsViewModels_SupportCsvBomExport_MultiAttemptDetail_And20KRingBuffer()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        string? observedTailSource = "unset";

        await using var server = new MockAcpServer(serverT, (method, p, _, _) =>
        {
            if (method == AcpMethods.UsageSummary)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new UsageSummaryDto
                {
                    Totals = new UsageTotalDto { Success = 5, Failure = 1, Priced = 5, Unpriced = 1, AmountNano = 1_250_000_000L, Usage = new() { ["totalTokenCount"] = 50000 } },
                    Records =
                    [
                        new UsageGroupDto { Account = "a1", Model = "models/gemini-3.1-flash-lite", Success = 3, Priced = 3, AmountNano = 750_000_000L, Usage = new() { ["totalTokenCount"] = 30000 } },
                        new UsageGroupDto { Account = "a2", Model = "models/gemini-3.1-flash-lite", Success = 2, Priced = 2, AmountNano = 500_000_000L, Usage = new() { ["totalTokenCount"] = 20000 } },
                    ],
                }, AcpJsonContext.Default.UsageSummaryDto));
            }

            if (method == AcpMethods.UsageRequests)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new RequestPageDto
                {
                    Total = 1,
                    Snapshot = 1,
                    Records = [new RequestRecordDto { Id = "r1", Endpoint = "messages", Model = "models/gemini-3.1-flash-lite", Account = "a1", Status = "succeeded", CreatedAt = 1800000000000L, AttemptCount = 2, Cost = new RequestEstimateDto { Status = "priced", AmountNano = 1000 } }],
                }, AcpJsonContext.Default.RequestPageDto));
            }

            if (method == AcpMethods.UsageRequest)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new RequestDetailDto
                {
                    Id = "r1",
                    Endpoint = "messages",
                    Model = "models/gemini-3.1-flash-lite",
                    Status = "succeeded",
                    Cost = new RequestEstimateDto { Status = "priced", AmountNano = 1000 },
                    Attempts =
                    [
                        new RequestAttemptDto { Kind = "initial", Account = "a1", FinishReason = "MAX_TOKENS", Cost = new RequestCostDto { Status = "priced", AmountNano = 500 } },
                        new RequestAttemptDto { Kind = "continuation", Account = "a1", FinishReason = "STOP", Cost = new RequestCostDto { Status = "priced", AmountNano = 500 } },
                    ],
                }, AcpJsonContext.Default.RequestDetailDto));
            }

            if (method == AcpMethods.LogsSources)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new LogSourcesResponse
                {
                    Sources = [new LogSourceDto { Id = "service", Bytes = 2048 }, new LogSourceDto { Id = "management", Bytes = 512 }],
                }, AcpJsonContext.Default.LogSourcesResponse));
            }

            if (method == AcpMethods.LogsTail)
            {
                observedTailSource = p!.Value.TryGetProperty("source", out JsonElement sEl) ? sEl.GetString() : null;
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new AcpCancelStreamResult { Cancelled = true },
                    AcpJsonContext.Default.AcpCancelStreamResult));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        });
        await server.StartAsync();

        var (ctx, dialogs, files, _, _, _) = TestContextFactory.Create((_, _) => clientT);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();

        // Stats aggregation & UTF-8 BOM CSV export.
        shell.Stats.SelectedRange = UsageRange.All;
        await shell.Stats.RefreshAsync();
        Assert.True(string.IsNullOrEmpty(shell.Stats.ErrorMessage), $"Stats error: {shell.Stats.LastException}");
        Assert.Equal("$1.25", shell.Stats.TotalAmountText);
        Assert.Single(shell.Stats.AggregateRows); // Grouped by Model -> 1 combined row

        shell.Stats.SelectedDimension = StatsGroupingDimension.AccountAndModel;
        Assert.Equal(2, shell.Stats.AggregateRows.Count);

        await shell.Stats.InspectRequestAsync(shell.Stats.Requests[0]);
        var details = Assert.IsType<RequestDetailsViewModel>(dialogs.Requests[^1].Content);
        Assert.Equal(2, details.Attempts.Count);
        Assert.Contains("自动续接", details.AttemptsSummary);

        await shell.Stats.ExportCsvAsync();
        Assert.NotNull(files.LastSavedBytes);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, files.LastSavedBytes[0..3]);

        // Logs ring buffer cap (20,000 lines), ANSI strip, keyword filter, JSON expand.
        var smallRing = new LogRingBuffer<int>(3);
        Assert.False(smallRing.Add(1));
        Assert.False(smallRing.Add(2));
        Assert.False(smallRing.Add(3));
        Assert.True(smallRing.Add(4));
        Assert.Equal([2, 3, 4], smallRing.Snapshot());

        shell.Logs.IngestStreamChunk(Encoding.UTF8.GetBytes("\x1b[31m[ERROR] upstream boom\x1b[0m\ninfo healthy line\n"));
        Assert.Equal(2, shell.Logs.VisibleLines.Count);
        Assert.Equal("[ERROR] upstream boom", shell.Logs.VisibleLines[0].SummaryText);
        Assert.Equal(SemanticTone.Critical, shell.Logs.VisibleLines[0].Tone);

        shell.Logs.KeywordFilter = "boom";
        shell.Logs.FlushKeywordFilter();
        Assert.Single(shell.Logs.VisibleLines);

        // RefreshSourcesAsync always prepends "journal" even when backend returns only raw files,
        // and logs.tail maps "journal" -> "" for C++ acp_server.cpp compatibility.
        await shell.Logs.RefreshSourcesAsync();
        Assert.Equal("journal", shell.Logs.Sources[0].Id);
        Assert.Equal(3, shell.Logs.Sources.Count);
        Assert.Equal(string.Empty, LogsViewModel.MapTailRequestSource("journal"));
        Assert.Equal("service", LogsViewModel.MapTailRequestSource("service"));

        shell.Logs.SelectedSourceId = "journal";
        await shell.Logs.StartTailAsync();
        await Task.Delay(50);
        await shell.Logs.StopTailAsync();
        Assert.Equal(string.Empty, observedTailSource);
    }

    [Fact]
    public async Task ConfigDiagnosticsAndSettingsViewModels_EnforceRemoteLockoutGuard_RecycleBrowser_AndApplyTheme()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ws");
        bool? observedConfirmLockout = null;
        bool recycledCalled = false;

        await using var server = new MockAcpServer(serverT, (method, p, _, _) =>
        {
            if (method == AcpMethods.ConfigGet)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new ConfigViewDto
                {
                    ConfigFile = "/etc/ais2api/config.json",
                    Config = new GatewayConfigDto
                    {
                        Bind = "127.0.0.1",
                        Port = 18451,
                        DataDir = "/var/lib/ais2api",
                        AdminHttpEnabled = true,
                    },
                }, AcpJsonContext.Default.ConfigViewDto));
            }

            if (method == AcpMethods.ConfigValidate)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{\"valid\":true}"));
            }

            if (method == AcpMethods.ConfigPatch)
            {
                if (p!.Value.TryGetProperty("confirm_remote_lockout", out JsonElement cEl))
                {
                    observedConfirmLockout = cEl.GetBoolean();
                }

                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new ConfigSavedDto { Saved = true, Applied = true, RestartRequired = false },
                    AcpJsonContext.Default.ConfigSavedDto));
            }

            if (method == AcpMethods.DiagnosticsSummary)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(new DiagnosticsSummaryDto
                {
                    Browser = new BrowserDiagnosticsDto { Status = "gateway_ready", Phase = "ready", Proxy = new BrowserProxyDiagnosticsDto { Mode = "relay" } },
                    Events = new BackendEventsDto
                    {
                        Since = 1800000000,
                        Backends = new() { ["spidermonkey"] = new() { ["permission_denied"] = new BackendEventCountDto { Total = 4, Last7Days = 2, Today = 1, LastAt = 1800001000 } } },
                    },
                }, AcpJsonContext.Default.DiagnosticsSummaryDto));
            }

            if (method == AcpMethods.BrowserRecycle)
            {
                recycledCalled = true;
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new BrowserRecycleResponse { Recycled = true, Busy = false },
                    AcpJsonContext.Default.BrowserRecycleResponse));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}"));
        }, transportKind: "ws");
        await server.StartAsync();

        var (ctx, dialogs, _, theme, sys, _) = TestContextFactory.Create((_, _) => clientT);
        ctx.Workspace.AddProfile(new GatewayProfile { Id = "r1", Name = "Remote", Kind = GatewayProfileKind.RemoteWss, RemoteEndpoint = "wss://gw.example.com/api/acp/v1" });
        await ctx.Workspace.ConnectAsync("r1");

        await using var shell = new MainShellViewModel(ctx);

        // Config: disabling admin_http_enabled over remote WSS prompts confirmation and sets confirm_remote_lockout=true!
        await shell.Config.RefreshAsync();
        shell.Config.AdminHttpEnabled = false;
        dialogs.ConfirmResult = true;
        await shell.Config.SaveAsync();
        Assert.Equal(true, observedConfirmLockout);
        DialogRequest lockout = Assert.Single(dialogs.Requests, static r => r.Title.Contains("关闭远程网页"));
        Assert.True(lockout.IsDanger);
        Assert.False(shell.Config.RestartRequired);

        // Diagnostics: dual-backend counters + browser.recycle.
        await shell.Diagnostics.RefreshAsync();
        Assert.Equal("适配器就绪", shell.Diagnostics.BrowserStatusText);
        Assert.Single(shell.Diagnostics.EventCounters);
        Assert.Equal("403（Code 7）", shell.Diagnostics.EventCounters[0].EventLabel);

        await shell.Diagnostics.RecycleBrowserAsync();
        Assert.True(recycledCalled);

        // Settings: theme, autostart, vault clear, OSS notices.
        await shell.Settings.SetThemeModeAsync(ClientThemeMode.Dark);
        Assert.Equal(ClientThemeMode.Dark, theme.CurrentMode);
        shell.Settings.AutoStartEnabled = true;
        await shell.Settings.ToggleAutoStartAsync();
        Assert.True(sys.AutoStartValue);
        Assert.NotEmpty(shell.Settings.OssNotices);
    }

    [Fact]
    public async Task DiagnosticsAndSettings_ReflectBundledRuntime_AndMplSourceOffersWithoutXunit()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, (_, _, _, _) =>
            Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}")));
        await server.StartAsync();

        var (ctx, _, _, _, sys, _) = TestContextFactory.Create((_, _) => clientT);
        var fakePaths = (FakePlatformPaths)ctx.PlatformPaths;
        fakePaths.BundledNoticesDirectory = "/tmp/ais2api-ui-test/share/doc/ais2api";

        await using var shell = new MainShellViewModel(ctx);

        // Diagnostics bundled Camoufox & embedded fpgen state.
        shell.Diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            Version = "0.2.0",
            Runtime = new RuntimeDiagnosticsDto
            {
                BrowserConfigured = true,
                BrowserExists = true,
                FpgenModel = new RuntimeFpgenDto { Tag = "model-2/2026", Source = "embedded", State = "installed" },
                Camoufox = new RuntimeCamoufoxDto { Source = "bundle", Pinned = "158.0.1-beta.41", State = "installed", SetupNeeded = false },
                Spidermonkey = new RuntimeSpidermonkeyDto { Available = true, State = "ready", SetupNeeded = false },
            },
        });
        Assert.True(shell.Diagnostics.IsCamoufoxBundled);
        Assert.Equal("校验", shell.Diagnostics.MaintainCamoufoxButtonText);
        Assert.Equal(
            "当前运行随客户端打包的锁定版 Camoufox 与内嵌 fpgen 模型，随客户端更新，无需联网下载。",
            shell.Diagnostics.CamoufoxMaintenanceDescription);
        Assert.Equal(
            ["spidermonkey", "camoufox", "fpgen"],
            shell.Diagnostics.RuntimeEngines.Select(static e => e.Id));
        AssertEngine(shell.Diagnostics, "spidermonkey", "内置就绪", SemanticTone.Success);
        AssertEngine(shell.Diagnostics, "camoufox", "随包内置 · 158.0.1-beta.41", SemanticTone.Success);
        AssertEngine(shell.Diagnostics, "fpgen", "内嵌 · model-2/2026", SemanticTone.Success);

        // Non-bundled state resets button & note text, and accurately handles setup/missing, browser_executable, and unpinned.
        shell.Diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            Runtime = new RuntimeDiagnosticsDto
            {
                BrowserConfigured = true,
                BrowserExists = true,
                FpgenModel = new RuntimeFpgenDto { Tag = "model-2/2026", Source = "setup", State = "missing" },
                Camoufox = new RuntimeCamoufoxDto { Source = "browser_executable", State = "installed", SetupNeeded = false },
                Spidermonkey = new RuntimeSpidermonkeyDto { Available = true, State = "needs_fpgen", SetupNeeded = true },
            },
        });
        Assert.False(shell.Diagnostics.IsCamoufoxBundled);
        Assert.Equal("检查并更新", shell.Diagnostics.MaintainCamoufoxButtonText);
        Assert.Equal("下载或更新锁定版本的 Camoufox，需要联网", shell.Diagnostics.CamoufoxMaintenanceDescription);
        AssertEngine(shell.Diagnostics, "camoufox", "自定义路径", SemanticTone.Success);
        AssertEngine(shell.Diagnostics, "fpgen", "未安装（需 setup）", SemanticTone.Caution);
        AssertEngine(shell.Diagnostics, "spidermonkey", "需准备 fpgen", SemanticTone.Caution);

        shell.Diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            Runtime = new RuntimeDiagnosticsDto
            {
                BrowserConfigured = false,
                BrowserExists = false,
                FpgenModel = new RuntimeFpgenDto { Tag = "model-2/2026", Source = "setup", State = "installed" },
                Camoufox = new RuntimeCamoufoxDto { Source = "", State = "unpinned", SetupNeeded = false },
                Spidermonkey = new RuntimeSpidermonkeyDto { Available = true, State = "ready", SetupNeeded = false },
            },
        });
        AssertEngine(shell.Diagnostics, "camoufox", "当前平台没有锁定版本", SemanticTone.Neutral);
        AssertEngine(shell.Diagnostics, "fpgen", "由 setup 安装 · model-2/2026", SemanticTone.Success);

        shell.Diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            Runtime = new RuntimeDiagnosticsDto
            {
                BrowserConfigured = true,
                BrowserExists = true,
                FpgenModel = new RuntimeFpgenDto { Tag = "model-2/2026", Source = "embedded", State = "installed" },
                Camoufox = new RuntimeCamoufoxDto { Source = "setup", Pinned = "158.0.1-beta.41", State = "outdated", SetupNeeded = true },
                Spidermonkey = new RuntimeSpidermonkeyDto { Available = true, State = "ready", SetupNeeded = false },
            },
        });
        AssertEngine(shell.Diagnostics, "camoufox", "需要更新（setup）", SemanticTone.Caution);

        // Settings MPL-2.0 source offers + bundled notices directory + complete OSS notices without xUnit.net.
        Assert.Equal(3, shell.Settings.MplSourceOffers.Count);
        Assert.Contains(shell.Settings.MplSourceOffers, o => o.RepositoryUrl == "https://github.com/mananekoha114/ais2api");
        Assert.Contains(shell.Settings.MplSourceOffers, o => o.RepositoryUrl == "https://github.com/mananekoha114/ais2api-spidermonkey");
        Assert.Contains(shell.Settings.MplSourceOffers, o => o.RepositoryUrl == "https://github.com/daijro/camoufox");

        Assert.True(shell.Settings.HasBundledNoticesDirectory);
        await shell.Settings.CopyMplSourceOffersAsync();
        Assert.Contains("https://github.com/daijro/camoufox", sys.LastCopiedText);
        Assert.Contains("https://github.com/mananekoha114/ais2api-spidermonkey", sys.LastCopiedText);

        await shell.Settings.OpenBundledNoticesDirectoryAsync();
        Assert.Equal("/tmp/ais2api-ui-test/share/doc/ais2api", sys.LastOpenedDirectory);

        Assert.DoesNotContain(shell.Settings.OssNotices, n => n.Component.Contains("xUnit", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(shell.Settings.OssNotices, n => n.Component == "ais2api & ais2api-client");
        Assert.Contains(shell.Settings.OssNotices, n => n.Component == "SpiderMonkey 158.0.1 & ICU");
        Assert.Contains(shell.Settings.OssNotices, n => n.Component == "Camoufox 158.0.1-beta.41 & Camoufox Launcher");
        Assert.Contains(shell.Settings.OssNotices, n => n.Component == "fpgen & Embedded Model (model-2/2026)" && n.License == "Apache-2.0");
        Assert.Contains(shell.Settings.OssNotices, n => n.Component == "curl-impersonate / BoringSSL / nghttp2 / brotli" && n.License == "curl / MIT / Apache-2.0 / OpenSSL / ISC");
        Assert.Contains(shell.Settings.OssNotices, n => n.Component == "Tmds.DBus.Protocol");
        Assert.Contains(shell.Settings.OssNotices, n => n.Component == "Fluent System Icons" && n.License == "MIT");
    }

    [Fact]
    public async Task MobileSettingsAndShell_SupportBatteryGuide_NoticesFallback_AndEffectiveInsets()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        await using var server = new MockAcpServer(serverT, (_, _, _, _) =>
            Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}")));
        await server.StartAsync();

        string tempNoticesDir = Path.Combine(Path.GetTempPath(), $"ais2api-ui-notices-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempNoticesDir);
        try
        {
            File.WriteAllText(Path.Combine(tempNoticesDir, "SOURCE_OFFER.md"), "MPL-2.0 source offer text");
            File.WriteAllText(Path.Combine(tempNoticesDir, "THIRD_PARTY_NOTICES.md"), "Third-party notice summary");

            var (ctx, dialogs, _, _, sys, _) = TestContextFactory.Create((_, _) => clientT);
            sys.SupportsBatteryOptimizationGuide = true;
            sys.IsIgnoringBatteryOptimizations = false;
            sys.ThrowPlatformNotSupportedOnOpenDirectory = true;
            ((FakePlatformPaths)ctx.PlatformPaths).BundledNoticesDirectory = tempNoticesDir;

            await using var shell = new MainShellViewModel(ctx);

            // Minimal layout + SafeArea + soft keyboard inset calculation.
            shell.UpdateViewportWidth(390);
            Assert.True(shell.IsMinimalMode);
            shell.UpdateSafeAreaPadding(new Avalonia.Thickness(4, 28, 4, 20));
            shell.UpdateInputPaneBottomInset(280);
            Assert.Equal(new Avalonia.Thickness(4, 28, 4, 280), shell.EffectiveShellPadding);
            shell.UpdateInputPaneBottomInset(0);
            Assert.Equal(new Avalonia.Thickness(4, 28, 4, 20), shell.EffectiveShellPadding);

            // Battery optimization guide activation and request.
            Assert.True(shell.Settings.SupportsBatteryOptimizationGuide);
            await shell.Settings.ActivateAsync();
            Assert.False(shell.Settings.IsIgnoringBatteryOptimizations);
            await shell.Settings.RequestIgnoreBatteryOptimizationsAsync();
            Assert.Equal(1, sys.BatteryOptimizationRequestCount);
            Assert.True(shell.Settings.IsIgnoringBatteryOptimizations);

            // Notices directory falls back to ShowInfoAsync when OpenDirectoryAsync throws PlatformNotSupportedException.
            await shell.Settings.OpenBundledNoticesDirectoryAsync();
            Assert.Equal("随包许可证与 MPL-2.0 源码声明", dialogs.LastInfoTitle);
            Assert.Contains("MPL-2.0 source offer text", dialogs.LastInfoMessage);
            Assert.Contains("Third-party notice summary", dialogs.LastInfoMessage);
        }
        finally
        {
            Directory.Delete(tempNoticesDir, recursive: true);
        }
    }

    private static void AssertEngine(DiagnosticsViewModel diagnostics, string id, string text, SemanticTone tone)
    {
        RuntimeEngineViewModel engine = Assert.Single(diagnostics.RuntimeEngines, e => e.Id == id);
        Assert.Equal(text, engine.StatusText);
        Assert.Equal(tone, engine.Tone);
    }
}
