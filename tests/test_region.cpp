// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/region.hpp"
#include <catch2/catch_test_macros.hpp>
#include <chrono>
#include <limits>

using namespace ais2api;
using namespace std::chrono_literals;

TEST_CASE("host region detection always yields usable browser values", "[fingerprint]") {
    const auto timezone = host_timezone();
    const auto locale = host_locale();
    INFO(timezone << " " << locale);
    CHECK(valid_timezone(timezone));
    CHECK(valid_locale(locale));
#ifdef _WIN32
    CHECK(fingerprint_platform() == "windows");
#else
    CHECK(fingerprint_platform() == "linux");
#endif
}

TEST_CASE("system locale strings normalize to language tags", "[fingerprint]") {
    using region_detail::normalize_locale;
    CHECK(normalize_locale("zh_CN.UTF-8") == "zh-CN");
    CHECK(normalize_locale("en_us.utf8@euro") == "en-US");
    CHECK(normalize_locale("ja-JP") == "ja-JP");
    CHECK(normalize_locale("zh-hant-tw") == "zh-Hant-TW");
    CHECK(normalize_locale("de") == "de");
    CHECK(normalize_locale("C").empty());
    CHECK(normalize_locale("POSIX").empty());
    CHECK(normalize_locale("C.UTF-8").empty());
    CHECK(normalize_locale("").empty());
    CHECK(normalize_locale("x").empty());
    CHECK(normalize_locale("en_US; rm -rf").empty());
}

TEST_CASE("zoneinfo paths map to IANA names", "[fingerprint]") {
    using region_detail::zone_from_path;
    CHECK(zone_from_path("/usr/share/zoneinfo/Asia/Tokyo") == "Asia/Tokyo");
    CHECK(zone_from_path("../usr/share/zoneinfo/America/Argentina/Buenos_Aires") == "America/Argentina/Buenos_Aires");
    CHECK(zone_from_path("/usr/share/zoneinfo/posix/Europe/Berlin") == "Europe/Berlin");
    CHECK(zone_from_path("/etc/localtime").empty());
    CHECK(zone_from_path("/usr/share/zoneinfo/").empty());
}

TEST_CASE("timezone and locale validation rejects unsafe browser arguments", "[fingerprint]") {
    for (const auto* zone : {"UTC", "Asia/Shanghai", "America/Port-au-Prince", "Etc/GMT+8", "America/Argentina/Buenos_Aires"})
        CHECK(valid_timezone(zone));
    for (const auto* zone : {"", "/Asia/Tokyo", "Asia/", "Asia//Tokyo", "../etc/passwd", "Asia/Tokyo --flag", "8Asia",
                             "Asia/Tokyo\n", "Asia/Tōkyō"})
        CHECK_FALSE(valid_timezone(zone));
    CHECK_FALSE(valid_timezone(std::string(65, 'A')));
    if (region_detail::browser_timezone_env("UTC", std::chrono::system_clock::now(), true).has_value()) {
        for (const auto* bogus : {"Asia/Beijing", "UTC+8", "Fake/Zone"}) CHECK_FALSE(valid_timezone(bogus));
    }
    for (const auto* locale : {"en", "zh-CN", "zh-Hans-CN", "es-419", "en-US-posix"})
        CHECK(valid_locale(locale));
    for (const auto* locale : {"", "e", "1n-US", "en_US", "en-", "en--US", "en-US x", "english-US-toolongsubtag"})
        CHECK_FALSE(valid_locale(locale));
}

TEST_CASE("POSIX fixed-offset TZ values invert UTC offsets and reject out-of-range values", "[fingerprint]") {
    using region_detail::posix_offset_tz;
    CHECK(posix_offset_tz(0s) == "UTC0");
    CHECK(posix_offset_tz(-8h) == "UTC+08:00");
    CHECK(posix_offset_tz(-7h) == "UTC+07:00");
    CHECK(posix_offset_tz(8h) == "UTC-08:00");
    CHECK(posix_offset_tz(5h + 30min) == "UTC-05:30");
    CHECK(posix_offset_tz(13h + 45min) == "UTC-13:45");
    CHECK(posix_offset_tz(-(3h + 30min)) == "UTC+03:30");
    CHECK(posix_offset_tz(1h + 2min + 3s) == "UTC-01:02:03");
    CHECK(posix_offset_tz(24h).empty());
    CHECK(posix_offset_tz(-24h).empty());
    CHECK(posix_offset_tz(std::chrono::seconds(std::numeric_limits<std::chrono::seconds::rep>::min())).empty());
}

TEST_CASE("browser TZ environment matches the account timezone across DST and platforms", "[fingerprint]") {
    using namespace std::chrono;
    using region_detail::browser_timezone_env;
    const auto winter = sys_days{2026y / January / 15} + 12h;
    const auto summer = sys_days{2026y / July / 15} + 12h;
    CHECK_FALSE(browser_timezone_env("", winter, true).has_value());
    CHECK_FALSE(browser_timezone_env("", winter, false).has_value());
    CHECK_FALSE(browser_timezone_env("../etc/passwd", winter, true).has_value());
    CHECK_FALSE(browser_timezone_env("../etc/passwd", winter, false).has_value());

    if (browser_timezone_env("UTC", winter, true).has_value()) {
        CHECK(browser_timezone_env("UTC", winter, true) == std::optional<std::string>("UTC0"));
        CHECK(browser_timezone_env("America/Los_Angeles", winter, true) == std::optional<std::string>("UTC+08:00"));
        CHECK(browser_timezone_env("America/Los_Angeles", summer, true) == std::optional<std::string>("UTC+07:00"));
        CHECK(browser_timezone_env("Asia/Shanghai", winter, true) == std::optional<std::string>("UTC-08:00"));
        CHECK(browser_timezone_env("Asia/Shanghai", summer, true) == std::optional<std::string>("UTC-08:00"));
        CHECK(browser_timezone_env("Asia/Kolkata", winter, true) == std::optional<std::string>("UTC-05:30"));
        CHECK(browser_timezone_env("Pacific/Chatham", winter, true) == std::optional<std::string>("UTC-13:45"));
        CHECK(browser_timezone_env("Pacific/Chatham", summer, true) == std::optional<std::string>("UTC-12:45"));
        CHECK_FALSE(browser_timezone_env("Asia/Beijing", winter, true).has_value());
        CHECK_FALSE(browser_timezone_env("Fake/Zone", winter, true).has_value());

        CHECK(browser_timezone_env("UTC", winter, false) == std::optional<std::string>(":UTC"));
        CHECK(browser_timezone_env("America/Los_Angeles", winter, false) ==
              std::optional<std::string>(":America/Los_Angeles"));
        CHECK(browser_timezone_env("Asia/Shanghai", winter, false) == std::optional<std::string>(":Asia/Shanghai"));
        CHECK_FALSE(browser_timezone_env("Asia/Beijing", winter, false).has_value());
        CHECK_FALSE(browser_timezone_env("Fake/Zone", winter, false).has_value());
    }
}
