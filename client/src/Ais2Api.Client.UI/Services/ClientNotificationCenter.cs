// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.ViewModels;

namespace Ais2Api.Client.UI.Services;

/// <summary>
/// Reports whether the client's main window or activity is currently visible in the foreground.
/// Foreground alerts are displayed via in-app <see cref="INotificationService"/>; background alerts
/// are routed to <see cref="ISystemIntegration.ShowNotificationAsync"/> with automatic fallback.
/// </summary>
public interface IClientVisibilitySource
{
    bool IsVisibleInForeground { get; }

    /// <summary>Raised when <see cref="IsVisibleInForeground"/> flips between foreground (<see langword="true"/>) and background (<see langword="false"/>).</summary>
    event Action<bool>? VisibilityChanged;
}

/// <summary>Default visibility source used when no platform window/activity visibility tracker is attached.</summary>
public sealed class AlwaysVisibleClientVisibility : IClientVisibilitySource
{
    public static AlwaysVisibleClientVisibility Instance { get; } = new();

    public bool IsVisibleInForeground => true;

    public event Action<bool>? VisibilityChanged
    {
        add { }
        remove { }
    }
}

/// <summary>
/// Central alert router that observes all gateways in <see cref="MultiGatewayWorkspace"/> and the optional
/// <see cref="IGatewayProcessHost"/>, applies <see cref="Core.Settings.NotificationSettings"/> category toggles
/// and 5-minute deduplication via <see cref="UiAppContext.Time"/>, suppresses user-initiated lifecycle stops,
/// and dispatches alerts to either the in-app <see cref="INotificationService"/> or OS notifications.
/// </summary>
public sealed class ClientNotificationCenter : IDisposable
{
    /// <summary>Minimum interval before an identical alert key can fire again.</summary>
    public static readonly TimeSpan DeduplicationWindow = TimeSpan.FromMinutes(5);

    /// <summary>Brief post-scope grace window so asynchronous socket drops or child exits do not false-trigger.</summary>
    private static readonly TimeSpan IntentionalGraceWindow = TimeSpan.FromSeconds(5);

    private readonly UiAppContext _context;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, GatewayTracker> _trackers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastSent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SuppressionState> _gatewaySuppressions = new(StringComparer.Ordinal);
    private readonly SuppressionState _localLifecycleSuppression = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> _accountLabels = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _operationActions = new(StringComparer.Ordinal);

    private bool _lastLocalHostRunning;
    private int _disposed;

    public ClientNotificationCenter(UiAppContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        _context.Workspace.GatewayAdded += OnGatewayAddedOrStateChanged;
        _context.Workspace.GatewayRemoved += OnGatewayRemoved;
        _context.Workspace.GatewayStateChanged += OnGatewayAddedOrStateChanged;

        foreach (GatewayWorkspaceEntry entry in _context.Workspace.GetGateways())
        {
            ObserveGateway(entry);
        }

        if (_context.LocalGatewayHost is { } host)
        {
            _lastLocalHostRunning = host.CurrentState.Running;
            host.StateChanged += OnLocalHostStateChanged;
        }

        _context.RegisterIntentionalLocalLifecycle(BeginIntentionalLocalLifecycle);
    }

    /// <summary>
    /// Suppresses <see cref="NotificationCategory.ServiceDown"/> alerts for <paramref name="profileId"/>
    /// while the returned scope is active and for a short asynchronous teardown grace window afterward.
    /// </summary>
    public IDisposable BeginIntentionalGatewayStop(string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        lock (_gate)
        {
            if (!_gatewaySuppressions.TryGetValue(profileId, out SuppressionState? state))
            {
                state = new SuppressionState();
                _gatewaySuppressions[profileId] = state;
            }

            state.ActiveCount++;
        }

        return new ScopeGuard(() => EndIntentionalGatewayStop(profileId));
    }

    /// <summary>
    /// Suppresses <see cref="NotificationCategory.ServiceDown"/> alerts for the local gateway process host
    /// and local IPC gateway profiles during user-initiated stop, restart, setup, or client exit.
    /// </summary>
    public IDisposable BeginIntentionalLocalLifecycle()
    {
        lock (_gate)
        {
            _localLifecycleSuppression.ActiveCount++;
        }

        return new ScopeGuard(EndIntentionalLocalLifecycle);
    }

