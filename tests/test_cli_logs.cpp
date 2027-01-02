// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
#include "ais2api/cli_logs.hpp"
#include <algorithm>
#include <atomic>
#include <catch2/catch_test_macros.hpp>
#include <chrono>
#include <condition_variable>
#include <fstream>
#include <mutex>
#include <string>
#include <string_view>
#include <thread>
#include <vector>

using namespace ais2api;

namespace {

struct TempDir {
    fs::path path = fs::temp_directory_path() / ("ais2api-cli-logs-" + random_hex(8));
    TempDir() { fs::create_directories(path); }
    ~TempDir() {
        std::error_code ec;
        fs::remove_all(path, ec);
    }
};

struct TempPathOnly {
    fs::path path = fs::temp_directory_path() / ("ais2api-cli-logs-absent-" + random_hex(8));
    ~TempPathOnly() {
        std::error_code ec;
        fs::remove_all(path, ec);
    }
};

std::vector<std::string> split_lines(std::string_view text) {
    std::vector<std::string> lines;
    std::size_t pos = 0;
    while (pos < text.size()) {
        const auto nl = text.find('\n', pos);
        if (nl == std::string_view::npos) {
            lines.emplace_back(text.substr(pos));
            break;
        }
        lines.emplace_back(text.substr(pos, nl - pos));
        pos = nl + 1;
    }
    return lines;
}

void write_raw_file(const fs::path &file, std::string_view content, bool append = false) {
    fs::create_directories(file.parent_path());
    std::ofstream out(file, std::ios::binary | (append ? std::ios::app : std::ios::trunc));
    REQUIRE(out.is_open());
    out.write(content.data(), static_cast<std::streamsize>(content.size()));
    out.flush();
    REQUIRE(out.good());
}

void replace_atomically(const fs::path &target, std::string_view content) {
    for (int attempt = 0; attempt < 40; ++attempt) {
        try {
            atomic_write(target, content, false);
            return;
        } catch (const Error &) {
            std::this_thread::sleep_for(std::chrono::milliseconds(5));
        }
    }
    atomic_write(target, content, false);
}

template <class Fn>
void require_error(Fn &&fn, int expected_status, std::string_view expected_code) {
    try {
        fn();
        FAIL("Expected Error was not thrown");
    } catch (const Error &err) {
        CHECK(err.status == expected_status);
        CHECK(err.code == expected_code);
    }
}

} // namespace

