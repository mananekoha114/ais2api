// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Acp.Transports;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls.Platform;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>
/// The rebuilt shell: adaptive layout, navigation, back navigation out of sub pages, the gateway card and
/// its flyout, the in-shell dialog overlay and the InfoBar stack.
/// </summary>
public sealed class ShellTests
{
    [Theory]
    [InlineData(1920, ShellLayoutMode.Expanded)]
    [InlineData(1008, ShellLayoutMode.Expanded)]
    [InlineData(1007.5, ShellLayoutMode.Compact)]
    [InlineData(1007, ShellLayoutMode.Compact)]
    [InlineData(641, ShellLayoutMode.Compact)]
    [InlineData(640.5, ShellLayoutMode.Compact)]
    [InlineData(640, ShellLayoutMode.Minimal)]
    [InlineData(320, ShellLayoutMode.Minimal)]
    public void ResolveLayoutMode_UsesTheWebUiBreakpoints(double width, ShellLayoutMode expected) =>
        Assert.Equal(expected, MainShellViewModel.ResolveLayoutMode(width));

    [Fact]
    public async Task ExpandedPane_FoldsToTheRail()
    {
        await using MainShellViewModel shell = CreateOfflineShell(out _);
        shell.UpdateViewportWidth(1280);

        Assert.Equal(ShellLayoutMode.Expanded, shell.LayoutMode);
        Assert.True(shell.HasPane);
        Assert.True(shell.IsPaneOpen);
        Assert.Equal(MainShellViewModel.ExpandedPaneWidth, shell.PaneWidth);
        Assert.Equal(MainShellViewModel.ExpandedPaneWidth, shell.PaneReservedWidth);
        Assert.False(shell.AreBottomTabsVisible);

        shell.TogglePaneCommand.Execute(null);
        Assert.True(shell.IsPaneCollapsed);
        Assert.False(shell.IsPaneOpen);
        Assert.Equal(MainShellViewModel.CompactPaneWidth, shell.PaneWidth);
        Assert.Equal(MainShellViewModel.CompactPaneWidth, shell.PaneReservedWidth);

        shell.TogglePaneCommand.Execute(null);
        Assert.False(shell.IsPaneCollapsed);
        Assert.Equal(MainShellViewModel.ExpandedPaneWidth, shell.PaneWidth);
    }

    [Fact]
    public async Task CompactPane_OpensOverTheContent_AndClosesOnNavigationOrLayoutChange()
    {
        await using MainShellViewModel shell = CreateOfflineShell(out _);
        shell.UpdateViewportWidth(900);

        Assert.Equal(ShellLayoutMode.Compact, shell.LayoutMode);
        Assert.False(shell.IsPaneOpen);
        Assert.Equal(MainShellViewModel.CompactPaneWidth, shell.PaneWidth);

        // The overlay draws the whole pane while the content keeps only the rail's space.
        shell.TogglePane();
        Assert.True(shell.IsPaneOverlayOpen);
        Assert.True(shell.IsPaneOpen);
        Assert.Equal(MainShellViewModel.ExpandedPaneWidth, shell.PaneWidth);
        Assert.Equal(MainShellViewModel.CompactPaneWidth, shell.PaneReservedWidth);

        await shell.NavigateToAsync(NavigationModule.Accounts);
        Assert.False(shell.IsPaneOverlayOpen);

        // A click outside the pane.
        shell.TogglePane();
        shell.ClosePaneOverlayCommand.Execute(null);
        Assert.False(shell.IsPaneOverlayOpen);

        // An overlay never survives a layout change; the expanded pane keeps its own state.
        shell.TogglePane();
        shell.UpdateViewportWidth(1200);
        Assert.False(shell.IsPaneOverlayOpen);
        Assert.True(shell.IsPaneOpen);
        shell.UpdateViewportWidth(900);
        Assert.False(shell.IsPaneOpen);
    }

    [Fact]
    public async Task MinimalLayout_ShowsBottomTabs_ExceptWhileTheKeyboardIsOpen()
    {
        await using MainShellViewModel shell = CreateOfflineShell(out _);
        shell.UpdateViewportWidth(412);
        shell.UpdateSafeAreaPadding(new Thickness(0, 36, 0, 24));

        Assert.Equal(ShellLayoutMode.Minimal, shell.LayoutMode);
        Assert.False(shell.HasPane);
        Assert.Equal(0, shell.PaneWidth);
        Assert.Equal(0, shell.PaneReservedWidth);
        Assert.True(shell.AreBottomTabsVisible);

        // The bottom safe area pads the tab bar instead of the whole shell.
        Assert.Equal(new Thickness(0, 36, 0, 0), shell.RootPadding);
        Assert.Equal(new Thickness(0, 0, 0, 24), shell.BottomTabsPadding);

        // There is no pane to open.
        shell.TogglePane();
        Assert.False(shell.IsPaneOverlayOpen);
        Assert.False(shell.IsPaneCollapsed);

        // The soft keyboard hides the tabs and lifts the content above itself.
        shell.UpdateInputPaneBottomInset(310);
        Assert.False(shell.AreBottomTabsVisible);
        Assert.Equal(new Thickness(0, 36, 0, 310), shell.RootPadding);

        shell.UpdateInputPaneBottomInset(0);
        Assert.True(shell.AreBottomTabsVisible);
        Assert.Equal(new Thickness(0, 36, 0, 0), shell.RootPadding);

        // Wider layouts have no tab bar, so the shell takes the bottom inset again.
        shell.UpdateViewportWidth(1280);
        Assert.False(shell.AreBottomTabsVisible);
        Assert.Equal(new Thickness(0, 36, 0, 24), shell.RootPadding);
    }

