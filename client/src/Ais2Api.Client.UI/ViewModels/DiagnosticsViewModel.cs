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
using Ais2Api.Acp.Protocol;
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
    string LastAtText)
{
    /// <summary>The row's tooltip: what the event means and when it last happened.</summary>
    public string Tip => string.IsNullOrEmpty(EventHint)
        ? Tr.EventLastAt(LastAtText)
        : EventHint + "\n" + Tr.EventLastAt(LastAtText);
}

/// <summary>One runtime engine of the gateway (SpiderMonkey, Camoufox, fpgen) with its state and tone.</summary>
public sealed record RuntimeEngineViewModel(
    string Id,
    string Name,
    string Description,
    string Icon,
    string StatusText,
    SemanticTone Tone);

/// <summary>
/// Module 9: the runtime engines, browser adapter diagnostics with the ACP-exclusive
/// <c>browser.recycle</c>, the dual-backend event counters (Total / 7d / Today), the redacted
/// diagnostics export, and local runtime maintenance (doctor, Camoufox setup and its log).
/// </summary>
public sealed partial class DiagnosticsViewModel : ModuleViewModelBase, IRefreshable, IDisposable
{
    public const string SpiderMonkeyEngineId = "spidermonkey";
    public const string CamoufoxEngineId = "camoufox";
    public const string FpgenEngineId = "fpgen";

    // The last summary, so a language switch can rebuild the texts.
    private DiagnosticsSummaryDto? _summary;

