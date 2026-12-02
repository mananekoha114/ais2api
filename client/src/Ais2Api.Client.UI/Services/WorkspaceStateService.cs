// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Workspace;

namespace Ais2Api.Client.UI.Services;

/// <summary>Tracks first-run onboarding completion and persists workspace profiles and active gateway selection.</summary>
public interface IWorkspaceStateService
{
    bool OnboardingCompleted { get; }
    void CompleteOnboarding();
    void SaveNow();
}

/// <summary>
/// Synchronizes a <see cref="MultiGatewayWorkspace"/> with <see cref="WorkspaceStore"/>.
/// Loads persisted profiles on creation (suppressing write-back during restore) and saves whenever
/// profiles are added, updated, removed, or the active gateway changes.
/// </summary>
public sealed class WorkspaceStateService : IWorkspaceStateService, IDisposable
{
    private readonly Lock _saveGate = new();
    private readonly WorkspaceStore? _store;
    private readonly MultiGatewayWorkspace? _workspace;
    private bool _onboardingCompleted;
    private bool _suppressWriteBack;
    private bool _disposed;

    private WorkspaceStateService(WorkspaceStore? store, MultiGatewayWorkspace? workspace, bool onboardingCompleted)
    {
        _store = store;
        _workspace = workspace;
        _onboardingCompleted = onboardingCompleted;
    }

    public bool OnboardingCompleted
    {
        get
        {
            lock (_saveGate)
            {
                return _onboardingCompleted;
            }
        }
    }

    /// <summary>Last persistence error, cleared when a subsequent save succeeds.</summary>
    public Exception? LastSaveError { get; private set; }

    public static WorkspaceStateService InMemory(bool onboardingCompleted = false) =>
        new(store: null, workspace: null, onboardingCompleted);

    /// <summary>Loads <paramref name="store"/> into <paramref name="workspace"/> and persists future workspace changes.</summary>
    public static WorkspaceStateService ForStore(WorkspaceStore store, MultiGatewayWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(workspace);

        WorkspaceDocument document = store.Load();
        var service = new WorkspaceStateService(store, workspace, document.OnboardingCompleted)
        {
            _suppressWriteBack = true,
        };

        try
        {
            workspace.LoadProfilesDocument(document.ToProfilesDocument());
        }
        finally
        {
            service._suppressWriteBack = false;
        }

        workspace.GatewayAdded += service.OnWorkspaceEntryChanged;
        workspace.GatewayRemoved += service.OnWorkspaceProfileRemoved;
        workspace.GatewayUpdated += service.OnWorkspaceEntryChanged;
        workspace.ActiveGatewayChanged += service.OnActiveGatewayChanged;
        return service;
    }

    public void CompleteOnboarding()
    {
        bool changed = false;
        lock (_saveGate)
        {
            if (!_onboardingCompleted)
            {
                _onboardingCompleted = true;
                changed = true;
            }
        }

        if (changed)
        {
            SaveNow();
        }
    }

    public void SaveNow()
    {
        if (_store is null || _workspace is null)
        {
            return;
        }

        lock (_saveGate)
        {
            if (_suppressWriteBack || _disposed)
            {
                return;
            }

            try
            {
                WorkspaceDocument snapshot = WorkspaceDocument.FromWorkspace(_workspace, _onboardingCompleted);
                _store.Save(snapshot);
                LastSaveError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                LastSaveError = ex;
            }
        }
    }

    public void Dispose()
    {
        lock (_saveGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        if (_workspace is not null)
        {
            _workspace.GatewayAdded -= OnWorkspaceEntryChanged;
            _workspace.GatewayRemoved -= OnWorkspaceProfileRemoved;
            _workspace.GatewayUpdated -= OnWorkspaceEntryChanged;
            _workspace.ActiveGatewayChanged -= OnActiveGatewayChanged;
        }
    }

    private void OnWorkspaceEntryChanged(GatewayWorkspaceEntry _) => SaveNow();
    private void OnWorkspaceProfileRemoved(string _) => SaveNow();
    private void OnActiveGatewayChanged(string? _) => SaveNow();
}
