// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Acp.Client;
using Ais2Api.Acp.Protocol;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Vault;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// Shared dependency container passed to all shell and module ViewModels.
/// </summary>
public sealed class UiAppContext
{
    private Func<IDisposable>? _intentionalLocalLifecycleFactory;

    public required MultiGatewayWorkspace Workspace { get; init; }
    public required ICredentialVault CredentialVault { get; init; }
    public required IPlatformPaths PlatformPaths { get; init; }
    public required ISystemIntegration SystemIntegration { get; init; }
    public required VaultSyncService VaultSync { get; init; }
    public required IDialogService Dialogs { get; init; }
    public required IFileTransferService Files { get; init; }
    public required IThemeService Theme { get; init; }
    public required INotificationService Notifications { get; init; }
    public required IUiDispatcher Dispatcher { get; init; }
    public IGatewayProcessHost? LocalGatewayHost { get; init; }

    /// <summary>The client's preferences; in memory unless the host passes the settings file's service.</summary>
    public IClientSettingsService Settings { get; init; } = ClientSettingsService.InMemory();

    /// <summary>Persisted workspace profiles and onboarding state; in memory unless the host passes a store-backed service.</summary>
    public IWorkspaceStateService WorkspaceState { get; init; } = WorkspaceStateService.InMemory();

    /// <summary>Clock for polling and timeouts; tests substitute a manual one.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Reports whether the main window or activity is visible in the foreground.</summary>
    public IClientVisibilitySource Visibility { get; init; } = AlwaysVisibleClientVisibility.Instance;

    /// <summary>The client's own event log for bug reports; drops events unless the host passes one.</summary>
    public IClientEventLog Diagnostics { get; init; } = ClientEventLog.Null;

    /// <summary>Optional Android hook notified when <c>AndroidWakeLockMode</c> changes while the service runs.</summary>
    public Action<string>? NotifyAndroidWakeLockModeChanged { get; init; }

    /// <summary>Raised when the user requests resetting the desktop window's saved bounds and centering it.</summary>
    public event Action? WindowPlacementResetRequested;

    public void RequestWindowPlacementReset() => WindowPlacementResetRequested?.Invoke();

    public AcpSessionClient? ActiveSession => Workspace.GetActiveGateway()?.Session;
    public GatewayWorkspaceEntry? ActiveGateway => Workspace.GetActiveGateway();

    internal void RegisterIntentionalLocalLifecycle(Func<IDisposable>? factory) =>
        Volatile.Write(ref _intentionalLocalLifecycleFactory, factory);

    /// <summary>
    /// Suppresses false local <c>ServiceDown</c> alerts during user-initiated local setup,
    /// restart, stop, or exit operations when a <see cref="ClientNotificationCenter"/> is active.
    /// </summary>
    public IDisposable BeginIntentionalLocalLifecycle() =>
        Volatile.Read(ref _intentionalLocalLifecycleFactory)?.Invoke() ?? NoOpDisposable.Instance;

    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }
}

/// <summary>Request to navigate to the logs page focused on a specific request or account.</summary>
public readonly record struct LogTraceNavigationRequest(string? RequestId = null, string? AccountId = null);

/// <summary>
/// Base class for all M3 module ViewModels with standardized busy/error handling and ACP error formatting.
/// </summary>
public abstract partial class ModuleViewModelBase : ObservableObject
{
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private readonly AsyncLocal<int> _reentrancyDepth = new();

    protected ModuleViewModelBase(UiAppContext context, NavigationModule module)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
        Module = module;
    }

    public UiAppContext Context { get; }
    public NavigationModule Module { get; }

    /// <summary>The page's name in the current language, also the title of its error notifications.</summary>
    public abstract string Title { get; }

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    public Exception? LastException { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Raised when the page asks the shell to show another page, for example from a "manage accounts" link.</summary>
    public event Action<NavigationModule>? NavigationRequested;

    /// <summary>Raised when the page asks the shell to jump to the logs page focused on a request or account.</summary>
    public event Action<LogTraceNavigationRequest>? LogTraceRequested;

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    [RelayCommand]
    private void RequestNavigation(NavigationModule module) => NavigationRequested?.Invoke(module);

    protected void RequestLogTrace(string? requestId = null, string? accountId = null) =>
        LogTraceRequested?.Invoke(new LogTraceNavigationRequest(requestId, accountId));

    /// <summary>
    /// Whether the page shows a sub page (a drill-in such as account details) that the title bar back
    /// button, the Android back key and the mouse back button leave. Raise a change with
    /// <see cref="NotifyCanGoBackChanged"/>.
    /// </summary>
    public virtual bool CanGoBack => false;

    /// <summary>Leaves the current sub page; only called while <see cref="CanGoBack"/> is true.</summary>
    public virtual void GoBack()
    {
    }

    protected void NotifyCanGoBackChanged() => OnPropertyChanged(nameof(CanGoBack));

    /// <summary>Leaves the current sub page, for the parent segment of a breadcrumb.</summary>
    [RelayCommand]
    private void NavigateBack()
    {
        if (CanGoBack)
        {
            GoBack();
        }
    }

    public virtual Task ActivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Called by the shell after the language changed, before it rebuilds the views and activates the
    /// current page again. Raises a change of every property, then lets the page rebuild texts it keeps.
    /// </summary>
    public void NotifyLanguageChanged()
    {
        OnLanguageChanged();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Rebuilds texts the page computed in the old language, such as option lists.</summary>
    protected virtual void OnLanguageChanged()
    {
    }

    public virtual Task DeactivateAsync() => Task.CompletedTask;

    protected AcpSessionClient? GetConnectedSession()
    {
        AcpSessionClient? session = Context.ActiveSession;
        return session is { State: AcpConnectionState.Connected } ? session : null;
    }

    protected async Task RunSafelyAsync(Func<Task> action, string? successTitle = null, string? successDetail = null)
    {
        bool isNested = _reentrancyDepth.Value > 0;
        if (!isNested)
        {
            await _operationLock.WaitAsync().ConfigureAwait(false);
        }

        _reentrancyDepth.Value++;
        if (!isNested)
        {
            LastException = null;
            Context.Dispatcher.Post(() =>
            {
                IsBusy = true;
                ErrorMessage = string.Empty;
            });
        }

        try
        {
            await action().ConfigureAwait(false);
            if (!string.IsNullOrEmpty(successTitle))
            {
                Context.Notifications.Notify(NotificationSeverity.Success, successTitle, successDetail ?? string.Empty);
            }
        }
        catch (OperationCanceledException)
        {
            // Quietly ignore user cancellations.
        }
        catch (Exception ex)
        {
            LastException = ex;
            string formatted = FormatException(ex);
            Context.Dispatcher.Post(() => ErrorMessage = formatted);
            Context.Diagnostics.RecordException("operation", "operation_failed", ex, ("page", Module));
            Context.Notifications.Notify(NotificationSeverity.Error, Title, formatted);
        }
        finally
        {
            _reentrancyDepth.Value--;
            if (!isNested)
            {
                Context.Dispatcher.Post(() => IsBusy = false);
                _operationLock.Release();
            }
        }
    }

    protected internal static string FormatException(Exception ex) => ex switch
    {
        AcpRpcException rpc => GatewayFormatters.DescribeError(rpc.Status, rpc.Code, rpc.Message),
        AcpAuthenticationException auth => GatewayFormatters.DescribeError(auth.Status, auth.Code, auth.Message),
        AcpException acp => GatewayFormatters.DescribeError(acp.Status, acp.Code, acp.Message),
        _ => ex.Message,
    };
}
