// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using Ais2Api.Acp.Client;
using Ais2Api.Acp.Models;
using Ais2Api.Acp.Serialization;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ais2Api.Client.UI.ViewModels;

public sealed record LogLineViewModel(
    string Cursor,
    string TimestampText,
    string EventText,
    string SummaryText,
    string RawJsonOrLine,
    SemanticTone Tone);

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
/// Module 7: ACP <c>logs.tail</c> binary <c>StreamChunk</c> real-time log viewer with
/// virtualized 20,000-line ring buffer, keyword filter, ANSI stripping, JSON inspector, and export.
/// </summary>
public sealed partial class LogsViewModel : ModuleViewModelBase, IAsyncDisposable
{
    public const int MaxRingLines = 20_000;

    private readonly LogRingBuffer<LogLineViewModel> _ring = new(MaxRingLines);
    private CancellationTokenSource? _tailCts;
    private Task? _tailTask;

    public LogsViewModel(UiAppContext context)
        : base(context, NavigationModule.Logs)
    {
        Sources.Add(new LogSourceDto { Id = "journal" });
    }

    public override string Title => Tr.LogsTitle;

    public ObservableCollection<LogSourceDto> Sources { get; } = [];
    public ObservableCollection<LogLineViewModel> VisibleLines { get; } = [];

    [ObservableProperty]
    private string _selectedSourceId = "journal";

    [ObservableProperty]
    private string _keywordFilter = string.Empty;

    [ObservableProperty]
    private bool _isStreaming;

    [ObservableProperty]
    private string _lineCountSummary = Tr.LogLineCount(0, 0);

    [ObservableProperty]
    private LogLineViewModel? _selectedLine;

    [ObservableProperty]
    private string _expandedJsonText = string.Empty;

    public int BufferedLineCount => _ring.Count;

    partial void OnKeywordFilterChanged(string value) => RebuildVisibleLines();

    partial void OnSelectedLineChanged(LogLineViewModel? value)
    {
        ExpandedJsonText = value?.RawJsonOrLine ?? string.Empty;
    }

    public override Task ActivateAsync(CancellationToken cancellationToken = default) => RefreshSourcesAsync();

    public override Task DeactivateAsync() => StopTailAsync();

    public static string MapTailRequestSource(string? sourceId) =>
        string.IsNullOrWhiteSpace(sourceId) || string.Equals(sourceId.Trim(), "journal", StringComparison.OrdinalIgnoreCase)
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
        Context.Dispatcher.Post(() =>
        {
            Sources.Clear();
            Sources.Add(new LogSourceDto { Id = "journal" });
            foreach (LogSourceDto s in resp.Sources)
            {
                if (!string.Equals(s.Id, "journal", StringComparison.OrdinalIgnoreCase))
                {
                    Sources.Add(s);
                }
            }

            if (!Sources.Any(s => string.Equals(s.Id, SelectedSourceId, StringComparison.Ordinal)))
            {
                SelectedSourceId = "journal";
            }
        });
    });

    [RelayCommand]
    public async Task StartTailAsync()
    {
        await StopTailAsync().ConfigureAwait(false);

        AcpSessionClient? session = GetConnectedSession();
        if (session is null)
        {
            ErrorMessage = Tr.NotConnectedToGateway;
            return;
        }

        ErrorMessage = string.Empty;
        var cts = new CancellationTokenSource();
        _tailCts = cts;
        IsStreaming = true;

        _tailTask = Task.Run(() => RunTailLoopAsync(session, SelectedSourceId, cts.Token));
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

    [RelayCommand]
    public void ClearBuffer()
    {
        _ring.Clear();
        VisibleLines.Clear();
        SelectedLine = null;
        UpdateLineCountSummary();
    }

    [RelayCommand]
    public Task ExportLogsAsync() => RunSafelyAsync(async () =>
    {
        bool isJournal = string.Equals(SelectedSourceId, "journal", StringComparison.OrdinalIgnoreCase);
        string ext = isJournal ? "jsonl" : "log";
        var sb = new StringBuilder();
        foreach (LogLineViewModel line in VisibleLines)
        {
            sb.AppendLine(line.RawJsonOrLine);
        }

        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
        bool saved = await Context.Files.SaveBytesAsync(
                Tr.ExportLogs,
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
    public void IngestStreamChunk(ReadOnlyMemory<byte> chunk)
    {
        if (chunk.IsEmpty)
        {
            return;
        }

        string text = Encoding.UTF8.GetString(chunk.Span);
        var parsedLines = new List<LogLineViewModel>();

        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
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

        if (parsedLines.Count == 0)
        {
            return;
        }

        Context.Dispatcher.Post(() =>
        {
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

    private async Task RunTailLoopAsync(AcpSessionClient session, string source, CancellationToken ct)
    {
        try
        {
            await using AcpStreamCall stream = await session.TailLogsAsync(
                    new LogsTailRequest { Source = MapTailRequestSource(source), Cursor = "0", Limit = 200 },
                    ct)
                .ConfigureAwait(false);

            await foreach (ReadOnlyMemory<byte> chunk in stream.ReadChunksAsync(ct).ConfigureAwait(false))
            {
                IngestStreamChunk(chunk);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Expected when user stops tailing; AcpStreamCall automatically sends CancelStream.
        }
        catch (Exception ex)
        {
            Context.Dispatcher.Post(() => ErrorMessage = FormatException(ex));
        }
        finally
        {
            Context.Dispatcher.Post(() => IsStreaming = false);
        }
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

        UpdateLineCountSummary();
    }

    private void UpdateLineCountSummary()
    {
        LineCountSummary = Tr.LogLineCount(VisibleLines.Count, _ring.Count);
    }

    protected override void OnLanguageChanged() => UpdateLineCountSummary();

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
                GatewayFormatters.RawTone(clean)));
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
