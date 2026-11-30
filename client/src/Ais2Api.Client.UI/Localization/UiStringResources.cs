// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;

namespace Ais2Api.Client.UI.Localization;

/// <summary>
/// Texts that styles and control themes read as dynamic resources. Styles outlive the views a language
/// switch rebuilds, so they cannot use <c>{x:Static}</c>: the toggle switch's on and off, the InfoBar's
/// close button, and Fluent2's own text box menu (whose English defaults these keys replace).
/// </summary>
public static class UiStringResources
{
    /// <summary>Writes the texts for the current language; call again after a language switch.</summary>
    public static void Apply(IResourceDictionary resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        resources["Ais.Str.On"] = Tr.On;
        resources["Ais.Str.Off"] = Tr.Off;
        resources["Ais.Str.Close"] = Tr.Close;
        resources["StringTextFlyoutCutText"] = Tr.Cut;
        resources["StringTextFlyoutCopyText"] = Tr.Copy;
        resources["StringTextFlyoutPasteText"] = Tr.Paste;
    }
}