TEST_CASE("CLI logs option parsing and validation", "[cli][logs]") {
    SECTION("Valid journal options parse and normalize cleanly") {
        auto opts = cli_logs::parse_args({"--tail", "25", "-f", "--level", "WARN", "--event",
                                          "http_request,generation", "--event", "listening",
                                          "--request", "req_123", "--account", "acc_456",
                                          "--grep", "Timeout", "--json"});
        CHECK(opts.tail == 25);
        CHECK(opts.follow);
        CHECK(opts.level == "WARN");
        REQUIRE(opts.events.size() == 3);
        CHECK(opts.events[0] == "http_request");
        CHECK(opts.events[1] == "generation");
        CHECK(opts.events[2] == "listening");
        CHECK(opts.request_id == "req_123");
        CHECK(opts.account_id == "acc_456");
        CHECK(opts.grep == "Timeout");
        CHECK(opts.source == "journal");
        CHECK(opts.json_output);
        CHECK_FALSE(opts.text_output);

        const auto validated = cli_logs::validate(opts, console::Format::text);
        CHECK(validated.is_journal);
        CHECK(validated.format == console::Format::json);
        CHECK(validated.filter.min_level == "warn");
        CHECK(validated.filter.events.size() == 3);
    }

    SECTION("Format auto-detection respects default when neither --json nor --text is passed") {
        cli_logs::Options opts;
        CHECK(cli_logs::resolve_format(opts, console::Format::text) == console::Format::text);
        CHECK(cli_logs::resolve_format(opts, console::Format::json) == console::Format::json);

        opts.text_output = true;
        CHECK(cli_logs::resolve_format(opts, console::Format::json) == console::Format::text);
    }

    SECTION("Tail bounds and non-integer values are rejected") {
        require_error([] { cli_logs::parse_args({"--tail", "0"}); }, 400, "invalid_limit");
        require_error([] { cli_logs::parse_args({"--tail", "2001"}); }, 400, "invalid_limit");
        require_error([] { cli_logs::parse_args({"--tail", "abc"}); }, 400, "invalid_command");
        require_error([] { cli_logs::parse_args({"--tail", "-1"}); }, 400, "invalid_command");

        auto edge_min = cli_logs::parse_args({"--tail=1"});
        CHECK(edge_min.tail == 1);
        auto edge_max = cli_logs::parse_args({"--tail=2000"});
        CHECK(edge_max.tail == 2000);
    }

    SECTION("Invalid level and bad event filters throw 400 invalid_filter") {
        require_error([] { cli_logs::parse_args({"--level", "trace"}); }, 400, "invalid_filter");
        require_error([] { cli_logs::parse_args({"--level="}); }, 400, "invalid_filter");
        require_error([] { cli_logs::parse_args({"--event", ""}); }, 400, "invalid_filter");
        require_error([] { cli_logs::parse_args({"--event", "a,,b"}); }, 400, "invalid_filter");
        require_error([] { cli_logs::parse_args({"--event", "a,"}); }, 400, "invalid_filter");
        require_error([] {
            cli_logs::parse_args({"--event", std::string(65, 'e')});
        }, 400, "invalid_filter");

        std::string too_many;
        for (int i = 0; i < 65; ++i) {
            if (i > 0) too_many += ',';
            too_many += "ev" + std::to_string(i);
        }
        require_error([&] { cli_logs::parse_args({"--event", too_many}); }, 400, "invalid_filter");
    }

    SECTION("Mutually exclusive --json and --text, bad switches, and unknown options are rejected") {
        require_error([] { cli_logs::parse_args({"--json", "--text"}); }, 400, "invalid_command");
        require_error([] { cli_logs::parse_args({"-f=foo"}); }, 400, "invalid_command");
        require_error([] { cli_logs::parse_args({"--follow=foo"}); }, 400, "invalid_command");
        require_error([] { cli_logs::parse_args({"--json=true"}); }, 400, "invalid_command");
        require_error([] { cli_logs::parse_args({"--text=false"}); }, 400, "invalid_command");
        require_error([] { cli_logs::parse_args({"--unknown-flag"}); }, 400, "invalid_command");
        require_error([] { cli_logs::parse_args({"extra-positional"}); }, 400, "invalid_command");
    }

    SECTION("Journal-only filters are rejected on raw sources while --grep is accepted") {
        require_error([] {
            cli_logs::parse_args({"--source", "service", "--level", "warn"});
        }, 400, "invalid_filter");
        require_error([] {
            cli_logs::parse_args({"--source", "service", "--event", "listening"});
        }, 400, "invalid_filter");
        require_error([] {
            cli_logs::parse_args({"--source", "service", "--request", "req_1"});
        }, 400, "invalid_filter");
        require_error([] {
            cli_logs::parse_args({"--source", "service", "--account", "acc_1"});
        }, 400, "invalid_filter");

        auto raw_grep = cli_logs::parse_args({"--source", "service", "--grep", "warn"});
        CHECK(raw_grep.source == "service");
        CHECK(raw_grep.grep == "warn");
    }
}

