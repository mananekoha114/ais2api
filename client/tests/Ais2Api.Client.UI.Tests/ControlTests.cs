// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections;
using System.Collections.Specialized;
using System.Windows.Input;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Ais2Api.Client.UI.Tests;

/// <summary>The custom controls in Ais2Api.Client.UI.Controls with their default themes.</summary>
[Collection(HeadlessCollection.Name)]
public sealed class ControlTests(HeadlessSessionFixture fixture)
{
    public static TheoryData<string> Variants => new() { "Light", "Dark" };

    [Theory]
    [MemberData(nameof(Variants))]
    public Task ToneControlsUseTheToneTokens(string theme) =>
        RunInWindow(theme, 600, panel =>
        {
            var badges = new Dictionary<SemanticTone, StatusBadge>();
            var pills = new Dictionary<SemanticTone, HealthPill>();
            foreach (SemanticTone tone in Enum.GetValues<SemanticTone>())
            {
                badges[tone] = new StatusBadge { Tone = tone, Text = tone.ToString(), Icon = "checkmark_circle" };
                pills[tone] = new HealthPill { Tone = tone, Text = tone.ToString() };
                panel.Children.Add(badges[tone]);
                panel.Children.Add(pills[tone]);
            }

            var plain = new StatusBadge { Text = "no icon" };
            panel.Children.Add(plain);
            return () =>
            {
                (SemanticTone Tone, string Background, string Foreground, string Dot)[] expected =
                [
                    (SemanticTone.Neutral, "Ais.SubtleSecondaryBrush", "Ais.TextSecondaryBrush", "Ais.NeutralStatusBrush"),
                    (SemanticTone.Success, "Ais.SuccessBackgroundBrush", "Ais.SuccessBrush", "Ais.SuccessBrush"),
                    (SemanticTone.Caution, "Ais.CautionBackgroundBrush", "Ais.CautionBadgeForegroundBrush", "Ais.CautionBrush"),
                    (SemanticTone.Critical, "Ais.CriticalBackgroundBrush", "Ais.CriticalBrush", "Ais.CriticalBrush"),
                ];
                foreach ((SemanticTone tone, string background, string foreground, string dot) in expected)
                {
                    StatusBadge badge = badges[tone];
                    Assert.Equal(22, badge.Bounds.Height);
                    Assert.Same(Resource(background), badge.Background);
                    Assert.Same(Resource(foreground), Part<TextBlock>(badge, "PART_Text").Foreground);
                    Assert.True(Part<FluentIcon>(badge, "PART_Icon").IsVisible, $"{tone} badge icon");
                    Assert.Same(Resource(dot), Part<Ellipse>(pills[tone], "PART_Dot").Fill);
                }

                Assert.False(Part<FluentIcon>(plain, "PART_Icon").IsVisible);

                // Tone changes after load restyle the template.
                badges[SemanticTone.Neutral].Tone = SemanticTone.Critical;
                Assert.Same(Resource("Ais.CriticalBackgroundBrush"), badges[SemanticTone.Neutral].Background);
            };
        });

    [Fact]
    public Task SubtleStatusBadgeColorsOnlyItsIcon() =>
        RunInWindow("Light", 600, panel =>
        {
            var subtle = new StatusBadge { Appearance = StatusBadgeAppearance.Subtle, Tone = SemanticTone.Critical, Text = "已过期", Icon = "warning" };
            var neutral = new StatusBadge { Appearance = StatusBadgeAppearance.Subtle, Text = "已禁用", Icon = "circle" };
            panel.Children.Add(subtle);
            panel.Children.Add(neutral);
            return () =>
            {
                Assert.Contains(":subtle", subtle.Classes);
                Assert.Equal(Brushes.Transparent, subtle.Background);
                Assert.Equal(new Thickness(0), subtle.Padding);
                Assert.Same(Resource("Ais.TextSecondaryBrush"), Part<TextBlock>(subtle, "PART_Text").Foreground);
                Assert.Same(Resource("Ais.CriticalBrush"), Part<FluentIcon>(subtle, "PART_Icon").Foreground);
                Assert.Same(Resource("Ais.TextSecondaryBrush"), Part<FluentIcon>(neutral, "PART_Icon").Foreground);

                // Back to the filled pill.
                subtle.Appearance = StatusBadgeAppearance.Filled;
                Assert.DoesNotContain(":subtle", subtle.Classes);
                Assert.Same(Resource("Ais.CriticalBackgroundBrush"), subtle.Background);
            };
        });

    [Theory]
    [InlineData(95L, 5L, "95.0%", "", "Ais.AccentBrush", "Ais.AccentTrackBrush")]
    [InlineData(70L, 30L, "70.0%", ":warn", "Ais.CautionBrush", "Ais.AccentTrackBrush")]
    [InlineData(10L, 90L, "10.0%", ":bad", "Ais.CriticalBrush", "Ais.AccentTrackBrush")]
    [InlineData(0L, 0L, "—", ":empty", "Ais.AccentBrush", "Ais.SubtleSecondaryBrush")]
    public Task SuccessMeterShowsRatioAndSeverity(long success, long failure, string text, string pseudoClass, string fill, string track) =>
        RunInWindow("Light", 400, panel =>
        {
            var meter = new SuccessMeter { Success = success, Failure = failure };
            panel.Children.Add(meter);
            return () =>
            {
                Assert.Equal(text, meter.PercentText);
                Assert.Equal(text, Part<TextBlock>(meter, "PART_Text").Text);
                foreach (string state in new[] { ":warn", ":bad", ":empty" })
                {
                    Assert.Equal(state == pseudoClass, meter.Classes.Contains(state));
                }

                MeterBar bar = Part<MeterBar>(meter, "PART_Bar");
                Assert.Equal(6, bar.Bounds.Height);
                Assert.Same(Resource(fill), bar.FillBrush);
                Assert.Same(Resource(track), bar.TrackBrush);
                Assert.Equal($"成功 {success} · 失败 {failure}", ToolTip.GetTip(meter));
                double expectedRatio = success + failure == 0 ? 0 : (double)success / (success + failure);
                Assert.Equal(expectedRatio, meter.Ratio, 6);
            };
        });

