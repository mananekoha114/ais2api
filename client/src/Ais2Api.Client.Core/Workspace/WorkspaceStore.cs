// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Ais2Api.Client.Core.Diagnostics;
using Ais2Api.Client.Core.Serialization;

namespace Ais2Api.Client.Core.Workspace;

/// <summary>
/// Persisted workspace state stored in <c>workspace.json</c>: saved gateway profiles,
/// the last active profile id, and whether first-run onboarding has been completed.
/// </summary>
public sealed record WorkspaceDocument
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public string? ActiveProfileId { get; set; }
    public bool OnboardingCompleted { get; set; }
    public List<GatewayProfile> Profiles { get; set; } = [];

    /// <summary>Normalizes missing version or collection fields to safe defaults.</summary>
    public WorkspaceDocument Normalize() => this with
    {
        Version = Version > 0 ? Version : CurrentVersion,
        ActiveProfileId = string.IsNullOrWhiteSpace(ActiveProfileId) ? null : ActiveProfileId.Trim(),
        Profiles = Profiles ?? [],
    };

    /// <summary>Snapshots a live <see cref="MultiGatewayWorkspace"/> into a persistable document.</summary>
    public static WorkspaceDocument FromWorkspace(MultiGatewayWorkspace workspace, bool onboardingCompleted)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        WorkspaceProfilesDocument exported = workspace.ExportProfilesDocument();
        return new WorkspaceDocument
        {
            Version = CurrentVersion,
            ActiveProfileId = exported.ActiveProfileId,
            OnboardingCompleted = onboardingCompleted,
            Profiles = exported.Profiles ?? [],
        };
    }

    /// <summary>Converts this persisted document into the profile list consumed by <see cref="MultiGatewayWorkspace.LoadProfilesDocument"/>.</summary>
    public WorkspaceProfilesDocument ToProfilesDocument() => new()
    {
        Version = Version > 0 ? Version : CurrentVersion,
        ActiveProfileId = ActiveProfileId,
        Profiles = [.. (Profiles ?? [])],
    };
}

/// <summary>
/// Reads and writes <see cref="WorkspaceDocument"/> as <c>workspace.json</c> in the client state folder.
/// Saves write to a temporary file, flush to disk, and replace atomically. Unreadable JSON or invalid/duplicate
/// profiles are moved aside to <c>workspace.json.bad</c> and defaults apply so startup is never blocked.
/// </summary>
public sealed class WorkspaceStore
{
    public const string FileName = "workspace.json";

    private readonly IClientEventLog _events;

    public WorkspaceStore(string clientStateDir, IClientEventLog? events = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientStateDir);
        FilePath = Path.Combine(clientStateDir, FileName);
        _events = events ?? ClientEventLog.Null;
    }

    public string FilePath { get; }

    /// <summary>Where a corrupt or invalid workspace file is moved for inspection.</summary>
    public string CorruptFilePath => FilePath + ".bad";

    private string TempFilePath => FilePath + ".tmp";

    /// <summary>
    /// Reads the saved workspace document, or returns an empty default when none exists.
    /// Locked or unreadable files are left alone; corrupt JSON or invalid profiles are moved to <see cref="CorruptFilePath"/>.
    /// </summary>
    public WorkspaceDocument Load()
    {
        byte[] json;
        try
        {
            json = File.ReadAllBytes(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new WorkspaceDocument();
        }

        try
        {
            WorkspaceDocument document = JsonSerializer.Deserialize(json, ClientCoreJsonContext.Default.WorkspaceDocument)
                ?? throw new JsonException("The workspace file holds null.");
            WorkspaceDocument normalized = document.Normalize();
            if (!IsValidDocument(normalized))
            {
                SetAside();
                return new WorkspaceDocument();
            }

            return normalized;
        }
        catch (JsonException)
        {
            SetAside();
            return new WorkspaceDocument();
        }
    }

    /// <summary>Writes <paramref name="document"/> atomically with the current format version.</summary>
    public void Save(WorkspaceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        WorkspaceDocument current = document.Normalize() with { Version = WorkspaceDocument.CurrentVersion };
        try
        {
            using (var stream = new FileStream(TempFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, current, ClientCoreJsonContext.Default.WorkspaceDocument);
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

    private static bool IsValidDocument(WorkspaceDocument document)
    {
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (GatewayProfile? profile in document.Profiles)
        {
            if (profile is null ||
                string.IsNullOrWhiteSpace(profile.Id) ||
                string.IsNullOrWhiteSpace(profile.Name) ||
                !Enum.IsDefined(profile.Kind) ||
                !seenIds.Add(profile.Id))
            {
                return false;
            }

            if (profile.Kind == GatewayProfileKind.LocalIpc)
            {
                if (string.IsNullOrWhiteSpace(profile.DataDir))
                {
                    return false;
                }
            }
            else if (profile.Kind == GatewayProfileKind.RemoteWss)
            {
                if (string.IsNullOrWhiteSpace(profile.RemoteEndpoint) ||
                    !Uri.TryCreate(profile.RemoteEndpoint, UriKind.Absolute, out _))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private void SetAside()
    {
        _events.Record(ClientEventLevel.Warning, "storage", "workspace_file_unreadable", ("file", FileName));
        try
        {
            File.Move(FilePath, CorruptFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Defaults still apply; the next save replaces the unreadable file.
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
