// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// Shared controller for the timed in-memory <c>debug_logging</c> bar displayed on both the Logs
/// and Diagnostics pages. Its 1-second countdown timer runs strictly while <see cref="IsActive"/>
/// is <see langword="true"/> and the hosting page is visible in the foreground, guaranteeing 0%
/// idle CPU when inactive, navigated away, hidden, disconnected, or disposed.
/// </summary>
public sealed partial class DebugLoggingControlViewModel : ObservableObject, IDisposable
{
    private const int MaxExpiryRetries = 3;
    private static readonly TimeSpan ExpiryRetryDelay = TimeSpan.FromSeconds(2);

    private readonly UiAppContext _context;
    private readonly Func<AcpSessionClient?> _getConnectedSession;
    private readonly object _stateLock = new();

    private ITimer? _countdownTimer;
    private ITimer? _expiryRetryTimer;
    private AcpSessionClient? _boundSession;
    private DebugLoggingStateDto? _state;
    private long _snapshotTimestamp;
    private long _snapshotRemainingSeconds;
    private long _stateVersion;
    private long _activeCommandToken;
    private long _nextExpiryRefreshToken;
    private long _activeExpiryRefreshToken;
    private int _expiryRetryAttempts;
    private bool _isPageVisible;
    private bool _disposed;

    public DebugLoggingControlViewModel(UiAppContext context, Func<AcpSessionClient?> getConnectedSession)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _getConnectedSession = getConnectedSession ?? throw new ArgumentNullException(nameof(getConnectedSession));

        _isPageVisible = _context.Visibility.IsVisibleInForeground;
        _boundSession = _getConnectedSession();

        _context.Workspace.ActiveGatewayChanged += OnWorkspaceChanged;
        _context.Workspace.GatewayStateChanged += OnWorkspaceGatewayStateChanged;

