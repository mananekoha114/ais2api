// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.Desktop.Tests;

/// <summary>
/// Pins the client language to Chinese for the whole test assembly, whatever the display language of
/// the machine; English cases use <see cref="Locale.Override"/>.
/// </summary>
internal static class ChineseLocale
{
#pragma warning disable CA2255 // A test assembly is where a module initializer belongs.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Pin() => Locale.Set(ClientLanguage.ZhCn);
}
