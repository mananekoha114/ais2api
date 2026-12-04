// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.Core.Workspace;
using Ais2Api.Client.UI;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.Tests;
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

            int written = 0;
            foreach (ClientLanguage language in options.Languages)
            {
                // Each language gets a fresh gateway and shell, so demo data and kept texts start out in it.
                Locale.Set(language);
                if (options.Gallery)
                {
                    await Gallery.RenderAsync(options);
                    continue;
                }

                int pages = await RenderPagesAsync(options);
                if (pages < 0)
                {
                    return 1;
                }

                written += pages;
            }

            foreach (string message in logSink.Messages)
            {
                Console.Error.WriteLine($"avalonia: {message}");
            }

            if (!options.Gallery)
            {
                Console.WriteLine($"{written} screenshot(s) written to {options.OutputDirectory}");
            }

            return 0;
        }
        finally
        {
            Logger.Sink = null;
        }
    }

    /// <summary>Captures every selected page in the current language; returns the file count, or -1 on failure.</summary>
    private static async Task<int> RenderPagesAsync(ShotOptions options)
    {
        await using SyntheticGateway gateway = await SyntheticGateway.StartAsync();
        gateway.RestartRequired = true; // the keys and config pages show their restart banner
        var host = new ShotGatewayHost();
        UiAppContext context = ShotEnvironment.CreateContext(gateway.ClientTransport, host);
        await using var shell = new MainShellViewModel(context);

        // A second, disconnected profile makes the gateway switcher realistic.
        context.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-demo",
            Name = Locale.T("远程网关（演示）", "Remote gateway (demo)"),
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://gateway.example.com/api/acp/v1",
            AutoConnect = false,
        });

        // A third profile that failed to connect shows a card with its last error.
        context.Workspace.AddProfile(new GatewayProfile
        {
            Id = "remote-demo-2",
            Name = Locale.T("备用远程网关（演示）", "Standby remote gateway (demo)"),
            Kind = GatewayProfileKind.RemoteWss,
            RemoteEndpoint = "wss://standby.example.com/api/acp/v1",
            AutoConnect = false,
        });
        try
        {
            await context.Workspace.ConnectAsync("remote-demo-2");
        }
        catch (Exception)
        {
            // Expected: the card keeps the error.
        }

        await host.StartOrAttachAsync();
        await shell.WorkspaceConnect.AttachLocalIpcAsync();
        if (shell.WorkspaceConnect.HasError)
        {
            Console.Error.WriteLine($"Connecting to the synthetic gateway failed: {shell.WorkspaceConnect.ErrorMessage}");
            return -1;
        }

        context.Theme.ApplyAccent(options.Accent);
        shell.Logs.IngestStreamChunk(gateway.BuildJournalChunk());
        await WaitIdleAsync(shell.DashboardQueue);
        context.Notifications.DismissAll();

        int written = 0;
        foreach (ShotPage page in options.Pages)
        {
            // Page variants open the command palette, an accounts sub page, batch selection, or
            // a modal dialog, or lock the shell to the password page; start every page without them.
            shell.CloseCommandPalette();
            shell.CancelModal();
            shell.IsPasswordChangeLocked = false;
            shell.Accounts.ClearBatchSelectionCommand.Execute(null);
            shell.Accounts.DismissBatchFailureSummaryCommand.Execute(null);
            if (shell.Accounts.CanGoBack)
            {
                shell.Accounts.GoBack();
            }

            await PumpAsync(TimeSpan.FromMilliseconds(50));
            await shell.NavigateToAsync(page.Module);
            await WaitIdleAsync(shell.CurrentPage);
            if (page.Prepare is not null)
            {
                page.Prepare(shell);
                await WaitIdleAsync(shell.CurrentPage);
                await PumpAsync(TimeSpan.FromMilliseconds(300));
            }
            if (shell.CurrentPage.HasError)
            {
                Console.Error.WriteLine($"warning: page '{page.Name}' reported an error: {shell.CurrentPage.ErrorMessage}");
            }
            else
            {
                context.Notifications.DismissAll();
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
                    if (options.Overlays)
                    {
                        written += await CaptureOverlaysAsync(shell, context, options, page, theme, size);
                    }
                }
            }
        }

        foreach (string method in gateway.UnhandledMethods)
        {
            Console.Error.WriteLine($"note: no synthetic data for RPC '{method}' (answered with an empty object)");
        }

        return written;
    }

    /// <summary>
    /// Captures the page with sample InfoBars open, with a sample destructive dialog and, in the
    /// compact layout, with the navigation pane open over the content.
    /// </summary>
    private static async Task<int> CaptureOverlaysAsync(
        MainShellViewModel shell,
        UiAppContext context,
        ShotOptions options,
        ShotPage page,
        string theme,
        ShotSize size)
    {
        context.Notifications.DismissAll();
        context.Notifications.Notify(NotificationSeverity.Success, Locale.T("配置已保存", "Configuration saved"), Locale.T("新的监听地址会在重启后生效。", "The new listen address takes effect after a restart."));
        context.Notifications.Notify(NotificationSeverity.Warning, Locale.T("需要重启", "Restart required"), Locale.T("监听地址的修改要重启网关后才生效。", "The new listen address takes effect after the gateway restarts."));
        context.Notifications.Notify(NotificationSeverity.Error, Locale.T("连接失败", "Couldn't connect"), Locale.T("无法连接远程网关 wss://gateway.example.com。", "Couldn't reach the remote gateway wss://gateway.example.com."));
        string toasts = Path.Combine(options.OutputDirectory, options.FileName(page with { Name = page.Name + "-toasts" }, theme, size));
        await CaptureAsync(shell, size, options.Scale, toasts);
        Console.WriteLine(toasts);
        context.Notifications.DismissAll();

        // A page that is itself a dialog has no room for the sample one.
        if (shell.IsModalOpen)
        {
            return 1;
        }

        Task<DialogResult> dialog = context.Dialogs.ShowAsync(new DialogRequest(
            Locale.T("删除账号", "Delete account"),
            Locale.T("删除 demo-03 后，它的 Cookie 与指纹会一并移除，无法恢复。也可以只停用它。", "Deleting demo-03 also removes its cookies and fingerprint, and can't be undone. You can disable it instead."))
        {
            PrimaryText = Locale.T("删除", "Delete"),
            SecondaryText = Locale.T("仅停用", "Disable only"),
            IsDanger = true,
        });
        string dialogPath = Path.Combine(options.OutputDirectory, options.FileName(page with { Name = page.Name + "-dialog" }, theme, size));
        await CaptureAsync(shell, size, options.Scale, dialogPath);
        Console.WriteLine(dialogPath);
        shell.CancelModal();
        await dialog;

        if (MainShellViewModel.ResolveLayoutMode(size.Width) != ShellLayoutMode.Compact)
        {
            return 2;
        }

        // The compact pane opens over the content. Enter the compact layout first: a layout change
        // while the window appears would close the overlay again.
        shell.UpdateViewportWidth(size.Width);
        shell.TogglePane();
        string pane = Path.Combine(options.OutputDirectory, options.FileName(page with { Name = page.Name + "-pane" }, theme, size));
        await CaptureAsync(shell, size, options.Scale, pane);
        Console.WriteLine(pane);
        shell.ClosePaneOverlay();
        return 3;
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
