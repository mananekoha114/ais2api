// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Themes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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

    /// <summary>Narrow layout page listing the pages without a bottom tab.</summary>
    More,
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
    string Detail)
{
    /// <summary>Identifies the message among equal ones; assigned by the notification service.</summary>
    public long Id { get; init; }

    /// <summary>Info and success messages close by themselves; warnings and errors wait for the user.</summary>
    public bool AutoDismiss => Severity is NotificationSeverity.Info or NotificationSeverity.Success;
}

public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>A module view model that supports an explicit user-triggered refresh (e.g. F5 / Ctrl+R).</summary>
public interface IRefreshable
{
    Task RefreshAsync();
}

/// <summary>
/// In-app notifications shown as a stack of InfoBars. Several can be open at once; the shell
/// mirrors <see cref="Active"/> whenever <see cref="Changed"/> fires, which may be on any thread.
/// </summary>
public interface INotificationService
{
    /// <summary>Open messages, oldest first.</summary>
    IReadOnlyList<NotificationMessage> Active { get; }

    event Action? Changed;

    NotificationMessage Notify(NotificationSeverity severity, string title, string detail = "");

    void Dismiss(NotificationMessage message);

    void DismissAll();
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

/// <summary>The button that closed a dialog. <see cref="None"/> covers the close button and Esc.</summary>
public enum DialogButton
{
    None,
    Primary,
    Secondary,
}

/// <summary>
/// A view model shown in a dialog under its message, turned into a view by <see cref="AotViewLocator"/>.
/// It takes over the primary button: whether it is enabled, its text, and what it does.
/// </summary>
public interface IDialogContent : INotifyPropertyChanged
{
    /// <summary>Whether the primary button is enabled.</summary>
    bool CanSubmit { get; }

    /// <summary>Text of the primary button; null keeps <see cref="DialogRequest.PrimaryText"/>.</summary>
    string? SubmitText { get; }

    /// <summary>Whether the close button and Esc may close the dialog (false while it is busy).</summary>
    bool CanClose { get; }

    /// <summary>Whether the close/skip button should be hidden dynamically (for example on a completion step).</summary>
    bool HideCloseButton => false;

    /// <summary>Runs for the primary button; true closes the dialog, false keeps it open (for example on an error).</summary>
    Task<bool> SubmitAsync();
}

/// <summary>A text field shown under the dialog message.</summary>
public sealed record DialogPrompt(string Placeholder = "", bool IsSecret = false, string InitialText = "");

/// <summary>
/// A ContentDialog request: title, message and up to three buttons. The close button (Esc) is
/// omitted when <see cref="CloseText"/> is null, as for information dialogs.
/// </summary>
public sealed record DialogRequest(string Title, string Message)
{
    public string PrimaryText { get; init; } = Tr.Ok;

    public string? SecondaryText { get; init; }

    public string? CloseText { get; init; } = Tr.Cancel;

    /// <summary>Styles the primary button as destructive (WebUI .btn.danger).</summary>
    public bool IsDanger { get; init; }

    public DialogPrompt? Prompt { get; init; }

    /// <summary>A form shown under the message; it decides when the primary button closes the dialog.</summary>
    public IDialogContent? Content { get; init; }

    /// <summary>540 DIPs wide instead of 440, for forms.</summary>
    public bool IsWide { get; init; }
}

public sealed record DialogResult(DialogButton Button, string? InputText = null)
{
    public static DialogResult None { get; } = new(DialogButton.None);
}

public interface IDialogService
{
    Task<DialogResult> ShowAsync(DialogRequest request);

    /// <summary>Asks a yes or no question; the buttons default to Confirm and Cancel.</summary>
    Task<bool> ConfirmAsync(
        string title,
        string message,
        string? confirmText = null,
        string? cancelText = null);

    /// <summary>Asks for a text; the primary button defaults to OK.</summary>
    Task<string?> PromptAsync(
        string title,
        string message,
        string placeholder = "",
        bool isSecret = false,
        string? confirmText = null);

    Task ShowInfoAsync(string title, string message);
}

/// <summary>Shows dialogs as an overlay inside the shell, on every platform.</summary>
public interface IShellModalHost
{
    Task<DialogResult> ShowDialogAsync(DialogRequest request);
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

/// <summary>
/// Keeps up to <see cref="MaxActive"/> messages (the WebUI toast stack). Info and success messages
/// close after <see cref="AutoDismissDelay"/>; repeating an open message moves it to the end and
/// restarts its timer instead of stacking a copy.
/// </summary>
public sealed class InlineNotificationService : INotificationService
{
    public const int MaxActive = 4;

    public static readonly TimeSpan AutoDismissDelay = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly List<Entry> _entries = [];
    private long _nextId;

