// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Ais2Api.Client.Core.Formatting;
using Ais2Api.Client.Core.Localization;
using Ais2Api.Client.UI.Localization;
using Ais2Api.Client.UI.Services;
using Ais2Api.Client.UI.ViewModels;

namespace Ais2Api.Client.Shots;

/// <summary>A page to capture; <paramref name="Prepare"/> puts it in a particular state, such as an open panel.</summary>
internal sealed record ShotPage(string Name, NavigationModule Module, Action<MainShellViewModel>? Prepare = null);

internal readonly record struct ShotSize(int Width, int Height)
{
    public override string ToString() => $"{Width}x{Height}";
}

/// <summary>Command-line options of the screenshot tool.</summary>
internal sealed class ShotOptions
{
    public const string Usage = """
        Usage: ais2api-client-shots --out <dir> [options]

          --out <dir>        Output directory for PNG files (created if missing). Required.
          --pages <list>     Comma-separated pages (default: all). Known pages:
                             onboarding, onboarding-ready, workspace, workspace-add, dashboard,
                             command-palette, accounts, accounts-batch, account-details,
                             account-import, account-transfer, models, keys, key-created, usage, usage-week,
                             usage-custom, usage-request, logs, config, diagnostics,
                             diagnostics-bundle, diagnostics-maintenance, settings,
                             settings-licenses, password,
                             password-forced, more
          --themes <list>    Comma-separated themes: light, dark (default: light,dark)
          --sizes <list>     Comma-separated WIDTHxHEIGHT sizes in DIPs
                             (default: 1280x800,900x700,412x915)
          --scale <factor>   Render scaling, for example 2 for HiDPI images (default: 1)
          --accent <name>    Accent color: blue, teal, purple, plum, slate or system
                             (default: blue)
          --lang <list>      Comma-separated languages: zh-CN, en (default: zh-CN)
          --icon-sheet       Render every icon resource to icons-<theme>.png instead of pages.
          --gallery          Render every custom control to gallery-<theme>-<size>.png instead
                             of pages (default sizes: 1100x1700,412x3000).
          --overlays         Also capture each page with sample InfoBars open (<page>-toasts-...),
                             with a sample dialog (<page>-dialog-...) and, at compact widths,
                             with the navigation pane open (<page>-pane-...).
          -h, --help         Show this help.

        Files are named <page>-<theme>-<width>x<height>.png, with the accent added after the
        theme when it is not blue and -en added before the extension for English. The tool renders the real MainShellView against an in-memory
        synthetic gateway; it never contacts a real gateway.
        """;

