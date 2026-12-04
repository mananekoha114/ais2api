// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Page title and page commands, as in the Windows 11 Settings app. A sub page sets
/// <see cref="ParentTitle"/> and <see cref="ParentCommand"/> to show a breadcrumb ("Accounts › Name")
/// whose first segment goes back. The content holds the commands, shown beside the title. Below
/// <see cref="CompactWidth"/> the header is <c>:compact</c>: the title gets smaller and the commands
/// move to their own full-width row.
/// </summary>
[PseudoClasses(CompactPseudoClass)]
public class PageHeader : ContentControl
{
    /// <summary>Width below which the header switches to the compact layout.</summary>
    public const double CompactWidth = 600;

    private const string CompactPseudoClass = ":compact";

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<PageHeader, string?>(nameof(Title));

    public static readonly StyledProperty<string?> SubtitleProperty =
        AvaloniaProperty.Register<PageHeader, string?>(nameof(Subtitle));

    /// <summary>Title of the parent page; set on sub pages to show the breadcrumb.</summary>
    public static readonly StyledProperty<string?> ParentTitleProperty =
        AvaloniaProperty.Register<PageHeader, string?>(nameof(ParentTitle));

    /// <summary>Runs when the parent segment of the breadcrumb is clicked, normally going back.</summary>
    public static readonly StyledProperty<ICommand?> ParentCommandProperty =
        AvaloniaProperty.Register<PageHeader, ICommand?>(nameof(ParentCommand));

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string? ParentTitle
    {
        get => GetValue(ParentTitleProperty);
        set => SetValue(ParentTitleProperty, value);
    }

    public ICommand? ParentCommand
    {
        get => GetValue(ParentCommandProperty);
        set => SetValue(ParentCommandProperty, value);
    }

    // The header stretches to its parent, so its width never depends on the layout chosen here.
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        PseudoClasses.Set(CompactPseudoClass, e.NewSize.Width < CompactWidth);
    }
}
