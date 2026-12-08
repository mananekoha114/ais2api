// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "ais2api/common.hpp"
#include <algorithm>
#include <array>
#include <cctype>
#include <cstdint>

namespace ais2api::browser_detail {
inline std::string lowercase_ascii(std::string_view text) {
    std::string out(text);
    std::transform(out.begin(), out.end(), out.begin(),
                   [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return out;
}

inline std::string_view trim_ascii(std::string_view text) {
    while (!text.empty() && std::isspace(static_cast<unsigned char>(text.front())))
        text.remove_prefix(1);
    while (!text.empty() && std::isspace(static_cast<unsigned char>(text.back())))
        text.remove_suffix(1);
    return text;
}

inline std::int64_t days_from_civil(int year, unsigned month, unsigned day) {
    year -= month <= 2 ? 1 : 0;
    const int era = (year >= 0 ? year : year - 399) / 400;
    const unsigned yoe = static_cast<unsigned>(year - era * 400);
    const unsigned doy = (153 * (month > 2 ? month - 3u : month + 9u) + 2) / 5 + day - 1;
    const unsigned doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    return static_cast<std::int64_t>(era) * 146097 + static_cast<std::int64_t>(doe) - 719468;
}

// Parses HTTP Retry-After header values: integer delta-seconds or RFC 9110
// IMF-fixdate (UTC), clamped to 86400 seconds. Returns 0 when absent, past, or
// malformed.
inline unsigned parse_retry_after_header(std::string_view raw,
                                         std::int64_t now_seconds = unix_seconds()) {
    const auto value = trim_ascii(raw);
    if (value.empty())
        return 0;
    if (std::all_of(value.begin(), value.end(),
                    [](unsigned char c) { return std::isdigit(c) != 0; })) {
        std::uint64_t seconds = 0;
        for (char c : value) {
            seconds = seconds * 10 + static_cast<unsigned>(c - '0');
            if (seconds >= 86400)
                return 86400;
        }
        return static_cast<unsigned>(seconds);
    }
    // RFC 9110 IMF-fixdate: "Sun, 06 Nov 1994 08:49:37 GMT"
    std::size_t pos = 0;
    auto skip_ws = [&] {
        while (pos < value.size() && (value[pos] == ' ' || value[pos] == '\t'))
            ++pos;
    };
    auto parse_uint = [&](std::size_t min_digits, std::size_t max_digits, unsigned &out) {
        std::size_t start = pos;
        unsigned v = 0;
        while (pos < value.size() && std::isdigit(static_cast<unsigned char>(value[pos])) &&
               pos - start < max_digits) {
            v = v * 10 + static_cast<unsigned>(value[pos] - '0');
            ++pos;
        }
        if (pos - start < min_digits)
            return false;
        out = v;
        return true;
    };
    // Optional 3-letter weekday + ','
    if (value.size() < 20)
        return 0;
    for (int i = 0; i < 3; ++i) {
        if (!std::isalpha(static_cast<unsigned char>(value[pos++])))
            return 0;
    }
    if (pos >= value.size() || value[pos++] != ',')
        return 0;
    skip_ws();
    unsigned day = 0;
    if (!parse_uint(1, 2, day))
        return 0;
    skip_ws();
    if (pos + 3 > value.size())
        return 0;
    const auto mon_str = lowercase_ascii(value.substr(pos, 3));
    pos += 3;
    constexpr std::array<std::string_view, 12> months{
        "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"};
    unsigned month = 0;
    for (std::size_t i = 0; i < months.size(); ++i) {
        if (months[i] == mon_str) {
            month = static_cast<unsigned>(i + 1);
            break;
        }
    }
    if (month == 0)
        return 0;
    skip_ws();
    unsigned year = 0;
    if (!parse_uint(4, 4, year) || year < 1970)
        return 0;
    const bool leap = (year % 4 == 0 && year % 100 != 0) || (year % 400 == 0);
    constexpr std::array<unsigned, 12> month_days{31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31};
    const unsigned max_day = month == 2 && leap ? 29u : month_days[month - 1];
    if (day < 1 || day > max_day)
        return 0;
    skip_ws();
    unsigned hour = 0, minute = 0, second = 0;
    if (!parse_uint(2, 2, hour) || pos >= value.size() || value[pos++] != ':')
        return 0;
    if (!parse_uint(2, 2, minute) || pos >= value.size() || value[pos++] != ':')
        return 0;
    if (!parse_uint(2, 2, second))
        return 0;
    if (hour > 23 || minute > 59 || second > 60)
        return 0;
    if (second == 60)
        second = 59;
    skip_ws();
    if (pos + 3 != value.size())
        return 0;
    if (lowercase_ascii(value.substr(pos, 3)) != "gmt")
        return 0;
    const std::int64_t target = days_from_civil(static_cast<int>(year), month, day) * 86400 +
                                static_cast<std::int64_t>(hour) * 3600 +
                                static_cast<std::int64_t>(minute) * 60 +
                                static_cast<std::int64_t>(second);
    const std::int64_t delta = target - now_seconds;
    if (delta <= 0)
        return 0;
    return static_cast<unsigned>(std::min<std::int64_t>(86400, delta));
}

inline unsigned parse_duration_seconds(std::string_view raw) {
    const auto text = trim_ascii(raw);
    if (text.size() < 2)
        return 0;
    if (text.back() != 's' && text.back() != 'S')
        return 0;
    const auto body = text.substr(0, text.size() - 1);
    std::size_t pos = 0;
    std::uint64_t seconds = 0;
    bool has_int = false;
    while (pos < body.size() && std::isdigit(static_cast<unsigned char>(body[pos]))) {
        has_int = true;
        if (seconds < 86400)
            seconds = seconds * 10 + static_cast<unsigned>(body[pos] - '0');
        ++pos;
    }
    if (!has_int)
        return 0;
    bool has_nonzero_frac = false;
    if (pos < body.size()) {
        if (body[pos] != '.')
            return 0;
        ++pos;
        if (pos >= body.size())
            return 0;
        while (pos < body.size()) {
            if (!std::isdigit(static_cast<unsigned char>(body[pos])))
                return 0;
            if (body[pos] != '0')
                has_nonzero_frac = true;
            ++pos;
        }
    }
    if (seconds == 0 && !has_nonzero_frac)
        return 0;
    const std::uint64_t total = seconds + (has_nonzero_frac ? 1 : 0);
    return static_cast<unsigned>(std::clamp<std::uint64_t>(total, 1, 86400));
}

inline unsigned parse_jspb_duration(const json::value &value) {
    if (value.is_string())
        return parse_duration_seconds(value.as_string());
    if (!value.is_array())
        return 0;
    const auto &arr = value.as_array();
    if (arr.empty())
        return 0;
    if (arr.size() <= 2 && arr[0].is_int64() && arr[0].as_int64() >= 0) {
        const std::int64_t sec = arr[0].as_int64();
        std::int64_t nanos = 0;
        if (arr.size() == 2) {
            if (!arr[1].is_int64() || arr[1].as_int64() < 0 || arr[1].as_int64() >= 1000000000)
                return 0;
            nanos = arr[1].as_int64();
        }
        if (sec == 0 && nanos == 0)
            return 0;
        const std::uint64_t total = static_cast<std::uint64_t>(sec) + (nanos > 0 ? 1 : 0);
        return static_cast<unsigned>(std::clamp<std::uint64_t>(total, 1, 86400));
    }
    return parse_jspb_duration(arr[0]);
}

inline unsigned extract_retry_info_seconds(const json::value &value, unsigned depth = 0) {
    if (depth > 16)
        return 0;
    if (value.is_object()) {
        const auto &obj = value.as_object();
        const auto type_str = string_or(obj, "@type", string_or(obj, "type"));
        if (type_str.find("RetryInfo") != std::string::npos) {
            const json::value *delay = obj.if_contains("retryDelay");
            if (!delay)
                delay = obj.if_contains("retry_delay");
            if (delay) {
                if (delay->is_string()) {
                    if (const auto s = parse_duration_seconds(delay->as_string()))
                        return s;
                } else if (delay->is_object()) {
                    const auto &d = delay->as_object();
                    std::int64_t sec = 0;
                    std::int64_t nanos = 0;
                    if (auto sp = d.if_contains("seconds")) {
                        if (sp->is_int64() && sp->as_int64() >= 0)
                            sec = sp->as_int64();
                        else if (sp->is_string()) {
                            const auto s = parse_retry_after_header(sp->as_string(), 0);
                            sec = static_cast<std::int64_t>(s);
                        }
                    }
                    if (auto np = d.if_contains("nanos"); np && np->is_int64() && np->as_int64() > 0)
                        nanos = np->as_int64();
                    if (sec > 0 || nanos > 0) {
                        const std::uint64_t total =
                            static_cast<std::uint64_t>(sec) + (nanos > 0 ? 1 : 0);
                        return static_cast<unsigned>(std::clamp<std::uint64_t>(total, 1, 86400));
                    }
                }
            }
        }
        for (const auto &entry : obj) {
            if (const auto s = extract_retry_info_seconds(entry.value(), depth + 1))
                return s;
        }
        return 0;
    }
    if (value.is_array()) {
        const auto &arr = value.as_array();
        if (!arr.empty() && arr[0].is_string() &&
            std::string_view(arr[0].as_string()).find("RetryInfo") != std::string_view::npos) {
            for (std::size_t i = 1; i < arr.size(); ++i) {
                if (const auto s = parse_jspb_duration(arr[i]))
                    return s;
            }
        }
        for (const auto &child : arr) {
            if (const auto s = extract_retry_info_seconds(child, depth + 1))
                return s;
        }
    }
    return 0;
}

inline unsigned extract_prose_retry_seconds(std::string_view message) {
    if (message.empty())
        return 0;
    const auto lower = lowercase_ascii(message);
    for (const std::string_view prefix : {"retry in ", "retry after "}) {
        std::size_t start = 0;
        while ((start = lower.find(prefix, start)) != std::string::npos) {
            std::size_t pos = start + prefix.size();
            while (pos < lower.size() && lower[pos] == ' ')
                ++pos;
            std::uint64_t num = 0;
            bool has_digits = false;
            while (pos < lower.size() && std::isdigit(static_cast<unsigned char>(lower[pos]))) {
                has_digits = true;
                if (num < 86400000)
                    num = num * 10 + static_cast<unsigned>(lower[pos] - '0');
                ++pos;
            }
            if (!has_digits) {
                start += prefix.size();
                continue;
            }
            bool has_nonzero_frac = false;
            if (pos < lower.size() && lower[pos] == '.') {
                ++pos;
                while (pos < lower.size() && std::isdigit(static_cast<unsigned char>(lower[pos]))) {
                    if (lower[pos] != '0')
                        has_nonzero_frac = true;
                    ++pos;
                }
            }
            while (pos < lower.size() && lower[pos] == ' ')
                ++pos;
            const auto tail = std::string_view(lower).substr(pos);
            auto next_non_alpha = [&](std::size_t len) {
                return tail.size() == len || !std::isalpha(static_cast<unsigned char>(tail[len]));
            };
            if (tail.starts_with("ms") && next_non_alpha(2)) {
                const std::uint64_t sec = (num + (has_nonzero_frac ? 1 : 0) + 999) / 1000;
                if (sec > 0)
                    return static_cast<unsigned>(std::clamp<std::uint64_t>(sec, 1, 86400));
            } else if ((tail.starts_with("s") && next_non_alpha(1)) ||
                       (tail.starts_with("sec") && next_non_alpha(3)) ||
                       tail.starts_with("second")) {
                const std::uint64_t sec = num + (has_nonzero_frac ? 1 : 0);
                if (sec > 0)
                    return static_cast<unsigned>(std::clamp<std::uint64_t>(sec, 1, 86400));
            } else if ((tail.starts_with("m") && next_non_alpha(1)) ||
                       (tail.starts_with("min") && next_non_alpha(3)) ||
                       tail.starts_with("minute")) {
                const std::uint64_t sec = num * 60 + (has_nonzero_frac ? 1 : 0);
                if (sec > 0)
                    return static_cast<unsigned>(std::clamp<std::uint64_t>(sec, 1, 86400));
            }
            start += prefix.size();
        }
    }
    return 0;
}

inline unsigned extract_retry_delay_seconds(const json::value &details, std::string_view message) {
    if (!details.is_null()) {
        if (const auto s = extract_retry_info_seconds(details))
            return s;
    }
    return extract_prose_retry_seconds(message);
}

inline void classify_429_semantics(Error &error, std::string_view lower) {
    auto has_any = [&](std::initializer_list<std::string_view> needles) {
        for (const auto needle : needles) {
            if (lower.find(needle) != std::string_view::npos)
                return true;
        }
        return false;
    };
    if (has_any({"per minute", "perminute", "per_minute", "requestsperminute", "tokensperminute"})) {
        error.quota_scope = "minute";
        error.explicit_quota_failure = true;
        return;
    }
    if (has_any({"per day", "perday", "per_day", "requestsperday", "tokensperday", "daily"})) {
        error.quota_scope = "day";
        error.explicit_quota_failure = true;
        return;
    }
    if (has_any({"model_capacity_exhausted", "capacity_exhausted", "insufficient_capacity",
                 "server_overloaded", "no capacity available", "insufficient capacity",
                 "capacity exhausted", "experiencing high demand", "high demand", "overloaded"})) {
        error.status = 503;
        error.code = "upstream_capacity";
        error.quota_scope = "capacity";
        error.explicit_quota_failure = false;
        return;
    }
    if (has_any({"quotafailure", "quotaid", "quotametric", "quotavalue", "quota_exhausted",
                 "rate_limit_exceeded", "exceeded your current quota",
                 "reached your rate limit"})) {
        error.explicit_quota_failure = true;
    }
}

inline std::optional<Error> rpc_status_error(std::int64_t code, unsigned retry_after = 0,
                                             std::string_view message = {},
                                             std::string_view details_text = {}) {
    int http = 502;
    int rpc_code = 0;
    switch (code) {
        case 1: http = 499; rpc_code = 1; break; case 2: http = 500; rpc_code = 2; break;
        case 3: http = 400; rpc_code = 3; break; case 4: http = 504; rpc_code = 4; break;
        case 5: http = 404; rpc_code = 5; break; case 6: http = 409; rpc_code = 6; break;
        case 7: http = 403; rpc_code = 7; break; case 8: http = 429; rpc_code = 8; break;
        case 9: http = 400; rpc_code = 9; break; case 10: http = 409; rpc_code = 10; break;
        case 11: http = 400; rpc_code = 11; break; case 12: http = 501; rpc_code = 12; break;
        case 13: http = 500; rpc_code = 13; break; case 14: http = 503; rpc_code = 14; break;
        case 15: http = 500; rpc_code = 15; break; case 16: http = 401; rpc_code = 16; break;
        default: if (code >= 400 && code <= 599) http = static_cast<int>(code); else return {};
    }
    Error error(http, http == 429 ? "rate_limit" : http == 401 ? "upstream_auth" : http == 403 ? "permission_denied" : "upstream_error", "Google returned an upstream RPC error");
    error.rpc_code = rpc_code;
    error.retry_after = std::min(retry_after, 86400u);
    if (error.retry_after == 0) {
        if (const auto body_delay = extract_prose_retry_seconds(message)) {
            error.retry_after = body_delay;
            error.retry_after_from_body = true;
        }
    }
    const auto lower_message = lowercase_ascii(message);
    if (http == 404 && lower_message.find("ambiguous request for service") != std::string::npos &&
        lower_message.find("generatecontent") != std::string::npos)
        error.code = "transient_rpc_route";
    // AI Studio's answer to output past its per-request limit (and possibly to
    // other internal faults); the service decides which one it was.
    if (code == 13 && lower_message.find("internal error encountered") != std::string::npos)
        error.code = "upstream_internal";
    if (http == 429) {
        if (details_text.empty()) {
            classify_429_semantics(error, lower_message);
        } else {
            std::string combined = lower_message;
            combined.push_back('\n');
            combined += lowercase_ascii(details_text);
            classify_429_semantics(error, combined);
        }
    }
    return error;
}
inline std::optional<Error> direct_status_tuple(const json::array& array, unsigned retry_after = 0) {
    // google.rpc.Status in JSON+protobuf: [code, message, details?].
    if (array.size() >= 2 && array.size() <= 3 && array[0].is_int64() &&
        array[1].is_string() && !array[1].as_string().empty()) {
        std::string details_text;
        if (array.size() == 3)
            details_text = json::serialize(array[2]);
        if (auto error = rpc_status_error(array[0].as_int64(), retry_after, array[1].as_string(), details_text)) {
            if (retry_after == 0 && array.size() == 3) {
                if (const auto info_delay = extract_retry_info_seconds(array[2])) {
                    error->retry_after = info_delay;
                    error->retry_after_from_body = true;
                }
            }
            return error;
        }
    }
    return {};
}
inline std::optional<Error> rpc_error(const json::value& value, unsigned retry_after = 0, unsigned depth = 0) {
    if (depth > 16) return {};
    if (value.is_object()) {
        auto error = value.as_object().if_contains("error");
        if (!error || !error->is_object()) return {};
        const auto& object = error->as_object();
        const auto message = string_or(object, "message");
        auto classify = [&](std::int64_t code) {
            const auto *details = object.if_contains("details");
            std::string details_text = details ? json::serialize(*details) : std::string{};
            auto result = rpc_status_error(code, retry_after, message, details_text);
            if (result && retry_after == 0 && details) {
                if (const auto info_delay = extract_retry_info_seconds(*details)) {
                    result->retry_after = info_delay;
                    result->retry_after_from_body = true;
                }
            }
            return result;
        };
        if (auto code = object.if_contains("code"); code && code->is_int64()) return classify(code->as_int64());
        const auto status = string_or(object, "status");
        if (status == "RESOURCE_EXHAUSTED") return classify(8);
        if (status == "PERMISSION_DENIED") return classify(7);
        if (status == "UNAUTHENTICATED") return classify(16);
        if (status == "NOT_FOUND") return classify(5);
        if (status == "UNAVAILABLE") return classify(14);
        if (status == "INTERNAL") return classify(13);
        return {};
    }
    if (!value.is_array()) return {};
    const auto& array = value.as_array();
    // A candidate container is payload, not a status envelope: never inspect
    // generated tool arguments or grounding data for status-looking values.
    // Candidates begin with null or their [parts, role] content tuple, while
    // a wrapped status begins with its integer code.
    auto content_tuple = [](const json::value& content) {
        if (content.is_null()) return true;
        if (!content.is_array()) return false;
        const auto& tuple = content.as_array();
        return tuple.empty() || tuple[0].is_null() || tuple[0].is_array();
    };
    if (!array.empty() && array[0].is_array() && !array[0].as_array().empty() &&
        std::all_of(array[0].as_array().begin(), array[0].as_array().end(), [&](const json::value& candidate) {
            return candidate.is_array() && !candidate.as_array().empty() && content_tuple(candidate.as_array()[0]);
        })) {
        // Outer envelopes [[[chunk]], [code, "message", details?]] carry a
        // direct sibling status tuple after the candidate array; never inspect
        // array[0] or recurse into nested payloads.
        if (depth == 0) {
            for (std::size_t i = 1; i < array.size(); ++i) {
                if (array[i].is_array())
                    if (auto error = direct_status_tuple(array[i].as_array(), retry_after))
                        return error;
            }
        }
        return {};
    }
    if (auto error = direct_status_tuple(array, retry_after))
        return error;
    for (const auto& child : array) if (auto error = rpc_error(child, retry_after, depth + 1)) return error;
    return {};
}
inline std::optional<Error> rpc_text_error(std::string_view text, unsigned retry_after = 0) {
    while (!text.empty() && std::isspace(static_cast<unsigned char>(text.front()))) text.remove_prefix(1);
    if (text.starts_with(")]}'")) text.remove_prefix(4);
    while (!text.empty() && std::isspace(static_cast<unsigned char>(text.front()))) text.remove_prefix(1);
    std::string normalized;
    if (text.starts_with("[,")) { normalized = "[null,"; normalized += text.substr(2); text = normalized; }
    boost::system::error_code error;
    auto value = json::parse(text, error);
    return error ? std::optional<Error>{} : rpc_error(value, retry_after);
}
} // namespace ais2api::browser_detail