    [Fact]
    public Task SuccessMeterUpdatesWhenCountsChange() =>
        RunInWindow("Light", 400, panel =>
        {
            var meter = new SuccessMeter();
            panel.Children.Add(meter);
            return () =>
            {
                Assert.Contains(":empty", meter.Classes);
                meter.Success = 1;
                meter.Failure = 3;
                Assert.Equal(0.25, meter.Ratio);
                Assert.Equal("25.0%", meter.PercentText);
                Assert.Contains(":bad", meter.Classes);
                Assert.DoesNotContain(":empty", meter.Classes);
                meter.Failure = 0;
                Assert.Equal("100%", meter.PercentText);
                Assert.DoesNotContain(":bad", meter.Classes);
            };
        });

    [Theory]
    [InlineData(NotificationSeverity.Info, "Ais.AttentionBackgroundBrush", "Ais.AccentBrush", "Icon.info.filled")]
    [InlineData(NotificationSeverity.Success, "Ais.SuccessBackgroundBrush", "Ais.SuccessBrush", "Icon.checkmark_circle.filled")]
    [InlineData(NotificationSeverity.Warning, "Ais.CautionBackgroundBrush", "Ais.CautionBrush", "Icon.warning.filled")]
    [InlineData(NotificationSeverity.Error, "Ais.CriticalBackgroundBrush", "Ais.CriticalBrush", "Icon.error_circle.filled")]
    public Task InfoBarShowsTheSeverity(NotificationSeverity severity, string background, string iconBrush, string icon) =>
        RunInWindow("Dark", 600, panel =>
        {
            var bar = new InfoBar { Severity = severity, Title = "服务未就绪", Message = "没有可用账号" };
            panel.Children.Add(bar);
            return () =>
            {
                Assert.Same(Resource(background), bar.Background);
                FluentIcon glyph = Part<FluentIcon>(bar, "PART_Icon");
                Assert.Same(Resource(iconBrush), glyph.Foreground);
                Assert.Same(Resource(icon), glyph.Geometry);
                Assert.True(bar.Bounds.Height >= 48);
                Assert.False(Part<ContentPresenter>(bar, "PART_ContentPresenter").IsVisible);
            };
        });

    [Fact]
    public Task InfoBarCloseRunsTheCommandAndHides() =>
        RunInWindow("Light", 600, panel =>
        {
            var command = new RecordingCommand();
            var closable = new InfoBar { Title = "已复制", CloseCommand = command, CloseCommandParameter = "n-1" };
            var fixedBar = new InfoBar { Message = "需要重启", IsClosable = false, Content = new Button { Content = "重启" } };
            panel.Children.Add(closable);
            panel.Children.Add(fixedBar);
            return () =>
            {
                int closed = 0;
                closable.Closed += (_, _) => closed++;
                Button close = Part<Button>(closable, InfoBar.CloseButtonPartName);
                Assert.True(close.IsVisible);
                close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.Equal("n-1", Assert.Single(command.Parameters));
                Assert.False(closable.IsOpen);
                Assert.False(closable.IsVisible);
                Assert.Equal(1, closed);

                closable.IsOpen = true;
                Assert.True(closable.IsVisible);

                Assert.False(Part<Button>(fixedBar, InfoBar.CloseButtonPartName).IsVisible);
                Assert.True(Part<ContentPresenter>(fixedBar, "PART_ContentPresenter").IsVisible);
                Assert.False(Part<TextBlock>(fixedBar, "PART_Title").IsVisible);
            };
        });

    [Fact]
    public Task InfoBarMovesTheActionsUnderTheMessageWhenNarrow() =>
        RunInWindow("Light", 800, panel =>
        {
            var bar = new InfoBar
            {
                Title = "配置待重启生效",
                Message = "网关配置有改动，重启网关后才会生效。",
                IsClosable = false,
                Content = new Button { Content = "热重启本机网关" },
            };
            panel.Children.Add(bar);
            return () =>
            {
                ContentPresenter actions = Part<ContentPresenter>(bar, "PART_ContentPresenter");
                Assert.DoesNotContain(":compact", bar.Classes);
                Assert.Equal(0, Grid.GetRow(actions));
                Assert.Equal(2, Grid.GetColumn(actions));

                panel.Width = 400;
                panel.UpdateLayout();

                Assert.Contains(":compact", bar.Classes);
                Assert.Equal(1, Grid.GetRow(actions));
                Assert.Equal(1, Grid.GetColumn(actions));
                Assert.True(actions.Bounds.Top >= Part<TextBlock>(bar, "PART_Message").Bounds.Bottom);
            };
        });

    [Fact]
    public Task PageHeaderMovesCommandsBelowTheTitleWhenNarrow() =>
        RunInWindow("Light", 900, panel =>
        {
            var header = new PageHeader { Title = "账号", Subtitle = "管理 Google 账号", Content = new Button { Content = "导入" } };
            panel.Children.Add(header);
            return () =>
            {
                ContentPresenter commands = Part<ContentPresenter>(header, "PART_ContentPresenter");
                TextBlock title = Part<TextBlock>(header, "PART_Title");
                Assert.DoesNotContain(":compact", header.Classes);
                Assert.Equal(1, Grid.GetColumn(commands));
                Assert.Equal(28, title.FontSize);
                Assert.Equal(new Thickness(0, 0, 0, 24), header.Margin);

                panel.Width = 400;
                panel.UpdateLayout();

                Assert.Contains(":compact", header.Classes);
                Assert.Equal(1, Grid.GetRow(commands));
                Assert.Equal(0, Grid.GetColumn(commands));
                Assert.Equal(24, title.FontSize);
                Assert.True(commands.Bounds.Top >= title.Bounds.Bottom);
            };
        });

    [Fact]
    public Task PageHeaderShowsABreadcrumbOnSubPages() =>
        RunInWindow("Light", 900, panel =>
        {
            var top = new PageHeader { Title = "账号" };
            var command = new RecordingCommand();
            var sub = new PageHeader { Title = "备用 B", ParentTitle = "账号", ParentCommand = command };
            panel.Children.Add(top);
            panel.Children.Add(sub);
            return () =>
            {
                Assert.False(Part<Button>(top, "PART_Parent").IsVisible);
                Assert.False(Part<FluentIcon>(top, "PART_Separator").IsVisible);

                Button parent = Part<Button>(sub, "PART_Parent");
                Assert.True(parent.IsVisible);
                Assert.True(Part<FluentIcon>(sub, "PART_Separator").IsVisible);
                Assert.Equal("账号", Part<TextBlock>(sub, "PART_ParentText").Text);
                Assert.Equal(28, Part<TextBlock>(sub, "PART_ParentText").FontSize);
                Assert.True(Part<TextBlock>(sub, "PART_Title").Bounds.Left > parent.Bounds.Right);

                Assert.Same(command, parent.Command);
            };
        });

