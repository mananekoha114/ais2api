// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ais2Api.Acp.Protocol;

namespace Ais2Api.Client.Core.Diagnostics;

public enum ClientEventLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// The client's own record of what went wrong, for bug reports: failed operations and connections,
/// local gateway exits and crashes. Kept on this device only and exported in a diagnostics bundle.
/// Recording never throws.
/// </summary>
public interface IClientEventLog
{
    /// <summary>Appends one event; string values are redacted before they are written.</summary>
    void Record(ClientEventLevel level, string category, string name, params (string Key, object? Value)[] fields);

    /// <summary>Appends one event describing <paramref name="exception"/> (type, ACP status and code, redacted message).</summary>
    void RecordException(string category, string name, Exception exception, params (string Key, object? Value)[] fields);

    /// <summary>Writes a crash report file for an exception that ends the process, and records a <c>crash</c> event.</summary>
    void WriteCrashReport(Exception exception, string source, bool terminating);

    /// <summary>The folder holding the event files and crash reports; null when nothing is kept on disk.</summary>
    string? Directory { get; }

    /// <summary>Deletes all events and crash reports.</summary>
    void Clear();

    /// <summary>The event lines, oldest first.</summary>
    IReadOnlyList<string> ReadLines();

    /// <summary>The crash reports, newest first, as (file name, text).</summary>
    IReadOnlyList<(string Name, string Text)> ReadCrashReports();
}

