// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
#include "ais2api/console.hpp"
#include "ais2api/logs.hpp"
#include "ais2api/log_sources.hpp"
#include <atomic>
#include <catch2/catch_test_macros.hpp>
#include <fstream>
#include <iostream>
#include <iterator>
#include <string>
#include <string_view>
#include <thread>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#include <sys/stat.h>
#include <windows.h>
#else
#include <fcntl.h>
#include <unistd.h>
#endif
using namespace ais2api;
namespace {
struct LogDirectory {
    fs::path path = fs::temp_directory_path() / ("ais2api-logs-" + random_hex(8));
    ~LogDirectory() { std::error_code error; fs::remove_all(path, error); }
};
// Appends to a journal like another Journal's writer in the middle of a record.
// On Windows it holds the file with the same exclusive sharing as that writer.
class InFlightAppend {
  public:
    explicit InFlightAppend(const fs::path &file) {
#ifdef _WIN32
        handle_ = CreateFileW(file.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                              FILE_ATTRIBUTE_NORMAL, nullptr);
        REQUIRE(handle_ != INVALID_HANDLE_VALUE);
#else
        out_.open(file, std::ios::binary | std::ios::app);
        REQUIRE(out_.is_open());
#endif
    }
    InFlightAppend(const InFlightAppend &) = delete;
    InFlightAppend &operator=(const InFlightAppend &) = delete;
    ~InFlightAppend() {
#ifdef _WIN32
        if (handle_ != INVALID_HANDLE_VALUE) CloseHandle(handle_);
#endif
    }
    void write(std::string_view data) {
#ifdef _WIN32
        DWORD written = 0;
        REQUIRE(WriteFile(handle_, data.data(), static_cast<DWORD>(data.size()), &written, nullptr));
        REQUIRE(written == data.size());
#else
        out_.write(data.data(), static_cast<std::streamsize>(data.size()));
        out_.flush();
        REQUIRE(out_.good());
#endif
    }
  private:
#ifdef _WIN32
    HANDLE handle_ = INVALID_HANDLE_VALUE;
#else
    std::ofstream out_;
#endif
};
}
TEST_CASE("Journal persists all history and pages by byte cursor", "[logs]") {
    LogDirectory dir;
    {
        logs::Journal journal(dir.path);
        for (int i = 0; i < 510; ++i) journal.append({{"event", "test"}, {"sequence", i}});
    }
    logs::Journal journal(dir.path);
    auto first = journal.read("0", 500);
    REQUIRE(first.at("entries").as_array().size() == 500);
    CHECK(first.at("has_more").as_bool());
    auto next = string_or(first, "next_cursor");
    auto last = journal.read(next, 500);
    CHECK(last.at("entries").as_array().size() == 10);
    CHECK_FALSE(last.at("has_more").as_bool());
    const auto &record = first.at("entries").as_array()[0].as_object().at("record").as_object();
    CHECK(record.contains("timestamp"));
    CHECK(record.contains("id"));
    CHECK(journal.read(string_or(last, "next_cursor")).at("entries").as_array().empty());
    for (auto cursor : {"-1", "x", "1", "999999999", "18446744073709551616", ""}) {
        try { journal.read(cursor); FAIL("invalid cursor accepted"); }
        catch (const Error &error) { CHECK(error.status == 400); }
    }
    CHECK_THROWS_AS(journal.read("0", 0), Error);
    CHECK_THROWS_AS(journal.read("0", 501), Error);
}
TEST_CASE("Journal serializes concurrent append operations", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path);
    std::vector<std::jthread> workers;
    std::atomic<int> failures{0};
    for (int worker = 0; worker < 4; ++worker)
        workers.emplace_back([&, worker] {
            try { for (int i = 0; i < 20; ++i) journal.append({{"worker", worker}, {"sequence", i}}); }
            catch (...) { ++failures; }
        });
    workers.clear();
    CHECK(failures == 0);
    CHECK(journal.read().at("entries").as_array().size() == 80);
}
TEST_CASE("Journal rejects unsafe paths oversized entries and incomplete records", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path);
    CHECK_THROWS_AS(journal.append({{"message", std::string(logs::Journal::max_record_bytes, 'x')}}), Error);
    journal.append({{"event", "complete"}});
    auto first = journal.read();
    {
        std::ofstream out(dir.path / "management.log", std::ios::binary | std::ios::app);
        out << "{\"event\":\"partial";
    }
    auto partial = journal.read();
    CHECK(partial.at("entries").as_array().size() == 1);
    CHECK(string_or(partial, "next_cursor") == string_or(first, "next_cursor"));
    CHECK_FALSE(partial.at("has_more").as_bool());
    REQUIRE_NOTHROW(journal.append({{"event", "later"}}));
    auto healed = journal.read();
    REQUIRE(healed.at("entries").as_array().size() == 2);
    CHECK(string_or(healed.at("entries").as_array()[1].as_object().at("record").as_object(), "event") == "later");
    fs::remove(dir.path / "management.log");
    {
        std::ofstream out(dir.path / "management.log", std::ios::binary | std::ios::trunc);
        out << "{\"event\":\"truncated-only";
    }
    REQUIRE_NOTHROW(journal.append({{"event", "after-zero"}}));
    auto reset = journal.read();
    REQUIRE(reset.at("entries").as_array().size() == 1);
    CHECK(string_or(reset.at("entries").as_array()[0].as_object().at("record").as_object(), "event") == "after-zero");
    fs::remove(dir.path / "management.log");
    fs::create_directory(dir.path / "management.log");
    CHECK_THROWS_AS(journal.read(), Error);
    CHECK_THROWS_AS(journal.append({{"event", "failed"}}), Error);
}
TEST_CASE("Journal allows symlinked ancestors while refusing symlinked data directory", "[logs]") {
    LogDirectory dir;
    fs::create_directories(dir.path / "real" / "data");
    std::error_code error;
    fs::create_directory_symlink(dir.path / "real", dir.path / "alias", error);
    if (error) { SUCCEED("Symlink creation unavailable for this account"); return; }
    CHECK_NOTHROW(logs::Journal(dir.path / "alias" / "data"));
    CHECK_THROWS_AS(logs::Journal(dir.path / "alias"), Error);
}
TEST_CASE("Journal refuses symlink files", "[logs]") {
    LogDirectory dir;
    secure_directory(dir.path);
    atomic_write(dir.path / "target", "");
    std::error_code error;
    fs::create_symlink(dir.path / "target", dir.path / "management.log", error);
    if (error) { SUCCEED("Symlink creation unavailable for this account"); return; }
    CHECK_THROWS_AS(logs::Journal(dir.path), Error);
}
TEST_CASE("Journal bounds page bytes without losing complete records", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path);
    for (int i = 0; i < 10; ++i)
        journal.append({{"sequence", i}, {"message", std::string(60000, 'x')}});
    std::string cursor = "0";
    std::size_t total = 0;
    bool more = true;
    while (more) {
        auto page = journal.read(cursor, 500);
        auto count = page.at("entries").as_array().size();
        REQUIRE(count > 0);
        CHECK(count <= 4);
        for (const auto& entry : page.at("entries").as_array())
            CHECK(entry.as_object().at("record").as_object().at("sequence").as_int64() == static_cast<std::int64_t>(total++));
        cursor = string_or(page, "next_cursor");
        more = bool_or(page, "has_more");
    }
    CHECK(total == 10);
}

