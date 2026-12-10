// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.Core.Abstractions;

/// <summary>Severity hint for native OS notifications.</summary>
public enum SystemNotificationSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// Platform abstraction for tray host detection, auto-start registration, notifications,
/// and native filesystem/clipboard actions.
/// </summary>
public interface ISystemIntegration
{
    bool SupportsTray { get; }
    bool SupportsAutoStart { get; }
    bool SupportsBatteryOptimizationGuide => false;

    ValueTask<bool> GetAutoStartEnabledAsync(CancellationToken cancellationToken = default);
    ValueTask SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
    ValueTask SetAutoStartEnabledAsync(bool enabled, bool startMinimized, CancellationToken cancellationToken = default) =>
        SetAutoStartEnabledAsync(enabled, cancellationToken);
    ValueTask<bool> ShowNotificationAsync(string title, string message, CancellationToken cancellationToken = default);

    ValueTask<bool> ShowNotificationAsync(
        string title,
        string message,
        SystemNotificationSeverity severity,
        CancellationToken cancellationToken = default) =>
        ShowNotificationAsync(title, message, cancellationToken);
    ValueTask OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);
    ValueTask CopyTextAsync(string text, CancellationToken cancellationToken = default);

    ValueTask<bool> IsIgnoringBatteryOptimizationsAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(true);

    ValueTask RequestIgnoreBatteryOptimizationsAsync(CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;
}
