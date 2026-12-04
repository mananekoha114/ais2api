// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.Services;
using Avalonia;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ais2Api.Client.UI.ViewModels;

/// <summary>
/// Declarative definition of one command in the shell command palette. Both Chinese and English texts
/// are kept alongside each other via <see cref="LocalizedText"/> so filtering matches either language
/// regardless of the active UI locale while displayed labels strictly follow <see cref="Locale.Current"/>.
/// </summary>
public sealed record PaletteCommandDefinition(
    string Id,
    LocalizedText Title,
    LocalizedText Category,
    LocalizedText Keywords,
    string Icon,
    Func<KeyModifiers, string?>? ShortcutFormatter,
    Func<bool>? IsSupported,
    Func<bool>? CanExecute,
    Func<Task> ExecuteAsync);

/// <summary>Display row for one filtered command in the command palette.</summary>
public sealed partial class PaletteCommandItemViewModel : ObservableObject
{
    public PaletteCommandItemViewModel(PaletteCommandDefinition definition, KeyModifiers commandModifiers)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        RefreshDisplay(commandModifiers);
    }

    public PaletteCommandDefinition Definition { get; }

    public string Id => Definition.Id;

    public string Icon => Definition.Icon;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _category = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShortcut))]
    private string _shortcutText = string.Empty;

    public bool HasShortcut => ShortcutText.Length > 0;

    [ObservableProperty]
    private bool _isAvailable = true;

    [ObservableProperty]
    private bool _isSelected;

    public void RefreshDisplay(KeyModifiers commandModifiers)
    {
        Title = Definition.Title.Value;
        Category = Definition.Category.Value;
        ShortcutText = Definition.ShortcutFormatter?.Invoke(commandModifiers) ?? string.Empty;
        IsAvailable = Definition.CanExecute?.Invoke() ?? true;
    }
}

