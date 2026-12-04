// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// The dialog that shows a new API key once, right after it was created. Its primary button copies the
/// key and closes; nothing keeps the key after the dialog closes.
/// </summary>
public sealed partial class CreatedKeyViewModel : ObservableObject, IDialogContent
{
    private readonly UiAppContext _context;

    public CreatedKeyViewModel(UiAppContext context, string name, string secret)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        Name = name;
        Secret = secret;
    }

    public string Name { get; }

    public string Secret { get; }

    public bool CanSubmit => Secret.Length > 0;

    public string? SubmitText => Tr.CopyAndClose;

    public bool CanClose => true;

    public async Task<bool> SubmitAsync()
    {
        await _context.SystemIntegration.CopyTextAsync(Secret).ConfigureAwait(false);
        _context.Notifications.Notify(NotificationSeverity.Success, Tr.KeyCopied, Name);
        return true;
    }
}