    /// <summary>
    /// Caches friendly account display labels (<see cref="AccountDto.Name"/> falling back to
    /// <see cref="AccountDto.Id"/>; never raw email addresses) for a gateway profile.
    /// </summary>
    public void UpdateAccountLabels(string profileId, IEnumerable<AccountDto>? accounts)
    {
        if (string.IsNullOrWhiteSpace(profileId) || accounts is null)
        {
            return;
        }

        ConcurrentDictionary<string, string> map = _accountLabels.GetOrAdd(
            profileId,
            static _ => new ConcurrentDictionary<string, string>(StringComparer.Ordinal));

        foreach (AccountDto account in accounts)
        {
            if (string.IsNullOrWhiteSpace(account.Id))
            {
                continue;
            }

            string label = !string.IsNullOrWhiteSpace(account.Name)
                ? account.Name.Trim()
                : account.Id.Trim();
            map[account.Id] = label;
        }
    }

    /// <summary>
    /// Ensures standard ACP push topics are subscribed on a connected, non-password-locked session
    /// (for example immediately after a forced password change completes).
    /// </summary>
    public void EnsureStandardTopicsSubscribed(AcpSessionClient session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (Volatile.Read(ref _disposed) != 0 ||
            session.State != AcpConnectionState.Connected ||
            session.PasswordChangeRequired)
        {
            return;
        }

        bool shouldSubscribe = false;
        lock (_gate)
        {
            foreach (GatewayTracker tracker in _trackers.Values)
            {
                if (ReferenceEquals(tracker.BoundSession, session) && !tracker.TopicsSubscribed)
                {
                    tracker.TopicsSubscribed = true;
                    shouldSubscribe = true;
                    break;
                }
            }
        }

        if (shouldSubscribe)
        {
            _ = SubscribeStandardTopicsSafeAsync(session);
        }
    }

    /// <summary>Routes a local gateway startup or restart failure through category toggles, deduplication, and visibility routing.</summary>
    public Task ReportLocalGatewayFailed(string? detail = null)
    {
        GatewayNotificationContent content = GatewayNotificationFormatter.FormatLocalGatewayFailed(detail);
        return DispatchAsync(
            NotificationCategory.LocalGatewayFailed,
            NotificationSeverity.Error,
            dedupKey: "local:start_failed",
            content);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _context.Workspace.GatewayAdded -= OnGatewayAddedOrStateChanged;
        _context.Workspace.GatewayRemoved -= OnGatewayRemoved;
        _context.Workspace.GatewayStateChanged -= OnGatewayAddedOrStateChanged;

        if (_context.LocalGatewayHost is { } host)
        {
            host.StateChanged -= OnLocalHostStateChanged;
        }

        _context.RegisterIntentionalLocalLifecycle(null);

        List<IDisposable> subscriptions = [];
        lock (_gate)
        {
            foreach (GatewayTracker tracker in _trackers.Values)
            {
                if (tracker.EventSubscription is not null)
                {
                    subscriptions.Add(tracker.EventSubscription);
                    tracker.EventSubscription = null;
                }
            }

            _trackers.Clear();
            _lastSent.Clear();
            _gatewaySuppressions.Clear();
        }

        foreach (IDisposable sub in subscriptions)
        {
            sub.Dispose();
        }

        _accountLabels.Clear();
        _operationActions.Clear();
    }

    private void EndIntentionalGatewayStop(string profileId)
    {
        DateTimeOffset graceUntil = _context.Time.GetUtcNow() + IntentionalGraceWindow;
        lock (_gate)
        {
            if (_gatewaySuppressions.TryGetValue(profileId, out SuppressionState? state))
            {
                state.ActiveCount = Math.Max(0, state.ActiveCount - 1);
                if (graceUntil > state.GraceUntil)
                {
                    state.GraceUntil = graceUntil;
                }
            }
        }
    }

    private void EndIntentionalLocalLifecycle()
    {
        DateTimeOffset graceUntil = _context.Time.GetUtcNow() + IntentionalGraceWindow;
        lock (_gate)
        {
            _localLifecycleSuppression.ActiveCount = Math.Max(0, _localLifecycleSuppression.ActiveCount - 1);
            if (graceUntil > _localLifecycleSuppression.GraceUntil)
            {
                _localLifecycleSuppression.GraceUntil = graceUntil;
            }
        }
    }

