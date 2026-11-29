// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record NavigationItemViewModel(NavigationModule Module, string Label, bool IsPrimaryMobileTab);

public sealed record GatewaySwitcherItemViewModel(string Id, string Name, AcpConnectionState State)
{
    public string DisplayLabel => State == AcpConnectionState.Connected ? $"{Name} (已连接)" : Name;
}

/// <summary>
/// Root responsive shell ViewModel managing desktop (&gt;= 720px SplitView) vs narrow/mobile
/// (&lt; 720px bottom navigation + SafeArea/InputPane avoidance), reflection-free in-shell modal dialogs,
/// multi-gateway switching, forced password change interception, local service quick bar, notifications,
/// and ACP push event fan-out.
/// </summary>
public sealed partial class MainShellViewModel : ObservableObject, IShellModalHost, IAsyncDisposable
{
    public const double NarrowWidthBreakpoint = 720.0;

    private readonly record struct ModalCompletion(bool Confirmed, string InputText);

    private readonly UiAppContext _context;
    private readonly SemaphoreSlim _modalGate = new(1, 1);
    private TaskCompletionSource<ModalCompletion>? _activeModalTcs;
    private IDisposable? _activeEventSubscription;
    private AcpSessionClient? _boundSession;

    public MainShellViewModel(UiAppContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        WorkspaceConnect = new WorkspaceConnectViewModel(context);
        ChangePassword = new ChangePasswordViewModel(context);
        DashboardQueue = new DashboardQueueViewModel(context);
        Accounts = new AccountsViewModel(context);
        Models = new ModelsViewModel(context);
        Keys = new KeysViewModel(context);
        Stats = new StatsViewModel(context);
        Logs = new LogsViewModel(context);
        Config = new ConfigViewModel(context);
        Diagnostics = new DiagnosticsViewModel(context);
        Settings = new SettingsViewModel(context);

        NavigationItems =
        [
            new(NavigationModule.WorkspaceConnect, "工作区", false),
            new(NavigationModule.DashboardQueue, "概览", true),
            new(NavigationModule.Accounts, "账号池", true),
            new(NavigationModule.Models, "模型", false),
            new(NavigationModule.Keys, "密钥", false),
            new(NavigationModule.Stats, "用量", true),
            new(NavigationModule.Logs, "日志", true),
            new(NavigationModule.Config, "配置", false),
            new(NavigationModule.Diagnostics, "诊断", false),
            new(NavigationModule.Settings, "设置", true),
        ];

        MobilePrimaryItems = NavigationItems.Where(static n => n.IsPrimaryMobileTab).ToList();

        SelectedNavItem = NavigationItems[0];
        CurrentPage = WorkspaceConnect;

        WorkspaceConnect.ConnectedAndReady += OnGatewayConnected;
        ChangePassword.PasswordChanged += OnPasswordChanged;
        _context.Notifications.Changed += OnNotificationChanged;
        _context.Workspace.GatewayAdded += _ => RefreshGatewaySwitcher();
        _context.Workspace.GatewayRemoved += _ => RefreshGatewaySwitcher();
        _context.Workspace.GatewayStateChanged += _ => RefreshGatewaySwitcher();
        _context.Workspace.ActiveGatewayChanged += _ => RefreshGatewaySwitcher();

        if (_context.LocalGatewayHost is not null)
        {
            _context.LocalGatewayHost.StateChanged += state =>
            {
                _context.Dispatcher.Post(() =>
                {
                    IsLocalServiceRunning = state.Running;
                    LocalServiceStatusText = state.Running
                        ? (state.AttachedExternal ? "本机服务：已附着外部实例" : $"本机服务：运行中 (PID {state.OwnedProcessId})")
                        : "本机服务：已停止";
                });
            };
        }

        if (_context.Dialogs is AvaloniaDialogService avaloniaDialogs)
        {
            avaloniaDialogs.AttachModalHost(this);
        }

        RefreshGatewaySwitcher();
    }

