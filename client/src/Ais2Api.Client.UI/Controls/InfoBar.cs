// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Windows.Input;
using Ais2Api.Client.UI.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Inline message bar (WebUI FInfoBar): a severity icon, a bold title and a message that wrap onto
/// the next line when they do not fit, optional actions (the content) and a close button. Below
/// <see cref="CompactWidth"/> the actions move under the message, as in WinUI.
/// Closing runs <see cref="CloseCommand"/>, sets <see cref="IsOpen"/> to false and raises
/// <see cref="Closed"/>; a closed bar is hidden.
/// </summary>
[TemplatePart(CloseButtonPartName, typeof(Button))]
[PseudoClasses(InfoPseudoClass, SuccessPseudoClass, WarningPseudoClass, ErrorPseudoClass, CompactPseudoClass)]
public class InfoBar : ContentControl
{
    public const string CloseButtonPartName = "PART_CloseButton";

    /// <summary>Width below which the actions move under the message.</summary>
    public const double CompactWidth = 560;

    private const string CompactPseudoClass = ":compact";
    private const string InfoPseudoClass = ":info";
    private const string SuccessPseudoClass = ":success";
    private const string WarningPseudoClass = ":warning";
    private const string ErrorPseudoClass = ":error";

    public static readonly StyledProperty<NotificationSeverity> SeverityProperty =
        AvaloniaProperty.Register<InfoBar, NotificationSeverity>(nameof(Severity));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<InfoBar, string?>(nameof(Title));

    public static readonly StyledProperty<string?> MessageProperty =
        AvaloniaProperty.Register<InfoBar, string?>(nameof(Message));

    public static readonly StyledProperty<bool> IsClosableProperty =
        AvaloniaProperty.Register<InfoBar, bool>(nameof(IsClosable), true);

    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<InfoBar, bool>(nameof(IsOpen), true);

    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<InfoBar, ICommand?>(nameof(CloseCommand));

    public static readonly StyledProperty<object?> CloseCommandParameterProperty =
        AvaloniaProperty.Register<InfoBar, object?>(nameof(CloseCommandParameter));

    private Button? _closeButton;

    public InfoBar() => UpdateSeverity();

    /// <summary>Raised after the close button closed the bar.</summary>
    public event EventHandler? Closed;

    public NotificationSeverity Severity
    {
        get => GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public bool IsClosable
    {
        get => GetValue(IsClosableProperty);
        set => SetValue(IsClosableProperty, value);
    }

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public ICommand? CloseCommand
    {
        get => GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    public object? CloseCommandParameter
    {
        get => GetValue(CloseCommandParameterProperty);
        set => SetValue(CloseCommandParameterProperty, value);
    }

    /// <summary>Closes the bar as the close button does.</summary>
    public void Close()
    {
        if (CloseCommand is { } command && command.CanExecute(CloseCommandParameter))
        {
            command.Execute(CloseCommandParameter);
        }

        // SetCurrentValue keeps a binding on IsOpen alive, so the bar can be reopened from a view model.
        SetCurrentValue(IsOpenProperty, false);
        Closed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_closeButton is not null)
        {
            _closeButton.Click -= OnCloseButtonClick;
        }

        _closeButton = e.NameScope.Find<Button>(CloseButtonPartName);
        if (_closeButton is not null)
        {
            _closeButton.Click += OnCloseButtonClick;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SeverityProperty)
        {
            UpdateSeverity();
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        PseudoClasses.Set(CompactPseudoClass, e.NewSize.Width < CompactWidth);
    }

    private void OnCloseButtonClick(object? sender, RoutedEventArgs e) => Close();

    private void UpdateSeverity()
    {
        NotificationSeverity severity = Severity;
        PseudoClasses.Set(InfoPseudoClass, severity == NotificationSeverity.Info);
        PseudoClasses.Set(SuccessPseudoClass, severity == NotificationSeverity.Success);
        PseudoClasses.Set(WarningPseudoClass, severity == NotificationSeverity.Warning);
        PseudoClasses.Set(ErrorPseudoClass, severity == NotificationSeverity.Error);
    }
}