    [Fact]
    public Task SettingsCardStacksWhenNarrowOrAsked() =>
        RunInWindow("Dark", 800, panel =>
        {
            var wide = new SettingsCard { Header = "主题", Description = "跟随系统或固定浅色、深色", Icon = "dark_theme", Content = new ComboBox() };
            var stacked = new SettingsCard { Header = "监听地址", IsStacked = true, Content = new TextBox() };
            panel.Children.Add(wide);
            panel.Children.Add(stacked);
            return () =>
            {
                Assert.DoesNotContain(":stacked", wide.Classes);
                Assert.Equal(2, Grid.GetColumn(Part<Panel>(wide, "PART_ContentHost")));
                Assert.True(Part<FluentIcon>(wide, "PART_Icon").IsVisible);
                Assert.True(wide.Bounds.Height >= 68);
                Assert.Contains(":stacked", stacked.Classes);
                Assert.Equal(1, Grid.GetRow(Part<Panel>(stacked, "PART_ContentHost")));
                Assert.Equal(HorizontalAlignment.Stretch, Part<ContentPresenter>(stacked, "PART_ContentPresenter").HorizontalAlignment);
                Assert.False(Part<FluentIcon>(stacked, "PART_Icon").IsVisible);
                Assert.False(Part<TextBlock>(stacked, "PART_Description").IsVisible);

                panel.Width = 400;
                panel.UpdateLayout();
                Assert.Contains(":stacked", wide.Classes);

                panel.Width = 800;
                panel.UpdateLayout();
                Assert.DoesNotContain(":stacked", wide.Classes);
                Assert.Contains(":stacked", stacked.Classes);
            };
        });

    [Fact]
    public Task SettingsCardFollowsTheToolkitMetrics() =>
        RunInWindow("Light", 800, panel =>
        {
            var card = new SettingsCard { Header = "主题", Description = "跟随系统", Icon = "dark_theme", Content = new ToggleSwitch() };
            var value = new TextBlock { Text = "1" };
            var valueCard = new SettingsCard { Header = "账号索引", Content = value };
            panel.Children.Add(card);
            panel.Children.Add(valueCard);
            return () =>
            {
                // A value narrower than the content column sits at its right edge.
                Panel valueHost = Part<Panel>(valueCard, "PART_ContentHost");
                Assert.Equal(120, valueHost.Bounds.Width);
                Point valueEnd = value.TranslatePoint(new Point(value.Bounds.Width, 0), valueHost)!.Value;
                Assert.Equal(valueHost.Bounds.Width, valueEnd.X, 1);
                Assert.True(value.Bounds.Width < 20);

                Assert.Equal(new Thickness(16), card.Padding);
                Assert.Equal(new CornerRadius(4), card.CornerRadius);
                Assert.True(card.Bounds.Height >= 68);
                Assert.False(card.Focusable);
                FluentIcon icon = Part<FluentIcon>(card, "PART_Icon");
                Assert.Equal(20, icon.Width);
                Assert.Equal(new Thickness(2, 0, 20, 0), icon.Margin);
                Panel content = Part<Panel>(card, "PART_ContentHost");
                Assert.Equal(120, content.MinWidth);
                Assert.Equal(0, Grid.GetRow(content));
                Assert.False(Part<FluentIcon>(card, "PART_ActionIcon").IsVisible);

                // Below 476 the control moves under the text; below 286 the icon goes too.
                panel.Width = 475;
                panel.UpdateLayout();
                Assert.Contains(":stacked", card.Classes);
                Assert.DoesNotContain(":no-icon", card.Classes);
                Assert.True(icon.IsVisible);
                Assert.Equal(1, Grid.GetRow(content));

                panel.Width = 285;
                panel.UpdateLayout();
                Assert.Contains(":no-icon", card.Classes);
                Assert.False(icon.IsVisible);

                panel.Width = 476;
                panel.UpdateLayout();
                Assert.DoesNotContain(":stacked", card.Classes);
                Assert.DoesNotContain(":no-icon", card.Classes);
                Assert.Equal(0, Grid.GetRow(content));
            };
        });

    [Fact]
    public Task ClickableSettingsCardRunsItsCommand() =>
        RunInWindow("Dark", 600, panel =>
        {
            var command = new RecordingCommand();
            var clickable = new SettingsCard { Header = "日志", Icon = "document_text", IsClickEnabled = true, Command = command, CommandParameter = "logs" };
            var plain = new SettingsCard { Header = "版本", Command = command, CommandParameter = "plain" };
            panel.Children.Add(clickable);
            panel.Children.Add(plain);
            return () =>
            {
                Assert.Contains(":clickable", clickable.Classes);
                Assert.True(clickable.Focusable);
                FluentIcon action = Part<FluentIcon>(clickable, "PART_ActionIcon");
                Assert.True(action.IsVisible);
                Assert.Equal(13, action.Width);
                Assert.Equal(new Thickness(14, 0, 0, 0), action.Margin);

                Window window = WindowOf(clickable);
                window.MouseMove(CenterOf(clickable, window));
                Dispatcher.UIThread.RunJobs();
                Assert.Same(Resource("Ais.ControlSecondaryBrush"), Part<Border>(clickable, "PART_Root").Background);

                Click(clickable);
                Click(plain);
                Assert.Equal(new object?[] { "logs" }, command.Parameters);
                Assert.Same(Resource("Ais.CardDefaultBrush"), Part<Border>(plain, "PART_Root").Background);
            };
        });

    [Fact]
    public Task SettingsCardShowsCustomHeaderContentInPlaceOfItsTexts() =>
        RunInWindow("Dark", 800, panel =>
        {
            var custom = new TextBlock { Text = "Demo One" };
            var card = new SettingsCard { Header = "ignored", Icon = "people", HeaderContent = custom, IsClickEnabled = true };
            panel.Children.Add(card);
            return () =>
            {
                Assert.True(custom.IsEffectivelyVisible);
                Assert.False(Part<StackPanel>(card, "PART_Text").IsVisible);
                Assert.True(card.Bounds.Height >= 68);

                card.HeaderContent = null;
                panel.UpdateLayout();
                Assert.True(Part<StackPanel>(card, "PART_Text").IsVisible);
                Assert.False(Part<ContentPresenter>(card, "PART_HeaderPresenter").IsVisible);
            };
        });

