// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The diagnostics page: engine cards, the browser cards, event rows and local maintenance.</summary>
public sealed class DiagnosticsTests
{
    [Fact]
    public async Task Summary_FillsTheEngines_TheBrowserCards_AndTheEventRows()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => gateway.ClientTransport);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        DiagnosticsViewModel diagnostics = shell.Diagnostics;
        await diagnostics.RefreshAsync();

        Assert.Equal(
            [("SpiderMonkey", SemanticTone.Success), ("Camoufox", SemanticTone.Success), (Tr.FpgenName, SemanticTone.Success)],
            diagnostics.RuntimeEngines.Select(static e => (e.Name, e.Tone)));
        Assert.True(diagnostics.HasRuntimeEngines);

        Assert.Equal("适配器就绪", diagnostics.BrowserStatusText);
        Assert.Equal(SemanticTone.Success, diagnostics.BrowserStatusTone);
        Assert.Equal(Tr.BrowserPhaseLine("空闲"), diagnostics.BrowserPhaseText);
        Assert.Equal("不使用代理", diagnostics.ProxyModeText);
        Assert.Equal(string.Empty, diagnostics.ProxyErrorText);
        Assert.True(diagnostics.HasProxyPoolDiagnostics);
        Assert.Equal(SemanticTone.Critical, diagnostics.ProxyPoolStatusTone);
        Assert.Equal(Tr.ProxyPoolDiagnosticsDegraded(1, 2, 1), diagnostics.ProxyPoolStatusText);
        Assert.Contains("粘性容灾", diagnostics.ProxyPoolDetailText);
        Assert.Equal("已写回最新 Cookie", diagnostics.CookieRefreshText);

        // One row per backend and event, backends in name order; the tooltip says when it last happened.
        Assert.Equal(
            ["Camoufox", "Camoufox", "SpiderMonkey", "SpiderMonkey"],
            diagnostics.EventCounters.Select(static r => r.BackendLabel));
        BackendEventCounterRowViewModel denied = diagnostics.EventCounters.Single(static r => r.EventLabel == "403（Code 7）");
        Assert.Equal((4L, 1L, 0L), (denied.Total, denied.Last7Days, denied.Today));
        Assert.StartsWith(GatewayFormatters.BackendEventHint("permission_denied"), denied.Tip, StringComparison.Ordinal);
        Assert.EndsWith(Tr.EventLastAt(denied.LastAtText), denied.Tip, StringComparison.Ordinal);
        Assert.True(diagnostics.HasEventCounters);
        Assert.NotEqual("—", diagnostics.EventsSinceText);
    }

    [Fact]
    public void RelayErrors_ShowUnderTheProxyCard_AndAMissingRuntimeLeavesNoEngines()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var diagnostics = new DiagnosticsViewModel(ctx);

        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            Browser = new BrowserDiagnosticsDto
            {
                Status = "bootstrap_template_missing",
                Proxy = new BrowserProxyDiagnosticsDto { Mode = "relay", RelayError = "connection refused" },
            },
        });

        Assert.Equal("本机转发代理", diagnostics.ProxyModeText);
        Assert.Equal(Tr.ProxyRelayError("connection refused"), diagnostics.ProxyErrorText);
        Assert.False(diagnostics.HasProxyPoolDiagnostics);
        Assert.Equal(SemanticTone.Critical, diagnostics.BrowserStatusTone);
        Assert.Empty(diagnostics.RuntimeEngines);
        Assert.False(diagnostics.HasRuntimeEngines);
        Assert.False(diagnostics.HasEventCounters);
        Assert.Equal("—", diagnostics.EventsSinceText);

        // A build without SpiderMonkey shows it as neutral, not as a problem.
        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            Runtime = new RuntimeDiagnosticsDto
            {
                Spidermonkey = new RuntimeSpidermonkeyDto { Available = false },
                Camoufox = new RuntimeCamoufoxDto { Source = "", SetupNeeded = true },
            },
        });
        RuntimeEngineViewModel spiderMonkey = diagnostics.RuntimeEngines.Single(static e => e.Id == DiagnosticsViewModel.SpiderMonkeyEngineId);
        Assert.Equal((Tr.SpiderMonkeyNotBuilt, SemanticTone.Neutral), (spiderMonkey.StatusText, spiderMonkey.Tone));
        RuntimeEngineViewModel camoufox = diagnostics.RuntimeEngines.Single(static e => e.Id == DiagnosticsViewModel.CamoufoxEngineId);
        Assert.Equal((Tr.RuntimeNotInstalledNeedsSetup, SemanticTone.Caution), (camoufox.StatusText, camoufox.Tone));
        RuntimeEngineViewModel fpgen = diagnostics.RuntimeEngines.Single(static e => e.Id == DiagnosticsViewModel.FpgenEngineId);
        Assert.Equal((Tr.EngineNotReported, SemanticTone.Neutral), (fpgen.StatusText, fpgen.Tone));
    }

    [Fact]
    public void SwitchingTheLanguage_RebuildsTheTexts()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var diagnostics = new DiagnosticsViewModel(ctx);
        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            Browser = new BrowserDiagnosticsDto { Status = "gateway_ready", Phase = "idle" },
            Runtime = new RuntimeDiagnosticsDto
            {
                Camoufox = new RuntimeCamoufoxDto { Source = "bundle", Pinned = "158.0.1-beta.41", State = "installed" },
            },
        });

        using (Locale.Override(ClientLanguage.En))
        {
            diagnostics.NotifyLanguageChanged();
            Assert.Equal("Adapter ready", diagnostics.BrowserStatusText);
            Assert.Equal("Phase: Idle", diagnostics.BrowserPhaseText);
            Assert.Equal("Bundled · 158.0.1-beta.41", diagnostics.RuntimeEngines.Single(static e => e.Id == "camoufox").StatusText);
            Assert.Equal("Verify", diagnostics.MaintainCamoufoxButtonText);
        }

        diagnostics.NotifyLanguageChanged();
        Assert.Equal("适配器就绪", diagnostics.BrowserStatusText);
    }

    [Fact]
    public void ProxyPoolDiagnostics_ClassifiesSuccessCriticalNeutralAndCautionTones()
    {
        var (ctx, _, _, _, _, _) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var diagnostics = new DiagnosticsViewModel(ctx);

        // Disabled -> Neutral
        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            ProxyPool = new ProxyPoolDiagnosticsDto { Enabled = false, FailoverPolicy = "strict", Count = 2, EnabledCount = 2, HealthyCount = 2, UnhealthyCount = 0 },
        });
        Assert.Equal(SemanticTone.Neutral, diagnostics.ProxyPoolStatusTone);
        Assert.Equal(Tr.ProxyPoolDiagnosticsDisabled, diagnostics.ProxyPoolStatusText);

        // Enabled and all enabled nodes healthy -> Success
        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            ProxyPool = new ProxyPoolDiagnosticsDto { Enabled = true, FailoverPolicy = "strict", Count = 3, EnabledCount = 2, HealthyCount = 2, UnhealthyCount = 0 },
        });
        Assert.Equal(SemanticTone.Success, diagnostics.ProxyPoolStatusTone);
        Assert.Equal(Tr.ProxyPoolDiagnosticsHealthy(2, 2), diagnostics.ProxyPoolStatusText);

        // Enabled with any unhealthy node -> Critical (only "no healthy/available" when all enabled nodes are unhealthy)
        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            ProxyPool = new ProxyPoolDiagnosticsDto { Enabled = true, FailoverPolicy = "strict", Count = 2, EnabledCount = 2, HealthyCount = 1, UnhealthyCount = 1 },
        });
        Assert.Equal(SemanticTone.Critical, diagnostics.ProxyPoolStatusTone);
        Assert.Equal(Tr.ProxyPoolDiagnosticsDegraded(1, 2, 1), diagnostics.ProxyPoolStatusText);

        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            ProxyPool = new ProxyPoolDiagnosticsDto { Enabled = true, FailoverPolicy = "strict", Count = 2, EnabledCount = 2, HealthyCount = 0, UnhealthyCount = 1 },
        });
        Assert.Equal(SemanticTone.Critical, diagnostics.ProxyPoolStatusTone);
        Assert.Equal(Tr.ProxyPoolDiagnosticsDegraded(0, 2, 1), diagnostics.ProxyPoolStatusText);
        Assert.NotEqual(Tr.ProxyPoolDiagnosticsNoHealthy, diagnostics.ProxyPoolStatusText);

        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            ProxyPool = new ProxyPoolDiagnosticsDto { Enabled = true, FailoverPolicy = "strict", Count = 2, EnabledCount = 2, HealthyCount = 0, UnhealthyCount = 2 },
        });
        Assert.Equal(SemanticTone.Critical, diagnostics.ProxyPoolStatusTone);
        Assert.Equal(Tr.ProxyPoolDiagnosticsNoHealthy, diagnostics.ProxyPoolStatusText);

        // Enabled with 0 healthy and 0 unhealthy (unchecked or no enabled nodes) -> Neutral
        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            ProxyPool = new ProxyPoolDiagnosticsDto { Enabled = true, FailoverPolicy = "strict", Count = 2, EnabledCount = 2, HealthyCount = 0, UnhealthyCount = 0 },
        });
        Assert.Equal(SemanticTone.Neutral, diagnostics.ProxyPoolStatusTone);
        Assert.Equal(Tr.ProxyPoolDiagnosticsPending(2), diagnostics.ProxyPoolStatusText);

        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            ProxyPool = new ProxyPoolDiagnosticsDto { Enabled = true, FailoverPolicy = "strict", Count = 1, EnabledCount = 0, HealthyCount = 0, UnhealthyCount = 0 },
        });
        Assert.Equal(SemanticTone.Neutral, diagnostics.ProxyPoolStatusTone);
        Assert.Equal(Tr.ProxyPoolDiagnosticsNoEnabled, diagnostics.ProxyPoolStatusText);

        // Enabled with partial healthy and 0 unhealthy (e.g. degraded/unchecked mix) -> Caution
        diagnostics.ApplyDiagnostics(new DiagnosticsSummaryDto
        {
            ProxyPool = new ProxyPoolDiagnosticsDto { Enabled = true, FailoverPolicy = "sticky_failover", Count = 2, EnabledCount = 2, HealthyCount = 1, UnhealthyCount = 0 },
        });
        Assert.Equal(SemanticTone.Caution, diagnostics.ProxyPoolStatusTone);
        Assert.Equal(Tr.ProxyPoolDiagnosticsPartial(1, 2), diagnostics.ProxyPoolStatusText);
    }

    [Fact]
    public async Task LocalMaintenance_OpensItsLog_AndTheDoctorResultIsIndented()
    {
        var (ctx, _, _, _, _, host) = TestContextFactory.Create(static (_, _) => throw new NotSupportedException());
        var diagnostics = new DiagnosticsViewModel(ctx);
        Assert.True(diagnostics.HasLocalGatewayHost);
        Assert.False(diagnostics.HasMaintenanceLog);
        Assert.False(diagnostics.IsMaintenanceLogExpanded);

        await diagnostics.MaintainCamoufoxRuntimeAsync();
        Assert.Equal("camoufox", host.LastSetupBackend);
        Assert.Equal(["setup stage: camoufox"], diagnostics.MaintenanceLogLines);
        Assert.True(diagnostics.HasMaintenanceLog);
        Assert.True(diagnostics.IsMaintenanceLogExpanded);
        Assert.False(diagnostics.IsMaintaining);
        Assert.False(diagnostics.HasError);

        Assert.False(diagnostics.HasDoctorResult);
        await diagnostics.RunLocalDoctorAsync();
        Assert.Equal("{\n  \"browser_configured\": true\n}", diagnostics.DoctorSummaryText);
        Assert.True(diagnostics.HasDoctorResult);
        Assert.True(diagnostics.IsDoctorExpanded);
    }

    [Fact]
    public async Task TimedDebugLogging_PopulatesFromSummary_AndSyncsViaShellEventToBothPages()
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => gateway.ClientTransport);
        await using var shell = new MainShellViewModel(ctx);
        await shell.WorkspaceConnect.AttachLocalIpcAsync();

        // Refresh diagnostics summary populates DebugLogging from summary.DebugLogging.
        await shell.NavigateToAsync(NavigationModule.Diagnostics);
        Assert.True(shell.Diagnostics.DebugLogging.HasState);
        Assert.False(shell.Diagnostics.DebugLogging.IsActive);
        Assert.Equal("info", shell.Diagnostics.DebugLogging.ConfiguredLevel);

        // Enable 10 minutes from Diagnostics page.
        await shell.Diagnostics.DebugLogging.Enable10MinutesAsync();
        Assert.True(shell.Diagnostics.DebugLogging.IsActive);
        Assert.Equal(600L, shell.Diagnostics.DebugLogging.RemainingSeconds);
        Assert.Equal("debug", shell.Diagnostics.DebugLogging.EffectiveLevel);
        Assert.Equal("all", shell.Diagnostics.DebugLogging.EffectiveHttpAudit);

        // Gateway pushes diagnostics.debug_logging.changed -> BOTH Logs and Diagnostics sync immediately!
        await gateway.PushEventAsync(
            AcpTopics.DiagnosticsDebugLoggingChanged,
            new DebugLoggingChangedEventDto
            {
                Active = true,
                DurationSeconds = 1800,
                RemainingSeconds = 1800,
                EffectiveLevel = "debug",
                ConfiguredLevel = "info",
                EffectiveHttpAudit = "all",
                ConfiguredHttpAudit = "errors",
                Reason = "manual",
            },
            AcpJsonContext.Default.DebugLoggingChangedEventDto);

        await TestWait.UntilAsync(
            () => shell.Logs.DebugLogging.IsActive &&
                  shell.Logs.DebugLogging.RemainingSeconds == 1800 &&
                  shell.Diagnostics.DebugLogging.RemainingSeconds == 1800,
            "both Logs and Diagnostics should sync from diagnostics.debug_logging.changed");

        // Gateway pushes expiry -> BOTH pages revert to inactive!
        await gateway.PushEventAsync(
            AcpTopics.DiagnosticsDebugLoggingChanged,
            new DebugLoggingChangedEventDto
            {
                Active = false,
                DurationSeconds = 0,
                RemainingSeconds = 0,
                EffectiveLevel = "info",
                ConfiguredLevel = "info",
                EffectiveHttpAudit = "errors",
                ConfiguredHttpAudit = "errors",
                Reason = "expired",
            },
            AcpJsonContext.Default.DebugLoggingChangedEventDto);

        await TestWait.UntilAsync(
            () => !shell.Logs.DebugLogging.IsActive && !shell.Diagnostics.DebugLogging.IsActive,
            "both Logs and Diagnostics should clear active state on expiry push");
        Assert.Empty(gateway.UnhandledMethods);
    }
}