/// <summary>
/// Appends events as JSON lines to <c>events.jsonl</c>, moving it to <c>events.1.jsonl</c> at
/// <see cref="RotateBytes"/> so the two files stay under about 1 MiB. Crash reports go to
/// <c>crashes/</c>, newest <see cref="MaxCrashReports"/> kept. The same event repeated within
/// <see cref="RepeatWindow"/> is counted, not written again.
/// </summary>
public sealed class ClientEventLog : IClientEventLog
{
    public const string FolderName = "diagnostics";
    public const string FileName = "events.jsonl";
    public const string RotatedFileName = "events.1.jsonl";
    public const string CrashFolderName = "crashes";
    public const int RotateBytes = 512 * 1024;
    public const int MaxCrashReports = 5;
    public const int MaxFieldLength = 1024;
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(60);

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTimeOffset LastWritten, int Repeats)> _recent = new(StringComparer.Ordinal);
    private readonly DiagnosticsRedactor _redactor;
    private readonly TimeProvider _time;
    private readonly string _appVersion;

    /// <summary>A log that drops everything, for tests and hosts without a state folder.</summary>
    public static IClientEventLog Null { get; } = new NullClientEventLog();

    /// <param name="clientStateDir">The client state folder; events go to its <c>diagnostics</c> subfolder.</param>
    public ClientEventLog(string clientStateDir, string appVersion, DiagnosticsRedactor? redactor = null, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientStateDir);
        Directory = Path.Combine(clientStateDir, FolderName);
        _appVersion = appVersion;
        _redactor = redactor ?? DiagnosticsRedactor.Default;
        _time = time ?? TimeProvider.System;
    }

    public string Directory { get; }

    public string FilePath => Path.Combine(Directory, FileName);

    public string RotatedFilePath => Path.Combine(Directory, RotatedFileName);

    public string CrashDirectory => Path.Combine(Directory, CrashFolderName);

    public void Record(ClientEventLevel level, string category, string name, params (string Key, object? Value)[] fields)
    {
        try
        {
            DateTimeOffset now = _time.GetUtcNow();
            lock (_lock)
            {
                if (!ShouldWrite(category, name, fields, now, out int repeats))
                {
                    return;
                }

                byte[] line = Serialize(now, level, category, name, fields, repeats);
                Append(line);
            }
        }
        catch
        {
            // Recording must never disturb the client.
        }
    }

    public void RecordException(string category, string name, Exception exception, params (string Key, object? Value)[] fields)
    {
        if (exception is null)
        {
            Record(ClientEventLevel.Error, category, name, fields);
            return;
        }

        var all = new List<(string Key, object? Value)>(fields.Length + 5);
        all.AddRange(fields);
        all.AddRange(DescribeException(exception));
        Record(ClientEventLevel.Error, category, name, all.ToArray());
    }

    public void WriteCrashReport(Exception exception, string source, bool terminating)
    {
        try
        {
            DateTimeOffset now = _time.GetUtcNow();
            lock (_lock)
            {
                System.IO.Directory.CreateDirectory(CrashDirectory);
                string path = Path.Combine(CrashDirectory, $"crash-{now:yyyyMMdd-HHmmss-fff}.txt");
                File.WriteAllText(path, BuildCrashReport(exception, source, terminating, now), new UTF8Encoding(false));
                PruneCrashReports();
            }
        }
        catch
        {
            // A failed crash report must not hide the crash itself.
        }

        RecordException("crash", "unhandled_exception", exception, ("source", source), ("terminating", terminating));
    }

    public void Clear()
    {
        lock (_lock)
        {
            _recent.Clear();
            TryDelete(FilePath);
            TryDelete(RotatedFilePath);
            try
            {
                if (System.IO.Directory.Exists(CrashDirectory))
                {
                    System.IO.Directory.Delete(CrashDirectory, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The event lines, oldest first (the rotated file, then the current one).</summary>
    public IReadOnlyList<string> ReadLines()
    {
        var lines = new List<string>();
        lock (_lock)
        {
            foreach (string path in new[] { RotatedFilePath, FilePath })
            {
                try
                {
                    if (File.Exists(path))
                    {
                        lines.AddRange(File.ReadAllLines(path, Encoding.UTF8).Where(static l => l.Length > 0));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        return lines;
    }

    /// <summary>The crash report files, newest first, as (file name, text).</summary>
    public IReadOnlyList<(string Name, string Text)> ReadCrashReports()
    {
        var reports = new List<(string, string)>();
        lock (_lock)
        {
            try
            {
                if (!System.IO.Directory.Exists(CrashDirectory))
                {
                    return reports;
                }

                foreach (string path in System.IO.Directory.GetFiles(CrashDirectory, "crash-*.txt")
                             .OrderByDescending(static p => p, StringComparer.Ordinal)
                             .Take(MaxCrashReports))
                {
                    reports.Add((Path.GetFileName(path), File.ReadAllText(path, Encoding.UTF8)));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return reports;
    }

    /// <summary>The fields <see cref="RecordException"/> adds for <paramref name="exception"/>.</summary>
    public static IEnumerable<(string Key, object? Value)> DescribeException(Exception exception)
    {
        yield return ("exception", exception.GetType().FullName ?? exception.GetType().Name);
        if (exception is AcpException acp)
        {
            yield return ("status", acp.Status);
            yield return ("code", acp.Code);
        }

        yield return ("message", exception.Message);
        if (exception.InnerException is { } inner)
        {
            yield return ("inner_exception", inner.GetType().FullName ?? inner.GetType().Name);
            yield return ("inner_message", inner.Message);
        }
    }

    private bool ShouldWrite(string category, string name, (string Key, object? Value)[] fields, DateTimeOffset now, out int repeats)
    {
        var key = new StringBuilder(category).Append('|').Append(name);
        foreach ((string k, object? v) in fields)
        {
            key.Append('|').Append(k).Append('=').Append(v);
        }

        string id = key.ToString();
        repeats = 0;
        if (_recent.TryGetValue(id, out var seen))
        {
            if (now - seen.LastWritten < RepeatWindow)
            {
                _recent[id] = (seen.LastWritten, seen.Repeats + 1);
                return false;
            }

            repeats = seen.Repeats;
        }

        if (_recent.Count > 256)
        {
            _recent.Clear();
        }

        _recent[id] = (now, 0);
        return true;
    }

    private byte[] Serialize(DateTimeOffset now, ClientEventLevel level, string category, string name, (string Key, object? Value)[] fields, int repeats)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("ts", now.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteString("level", level.ToString().ToLowerInvariant());
            writer.WriteString("category", category);
            writer.WriteString("event", name);
            foreach ((string key, object? value) in fields)
            {
                if (string.IsNullOrEmpty(key) || key is "ts" or "level" or "category" or "event")
                {
                    continue;
                }

                writer.WritePropertyName(key);
                WriteValue(writer, value);
            }

            if (repeats > 0)
            {
                writer.WriteNumber("repeats", repeats);
            }

            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    private void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case int i:
                writer.WriteNumberValue(i);
                break;
            case long l:
                writer.WriteNumberValue(l);
                break;
            case double d when double.IsFinite(d):
                writer.WriteNumberValue(d);
                break;
            case TimeSpan span:
                writer.WriteNumberValue(Math.Round(span.TotalSeconds, 3));
                break;
            case Enum e:
                writer.WriteStringValue(e.ToString());
                break;
            case IEnumerable<string> lines:
                writer.WriteStartArray();
                foreach (string line in lines)
                {
                    writer.WriteStringValue(_redactor.ScrubLine(line));
                }

                writer.WriteEndArray();
                break;
            default:
                writer.WriteStringValue(_redactor.ScrubLine(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), MaxFieldLength));
                break;
        }
    }

    private void Append(byte[] line)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var info = new FileInfo(FilePath);
        if (info.Exists && info.Length + line.Length > RotateBytes)
        {
            File.Move(FilePath, RotatedFilePath, overwrite: true);
        }

        using var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        stream.Write(line);
    }

    private string BuildCrashReport(Exception exception, string source, bool terminating, DateTimeOffset now)
    {
        var text = new StringBuilder();
        text.Append("ais2api client crash report\n");
        text.Append("time: ").Append(now.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
        text.Append("version: ").Append(_appVersion).Append('\n');
        text.Append("source: ").Append(source).Append(terminating ? " (terminating)" : string.Empty).Append('\n');
        text.Append("os: ").Append(_redactor.ScrubLine(RuntimeInformation.OSDescription)).Append(' ')
            .Append(RuntimeInformation.ProcessArchitecture).Append('\n');
        text.Append("runtime: ").Append(RuntimeInformation.FrameworkDescription).Append('\n');
        text.Append('\n');
        int depth = 0;
        for (Exception? current = exception; current is not null && depth < 8; current = current.InnerException, depth++)
        {
            text.Append(depth == 0 ? "exception: " : "inner exception: ")
                .Append(current.GetType().FullName ?? current.GetType().Name).Append('\n');
            text.Append("message: ").Append(_redactor.ScrubLine(current.Message, MaxFieldLength)).Append('\n');
            if (!string.IsNullOrEmpty(current.StackTrace))
            {
                text.Append(_redactor.ScrubMultiline(current.StackTrace)).Append('\n');
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    private void PruneCrashReports()
    {
        foreach (string old in System.IO.Directory.GetFiles(CrashDirectory, "crash-*.txt")
                     .OrderByDescending(static p => p, StringComparer.Ordinal)
                     .Skip(MaxCrashReports))
        {
            TryDelete(old);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class NullClientEventLog : IClientEventLog
    {
        public string? Directory => null;
        public void Record(ClientEventLevel level, string category, string name, params (string Key, object? Value)[] fields) { }
        public void RecordException(string category, string name, Exception exception, params (string Key, object? Value)[] fields) { }
        public void WriteCrashReport(Exception exception, string source, bool terminating) { }
        public void Clear() { }
        public IReadOnlyList<string> ReadLines() => [];
        public IReadOnlyList<(string Name, string Text)> ReadCrashReports() => [];
    }
}
