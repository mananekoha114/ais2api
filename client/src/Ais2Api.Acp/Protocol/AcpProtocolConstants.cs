// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Reflection;

namespace Ais2Api.Acp.Protocol;

/// <summary>
/// Wire constants for the ais2api Control Protocol (ACP) v2.
/// </summary>
public static class AcpProtocolConstants
{
    public const byte Magic0 = 0xA2;
    public const byte Magic1 = 0x41; // 'A'
    public const byte Version = 0x02;
    public const int HeaderSize = 12;
    public const uint MaxPayloadBytes = 8u * 1024u * 1024u; // 8 MiB
    public const int MaxPingPayloadBytes = 64;

    public const string DefaultClientName = "ais2api-avalonia";
    public static readonly string DefaultClientVersion = ReadAssemblyVersion(typeof(AcpProtocolConstants).Assembly);
    public const string WebSocketPath = "/api/acp/v1";
    public const string EndpointFileName = "acp.endpoint.json";
    public const string UnixSocketFileName = "acp.sock";
    public const string WindowsPipePrefix = @"\\.\pipe\";
    public const string WindowsAcpPipeNamePrefix = "ais2api-acp-";

    internal static string ReadAssemblyVersion(Assembly assembly)
    {
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(version))
        {
            version = assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        int plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? version[..plus] : version;
    }
}

/// <summary>
/// ACP v2 frame type byte values.
/// </summary>
public enum AcpFrameType : byte
{
    Hello = 0x01,
    HelloAck = 0x02,
    Auth = 0x03,
    AuthAck = 0x04,
    RpcRequest = 0x10,
    RpcResponse = 0x11,
    StreamChunk = 0x12,
    EventPush = 0x20,
    CancelStream = 0x30,
    Ping = 0xFE,
    Pong = 0xFF,
}

/// <summary>
/// Standard ACP v2 RPC method names.
/// </summary>
public static class AcpMethods
{
    // Core and authentication
    public const string DomainStatus = "domain.status";
    public const string DomainVersion = "domain.version";
    public const string DomainCapabilities = "domain.capabilities";
    public const string AuthChangePassword = "auth.change_password";
    public const string ServiceStop = "service.stop";

    // Accounts and rotation
    public const string AccountsList = "domain.accounts.list";
    public const string AccountsActive = "domain.accounts.active";
    public const string AccountsImport = "domain.accounts.import";
    public const string AccountsProbeImport = "domain.accounts.probe_import";
    public const string AccountsUpdate = "domain.accounts.update";
    public const string AccountsSelect = "domain.accounts.select";
    public const string AccountsReset = "domain.accounts.reset";
    public const string AccountsDelete = "domain.accounts.delete";
    public const string AccountsProbe = "domain.accounts.probe";
    public const string AccountsFingerprint = "domain.accounts.fingerprint";
    public const string AccountsFingerprintUpdate = "domain.accounts.fingerprint.update";
    public const string AccountsFingerprintRegenerate = "domain.accounts.fingerprint.regenerate";
    public const string AccountsBackendAll = "domain.accounts.backend.all";
    public const string RotationNext = "domain.rotation.next";
    public const string RotationClear = "domain.rotation.clear";

    // Models and async operations
    public const string ModelsCatalog = "domain.models.catalog";
    public const string ModelsDiscover = "domain.models.discover";
    public const string OperationsGet = "domain.operations.get";

    // API keys
    public const string KeysList = "domain.keys.list";
    public const string KeysCreate = "domain.keys.create";
    public const string KeysRename = "domain.keys.rename";
    public const string KeysRevoke = "domain.keys.revoke";

    // Usage, pricing, and quotas
    public const string UsageSummary = "domain.usage.summary";
    public const string UsageRequests = "domain.usage.requests";
    public const string UsageRequest = "domain.usage.request";
    public const string UsageTimeseries = "domain.usage.timeseries";
    public const string StatsReset = "domain.stats.reset";
    public const string PricingStatus = "domain.pricing.status";
    public const string PricingRefresh = "domain.pricing.refresh";
    public const string QuotasStatus = "domain.quotas.status";
    public const string QuotasRefresh = "domain.quotas.refresh";

    // Logs
    public const string LogsSources = "domain.logs.sources";
    public const string LogsRead = "domain.logs.read";
    public const string LogsTail = "logs.tail";

    // Config and diagnostics
    public const string ConfigGet = "domain.config.get";
    public const string ConfigValidate = "domain.config.validate";
    public const string ConfigPatch = "domain.config.patch";
    public const string ConfigReload = "domain.config.reload";
    public const string DiagnosticsSummary = "domain.diagnostics.summary";
    public const string DiagnosticsExport = "domain.diagnostics.export";
    public const string DiagnosticsDebugLogging = "domain.diagnostics.debug_logging";

    // Proxy pool
    public const string ProxiesStatus = "domain.proxies.status";
    public const string ProxiesCheck = "domain.proxies.check";

    // ACP-exclusive enhancements
    public const string EventsSubscribe = "events.subscribe";
    public const string EventsUnsubscribe = "events.unsubscribe";
    public const string QueueSnapshot = "queue.snapshot";
    public const string QueueCancel = "queue.cancel";
    public const string QueueDrain = "queue.drain";
    public const string VaultExport = "vault.export";
    public const string VaultImport = "vault.import";
    public const string BrowserRecycle = "browser.recycle";
}

/// <summary>
/// Supported ACP v2 event push topics.
/// </summary>
public static class AcpTopics
{
    public const string ServiceState = "service.state";
    public const string RequestLive = "request.live";
    public const string AccountState = "account.state";
    public const string OperationProgress = "operation.progress";
    public const string ConfigChanged = "config.changed";
    public const string DiagnosticsDebugLoggingChanged = "diagnostics.debug_logging.changed";
}