    public static IReadOnlyList<ShotPage> AllPages { get; } =
    [
        new("onboarding", NavigationModule.WorkspaceConnect, static shell =>
        {
            var onboarding = new OnboardingViewModel(shell, shell.ConfirmModal);
            _ = shell.Context.Dialogs.ShowAsync(new DialogRequest(Tr.OnboardingTitle, string.Empty)
            {
                Content = onboarding,
                PrimaryText = Tr.StartAndConnect,
                CloseText = Tr.Skip,
                IsWide = true,
            });
        }),
        new("onboarding-ready", NavigationModule.DashboardQueue, static shell =>
        {
            var onboarding = new OnboardingViewModel(shell, shell.ConfirmModal);
            onboarding.ShowReadyStep(Tr.DefaultLocalProfileName, "http://127.0.0.1:18451/v1");
            _ = shell.Context.Dialogs.ShowAsync(new DialogRequest(Tr.OnboardingTitle, string.Empty)
            {
                Content = onboarding,
                PrimaryText = Tr.StartAndConnect,
                CloseText = Tr.Skip,
                IsWide = true,
            });
        }),
        new("workspace", NavigationModule.WorkspaceConnect),
        new("workspace-add", NavigationModule.WorkspaceConnect, static shell => shell.WorkspaceConnect.OpenAddGatewayCommand.Execute(null)),
        new("dashboard", NavigationModule.DashboardQueue),
        new("command-palette", NavigationModule.DashboardQueue, static shell => shell.OpenCommandPalette()),
        new("accounts", NavigationModule.Accounts),
        new("accounts-batch", NavigationModule.Accounts, static shell =>
        {
            // Select two accounts so the adaptive batch action bar renders in the shot.
            AccountsViewModel accounts = shell.Accounts;
            foreach (AccountRowViewModel row in accounts.Accounts.Take(2))
            {
                row.IsSelectedForBatch = true;
            }
        }),
        new("account-details", NavigationModule.Accounts, static shell =>
        {
            // The account with cooldowns and today's usage shows the most of the details page.
            AccountsViewModel accounts = shell.Accounts;
            accounts.OpenDetailsCommand.Execute(
                accounts.Accounts.FirstOrDefault(static row => row.Id == "demo-03") ?? accounts.Accounts.FirstOrDefault());
        }),
        new("account-import", NavigationModule.Accounts, static shell =>
        {
            // The verifying mode shows every field of the dialog.
            shell.Accounts.OpenImportCommand.Execute(null);
            shell.Accounts.Import.IsVerify = true;
        }),
        new("account-transfer", NavigationModule.Accounts, static shell => shell.Accounts.OpenTransferCommand.Execute(null)),
        new("models", NavigationModule.Models),
        new("keys", NavigationModule.Keys),
        new("key-created", NavigationModule.Keys, static shell =>
        {
            // Creating a key opens the one-time dialog once the synthetic gateway answers.
            shell.Keys.NewKeyName = Locale.T("演示应用", "Demo app");
            _ = shell.Keys.CreateKeyAsync();
        }),
        new("usage", NavigationModule.Stats),
        new("usage-week", NavigationModule.Stats, static shell => shell.Stats.SelectedRange = UsageRange.Week),
        new("usage-custom", NavigationModule.Stats, static shell =>
        {
            // Custom dates with the end before the start show the dates card and its error.
            shell.Stats.SelectedRange = UsageRange.Custom;
            shell.Stats.CustomStartDate = "2026-11-20";
            shell.Stats.CustomEndDate = "2026-11-10";
        }),
        new("usage-request", NavigationModule.Stats, static shell =>
        {
            // The failed request with three runs shows errors and why a run has no price.
            StatsViewModel stats = shell.Stats;
            _ = stats.InspectRequestAsync(stats.Requests.FirstOrDefault(static r => r.Id == "req-demo-7f36") ?? stats.Requests.FirstOrDefault());
        }),
        new("logs", NavigationModule.Logs, static shell =>
        {
            // The failed browser line shows the tone stripe and the details panel.
            LogsViewModel logs = shell.Logs;
            logs.SelectedLine = logs.VisibleLines.LastOrDefault(static line => line.Tone == SemanticTone.Critical)
                ?? logs.VisibleLines.LastOrDefault();
        }),
        new("config", NavigationModule.Config),
        new("diagnostics", NavigationModule.Diagnostics),
        new("diagnostics-bundle", NavigationModule.Diagnostics, static shell =>
        {
            // The export dialog once collected, with a description typed in.
            var bundle = new DiagnosticsBundleDialogViewModel(shell.Context)
            {
                Description = Locale.T("切换账号后导出一直失败。", "Exports keep failing after switching accounts."),
            };
            _ = bundle.PrepareAsync();
            _ = shell.Context.Dialogs.ShowAsync(new DialogRequest(Tr.ExportDiagnostics, string.Empty)
            {
                Content = bundle,
                PrimaryText = Tr.SaveBundle,
                CloseText = Tr.Cancel,
                IsWide = true,
            });
        }),
        new("diagnostics-maintenance", NavigationModule.Diagnostics, static shell =>
        {
            // The doctor result and the maintenance log open under the local runtime cards.
            _ = shell.Diagnostics.RunLocalDoctorAsync();
            _ = shell.Diagnostics.MaintainCamoufoxRuntimeAsync();
        }),
        new("settings", NavigationModule.Settings),
        new("settings-licenses", NavigationModule.Settings, static shell =>
        {
            // Both license expanders open, with a row per component.
            shell.Settings.IsSourceOffersExpanded = true;
            shell.Settings.IsNoticesExpanded = true;
        }),
        new("password", NavigationModule.ChangePassword, static shell =>
        {
            // A new password that meets some rules but not the confirmation.
            shell.ChangePassword.NewPassword = "demo-pass-2026";
        }),
        new("password-forced", NavigationModule.ChangePassword, static shell =>
        {
            // A gateway that still uses the default password locks the shell to this page.
            shell.IsPasswordChangeLocked = true;
            shell.ChangePassword.Configure(forced: true);
        }),
        new("more", NavigationModule.More),
    ];

    public static IReadOnlyList<string> AllThemes { get; } = ["light", "dark"];

    public static IReadOnlyList<ShotSize> DefaultSizes { get; } = [new(1280, 800), new(900, 700), new(412, 915)];

    public static IReadOnlyList<ShotSize> GallerySizes { get; } = [new(1100, 1700), new(412, 3000)];

    public static IReadOnlyList<ClientLanguage> DefaultLanguages { get; } = [ClientLanguage.ZhCn];

    public string OutputDirectory { get; private init; } = string.Empty;
    public IReadOnlyList<ShotPage> Pages { get; private init; } = AllPages;
    public IReadOnlyList<string> Themes { get; private init; } = AllThemes;
    public IReadOnlyList<ShotSize> Sizes { get; private init; } = DefaultSizes;
    public double Scale { get; private init; } = 1.0;
    public ClientAccent Accent { get; private init; } = ClientAccent.Blue;
    public IReadOnlyList<ClientLanguage> Languages { get; private init; } = DefaultLanguages;
    public bool IconSheet { get; private init; }
    public bool Gallery { get; private init; }
    public bool Overlays { get; private init; }
    public bool ShowHelp { get; private init; }

