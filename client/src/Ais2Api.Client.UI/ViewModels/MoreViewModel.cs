// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// The "More" tab of the narrow layout: the pages without a bottom tab, plus the active gateway and
/// the local service controls that the wide layout keeps in the title bar.
/// </summary>
public sealed class MoreViewModel : ModuleViewModelBase
{
    public MoreViewModel(UiAppContext context, MainShellViewModel shell)
        : base(context, NavigationModule.More) =>
        Shell = shell ?? throw new ArgumentNullException(nameof(shell));

    public override string Title => Tr.NavMore;

    public MainShellViewModel Shell { get; }
}
