// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Collections.ObjectModel;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Protocol;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// One received log line: a journal event (with its cursor, time, event label and a summary of the
/// other fields) or a line of a raw log file (<see cref="IsRaw"/>, the whole line in the summary).
/// </summary>
public sealed record LogLineViewModel(
    string Cursor,
    string TimestampText,
    string EventText,
    string SummaryText,
    string RawJsonOrLine,
    SemanticTone Tone,
    bool IsRaw = false)
{
    public bool IsCritical => Tone == SemanticTone.Critical;
    public bool IsCaution => Tone == SemanticTone.Caution;
    public bool IsEvent => !IsRaw;
}

/// <summary>A log source in the picker: the event journal or a raw log file with its size.</summary>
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

    public bool Add(T item)
    {
        bool evicted = false;
        if (_queue.Count >= Capacity)
        {
            _queue.Dequeue();
            evicted = true;
        }

        _queue.Enqueue(item);
        return evicted;
    }

    public void Clear() => _queue.Clear();

    public IReadOnlyList<T> Snapshot() => [.. _queue];
}

/// <summary>
/// The logs page: the live <c>logs.tail</c> stream of the event journal or a raw log file into a
/// 20,000-line ring buffer, with a keyword filter, the details of the selected line and the export.
/// Pausing keeps the stream's last cursor, so resuming continues after the last received line; a
/// different source starts over.
/// </summary>
public sealed partial class LogsViewModel : ModuleViewModelBase, IRefreshable, IAsyncDisposable
{
    public const int MaxRingLines = 20_000;
    public const string JournalSourceId = "journal";

    private const string StartCursor = "0";

    private static readonly JsonWriterOptions IndentedJson = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly LogRingBuffer<LogLineViewModel> _ring = new(MaxRingLines);
    private List<LogSourceDto> _sourceDtos = [new LogSourceDto { Id = JournalSourceId }];
    private CancellationTokenSource? _tailCts;
    private Task? _tailTask;

    // The cursor after the last received chunk of the current source; null starts at the beginning.
    // Only used on the UI thread.
    private string? _resumeCursor;

    // Changes with the source, so chunks still queued from the previous source's stream are dropped.
    private int _sourceGeneration;

    public LogsViewModel(UiAppContext context)
        : base(context, NavigationModule.Logs)
    {
        RebuildSourceOptions();
    }

    public override string Title => Tr.LogsTitle;

