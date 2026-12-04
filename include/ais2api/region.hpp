// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "common.hpp"
#include <chrono>
#include <optional>

namespace ais2api {
// Region settings of the computer running ais2api, used as the default browser
// fingerprint timezone and locale. Detection never fails: it falls back to
// UTC and en-US.
std::string host_timezone();
std::string host_locale();

// Firefox identity host OS label: "windows" on Windows, "linux" elsewhere.
std::string_view fingerprint_platform();

// IANA zone names such as "Asia/Tokyo", "America/Argentina/Buenos_Aires" or "UTC".
bool valid_timezone(std::string_view value);
// BCP 47 language tags such as "zh-CN", "en-US" or "zh-Hant-TW".
bool valid_locale(std::string_view value);

namespace region_detail {
// "zh_CN.UTF-8@pinyin" -> "zh-CN"; returns empty for C/POSIX or invalid input.
std::string normalize_locale(std::string_view value);
// "/usr/share/zoneinfo/Asia/Tokyo" -> "Asia/Tokyo"; empty when not a zoneinfo path.
std::string zone_from_path(std::string_view path);
// Formats a UTC offset (positive east of UTC, negative west) as a fixed-offset
// POSIX TZ value without a DST rule (sign inverted: -08:00 -> "UTC+08:00",
// +05:30 -> "UTC-05:30", 0 -> "UTC0"). Empty when |utc_offset| >= 24 hours.
std::string posix_offset_tz(std::chrono::seconds utc_offset);
// Value for a child browser's TZ environment variable matching `timezone` at
// `at`, or empty when `timezone` is empty, invalid, or cannot be resolved on
// this system. When `fixed_offset_only` is true (Windows UCRT, which ignores
// IANA names and applies US DST rules whenever a DST abbreviation is present),
// returns a fixed-offset POSIX TZ without a DST rule; otherwise returns
// ":<iana>" when zoneinfo is present so libc tracks DST natively.
std::optional<std::string> browser_timezone_env(
    std::string_view timezone,
    std::chrono::system_clock::time_point at = std::chrono::system_clock::now(),
    bool fixed_offset_only =
#ifdef _WIN32
        true
#else
        false
#endif
);
} // namespace region_detail
} // namespace ais2api
