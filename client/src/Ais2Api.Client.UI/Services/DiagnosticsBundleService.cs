// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.ViewModels;

namespace Ais2Api.Client.UI.Services;

/// <summary>Where the gateway report came from.</summary>
public enum DiagnosticsReportSource
{
    None,

    /// <summary>The active connection (<c>domain.diagnostics.export</c>).</summary>
    Connection,

    /// <summary>The local gateway's command line (<c>ais2api diagnostics</c>), with no connection.</summary>
    LocalCli,
}

/// <summary>The end of one log: its lines and a manifest status (<c>ok</c>, <c>skipped:&lt;reason&gt;</c> or <c>error:&lt;code&gt;</c>).</summary>
public sealed record DiagnosticsLogExcerpt(string Status, IReadOnlyList<string> Lines, string? Error = null)
{
    public static DiagnosticsLogExcerpt Skipped(string reason) => new("skipped:" + reason, []);
}

/// <summary>Everything collected for one bundle, once, when the export dialog opens.</summary>
public sealed class DiagnosticsBundleMaterial
{
    public required DateTimeOffset CollectedAt { get; init; }

    /// <summary>The report as indented JSON; null when it was skipped or failed.</summary>
    public string? GatewayReportJson { get; init; }

    public JsonElement? GatewayReport { get; init; }

    public string GatewayReportStatus { get; init; } = "ok";

    /// <summary>Redacted error message when the report could not be collected.</summary>
    public string? GatewayReportError { get; init; }

    public DiagnosticsReportSource GatewayReportSource { get; init; }

    public DebugLoggingStateDto? DebugLogging { get; init; }

    public GatewayProfileKind? ActiveKind { get; init; }

    public AcpConnectionState? ActiveState { get; init; }

    public required DiagnosticsLogExcerpt ServiceLog { get; init; }

    public required DiagnosticsLogExcerpt BrowserLog { get; init; }

    public required string EnvironmentJson { get; init; }

    public required string SettingsJson { get; init; }

    public required string WorkspaceJson { get; init; }

    public required IReadOnlyList<string> EventLines { get; init; }

    public required IReadOnlyList<(string Name, string Text)> CrashReports { get; init; }

    /// <summary>The redactor for this bundle; it also knows the hosts of the saved remote gateways.</summary>
    public required DiagnosticsRedactor Redactor { get; init; }
}

/// <summary>
/// Collects the diagnostics bundle without needing a connection: the gateway report from the active
/// connection or the local gateway's command line, the ends of the gateway's logs, and the client's
/// own environment, settings, gateways, event records and crash reports. Builds the zip and the
/// summary for "Copy summary".
/// </summary>
public sealed class DiagnosticsBundleService
{
    public const string ReportPath = "gateway/report.json";
    public const string ServiceLogPath = "logs/service-stderr.log";
    public const string BrowserLogPath = "logs/camoufox-latest.log";
    public const string EventsPath = "client/events.jsonl";
    public const string CrashesPath = "client/crashes/";

    private const int KiB = 1024;
    private static readonly TimeSpan GatewayTimeout = TimeSpan.FromSeconds(30);

    private readonly UiAppContext _context;
    private readonly DiagnosticsRedactor _baseRedactor;

    // The base redactor plus the hosts of the saved remote gateways, set when collecting starts.
    private DiagnosticsRedactor _redactor;

    public DiagnosticsBundleService(UiAppContext context, DiagnosticsRedactor? redactor = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _baseRedactor = redactor ?? DiagnosticsRedactor.Default;
        _redactor = _baseRedactor;
    }

    public static string FileName(DateTimeOffset at) =>
        $"ais2api-diagnostics-{at.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.zip";

