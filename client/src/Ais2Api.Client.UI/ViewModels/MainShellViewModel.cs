// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// The three adaptive layouts of the WinUI NavigationView, as in the WebUI AppShell.
/// </summary>
public enum ShellLayoutMode
{
    /// <summary>At least 1008px: inline 280px pane that the user can collapse to the icon rail.</summary>
    Expanded,

    /// <summary>641–1007px: 48px icon rail that opens over the content.</summary>
    Compact,

    /// <summary>At most 640px: no pane; bottom tabs and a "More" page.</summary>
    Minimal,
}

/// <summary>A page entry of the navigation pane, the bottom tabs or the More page.</summary>
public sealed partial class NavigationItemViewModel : ObservableObject
{
    public NavigationItemViewModel(NavigationModule module, string label, string icon, string? shortLabel = null)
    {
        Module = module;
        Label = label;
        Icon = icon;
        ShortLabel = shortLabel ?? label;
    }

    public NavigationModule Module { get; }

    public string Label { get; }

    /// <summary>Label for the narrow bottom tabs.</summary>
    public string ShortLabel { get; }

    /// <summary>Icon name from Icons.axaml; the filled style marks the selected page.</summary>
    public string Icon { get; }

    [ObservableProperty]
    private bool _isSelected;
}

public sealed record GatewaySwitcherItemViewModel(string Id, string Name, AcpConnectionState State, bool IsActive)
{
    public SemanticTone Tone => State switch
    {
        AcpConnectionState.Connected => SemanticTone.Success,
        AcpConnectionState.Reconnecting => SemanticTone.Caution,
        _ => SemanticTone.Neutral,
    };

    public string StateText => State switch
    {
        AcpConnectionState.Connected => "已连接",
        AcpConnectionState.Connecting or AcpConnectionState.Handshaking => "连接中",
        AcpConnectionState.Reconnecting => "正在重连",
        _ => "未连接",
    };
}

/// <summary>
/// Root shell: adaptive navigation (<see cref="ShellLayoutMode"/>), back navigation out of page
/// sub pages, the gateway card (pane header, or title bar in the narrow layout) with its health
/// summary, the InfoBar stack, the in-shell ContentDialog used on every platform, forced password
/// change, local service control and ACP push event fan-out.
/// </summary>
public sealed partial class MainShellViewModel : ObservableObject, IShellModalHost, IAsyncDisposable
{
    /// <summary>Narrowest viewport for <see cref="ShellLayoutMode.Expanded"/> (WebUI: min-width 1008px).</summary>
    public const double ExpandedMinWidth = 1008.0;

    /// <summary>Widest viewport for <see cref="ShellLayoutMode.Minimal"/> (WebUI: max-width 640px).</summary>
    public const double MinimalMaxWidth = 640.0;

    public const double ExpandedPaneWidth = 280.0;

    public const double CompactPaneWidth = 48.0;

    /// <summary>Fallback status refresh; pushed events update the health pill in between.</summary>
    public static readonly TimeSpan HealthPollInterval = TimeSpan.FromSeconds(15);

    private readonly record struct ModalCompletion(DialogButton Button, string InputText);

    private readonly UiAppContext _context;
    private readonly SemaphoreSlim _modalGate = new(1, 1);
    private readonly Lock _healthGate = new();
    private readonly ITimer _healthTimer;
    private TaskCompletionSource<ModalCompletion>? _activeModalTcs;
    private IDisposable? _activeEventSubscription;
    private AcpSessionClient? _boundSession;
    private bool _healthRefreshRunning;
    private bool _healthRefreshPending;
    private AcpSessionClient? _statusSession;
    private StatusDto? _lastStatus;
    private string? _lastStatusError;
    private AcpSessionClient? _addressSession;
    private string? _localAddress;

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
        More = new MoreViewModel(context, this);

