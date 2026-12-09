// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;

namespace Ais2Api.Client.Core.Localization;

/// <summary>A language the client is translated into.</summary>
public enum ClientLanguage
{
    /// <summary>Simplified Chinese, the language the client was written in.</summary>
    ZhCn,

    /// <summary>English.</summary>
    En,
}

/// <summary>The language the user chose in the settings.</summary>
public enum LanguagePreference
{
    /// <summary>Follow the operating system: Chinese for a Chinese display language, English otherwise.</summary>
    System,

    /// <summary>Always Simplified Chinese.</summary>
    ZhCn,

    /// <summary>Always English.</summary>
    En,
}

/// <summary>
/// The client's current language, and the pick between a Chinese and an English text. Texts live next
/// to the code that uses them as <c>Locale.T("中文", "English")</c>; the UI keeps its strings in the
/// <c>Tr</c> tables.
/// </summary>
/// <remarks>
/// English style: sentence case, short and plain, no trailing period on labels and buttons. Terms:
/// <list type="bullet">
/// <item>概览 Overview, 账号 Accounts, 模型 Models, API 密钥 API keys, 用量统计 Usage, 日志 Logs,
/// 服务配置 Configuration, 诊断 Diagnostics, 工作区 Workspace, 设置 Settings.</item>
/// <item>网关 gateway, 本机托管网关 local gateway, 远程网关 remote gateway, 管理密钥 admin key.</item>
/// <item>冷却 cooldown / cooling down, 首选账号 preferred account, 订阅等级 plan, 每日额度 daily quota,
/// 浏览器后端 browser backend, 指纹 fingerprint, 探测 probe, 导入 import.</item>
/// <item>生成中 Generating, 就绪 Ready, 未就绪 Not ready, 排队 queued, 续接 continuation.</item>
/// </list>
/// Numbers keep the invariant culture in both languages; only the words change.
/// </remarks>
public static class Locale
{
    private static readonly CultureInfo SystemUiCulture = CultureInfo.CurrentUICulture;
    private static readonly AsyncLocal<ClientLanguage?> FlowOverride = new();
    private static volatile int s_current = (int)FromCulture(SystemUiCulture);

    /// <summary>Raised after <see cref="Set(ClientLanguage)"/> changes the language.</summary>
    public static event EventHandler? Changed;

    /// <summary>The language texts are picked in: the flow's override if any, else the app's language.</summary>
    public static ClientLanguage Current => FlowOverride.Value ?? (ClientLanguage)s_current;

    public static bool IsEnglish => Current == ClientLanguage.En;

    /// <summary>The culture of <see cref="Current"/>, for the UI culture of framework controls.</summary>
    public static CultureInfo Culture => CultureFor(Current);

    /// <summary>The language the operating system's display language maps to.</summary>
    public static ClientLanguage DetectSystem() => FromCulture(SystemUiCulture);

    /// <summary>Chinese for any <c>zh</c> culture, English for everything else.</summary>
    public static ClientLanguage FromCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return string.Equals(culture.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase)
            ? ClientLanguage.ZhCn
            : ClientLanguage.En;
    }

    public static ClientLanguage Resolve(LanguagePreference preference) => preference switch
    {
        LanguagePreference.ZhCn => ClientLanguage.ZhCn,
        LanguagePreference.En => ClientLanguage.En,
        _ => DetectSystem(),
    };

    public static void Set(LanguagePreference preference) => Set(Resolve(preference));

    /// <summary>
    /// Switches the app's language. The UI culture follows, so framework controls (date pickers, text
    /// box menus) speak the same language; number formatting stays explicit and invariant.
    /// </summary>
    public static void Set(ClientLanguage language)
    {
        CultureInfo culture = CultureFor(language);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
        if (Interlocked.Exchange(ref s_current, (int)language) != (int)language)
        {
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Picks texts in <paramref name="language"/> for the current async flow only, until disposed; the
    /// app's language and other flows are untouched. Meant for tests that run in parallel.
    /// </summary>
    public static IDisposable Override(ClientLanguage language)
    {
        ClientLanguage? previous = FlowOverride.Value;
        FlowOverride.Value = language;
        return new OverrideScope(previous);
    }

    /// <summary>The text for the current language.</summary>
    public static string T(string zh, string en) => IsEnglish ? en : zh;

    /// <summary>An English count with its noun, such as "1 model" or "1,234 models".</summary>
    public static string Plural(long count, string singular, string? plural = null) =>
        $"{count.ToString("#,0", CultureInfo.InvariantCulture)} {(count == 1 ? singular : plural ?? singular + "s")}";

    private static CultureInfo CultureFor(ClientLanguage language) =>
        CultureFor(language, CultureInfo.GetCultureInfo);

    internal static CultureInfo CultureFor(ClientLanguage language, Func<string, CultureInfo> lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        string name = language == ClientLanguage.En ? "en-US" : "zh-CN";
        try
        {
            return lookup(name);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    private sealed class OverrideScope(ClientLanguage? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                FlowOverride.Value = previous;
            }
        }
    }
}

/// <summary>A text in both languages, for tables built once; <see cref="Value"/> picks the current one.</summary>
public readonly record struct LocalizedText(string Zh, string En)
{
    public string Value => Locale.T(Zh, En);

    public override string ToString() => Value;
}