TEST_CASE("CLI logs offline journal read does not create missing management.log", "[cli][logs]") {
    TempPathOnly absent;
    std::string output;
    cli_logs::Options opts;
    opts.json_output = true;
    cli_logs::RunContext ctx;
    ctx.write = [&](std::string_view s) {
        output.append(s);
        return true;
    };

    cli_logs::run_cli_logs(absent.path, opts, ctx);
    CHECK(output.empty());
    CHECK_FALSE(fs::exists(absent.path));
    CHECK_FALSE(fs::exists(absent.path / "management.log"));

    // Even in follow mode, stopping before management.log appears leaves the directory untouched.
    TempDir empty_dir;
    std::atomic<bool> stop{false};
    opts.follow = true;
    ctx.stop_flag = &stop;
    ctx.poll_interval = std::chrono::milliseconds(30);
    ctx.sleep_slice = std::chrono::milliseconds(10);

    std::thread stopper([&] {
        std::this_thread::sleep_for(std::chrono::milliseconds(40));
        stop.store(true, std::memory_order_release);
    });
    cli_logs::run_cli_logs(empty_dir.path, opts, ctx);
    stopper.join();

    CHECK(output.empty());
    CHECK_FALSE(fs::exists(empty_dir.path / "management.log"));
}

TEST_CASE("CLI logs structured filtering and json/text rendering", "[cli][logs]") {
    TempDir dir;
    {
        logs::Journal journal(dir.path);
        journal.append({{"event", "spidermonkey_redirect"},
                        {"level", "debug"},
                        {"status", 302},
                        {"to", "accounts.example.com/step1"}});
        journal.append({{"event", "http_request"},
                        {"category", "management"},
                        {"method", "GET"},
                        {"route", "/api/admin/v1/status"},
                        {"status", 200},
                        {"elapsed_ms", 12},
                        {"error", ""}});
        journal.append({{"event", "http_request"},
                        {"category", "http"},
                        {"method", "POST"},
                        {"route", "/v1/chat/completions"},
                        {"status", 401},
                        {"request_id", "req_alpha"},
                        {"account_id", "acc_one"},
                        {"error", "unauthorized"}});
        journal.append({{"event", "generation"},
                        {"request_id", "req_beta"},
                        {"account_id", "acc_two"},
                        {"model", "gemini-3.1-flash-lite"},
                        {"attempts", 2},
                        {"error", "UpstreamTimeoutError"}});
        journal.append({{"event", "listening"},
                        {"bind", "127.0.0.1"},
                        {"port", 18451}});
    }

    auto capture = [&](const std::vector<std::string> &args, bool color = false) {
        std::string out;
        auto opts = cli_logs::parse_args(args);
        cli_logs::RunContext ctx;
        ctx.write = [&](std::string_view chunk) {
            out.append(chunk);
            return true;
        };
        ctx.color = color;
        cli_logs::run_cli_logs(dir.path, opts, ctx);
        return out;
    };

    SECTION("--tail limits newest records in chronological order") {
        const auto out = capture({"--tail", "2", "--json"});
        const auto lines = split_lines(out);
        REQUIRE(lines.size() == 2);
        const auto first = json::parse(lines[0]).as_object();
        const auto second = json::parse(lines[1]).as_object();
        CHECK(string_or(first, "event") == "generation");
        CHECK(string_or(second, "event") == "listening");
    }

    SECTION("--level and multi-event --event filter accurately") {
        const auto out = capture({"--level", "WARN", "--event", "http_request,generation", "--json"});
        const auto lines = split_lines(out);
        REQUIRE(lines.size() == 2);
        const auto r0 = json::parse(lines[0]).as_object();
        const auto r1 = json::parse(lines[1]).as_object();
        CHECK(string_or(r0, "event") == "http_request");
        CHECK(string_or(r0, "level") == "warn");
        CHECK(string_or(r1, "event") == "generation");
        CHECK(string_or(r1, "level") == "error");
    }

    SECTION("--request and --account filter by exact ID") {
        const auto by_req = capture({"--request", "req_alpha", "--json"});
        const auto req_lines = split_lines(by_req);
        REQUIRE(req_lines.size() == 1);
        CHECK(string_or(json::parse(req_lines[0]).as_object(), "account_id") == "acc_one");

        const auto by_acc = capture({"--account", "acc_two", "--json"});
        const auto acc_lines = split_lines(by_acc);
        REQUIRE(acc_lines.size() == 1);
        CHECK(string_or(json::parse(acc_lines[0]).as_object(), "request_id") == "req_beta");
    }

    SECTION("--grep performs case-insensitive substring matching") {
        const auto out = capture({"--grep", "upstreamtimeouterror", "--json"});
        const auto lines = split_lines(out);
        REQUIRE(lines.size() == 1);
        CHECK(string_or(json::parse(lines[0]).as_object(), "event") == "generation");
    }

    SECTION("--text renders human-readable lines including routine 2xx http_request") {
        const auto out = capture({"--event", "http_request", "--text"}, /*color=*/false);
        const auto lines = split_lines(out);
        REQUIRE(lines.size() == 2);
        CHECK(lines[0].find("HTTP 200") != std::string::npos);
        CHECK(lines[1].find("HTTP 401") != std::string::npos);
        CHECK(out.find('\x1b') == std::string::npos);
    }
}

