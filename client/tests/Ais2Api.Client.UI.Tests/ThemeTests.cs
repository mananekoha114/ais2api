// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.Themes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

public sealed class AccentPaletteTests
{
    private static readonly Color LightSurface = Color.Parse("#F3F3F3");
    private static readonly Color DarkSurface = Color.Parse("#202020");

    public static TheoryData<string> SystemAccents => new()
    {
        "#0078D4", "#E81123", "#FFB900", "#107C10", "#00B7C3", "#FF8C00", "#8E8CD8", "#767676", "#000000", "#FFFFFF",
    };

    [Fact]
    public void PresetsCopyTheWebUiValues()
    {
        Assert.Equal(Color.Parse("#0078D4"), AccentPalette.Blue.Swatch);
        Assert.Equal(Color.Parse("#005FB8"), AccentPalette.Blue.LightFill);
        Assert.Equal(Color.Parse("#003E92"), AccentPalette.Blue.LightText);
        Assert.Equal(Color.Parse("#60CDFF"), AccentPalette.Blue.DarkFill);
        Assert.Equal(Color.Parse("#99EBFF"), AccentPalette.Blue.DarkText);
        Assert.Equal(Color.Parse("#8A63D2"), AccentPalette.Blue.Alt);
        Assert.Equal(Color.Parse("#B0004A"), AccentPalette.Plum.LightFill);
        Assert.Equal(Color.Parse("#A9C1DE"), AccentPalette.Slate.DarkFill);

        Assert.Same(AccentPalette.Blue, AccentPalette.ForPreset(ClientAccent.System));
        Assert.Equal(5, AccentPalette.PresetAccents.Distinct().Count());
        Assert.DoesNotContain(ClientAccent.System, AccentPalette.PresetAccents);
        Assert.Equal(5, AccentPalette.PresetAccents.Select(AccentPalette.ForPreset).Distinct().Count());
    }

    [Fact]
    public void EveryPresetMeetsTheContrastTargetsUsedForSystemAccents()
    {
        foreach (ClientAccent accent in AccentPalette.PresetAccents)
        {
            AssertReadable(AccentPalette.ForPreset(accent), accent.ToString());
        }
    }

    [Theory]
    [MemberData(nameof(SystemAccents))]
    public void SystemAccentPalettesAreReadableAndKeepTheHue(string hex)
    {
        Color accent = Color.Parse(hex);
        AccentPalette palette = AccentPalette.FromSystemAccent(accent);

        Assert.Equal(accent, palette.Swatch);
        AssertReadable(palette, hex);

        HslColor source = accent.ToHsl();
        if (source.S > 0.3 && source.L is > 0.1 and < 0.9)
        {
            foreach (Color derived in new[] { palette.LightFill, palette.DarkFill })
            {
                double distance = Math.Abs(derived.ToHsl().H - source.H) % 360;
                Assert.True(Math.Min(distance, 360 - distance) < 8, $"{hex}: hue drifted to {derived}.");
            }
        }
    }

    [Theory]
    [InlineData("blue")]
    [InlineData("teal")]
    [InlineData("purple")]
    [InlineData("plum")]
    [InlineData("slate")]
    public void WinUiShadesPutThePaletteInTheSlotsEachThemeReads(string preset)
    {
        AccentPalette palette = preset switch
        {
            "teal" => AccentPalette.Teal,
            "purple" => AccentPalette.Purple,
            "plum" => AccentPalette.Plum,
            "slate" => AccentPalette.Slate,
            _ => AccentPalette.Blue,
        };
        var (baseColor, dark1, dark2, dark3, light1, light2, light3) = palette.WinUiShades();
        Assert.Equal(palette.Swatch, baseColor);
        Assert.Equal(palette.LightFill, dark1);
        Assert.Equal(palette.LightText, dark2);
        Assert.Equal(palette.DarkFill, light2);
        Assert.Equal(palette.DarkText, light3);

        // The ramp runs from dark to light like the WinUI accent shades.
        double[] lightness = [.. new[] { dark3, dark2, dark1, baseColor, light1, light2, light3 }.Select(static c => c.ToHsl().L)];
        Assert.Equal(lightness.Order(), lightness);
    }

