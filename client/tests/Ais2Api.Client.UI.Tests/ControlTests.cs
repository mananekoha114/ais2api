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
using Avalonia.Interactivity;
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
                Assert.Equal(2, Grid.GetColumn(Part<ContentPresenter>(wide, "PART_ContentPresenter")));
                Assert.True(Part<FluentIcon>(wide, "PART_Icon").IsVisible);
                Assert.True(wide.Bounds.Height >= 68);
                Assert.Contains(":stacked", stacked.Classes);
                Assert.Equal(1, Grid.GetRow(Part<ContentPresenter>(stacked, "PART_ContentPresenter")));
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
    public Task AdaptiveAddsTheNarrowClassBelowItsWidth() =>
        RunInWindow("Light", 900, panel =>
        {
            var host = new Border();
            Adaptive.SetNarrowWidth(host, 640);
            var wide = new Border { Height = 10, Classes = { "wide-only" } };
            var narrow = new Border { Height = 10, Classes = { "narrow-only" } };
            host.Child = new StackPanel { Children = { wide, narrow } };
            panel.Children.Add(host);
            return () =>
            {
                Assert.DoesNotContain(Adaptive.NarrowClass, host.Classes);
                Assert.True(wide.IsVisible);
                Assert.False(narrow.IsVisible);

                panel.Width = 500;
                panel.UpdateLayout();
                Assert.Contains(Adaptive.NarrowClass, host.Classes);
                Assert.False(wide.IsVisible);
                Assert.True(narrow.IsVisible);

                Adaptive.SetNarrowWidth(host, double.NaN);
                Assert.DoesNotContain(Adaptive.NarrowClass, host.Classes);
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
