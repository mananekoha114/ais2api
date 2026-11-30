// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.UI.Controls;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.Themes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Ais2Api.Client.Shots;

/// <summary>Renders every custom control in its main states, to review the design system.</summary>
internal static class Gallery
{
    public static async Task<int> RenderAsync(ShotOptions options, ShotLogSink logSink)
    {
        Application app = Application.Current!;
        AccentResources.Apply(app.Resources, AvaloniaThemeService.ResolvePalette(options.Accent, systemAccent: null));
        foreach (string theme in options.Themes)
        {
            app.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            foreach (ShotSize size in options.Sizes)
            {
                string path = Path.Combine(options.OutputDirectory, options.FileName(new ShotPage("gallery", default), theme, size));
                await ShotRunner.CaptureAsync(Build(app), size, options.Scale, path);
                Console.WriteLine(path);
            }
        }

        foreach (string message in logSink.Messages)
        {
            Console.Error.WriteLine($"avalonia: {message}");
        }

        return 0;
    }

    private static Control Build(Application app)
    {
        var root = new StackPanel { Margin = new Thickness(24), Spacing = 16 };
        root.Children.Add(new PageHeader
        {
            Title = "控件一览",
            Subtitle = "自有 Fluent 2 控件在当前主题和强调色下的样子，数据都是演示用的。",
            Content = Row(
                new Button { Content = "导入 Cookie", Classes = { "accent" } },
                new Button { Content = "探测全部" },
                new Button { Content = new FluentIcon { Icon = "more_horizontal" }, Classes = { "subtle", "icon" } }),
        });

        root.Children.Add(Section("关键指标"));
        root.Children.Add(Wrap(
            new StatTile { Label = "服务状态", Value = "就绪", Icon = "server", StatusText = "运行中", StatusTone = SemanticTone.Success, StatusIcon = "checkmark_circle", Caption = "已运行 3 小时 12 分", Width = 250 },
            new StatTile { Label = "可用账号", Value = "4 / 6", Icon = "people", StatusText = "2 个冷却", StatusTone = SemanticTone.Caution, StatusIcon = "timer", Caption = "最早 14:30 恢复", Width = 250 },
            new StatTile { Label = "排队 · 连接", Value = "2 · 5", Icon = "pulse", Caption = "最长等待 12 秒", Width = 250 },
            new StatTile { Label = "累计 Tokens", Value = "3.2M", Icon = "data_bar_vertical", StatusText = "失败 3", StatusTone = SemanticTone.Critical, StatusIcon = "error_circle", Classes = { "compact" }, Width = 250 }));

        root.Children.Add(Section("状态徽章与健康胶囊"));
        root.Children.Add(Wrap(
            new StatusBadge { Text = "已禁用", Icon = "person_prohibited" },
            new StatusBadge { Text = "可用", Tone = SemanticTone.Success, Icon = "checkmark_circle" },
            new StatusBadge { Text = "冷却中", Tone = SemanticTone.Caution, Icon = "timer" },
            new StatusBadge { Text = "已失效", Tone = SemanticTone.Critical, Icon = "error_circle" },
            new StatusBadge { Text = "Pro" },
            new HealthPill { Text = "连接中" },
            new HealthPill { Text = "就绪", Tone = SemanticTone.Success },
            new HealthPill { Text = "日志积压", Tone = SemanticTone.Caution },
            new HealthPill { Text = "无法连接", Tone = SemanticTone.Critical }));

        root.Children.Add(Section("成功率、趋势与进度"));
        var meters = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), RowSpacing = 10, ColumnSpacing = 16 };
        (string Label, long Success, long Failure)[] samples = [("demo-01", 975, 25), ("demo-02", 70, 30), ("demo-03", 10, 90), ("demo-04", 0, 0)];
        for (int i = 0; i < samples.Length; i++)
        {
            var label = new TextBlock { Text = samples[i].Label, VerticalAlignment = VerticalAlignment.Center };
            var meter = new SuccessMeter { Success = samples[i].Success, Failure = samples[i].Failure };
            Grid.SetRow(label, i);
            Grid.SetRow(meter, i);
            Grid.SetColumn(meter, 1);
            meters.Children.Add(label);
            meters.Children.Add(meter);
        }

        root.Children.Add(Wrap(
            Card(meters, 360),
            Card(
                new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = "tok/s", Classes = { "caption", "secondary" } },
                        new Sparkline { Values = [12, 18, 15, 22, 30, 26, 34, 41, 38, 45, 43, 52], Height = 32 },
                        new TextBlock { Text = "每日额度 35%", Classes = { "caption", "secondary" } },
                        new MeterBar { Value = 0.35 },
                        Row(new ProgressRing(), new ProgressRing { Width = 32, Height = 32, RingThickness = 3 }, new TextBlock { Text = "加载中", VerticalAlignment = VerticalAlignment.Center }),
                    },
                },
                300)));

        root.Children.Add(Section("提示条"));
        root.Children.Add(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new InfoBar { Title = "已连接", Message = "本机网关 v1.4.0 已就绪。" },
                new InfoBar { Severity = NotificationSeverity.Success, Title = "已复制", Message = "/v1 地址已复制到剪贴板。" },
                new InfoBar { Severity = NotificationSeverity.Warning, Title = "需要重启", Message = "监听地址的修改要重启网关后才生效。", Content = new Button { Content = "立即重启" } },
                new InfoBar
                {
                    Severity = NotificationSeverity.Error,
                    Title = "服务未就绪",
                    Message = "没有可用账号：demo-01 额度已用完，demo-02 的 Cookie 已失效，其余账号已禁用。导入新的 Cookie 或等待冷却结束。",
                    IsClosable = false,
                },
            },
        });

        root.Children.Add(Section("标准控件"));
        var focused = new TextBox { Text = "gemini-3.1-flash-lite", Width = 220 };
        focused.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => focused.Focus());
        root.Children.Add(Wrap(
            new Button { Content = "默认" },
            new Button { Content = "强调", Classes = { "accent" } },
            new Button { Content = "透明", Classes = { "subtle" } },
            new Button { Content = "删除", Classes = { "danger" } },
            new Button { Content = "不可用", IsEnabled = false },
            new Button { Content = "不可用", Classes = { "accent" }, IsEnabled = false },
            new ToggleButton { Content = "已选中", IsChecked = true }));
        root.Children.Add(Wrap(
            new TextBox { PlaceholderText = "搜索账号", Width = 220 },
            focused,
            new TextBox { Text = "只读", IsEnabled = false, Width = 160 },
            new ComboBox { ItemsSource = new[] { "按模型", "按账号" }, SelectedIndex = 0, Width = 160 }));
        root.Children.Add(Wrap(
            new CheckBox { Content = "未选" },
            new CheckBox { Content = "已选", IsChecked = true },
            new CheckBox { Content = "部分", IsThreeState = true, IsChecked = null },
            new RadioButton { Content = "本机", GroupName = "g", IsChecked = true },
            new RadioButton { Content = "远程", GroupName = "g" },
            new ToggleSwitch { IsChecked = false, OnContent = null, OffContent = null },
            new ToggleSwitch { IsChecked = true, OnContent = null, OffContent = null }));
        root.Children.Add(new Expander
        {
            Header = "本机初始化",
            IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new TextBlock { Text = "安装 Camoufox 并生成凭据库。", Classes = { "secondary" } },
        });

        root.Children.Add(Section("设置卡"));
        root.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new SettingsCard
                {
                    Header = "主题",
                    Description = "跟随系统，或固定使用浅色、深色。",
                    Icon = "dark_theme",
                    Content = new ComboBox { ItemsSource = new[] { "跟随系统", "浅色", "深色" }, SelectedIndex = 0, MinWidth = 160 },
                },
                new SettingsCard
                {
                    Header = "关闭窗口时最小化到托盘",
                    Icon = "desktop",
                    Content = new ToggleSwitch { IsChecked = true, OnContent = null, OffContent = null },
                },
                new SettingsCard
                {
                    Header = "监听地址",
                    Description = "修改后需要重启网关。",
                    Icon = "globe",
                    IsStacked = true,
                    Content = new TextBox { Text = "http://localhost:8080" },
                },
                new SettingsCard
                {
                    Header = "加密备份与同步",
                    Description = "导出或导入加密的账号备份。",
                    Icon = "lock_closed",
                    IsClickEnabled = true,
                },
                new SettingsExpander
                {
                    Header = "本机初始化",
                    Description = "Camoufox 已就绪 · Firefox 未安装",
                    Icon = "arrow_download",
                    IsExpanded = true,
                    Items =
                    {
                        new SettingsCard
                        {
                            Header = "Firefox 后端",
                            Description = "自动按当前配置准备所需组件。",
                            Content = new ComboBox { ItemsSource = new[] { "自动", "Camoufox", "Firefox" }, SelectedIndex = 0, MinWidth = 160 },
                        },
                        new SettingsCard
                        {
                            Header = "准备运行环境",
                            Content = new Button { Content = "准备", Classes = { "accent" } },
                        },
                        new SettingsCard { Header = "查看日志", IsClickEnabled = true },
                    },
                },
            },
        });

        root.Children.Add(Section("空状态"));
        root.Children.Add(Card(
            new EmptyState
            {
                Icon = "key_multiple",
                Title = "还没有 API 密钥",
                Message = "创建密钥后，客户端和其他工具就能通过 /v1 地址访问网关。",
                Content = new Button { Content = "创建密钥", Classes = { "accent" } },
            },
            double.NaN));

        return new Border { Background = Brush(app, "Ais.SolidBaseBrush"), Child = root };
    }

    private static TextBlock Section(string text) => new() { Text = text, Classes = { "subtitle" }, Margin = new Thickness(0, 8, 0, 0) };

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.AddRange(children);
        return row;
    }

    private static WrapPanel Wrap(params Control[] children)
    {
        var wrap = new WrapPanel { ItemSpacing = 12, LineSpacing = 12 };
        wrap.Children.AddRange(children);
        return wrap;
    }

    private static Border Card(Control child, double width) => new() { Classes = { "card" }, Child = child, Width = width };

    private static IBrush? Brush(Application app, string key) =>
        app.TryGetResource(key, app.ActualThemeVariant, out object? value) ? value as IBrush : null;
}