    [Fact]
    public void ResolvePaletteUsesPresetsAndFallsBackToBlueWithoutASystemAccent()
    {
        Assert.Same(AccentPalette.Teal, AvaloniaThemeService.ResolvePalette(ClientAccent.Teal, Color.Parse("#E81123")));
        Assert.Same(AccentPalette.Blue, AvaloniaThemeService.ResolvePalette(ClientAccent.System, systemAccent: null));
        Assert.Equal(
            AccentPalette.FromSystemAccent(Color.Parse("#E81123")),
            AvaloniaThemeService.ResolvePalette(ClientAccent.System, Color.Parse("#E81123")));
    }

    private static void AssertReadable(AccentPalette palette, string name)
    {
        Assert.True(AccentPalette.Contrast(palette.LightFill, Colors.White) >= 5.5, $"{name}: white on {palette.LightFill}");
        Assert.True(AccentPalette.Contrast(palette.LightText, LightSurface) >= 7.0, $"{name}: {palette.LightText} on the light surface");
        Assert.True(AccentPalette.Contrast(palette.DarkFill, Colors.Black) >= 9.5, $"{name}: black on {palette.DarkFill}");
        Assert.True(AccentPalette.Contrast(palette.DarkText, DarkSurface) >= 11.0, $"{name}: {palette.DarkText} on the dark surface");

        // Contrast against black grows with lightness: text is darker than the fill in the light theme
        // and lighter than the fill in the dark theme.
        Assert.True(AccentPalette.Contrast(palette.LightText, Colors.Black) <= AccentPalette.Contrast(palette.LightFill, Colors.Black), name);
        Assert.True(AccentPalette.Contrast(palette.DarkText, Colors.Black) >= AccentPalette.Contrast(palette.DarkFill, Colors.Black), name);
    }
}

/// <summary>A system accent that can change, as when the user picks a new Windows accent color.</summary>
internal sealed class FakeAccentSource(Color? accent) : ISystemAccentSource
{
    private Action? _changed;

    public Color? Accent { get; private set; } = accent;

    public int SubscriberCount { get; private set; }

    public event Action? Changed
    {
        add
        {
            _changed += value;
            SubscriberCount++;
        }

        remove
        {
            _changed -= value;
            SubscriberCount--;
        }
    }

    public void ChangeAccent(Color accent)
    {
        Accent = accent;
        _changed?.Invoke();
    }
}

/// <summary>
/// Theme resources on the real application: the design tokens against Fluent2Theme's WinUI 3
/// tokens, accent colors per theme variant, the accent button, and every style class of the design system.
/// </summary>
[Collection(HeadlessCollection.Name)]
public sealed partial class ThemeResourceTests(HeadlessSessionFixture fixture)
{
    public static TheoryData<string> Variants => new() { "Light", "Dark" };