        var dashboard = new NavigationItemViewModel(NavigationModule.DashboardQueue, "概览", "home");
        var accounts = new NavigationItemViewModel(NavigationModule.Accounts, "账号", "people");
        var models = new NavigationItemViewModel(NavigationModule.Models, "模型", "cube");
        var keys = new NavigationItemViewModel(NavigationModule.Keys, "API 密钥", "key_multiple", "密钥");
        var stats = new NavigationItemViewModel(NavigationModule.Stats, "用量统计", "data_bar_vertical", "用量");
        var logs = new NavigationItemViewModel(NavigationModule.Logs, "日志", "document_text");
        var config = new NavigationItemViewModel(NavigationModule.Config, "服务配置", "options", "配置");
        var diagnostics = new NavigationItemViewModel(NavigationModule.Diagnostics, "诊断", "stethoscope");
        var workspace = new NavigationItemViewModel(NavigationModule.WorkspaceConnect, "工作区", "server");
        var settings = new NavigationItemViewModel(NavigationModule.Settings, "设置", "settings");
        MoreItem = new NavigationItemViewModel(NavigationModule.More, "更多", "more_horizontal");

        PrimaryItems = [dashboard, accounts, models, keys, stats, logs, config, diagnostics];
        FooterItems = [workspace, settings];
        NavigationItems = [.. PrimaryItems, .. FooterItems];
        BottomTabs = [dashboard, accounts, stats, logs, MoreItem];
        MoreItems = [models, keys, config, diagnostics, settings, workspace];

        CurrentPage = WorkspaceConnect;

        foreach (ModuleViewModelBase page in (ModuleViewModelBase[])
            [WorkspaceConnect, ChangePassword, DashboardQueue, Accounts, Models, Keys, Stats, Logs, Config, Diagnostics, Settings, More])
        {
            page.NavigationRequested += module => _ = NavigateToAsync(module);
        }

        WorkspaceConnect.ConnectedAndReady += OnGatewayConnected;
        ChangePassword.PasswordChanged += OnPasswordChanged;
        _context.Notifications.Changed += OnNotificationsChanged;
        _context.Workspace.GatewayAdded += _ => OnWorkspaceChanged();
        _context.Workspace.GatewayRemoved += _ => OnWorkspaceChanged();
        _context.Workspace.GatewayStateChanged += _ => OnWorkspaceChanged();
        _context.Workspace.ActiveGatewayChanged += _ => OnWorkspaceChanged();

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

        _healthTimer = _context.Time.CreateTimer(
            static state => _ = ((MainShellViewModel)state!).RefreshHealthAsync(),
            this,
            HealthPollInterval,
            HealthPollInterval);

        OnWorkspaceChanged();
        SyncNotifications();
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
    public MoreViewModel More { get; }

    /// <summary>The eight pages at the top of the navigation pane.</summary>
    public IReadOnlyList<NavigationItemViewModel> PrimaryItems { get; }

    /// <summary>Workspace and settings, at the bottom of the navigation pane.</summary>
    public IReadOnlyList<NavigationItemViewModel> FooterItems { get; }

    /// <summary>Every page of the navigation pane: <see cref="PrimaryItems"/> then <see cref="FooterItems"/>.</summary>
    public IReadOnlyList<NavigationItemViewModel> NavigationItems { get; }

    /// <summary>Overview, accounts, usage, logs and More, in the narrow layout.</summary>
    public IReadOnlyList<NavigationItemViewModel> BottomTabs { get; }

    /// <summary>Pages without a bottom tab, listed on the More page.</summary>
    public IReadOnlyList<NavigationItemViewModel> MoreItems { get; }

    public NavigationItemViewModel MoreItem { get; }

    public ObservableCollection<GatewaySwitcherItemViewModel> GatewayItems { get; } = [];

    /// <summary>Open in-app notifications, oldest first, mirrored from <see cref="INotificationService.Active"/>.</summary>
    public ObservableCollection<NotificationMessage> Notifications { get; } = [];

    public bool SupportsLocalGatewayHost => _context.LocalGatewayHost is { IsSupported: true } && _context.Workspace.SupportsLocalGateways;

    // ---------- Layout ----------

