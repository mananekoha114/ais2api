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
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Avalonia;
using Avalonia.Input;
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
    private readonly Func<string> _label;
    private readonly Func<string>? _shortLabel;

    /// <param name="label">Reads the label in the current language.</param>
    /// <param name="shortLabel">Reads the bottom tab label, when shorter than the label.</param>
    public NavigationItemViewModel(NavigationModule module, Func<string> label, string icon, Func<string>? shortLabel = null)
    {
        Module = module;
        _label = label ?? throw new ArgumentNullException(nameof(label));
        Icon = icon;
        _shortLabel = shortLabel;
    }

    public NavigationModule Module { get; }

    public string Label => _label();

    /// <summary>Label for the narrow bottom tabs.</summary>
    public string ShortLabel => (_shortLabel ?? _label)();

    /// <summary>Icon name from Icons.axaml; the filled style marks the selected page.</summary>
    public string Icon { get; }

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Raises a change of the labels after the language changed.</summary>
    public void RefreshLabels()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(ShortLabel));
    }
}

public sealed record GatewaySwitcherItemViewModel(string Id, string Name, AcpConnectionState State, bool IsActive)
{
    public SemanticTone Tone => GatewayConnectionDisplay.Tone(State);

    public string StateText => GatewayConnectionDisplay.Text(State);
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
    private readonly ConnectionDiagnosticsRecorder _connectionRecorder;
    private readonly SemaphoreSlim _modalGate = new(1, 1);
    private readonly Lock _healthGate = new();
    private readonly ITimer _healthTimer;
    private TaskCompletionSource<ModalCompletion>? _activeModalTcs;
    private IDisposable? _activeEventSubscription;
    private AcpSessionClient? _boundSession;

    // The session that requires a new password while the shell is locked to the password page.
    private AcpSessionClient? _lockedSession;
    private bool _healthRefreshRunning;
    private bool _healthRefreshPending;
    private Task? _healthRefreshTask;
    private AcpSessionClient? _statusSession;
    private StatusDto? _lastStatus;
    private string? _lastStatusError;
    private AcpSessionClient? _addressSession;
    private string? _localAddress;
    private AcpSessionClient? _rotationSession;
    private string? _activeAccountLabel;
    private int _disposed;
    private TrayStatusSnapshot _trayStatus = GatewayNotificationFormatter.FormatTrayStatus(
        GatewayLinkState.NotConnected,
        status: null,
        passwordChangeRequired: false,
        httpBaseUrl: null,
        activeAccountLabel: null);
    private int _startupStarted;
    private Task? _startupTask;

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
        Logs.DebugLogging.SetPageVisible(false);
        Diagnostics.DebugLogging.SetPageVisible(false);
        Settings = new SettingsViewModel(context);
        More = new MoreViewModel(context, this);

        var dashboard = new NavigationItemViewModel(NavigationModule.DashboardQueue, static () => Tr.NavOverview, "home");
        var accounts = new NavigationItemViewModel(NavigationModule.Accounts, static () => Tr.NavAccounts, "people");
        var models = new NavigationItemViewModel(NavigationModule.Models, static () => Tr.NavModels, "cube");
        var keys = new NavigationItemViewModel(NavigationModule.Keys, static () => Tr.NavKeys, "key_multiple", static () => Tr.NavKeysShort);
        var stats = new NavigationItemViewModel(NavigationModule.Stats, static () => Tr.NavUsage, "data_bar_vertical", static () => Tr.NavUsageShort);
        var logs = new NavigationItemViewModel(NavigationModule.Logs, static () => Tr.NavLogs, "document_text");
        var config = new NavigationItemViewModel(NavigationModule.Config, static () => Tr.NavConfig, "options", static () => Tr.NavConfigShort);
        var diagnostics = new NavigationItemViewModel(NavigationModule.Diagnostics, static () => Tr.NavDiagnostics, "stethoscope");
        var workspace = new NavigationItemViewModel(NavigationModule.WorkspaceConnect, static () => Tr.NavWorkspace, "server");
        var settings = new NavigationItemViewModel(NavigationModule.Settings, static () => Tr.NavSettings, "settings");
        MoreItem = new NavigationItemViewModel(NavigationModule.More, static () => Tr.NavMore, "more_horizontal");

        PrimaryItems = [dashboard, accounts, models, keys, stats, logs, config, diagnostics];
        FooterItems = [workspace, settings];
        NavigationItems = [.. PrimaryItems, .. FooterItems];
        BottomTabs = [dashboard, accounts, stats, logs, MoreItem];
        MoreItems = [models, keys, config, diagnostics, settings, workspace];

        CurrentPage = WorkspaceConnect;
        IsPaneCollapsed = !_context.Settings.Current.PaneExpanded;

        Pages = [WorkspaceConnect, ChangePassword, DashboardQueue, Accounts, Models, Keys, Stats, Logs, Config, Diagnostics, Settings, More];
        foreach (ModuleViewModelBase page in Pages)
        {
            page.NavigationRequested += module => _ = NavigateToAsync(module);
            page.LogTraceRequested += trace => _ = NavigateToLogsWithTraceAsync(trace);
        }