TEST_CASE("CLI logs rotation-safe follow receives every record in order with zero gaps",
          "[cli][logs]") {
    TempDir dir;
    constexpr int total_records = 60;
    constexpr int initial_records = 3;
    const std::string padding(120, 'p');

    logs::Journal writer(dir.path, /*rotate_bytes=*/2048, /*keep_files=*/6);
    for (int i = 0; i < initial_records; ++i) {
        writer.append({{"event", "rot_seq"}, {"seq", i}, {"pad", padding}});
    }

    std::mutex out_mutex;
    std::condition_variable out_cv;
    std::string partial;
    std::vector<int> received_seqs;
    int rotations_seen = 0;
    std::string follower_error;
    std::atomic<bool> stop{false};

    auto opts = cli_logs::parse_args({"--tail", "10", "-f", "--json"});
    cli_logs::RunContext ctx;
    ctx.stop_flag = &stop;
    ctx.poll_interval = std::chrono::milliseconds(15);
    ctx.sleep_slice = std::chrono::milliseconds(5);
    ctx.write = [&](std::string_view chunk) {
        std::lock_guard lock(out_mutex);
        partial.append(chunk);
        std::size_t pos = 0;
        while (pos < partial.size()) {
            const auto nl = partial.find('\n', pos);
            if (nl == std::string::npos) break;
            const auto line = std::string_view(partial).substr(pos, nl - pos);
            const auto rec = json::parse(line).as_object();
            const auto ev = string_or(rec, "event");
            if (ev == "rot_seq") {
                received_seqs.push_back(static_cast<int>(rec.at("seq").as_int64()));
            } else if (ev == "journal_rotated") {
                ++rotations_seen;
            }
            pos = nl + 1;
        }
        if (pos > 0) partial.erase(0, pos);
        out_cv.notify_all();
        return true;
    };

    std::thread follower([&] {
        try {
            cli_logs::run_cli_logs(dir.path, opts, ctx);
        } catch (const std::exception &ex) {
            std::lock_guard lock(out_mutex);
            follower_error = ex.what();
            out_cv.notify_all();
        }
    });
    struct JoinGuard {
        std::atomic<bool> &stop;
        std::thread &t;
        ~JoinGuard() {
            stop.store(true, std::memory_order_release);
            if (t.joinable()) t.join();
        }
    } join_guard{stop, follower};

    {
        std::unique_lock lock(out_mutex);
        REQUIRE(out_cv.wait_for(lock, std::chrono::seconds(5), [&] {
            return !follower_error.empty() ||
                   static_cast<int>(received_seqs.size()) >= initial_records;
        }));
    }

    for (int i = initial_records; i < total_records; ++i) {
        writer.append({{"event", "rot_seq"}, {"seq", i}, {"pad", padding}});
        if ((i % 15) == 0) {
            std::unique_lock lock(out_mutex);
            REQUIRE(out_cv.wait_for(lock, std::chrono::seconds(5), [&] {
                return !follower_error.empty() ||
                       static_cast<int>(received_seqs.size()) >= i - 10;
            }));
        }
    }

    {
        std::unique_lock lock(out_mutex);
        REQUIRE(out_cv.wait_for(lock, std::chrono::seconds(10), [&] {
            return !follower_error.empty() ||
                   static_cast<int>(received_seqs.size()) >= total_records;
        }));
    }

    stop.store(true, std::memory_order_release);
    follower.join();

    CHECK(follower_error.empty());
    CHECK(rotations_seen >= 3);
    REQUIRE(static_cast<int>(received_seqs.size()) == total_records);
    for (int i = 0; i < total_records; ++i) {
        CHECK(received_seqs[static_cast<std::size_t>(i)] == i);
    }
}