/// <summary>
/// Bilingual command registry, multi-token matcher, and keyboard selection state for the shell
/// command palette overlay.
/// </summary>
public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private readonly IReadOnlyList<PaletteCommandDefinition> _commands;
    private readonly Dictionary<string, PaletteCommandItemViewModel> _itemsById;
    private KeyModifiers _commandModifiers;

    public CommandPaletteViewModel(MainShellViewModel shell, KeyModifiers? commandModifiers = null)
        : this(CreateDefaultCommands(shell ?? throw new ArgumentNullException(nameof(shell))), commandModifiers)
    {
    }

    public CommandPaletteViewModel(IReadOnlyList<PaletteCommandDefinition> commands, KeyModifiers? commandModifiers = null)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _commandModifiers = commandModifiers ?? ResolveDefaultCommandModifiers();
        _itemsById = new Dictionary<string, PaletteCommandItemViewModel>(_commands.Count, StringComparer.Ordinal);
        foreach (PaletteCommandDefinition definition in _commands)
        {
            _itemsById[definition.Id] = new PaletteCommandItemViewModel(definition, _commandModifiers);
        }

        RebuildResults(preserveSelection: false);
    }

    public IReadOnlyList<PaletteCommandDefinition> Commands => _commands;

    public ObservableCollection<PaletteCommandItemViewModel> FilteredItems { get; } = [];

    public KeyModifiers CommandModifiers
    {
        get => _commandModifiers;
        set
        {
            if (SetProperty(ref _commandModifiers, value))
            {
                OnPropertyChanged(nameof(PaletteShortcutText));
                Refresh();
            }
        }
    }

    public string PaletteShortcutText => FormatCommandShortcut(_commandModifiers, "K");

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    private PaletteCommandItemViewModel? _selectedItem;

    [ObservableProperty]
    private bool _hasResults;

    [ObservableProperty]
    private bool _showEmptyState;

    partial void OnQueryChanged(string value) => RebuildResults(preserveSelection: false);

    partial void OnSelectedItemChanged(PaletteCommandItemViewModel? oldValue, PaletteCommandItemViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }
    }

    /// <summary>Resets the query and refreshes command availability and labels before opening the palette.</summary>
    public void PrepareOpen()
    {
        if (Query.Length > 0)
        {
            Query = string.Empty;
        }

        RebuildResults(preserveSelection: false);
    }

    /// <summary>Re-evaluates localized texts, shortcuts, platform support, and availability.</summary>
    public void Refresh() => RebuildResults(preserveSelection: true);

    /// <summary>Moves selection cyclically among available (<see cref="PaletteCommandItemViewModel.IsAvailable"/>) items.</summary>
    public void MoveSelection(int delta)
    {
        if (delta == 0)
        {
            return;
        }

        var available = new List<PaletteCommandItemViewModel>(FilteredItems.Count);
        foreach (PaletteCommandItemViewModel item in FilteredItems)
        {
            if (item.IsAvailable)
            {
                available.Add(item);
            }
        }

        if (available.Count == 0)
        {
            SelectedItem = null;
            return;
        }

        int currentIndex = SelectedItem is not null ? available.IndexOf(SelectedItem) : -1;
        if (currentIndex < 0)
        {
            SelectedItem = delta > 0 ? available[0] : available[^1];
            return;
        }

        int nextIndex = ((currentIndex + delta) % available.Count + available.Count) % available.Count;
        SelectedItem = available[nextIndex];
    }

    public static KeyModifiers ResolveDefaultCommandModifiers() =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers
        ?? (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    public static string FormatCommandShortcut(KeyModifiers commandModifiers, string keyLabel) =>
        commandModifiers.HasFlag(KeyModifiers.Meta)
            ? $"⌘{keyLabel}"
            : $"Ctrl+{keyLabel}";

    private void RebuildResults(bool preserveSelection)
    {
        string? previousSelectedId = preserveSelection ? SelectedItem?.Id : null;
        string trimmedQuery = Query.Trim();
        string[] tokens = trimmedQuery.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var matches = new List<(PaletteCommandItemViewModel Item, int AvailabilityRank, int MatchRank, int Index)>(_commands.Count);
        for (int index = 0; index < _commands.Count; index++)
        {
            PaletteCommandDefinition definition = _commands[index];
            if (definition.IsSupported is not null && !definition.IsSupported())
            {
                continue;
            }

            PaletteCommandItemViewModel item = _itemsById[definition.Id];
            item.RefreshDisplay(_commandModifiers);

            if (tokens.Length == 0)
            {
                matches.Add((item, 0, 0, index));
                continue;
            }

            if (!MatchesAllTokens(definition, tokens))
            {
                continue;
            }

            int availabilityRank = item.IsAvailable ? 0 : 1;
            int matchRank = ComputeMatchRank(definition, trimmedQuery, tokens);
            matches.Add((item, availabilityRank, matchRank, index));
        }

        if (tokens.Length > 0)
        {
            matches.Sort(static (left, right) =>
            {
                int cmp = left.AvailabilityRank.CompareTo(right.AvailabilityRank);
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = left.MatchRank.CompareTo(right.MatchRank);
                return cmp != 0 ? cmp : left.Index.CompareTo(right.Index);
            });
        }

        FilteredItems.Clear();
        foreach (var entry in matches)
        {
            entry.Item.IsSelected = false;
            FilteredItems.Add(entry.Item);
        }

        HasResults = FilteredItems.Count > 0;
        ShowEmptyState = FilteredItems.Count == 0;

        PaletteCommandItemViewModel? nextSelection = null;
        if (previousSelectedId is not null)
        {
            nextSelection = FilteredItems.FirstOrDefault(
                item => string.Equals(item.Id, previousSelectedId, StringComparison.Ordinal) && item.IsAvailable);
        }

        nextSelection ??= FilteredItems.FirstOrDefault(static item => item.IsAvailable);
        SelectedItem = nextSelection;
        if (SelectedItem is not null)
        {
            SelectedItem.IsSelected = true;
        }
    }

    private static bool MatchesAllTokens(PaletteCommandDefinition definition, string[] tokens)
    {
        foreach (string token in tokens)
        {
            if (!MatchesToken(definition, token))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesToken(PaletteCommandDefinition definition, string token) =>
        ContainsIgnoreCase(definition.Title.Zh, token) ||
        ContainsIgnoreCase(definition.Title.En, token) ||
        ContainsIgnoreCase(definition.Category.Zh, token) ||
        ContainsIgnoreCase(definition.Category.En, token) ||
        ContainsIgnoreCase(definition.Keywords.Zh, token) ||
        ContainsIgnoreCase(definition.Keywords.En, token) ||
        ContainsIgnoreCase(definition.Id, token);

    private static int ComputeMatchRank(PaletteCommandDefinition definition, string trimmedQuery, string[] tokens)
    {
        if (StartsWithIgnoreCase(definition.Title.Zh, trimmedQuery) ||
            StartsWithIgnoreCase(definition.Title.En, trimmedQuery))
        {
            return 0;
        }

        bool allInTitle = true;
        bool anyTitlePrefix = false;
        bool anyInTitle = false;
        foreach (string token in tokens)
        {
            bool inTitle = ContainsIgnoreCase(definition.Title.Zh, token) || ContainsIgnoreCase(definition.Title.En, token);
            if (inTitle)
            {
                anyInTitle = true;
                if (StartsWithIgnoreCase(definition.Title.Zh, token) || StartsWithIgnoreCase(definition.Title.En, token))
                {
                    anyTitlePrefix = true;
                }
            }
            else
            {
                allInTitle = false;
            }
        }

        if (allInTitle)
        {
            return anyTitlePrefix ? 0 : 1;
        }

        if (anyInTitle)
        {
            return 1;
        }

        return 2;
    }

    private static bool StartsWithIgnoreCase(string source, string value) =>
        source.StartsWith(value, StringComparison.OrdinalIgnoreCase);

    private static bool ContainsIgnoreCase(string source, string value) =>
        source.Contains(value, StringComparison.OrdinalIgnoreCase);

    private static bool IsConnectedUnlocked(MainShellViewModel shell) =>
        shell.Context.ActiveSession is not null && !shell.IsPasswordChangeLocked;

    private static IReadOnlyList<PaletteCommandDefinition> CreateDefaultCommands(MainShellViewModel shell)
    {
        var navCategory = new LocalizedText("导航", "Navigation");
        var pageCategory = new LocalizedText("页面", "Page");
        var gatewayCategory = new LocalizedText("网关", "Gateway");
        var accountsCategory = new LocalizedText("账号", "Accounts");
        var modelsCategory = new LocalizedText("模型", "Models");
        var configCategory = new LocalizedText("服务配置", "Configuration");
        var diagnosticsCategory = new LocalizedText("诊断", "Diagnostics");
        var appearanceCategory = new LocalizedText("外观与语言", "Appearance & language");

        bool CanNavigate() => !shell.IsPasswordChangeLocked;

        return
        [
            // 10 navigation commands
            new(
                "nav.dashboard",
                new LocalizedText("概览", "Overview"),
                navCategory,
                new LocalizedText("首页 仪表盘 队列 状态", "dashboard home queue status"),
                "home",
                static m => FormatCommandShortcut(m, "1"),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.DashboardQueue)),
            new(
                "nav.accounts",
                new LocalizedText("账号", "Accounts"),
                navCategory,
                new LocalizedText("用户 轮换 凭证 池", "accounts users rotation credentials pool"),
                "people",
                static m => FormatCommandShortcut(m, "2"),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.Accounts)),
            new(
                "nav.models",
                new LocalizedText("模型", "Models"),
                navCategory,
                new LocalizedText("目录 列表 gemini", "models catalog list gemini"),
                "cube",
                static m => FormatCommandShortcut(m, "3"),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.Models)),
            new(
                "nav.keys",
                new LocalizedText("API 密钥", "API keys"),
                navCategory,
                new LocalizedText("令牌 凭证 token", "api keys tokens credentials"),
                "key_multiple",
                static m => FormatCommandShortcut(m, "4"),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.Keys)),
            new(
                "nav.usage",
                new LocalizedText("用量统计", "Usage"),
                navCategory,
                new LocalizedText("统计 费用 请求 账单", "usage stats cost requests billing"),
                "data_bar_vertical",
                static m => FormatCommandShortcut(m, "5"),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.Stats)),
            new(
                "nav.logs",
                new LocalizedText("日志", "Logs"),
                navCategory,
                new LocalizedText("记录 终端 输出", "logs journal output stream"),
                "document_text",
                static m => FormatCommandShortcut(m, "6"),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.Logs)),
            new(
                "nav.config",
                new LocalizedText("服务配置", "Configuration"),
                navCategory,
                new LocalizedText("配置 参数 端口 代理", "config configuration port proxy"),
                "options",
                static m => FormatCommandShortcut(m, "7"),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.Config)),
            new(
                "nav.diagnostics",
                new LocalizedText("诊断", "Diagnostics"),
                navCategory,
                new LocalizedText("检查 医生 运行时 排错", "diagnostics doctor runtime health"),
                "stethoscope",
                static m => FormatCommandShortcut(m, "8"),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.Diagnostics)),
            new(
                "nav.workspace",
                new LocalizedText("工作区", "Workspace"),
                navCategory,
                new LocalizedText("网关 连接 切换 远程 本机", "workspace gateways connect remote local"),
                "server",
                static m => FormatCommandShortcut(m, "9"),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.WorkspaceConnect)),
            new(
                "nav.settings",
                new LocalizedText("设置", "Settings"),
                navCategory,
                new LocalizedText("偏好 选项 主题 语言 通知", "settings preferences options theme language"),
                "settings",
                static m => FormatCommandShortcut(m, ","),
                null,
                CanNavigate,
                () => shell.NavigateToAsync(NavigationModule.Settings)),

            // Page & gateway commands (5)
            new(
                "page.refresh",
                new LocalizedText("刷新当前页", "Refresh current page"),
                pageCategory,
                new LocalizedText("重载 更新 同步", "refresh reload sync update"),
                "arrow_clockwise",
                static _ => "F5",
                null,
                () => shell.CanRefreshCurrentPage,
                () => shell.RefreshCurrentPageAsync()),
            new(
                "gateway.local.start",
                new LocalizedText("启动本机网关", "Start local gateway"),
                gatewayCategory,
                new LocalizedText("开启 运行 本机服务", "start run local service gateway"),
                "play",
                null,
                () => shell.SupportsLocalGatewayHost,
                () => shell.SupportsLocalGatewayHost && !shell.IsLocalServiceRunning,
                () => shell.StartLocalServiceAsync()),
            new(
                "gateway.local.stop",
                new LocalizedText("停止本机网关", "Stop local gateway"),
                gatewayCategory,
                new LocalizedText("关闭 终止 本机服务", "stop shutdown local service gateway"),
                "stop",
                null,
                () => shell.SupportsLocalGatewayHost,
                () => shell.SupportsLocalGatewayHost && shell.IsLocalServiceRunning,
                () => shell.StopLocalServiceAsync()),
            new(
                "gateway.local.restart",
                new LocalizedText("重启本机网关", "Restart local gateway"),
                gatewayCategory,
                new LocalizedText("重新启动 本机服务", "restart reboot local service gateway"),
                "arrow_sync",
                null,
                () => shell.SupportsLocalGatewayHost,
                () => shell.SupportsLocalGatewayHost && shell.IsLocalServiceRunning,
                () => shell.RestartLocalServiceAsync()),
            new(
                "gateway.copy_v1",
                new LocalizedText("复制 /v1 接入地址", "Copy /v1 endpoint address"),
                gatewayCategory,
                new LocalizedText("复制 链接 接口 openai", "copy url address endpoint openai v1"),
                "copy",
                null,
                null,
                () => !string.IsNullOrWhiteSpace(shell.ResolveV1Address()),
                () => shell.CopyV1AddressAsync()),

            // Connected-session actions (5)
            new(
                "accounts.probe_all",
                new LocalizedText("探测全部账号", "Probe all accounts"),
                accountsCategory,
                new LocalizedText("检查 登录 凭证 批量探测", "probe check accounts login verify"),
                "pulse",
                null,
                null,
                () => IsConnectedUnlocked(shell) && !shell.Accounts.IsProbingAll,
                () => shell.Accounts.ProbeAllAsync()),
            new(
                "accounts.rotate_next",
                new LocalizedText("轮换到下一个账号", "Rotate to next account"),
                accountsCategory,
                new LocalizedText("切换 轮换 下一账号", "rotate next account switch"),
                "arrow_next",
                null,
                null,
                () => IsConnectedUnlocked(shell),
                () => shell.RotateNextAccountAsync()),
            new(
                "models.discover",
                new LocalizedText("发现并刷新模型", "Discover and refresh models"),
                modelsCategory,
                new LocalizedText("扫描 发现 模型目录", "discover scan models catalog refresh"),
                "sparkle",
                null,
                null,
                () => IsConnectedUnlocked(shell) && !shell.Models.IsDiscovering,
                () => shell.Models.DiscoverModelsAsync()),
            new(
                "config.reload",
                new LocalizedText("重载服务配置", "Reload service configuration"),
                configCategory,
                new LocalizedText("重新加载 配置文件", "reload config configuration file"),
                "arrow_reset",
                null,
                null,
                () => IsConnectedUnlocked(shell),
                () => shell.ReloadConfigAsync()),
            new(
                "diagnostics.export",
                new LocalizedText("导出诊断包", "Export diagnostics bundle"),
                diagnosticsCategory,
                new LocalizedText("下载 导出 脱敏 日志 诊断", "export download diagnostics bundle redacted"),
                "document_arrow_down",
                null,
                null,
                () => IsConnectedUnlocked(shell),
                () => shell.Diagnostics.ExportDiagnosticsAsync()),

            // Appearance & language commands (6)
            new(
                "theme.system",
                new LocalizedText("主题：跟随系统", "Theme: Follow system"),
                appearanceCategory,
                new LocalizedText("外观 自动 颜色", "theme appearance auto system"),
                "dark_theme",
                null,
                null,
                null,
                () =>
                {
                    shell.Settings.SelectedThemeMode = ClientThemeMode.System;
                    return Task.CompletedTask;
                }),
            new(
                "theme.light",
                new LocalizedText("主题：浅色", "Theme: Light"),
                appearanceCategory,
                new LocalizedText("外观 明亮 日间 白色", "theme appearance light bright day"),
                "weather_sunny",
                null,
                null,
                null,
                () =>
                {
                    shell.Settings.SelectedThemeMode = ClientThemeMode.Light;
                    return Task.CompletedTask;
                }),
            new(
                "theme.dark",
                new LocalizedText("主题：深色", "Theme: Dark"),
                appearanceCategory,
                new LocalizedText("外观 暗黑 夜间 黑色", "theme appearance dark night"),
                "weather_moon",
                null,
                null,
                null,
                () =>
                {
                    shell.Settings.SelectedThemeMode = ClientThemeMode.Dark;
                    return Task.CompletedTask;
                }),
            new(
                "lang.system",
                new LocalizedText("语言：跟随系统", "Language: Follow system"),
                appearanceCategory,
                new LocalizedText("界面 语言 自动", "language locale system auto"),
                "globe",
                null,
                null,
                null,
                () =>
                {
                    shell.Settings.SelectedLanguage = LanguagePreference.System;
                    return Task.CompletedTask;
                }),
            new(
                "lang.zh",
                new LocalizedText("语言：简体中文", "Language: Simplified Chinese"),
                appearanceCategory,
                new LocalizedText("中文 汉语 简体", "chinese zh zh-cn simplified"),
                "local_language",
                null,
                null,
                null,
                () =>
                {
                    shell.Settings.SelectedLanguage = LanguagePreference.ZhCn;
                    return Task.CompletedTask;
                }),
            new(
                "lang.en",
                new LocalizedText("语言：英文", "Language: English"),
                appearanceCategory,
                new LocalizedText("英语 英文", "english en en-us"),
                "local_language",
                null,
                null,
                null,
                () =>
                {
                    shell.Settings.SelectedLanguage = LanguagePreference.En;
                    return Task.CompletedTask;
                }),
        ];
    }
}
