// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Client.Core.Abstractions;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Ais2Api.Client.UI.Services;

/// <summary>
/// Describes the client for the diagnostics bundle: system, runtime, language, display, memory and
/// connection state. Built from a fixed list of fields; never user, machine or gateway names, paths
/// or addresses.
/// </summary>
public static class ClientEnvironmentCollector
{
    public static string Collect(UiAppContext context, DateTimeOffset now)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("collected_at", now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            writer.WriteString("client_version", AppInfo.Version);
            writer.WriteString("os", RuntimeInformation.OSDescription);
            writer.WriteString("os_arch", RuntimeInformation.OSArchitecture.ToString());
            writer.WriteString("process_arch", RuntimeInformation.ProcessArchitecture.ToString());
            writer.WriteString("framework", RuntimeInformation.FrameworkDescription);
            writer.WriteBoolean("native_aot", !RuntimeFeature.IsDynamicCodeSupported);
            writer.WriteString("avalonia", ShortVersion(typeof(AvaloniaObject).Assembly.GetName().Version));
            writer.WriteString("ui_language", Locale.Current == ClientLanguage.En ? "en" : "zh-CN");
            writer.WriteString("language_setting", context.Settings.Current.Language);
            writer.WriteString("ui_culture", CultureInfo.CurrentUICulture.Name);
            WritePortable(writer, context);
            WriteDisplay(writer);
            WriteProcess(writer);
            WriteLocalGateway(writer, context.LocalGatewayHost);
            WriteConnection(writer, context.Workspace);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Major.minor.build, so a version is never mistaken for an IPv4 address by the redactor.</summary>
    private static string ShortVersion(Version? version) =>
        version is null ? "unknown" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

    private static void WritePortable(Utf8JsonWriter writer, UiAppContext context)
    {
        try
        {
            writer.WriteBoolean("portable", context.PlatformPaths.Resolve().IsPortable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException)
        {
            writer.WriteNull("portable");
        }
    }

    private static void WriteDisplay(Utf8JsonWriter writer)
    {
        TopLevel? topLevel = null;
        try
        {
            // UI objects are only read on the UI thread; elsewhere the display is left out.
            if (Dispatcher.UIThread.CheckAccess())
            {
                topLevel = Application.Current?.ApplicationLifetime switch
                {
                    IClassicDesktopStyleApplicationLifetime desktop => desktop.MainWindow,
                    ISingleViewApplicationLifetime single when single.MainView is { } view => TopLevel.GetTopLevel(view),
                    _ => null,
                };
            }
        }
        catch (InvalidOperationException)
        {
            topLevel = null;
        }

        if (topLevel is null)
        {
            writer.WriteNull("display");
            return;
        }

        writer.WriteStartObject("display");
        writer.WriteNumber("render_scaling", Math.Round(topLevel.RenderScaling, 2));
        writer.WriteNumber("width", Math.Round(topLevel.ClientSize.Width));
        writer.WriteNumber("height", Math.Round(topLevel.ClientSize.Height));
        writer.WriteEndObject();
    }

    private static void WriteProcess(Utf8JsonWriter writer)
    {
        writer.WriteStartObject("process");
        writer.WriteNumber("processor_count", Environment.ProcessorCount);
        writer.WriteNumber("working_set_mib", Math.Round(Environment.WorkingSet / 1048576.0, 1));
        writer.WriteNumber("gc_heap_mib", Math.Round(GC.GetTotalMemory(forceFullCollection: false) / 1048576.0, 1));
        try
        {
            using Process self = Process.GetCurrentProcess();
            writer.WriteNumber("uptime_s", Math.Round((DateTime.Now - self.StartTime).TotalSeconds));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            writer.WriteNull("uptime_s");
        }

        writer.WriteEndObject();
    }

    private static void WriteLocalGateway(Utf8JsonWriter writer, IGatewayProcessHost? host)
    {
        if (host is not { IsSupported: true })
        {
            writer.WriteNull("local_gateway");
            return;
        }

        GatewayHostState state = host.CurrentState;
        writer.WriteStartObject("local_gateway");
        writer.WriteBoolean("running", state.Running);
        writer.WriteBoolean("attached_external", state.AttachedExternal);
        writer.WriteBoolean("owned", state.OwnedProcessId is not null);
        writer.WriteEndObject();
    }

    private static void WriteConnection(Utf8JsonWriter writer, MultiGatewayWorkspace workspace)
    {
        GatewayWorkspaceEntry? active = workspace.GetActiveGateway();
        IReadOnlyList<GatewayWorkspaceEntry> gateways = workspace.GetGateways();
        writer.WriteStartObject("connection");
        writer.WriteNumber("local_profiles", gateways.Count(static g => g.Profile.Kind == GatewayProfileKind.LocalIpc));
        writer.WriteNumber("remote_profiles", gateways.Count(static g => g.Profile.Kind == GatewayProfileKind.RemoteWss));
        if (active is null)
        {
            writer.WriteNull("active_kind");
        }
        else
        {
            writer.WriteString("active_kind", KindName(active.Profile.Kind));
            writer.WriteString("active_state", StateName(active.ConnectionState));
            if (active.LastStatus?.Version is { Length: > 0 } version)
            {
                writer.WriteString("gateway_version", version);
            }
        }

        writer.WriteEndObject();
    }

    internal static string KindName(GatewayProfileKind kind) => kind == GatewayProfileKind.LocalIpc ? "local_ipc" : "remote_wss";

    internal static string StateName(AcpConnectionState state) => state.ToString().ToLowerInvariant();
}
