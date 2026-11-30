// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record BackendEventCounterRowViewModel(
    string BackendLabel,
    string EventLabel,
    string EventHint,
    long Total,
    long Last7Days,
    long Today,
    string LastAtText);

/// <summary>
/// Module 9: Dual-backend event counter table (Total / 7d / Today), browser adapter diagnostics,
/// redacted diagnostics export, ACP-exclusive <c>browser.recycle</c>, and local runtime maintenance.
/// </summary>
public sealed partial class DiagnosticsViewModel : ModuleViewModelBase
{
    public DiagnosticsViewModel(UiAppContext context)
        : base(context, NavigationModule.Diagnostics)
    {
    }

    public override string Title => Tr.DiagnosticsTitle;

    public bool HasLocalGatewayHost => Context.LocalGatewayHost is { IsSupported: true };

    public ObservableCollection<BackendEventCounterRowViewModel> EventCounters { get; } = [];
    public ObservableCollection<string> MaintenanceLogLines { get; } = [];

    [ObservableProperty] private string _browserStatusText = "—";
    [ObservableProperty] private string _browserPhaseText = "—";
    [ObservableProperty] private string _proxyModeText = "—";
    [ObservableProperty] private string _cookieRefreshText = "—";
    [ObservableProperty] private string _modelDiscoveryText = "—";
    [ObservableProperty] private string _eventsSinceText = "—";
    [ObservableProperty] private string _runtimeSourcesText = "—";
    [ObservableProperty] private bool _isCamoufoxBundled;
    [ObservableProperty] private string _maintainCamoufoxButtonText = Tr.MaintainCamoufox;
    [ObservableProperty] private string _bundledRuntimeNoteText = string.Empty;
    [ObservableProperty] private bool _forceRecycle;
    [ObservableProperty] private string _doctorSummaryText = string.Empty;

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        DiagnosticsSummaryDto summary = await session.GetDiagnosticsSummaryAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() => ApplyDiagnostics(summary));
    });

    public void ApplyDiagnostics(DiagnosticsSummaryDto summary)
    {
        BrowserDiagnosticsDto? b = summary.Browser;
        BrowserStatusText = GatewayFormatters.BrowserStatus(b?.Status).Text;
        BrowserPhaseText = GatewayFormatters.BrowserPhase(b?.Phase);
        ProxyModeText = GatewayFormatters.ProxyModeLabel(b?.Proxy?.Mode);
        if (!string.IsNullOrEmpty(b?.Proxy?.RelayError))
        {
            ProxyModeText += Tr.ErrorSuffix(b.Proxy.RelayError);
        }

        CookieRefreshText = GatewayFormatters.CookieRefreshLabel(b?.CookieRefresh);
        ModelDiscoveryText = GatewayFormatters.ModelDiscoveryLabel(b?.ModelDiscovery);
        EventsSinceText = summary.Events?.Since is > 0
            ? Tr.EventsSince(GatewayFormatters.FormatTimestamp(summary.Events.Since))
            : Tr.EventsSinceUnknown;

        ApplyRuntimeSources(summary.Runtime);

        EventCounters.Clear();
        if (summary.Events?.Backends is not null)
        {
            foreach ((string backendKey, Dictionary<string, BackendEventCountDto> eventsMap) in summary.Events.Backends.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
            {
                string backendLabel = GatewayFormatters.BackendLabel(backendKey);
                foreach ((string eventKey, BackendEventCountDto count) in eventsMap.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
                {
                    EventCounters.Add(new BackendEventCounterRowViewModel(
                        backendLabel,
                        GatewayFormatters.BackendEventLabel(eventKey),
                        GatewayFormatters.BackendEventHint(eventKey),
                        count.Total,
                        count.Last7Days,
                        count.Today,
                        GatewayFormatters.FormatTimestamp(count.LastAt)));
                }
            }
        }
    }

    private void ApplyRuntimeSources(RuntimeDiagnosticsDto? runtime)
    {
        if (runtime is null)
        {
            RuntimeSourcesText = "—";
            IsCamoufoxBundled = false;
            MaintainCamoufoxButtonText = Tr.MaintainCamoufox;
            BundledRuntimeNoteText = string.Empty;
            return;
        }

        List<string> parts = [];
        if (runtime.Spidermonkey is RuntimeSpidermonkeyDto sm)
        {
            string smState;
            if (!sm.Available)
            {
                smState = Tr.SpiderMonkeyNotBuilt;
            }
            else if (string.Equals(sm.State, "ready", StringComparison.OrdinalIgnoreCase) || !sm.SetupNeeded)
            {
                smState = Tr.SpiderMonkeyReady;
            }
            else
            {
                smState = sm.SetupNeeded ? Tr.SpiderMonkeyNeedsFpgen : sm.State;
            }

            parts.Add(Tr.WithDetail("SpiderMonkey", smState));
        }

        string camSource = runtime.Camoufox?.Source ?? string.Empty;
        if (runtime.Camoufox is RuntimeCamoufoxDto cam)
        {
            string pinned = !string.IsNullOrWhiteSpace(cam.Pinned) ? $" ({cam.Pinned})" : string.Empty;
            string camLabel;
            if (string.Equals(camSource, "bundle", StringComparison.OrdinalIgnoreCase))
            {
                camLabel = Tr.RuntimeBundled + pinned;
            }
            else if (string.Equals(camSource, "setup", StringComparison.OrdinalIgnoreCase))
            {
                camLabel = cam.SetupNeeded ? Tr.RuntimeSetupNeedsUpdate : Tr.RuntimeSetupInstalled + pinned;
            }
            else if (string.Equals(camSource, "browser_executable", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(camSource, "custom", StringComparison.OrdinalIgnoreCase))
            {
                camLabel = string.Equals(cam.State, "installed", StringComparison.OrdinalIgnoreCase)
                    ? Tr.RuntimeCustomPath + pinned
                    : Tr.RuntimeCustomPathMissing;
            }
            else if (string.Equals(cam.State, "unpinned", StringComparison.OrdinalIgnoreCase))
            {
                camLabel = Tr.RuntimeUnpinned;
            }
            else if (string.IsNullOrWhiteSpace(camSource))
            {
                camLabel = cam.SetupNeeded ? Tr.RuntimeNotInstalledNeedsSetup : Tr.RuntimeNotInstalled;
            }
            else
            {
                camLabel = $"{camSource}{pinned}";
            }

            parts.Add(Tr.WithDetail("Camoufox", camLabel));
        }

        if (runtime.FpgenModel is RuntimeFpgenDto fpgen)
        {
            string tag = !string.IsNullOrWhiteSpace(fpgen.Tag) ? $" ({fpgen.Tag})" : string.Empty;
            string fpgenLabel;
            if (string.Equals(fpgen.Source, "embedded", StringComparison.OrdinalIgnoreCase))
            {
                fpgenLabel = Tr.RuntimeEmbedded + tag;
            }
            else if (string.Equals(fpgen.Source, "setup", StringComparison.OrdinalIgnoreCase))
            {
                fpgenLabel = string.Equals(fpgen.State, "installed", StringComparison.OrdinalIgnoreCase)
                    ? Tr.RuntimeSetupInstalled + tag
                    : Tr.RuntimeSetupNotInstalled;
            }
            else
            {
                fpgenLabel = string.Equals(fpgen.State, "installed", StringComparison.OrdinalIgnoreCase)
                             && !string.IsNullOrWhiteSpace(fpgen.Source)
                    ? $"{fpgen.Source}{tag}"
                    : Tr.RuntimeNotInstalled;
            }

            parts.Add(Tr.WithDetail("fpgen", fpgenLabel));
        }

        RuntimeSourcesText = parts.Count > 0 ? string.Join(" · ", parts) : "—";

        if (string.Equals(camSource, "bundle", StringComparison.OrdinalIgnoreCase))
        {
            IsCamoufoxBundled = true;
            MaintainCamoufoxButtonText = Tr.VerifyBundledCamoufox;
            BundledRuntimeNoteText = Tr.BundledRuntimeNote;
        }
        else
        {
            IsCamoufoxBundled = false;
            MaintainCamoufoxButtonText = Tr.MaintainCamoufox;
            BundledRuntimeNoteText = string.Empty;
        }
    }

    /// <summary>
    /// ACP-exclusive: Safely recycles idle (or forced) browser/engine resources to reclaim memory.
    /// </summary>
    [RelayCommand]
    public Task RecycleBrowserAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        BrowserRecycleResponse res = await session.RecycleBrowserAsync(ForceRecycle).ConfigureAwait(false);
        if (res.Recycled)
        {
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.BrowserMemoryFreed, Tr.BrowserMemoryFreedDetail);
        }
        else if (res.Busy)
        {
            Context.Notifications.Notify(NotificationSeverity.Warning, Tr.GatewayBusy, Tr.GatewayBusyDetail);
        }
        else
        {
            Context.Notifications.Notify(NotificationSeverity.Info, Tr.NothingToRecycle, Tr.NothingToRecycleDetail);
        }

        await RefreshAsync().ConfigureAwait(false);
    });

    [RelayCommand]
    public Task ExportDiagnosticsAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException(Tr.NotConnectedToGateway);
        JsonElement bundle = await session.ExportDiagnosticsAsync().ConfigureAwait(false);
        byte[] bytes = Encoding.UTF8.GetBytes(bundle.GetRawText());
        bool saved = await Context.Files.SaveBytesAsync(
                Tr.ExportRedactedDiagnostics,
                $"ais2api-diagnostics-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.json",
                "json",
                bytes)
            .ConfigureAwait(false);
        if (saved)
        {
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.DiagnosticsExported, Tr.DiagnosticsExportedDetail);
        }
    });

    [RelayCommand]
    public Task RunLocalDoctorAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException(Tr.DoctorUnsupported);
        }

        JsonElement result = await host.DoctorAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() => DoctorSummaryText = result.GetRawText());
    }, Tr.DoctorDone);

    [RelayCommand]
    public Task MaintainCamoufoxRuntimeAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException(Tr.CamoufoxMaintenanceUnsupported);
        }

        Context.Dispatcher.Post(() => MaintenanceLogLines.Clear());
        await host.RunSetupAsync(
            "camoufox",
            line => Context.Dispatcher.Post(() => MaintenanceLogLines.Add(GatewayFormatters.StripAnsi(line))))
            .ConfigureAwait(false);
    }, Tr.CamoufoxMaintenanceDone);
}
