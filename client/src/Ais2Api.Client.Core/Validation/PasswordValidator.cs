// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Ais2Api.Client.Core.Localization;

namespace Ais2Api.Client.Core.Validation;

public readonly record struct PasswordRuleResult(string Id, bool Satisfied, string Description);

public sealed record PasswordValidationResult(
    bool LengthValid,
    bool VisibleAsciiOnly,
    bool NotDefaultPassword,
    bool DiffersFromCurrent,
    bool MatchesConfirmation,
    IReadOnlyList<PasswordRuleResult> Rules)
{
    public bool IsValid =>
        LengthValid &&
        VisibleAsciiOnly &&
        NotDefaultPassword &&
        DiffersFromCurrent &&
        MatchesConfirmation;
}

/// <summary>
/// Five-rule management password validator matching <c>src/config.cpp</c>
/// (<c>validate_admin_password</c>) and <c>webui/src/views/ChangePasswordView.vue</c>.
/// </summary>
public static class PasswordValidator
{
    public const string DefaultAdminPassword = "admin";
    public const int MinLength = 8;
    public const int MaxLength = 4096;

    public static bool IsVisibleAsciiWithoutWhitespace(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (char ch in value)
        {
            if (ch < 33 || ch > 126)
            {
                return false;
            }
        }

        return true;
    }

    public static PasswordValidationResult Validate(
        string? newPassword,
        string? confirmation,
        string? currentPassword = null)
    {
        string pw = newPassword ?? string.Empty;
        string confirm = confirmation ?? string.Empty;
        string current = currentPassword ?? string.Empty;

        bool lengthOk = pw.Length is >= MinLength and <= MaxLength;
        bool asciiOk = pw.Length > 0 && IsVisibleAsciiWithoutWhitespace(pw);
        bool notDefaultOk = pw.Length > 0 && !string.Equals(pw, DefaultAdminPassword, StringComparison.Ordinal);
        bool differsOk = pw.Length > 0 && !string.Equals(pw, current, StringComparison.Ordinal);
        bool matchesOk = pw.Length > 0 && string.Equals(pw, confirm, StringComparison.Ordinal);

        PasswordRuleResult[] rules =
        [
            new("length", lengthOk, Locale.T("8–4096 个字符", "8–4096 characters")),
            new("ascii", asciiOk, Locale.T("仅可见 ASCII 字符，不含空格", "Visible ASCII characters only, no spaces")),
            new("not_default", notDefaultOk, Locale.T("不能是默认密码 admin", "Not the default password admin")),
            new("not_current", differsOk, Locale.T("与当前密码不同", "Different from the current password")),
            new("matches_confirmation", matchesOk, Locale.T("两次输入一致", "Both entries match")),
        ];

        return new PasswordValidationResult(lengthOk, asciiOk, notDefaultOk, differsOk, matchesOk, rules);
    }
}