    public InlineNotificationService(TimeProvider? timeProvider = null) => _time = timeProvider ?? TimeProvider.System;

    public IReadOnlyList<NotificationMessage> Active
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Select(static e => e.Message)];
            }
        }
    }

    public event Action? Changed;

    public NotificationMessage Notify(NotificationSeverity severity, string title, string detail = "")
    {
        var message = new NotificationMessage(severity, title, detail ?? string.Empty) { Id = Interlocked.Increment(ref _nextId) };
        var entry = new Entry(message);
        List<Entry> removed = [];
        lock (_gate)
        {
            int duplicate = _entries.FindIndex(e => e.Message with { Id = message.Id } == message);
            if (duplicate >= 0)
            {
                removed.Add(_entries[duplicate]);
                _entries.RemoveAt(duplicate);
            }

            _entries.Add(entry);
            while (_entries.Count > MaxActive)
            {
                removed.Add(_entries[0]);
                _entries.RemoveAt(0);
            }

            if (message.AutoDismiss)
            {
                entry.Timer = _time.CreateTimer(
                    static state => ((DismissState)state!).Run(),
                    new DismissState(this, message),
                    AutoDismissDelay,
                    Timeout.InfiniteTimeSpan);
            }
        }

        foreach (Entry old in removed)
        {
            old.Timer?.Dispose();
        }

        Changed?.Invoke();
        return message;
    }

    public void Dismiss(NotificationMessage message)
    {
        Entry? removed;
        lock (_gate)
        {
            int index = _entries.FindIndex(e => e.Message.Id == message.Id);
            if (index < 0)
            {
                return;
            }

            removed = _entries[index];
            _entries.RemoveAt(index);
        }

        removed.Timer?.Dispose();
        Changed?.Invoke();
    }

    public void DismissAll()
    {
        Entry[] removed;
        lock (_gate)
        {
            if (_entries.Count == 0)
            {
                return;
            }

            removed = [.. _entries];
            _entries.Clear();
        }

        foreach (Entry entry in removed)
        {
            entry.Timer?.Dispose();
        }

        Changed?.Invoke();
    }

    private sealed class Entry(NotificationMessage message)
    {
        public NotificationMessage Message { get; } = message;

        public ITimer? Timer { get; set; }
    }

    private sealed record DismissState(InlineNotificationService Owner, NotificationMessage Message)
    {
        public void Run() => Owner.Dismiss(Message);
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

/// <summary>
/// Routes every dialog to the shell overlay (<see cref="IShellModalHost"/>), on desktop and mobile
/// alike. Without a shell, dialogs resolve as dismissed.
/// </summary>
public sealed class AvaloniaDialogService : IDialogService
{
    private readonly Func<IShellModalHost?>? _modalHostProvider;
    private IShellModalHost? _attachedModalHost;

    public AvaloniaDialogService(Func<IShellModalHost?>? modalHostProvider = null) =>
        _modalHostProvider = modalHostProvider;

    public void AttachModalHost(IShellModalHost? modalHost) => _attachedModalHost = modalHost;

    public Task<DialogResult> ShowAsync(DialogRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ResolveModalHost()?.ShowDialogAsync(request) ?? Task.FromResult(DialogResult.None);
    }

    public async Task<bool> ConfirmAsync(
        string title,
        string message,
        string? confirmText = null,
        string? cancelText = null)
    {
        DialogResult result = await ShowAsync(new DialogRequest(title, message)
        {
            PrimaryText = confirmText ?? Tr.Confirm,
            CloseText = cancelText ?? Tr.Cancel,
        }).ConfigureAwait(false);
        return result.Button == DialogButton.Primary;
    }

    public async Task<string?> PromptAsync(
        string title,
        string message,
        string placeholder = "",
        bool isSecret = false,
        string? confirmText = null)
    {
        DialogResult result = await ShowAsync(new DialogRequest(title, message)
        {
            PrimaryText = confirmText ?? Tr.Ok,
            Prompt = new DialogPrompt(placeholder, isSecret),
        }).ConfigureAwait(false);
        return result.Button == DialogButton.Primary ? result.InputText ?? string.Empty : null;
    }

    public Task ShowInfoAsync(string title, string message) =>
        ShowAsync(new DialogRequest(title, message) { PrimaryText = Tr.Close, CloseText = null });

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

        return Application.Current?.ApplicationLifetime switch
        {
            IClassicDesktopStyleApplicationLifetime { MainWindow.DataContext: IShellModalHost host } => host,
            ISingleViewApplicationLifetime { MainView.DataContext: IShellModalHost host } => host,
            _ => null,
        };
    }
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
