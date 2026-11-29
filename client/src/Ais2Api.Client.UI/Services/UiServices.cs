// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Themes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Ais2Api.Client.UI.Services;

public enum NavigationModule
{
    WorkspaceConnect,
    DashboardQueue,
    Accounts,
    Models,
    Keys,
    Stats,
    Logs,
    Config,
    Diagnostics,
    Settings,
    ChangePassword,
}

public enum NotificationSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

public enum ClientThemeMode
{
    System,
    Light,
    Dark,
}

/// <summary>Accent color choice: one of the WebUI presets, or the platform accent color.</summary>
public enum ClientAccent
{
    System,
    Blue,
    Teal,
    Purple,
    Plum,
    Slate,
}

public sealed record NotificationMessage(
    NotificationSeverity Severity,
    string Title,
    string Detail);

public interface IUiDispatcher
{
    void Post(Action action);
}

public interface INotificationService
{
    NotificationMessage? Current { get; }
    event Action<NotificationMessage?>? Changed;
    void Notify(NotificationSeverity severity, string title, string detail = "");
    void Dismiss();
}

public interface IThemeService
{
    ClientThemeMode CurrentMode { get; }

    ClientAccent CurrentAccent { get; }

    /// <summary>Whether the window may use the Mica backdrop where the platform supports it.</summary>
    bool BackdropEnabled { get; }

    /// <summary>Raised after the theme, accent or backdrop preference changes.</summary>
    event Action? Changed;

    void ApplyTheme(ClientThemeMode mode);

    void ApplyAccent(ClientAccent accent);

    void ApplyBackdrop(bool enabled);
}

public interface IDialogService
{
    Task<bool> ConfirmAsync(
        string title,
        string message,
        string confirmText = "确认",
        string cancelText = "取消");

    Task<string?> PromptAsync(
        string title,
        string message,
        string placeholder = "",
        bool isSecret = false,
        string confirmText = "确定");

    Task ShowInfoAsync(string title, string message);
}

/// <summary>
/// Reflection-free in-shell modal dialog host used when no desktop <see cref="Window"/>
/// is available (such as Android <see cref="ISingleViewApplicationLifetime"/>).
/// </summary>
public interface IShellModalHost
{
    Task<bool> ConfirmAsync(
        string title,
        string message,
        string confirmText = "确认",
        string cancelText = "取消");

    Task<string?> PromptAsync(
        string title,
        string message,
        string placeholder = "",
        bool isSecret = false,
        string confirmText = "确定");

    Task ShowInfoAsync(string title, string message);
}

public interface IFileTransferService
{
    Task<bool> SaveBytesAsync(
        string title,
        string suggestedFileName,
        string defaultExtension,
        byte[] content,
        CancellationToken cancellationToken = default);

    Task<string?> OpenTextFileAsync(
        string title,
        IReadOnlyList<string> extensions,
        CancellationToken cancellationToken = default);

    Task<byte[]?> OpenBinaryFileAsync(
        string title,
        IReadOnlyList<string> extensions,
        CancellationToken cancellationToken = default);
}

public sealed class InlineNotificationService : INotificationService
{
    public NotificationMessage? Current { get; private set; }
    public event Action<NotificationMessage?>? Changed;

    public void Notify(NotificationSeverity severity, string title, string detail = "")
    {
        Current = new NotificationMessage(severity, title, detail);
        Changed?.Invoke(Current);
    }

    public void Dismiss()
    {
        Current = null;
        Changed?.Invoke(null);
    }
}

public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public void Post(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}

/// <summary>
/// Applies theme, accent and backdrop preferences to the running <see cref="Application"/>. With
/// <see cref="ClientAccent.System"/> the accent follows the platform accent color and updates when
/// it changes.
/// </summary>
public sealed class AvaloniaThemeService : IThemeService
{
    private readonly ISystemAccentSource _systemAccent;
    private bool _followingSystemAccent;

    public AvaloniaThemeService(ISystemAccentSource? systemAccent = null) =>
        _systemAccent = systemAccent ?? new PlatformAccentSource();

    public ClientThemeMode CurrentMode { get; private set; } = ClientThemeMode.System;

    /// <summary>Matches the palette <see cref="Ais2ApiApp"/> applies at startup.</summary>
    public ClientAccent CurrentAccent { get; private set; } = ClientAccent.Blue;

    public bool BackdropEnabled { get; private set; } = true;

    public event Action? Changed;

    public void ApplyTheme(ClientThemeMode mode)
    {
        CurrentMode = mode;
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = mode switch
            {
                ClientThemeMode.Light => ThemeVariant.Light,
                ClientThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }

        Changed?.Invoke();
    }

