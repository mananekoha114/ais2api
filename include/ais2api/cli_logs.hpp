// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "ais2api/common.hpp"
#include "ais2api/console.hpp"
#include "ais2api/log_sources.hpp"
#include "ais2api/logs.hpp"
#include <algorithm>
#include <atomic>
#include <cctype>
#include <charconv>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <functional>
#include <iostream>
#include <string>
#include <string_view>
#include <thread>
#include <vector>

namespace ais2api::cli_logs {

struct Options {
    std::uint64_t tail = 100;
    bool follow = false;
    std::string level;
    std::vector<std::string> events;
    std::string request_id;
    std::string account_id;
    std::string grep;
    std::string source = "journal";
    bool json_output = false;
    bool text_output = false;
    bool any_option_set = false;
    bool level_set = false;
    bool event_set = false;
    bool request_set = false;
    bool account_set = false;
};

struct RunContext {
    // Returns false when stdout is closed or broken so follow loops exit cleanly.
    std::function<bool(std::string_view)> write;
    std::function<void(std::string_view)> warn;
    const std::atomic<bool> *stop_flag = nullptr;
    console::Format default_format = console::Format::json;
    bool color = false;
    std::chrono::milliseconds poll_interval{200};
    std::chrono::milliseconds sleep_slice{50};
};

struct Validated {
    bool is_journal = true;
    logs::LogFilter filter;
    console::Format format = console::Format::json;
};

inline std::string ascii_lower(std::string_view input) {
    std::string out;
    out.reserve(input.size());
    for (char ch : input)
        out.push_back(static_cast<char>(std::tolower(static_cast<unsigned char>(ch))));
    return out;
}

inline bool icontains(std::string_view haystack, std::string_view needle) {
    if (needle.empty()) return true;
    auto eq = [](char a, char b) {
        return std::tolower(static_cast<unsigned char>(a)) ==
               std::tolower(static_cast<unsigned char>(b));
    };
    return std::search(haystack.begin(), haystack.end(), needle.begin(), needle.end(), eq) !=
           haystack.end();
}

inline std::uint64_t parse_unsigned(std::string_view value) {
    if (value.empty())
        throw Error(400, "invalid_command", "Expected an unsigned integer option value");
    std::uint64_t result{};
    const auto converted = std::from_chars(value.data(), value.data() + value.size(), result);
    if (converted.ec != std::errc{} || converted.ptr != value.data() + value.size())
        throw Error(400, "invalid_command", "Expected an unsigned integer option value");
    return result;
}

inline bool is_boolean_option(std::string_view option) {
    return option == "--follow" || option == "--json" || option == "--text";
}

inline bool is_value_option(std::string_view option) {
    return option == "--tail" || option == "--level" || option == "--event" ||
           option == "--request" || option == "--account" || option == "--grep" ||
           option == "--source";
}

inline void append_event_csv(Options &opts, std::string_view csv) {
    opts.any_option_set = true;
    opts.event_set = true;
    std::size_t pos = 0;
    while (pos <= csv.size()) {
        const auto comma = csv.find(',', pos);
        const auto part =
            csv.substr(pos, comma == std::string_view::npos ? csv.size() - pos : comma - pos);
        opts.events.emplace_back(part);
        if (comma == std::string_view::npos) break;
        pos = comma + 1;
    }
}

inline void apply_boolean_option(Options &opts, std::string_view option) {
    opts.any_option_set = true;
    if (option == "-f" || option == "--follow")
        opts.follow = true;
    else if (option == "--json")
        opts.json_output = true;
    else if (option == "--text")
        opts.text_output = true;
    else
        throw Error(400, "invalid_command", "Unknown option: " + std::string(option));
}

inline void apply_value_option(Options &opts, std::string_view option, std::string_view value) {
    opts.any_option_set = true;
    if (option == "--tail") {
        opts.tail = parse_unsigned(value);
    } else if (option == "--level") {
        opts.level = std::string(value);
        opts.level_set = true;
    } else if (option == "--event") {
        append_event_csv(opts, value);
    } else if (option == "--request") {
        opts.request_id = std::string(value);
        opts.request_set = true;
    } else if (option == "--account") {
        opts.account_id = std::string(value);
        opts.account_set = true;
    } else if (option == "--grep") {
        opts.grep = std::string(value);
    } else if (option == "--source") {
        opts.source = std::string(value);
    } else {
        throw Error(400, "invalid_command", "Unknown option: " + std::string(option));
    }
}

inline console::Format resolve_format(const Options &opts, console::Format default_format) {
    if (opts.json_output && opts.text_output)
        throw Error(400, "invalid_command", "Specify at most one of --json or --text");
    if (opts.json_output) return console::Format::json;
    if (opts.text_output) return console::Format::text;
    return default_format;
}

inline Validated validate(const Options &opts,
                          console::Format default_format = console::Format::json) {
    Validated result;
    result.format = resolve_format(opts, default_format);

    if (opts.tail == 0 || opts.tail > logs::Journal::max_tail_limit)
        throw Error(400, "invalid_limit", "tail must be 1..2000");

    result.is_journal = (opts.source == "journal");
    if (!result.is_journal) {
        if (opts.level_set || !opts.level.empty() || opts.event_set || !opts.events.empty() ||
            opts.request_set || !opts.request_id.empty() || opts.account_set ||
            !opts.account_id.empty()) {
            throw Error(400, "invalid_filter",
                        "Journal filters are not supported for raw log sources");
        }
        if (opts.grep.size() > 256)
            throw Error(400, "invalid_filter", "Filter parameter exceeds length limit");
        result.filter.query = opts.grep;
        return result;
    }

    const std::string normalized_level = ascii_lower(opts.level);
    if (opts.level_set && normalized_level.empty())
        throw Error(400, "invalid_filter", "min_level must be debug, info, warn, or error");

    result.filter.min_level = normalized_level;
    result.filter.events = opts.events;
    result.filter.request_id = opts.request_id;
    result.filter.account_id = opts.account_id;
    result.filter.query = opts.grep;
    logs::validate_filter(result.filter);
    return result;
}

// Parses a standalone argument list for the `logs` subcommand (excluding "logs" itself)
// and validates the resulting Options.
inline Options parse_args(const std::vector<std::string> &args) {
    Options opts;
    for (std::size_t i = 0; i < args.size(); ++i) {
        const std::string &arg = args[i];
        if (arg == "-f") {
            apply_boolean_option(opts, arg);
            continue;
        }
        if (arg.starts_with("-f="))
            throw Error(400, "invalid_command", "Boolean switches do not take a value");
        if (!arg.starts_with("--"))
            throw Error(400, "invalid_command", "Unexpected command arguments");

        const auto equals = arg.find('=');
        const std::string_view option =
            equals == std::string::npos ? std::string_view(arg)
                                        : std::string_view(arg).substr(0, equals);
        if (is_boolean_option(option)) {
            if (equals != std::string::npos)
                throw Error(400, "invalid_command", "Boolean switches do not take a value");
            apply_boolean_option(opts, option);
            continue;
        }
        if (!is_value_option(option))
            throw Error(400, "invalid_command", "Unknown option: " + std::string(option));

        std::string_view value;
        if (equals != std::string::npos) {
            value = std::string_view(arg).substr(equals + 1);
        } else {
            if (++i >= args.size() || std::string_view(args[i]).starts_with("--"))
                throw Error(400, "invalid_command",
                            "Option requires a value: " + std::string(option));
            value = args[i];
        }
        apply_value_option(opts, option, value);
    }
    (void)validate(opts);
    return opts;
}

namespace detail {

inline void sleep_interruptible(const std::atomic<bool> &stop, std::chrono::milliseconds total,
                                std::chrono::milliseconds slice) {
    if (slice.count() <= 0) slice = std::chrono::milliseconds(50);
    auto remaining = total;
    while (remaining.count() > 0 && !stop.load(std::memory_order_acquire)) {
        const auto step = std::min(remaining, slice);
        std::this_thread::sleep_for(step);
        remaining -= step;
    }
}

inline bool journal_file_exists(const fs::path &data_dir) {
    const auto file = fs::absolute(data_dir) / "management.log";
    std::error_code ec;
    const auto status = fs::symlink_status(file, ec);
    if (status.type() == fs::file_type::not_found) return false;
    if (ec) throw Error(500, "log_read", "Cannot inspect journal file: " + ec.message());
    return fs::exists(status);
}

inline bool journal_any_generation_exists(const fs::path &data_dir) {
    if (journal_file_exists(data_dir)) return true;
    const auto prev = fs::absolute(data_dir) / "management.1.log";
    std::error_code ec;
    const auto status = fs::symlink_status(prev, ec);
    if (status.type() == fs::file_type::not_found) return false;
    if (ec) throw Error(500, "log_read", "Cannot inspect journal generation: " + ec.message());
    return fs::exists(status);
}

inline bool emit_journal_entries(const json::object &page, bool output_json, bool use_color,
                                 const std::function<bool(std::string_view)> &write) {
    const auto *entries = page.if_contains("entries");
    if (!entries || !entries->is_array()) return true;
    for (const auto &item : entries->as_array()) {
        if (!item.is_object()) continue;
        const auto *record = item.as_object().if_contains("record");
        if (!record || !record->is_object()) continue;
        if (output_json) {
            auto line = json::serialize(record->as_object());
            line.push_back('\n');
            if (!write(line)) return false;
        } else {
            auto line =
                console::log_line(record->as_object(), use_color, /*include_routine=*/true);
            if (!line.empty() && !write(line)) return false;
        }
    }
    return true;
}

inline void run_journal(const fs::path &data_dir, const Options &opts,
                        const logs::LogFilter &filter, bool output_json, const RunContext &ctx,
                        const std::function<bool(std::string_view)> &write,
                        const std::function<void(std::string_view)> &warn) {
    const std::atomic<bool> never_stop{false};
    const auto &stop = ctx.stop_flag ? *ctx.stop_flag : never_stop;

    if (!journal_file_exists(data_dir)) {
        // Retry briefly if management.1.log exists (Windows rotation rename window).
        if (!opts.follow) {
            if (!journal_any_generation_exists(data_dir)) return;
            for (int wait = 0; wait < 20 && !journal_file_exists(data_dir); ++wait) {
                if (stop.load(std::memory_order_acquire)) return;
                std::this_thread::sleep_for(std::chrono::milliseconds(10));
            }
            if (!journal_file_exists(data_dir)) return;
        } else {
            while (!stop.load(std::memory_order_acquire) && !journal_file_exists(data_dir)) {
                sleep_interruptible(stop, ctx.poll_interval, ctx.sleep_slice);
            }
            if (stop.load(std::memory_order_acquire)) return;
        }
    }

    // Strict read-only view: never modifies directory ACLs/mode or creates files.
    logs::Journal journal(logs::read_only, data_dir);
    constexpr int max_transient_retries = 20;

    json::object initial;
    for (int attempt = 0;; ++attempt) {
        try {
            initial = journal.read_tail(static_cast<std::size_t>(opts.tail), filter);
            break;
        } catch (const Error &err) {
            if (err.code == "log_read") {
                if (stop.load(std::memory_order_acquire)) return;
                if (opts.follow && !journal_file_exists(data_dir)) {
                    sleep_interruptible(stop, ctx.poll_interval, ctx.sleep_slice);
                    attempt = 0;
                    continue;
                }
                if (attempt < max_transient_retries) {
                    sleep_interruptible(stop, ctx.sleep_slice, ctx.sleep_slice);
                    continue;
                }
            }
            throw;
        }
    }

    if (!emit_journal_entries(initial, output_json, ctx.color, write)) return;
    if (!opts.follow) return;

    std::string cursor = string_or(initial, "next_cursor", "0");
    int consecutive_read_errors = 0;

    while (!stop.load(std::memory_order_acquire)) {
        json::object page;
        try {
            page = journal.read(cursor, 200, filter);
            consecutive_read_errors = 0;
        } catch (const Error &err) {
            if (stop.load(std::memory_order_acquire)) return;
            if (err.code == "invalid_cursor") {
                // Journal was externally truncated or recreated; resync from start.
                consecutive_read_errors = 0;
                cursor = "0";
                warn("Journal was reset externally; resynchronizing from cursor 0.\n");
                sleep_interruptible(stop, ctx.sleep_slice, ctx.sleep_slice);
                continue;
            }
            if (err.code == "log_read") {
                if (!journal_file_exists(data_dir)) {
                    consecutive_read_errors = 0;
                    cursor = "0";
                    sleep_interruptible(stop, ctx.poll_interval, ctx.sleep_slice);
                    continue;
                }
                if (++consecutive_read_errors <= max_transient_retries) {
                    sleep_interruptible(stop, ctx.sleep_slice, ctx.sleep_slice);
                    continue;
                }
            }
            throw;
        }
        if (!emit_journal_entries(page, output_json, ctx.color, write)) return;
        cursor = string_or(page, "next_cursor", cursor);
        if (!bool_or(page, "has_more", false)) {
            sleep_interruptible(stop, ctx.poll_interval, ctx.sleep_slice);
        }
    }
}

inline std::string decode_log_chunk(const json::object &chunk) {
    const auto encoded = string_or(chunk, "data");
    auto decoded = base64_decode(encoded, false);
    if (!decoded) throw Error(500, "log_read", "Invalid base64 log payload");
    return std::move(*decoded);
}

inline std::string read_raw_head(const fs::path &data_dir, std::string_view source) {
    constexpr std::size_t head_bytes = 128;
    auto chunk = read_log_source(data_dir, source, "0", head_bytes);
    return decode_log_chunk(chunk);
}

inline bool emit_raw_line(std::string_view source, std::string_view line, bool output_json,
                          const std::function<bool(std::string_view)> &write) {
    if (output_json) {
        json::object obj{{"source", source}, {"line", line}};
        auto out = json::serialize(obj);
        out.push_back('\n');
        return write(out);
    }
    std::string out;
    out.reserve(line.size() + 1);
    out.append(line);
    out.push_back('\n');
    return write(out);
}

// Consumes all '\n'-terminated lines from `buffer`, leaving any incomplete trailing
// fragment buffered in `buffer`.
template <class Fn>
inline void consume_complete_lines(std::string &buffer, Fn &&on_line) {
    std::size_t start = 0;
    while (start < buffer.size()) {
        const auto nl = buffer.find('\n', start);
        if (nl == std::string::npos) break;
        std::string_view line(buffer.data() + start, nl - start);
        if (!line.empty() && line.back() == '\r') line.remove_suffix(1);
        on_line(line);
        start = nl + 1;
    }
    if (start > 0) buffer.erase(0, start);
}

inline void run_raw(const fs::path &data_dir, const Options &opts, bool output_json,
                    const RunContext &ctx, const std::function<bool(std::string_view)> &write,
                    const std::function<void(std::string_view)> &warn) {
    constexpr std::size_t chunk_bytes = 49152;
    constexpr std::size_t max_tail_bytes = 1048576;
    constexpr std::size_t max_initial_drain = 2 * 1024 * 1024;
    constexpr std::size_t max_pending_line = 256 * 1024;

    const std::atomic<bool> never_stop{false};
    const auto &stop = ctx.stop_flag ? *ctx.stop_flag : never_stop;

    const auto tail_limit = static_cast<std::size_t>(opts.tail);
    std::size_t window = std::min<std::size_t>(
        max_tail_bytes,
        std::max<std::size_t>(65536, tail_limit * 256));

    std::deque<std::string> tail_lines;
    std::string pending_line;
    std::string cursor = "0";
    std::string head_fingerprint;
    bool hit_tail_window_cap = false;

    const bool known_rotatable_source = (opts.source == "service" || opts.source == "management");
    constexpr int max_initial_retries = 6;
    int initial_retry = 0;
    while (true) {
        try {
            const std::string head_before = read_raw_head(data_dir, opts.source);
            auto first = read_log_source(data_dir, opts.source, "0", chunk_bytes, window);
            const bool truncated_head = bool_or(first, "truncated_head", false);
            std::string raw_data = decode_log_chunk(first);
            std::string end_cursor = string_or(first, "next_cursor", "0");
            bool has_more = bool_or(first, "has_more", false);

            while (has_more && raw_data.size() < max_initial_drain &&
                   !stop.load(std::memory_order_acquire)) {
                auto next = read_log_source(data_dir, opts.source, end_cursor, chunk_bytes);
                raw_data += decode_log_chunk(next);
                end_cursor = string_or(next, "next_cursor", end_cursor);
                has_more = bool_or(next, "has_more", false);
            }

            const std::string head_after = read_raw_head(data_dir, opts.source);
            const bool head_raced =
                (head_after.size() < head_before.size()) ||
                !std::string_view(head_after).starts_with(head_before);
            if (head_raced && ++initial_retry <= max_initial_retries &&
                !stop.load(std::memory_order_acquire)) {
                sleep_interruptible(stop, ctx.sleep_slice, ctx.sleep_slice);
                continue;
            }

            tail_lines.clear();
            consume_complete_lines(raw_data, [&](std::string_view line) {
                if (icontains(line, opts.grep)) {
                    tail_lines.emplace_back(line);
                    if (tail_lines.size() > tail_limit) tail_lines.pop_front();
                }
            });
            if (!opts.follow && !raw_data.empty()) {
                if (raw_data.back() == '\r') raw_data.pop_back();
                if (icontains(raw_data, opts.grep)) {
                    tail_lines.emplace_back(raw_data);
                    if (tail_lines.size() > tail_limit) tail_lines.pop_front();
                }
                raw_data.clear();
            }

            if (tail_lines.size() < tail_limit && truncated_head && window < max_tail_bytes &&
                !stop.load(std::memory_order_acquire)) {
                window = std::min<std::size_t>(max_tail_bytes, window * 4);
                continue;
            }

            hit_tail_window_cap = truncated_head && tail_lines.size() < tail_limit;
            pending_line = std::move(raw_data);
            cursor = std::move(end_cursor);
            head_fingerprint = head_after;
            break;
        } catch (const Error &err) {
            const bool retryable =
                err.code == "log_truncated" || err.code == "log_read" ||
                (known_rotatable_source && err.code == "log_missing");
            if (retryable && ++initial_retry <= max_initial_retries &&
                !stop.load(std::memory_order_acquire)) {
                sleep_interruptible(stop, ctx.sleep_slice, ctx.sleep_slice);
                continue;
            }
            throw;
        }
    }

    if (hit_tail_window_cap) {
        warn("Raw log tail search reached the 1 MiB scan limit; older matches were not scanned.\n");
    }
    for (const auto &line : tail_lines) {
        if (!emit_raw_line(opts.source, line, output_json, write)) return;
    }
    if (!opts.follow) return;

    constexpr int max_transient_read_errors = 20;
    int consecutive_read_errors = 0;

    while (!stop.load(std::memory_order_acquire)) {
        try {
            const std::string head_before = read_raw_head(data_dir, opts.source);
            const bool rotated_before = (head_before.size() < head_fingerprint.size()) ||
                                        !std::string_view(head_before).starts_with(head_fingerprint);
            if (rotated_before) {
                cursor = "0";
                pending_line.clear();
                head_fingerprint = head_before;
            }

            auto chunk = read_log_source(data_dir, opts.source, cursor, chunk_bytes);
            auto decoded = decode_log_chunk(chunk);
            const std::string next_cursor = string_or(chunk, "next_cursor", cursor);
            const bool has_more = bool_or(chunk, "has_more", false);

            // Re-verify head fingerprint AFTER reading the chunk so a mid-read file
            // replacement never emits a stale/misaligned slice before resetting to 0.
            const std::string head_after = read_raw_head(data_dir, opts.source);
            const bool rotated_during = (head_after.size() < head_before.size()) ||
                                        !std::string_view(head_after).starts_with(head_before);
            if (rotated_during) {
                consecutive_read_errors = 0;
                cursor = "0";
                pending_line.clear();
                head_fingerprint = head_after;
                continue;
            }

            consecutive_read_errors = 0;
            head_fingerprint = head_after;
            cursor = next_cursor;

            if (!decoded.empty()) {
                pending_line += decoded;
                bool write_ok = true;
                consume_complete_lines(pending_line, [&](std::string_view line) {
                    if (write_ok && icontains(line, opts.grep)) {
                        if (!emit_raw_line(opts.source, line, output_json, write)) write_ok = false;
                    }
                });
                if (!write_ok) return;
                if (pending_line.size() > max_pending_line) {
                    if (!pending_line.empty() && pending_line.back() == '\r')
                        pending_line.pop_back();
                    if (icontains(pending_line, opts.grep) &&
                        !emit_raw_line(opts.source, pending_line, output_json, write))
                        return;
                    pending_line.clear();
                }
            }

            if (!has_more) {
                sleep_interruptible(stop, ctx.poll_interval, ctx.sleep_slice);
            }
        } catch (const Error &err) {
            if (stop.load(std::memory_order_acquire)) return;
            if (err.code == "log_truncated") {
                consecutive_read_errors = 0;
                cursor = "0";
                pending_line.clear();
                head_fingerprint.clear();
                continue;
            }
            if (err.code == "log_missing") {
                // File temporarily moved aside during rotation; wait for replacement.
                consecutive_read_errors = 0;
                cursor = "0";
                pending_line.clear();
                head_fingerprint.clear();
                sleep_interruptible(stop, ctx.poll_interval, ctx.sleep_slice);
                continue;
            }
            if (err.code == "log_read" &&
                ++consecutive_read_errors <= max_transient_read_errors) {
                sleep_interruptible(stop, ctx.sleep_slice, ctx.sleep_slice);
                continue;
            }
            throw;
        }
    }
}

} // namespace detail

inline void run_cli_logs(const fs::path &data_dir, const Options &opts,
                         const RunContext &ctx = {}) {
    const auto validated = validate(opts, ctx.default_format);
    const bool output_json = (validated.format == console::Format::json);
    const auto write = ctx.write ? ctx.write
                                 : std::function<bool(std::string_view)>(
                                       [](std::string_view text) {
                                           console::write(console::Stream::out, text);
                                           return std::cout.good();
                                       });
    const auto warn = ctx.warn ? ctx.warn
                               : std::function<void(std::string_view)>(
                                     [](std::string_view text) {
                                         console::write(console::Stream::err, text);
                                     });
    if (validated.is_journal)
        detail::run_journal(data_dir, opts, validated.filter, output_json, ctx, write, warn);
    else
        detail::run_raw(data_dir, opts, output_json, ctx, write, warn);
}

} // namespace ais2api::cli_logs