    [Fact]
    public Task SettingsExpanderLaysOutTemplatedItemsAsRows() =>
        RunInWindow("Light", 700, panel =>
        {
            var expander = new SettingsExpander
            {
                Header = "冷却",
                IsExpanded = true,
                ItemsSource = new[] { "全局", "gemini-3.1-pro" },
                ItemTemplate = new FuncDataTemplate<string>(static (model, _) => new SettingsCard { Header = model }),
            };
            panel.Children.Add(expander);
            return () =>
            {
                SettingsCard[] rows = expander.GetVisualDescendants().OfType<SettingsCard>()
                    .Where(card => !ReferenceEquals(card, Part<SettingsCard>(expander, "PART_Header")))
                    .ToArray();
                Assert.Equal(2, rows.Length);
                Assert.All(rows, row => Assert.Contains(SettingsExpander.ItemClass, row.Classes));
                Assert.All(rows, row => Assert.Equal(new Thickness(58, 8, 44, 8), row.Padding));
                Assert.DoesNotContain(SettingsExpander.ItemClass, Part<SettingsCard>(expander, "PART_Header").Classes);
            };
        });

    [Fact]
    public Task SettingsExpanderTogglesFromItsHeader() =>
        RunInWindow("Light", 700, panel =>
        {
            var first = new SettingsCard { Header = "Firefox 后端", Content = new ComboBox() };
            var link = new SettingsCard { Header = "切换或添加网关", IsClickEnabled = true };
            var expander = new SettingsExpander { Header = "本机初始化", Description = "已就绪", Icon = "arrow_download", Items = { first, link } };
            panel.Children.Add(expander);
            return () =>
            {
                SettingsCard header = Part<SettingsCard>(expander, "PART_Header");
                Border host = Part<Border>(expander, "PART_ItemsHost");
                Assert.Contains(":clickable", header.Classes);
                Assert.Equal("chevron_down", header.ActionIcon);
                Assert.False(host.IsVisible);

                Click(header);
                panel.UpdateLayout();
                Assert.True(expander.IsExpanded);
                Assert.Contains(":expanded", expander.Classes);
                Assert.True(host.IsVisible);
                Assert.Equal(new CornerRadius(4, 4, 0, 0), header.CornerRadius);
                Assert.Equal(new CornerRadius(0, 0, 4, 4), host.CornerRadius);

                // Items become indented group rows divided by lines.
                Assert.Contains(SettingsExpander.ItemClass, first.Classes);
                Assert.Equal(new Thickness(58, 8, 44, 8), first.Padding);
                Assert.Equal(new Thickness(0, 1, 0, 0), first.BorderThickness);
                Assert.Equal(new Thickness(58, 8, 16, 8), link.Padding);
                Assert.True(first.Bounds.Height >= 52);

                Click(header);
                panel.UpdateLayout();
                Assert.False(expander.IsExpanded);
                Assert.False(host.IsVisible);
            };
        });

    [Fact]
    public Task StatTileShowsStatusAndCompactValue() =>
        RunInWindow("Light", 600, panel =>
        {
            var tile = new StatTile
            {
                Label = "可用账号",
                Value = "4 / 6",
                Caption = "2 个冷却中",
                Icon = "people",
                StatusText = "正常",
                StatusTone = SemanticTone.Success,
                StatusIcon = "checkmark_circle",
            };
            var bare = new StatTile { Label = "累计请求", Value = "12,480", Classes = { "compact" } };
            panel.Children.Add(tile);
            panel.Children.Add(bare);
            return () =>
            {
                StatusBadge status = Part<StatusBadge>(tile, "PART_Status");
                Assert.True(status.IsVisible);
                Assert.Equal(SemanticTone.Success, status.Tone);
                Assert.Same(Resource("Ais.SuccessBackgroundBrush"), status.Background);
                Assert.Equal(28, Part<TextBlock>(tile, "PART_Value").FontSize);
                Assert.Same(Resource("Ais.CardDefaultBrush"), tile.Background);
                Assert.Equal(new CornerRadius(8), tile.CornerRadius);

                // The icon leads the label on the first line.
                FluentIcon icon = Part<FluentIcon>(tile, "PART_Icon");
                TextBlock label = Part<TextBlock>(tile, "PART_Label");
                Assert.True(icon.IsVisible);
                Assert.True(icon.Bounds.Right <= label.Bounds.Left);

                Assert.False(Part<StatusBadge>(bare, "PART_Status").IsVisible);
                Assert.False(Part<FluentIcon>(bare, "PART_Icon").IsVisible);
                Assert.Equal(22, Part<TextBlock>(bare, "PART_Value").FontSize);
            };
        });

    [Fact]
    public Task ProgressRingDrawsOnlyWhileActive() =>
        RunInWindow("Light", 400, panel =>
        {
            var ring = new ProgressRing();
            panel.Children.Add(ring);
            return () =>
            {
                Arc arc = Part<Arc>(ring, "PART_Arc");
                Assert.Contains(":active", ring.Classes);
                Assert.True(arc.IsVisible);
                Assert.Equal(16, ring.Bounds.Width);
                Assert.Same(Resource("Ais.AccentBrush"), arc.Stroke);

                ring.IsActive = false;
                Assert.DoesNotContain(":active", ring.Classes);
                Assert.False(arc.IsVisible);
            };
        });

    [Fact]
    public Task ProgressRingDeactivatesWhenHiddenAncestorHiddenOrDetached() =>
        RunInWindow("Light", 400, panel =>
        {
            var container = new StackPanel();
            var ring = new ProgressRing { IsActive = true };
            container.Children.Add(ring);
            panel.Children.Add(container);
            return () =>
            {
                Assert.Contains(":active", ring.Classes);

                ring.IsVisible = false;
                Assert.DoesNotContain(":active", ring.Classes);

                ring.IsVisible = true;
                Assert.Contains(":active", ring.Classes);

                container.IsVisible = false;
                Assert.DoesNotContain(":active", ring.Classes);

                container.IsVisible = true;
                Assert.Contains(":active", ring.Classes);

                container.Children.Remove(ring);
                Assert.DoesNotContain(":active", ring.Classes);
            };
        });