    public ObservableCollection<LogSourceOption> Sources { get; } = [];
    public ObservableCollection<LogLineViewModel> VisibleLines { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSourceIndex))]
    private string _selectedSourceId = JournalSourceId;

    [ObservableProperty]
    private string _keywordFilter = string.Empty;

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
    [NotifyPropertyChangedFor(nameof(HasSelectedLine))]
    private LogLineViewModel? _selectedLine;

    /// <summary>The selected line for the details panel: indented JSON for an event, the text for a raw line.</summary>
    [ObservableProperty]
    private string _expandedJsonText = string.Empty;

    [ObservableProperty]
    private string _selectedLineTitle = string.Empty;

    [ObservableProperty]
    private string _selectedLineTime = string.Empty;

    public int BufferedLineCount => _ring.Count;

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
    public string StreamStateText => IsStreaming ? Tr.Receiving : Tr.Paused;
    public SemanticTone StreamTone => IsStreaming ? SemanticTone.Success : SemanticTone.Neutral;

    public string EmptyText =>
        _ring.Count > 0 ? Tr.NoMatchingLines
        : IsStreaming ? Tr.WaitingForLines
        : Tr.NoLogsYet;

    partial void OnKeywordFilterChanged(string value) => RebuildVisibleLines();

    partial void OnSelectedLineChanged(LogLineViewModel? value) => UpdateSelectedLineDetails();

    partial void OnSelectedSourceIdChanged(string value)
    {
        // The lines and the cursor belong to the old source; a running stream moves to the new one.
        _sourceGeneration++;
        _resumeCursor = null;
        ClearLines();
        if (IsStreaming)
        {
            _ = StartTailAsync();
        }
    }

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshSourcesAsync();

    public Task RefreshAsync() => RefreshSourcesAsync();

    public override Task DeactivateAsync() => StopTailAsync();

    public static string MapTailRequestSource(string? sourceId) =>
        string.IsNullOrWhiteSpace(sourceId) || string.Equals(sourceId.Trim(), JournalSourceId, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : sourceId.Trim();

    [RelayCommand]
    public Task RefreshSourcesAsync() => RunSafelyAsync(async () =>
    {
        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            return;
        }

        LogSourcesResponse resp = await session.GetLogSourcesAsync().ConfigureAwait(false);
        List<LogSourceDto> sources = [new LogSourceDto { Id = JournalSourceId }];
        sources.AddRange((resp.Sources ?? []).Where(static s =>
            !string.IsNullOrWhiteSpace(s.Id) && !string.Equals(s.Id, JournalSourceId, StringComparison.OrdinalIgnoreCase)));

        Context.Dispatcher.Post(() =>
        {
            _sourceDtos = sources;
            RebuildSourceOptions();
            if (!Sources.Any(s => string.Equals(s.Id, SelectedSourceId, StringComparison.Ordinal)))
            {
                SelectedSourceId = JournalSourceId;
            }
        });
    });

    /// <summary>Starts receiving when paused and pauses when receiving.</summary>
    [RelayCommand]
    public Task ToggleTailAsync() => IsStreaming ? StopTailAsync() : StartTailAsync();

    [RelayCommand]
    public async Task StartTailAsync()
    {
        await StopTailAsync().ConfigureAwait(false);

        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            Context.Dispatcher.Post(() => ErrorMessage = Tr.NotConnectedToGateway);
            return;
        }

        var cts = new CancellationTokenSource();
        _tailCts = cts;

        // Start on the UI thread, after the chunks the stopped stream still queued there: they move
        // the cursor this stream resumes from.
        Context.Dispatcher.Post(() =>
        {
            if (!ReferenceEquals(Volatile.Read(ref _tailCts), cts))
            {
                return; // Stopped or replaced meanwhile.
            }

            ErrorMessage = string.Empty;
            IsStreaming = true;
            var request = new LogsTailRequest
            {
                Source = MapTailRequestSource(SelectedSourceId),
                Cursor = _resumeCursor ?? StartCursor,
                Limit = 200,
            };
            int generation = _sourceGeneration;
            _tailTask = Task.Run(() => RunTailLoopAsync(session, request, generation, cts));
        });
    }

    [RelayCommand]
    public async Task StopTailAsync()
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref _tailCts, null);
        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancel errors.
            }
        }

        Task? task = Interlocked.Exchange(ref _tailTask, null);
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

        cts?.Dispose();
        Context.Dispatcher.Post(() => IsStreaming = false);
    }

    /// <summary>Clears the received lines. The cursor stays, so resuming only receives newer lines.</summary>
    [RelayCommand]
    public void ClearBuffer() => ClearLines();

    [RelayCommand]
    private void CloseDetails() => SelectedLine = null;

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

    [RelayCommand]
    public Task ExportLogsAsync() => RunSafelyAsync(async () =>
    {
        bool isJournal = string.Equals(SelectedSourceId, JournalSourceId, StringComparison.OrdinalIgnoreCase);
        string ext = isJournal ? "jsonl" : "log";
        var sb = new StringBuilder();
        foreach (LogLineViewModel line in VisibleLines)
        {
            sb.AppendLine(line.RawJsonOrLine);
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
            Context.Notifications.Notify(NotificationSeverity.Success, Tr.LogsExported, Tr.LogsExportedDetail(VisibleLines.Count));
        }
    });

    /// <summary>
    /// Appends a single decoded <c>logs.tail</c> chunk (journal JSON page, raw base64 page, or plain text lines)
    /// into the 20,000-line ring buffer.
    /// </summary>
    public void IngestStreamChunk(ReadOnlyMemory<byte> chunk) => IngestStreamChunk(chunk, _sourceGeneration);

    private void IngestStreamChunk(ReadOnlyMemory<byte> chunk, int generation)
    {
        if (chunk.IsEmpty)
        {
            return;
        }

        string text = Encoding.UTF8.GetString(chunk.Span);
        var parsedLines = new List<LogLineViewModel>();
        string? nextCursor = null;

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

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("entries", out JsonElement entriesEl) &&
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
                byte[] decoded = Convert.FromBase64String(dataEl.GetString() ?? string.Empty);
                string rawText = Encoding.UTF8.GetString(decoded);
                AddRawTextLines(rawText, parsedLines);
            }
            else
            {
                AddRawTextLines(text, parsedLines);
            }
        }
        catch (JsonException)
        {
            AddRawTextLines(text, parsedLines);
        }

        if (parsedLines.Count == 0 && string.IsNullOrEmpty(nextCursor))
        {
            return;
        }

        Context.Dispatcher.Post(() =>
        {
            if (generation != _sourceGeneration)
            {
                return;
            }

            if (!string.IsNullOrEmpty(nextCursor))
            {
                _resumeCursor = nextCursor;
            }

            string filter = KeywordFilter.Trim();
            foreach (LogLineViewModel item in parsedLines)
            {
                bool evicted = _ring.Add(item);
                if (MatchesFilter(item, filter))
                {
                    if (evicted && VisibleLines.Count >= MaxRingLines)
                    {
                        VisibleLines.RemoveAt(0);
                    }

                    VisibleLines.Add(item);
                }
            }

            UpdateLineCountSummary();
        });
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

    private async Task RunTailLoopAsync(AcpSessionClient session, LogsTailRequest request, int generation, CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        try
        {
            await using AcpStreamCall stream = await session.TailLogsAsync(request, ct).ConfigureAwait(false);

            await foreach (ReadOnlyMemory<byte> chunk in stream.ReadChunksAsync(ct).ConfigureAwait(false))
            {
                IngestStreamChunk(chunk, generation);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Expected when user stops tailing; AcpStreamCall automatically sends CancelStream.
        }
        catch (Exception ex)
        {
            Context.Dispatcher.Post(() =>
            {
                ErrorMessage = FormatException(ex);

                // The file was rotated or truncated past the kept cursor: start the source over.
                if (ex is AcpException { Code: "invalid_cursor" } && generation == _sourceGeneration)
                {
                    _resumeCursor = null;
                    ClearLines();
                }
            });
        }
        finally
        {
            // A newer stream may already be running; only this one's end pauses the page.
            Context.Dispatcher.Post(() =>
            {
                if (Volatile.Read(ref _tailCts) is null || ReferenceEquals(Volatile.Read(ref _tailCts), cts))
                {
                    IsStreaming = false;
                }
            });
        }
    }

    private void ClearLines()
    {
        _ring.Clear();
        VisibleLines.Clear();
        SelectedLine = null;
        UpdateLineCountSummary();
    }

    private void RebuildVisibleLines()
    {
        string filter = KeywordFilter.Trim();
        VisibleLines.Clear();
        foreach (LogLineViewModel line in _ring.Snapshot())
        {
            if (MatchesFilter(line, filter))
            {
                VisibleLines.Add(line);
            }
        }

        if (SelectedLine is not null && !VisibleLines.Contains(SelectedLine))
        {
            SelectedLine = null;
        }

        UpdateLineCountSummary();
    }

    private void RebuildSourceOptions()
    {
        Sources.Clear();
        foreach (LogSourceDto source in _sourceDtos)
        {
            Sources.Add(string.Equals(source.Id, JournalSourceId, StringComparison.OrdinalIgnoreCase)
                ? new LogSourceOption(JournalSourceId, Tr.JournalSourceLabel, Tr.JournalSourceDetail)
                : new LogSourceOption(source.Id, source.Id, GatewayFormatters.FormatBytes(source.Bytes)));
        }

        OnPropertyChanged(nameof(SelectedSourceIndex));
    }

    private void UpdateLineCountSummary()
    {
        LineCountSummary = Tr.LogLineCount(VisibleLines.Count, _ring.Count);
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
    }

    private static LogLineViewModel FormatJournalEntry(JournalEntryDto entry)
    {
        long? ts = entry.Record.TryGetValue("timestamp", out JsonElement tsEl) && tsEl.ValueKind == JsonValueKind.Number && tsEl.TryGetInt64(out long v)
            ? v
            : null;
        string ev = entry.Record.TryGetValue("event", out JsonElement evEl) && evEl.ValueKind == JsonValueKind.String
            ? evEl.GetString() ?? string.Empty
            : string.Empty;
        string evLabel = GatewayFormatters.EventLabel(ev) ?? ev;
        string summary = GatewayFormatters.SummarizeJournal(entry.Record);
        string rawJson = JsonSerializer.Serialize(entry.Record, AcpJsonContext.Default.DictionaryStringJsonElement);
        return new LogLineViewModel(
            entry.Cursor,
            GatewayFormatters.FormatTime(ts),
            evLabel,
            summary,
            rawJson,
            GatewayFormatters.JournalTone(entry.Record));
    }

    private static void AddRawTextLines(string rawText, List<LogLineViewModel> target)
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

    private static bool MatchesFilter(LogLineViewModel line, string filter)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return true;
        }

        return line.SummaryText.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               line.EventText.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               line.RawJsonOrLine.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        await StopTailAsync().ConfigureAwait(false);
    }
}