    [Fact]
    public async Task LayoutChange_RaisesEveryDerivedProperty()
    {
        await using MainShellViewModel shell = CreateOfflineShell(out _);
        shell.UpdateViewportWidth(1280);
        var raised = new List<string?>();
        shell.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        shell.UpdateViewportWidth(1100);
        Assert.DoesNotContain(nameof(MainShellViewModel.LayoutMode), raised);

        shell.UpdateViewportWidth(500);
        string[] derived =
        [
            nameof(MainShellViewModel.LayoutMode),
            nameof(MainShellViewModel.IsExpandedMode),
            nameof(MainShellViewModel.IsCompactMode),
            nameof(MainShellViewModel.IsMinimalMode),
            nameof(MainShellViewModel.HasPane),
            nameof(MainShellViewModel.IsPaneOpen),
            nameof(MainShellViewModel.PaneWidth),
            nameof(MainShellViewModel.PaneReservedWidth),
            nameof(MainShellViewModel.AreBottomTabsVisible),
            nameof(MainShellViewModel.RootPadding),
            nameof(MainShellViewModel.BottomTabsPadding),
            nameof(MainShellViewModel.DialogOverlayPadding),
            nameof(MainShellViewModel.DialogFooterBottomPadding),
        ];
        foreach (string name in derived)
        {
            Assert.Contains(name, raised);
        }

        // Layout passes of an unmeasured view report zero; they must not reset the layout.
        shell.UpdateViewportWidth(0);
        Assert.Equal(500, shell.ViewportWidth);
    }