TEST_CASE("Journal rotates without breaking cursors or losing a following reader", "[logs]") {
    LogDirectory dir;
    std::vector<std::int64_t> seen;
    std::string cursor = "0";
    auto follow = [&](logs::Journal& journal) {
        for (bool more = true; more;) {
            auto page = journal.read(cursor, 7);
            for (const auto& entry : page.at("entries").as_array()) {
                const auto& record = entry.as_object().at("record").as_object();
                if (string_or(record, "event") == "test") seen.push_back(record.at("sequence").as_int64());
            }
            const auto next = string_or(page, "next_cursor");
            CHECK(std::stoull(next) >= std::stoull(cursor));
            cursor = next;
            more = bool_or(page, "has_more");
        }
    };
    {
        logs::Journal journal(dir.path, 4096);
        for (int i = 0; i < 300; ++i) {
            journal.append({{"event", "test"}, {"sequence", i}, {"message", std::string(40, 'x')}});
            if (i % 25 == 0) follow(journal);
        }
        follow(journal);
    }
    REQUIRE(seen.size() == 300);
    for (std::size_t i = 0; i < seen.size(); ++i) CHECK(seen[i] == static_cast<std::int64_t>(i));
    CHECK(fs::file_size(dir.path / "management.log") <= 4096 + 512);
    CHECK(fs::exists(dir.path / "management.1.log"));
    // A reopened journal keeps the cursor space; a stale cursor resumes at the
    // oldest retained record instead of failing.
    logs::Journal journal(dir.path, 4096);
    journal.append({{"event", "test"}, {"sequence", 300}});
    follow(journal);
    CHECK(seen.back() == 300);
    auto oldest = journal.read("0", 500);
    auto entries = oldest.at("entries").as_array();
    REQUIRE_FALSE(entries.empty());
    CHECK(string_or(entries[0].as_object().at("record").as_object(), "event") == "journal_rotated");
    CHECK(std::stoull(string_or(entries[0].as_object(), "cursor")) > 0);
    std::size_t total = 0;
    for (std::string at = "0";;) {
        auto page = journal.read(at, 500);
        total += page.at("entries").as_array().size();
        at = string_or(page, "next_cursor");
        if (!bool_or(page, "has_more")) break;
    }
    CHECK(total > 0);
    try { journal.read(std::to_string(std::stoull(cursor) + 1)); FAIL("cursor off a line boundary accepted"); }
    catch (const Error& error) { CHECK(error.status == 400); }
}
TEST_CASE("Journal writes a batch with one call and reports oversized records", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path);
    std::vector<json::object> batch;
    batch.push_back({{"event", "first"}});
    batch.push_back({{"message", std::string(logs::Journal::max_record_bytes, 'x')}});
    batch.push_back({{"event", "second"}});
    CHECK_THROWS_AS(journal.append(std::move(batch)), Error);
    auto entries = journal.read().at("entries").as_array();
    REQUIRE(entries.size() == 2);
    CHECK(string_or(entries[1].as_object().at("record").as_object(), "event") == "second");
}
TEST_CASE("Journal trims service.log when it is this process's stderr", "[logs]") {
    LogDirectory dir;
    fs::create_directories(dir.path);
    const auto service = dir.path / "service.log";
    const std::string filler(5000, 's');
    // Opened append-only like the spawned service's inherited output.
#ifdef _WIN32
    HANDLE file = CreateFileW(service.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                              OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    REQUIRE(file != INVALID_HANDLE_VALUE);
    auto put = [&](std::string_view data) {
        DWORD written = 0;
        REQUIRE(WriteFile(file, data.data(), static_cast<DWORD>(data.size()), &written, nullptr));
    };
    put(filler);
    HANDLE saved = GetStdHandle(STD_ERROR_HANDLE);
    SetStdHandle(STD_ERROR_HANDLE, file);
    logs::Journal journal(dir.path, 4096);
    SetStdHandle(STD_ERROR_HANDLE, saved);
#else
    const int file = ::open(service.c_str(), O_WRONLY | O_APPEND | O_CREAT, 0600);
    REQUIRE(file >= 0);
    auto put = [&](std::string_view data) { REQUIRE(::write(file, data.data(), data.size()) == static_cast<ssize_t>(data.size())); };
    put(filler);
    const int saved = ::dup(STDERR_FILENO);
    ::dup2(file, STDERR_FILENO);
    logs::Journal journal(dir.path, 4096);
    ::dup2(saved, STDERR_FILENO);
    ::close(saved);
#endif
    journal.append({{"event", "trim"}});
    CHECK(fs::file_size(dir.path / "service.1.log") == filler.size());
    CHECK(fs::file_size(service) == 0);
    // The append-only writer continues at the new end of the file.
    put("next\n");
    CHECK(fs::file_size(service) == 5);
#ifdef _WIN32
    CloseHandle(file);
#else
    ::close(file);
#endif
    // Not the stderr target: never touched.
    LogDirectory other;
    fs::create_directories(other.path);
    atomic_write(other.path / "service.log", filler);
    logs::Journal unrelated(other.path, 4096);
    unrelated.append({{"event", "trim"}});
    CHECK(fs::file_size(other.path / "service.log") == filler.size());
    CHECK_FALSE(fs::exists(other.path / "service.1.log"));
}
TEST_CASE("Journal concurrent reader survives rapid rotations and log_sources handles truncation", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path, 512);
    std::atomic<bool> started{false};
    std::atomic<bool> done{false};
    std::atomic<int> read_errors{0};
    std::string last_error;
    std::vector<std::int64_t> seen;
    std::jthread reader([&] {
        std::string cursor = "0";
        while (true) {
            const bool finishing = done.load();
            bool more = false;
            try {
                auto page = journal.read(cursor, 7);
                started.store(true);
                for (const auto& entry : page.at("entries").as_array()) {
                    const auto& record = entry.as_object().at("record").as_object();
                    if (string_or(record, "event") == "race")
                        seen.push_back(record.at("sequence").as_int64());
                }
                cursor = string_or(page, "next_cursor");
                more = bool_or(page, "has_more");
            } catch (const std::exception& e) {
                last_error = e.what();
                ++read_errors;
                break;
            } catch (...) {
                last_error = "unknown exception";
                ++read_errors;
                break;
            }
            if (finishing && !more) break;
            if (!more) std::this_thread::yield();
        }
    });
    while (!started.load()) std::this_thread::yield();
    for (int i = 0; i < 120; ++i) {
        journal.append({{"event", "race"}, {"sequence", i}, {"message", std::string(40, 'x')}});
        if (i % 5 == 0) std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    done.store(true);
    reader.join();
    INFO("last_error=" << last_error);
    CHECK(read_errors.load() == 0);
    REQUIRE_FALSE(seen.empty());
    for (std::size_t i = 1; i < seen.size(); ++i)
        CHECK(seen[i] > seen[i - 1]);
    CHECK(seen.back() == 119);

    atomic_write(dir.path / "service.log", "line-one\nline-two\n", true);
    auto listed = log_sources(dir.path).at("sources").as_array();
    CHECK(listed.size() >= 2);
    auto chunk = read_log_source(dir.path, "service", "0", 100);
    CHECK(string_or(chunk, "next_cursor") == "18");
    atomic_write(dir.path / "service.log", "short\n", true);
    try {
        (void)read_log_source(dir.path, "service", "18", 100);
        FAIL("Truncated offset was accepted");
    } catch (const Error& error) {
        CHECK(error.status == 409);
        CHECK(error.code == "log_truncated");
    }
}

TEST_CASE("Journal assigns explicit level and suppresses duplicate writes to service.log mirror", "[logs]") {
    LogDirectory dir;
    fs::create_directories(dir.path);
    const auto service = dir.path / "service.log";
#ifdef _WIN32
    HANDLE file = CreateFileW(service.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                              OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    REQUIRE(file != INVALID_HANDLE_VALUE);
    HANDLE saved = GetStdHandle(STD_ERROR_HANDLE);
    SetStdHandle(STD_ERROR_HANDLE, file);
    logs::Journal journal(dir.path, 65536);
    journal.append({{"event", "listening"}});
    journal.append({{"event", "generation"}, {"error", ""}});
    journal.append({{"event", "generation"}, {"error", "cancelled"}});
    journal.append({{"event", "generation"}, {"error", "upstream_error"}});
    journal.append({{"event", "http_request"}, {"status", 401}});
    journal.append({{"event", "http_request"}, {"status", 502}});
    journal.append({{"event", "generation_attempt"}, {"attempt", 2}});
    journal.append({{"event", "generation_attempt_failed"}, {"action", "retry_same"}, {"status", 429}});
    journal.append({{"event", "generation_attempt_failed"}, {"action", "fail"}, {"status", 502}});
    journal.append({{"event", "spidermonkey_redirect"}, {"status", 302}, {"to", "accounts.google.com/v3"}});
    journal.append({{"event", "custom"}, {"level", "warn"}});
    SetStdHandle(STD_ERROR_HANDLE, saved);
    CloseHandle(file);
#else
    const int file = ::open(service.c_str(), O_WRONLY | O_APPEND | O_CREAT, 0600);
    REQUIRE(file >= 0);
    const int saved = ::dup(STDERR_FILENO);
    ::dup2(file, STDERR_FILENO);
    logs::Journal journal(dir.path, 65536);
    journal.append({{"event", "listening"}});
    journal.append({{"event", "generation"}, {"error", ""}});
    journal.append({{"event", "generation"}, {"error", "cancelled"}});
    journal.append({{"event", "generation"}, {"error", "upstream_error"}});
    journal.append({{"event", "http_request"}, {"status", 401}});
    journal.append({{"event", "http_request"}, {"status", 502}});
    journal.append({{"event", "generation_attempt"}, {"attempt", 2}});
    journal.append({{"event", "generation_attempt_failed"}, {"action", "retry_same"}, {"status", 429}});
    journal.append({{"event", "generation_attempt_failed"}, {"action", "fail"}, {"status", 502}});
    journal.append({{"event", "spidermonkey_redirect"}, {"status", 302}, {"to", "accounts.google.com/v3"}});
    journal.append({{"event", "custom"}, {"level", "warn"}});
    ::dup2(saved, STDERR_FILENO);
    ::close(saved);
    ::close(file);
#endif
    // Structured JSON lines are persisted in management.log without duplicating into service.log.
    CHECK(fs::file_size(service) == 0);
    const auto entries = journal.read("0", 50).at("entries").as_array();
    REQUIRE(entries.size() == 11);
    auto level_at = [&](std::size_t idx) {
        return string_or(entries[idx].as_object().at("record").as_object(), "level");
    };
    CHECK(level_at(0) == "info");
    CHECK(level_at(1) == "info");
    CHECK(level_at(2) == "warn");
    CHECK(level_at(3) == "error");
    CHECK(level_at(4) == "warn");
    CHECK(level_at(5) == "error");
    CHECK(level_at(6) == "warn");
    CHECK(level_at(7) == "warn");
    CHECK(level_at(8) == "error");
    CHECK(level_at(9) == "debug");
    CHECK(level_at(10) == "warn");
}

TEST_CASE("Journal read_tail spans rotations, supports filters, and notifies subscribers", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path, 6144);

    std::atomic<int> notifications{0};
    const auto sub = journal.subscribe_notify([&] { notifications.fetch_add(1); });
    REQUIRE(sub != 0);

    for (int i = 0; i < 45; ++i) {
        const std::string req = (i % 5 == 0) ? "req-target" : ("req-" + std::to_string(i));
        const std::string acc = (i % 7 == 0) ? "acc-target" : "acc-other";
        if (i % 10 == 0) {
            journal.append({{"event", "generation"}, {"request_id", req}, {"account_id", acc},
                            {"error", "upstream_error"}, {"seq", i}, {"pad", std::string(32, 'a')}});
        } else if (i % 3 == 0) {
            journal.append({{"event", "account_failure"}, {"request_id", req}, {"account_id", acc},
                            {"code", "rate_limit"}, {"seq", i}, {"pad", std::string(32, 'b')}});
        } else {
            journal.append({{"event", "generation"}, {"request_id", req}, {"account_id", acc},
                            {"error", ""}, {"seq", i}, {"pad", std::string(32, 'c')}});
        }
    }
    CHECK(notifications.load() == 45);
    journal.unsubscribe_notify(sub);
    journal.append({{"event", "listening"}, {"seq", 45}});
    CHECK(notifications.load() == 45);
    REQUIRE(fs::exists(dir.path / "management.1.log"));

    // Unfiltered tail spanning management.1.log + management.log in chronological order.
    const auto tail = journal.read_tail(30);
    const auto &entries = tail.at("entries").as_array();
    REQUIRE(entries.size() == 30);
    CHECK_FALSE(bool_or(tail, "has_more"));
    CHECK(string_or(tail, "oldest_cursor") == string_or(entries[0].as_object(), "cursor"));
    CHECK(entries.back().as_object().at("record").as_object().at("seq") == 45);
    std::uint64_t prev_cur = 0;
    for (const auto &entry : entries) {
        const auto cur = std::stoull(string_or(entry.as_object(), "cursor"));
        CHECK(cur >= prev_cur);
        prev_cur = cur;
    }
    // Tail next_cursor resumes seamlessly at EOF.
    const auto next_cursor = string_or(tail, "next_cursor");
    CHECK(journal.read(next_cursor, 10).at("entries").as_array().empty());
    journal.append({{"event", "stopped"}, {"seq", 46}});
    const auto after = journal.read(next_cursor, 10);
    REQUIRE(after.at("entries").as_array().size() == 1);
    CHECK(after.at("entries").as_array()[0].as_object().at("record").as_object().at("seq") == 46);

    // Filtered read_tail by min_level, events, request_id, account_id, and case-insensitive q.
    logs::LogFilter err_filter;
    err_filter.min_level = "error";
    const auto errs = journal.read_tail(50, err_filter).at("entries").as_array();
    REQUIRE_FALSE(errs.empty());
    for (const auto &e : errs)
        CHECK(string_or(e.as_object().at("record").as_object(), "level") == "error");

    logs::LogFilter combo;
    combo.min_level = "warn";
    combo.events = {"account_failure", "generation"};
    combo.request_id = "req-target";
    combo.query = "RATE_LIMIT";
    const auto combo_entries = journal.read("0", 100, combo).at("entries").as_array();
    REQUIRE_FALSE(combo_entries.empty());
    for (const auto &e : combo_entries) {
        const auto &rec = e.as_object().at("record").as_object();
        CHECK(string_or(rec, "event") == "account_failure");
        CHECK(string_or(rec, "request_id") == "req-target");
    }

    // Invalid tail / filter validation.
    CHECK_THROWS_AS(journal.read_tail(0), Error);
    CHECK_THROWS_AS(journal.read_tail(2001), Error);
    logs::LogFilter bad_level;
    bad_level.min_level = "critical";
    CHECK_THROWS_AS(journal.read_tail(10, bad_level), Error);
}

TEST_CASE("log_sources reports kind and modified-descending browser sort; tail_bytes aligns lines", "[logs]") {
    LogDirectory dir;
    fs::create_directories(dir.path / "logs");
    atomic_write(dir.path / "service.log", "line-one\nline-two\nline-three\nline-four\n", true);
    atomic_write(dir.path / "management.log", "{\"event\":\"listening\"}\n", true);
    const auto older = dir.path / "logs" / "camoufox-older.log";
    const auto newer = dir.path / "logs" / "camoufox-newer.log";
    atomic_write(older, "old\n", true);
    atomic_write(newer, "new\n", true);
    const auto now = fs::file_time_type::clock::now();
    fs::last_write_time(older, now - std::chrono::seconds(120));
    fs::last_write_time(newer, now - std::chrono::seconds(5));

    const auto listed = log_sources(dir.path).at("sources").as_array();
    REQUIRE(listed.size() == 4);
    CHECK(string_or(listed[0].as_object(), "id") == "service");
    CHECK(string_or(listed[0].as_object(), "kind") == "service");
    CHECK(string_or(listed[1].as_object(), "id") == "management");
    CHECK(string_or(listed[1].as_object(), "kind") == "raw_journal");
    CHECK(string_or(listed[2].as_object(), "id") == "camoufox-newer.log");
    CHECK(string_or(listed[2].as_object(), "kind") == "browser");
    CHECK(string_or(listed[3].as_object(), "id") == "camoufox-older.log");
    CHECK(string_or(listed[3].as_object(), "kind") == "browser");

    // tail_bytes larger than file reads from 0 with truncated_head=false.
    const auto whole = read_log_source(dir.path, "service", "0", 49152, 1024);
    CHECK(string_or(whole, "cursor") == "0");
    CHECK_FALSE(bool_or(whole, "truncated_head"));
    CHECK_FALSE(bool_or(whole, "has_more"));

    // tail_bytes mid-line aligns to the next newline and sets truncated_head=true.
    // "line-one\nline-two\nline-three\nline-four\n" = 39 bytes; last 15 bytes starts mid "line-three\n".
    const auto aligned = read_log_source(dir.path, "service", "0", 49152, 15);
    CHECK(bool_or(aligned, "truncated_head"));
    CHECK(string_or(aligned, "cursor") == "29");
    CHECK(string_or(aligned, "next_cursor") == "39");
    CHECK_FALSE(bool_or(aligned, "has_more"));
    // "line-four\n" in base64 is "bGluZS1mb3VyCg==".
    CHECK(string_or(aligned, "data") == "bGluZS1mb3VyCg==");

    // Invalid tail_bytes bounds throw 400.
    CHECK_THROWS_AS(read_log_source(dir.path, "service", "0", 49152, 0), Error);
    CHECK_THROWS_AS(read_log_source(dir.path, "service", "0", 49152, 1048577), Error);
}

TEST_CASE("Opening a Journal neither truncates nor waits on a record another writer is appending", "[logs]") {
    LogDirectory dir;
    logs::Journal owner(dir.path);
    owner.append({{"event", "before"}});
    const auto file = dir.path / "management.log";
    {
        // The first part of a record whose write has not finished yet. POSIX
        // readers can see this while a write() spans a page boundary; on
        // Windows the writer keeps the file exclusively until it is done.
        InFlightAppend in_flight(file);
        in_flight.write("{\"event\":\"in_flight\"");
        const auto size_with_unfinished = fs::file_size(file);

        // A second Journal, as tests or offline tools open on a live data directory.
        logs::Journal reader(dir.path);
        CHECK(fs::file_size(file) == size_with_unfinished);
        REQUIRE(reader.read_tail(10).at("entries").as_array().size() == 1);
        in_flight.write("}\n");
    }
    owner.append({{"event", "after"}});
    auto all = owner.read("0", 10);
    const auto &entries = all.at("entries").as_array();
    REQUIRE(entries.size() == 3);
    CHECK(string_or(entries[1].as_object().at("record").as_object(), "event") == "in_flight");
    CHECK(string_or(entries[2].as_object().at("record").as_object(), "event") == "after");
}

TEST_CASE("Concurrent Journal opens tolerate transient writer contention", "[logs]") {
    LogDirectory dir;
    logs::Journal writer(dir.path);
    std::atomic<bool> done{false};
    std::string writer_error;
    std::string reader_error;

    std::thread producer([&] {
        try {
            for (int i = 0; i < 60; ++i)
                writer.append({{"event", "concurrent_write"}, {"seq", i}});
        } catch (const std::exception &ex) {
            writer_error = ex.what();
        }
        done.store(true);
    });

    try {
        int opens = 0;
        while (!done.load() || opens < 20) {
            logs::Journal reader(dir.path);
            auto page = reader.read_tail(10);
            if (!page.at("entries").is_array()) {
                reader_error = "expected entries array";
                break;
            }
            ++opens;
            if (opens >= 100) break;
        }
    } catch (const std::exception &ex) {
        reader_error = ex.what();
    }
    producer.join();

    INFO("writer_error=" << writer_error << " reader_error=" << reader_error);
    REQUIRE(writer_error.empty());
    REQUIRE(reader_error.empty());
    auto all = writer.read("0", 100);
    CHECK(all.at("entries").as_array().size() == 60);
}

TEST_CASE("Journal supports multi-generation keep_files rotation, continuous read/tail, and reconfigure pruning", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path, 2048, 3, false);

    // Emit enough records to rotate across management.log + management.1..3.log and evict generation 4+.
    for (int i = 0; i < 120; ++i) {
        journal.append({{"event", "multi_rot"}, {"seq", i}, {"pad", std::string(48, 'm')}});
    }
    REQUIRE(fs::exists(dir.path / "management.log"));
    REQUIRE(fs::exists(dir.path / "management.1.log"));
    REQUIRE(fs::exists(dir.path / "management.2.log"));
    REQUIRE(fs::exists(dir.path / "management.3.log"));
    CHECK_FALSE(fs::exists(dir.path / "management.4.log"));

    // Forward read from cursor 0 starts at oldest retained generation (management.3.log)
    // and reads continuously through management.2.log, management.1.log, management.log without gaps.
    std::vector<std::int64_t> forward_seqs;
    std::string cursor = "0";
    for (bool more = true; more;) {
        auto page = journal.read(cursor, 25);
        for (const auto &entry : page.at("entries").as_array()) {
            const auto &rec = entry.as_object().at("record").as_object();
            if (string_or(rec, "event") == "multi_rot")
                forward_seqs.push_back(rec.at("seq").as_int64());
        }
        const auto next = string_or(page, "next_cursor");
        CHECK(std::stoull(next) >= std::stoull(cursor));
        cursor = next;
        more = bool_or(page, "has_more");
    }
    REQUIRE(forward_seqs.size() >= 40);
    CHECK(forward_seqs.back() == 119);
    for (std::size_t i = 1; i < forward_seqs.size(); ++i)
        CHECK(forward_seqs[i] == forward_seqs[i - 1] + 1);

    // Filtered forward read skips generations with zero matches without returning premature empty pages.
    logs::LogFilter only_latest;
    only_latest.events = {"only_in_active"};
    journal.append({{"event", "only_in_active"}, {"marker", 1}});
    const auto filtered_page = journal.read("0", 10, only_latest);
    REQUIRE(filtered_page.at("entries").as_array().size() == 1);
    CHECK(string_or(filtered_page.at("entries").as_array()[0].as_object().at("record").as_object(), "event") ==
          "only_in_active");

    // read_tail spans all retained generations chronologically.
    logs::LogFilter multi_filter;
    multi_filter.events = {"multi_rot"};
    const auto tail = journal.read_tail(forward_seqs.size(), multi_filter);
    const auto &tail_entries = tail.at("entries").as_array();
    REQUIRE(tail_entries.size() == forward_seqs.size());
    CHECK(tail_entries.front().as_object().at("record").as_object().at("seq") == forward_seqs.front());
    CHECK(tail_entries.back().as_object().at("record").as_object().at("seq") == 119);

    // Reopening offline with default constructor still discovers all 3 rotated generations automatically.
    logs::Journal offline(dir.path);
    const auto offline_tail = offline.read_tail(forward_seqs.size(), multi_filter);
    CHECK(offline_tail.at("entries").as_array().size() == forward_seqs.size());

    // Reconfiguring keep_files down to 1 immediately prunes management.2.log and management.3.log.
    journal.reconfigure(2048, 1, false);
    CHECK(fs::exists(dir.path / "management.1.log"));
    CHECK_FALSE(fs::exists(dir.path / "management.2.log"));
    CHECK_FALSE(fs::exists(dir.path / "management.3.log"));
}

