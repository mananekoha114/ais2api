// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.Core.Diagnostics;

/// <summary>
/// The last lines a local gateway process wrote that are not journal records, kept in memory so an
/// unexpected exit can be recorded with what the process said before it ended (a crash message,
/// a bind error). Journal records are JSON objects and are already in the gateway's own report.
/// </summary>
public sealed class GatewayOutputTail
{
    private readonly object _lock = new();
    private readonly Queue<string> _lines = new();
    private readonly int _capacity;

    public GatewayOutputTail(int capacity = 40)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    /// <summary>Keeps <paramref name="line"/> unless it is empty or a JSON object.</summary>
    public void Add(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || IsJsonRecord(line))
        {
            return;
        }

        string kept = line.Length > 2 * DiagnosticsRedactor.MaxLineLength
            ? line[..(2 * DiagnosticsRedactor.MaxLineLength)]
            : line;
        lock (_lock)
        {
            _lines.Enqueue(kept);
            while (_lines.Count > _capacity)
            {
                _lines.Dequeue();
            }
        }
    }

    /// <summary>The last <paramref name="count"/> kept lines, oldest first (not redacted).</summary>
    public IReadOnlyList<string> Snapshot(int count = 20)
    {
        lock (_lock)
        {
            return _lines.Skip(Math.Max(0, _lines.Count - count)).ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _lines.Clear();
        }
    }

    /// <summary>Whether <paramref name="line"/> looks like a JSON object (a journal or console record).</summary>
    public static bool IsJsonRecord(string line)
    {
        ReadOnlySpan<char> trimmed = line.AsSpan().Trim();
        return trimmed.Length >= 2 && trimmed[0] == '{' && trimmed[^1] == '}';
    }
}