    [ObservableProperty]
    private double _viewportWidth = 1200.0;

    [ObservableProperty]
    private Thickness _safeAreaPadding;

    [ObservableProperty]
    private double _inputPaneBottomInset;

    /// <summary>In the expanded layout, the user folded the pane to the icon rail.</summary>
    [ObservableProperty]
    private bool _isPaneCollapsed;

    /// <summary>In the compact layout, the pane is open over the content.</summary>
    [ObservableProperty]
    private bool _isPaneOverlayOpen;

    public ShellLayoutMode LayoutMode => ResolveLayoutMode(ViewportWidth);

    public bool IsExpandedMode => LayoutMode == ShellLayoutMode.Expanded;

    public bool IsCompactMode => LayoutMode == ShellLayoutMode.Compact;

    public bool IsMinimalMode => LayoutMode == ShellLayoutMode.Minimal;

    /// <summary>Whether the navigation pane (rail or full width) is shown at all.</summary>
    public bool HasPane => !IsMinimalMode;

    /// <summary>Whether the pane shows labels at its full width.</summary>
    public bool IsPaneOpen => LayoutMode switch
    {
        ShellLayoutMode.Expanded => !IsPaneCollapsed,
        ShellLayoutMode.Compact => IsPaneOverlayOpen,
        _ => false,
    };

    /// <summary>Drawn width of the pane, which overlaps the content while the compact overlay is open.</summary>
    public double PaneWidth => IsMinimalMode ? 0.0 : IsPaneOpen ? ExpandedPaneWidth : CompactPaneWidth;

    /// <summary>Width the content leaves for the pane.</summary>
    public double PaneReservedWidth => LayoutMode switch
    {
        ShellLayoutMode.Expanded => PaneWidth,
        ShellLayoutMode.Compact => CompactPaneWidth,
        _ => 0.0,
    };

    /// <summary>Bottom tabs show in the narrow layout, except while the soft keyboard is open.</summary>
    public bool AreBottomTabsVisible => IsMinimalMode && InputPaneBottomInset <= 0.0;

    public Thickness EffectiveShellPadding => ComputeEffectiveShellPadding(SafeAreaPadding, InputPaneBottomInset);

    /// <summary>Shell padding; the bottom inset moves to the tab bar while it is shown.</summary>
    public Thickness RootPadding
    {
        get
        {
            Thickness effective = EffectiveShellPadding;
            return new Thickness(effective.Left, effective.Top, effective.Right, AreBottomTabsVisible ? 0.0 : effective.Bottom);
        }
    }

    public Thickness BottomTabsPadding => new(0.0, 0.0, 0.0, ComputeEffectiveShellPadding(SafeAreaPadding, 0.0).Bottom);

    public static ShellLayoutMode ResolveLayoutMode(double width) =>
        width >= ExpandedMinWidth ? ShellLayoutMode.Expanded
        : width > MinimalMaxWidth ? ShellLayoutMode.Compact
        : ShellLayoutMode.Minimal;

    partial void OnViewportWidthChanged(double oldValue, double newValue)
    {
        if (ResolveLayoutMode(oldValue) != ResolveLayoutMode(newValue))
        {
            // An overlay opened in the compact layout must not survive a layout change.
            IsPaneOverlayOpen = false;
            OnPropertyChanged(nameof(LayoutMode));
            OnPropertyChanged(nameof(IsExpandedMode));
            OnPropertyChanged(nameof(IsCompactMode));
            OnPropertyChanged(nameof(IsMinimalMode));
            OnPropertyChanged(nameof(HasPane));
            OnPaneLayoutChanged();
            OnInsetsChanged();
        }
    }

    partial void OnIsPaneCollapsedChanged(bool value) => OnPaneLayoutChanged();

    partial void OnIsPaneOverlayOpenChanged(bool value) => OnPaneLayoutChanged();

    partial void OnSafeAreaPaddingChanged(Thickness value) => OnInsetsChanged();

    partial void OnInputPaneBottomInsetChanged(double value) => OnInsetsChanged();

