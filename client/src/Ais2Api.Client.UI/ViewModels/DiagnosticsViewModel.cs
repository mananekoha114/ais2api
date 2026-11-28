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