TEST_CASE("Journal reconfigure toggles mirror_to_service_log without duplicating when false", "[logs]") {
    LogDirectory dir;
    fs::create_directories(dir.path);
    const auto service = dir.path / "service.log";
    // Ensure a valid stderr level allows info records when mirroring is turned on.
    const std::string prev_level(console::min_level());
    console::set_min_level("info");
    struct RestoreLevel {
        std::string level;
        ~RestoreLevel() { console::set_min_level(level); }
    } restore{prev_level};

#ifdef _WIN32
    const int fd = _wopen(service.c_str(), _O_WRONLY | _O_CREAT | _O_APPEND | _O_BINARY,
                          _S_IREAD | _S_IWRITE);
    REQUIRE(fd >= 0);
    const int saved_fd = _dup(2);
    REQUIRE(saved_fd >= 0);
    struct StderrGuard {
        int fd;
        int saved_fd;
        bool active = false;
        void restore() {
            if (active) {
                std::cerr.flush();
                _dup2(saved_fd, 2);
                const auto restored = _get_osfhandle(2);
                if (restored != -1) SetStdHandle(STD_ERROR_HANDLE, reinterpret_cast<HANDLE>(restored));
                active = false;
            }
            if (saved_fd >= 0) {
                _close(saved_fd);
                saved_fd = -1;
            }
            if (fd >= 0) {
                _close(fd);
                fd = -1;
            }
        }
        ~StderrGuard() { restore(); }
    } stderr_guard{fd, saved_fd, false};

    HANDLE os_handle = reinterpret_cast<HANDLE>(_get_osfhandle(fd));
    REQUIRE(os_handle != INVALID_HANDLE_VALUE);
    std::cerr.flush();
    REQUIRE(_dup2(fd, 2) == 0);
    SetStdHandle(STD_ERROR_HANDLE, os_handle);
    stderr_guard.active = true;

    logs::Journal journal(dir.path, 65536, 2, false);
    journal.append({{"event", "suppressed_by_default"}});
    std::cerr.flush();
    CHECK(fs::file_size(service) == 0);
    journal.reconfigure(65536, 2, true);
    journal.append({{"event", "mirror_enabled_record"}});
    std::cerr.flush();
    stderr_guard.restore();
    CHECK(fs::file_size(service) > 0);
#else
    const int file = ::open(service.c_str(), O_WRONLY | O_APPEND | O_CREAT, 0600);
    REQUIRE(file >= 0);
    const int saved = ::dup(STDERR_FILENO);
    REQUIRE(saved >= 0);
    struct StderrGuard {
        int fd;
        int saved_fd;
        bool active = false;
        void restore() {
            if (active) {
                std::cerr.flush();
                ::dup2(saved_fd, STDERR_FILENO);
                active = false;
            }
            if (saved_fd >= 0) {
                ::close(saved_fd);
                saved_fd = -1;
            }
            if (fd >= 0) {
                ::close(fd);
                fd = -1;
            }
        }
        ~StderrGuard() { restore(); }
    } stderr_guard{file, saved, false};
    REQUIRE(::dup2(file, STDERR_FILENO) >= 0);
    stderr_guard.active = true;

    logs::Journal journal(dir.path, 65536, 2, false);
    journal.append({{"event", "suppressed_by_default"}});
    CHECK(fs::file_size(service) == 0);
    journal.reconfigure(65536, 2, true);
    journal.append({{"event", "mirror_enabled_record"}});
    stderr_guard.restore();
    CHECK(fs::file_size(service) > 0);
#endif
    const auto entries = journal.read("0", 20).at("entries").as_array();
    REQUIRE(entries.size() == 2);
}