    /// <summary>
    /// Collects every part. A part that fails gets an error status instead of failing the whole
    /// bundle; only cancellation throws. Start it on the UI thread: the display size is read there.
    /// </summary>
    public async Task<DiagnosticsBundleMaterial> CollectAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = _context.Time.GetUtcNow();
        _redactor = _baseRedactor.WithHosts(RemoteHosts(_context.Workspace));
        string environment = ClientEnvironmentCollector.Collect(_context, now);
        string settings = SettingsJson(_context.Settings.Current);
        string workspace = WorkspaceJson(_context.Workspace);
        IReadOnlyList<string> events = _context.Diagnostics.ReadLines();
        IReadOnlyList<(string Name, string Text)> crashes = _context.Diagnostics.ReadCrashReports();

        GatewayWorkspaceEntry? active = _context.ActiveGateway;
        AcpSessionClient? session = active?.Session is { State: AcpConnectionState.Connected } connected ? connected : null;
        IGatewayProcessHost? host = active?.Profile.Kind != GatewayProfileKind.RemoteWss &&
                                    _context.LocalGatewayHost is { IsSupported: true } local
            ? local
            : null;
        string offlineReason = active?.Profile.Kind == GatewayProfileKind.RemoteWss ? "remote_not_connected" : "not_connected";

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(GatewayTimeout);

        Report report = await CollectReportAsync(session, host, offlineReason, timeout.Token, cancellationToken).ConfigureAwait(false);
        DebugLoggingStateDto? debugLogging =
            await CollectDebugLoggingAsync(session, report.Element, cancellationToken).ConfigureAwait(false);
        (DiagnosticsLogExcerpt service, DiagnosticsLogExcerpt browser) =
            await CollectLogsAsync(session, host, offlineReason, timeout.Token, cancellationToken).ConfigureAwait(false);