        WorkspaceConnect.ConnectedAndReady += OnGatewayConnected;
        ChangePassword.PasswordChanged += OnPasswordChanged;
        _context.Notifications.Changed += OnNotificationsChanged;
        _context.Workspace.GatewayAdded += _ => OnWorkspaceChanged();
        _context.Workspace.GatewayRemoved += _ => OnWorkspaceChanged();
        _context.Workspace.GatewayUpdated += _ => OnWorkspaceChanged();
        _context.Workspace.GatewayStateChanged += _ => OnWorkspaceChanged();
        _context.Workspace.ActiveGatewayChanged += _ => OnWorkspaceChanged();
        _connectionRecorder = new ConnectionDiagnosticsRecorder(_context.Workspace, _context.Diagnostics);

        if (_context.LocalGatewayHost is not null)
        {
            _context.LocalGatewayHost.StateChanged += state =>
            {
                _context.Dispatcher.Post(() =>
                {
                    _localServiceState = state;
                    IsLocalServiceRunning = state.Running;
                    LocalServiceStatusText = DescribeLocalService(state);
                });
            };
        }

        if (_context.Dialogs is AvaloniaDialogService avaloniaDialogs)
        {
            avaloniaDialogs.AttachModalHost(this);
        }

        TimeSpan initialPoll = _context.Visibility.IsVisibleInForeground
            ? HealthPollInterval
            : Timeout.InfiniteTimeSpan;
        _healthTimer = _context.Time.CreateTimer(
            static state => _ = ((MainShellViewModel)state!).RefreshHealthAsync(),
            this,
            initialPoll,
            initialPoll);
        _context.Visibility.VisibilityChanged += OnVisibilityChanged;

        NotificationCenter = new ClientNotificationCenter(_context);
        CommandPalette = new CommandPaletteViewModel(this);

