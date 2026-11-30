// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.Core.Formatting;

public readonly record struct GatewayNotificationContent(string Title, string Body);

/// <summary>
/// Pure formatter for Android foreground service persistent notification title and status text.
/// </summary>
public static class GatewayNotificationFormatter
{
    public static string DefaultTitle => Locale.T("ais2api 本地网关", "ais2api local gateway");

    public static GatewayNotificationContent Format(
        string? localBaseUrl,
        bool isRunning,
        int activeRequests = 0,
        int queuedRequests = 0,
        string? activeAccountLabel = null)
    {
        if (!isRunning)
        {
            return new GatewayNotificationContent(DefaultTitle, Locale.T("正在启动本地网关…", "Starting the local gateway…"));
        }

        string endpoint = NormalizeEndpoint(localBaseUrl);
        string statePart = (activeRequests, queuedRequests) switch
        {
            (> 0, > 0) => Locale.T($"活跃生成 {activeRequests} · 排队 {queuedRequests}", $"Generating {activeRequests} · queued {queuedRequests}"),
            (> 0, _) => Locale.T($"活跃生成 {activeRequests}", $"Generating {activeRequests}"),
            (_, > 0) => Locale.T($"排队 {queuedRequests}", $"Queued {queuedRequests}"),
            _ => Locale.T("就绪", "Ready"),
        };

        string body = string.IsNullOrWhiteSpace(activeAccountLabel)
            ? $"{endpoint} · {statePart}"
            : $"{endpoint} · {statePart} · {activeAccountLabel.Trim()}";

        return new GatewayNotificationContent(DefaultTitle, body);
    }

    private static string NormalizeEndpoint(string? localBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(localBaseUrl))
        {
            return "127.0.0.1:18451";
        }

        string trimmed = localBaseUrl.Trim().TrimEnd('/');
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed["http://".Length..];
        }

        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed["https://".Length..];
        }

        return trimmed;
    }
}