    /// <summary>
    /// Design tokens and the Fluent2Theme (WinUI 3) brushes the standard controls paint with. The
    /// client's own controls use the tokens, so a drift would make them stand out from the rest.
    /// </summary>
    private static readonly (string Token, string WinUi)[] TokenPairs =
    [
        ("Ais.TextPrimaryBrush", "TextFillColorPrimaryBrush"),
        ("Ais.TextSecondaryBrush", "TextFillColorSecondaryBrush"),
        ("Ais.TextTertiaryBrush", "TextFillColorTertiaryBrush"),
        ("Ais.TextDisabledBrush", "TextFillColorDisabledBrush"),
        ("Ais.TextOnAccentBrush", "TextOnAccentFillColorPrimaryBrush"),
        ("Ais.TextOnAccentSecondaryBrush", "TextOnAccentFillColorSecondaryBrush"),
        ("Ais.SolidBaseBrush", "SolidBackgroundFillColorBaseBrush"),
        ("Ais.SolidSecondaryBrush", "SolidBackgroundFillColorSecondaryBrush"),
        ("Ais.SolidTertiaryBrush", "SolidBackgroundFillColorTertiaryBrush"),
        ("Ais.LayerDefaultBrush", "LayerFillColorDefaultBrush"),
        ("Ais.LayerAltBrush", "LayerFillColorAltBrush"),
        ("Ais.CardDefaultBrush", "CardBackgroundFillColorDefaultBrush"),
        ("Ais.CardSecondaryBrush", "CardBackgroundFillColorSecondaryBrush"),
        ("Ais.CardStrokeBrush", "CardStrokeColorDefaultBrush"),
        ("Ais.DividerBrush", "DividerStrokeColorDefaultBrush"),
        ("Ais.ControlDefaultBrush", "ControlFillColorDefaultBrush"),
        ("Ais.ControlSecondaryBrush", "ControlFillColorSecondaryBrush"),
        ("Ais.ControlTertiaryBrush", "ControlFillColorTertiaryBrush"),
        ("Ais.ControlDisabledBrush", "ControlFillColorDisabledBrush"),
        ("Ais.ControlInputActiveBrush", "ControlFillColorInputActiveBrush"),
        ("Ais.ControlStrokeBrush", "ControlStrokeColorDefaultBrush"),
        ("Ais.ControlStrokeSecondaryBrush", "ControlStrokeColorSecondaryBrush"),
        ("Ais.ControlStrongStrokeBrush", "ControlStrongStrokeColorDefaultBrush"),
        ("Ais.ControlStrongFillBrush", "ControlStrongFillColorDefaultBrush"),
        ("Ais.ControlAltSecondaryBrush", "ControlAltFillColorSecondaryBrush"),
        ("Ais.ControlAltTertiaryBrush", "ControlAltFillColorTertiaryBrush"),
        ("Ais.SubtleSecondaryBrush", "SubtleFillColorSecondaryBrush"),
        ("Ais.SubtleTertiaryBrush", "SubtleFillColorTertiaryBrush"),
        ("Ais.SmokeBrush", "SmokeFillColorDefaultBrush"),
        ("Ais.SuccessBrush", "SystemFillColorSuccessBrush"),
        ("Ais.SuccessBackgroundBrush", "SystemFillColorSuccessBackgroundBrush"),
        ("Ais.CautionBrush", "SystemFillColorCautionBrush"),
        ("Ais.CautionBackgroundBrush", "SystemFillColorCautionBackgroundBrush"),
        ("Ais.CriticalBrush", "SystemFillColorCriticalBrush"),
        ("Ais.CriticalBackgroundBrush", "SystemFillColorCriticalBackgroundBrush"),
        ("Ais.AttentionBackgroundBrush", "SystemFillColorAttentionBackgroundBrush"),
        ("Ais.AccentBrush", "AccentFillColorDefaultBrush"),
    ];