        OnWorkspaceChanged();
        SyncNotifications();
    }

    public UiAppContext Context => _context;

    /// <summary>Central alert router for ACP events, unexpected disconnects, and local host failures.</summary>
    public ClientNotificationCenter NotificationCenter { get; }

    /// <summary>Current visual state, localized tooltip (&lt;= 127 UTF-16 chars), and HTTP base URL for the tray.</summary>
    public TrayStatusSnapshot TrayStatus => _trayStatus;

    /// <summary>Raised on the UI thread whenever <see cref="TrayStatus"/> changes (health, account, address, or language).</summary>
    public event Action<TrayStatusSnapshot>? TrayStatusChanged;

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

    /// <summary>Bilingual command palette registry and search state.</summary>
    public CommandPaletteViewModel CommandPalette { get; }

    /// <summary>Every page, the ones without a navigation entry included.</summary>
    public IReadOnlyList<ModuleViewModelBase> Pages { get; }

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

    /// <summary>In the expanded layout, the user folded the pane to the icon rail; saved in the settings.</summary>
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

    /// <summary>
    /// Overlay padding around the dialog card: keeps left/top/right clear of cutouts and status bars,
    /// and lifts the bottom edge above the soft keyboard while letting closed bottom sheets stay edge-to-edge.
    /// </summary>
    public Thickness DialogOverlayPadding
    {
        get
        {
            Thickness effective = EffectiveShellPadding;
            return new Thickness(
                effective.Left,
                effective.Top,
                effective.Right,
                InputPaneBottomInset > 0.0 ? effective.Bottom : 0.0);
        }
    }

    /// <summary>
    /// Bottom margin for dialog footer buttons: avoids the gesture navigation bar when the keyboard is
    /// closed, and collapses to zero once <see cref="DialogOverlayPadding"/> lifts the dialog above the IME.
    /// </summary>
    public Thickness DialogFooterBottomPadding =>
        InputPaneBottomInset > 0.0 ? default : BottomTabsPadding;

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

    partial void OnIsPaneCollapsedChanged(bool value)
    {
        OnPaneLayoutChanged();
        _context.Settings.Update(settings => settings with { PaneExpanded = !value });
    }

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
        OnPropertyChanged(nameof(DialogOverlayPadding));
        OnPropertyChanged(nameof(DialogFooterBottomPadding));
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

    partial void OnIsPasswordChangeLockedChanged(bool value)
    {
        if (value)
        {
            IsCommandPaletteOpen = false;
        }

        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanRefreshCurrentPage));
    }

    partial void OnCurrentPageChanged(ModuleViewModelBase? oldValue, ModuleViewModelBase newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnCurrentPagePropertyChanged;
        }

        newValue.PropertyChanged += OnCurrentPagePropertyChanged;

        // The password page opened from the configuration page keeps that page selected.
        UpdateSelection(newValue.Module == NavigationModule.ChangePassword && !IsPasswordChangeLocked
            ? NavigationModule.Config
            : newValue.Module);
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanRefreshCurrentPage));
    }

    private void OnCurrentPagePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ModuleViewModelBase.CanGoBack) or nameof(ChangePasswordViewModel.IsForced))
        {
            OnPropertyChanged(nameof(CanGoBack));
        }
    }

    /// <summary>Whether the current page shows a sub page or voluntary password change; drives the title bar back button.</summary>
    public bool CanGoBack =>
        CurrentPage.CanGoBack ||
        (ReferenceEquals(CurrentPage, ChangePassword) && !IsPasswordChangeLocked && !ChangePassword.IsForced);

    /// <summary>Title bar back button: leaves the page's sub page.</summary>
    [RelayCommand]
    private void GoBack() => TryGoBack();

    /// <summary>
    /// Android back key, mouse back button, Alt+Left and Escape: leaves the current sub page or
    /// voluntary password change page. Returns whether anything was handled, so the platform can fall
    /// back to its default.
    /// </summary>
    public bool TryGoBack()
    {
        if (IsModalOpen || IsCommandPaletteOpen || IsPaneOverlayOpen)
        {
            return false;
        }

        if (CurrentPage.CanGoBack)
        {
            CurrentPage.GoBack();
            return true;
        }

        if (ReferenceEquals(CurrentPage, ChangePassword) && !IsPasswordChangeLocked && !ChangePassword.IsForced)
        {
            _ = NavigateToAsync(NavigationModule.Config);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Handles Escape in priority order: command palette, modal dialog, compact pane overlay, then back navigation.
    /// </summary>
    public bool HandleEscape()
    {
        if (IsCommandPaletteOpen)
        {
            CloseCommandPalette();
            return true;
        }

        if (IsModalOpen)
        {
            EscapeModal();
            return true;
        }

        if (IsPaneOverlayOpen)
        {
            ClosePaneOverlay();
            return true;
        }

        return TryGoBack();
    }

    /// <summary>Navigates to the 1-based navigation item (<c>Ctrl+1..9</c> / <c>⌘1..9</c>).</summary>
    [RelayCommand]
    public Task NavigateByShortcutIndexAsync(int index)
    {
        if (IsModalOpen || IsPasswordChangeLocked || index < 1 || index > 9 || index > NavigationItems.Count)
        {
            return Task.CompletedTask;
        }

        IsCommandPaletteOpen = false;
        return NavigateToAsync(NavigationItems[index - 1].Module);
    }

    /// <summary>Navigates to settings via shortcut (<c>Ctrl+,</c> / <c>⌘,</c>).</summary>
    public Task NavigateToSettingsByShortcutAsync()
    {
        if (IsModalOpen || IsPasswordChangeLocked)
        {
            return Task.CompletedTask;
        }

        IsCommandPaletteOpen = false;
        return NavigateToAsync(NavigationModule.Settings);
    }

    [RelayCommand]
    public async Task NavigateToAsync(NavigationModule module)
    {
        _context.Dispatcher.Post(() =>
        {
            IsPaneOverlayOpen = false;
            CloseCommandPalette();
        });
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

        if (module == NavigationModule.ChangePassword)
        {
            // Opened by choice (from the configuration page): the normal mode, starting empty.
            _context.Dispatcher.Post(() => ChangePassword.Configure(forced: false));
        }

        ModuleViewModelBase previous = CurrentPage;
        await previous.DeactivateAsync().ConfigureAwait(false);
        _context.Dispatcher.Post(() =>
        {
            // A forced password change may have locked the shell meanwhile.
            if (IsPasswordChangeLocked && module != NavigationModule.ChangePassword)
            {
                return;
            }

            CurrentPage = next;

            // A page comes back at its top level.
            if (previous.CanGoBack)
            {
                previous.GoBack();
            }
        });
        await next.ActivateAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Navigates to the logs page and applies a request or account trace focus (also pulling matching history).
    /// </summary>
    public async Task NavigateToLogsWithTraceAsync(LogTraceNavigationRequest trace)
    {
        if (IsPasswordChangeLocked)
        {
            return;
        }

        await NavigateToAsync(NavigationModule.Logs).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(trace.RequestId))
        {
            await Logs.FocusRequestAsync(trace.RequestId).ConfigureAwait(false);
        }
        else if (!string.IsNullOrEmpty(trace.AccountId))
        {
            await Logs.FocusAccountAsync(trace.AccountId).ConfigureAwait(false);
        }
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
    private string _activeGatewayName = Tr.NoGatewaySelected;

    [ObservableProperty]
    private string _activeGatewayKindText = string.Empty;

    [ObservableProperty]
    private bool _hasActiveGateway;

    [ObservableProperty]
    private string _healthText = Tr.NotConnected;

    [ObservableProperty]
    private SemanticTone _healthTone = SemanticTone.Neutral;

    /// <summary>Health pill tooltip: the last connection or status error, else the health text.</summary>
    [ObservableProperty]
    private string _healthTooltip = Tr.NotConnected;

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
    private string _gatewaySummaryText = Tr.NotConnected;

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
    public Task RefreshHealthAsync()
    {
        lock (_healthGate)
        {
            if (_healthRefreshRunning)
            {
                _healthRefreshPending = true;
                return _healthRefreshTask ?? Task.CompletedTask;
            }

            _healthRefreshRunning = true;
            _healthRefreshTask = RefreshHealthLoopAsync();
            return _healthRefreshTask;
        }
    }

    private async Task RefreshHealthLoopAsync()
    {
        try
        {
            while (true)
            {
                await RefreshHealthCoreAsync().ConfigureAwait(false);
                lock (_healthGate)
                {
                    if (!_healthRefreshPending)
                    {
                        _healthRefreshRunning = false;
                        _healthRefreshTask = null;
                        return;
                    }

                    _healthRefreshPending = false;
                }
            }
        }
        catch
        {
            lock (_healthGate)
            {
                _healthRefreshRunning = false;
                _healthRefreshTask = null;
                _healthRefreshPending = false;
            }

            throw;
        }
    }

    private async Task RefreshHealthCoreAsync()
    {
        GatewayWorkspaceEntry? entry = _context.ActiveGateway;
        if (entry?.Session is { State: AcpConnectionState.Connected, PasswordChangeRequired: false } session)
        {
            StatusDto? status = null;
            RotationDto? rotation = null;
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

            if (status is not null)
            {
                try
                {
                    rotation = await session.GetActiveRotationAsync().ConfigureAwait(false);
                    if (rotation.Accounts is not null)
                    {
                        NotificationCenter.UpdateAccountLabels(entry.Profile.Id, rotation.Accounts);
                    }
                }
                catch
                {
                    // Rotation lookup is best-effort for minimal mock servers or transient errors.
                }
            }

            string? activeAccountLabel = rotation is not null
                ? ResolveActiveAccountLabel(status, rotation)
                : null;

            _context.Dispatcher.Post(() =>
            {
                if (!ReferenceEquals(_statusSession, session))
                {
                    _statusSession = session;
                    _lastStatus = null;
                    _rotationSession = null;
                    _activeAccountLabel = null;
                }

                _lastStatus = status ?? _lastStatus;
                _lastStatusError = error;
                if (rotation is not null)
                {
                    _rotationSession = session;
                    _activeAccountLabel = activeAccountLabel;
                }

                if (needsAddress)
                {
                    _localAddress = address;
                    Volatile.Write(ref _addressSession, session);
                    if (address is not null)
                    {
                        Keys.GatewayBaseUrl = address;
                    }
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
        HealthTooltip = string.IsNullOrEmpty(error) ? health.Text : Tr.WithDetail(health.Text, error);

        HasActiveGateway = entry is not null;
        ActiveGatewayName = entry is null ? Tr.NoGatewaySelected : Tr.GatewayName(entry.Profile.Name);
        ActiveGatewayKindText = entry?.Profile.Kind switch
        {
            GatewayProfileKind.LocalIpc => Tr.LocalGatewayIpc,
            GatewayProfileKind.RemoteWss => Tr.RemoteGatewayWss,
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
        if (entry?.Profile.Kind == GatewayProfileKind.RemoteWss)
        {
            Keys.GatewayBaseUrl = PathResolutionRules.ResolveGatewayHttpBaseUrl(entry.Profile, null, null);
        }

        GatewaySummaryText = GatewayAddressText == "—" ? health.Text : $"{health.Text} · {GatewayAddressText}";

        string? httpBaseUrl = entry?.Profile.Kind switch
        {
            GatewayProfileKind.RemoteWss => PathResolutionRules.ResolveGatewayHttpBaseUrl(entry.Profile, null, null),
            GatewayProfileKind.LocalIpc when ReferenceEquals(_addressSession, session) && !string.IsNullOrWhiteSpace(_localAddress) => _localAddress,
            GatewayProfileKind.LocalIpc => PathResolutionRules.ResolveGatewayHttpBaseUrl(entry.Profile, null, null),
            _ => null,
        };
        string? activeAccountLabel = session is not null && ReferenceEquals(_rotationSession, session)
            ? _activeAccountLabel
            : null;
        TrayStatusSnapshot nextTray = GatewayNotificationFormatter.FormatTrayStatus(
            link,
            status,
            session?.PasswordChangeRequired == true,
            httpBaseUrl,
            activeAccountLabel);
        if (nextTray != _trayStatus)
        {
            _trayStatus = nextTray;
            OnPropertyChanged(nameof(TrayStatus));
            TrayStatusChanged?.Invoke(nextTray);
        }
    }

    private static string? ResolveActiveAccountLabel(StatusDto? status, RotationDto rotation)
    {
        string? targetId = FirstNonEmpty(
            status?.ActiveGenerationAccountId,
            rotation.ActiveGenerationAccountId,
            rotation.PreferredAccountId,
            rotation.NextAccountId);
        if (string.IsNullOrEmpty(targetId))
        {
            return null;
        }

        if (rotation.Accounts is not null)
        {
            foreach (AccountDto account in rotation.Accounts)
            {
                if (string.Equals(account.Id, targetId, StringComparison.Ordinal))
                {
                    return !string.IsNullOrWhiteSpace(account.Name) ? account.Name.Trim() : account.Id.Trim();
                }
            }
        }

        return targetId;
    }

    private static string? FirstNonEmpty(params ReadOnlySpan<string?> candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return null;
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
        WorkspaceConnect.RefreshProfiles();
        RefreshGatewaySwitcher();
        UpdateHealth();
        ReleasePasswordLockIfGatewayLeft();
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
            var item = new GatewaySwitcherItemViewModel(entry.Profile.Id, Tr.GatewayName(entry.Profile.Name), entry.ConnectionState, isActive);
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

    partial void OnIsModalOpenChanged(bool value)
    {
        if (value)
        {
            IsCommandPaletteOpen = false;
        }

        OnPropertyChanged(nameof(CanRefreshCurrentPage));
    }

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
    private string _modalConfirmText = Tr.Ok;

    [ObservableProperty]
    private string _modalSecondaryText = string.Empty;

    [ObservableProperty]
    private bool _isModalSecondaryVisible;

    /// <summary>Close button text; the close button also answers Esc.</summary>
    [ObservableProperty]
    private string _modalCancelText = Tr.Cancel;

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

    private string _modalPrimaryText = Tr.Ok;
    private bool _modalCancelVisible;
    private long _modalVersion;

    public async Task<DialogResult> ShowDialogAsync(DialogRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _modalGate.WaitAsync().ConfigureAwait(false);
        long version = Interlocked.Increment(ref _modalVersion);
        IDialogContent? content = request.Content;
        try
        {
            var tcs = new TaskCompletionSource<ModalCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeModalTcs = tcs;

            _context.Dispatcher.Post(() =>
            {
                if (Volatile.Read(ref _modalVersion) != version)
                {
                    return;
                }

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
                _modalCancelVisible = request.CloseText is not null;
                IsModalCancelVisible = _modalCancelVisible;
                IsModalDanger = request.IsDanger;
                HasModalMessage = request.Message.Length > 0;
                IsModalWide = request.IsWide;
                _modalPrimaryText = request.PrimaryText;
                ModalContent = content;
                if (content is not null)
                {
                    content.PropertyChanged += OnModalContentPropertyChanged;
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
            // Release before posting UI cleanup so any caller observing IsModalOpen == false can immediately open the next modal without racing _modalGate.
            _modalGate.Release();
            _context.Dispatcher.Post(() =>
            {
                if (content is not null)
                {
                    content.PropertyChanged -= OnModalContentPropertyChanged;
                }

                if (Volatile.Read(ref _modalVersion) != version)
                {
                    return;
                }

                IsModalOpen = false;
                ModalPromptText = string.Empty;
                _modalCancelVisible = false;
                ModalContent = null;
                UpdateModalContentState();
            });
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
        IsModalCancelVisible = _modalCancelVisible && !(content?.HideCloseButton ?? false);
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

    private GatewayHostState? _localServiceState;

    [ObservableProperty]
    private string _localServiceStatusText = Tr.LocalServiceNotStarted;

    private static string DescribeLocalService(GatewayHostState? state) => state switch
    {
        null => Tr.LocalServiceNotStarted,
        { Running: false } => Tr.LocalServiceStopped,
        { AttachedExternal: true } => Tr.LocalServiceAttached,
        _ => Tr.LocalServiceRunning(state.OwnedProcessId),
    };

    [RelayCommand]
    public async Task StartLocalServiceAsync()
    {
        if (_context.LocalGatewayHost is not { IsSupported: true } host)
        {
            return;
        }

        try
        {
            GatewayBootstrapResult bootstrap = await host.StartOrAttachAsync().ConfigureAwait(false);
            string effectiveDataDir = !string.IsNullOrWhiteSpace(bootstrap.DataDir)
                ? bootstrap.DataDir
                : PathResolutionRules.ResolveEffectiveDataDir(host.Paths.ConfigFile, host.Paths.DataDir);
            SyncLocalProfileDataDir(effectiveDataDir);
            _context.Notifications.Notify(NotificationSeverity.Success, Tr.LocalGatewayStarted);
        }
        catch (Exception ex)
        {
            await NotificationCenter.ReportLocalGatewayFailed(ex.Message).ConfigureAwait(false);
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
                        Tr.StopExternalServiceTitle,
                        Tr.StopExternalServiceMessage)
                    {
                        PrimaryText = Tr.Stop,
                        IsDanger = true,
                    })
                    .ConfigureAwait(false);
                if (choice.Button != DialogButton.Primary)
                {
                    return;
                }

                using (NotificationCenter.BeginIntentionalLocalLifecycle())
                {
                    await host.StopExternalAsync().ConfigureAwait(false);
                }
            }
            else
            {
                using (NotificationCenter.BeginIntentionalLocalLifecycle())
                {
                    await host.StopOwnedAsync().ConfigureAwait(false);
                }
            }

            _context.Notifications.Notify(NotificationSeverity.Info, Tr.LocalGatewayStopped);
        }
        catch (Exception ex)
        {
            _context.Diagnostics.RecordException("gateway", "gateway_stop_failed", ex);
            _context.Notifications.Notify(NotificationSeverity.Error, Tr.LocalGatewayStopFailed, ex.Message);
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
            using (NotificationCenter.BeginIntentionalLocalLifecycle())
            {
                await host.RestartAsync().ConfigureAwait(false);
            }

            string effectiveDataDir = PathResolutionRules.ResolveEffectiveDataDir(host.Paths.ConfigFile, host.Paths.DataDir);
            if (SyncLocalProfileDataDir(effectiveDataDir))
            {
                GatewayWorkspaceEntry? localEntry = _context.Workspace.GetGateway(WorkspaceConnectViewModel.LocalProfileId);
                if (localEntry is not null &&
                    (localEntry.Session is not null ||
                     string.Equals(_context.Workspace.ActiveGatewayId, WorkspaceConnectViewModel.LocalProfileId, StringComparison.Ordinal)))
                {
                    await _context.Workspace.DisconnectAsync(WorkspaceConnectViewModel.LocalProfileId).ConfigureAwait(false);
                    await _context.Workspace.ConnectAsync(WorkspaceConnectViewModel.LocalProfileId).ConfigureAwait(false);
                }
            }

            _context.Notifications.Notify(NotificationSeverity.Success, Tr.LocalGatewayRestarted);
        }
        catch (Exception ex)
        {
            await NotificationCenter.ReportLocalGatewayFailed(ex.Message).ConfigureAwait(false);
        }
    }

    // ---------- Command palette and shell actions ----------

    [ObservableProperty]
    private bool _isCommandPaletteOpen;

    /// <summary>Shortcut hint displayed on the title bar command palette trigger (e.g. Ctrl+K or ⌘K).</summary>
    public string CommandPaletteShortcutText => CommandPalette.PaletteShortcutText;

    /// <summary>Updates the platform command modifier used to format command palette shortcut hints.</summary>
    public void SetCommandModifiers(KeyModifiers commandModifiers)
    {
        CommandPalette.CommandModifiers = commandModifiers;
        OnPropertyChanged(nameof(CommandPaletteShortcutText));
    }

    public bool CanRefreshCurrentPage =>
        !IsModalOpen &&
        !IsPasswordChangeLocked &&
        CurrentPage is IRefreshable;

    [RelayCommand]
    public async Task RefreshCurrentPageAsync()
    {
        if (!CanRefreshCurrentPage || CurrentPage is not IRefreshable refreshable)
        {
            return;
        }

        await Task.WhenAll(RefreshHealthAsync(), refreshable.RefreshAsync()).ConfigureAwait(false);
    }

    [RelayCommand]
    public void OpenCommandPalette()
    {
        if (IsModalOpen || IsPasswordChangeLocked)
        {
            return;
        }

        IsPaneOverlayOpen = false;
        CommandPalette.PrepareOpen();
        IsCommandPaletteOpen = true;
    }

    [RelayCommand]
    public void CloseCommandPalette()
    {
        if (!IsCommandPaletteOpen)
        {
            return;
        }

        IsCommandPaletteOpen = false;
    }

    [RelayCommand]
    public void ToggleCommandPalette()
    {
        if (IsCommandPaletteOpen)
        {
            CloseCommandPalette();
        }
        else
        {
            OpenCommandPalette();
        }
    }

    [RelayCommand]
    public async Task ExecutePaletteItemAsync(PaletteCommandItemViewModel? item)
    {
        item ??= CommandPalette.SelectedItem;
        if (item is null || !item.IsAvailable)
        {
            return;
        }

        // Close the palette first so commands opening dialogs or rebuilding the shell on language
        // switches never contend with _modalGate or leave a half-open overlay behind.
        IsCommandPaletteOpen = false;
        await item.Definition.ExecuteAsync().ConfigureAwait(false);
    }

    /// <summary>Resolves the active gateway's OpenAI-compatible <c>/v1</c> HTTP endpoint URL.</summary>
    public string ResolveV1Address()
    {
        string? baseUrl = _trayStatus.BaseUrl;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            GatewayWorkspaceEntry? active = _context.ActiveGateway;
            baseUrl = active is not null
                ? PathResolutionRules.ResolveGatewayHttpBaseUrl(active.Profile, null, null)
                : Keys.GatewayBaseUrl;
        }

        return string.IsNullOrWhiteSpace(baseUrl)
            ? string.Empty
            : $"{baseUrl.TrimEnd('/')}/v1";
    }

    [RelayCommand]
    public async Task CopyV1AddressAsync()
    {
        string address = ResolveV1Address();
        if (string.IsNullOrWhiteSpace(address))
        {
            return;
        }

        await _context.SystemIntegration.CopyTextAsync(address).ConfigureAwait(false);
        _context.Notifications.Notify(NotificationSeverity.Info, Tr.V1AddressCopied, address);
    }

    public async Task RotateNextAccountAsync()
    {
        AcpSessionClient? session = _context.ActiveSession;
        if (session is null || IsPasswordChangeLocked)
        {
            return;
        }

        try
        {
            RotationDto rotation = await session.RotateNextAsync().ConfigureAwait(false);
            await Task.WhenAll(RefreshHealthAsync(), Accounts.RefreshAsync()).ConfigureAwait(false);
            string detail = !string.IsNullOrWhiteSpace(rotation.PreferredAccountId)
                ? rotation.PreferredAccountId
                : string.Empty;
            _context.Notifications.Notify(NotificationSeverity.Success, Tr.SwitchedToNextAccount, detail);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _context.Diagnostics.RecordException("operation", "command_failed", ex, ("command", "rotation.next"));
            _context.Notifications.Notify(NotificationSeverity.Error, Tr.CommandFailed, ex.Message);
        }
    }

    public async Task ReloadConfigAsync()
    {
        AcpSessionClient? session = _context.ActiveSession;
        if (session is null || IsPasswordChangeLocked)
        {
            return;
        }

        try
        {
            await session.ReloadConfigAsync().ConfigureAwait(false);
            await Task.WhenAll(Config.RefreshAsync(), RefreshHealthAsync()).ConfigureAwait(false);
            _context.Notifications.Notify(NotificationSeverity.Success, Tr.ConfigReloaded);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _context.Diagnostics.RecordException("operation", "command_failed", ex, ("command", "config.reload"));
            _context.Notifications.Notify(NotificationSeverity.Error, Tr.CommandFailed, ex.Message);
        }
    }

    // ---------- Startup orchestration ----------

    /// <summary>
    /// Runs first-run onboarding when no profiles exist and onboarding is incomplete, or restores and
    /// auto-connects saved gateways. Safe to call multiple times; only the first call executes.
    /// </summary>
    public Task RunStartupAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _startupStarted, 1, 0) != 0)
        {
            return _startupTask ?? Task.CompletedTask;
        }

        Task task = RunStartupCoreAsync(cancellationToken);
        _startupTask = task;
        return task;
    }

    private async Task RunStartupCoreAsync(CancellationToken cancellationToken)
    {
        if (!_context.WorkspaceState.OnboardingCompleted && _context.Workspace.GetGateways().Count == 0)
        {
            var onboarding = new OnboardingViewModel(this, ConfirmModal);
            await _context.Dialogs.ShowAsync(new DialogRequest(Tr.OnboardingTitle, string.Empty)
            {
                Content = onboarding,
                PrimaryText = Tr.StartAndConnect,
                CloseText = Tr.Skip,
                IsWide = true,
            }).ConfigureAwait(false);

            if (!onboarding.CompletedSetup)
            {
                _context.WorkspaceState.CompleteOnboarding();
                _context.Settings.Update(static settings => settings.WithLocalGatewayStartupMode(ClientSettingValues.StartupManual));
                return;
            }

            switch (onboarding.FollowUp)
            {
                case OnboardingFollowUp.ImportAccounts:
                    await NavigateToAsync(NavigationModule.Accounts).ConfigureAwait(false);
                    _context.Dispatcher.Post(() => Accounts.OpenImportCommand.Execute(null));
                    break;
                case OnboardingFollowUp.CreateKey:
                    await NavigateToAsync(NavigationModule.Keys).ConfigureAwait(false);
                    break;
            }

            return;
        }

        string? savedActiveId = _context.Workspace.ActiveGatewayId;
        string? firstConnectedId = null;

        string localStartupMode = _context.Settings.Current.ResolveLocalGatewayStartupMode();
        if (localStartupMode != ClientSettingValues.StartupManual &&
            _context.LocalGatewayHost is { IsSupported: true } host &&
            _context.Workspace.SupportsLocalGateways)
        {
            try
            {
                GatewayBootstrapResult? bootstrap = string.Equals(localStartupMode, ClientSettingValues.StartupAttachOnly, StringComparison.Ordinal)
                    ? await host.TryAttachAsync(cancellationToken).ConfigureAwait(false)
                    : await host.StartOrAttachAsync(cancellationToken).ConfigureAwait(false);
                if (bootstrap is not null)
                {
                    string effectiveDataDir = !string.IsNullOrWhiteSpace(bootstrap.DataDir)
                        ? bootstrap.DataDir
                        : PathResolutionRules.ResolveEffectiveDataDir(host.Paths.ConfigFile, host.Paths.DataDir);
                    SyncLocalProfileDataDir(effectiveDataDir);

                    await _context.Workspace.ConnectAsync(
                            WorkspaceConnectViewModel.LocalProfileId,
                            cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                    firstConnectedId ??= WorkspaceConnectViewModel.LocalProfileId;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                string message = ModuleViewModelBase.FormatException(ex);
                _context.Workspace.SetGatewayError(WorkspaceConnectViewModel.LocalProfileId, message);
                await NotificationCenter.ReportLocalGatewayFailed(message).ConfigureAwait(false);
            }
        }

        List<GatewayWorkspaceEntry> remoteAutoConnect = _context.Workspace.GetGateways()
            .Where(entry =>
                !string.Equals(entry.Profile.Id, WorkspaceConnectViewModel.LocalProfileId, StringComparison.Ordinal) &&
                entry.Profile.AutoConnect &&
                (entry.Profile.Kind != GatewayProfileKind.LocalIpc || _context.Workspace.SupportsLocalGateways))
            .ToList();

        if (remoteAutoConnect.Count > 0)
        {
            Task<string?>[] connectTasks = remoteAutoConnect.Select(async entry =>
            {
                try
                {
                    await _context.Workspace.ConnectAsync(entry.Profile.Id, cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                    return entry.Profile.Id;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // MultiGatewayWorkspace.ConnectAsync already records LastError on the entry.
                    return null;
                }
            }).ToArray();

            string?[] connectedIds;
            try
            {
                connectedIds = await Task.WhenAll(connectTasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            firstConnectedId ??= connectedIds.FirstOrDefault(static id => id is not null);
        }

        string? targetActiveId = savedActiveId is not null && _context.Workspace.GetGateway(savedActiveId) is not null
            ? savedActiveId
            : firstConnectedId ?? _context.Workspace.ActiveGatewayId;

        if (targetActiveId is not null &&
            !string.Equals(_context.Workspace.ActiveGatewayId, targetActiveId, StringComparison.Ordinal))
        {
            _context.Workspace.SetActiveGateway(targetActiveId);
        }

        GatewayWorkspaceEntry? active = _context.Workspace.GetActiveGateway();
        if (active?.Session is { State: AcpConnectionState.Connected } activeSession)
        {
            OnGatewayConnected(activeSession);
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
                _lockedSession = session;
                IsPasswordChangeLocked = true;
                ChangePassword.Configure(forced: true);
                CurrentPage = ChangePassword;
            });
            return;
        }

        _ = NavigateToAsync(NavigationModule.DashboardQueue);
    }

    private void OnPasswordChanged(bool wasForced)
    {
        if (_context.ActiveSession is { } session)
        {
            NotificationCenter.EnsureStandardTopicsSubscribed(session);
        }

        _ = RefreshHealthAsync();

        // Unlock before navigating, on the UI thread, so the lock does not turn the navigation back.
        _context.Dispatcher.Post(() =>
        {
            IsPasswordChangeLocked = false;
            _lockedSession = null;
            _ = NavigateToAsync(wasForced ? NavigationModule.DashboardQueue : NavigationModule.Config);
        });
    }

    /// <summary>
    /// Releases the forced password lock once its gateway is no longer the connected active one
    /// (disconnected, removed or switched away from) and goes back to the workspace.
    /// </summary>
    private void ReleasePasswordLockIfGatewayLeft()
    {
        if (!IsPasswordChangeLocked ||
            (_context.ActiveGateway?.Session is { State: AcpConnectionState.Connected } session &&
             ReferenceEquals(session, _lockedSession)))
        {
            return;
        }

        IsPasswordChangeLocked = false;
        _lockedSession = null;
        ChangePassword.Configure(forced: false);
        _ = NavigateToAsync(NavigationModule.WorkspaceConnect);
    }

    private void BindActiveSessionEvents(AcpSessionClient session)
    {
        if (ReferenceEquals(_boundSession, session))
        {
            return;
        }

        _activeEventSubscription?.Dispose();
        _boundSession = session;
        _activeEventSubscription = session.OnEvent("*", envelope => DispatchAcpEvent(session, envelope));

        _ = ClientNotificationCenter.SubscribeStandardTopicsSafeAsync(session);
    }

    private void DispatchAcpEvent(AcpSessionClient sourceSession, AcpEventPushEnvelope envelope)
    {
        if (!ReferenceEquals(_boundSession, sourceSession))
        {
            return;
        }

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
                _ = RefreshHealthAsync();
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

            case AcpTopics.DiagnosticsDebugLoggingChanged:
                Logs.HandleDebugLoggingChangedEvent(envelope, sourceSession);
                Diagnostics.HandleDebugLoggingChangedEvent(envelope, sourceSession);
                break;
        }
    }

    private static bool ChangesActiveRequests(AcpEventPushEnvelope envelope) =>
        envelope.Data is { ValueKind: JsonValueKind.Object } data &&
        data.TryGetProperty("phase", out JsonElement phase) &&
        phase.ValueKind == JsonValueKind.String &&
        phase.GetString() is "queued" or "finished" or "cancelled";

    // ---------- Language ----------

    /// <summary>
    /// Refreshes the texts computed in the old language after a language switch: the navigation labels,
    /// the gateway card and every page; then activates the current page again so its data is formatted
    /// anew. <see cref="Views.ShellHostView"/> calls it on the UI thread before it rebuilds the views.
    /// </summary>
    public void ApplyLanguage()
    {
        foreach (NavigationItemViewModel item in NavigationItems)
        {
            item.RefreshLabels();
        }

        MoreItem.RefreshLabels();
        RefreshGatewaySwitcher();
        UpdateHealth();
        LocalServiceStatusText = DescribeLocalService(_localServiceState);

        // Open notifications were written in the old language; the dialog buttons get their texts on opening.
        _context.Notifications.DismissAll();
        if (!IsModalOpen)
        {
            ModalConfirmText = Tr.Ok;
            ModalCancelText = Tr.Cancel;
        }

        foreach (ModuleViewModelBase page in Pages)
        {
            page.NotifyLanguageChanged();
        }

        CommandPalette.Refresh();
        OnPropertyChanged(nameof(CommandPaletteShortcutText));

        _ = CurrentPage.ActivateAsync();
    }

    private bool SyncLocalProfileDataDir(string effectiveDataDir)
    {
        if (string.IsNullOrWhiteSpace(effectiveDataDir))
        {
            return false;
        }

        GatewayWorkspaceEntry? existing = _context.Workspace.GetGateway(WorkspaceConnectViewModel.LocalProfileId);
        if (existing is null)
        {
            _context.Workspace.AddProfile(new GatewayProfile
            {
                Id = WorkspaceConnectViewModel.LocalProfileId,
                Name = Tr.DefaultLocalProfileName,
                Kind = GatewayProfileKind.LocalIpc,
                DataDir = effectiveDataDir,
                AutoConnect = true,
            });
            return true;
        }

        if (!string.Equals(existing.Profile.DataDir, effectiveDataDir, StringComparison.Ordinal))
        {
            _context.Workspace.UpdateProfile(existing.Profile with { DataDir = effectiveDataDir });
            return true;
        }

        return false;
    }

    private void OnVisibilityChanged(bool isVisible)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (!isVisible)
        {
            _healthTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            Logs.DebugLogging.SetPageVisible(false);
            Diagnostics.DebugLogging.SetPageVisible(false);
            if (ReferenceEquals(CurrentPage, Logs))
            {
                _ = Logs.SuspendTailForBackgroundAsync();
            }

            return;
        }

        _healthTimer.Change(HealthPollInterval, HealthPollInterval);
        _ = RefreshHealthAsync();
        if (ReferenceEquals(CurrentPage, Logs))
        {
            Logs.DebugLogging.SetPageVisible(true);
            _ = Logs.DebugLogging.RefreshAsync();
            _ = Logs.ResumeTailFromBackgroundAsync();
        }
        else if (ReferenceEquals(CurrentPage, Diagnostics))
        {
            Diagnostics.DebugLogging.SetPageVisible(true);
            _ = Diagnostics.DebugLogging.RefreshAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _context.Visibility.VisibilityChanged -= OnVisibilityChanged;
        _healthTimer.Dispose();
        _activeModalTcs?.TrySetResult(new ModalCompletion(DialogButton.None, string.Empty));
        if (_context.Dialogs is AvaloniaDialogService avaloniaDialogs)
        {
            avaloniaDialogs.AttachModalHost(null);
        }

        _context.Notifications.Changed -= OnNotificationsChanged;
        _connectionRecorder.Dispose();
        _activeEventSubscription?.Dispose();
        NotificationCenter.Dispose();
        Diagnostics.Dispose();
        await Logs.DisposeAsync().ConfigureAwait(false);
        await _context.Workspace.DisposeAsync().ConfigureAwait(false);
    }
}