TEST_CASE("Multi-generation rotation concurrent reads remain gap-free", "[logs]") {
    LogDirectory dir;
    // Large enough keep_files so every record stays in the retained window during the test.
    logs::Journal journal(dir.path, 4096, 10, false);
    constexpr int total_records = 160;
    std::atomic<bool> writer_done{false};
    std::string writer_error;

    std::thread producer([&] {
        try {
            for (int i = 0; i < total_records; ++i) {
                journal.append({{"event", "seq_item"}, {"seq", i}, {"pad", std::string(40, 'r')}});
            }
        } catch (const std::exception &ex) {
            writer_error = ex.what();
        }
        writer_done.store(true, std::memory_order_release);
    });

    std::vector<std::int64_t> seen;
    std::string cursor = "0";
    std::string reader_error;
    try {
        while (true) {
            const bool done_before = writer_done.load(std::memory_order_acquire);
            auto page = journal.read(cursor, 15);
            for (const auto &entry : page.at("entries").as_array()) {
                const auto &rec = entry.as_object().at("record").as_object();
                if (string_or(rec, "event") == "seq_item")
                    seen.push_back(rec.at("seq").as_int64());
            }
            const auto next = string_or(page, "next_cursor");
            CHECK(std::stoull(next) >= std::stoull(cursor));
            cursor = next;
            if (!bool_or(page, "has_more") && done_before) break;
        }
    } catch (const std::exception &ex) {
        reader_error = ex.what();
    }
    producer.join();

    INFO("writer_error=" << writer_error << " reader_error=" << reader_error);
    REQUIRE(writer_error.empty());
    REQUIRE(reader_error.empty());
    REQUIRE(seen.size() == static_cast<std::size_t>(total_records));
    for (int i = 0; i < total_records; ++i) CHECK(seen[static_cast<std::size_t>(i)] == i);
}