    public UiAppContext Context => _context;

    public WorkspaceConnectViewModel WorkspaceConnect { get; }
    public ChangePasswordViewModel ChangePassword { get; }
    public DashboardQueueViewModel DashboardQueue { get; }
    public AccountsViewModel Accounts { get; }
    public ModelsViewModel Models { get; }
    public KeysViewModel Keys { get; }
    public StatsViewModel Stats { get; }
    public LogsViewModel Logs { get; }
    public ConfigViewModel Config { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public SettingsViewModel Settings { get; }

    public IReadOnlyList<NavigationItemViewModel> NavigationItems { get; }
    public IReadOnlyList<NavigationItemViewModel> MobilePrimaryItems { get; }
    public ObservableCollection<GatewaySwitcherItemViewModel> GatewayItems { get; } = [];

    public bool SupportsLocalGatewayHost => _context.LocalGatewayHost is { IsSupported: true } && _context.Workspace.SupportsLocalGateways;

    [ObservableProperty]
    private double _viewportWidth = 1200.0;

    [ObservableProperty]
    private Thickness _safeAreaPadding;

    [ObservableProperty]
    private double _inputPaneBottomInset;

    [ObservableProperty]
    private bool _isModalOpen;

    [ObservableProperty]
    private string _modalTitle = string.Empty;

    [ObservableProperty]
    private string _modalMessage = string.Empty;

    [ObservableProperty]
    private bool _isModalPromptVisible;

    [ObservableProperty]
    private string _modalPromptPlaceholder = string.Empty;

    [ObservableProperty]
    private string _modalPromptText = string.Empty;

    [ObservableProperty]
    private char _modalPasswordChar;

    [ObservableProperty]
    private string _modalConfirmText = "确定";

    [ObservableProperty]
    private string _modalCancelText = "取消";

    [ObservableProperty]
    private bool _isModalCancelVisible = true;

    [ObservableProperty]
    private ModuleViewModelBase _currentPage;

    [ObservableProperty]
    private NavigationItemViewModel? _selectedNavItem;

    [ObservableProperty]
    private GatewaySwitcherItemViewModel? _selectedGateway;

    [ObservableProperty]
    private bool _isPasswordChangeLocked;

    [ObservableProperty]
    private bool _isLocalServiceRunning;

    [ObservableProperty]
    private string _localServiceStatusText = "本机服务：未启动";

    [ObservableProperty]
    private bool _hasNotification;

    [ObservableProperty]
    private string _notificationTitle = string.Empty;

    [ObservableProperty]
    private string _notificationDetail = string.Empty;

    [ObservableProperty]
    private NotificationSeverity _notificationSeverity = NotificationSeverity.Info;

    public bool IsNarrowMode => ViewportWidth < NarrowWidthBreakpoint;
    public bool IsDesktopMode => !IsNarrowMode;
    public Thickness EffectiveShellPadding => ComputeEffectiveShellPadding(SafeAreaPadding, InputPaneBottomInset);

    partial void OnViewportWidthChanged(double value)
    {
        OnPropertyChanged(nameof(IsNarrowMode));
        OnPropertyChanged(nameof(IsDesktopMode));
    }

    partial void OnSafeAreaPaddingChanged(Thickness value) => OnPropertyChanged(nameof(EffectiveShellPadding));

    partial void OnInputPaneBottomInsetChanged(double value) => OnPropertyChanged(nameof(EffectiveShellPadding));

    partial void OnSelectedNavItemChanged(NavigationItemViewModel? value)
    {
        if (value is not null)
        {
            _ = NavigateToAsync(value.Module);
        }
    }

    partial void OnSelectedGatewayChanged(GatewaySwitcherItemViewModel? value)
    {
        if (value is null || string.Equals(value.Id, _context.Workspace.ActiveGatewayId, StringComparison.Ordinal))
        {
            return;
        }

        _context.Workspace.SetActiveGateway(value.Id);
        GatewayWorkspaceEntry? entry = _context.Workspace.GetGateway(value.Id);
        if (entry?.Session is { State: AcpConnectionState.Connected } session)
        {
            BindActiveSessionEvents(session);
            _ = CurrentPage.ActivateAsync();
        }
    }

    public void UpdateViewportWidth(double width)
    {
        if (width > 0)
        {
            ViewportWidth = width;
        }
    }

    public void UpdateSafeAreaPadding(Thickness padding) => SafeAreaPadding = padding;

    public void UpdateInputPaneBottomInset(double bottomInset)
    {
        InputPaneBottomInset = double.IsFinite(bottomInset) && bottomInset > 0.0 ? bottomInset : 0.0;
    }

    /// <summary>
    /// Combines system safe area insets with the soft keyboard (<c>InputPane</c>) occluded bottom height
    /// without double-counting the bottom system navigation bar.
    /// </summary>
    public static Thickness ComputeEffectiveShellPadding(Thickness safeArea, double inputPaneBottomInset)
    {
        static double Sanitize(double v) => double.IsFinite(v) && v > 0.0 ? v : 0.0;

        double left = Sanitize(safeArea.Left);
        double top = Sanitize(safeArea.Top);
        double right = Sanitize(safeArea.Right);
        double bottom = Math.Max(Sanitize(safeArea.Bottom), Sanitize(inputPaneBottomInset));
        return new Thickness(left, top, right, bottom);
    }

    public async Task<bool> ConfirmAsync(
        string title,
        string message,
        string confirmText = "确认",
        string cancelText = "取消")
    {
        ModalCompletion result = await ShowModalCoreAsync(
            title,
            message,
            showPrompt: false,
            placeholder: string.Empty,
            isSecret: false,
            confirmText: confirmText,
            cancelText: cancelText,
            showCancel: true).ConfigureAwait(false);
        return result.Confirmed;
    }

    public async Task<string?> PromptAsync(
        string title,
        string message,
        string placeholder = "",
        bool isSecret = false,
        string confirmText = "确定")
    {
        ModalCompletion result = await ShowModalCoreAsync(
            title,
            message,
            showPrompt: true,
            placeholder: placeholder,
            isSecret: isSecret,
            confirmText: confirmText,
            cancelText: "取消",
            showCancel: true).ConfigureAwait(false);
        return result.Confirmed ? result.InputText : null;
    }

    public async Task ShowInfoAsync(string title, string message)
    {
        await ShowModalCoreAsync(
            title,
            message,
            showPrompt: false,
            placeholder: string.Empty,
            isSecret: false,
            confirmText: "关闭",
            cancelText: string.Empty,
            showCancel: false).ConfigureAwait(false);
    }

    [RelayCommand]
    public void ConfirmModal()
    {
        _activeModalTcs?.TrySetResult(new ModalCompletion(true, ModalPromptText ?? string.Empty));
    }

    [RelayCommand]
    public void CancelModal()
    {
        _activeModalTcs?.TrySetResult(new ModalCompletion(false, string.Empty));
    }

    private async Task<ModalCompletion> ShowModalCoreAsync(
        string title,
        string message,
        bool showPrompt,
        string placeholder,
        bool isSecret,
        string confirmText,
        string cancelText,
        bool showCancel)
    {
        await _modalGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<ModalCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeModalTcs = tcs;

            _context.Dispatcher.Post(() =>
            {
                ModalTitle = title;
                ModalMessage = message;
                IsModalPromptVisible = showPrompt;
                ModalPromptPlaceholder = placeholder;
                ModalPromptText = string.Empty;
                ModalPasswordChar = isSecret ? '●' : '\0';
                ModalConfirmText = confirmText;
                ModalCancelText = cancelText;
                IsModalCancelVisible = showCancel;
                IsModalOpen = true;
            });

            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _activeModalTcs = null;
            _context.Dispatcher.Post(() =>
            {
                IsModalOpen = false;
                ModalPromptText = string.Empty;
            });
            _modalGate.Release();
        }
    }