    private void OnGatewayAddedOrStateChanged(GatewayWorkspaceEntry entry)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        ObserveGateway(entry);
    }

    private void OnGatewayRemoved(string profileId)
    {
        IDisposable? oldSub = null;
        lock (_gate)
        {
            if (_trackers.Remove(profileId, out GatewayTracker? tracker))
            {
                oldSub = tracker.EventSubscription;
                tracker.EventSubscription = null;
            }

            _gatewaySuppressions.Remove(profileId);
        }

        oldSub?.Dispose();
        _accountLabels.TryRemove(profileId, out _);
    }

    private void ObserveGateway(GatewayWorkspaceEntry entry)
    {
        string profileId = entry.Profile.Id;
        AcpSessionClient? session = entry.Session;
        AcpConnectionState state = entry.ConnectionState;

        IDisposable? subscriptionToDispose = null;
        AcpSessionClient? sessionToSubscribe = null;
        bool emitServiceDown = false;
        bool isReconnecting = false;

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (!_trackers.TryGetValue(profileId, out GatewayTracker? tracker))
            {
                tracker = new GatewayTracker();
                _trackers[profileId] = tracker;
            }

            if (!ReferenceEquals(tracker.BoundSession, session))
            {
                subscriptionToDispose = tracker.EventSubscription;
                tracker.EventSubscription = null;
                tracker.BoundSession = session;
                tracker.WasConnected = false;
                tracker.TopicsSubscribed = false;

                if (session is not null)
                {
                    tracker.EventSubscription = session.OnEvent("*", envelope => HandleAcpEvent(profileId, session, envelope));
                }
            }

            if (session is null)
            {
                // Explicit DisconnectAsync or failed initial connect clears entry.Session.
                tracker.WasConnected = false;
                tracker.TopicsSubscribed = false;
            }
            else if (state == AcpConnectionState.Connected)
            {
                tracker.WasConnected = true;

                // Clear post-stop grace period once the gateway is cleanly connected again.
                if (_gatewaySuppressions.TryGetValue(profileId, out SuppressionState? gwSup) && gwSup.ActiveCount == 0)
                {
                    gwSup.GraceUntil = DateTimeOffset.MinValue;
                }

                if (!tracker.TopicsSubscribed && !session.PasswordChangeRequired)
                {
                    tracker.TopicsSubscribed = true;
                    sessionToSubscribe = session;
                }
            }
            else if (tracker.WasConnected &&
                     state is AcpConnectionState.Reconnecting or AcpConnectionState.Disconnected)
            {
                tracker.WasConnected = false;
                bool stillPresent = _context.Workspace.GetGateway(profileId) is not null;
                if (stillPresent && !IsGatewayStopSuppressedLocked(profileId, entry.Profile.Kind))
                {
                    emitServiceDown = true;
                    isReconnecting = state == AcpConnectionState.Reconnecting;
                }
            }
        }

        subscriptionToDispose?.Dispose();

        if (sessionToSubscribe is not null)
        {
            _ = SubscribeStandardTopicsSafeAsync(sessionToSubscribe);
        }

        if (emitServiceDown)
        {
            GatewayNotificationContent content = GatewayNotificationFormatter.FormatServiceDown(
                ResolveGatewayNameForNotification(profileId),
                reason: entry.LastError,
                isReconnecting: isReconnecting);
            NotificationSeverity severity = isReconnecting
                ? NotificationSeverity.Warning
                : NotificationSeverity.Error;
            _ = DispatchAsync(
                NotificationCategory.ServiceDown,
                severity,
                dedupKey: $"{profileId}:service_down",
                content);
        }
    }

    private void OnLocalHostStateChanged(GatewayHostState state)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        bool emitUnexpectedExit = false;
        lock (_gate)
        {
            bool wasRunning = _lastLocalHostRunning;
            _lastLocalHostRunning = state.Running;

            if (state.IntentionalStop)
            {
                DateTimeOffset graceUntil = _context.Time.GetUtcNow() + IntentionalGraceWindow;
                if (graceUntil > _localLifecycleSuppression.GraceUntil)
                {
                    _localLifecycleSuppression.GraceUntil = graceUntil;
                }
            }
            else if (state.Running)
            {
                if (_localLifecycleSuppression.ActiveCount == 0)
                {
                    _localLifecycleSuppression.GraceUntil = DateTimeOffset.MinValue;
                }
            }
            else if (wasRunning && !IsLocalLifecycleSuppressedLocked())
            {
                emitUnexpectedExit = true;
            }
        }

        if (!emitUnexpectedExit)
        {
            return;
        }

        GatewayWorkspaceEntry? localEntry = _context.Workspace
            .GetGateways()
            .FirstOrDefault(static g => g.Profile.Kind == GatewayProfileKind.LocalIpc);
        string profileId = localEntry?.Profile.Id ?? WorkspaceConnectViewModel.LocalProfileId;
        GatewayNotificationContent content = GatewayNotificationFormatter.FormatServiceDown(
            ResolveGatewayNameForNotification(localEntry?.Profile.Id),
            reason: null,
            isReconnecting: false);

        _ = DispatchAsync(
            NotificationCategory.ServiceDown,
            NotificationSeverity.Error,
            dedupKey: $"{profileId}:service_down",
            content);
    }

    private void HandleAcpEvent(string profileId, AcpSessionClient session, AcpEventPushEnvelope envelope)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            envelope.Data is not { ValueKind: JsonValueKind.Object } data)
        {
            return;
        }

        switch (envelope.Topic)
        {
            case AcpTopics.AccountState:
                HandleAccountStateEvent(profileId, data);
                break;

            case AcpTopics.ServiceState:
                HandleServiceStateEvent(profileId, data);
                break;

            case AcpTopics.OperationProgress:
                HandleOperationProgressEvent(profileId, session, data);
                break;
        }
    }

    private void HandleAccountStateEvent(string profileId, JsonElement data)
    {
        string? action = TryGetString(data, "action");
        string? accountId = TryGetString(data, "account_id") ?? TryGetString(data, "id");

        if (string.Equals(action, "cooldown", StringComparison.Ordinal))
        {
            string? kind = TryGetString(data, "kind");
            string? model = TryGetString(data, "model");
            if (string.Equals(kind, "rate_limit_day", StringComparison.Ordinal))
            {
                GatewayNotificationContent content = GatewayNotificationFormatter.FormatQuotaExhausted(
                    ResolveAccountLabel(profileId, accountId),
                    model,
                    ResolveGatewayNameForNotification(profileId));
                _ = DispatchAsync(
                    NotificationCategory.QuotaExhausted,
                    NotificationSeverity.Warning,
                    dedupKey: $"{profileId}:quota:{accountId}:{model}",
                    content);
            }
            else if (kind is "login_expired" or "auth" or "terms_required")
            {
                GatewayNotificationContent content = GatewayNotificationFormatter.FormatAccountInvalid(
                    ResolveAccountLabel(profileId, accountId),
                    kind,
                    ResolveGatewayNameForNotification(profileId));
                _ = DispatchAsync(
                    NotificationCategory.AccountInvalid,
                    NotificationSeverity.Error,
                    dedupKey: $"{profileId}:invalid:{accountId}:{kind}",
                    content);
            }
        }
        else if (string.Equals(action, "backend_switch", StringComparison.Ordinal))
        {
            string? fromBackend = TryGetString(data, "from_backend");
            string? toBackend = TryGetString(data, "to_backend");
            GatewayNotificationContent content = GatewayNotificationFormatter.FormatBackendSwitched(
                ResolveAccountLabel(profileId, accountId),
                fromBackend,
                toBackend,
                ResolveGatewayNameForNotification(profileId));
            _ = DispatchAsync(
                NotificationCategory.BackendSwitched,
                NotificationSeverity.Info,
                dedupKey: $"{profileId}:switch:{accountId}:{toBackend}",
                content);
        }
    }

    private void HandleServiceStateEvent(string profileId, JsonElement data)
    {
        if (!data.TryGetProperty("stopping", out JsonElement stoppingEl) ||
            stoppingEl.ValueKind != JsonValueKind.True)
        {
            return;
        }

        GatewayWorkspaceEntry? entry = _context.Workspace.GetGateway(profileId);
        bool suppressed;
        lock (_gate)
        {
            suppressed = IsGatewayStopSuppressedLocked(profileId, entry?.Profile.Kind);
        }

        if (suppressed)
        {
            return;
        }

        GatewayNotificationContent content = GatewayNotificationFormatter.FormatServiceDown(
            ResolveGatewayNameForNotification(profileId),
            reason: null,
            isReconnecting: false);
        _ = DispatchAsync(
            NotificationCategory.ServiceDown,
            NotificationSeverity.Error,
            dedupKey: $"{profileId}:service_down",
            content);
    }

    private void HandleOperationProgressEvent(string profileId, AcpSessionClient session, JsonElement data)
    {
        string? operationId = TryGetString(data, "operation_id");
        if (string.IsNullOrWhiteSpace(operationId))
        {
            return;
        }

        string? status = TryGetString(data, "status");
        string? action = TryGetString(data, "action");
        string opKey = $"{profileId}:{operationId}";

        if (!string.IsNullOrWhiteSpace(action))
        {
            if (_operationActions.Count > 128)
            {
                _operationActions.Clear();
            }

            _operationActions[opKey] = action;
        }

        if (status is not ("done" or "failed"))
        {
            return;
        }

        string? knownAction = _operationActions.TryRemove(opKey, out string? recorded)
            ? recorded
            : action;

        // Skip operations that are known not to be account probes (e.g. model discovery).
        if (string.Equals(knownAction, "models.list", StringComparison.Ordinal))
        {
            return;
        }

        _ = InspectProbeOperationAsync(profileId, session, operationId);
    }

    private async Task InspectProbeOperationAsync(string profileId, AcpSessionClient session, string operationId)
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || session.State != AcpConnectionState.Connected)
            {
                return;
            }

            OperationDto operation = await session.GetOperationAsync(operationId).ConfigureAwait(false);
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            // Multi-account probe results: { "accounts": [ { "account_id": "...", "error": { "status": 401, "code": "..." } } ] }
            if (operation.Result is { ValueKind: JsonValueKind.Object } result &&
                result.TryGetProperty("accounts", out JsonElement accountsEl) &&
                accountsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in accountsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object ||
                        !item.TryGetProperty("error", out JsonElement errEl) ||
                        errEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    string? code = TryGetString(errEl, "code");
                    int? httpStatus = TryGetInt(errEl, "status");
                    string? normalizedKind = NormalizeProbeInvalidKind(code, httpStatus);
                    if (normalizedKind is null)
                    {
                        continue;
                    }

                    string? accountId = TryGetString(item, "account_id");
                    GatewayNotificationContent content = GatewayNotificationFormatter.FormatAccountInvalid(
                        ResolveAccountLabel(profileId, accountId),
                        code ?? normalizedKind,
                        ResolveGatewayNameForNotification(profileId));
                    await DispatchAsync(
                        NotificationCategory.AccountInvalid,
                        NotificationSeverity.Error,
                        dedupKey: $"{profileId}:invalid:{accountId}:{normalizedKind}",
                        content).ConfigureAwait(false);
                }

                return;
            }

            // Single-account probe failure reported on operation.Error.
            if (string.Equals(operation.Status, "failed", StringComparison.Ordinal) &&
                operation.Error is { } error)
            {
                string? normalizedKind = NormalizeProbeInvalidKind(error.Code, error.Status);
                if (normalizedKind is null)
                {
                    return;
                }

                string? accountId = operation.Result is { ValueKind: JsonValueKind.Object } failedResult
                    ? TryGetString(failedResult, "account_id")
                    : null;
                GatewayNotificationContent content = GatewayNotificationFormatter.FormatAccountInvalid(
                    ResolveAccountLabel(profileId, accountId),
                    !string.IsNullOrWhiteSpace(error.Code) ? error.Code : normalizedKind,
                    ResolveGatewayNameForNotification(profileId));
                await DispatchAsync(
                    NotificationCategory.AccountInvalid,
                    NotificationSeverity.Error,
                    dedupKey: $"{profileId}:invalid:{accountId}:{normalizedKind}",
                    content).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort probe inspection; ignore transport/cancellation errors.
        }
    }

    private Task DispatchAsync(
        NotificationCategory category,
        NotificationSeverity severity,
        string dedupKey,
        GatewayNotificationContent content)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        if (!_context.Settings.Current.Notifications.IsEnabled(category))
        {
            return Task.CompletedTask;
        }

        DateTimeOffset now = _context.Time.GetUtcNow();
        lock (_gate)
        {
            if (_lastSent.TryGetValue(dedupKey, out DateTimeOffset last) &&
                now - last < DeduplicationWindow)
            {
                return Task.CompletedTask;
            }

            _lastSent[dedupKey] = now;
            if (_lastSent.Count > 128)
            {
                List<string> expired = [];
                foreach (KeyValuePair<string, DateTimeOffset> kv in _lastSent)
                {
                    if (now - kv.Value >= DeduplicationWindow)
                    {
                        expired.Add(kv.Key);
                    }
                }

                foreach (string key in expired)
                {
                    _lastSent.Remove(key);
                }
            }
        }

        if (_context.Visibility.IsVisibleInForeground)
        {
            _context.Notifications.Notify(severity, content.Title, content.Body);
            return Task.CompletedTask;
        }

        return DeliverSystemWithFallbackAsync(severity, content);
    }

    private async Task DeliverSystemWithFallbackAsync(
        NotificationSeverity severity,
        GatewayNotificationContent content)
    {
        bool delivered = false;
        SystemNotificationSeverity systemSeverity = severity switch
        {
            NotificationSeverity.Error => SystemNotificationSeverity.Error,
            NotificationSeverity.Warning => SystemNotificationSeverity.Warning,
            _ => SystemNotificationSeverity.Info,
        };
        try
        {
            delivered = await _context.SystemIntegration
                .ShowNotificationAsync(content.Title, content.Body, systemSeverity)
                .ConfigureAwait(false);
        }
        catch
        {
            delivered = false;
        }

        if (!delivered && Volatile.Read(ref _disposed) == 0)
        {
            _context.Notifications.Notify(severity, content.Title, content.Body);
        }
    }

    private bool IsGatewayStopSuppressedLocked(string profileId, GatewayProfileKind? kind)
    {
        DateTimeOffset now = _context.Time.GetUtcNow();
        if (_gatewaySuppressions.TryGetValue(profileId, out SuppressionState? state) &&
            (state.ActiveCount > 0 || now < state.GraceUntil))
        {
            return true;
        }

        if (kind == GatewayProfileKind.LocalIpc && IsLocalLifecycleSuppressedLocked(now))
        {
            return true;
        }

        return false;
    }

    private bool IsLocalLifecycleSuppressedLocked() =>
        IsLocalLifecycleSuppressedLocked(_context.Time.GetUtcNow());

    private bool IsLocalLifecycleSuppressedLocked(DateTimeOffset now) =>
        _localLifecycleSuppression.ActiveCount > 0 || now < _localLifecycleSuppression.GraceUntil;

    private string? ResolveAccountLabel(string profileId, string? accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return null;
        }

        if (_accountLabels.TryGetValue(profileId, out ConcurrentDictionary<string, string>? map) &&
            map.TryGetValue(accountId, out string? label) &&
            !string.IsNullOrWhiteSpace(label))
        {
            return label;
        }

        return accountId.Trim();
    }

    private string? ResolveGatewayNameForNotification(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return null;
        }

        IReadOnlyList<GatewayWorkspaceEntry> gateways = _context.Workspace.GetGateways();
        bool multiple = gateways.Count > 1;
        bool isNonActive = !string.Equals(_context.Workspace.ActiveGatewayId, profileId, StringComparison.Ordinal);
        if (!multiple && !isNonActive)
        {
            return null;
        }

        GatewayWorkspaceEntry? entry = _context.Workspace.GetGateway(profileId);
        return entry is null ? null : Tr.GatewayName(entry.Profile.Name);
    }

    private static string? NormalizeProbeInvalidKind(string? code, int? httpStatus)
    {
        string normalized = code?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized switch
        {
            "session_expired" or "missing_cookies" or "login_expired" => "login_expired",
            "terms_required" => "terms_required",
            "auth" or "401" => "auth",
            _ when httpStatus == 401 => "auth",
            _ => null,
        };
    }

    internal static async Task SubscribeStandardTopicsSafeAsync(AcpSessionClient session)
    {
        if (session.State != AcpConnectionState.Connected || session.PasswordChangeRequired)
        {
            return;
        }

        try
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
        catch
        {
            // Best-effort subscription for mocks or restricted default-password sessions.
            return;
        }

        try
        {
            // Subscribe optional newer topics separately so older gateways that reject unknown topics
            // with 400 invalid_topic still retain the 5 core topics in _subscribedTopics for reconnect.
            await session.SubscribeEventsAsync([AcpTopics.DiagnosticsDebugLoggingChanged]).ConfigureAwait(false);
        }
        catch
        {
            // Older gateways without diagnostics.debug_logging.changed simply stay quiet.
        }
    }

    private static string? TryGetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static int? TryGetInt(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int value)
            ? value
            : null;

    private sealed class GatewayTracker
    {
        public AcpSessionClient? BoundSession { get; set; }
        public IDisposable? EventSubscription { get; set; }
        public bool WasConnected { get; set; }
        public bool TopicsSubscribed { get; set; }
    }

    private sealed class SuppressionState
    {
        public int ActiveCount { get; set; }
        public DateTimeOffset GraceUntil { get; set; } = DateTimeOffset.MinValue;
    }

    private sealed class ScopeGuard(Action onDispose) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                onDispose();
            }
        }
    }
}