        IsConnected = _boundSession is not null;
        RebuildDisplayTexts();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusTone))]
    [NotifyPropertyChangedFor(nameof(CanDisable))]
    [NotifyCanExecuteChangedFor(nameof(DisableCommand))]
    private bool _isActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEnable))]
    [NotifyPropertyChangedFor(nameof(CanDisable))]
    [NotifyCanExecuteChangedFor(nameof(Enable5MinutesCommand))]
    [NotifyCanExecuteChangedFor(nameof(Enable10MinutesCommand))]
    [NotifyCanExecuteChangedFor(nameof(Enable30MinutesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisableCommand))]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEnable))]
    [NotifyPropertyChangedFor(nameof(CanDisable))]
    [NotifyCanExecuteChangedFor(nameof(Enable5MinutesCommand))]
    [NotifyCanExecuteChangedFor(nameof(Enable10MinutesCommand))]
    [NotifyCanExecuteChangedFor(nameof(Enable30MinutesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisableCommand))]
    private bool _isSupported = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEnable))]
    [NotifyPropertyChangedFor(nameof(CanDisable))]
    [NotifyCanExecuteChangedFor(nameof(Enable5MinutesCommand))]
    [NotifyCanExecuteChangedFor(nameof(Enable10MinutesCommand))]
    [NotifyCanExecuteChangedFor(nameof(Enable30MinutesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisableCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusTone))]
    private bool _isSyncUncertain;

    [ObservableProperty] private bool _hasState;
    [ObservableProperty] private long _remainingSeconds;
    [ObservableProperty] private string _countdownText = "00:00";
    [ObservableProperty] private string _statusBadgeText = Tr.DebugLoggingInactiveBadge;
    [ObservableProperty] private string _effectiveSummaryText = Tr.DebugLoggingNotConnected;
    [ObservableProperty] private string _effectiveLevel = string.Empty;
    [ObservableProperty] private string _configuredLevel = string.Empty;
    [ObservableProperty] private string _effectiveHttpAudit = string.Empty;
    [ObservableProperty] private string _configuredHttpAudit = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public SemanticTone StatusTone => IsActive || IsSyncUncertain ? SemanticTone.Caution : SemanticTone.Neutral;

    public bool CanEnable => IsConnected && IsSupported && !IsBusy;

    public bool CanDisable => IsConnected && IsSupported && !IsBusy && IsActive;

    internal long CurrentStateVersion
    {
        get
        {
            lock (_stateLock)
            {
                return _stateVersion;
            }
        }
    }

    internal bool IsCountdownTimerRunning
    {
        get
        {
            lock (_stateLock)
            {
                return _countdownTimer is not null;
            }
        }
    }

    public static string FormatCountdown(long seconds)
    {
        long clamped = Math.Max(0L, seconds);
        long hours = clamped / 3600;
        long minutes = (clamped % 3600) / 60;
        long secs = clamped % 60;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:D2}:{secs:D2}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes:D2}:{secs:D2}");
    }

    [RelayCommand(CanExecute = nameof(CanEnable))]
    public Task Enable5MinutesAsync() => EnableAsync(5);

    [RelayCommand(CanExecute = nameof(CanEnable))]
    public Task Enable10MinutesAsync() => EnableAsync(10);

    [RelayCommand(CanExecute = nameof(CanEnable))]
    public Task Enable30MinutesAsync() => EnableAsync(30);

    [RelayCommand(CanExecute = nameof(CanDisable))]
    public async Task DisableAsync()
    {
        AcpSessionClient? session = _getConnectedSession();
        if (session is null)
        {
            _context.Dispatcher.Post(() =>
            {
                if (_disposed || _getConnectedSession() is not null)
                {
                    return;
                }

                ResetForSession(null);
                ErrorMessage = Tr.NotConnectedToGateway;
            });
            return;
        }

        long cmdToken = Interlocked.Increment(ref _activeCommandToken);
        long requestVersion = BindSessionAndCaptureVersion(session, out bool switchedSession);
        if (requestVersion < 0)
        {
            return;
        }

        if (switchedSession)
        {
            StopAllTimers();
        }
        else
        {
            StopExpiryRetryTimer();
        }
        _context.Dispatcher.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (switchedSession)
            {
                ClearUiStateForSession(session);
            }

            IsBusy = true;
            ErrorMessage = null;
        });

        try
        {
            DebugLoggingStateDto state = await session
                .SetDebugLoggingAsync(new DebugLoggingRequest { Enabled = false })
                .ConfigureAwait(false);
            _context.Dispatcher.Post(() =>
            {
                if (_disposed || !ReferenceEquals(_getConnectedSession(), session))
                {
                    return;
                }

                if (MatchesSessionAndVersion(session, requestVersion))
                {
                    ApplyStateCore(state, session);
                }

                _context.Notifications.Notify(NotificationSeverity.Info, Tr.DebugLoggingDisabledNotice);
            });
        }
        catch (AcpRpcException ex) when (IsUnsupportedMethodError(ex))
        {
            _context.Dispatcher.Post(() => MarkUnsupportedOnUiThread(session));
        }
        catch (Exception ex)
        {
            string message = FormatOperationError(ex);
            _context.Dispatcher.Post(() =>
            {
                if (_disposed || !ReferenceEquals(_getConnectedSession(), session))
                {
                    return;
                }

                ErrorMessage = message;
                MarkUncertainIfZeroRemaining();
            });
        }
        finally
        {
            _context.Dispatcher.Post(() =>
            {
                if (!_disposed && Volatile.Read(ref _activeCommandToken) == cmdToken)
                {
                    IsBusy = false;
                }
            });
        }
    }

    public async Task EnableAsync(int durationMinutes)
    {
        AcpSessionClient? session = _getConnectedSession();
        if (session is null)
        {
            _context.Dispatcher.Post(() =>
            {
                if (_disposed || _getConnectedSession() is not null)
                {
                    return;
                }

                ResetForSession(null);
                ErrorMessage = Tr.NotConnectedToGateway;
            });
            return;
        }

        long cmdToken = Interlocked.Increment(ref _activeCommandToken);
        long requestVersion = BindSessionAndCaptureVersion(session, out bool switchedSession);
        if (requestVersion < 0)
        {
            return;
        }

        if (switchedSession)
        {
            StopAllTimers();
        }
        else
        {
            StopExpiryRetryTimer();
        }
        _context.Dispatcher.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (switchedSession)
            {
                ClearUiStateForSession(session);
            }

            IsBusy = true;
            ErrorMessage = null;
        });

        try
        {
            DebugLoggingStateDto state = await session
                .SetDebugLoggingAsync(new DebugLoggingRequest
                {
                    Enabled = true,
                    DurationMinutes = durationMinutes,
                })
                .ConfigureAwait(false);
            _context.Dispatcher.Post(() =>
            {
                if (_disposed || !ReferenceEquals(_getConnectedSession(), session))
                {
                    return;
                }

                if (MatchesSessionAndVersion(session, requestVersion))
                {
                    ApplyStateCore(state, session);
                }

                _context.Notifications.Notify(
                    NotificationSeverity.Info,
                    Tr.DebugLoggingEnabledNotice(durationMinutes));
            });
        }
        catch (AcpRpcException ex) when (IsUnsupportedMethodError(ex))
        {
            _context.Dispatcher.Post(() => MarkUnsupportedOnUiThread(session));
        }
        catch (Exception ex)
        {
            string message = FormatOperationError(ex);
            _context.Dispatcher.Post(() =>
            {
                if (_disposed || !ReferenceEquals(_getConnectedSession(), session))
                {
                    return;
                }

                ErrorMessage = message;
                MarkUncertainIfZeroRemaining();
            });
        }
        finally
        {
            _context.Dispatcher.Post(() =>
            {
                if (!_disposed && Volatile.Read(ref _activeCommandToken) == cmdToken)
                {
                    IsBusy = false;
                }
            });
        }
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default) =>
        RefreshCoreAsync(isExpirySync: false, expiryToken: 0, cancellationToken);

    private async Task RefreshCoreAsync(bool isExpirySync, long expiryToken, CancellationToken cancellationToken)
    {
        AcpSessionClient? session = _getConnectedSession();
        if (session is null)
        {
            _context.Dispatcher.Post(() =>
            {
                if (_disposed || _getConnectedSession() is not null)
                {
                    return;
                }

                ResetForSession(null);
            });
            return;
        }

        long requestVersion = BindSessionAndCaptureVersion(session, out bool switchedSession);
        if (requestVersion < 0)
        {
            return;
        }

        if (switchedSession)
        {
            StopAllTimers();
            _context.Dispatcher.Post(() => ClearUiStateForSession(session));
        }

        try
        {
            DebugLoggingStateDto state = await session.GetDebugLoggingAsync(cancellationToken).ConfigureAwait(false);
            _context.Dispatcher.Post(() =>
            {
                if (!MatchesSessionAndVersion(session, requestVersion))
                {
                    return;
                }

                if (isExpirySync && state.Active && state.RemainingSeconds <= 0)
                {
                    ApplyStateCore(state, session, preserveExpiryRetries: true);
                    ScheduleExpiryRetryOrMarkUncertain(session, expiryToken, errorMessage: null);
                    return;
                }

                ApplyStateCore(state, session);
            });
        }
        catch (AcpRpcException ex) when (IsUnsupportedMethodError(ex))
        {
            _context.Dispatcher.Post(() =>
            {
                if (!MatchesSession(session))
                {
                    return;
                }

                MarkUnsupportedOnUiThread(session);
            });
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            string message = FormatOperationError(ex);
            _context.Dispatcher.Post(() =>
            {
                if (!MatchesSessionAndVersion(session, requestVersion))
                {
                    return;
                }

                if (isExpirySync)
                {
                    ScheduleExpiryRetryOrMarkUncertain(session, expiryToken, message);
                    return;
                }

                IsConnected = _getConnectedSession() is not null;
                ErrorMessage = message;
                MarkUncertainIfZeroRemaining();
                RebuildDisplayTexts();
            });
        }
    }

    public void ApplyState(DebugLoggingStateDto? state) =>
        ApplyState(state, sourceSession: null, expectedVersion: null);

    public void ApplyState(DebugLoggingStateDto? state, AcpSessionClient? sourceSession, long? expectedVersion = null)
    {
        if (state is null || _disposed)
        {
            return;
        }

        if (sourceSession is not null && !ReferenceEquals(_getConnectedSession(), sourceSession))
        {
            return;
        }

        if (expectedVersion.HasValue)
        {
            lock (_stateLock)
            {
                if (_stateVersion != expectedVersion.Value ||
                    (sourceSession is not null && _boundSession is not null && !ReferenceEquals(_boundSession, sourceSession)))
                {
                    return;
                }
            }
        }

        ApplyStateCore(state, sourceSession ?? _getConnectedSession());
    }

    public void HandleEvent(AcpEventPushEnvelope envelope, AcpSessionClient? sourceSession = null)
    {
        if (!string.Equals(envelope.Topic, AcpTopics.DiagnosticsDebugLoggingChanged, StringComparison.Ordinal) ||
            envelope.Data is not { ValueKind: JsonValueKind.Object } data)
        {
            return;
        }

        try
        {
            DebugLoggingChangedEventDto? evt = JsonSerializer.Deserialize(data, AcpJsonContext.Default.DebugLoggingChangedEventDto);
            if (evt is null)
            {
                return;
            }

            DebugLoggingStateDto state = evt.ToState();
            _context.Dispatcher.Post(() =>
            {
                if (_disposed)
                {
                    return;
                }

                if (sourceSession is not null && !ReferenceEquals(_getConnectedSession(), sourceSession))
                {
                    return;
                }

                ApplyStateCore(state, sourceSession ?? _getConnectedSession());
            });
        }
        catch (JsonException)
        {
            // Ignore malformed event payloads.
        }
    }

    public void SetPageVisible(bool visible)
    {
        bool shouldTick;
        long updatedRemaining = 0;
        lock (_stateLock)
        {
            if (_isPageVisible == visible)
            {
                return;
            }

            _isPageVisible = visible;
            shouldTick = visible && !_disposed && _state is { Active: true };
            if (shouldTick)
            {
                updatedRemaining = ComputeRemainingSecondsLocked();
            }
        }

        if (!visible)
        {
            StopAllTimers();
            return;
        }

        if (shouldTick)
        {
            _context.Dispatcher.Post(() =>
            {
                if (_disposed)
                {
                    return;
                }

                RemainingSeconds = updatedRemaining;
                RebuildDisplayTexts();
            });
        }

        ReconcileCountdownTimer();
    }

    public void OnLanguageChanged() => RebuildDisplayTexts();

    public void ResetDisconnected() => ResetForSession(null);

    public void Dispose()
    {
        _context.Workspace.ActiveGatewayChanged -= OnWorkspaceChanged;
        _context.Workspace.GatewayStateChanged -= OnWorkspaceGatewayStateChanged;

        ITimer? countdownToDispose;
        ITimer? retryToDispose;
        lock (_stateLock)
        {
            _disposed = true;
            _stateVersion++;
            _activeExpiryRefreshToken = 0;
            countdownToDispose = _countdownTimer;
            _countdownTimer = null;
            retryToDispose = _expiryRetryTimer;
            _expiryRetryTimer = null;
        }

        countdownToDispose?.Dispose();
        retryToDispose?.Dispose();
    }

    private void ApplyStateCore(DebugLoggingStateDto state, AcpSessionClient? session, bool preserveExpiryRetries = false)
    {
        if (_disposed)
        {
            return;
        }

        if (!preserveExpiryRetries)
        {
            StopExpiryRetryTimer();
        }

        long nowTimestamp = _context.Time.GetTimestamp();
        long remaining = state.Active ? Math.Max(0L, state.RemainingSeconds) : 0L;

        lock (_stateLock)
        {
            if (session is not null)
            {
                _boundSession = session;
            }

            _state = state;
            _snapshotTimestamp = nowTimestamp;
            _snapshotRemainingSeconds = remaining;
            if (!preserveExpiryRetries)
            {
                _expiryRetryAttempts = 0;
                _activeExpiryRefreshToken = 0;
            }

            _stateVersion++;
        }

        IsConnected = _getConnectedSession() is not null;
        IsSupported = true;
        if (!preserveExpiryRetries)
        {
            IsSyncUncertain = false;
        }

        HasState = true;
        IsActive = state.Active;
        RemainingSeconds = remaining;
        EffectiveLevel = state.EffectiveLevel ?? string.Empty;
        ConfiguredLevel = state.ConfiguredLevel ?? string.Empty;
        EffectiveHttpAudit = state.EffectiveHttpAudit ?? string.Empty;
        ConfiguredHttpAudit = state.ConfiguredHttpAudit ?? string.Empty;
        ErrorMessage = null;

        RebuildDisplayTexts();
        ReconcileCountdownTimer();
    }

    private void ResetForSession(AcpSessionClient? session)
    {
        StopAllTimers();
        lock (_stateLock)
        {
            _boundSession = session;
            _state = null;
            _snapshotRemainingSeconds = 0;
            _expiryRetryAttempts = 0;
            _activeExpiryRefreshToken = 0;
            _stateVersion++;
        }

        ClearUiStateForSession(session);
    }

    private void ClearUiStateForSession(AcpSessionClient? session)
    {
        if (_disposed)
        {
            return;
        }

        IsConnected = session is not null;
        IsSupported = true;
        IsBusy = false;
        IsSyncUncertain = false;
        HasState = false;
        IsActive = false;
        RemainingSeconds = 0;
        EffectiveLevel = string.Empty;
        ConfiguredLevel = string.Empty;
        EffectiveHttpAudit = string.Empty;
        ConfiguredHttpAudit = string.Empty;
        ErrorMessage = null;
        RebuildDisplayTexts();
    }

    private long BindSessionAndCaptureVersion(AcpSessionClient session, out bool switchedSession)
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                switchedSession = false;
                return -1;
            }

            switchedSession = !ReferenceEquals(_boundSession, session);
            if (switchedSession)
            {
                _boundSession = session;
                _state = null;
                _snapshotRemainingSeconds = 0;
                _expiryRetryAttempts = 0;
                _activeExpiryRefreshToken = 0;
                _stateVersion++;
            }

            return _stateVersion;
        }
    }

    private void MarkUncertainIfZeroRemaining()
    {
        if (IsActive && RemainingSeconds <= 0 && !IsCountdownTimerRunning)
        {
            IsSyncUncertain = true;
            RebuildDisplayTexts();
        }
    }

    private void MarkUnsupportedOnUiThread(AcpSessionClient session)
    {
        if (_disposed || !ReferenceEquals(_getConnectedSession(), session))
        {
            return;
        }

        StopAllTimers();
        lock (_stateLock)
        {
            _boundSession = session;
            _state = null;
            _snapshotRemainingSeconds = 0;
            _expiryRetryAttempts = 0;
            _activeExpiryRefreshToken = 0;
            _stateVersion++;
        }

        IsConnected = true;
        IsSupported = false;
        IsSyncUncertain = false;
        HasState = false;
        IsActive = false;
        RemainingSeconds = 0;
        EffectiveLevel = string.Empty;
        ConfiguredLevel = string.Empty;
        EffectiveHttpAudit = string.Empty;
        ConfiguredHttpAudit = string.Empty;
        ErrorMessage = null;
        RebuildDisplayTexts();
    }

    private void OnWorkspaceChanged(string? _) => SyncWorkspaceConnection();

    private void OnWorkspaceGatewayStateChanged(GatewayWorkspaceEntry entry)
    {
        if (string.Equals(entry.Profile.Id, _context.Workspace.ActiveGatewayId, StringComparison.Ordinal))
        {
            SyncWorkspaceConnection();
        }
    }

    private void SyncWorkspaceConnection()
    {
        _context.Dispatcher.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            AcpSessionClient? current = _getConnectedSession();
            if (current is null)
            {
                ResetForSession(null);
                return;
            }

            bool sessionChanged;
            bool visible;
            lock (_stateLock)
            {
                sessionChanged = !ReferenceEquals(_boundSession, current);
                visible = _isPageVisible;
            }

            if (sessionChanged || !IsConnected)
            {
                ResetForSession(current);
                if (visible)
                {
                    _ = RefreshAsync();
                }
            }
        });
    }

    private bool MatchesSession(AcpSessionClient session)
    {
        lock (_stateLock)
        {
            return !_disposed &&
                   ReferenceEquals(_getConnectedSession(), session) &&
                   ReferenceEquals(_boundSession, session);
        }
    }

    private bool MatchesSessionAndVersion(AcpSessionClient session, long expectedVersion)
    {
        lock (_stateLock)
        {
            return !_disposed &&
                   ReferenceEquals(_getConnectedSession(), session) &&
                   ReferenceEquals(_boundSession, session) &&
                   _stateVersion == expectedVersion;
        }
    }

    private void ReconcileCountdownTimer()
    {
        ITimer? toDispose = null;
        lock (_stateLock)
        {
            bool shouldRun = !_disposed &&
                             _isPageVisible &&
                             _state is { Active: true } &&
                             ComputeRemainingSecondsLocked() > 0;
            if (shouldRun)
            {
                _countdownTimer ??= _context.Time.CreateTimer(
                    static state => ((DebugLoggingControlViewModel)state!).OnCountdownTick(),
                    this,
                    TimeSpan.FromSeconds(1),
                    TimeSpan.FromSeconds(1));
            }
            else
            {
                toDispose = _countdownTimer;
                _countdownTimer = null;
            }
        }

        toDispose?.Dispose();
    }

    private void StopAllTimers()
    {
        ITimer? countdownToDispose;
        ITimer? retryToDispose;
        lock (_stateLock)
        {
            countdownToDispose = _countdownTimer;
            _countdownTimer = null;
            retryToDispose = _expiryRetryTimer;
            _expiryRetryTimer = null;
        }

        countdownToDispose?.Dispose();
        retryToDispose?.Dispose();
    }

    private void StopExpiryRetryTimer()
    {
        ITimer? retryToDispose;
        lock (_stateLock)
        {
            retryToDispose = _expiryRetryTimer;
            _expiryRetryTimer = null;
        }

        retryToDispose?.Dispose();
    }

    private void ScheduleExpiryRetryOrMarkUncertain(AcpSessionClient session, long expiryToken, string? errorMessage)
    {
        ITimer? previousRetry = null;
        bool scheduled = false;

        lock (_stateLock)
        {
            if (_activeExpiryRefreshToken == expiryToken)
            {
                _activeExpiryRefreshToken = 0;
            }

            if (_disposed ||
                !_isPageVisible ||
                !ReferenceEquals(_boundSession, session) ||
                !ReferenceEquals(_getConnectedSession(), session))
            {
                return;
            }

            if (_expiryRetryAttempts < MaxExpiryRetries)
            {
                _expiryRetryAttempts++;
                previousRetry = _expiryRetryTimer;
                _expiryRetryTimer = _context.Time.CreateTimer(
                    static state => ((DebugLoggingControlViewModel)state!).OnExpiryRetryTick(),
                    this,
                    ExpiryRetryDelay,
                    Timeout.InfiniteTimeSpan);
                scheduled = true;
            }
        }

        previousRetry?.Dispose();

        if (!scheduled)
        {
            IsSyncUncertain = true;
            if (!string.IsNullOrEmpty(errorMessage))
            {
                ErrorMessage = errorMessage;
            }

            RebuildDisplayTexts();
        }
    }

    private void OnExpiryRetryTick()
    {
        ITimer? toDispose;
        long expiryToken = 0;
        lock (_stateLock)
        {
            toDispose = _expiryRetryTimer;
            _expiryRetryTimer = null;
            if (!_disposed &&
                _isPageVisible &&
                _activeExpiryRefreshToken == 0 &&
                _getConnectedSession() is not null)
            {
                expiryToken = ++_nextExpiryRefreshToken;
                _activeExpiryRefreshToken = expiryToken;
            }
        }

        toDispose?.Dispose();

        if (expiryToken != 0)
        {
            _ = RefreshAfterExpiryAsync(expiryToken);
        }
    }

    private void OnCountdownTick()
    {
        ITimer? toDispose = null;
        long remaining;
        long expiryToken = 0;

        lock (_stateLock)
        {
            if (_disposed || !_isPageVisible || _state is not { Active: true })
            {
                toDispose = _countdownTimer;
                _countdownTimer = null;
                remaining = 0;
            }
            else
            {
                remaining = ComputeRemainingSecondsLocked();
                if (remaining <= 0)
                {
                    toDispose = _countdownTimer;
                    _countdownTimer = null;
                    if (_activeExpiryRefreshToken == 0 && _getConnectedSession() is not null)
                    {
                        expiryToken = ++_nextExpiryRefreshToken;
                        _activeExpiryRefreshToken = expiryToken;
                    }
                }
            }
        }

        toDispose?.Dispose();

        _context.Dispatcher.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            RemainingSeconds = remaining;
            RebuildDisplayTexts();
        });

        if (expiryToken != 0)
        {
            _ = RefreshAfterExpiryAsync(expiryToken);
        }
    }

    private async Task RefreshAfterExpiryAsync(long expiryToken)
    {
        try
        {
            await RefreshCoreAsync(isExpirySync: true, expiryToken, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (_stateLock)
            {
                if (_activeExpiryRefreshToken == expiryToken)
                {
                    _activeExpiryRefreshToken = 0;
                }
            }
        }
    }

    private long ComputeRemainingSecondsLocked()
    {
        if (_state is not { Active: true })
        {
            return 0L;
        }

        TimeSpan elapsed = _context.Time.GetElapsedTime(_snapshotTimestamp);
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        return Math.Max(0L, _snapshotRemainingSeconds - (long)elapsed.TotalSeconds);
    }

    private void RebuildDisplayTexts()
    {
        CountdownText = FormatCountdown(RemainingSeconds);
        StatusBadgeText = IsSyncUncertain
            ? Tr.DebugLoggingUncertainBadge
            : IsActive
                ? Tr.DebugLoggingRemaining(CountdownText)
                : Tr.DebugLoggingInactiveBadge;

        if (HasState)
        {
            EffectiveSummaryText = Tr.DebugLoggingEffectiveSummary(
                EffectiveLevel,
                ConfiguredLevel,
                EffectiveHttpAudit,
                ConfiguredHttpAudit);
        }
        else if (!IsConnected)
        {
            EffectiveSummaryText = Tr.DebugLoggingNotConnected;
        }
        else
        {
            EffectiveSummaryText = Tr.DebugLoggingInactiveBadge;
        }
    }

    private static bool IsUnsupportedMethodError(AcpRpcException ex) =>
        string.Equals(ex.Code, "acp_method_not_found", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ex.Code, "unknown_method", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ex.Code, "method_not_found", StringComparison.OrdinalIgnoreCase);

    private static string FormatOperationError(Exception ex) =>
        ex is OperationCanceledException
            ? Tr.DebugLoggingTimeoutError
            : ModuleViewModelBase.FormatException(ex);
}