    public void ApplyAccent(ClientAccent accent)
    {
        CurrentAccent = accent;
        FollowSystemAccent(accent == ClientAccent.System);
        if (Application.Current is { } app)
        {
            AccentResources.Apply(app.Resources, ResolvePalette(accent, _systemAccent.Accent));
        }

        Changed?.Invoke();
    }

    public void ApplyBackdrop(bool enabled)
    {
        BackdropEnabled = enabled;
        Changed?.Invoke();
    }

    /// <summary>Picks the palette for an accent choice; a missing system accent falls back to blue.</summary>
    public static AccentPalette ResolvePalette(ClientAccent accent, Color? systemAccent) =>
        accent != ClientAccent.System
            ? AccentPalette.ForPreset(accent)
            : systemAccent is { } color
                ? AccentPalette.FromSystemAccent(color)
                : AccentPalette.Blue;

    private void FollowSystemAccent(bool follow)
    {
        if (follow == _followingSystemAccent)
        {
            return;
        }

        _followingSystemAccent = follow;
        if (follow)
        {
            _systemAccent.Changed += OnSystemAccentChanged;
        }
        else
        {
            _systemAccent.Changed -= OnSystemAccentChanged;
        }
    }

    private void OnSystemAccentChanged() =>
        Dispatcher.UIThread.Post(() =>
        {
            if (CurrentAccent == ClientAccent.System && Application.Current is { } app)
            {
                AccentResources.Apply(app.Resources, ResolvePalette(ClientAccent.System, _systemAccent.Accent));
                Changed?.Invoke();
            }
        });
}

/// <summary>Records theme preferences without touching Avalonia, for headless runs and tests.</summary>
public sealed class InMemoryThemeService : IThemeService
{
    public ClientThemeMode CurrentMode { get; private set; } = ClientThemeMode.System;

    public ClientAccent CurrentAccent { get; private set; } = ClientAccent.Blue;

    public bool BackdropEnabled { get; private set; } = true;

    public event Action? Changed;

    public void ApplyTheme(ClientThemeMode mode)
    {
        CurrentMode = mode;
        Changed?.Invoke();
    }

    public void ApplyAccent(ClientAccent accent)
    {
        CurrentAccent = accent;
        Changed?.Invoke();
    }

    public void ApplyBackdrop(bool enabled)
    {
        BackdropEnabled = enabled;
        Changed?.Invoke();
    }
}

public sealed class AvaloniaDialogService : IDialogService
{
    private readonly Func<Window?> _ownerWindowProvider;
    private readonly Func<IShellModalHost?>? _modalHostProvider;
    private IShellModalHost? _attachedModalHost;

    public AvaloniaDialogService(
        Func<Window?>? ownerWindowProvider = null,
        Func<IShellModalHost?>? modalHostProvider = null)
    {
        _ownerWindowProvider = ownerWindowProvider ?? ResolveMainWindow;
        _modalHostProvider = modalHostProvider;
    }

    public void AttachModalHost(IShellModalHost? modalHost) => _attachedModalHost = modalHost;

    public async Task<bool> ConfirmAsync(
        string title,
        string message,
        string confirmText = "确认",
        string cancelText = "取消")
    {
        Window? owner = _ownerWindowProvider();
        if (owner is null)
        {
            IShellModalHost? modalHost = ResolveModalHost();
            return modalHost is not null
                && await modalHost.ConfirmAsync(title, message, confirmText, cancelText).ConfigureAwait(false);
        }

        bool confirmed = false;
        var confirmBtn = new Button { Content = confirmText, MinWidth = 88 };
        var cancelBtn = new Button { Content = cancelText, MinWidth = 88 };
        var dialog = BuildStandardDialog(title, message, null, confirmBtn, cancelBtn);

        confirmBtn.Click += (_, _) => { confirmed = true; dialog.Close(); };
        cancelBtn.Click += (_, _) => { confirmed = false; dialog.Close(); };

        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return confirmed;
    }

