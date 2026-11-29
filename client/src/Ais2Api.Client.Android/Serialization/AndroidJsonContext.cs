// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json.Serialization;

namespace Ais2Api.Client.Android.Serialization;

public sealed record AndroidKeystoreVaultEntry
{
    public required string IvBase64 { get; init; }
    public required string CiphertextBase64 { get; init; }
}

public sealed record AndroidKeystoreVaultDocument
{
    public int Version { get; init; } = 1;
    public Dictionary<string, AndroidKeystoreVaultEntry> Entries { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 100% reflection-free System.Text.Json source generation context for Android host storage.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(AndroidKeystoreVaultEntry))]
[JsonSerializable(typeof(AndroidKeystoreVaultDocument))]
public partial class AndroidJsonContext : JsonSerializerContext
{
}