#ifdef _WIN32
TEST_CASE("Windows rotation rollback preserves all retained generations when active file is held",
          "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path, 2048, 2, false);
    // Fill until both management.1.log and management.2.log exist.
    int seq = 0;
    while (!fs::exists(dir.path / "management.2.log") && seq < 120) {
        journal.append({{"event", "fill"}, {"seq", seq++}, {"pad", std::string(64, 'f')}});
    }
    REQUIRE(fs::exists(dir.path / "management.1.log"));
    REQUIRE(fs::exists(dir.path / "management.2.log"));

    const auto read_all_bytes = [](const fs::path &p) {
        std::ifstream in(p, std::ios::binary);
        return std::string((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
    };
    const std::string gen1_before = read_all_bytes(dir.path / "management.1.log");
    const std::string gen2_before = read_all_bytes(dir.path / "management.2.log");

    // Hold management.log open without FILE_SHARE_DELETE so rename(management.log -> .1) fails.
    HANDLE reader_hold = CreateFileW((dir.path / "management.log").c_str(), GENERIC_READ,
                                     FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
                                     FILE_ATTRIBUTE_NORMAL, nullptr);
    REQUIRE(reader_hold != INVALID_HANDLE_VALUE);
    struct HandleGuard {
        HANDLE h;
        ~HandleGuard() {
            if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
        }
    } hold_guard{reader_hold};

    // Append enough data to trigger a rotation attempt while held.
    for (int i = 0; i < 30; ++i) {
        journal.append({{"event", "held"}, {"seq", seq++}, {"pad", std::string(64, 'h')}});
    }

    // Both retained generations must remain completely intact (lossless rollback).
    REQUIRE(fs::exists(dir.path / "management.1.log"));
    REQUIRE(fs::exists(dir.path / "management.2.log"));
    CHECK(read_all_bytes(dir.path / "management.1.log") == gen1_before);
    CHECK(read_all_bytes(dir.path / "management.2.log") == gen2_before);
}
#endif

TEST_CASE("Empty rotated generation file stops chain cleanly without 500 error", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path, 2048, 2, false);
    for (int i = 0; i < 40; ++i) {
        journal.append({{"event", "before_trunc"}, {"seq", i}, {"pad", std::string(64, 't')}});
    }
    REQUIRE(fs::exists(dir.path / "management.1.log"));
    // Truncate management.1.log to 0 bytes to simulate external clearing.
    {
        std::ofstream trunc(dir.path / "management.1.log", std::ios::binary | std::ios::trunc);
        REQUIRE(trunc.good());
    }
    REQUIRE(fs::file_size(dir.path / "management.1.log") == 0);

    // Neither read("0") nor read_tail() may treat a persistent 0-byte generation as a race.
    const auto fwd = journal.read("0", 50);
    REQUIRE_FALSE(fwd.at("entries").as_array().empty());
    const auto tail = journal.read_tail(50);
    REQUIRE_FALSE(tail.at("entries").as_array().empty());
}

TEST_CASE("Rotation fills an empty lower slot without evicting older generations", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path, 2048, 2, false);
    int seq = 0;
    while (!fs::exists(dir.path / "management.2.log") && seq < 120) {
        journal.append({{"event", "slot_fill"}, {"seq", seq++}, {"pad", std::string(64, 's')}});
    }
    REQUIRE(fs::exists(dir.path / "management.1.log"));
    REQUIRE(fs::exists(dir.path / "management.2.log"));
    const auto read_all_bytes = [](const fs::path &p) {
        std::ifstream in(p, std::ios::binary);
        return std::string((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
    };
    const std::string gen2_before = read_all_bytes(dir.path / "management.2.log");

    // Simulate a missing slot 1 (e.g. after an interrupted rollback) and trigger one rotation.
    fs::remove(dir.path / "management.1.log");
    REQUIRE_FALSE(fs::exists(dir.path / "management.1.log"));
    for (int i = 0; i < 30 && !fs::exists(dir.path / "management.1.log"); ++i) {
        journal.append({{"event", "refill"}, {"seq", seq++}, {"pad", std::string(64, 'r')}});
    }
    REQUIRE(fs::exists(dir.path / "management.1.log"));
    REQUIRE(fs::exists(dir.path / "management.2.log"));
    // Generation 2 must not have been evicted because slot 1 was free.
    CHECK(read_all_bytes(dir.path / "management.2.log") == gen2_before);
}

TEST_CASE("Successful rotation prunes stale evict backup files", "[logs]") {
    LogDirectory dir;
    logs::Journal journal(dir.path, 2048, 2, false);
    int seq = 0;
    while (!fs::exists(dir.path / "management.2.log") && seq < 120) {
        journal.append({{"event", "evict_keep"}, {"seq", seq++}, {"pad", std::string(64, 'e')}});
    }
    REQUIRE(fs::exists(dir.path / "management.1.log"));
    REQUIRE(fs::exists(dir.path / "management.2.log"));

    const auto stale_evict = dir.path / "management.log.evict-deadbeef";
    atomic_write(stale_evict, "{\"event\":\"stale\"}\n", true);
    REQUIRE(fs::exists(stale_evict));

    for (int i = 0; i < 40 && fs::exists(stale_evict); ++i) {
        journal.append({{"event", "after_stale"}, {"seq", seq++}, {"pad", std::string(64, 'p')}});
    }
    CHECK_FALSE(fs::exists(stale_evict));
}
