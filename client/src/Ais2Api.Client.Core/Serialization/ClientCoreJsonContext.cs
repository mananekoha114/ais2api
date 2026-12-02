// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json.Serialization;
using Ais2Api.Client.Core.Settings;
using Ais2Api.Client.Core.Workspace;

namespace Ais2Api.Client.Core.Serialization;

/// <summary>
/// 100% reflection-free System.Text.Json source generation context for client workspace and settings persistence.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    WriteIndented = true)]
[JsonSerializable(typeof(GatewayProfile))]
[JsonSerializable(typeof(WorkspaceProfilesDocument))]
[JsonSerializable(typeof(WorkspaceDocument))]
[JsonSerializable(typeof(ClientSettings))]
public partial class ClientCoreJsonContext : JsonSerializerContext
{
}
