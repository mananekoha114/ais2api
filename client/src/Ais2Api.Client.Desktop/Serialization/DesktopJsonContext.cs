// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json.Serialization;

namespace Ais2Api.Client.Desktop.Serialization;

public sealed record HeadlessSmokeReport
{
    public string Status { get; init; } = "ok";
    public string Mode { get; init; } = "headless-smoke";
    public string Platform { get; init; } = string.Empty;
    public bool SupportsLocalGatewayHost { get; init; }
    public bool AcpFrameOk { get; init; }
    public bool AcpJsonOk { get; init; }
    public bool VaultCryptoOk { get; init; }
    public bool ShellViewModelOk { get; init; }
    public int ModulesCount { get; init; }
}

/// <summary>
/// 100% reflection-free System.Text.Json context for desktop credential vaults and smoke reports.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(HeadlessSmokeReport))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public partial class DesktopJsonContext : JsonSerializerContext
{
}
