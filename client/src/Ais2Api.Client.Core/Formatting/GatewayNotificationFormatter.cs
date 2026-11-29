// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.Core.Formatting;

public readonly record struct GatewayNotificationContent(string Title, string Body);

/// <summary>
/// Pure formatter for Android foreground service persistent notification title and status text.
/// </summary>
public static class GatewayNotificationFormatter
{
    public const string DefaultTitle = "ais2api 本地网关";

    public static GatewayNotificationContent Format(
        string? localBaseUrl,
        bool isRunning,
        int activeRequests = 0,
        int queuedRequests = 0,
        string? activeAccountLabel = null)
    {
        if (!isRunning)
        {
            return new GatewayNotificationContent(DefaultTitle, "正在启动本地网关…");
        }

        string endpoint = NormalizeEndpoint(localBaseUrl);
        string statePart = (activeRequests, queuedRequests) switch
        {
            (> 0, > 0) => $"活跃生成 {activeRequests} · 排队 {queuedRequests}",
            (> 0, _) => $"活跃生成 {activeRequests}",
            (_, > 0) => $"排队 {queuedRequests}",
            _ => "就绪",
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