TEST_CASE("CLI logs raw source tail, grep, and follow across truncation and header replacement",
          "[cli][logs]") {
    TempDir dir;
    const auto service_log = dir.path / "service.log";

    SECTION("One-shot raw tail with case-insensitive --grep in text and json modes") {
        write_raw_file(service_log,
                       "first Alpha line\r\n"
                       "second beta line\r\n"
                       "third ALPHA line\r\n"
                       "fourth gamma line\r\n"
                       "fifth alpha final");

        auto capture_raw = [&](const std::vector<std::string> &args) {
            std::string out;
            auto opts = cli_logs::parse_args(args);
            cli_logs::RunContext ctx;
            ctx.write = [&](std::string_view s) {
                out.append(s);
                return true;
            };
            cli_logs::run_cli_logs(dir.path, opts, ctx);
            return out;
        };

        const auto text_out =
            capture_raw({"--source", "service", "--tail", "2", "--grep", "alpha", "--text"});
        const auto text_lines = split_lines(text_out);
        REQUIRE(text_lines.size() == 2);
        CHECK(text_lines[0] == "third ALPHA line");
        CHECK(text_lines[1] == "fifth alpha final");

        const auto json_out =
            capture_raw({"--source", "service", "--tail", "2", "--grep", "alpha", "--json"});
        const auto json_lines = split_lines(json_out);
        REQUIRE(json_lines.size() == 2);
        const auto obj0 = json::parse(json_lines[0]).as_object();
        const auto obj1 = json::parse(json_lines[1]).as_object();
        CHECK(string_or(obj0, "source") == "service");
        CHECK(string_or(obj0, "line") == "third ALPHA line");
        CHECK(string_or(obj1, "source") == "service");
        CHECK(string_or(obj1, "line") == "fifth alpha final");
    }

    SECTION("Follow buffers partial lines and seamlessly follows smaller and larger replacements") {
        write_raw_file(service_log,
                       "init-header-0001\n"
                       "match-init-1\n"
                       "skip-init\n"
                       "match-partial");

        std::mutex out_mutex;
        std::condition_variable out_cv;
        std::string partial;
        std::vector<std::string> emitted_lines;
        std::string follower_error;
        std::atomic<bool> stop{false};

        auto opts =
            cli_logs::parse_args({"--source", "service", "--tail", "10", "--follow", "--grep",
                                  "MATCH", "--json"});
        cli_logs::RunContext ctx;
        ctx.stop_flag = &stop;
        ctx.poll_interval = std::chrono::milliseconds(15);
        ctx.sleep_slice = std::chrono::milliseconds(5);
        ctx.write = [&](std::string_view chunk) {
            std::lock_guard lock(out_mutex);
            partial.append(chunk);
            std::size_t pos = 0;
            while (pos < partial.size()) {
                const auto nl = partial.find('\n', pos);
                if (nl == std::string::npos) break;
                const auto line = std::string_view(partial).substr(pos, nl - pos);
                const auto obj = json::parse(line).as_object();
                if (string_or(obj, "source") == "service")
                    emitted_lines.push_back(string_or(obj, "line"));
                pos = nl + 1;
            }
            if (pos > 0) partial.erase(0, pos);
            out_cv.notify_all();
            return true;
        };

        auto wait_for_line = [&](std::string_view expected) {
            std::unique_lock lock(out_mutex);
            return out_cv.wait_for(lock, std::chrono::seconds(5), [&] {
                if (!follower_error.empty()) return true;
                return std::find(emitted_lines.begin(), emitted_lines.end(), expected) !=
                       emitted_lines.end();
            });
        };

        std::thread follower([&] {
            try {
                cli_logs::run_cli_logs(dir.path, opts, ctx);
            } catch (const std::exception &ex) {
                std::lock_guard lock(out_mutex);
                follower_error = ex.what();
                out_cv.notify_all();
            }
        });
        struct JoinGuard {
            std::atomic<bool> &stop;
            std::thread &t;
            ~JoinGuard() {
                stop.store(true, std::memory_order_release);
                if (t.joinable()) t.join();
            }
        } join_guard{stop, follower};

        REQUIRE(wait_for_line("match-init-1"));
        {
            std::lock_guard lock(out_mutex);
            // Incomplete trailing line must stay buffered until newline arrives.
            CHECK(emitted_lines.size() == 1);
        }

        // Complete the trailing partial line.
        write_raw_file(service_log, "-done\n", /*append=*/true);
        REQUIRE(wait_for_line("match-partial-done"));

        // Smaller truncated replacement (shorter than previous file).
        replace_atomically(service_log, "small-match\n");
        REQUIRE(wait_for_line("small-match"));

        // Larger replacement with a completely different >128-byte header
        // (file size increases without dropping below previous cursor, testing head fingerprint).
        const std::string big_replacement =
            "replacement-header-" + std::string(150, 'H') + "\n"
            "match-big-1\n"
            "skip-big\n"
            "match-big-2\n";
        replace_atomically(service_log, big_replacement);
        REQUIRE(wait_for_line("match-big-2"));

        // Second even larger replacement after head_fingerprint is a full 128 bytes.
        const std::string bigger_replacement =
            "third-header-" + std::string(200, 'Z') + "\n"
            "match-bigger\n";
        replace_atomically(service_log, bigger_replacement);
        REQUIRE(wait_for_line("match-bigger"));

        stop.store(true, std::memory_order_release);
        follower.join();

        CHECK(follower_error.empty());
        const std::vector<std::string> expected{
            "match-init-1", "match-partial-done", "small-match",
            "match-big-1", "match-big-2", "match-bigger"};
        CHECK(emitted_lines == expected);
    }
}

