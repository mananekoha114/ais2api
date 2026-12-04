// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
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
    /// <summary>Renders the gallery for every theme and size in the current language.</summary>
    public static async Task RenderAsync(ShotOptions options)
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
    }

    private static Control Build(Application app)
    {
        var root = new StackPanel { Margin = new Thickness(24), Spacing = 16 };
        root.Children.Add(new PageHeader
        {
            Title = Locale.T("控件一览", "Control gallery"),
            Subtitle = Locale.T("自有 Fluent 2 控件在当前主题和强调色下的样子，数据都是演示用的。", "The app's own Fluent 2 controls in the current theme and accent color, with demo data."),
            Content = Row(
                new Button { Content = Locale.T("导入 Cookie", "Import cookies"), Classes = { "accent" } },
                new Button { Content = Locale.T("探测全部", "Probe all") },
                new Button { Content = new FluentIcon { Icon = "more_horizontal" }, Classes = { "subtle", "icon" } }),
        });

        root.Children.Add(Section(Locale.T("关键指标", "Key metrics")));
        root.Children.Add(Wrap(
            new StatTile { Label = Locale.T("服务状态", "Service"), Value = Locale.T("就绪", "Ready"), Icon = "server", StatusText = Locale.T("运行中", "Running"), StatusTone = SemanticTone.Success, StatusIcon = "checkmark_circle", Caption = Locale.T("已运行 3 小时 12 分", "Up 3h 12m"), Width = 250 },
            new StatTile { Label = Locale.T("可用账号", "Available accounts"), Value = "4 / 6", Icon = "people", StatusText = Locale.T("2 个冷却", "2 cooling down"), StatusTone = SemanticTone.Caution, StatusIcon = "timer", Caption = Locale.T("最早 14:30 恢复", "First back at 14:30"), Width = 250 },
            new StatTile { Label = Locale.T("排队 · 连接", "Queued · connections"), Value = "2 · 5", Icon = "pulse", Caption = Locale.T("最长等待 12 秒", "Longest wait 12s"), Width = 250 },
            new StatTile { Label = Locale.T("累计 Tokens", "Total tokens"), Value = "3.2M", Icon = "data_bar_vertical", StatusText = Locale.T("失败 3", "3 failed"), StatusTone = SemanticTone.Critical, StatusIcon = "error_circle", Classes = { "compact" }, Width = 250 }));

        root.Children.Add(Section(Locale.T("状态徽章与健康胶囊", "Status badges and health pills")));
        root.Children.Add(Wrap(
            new StatusBadge { Text = Locale.T("已禁用", "Disabled"), Icon = "person_prohibited" },
            new StatusBadge { Text = Locale.T("可用", "Available"), Tone = SemanticTone.Success, Icon = "checkmark_circle" },
            new StatusBadge { Text = Locale.T("冷却中", "Cooling down"), Tone = SemanticTone.Caution, Icon = "timer" },
            new StatusBadge { Text = Locale.T("已失效", "Expired"), Tone = SemanticTone.Critical, Icon = "error_circle" },
            new StatusBadge { Text = "Pro" },
            new HealthPill { Text = Locale.T("连接中", "Connecting") },
            new HealthPill { Text = Locale.T("就绪", "Ready"), Tone = SemanticTone.Success },
            new HealthPill { Text = Locale.T("日志积压", "Log backlog"), Tone = SemanticTone.Caution },
            new HealthPill { Text = Locale.T("无法连接", "Unreachable"), Tone = SemanticTone.Critical }));

        root.Children.Add(Section(Locale.T("成功率、趋势与进度", "Success rate, trend and progress")));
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
                        new TextBlock { Text = Locale.T("每日额度 35%", "Daily quota 35%"), Classes = { "caption", "secondary" } },
                        new MeterBar { Value = 0.35 },
                        Row(new ProgressRing(), new ProgressRing { Width = 32, Height = 32, RingThickness = 3 }, new TextBlock { Text = Locale.T("加载中", "Loading"), VerticalAlignment = VerticalAlignment.Center }),
                    },
                },
                300)));

        // A day of hourly requests with a quiet morning and an afternoon peak.
        long[] hourly = [3, 0, 1, 0, 0, 2, 6, 14, 23, 31, 28, 19, 33, 41, 37, 29, 18, 9];
        root.Children.Add(Card(
            new TrendChart
            {
                Points = [.. hourly.Select(static (count, hour) => new TrendPoint(
                    $"{hour:00}:00",
                    Locale.T($"{count} 次请求", $"{count} requests"),
                    count))],
            },
            672));

        root.Children.Add(Section(Locale.T("提示条", "Info bars")));
        root.Children.Add(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new InfoBar { Title = Locale.T("已连接", "Connected"), Message = Locale.T("本机网关 v1.4.0 已就绪。", "The local gateway v1.4.0 is ready.") },
                new InfoBar { Severity = NotificationSeverity.Success, Title = Locale.T("已复制", "Copied"), Message = Locale.T("/v1 地址已复制到剪贴板。", "The /v1 address was copied to the clipboard.") },
                new InfoBar { Severity = NotificationSeverity.Warning, Title = Locale.T("需要重启", "Restart required"), Message = Locale.T("监听地址的修改要重启网关后才生效。", "The new listen address takes effect after the gateway restarts."), Content = new Button { Content = Locale.T("立即重启", "Restart now") } },
                new InfoBar
                {
                    Severity = NotificationSeverity.Error,
                    Title = Locale.T("服务未就绪", "The service isn't ready"),
                    Message = Locale.T("没有可用账号：demo-01 额度已用完，demo-02 的 Cookie 已失效，其余账号已禁用。导入新的 Cookie 或等待冷却结束。", "No account is available: demo-01 used up its quota, the cookies of demo-02 expired and the others are disabled. Import new cookies or wait for the cooldown to end."),
                    IsClosable = false,
                },
            },
        });

        root.Children.Add(Section(Locale.T("标准控件", "Standard controls")));
        var focused = new TextBox { Text = "gemini-3.1-flash-lite", Width = 220 };
        focused.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => focused.Focus());
        root.Children.Add(Wrap(
            new Button { Content = Locale.T("默认", "Default") },
            new Button { Content = Locale.T("强调", "Accent"), Classes = { "accent" } },
            new Button { Content = Locale.T("透明", "Subtle"), Classes = { "subtle" } },
            new Button { Content = Locale.T("删除", "Delete"), Classes = { "danger" } },
            new Button { Content = Locale.T("不可用", "Disabled"), IsEnabled = false },
            new Button { Content = Locale.T("不可用", "Disabled"), Classes = { "accent" }, IsEnabled = false },
            new ToggleButton { Content = Locale.T("已选中", "Checked"), IsChecked = true }));
        root.Children.Add(Wrap(
            new TextBox { PlaceholderText = Locale.T("搜索账号", "Search accounts"), Width = 220 },
            focused,
            new TextBox { Text = Locale.T("只读", "Read-only"), IsEnabled = false, Width = 160 },
            new ComboBox { ItemsSource = new[] { Locale.T("按模型", "By model"), Locale.T("按账号", "By account") }, SelectedIndex = 0, Width = 160 }));
        root.Children.Add(Wrap(
            new CheckBox { Content = Locale.T("未选", "Unchecked") },
            new CheckBox { Content = Locale.T("已选", "Checked"), IsChecked = true },
            new CheckBox { Content = Locale.T("部分", "Partial"), IsThreeState = true, IsChecked = null },
            new RadioButton { Content = Locale.T("本机", "Local"), GroupName = "g", IsChecked = true },
            new RadioButton { Content = Locale.T("远程", "Remote"), GroupName = "g" },
            new ToggleSwitch { IsChecked = false, OnContent = null, OffContent = null },
            new ToggleSwitch { IsChecked = true, OnContent = null, OffContent = null }));
        root.Children.Add(new Expander
        {
            Header = Locale.T("本机初始化", "Local setup"),
            IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new TextBlock { Text = Locale.T("安装 Camoufox 并生成凭据库。", "Installs Camoufox and creates the credential store."), Classes = { "secondary" } },
        });

        root.Children.Add(Section(Locale.T("设置卡", "Settings cards")));
        root.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new SettingsCard
                {
                    Header = Locale.T("主题", "Theme"),
                    Description = Locale.T("跟随系统，或固定使用浅色、深色。", "Use the system setting, or always light or dark."),
                    Icon = "dark_theme",
                    Content = new ComboBox { ItemsSource = new[] { Locale.T("跟随系统", "Use system setting"), Locale.T("浅色", "Light"), Locale.T("深色", "Dark") }, SelectedIndex = 0, MinWidth = 160 },
                },
                new SettingsCard
                {
                    Header = Locale.T("关闭窗口时最小化到托盘", "Minimize to the tray when the window closes"),
                    Icon = "desktop",
                    Content = new ToggleSwitch { IsChecked = true, OnContent = null, OffContent = null },
                },
                new SettingsCard
                {
                    Header = Locale.T("监听地址", "Listen address"),
                    Description = Locale.T("修改后需要重启网关。", "Takes effect after the gateway restarts."),
                    Icon = "globe",
                    IsStacked = true,
                    Content = new TextBox { Text = "http://localhost:8080" },
                },
                new SettingsCard
                {
                    Header = Locale.T("加密备份与同步", "Encrypted backup and sync"),
                    Description = Locale.T("导出或导入加密的账号备份。", "Export or import an encrypted account backup."),
                    Icon = "lock_closed",
                    IsClickEnabled = true,
                },
                new SettingsExpander
                {
                    Header = Locale.T("本机初始化", "Local setup"),
                    Description = Locale.T("Camoufox 已就绪 · Firefox 未安装", "Camoufox ready · Firefox not installed"),
                    Icon = "arrow_download",
                    IsExpanded = true,
                    Items =
                    {
                        new SettingsCard
                        {
                            Header = Locale.T("Firefox 后端", "Firefox backend"),
                            Description = Locale.T("自动按当前配置准备所需组件。", "Prepares what the current configuration needs."),
                            Content = new ComboBox { ItemsSource = new[] { Locale.T("自动", "Automatic"), "Camoufox", "Firefox" }, SelectedIndex = 0, MinWidth = 160 },
                        },
                        new SettingsCard
                        {
                            Header = Locale.T("准备运行环境", "Prepare the runtime"),
                            Content = new Button { Content = Locale.T("准备", "Prepare"), Classes = { "accent" } },
                        },
                        new SettingsCard { Header = Locale.T("查看日志", "View logs"), IsClickEnabled = true },
                    },
                },
            },
        });

        root.Children.Add(Section(Locale.T("空状态", "Empty state")));
        root.Children.Add(Card(
            new EmptyState
            {
                Icon = "key_multiple",
                Title = Locale.T("还没有 API 密钥", "No API keys yet"),
                Message = Locale.T("创建密钥后，客户端和其他工具就能通过 /v1 地址访问网关。", "Create a key so clients and other tools can reach the gateway at the /v1 address."),
                Content = new Button { Content = Locale.T("创建密钥", "Create key"), Classes = { "accent" } },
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