        return new DiagnosticsBundleMaterial
        {
            CollectedAt = now,
            GatewayReportJson = report.Json,
            GatewayReport = report.Element,
            GatewayReportStatus = report.Status,
            GatewayReportError = report.Error,
            GatewayReportSource = report.Source,
            DebugLogging = debugLogging,
            ActiveKind = active?.Profile.Kind,
            ActiveState = active?.ConnectionState,
            ServiceLog = service,
            BrowserLog = browser,
            EnvironmentJson = environment,
            SettingsJson = settings,
            WorkspaceJson = workspace,
            EventLines = events,
            CrashReports = crashes,
            Redactor = _redactor,
        };
    }

    /// <summary>The zip: summary, description, gateway report, client files and, when chosen, the log excerpts.</summary>
    public byte[] BuildZip(DiagnosticsBundleMaterial material, bool includeLogs, string? description)
    {
        ArgumentNullException.ThrowIfNull(material);
        var builder = new DiagnosticsBundleBuilder(material.Redactor, material.CollectedAt);
        builder.SetDebugLogging(material.DebugLogging);
        builder.AddText("summary.txt", BuildSummary(material, description), 16 * KiB);
        if (!string.IsNullOrWhiteSpace(description))
        {
            // The user's own words go in as written.
            builder.AddText("description.txt", description.Trim() + "\n", 16 * KiB, redact: false);
        }

        if (material.GatewayReportJson is { } report)
        {
            builder.AddJson(ReportPath, report, 1024 * KiB);
        }
        else
        {
            AddStatus(builder, ReportPath, material.GatewayReportStatus);
        }

        builder.AddJson("client/environment.json", material.EnvironmentJson, 64 * KiB);
        builder.AddJson("client/settings.json", material.SettingsJson, 16 * KiB);
        builder.AddJson("client/workspace.json", material.WorkspaceJson, 64 * KiB);
        if (material.EventLines.Count == 0)
        {
            builder.Skip(EventsPath, "empty");
        }
        else
        {
            builder.AddText(EventsPath, string.Join('\n', material.EventLines), 1024 * KiB);
        }

        if (material.CrashReports.Count == 0)
        {
            builder.Skip(CrashesPath, "empty");
        }

        foreach ((string name, string text) in material.CrashReports)
        {
            builder.AddText(CrashesPath + name, text, 64 * KiB);
        }

        AddLog(builder, ServiceLogPath, material.ServiceLog, includeLogs);
        AddLog(builder, BrowserLogPath, material.BrowserLog, includeLogs);
        return builder.Build(AppInfo.Version, GatewayVersion(material));
    }

    /// <summary>About ten lines for a chat message, in the UI language; the same text goes into <c>summary.txt</c>.</summary>
    public string BuildSummary(DiagnosticsBundleMaterial material, string? description)
    {
        ArgumentNullException.ThrowIfNull(material);
        var lines = new List<string>
        {
            Tr.SummaryTitle(material.CollectedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)),
            Tr.SummaryClient(ClientLine(material)),
        };

        if (material.GatewayReport is { } report)
        {
            lines.Add(Tr.SummaryGateway(GatewayLine(report)));
        }
        else
        {
            lines.Add(Tr.SummaryGatewayMissing(StatusText(material.GatewayReportStatus, material.GatewayReportError)));
        }

        lines.Add(material.ActiveKind is { } kind
            ? Tr.SummaryConnection(KindText(kind), GatewayConnectionDisplay.Text(material.ActiveState ?? AcpConnectionState.Disconnected))
            : Tr.SummaryNoGateway);

        if (material.GatewayReport is { } withAccounts && AccountCounts(withAccounts, material.CollectedAt) is { } counts)
        {
            lines.Add(Tr.SummaryAccounts(counts.Total, counts.Expired, counts.Cooling));
        }

        if (material.GatewayReport is { } withFailures)
        {
            lines.Add(Tr.SummaryGatewayFailures);
            List<string> failures = RecentFailures(withFailures);
            lines.AddRange(failures.Count == 0 ? [Tr.SummaryNone] : failures);
        }

        lines.Add(Tr.SummaryClientErrors);
        List<string> errors = RecentClientErrors(material.EventLines, material.Redactor);
        lines.AddRange(errors.Count == 0 ? [Tr.SummaryNone] : errors);

        if (!string.IsNullOrWhiteSpace(description))
        {
            lines.Add(Tr.SummaryDescription(material.Redactor.ScrubLine(description.Trim(), 200)));
        }

        return string.Join('\n', lines) + "\n";
    }

    /// <summary>What a manifest status means, for the dialog and the summary.</summary>
    public static string StatusText(string status, string? error = null)
    {
        if (status.StartsWith("error:", StringComparison.Ordinal))
        {
            return Tr.BundleCollectFailed(error ?? status["error:".Length..]);
        }

        return status switch
        {
            "skipped:not_connected" => Tr.BundleSkipNotConnected,
            "skipped:remote_not_connected" => Tr.BundleSkipRemoteNotConnected,
            "skipped:missing" => Tr.BundleSkipMissing,
            "skipped:empty" => Tr.BundleSkipEmpty,
            "skipped:too_large" or "skipped:size_limit" => Tr.BundleSkipTooLarge,
            _ => Tr.BundleCollected,
        };
    }

    private readonly record struct Report(string? Json, JsonElement? Element, string Status, string? Error, DiagnosticsReportSource Source);

    private async Task<Report> CollectReportAsync(
        AcpSessionClient? session,
        IGatewayProcessHost? host,
        string offlineReason,
        CancellationToken timeout,
        CancellationToken cancellationToken)
    {
        DiagnosticsReportSource source = session is not null ? DiagnosticsReportSource.Connection
            : host is not null ? DiagnosticsReportSource.LocalCli
            : DiagnosticsReportSource.None;
        if (source == DiagnosticsReportSource.None)
        {
            return new Report(null, null, "skipped:" + offlineReason, null, source);
        }

        try
        {
            JsonElement report = session is not null
                ? await session.ExportDiagnosticsAsync(timeout).ConfigureAwait(false)
                : await host!.DiagnosticsReportAsync(timeout).ConfigureAwait(false);
            if (report.ValueKind != JsonValueKind.Object)
            {
                return new Report(null, null, "error:invalid_report", null, source);
            }

            return new Report(Indent(report), report.Clone(), "ok", null, source);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _context.Diagnostics.RecordException("diagnostics", "bundle_report_failed", ex, ("source", source));
            return new Report(null, null, "error:" + ErrorCode(ex), _redactor.ScrubLine(ex.Message, 200), source);
        }
    }

    private static readonly TimeSpan DebugLoggingQueryTimeout = TimeSpan.FromSeconds(5);

    private static async Task<DebugLoggingStateDto?> CollectDebugLoggingAsync(
        AcpSessionClient? session,
        JsonElement? reportElement,
        CancellationToken cancellationToken)
    {
        if (reportElement is { ValueKind: JsonValueKind.Object } root &&
            root.TryGetProperty("debug_logging", out JsonElement dbg) &&
            dbg.ValueKind == JsonValueKind.Object)
        {
            try
            {
                DebugLoggingStateDto? fromReport = JsonSerializer.Deserialize(dbg, AcpJsonContext.Default.DebugLoggingStateDto);
                if (fromReport is not null)
                {
                    return fromReport;
                }
            }
            catch (JsonException)
            {
                // Fall back to direct query if the report payload is malformed.
            }
        }

        if (session is not null)
        {
            using var queryTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            queryTimeout.CancelAfter(DebugLoggingQueryTimeout);
            try
            {
                return await session.GetDebugLoggingAsync(queryTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Older gateways or slow/failed queries do not consume the shared log-collection budget.
            }
        }

        return null;
    }

    private async Task<(DiagnosticsLogExcerpt Service, DiagnosticsLogExcerpt Browser)> CollectLogsAsync(
        AcpSessionClient? session,
        IGatewayProcessHost? host,
        string offlineReason,
        CancellationToken timeout,
        CancellationToken cancellationToken)
    {
        if (session is not null)
        {
            try
            {
                LogSourcesResponse response = await session.GetLogSourcesAsync(timeout).ConfigureAwait(false);
                LogSourceDto? service = response.Sources.FirstOrDefault(static s => s.Id == "service");
                LogSourceDto? browser = response.Sources
                    .Where(static s => LogTailReader.IsBrowserLogName(s.Id))
                    .OrderByDescending(static s => s.Modified ?? 0)
                    .ThenByDescending(static s => s.Id, StringComparer.Ordinal)
                    .FirstOrDefault();
                return (await ReadRemoteAsync(session, service, nonJsonOnly: true, timeout, cancellationToken).ConfigureAwait(false),
                        await ReadRemoteAsync(session, browser, nonJsonOnly: false, timeout, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                var failed = new DiagnosticsLogExcerpt("error:" + ErrorCode(ex), [], _redactor.ScrubLine(ex.Message, 200));
                return (failed, failed);
            }
        }

        if (host is not null)
        {
            PlatformPaths paths = host.Paths;
            return (ReadLocal(paths.ServiceLogFile, nonJsonOnly: true),
                    LogTailReader.FindNewestBrowserLog(paths.DataDir) is { } browser
                        ? ReadLocal(browser, nonJsonOnly: false)
                        : DiagnosticsLogExcerpt.Skipped("missing"));
        }

        return (DiagnosticsLogExcerpt.Skipped(offlineReason), DiagnosticsLogExcerpt.Skipped(offlineReason));
    }

    private static DiagnosticsLogExcerpt ReadLocal(string path, bool nonJsonOnly) =>
        LogTailReader.ReadFile(path, LogTailReader.DefaultMaxLines, nonJsonOnly) is { } lines
            ? lines.Count == 0 ? DiagnosticsLogExcerpt.Skipped("empty") : new DiagnosticsLogExcerpt("ok", lines)
            : DiagnosticsLogExcerpt.Skipped("missing");

    /// <summary>Reads the last <see cref="LogTailReader.MaxTailBytes"/> of a gateway log through <c>logs.read</c>.</summary>
    private async Task<DiagnosticsLogExcerpt> ReadRemoteAsync(
        AcpSessionClient session,
        LogSourceDto? source,
        bool nonJsonOnly,
        CancellationToken timeout,
        CancellationToken cancellationToken)
    {
        if (source is null || source.Bytes == 0)
        {
            return DiagnosticsLogExcerpt.Skipped(source is null ? "missing" : "empty");
        }

        try
        {
            ulong start = source.Bytes > LogTailReader.MaxTailBytes ? source.Bytes - LogTailReader.MaxTailBytes : 0;
            string cursor = start.ToString(CultureInfo.InvariantCulture);
            using var buffer = new MemoryStream();
            // A chunk is at most 48 KiB; a log that grows while it is read stops at one extra chunk.
            for (int i = 0; i < 8 && buffer.Length < LogTailReader.MaxTailBytes; i++)
            {
                JsonElement element = await session.ReadLogsAsync(new LogsReadRequest { Source = source.Id, Cursor = cursor }, timeout)
                    .ConfigureAwait(false);
                RawLogPageDto? page = element.Deserialize(AcpJsonContext.Default.RawLogPageDto);
                if (page is null || !string.Equals(page.Encoding, "base64", StringComparison.Ordinal))
                {
                    return new DiagnosticsLogExcerpt("error:invalid_page", []);
                }

                buffer.Write(Convert.FromBase64String(page.Data));
                if (!page.HasMore || page.NextCursor == cursor)
                {
                    break;
                }

                cursor = page.NextCursor;
            }

            IReadOnlyList<string> lines = LogTailReader.SplitLines(buffer.ToArray(), start > 0, LogTailReader.DefaultMaxLines, nonJsonOnly);
            return lines.Count == 0 ? DiagnosticsLogExcerpt.Skipped("empty") : new DiagnosticsLogExcerpt("ok", lines);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new DiagnosticsLogExcerpt("error:" + ErrorCode(ex), [], _redactor.ScrubLine(ex.Message, 200));
        }
    }

    private static void AddLog(DiagnosticsBundleBuilder builder, string path, DiagnosticsLogExcerpt log, bool include)
    {
        if (!include)
        {
            builder.Skip(path, "not_selected");
        }
        else if (log.Status == "ok")
        {
            builder.AddText(path, string.Join('\n', log.Lines), 256 * KiB);
        }
        else
        {
            AddStatus(builder, path, log.Status);
        }
    }

    private static void AddStatus(DiagnosticsBundleBuilder builder, string path, string status)
    {
        int colon = status.IndexOf(':', StringComparison.Ordinal);
        string detail = colon < 0 ? status : status[(colon + 1)..];
        if (status.StartsWith("error:", StringComparison.Ordinal))
        {
            builder.Fail(path, detail);
        }
        else
        {
            builder.Skip(path, detail);
        }
    }

    private static string ErrorCode(Exception ex) => ex switch
    {
        AcpException acp when !string.IsNullOrEmpty(acp.Code) => acp.Code,
        OperationCanceledException or TimeoutException => "timeout",
        _ => "failed",
    };

    private static string Indent(JsonElement element)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private string SettingsJson(ClientSettings settings)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            // Every setting except the window position and raw local filesystem paths/secrets.
            writer.WriteStartObject();
            writer.WriteNumber("version", settings.Version);
            writer.WriteString("theme", settings.Theme);
            writer.WriteString("accent", settings.Accent);
            writer.WriteString("backdrop", settings.Backdrop);
            writer.WriteString("language", settings.Language);
            writer.WriteBoolean("close_to_tray", settings.CloseToTray);
            writer.WriteBoolean("auto_start_local_gateway", settings.AutoStartLocalGateway);
            writer.WriteString("local_gateway_startup_mode", settings.ResolveLocalGatewayStartupMode());
            writer.WriteBoolean("start_minimized", settings.StartMinimized);
            writer.WriteString("tray_left_click_action", ClientSettingValues.NormalizeTrayLeftClickAction(settings.TrayLeftClickAction));
            writer.WriteBoolean("has_local_gateway_executable_override", !string.IsNullOrWhiteSpace(settings.LocalGatewayExecutableOverride));
            writer.WriteBoolean("has_local_gateway_config_file_override", !string.IsNullOrWhiteSpace(settings.LocalGatewayConfigFileOverride));
            if (settings.LocalGatewayExtraEnv is { Count: > 0 } extraEnv)
            {
                writer.WriteStartObject("local_gateway_extra_env");
                foreach ((string key, string value) in extraEnv.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
                {
                    string safeValue = ClientSettingValues.IsSensitiveEnvKey(key)
                        ? "[REDACTED]"
                        : _redactor.ScrubLine(value, 128);
                    writer.WriteString(key, safeValue);
                }

                writer.WriteEndObject();
            }

            writer.WriteBoolean("reduced_motion", settings.ReducedMotion);
            writer.WriteBoolean("page_transitions_enabled", settings.PageTransitionsEnabled);
            writer.WriteBoolean("smooth_scroll_enabled", settings.SmoothScrollEnabled);
            writer.WriteNumber("smooth_scroll_speed", settings.SmoothScrollSpeed);
            writer.WriteBoolean("log_wrap_lines", settings.LogWrapLines);
            writer.WriteNumber("log_font_size", settings.LogFontSize);
            writer.WriteString("android_wake_lock_mode", ClientSettingValues.NormalizeWakeLockMode(settings.AndroidWakeLockMode));
            writer.WriteBoolean("pane_expanded", settings.PaneExpanded);
            writer.WriteStartObject("notifications");
            writer.WriteBoolean("muted", settings.Notifications.Muted);
            writer.WriteBoolean("quota_exhausted", settings.Notifications.QuotaExhausted);
            writer.WriteBoolean("account_invalid", settings.Notifications.AccountInvalid);
            writer.WriteBoolean("backend_switched", settings.Notifications.BackendSwitched);
            writer.WriteBoolean("service_down", settings.Notifications.ServiceDown);
            writer.WriteBoolean("local_gateway_failed", settings.Notifications.LocalGatewayFailed);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private string WorkspaceJson(MultiGatewayWorkspace workspace)
    {
        string? activeId = workspace.ActiveGatewayId;
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            // Kind, state and redacted error only: no names, addresses, data folders or credentials.
            writer.WriteStartObject();
            writer.WriteStartArray("gateways");
            foreach (GatewayWorkspaceEntry entry in workspace.GetGateways())
            {
                writer.WriteStartObject();
                writer.WriteString("kind", ClientEnvironmentCollector.KindName(entry.Profile.Kind));
                writer.WriteBoolean("active", string.Equals(entry.Profile.Id, activeId, StringComparison.Ordinal));
                writer.WriteBoolean("auto_connect", entry.Profile.AutoConnect);
                writer.WriteString("state", ClientEnvironmentCollector.StateName(entry.ConnectionState));
                if (entry.LastStatus?.Version is { Length: > 0 } version)
                {
                    writer.WriteString("gateway_version", _redactor.ScrubLine(version, 64));
                }

                if (!string.IsNullOrWhiteSpace(entry.LastError))
                {
                    writer.WriteString("last_error", _redactor.ScrubLine(entry.LastError));
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string? GatewayVersion(DiagnosticsBundleMaterial material) =>
        material.GatewayReport is { } report && Str(report, "version") is { } version ? version : null;

    private static string ClientLine(DiagnosticsBundleMaterial material)
    {
        var parts = new List<string> { AppInfo.Version };
        try
        {
            using JsonDocument environment = JsonDocument.Parse(material.EnvironmentJson);
            JsonElement root = environment.RootElement;
            AddIf(parts, Str(root, "os"));
            AddIf(parts, Str(root, "process_arch"));
            if (root.TryGetProperty("native_aot", out JsonElement aot) && aot.ValueKind == JsonValueKind.True)
            {
                parts.Add("NativeAOT");
            }
        }
        catch (JsonException)
        {
        }

        return string.Join(" · ", parts);
    }

    private static string GatewayLine(JsonElement report)
    {
        var parts = new List<string>();
        AddIf(parts, Str(report, "version"));
        AddIf(parts, Str(report, "platform"));
        if (report.TryGetProperty("service", out JsonElement service) && service.ValueKind == JsonValueKind.Object &&
            service.TryGetProperty("running", out JsonElement running))
        {
            parts.Add(running.ValueKind == JsonValueKind.True ? Tr.SummaryServiceRunning : Tr.SummaryServiceStopped);
        }

        if (report.TryGetProperty("runtime", out JsonElement runtime) && runtime.ValueKind == JsonValueKind.Object &&
            (Str(runtime, "default_account_backend") ?? Str(runtime, "browser_backend")) is { } backend)
        {
            parts.Add(Tr.SummaryBackend(backend));
        }

        return string.Join(" · ", parts);
    }

    private static (int Total, int Expired, int Cooling)? AccountCounts(JsonElement report, DateTimeOffset now)
    {
        if (!report.TryGetProperty("accounts", out JsonElement accounts) || accounts.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        long nowSeconds = now.ToUnixTimeSeconds();
        int total = 0, expired = 0, cooling = 0;
        foreach (JsonElement account in accounts.EnumerateArray())
        {
            total++;
            if (account.TryGetProperty("expired", out JsonElement e) && e.ValueKind == JsonValueKind.True)
            {
                expired++;
            }

            if (account.TryGetProperty("cooldowns", out JsonElement cooldowns) && cooldowns.ValueKind == JsonValueKind.Array &&
                cooldowns.EnumerateArray().Any(c => !c.TryGetProperty("until", out JsonElement until) ||
                                                     until.ValueKind != JsonValueKind.Number ||
                                                     until.GetDouble() > nowSeconds))
            {
                cooling++;
            }
        }

        return (total, expired, cooling);
    }

    private static List<string> RecentFailures(JsonElement report)
    {
        var lines = new List<string>();
        if (!report.TryGetProperty("recent", out JsonElement recent) || recent.ValueKind != JsonValueKind.Array)
        {
            return lines;
        }

        foreach (JsonElement failure in recent.EnumerateArray().Reverse().Take(3))
        {
            var parts = new List<string>();
            if (failure.TryGetProperty("timestamp", out JsonElement ts) && ts.ValueKind == JsonValueKind.Number)
            {
                parts.Add(DateTimeOffset.FromUnixTimeSeconds((long)ts.GetDouble()).UtcDateTime.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture));
            }

            foreach (string key in (string[])["event", "code", "kind", "status", "error", "reason", "model", "account"])
            {
                if (failure.TryGetProperty(key, out JsonElement value))
                {
                    AddIf(parts, value.ValueKind switch
                    {
                        JsonValueKind.String => value.GetString(),
                        JsonValueKind.Number => value.GetRawText(),
                        _ => null,
                    });
                }
            }

            lines.Add("- " + string.Join(' ', parts));
        }

        return lines;
    }

    private static List<string> RecentClientErrors(IReadOnlyList<string> events, DiagnosticsRedactor redactor)
    {
        var lines = new List<string>();
        for (int i = events.Count - 1; i >= 0 && lines.Count < 3; i--)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(events[i]);
                JsonElement root = document.RootElement;
                if (Str(root, "level") != "error")
                {
                    continue;
                }

                var parts = new List<string>();
                if (Str(root, "ts") is { Length: >= 16 } ts)
                {
                    parts.Add(ts[5..16].Replace('T', ' '));
                }

                AddIf(parts, Str(root, "event"));
                AddIf(parts, Str(root, "exception") is { } type ? type[(type.LastIndexOf('.') + 1)..] : null);
                AddIf(parts, Str(root, "message"));
                lines.Add(redactor.ScrubLine("- " + string.Join(' ', parts), 200));
            }
            catch (JsonException)
            {
            }
        }

        return lines;
    }

    private static IEnumerable<string?> RemoteHosts(MultiGatewayWorkspace workspace) =>
        workspace.GetGateways()
            .Where(static g => g.Profile.Kind == GatewayProfileKind.RemoteWss)
            .Select(static g => Uri.TryCreate(g.Profile.RemoteEndpoint, UriKind.Absolute, out Uri? uri) ? uri.Host : null);

    private static string KindText(GatewayProfileKind kind) =>
        kind == GatewayProfileKind.LocalIpc ? Tr.LocalGatewayIpc : Tr.RemoteGatewayWss;

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static void AddIf(List<string> parts, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            parts.Add(value);
        }
    }
}
