// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>Severity filter applied on top of buffered log lines.</summary>
public enum LogLevelFilter
{
    All,
    WarnAndError,
    ErrorOnly,
}

/// <summary>
/// One received log line: a journal/local event (with its cursor, time, event label and summary)
/// or a line of a raw log file (<see cref="IsRaw"/>, the whole line in the summary).
/// </summary>
public sealed record LogLineViewModel(
    string Cursor,
    string TimestampText,
    string EventText,
    string SummaryText,
    string RawJsonOrLine,
    SemanticTone Tone,
    bool IsRaw = false,
    string EventName = "",
    string Level = "",
    LogEventCategory Category = LogEventCategory.System,
    string? RequestId = null,
    string? AccountId = null,
    long? HttpStatus = null,
    bool IsRoutineHttp = false)
{
    public bool IsCritical => Tone == SemanticTone.Critical;
    public bool IsCaution => Tone == SemanticTone.Caution;
    public bool IsEvent => !IsRaw;
}

/// <summary>A log source in the picker: the event journal, local client events, or a raw log file.</summary>
public sealed record LogSourceOption(string Id, string Label, string Detail);

/// <summary>
/// Bounded FIFO ring buffer capping retained log lines at <see cref="Capacity"/> (20,000 lines).
/// </summary>
public sealed class LogRingBuffer<T>
{
    private readonly Queue<T> _queue;

    public LogRingBuffer(int capacity = 20_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(capacity, 0);
        Capacity = capacity;
        _queue = new Queue<T>(Math.Min(capacity, 1024));
    }

    public int Capacity { get; }
    public int Count => _queue.Count;

    public bool Add(T item, out T? evicted)
    {
        if (_queue.Count >= Capacity)
        {
            evicted = _queue.Dequeue();
            _queue.Enqueue(item);
            return true;
        }

        evicted = default;
        _queue.Enqueue(item);
        return false;
    }

    public bool Add(T item) => Add(item, out _);

    public void ReplaceAll(IEnumerable<T> items)
    {
        _queue.Clear();
        foreach (T item in items)
        {
            Add(item);
        }
    }

    public void Clear() => _queue.Clear();

    public Queue<T>.Enumerator GetEnumerator() => _queue.GetEnumerator();

    public IReadOnlyList<T> Snapshot() => [.. _queue];
}

/// <summary>
/// <see cref="ObservableCollection{T}"/> with batched range mutation helpers that avoid emitting
/// per-item <see cref="NotifyCollectionChangedEventArgs"/> during high-volume log updates.
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IReadOnlyList<T> items)
    {
        CheckReentrancy();
        List<T> list = (List<T>)Items;
        list.Clear();
        if (items.Count > 0)
        {
            if (list.Capacity < items.Count)
            {
                list.Capacity = items.Count;
            }

            list.AddRange(items);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public void ApplyHeadTrimAndAppend(int removeHeadCount, List<T> itemsToAdd)
    {
        if (removeHeadCount <= 0 && itemsToAdd.Count == 0)
        {
            return;
        }

        CheckReentrancy();
        List<T> list = (List<T>)Items;

        if (removeHeadCount >= list.Count && list.Count > 0)
        {
            list.Clear();
            if (itemsToAdd.Count > 0)
            {
                list.AddRange(itemsToAdd);
            }

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            return;
        }

        if (removeHeadCount > 0)
        {
            List<T> removed = list.GetRange(0, removeHeadCount);
            list.RemoveRange(0, removeHeadCount);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Remove,
                removed,
                0));
        }

        if (itemsToAdd.Count > 0)
        {
            int startIndex = list.Count;
            list.AddRange(itemsToAdd);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Add,
                itemsToAdd,
                startIndex));
        }
    }
}

/// <summary>
/// The logs page: live <c>logs.tail</c> stream of the event journal or raw log files, local
/// <c>client_events</c> diagnostics and crash reports (available even when disconnected), multi-dimensional
/// level/category/keyword/trace filtering, line details, and raw or redacted export.
/// </summary>
public sealed partial class LogsViewModel : ModuleViewModelBase, IRefreshable, IAsyncDisposable
{
    public const int MaxRingLines = 20_000;
    public const string JournalSourceId = "journal";
    public const string ClientEventsSourceId = "client_events";
    public const int DefaultJournalTail = 500;
    public const int DefaultRawTailBytes = 262_144;
    public const int TraceQueryLimit = 500;

    private static readonly JsonWriterOptions IndentedJson = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly LogRingBuffer<LogLineViewModel> _ring = new(MaxRingLines);
    private readonly object _bufferLock = new();
    private readonly object _rawDecodeLock = new();
    private readonly Lock _pendingBatchLock = new();
    private readonly Lock _keywordTimerLock = new();
    private int _bufferedWarnCount;
    private int _bufferedErrorCount;
    private List<LogLineViewModel> _pendingLines = [];
    private string? _pendingNextCursor;
    private int _pendingGeneration;
    private ITimer? _batchFlushTimer;
    private bool _batchFlushScheduled;
    private ITimer? _keywordDebounceTimer;
    private bool _keywordFilterPending;
    private bool _disposed;
    private Decoder _rawDecoder = Encoding.UTF8.GetDecoder();
    private string _rawPartialLine = string.Empty;
    private int _rawDecodeGeneration;

