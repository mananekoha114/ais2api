// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI;
using Ais2Api.Client.UI.ViewModels;
using Ais2Api.Client.UI.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Logging;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Ais2Api.Client.Shots;

/// <summary>
/// Configures the real application (App.axaml styles and resources) on the headless platform with
/// Skia rendering, so captured frames contain real pixels and system fonts.
/// </summary>
public static class ShotsApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Ais2ApiApp>()
            .UseSkia()
            .UseHarfBuzz()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
                ShouldRenderOnUIThread = true,
            });
}

internal static class Program
{
    public static int Main(string[] args)
    {
        ShotOptions options;
        try
        {
            options = ShotOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine();
            Console.Error.WriteLine(ShotOptions.Usage);
            return 2;
        }

        if (options.ShowHelp)
        {
            Console.WriteLine(ShotOptions.Usage);
            return 0;
        }

        using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(ShotsApp));
        return session.Dispatch(() => ShotRunner.RunAsync(options), CancellationToken.None).GetAwaiter().GetResult();
    }
}

internal static class ShotRunner
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(10);

    public static async Task<int> RunAsync(ShotOptions options)
    {
        Directory.CreateDirectory(options.OutputDirectory);
        var logSink = new ShotLogSink();
        Logger.Sink = logSink;
        try
        {
            if (options.IconSheet)
            {
                return await IconSheet.RenderAsync(options, logSink);
            }

            if (options.Gallery)
            {
                return await Gallery.RenderAsync(options, logSink);
            }

            await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
            var host = new ShotGatewayHost();
            UiAppContext context = ShotEnvironment.CreateContext(gateway.ClientTransport, host);
            await using var shell = new MainShellViewModel(context);

            // A second, disconnected profile makes the gateway switcher realistic.
            context.Workspace.AddProfile(new GatewayProfile
            {
                Id = "remote-demo",
                Name = "远程网关（演示）",
                Kind = GatewayProfileKind.RemoteWss,
                RemoteEndpoint = "wss://gateway.example.com/api/acp/v1",
                AutoConnect = false,
            });

            await host.StartOrAttachAsync();
            await shell.WorkspaceConnect.AttachLocalIpcAsync();
            if (shell.WorkspaceConnect.HasError)
            {
                Console.Error.WriteLine($"Connecting to the synthetic gateway failed: {shell.WorkspaceConnect.ErrorMessage}");
                return 1;
            }

            context.Theme.ApplyAccent(options.Accent);
            shell.Logs.IngestStreamChunk(gateway.BuildJournalChunk());
            await WaitIdleAsync(shell.DashboardQueue);
            context.Notifications.Dismiss();

            int written = 0;
            foreach (ShotPage page in options.Pages)
            {
                await shell.NavigateToAsync(page.Module);
                await WaitIdleAsync(shell.CurrentPage);
                if (shell.CurrentPage.HasError)
                {
                    Console.Error.WriteLine($"warning: page '{page.Name}' reported an error: {shell.CurrentPage.ErrorMessage}");
                }
                else
                {
                    context.Notifications.Dismiss();
                }

                foreach (string theme in options.Themes)
                {
                    Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                    foreach (ShotSize size in options.Sizes)
                    {
                        string path = Path.Combine(options.OutputDirectory, options.FileName(page, theme, size));
                        await CaptureAsync(shell, size, options.Scale, path);
                        Console.WriteLine(path);
                        written++;
                    }
                }
            }

            foreach (string method in gateway.UnhandledMethods)
            {
                Console.Error.WriteLine($"note: no synthetic data for RPC '{method}' (answered with an empty object)");
            }

            foreach (string message in logSink.Messages)
            {
                Console.Error.WriteLine($"avalonia: {message}");
            }

            Console.WriteLine($"{written} screenshot(s) written to {options.OutputDirectory}");
            return 0;
        }
        finally
        {
            Logger.Sink = null;
        }
    }

    private static Task CaptureAsync(MainShellViewModel shell, ShotSize size, double scale, string path) =>
        CaptureAsync(new MainShellView { DataContext = shell }, size, scale, path);

    internal static async Task CaptureAsync(Control content, ShotSize size, double scale, string path)
    {
        var window = new Window
        {
            Width = size.Width,
            Height = size.Height,
            Content = content,
        };
        window.Show();
        try
        {
            if (Math.Abs(scale - 1.0) > 0.001)
            {
                window.SetRenderScaling(scale);
            }

            await PumpAsync(SettleTime);
            using WriteableBitmap frame = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException($"Nothing was rendered for {path}.");
            frame.Save(path, PngBitmapEncoderOptions.Default);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task WaitIdleAsync(ModuleViewModelBase page)
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            await PumpAsync(TimeSpan.FromMilliseconds(50));
        }
        while (page.IsBusy && elapsed.Elapsed < LoadTimeout);

        await PumpAsync(TimeSpan.FromMilliseconds(100));
    }

    /// <summary>Runs dispatcher jobs and render ticks so bindings, layout and animations settle.</summary>
    internal static async Task PumpAsync(TimeSpan duration)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < duration)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(16);
        }

        Dispatcher.UIThread.RunJobs();
    }
}

/// <summary>Collects Avalonia warnings and errors (binding failures, missing resources) for the run summary.</summary>
internal sealed class ShotLogSink : ILogSink
{
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_messages)
            {
                return [.. _messages.Distinct(StringComparer.Ordinal)];
            }
        }
    }

    public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning;

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
        Log(level, area, source, messageTemplate, []);

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
    {
        if (!IsEnabled(level, area))
        {
            return;
        }

        string values = propertyValues.Length == 0 ? string.Empty : $" [{string.Join(" | ", propertyValues)}]";
        lock (_messages)
        {
            _messages.Add($"{level} {area} ({source?.GetType().Name ?? "-"}): {messageTemplate}{values}");
        }
    }
}