    [Fact]
    public void MotionPreferences_ReducedMotionChanged_FiresOnlyOnActualTransitions()
    {
        MotionPreferences.ResetToDefaults();
        int notifications = 0;
        void OnChanged() => notifications++;
        MotionPreferences.ReducedMotionChanged += OnChanged;
        try
        {
            MotionPreferences.ReducedMotion = false;
            Assert.Equal(0, notifications);

            MotionPreferences.ReducedMotion = true;
            Assert.Equal(1, notifications);

            MotionPreferences.ReducedMotion = true;
            Assert.Equal(1, notifications);

            MotionPreferences.ReducedMotion = false;
            Assert.Equal(2, notifications);

            MotionPreferences.ReducedMotion = false;
            Assert.Equal(2, notifications);
        }
        finally
        {
            MotionPreferences.ReducedMotionChanged -= OnChanged;
            MotionPreferences.ResetToDefaults();
        }
    }

    [Fact]
    public Task ProgressRingStopsAnimatingOnReducedMotionOrMinimize() =>
        RunInWindow("Light", 400, panel =>
        {
            MotionPreferences.ResetToDefaults();
            var ring = new ProgressRing { IsActive = true };
            panel.Children.Add(ring);
            return () =>
            {
                try
                {
                    Arc arc = Part<Arc>(ring, "PART_Arc");
                    Window window = WindowOf(ring);
                    Assert.Contains(":active", ring.Classes);
                    Assert.True(arc.IsVisible);

                    MotionPreferences.ReducedMotion = true;
                    Assert.DoesNotContain(":active", ring.Classes);
                    Assert.True(arc.IsVisible);

                    MotionPreferences.ReducedMotion = false;
                    Assert.Contains(":active", ring.Classes);

                    window.WindowState = WindowState.Minimized;
                    Assert.DoesNotContain(":active", ring.Classes);
                    Assert.True(arc.IsVisible);

                    window.WindowState = WindowState.Normal;
                    Assert.Contains(":active", ring.Classes);

                    ring.IsActive = false;
                    Assert.DoesNotContain(":active", ring.Classes);
                    Assert.False(arc.IsVisible);
                }
                finally
                {
                    MotionPreferences.ResetToDefaults();
                }
            };
        });

    [Fact]
    public Task SkeletonMotion_PulsesOnlyWhileAttachedVisibleUnminimizedAndMotionAllowed() =>
        RunInWindow("Light", 400, panel =>
        {
            MotionPreferences.ResetToDefaults();
            var container = new StackPanel();
            var skeleton = new Border { Classes = { "skeleton" }, Width = 120 };
            container.Children.Add(skeleton);
            panel.Children.Add(container);
            return () =>
            {
                try
                {
                    Window window = WindowOf(skeleton);
                    Assert.True(SkeletonMotion.GetEnabled(skeleton));
                    Assert.Contains(SkeletonMotion.PulsingClass, skeleton.Classes);

                    skeleton.IsVisible = false;
                    Assert.DoesNotContain(SkeletonMotion.PulsingClass, skeleton.Classes);

                    skeleton.IsVisible = true;
                    Assert.Contains(SkeletonMotion.PulsingClass, skeleton.Classes);

                    container.IsVisible = false;
                    Assert.DoesNotContain(SkeletonMotion.PulsingClass, skeleton.Classes);

                    container.IsVisible = true;
                    Assert.Contains(SkeletonMotion.PulsingClass, skeleton.Classes);

                    MotionPreferences.ReducedMotion = true;
                    Assert.DoesNotContain(SkeletonMotion.PulsingClass, skeleton.Classes);

                    MotionPreferences.ReducedMotion = false;
                    Assert.Contains(SkeletonMotion.PulsingClass, skeleton.Classes);

                    window.WindowState = WindowState.Minimized;
                    Assert.DoesNotContain(SkeletonMotion.PulsingClass, skeleton.Classes);

                    window.WindowState = WindowState.Normal;
                    Assert.Contains(SkeletonMotion.PulsingClass, skeleton.Classes);

                    skeleton.Classes.Remove("skeleton");
                    Assert.False(SkeletonMotion.GetEnabled(skeleton));
                    Assert.DoesNotContain(SkeletonMotion.PulsingClass, skeleton.Classes);

                    skeleton.Classes.Add("skeleton");
                    Assert.True(SkeletonMotion.GetEnabled(skeleton));
                    Assert.Contains(SkeletonMotion.PulsingClass, skeleton.Classes);

                    container.Children.Remove(skeleton);
                    Assert.DoesNotContain(SkeletonMotion.PulsingClass, skeleton.Classes);

                    // Toggling ReducedMotion while detached must not re-enable pulsing.
                    MotionPreferences.ReducedMotion = true;
                    MotionPreferences.ReducedMotion = false;
                    Assert.DoesNotContain(SkeletonMotion.PulsingClass, skeleton.Classes);
                }
                finally
                {
                    MotionPreferences.ResetToDefaults();
                }
            };
        });

    [Fact]
    public Task EmptyStateHidesTheMissingParts() =>
        RunInWindow("Dark", 600, panel =>
        {
            var empty = new EmptyState { Icon = "key_multiple", Title = "还没有密钥" };
            var full = new EmptyState { Icon = "key_multiple", Title = "还没有密钥", Message = "创建一个密钥", Content = new Button { Content = "创建" } };
            panel.Children.Add(empty);
            panel.Children.Add(full);
            return () =>
            {
                Assert.NotNull(Part<FluentIcon>(empty, "PART_Icon").Geometry);
                Assert.False(Part<TextBlock>(empty, "PART_Message").IsVisible);
                Assert.False(Part<ContentPresenter>(empty, "PART_ContentPresenter").IsVisible);
                Assert.True(Part<TextBlock>(full, "PART_Message").IsVisible);
                Assert.True(Part<ContentPresenter>(full, "PART_ContentPresenter").IsVisible);
            };
        });

    [Fact]
    public Task SparklineFollowsItsCollectionOnlyWhileAttached() =>
        fixture.Session.Dispatch(() =>
        {
            var first = new CountingSeries([1, 3, 2, 5]);
            var second = new CountingSeries([0, 0, 0]);
            var line = new Sparkline { Values = first, Width = 120, Height = 24 };
            Assert.Equal(0, first.Subscribers);

            var window = new Window { Width = 300, Height = 100, Content = line };
            window.Show();
            window.UpdateLayout();
            Assert.Equal(1, first.Subscribers);
            Assert.Same(Resource("Ais.AccentBrush"), line.Stroke);

            line.Values = second;
            Assert.Equal(0, first.Subscribers);
            Assert.Equal(1, second.Subscribers);

            window.Content = null;
            Assert.Equal(0, second.Subscribers);
            window.Close();
        }, CancellationToken.None);