    private void OnPaneLayoutChanged()
    {
        OnPropertyChanged(nameof(IsPaneOpen));
        OnPropertyChanged(nameof(PaneWidth));
        OnPropertyChanged(nameof(PaneReservedWidth));
    }

    private void OnInsetsChanged()
    {
        OnPropertyChanged(nameof(EffectiveShellPadding));
        OnPropertyChanged(nameof(AreBottomTabsVisible));
        OnPropertyChanged(nameof(RootPadding));
        OnPropertyChanged(nameof(BottomTabsPadding));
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

    /// <summary>Title bar button: folds the expanded pane, or opens the compact overlay.</summary>
    [RelayCommand]
    public void TogglePane()
    {
        switch (LayoutMode)
        {
            case ShellLayoutMode.Expanded:
                IsPaneCollapsed = !IsPaneCollapsed;
                break;
            case ShellLayoutMode.Compact:
                IsPaneOverlayOpen = !IsPaneOverlayOpen;
                break;
        }
    }

    [RelayCommand]
    public void ClosePaneOverlay() => IsPaneOverlayOpen = false;

    // ---------- Navigation ----------

    [ObservableProperty]
    private ModuleViewModelBase _currentPage;

    [ObservableProperty]
    private bool _isPasswordChangeLocked;

    partial void OnCurrentPageChanged(ModuleViewModelBase? oldValue, ModuleViewModelBase newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnCurrentPagePropertyChanged;
        }

        newValue.PropertyChanged += OnCurrentPagePropertyChanged;
        UpdateSelection(newValue.Module);
        OnPropertyChanged(nameof(CanGoBack));
    }