    internal TimeSpan BatchFlushInterval { get; set; } = TimeSpan.FromMilliseconds(50);
    internal TimeSpan KeywordDebounceDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    private sealed class TailHandle(long generation, CancellationTokenSource cts)
    {
        public long Generation { get; } = generation;
        public CancellationTokenSource Cts { get; } = cts;
        public Task? LoopTask { get; set; }
        private int _disposed;

        public void DisposeCtsOnce()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Cts.Dispose();
            }
        }
    }

    private readonly Lock _tailLock = new();
    private List<LogSourceDto> _sourceDtos = BuildDefaultSourceDtos();
    private TailHandle? _activeTail;
    private long _tailGeneration;
    private bool _suspendedByBackground;

    // The cursor after the last received chunk of the current source; null starts from the tail window.
    // Only used on the UI thread.
    private string? _resumeCursor;

    // Changes with the source, so chunks still queued from the previous source's stream are dropped.
    private int _sourceGeneration;
    private bool _syncingDisplaySettings;

    public LogsViewModel(UiAppContext context)
        : base(context, NavigationModule.Logs)
    {
        ClientSettings settings = context.Settings.Current;
        _wrapLines = settings.LogWrapLines;
        _logFontSize = Math.Clamp(settings.LogFontSize, ClientSettingValues.MinLogFontSize, ClientSettingValues.MaxLogFontSize);
        DebugLogging = new DebugLoggingControlViewModel(context, GetConnectedSession);
        context.Settings.Changed += OnClientSettingsChanged;
        RebuildSourceOptions();
    }

    public override string Title => Tr.LogsTitle;

    public DebugLoggingControlViewModel DebugLogging { get; }

    public void HandleDebugLoggingChangedEvent(AcpEventPushEnvelope envelope, AcpSessionClient? sourceSession = null) =>
        DebugLogging.HandleEvent(envelope, sourceSession);

    public ObservableCollection<LogSourceOption> Sources { get; } = [];
    public RangeObservableCollection<LogLineViewModel> VisibleLines { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSourceIndex))]
    [NotifyPropertyChangedFor(nameof(IsJournalSource))]
    [NotifyPropertyChangedFor(nameof(IsLocalSource))]
    [NotifyPropertyChangedFor(nameof(CanToggleTail))]
    [NotifyPropertyChangedFor(nameof(StreamStateText))]
    [NotifyPropertyChangedFor(nameof(StreamTone))]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private string _selectedSourceId = JournalSourceId;

    [ObservableProperty]
    private string _keywordFilter = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLevelAll))]
    [NotifyPropertyChangedFor(nameof(IsLevelWarnAndError))]
    [NotifyPropertyChangedFor(nameof(IsLevelErrorOnly))]
    private LogLevelFilter _selectedLevelFilter = LogLevelFilter.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCategoryAll))]
    [NotifyPropertyChangedFor(nameof(IsCategoryGeneration))]
    [NotifyPropertyChangedFor(nameof(IsCategoryAccounts))]
    [NotifyPropertyChangedFor(nameof(IsCategoryBackend))]
    [NotifyPropertyChangedFor(nameof(IsCategorySystem))]
    private LogEventCategory _selectedCategory = LogEventCategory.All;

    [ObservableProperty]
    private bool _hideRoutineHttp = true;

    [ObservableProperty]
    private bool _wrapLines;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogFontSizeValue), nameof(LogFontSizeLabel), nameof(CanDecreaseLogFontSize), nameof(CanIncreaseLogFontSize))]
    private int _logFontSize = 12;

    public double LogFontSizeValue => LogFontSize;
    public string LogFontSizeLabel => $"{LogFontSize}px";
    public bool CanDecreaseLogFontSize => LogFontSize > ClientSettingValues.MinLogFontSize;
    public bool CanIncreaseLogFontSize => LogFontSize < ClientSettingValues.MaxLogFontSize;

    partial void OnWrapLinesChanged(bool value)
    {
        if (!_syncingDisplaySettings)
        {
            Context.Settings.Update(settings => settings with { LogWrapLines = value });
        }
    }

    partial void OnLogFontSizeChanged(int value)
    {
        int clamped = Math.Clamp(value, ClientSettingValues.MinLogFontSize, ClientSettingValues.MaxLogFontSize);
        if (clamped != value)
        {
            LogFontSize = clamped;
            return;
        }

        if (!_syncingDisplaySettings)
        {
            Context.Settings.Update(settings => settings with { LogFontSize = clamped });
        }
    }

    [RelayCommand]
    public void DecreaseLogFontSize()
    {
        if (LogFontSize > ClientSettingValues.MinLogFontSize)
        {
            LogFontSize--;
        }
    }

    [RelayCommand]
    public void IncreaseLogFontSize()
    {
        if (LogFontSize < ClientSettingValues.MaxLogFontSize)
        {
            LogFontSize++;
        }
    }

    private void OnClientSettingsChanged()
    {
        ClientSettings current = Context.Settings.Current;
        bool wrap = current.LogWrapLines;
        int fontSize = Math.Clamp(current.LogFontSize, ClientSettingValues.MinLogFontSize, ClientSettingValues.MaxLogFontSize);
        Context.Dispatcher.Post(() =>
        {
            _syncingDisplaySettings = true;
            try
            {
                if (WrapLines != wrap)
                {
                    WrapLines = wrap;
                }

                if (LogFontSize != fontSize)
                {
                    LogFontSize = fontSize;
                }
            }
            finally
            {
                _syncingDisplaySettings = false;
            }
        });
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFocus))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusText))]
    private string? _focusedRequestId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFocus))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusText))]
    private string? _focusedAccountId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string _noticeMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamStateText))]
    [NotifyPropertyChangedFor(nameof(StreamTone))]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private bool _isStreaming;

    /// <summary>Whether the list scrolls to each new line; the view does the scrolling.</summary>
    [ObservableProperty]
    private bool _isFollowing = true;

    [ObservableProperty]
    private string _lineCountSummary = Tr.LogLineCount(0, 0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarnAndErrorCount))]
    [NotifyPropertyChangedFor(nameof(LevelWarnAndErrorText))]
    private int _warnCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarnAndErrorCount))]
    [NotifyPropertyChangedFor(nameof(LevelWarnAndErrorText))]
    [NotifyPropertyChangedFor(nameof(LevelErrorOnlyText))]
    private int _errorCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedLine))]
    [NotifyPropertyChangedFor(nameof(SelectedRequestId))]
    [NotifyPropertyChangedFor(nameof(SelectedAccountId))]
    [NotifyPropertyChangedFor(nameof(CanFocusSelectedRequest))]
    [NotifyPropertyChangedFor(nameof(CanFocusSelectedAccount))]
    [NotifyPropertyChangedFor(nameof(HasSelectedTraceActions))]
    private LogLineViewModel? _selectedLine;

    /// <summary>The selected line for the details panel: indented JSON for an event, the text for a raw line.</summary>
    [ObservableProperty]
    private string _expandedJsonText = string.Empty;

    [ObservableProperty]
    private string _selectedLineTitle = string.Empty;

    [ObservableProperty]
    private string _selectedLineTime = string.Empty;

    public int BufferedLineCount => _ring.Count;
    public int WarnAndErrorCount => WarnCount + ErrorCount;
    public bool HasNotice => !string.IsNullOrEmpty(NoticeMessage);

    public bool IsJournalSource => string.Equals(SelectedSourceId, JournalSourceId, StringComparison.OrdinalIgnoreCase);
    public bool IsLocalSource => string.Equals(SelectedSourceId, ClientEventsSourceId, StringComparison.OrdinalIgnoreCase);
    public bool CanToggleTail => !IsLocalSource;

    public bool IsLevelAll => SelectedLevelFilter == LogLevelFilter.All;
    public bool IsLevelWarnAndError => SelectedLevelFilter == LogLevelFilter.WarnAndError;
    public bool IsLevelErrorOnly => SelectedLevelFilter == LogLevelFilter.ErrorOnly;

    public string LevelWarnAndErrorText => Tr.LogLevelWarnAndError(WarnAndErrorCount);
    public string LevelErrorOnlyText => Tr.LogLevelErrorOnly(ErrorCount);

    public bool IsCategoryAll => SelectedCategory == LogEventCategory.All;
    public bool IsCategoryGeneration => SelectedCategory == LogEventCategory.Generation;
    public bool IsCategoryAccounts => SelectedCategory == LogEventCategory.Accounts;
    public bool IsCategoryBackend => SelectedCategory == LogEventCategory.Backend;
    public bool IsCategorySystem => SelectedCategory == LogEventCategory.System;

    public bool HasActiveFocus => !string.IsNullOrEmpty(FocusedRequestId) || !string.IsNullOrEmpty(FocusedAccountId);

    public string ActiveFocusText =>
        !string.IsNullOrEmpty(FocusedRequestId) ? Tr.TraceFocusRequest(FocusedRequestId)
        : !string.IsNullOrEmpty(FocusedAccountId) ? Tr.TraceFocusAccount(FocusedAccountId)
        : string.Empty;

    public string? SelectedRequestId => SelectedLine?.RequestId;
    public string? SelectedAccountId => SelectedLine?.AccountId;
    public bool CanFocusSelectedRequest => !string.IsNullOrEmpty(SelectedRequestId);
    public bool CanFocusSelectedAccount => !string.IsNullOrEmpty(SelectedAccountId);
    public bool HasSelectedTraceActions => CanFocusSelectedRequest || CanFocusSelectedAccount;

    /// <summary>The picker's index of <see cref="SelectedSourceId"/>; the -1 a picker reports while its items are rebuilt is ignored.</summary>
    public int SelectedSourceIndex
    {
        get
        {
            for (int i = 0; i < Sources.Count; i++)
            {
                if (string.Equals(Sources[i].Id, SelectedSourceId, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }
        set
        {
            if (value >= 0 && value < Sources.Count)
            {
                SelectedSourceId = Sources[value].Id;
            }
        }
    }

    public bool HasSelectedLine => SelectedLine is not null;
    public bool HasVisibleLines => VisibleLines.Count > 0;

    public string StreamStateText =>
        IsLocalSource ? Tr.LocalSourceState
        : IsStreaming ? Tr.Receiving
        : Tr.Paused;

    public SemanticTone StreamTone =>
        IsLocalSource ? SemanticTone.Neutral
        : IsStreaming ? SemanticTone.Success
        : SemanticTone.Neutral;

    public string EmptyText =>
        _ring.Count > 0 ? Tr.NoMatchingLines
        : IsLocalSource ? Tr.NoClientEventsYet
        : IsStreaming ? Tr.WaitingForLines
        : Tr.NoLogsYet;

    partial void OnKeywordFilterChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || KeywordDebounceDelay <= TimeSpan.Zero)
        {
            CancelKeywordDebounceTimer();
            RebuildVisibleLines();
            return;
        }

        lock (_keywordTimerLock)
        {
            if (_disposed)
            {
                return;
            }

            _keywordFilterPending = true;
            _keywordDebounceTimer ??= Context.Time.CreateTimer(
                static state => ((LogsViewModel)state!).OnKeywordDebounceTimerElapsed(),
                this,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
            _keywordDebounceTimer.Change(KeywordDebounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    partial void OnSelectedLevelFilterChanged(LogLevelFilter value)
    {
        CancelKeywordDebounceTimer();
        RebuildVisibleLines();
    }

    partial void OnSelectedCategoryChanged(LogEventCategory value)
    {
        CancelKeywordDebounceTimer();
        RebuildVisibleLines();
    }

    partial void OnHideRoutineHttpChanged(bool value)
    {
        CancelKeywordDebounceTimer();
        RebuildVisibleLines();
    }

    partial void OnFocusedRequestIdChanged(string? value)
    {
        CancelKeywordDebounceTimer();
        RebuildVisibleLines();
    }

    partial void OnFocusedAccountIdChanged(string? value)
    {
        CancelKeywordDebounceTimer();
        RebuildVisibleLines();
    }

    partial void OnSelectedLineChanged(LogLineViewModel? value) => UpdateSelectedLineDetails();

    internal void FlushKeywordFilter()
    {
        CancelKeywordDebounceTimer();
        RebuildVisibleLines();
    }

    private void CancelKeywordDebounceTimer()
    {
        lock (_keywordTimerLock)
        {
            _keywordFilterPending = false;
            _keywordDebounceTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnKeywordDebounceTimerElapsed()
    {
        lock (_keywordTimerLock)
        {
            if (_disposed || !_keywordFilterPending)
            {
                return;
            }
        }

        Context.Dispatcher.Post(() =>
        {
            bool shouldRebuild;
            lock (_keywordTimerLock)
            {
                shouldRebuild = !_disposed && _keywordFilterPending;
                _keywordFilterPending = false;
            }

            if (shouldRebuild)
            {
                RebuildVisibleLines();
            }
        });
    }

    partial void OnSelectedSourceIdChanged(string value)
    {
        // The lines and the cursor belong to the old source; a running stream moves to the new one.
        int nextGeneration = Interlocked.Increment(ref _sourceGeneration);
        _resumeCursor = null;
        DiscardPendingBatches();
        ResetRawDecodeState(nextGeneration);
        lock (_tailLock)
        {
            _suspendedByBackground = false;
        }
        NoticeMessage = string.Empty;
        ErrorMessage = string.Empty;

        if (!IsJournalSource)
        {
            FocusedRequestId = null;
            FocusedAccountId = null;
        }

        ClearLines();

        if (IsLocalSource)
        {
            if (IsStreaming || Volatile.Read(ref _activeTail) is not null)
            {
                _ = StopTailAsync();
            }

            LoadClientEvents();
            return;
        }

        if (IsStreaming)
        {
            _ = StartTailAsync();
        }
    }

    public override async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        DebugLogging.SetPageVisible(Context.Visibility.IsVisibleInForeground);
        await RefreshSourcesAsync().ConfigureAwait(false);
        if (IsLocalSource)
        {
            Context.Dispatcher.Post(LoadClientEvents);
        }
        else if (GetConnectedSession() is not null && !IsStreaming)
        {
            await StartTailAsync().ConfigureAwait(false);
        }

        try
        {
            await DebugLogging.RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Page activation was cancelled before the optional debug_logging query completed.
        }
    }

    public async Task RefreshAsync()
    {
        await RefreshSourcesAsync().ConfigureAwait(false);
        await DebugLogging.RefreshAsync().ConfigureAwait(false);
    }

    public override Task DeactivateAsync()
    {
        DebugLogging.SetPageVisible(false);
        return StopTailAsync();
    }

    public static string MapTailRequestSource(string? sourceId) =>
        string.IsNullOrWhiteSpace(sourceId) || string.Equals(sourceId.Trim(), JournalSourceId, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : sourceId.Trim();

    public static LogsTailRequest BuildTailRequest(string? sourceId, string? resumeCursor)
    {
        string mapped = MapTailRequestSource(sourceId);
        if (string.IsNullOrEmpty(mapped))
        {
            return string.IsNullOrEmpty(resumeCursor)
                ? new LogsTailRequest { Source = string.Empty, Tail = DefaultJournalTail, Limit = 200 }
                : new LogsTailRequest { Source = string.Empty, Cursor = resumeCursor, Limit = 200 };
        }

        return string.IsNullOrEmpty(resumeCursor)
            ? new LogsTailRequest { Source = mapped, TailBytes = DefaultRawTailBytes, Limit = 200 }
            : new LogsTailRequest { Source = mapped, Cursor = resumeCursor, Limit = 200 };
    }

    [RelayCommand]
    public Task RefreshSourcesAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            Context.Dispatcher.Post(() =>
            {
                _sourceDtos = BuildDefaultSourceDtos();
                RebuildSourceOptions();
                if (!Sources.Any(s => string.Equals(s.Id, SelectedSourceId, StringComparison.Ordinal)))
                {
                    SelectedSourceId = ClientEventsSourceId;
                }
                else if (IsLocalSource)
                {
                    LoadClientEvents();
                }
            });
            return;
        }

        LogSourcesResponse resp = await session.GetLogSourcesAsync().ConfigureAwait(false);
        List<LogSourceDto> sources = [new LogSourceDto { Id = JournalSourceId }];
        sources.AddRange((resp.Sources ?? []).Where(static s =>
            !string.IsNullOrWhiteSpace(s.Id) &&
            !string.Equals(s.Id, JournalSourceId, StringComparison.OrdinalIgnoreCase) &&
            !IsDuplicateRawJournal(s)));
        sources.Add(new LogSourceDto { Id = ClientEventsSourceId, Kind = "local" });

        Context.Dispatcher.Post(() =>
        {
            _sourceDtos = sources;
            RebuildSourceOptions();
            if (!Sources.Any(s => string.Equals(s.Id, SelectedSourceId, StringComparison.Ordinal)))
            {
                SelectedSourceId = JournalSourceId;
            }
            else if (IsLocalSource)
            {
                LoadClientEvents();
            }
        });
    });

    /// <summary>Starts receiving when paused and pauses when receiving.</summary>
    [RelayCommand]
    public Task ToggleTailAsync() =>
        IsLocalSource
            ? RefreshSourcesAsync()
            : IsStreaming ? StopTailAsync() : StartTailAsync();

    [RelayCommand]
    public async Task StartTailAsync()
    {
        if (IsLocalSource)
        {
            Context.Dispatcher.Post(LoadClientEvents);
            return;
        }

        await StopTailCoreAsync(clearBackgroundSuspension: true).ConfigureAwait(false);

        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            Context.Dispatcher.Post(() => ErrorMessage = Tr.NotConnectedToGateway);
            return;
        }

        TailHandle? superseded;
        TailHandle handle;
        lock (_tailLock)
        {
            superseded = _activeTail;
            long tailGen = ++_tailGeneration;
            handle = new TailHandle(tailGen, new CancellationTokenSource());
            _activeTail = handle;
        }

        if (superseded is not null)
        {
            try
            {
                await superseded.Cts.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancel errors on superseded tail handle.
            }
        }

        // Start on the UI thread, after the chunks the stopped stream still queued there: they move
        // the cursor this stream resumes from.
        Context.Dispatcher.Post(() =>
        {
            lock (_tailLock)
            {
                if (!ReferenceEquals(_activeTail, handle) || handle.Cts.IsCancellationRequested)
                {
                    handle.DisposeCtsOnce();
                    return; // Stopped or replaced meanwhile.
                }
            }

            if (IsLocalSource)
            {
                lock (_tailLock)
                {
                    if (ReferenceEquals(_activeTail, handle))
                    {
                        _activeTail = null;
                    }
                }

                handle.DisposeCtsOnce();
                LoadClientEvents();
                return;
            }

            ErrorMessage = string.Empty;
            IsStreaming = true;
            string sourceId = SelectedSourceId;
            int generation = Volatile.Read(ref _sourceGeneration);
            if (_resumeCursor is null)
            {
                ResetRawDecodeState(generation);
            }

            LogsTailRequest request = BuildTailRequest(sourceId, _resumeCursor);
            lock (_tailLock)
            {
                if (!ReferenceEquals(_activeTail, handle) || handle.Cts.IsCancellationRequested)
                {
                    IsStreaming = false;
                    handle.DisposeCtsOnce();
                    return;
                }

                handle.LoopTask = Task.Run(() => RunTailLoopAsync(session, sourceId, request, generation, handle));
            }
        });
    }

    [RelayCommand]
    public Task StopTailAsync() => StopTailCoreAsync(clearBackgroundSuspension: true);

    /// <summary>
    /// Pauses an active live tail when the app moves into the background while preserving
    /// <see cref="_resumeCursor"/> so returning to the foreground resumes seamlessly without gaps.
    /// </summary>
    public async Task SuspendTailForBackgroundAsync()
    {
        bool shouldSuspend;
        lock (_tailLock)
        {
            shouldSuspend = !IsLocalSource && (_activeTail is not null || IsStreaming);
            if (shouldSuspend)
            {
                _suspendedByBackground = true;
            }
        }

        if (shouldSuspend)
        {
            await StopTailCoreAsync(clearBackgroundSuspension: false).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Resumes a live tail that was suspended by <see cref="SuspendTailForBackgroundAsync"/>.
    /// </summary>
    public async Task ResumeTailFromBackgroundAsync()
    {
        bool shouldResume;
        lock (_tailLock)
        {
            shouldResume = _suspendedByBackground;
            _suspendedByBackground = false;
        }

        if (!shouldResume || IsLocalSource)
        {
            return;
        }

        if (GetConnectedSession() is not null && !IsStreaming)
        {
            await StartTailAsync().ConfigureAwait(false);
        }
    }

    private async Task StopTailCoreAsync(bool clearBackgroundSuspension)
    {
        TailHandle? handle;
        Task? task;
        lock (_tailLock)
        {
            if (clearBackgroundSuspension)
            {
                _suspendedByBackground = false;
            }

            handle = _activeTail;
            _activeTail = null;
            task = handle?.LoopTask;
        }

        if (handle is not null)
        {
            try
            {
                await handle.Cts.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancel errors.
            }

            lock (_tailLock)
            {
                task ??= handle.LoopTask;
            }
        }

        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // Ignore stream shutdown exceptions.
            }
        }

        // Note: handle.Cts is disposed deterministically either by RunTailLoopAsync's finally block
        // (if the loop started) or by the StartTailAsync UI callback bail-out (if stopped before launch).
        Context.Dispatcher.Post(() =>
        {
            if (Volatile.Read(ref _activeTail) is null)
            {
                IsStreaming = false;
            }
        });
    }

    /// <summary>Clears the received lines. The cursor stays, so resuming only receives newer lines.</summary>
    [RelayCommand]
    public void ClearBuffer()
    {
        NoticeMessage = string.Empty;
        ClearLines();
    }

    [RelayCommand]
    private void DismissNotice() => NoticeMessage = string.Empty;

    [RelayCommand]
    private void CloseDetails() => SelectedLine = null;

    [RelayCommand]
    private void SelectLevelAll() => SelectedLevelFilter = LogLevelFilter.All;

    [RelayCommand]
    private void SelectLevelWarnAndError() => SelectedLevelFilter = LogLevelFilter.WarnAndError;

    [RelayCommand]
    private void SelectLevelErrorOnly() => SelectedLevelFilter = LogLevelFilter.ErrorOnly;

    [RelayCommand]
    private void SelectCategoryAll() => SelectedCategory = LogEventCategory.All;

    [RelayCommand]
    private void SelectCategoryGeneration() => SelectedCategory = LogEventCategory.Generation;

    [RelayCommand]
    private void SelectCategoryAccounts() => SelectedCategory = LogEventCategory.Accounts;

    [RelayCommand]
    private void SelectCategoryBackend() => SelectedCategory = LogEventCategory.Backend;

    [RelayCommand]
    private void SelectCategorySystem() => SelectedCategory = LogEventCategory.System;

    [RelayCommand]
    public Task FocusSelectedRequestAsync() => FocusRequestAsync(SelectedRequestId);

    [RelayCommand]
    public Task FocusSelectedAccountAsync() => FocusAccountAsync(SelectedAccountId);

    [RelayCommand]
    public void ClearFocus()
    {
        FocusedRequestId = null;
        FocusedAccountId = null;
    }

    /// <summary>
    /// Focuses the journal on a specific <paramref name="requestId"/> and fetches matching history
    /// from the gateway via <c>domain.logs.read</c>.
    /// </summary>
    public Task FocusRequestAsync(string? requestId) =>
        ApplyTraceFocusAsync(requestId: requestId?.Trim(), accountId: null);

    /// <summary>
    /// Focuses the journal on a specific <paramref name="accountId"/> and fetches matching history
    /// from the gateway via <c>domain.logs.read</c>.
    /// </summary>
    public Task FocusAccountAsync(string? accountId) =>
        ApplyTraceFocusAsync(requestId: null, accountId: accountId?.Trim());

    [RelayCommand]
    private async Task CopySelectedLineAsync()
    {
        if (SelectedLine is null)
        {
            return;
        }

        await Context.SystemIntegration.CopyTextAsync(ExpandedJsonText).ConfigureAwait(false);
        Context.Notifications.Notify(NotificationSeverity.Info, Tr.CopiedToClipboard);
    }

    /// <summary>Raw export of the currently visible lines (JSONL for journal/local events, plain text for raw files).</summary>
    [RelayCommand]
    public Task ExportLogsAsync() => RunSafelyAsync(async () =>
    {
        bool isJson = IsJournalSource || IsLocalSource;
        string ext = isJson ? "jsonl" : "log";
        LogLineViewModel[] snapshot;
        lock (_bufferLock)
        {
            snapshot = [.. VisibleLines];
        }

        var sb = new StringBuilder();
        foreach (LogLineViewModel line in snapshot)
        {
            sb.Append(line.RawJsonOrLine).Append('\n');
        }

        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
        bool saved = await Context.Files.SaveBytesAsync(
                Tr.ExportLogsTitle,
                $"ais2api-{SelectedSourceId}-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.{ext}",
                ext,
                bytes)
            .ConfigureAwait(false);

        if (saved)
        {
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.LogsExported, Tr.LogsExportedDetail(snapshot.Length));
        }
    });

    /// <summary>Redacted export anonymizing account/request IDs and scrubbing secrets, emails and local paths.</summary>
    [RelayCommand]
    public Task ExportRedactedLogsAsync() => RunSafelyAsync(async () =>
    {
        bool isJson = IsJournalSource || IsLocalSource;
        string ext = isJson ? "jsonl" : "log";
        LogLineViewModel[] snapshot;
        lock (_bufferLock)
        {
            snapshot = [.. VisibleLines];
        }

        byte[] bytes = LogRedactionExporter.RedactToUtf8Bytes(
            snapshot.Select(static l => l.RawJsonOrLine),
            isJsonLines: isJson,
            redactor: DiagnosticsRedactor.Default);

        bool saved = await Context.Files.SaveBytesAsync(
                Tr.ExportRedactedLogsTitle,
                $"ais2api-{SelectedSourceId}-redacted-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.{ext}",
                ext,
                bytes)
            .ConfigureAwait(false);

        if (saved)
        {
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.LogsExported, Tr.LogsExportedDetail(snapshot.Length));
        }
    });

    /// <summary>
    /// Appends a single decoded <c>logs.tail</c> chunk (journal JSON page, raw base64 page, or plain text lines)
    /// into the 20,000-line ring buffer.
    /// </summary>
    public void IngestStreamChunk(ReadOnlyMemory<byte> chunk) => IngestStreamChunk(chunk, Volatile.Read(ref _sourceGeneration));

    private void IngestStreamChunk(ReadOnlyMemory<byte> chunk, int generation)
    {
        if (!TryParseStreamChunk(chunk, generation, out List<LogLineViewModel> parsedLines, out string? nextCursor))
        {
            return;
        }

        Context.Dispatcher.Post(() => ApplyParsedLinesBatch(parsedLines, nextCursor, generation));
    }

    internal void EnqueueStreamChunk(ReadOnlyMemory<byte> chunk, int generation)
    {
        if (!TryParseStreamChunk(chunk, generation, out List<LogLineViewModel> parsedLines, out string? nextCursor))
        {
            return;
        }

        if (BatchFlushInterval <= TimeSpan.Zero)
        {
            Context.Dispatcher.Post(() => ApplyParsedLinesBatch(parsedLines, nextCursor, generation));
            return;
        }

        bool flushImmediately = false;
        lock (_pendingBatchLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_pendingLines.Count == 0 && _pendingNextCursor is null)
            {
                _pendingGeneration = generation;
            }
            else if (_pendingGeneration != generation)
            {
                _pendingLines.Clear();
                _pendingNextCursor = null;
                _pendingGeneration = generation;
            }

            if (parsedLines.Count > 0)
            {
                _pendingLines.AddRange(parsedLines);
            }

            if (!string.IsNullOrEmpty(nextCursor))
            {
                _pendingNextCursor = nextCursor;
            }

            if (_pendingLines.Count >= 500)
            {
                _batchFlushScheduled = false;
                _batchFlushTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                flushImmediately = true;
            }
            else if (!_batchFlushScheduled)
            {
                _batchFlushScheduled = true;
                _batchFlushTimer ??= Context.Time.CreateTimer(
                    static state => ((LogsViewModel)state!).OnBatchFlushTimerElapsed(),
                    this,
                    Timeout.InfiniteTimeSpan,
                    Timeout.InfiniteTimeSpan);
                _batchFlushTimer.Change(BatchFlushInterval, Timeout.InfiniteTimeSpan);
            }
        }

        if (flushImmediately)
        {
            Context.Dispatcher.Post(FlushPendingBatches);
        }
    }

    internal void FlushPendingBatches()
    {
        List<LogLineViewModel>? batch = null;
        string? nextCursor = null;
        int generation = 0;

        lock (_pendingBatchLock)
        {
            _batchFlushScheduled = false;
            _batchFlushTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (_pendingLines.Count == 0 && string.IsNullOrEmpty(_pendingNextCursor))
            {
                return;
            }

            batch = _pendingLines;
            _pendingLines = [];
            nextCursor = _pendingNextCursor;
            _pendingNextCursor = null;
            generation = _pendingGeneration;
        }

        ApplyParsedLinesBatch(batch, nextCursor, generation);
    }

    private void DiscardPendingBatches()
    {
        lock (_pendingBatchLock)
        {
            _batchFlushScheduled = false;
            _batchFlushTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _pendingLines.Clear();
            _pendingNextCursor = null;
        }
    }

    private void OnBatchFlushTimerElapsed()
    {
        lock (_pendingBatchLock)
        {
            if (_disposed)
            {
                return;
            }
        }

        Context.Dispatcher.Post(FlushPendingBatches);
    }

    private bool TryParseStreamChunk(
        ReadOnlyMemory<byte> chunk,
        int generation,
        out List<LogLineViewModel> parsedLines,
        out string? nextCursor)
    {
        parsedLines = [];
        nextCursor = null;
        if (chunk.IsEmpty)
        {
            return false;
        }

        string text = Encoding.UTF8.GetString(chunk.Span);

        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("next_cursor", out JsonElement cursorEl) &&
                cursorEl.ValueKind == JsonValueKind.String)
            {
                nextCursor = cursorEl.GetString();
            }

            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("entries", out JsonElement entriesEl) &&
                entriesEl.ValueKind == JsonValueKind.Array)
            {
                LogPageDto? page = root.Deserialize(AcpJsonContext.Default.LogPageDto);
                if (page is not null)
                {
                    foreach (JournalEntryDto entry in page.Entries)
                    {
                        parsedLines.Add(FormatJournalEntry(entry));
                    }
                }
            }
            else if (root.ValueKind == JsonValueKind.Object &&
                     root.TryGetProperty("encoding", out JsonElement encEl) &&
                     encEl.ValueKind == JsonValueKind.String &&
                     string.Equals(encEl.GetString(), "base64", StringComparison.Ordinal) &&
                     root.TryGetProperty("data", out JsonElement dataEl) &&
                     dataEl.ValueKind == JsonValueKind.String)
            {
                DecodeRawBase64Chunk(dataEl.GetString() ?? string.Empty, generation, parsedLines);
            }
            else
            {
                AddPlainTextLines(text, parsedLines);
            }
        }
        catch (JsonException)
        {
            AddPlainTextLines(text, parsedLines);
        }

        return parsedLines.Count > 0 || !string.IsNullOrEmpty(nextCursor);
    }

    private void ApplyParsedLinesBatch(List<LogLineViewModel> parsedLines, string? nextCursor, int generation)
    {
        lock (_bufferLock)
        {
            if (generation != Volatile.Read(ref _sourceGeneration))
            {
                return;
            }

            if (!string.IsNullOrEmpty(nextCursor))
            {
                _resumeCursor = nextCursor;
            }

            string filter = KeywordFilter.Trim();
            int headRemoveCount = 0;
            int toAddHeadIndex = 0;
            var toAdd = new List<LogLineViewModel>(parsedLines.Count);

            foreach (LogLineViewModel item in parsedLines)
            {
                bool evicted = AddToRingLocked(item, out LogLineViewModel? evictedItem);
                if (evicted && evictedItem is not null)
                {
                    if (headRemoveCount < VisibleLines.Count &&
                        ReferenceEquals(VisibleLines[headRemoveCount], evictedItem))
                    {
                        headRemoveCount++;
                    }
                    else if (toAddHeadIndex < toAdd.Count &&
                             ReferenceEquals(toAdd[toAddHeadIndex], evictedItem))
                    {
                        toAddHeadIndex++;
                    }
                }

                if (MatchesAllFilters(item, filter))
                {
                    toAdd.Add(item);
                }
            }

            if (toAddHeadIndex > 0)
            {
                toAdd.RemoveRange(0, toAddHeadIndex);
            }

            VisibleLines.ApplyHeadTrimAndAppend(headRemoveCount, toAdd);
            UpdateLineCountSummary();
        }
    }

    private bool AddToRingLocked(LogLineViewModel item, out LogLineViewModel? evicted)
    {
        bool wasEvicted = _ring.Add(item, out evicted);
        if (wasEvicted && evicted is not null)
        {
            AdjustToneCountLocked(evicted.Tone, -1);
        }

        AdjustToneCountLocked(item.Tone, 1);
        return wasEvicted;
    }

    private void ClearRingLocked()
    {
        _ring.Clear();
        _bufferedWarnCount = 0;
        _bufferedErrorCount = 0;
    }

    private void ReplaceRingLocked(IEnumerable<LogLineViewModel> items)
    {
        ClearRingLocked();
        foreach (LogLineViewModel item in items)
        {
            AddToRingLocked(item, out _);
        }
    }

    private void AdjustToneCountLocked(SemanticTone tone, int delta)
    {
        if (tone == SemanticTone.Critical)
        {
            _bufferedErrorCount += delta;
        }
        else if (tone == SemanticTone.Caution)
        {
            _bufferedWarnCount += delta;
        }
    }

    /// <summary>Indents a JSON text for reading; other text comes back unchanged.</summary>
    public static string IndentJson(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, IndentedJson))
            {
                doc.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private async Task ApplyTraceFocusAsync(string? requestId, string? accountId)
    {
        if (string.IsNullOrEmpty(requestId) && string.IsNullOrEmpty(accountId))
        {
            return;
        }

        int targetGeneration = Volatile.Read(ref _sourceGeneration);
        Context.Dispatcher.Post(() =>
        {
            if (!IsJournalSource)
            {
                SelectedSourceId = JournalSourceId;
            }

            targetGeneration = Volatile.Read(ref _sourceGeneration);
            FocusedRequestId = string.IsNullOrEmpty(requestId) ? null : requestId;
            FocusedAccountId = string.IsNullOrEmpty(accountId) ? null : accountId;
            SelectedLevelFilter = LogLevelFilter.All;
            SelectedCategory = LogEventCategory.All;
        });

        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        await RunSafelyAsync(async () =>
        {
            JsonElement pageJson = await session.ReadLogsAsync(new LogsReadRequest
            {
                Source = string.Empty,
                Tail = TraceQueryLimit,
                RequestId = string.IsNullOrEmpty(requestId) ? null : requestId,
                AccountId = string.IsNullOrEmpty(accountId) ? null : accountId,
            }).ConfigureAwait(false);

            if (pageJson.ValueKind != JsonValueKind.Object ||
                !pageJson.TryGetProperty("entries", out JsonElement entriesEl) ||
                entriesEl.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            LogPageDto? page = pageJson.Deserialize(AcpJsonContext.Default.LogPageDto);
            if (page is null || page.Entries.Count == 0)
            {
                return;
            }

            List<LogLineViewModel> fetched = [.. page.Entries.Select(FormatJournalEntry)];
            Context.Dispatcher.Post(() =>
            {
                if (targetGeneration != Volatile.Read(ref _sourceGeneration) || !IsJournalSource)
                {
                    return;
                }

                MergeEntriesIntoRing(fetched);
                RebuildVisibleLines();
            });
        }).ConfigureAwait(false);
    }

    private void MergeEntriesIntoRing(List<LogLineViewModel> fetched)
    {
        lock (_bufferLock)
        {
            IReadOnlyList<LogLineViewModel> existing = _ring.Snapshot();
            var seenCursors = new HashSet<string>(StringComparer.Ordinal);
            var merged = new List<LogLineViewModel>(existing.Count + fetched.Count);

            foreach (LogLineViewModel item in fetched)
            {
                if (string.IsNullOrEmpty(item.Cursor) || seenCursors.Add(item.Cursor))
                {
                    merged.Add(item);
                }
            }

            foreach (LogLineViewModel item in existing)
            {
                if (string.IsNullOrEmpty(item.Cursor) || seenCursors.Add(item.Cursor))
                {
                    merged.Add(item);
                }
            }

            merged.Sort(static (a, b) => CompareCursors(a.Cursor, b.Cursor));
            ReplaceRingLocked(merged);
        }
    }

    private static int CompareCursors(string a, string b)
    {
        bool aOk = long.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out long av);
        bool bOk = long.TryParse(b, NumberStyles.Integer, CultureInfo.InvariantCulture, out long bv);
        if (aOk && bOk)
        {
            return av.CompareTo(bv);
        }

        return string.Compare(a, b, StringComparison.Ordinal);
    }

    private void LoadClientEvents()
    {
        lock (_bufferLock)
        {
            ErrorMessage = string.Empty;
            NoticeMessage = string.Empty;
            ClearRingLocked();

            IReadOnlyList<string> lines = Context.Diagnostics.ReadLines();
            for (int i = 0; i < lines.Count; i++)
            {
                AddToRingLocked(FormatClientEventLine(lines[i], i + 1), out _);
            }

            IReadOnlyList<(string Name, string Text)> crashes = Context.Diagnostics.ReadCrashReports();
            for (int i = crashes.Count - 1; i >= 0; i--)
            {
                (string name, string text) = crashes[i];
                string firstLine = text
                    .ReplaceLineEndings("\n")
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault() ?? name;
                string summary = string.Equals(firstLine, name, StringComparison.Ordinal)
                    ? name
                    : $"{name} · {firstLine}";
                AddToRingLocked(new LogLineViewModel(
                    string.Empty,
                    string.Empty,
                    Tr.CrashReportEvent,
                    summary,
                    text,
                    SemanticTone.Critical,
                    IsRaw: false,
                    EventName: "crash_report",
                    Level: "error",
                    Category: LogEventCategory.System), out _);
            }

            RebuildVisibleLines();
        }
    }

    private static LogLineViewModel FormatClientEventLine(string line, int index)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                JsonElement root = doc.RootElement;
                string tsText = string.Empty;
                if (root.TryGetProperty("ts", out JsonElement tsEl) &&
                    tsEl.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(tsEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
                {
                    tsText = dto.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                }

                string level = root.TryGetProperty("level", out JsonElement lvlEl) && lvlEl.ValueKind == JsonValueKind.String
                    ? lvlEl.GetString() ?? "info"
                    : "info";
                SemanticTone tone = level.ToLowerInvariant() switch
                {
                    "error" => SemanticTone.Critical,
                    "warn" or "warning" => SemanticTone.Caution,
                    _ => SemanticTone.Neutral,
                };

                string category = root.TryGetProperty("category", out JsonElement catEl) && catEl.ValueKind == JsonValueKind.String
                    ? catEl.GetString() ?? string.Empty
                    : string.Empty;
                string ev = root.TryGetProperty("event", out JsonElement evEl) && evEl.ValueKind == JsonValueKind.String
                    ? evEl.GetString() ?? string.Empty
                    : string.Empty;
                string title = string.IsNullOrEmpty(category) ? ev : $"{category}/{ev}";

                var sb = new StringBuilder();
                foreach (JsonProperty prop in root.EnumerateObject())
                {
                    if (prop.Name is "ts" or "level" or "category" or "event")
                    {
                        continue;
                    }

                    if (prop.Value.ValueKind == JsonValueKind.Null)
                    {
                        continue;
                    }

                    if (prop.Value.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(prop.Value.GetString()))
                    {
                        continue;
                    }

                    if (sb.Length > 0)
                    {
                        sb.Append("  ");
                    }

                    sb.Append(prop.Name).Append('=');
                    sb.Append(prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : prop.Value.GetRawText());
                }

                return new LogLineViewModel(
                    index.ToString(CultureInfo.InvariantCulture),
                    tsText,
                    string.IsNullOrEmpty(title) ? "client" : title,
                    sb.ToString(),
                    line,
                    tone,
                    IsRaw: false,
                    EventName: ev,
                    Level: level,
                    Category: LogEventCategory.System);
            }
        }
        catch (JsonException)
        {
            // Fall through to raw representation.
        }

        string clean = GatewayFormatters.StripAnsi(line);
        return new LogLineViewModel(
            index.ToString(CultureInfo.InvariantCulture),
            string.Empty,
            "RAW",
            clean,
            clean,
            GatewayFormatters.RawTone(clean),
            IsRaw: true);
    }

    private async Task RunTailLoopAsync(
        AcpSessionClient session,
        string sourceId,
        LogsTailRequest initialRequest,
        int generation,
        TailHandle handle)
    {
        CancellationToken ct = handle.Cts.Token;
        LogsTailRequest request = initialRequest;
        int recoveryCount = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using AcpStreamCall stream = await session.TailLogsAsync(request, ct).ConfigureAwait(false);

                    await foreach (ReadOnlyMemory<byte> chunk in stream.ReadChunksAsync(ct).ConfigureAwait(false))
                    {
                        recoveryCount = 0;
                        EnqueueStreamChunk(chunk, generation);
                    }

                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (AcpException ex) when (
                    (string.Equals(ex.Code, "log_truncated", StringComparison.Ordinal) ||
                     string.Equals(ex.Code, "invalid_cursor", StringComparison.Ordinal)) &&
                    !ct.IsCancellationRequested &&
                    generation == Volatile.Read(ref _sourceGeneration))
                {
                    ResetRawDecodeState(generation);
                    bool isTruncated = string.Equals(ex.Code, "log_truncated", StringComparison.Ordinal);

                    Context.Dispatcher.Post(() =>
                    {
                        if (generation != Volatile.Read(ref _sourceGeneration))
                        {
                            return;
                        }

                        _resumeCursor = null;
                        ClearLines();
                        ErrorMessage = string.Empty;
                        if (isTruncated)
                        {
                            NoticeMessage = Tr.LogTruncatedNotice;
                        }
                    });

                    if (recoveryCount < 2)
                    {
                        recoveryCount++;
                        request = BuildTailRequest(sourceId, resumeCursor: null);
                        continue;
                    }

                    Context.Dispatcher.Post(() => ErrorMessage = FormatException(ex));
                    break;
                }
                catch (Exception ex)
                {
                    Context.Dispatcher.Post(() => ErrorMessage = FormatException(ex));
                    break;
                }
            }
        }
        finally
        {
            lock (_tailLock)
            {
                if (ReferenceEquals(_activeTail, handle))
                {
                    _activeTail = null;
                }
            }

            handle.DisposeCtsOnce();

            // Flush any lines buffered in the 50ms staging window before marking the stream paused.
            Context.Dispatcher.Post(() =>
            {
                FlushPendingBatches();
                if (Volatile.Read(ref _activeTail) is null)
                {
                    IsStreaming = false;
                }
            });
        }
    }

    private void ResetRawDecodeState(int generation)
    {
        lock (_rawDecodeLock)
        {
            _rawDecoder = Encoding.UTF8.GetDecoder();
            _rawPartialLine = string.Empty;
            _rawDecodeGeneration = generation;
        }
    }

    private void DecodeRawBase64Chunk(string base64, int generation, List<LogLineViewModel> target)
    {
        if (string.IsNullOrEmpty(base64))
        {
            return;
        }

        byte[] decoded = Convert.FromBase64String(base64);
        if (decoded.Length == 0)
        {
            return;
        }

        lock (_rawDecodeLock)
        {
            if (generation != _rawDecodeGeneration)
            {
                if (generation != Volatile.Read(ref _sourceGeneration))
                {
                    return;
                }

                _rawDecoder = Encoding.UTF8.GetDecoder();
                _rawPartialLine = string.Empty;
                _rawDecodeGeneration = generation;
            }

            int charCount = _rawDecoder.GetCharCount(decoded, 0, decoded.Length, flush: false);
            string chunkText;
            if (charCount == 0)
            {
                chunkText = string.Empty;
            }
            else
            {
                char[] chars = ArrayPool<char>.Shared.Rent(charCount);
                try
                {
                    int written = _rawDecoder.GetChars(decoded, 0, decoded.Length, chars, 0, flush: false);
                    chunkText = new string(chars, 0, written);
                }
                finally
                {
                    ArrayPool<char>.Shared.Return(chars);
                }
            }

            if (chunkText.Length == 0)
            {
                return;
            }

            string combined = _rawPartialLine.Length == 0 ? chunkText : string.Concat(_rawPartialLine, chunkText);
            int start = 0;
            int nl;
            while ((nl = combined.IndexOf('\n', start)) >= 0)
            {
                string line = combined[start..nl].TrimEnd('\r');
                start = nl + 1;
                if (line.Length == 0)
                {
                    continue;
                }

                string clean = GatewayFormatters.StripAnsi(line);
                target.Add(new LogLineViewModel(
                    string.Empty,
                    string.Empty,
                    "RAW",
                    clean,
                    clean,
                    GatewayFormatters.RawTone(clean),
                    IsRaw: true));
            }

            _rawPartialLine = start < combined.Length ? combined[start..] : string.Empty;
        }
    }

    private static void AddPlainTextLines(string rawText, List<LogLineViewModel> target)
    {
        foreach (string rawLine in rawText.Split('\n'))
        {
            string trimmed = rawLine.TrimEnd('\r');
            if (trimmed.Length == 0)
            {
                continue;
            }

            string clean = GatewayFormatters.StripAnsi(trimmed);
            target.Add(new LogLineViewModel(
                string.Empty,
                string.Empty,
                "RAW",
                clean,
                clean,
                GatewayFormatters.RawTone(clean),
                IsRaw: true));
        }
    }

    private void ClearLines()
    {
        DiscardPendingBatches();
        lock (_bufferLock)
        {
            ClearRingLocked();
            VisibleLines.Clear();
            SelectedLine = null;
            UpdateLineCountSummary();
        }
    }

    private void RebuildVisibleLines()
    {
        lock (_bufferLock)
        {
            string filter = KeywordFilter.Trim();
            var filtered = new List<LogLineViewModel>(_ring.Count);
            bool selectedStillVisible = false;
            LogLineViewModel? selected = SelectedLine;

            foreach (LogLineViewModel line in _ring)
            {
                if (MatchesAllFilters(line, filter))
                {
                    filtered.Add(line);
                    if (selected is not null && ReferenceEquals(line, selected))
                    {
                        selectedStillVisible = true;
                    }
                }
            }

            VisibleLines.ReplaceAll(filtered);

            if (selected is not null && !selectedStillVisible)
            {
                SelectedLine = null;
            }

            UpdateLineCountSummary();
        }
    }

    private void RebuildSourceOptions()
    {
        Sources.Clear();
        foreach (LogSourceDto source in _sourceDtos)
        {
            if (string.Equals(source.Id, JournalSourceId, StringComparison.OrdinalIgnoreCase))
            {
                Sources.Add(new LogSourceOption(JournalSourceId, Tr.JournalSourceLabel, Tr.JournalSourceDetail));
            }
            else if (string.Equals(source.Id, ClientEventsSourceId, StringComparison.OrdinalIgnoreCase))
            {
                Sources.Add(new LogSourceOption(ClientEventsSourceId, Tr.ClientEventsSourceLabel, Tr.ClientEventsSourceDetail));
            }
            else
            {
                Sources.Add(new LogSourceOption(source.Id, source.Id, FormatSourceDetail(source)));
            }
        }

        OnPropertyChanged(nameof(SelectedSourceIndex));
    }

    private static string FormatSourceDetail(LogSourceDto source)
    {
        string size = GatewayFormatters.FormatBytes(source.Bytes);
        return source.Modified is > 0
            ? $"{size} · {GatewayFormatters.FormatTime(source.Modified)}"
            : size;
    }

    private void UpdateLineCountSummary()
    {
        int warns;
        int errors;
        int visibleCount;
        int bufferedCount;
        lock (_bufferLock)
        {
            warns = _bufferedWarnCount;
            errors = _bufferedErrorCount;
            visibleCount = VisibleLines.Count;
            bufferedCount = _ring.Count;
        }

        WarnCount = warns;
        ErrorCount = errors;
        LineCountSummary = Tr.LogLineCount(visibleCount, bufferedCount);
        OnPropertyChanged(nameof(HasVisibleLines));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(BufferedLineCount));
    }

    private void UpdateSelectedLineDetails()
    {
        LogLineViewModel? line = SelectedLine;
        ExpandedJsonText = line is null ? string.Empty
            : line.IsRaw ? line.RawJsonOrLine
            : IndentJson(line.RawJsonOrLine);
        SelectedLineTitle = line is null ? string.Empty : line.IsRaw ? Tr.RawLineEvent : line.EventText;
        SelectedLineTime = line?.TimestampText ?? string.Empty;
    }

    protected override void OnLanguageChanged()
    {
        RebuildSourceOptions();
        UpdateLineCountSummary();
        UpdateSelectedLineDetails();
        DebugLogging.OnLanguageChanged();
    }

    private static bool IsDuplicateRawJournal(LogSourceDto source) =>
        string.Equals(source.Kind, "raw_journal", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(source.Id, "management", StringComparison.OrdinalIgnoreCase);

    private static List<LogSourceDto> BuildDefaultSourceDtos() =>
    [
        new LogSourceDto { Id = JournalSourceId },
        new LogSourceDto { Id = ClientEventsSourceId, Kind = "local" },
    ];

    private static LogLineViewModel FormatJournalEntry(JournalEntryDto entry)
    {
        long? ts = entry.Record.TryGetValue("timestamp", out JsonElement tsEl) && tsEl.ValueKind == JsonValueKind.Number && tsEl.TryGetInt64(out long v)
            ? v
            : null;
        string ev = entry.Record.TryGetValue("event", out JsonElement evEl) && evEl.ValueKind == JsonValueKind.String
            ? evEl.GetString() ?? string.Empty
            : string.Empty;
        string evLabel = GatewayFormatters.EventDisplayLabel(entry.Record);
        string summary = GatewayFormatters.SummarizeJournal(entry.Record);
        string rawJson = JsonSerializer.Serialize(entry.Record, AcpJsonContext.Default.DictionaryStringJsonElement);
        string? requestId = ReadOptionalString(entry.Record, "request_id") ?? ReadOptionalString(entry.Record, "request");
        string? accountId = ReadOptionalString(entry.Record, "account_id") ?? ReadOptionalString(entry.Record, "account");
        long? httpStatus = entry.Record.TryGetValue("status", out JsonElement stEl) && stEl.ValueKind == JsonValueKind.Number && stEl.TryGetInt64(out long statusVal)
            ? statusVal
            : null;
        return new LogLineViewModel(
            entry.Cursor,
            GatewayFormatters.FormatTime(ts),
            evLabel,
            summary,
            rawJson,
            GatewayFormatters.JournalTone(entry.Record),
            IsRaw: false,
            EventName: ev,
            Level: GatewayFormatters.JournalLevel(entry.Record),
            Category: GatewayFormatters.JournalCategory(ev),
            RequestId: requestId,
            AccountId: accountId,
            HttpStatus: httpStatus,
            IsRoutineHttp: GatewayFormatters.IsRoutineHttpRequest(entry.Record));
    }

    private static string? ReadOptionalString(IReadOnlyDictionary<string, JsonElement> record, string key)
    {
        if (record.TryGetValue(key, out JsonElement el) && el.ValueKind == JsonValueKind.String)
        {
            string? val = el.GetString();
            if (!string.IsNullOrWhiteSpace(val))
            {
                return val;
            }
        }

        return null;
    }

    private bool MatchesAllFilters(LogLineViewModel line, string keyword)
    {
        // Trace focus filters (active only on structured entries when set).
        if (!string.IsNullOrEmpty(FocusedRequestId) &&
            !string.Equals(line.RequestId, FocusedRequestId, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(FocusedAccountId) &&
            !string.Equals(line.AccountId, FocusedAccountId, StringComparison.Ordinal))
        {
            return false;
        }

        // Hide routine http_request <400 unless focusing on a specific request trace.
        if (HideRoutineHttp && string.IsNullOrEmpty(FocusedRequestId) && line.IsRoutineHttp)
        {
            return false;
        }

        // Level filter.
        switch (SelectedLevelFilter)
        {
            case LogLevelFilter.WarnAndError:
                if (line.Tone is not (SemanticTone.Caution or SemanticTone.Critical))
                {
                    return false;
                }

                break;
            case LogLevelFilter.ErrorOnly:
                if (line.Tone != SemanticTone.Critical)
                {
                    return false;
                }

                break;
        }

        // Category filter (applies to journal events).
        if (IsJournalSource && !line.IsRaw && SelectedCategory != LogEventCategory.All && line.Category != SelectedCategory)
        {
            return false;
        }

        // Keyword filter.
        if (string.IsNullOrEmpty(keyword))
        {
            return true;
        }

        return line.SummaryText.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
               line.EventText.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
               line.EventName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
               (!string.IsNullOrEmpty(line.RequestId) && line.RequestId.Contains(keyword, StringComparison.OrdinalIgnoreCase)) ||
               (!string.IsNullOrEmpty(line.AccountId) && line.AccountId.Contains(keyword, StringComparison.OrdinalIgnoreCase)) ||
               line.RawJsonOrLine.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        Context.Settings.Changed -= OnClientSettingsChanged;

        ITimer? batchTimer;
        lock (_pendingBatchLock)
        {
            _disposed = true;
            _batchFlushScheduled = false;
            _pendingLines.Clear();
            _pendingNextCursor = null;
            batchTimer = _batchFlushTimer;
            _batchFlushTimer = null;
        }

        ITimer? keywordTimer;
        lock (_keywordTimerLock)
        {
            _keywordFilterPending = false;
            keywordTimer = _keywordDebounceTimer;
            _keywordDebounceTimer = null;
        }

        batchTimer?.Dispose();
        keywordTimer?.Dispose();
        DebugLogging.Dispose();

        await StopTailAsync().ConfigureAwait(false);
    }
}