    public async Task<string?> PromptAsync(
        string title,
        string message,
        string placeholder = "",
        bool isSecret = false,
        string confirmText = "确定")
    {
        Window? owner = _ownerWindowProvider();
        if (owner is null)
        {
            IShellModalHost? modalHost = ResolveModalHost();
            return modalHost is not null
                ? await modalHost.PromptAsync(title, message, placeholder, isSecret, confirmText).ConfigureAwait(false)
                : null;
        }

        string? result = null;
        var input = new TextBox
        {
            PlaceholderText = placeholder,
            PasswordChar = isSecret ? '●' : '\0',
        };
        var confirmBtn = new Button { Content = confirmText, MinWidth = 88 };
        var cancelBtn = new Button { Content = "取消", MinWidth = 88 };
        var dialog = BuildStandardDialog(title, message, input, confirmBtn, cancelBtn);

        confirmBtn.Click += (_, _) => { result = input.Text ?? string.Empty; dialog.Close(); };
        cancelBtn.Click += (_, _) => { result = null; dialog.Close(); };

        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return result;
    }

    public async Task ShowInfoAsync(string title, string message)
    {
        Window? owner = _ownerWindowProvider();
        if (owner is null)
        {
            IShellModalHost? modalHost = ResolveModalHost();
            if (modalHost is not null)
            {
                await modalHost.ShowInfoAsync(title, message).ConfigureAwait(false);
            }

            return;
        }

        var okBtn = new Button { Content = "关闭", MinWidth = 88 };
        var dialog = BuildStandardDialog(title, message, null, okBtn, null);
        okBtn.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner).ConfigureAwait(true);
    }

    private IShellModalHost? ResolveModalHost()
    {
        if (_modalHostProvider?.Invoke() is IShellModalHost provided)
        {
            return provided;
        }

        if (_attachedModalHost is not null)
        {
            return _attachedModalHost;
        }

        if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime singleView &&
            singleView.MainView?.DataContext is IShellModalHost singleViewHost)
        {
            return singleViewHost;
        }

        return null;
    }

    private static Window BuildStandardDialog(
        string title,
        string message,
        Control? bodyInput,
        Button primaryBtn,
        Button? secondaryBtn)
    {
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        if (secondaryBtn is not null)
        {
            actions.Children.Add(secondaryBtn);
        }

        actions.Children.Add(primaryBtn);

        var root = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        root.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        if (bodyInput is not null)
        {
            root.Children.Add(bodyInput);
        }

        root.Children.Add(actions);

        return new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = root,
        };
    }

    private static Window? ResolveMainWindow() =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
}

public sealed class AvaloniaFileTransferService : IFileTransferService
{
    private readonly Func<TopLevel?> _topLevelProvider;

    public AvaloniaFileTransferService(Func<TopLevel?>? topLevelProvider = null)
    {
        _topLevelProvider = topLevelProvider ?? ResolveTopLevel;
    }

    public async Task<bool> SaveBytesAsync(
        string title,
        string suggestedFileName,
        string defaultExtension,
        byte[] content,
        CancellationToken cancellationToken = default)
    {
        IStorageProvider? storage = _topLevelProvider()?.StorageProvider;
        if (storage is null)
        {
            return false;
        }

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = defaultExtension,
        }).ConfigureAwait(true);

        if (file is null)
        {
            return false;
        }

        await using Stream stream = await file.OpenWriteAsync().ConfigureAwait(false);
        await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<string?> OpenTextFileAsync(
        string title,
        IReadOnlyList<string> extensions,
        CancellationToken cancellationToken = default)
    {
        byte[]? bytes = await OpenBinaryFileAsync(title, extensions, cancellationToken).ConfigureAwait(false);
        return bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes);
    }

    public async Task<byte[]?> OpenBinaryFileAsync(
        string title,
        IReadOnlyList<string> extensions,
        CancellationToken cancellationToken = default)
    {
        IStorageProvider? storage = _topLevelProvider()?.StorageProvider;
        if (storage is null)
        {
            return null;
        }

        var patterns = extensions.Select(e => e.StartsWith("*.", StringComparison.Ordinal) ? e : $"*.{e.TrimStart('.')}").ToList();
        FilePickerFileType? filter = null;
        if (patterns.Count > 0)
        {
            filter = OperatingSystem.IsAndroid()
                ? new FilePickerFileType(title) { Patterns = patterns, MimeTypes = ["*/*"] }
                : new FilePickerFileType(title) { Patterns = patterns };
        }

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = filter is not null ? [filter] : null,
        }).ConfigureAwait(true);

        if (files.Count == 0)
        {
            return null;
        }

        await using Stream stream = await files[0].OpenReadAsync().ConfigureAwait(false);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
        return ms.ToArray();
    }

    private static TopLevel? ResolveTopLevel()
    {
        return Application.Current?.ApplicationLifetime switch
        {
            IClassicDesktopStyleApplicationLifetime desktop => desktop.MainWindow,
            ISingleViewApplicationLifetime singleView => TopLevel.GetTopLevel(singleView.MainView),
            _ => null,
        };
    }
}