    private void OnCurrentPagePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModuleViewModelBase.CanGoBack))
        {
            OnPropertyChanged(nameof(CanGoBack));
        }
    }

    /// <summary>Whether the current page shows a sub page; drives the title bar back button.</summary>
    public bool CanGoBack => CurrentPage.CanGoBack;

    /// <summary>Title bar back button: leaves the page's sub page.</summary>
    [RelayCommand]
    private void GoBack() => TryGoBack();

    /// <summary>
    /// Android back key and mouse back button: leaves the page's sub page. Returns whether anything
    /// was handled, so the platform can fall back to its default.
    /// </summary>
    public bool TryGoBack()
    {
        if (IsModalOpen || !CurrentPage.CanGoBack)
        {
            return false;
        }

        CurrentPage.GoBack();
        return true;
    }

    [RelayCommand]
    public async Task NavigateToAsync(NavigationModule module)
    {
        _context.Dispatcher.Post(() => IsPaneOverlayOpen = false);
        if (IsPasswordChangeLocked && module != NavigationModule.ChangePassword)
        {
            CurrentPage = ChangePassword;
            return;
        }

        ModuleViewModelBase next = ResolveModuleViewModel(module);
        if (ReferenceEquals(CurrentPage, next))
        {
            // As in the Windows 11 Settings app, choosing the current page again leaves its sub page.
            if (next.CanGoBack)
            {
                _context.Dispatcher.Post(next.GoBack);
            }

            return;
        }

        ModuleViewModelBase previous = CurrentPage;
        await previous.DeactivateAsync().ConfigureAwait(false);
        _context.Dispatcher.Post(() =>
        {
            CurrentPage = next;

            // A page comes back at its top level.
            if (previous.CanGoBack)
            {
                previous.GoBack();
            }
        });
        await next.ActivateAsync().ConfigureAwait(false);
    }

    private void UpdateSelection(NavigationModule module)
    {
        foreach (NavigationItemViewModel item in NavigationItems)
        {
            item.IsSelected = item.Module == module;
        }

        // The More tab stays selected on every page it lists.
        MoreItem.IsSelected = module == NavigationModule.More || MoreItems.Any(item => item.Module == module);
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
        NavigationModule.More => More,
        _ => WorkspaceConnect,
    };

    // ---------- Gateway switcher and health ----------

    [ObservableProperty]
    private GatewaySwitcherItemViewModel? _selectedGateway;

    [ObservableProperty]
    private string _activeGatewayName = "未选择网关";

    [ObservableProperty]
    private string _activeGatewayKindText = string.Empty;

    [ObservableProperty]
    private bool _hasActiveGateway;

    [ObservableProperty]
    private string _healthText = "未连接";

    [ObservableProperty]
    private SemanticTone _healthTone = SemanticTone.Neutral;

    /// <summary>Health pill tooltip: the last connection or status error, else the health text.</summary>
    [ObservableProperty]
    private string _healthTooltip = "未连接";

    [ObservableProperty]
    private string _gatewayVersionText = "—";

    [ObservableProperty]
    private string _gatewayUptimeText = "—";

    [ObservableProperty]
    private string _gatewayAddressText = "—";

    [ObservableProperty]
    private string _gatewayErrorText = string.Empty;

    /// <summary>Second line of the gateway card: the health text and, when known, the listen address.</summary>
    [ObservableProperty]
    private string _gatewaySummaryText = "未连接";

    public bool HasGatewayError => GatewayErrorText.Length > 0;

    partial void OnGatewayErrorTextChanged(string value) => OnPropertyChanged(nameof(HasGatewayError));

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

        _ = RefreshHealthAsync();
    }

    [RelayCommand]
    public void SelectGateway(GatewaySwitcherItemViewModel? item)
    {
        if (item is not null)
        {
            SelectedGateway = item;
        }
    }

    /// <summary>Reads <c>domain.status</c> of the active gateway and updates the health pill.</summary>
    public async Task RefreshHealthAsync()
    {
        lock (_healthGate)
        {
            if (_healthRefreshRunning)
            {
                _healthRefreshPending = true;
                return;
            }

            _healthRefreshRunning = true;
        }

        while (true)
        {
            await RefreshHealthCoreAsync().ConfigureAwait(false);
            lock (_healthGate)
            {
                if (!_healthRefreshPending)
                {
                    _healthRefreshRunning = false;
                    return;
                }

                _healthRefreshPending = false;
            }
        }
    }

    private async Task RefreshHealthCoreAsync()
    {
        GatewayWorkspaceEntry? entry = _context.ActiveGateway;
        if (entry?.Session is { State: AcpConnectionState.Connected, PasswordChangeRequired: false } session)
        {
            StatusDto? status = null;
            string? address = null;
            string? error = null;
            bool needsAddress = entry.Profile.Kind == GatewayProfileKind.LocalIpc && !ReferenceEquals(Volatile.Read(ref _addressSession), session);
            try
            {
                status = await session.GetStatusAsync().ConfigureAwait(false);
                if (needsAddress)
                {
                    // The IPC profile has no URL of its own; the HTTP listener comes from the config.
                    ConfigViewDto view = await session.GetConfigAsync().ConfigureAwait(false);
                    address = view.Config.Port is > 0 and <= 65535
                        ? PathResolutionRules.BuildLocalBaseUrl(view.Config.Bind, (ushort)view.Config.Port.Value)
                        : null;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                needsAddress = false;
            }

            _context.Dispatcher.Post(() =>
            {
                if (!ReferenceEquals(_statusSession, session))
                {
                    _statusSession = session;
                    _lastStatus = null;
                }

                _lastStatus = status ?? _lastStatus;
                _lastStatusError = error;
                if (needsAddress)
                {
                    _localAddress = address;
                    Volatile.Write(ref _addressSession, session);
                }

                UpdateHealth();
            });
            return;
        }

        _context.Dispatcher.Post(UpdateHealth);
    }

    /// <summary>Recomputes the health pill and flyout from the cached status; UI thread only.</summary>
    private void UpdateHealth()
    {
        GatewayWorkspaceEntry? entry = _context.ActiveGateway;
        AcpSessionClient? session = entry?.Session;
        StatusDto? status = session is not null && ReferenceEquals(_statusSession, session) ? _lastStatus : null;
        string? statusError = ReferenceEquals(_statusSession, session) ? _lastStatusError : null;
        GatewayLinkState link = ResolveLinkState(entry);

        HealthDisplay health = GatewayFormatters.DescribeHealth(link, status, session?.PasswordChangeRequired == true);
        HealthText = health.Text;
        HealthTone = health.Tone;

        string? error = link == GatewayLinkState.Connected ? statusError : entry?.LastError;
        GatewayErrorText = error ?? string.Empty;
        HealthTooltip = string.IsNullOrEmpty(error) ? health.Text : $"{health.Text}：{error}";

        HasActiveGateway = entry is not null;
        ActiveGatewayName = entry?.Profile.Name ?? "未选择网关";
        ActiveGatewayKindText = entry?.Profile.Kind switch
        {
            GatewayProfileKind.LocalIpc => "本机网关 · IPC",
            GatewayProfileKind.RemoteWss => "远程网关 · WSS",
            _ => string.Empty,
        };

        bool live = link == GatewayLinkState.Connected && status is not null;
        GatewayVersionText = live && !string.IsNullOrEmpty(status!.Version) ? status.Version : "—";
        GatewayUptimeText = live ? GatewayFormatters.FormatDuration(status!.UptimeSeconds) : "—";
        GatewayAddressText = entry?.Profile.Kind switch
        {
            GatewayProfileKind.RemoteWss => entry.Profile.RemoteEndpoint ?? "—",
            GatewayProfileKind.LocalIpc when ReferenceEquals(_addressSession, session) && _localAddress is not null => _localAddress,
            _ => "—",
        };
        GatewaySummaryText = GatewayAddressText == "—" ? health.Text : $"{health.Text} · {GatewayAddressText}";
    }

    private static GatewayLinkState ResolveLinkState(GatewayWorkspaceEntry? entry) => entry switch
    {
        null => GatewayLinkState.NotConnected,
        { ConnectionState: AcpConnectionState.Connected } => GatewayLinkState.Connected,
        { ConnectionState: AcpConnectionState.Connecting or AcpConnectionState.Handshaking } => GatewayLinkState.Connecting,
        { ConnectionState: AcpConnectionState.Reconnecting } => GatewayLinkState.Reconnecting,

        // A failed attempt, or a session that dropped for good; an explicit disconnect clears the session.
        { Session: not null } or { LastError: not null } => GatewayLinkState.Unreachable,
        _ => GatewayLinkState.NotConnected,
    };

    private void OnWorkspaceChanged() => _context.Dispatcher.Post(() =>
    {
        RefreshGatewaySwitcher();
        UpdateHealth();
        if (_context.ActiveGateway?.Session is { State: AcpConnectionState.Connected } session &&
            !ReferenceEquals(_statusSession, session))
        {
            _ = RefreshHealthAsync();
        }
    });

    private void RefreshGatewaySwitcher()
    {
        string? activeId = _context.Workspace.ActiveGatewayId;
        GatewayItems.Clear();
        GatewaySwitcherItemViewModel? active = null;
        foreach (GatewayWorkspaceEntry entry in _context.Workspace.GetGateways())
        {
            bool isActive = string.Equals(entry.Profile.Id, activeId, StringComparison.Ordinal);
            var item = new GatewaySwitcherItemViewModel(entry.Profile.Id, entry.Profile.Name, entry.ConnectionState, isActive);
            GatewayItems.Add(item);
            if (isActive)
            {
                active = item;
            }
        }

        SelectedGateway = active;
        WorkspaceConnect.RefreshProfiles();
        Accounts.RefreshSyncTargets();
    }

    // ---------- Notifications ----------

    [RelayCommand]
    public void DismissNotification(NotificationMessage? message)
    {
        if (message is not null)
        {
            _context.Notifications.Dismiss(message);
        }
    }

    private void OnNotificationsChanged() => _context.Dispatcher.Post(SyncNotifications);

    private void SyncNotifications()
    {
        IReadOnlyList<NotificationMessage> active = _context.Notifications.Active;
        for (int i = Notifications.Count - 1; i >= 0; i--)
        {
            long id = Notifications[i].Id;
            if (!active.Any(m => m.Id == id))
            {
                Notifications.RemoveAt(i);
            }
        }

        foreach (NotificationMessage message in active)
        {
            if (!Notifications.Any(m => m.Id == message.Id))
            {
                Notifications.Add(message);
            }
        }
    }

    // ---------- Dialogs ----------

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

    /// <summary>Primary button text.</summary>
    [ObservableProperty]
    private string _modalConfirmText = "确定";

    [ObservableProperty]
    private string _modalSecondaryText = string.Empty;

    [ObservableProperty]
    private bool _isModalSecondaryVisible;

    /// <summary>Close button text; the close button also answers Esc.</summary>
    [ObservableProperty]
    private string _modalCancelText = "取消";

    [ObservableProperty]
    private bool _isModalCancelVisible = true;

    [ObservableProperty]
    private bool _isModalDanger;

    [ObservableProperty]
    private bool _hasModalMessage;

    /// <summary>The form of the open dialog, if any.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModalContent))]
    private IDialogContent? _modalContent;

    public bool HasModalContent => ModalContent is not null;

    [ObservableProperty]
    private bool _isModalWide;

    [ObservableProperty]
    private bool _isModalPrimaryEnabled = true;

    [ObservableProperty]
    private bool _isModalCloseEnabled = true;

    private string _modalPrimaryText = "确定";

    public async Task<DialogResult> ShowDialogAsync(DialogRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _modalGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<ModalCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeModalTcs = tcs;

            _context.Dispatcher.Post(() =>
            {
                ModalTitle = request.Title;
                ModalMessage = request.Message;
                IsModalPromptVisible = request.Prompt is not null;
                ModalPromptPlaceholder = request.Prompt?.Placeholder ?? string.Empty;
                ModalPromptText = request.Prompt?.InitialText ?? string.Empty;
                ModalPasswordChar = request.Prompt?.IsSecret == true ? '●' : '\0';
                ModalConfirmText = request.PrimaryText;
                ModalSecondaryText = request.SecondaryText ?? string.Empty;
                IsModalSecondaryVisible = request.SecondaryText is not null;
                ModalCancelText = request.CloseText ?? string.Empty;
                IsModalCancelVisible = request.CloseText is not null;
                IsModalDanger = request.IsDanger;
                HasModalMessage = request.Message.Length > 0;
                IsModalWide = request.IsWide;
                _modalPrimaryText = request.PrimaryText;
                ModalContent = request.Content;
                if (request.Content is not null)
                {
                    request.Content.PropertyChanged += OnModalContentPropertyChanged;
                }

                UpdateModalContentState();
                IsModalOpen = true;
            });

            ModalCompletion result = await tcs.Task.ConfigureAwait(false);
            return new DialogResult(result.Button, request.Prompt is null ? null : result.InputText);
        }
        finally
        {
            _activeModalTcs = null;
            _context.Dispatcher.Post(() =>
            {
                IsModalOpen = false;
                ModalPromptText = string.Empty;
                if (ModalContent is not null)
                {
                    ModalContent.PropertyChanged -= OnModalContentPropertyChanged;
                    ModalContent = null;
                }

                UpdateModalContentState();
            });
            _modalGate.Release();
        }
    }

    // The form may change from a background thread while it submits.
    private void OnModalContentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        _context.Dispatcher.Post(UpdateModalContentState);

    private void UpdateModalContentState()
    {
        IDialogContent? content = ModalContent;
        IsModalPrimaryEnabled = content?.CanSubmit ?? true;
        IsModalCloseEnabled = content?.CanClose ?? true;
        ModalConfirmText = content?.SubmitText ?? _modalPrimaryText;
    }

    private static async Task SubmitModalContentAsync(IDialogContent content, TaskCompletionSource<ModalCompletion> completion)
    {
        bool close;
        try
        {
            close = await content.SubmitAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The form reports its own errors; an unexpected one keeps the dialog open.
            close = false;
        }

        if (close)
        {
            completion.TrySetResult(new ModalCompletion(DialogButton.Primary, string.Empty));
        }
    }

    /// <summary>Primary button; with a form, the form decides whether the dialog closes.</summary>
    [RelayCommand]
    public void ConfirmModal()
    {
        if (_activeModalTcs is not { } completion)
        {
            return;
        }

        if (ModalContent is { } content)
        {
            if (content.CanSubmit)
            {
                _ = SubmitModalContentAsync(content, completion);
            }

            return;
        }

        completion.TrySetResult(new ModalCompletion(DialogButton.Primary, ModalPromptText ?? string.Empty));
    }

    [RelayCommand]
    public void SecondaryModal() =>
        _activeModalTcs?.TrySetResult(new ModalCompletion(DialogButton.Secondary, ModalPromptText ?? string.Empty));

    /// <summary>Close button; a busy form keeps the dialog open.</summary>
    [RelayCommand]
    public void CancelModal()
    {
        if (ModalContent is { CanClose: false })
        {
            return;
        }

        _activeModalTcs?.TrySetResult(new ModalCompletion(DialogButton.None, string.Empty));
    }

    /// <summary>Esc: the close button, or the only button of an information dialog.</summary>
    [RelayCommand]
    public void EscapeModal()
    {
        if (IsModalCancelVisible)
        {
            CancelModal();
        }
        else if (!IsModalSecondaryVisible && !IsModalPromptVisible)
        {
            ConfirmModal();
        }
    }

    // ---------- Local service ----------

    [ObservableProperty]
    private bool _isLocalServiceRunning;

    [ObservableProperty]
    private string _localServiceStatusText = "本机服务：未启动";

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
                DialogResult choice = await _context.Dialogs.ShowAsync(new DialogRequest(
                        "停止外部本机服务",
                        "当前附着的是外部已运行的 ais2api 实例，确定要发送优雅停止指令吗？")
                    {
                        PrimaryText = "停止",
                        IsDanger = true,
                    })
                    .ConfigureAwait(false);
                if (choice.Button != DialogButton.Primary)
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

    // ---------- Sessions and events ----------

    private void OnGatewayConnected(AcpSessionClient session)
    {
        BindActiveSessionEvents(session);
        _ = RefreshHealthAsync();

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
        _ = RefreshHealthAsync();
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
                if (ChangesActiveRequests(envelope))
                {
                    // "Generating" and "ready" differ only in status.active.
                    _ = RefreshHealthAsync();
                }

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
                Volatile.Write(ref _addressSession, null);
                _ = RefreshHealthAsync();
                if (ReferenceEquals(CurrentPage, Config))
                {
                    _ = Config.RefreshAsync();
                }

                break;

            case AcpTopics.ServiceState:
                _ = RefreshHealthAsync();
                if (ReferenceEquals(CurrentPage, DashboardQueue))
                {
                    _ = DashboardQueue.RefreshAsync();
                }

                break;
        }
    }

    private static bool ChangesActiveRequests(AcpEventPushEnvelope envelope) =>
        envelope.Data is { ValueKind: JsonValueKind.Object } data &&
        data.TryGetProperty("phase", out JsonElement phase) &&
        phase.ValueKind == JsonValueKind.String &&
        phase.GetString() is "queued" or "finished" or "cancelled";

    public async ValueTask DisposeAsync()
    {
        _healthTimer.Dispose();
        _activeModalTcs?.TrySetResult(new ModalCompletion(DialogButton.None, string.Empty));
        if (_context.Dialogs is AvaloniaDialogService avaloniaDialogs)
        {
            avaloniaDialogs.AttachModalHost(null);
        }

        _context.Notifications.Changed -= OnNotificationsChanged;
        _activeEventSubscription?.Dispose();
        await Logs.DisposeAsync().ConfigureAwait(false);
        await _context.Workspace.DisposeAsync().ConfigureAwait(false);
    }
}