    public DiagnosticsViewModel(UiAppContext context)
        : base(context, NavigationModule.Diagnostics)
    {
        DebugLogging = new DebugLoggingControlViewModel(context, GetConnectedSession);
        EventCounters.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasEventCounters));
        RuntimeEngines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRuntimeEngines));
        MaintenanceLogLines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMaintenanceLog));
    }

    public override string Title => Tr.DiagnosticsTitle;

    public DebugLoggingControlViewModel DebugLogging { get; }

    public void HandleDebugLoggingChangedEvent(AcpEventPushEnvelope envelope, AcpSessionClient? sourceSession = null) =>
        DebugLogging.HandleEvent(envelope, sourceSession);

    public bool HasLocalGatewayHost => Context.LocalGatewayHost is { IsSupported: true };

    public ObservableCollection<RuntimeEngineViewModel> RuntimeEngines { get; } = [];
    public ObservableCollection<BackendEventCounterRowViewModel> EventCounters { get; } = [];
    public ObservableCollection<string> MaintenanceLogLines { get; } = [];

    public bool HasRuntimeEngines => RuntimeEngines.Count > 0;
    public bool HasEventCounters => EventCounters.Count > 0;
    public bool HasMaintenanceLog => MaintenanceLogLines.Count > 0;
    public bool HasDoctorResult => !string.IsNullOrEmpty(DoctorSummaryText);

    [ObservableProperty] private string _browserStatusText = "—";
    [ObservableProperty] private SemanticTone _browserStatusTone = SemanticTone.Neutral;
    [ObservableProperty] private string _browserPhaseText = "—";
    [ObservableProperty] private string _proxyModeText = "—";

    /// <summary>The relay proxy's last error, shown under the proxy card; empty when there is none.</summary>
    [ObservableProperty] private string _proxyErrorText = string.Empty;

    [ObservableProperty] private bool _hasProxyPoolDiagnostics;
    [ObservableProperty] private string _proxyPoolStatusText = "—";
    [ObservableProperty] private SemanticTone _proxyPoolStatusTone = SemanticTone.Neutral;
    [ObservableProperty] private string _proxyPoolDetailText = string.Empty;

    [ObservableProperty] private string _cookieRefreshText = "—";
    [ObservableProperty] private string _modelDiscoveryText = "—";
    [ObservableProperty] private string _eventsSinceText = "—";
    [ObservableProperty] private bool _isCamoufoxBundled;
    [ObservableProperty] private string _maintainCamoufoxButtonText = Tr.MaintainCamoufox;
    [ObservableProperty] private string _camoufoxMaintenanceDescription = Tr.CamoufoxMaintenanceDescription;
    [ObservableProperty] private bool _forceRecycle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDoctorResult))]
    private string _doctorSummaryText = string.Empty;

    [ObservableProperty] private bool _isDoctorExpanded;
    [ObservableProperty] private bool _isMaintaining;
    [ObservableProperty] private bool _isMaintenanceLogExpanded;

    public override Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        DebugLogging.SetPageVisible(Context.Visibility.IsVisibleInForeground);
        return RefreshAsync();
    }

    public override Task DeactivateAsync()
    {
        DebugLogging.SetPageVisible(false);
        return Task.CompletedTask;
    }

    public void Dispose() => DebugLogging.Dispose();

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            Context.Dispatcher.Post(() =>
            {
                if (GetConnectedSession() is null)
                {
                    DebugLogging.ResetDisconnected();
                }
            });
            return;
        }

        long debugVersion = DebugLogging.CurrentStateVersion;
        DiagnosticsSummaryDto summary = await session.GetDiagnosticsSummaryAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() =>
        {
            if (!ReferenceEquals(GetConnectedSession(), session))
            {
                return;
            }

            ApplyDiagnostics(summary, session, debugVersion);
        });
        if (summary.DebugLogging is null && ReferenceEquals(GetConnectedSession(), session))
        {
            await DebugLogging.RefreshAsync().ConfigureAwait(false);
        }
    });

    protected override void OnLanguageChanged()
    {
        if (_summary is not null)
        {
            ApplyDiagnostics(_summary);
        }

        if (!IsCamoufoxBundled)
        {
            MaintainCamoufoxButtonText = Tr.MaintainCamoufox;
            CamoufoxMaintenanceDescription = Tr.CamoufoxMaintenanceDescription;
        }

        DebugLogging.OnLanguageChanged();
    }

    public void ApplyDiagnostics(DiagnosticsSummaryDto summary) =>
        ApplyDiagnostics(summary, sourceSession: null, debugVersion: null);

    private void ApplyDiagnostics(DiagnosticsSummaryDto summary, AcpSessionClient? sourceSession, long? debugVersion)
    {
        _summary = summary;
        BrowserDiagnosticsDto? b = summary.Browser;
        BrowserStatusDisplay status = GatewayFormatters.BrowserStatus(b?.Status);
        BrowserStatusText = status.Text;
        BrowserStatusTone = status.Tone;
        BrowserPhaseText = Tr.BrowserPhaseLine(GatewayFormatters.BrowserPhase(b?.Phase));
        ProxyModeText = GatewayFormatters.ProxyModeLabel(b?.Proxy?.Mode);
        ProxyErrorText = string.IsNullOrEmpty(b?.Proxy?.RelayError)
            ? string.Empty
            : Tr.ProxyRelayError(b.Proxy.RelayError);
        ApplyProxyPool(summary.ProxyPool);
        if (summary.DebugLogging is not null)
        {
            DebugLogging.ApplyState(summary.DebugLogging, sourceSession, debugVersion);
        }

        CookieRefreshText = GatewayFormatters.CookieRefreshLabel(b?.CookieRefresh);
        ModelDiscoveryText = GatewayFormatters.ModelDiscoveryLabel(b?.ModelDiscovery);
        EventsSinceText = summary.Events?.Since is > 0
            ? GatewayFormatters.FormatTimestamp(summary.Events.Since)
            : "—";

        ApplyRuntime(summary.Runtime);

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

    private void ApplyProxyPool(ProxyPoolDiagnosticsDto? pool)
    {
        if (pool is null)
        {
            HasProxyPoolDiagnostics = false;
            ProxyPoolStatusText = "—";
            ProxyPoolStatusTone = SemanticTone.Neutral;
            ProxyPoolDetailText = string.Empty;
            return;
        }

        HasProxyPoolDiagnostics = true;
        string policyLabel = GatewayFormatters.ProxyFailoverPolicyShortLabel(pool.FailoverPolicy);
        ProxyPoolDetailText = Tr.ProxyPoolDiagnosticsDetail(
            policyLabel,
            pool.Count,
            pool.EnabledCount,
            pool.HealthyCount,
            pool.UnhealthyCount);

        if (!pool.Enabled)
        {
            ProxyPoolStatusText = Tr.ProxyPoolDiagnosticsDisabled;
            ProxyPoolStatusTone = SemanticTone.Neutral;
        }
        else if (pool.UnhealthyCount > 0)
        {
            ProxyPoolStatusText = pool.EnabledCount > 0 && pool.UnhealthyCount == pool.EnabledCount
                ? Tr.ProxyPoolDiagnosticsNoHealthy
                : Tr.ProxyPoolDiagnosticsDegraded(pool.HealthyCount, pool.EnabledCount, pool.UnhealthyCount);
            ProxyPoolStatusTone = SemanticTone.Critical;
        }
        else if (pool.EnabledCount > 0 && pool.HealthyCount == pool.EnabledCount)
        {
            ProxyPoolStatusText = Tr.ProxyPoolDiagnosticsHealthy(pool.HealthyCount, pool.EnabledCount);
            ProxyPoolStatusTone = SemanticTone.Success;
        }
        else if (pool.HealthyCount == 0 && pool.UnhealthyCount == 0)
        {
            ProxyPoolStatusText = pool.EnabledCount == 0
                ? Tr.ProxyPoolDiagnosticsNoEnabled
                : Tr.ProxyPoolDiagnosticsPending(pool.EnabledCount);
            ProxyPoolStatusTone = SemanticTone.Neutral;
        }
        else
        {
            ProxyPoolStatusText = Tr.ProxyPoolDiagnosticsPartial(pool.HealthyCount, pool.EnabledCount);
            ProxyPoolStatusTone = SemanticTone.Caution;
        }
    }

    private void ApplyRuntime(RuntimeDiagnosticsDto? runtime)
    {
        RuntimeEngines.Clear();
        if (runtime is not null)
        {
            (string spiderMonkeyText, SemanticTone spiderMonkeyTone) = DescribeSpiderMonkey(runtime.Spidermonkey);
            RuntimeEngines.Add(new RuntimeEngineViewModel(
                SpiderMonkeyEngineId, "SpiderMonkey", Tr.SpiderMonkeyDescription, "code", spiderMonkeyText, spiderMonkeyTone));
            (string camoufoxText, SemanticTone camoufoxTone) = DescribeCamoufox(runtime.Camoufox);
            RuntimeEngines.Add(new RuntimeEngineViewModel(
                CamoufoxEngineId, "Camoufox", Tr.CamoufoxDescription, "globe", camoufoxText, camoufoxTone));
            (string fpgenText, SemanticTone fpgenTone) = DescribeFpgen(runtime.FpgenModel);
            RuntimeEngines.Add(new RuntimeEngineViewModel(
                FpgenEngineId, Tr.FpgenName, Tr.FpgenDescription, "scan", fpgenText, fpgenTone));
        }

        if (string.Equals(runtime?.Camoufox?.Source, "bundle", StringComparison.OrdinalIgnoreCase))
        {
            IsCamoufoxBundled = true;
            MaintainCamoufoxButtonText = Tr.VerifyBundledCamoufox;
            CamoufoxMaintenanceDescription = Tr.BundledRuntimeNote;
        }
        else
        {
            IsCamoufoxBundled = false;
            MaintainCamoufoxButtonText = Tr.MaintainCamoufox;
            CamoufoxMaintenanceDescription = Tr.CamoufoxMaintenanceDescription;
        }
    }

    // The engine states follow the WebUI diagnostics page.
    private static (string Text, SemanticTone Tone) DescribeSpiderMonkey(RuntimeSpidermonkeyDto? sm)
    {
        if (sm is null)
        {
            return (Tr.EngineNotReported, SemanticTone.Neutral);
        }

        if (!sm.Available)
        {
            return (Tr.SpiderMonkeyNotBuilt, SemanticTone.Neutral);
        }

        if (string.Equals(sm.State, "ready", StringComparison.OrdinalIgnoreCase))
        {
            return (Tr.SpiderMonkeyReady, SemanticTone.Success);
        }

        string text = sm.SetupNeeded ? Tr.SpiderMonkeyNeedsFpgen
            : string.IsNullOrWhiteSpace(sm.State) ? Tr.EngineNotReported
            : sm.State;
        return (text, SemanticTone.Caution);
    }

    private static (string Text, SemanticTone Tone) DescribeCamoufox(RuntimeCamoufoxDto? cam)
    {
        if (cam is null)
        {
            return (Tr.EngineNotReported, SemanticTone.Neutral);
        }

        string source = cam.Source ?? string.Empty;
        bool installed = string.Equals(cam.State, "installed", StringComparison.OrdinalIgnoreCase);
        if (string.Equals(source, "bundle", StringComparison.OrdinalIgnoreCase))
        {
            return (WithVersion(Tr.RuntimeBundled, cam.Pinned), SemanticTone.Success);
        }

        if (string.Equals(source, "setup", StringComparison.OrdinalIgnoreCase))
        {
            return cam.SetupNeeded
                ? (Tr.RuntimeSetupNeedsUpdate, SemanticTone.Caution)
                : (WithVersion(Tr.RuntimeSetupInstalled, cam.Pinned), SemanticTone.Success);
        }

        if (string.Equals(source, "browser_executable", StringComparison.OrdinalIgnoreCase)
            || string.Equals(source, "custom", StringComparison.OrdinalIgnoreCase))
        {
            return installed
                ? (WithVersion(Tr.RuntimeCustomPath, cam.Pinned), SemanticTone.Success)
                : (Tr.RuntimeCustomPathMissing, SemanticTone.Caution);
        }

        if (string.Equals(cam.State, "unpinned", StringComparison.OrdinalIgnoreCase))
        {
            return (Tr.RuntimeUnpinned, SemanticTone.Neutral);
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            return (cam.SetupNeeded ? Tr.RuntimeNotInstalledNeedsSetup : Tr.RuntimeNotInstalled, SemanticTone.Caution);
        }

        return (WithVersion(source, cam.Pinned), installed ? SemanticTone.Success : SemanticTone.Neutral);
    }

    private static (string Text, SemanticTone Tone) DescribeFpgen(RuntimeFpgenDto? fpgen)
    {
        if (fpgen is null)
        {
            return (Tr.EngineNotReported, SemanticTone.Neutral);
        }

        bool installed = string.Equals(fpgen.State, "installed", StringComparison.OrdinalIgnoreCase);
        if (string.Equals(fpgen.Source, "embedded", StringComparison.OrdinalIgnoreCase))
        {
            return (WithVersion(Tr.RuntimeEmbedded, fpgen.Tag), SemanticTone.Success);
        }

        if (string.Equals(fpgen.Source, "setup", StringComparison.OrdinalIgnoreCase))
        {
            return installed
                ? (WithVersion(Tr.RuntimeSetupInstalled, fpgen.Tag), SemanticTone.Success)
                : (Tr.RuntimeNotInstalledNeedsSetup, SemanticTone.Caution);
        }

        return installed && !string.IsNullOrWhiteSpace(fpgen.Source)
            ? (WithVersion(fpgen.Source, fpgen.Tag), SemanticTone.Success)
            : (Tr.RuntimeNotInstalled, SemanticTone.Caution);
    }

    private static string WithVersion(string label, string? version) =>
        string.IsNullOrWhiteSpace(version) ? label : $"{label} · {version}";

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

    /// <summary>Opens the diagnostics bundle dialog; works without a connection.</summary>
    [RelayCommand]
    public Task ExportDiagnosticsAsync() => RunSafelyAsync(() => DiagnosticsBundleDialogViewModel.ShowAsync(Context));

    [RelayCommand]
    public Task RunLocalDoctorAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException(Tr.DoctorUnsupported);
        }

        JsonElement result = await host.DoctorAsync().ConfigureAwait(false);
        string text = LogsViewModel.IndentJson(result.GetRawText());
        Context.Dispatcher.Post(() =>
        {
            DoctorSummaryText = text;
            IsDoctorExpanded = true;
        });
    }, Tr.DoctorDone);

    [RelayCommand]
    public Task MaintainCamoufoxRuntimeAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException(Tr.CamoufoxMaintenanceUnsupported);
        }

        // The log opens while the maintenance runs, so its progress is visible.
        Context.Dispatcher.Post(() =>
        {
            MaintenanceLogLines.Clear();
            IsMaintaining = true;
            IsMaintenanceLogExpanded = true;
        });
        try
        {
            using (Context.BeginIntentionalLocalLifecycle())
            {
                await host.RunSetupAsync(
                    "camoufox",
                    line => Context.Dispatcher.Post(() => MaintenanceLogLines.Add(GatewayFormatters.StripAnsi(line))))
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            Context.Dispatcher.Post(() => IsMaintaining = false);
        }
    }, Tr.CamoufoxMaintenanceDone);
}
