// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record WaitingRequestItemViewModel(
    string RequestId,
    string EndpointLabel,
    string Model,
    bool Stream,
    string WaitDisplay);

/// <summary>
/// Module 2: Gateway dashboard, first-run local setup wizard, and ACP-exclusive live active queue
/// monitor (<c>request.live</c> + <c>queue.snapshot</c> + <c>queue.cancel</c> + <c>queue.drain</c>).
/// </summary>
public sealed partial class DashboardQueueViewModel : ModuleViewModelBase
{
    public DashboardQueueViewModel(UiAppContext context)
        : base(context, NavigationModule.DashboardQueue, "概览与活动队列")
    {
    }

    public bool HasLocalGatewayHost => Context.LocalGatewayHost is { IsSupported: true };

    [ObservableProperty]
    private string _serviceStateText = "未连接";

    [ObservableProperty]
    private string _versionText = "—";

    [ObservableProperty]
    private string _uptimeText = "—";

    [ObservableProperty]
    private string _activeAccountText = "—";

    [ObservableProperty]
    private string _queuedCountText = "0";

    [ObservableProperty]
    private string _connectionsCountText = "0";

    [ObservableProperty]
    private string _loggingHealthText = "—";

    [ObservableProperty]
    private bool _hasActiveRequest;

    [ObservableProperty]
    private string _activeRequestId = string.Empty;

    [ObservableProperty]
    private string _activeRequestSummary = "当前无执行中请求";

    [ObservableProperty]
    private string _activeRequestMetrics = string.Empty;

    [ObservableProperty]
    private string _setupBackend = "spidermonkey";

    [ObservableProperty]
    private bool _isSetupRunning;

    public ObservableCollection<WaitingRequestItemViewModel> WaitingRequests { get; } = [];
    public ObservableCollection<string> SetupProgressLines { get; } = [];

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshAsync();