    [Fact]
    public Task ChartControlsRenderEdgeCases() =>
        fixture.Session.Dispatch(() =>
        {
            IReadOnlyList<double>?[] series = [null, [], [4], [2, 2, 2], [-3, 1, 4, -1], [double.MaxValue, 0]];
            using var bitmap = new RenderTargetBitmap(new PixelSize(120, 24));
            foreach (IReadOnlyList<double>? values in series)
            {
                var line = new Sparkline { Values = values, Stroke = Brushes.Black, Fill = Brushes.Gray };
                line.Measure(new Size(120, 24));
                line.Arrange(new Rect(0, 0, 120, 24));
                bitmap.Render(line);
            }

            foreach (double value in new[] { -1, 0, 0.004, 0.5, 1, 2, double.NaN })
            {
                var bar = new MeterBar { Value = value, TrackBrush = Brushes.Gray, FillBrush = Brushes.Black };
                Assert.InRange(bar.Value, 0, 1);
                bar.Measure(new Size(120, 6));
                bar.Arrange(new Rect(0, 0, 120, 6));
                bitmap.Render(bar);
            }
        }, CancellationToken.None);

    [Fact]
    public Task SegmentedListBelowTheFoldLeavesThePageScrollAlone() =>
        fixture.Session.Dispatch(() =>
        {
            // The usage page has a segmented list below the first screen; selecting in it must not
            // scroll the page there when the page opens.
            var list = new ListBox { Classes = { "segmented" }, ItemsSource = new[] { "a", "b", "c" } };
            var page = new ScrollViewer { Content = new StackPanel { Children = { new Border { Height = 1200 }, list } } };
            var window = new Window { Width = 400, Height = 300, Content = page };
            window.Show();
            list.SelectedIndex = 2;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, page.Offset.Y);

            list.SelectedIndex = 1;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, page.Offset.Y);
            window.Close();
        }, CancellationToken.None);

    [Fact]
    public Task TrendChartLaysOutBarsAndTicks() =>
        fixture.Session.Dispatch(() =>
        {
            TrendPoint[] points = [new("00:00", "a", 3), new("01:00", "b", 0), new("02:00", "c", 7)];
            TrendChartLayout layout = TrendChart.Layout(points, 340, 200, 40);
            Assert.Equal([0d, 2, 4, 6, 8], layout.Ticks);
            Assert.Equal((40d, 8d, 332d, 176d), (layout.PlotLeft, layout.PlotTop, layout.PlotRight, layout.PlotBottom));
            Assert.All(layout.Bars, static bar => Assert.Equal(TrendChart.MaxBarWidth, bar.Width));
            Assert.Equal(168 * 3 / 8d, layout.Bars[0].Height, 6);
            Assert.Equal(0, layout.Bars[1].Height);
            Assert.Equal(168 * 7 / 8d, layout.Bars[2].Height, 6);
            Assert.Equal(layout.PlotBottom, layout.Bars[2].Y + layout.Bars[2].Height, 6);
            Assert.Equal(layout.Bars[2].SlotX + (layout.Bars[2].SlotWidth / 2), layout.Bars[2].Center, 6);
            Assert.Equal(1, layout.LabelEvery);
            Assert.Equal(2, TrendChart.SlotAt(layout, 300));
            Assert.Equal(-1, TrendChart.SlotAt(layout, 10));

            // A year of days on a phone: bars stay at least 1px and the labels skip slots.
            TrendChartLayout dense = TrendChart.Layout([.. Enumerable.Range(0, 366).Select(static i => new TrendPoint("x", "x", i))], 400, 200, 40);
            Assert.All(dense.Bars, static bar => Assert.True(bar.Width >= 1));
            Assert.True(dense.LabelEvery > 30);

            // A tiny value stays visible next to a large one.
            Assert.Equal(2, TrendChart.Layout([new("a", "a", 1), new("b", "b", 1_000_000)], 340, 200, 40).Bars[0].Height);

            Assert.Equal([0d], TrendChart.NiceTicks(0));
            Assert.Equal([0d, 1], TrendChart.NiceTicks(1));
            Assert.Equal([0d, 25, 50, 75, 100], TrendChart.NiceTicks(95));
            Assert.Equal([0d, 50_000, 100_000, 150_000], TrendChart.NiceTicks(110_000));
            Assert.All(TrendChart.NiceTicks(double.MaxValue), static tick => Assert.True(double.IsFinite(tick)));
            Assert.Equal("$0", TrendChart.FormatTick(0, TrendValueFormat.NanoDollars));
            Assert.Equal(GatewayFormatters.FormatCompact(12_000), TrendChart.FormatTick(12_000, TrendValueFormat.Count));
        }, CancellationToken.None);

    [Fact]
    public Task TrendChartRendersEdgeCases() =>
        fixture.Session.Dispatch(() =>
        {
            IReadOnlyList<TrendPoint>?[] series =
            [
                null,
                [],
                [new("a", "a", 5)],
                [new("a", "a", 0), new("b", "b", 0)],
                [new("a", "a", double.MaxValue), new("b", "b", 0)],
                [new("a", "a", double.NaN), new("b", "b", -4), new("c", "c", double.PositiveInfinity)],
            ];
            using var bitmap = new RenderTargetBitmap(new PixelSize(320, 200));
            foreach (IReadOnlyList<TrendPoint>? points in series)
            {
                var chart = new TrendChart { Points = points, BarBrush = Brushes.Black, GridBrush = Brushes.Gray, LabelBrush = Brushes.Gray };
                chart.Measure(new Size(320, 200));
                chart.Arrange(new Rect(0, 0, 320, 200));
                bitmap.Render(chart);
            }

            // Far too narrow still renders.
            var narrow = new TrendChart { Points = [new("a", "a", 3)] };
            narrow.Measure(new Size(10, 40));
            narrow.Arrange(new Rect(0, 0, 10, 40));
            bitmap.Render(narrow);
        }, CancellationToken.None);

    [Theory]
    [MemberData(nameof(Variants))]
    public Task TrendChartUsesTheThemeBrushesAndTipsTheHoveredSlot(string theme) =>
        RunInWindow(theme, 480, panel =>
        {
            var chart = new TrendChart { Points = [new("00:00", "3 requests", 3), new("01:00", "7 requests", 7)] };
            panel.Children.Add(chart);
            return () =>
            {
                Assert.Same(Resource("Ais.AccentBrush"), chart.BarBrush);
                Assert.Same(Resource("Ais.DividerBrush"), chart.GridBrush);
                Assert.Same(Resource("Ais.TextSecondaryBrush"), chart.LabelBrush);
                Assert.Same(Resource("Ais.SubtleSecondaryBrush"), chart.HoverBrush);
                Assert.Equal(200, chart.Bounds.Height);
                using (var bitmap = new RenderTargetBitmap(new PixelSize(480, 200)))
                {
                    bitmap.Render(chart);
                }

                // The gap beside a bar takes the pointer too.
                Window window = WindowOf(chart);
                window.MouseMove(chart.TranslatePoint(new Point(chart.Bounds.Width - 12, 40), window)!.Value);
                Assert.Equal(1, chart.HoverIndex);
                Assert.Equal("7 requests", ToolTip.GetTip(chart));

                chart.Points = [new("00:00", "1 request", 1)];
                Assert.Equal(-1, chart.HoverIndex);
                Assert.Null(ToolTip.GetTip(chart));
            };
        });

    [Fact]
    public Task TrendChartHoverRedrawReusesCachedLayoutAndText() =>
        RunInWindow("Light", 480, panel =>
        {
            var chart = new TrendChart
            {
                Points =
                [
                    new("00:00", "3 requests", 3),
                    new("01:00", "7 requests", 7),
                    new("02:00", "5 requests", 5),
                ],
            };
            panel.Children.Add(chart);
            return () =>
            {
                using var bitmap = new RenderTargetBitmap(new PixelSize(480, 200));
                bitmap.Render(chart);
                Assert.Equal(1, chart.CacheRebuildCount);

                Window window = WindowOf(chart);
                window.MouseMove(chart.TranslatePoint(new Point(80, 40), window)!.Value);
                bitmap.Render(chart);
                window.MouseMove(chart.TranslatePoint(new Point(240, 40), window)!.Value);
                bitmap.Render(chart);
                window.MouseMove(chart.TranslatePoint(new Point(420, 40), window)!.Value);
                bitmap.Render(chart);

                // Hovering and re-rendering must reuse cached layout, tick texts, and axis labels.
                Assert.Equal(1, chart.CacheRebuildCount);
            };
        });

    /// <summary>
    /// Shows a window whose content is a vertical panel filled by <paramref name="build"/>, lays it
    /// out in the given theme, runs the returned assertions and fails on any Avalonia warning.
    /// </summary>
    [Fact]
    public Task CardGridFillsColumnsOfEqualWidth() =>
        RunInWindow("Light", 900, panel =>
        {
            var grid = new CardGrid { MinItemWidth = 200 };
            for (int i = 0; i < 5; i++)
            {
                grid.Children.Add(new Border { Height = 40 + (i * 10) });
            }

            panel.Children.Add(grid);
            return () =>
            {
                // 900 wide: four 200+ columns fit (4 * 200 + 3 * 12 <= 900); the fifth card wraps.
                Assert.Equal(4, grid.ColumnCountFor(grid.Bounds.Width));
                Control first = grid.Children[0];
                Control fifth = grid.Children[4];
                Assert.Equal(first.Bounds.Width, fifth.Bounds.Width, 3);
                Assert.Equal(0, fifth.Bounds.Left, 3);
                Assert.Equal(70 + 12, fifth.Bounds.Top, 3);
                Assert.Equal(1, grid.ColumnCountFor(150));

                grid.Columns = 2;
                panel.UpdateLayout();
                Assert.Equal(2, grid.ColumnCountFor(grid.Bounds.Width));
                Assert.Equal((grid.Bounds.Width - 12) / 2, first.Bounds.Width, 3);
            };
        });

    [Fact]
    public Task CardGridBalancesItsRows() =>
        RunInWindow("Light", 1100, panel =>
        {
            var grid = new CardGrid { MinItemWidth = 170, BalanceRows = true };
            for (int i = 0; i < 5; i++)
            {
                grid.Children.Add(new Border { Height = 40 });
            }

            panel.Children.Add(grid);
            return () =>
            {
                // 1280 window: the 1000px page column holds all five tiles in one row.
                Assert.Equal(5, grid.ColumnCountFor(1000));

                // 900 window: 804px fits four columns; five tiles become 3 + 2 rather than 4 + 1.
                Assert.Equal(3, grid.ColumnCountFor(804));

                // 412 phone: 380px fits two columns, so 2 + 2 + 1.
                Assert.Equal(2, grid.ColumnCountFor(380));
                Assert.Equal(1, grid.ColumnCountFor(150));

                panel.Width = 804;
                panel.UpdateLayout();
                Control fourth = grid.Children[3];
                Assert.Equal(0, fourth.Bounds.Left, 3);
                Assert.Equal(40 + 12, fourth.Bounds.Top, 3);
                Assert.Equal((804 - 24) / 3.0, fourth.Bounds.Width, 3);

                // Hidden tiles do not count.
                grid.Children[4].IsVisible = false;
                panel.UpdateLayout();
                Assert.Equal(4, grid.ColumnCountFor(804));
            };
        });

    [Fact]
    public Task AdaptiveAddsTheNarrowClassBelowItsWidth() =>
        RunInWindow("Light", 900, panel =>
        {
            var host = new Border();
            Adaptive.SetNarrowWidth(host, 640);
            var wide = new Border { Height = 10 };
            var narrow = new Border { Height = 10 };
            Adaptive.SetShowWhen(wide, AdaptiveShow.Wide);
            Adaptive.SetShowWhen(narrow, AdaptiveShow.Narrow);
            host.Child = new StackPanel { Children = { wide, narrow } };
            panel.Children.Add(host);
            return () =>
            {
                Assert.DoesNotContain(Adaptive.NarrowClass, host.Classes);
                Assert.False(Adaptive.GetIsNarrow(wide));
                Assert.True(wide.IsVisible);
                Assert.False(narrow.IsVisible);

                panel.Width = 500;
                panel.UpdateLayout();
                Assert.Contains(Adaptive.NarrowClass, host.Classes);
                Assert.True(Adaptive.GetIsNarrow(wide));
                Assert.False(wide.IsVisible);
                Assert.True(narrow.IsVisible);

                Adaptive.SetNarrowWidth(host, double.NaN);
                Assert.DoesNotContain(Adaptive.NarrowClass, host.Classes);
                Assert.False(Adaptive.GetIsNarrow(wide));
                Assert.True(wide.IsVisible);
                Assert.False(narrow.IsVisible);

                // Showing in both layouts again leaves IsVisible to the control.
                Adaptive.SetShowWhen(narrow, AdaptiveShow.Always);
                Assert.True(narrow.IsVisible);
            };
        });

    [Fact]
    public Task AdaptiveNarrowStateReachesEverythingInsideANarrowContainer() =>
        RunInWindow("Light", 500, panel =>
        {
            // A wide container inside a narrow one: what is inside both is still in a narrow container.
            var outer = new Border();
            var inner = new Border();
            Adaptive.SetNarrowWidth(outer, 640);
            Adaptive.SetNarrowWidth(inner, 200);
            var leaf = new Border { Height = 10 };
            inner.Child = leaf;
            outer.Child = inner;
            panel.Children.Add(outer);
            return () =>
            {
                Assert.Contains(Adaptive.NarrowClass, outer.Classes);
                Assert.DoesNotContain(Adaptive.NarrowClass, inner.Classes);
                Assert.True(Adaptive.GetIsNarrow(leaf));

                panel.Width = 900;
                panel.UpdateLayout();
                Assert.False(Adaptive.GetIsNarrow(leaf));
            };
        });

    [Fact]
    public Task AdaptiveAddsTheMediumClassBelowItsSecondBreakpoint() =>
        RunInWindow("Light", 800, panel =>
        {
            var host = new Border { Height = 10 };
            Adaptive.SetNarrowWidth(host, 640);
            Adaptive.SetMediumWidth(host, 880);
            panel.Children.Add(host);
            return () =>
            {
                // 800 is under the medium breakpoint but over the narrow one.
                Assert.Contains(Adaptive.MediumClass, host.Classes);
                Assert.DoesNotContain(Adaptive.NarrowClass, host.Classes);

                panel.Width = 1000;
                panel.UpdateLayout();
                Assert.DoesNotContain(Adaptive.MediumClass, host.Classes);

                panel.Width = 500;
                panel.UpdateLayout();
                Assert.Contains(Adaptive.MediumClass, host.Classes);
                Assert.Contains(Adaptive.NarrowClass, host.Classes);

                // Clearing one breakpoint keeps the other one working.
                Adaptive.SetMediumWidth(host, double.NaN);
                Assert.DoesNotContain(Adaptive.MediumClass, host.Classes);
                Assert.Contains(Adaptive.NarrowClass, host.Classes);
            };
        });

    [Fact]
    public Task ShrinkFirstPanelKeepsBadgesNextToATrimmedName() =>
        RunInWindow("Light", 600, panel =>
        {
            var name = new TextBlock { Text = new string('名', 80), TextTrimming = TextTrimming.CharacterEllipsis };
            var badge = new Border { Width = 40, Height = 20 };
            var hidden = new Border { Width = 50, Height = 20, IsVisible = false };
            var row = new ShrinkFirstPanel { Width = 300, Spacing = 6, Children = { name, badge, hidden } };
            var shortName = new TextBlock { Text = "短" };
            var shortBadge = new Border { Width = 40, Height = 20 };
            var shortRow = new ShrinkFirstPanel { Width = 300, Spacing = 6, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Children = { shortName, shortBadge } };
            panel.Children.Add(row);
            panel.Children.Add(shortRow);
            return () =>
            {
                // A long name gives way (trimmed to whole characters) so the badge stays inside the row,
                // right after it; hidden children take no space.
                Assert.InRange(name.Bounds.Width, 200, 300 - 40 - 6);
                Assert.Equal(name.Bounds.Right + 6, badge.Bounds.Left, 3);
                Assert.True(badge.Bounds.Right <= 300);

                // A short name keeps its width and the badge follows it.
                Assert.Equal(shortName.Bounds.Right + 6, shortBadge.Bounds.Left, 3);
                Assert.True(shortBadge.Bounds.Right < 300);
            };
        });

    private Task RunInWindow(string theme, double width, Func<StackPanel, Action> build) =>
        fixture.Session.Dispatch(() =>
        {
            Application app = Application.Current!;
            var sink = new CollectingLogSink();
            Logger.Sink = sink;
            app.RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            Window? window = null;
            try
            {
                var panel = new StackPanel { Spacing = 8 };
                Action assertions = build(panel);
                window = new Window { Width = width, Height = 800, Content = panel };
                window.Show();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                assertions();
                window.Close();
                window = null;
                Assert.True(sink.Events.Count == 0, string.Join(Environment.NewLine, sink.Events));
            }
            finally
            {
                window?.Close();
                Logger.Sink = null;
                app.RequestedThemeVariant = ThemeVariant.Default;
            }
        }, CancellationToken.None);

    private static object? Resource(string key)
    {
        Application app = Application.Current!;
        Assert.True(app.TryGetResource(key, app.ActualThemeVariant, out object? value), key);
        return value;
    }

    private static Window WindowOf(Control control) => (Window)TopLevel.GetTopLevel(control)!;

    private static Point CenterOf(Control control, Visual relativeTo) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), relativeTo)!.Value;

    /// <summary>Clicks the middle of <paramref name="control"/> with the headless mouse.</summary>
    private static void Click(Control control)
    {
        Window window = WindowOf(control);
        Point point = CenterOf(control, window);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The named part of <paramref name="owner"/>'s own template (not of nested templates).</summary>
    private static T Part<T>(Control owner, string name)
        where T : Control =>
        owner.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && ReferenceEquals(c.TemplatedParent, owner));

    private sealed class RecordingCommand : ICommand
    {
        public List<object?> Parameters { get; } = [];

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => Parameters.Add(parameter);
    }

    /// <summary>A read-only series that counts its change subscribers.</summary>
    private sealed class CountingSeries(double[] values) : IReadOnlyList<double>, INotifyCollectionChanged
    {
        private NotifyCollectionChangedEventHandler? _changed;

        public int Subscribers => _changed?.GetInvocationList().Length ?? 0;

        public int Count => values.Length;

        public double this[int index] => values[index];

        public event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add => _changed += value;
            remove => _changed -= value;
        }

        public IEnumerator<double> GetEnumerator() => ((IEnumerable<double>)values).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