    [RelayCommand]
    public async Task NavigateToAsync(NavigationModule module)
    {
        if (IsPasswordChangeLocked && module != NavigationModule.ChangePassword)
        {
            CurrentPage = ChangePassword;
            return;
        }

        ModuleViewModelBase next = ResolveModuleViewModel(module);
        if (ReferenceEquals(CurrentPage, next))
        {
            return;
        }

        await CurrentPage.DeactivateAsync().ConfigureAwait(false);
        _context.Dispatcher.Post(() =>
        {
            CurrentPage = next;
            SelectedNavItem = NavigationItems.FirstOrDefault(n => n.Module == module);
        });
        await next.ActivateAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    public void DismissNotification() => _context.Notifications.Dismiss();

    [RelayCommand]
    public async Task StartLocalServiceAsync()
    {
        if (_context.LocalGatewayHost is not { IsSupported: true } host)
        {
            return;
        }

        try
        {
            await host.StartOrAttachAsync().ConfigureAwait(false);
            _context.Notifications.Notify(NotificationSeverity.Success, "本机网关已启动");
        }
        catch (Exception ex)
        {
            _context.Notifications.Notify(NotificationSeverity.Error, "启动本机网关失败", ex.Message);
        }
    }

    [RelayCommand]
    public async Task StopLocalServiceAsync()
    {
        if (_context.LocalGatewayHost is not { IsSupported: true } host)
        {
            return;
        }

        try
        {
            if (host.CurrentState.AttachedExternal)
            {
                bool ok = await _context.Dialogs.ConfirmAsync(
                        "停止外部本机服务",
                        "当前附着的是外部已运行的 ais2api 实例，确定要发送优雅停止指令吗？",
                        "停止")
                    .ConfigureAwait(false);
                if (!ok)
                {
                    return;
                }

                await host.StopExternalAsync().ConfigureAwait(false);
            }
            else
            {
                await host.StopOwnedAsync().ConfigureAwait(false);
            }

            _context.Notifications.Notify(NotificationSeverity.Info, "本机网关已停止");
        }
        catch (Exception ex)
        {
            _context.Notifications.Notify(NotificationSeverity.Error, "停止本机网关失败", ex.Message);
        }
    }

    [RelayCommand]
    public async Task RestartLocalServiceAsync()
    {
        if (_context.LocalGatewayHost is not { IsSupported: true } host)
        {
            return;
        }

        try
        {
            await host.RestartAsync().ConfigureAwait(false);
            _context.Notifications.Notify(NotificationSeverity.Success, "本机网关已重启");
        }
        catch (Exception ex)
        {
            _context.Notifications.Notify(NotificationSeverity.Error, "重启本机网关失败", ex.Message);
        }
    }

    private ModuleViewModelBase ResolveModuleViewModel(NavigationModule module) => module switch
    {
        NavigationModule.WorkspaceConnect => WorkspaceConnect,
        NavigationModule.ChangePassword => ChangePassword,
        NavigationModule.DashboardQueue => DashboardQueue,
        NavigationModule.Accounts => Accounts,
        NavigationModule.Models => Models,
        NavigationModule.Keys => Keys,
        NavigationModule.Stats => Stats,
        NavigationModule.Logs => Logs,
        NavigationModule.Config => Config,
        NavigationModule.Diagnostics => Diagnostics,
        NavigationModule.Settings => Settings,
        _ => WorkspaceConnect,
    };

    private void OnGatewayConnected(AcpSessionClient session)
    {
        BindActiveSessionEvents(session);

        if (session.PasswordChangeRequired)
        {
            _context.Dispatcher.Post(() =>
            {
                IsPasswordChangeLocked = true;
                ChangePassword.Configure(forced: true);
                CurrentPage = ChangePassword;
            });
            return;
        }

        _ = NavigateToAsync(NavigationModule.DashboardQueue);
    }

    private void OnPasswordChanged()
    {
        _context.Dispatcher.Post(() => IsPasswordChangeLocked = false);
        _ = NavigateToAsync(NavigationModule.DashboardQueue);
    }

    private void BindActiveSessionEvents(AcpSessionClient session)
    {
        if (ReferenceEquals(_boundSession, session))
        {
            return;
        }

        _activeEventSubscription?.Dispose();
        _boundSession = session;
        _activeEventSubscription = session.OnEvent("*", DispatchAcpEvent);

        _ = SubscribeStandardTopicsSafeAsync(session);
    }

    private static async Task SubscribeStandardTopicsSafeAsync(AcpSessionClient session)
    {
        try
        {
            if (session.State == AcpConnectionState.Connected && !session.PasswordChangeRequired)
            {
                await session.SubscribeEventsAsync(
                [
                    AcpTopics.ServiceState,
                    AcpTopics.RequestLive,
                    AcpTopics.AccountState,
                    AcpTopics.OperationProgress,
                    AcpTopics.ConfigChanged,
                ]).ConfigureAwait(false);
            }
        }
        catch
        {
            // Subscription is best-effort for mocks or restricted default-password sessions.
        }
    }

    private void DispatchAcpEvent(AcpEventPushEnvelope envelope)
    {
        switch (envelope.Topic)
        {
            case AcpTopics.RequestLive:
                DashboardQueue.HandleRequestLiveEvent(envelope);
                break;

            case AcpTopics.OperationProgress:
                Models.HandleOperationProgressEvent(envelope);
                break;

            case AcpTopics.AccountState:
                if (ReferenceEquals(CurrentPage, Accounts))
                {
                    _ = Accounts.RefreshAsync();
                }

                break;

            case AcpTopics.ConfigChanged:
                if (ReferenceEquals(CurrentPage, Config))
                {
                    _ = Config.RefreshAsync();
                }

                break;

            case AcpTopics.ServiceState:
                if (ReferenceEquals(CurrentPage, DashboardQueue))
                {
                    _ = DashboardQueue.RefreshAsync();
                }

                break;
        }
    }

    private void RefreshGatewaySwitcher()
    {
        _context.Dispatcher.Post(() =>
        {
            string? activeId = _context.Workspace.ActiveGatewayId;
            GatewayItems.Clear();
            foreach (GatewayWorkspaceEntry entry in _context.Workspace.GetGateways())
            {
                var item = new GatewaySwitcherItemViewModel(entry.Profile.Id, entry.Profile.Name, entry.ConnectionState);
                GatewayItems.Add(item);
                if (string.Equals(item.Id, activeId, StringComparison.Ordinal))
                {
                    SelectedGateway = item;
                }
            }

            WorkspaceConnect.RefreshProfiles();
            Accounts.RefreshSyncTargets();
        });
    }

    private void OnNotificationChanged(NotificationMessage? msg)
    {
        _context.Dispatcher.Post(() =>
        {
            if (msg is null)
            {
                HasNotification = false;
                NotificationTitle = string.Empty;
                NotificationDetail = string.Empty;
            }
            else
            {
                NotificationSeverity = msg.Severity;
                NotificationTitle = msg.Title;
                NotificationDetail = msg.Detail;
                HasNotification = true;
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        _activeModalTcs?.TrySetResult(new ModalCompletion(false, string.Empty));
        if (_context.Dialogs is AvaloniaDialogService avaloniaDialogs)
        {
            avaloniaDialogs.AttachModalHost(null);
        }

        _activeEventSubscription?.Dispose();
        await Logs.DisposeAsync().ConfigureAwait(false);
        await _context.Workspace.DisposeAsync().ConfigureAwait(false);
    }
}