    [RelayCommand]
    public Task RefreshAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            ServiceStateText = "未连接";
            return;
        }

        StatusDto status = await session.GetStatusAsync().ConfigureAwait(false);
        QueueSnapshotDto queue = await session.GetQueueSnapshotAsync().ConfigureAwait(false);

        Context.Dispatcher.Post(() =>
        {
            ApplyStatus(status);
            ApplyQueueSnapshot(queue);
        });
    });

    public void ApplyStatus(StatusDto status)
    {
        ServiceStateText = status.Ready == true ? "就绪" : (status.Running == true ? "运行中（未就绪）" : "已停止");
        VersionText = string.IsNullOrEmpty(status.Version) ? "—" : status.Version;
        UptimeText = GatewayFormatters.FormatDuration(status.UptimeSeconds);
        ActiveAccountText = string.IsNullOrEmpty(status.ActiveGenerationAccountId) ? "—" : status.ActiveGenerationAccountId;
        QueuedCountText = GatewayFormatters.FormatNumber(status.Queued ?? 0);
        ConnectionsCountText = GatewayFormatters.FormatNumber(status.Connections ?? 0);
        LoggingHealthText = status.LoggingHealthy == false
            ? $"异常（待写入 {GatewayFormatters.FormatNumber(status.PendingLogs ?? 0)}）"
            : "正常";
    }

    public void ApplyQueueSnapshot(QueueSnapshotDto snapshot)
    {
        if (snapshot.Active is QueueActiveRequestDto active)
        {
            HasActiveRequest = true;
            ActiveRequestId = active.RequestId;
            string streamTag = active.Stream ? "流式" : "非流式";
            ActiveRequestSummary =
                $"{GatewayFormatters.EndpointLabel(active.Endpoint)} · {GatewayFormatters.ModelId(active.Model)} · {streamTag} · 账号 {active.AccountId} ({GatewayFormatters.BackendLabel(active.Backend)})";
            string ttft = active.FirstTokenMs.HasValue ? $"{active.FirstTokenMs.Value} ms" : "等待首字";
            string tps = active.TokensPerSecond.ToString("0.0", CultureInfo.InvariantCulture);
            ActiveRequestMetrics =
                $"尝试 #{active.Attempt} · 轮次 #{active.Round} · TTFT {ttft} · {tps} tok/s · 已生成 {GatewayFormatters.FormatNumber(active.ProducedTokens)} tok · 耗时 {active.ElapsedMs} ms";
        }
        else
        {
            HasActiveRequest = false;
            ActiveRequestId = string.Empty;
            ActiveRequestSummary = "当前无执行中请求";
            ActiveRequestMetrics = string.Empty;
        }

        WaitingRequests.Clear();
        foreach (QueueWaitingRequestDto q in snapshot.Queued)
        {
            WaitingRequests.Add(new WaitingRequestItemViewModel(
                q.RequestId,
                GatewayFormatters.EndpointLabel(q.Endpoint),
                GatewayFormatters.ModelId(q.Model),
                q.Stream,
                $"{q.WaitMs} ms"));
        }

        QueuedCountText = GatewayFormatters.FormatNumber(snapshot.Queued.Count);
    }

    /// <summary>
    /// Handles incoming <c>request.live</c> ACP push events in real time without HTTP polling.
    /// </summary>
    public void HandleRequestLiveEvent(AcpEventPushEnvelope envelope)
    {
        if (envelope.Data is null || envelope.Data.Value.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        JsonElement data = envelope.Data.Value;
        if (data.TryGetProperty("queued", out _) || data.TryGetProperty("active", out _))
        {
            QueueSnapshotDto? snapshot = data.Deserialize(AcpJsonContext.Default.QueueSnapshotDto);
            if (snapshot is not null)
            {
                Context.Dispatcher.Post(() => ApplyQueueSnapshot(snapshot));
                return;
            }
        }

        if (data.TryGetProperty("request_id", out _))
        {
            QueueActiveRequestDto? active = data.Deserialize(AcpJsonContext.Default.QueueActiveRequestDto);
            if (active is not null)
            {
                Context.Dispatcher.Post(() => ApplyQueueSnapshot(new QueueSnapshotDto
                {
                    Active = active,
                    Queued = WaitingRequests.Select(w => new QueueWaitingRequestDto
                    {
                        RequestId = w.RequestId,
                        Endpoint = w.EndpointLabel,
                        Model = w.Model,
                        Stream = w.Stream,
                    }).ToList(),
                }));
            }
        }
    }

    [RelayCommand]
    public Task CancelActiveRequestAsync() => CancelRequestAsync(ActiveRequestId);

    [RelayCommand]
    public Task CancelRequestAsync(string? requestId) => RunSafelyAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return;
        }

        AcpSessionClient session = GetConnectedSession()
            ?? throw new InvalidOperationException("当前未连接网关。");

        QueueCancelResponse res = await session.CancelQueueRequestAsync(requestId).ConfigureAwait(false);
        QueueSnapshotDto updated = await session.GetQueueSnapshotAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() => ApplyQueueSnapshot(updated));

        if (!res.Cancelled)
        {
            Context.Notifications.Notify(NotificationSeverity.Warning, "取消请求", $"请求 {requestId} 状态：{res.State}");
        }
    }, "已发送取消请求");

    [RelayCommand]
    public Task DrainWaitingQueueAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession()
            ?? throw new InvalidOperationException("当前未连接网关。");

        QueueDrainResponse res = await session.DrainQueueAsync(includeActive: false).ConfigureAwait(false);
        QueueSnapshotDto updated = await session.GetQueueSnapshotAsync().ConfigureAwait(false);
        Context.Dispatcher.Post(() => ApplyQueueSnapshot(updated));
        Context.Notifications.Notify(NotificationSeverity.Info, "排空等待队列", $"已取消 {res.CancelledQueued} 条排队请求。");
    });

    [RelayCommand]
    public Task ProbeAllAccountsAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession()
            ?? throw new InvalidOperationException("当前未连接网关。");
        await session.ProbeAccountsAsync().ConfigureAwait(false);
    }, "已启动全账号检测");

    [RelayCommand]
    public Task ReloadConfigAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient session = GetConnectedSession()
            ?? throw new InvalidOperationException("当前未连接网关。");
        await session.ReloadConfigAsync().ConfigureAwait(false);
    }, "已重载服务配置");

    [RelayCommand]
    public Task RunLocalSetupAsync() => RunSafelyAsync(async () =>
    {
        if (Context.LocalGatewayHost is not { IsSupported: true } host)
        {
            throw new PlatformNotSupportedException("当前平台不支持本机网关初始化。");
        }

        IsSetupRunning = true;
        Context.Dispatcher.Post(() => SetupProgressLines.Clear());
        try
        {
            await host.InitAsync().ConfigureAwait(false);
            await host.RunSetupAsync(
                SetupBackend,
                line => Context.Dispatcher.Post(() => SetupProgressLines.Add(GatewayFormatters.StripAnsi(line))))
                .ConfigureAwait(false);
        }
        finally
        {
            IsSetupRunning = false;
        }
    }, "本机运行环境准备完成");
}
