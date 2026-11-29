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
        : base(context, NavigationModule.Diagnostics, "诊断与维护")
    {
    }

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
    [ObservableProperty] private string _maintainCamoufoxButtonText = "维护 / 更新 Camoufox 运行时";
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
            ProxyModeText += $"（错误：{b.Proxy.RelayError}）";
        }

        CookieRefreshText = GatewayFormatters.CookieRefreshLabel(b?.CookieRefresh);
        ModelDiscoveryText = GatewayFormatters.ModelDiscoveryLabel(b?.ModelDiscovery);
        EventsSinceText = summary.Events?.Since is > 0
            ? $"统计起点：{GatewayFormatters.FormatTimestamp(summary.Events.Since)}"
            : "统计起点：—";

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
            MaintainCamoufoxButtonText = "维护 / 更新 Camoufox 运行时";
            BundledRuntimeNoteText = string.Empty;
            return;
        }

        List<string> parts = [];
        if (runtime.Spidermonkey is RuntimeSpidermonkeyDto sm)
        {
            string smState;
            if (!sm.Available)
            {
                smState = "未编入";
            }
            else if (string.Equals(sm.State, "ready", StringComparison.OrdinalIgnoreCase) || !sm.SetupNeeded)
            {
                smState = "内置就绪";
            }
            else
            {
                smState = sm.SetupNeeded ? "需准备 fpgen" : sm.State;
            }

            parts.Add($"SpiderMonkey：{smState}");
        }

        string camSource = runtime.Camoufox?.Source ?? string.Empty;
        if (runtime.Camoufox is RuntimeCamoufoxDto cam)
        {
            string pinned = !string.IsNullOrWhiteSpace(cam.Pinned) ? $" ({cam.Pinned})" : string.Empty;
            string camLabel;
            if (string.Equals(camSource, "bundle", StringComparison.OrdinalIgnoreCase))
            {
                camLabel = $"随包内置 (bundle){pinned}";
            }
            else if (string.Equals(camSource, "setup", StringComparison.OrdinalIgnoreCase))
            {
                camLabel = cam.SetupNeeded ? "setup（需更新）" : $"setup 安装{pinned}";
            }
            else if (string.Equals(camSource, "browser_executable", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(camSource, "custom", StringComparison.OrdinalIgnoreCase))
            {
                camLabel = string.Equals(cam.State, "installed", StringComparison.OrdinalIgnoreCase)
                    ? $"自定义路径{pinned}"
                    : "自定义路径（未找到）";
            }
            else if (string.Equals(cam.State, "unpinned", StringComparison.OrdinalIgnoreCase))
            {
                camLabel = "当前平台未固定";
            }
            else if (string.IsNullOrWhiteSpace(camSource))
            {
                camLabel = cam.SetupNeeded ? "未安装（需 setup）" : "未安装";
            }
            else
            {
                camLabel = $"{camSource}{pinned}";
            }

            parts.Add($"Camoufox：{camLabel}");
        }

        if (runtime.FpgenModel is RuntimeFpgenDto fpgen)
        {
            string tag = !string.IsNullOrWhiteSpace(fpgen.Tag) ? $" ({fpgen.Tag})" : string.Empty;
            string fpgenLabel;
            if (string.Equals(fpgen.Source, "embedded", StringComparison.OrdinalIgnoreCase))
            {
                fpgenLabel = $"二进制内嵌 (embedded){tag}";
            }
            else if (string.Equals(fpgen.Source, "setup", StringComparison.OrdinalIgnoreCase))
            {
                fpgenLabel = string.Equals(fpgen.State, "installed", StringComparison.OrdinalIgnoreCase)
                    ? $"setup 安装{tag}"
                    : "setup（未安装）";
            }
            else
            {
                fpgenLabel = string.Equals(fpgen.State, "installed", StringComparison.OrdinalIgnoreCase)
                             && !string.IsNullOrWhiteSpace(fpgen.Source)
                    ? $"{fpgen.Source}{tag}"
                    : "未安装";
            }

            parts.Add($"fpgen：{fpgenLabel}");
        }

        RuntimeSourcesText = parts.Count > 0 ? string.Join(" · ", parts) : "—";

        if (string.Equals(camSource, "bundle", StringComparison.OrdinalIgnoreCase))
        {
            IsCamoufoxBundled = true;
            MaintainCamoufoxButtonText = "校验随包内置 Camoufox（免下载）";
            BundledRuntimeNoteText = "当前运行随客户端一并打包的锁定版 Camoufox 与内嵌 fpgen 模型，随客户端安装包统一更新，无需联网下载。";
        }
        else
        {
            IsCamoufoxBundled = false;
            MaintainCamoufoxButtonText = "维护 / 更新 Camoufox 运行时";
            BundledRuntimeNoteText = string.Empty;
        }
    }

    /// <summary>
    /// ACP-exclusive: Safely recycles idle (or forced) browser/engine resources to reclaim memory.
    /// </summary>
    [RelayCommand]
    public Task RecycleBrowserAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        BrowserRecycleResponse res = await session.RecycleBrowserAsync(ForceRecycle).ConfigureAwait(false);
        if (res.Recycled)
        {
            Context.Notifications.Notify(NotificationSeverity.Success, "已回收浏览器内存", "空闲适配器与浏览器资源已安全释放。");
        }
        else if (res.Busy)
        {
            Context.Notifications.Notify(NotificationSeverity.Warning, "网关正在处理请求", "当前存在活跃生成请求，请等待完成或勾选强制回收。");
        }
        else
        {
            Context.Notifications.Notify(NotificationSeverity.Info, "无需回收", "当前没有运行中的浏览器适配器实例。");
        }

        await RefreshAsync().ConfigureAwait(false);
    });

    [RelayCommand]
    public Task ExportDiagnosticsAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession() ?? throw new InvalidOperationException("未连接网关。");
        JsonElement bundle = await session.ExportDiagnosticsAsync().ConfigureAwait(false);
        byte[] bytes = Encoding.UTF8.GetBytes(bundle.GetRawText());
        bool saved = await Context.Files.SaveBytesAsync(
                "导出脱敏诊断包",
                $"ais2api-diagnostics-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.json",
                "json",
                bytes)
            .ConfigureAwait(false);
        if (saved)
        {
            Context.Notifications.Notify(NotificationSeverity.Success, "诊断包已导出", "已自动脱敏，不包含 Cookie 或敏感密钥。");
        }
    });

    [RelayCommand]
    public Task RunLocalDoctorAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException("当前平台不支持本机 doctor 诊断。");
        }

        JsonElement result = await host.DoctorAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() => DoctorSummaryText = result.GetRawText());
    }, "本机环境检查完成");

    [RelayCommand]
    public Task MaintainCamoufoxRuntimeAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException("当前平台不支持本机 Camoufox 运行时维护。");
        }

        Context.Dispatcher.Post(() => MaintenanceLogLines.Clear());
        await host.RunSetupAsync(
            "camoufox",
            line => Context.Dispatcher.Post(() => MaintenanceLogLines.Add(GatewayFormatters.StripAnsi(line))))
            .ConfigureAwait(false);
    }, "Camoufox 运行时维护完成");
}