    [Fact]
    public Task AisTokensMatchFluent2Tokens() =>
        fixture.Session.Dispatch(() =>
        {
            Application app = Application.Current!;
            List<string> mismatches = [];
            foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                foreach ((string token, string winUi) in TokenPairs)
                {
                    Assert.True(app.TryGetResource(token, variant, out object? ours), $"{token} ({variant})");
                    Assert.True(app.TryGetResource(winUi, variant, out object? theirs), $"{winUi} ({variant})");
                    (Color, double) a = Paint(ours as IBrush, token);
                    (Color, double) b = Paint(theirs as IBrush, winUi);
                    if (a != b)
                    {
                        mismatches.Add($"{token} {a} != {winUi} {b} ({variant})");
                    }
                }
            }

            Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        }, CancellationToken.None);

    private static (Color Color, double Opacity) Paint(IBrush? brush, string what)
    {
        ISolidColorBrush solid = Assert.IsAssignableFrom<ISolidColorBrush>(brush);
        return (solid.Color, Math.Round(solid.Opacity, 3));
    }

    [Fact]
    public Task FocusedInputBorderFollowsTheAccent() =>
        fixture.Session.Dispatch(() =>
        {
            Application app = Application.Current!;
            var service = new AvaloniaThemeService();
            try
            {
                AssertFocusedBorder(AccentPalette.Blue);
                service.ApplyAccent(ClientAccent.Plum);
                AssertFocusedBorder(AccentPalette.Plum);
            }
            finally
            {
                service.ApplyAccent(ClientAccent.Blue);
            }

            void AssertFocusedBorder(AccentPalette palette)
            {
                foreach (bool dark in new[] { false, true })
                {
                    ThemeVariant variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                    Assert.True(app.TryGetResource("TextControlElevationBorderBrushFocused", variant, out object? value));
                    var brush = Assert.IsType<LinearGradientBrush>(value);
                    Assert.Contains(brush.GradientStops, stop => stop.Color == palette.FillFor(dark));
                }
            }
        }, CancellationToken.None);

    [Fact]
    public Task AccentChangesRecolorTokensAndFluentControlsInBothThemes() =>
        fixture.Session.Dispatch(() =>
        {
            Application app = Application.Current!;
            var service = new AvaloniaThemeService();
            var accentBorder = new Border { Width = 10, Height = 10 };
            accentBorder.Bind(Border.BackgroundProperty, accentBorder.GetResourceObservable("Ais.AccentBrush"));
            var accentText = new TextBlock { Text = "link", Classes = { "accent" } };
            var accentButton = new Button { Content = "Go", Classes = { "accent" } };
            var window = new Window
            {
                Width = 320,
                Height = 200,
                Content = new StackPanel { Children = { accentBorder, accentText, accentButton } },
            };
            window.Show();
            try
            {
                // Ais2ApiApp.Initialize applies blue before any service call.
                AssertAccent(AccentPalette.Blue);
                service.ApplyAccent(ClientAccent.Teal);
                Assert.Equal(ClientAccent.Teal, service.CurrentAccent);
                AssertAccent(AccentPalette.Teal);
                service.ApplyAccent(ClientAccent.Plum);
                AssertAccent(AccentPalette.Plum);
            }
            finally
            {
                window.Close();
                service.ApplyAccent(ClientAccent.Blue);
                app.RequestedThemeVariant = ThemeVariant.Default;
            }

            void AssertAccent(AccentPalette palette)
            {
                foreach (bool dark in new[] { false, true })
                {
                    app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    string variant = dark ? "dark" : "light";

                    Assert.True(app.TryGetResource(AccentResources.AccentColorKey, app.ActualThemeVariant, out object? baseColor));
                    Assert.Equal(palette.Swatch, baseColor);
                    Assert.True(app.TryGetResource("AccentFillColorDefaultBrush", app.ActualThemeVariant, out object? fill));
                    Assert.Equal(palette.FillFor(dark), SolidColor(fill as IBrush, $"AccentFillColorDefaultBrush ({variant})"));
                    Assert.True(app.TryGetResource("AccentTextFillColorPrimaryBrush", app.ActualThemeVariant, out object? text));
                    Assert.Equal(palette.TextFor(dark), SolidColor(text as IBrush, $"AccentTextFillColorPrimaryBrush ({variant})"));
                    Assert.Equal(palette.FillFor(dark), SolidColor(accentBorder.Background, $"Ais.AccentBrush ({variant})"));
                    Assert.Equal(palette.TextFor(dark), SolidColor(accentText.Foreground, $"TextBlock.accent ({variant})"));
                    Assert.Equal(palette.FillFor(dark), SolidColor(TemplatePart(accentButton).Background, $"Button.accent ({variant})"));
                }
            }
        }, CancellationToken.None);

    [Fact]
    public Task SystemAccentFollowsThePlatformUntilAPresetIsChosen() =>
        fixture.Session.Dispatch(() =>
        {
            Application app = Application.Current!;
            var source = new FakeAccentSource(Color.Parse("#E81123"));
            var service = new AvaloniaThemeService(source);
            int changes = 0;
            service.Changed += () => changes++;
            try
            {
                service.ApplyAccent(ClientAccent.System);
                Assert.Equal(1, source.SubscriberCount);
                AssertLightFill(AccentPalette.FromSystemAccent(Color.Parse("#E81123")));

                source.ChangeAccent(Color.Parse("#107C10"));
                Dispatcher.UIThread.RunJobs();
                AssertLightFill(AccentPalette.FromSystemAccent(Color.Parse("#107C10")));
                Assert.Equal(2, changes);

                service.ApplyAccent(ClientAccent.Slate);
                Assert.Equal(0, source.SubscriberCount);
                source.ChangeAccent(Color.Parse("#FFB900"));
                Dispatcher.UIThread.RunJobs();
                AssertLightFill(AccentPalette.Slate);
                Assert.Equal(3, changes);
            }
            finally
            {
                service.ApplyAccent(ClientAccent.Blue);
            }

            void AssertLightFill(AccentPalette expected)
            {
                Assert.True(app.TryGetResource("AccentFillColorDefaultBrush", ThemeVariant.Light, out object? light));
                Assert.Equal(expected.LightFill, SolidColor(light as IBrush, "light accent fill"));
                Assert.True(app.TryGetResource("AccentFillColorDefaultBrush", ThemeVariant.Dark, out object? dark));
                Assert.Equal(expected.DarkFill, SolidColor(dark as IBrush, "dark accent fill"));
            }
        }, CancellationToken.None);

    [Fact]
    public void ThemeServiceRecordsPreferencesAndRaisesChanged()
    {
        var service = new InMemoryThemeService();
        int changes = 0;
        service.Changed += () => changes++;

        service.ApplyTheme(ClientThemeMode.Dark);
        service.ApplyAccent(ClientAccent.Purple);
        service.ApplyBackdrop(false);

        Assert.Equal(ClientThemeMode.Dark, service.CurrentMode);
        Assert.Equal(ClientAccent.Purple, service.CurrentAccent);
        Assert.False(service.BackdropEnabled);
        Assert.Equal(3, changes);
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public Task DesignSystemClassesApplyTheirTokens(string theme) =>
        fixture.Session.Dispatch(() =>
        {
            Application app = Application.Current!;
            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            app.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            try
            {
                var caption = new TextBlock { Text = "caption", Classes = { "caption", "secondary" } };
                var title = new TextBlock { Text = "标题 Title", Classes = { "title" } };
                var mono = new TextBlock { Text = "req-demo-7f3a", Classes = { "mono" } };
                var subtle = new Button { Content = "subtle", Classes = { "subtle" } };
                var danger = new Button { Content = "danger", Classes = { "danger" } };
                var glyph = new FluentIcon { Icon = "add" };
                var icon = new Button { Content = glyph, Classes = { "icon" } };
                var card = new Border { Classes = { "card" }, Child = new TextBlock { Text = "card" } };
                var badgeText = new TextBlock { Text = "可用" };
                var badge = new Border { Classes = { "badge", "success" }, Child = badgeText };
                var dot = new Ellipse { Classes = { "dot", "critical" } };
                var code = new TextBlock { Text = "{ \"ok\": true }" };
                var codeBlock = new Border { Classes = { "code-block" }, Child = code };
                var segmented = new ListBox { Classes = { "segmented" }, ItemsSource = new[] { "全部", "可用", "冷却" }, SelectedIndex = 1 };
                var hyperlink = new HyperlinkButton { Content = "docs" };
                var plainButton = new Button { Content = "默认" };
                var input = new TextBox { PlaceholderText = "搜索" };

                var window = new Window
                {
                    Width = 900,
                    Height = 700,
                    Content = new StackPanel
                    {
                        Spacing = 8,
                        Children =
                        {
                            caption, title, mono, subtle, danger, icon, card, badge, dot, codeBlock, segmented, hyperlink,
                            plainButton, input,
                            new ComboBox { ItemsSource = new[] { "按模型", "按账号" }, SelectedIndex = 0 },
                            new CheckBox { Content = "选项", IsChecked = true },
                            new RadioButton { Content = "本机", IsChecked = true },
                            new ToggleSwitch { IsChecked = true },
                            new Expander { Header = "高级", IsExpanded = true, Content = new TextBlock { Text = "内容" } },
                            new Border { Classes = { "list-item" }, Child = new TextBlock { Text = "row" } },
                            new Border { Classes = { "divider" } },
                            new Border { Classes = { "skeleton" }, Width = 120 },
                            new Button { Content = "accent", Classes = { "accent", "lg" } },
                            new Button { Content = "disabled", Classes = { "danger" }, IsEnabled = false },
                            new StackPanel
                            {
                                Orientation = Orientation.Horizontal,
                                Children =
                                {
                                    new Border { Classes = { "badge" }, Child = new TextBlock { Text = "neutral" } },
                                    new Border { Classes = { "badge", "caution" }, Child = new TextBlock { Text = "caution" } },
                                    new Border { Classes = { "badge", "critical" }, Child = new TextBlock { Text = "critical" } },
                                    new Border { Classes = { "badge", "accent" }, Child = new TextBlock { Text = "accent" } },
                                    new Border { Classes = { "badge", "outline" }, Child = new TextBlock { Text = "outline" } },
                                },
                            },
                        },
                    },
                };
                window.Show();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(12, caption.FontSize);
                Assert.Equal(16, caption.LineHeight);
                Assert.Equal(Token("Ais.TextSecondaryBrush"), SolidColor(caption.Foreground, "caption"));
                Assert.Equal(28, title.FontSize);
                Assert.Equal(FontWeight.SemiBold, title.FontWeight);
                Assert.Same(Resource("Ais.FontDisplay"), title.FontFamily);
                Assert.Equal(13, mono.FontSize);
                Assert.Same(Resource("Ais.FontMono"), mono.FontFamily);

                Assert.Equal(Colors.Transparent, SolidColor(TemplatePart(subtle).Background, "Button.subtle"));
                Assert.Equal(Color.Parse("#C42B1C"), SolidColor(TemplatePart(danger).Background, "Button.danger"));
                Assert.Equal(32, icon.Bounds.Width);
                Assert.Equal(32, icon.Bounds.Height);
                Assert.Equal(new Size(16, 16), glyph.Bounds.Size);

                Assert.Equal(new CornerRadius(8), card.CornerRadius);
                Assert.Equal(new Thickness(16), card.Padding);
                Assert.Equal(Token("Ais.CardDefaultBrush"), SolidColor(card.Background, "Border.card"));
                Assert.Equal(Token("Ais.SuccessBrush"), SolidColor(badgeText.Foreground, "badge text"));
                Assert.Equal(12, badgeText.FontSize);
                Assert.Equal(Token("Ais.CriticalBrush"), SolidColor(dot.Fill, "Ellipse.dot"));
                Assert.Equal(12.5, code.FontSize);
                Assert.Equal(Token("Ais.AccentTextBrush"), SolidColor(hyperlink.Foreground, "HyperlinkButton"));
                Assert.Equal(Token("Ais.ControlDefaultBrush"), SolidColor(TemplatePart(plainButton).Background, "Button"));
                Assert.Same(Resource("ControlElevationBorderBrush"), TemplatePart(plainButton).BorderBrush);
                Assert.Same(Resource("TextControlElevationBorderBrush"), input.BorderBrush);

                ListBoxItem[] items = [.. segmented.GetVisualDescendants().OfType<ListBoxItem>()];
                Assert.Equal(3, items.Length);
                foreach (ListBoxItem item in items)
                {
                    Border indicator = item.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Indicator");
                    Assert.Equal(item.IsSelected, indicator.IsVisible);
                }

                window.Close();
                Assert.True(sink.Events.Count == 0, string.Join(Environment.NewLine, sink.Events));
            }
            finally
            {
                Logger.Sink = null;
                app.RequestedThemeVariant = ThemeVariant.Default;
            }

            Color Token(string key) => SolidColor(Resource(key) as IBrush, key);

            object? Resource(string key)
            {
                Assert.True(app.TryGetResource(key, app.ActualThemeVariant, out object? value), key);
                return value;
            }
        }, CancellationToken.None);

    private static string ThisFilePath([CallerFilePath] string path = "") => path;

    private static ContentPresenter TemplatePart(Button button) =>
        button.GetVisualDescendants().OfType<ContentPresenter>().First(static p => p.Name == "PART_ContentPresenter");

    private static Color SolidColor(IBrush? brush, string what)
    {
        ISolidColorBrush solid = Assert.IsAssignableFrom<ISolidColorBrush>(brush);
        Assert.True(solid.Opacity >= 0.999, $"{what}: unexpected brush opacity {solid.Opacity}.");
        return solid.Color;
    }
}
