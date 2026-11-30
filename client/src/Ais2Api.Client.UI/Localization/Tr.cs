// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.UI.Localization;

/// <summary>
/// The UI's texts in Chinese and English, one partial file per area (Tr.Common.cs, Tr.Shell.cs and so
/// on). Plain texts are properties read each time, so anything built after a language switch shows the
/// new language; texts with numbers are methods. AXAML reads them with <c>{x:Static l:Tr.Name}</c>,
/// which is why the shell rebuilds its views when <see cref="Locale.Changed"/> fires.
/// </summary>
/// <remarks>English wording follows the glossary on <see cref="Locale"/>.</remarks>
public static partial class Tr
{
    private static string T(string zh, string en) => Locale.T(zh, en);

    /// <summary>
    /// Whether <paramref name="value"/> is the text <paramref name="text"/> reads in any language, so a
    /// default the user kept (such as a suggested name) can follow a language switch.
    /// </summary>
    public static bool IsInAnyLanguage(string? value, Func<string> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (ClientLanguage language in Enum.GetValues<ClientLanguage>())
        {
            using (Locale.Override(language))
            {
                if (string.Equals(value, text(), StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A gateway profile's name to show. Profiles keep the suggested name (<see cref="DefaultLocalProfileName"/>,
    /// <see cref="DefaultRemoteProfileName"/>) in the language it was saved in; it reads in the current one.
    /// </summary>
    public static string GatewayName(string name) =>
        IsInAnyLanguage(name, static () => DefaultLocalProfileName) ? DefaultLocalProfileName
        : IsInAnyLanguage(name, static () => DefaultRemoteProfileName) ? DefaultRemoteProfileName
        : name;

    /// <summary>"1 account" or "3 accounts" in English; the Chinese text as given.</summary>
    private static string Count(string zh, long count, string singular, string? plural = null) =>
        Locale.IsEnglish ? Locale.Plural(count, singular, plural) : zh;
}