    [Theory]
    [InlineData(InputPaneState.Open, 0, 581, 411, 289, 891, 21, 310)] // Android 15+ edge-to-edge: OccludedRect sits above safeBottom
    [InlineData(InputPaneState.Open, 0, 536, 411, 289, 825, 0, 289)] // Android 9-14 non-edge-to-edge: safeBottom is zero
    [InlineData(InputPaneState.Open, 0, 581, 411, 310, 891, 21, 310)] // OccludedRect already reaches ClientSize.Height (no double counting)
    [InlineData(InputPaneState.Closed, 0, 581, 411, 289, 891, 21, 0)] // Closed keyboard
    [InlineData(InputPaneState.Open, 0, 581, 411, 0, 891, 21, 0)] // Zero height
    [InlineData(InputPaneState.Open, 0, 581, 411, -10, 891, 21, 0)] // Negative height
    [InlineData(InputPaneState.Open, 0, 581, 411, double.NaN, 891, 21, 0)] // NaN height
    [InlineData(InputPaneState.Open, 0, 581, 411, double.PositiveInfinity, 891, 21, 0)] // Non-finite height
    [InlineData(InputPaneState.Open, 0, 200, 411, 200, 891, 21, 221)] // Floating keyboard mid-screen: gap bounded by safeBottom
    [InlineData(InputPaneState.Open, 0, 581, 411, 289, 891, -5, 289)] // Negative safeBottom ignored
    [InlineData(InputPaneState.Open, 0, 581, 411, 289, 891, double.NaN, 289)] // NaN safeBottom ignored
    public void ComputeInputPaneBottomInset_HandlesEdgeToEdgeAndEdgeCases(
        InputPaneState state,
        double rectX,
        double rectY,
        double rectWidth,
        double rectHeight,
        double clientHeight,
        double safeAreaBottom,
        double expected)
    {
        double actual = TopLevelShellInsetsSource.ComputeInputPaneBottomInset(
            state,
            new Rect(rectX, rectY, rectWidth, rectHeight),
            clientHeight,
            safeAreaBottom);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task DialogInsets_TrackSafeAreaAndKeyboard_AndRaisePropertyChanged()
    {
        await using MainShellViewModel shell = CreateOfflineShell(out _);
        shell.UpdateViewportWidth(412);

        var raised = new List<string?>();
        shell.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        shell.UpdateSafeAreaPadding(new Thickness(12, 45, 16, 21));

        // Keyboard closed: dialog overlay preserves left/top/right and leaves bottom at 0 for edge-to-edge sheets,
        // while the footer buttons clear the gesture navigation bar.
        Assert.Equal(new Thickness(12, 45, 16, 0), shell.DialogOverlayPadding);
        Assert.Equal(new Thickness(0, 0, 0, 21), shell.DialogFooterBottomPadding);
        Assert.Contains(nameof(MainShellViewModel.DialogOverlayPadding), raised);
        Assert.Contains(nameof(MainShellViewModel.DialogFooterBottomPadding), raised);

        // Keyboard open: dialog overlay lifts above the IME and the footer bottom margin collapses to 0.
        raised.Clear();
        shell.UpdateInputPaneBottomInset(310);

        Assert.Equal(new Thickness(12, 45, 16, 310), shell.DialogOverlayPadding);
        Assert.Equal(default, shell.DialogFooterBottomPadding);
        Assert.Contains(nameof(MainShellViewModel.DialogOverlayPadding), raised);
        Assert.Contains(nameof(MainShellViewModel.DialogFooterBottomPadding), raised);

        // Keyboard closed again: overlay bottom resets to 0 and footer padding restores safe-area bottom.
        raised.Clear();
        shell.UpdateInputPaneBottomInset(0);

        Assert.Equal(new Thickness(12, 45, 16, 0), shell.DialogOverlayPadding);
        Assert.Equal(new Thickness(0, 0, 0, 21), shell.DialogFooterBottomPadding);
        Assert.Contains(nameof(MainShellViewModel.DialogOverlayPadding), raised);
        Assert.Contains(nameof(MainShellViewModel.DialogFooterBottomPadding), raised);
    }

    [Fact]
    public async Task Navigation_ListsEveryPageOnce_AndMarksTheCurrentOne()
    {
        await using MainShellViewModel shell = CreateOfflineShell(out _);

        Assert.Equal(8, shell.PrimaryItems.Count);
        Assert.Equal(new[] { NavigationModule.WorkspaceConnect, NavigationModule.Settings }, shell.FooterItems.Select(i => i.Module));
        Assert.Equal(10, shell.NavigationItems.Distinct().Count());
        Assert.Equal(
            new[] { NavigationModule.DashboardQueue, NavigationModule.Accounts, NavigationModule.Stats, NavigationModule.Logs, NavigationModule.More },
            shell.BottomTabs.Select(i => i.Module));

        // Every pane page stays reachable in the narrow layout: a bottom tab or an entry of the More page.
        Assert.Equal(
            shell.NavigationItems.Select(i => i.Module).Order(),
            shell.BottomTabs.Where(i => i.Module != NavigationModule.More).Concat(shell.MoreItems).Select(i => i.Module).Order());

        // The shell starts on the workspace page, which the More tab lists.
        Assert.Same(shell.WorkspaceConnect, shell.CurrentPage);
        AssertSelected(shell, NavigationModule.WorkspaceConnect, moreTab: true);

        await shell.NavigateToAsync(NavigationModule.DashboardQueue);
        Assert.Same(shell.DashboardQueue, shell.CurrentPage);
        AssertSelected(shell, NavigationModule.DashboardQueue, moreTab: false);

        await shell.NavigateToAsync(NavigationModule.Models);
        AssertSelected(shell, NavigationModule.Models, moreTab: true);

        await shell.NavigateToCommand.ExecuteAsync(NavigationModule.More);
        Assert.Same(shell.More, shell.CurrentPage);
        Assert.Same(shell, shell.More.Shell);
        AssertSelected(shell, null, moreTab: true);
    }

    [Fact]
    public async Task GatewaySwitcher_ListsProfiles_AndActivatesTheChosenOne()
    {
        await using MainShellViewModel shell = CreateOfflineShell(out UiAppContext ctx);
        Assert.Empty(shell.GatewayItems);
        Assert.Equal("未选择网关", shell.ActiveGatewayName);
        Assert.False(shell.HasActiveGateway);

        ctx.Workspace.AddProfile(RemoteProfile("remote-a", "网关 A"));
        ctx.Workspace.AddProfile(RemoteProfile("remote-b", "网关 B"));
        Assert.Equal(new[] { "remote-a", "remote-b" }, shell.GatewayItems.Select(i => i.Id));

        shell.SelectGatewayCommand.Execute(shell.GatewayItems[1]);
        Assert.Equal("remote-b", ctx.Workspace.ActiveGatewayId);
        Assert.Equal(new[] { "remote-b" }, shell.GatewayItems.Where(i => i.IsActive).Select(i => i.Id));
        Assert.Equal("remote-b", shell.SelectedGateway?.Id);
        Assert.Equal("网关 B", shell.ActiveGatewayName);
        Assert.Equal("远程网关 · WSS", shell.ActiveGatewayKindText);
        Assert.Equal("wss://remote-b.example.com/api/acp/v1", shell.GatewayAddressText);
        Assert.Equal("未连接", shell.HealthText);
        Assert.Equal("未连接 · wss://remote-b.example.com/api/acp/v1", shell.GatewaySummaryText);
        Assert.Equal("未连接", shell.GatewayItems[1].StateText);
        Assert.Equal(SemanticTone.Neutral, shell.GatewayItems[1].Tone);
    }

    [Fact]
    public async Task Health_FollowsTheStatus_OnConnectPushedEventsAndThePollingFallback()
    {
        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("ipc");
        var status = new StatusDto { Running = true, Ready = true, Active = false, LoggingHealthy = true, Version = "0.2.0", UptimeSeconds = 3720 };
        bool failStatus = false;
        int statusCalls = 0;

        await using var server = new MockAcpServer(serverT, (method, _, _, _) => method switch
        {
            AcpMethods.DomainStatus => Task.FromResult<AcpRpcResponseEnvelope?>(StatusResponse()),
            AcpMethods.ConfigGet => Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                new ConfigViewDto { Config = new GatewayConfigDto { Bind = "0.0.0.0", Port = 18451 } },
                AcpJsonContext.Default.ConfigViewDto)),
            _ => Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.OkJson("{}")),
        });
        await server.StartAsync();

        AcpRpcResponseEnvelope StatusResponse()
        {
            Interlocked.Increment(ref statusCalls);
            return Volatile.Read(ref failStatus)
                ? new AcpRpcResponseEnvelope
                {
                    Ok = false,
                    Error = new AcpErrorPayload { Status = 503, Code = "unavailable", Message = "status unavailable" },
                }
                : MockAcpServer.Ok(Volatile.Read(ref status), AcpJsonContext.Default.StatusDto);
        }

        var time = new ManualTimeProvider();
        var (ctx, _, _, _, _, _) = TestContextFactory.Create((_, _) => clientT, time: time);
        await using var shell = new MainShellViewModel(ctx);

        Assert.Equal("未连接", shell.HealthText);
        Assert.Equal(SemanticTone.Neutral, shell.HealthTone);
        Assert.Equal("—", shell.GatewayVersionText);

        await shell.WorkspaceConnect.AttachLocalIpcAsync("/tmp/ais2api-ui-test/data");
        Assert.False(shell.WorkspaceConnect.HasError, shell.WorkspaceConnect.ErrorMessage);

        // Connecting reads the status once, and the listener address from the config.
        await TestWait.UntilAsync(() => shell.HealthText == "就绪" && shell.GatewayAddressText != "—", "the connected gateway reports ready");
        Assert.Equal(SemanticTone.Success, shell.HealthTone);
        Assert.True(shell.HasActiveGateway);
        Assert.Equal("本机网关 · IPC", shell.ActiveGatewayKindText);
        Assert.Equal("0.2.0", shell.GatewayVersionText);
        Assert.Equal(GatewayFormatters.FormatDuration(3720), shell.GatewayUptimeText);
        Assert.Equal(PathResolutionRules.BuildLocalBaseUrl("0.0.0.0", 18451), shell.GatewayAddressText);
        Assert.Equal(shell.HealthText, shell.HealthTooltip);
        Assert.Equal($"就绪 · {shell.GatewayAddressText}", shell.GatewaySummaryText);
        Assert.False(shell.HasGatewayError);

        // A request entering the queue switches between ready and generating.
        Volatile.Write(ref status, status with { Active = true });
        await PushEventAsync(server, AcpTopics.RequestLive, """{"phase":"queued","request_id":"demo-req-1"}""");
        await TestWait.UntilAsync(() => shell.HealthText == "生成中", "a request.live event refreshes the health");
        Assert.StartsWith("生成中 · ", shell.GatewaySummaryText);

        // service.state carries no status, so the shell reads it again.
        Volatile.Write(ref status, status with { Active = false, LoggingHealthy = false });
        await PushEventAsync(server, AcpTopics.ServiceState, "{}");
        await TestWait.UntilAsync(() => shell.HealthText == "日志积压", "a service.state event refreshes the health");
        Assert.Equal(SemanticTone.Caution, shell.HealthTone);

        // Without events, the 15 s poll catches up.
        Volatile.Write(ref status, status with { LoggingHealthy = true, Ready = false });
        int callsBeforePoll = Volatile.Read(ref statusCalls);
        time.Advance(MainShellViewModel.HealthPollInterval);
        await TestWait.UntilAsync(() => shell.HealthText == "未就绪", "the polling fallback refreshes the health");
        Assert.True(Volatile.Read(ref statusCalls) > callsBeforePoll);

        // A failed read keeps the last known health and shows the error.
        Volatile.Write(ref failStatus, true);
        time.Advance(MainShellViewModel.HealthPollInterval);
        await TestWait.UntilAsync(() => shell.HasGatewayError, "a failed status read surfaces its error");
        Assert.Equal("未就绪", shell.HealthText);
        Assert.Contains("status unavailable", shell.GatewayErrorText);
        Assert.StartsWith("未就绪：", shell.HealthTooltip);

        Volatile.Write(ref failStatus, false);
        Volatile.Write(ref status, status with { Ready = true });
        time.Advance(MainShellViewModel.HealthPollInterval);
        await TestWait.UntilAsync(() => shell.HealthText == "就绪" && !shell.HasGatewayError, "the next poll clears the error");

        // Disconnecting on purpose drops the live details.
        await ctx.Workspace.DisconnectAsync("local-ipc");
        Assert.Equal("未连接", shell.HealthText);
        Assert.Equal("—", shell.GatewayVersionText);
        Assert.Equal("—", shell.GatewayUptimeText);
        Assert.Equal("—", shell.GatewayAddressText);
        Assert.Equal("未连接", shell.GatewaySummaryText);
    }

    [Fact]
    public async Task Back_FollowsTheCurrentPage_AndWaitsForOpenDialogs()
    {
        var router = new AvaloniaDialogService();
        await using MainShellViewModel shell = CreateOfflineShell(out UiAppContext ctx, dialogs: router);
        Assert.False(shell.CanGoBack);
        Assert.False(shell.TryGoBack());

        var page = new DrillInPage(ctx);
        shell.CurrentPage = page;
        Assert.False(shell.CanGoBack);

        var raised = new List<string?>();
        shell.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        page.IsInSubPage = true;
        Assert.True(shell.CanGoBack);
        Assert.Contains(nameof(MainShellViewModel.CanGoBack), raised);

        // An open dialog keeps the page where it is.
        Task<DialogResult> pending = router.ShowAsync(new DialogRequest("继续", "确定继续？"));
        Assert.False(shell.TryGoBack());
        Assert.Equal(0, page.BackCount);
        shell.EscapeModal();
        await pending;

        shell.GoBackCommand.Execute(null);
        Assert.Equal(1, page.BackCount);
        Assert.False(shell.CanGoBack);
        Assert.False(shell.TryGoBack());

        // Another page takes over; the old one no longer drives the back button.
        await shell.NavigateToAsync(NavigationModule.Models);
        raised.Clear();
        page.IsInSubPage = true;
        Assert.False(shell.CanGoBack);
        Assert.DoesNotContain(nameof(MainShellViewModel.CanGoBack), raised);
    }

    [Fact]
    public async Task Dialogs_RouteToTheShellOverlay_WithSecondaryDangerAndPromptVariants()
    {
        var router = new AvaloniaDialogService();
        await using MainShellViewModel shell = CreateOfflineShell(out _, dialogs: router);

        Task<DialogResult> pending = router.ShowAsync(new DialogRequest("删除账号", "删除后无法恢复。")
        {
            PrimaryText = "删除",
            SecondaryText = "仅停用",
            IsDanger = true,
        });
        Assert.True(shell.IsModalOpen);
        Assert.Equal("删除账号", shell.ModalTitle);
        Assert.Equal("删除后无法恢复。", shell.ModalMessage);
        Assert.Equal("删除", shell.ModalConfirmText);
        Assert.True(shell.IsModalSecondaryVisible);
        Assert.Equal("仅停用", shell.ModalSecondaryText);
        Assert.True(shell.IsModalCancelVisible);
        Assert.Equal("取消", shell.ModalCancelText);
        Assert.True(shell.IsModalDanger);
        Assert.False(shell.IsModalPromptVisible);

        shell.SecondaryModalCommand.Execute(null);
        Assert.Equal(new DialogResult(DialogButton.Secondary), await pending);
        Assert.False(shell.IsModalOpen);

        // Esc answers the close button.
        pending = router.ShowAsync(new DialogRequest("继续", "确定继续？"));
        Assert.False(shell.IsModalDanger);
        Assert.False(shell.IsModalSecondaryVisible);
        shell.EscapeModalCommand.Execute(null);
        Assert.Equal(DialogResult.None, await pending);

        // An information dialog has no close button; Esc acknowledges it.
        Task info = router.ShowInfoAsync("提示", "已完成。");
        Assert.False(shell.IsModalCancelVisible);
        Assert.Equal("关闭", shell.ModalConfirmText);
        shell.EscapeModal();
        await info;
        Assert.False(shell.IsModalOpen);

        // A choice between two answers without a close button cannot be dismissed with Esc.
        pending = router.ShowAsync(new DialogRequest("保存更改", "离开前保存？") { PrimaryText = "保存", SecondaryText = "不保存", CloseText = null });
        shell.EscapeModal();
        Assert.True(shell.IsModalOpen);
        Assert.False(pending.IsCompleted);
        shell.ConfirmModalCommand.Execute(null);
        Assert.Equal(new DialogResult(DialogButton.Primary), await pending);

        // A prompt returns the typed text with the primary button, and nothing otherwise.
        pending = router.ShowAsync(new DialogRequest("重命名", "新的名称") { Prompt = new DialogPrompt("名称", InitialText: "网关 A") });
        Assert.True(shell.IsModalPromptVisible);
        Assert.Equal("名称", shell.ModalPromptPlaceholder);
        Assert.Equal("网关 A", shell.ModalPromptText);
        Assert.Equal('\0', shell.ModalPasswordChar);
        shell.ModalPromptText = "网关 B";
        shell.ConfirmModal();
        Assert.Equal(new DialogResult(DialogButton.Primary, "网关 B"), await pending);
        Assert.Equal(string.Empty, shell.ModalPromptText);

        Task<string?> secret = router.PromptAsync("解锁", "输入密码", isSecret: true);
        Assert.Equal('●', shell.ModalPasswordChar);
        shell.ModalPromptText = "typed";
        shell.CancelModalCommand.Execute(null);
        Assert.Null(await secret);
    }

    [Fact]
    public async Task Dialogs_QueueWhileOneIsOpen_AndResolveAsDismissedOnShutdown()
    {
        var router = new AvaloniaDialogService();
        MainShellViewModel shell = CreateOfflineShell(out _, dialogs: router);

        Task<DialogResult> first = router.ShowAsync(new DialogRequest("第一个", "a"));
        Task<DialogResult> second = router.ShowAsync(new DialogRequest("第二个", "b"));
        Assert.Equal("第一个", shell.ModalTitle);
        Assert.False(second.IsCompleted);

        shell.ConfirmModal();
        Assert.Equal(DialogButton.Primary, (await first).Button);
        await TestWait.UntilAsync(() => shell.IsModalOpen && shell.ModalTitle == "第二个", "the queued dialog opens");

        // Disposing the shell dismisses the open dialog instead of leaving its caller waiting.
        await shell.DisposeAsync();
        Assert.Equal(DialogResult.None, await second);

        // Without a shell, dialogs resolve as dismissed at once.
        Assert.Equal(DialogResult.None, await router.ShowAsync(new DialogRequest("无外壳", "c")));
    }

    [Fact]
    public async Task Dialogs_HostAForm_ThatDecidesWhenToSubmitAndClose()
    {
        var router = new AvaloniaDialogService();
        await using MainShellViewModel shell = CreateOfflineShell(out _, dialogs: router);
        var form = new FakeDialogForm();

        Task<DialogResult> pending = router.ShowAsync(new DialogRequest("导入账号", string.Empty)
        {
            Content = form,
            PrimaryText = "导入",
            IsWide = true,
        });
        Assert.True(shell.IsModalOpen);
        Assert.Same(form, shell.ModalContent);
        Assert.True(shell.HasModalContent);
        Assert.False(shell.HasModalMessage);
        Assert.True(shell.IsModalWide);
        Assert.True(form.HasListeners);

        // The form enables and names the primary button.
        Assert.False(shell.IsModalPrimaryEnabled);
        Assert.Equal("导入", shell.ModalConfirmText);
        form.Ready = true;
        form.Label = "验证并导入";
        Assert.True(shell.IsModalPrimaryEnabled);
        Assert.Equal("验证并导入", shell.ModalConfirmText);

        // A submit that fails keeps the dialog open; so does closing while the form is busy.
        form.NextResult = false;
        shell.ConfirmModal();
        Assert.Equal(1, form.Submits);
        Assert.False(pending.IsCompleted);
        form.Busy = true;
        Assert.False(shell.IsModalCloseEnabled);
        shell.EscapeModal();
        shell.CancelModal();
        Assert.False(pending.IsCompleted);
        form.Busy = false;
        Assert.True(shell.IsModalCloseEnabled);

        // A form that cannot submit ignores the primary button.
        form.Ready = false;
        shell.ConfirmModalCommand.Execute(null);
        Assert.Equal(1, form.Submits);

        form.Ready = true;
        form.NextResult = true;
        shell.ConfirmModalCommand.Execute(null);
        Assert.Equal(new DialogResult(DialogButton.Primary), await pending);
        Assert.False(shell.IsModalOpen);
        Assert.Null(shell.ModalContent);
        Assert.False(form.HasListeners);
        Assert.True(shell.IsModalPrimaryEnabled);

        // A plain dialog afterwards has its own button text and a message again.
        pending = router.ShowAsync(new DialogRequest("继续", "确定继续？"));
        Assert.Equal("确定", shell.ModalConfirmText);
        Assert.True(shell.HasModalMessage);
        Assert.False(shell.HasModalContent);
        Assert.False(shell.IsModalWide);
        shell.CancelModal();
        Assert.Equal(DialogResult.None, await pending);
    }

    [Fact]
    public void Notifications_AutoDismissInfoAndSuccess_ButKeepWarningsAndErrors()
    {
        var time = new ManualTimeProvider();
        var service = new InlineNotificationService(time);
        int changes = 0;
        service.Changed += () => changes++;

        NotificationMessage info = service.Notify(NotificationSeverity.Info, "已复制");
        NotificationMessage warning = service.Notify(NotificationSeverity.Warning, "需要重启", "监听地址已修改。");
        NotificationMessage success = service.Notify(NotificationSeverity.Success, "已保存");
        Assert.Equal(3, changes);
        Assert.True(info.AutoDismiss);
        Assert.False(warning.AutoDismiss);
        Assert.Equal(new[] { info.Id, warning.Id, success.Id }, service.Active.Select(m => m.Id));
        Assert.Equal(2, time.ScheduledTimerCount);

        time.Advance(InlineNotificationService.AutoDismissDelay - TimeSpan.FromMilliseconds(1));
        Assert.Equal(3, service.Active.Count);

        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(new[] { warning.Id }, service.Active.Select(m => m.Id));
        Assert.Equal(5, changes);

        time.Advance(TimeSpan.FromHours(1));
        Assert.Single(service.Active);

        service.Dismiss(warning);
        Assert.Empty(service.Active);
        Assert.Equal(6, changes);

        // A message that is already gone changes nothing.
        service.Dismiss(warning);
        Assert.Equal(6, changes);
        Assert.Equal(0, time.ScheduledTimerCount);
    }

    [Fact]
    public void Notifications_KeepTheNewestFour_AndMergeRepeats()
    {
        var time = new ManualTimeProvider();
        var service = new InlineNotificationService(time);

        NotificationMessage[] errors = [.. Enumerable.Range(1, 5).Select(i => service.Notify(NotificationSeverity.Error, $"错误 {i}"))];
        Assert.Equal(InlineNotificationService.MaxActive, service.Active.Count);
        Assert.Equal(errors[1..].Select(m => m.Id), service.Active.Select(m => m.Id));

        service.DismissAll();
        Assert.Empty(service.Active);

        // Repeating an open message moves it to the end with a fresh timer instead of stacking a copy.
        NotificationMessage first = service.Notify(NotificationSeverity.Info, "已复制", "/v1");
        time.Advance(TimeSpan.FromSeconds(3));
        NotificationMessage other = service.Notify(NotificationSeverity.Warning, "需要重启");
        NotificationMessage repeat = service.Notify(NotificationSeverity.Info, "已复制", "/v1");
        Assert.NotEqual(first.Id, repeat.Id);
        Assert.Equal(new[] { other.Id, repeat.Id }, service.Active.Select(m => m.Id));
        Assert.Equal(1, time.ScheduledTimerCount);

        // The first copy would have closed at 5 s; the repeat closes 5 s after it was shown.
        time.Advance(TimeSpan.FromSeconds(2.5));
        Assert.Equal(2, service.Active.Count);
        time.Advance(TimeSpan.FromSeconds(2.5));
        Assert.Equal(new[] { other.Id }, service.Active.Select(m => m.Id));

        // A different detail makes a different message.
        service.Notify(NotificationSeverity.Warning, "需要重启", "另一个原因");
        Assert.Equal(2, service.Active.Count);
    }

    [Fact]
    public async Task Shell_MirrorsTheNotificationStack()
    {
        var time = new ManualTimeProvider();
        await using MainShellViewModel shell = CreateOfflineShell(out UiAppContext ctx, time: time);

        NotificationMessage warning = ctx.Notifications.Notify(NotificationSeverity.Warning, "需要重启");
        NotificationMessage info = ctx.Notifications.Notify(NotificationSeverity.Info, "已复制");
        Assert.Equal(new[] { warning, info }, shell.Notifications);

        time.Advance(InlineNotificationService.AutoDismissDelay);
        Assert.Equal(new[] { warning }, shell.Notifications);

        shell.DismissNotificationCommand.Execute(warning);
        Assert.Empty(shell.Notifications);
        Assert.Empty(ctx.Notifications.Active);
    }

    [Fact]
    public async Task LocalServiceControls_AskBeforeStoppingAnExternalInstance()
    {
        var (ctx, dialogs, _, _, _, host) = TestContextFactory.Create(NoTransport);
        await using var shell = new MainShellViewModel(ctx);
        Assert.True(shell.SupportsLocalGatewayHost);

        await shell.StartLocalServiceAsync();
        Assert.True(shell.IsLocalServiceRunning);
        Assert.Equal("本机服务：运行中 (PID 1234)", shell.LocalServiceStatusText);
        Assert.Contains(ctx.Notifications.Active, m => m is { Severity: NotificationSeverity.Success, Title: "本机网关已启动" });

        // A service the client started stops without asking.
        await shell.StopLocalServiceAsync();
        Assert.False(shell.IsLocalServiceRunning);
        Assert.Equal("本机服务：已停止", shell.LocalServiceStatusText);
        Assert.Empty(dialogs.Requests);

        host.AttachExternal = true;
        await shell.StartLocalServiceAsync();
        Assert.Equal("本机服务：已附着外部实例", shell.LocalServiceStatusText);

        dialogs.ConfirmResult = false;
        await shell.StopLocalServiceAsync();
        DialogRequest asked = Assert.Single(dialogs.Requests);
        Assert.True(asked.IsDanger);
        Assert.Equal("停止", asked.PrimaryText);
        Assert.Equal(0, host.StopExternalCount);
        Assert.True(shell.IsLocalServiceRunning);

        dialogs.ConfirmResult = true;
        await shell.StopLocalServiceAsync();
        Assert.Equal(1, host.StopExternalCount);
        Assert.False(shell.IsLocalServiceRunning);
    }

    /// <summary>A page with one drill-in level, standing in for account details.</summary>
    internal sealed class DrillInPage(UiAppContext context) : ModuleViewModelBase(context, NavigationModule.Accounts)
    {
        private bool _isInSubPage;

        public override string Title => "Drill-in";

        public bool IsInSubPage
        {
            get => _isInSubPage;
            set
            {
                _isInSubPage = value;
                NotifyCanGoBackChanged();
            }
        }

        public int BackCount { get; private set; }

        public override bool CanGoBack => _isInSubPage;

        public override void GoBack()
        {
            BackCount++;
            IsInSubPage = false;
        }
    }

    /// <summary>A dialog form whose state the test sets directly.</summary>
    private sealed class FakeDialogForm : IDialogContent
    {
        private bool _ready;
        private bool _busy;
        private string? _label;

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        public bool HasListeners => PropertyChanged is not null;

        public bool NextResult { get; set; }

        public int Submits { get; private set; }

        public bool Ready
        {
            get => _ready;
            set => Set(ref _ready, value, nameof(CanSubmit));
        }

        public bool Busy
        {
            get => _busy;
            set => Set(ref _busy, value, nameof(CanClose));
        }

        public string? Label
        {
            get => _label;
            set => Set(ref _label, value, nameof(SubmitText));
        }

        public bool CanSubmit => _ready;

        public string? SubmitText => _label;

        public bool CanClose => !_busy;

        public Task<bool> SubmitAsync()
        {
            Submits++;
            return Task.FromResult(NextResult);
        }

        private void Set<T>(ref T field, T value, string property)
        {
            field = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
        }
    }

    [Fact]
    public async Task BackToBackModals_StaleCleanupDoesNotClobberSecondDialog()
    {
        var dispatcher = new QueuedUiDispatcher();
        (UiAppContext context, _, _, _, _, _) = TestContextFactory.Create(
            NoTransport,
            dialogs: new AvaloniaDialogService(),
            dispatcher: dispatcher);
        var shell = new MainShellViewModel(context);
        var firstContent = new FakeDialogForm { Ready = true };
        var secondContent = new FakeDialogForm { Ready = true };

        Task<DialogResult> first = context.Dialogs.ShowAsync(new DialogRequest("First", string.Empty)
        {
            Content = firstContent,
            PrimaryText = "OK",
            CloseText = "Cancel",
        });
        dispatcher.Drain();
        Assert.True(shell.IsModalOpen);
        Assert.Equal("First", shell.ModalTitle);
        Assert.True(firstContent.HasListeners);

        // Close the first modal and await its task; its queued UI cleanup has not drained yet,
        // while _modalGate is already released so the second modal can acquire immediately.
        shell.CancelModal();
        await first;

        Task<DialogResult> second = context.Dialogs.ShowAsync(new DialogRequest("Second", string.Empty)
        {
            Content = secondContent,
            PrimaryText = "OK",
            CloseText = "Cancel",
        });

        // Draining runs the first modal's stale cleanup before/around the second modal's open callback;
        // the second modal must stay open with its own title and content.
        dispatcher.Drain();
        Assert.True(shell.IsModalOpen);
        Assert.Equal("Second", shell.ModalTitle);
        Assert.Same(secondContent, shell.ModalContent);
        Assert.False(firstContent.HasListeners);
        Assert.True(secondContent.HasListeners);

        shell.CancelModal();
        await second;
        dispatcher.Drain();
        Assert.False(shell.IsModalOpen);
        Assert.Null(shell.ModalContent);
        Assert.False(secondContent.HasListeners);
        await shell.DisposeAsync();
    }

    [Fact]
    public async Task VisibilityChanged_PausesHealthTimerAndSuspendsLogsTail_ThenResumesFromCursor()
    {
        var time = new ManualTimeProvider();
        var visibility = new MutableVisibilitySource { IsVisibleInForeground = true };
        int statusCalls = 0;
        var tailCursors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var chunkSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        (DuplexPipeAcpTransport clientT, DuplexPipeAcpTransport serverT) = DuplexPipeAcpTransport.CreatePair("wss");
        await using var server = new MockAcpServer(serverT, (method, param, streamId, transport) =>
        {
            if (method == AcpMethods.DomainStatus)
            {
                Interlocked.Increment(ref statusCalls);
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new StatusDto { Running = true, Active = false, Queued = 0 },
                    AcpJsonContext.Default.StatusDto));
            }

            if (method == AcpMethods.LogsSources)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new LogSourcesResponse { Sources = [] },
                    AcpJsonContext.Default.LogSourcesResponse));
            }

            if (method == AcpMethods.LogsTail)
            {
                string cursor = param?.TryGetProperty("cursor", out JsonElement c) == true && c.ValueKind == JsonValueKind.String
                    ? c.GetString() ?? string.Empty
                    : string.Empty;
                tailCursors.Enqueue(cursor);

                if (string.IsNullOrEmpty(cursor))
                {
                    byte[] page = JsonSerializer.SerializeToUtf8Bytes(new LogPageDto
                    {
                        Entries =
                        [
                            new JournalEntryDto
                            {
                                Cursor = "42",
                                Record = JsonSerializer.Deserialize(
                                    """{"timestamp":1764583200,"level":"info","event":"boot"}""",
                                    AcpJsonContext.Default.DictionaryStringJsonElement)!,
                            },
                        ],
                        NextCursor = "42",
                    }, AcpJsonContext.Default.LogPageDto);
                    _ = Task.Run(async () =>
                    {
                        await transport.WriteFrameAsync(new AcpFrame(AcpFrameType.StreamChunk, streamId, page));
                        chunkSent.TrySetResult();
                    });
                }

                // Hold stream open until client sends CancelStream.
                return Task.FromResult<AcpRpcResponseEnvelope?>(null);
            }

            if (method == AcpMethods.EventsSubscribe)
            {
                return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                    new EventsSubscriptionResponse { Subscribed = [] },
                    AcpJsonContext.Default.EventsSubscriptionResponse));
            }

            return Task.FromResult<AcpRpcResponseEnvelope?>(MockAcpServer.Ok(
                new AcpEmptyParams(),
                AcpJsonContext.Default.AcpEmptyParams));
        }, transportKind: "wss");
        await server.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            (_, _) => clientT,
            time: time,
            visibility: visibility);
        await using var shell = new MainShellViewModel(ctx);
        shell.Logs.BatchFlushInterval = TimeSpan.Zero;

        GatewayProfile remote = RemoteProfile("r1", "Remote 1");
        ctx.Workspace.AddProfile(remote);
        await ctx.Workspace.ConnectAsync(remote.Id);
        ctx.Workspace.SetActiveGateway(remote.Id);

        await shell.NavigateToAsync(NavigationModule.Logs);
        await chunkSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await TestWait.UntilAsync(() => shell.Logs.VisibleLines.Count == 1 && shell.Logs.IsStreaming, "initial log tail chunk ingested");

        // Drain any in-flight health refresh queued by ConnectAsync / SetActiveGateway
        // before snapshotting the pre-background status call count.
        await shell.RefreshHealthAsync();
        int statusBeforeBackground = Volatile.Read(ref statusCalls);

        // Move to background: health timer pauses and Logs tail suspends while keeping cursor "42".
        visibility.IsVisibleInForeground = false;
        await TestWait.UntilAsync(() => !shell.Logs.IsStreaming, "logs tail suspended on background");

        time.Advance(TimeSpan.FromMinutes(2));
        await Task.Delay(50);
        Assert.Equal(statusBeforeBackground, Volatile.Read(ref statusCalls));

        // Return to foreground: immediate health refresh + logs tail resumes with cursor "42".
        visibility.IsVisibleInForeground = true;
        await TestWait.UntilAsync(() => Volatile.Read(ref statusCalls) > statusBeforeBackground, "health refresh triggered on foreground");
        await TestWait.UntilAsync(() => tailCursors.Count >= 2 && shell.Logs.IsStreaming, "logs tail resumed on foreground");

        string[] seenCursors = [.. tailCursors];
        Assert.Equal(string.Empty, seenCursors[0]);
        Assert.Equal("42", seenCursors[1]);

        // Manual pause before backgrounding must NOT auto-resume when returning to foreground.
        await shell.Logs.StopTailAsync();
        Assert.False(shell.Logs.IsStreaming);
        visibility.IsVisibleInForeground = false;
        visibility.IsVisibleInForeground = true;
        await Task.Delay(50);
        Assert.False(shell.Logs.IsStreaming);
        Assert.Equal(2, tailCursors.Count);
    }

    [Fact]
    public async Task Startup_ConnectsMultipleRemoteGatewaysInParallel_AndSelectsFirstInProfileOrder()
    {
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondConnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        (DuplexPipeAcpTransport client1, DuplexPipeAcpTransport serverT1) = DuplexPipeAcpTransport.CreatePair("wss");
        (DuplexPipeAcpTransport client2, DuplexPipeAcpTransport serverT2) = DuplexPipeAcpTransport.CreatePair("wss");
        await using var server1 = new MockAcpServer(serverT1, static (method, _, _, _) =>
            Task.FromResult<AcpRpcResponseEnvelope?>(method == AcpMethods.EventsSubscribe
                ? MockAcpServer.Ok(new EventsSubscriptionResponse { Subscribed = [] }, AcpJsonContext.Default.EventsSubscriptionResponse)
                : MockAcpServer.Ok(new StatusDto { Running = true }, AcpJsonContext.Default.StatusDto)), transportKind: "wss");
        await using var server2 = new MockAcpServer(serverT2, static (method, _, _, _) =>
            Task.FromResult<AcpRpcResponseEnvelope?>(method == AcpMethods.EventsSubscribe
                ? MockAcpServer.Ok(new EventsSubscriptionResponse { Subscribed = [] }, AcpJsonContext.Default.EventsSubscriptionResponse)
                : MockAcpServer.Ok(new StatusDto { Running = true }, AcpJsonContext.Default.StatusDto)), transportKind: "wss");
        await server1.StartAsync();
        await server2.StartAsync();

        var (ctx, _, _, _, _, _) = TestContextFactory.Create(
            (profile, _) =>
            {
                if (profile.Id == "remote-slow")
                {
                    return new DelayedConnectTransport(client1, async ct =>
                    {
                        await firstGate.Task.WaitAsync(ct);
                    });
                }

                return new DelayedConnectTransport(client2, _ =>
                {
                    secondConnected.TrySetResult();
                    return Task.CompletedTask;
                });
            },
            isMacOs: true);

        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-slow",
            Name = "Slow First",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://slow.example.com/api/acp/v1",
            AutoConnect = true,
        });
        ctx.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-fast",
            Name = "Fast Second",
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://fast.example.com/api/acp/v1",
            AutoConnect = true,
        });

        await using var shell = new MainShellViewModel(ctx);
        Task startupTask = shell.RunStartupAsync();

        // Fast second gateway must start connecting while slow first gateway is still blocked,
        // proving parallel Task.WhenAll startup rather than sequential awaiting.
        await secondConnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        firstGate.TrySetResult();
        await startupTask.WaitAsync(TimeSpan.FromSeconds(5));

        // Deterministic profile order selects the first profile even though the second connected earlier.
        Assert.Equal("remote-slow", ctx.Workspace.ActiveGatewayId);
    }

    private sealed class DelayedConnectTransport(IAcpTransport inner, Func<CancellationToken, Task> onBeforeConnect) : IAcpTransport
    {
        public string TransportKind => inner.TransportKind;
        public bool IsConnected => inner.IsConnected;

        public async ValueTask ConnectAsync(CancellationToken cancellationToken = default)
        {
            await onBeforeConnect(cancellationToken).ConfigureAwait(false);
            await inner.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }

        public ValueTask WriteFrameAsync(AcpFrame frame, CancellationToken cancellationToken = default) =>
            inner.WriteFrameAsync(frame, cancellationToken);

        public ValueTask<AcpFrame?> ReadFrameAsync(CancellationToken cancellationToken = default) =>
            inner.ReadFrameAsync(cancellationToken);

        public ValueTask CloseAsync(CancellationToken cancellationToken = default) =>
            inner.CloseAsync(cancellationToken);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class QueuedUiDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue = new();

        public void Post(Action action)
        {
            lock (_queue)
            {
                _queue.Enqueue(action);
            }
        }

        public void Drain()
        {
            while (true)
            {
                Action next;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                    {
                        return;
                    }

                    next = _queue.Dequeue();
                }

                next();
            }
        }
    }

    private static IAcpTransport NoTransport(GatewayProfile profile, string? secret) =>
        throw new InvalidOperationException("These tests never open a transport.");

    private static MainShellViewModel CreateOfflineShell(out UiAppContext context, TimeProvider? time = null, IDialogService? dialogs = null)
    {
        (context, _, _, _, _, _) = TestContextFactory.Create(NoTransport, time: time, dialogs: dialogs);
        return new MainShellViewModel(context);
    }

    private static GatewayProfile RemoteProfile(string id, string name) => new()
    {
        Id = id,
        Name = name,
        Kind = GatewayProfileKind.RemoteWss,
        RemoteEndpoint = $"wss://{id}.example.com/api/acp/v1",
        AutoConnect = false,
    };

    private static void AssertSelected(MainShellViewModel shell, NavigationModule? module, bool moreTab)
    {
        NavigationModule[] expected = module is null ? [] : [module.Value];
        Assert.Equal(expected, shell.NavigationItems.Where(i => i.IsSelected).Select(i => i.Module));
        Assert.Equal(moreTab, shell.MoreItem.IsSelected);
    }

    private static async Task PushEventAsync(MockAcpServer server, string topic, string dataJson)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
            new AcpEventPushEnvelope
            {
                Topic = topic,
                Seq = 1,
                TimestampMs = 1_764_460_800_000,
                Data = JsonDocument.Parse(dataJson).RootElement.Clone(),
            },
            AcpJsonContext.Default.AcpEventPushEnvelope);
        await server.Transport.WriteFrameAsync(new AcpFrame(AcpFrameType.EventPush, 0, payload));
    }
}