TEST_CASE("CLI logs rejects path traversal on raw sources with 404 log_missing", "[cli][logs]") {
    TempDir root;
    const auto data_dir = root.path / "data";
    fs::create_directories(data_dir / "logs");
    write_raw_file(root.path / "config.json", "{\"api_key\":\"synthetic-secret\"}\n");
    write_raw_file(data_dir / "logs" / "camoufox-01.log", "browser started\n");

    auto run_source = [&](std::string_view src) {
        std::string out;
        auto opts = cli_logs::parse_args({"--source", std::string(src), "--text"});
        cli_logs::RunContext ctx;
        ctx.write = [&](std::string_view chunk) {
            out.append(chunk);
            return true;
        };
        cli_logs::run_cli_logs(data_dir, opts, ctx);
        return out;
    };

    // Valid enumerated browser log works cleanly.
    CHECK(run_source("camoufox-01.log") == "browser started\n");

    // Path traversal attempts must fail with 404 log_missing.
    require_error([&] { (void)run_source("../config.json"); }, 404, "log_missing");
    require_error([&] { (void)run_source("logs/../../config.json"); }, 404, "log_missing");
    require_error([&] { (void)run_source("..\\config.json"); }, 404, "log_missing");
    require_error([&] { (void)run_source("nonexistent.log"); }, 404, "log_missing");
}

