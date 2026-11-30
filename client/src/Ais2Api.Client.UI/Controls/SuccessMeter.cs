// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;

namespace Ais2Api.Client.UI.Controls;

/// <summary>
/// Success rate meter (WebUI SuccessMeter): a bar filled to the success ratio and the percentage
/// beside it. The fill turns caution below 90% and critical below 60%; with no requests the track
/// is neutral and the text is a dash.
/// </summary>
[PseudoClasses(WarnPseudoClass, BadPseudoClass, EmptyPseudoClass)]
public class SuccessMeter : TemplatedControl
{
    public const double GoodThreshold = 0.9;
    public const double WarnThreshold = 0.6;

    private const string WarnPseudoClass = ":warn";
    private const string BadPseudoClass = ":bad";
    private const string EmptyPseudoClass = ":empty";

    public static readonly StyledProperty<long> SuccessProperty =
        AvaloniaProperty.Register<SuccessMeter, long>(nameof(Success));

    public static readonly StyledProperty<long> FailureProperty =
        AvaloniaProperty.Register<SuccessMeter, long>(nameof(Failure));

    public static readonly DirectProperty<SuccessMeter, double> RatioProperty =
        AvaloniaProperty.RegisterDirect<SuccessMeter, double>(nameof(Ratio), static meter => meter.Ratio);

    public static readonly DirectProperty<SuccessMeter, string> PercentTextProperty =
        AvaloniaProperty.RegisterDirect<SuccessMeter, string>(nameof(PercentText), static meter => meter.PercentText);

    private double _ratio;
    private string _percentText = "—";

    public SuccessMeter() => Update();

    public long Success
    {
        get => GetValue(SuccessProperty);
        set => SetValue(SuccessProperty, value);
    }

    public long Failure
    {
        get => GetValue(FailureProperty);
        set => SetValue(FailureProperty, value);
    }

    /// <summary>Success share of all requests, 0 when there are none.</summary>
    public double Ratio
    {
        get => _ratio;
        private set => SetAndRaise(RatioProperty, ref _ratio, value);
    }

    /// <summary>The ratio as a percentage, or a dash when there are no requests.</summary>
    public string PercentText
    {
        get => _percentText;
        private set => SetAndRaise(PercentTextProperty, ref _percentText, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SuccessProperty || change.Property == FailureProperty)
        {
            Update();
        }
    }

    private void Update()
    {
        long success = Math.Max(0, Success);
        long total = success + Math.Max(0, Failure);
        Ratio = total == 0 ? 0 : (double)success / total;
        PercentText = total == 0 ? "—" : GatewayFormatters.FormatPercent(Ratio);
        PseudoClasses.Set(EmptyPseudoClass, total == 0);
        PseudoClasses.Set(WarnPseudoClass, total > 0 && Ratio is < GoodThreshold and >= WarnThreshold);
        PseudoClasses.Set(BadPseudoClass, total > 0 && Ratio < WarnThreshold);
        ToolTip.SetTip(this, Tr.SuccessAndFailures(success, Math.Max(0, Failure)));
    }
}