    /// <summary>Output file name for one capture in the current <see cref="Locale"/> language.</summary>
    public string FileName(ShotPage page, string theme, ShotSize size)
    {
        string accent = Accent == ClientAccent.Blue ? string.Empty : $"-{Accent.ToString().ToLowerInvariant()}";
        string language = Locale.Current == ClientLanguage.En ? "-en" : string.Empty;
        return $"{page.Name}-{theme}{accent}-{size}{language}.png";
    }

    /// <exception cref="ArgumentException">The arguments are invalid.</exception>
    public static ShotOptions Parse(IReadOnlyList<string> args)
    {
        string? output = null;
        IReadOnlyList<ShotPage> pages = AllPages;
        IReadOnlyList<string> themes = AllThemes;
        IReadOnlyList<ShotSize>? sizes = null;
        double scale = 1.0;
        ClientAccent accent = ClientAccent.Blue;
        IReadOnlyList<ClientLanguage> languages = DefaultLanguages;
        bool iconSheet = false;
        bool gallery = false;
        bool overlays = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "-h":
                case "--help":
                    return new ShotOptions { ShowHelp = true };
                case "--out":
                    output = Value(args, ref i, arg);
                    break;
                case "--pages":
                    pages = [.. SplitList(Value(args, ref i, arg)).Select(ParsePage)];
                    break;
                case "--themes":
                    themes = [.. SplitList(Value(args, ref i, arg)).Select(ParseTheme)];
                    break;
                case "--sizes":
                    sizes = [.. SplitList(Value(args, ref i, arg)).Select(ParseSize)];
                    break;
                case "--scale":
                    string rawScale = Value(args, ref i, arg);
                    if (!double.TryParse(rawScale, NumberStyles.Float, CultureInfo.InvariantCulture, out scale) || scale is < 0.5 or > 4.0)
                    {
                        throw new ArgumentException($"--scale must be a number between 0.5 and 4, got '{rawScale}'.");
                    }

                    break;
                case "--accent":
                    accent = ParseAccent(Value(args, ref i, arg));
                    break;
                case "--lang":
                    languages = [.. SplitList(Value(args, ref i, arg)).Select(ParseLanguage).Distinct()];
                    break;
                case "--icon-sheet":
                    iconSheet = true;
                    break;
                case "--gallery":
                    gallery = true;
                    break;
                case "--overlays":
                    overlays = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown argument '{arg}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            throw new ArgumentException("--out is required.");
        }

        return new ShotOptions
        {
            OutputDirectory = Path.GetFullPath(output),
            Pages = pages,
            Themes = themes,
            Sizes = sizes ?? (gallery ? GallerySizes : DefaultSizes),
            Scale = scale,
            Accent = accent,
            Languages = languages,
            IconSheet = iconSheet,
            Gallery = gallery,
            Overlays = overlays,
        };
    }

    private static string Value(IReadOnlyList<string> args, ref int index, string name)
    {
        if (index + 1 >= args.Count || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"{name} needs a value.");
        }

        index++;
        return args[index];
    }

    private static IEnumerable<string> SplitList(string value)
    {
        string[] items = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (items.Length == 0)
        {
            throw new ArgumentException("A list option needs at least one item.");
        }

        return items.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static ShotPage ParsePage(string name) =>
        AllPages.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? (string.Equals(name, "stats", StringComparison.OrdinalIgnoreCase) ? AllPages.First(p => p.Module == NavigationModule.Stats) : null)
        ?? throw new ArgumentException($"Unknown page '{name}'. Known pages: {string.Join(", ", AllPages.Select(p => p.Name))}.");

    private static string ParseTheme(string name) =>
        AllThemes.FirstOrDefault(t => string.Equals(t, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Unknown theme '{name}'. Use light or dark.");

    private static ClientAccent ParseAccent(string name) =>
        Enum.TryParse(name, ignoreCase: true, out ClientAccent accent) && Enum.IsDefined(accent) && !char.IsDigit(name[0])
            ? accent
            : throw new ArgumentException($"Unknown accent '{name}'. Use blue, teal, purple, plum, slate or system.");

    private static ClientLanguage ParseLanguage(string name) => name.ToUpperInvariant() switch
    {
        "ZH" or "ZH-CN" or "ZH-HANS" => ClientLanguage.ZhCn,
        "EN" or "EN-US" => ClientLanguage.En,
        _ => throw new ArgumentException($"Unknown language '{name}'. Use zh-CN or en."),
    };

    private static ShotSize ParseSize(string value)
    {
        string[] parts = value.Split('x', 'X');
        if (parts.Length == 2 &&
            int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width) &&
            int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height) &&
            width is >= 320 and <= 3840 &&
            height is >= 320 and <= 4320)
        {
            return new ShotSize(width, height);
        }

        throw new ArgumentException($"Invalid size '{value}'. Use WIDTHxHEIGHT between 320x320 and 3840x4320.");
    }
}
