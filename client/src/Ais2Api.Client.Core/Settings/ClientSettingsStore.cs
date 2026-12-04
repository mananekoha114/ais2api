// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Serialization;

namespace Ais2Api.Client.Core.Settings;

/// <summary>
/// Reads and writes <see cref="ClientSettings"/> as <c>client-settings.json</c> in the client state folder.
/// Saving writes a temporary file and then replaces the old one, so a crash leaves either version whole.
/// A file that isn't valid JSON is renamed to <c>client-settings.json.bad</c> and the defaults apply;
/// unknown fields are ignored and missing ones take their defaults.
/// </summary>
public sealed class ClientSettingsStore
{
    public const string FileName = "client-settings.json";

    private readonly IClientEventLog _events;

    public ClientSettingsStore(string clientStateDir, IClientEventLog? events = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientStateDir);
        FilePath = Path.Combine(clientStateDir, FileName);
        _events = events ?? ClientEventLog.Null;
    }

    public string FilePath { get; }

    /// <summary>Where an unreadable settings file is moved, for the user to inspect.</summary>
    public string CorruptFilePath => FilePath + ".bad";

    private string TempFilePath => FilePath + ".tmp";

    /// <summary>
    /// The saved settings, or the defaults when there are none. A file that can't be opened (locked,
    /// no permission) is left alone; one that can't be parsed is set aside first.
    /// </summary>
    public ClientSettings Load()
    {
        byte[] json;
        try
        {
            json = File.ReadAllBytes(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ClientSettings();
        }

        try
        {
            ClientSettings settings = JsonSerializer.Deserialize(json, ClientCoreJsonContext.Default.ClientSettings)
                ?? throw new JsonException("The settings file holds null.");
            return settings.Normalize();
        }
        catch (JsonException)
        {
            SetAside();
            return new ClientSettings();
        }
    }

    /// <summary>Writes <paramref name="settings"/> with the current format version.</summary>
    /// <exception cref="IOException">The file couldn't be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder isn't writable.</exception>
    public void Save(ClientSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        ClientSettings current = settings.Normalize() with { Version = ClientSettings.CurrentVersion };
        try
        {
            using (var stream = new FileStream(TempFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, current, ClientCoreJsonContext.Default.ClientSettings);
                stream.Flush(flushToDisk: true);
            }

            File.Move(TempFilePath, FilePath, overwrite: true);
        }
        catch
        {
            TryDelete(TempFilePath);
            throw;
        }
    }

    private void SetAside()
    {
        _events.Record(ClientEventLevel.Warning, "storage", "settings_file_unreadable", ("file", FileName));
        try
        {
            File.Move(FilePath, CorruptFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The defaults still apply; the next save replaces the unreadable file.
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
}