TEST_CASE("Read-only Journal never creates files or permits writes; follow resyncs on external reset and stops on broken pipe",
          "[cli][logs]") {
    // 1. Read-only Journal does not create missing management.log and rejects writes.
    TempDir empty;
    logs::Journal ro(logs::read_only, empty.path);
    CHECK_FALSE(fs::exists(empty.path / "management.log"));
    CHECK_THROWS_AS(ro.append({{"event", "nope"}}), Error);
    CHECK_THROWS_AS(ro.reconfigure(4096, 2, false), Error);

    // 2. Broken stdout (write returning false) exits follow cleanly.
    TempDir dir;
    {
        logs::Journal w(dir.path);
        w.append({{"event", "first"}});
        w.append({{"event", "second"}});
    }
    int write_calls = 0;
    auto opts = cli_logs::parse_args({"--tail", "10", "-f", "--json"});
    cli_logs::RunContext ctx;
    ctx.write = [&](std::string_view) {
        ++write_calls;
        return false; // simulate closed downstream pipe
    };
    cli_logs::run_cli_logs(dir.path, opts, ctx);
    CHECK(write_calls == 1);

    // 3. External truncation/recreation during structured follow triggers cursor resync to 0.
    std::mutex mu;
    std::condition_variable cv;
    std::vector<std::string> events;
    std::string warnings;
    std::atomic<bool> stop{false};
    cli_logs::RunContext follow_ctx;
    follow_ctx.stop_flag = &stop;
    follow_ctx.poll_interval = std::chrono::milliseconds(15);
    follow_ctx.sleep_slice = std::chrono::milliseconds(5);
    follow_ctx.write = [&](std::string_view chunk) {
        std::lock_guard lock(mu);
        for (const auto &line : split_lines(chunk)) {
            const auto rec = json::parse(line).as_object();
            events.push_back(string_or(rec, "event"));
        }
        cv.notify_all();
        return true;
    };
    follow_ctx.warn = [&](std::string_view msg) {
        std::lock_guard lock(mu);
        warnings.append(msg);
    };
    std::string follower_error;
    std::thread follower([&] {
        try {
            cli_logs::run_cli_logs(dir.path, opts, follow_ctx);
        } catch (const std::exception &ex) {
            std::lock_guard lock(mu);
            follower_error = ex.what();
            cv.notify_all();
        }
    });
    struct JoinGuard {
        std::atomic<bool> &stop;
        std::thread &t;
        ~JoinGuard() {
            stop.store(true, std::memory_order_release);
            if (t.joinable()) t.join();
        }
    } join_guard{stop, follower};

    {
        std::unique_lock lock(mu);
        REQUIRE(cv.wait_for(lock, std::chrono::seconds(5),
                            [&] { return !follower_error.empty() || events.size() >= 2; }));
    }
    // Truncate and replace management.log with a shorter file containing a fresh event.
    {
        const std::string replacement = "{\"event\":\"after_reset\",\"level\":\"info\",\"timestamp\":1798800000,\"id\":\"aaaabbbbcccc\"}\n";
        replace_atomically(dir.path / "management.log", replacement);
    }
    {
        std::unique_lock lock(mu);
        REQUIRE(cv.wait_for(lock, std::chrono::seconds(5), [&] {
            return !follower_error.empty() ||
                   std::find(events.begin(), events.end(), "after_reset") != events.end();
        }));
    }
    stop.store(true, std::memory_order_release);
    follower.join();
    CHECK(follower_error.empty());
    CHECK(warnings.find("resynchronizing") != std::string::npos);
}
