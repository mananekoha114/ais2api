// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/store.hpp"
#include "ais2api/tier_quota.hpp"
#include "ais2api/usage.hpp"
#include "../browser/rate_policy.hpp"
#include <catch2/catch_test_macros.hpp>
#include <fstream>
#include <sqlite3.h>
#include <set>
#include <thread>
using namespace ais2api;
namespace {
struct Directory {
    fs::path path = fs::temp_directory_path() / ("ais2api-test-" + random_hex(8));
    Directory() { fs::create_directories(path); }
    ~Directory() {
        std::error_code ec;
        fs::remove_all(path, ec);
    }
};
json::object credential(std::string value = "private-cookie") {
    return {{"cookies", json::array{json::object{{"name", "SID"},
                                                 {"value", value},
                                                 {"domain", ".google.com"},
                                                 {"path", "/"},
                                                 {"secure", true}}}},
            {"origins", json::array{}}};
}
void record_usage(Store &store, const std::string &account, int tokens) {
    RequestUsage usage(store, "test-" + random_hex(8), "gemini");
    usage.configure("model", false); usage.start(); usage.normalized("model", {}); usage.begin_attempt(account);
    usage.event({{"usageMetadata", json::object{{"promptTokenCount", tokens}, {"candidatesTokenCount", 0},
                                                {"totalTokenCount", tokens}, {"cookie", "do-not-persist"}}},
                 {"candidates", json::array{json::object{{"finishReason", "STOP"}}}}}, false);
    usage.end_attempt(); usage.producer_done(); usage.http_done(200, "", true);
}
} // namespace
TEST_CASE("Pacific quota dates follow modern DST boundaries", "[quota-policy]") {
    using namespace std::chrono;
    using browser_detail::pacific_quota_day;
    const auto seconds_at = [](year_month_day date, int hour, int minute = 0) {
        return duration_cast<seconds>((sys_days{date} + hours{hour} + minutes{minute}).time_since_epoch()).count();
    };
    const auto march = sys_days{2026y / March / 8}.time_since_epoch().count();
    CHECK(pacific_quota_day(seconds_at(2026y / March / 8, 7, 59)) == march - 1);
    CHECK(pacific_quota_day(seconds_at(2026y / March / 8, 8)) == march);
    CHECK(pacific_quota_day(seconds_at(2026y / March / 8, 9, 59)) == march);
    CHECK(pacific_quota_day(seconds_at(2026y / March / 8, 10)) == march);
    CHECK(pacific_quota_day(seconds_at(2026y / March / 9, 7)) == march + 1);
    const auto november = sys_days{2026y / November / 1}.time_since_epoch().count();
    CHECK(pacific_quota_day(seconds_at(2026y / November / 1, 6, 59)) == november - 1);
    CHECK(pacific_quota_day(seconds_at(2026y / November / 1, 7)) == november);
    CHECK(pacific_quota_day(seconds_at(2026y / November / 1, 8, 59)) == november);
    CHECK(pacific_quota_day(seconds_at(2026y / November / 1, 9)) == november);
    CHECK(pacific_quota_day(seconds_at(2026y / November / 2, 7, 59)) == november);
    CHECK(pacific_quota_day(seconds_at(2026y / November / 2, 8)) == november + 1);

    // Resets fall on Pacific midnight: 08:00 UTC in standard time, 07:00 UTC
    // in daylight time, and a changeover day starts with the old offset.
    using browser_detail::next_pacific_reset;
    CHECK(next_pacific_reset(seconds_at(2026y / March / 7, 12)) == seconds_at(2026y / March / 8, 8));
    CHECK(next_pacific_reset(seconds_at(2026y / March / 8, 12)) == seconds_at(2026y / March / 9, 7));
    CHECK(next_pacific_reset(seconds_at(2026y / October / 31, 12)) == seconds_at(2026y / November / 1, 7));
    CHECK(next_pacific_reset(seconds_at(2026y / November / 1, 12)) == seconds_at(2026y / November / 2, 8));
    CHECK(next_pacific_reset(seconds_at(2026y / November / 23, 7, 59)) == seconds_at(2026y / November / 23, 8));
    CHECK(next_pacific_reset(seconds_at(2026y / November / 23, 8)) == seconds_at(2026y / November / 24, 8));
    CHECK(next_pacific_reset(seconds_at(2026y / December / 31, 20)) == seconds_at(2027y / January / 1, 8));
}

TEST_CASE("model quota cooldowns isolate counters and preserve drip recovery", "[quota-policy]") {
    Directory d;
    Store store(d.path);
    const auto imported = store.import_accounts(credential());
    const auto id = string_or(imported[0].as_object(), "id");
    auto verified = store.account(id);
    verified.email = "quota-test@example.com";
    store.put_account(verified);
    sqlite3* database = nullptr;
    REQUIRE(sqlite3_open((d.path / "state.sqlite3").string().c_str(), &database) == SQLITE_OK);
    struct Close { sqlite3* db; ~Close() { sqlite3_close(db); } } close{database};
    auto execute = [&](const char* sql) { REQUIRE(sqlite3_exec(database, sql, nullptr, nullptr, nullptr) == SQLITE_OK); };
    auto scalar = [&](const char* sql) {
        sqlite3_stmt* statement = nullptr;
        REQUIRE(sqlite3_prepare_v2(database, sql, -1, &statement, nullptr) == SQLITE_OK);
        struct Finalize { sqlite3_stmt* p; ~Finalize() { sqlite3_finalize(p); } } finalize{statement};
        REQUIRE(sqlite3_step(statement) == SQLITE_ROW);
        return sqlite3_column_int64(statement, 0);
    };
    auto delay_is = [&](int expected) {
        auto delay = scalar("SELECT until FROM failures WHERE model='m'") - unix_seconds();
        CHECK(delay >= expected - 2); CHECK(delay <= expected);
    };
    store.failure(id, "m", "rate_limit_minute"); delay_is(60);
    store.failure(id, "m", "rate_limit_minute"); delay_is(60);
    // rate_limit_minute and rate_limit_model never write quota_counters.
    CHECK(scalar("SELECT COUNT(*) FROM quota_counters WHERE model='m'") == 0);
    CHECK_FALSE(store.choose("m")); REQUIRE(store.choose("other"));
    store.failure(id, "m", "rate_limit_model"); delay_is(20);
    store.failure(id, "m", "rate_limit_model"); delay_is(40);
    store.failure(id, "m", "rate_limit_model"); delay_is(80);
    CHECK(scalar("SELECT COUNT(*) FROM quota_counters WHERE model='m'") == 0);
    // A completed generation immediately clears rate_limit_model escalation.
    store.success(id, "m");
    REQUIRE(store.choose("m"));
    store.failure(id, "m", "rate_limit_model"); delay_is(20);
    store.clear_cooldown(id, "m");
    // Only rate_limit_day writes and escalates quota_counters (1x/1x/5x/5x/10x).
    store.failure(id, "m", "rate_limit_day"); delay_is(60);
    store.failure(id, "m", "rate_limit_day"); delay_is(60);
    store.failure(id, "m", "rate_limit_day"); delay_is(300);
    execute("UPDATE failures SET until=0");
    store.success(id, "m");
    CHECK(scalar("SELECT count FROM quota_counters WHERE model='m'") == 3);
    store.failure(id, "m", "rate_limit_day"); delay_is(300);
    store.failure(id, "m", "rate_limit_day"); delay_is(600);
    store.failure(id, "m", "rate_limit_day", 3600); delay_is(3600);
    CHECK(scalar("SELECT count FROM quota_counters WHERE model='m'") == 5);
    store.failure(id, "m", "permission_temporary");
    auto refreshed = store.merge_verified_accounts({store.account(id)});
    REQUIRE(refreshed.size() == 1);
    CHECK(string_or(refreshed[0].as_object(), "id") == id);
    CHECK(store.accounts().size() == 1);
    CHECK_FALSE(store.choose("m"));
    delay_is(3600);
    CHECK(scalar("SELECT count FROM quota_counters WHERE model='m'") == 5);
    execute("UPDATE quota_counters SET day=day-1,cooldown_until=0");
    store.failure(id, "m", "rate_limit_day"); delay_is(60);
    CHECK(scalar("SELECT count FROM quota_counters WHERE model='m'") == 1);
    execute("UPDATE failures SET until=0");
    store.success(id, "m");
    CHECK(scalar("SELECT COUNT(*) FROM quota_counters") == 0);
    store.failure(id, "m", "transient");
    store.failure(id, "m", "transient");
    store.failure(id, "m", "rate_limit_day"); delay_is(60);
    CHECK(scalar("SELECT count FROM quota_counters WHERE model='m'") == 1);
    store.failure(id, "other", "rate_limit_day");
    store.clear_cooldown(id, "m");
    CHECK(scalar("SELECT COUNT(*) FROM quota_counters WHERE model='m'") == 0);
    CHECK(scalar("SELECT COUNT(*) FROM quota_counters WHERE model='other'") == 1);
    store.reset_account(id);
    CHECK(scalar("SELECT COUNT(*) FROM quota_counters") == 0);
    store.failure(id, "m", "permission_temporary"); delay_is(300);
    refreshed = store.merge_verified_accounts({store.account(id)});
    REQUIRE(refreshed.size() == 1);
    CHECK(string_or(refreshed[0].as_object(), "id") == id);
    CHECK(store.accounts().size() == 1);
    REQUIRE(store.choose("m"));
    CHECK(store.choose("m")->id == id);
    store.clear_cooldown(id);
    store.failure(id, "m", "rate_limit_day", 100000); delay_is(86400);
    // A deadline, such as the reset 25 hours away on the day Pacific time
    // falls back, is not capped like Retry-After.
    store.clear_cooldown(id);
    store.failure(id, "m", "rate_limit_day", 0, unix_seconds() + 90000); delay_is(90000);
    store.remove_account(id);
    CHECK(scalar("SELECT COUNT(*) FROM quota_counters") == 0);
}

TEST_CASE("existing version one stores add quota counters on reopen", "[quota-policy]") {
    Directory d;
    std::string id;
    { Store store(d.path); id = string_or(store.import_accounts(credential())[0].as_object(), "id"); }
    sqlite3* database = nullptr;
    REQUIRE(sqlite3_open((d.path / "state.sqlite3").string().c_str(), &database) == SQLITE_OK);
    REQUIRE(sqlite3_exec(database, "DROP TABLE quota_counters; CREATE TABLE quota_counters(account TEXT REFERENCES accounts(id) ON DELETE CASCADE,model TEXT,count INTEGER NOT NULL,day INTEGER NOT NULL,PRIMARY KEY(account,model))", nullptr, nullptr, nullptr) == SQLITE_OK);
    sqlite3_close(database);
    Store reopened(d.path);
    CHECK_NOTHROW(reopened.failure(id, "m", "rate_limit_day"));
    CHECK_FALSE(reopened.choose("m"));
    CHECK(reopened.choose("other"));
}

TEST_CASE("configuration merges partial limits and rejects unsafe types") {
    Directory d;
    auto file = d.path / "config.json";
    atomic_write(file, json::serialize(json::object{
                           {"version", 1}, {"port", 1234}, {"limits", {{"queue_size", 2}}}}));
    auto config = Config::load(file, {{"port", 4321}});
    CHECK(config.port == 4321);
    CHECK(config.limits.queue_size == 2);
    CHECK(config.limits.request_bytes == 32 * 1024 * 1024);
    CHECK(config.to_json().at("version") == 1);
    CHECK_THROWS(Config::load(file, {{"port", 65536}}));
    CHECK_THROWS(Config::load(file, {{"headless", "false"}}));
    CHECK_THROWS(Config::load(file, {{"version", 2}}));
    CHECK_THROWS(Config::load(file, {{"unknown", true}}));
    CHECK_THROWS(Config::load(file, {{"limits", {{"max_attempts", 0}}}}));
    CHECK_THROWS(Config::load(file, {{"limits", {{"unknown", 1}}}}));
}
TEST_CASE("account imports are transactional and output excludes credentials") {
    Directory d;
    Store store(d.path);
    auto imported = store.import_accounts(credential());
    REQUIRE(imported.size() == 1);
    auto id = string_or(imported[0].as_object(), "id");
    CHECK(json::serialize(imported).find("private-cookie") == std::string::npos);
    CHECK(store.account(id).storage_state.at("cookies").as_array().size() == 1);
    json::object bundle{
        {"accounts",
         json::array{json::object{{"name", "good"}, {"cookies", credential().at("cookies")}},
                     json::object{{"name", "bad"}, {"cookies", json::array{}}}}}};
    CHECK_THROWS(store.import_accounts(bundle));
    CHECK(store.accounts().size() == 1);
    CHECK(json::serialize(store.account_status()).find("private-cookie") == std::string::npos);
    CHECK_THROWS(store.import_accounts(json::object{
        {"cookies",
         json::array{json::object{{"name", "SID"}, {"value", "secret"}, {"domain", "../bad"}}}}}));
    auto raw = store.import_accounts(json::string("SID=header-value; HSID=second"));
    CHECK(raw.size() == 1);
}
TEST_CASE("routing isolates account expiry and model permissions") {
    Directory d;
    Store store(d.path);
    auto x = store.import_accounts(credential());
    auto y = store.import_accounts(credential("second"));
    auto a = string_or(x[0].as_object(), "id"), b = string_or(y[0].as_object(), "id");
    store.select_account(a);
    REQUIRE(store.choose("m"));
    CHECK(store.choose("m")->id == a);
    store.success(b, "m");
    CHECK(store.choose("m")->id == b);
    store.failure(b, "m", "permission");
    CHECK(store.choose("m")->id == a);
    store.select_account(b);
    CHECK(store.choose("other")->id == b);
    store.failure(b, "other", "login_expired");
    CHECK(store.choose("other")->id == a);
    store.reset_account(b);
    CHECK(store.choose("other")->id == b);
    store.failure(b, "other", "429");
    CHECK(store.choose("another")->id == a);
    CHECK_FALSE(store.choose("m", {a, b}));
    store.remove_account(a);
    CHECK_THROWS(store.account(a));
}
TEST_CASE("hashed API keys persist and cannot be enumerated in plaintext") {
    Directory d;
    std::string secret, id;
    {
        Store store(d.path);
        auto k = store.create_key("test");
        secret = string_or(k, "secret");
        id = string_or(k, "id");
        REQUIRE(secret.size() > 60);
        CHECK(store.authenticate(secret) == id);
        CHECK_FALSE(store.authenticate("incorrect"));
        CHECK(json::serialize(store.keys()).find(secret) == std::string::npos);
    }
    {
        Store store(d.path);
        CHECK(store.authenticate(secret) == id);
        store.revoke_key(id);
        CHECK_FALSE(store.authenticate(secret));
    }
}
TEST_CASE("tool metadata has principal isolation and bounded LRU eviction") {
    Directory d;
    Store store(d.path);
    store.put_tool("a", "shared", {{"signature", "a-value"}});
    store.put_tool("b", "shared", {{"signature", "b-value"}});
    CHECK(string_or(*store.get_tool("a", "shared"), "signature") == "a-value");
    CHECK_FALSE(store.get_tool("c", "shared"));
    for (int i = 0; i < 4095; ++i)
        store.put_tool("a", std::to_string(i), {{"i", i}});
    CHECK_FALSE(store.get_tool("b", "shared"));
    // Reading a refreshed its LRU position; b is the first evicted entry.
    // Insert once more without touching a to prove its eventual eviction too.
    store.put_tool("a", "additional", {{"i", 4095}});
    CHECK_FALSE(store.get_tool("a", "shared"));
    CHECK(store.get_tool("a", "4094"));
}
TEST_CASE("SQLite backup restores account statistics and key authentication") {
    Directory d;
    auto backup = d.path / "snapshot.sqlite3";
    std::string key;
    {
        Store store(d.path / "original");
        auto a = store.import_accounts(credential());
        auto id = string_or(a[0].as_object(), "id");
        record_usage(store, id, 7);
        key = string_or(store.create_key("backup"), "secret");
        store.backup(backup);
        CHECK_THROWS(store.backup(backup));
    }
    fs::create_directories(d.path / "restored");
    fs::copy_file(backup, d.path / "restored" / "state.sqlite3");
    fs::copy_file(usage_backup_path(backup), d.path / "restored" / "usage.sqlite3");
    Store restored(d.path / "restored");
    CHECK(restored.accounts().size() == 1);
    CHECK(restored.authenticate(key));
    CHECK(restored.stats().at("records").as_array().size() == 1);
}
TEST_CASE("store serializes simultaneous callers") {
    Directory d;
    Store store(d.path);
    std::vector<std::thread> threads;
    for (int i = 0; i < 4; ++i)
        threads.emplace_back([&] {
            for (int j = 0; j < 8; ++j)
                store.import_accounts(credential());
        });
    for (auto &t : threads)
        t.join();
    CHECK(store.accounts().size() == 32);
}
TEST_CASE("tool TTL uses original insertion time and statistics aggregate safely") {
    Directory d;
    {
        Store store(d.path);
        store.put_tool("principal", "old", {{"signature", "private"}});
        auto imported = store.import_accounts(credential());
        auto id = string_or(imported[0].as_object(), "id");
        record_usage(store, id, 7);
        record_usage(store, id, 4);
        auto records = store.stats().at("records").as_array();
        CHECK(records[0].as_object().at("usage").as_object().at("totalTokenCount") == 11);
        CHECK(json::serialize(records).find("do-not-persist") == std::string::npos);
    }
    sqlite3 *db = nullptr;
    REQUIRE(sqlite3_open((d.path / "state.sqlite3").string().c_str(), &db) == SQLITE_OK);
    REQUIRE(sqlite3_exec(db, "UPDATE tools SET created=0", nullptr, nullptr, nullptr) == SQLITE_OK);
    sqlite3_close(db);
    Store store(d.path);
    CHECK_FALSE(store.get_tool("principal", "old"));
}
TEST_CASE("Netscape cookie metadata and JSON bundle formats import") {
    Directory d;
    Store store(d.path);
    json::string netscape("# Netscape HTTP Cookie "
                          "File\n#HttpOnly_.google.com\tTRUE\t/\tTRUE\t0\tSID\tnetscape-secret\n");
    auto imported = store.import_accounts(netscape);
    auto id = string_or(imported[0].as_object(), "id");
    auto cookie = store.account(id).storage_state.at("cookies").as_array()[0].as_object();
    CHECK(cookie.at("httpOnly").as_bool());
    CHECK(cookie.at("secure").as_bool());
    auto nested = store.import_accounts(json::object{
        {"profiles",
         json::array{json::object{{"name", "profile"},
                                  {"auth_user", "2"},
                                  {"cookies", json::string(json::serialize(credential()))}}}}});
    CHECK(nested[0].as_object().at("auth_user") == "2");
}
TEST_CASE("configuration precedence is defaults then file then environment "
          "then CLI") {
    Directory d;
    auto path = d.path / "config.json";
    atomic_write(path,
                 json::serialize(json::object{{"port", 12000}, {"limits", {{"queue_size", 3}}}}));
    const char *old = std::getenv("AIS2API_PORT");
    std::optional<std::string> previous;
    if (old)
        previous = old;
#ifdef _WIN32
    _putenv_s("AIS2API_PORT", "12001");
#else
    setenv("AIS2API_PORT", "12001", 1);
#endif
    try {
        CHECK(Config::load(path).port == 12001);
        CHECK(Config::load(path, {{"port", 12002}}).port == 12002);
    } catch (...) {
#ifdef _WIN32
        _putenv_s("AIS2API_PORT", previous ? previous->c_str() : "");
#else
        if (previous)
            setenv("AIS2API_PORT", previous->c_str(), 1);
        else
            unsetenv("AIS2API_PORT");
#endif
        throw;
    }
#ifdef _WIN32
    _putenv_s("AIS2API_PORT", previous ? previous->c_str() : "");
#else
    if (previous)
        setenv("AIS2API_PORT", previous->c_str(), 1);
    else
        unsetenv("AIS2API_PORT");
#endif
}
TEST_CASE("newer database versions are refused without altering the version") {
    Directory d;
    sqlite3 *db = nullptr;
    REQUIRE(sqlite3_open((d.path / "state.sqlite3").string().c_str(), &db) == SQLITE_OK);
    REQUIRE(sqlite3_exec(db, "PRAGMA user_version=999", nullptr, nullptr, nullptr) == SQLITE_OK);
    sqlite3_close(db);
    CHECK_THROWS_AS(Store(d.path), Error);
    REQUIRE(sqlite3_open((d.path / "state.sqlite3").string().c_str(), &db) == SQLITE_OK);
    sqlite3_stmt *statement = nullptr;
    REQUIRE(sqlite3_prepare_v2(db, "PRAGMA user_version", -1, &statement, nullptr) == SQLITE_OK);
    REQUIRE(sqlite3_step(statement) == SQLITE_ROW);
    CHECK(sqlite3_column_int(statement, 0) == 999);
    sqlite3_finalize(statement);
    sqlite3_close(db);
}
TEST_CASE("Cookie header imports trim only outer pipeline whitespace", "[state][cookie-text]") {
    Directory directory;
    Store store(directory.path);
    for (const auto &text : std::vector<std::string>{
             "SAPISID=synthetic\n", "SAPISID=synthetic\r\n", " \t\r\nSAPISID=synthetic \t\r\n",
             " \tCookie: SAPISID=synthetic\r\n",
             std::string("\xEF\xBB\xBF") + "SAPISID=synthetic\r\n"}) {
        auto imported = store.import_accounts(json::string(text));
        REQUIRE(imported.size() == 1);
        auto account = store.account(string_or(imported[0].as_object(), "id"));
        auto &cookies = account.storage_state.at("cookies").as_array();
        REQUIRE(cookies.size() == 1);
        CHECK(cookies[0].as_object().at("name") == "SAPISID");
        CHECK(cookies[0].as_object().at("value") == "synthetic");
    }
}
TEST_CASE("Cookie header imports reject embedded line breaks without dropping fragments",
          "[state][cookie-text]") {
    Directory directory;
    Store store(directory.path);
    for (const auto &text : std::vector<std::string>{
             "SAPISID=good\nbad\n", "SAPISID=good\r\nInjected=value\r\n",
             "SAPISID=good;\nInjected-Header: evil\n", "SAPISID=good\rIgnored\r\n"}) {
        try {
            store.import_accounts(json::string(text));
            FAIL("Embedded header newline was accepted");
        } catch (const Error &error) {
            CHECK(error.status == 400);
            CHECK(error.code == "invalid_credentials");
        }
    }
    CHECK(store.accounts().empty());
}
TEST_CASE("BOM JSON credentials and Netscape row delimiters remain intact",
          "[state][cookie-text]") {
    Directory directory;
    Store store(directory.path);
    auto json_import = store.import_accounts(json::string(
        std::string("\xEF\xBB\xBF") +
        json::serialize(json::object{
            {"accounts", json::array{json::object{{"name", "BOM bundle"},
                                                  {"storage_state", credential("json-value")}}}}}) +
        "\r\n"));
    REQUIRE(json_import.size() == 1);
    CHECK(store.account(string_or(json_import[0].as_object(), "id"))
              .storage_state.at("cookies")
              .as_array()[0]
              .as_object()
              .at("value") == "json-value");
    auto netscape = store.import_accounts(
        json::string("# Netscape HTTP Cookie "
                     "File\r\n.google.com\tTRUE\t/"
                     "\tTRUE\t0\tSID\tfirst-value\r\n.google.com\tTRUE\t/\tTRUE\t0\tEMPTY\t\r\n"));
    auto saved = store.account(string_or(netscape[0].as_object(), "id"))
                     .storage_state.at("cookies")
                     .as_array();
    REQUIRE(saved.size() == 2);
    CHECK(saved[0].as_object().at("value") == "first-value");
    CHECK(saved[1].as_object().at("value") == "");
}
TEST_CASE("browser cookie write-back only replaces the cookies it was built from", "[cookie-refresh]") {
    Directory dir;
    Store store(dir.path);
    Account account;
    account.id = "acc_refresh";
    account.name = "Refresh";
    account.email = "refresh@example.com";
    account.auth_user = "0";
    account.storage_state = credential("original");
    store.put_account(account);
    store.failure(account.id, "gemini-test", "rate_limit_day");
    const auto built_from = store.account(account.id).storage_state;
    const auto rotated = credential("rotated").at("cookies").as_array();

    auto saved = store.refresh_cookies(account.id, built_from, rotated);
    REQUIRE(saved);
    auto stored = store.account(account.id);
    CHECK(stored.storage_state == *saved);
    CHECK(string_or(stored.storage_state.at("cookies").as_array()[0].as_object(), "value") == "rotated");
    CHECK(stored.email == account.email);
    // Cooldowns, quota state and expiry are not credential replacement.
    CHECK_FALSE(store.choose("gemini-test"));
    auto status = store.account_status();
    CHECK_FALSE(status[0].as_object().at("expired").as_bool());

    // Unchanged cookies and a stale session baseline are both refused.
    CHECK_FALSE(store.refresh_cookies(account.id, *saved, rotated));
    CHECK_FALSE(store.refresh_cookies(account.id, built_from, credential("late").at("cookies").as_array()));
    CHECK(string_or(store.account(account.id).storage_state.at("cookies").as_array()[0].as_object(), "value") == "rotated");
    CHECK_FALSE(store.refresh_cookies("acc_missing", built_from, rotated));
}
TEST_CASE("authentication cooldowns are account-wide and temporary", "[cookie-refresh][recovery]") {
    Directory dir;
    Store store(dir.path);
    Account account;
    account.id = "acc_auth";
    account.name = "Auth";
    account.email = "auth@example.com";
    account.auth_user = "0";
    account.storage_state = credential();
    store.put_account(account);
    store.failure(account.id, "gemini-test", "auth");
    CHECK_FALSE(store.choose("gemini-test"));
    CHECK_FALSE(store.choose("other-model"));
    const auto status = store.account_status()[0].as_object();
    CHECK_FALSE(status.at("expired").as_bool());
    const auto& failure = status.at("failures").as_array()[0].as_object();
    CHECK(string_or(failure, "model") == "*");
    const auto until = failure.at("until").to_number<std::int64_t>();
    CHECK(until > unix_seconds() + 240);
    CHECK(until <= unix_seconds() + 300);
}
TEST_CASE("pending AI Studio terms cool the whole account for an hour without an auth probe", "[recovery]") {
    Directory dir;
    Store store(dir.path);
    Account account;
    account.id = "acc_terms";
    account.email = "terms@example.com";
    account.storage_state = credential();
    store.put_account(account);
    store.failure(account.id, "gemini-test", "terms_required");
    CHECK_FALSE(store.choose("gemini-test"));
    CHECK_FALSE(store.choose("other-model", {}, true));
    const auto status = store.account_status();
    const auto& failure = status[0].as_object().at("failures").as_array()[0].as_object();
    CHECK(string_or(failure, "model") == "*");
    const auto until = failure.at("until").to_number<std::int64_t>();
    CHECK(until > unix_seconds() + 3500);
    CHECK(until <= unix_seconds() + 3600);
    store.reset_account(account.id);
    CHECK(store.choose("gemini-test"));
}
TEST_CASE("accounts receive a permanent browser fingerprint when first stored", "[fingerprint]") {
    Directory dir;
    Store store(dir.path);
    const auto imported = store.import_accounts(credential("first-import"));
    const auto id = string_or(imported[0].as_object(), "id");
    const auto first = store.fingerprint(id);
    // Cookie import verifies with the seed the store later assigns to the id.
    CHECK(first.seed == default_fingerprint_seed(id));
    CHECK(default_fingerprint_seed("acc_candidate") == default_fingerprint_seed("acc_candidate"));
    CHECK(first.seed >= 10000);
    CHECK(first.seed <= 99999);
    CHECK(first.timezone.empty());
    CHECK(first.locale.empty());
    // Credential updates, verified re-imports and metadata edits keep it.
    auto account = store.account(id);
    account.email = "permanent@example.com";
    store.put_account(account);
    Account reimport = account;
    reimport.id = "acc_candidate";
    reimport.storage_state = credential("second-import");
    store.merge_verified_accounts({reimport});
    store.update_account_metadata(id, {{"name", "Renamed"}});
    CHECK(store.fingerprint(id).seed == first.seed);
    const auto listed = store.account_status()[0].as_object().at("fingerprint").as_object();
    CHECK(listed.at("seed").to_number<unsigned>() == first.seed);
    CHECK(string_or(listed, "timezone").empty());
    // Distinct accounts get independent seeds (collisions are possible but rare).
    std::set<unsigned> seeds{first.seed};
    for (int i = 0; i < 8; ++i)
        seeds.insert(store.fingerprint(string_or(store.import_accounts(credential("other-" + std::to_string(i)))[0].as_object(), "id")).seed);
    CHECK(seeds.size() > 1);
}
TEST_CASE("fingerprints regenerate and accept validated region overrides", "[fingerprint]") {
    Directory dir;
    Store store(dir.path);
    const auto id = string_or(store.import_accounts(credential())[0].as_object(), "id");
    const auto original = store.fingerprint(id);
    const auto regenerated = store.regenerate_fingerprint(id);
    CHECK(regenerated.seed != original.seed);
    CHECK(store.fingerprint(id).seed == regenerated.seed);

    auto custom = store.set_fingerprint_region(id, std::string("Asia/Tokyo"), std::string("ja-JP"));
    CHECK(custom.timezone == "Asia/Tokyo");
    CHECK(custom.locale == "ja-JP");
    CHECK(custom.seed == regenerated.seed);
    // nullopt keeps a field; "" returns it to the host default.
    auto partial = store.set_fingerprint_region(id, std::nullopt, std::string());
    CHECK(partial.timezone == "Asia/Tokyo");
    CHECK(partial.locale.empty());
    CHECK_THROWS_AS(store.set_fingerprint_region(id, std::string("Asia/Tokyo --flag"), std::nullopt), Error);
    CHECK_THROWS_AS(store.set_fingerprint_region(id, std::nullopt, std::string("en_US")), Error);
    CHECK(store.fingerprint(id).timezone == "Asia/Tokyo");
    CHECK_THROWS_AS(store.fingerprint("acc_missing"), Error);
    CHECK_THROWS_AS(store.regenerate_fingerprint("acc_missing"), Error);
}
TEST_CASE("fingerprints follow account lifetime and back-fill older stores", "[fingerprint]") {
    Directory dir;
    std::string id;
    {
        Store store(dir.path);
        id = string_or(store.import_accounts(credential())[0].as_object(), "id");
        const auto removed = string_or(store.import_accounts(credential("removed"))[0].as_object(), "id");
        store.remove_account(removed);
        CHECK_THROWS_AS(store.fingerprint(removed), Error);
    }
    {
        // Simulate a store written before fingerprints existed.
        sqlite3* database = nullptr;
        REQUIRE(sqlite3_open((dir.path / "state.sqlite3").string().c_str(), &database) == SQLITE_OK);
        REQUIRE(sqlite3_exec(database, "DROP TABLE fingerprints", nullptr, nullptr, nullptr) == SQLITE_OK);
        sqlite3_close(database);
    }
    Store reopened(dir.path);
    const auto status = reopened.account_status()[0].as_object();
    REQUIRE(status.contains("fingerprint"));
    const auto seed = status.at("fingerprint").as_object().at("seed").to_number<unsigned>();
    CHECK(seed >= 10000);
    CHECK(reopened.fingerprint(id).seed == seed);
}

TEST_CASE("Firefox identities live as long as the fingerprint seed", "[fingerprint]") {
    Directory dir;
    std::string id, secret;
    {
        Store store(dir.path);
        id = string_or(store.import_accounts(credential())[0].as_object(), "id");
        CHECK_FALSE(store.firefox_identity(id));
        const auto seed = store.fingerprint(id).seed;
        store.save_firefox_identity(id, {{"seed", seed}, {"config", {{"screen.width", 1920}}}});
        auto stored = store.firefox_identity(id);
        REQUIRE(stored);
        CHECK(stored->at("config").at("screen.width") == 1920);
        // An identity drawn for an earlier seed is not stored.
        store.save_firefox_identity(id, {{"seed", seed + 1}, {"config", {{"screen.width", 1280}}}});
        CHECK(store.firefox_identity(id)->at("config").at("screen.width") == 1920);
        // Credential updates keep it.
        auto account = store.account(id);
        account.storage_state = credential("refreshed");
        store.put_account(account);
        CHECK(store.firefox_identity(id));
        // Regenerating the fingerprint retires it, and so does a seed an older
        // build changed without knowing the identity.
        const auto regenerated = store.regenerate_fingerprint(id);
        CHECK_FALSE(store.firefox_identity(id));
        store.save_firefox_identity(id, {{"seed", regenerated.seed}, {"config", json::object{}}});
        CHECK(store.firefox_identity(id));
        {
            sqlite3* database = nullptr;
            REQUIRE(sqlite3_open((dir.path / "state.sqlite3").string().c_str(), &database) == SQLITE_OK);
            REQUIRE(sqlite3_exec(database, "UPDATE fingerprints SET seed=seed+1", nullptr, nullptr, nullptr) == SQLITE_OK);
            sqlite3_close(database);
        }
        CHECK_FALSE(store.firefox_identity(id));
        CHECK_THROWS_AS(store.firefox_identity("acc_missing"), Error);
        secret = store.identity_secret();
        CHECK(secret.size() == 64);
        CHECK(store.identity_secret() == secret);
    }
    {
        // A store written before the column existed.
        sqlite3* database = nullptr;
        REQUIRE(sqlite3_open((dir.path / "state.sqlite3").string().c_str(), &database) == SQLITE_OK);
        REQUIRE(sqlite3_exec(database, "ALTER TABLE fingerprints DROP COLUMN firefox", nullptr, nullptr, nullptr) == SQLITE_OK);
        sqlite3_close(database);
    }
    Store reopened(dir.path);
    CHECK(reopened.identity_secret() == secret);
    CHECK_FALSE(reopened.firefox_identity(id));
    reopened.save_firefox_identity(id, {{"seed", reopened.fingerprint(id).seed}, {"config", json::object{}}});
    CHECK(reopened.firefox_identity(id));
}

TEST_CASE("An auth cooldown admits one probe attempt only when no account is usable", "[auth-probe]") {
    Directory d;
    Store store(d.path);
    const auto a = string_or(store.import_accounts(credential("first"))[0].as_object(), "id");
    sqlite3* database = nullptr;
    REQUIRE(sqlite3_open((d.path / "state.sqlite3").string().c_str(), &database) == SQLITE_OK);
    struct Close { sqlite3* db; ~Close() { sqlite3_close(db); } } close{database};
    auto expire_cooldowns = [&] {
        REQUIRE(sqlite3_exec(database, "UPDATE failures SET until=0", nullptr, nullptr, nullptr) == SQLITE_OK);
    };
    store.failure(a, "m", "auth");
    // Readiness and model discovery never consume the probe.
    CHECK_FALSE(store.choose("m"));
    auto probe = store.choose("m", {}, true);
    REQUIRE(probe); CHECK(probe->id == a);
    // One probe per cooldown, whether it is still running or failed again.
    CHECK_FALSE(store.choose("m", {}, true));
    store.failure(a, "m", "auth");
    CHECK_FALSE(store.choose("m", {}, true));
    CHECK_FALSE(store.choose("other", {}, true));
    // A new cooldown after the old one ran out grants a new probe.
    expire_cooldowns();
    REQUIRE(store.choose("m"));
    store.failure(a, "m", "auth");
    REQUIRE(store.choose("m", {}, true));
    // A completed generation clears the auth cooldown before it expires.
    store.success(a, "m");
    REQUIRE(store.choose("m"));

    SECTION("quota, permission and expiry are never bypassed") {
        store.failure(a, "m", "auth");
        store.failure(a, "m", "rate_limit_minute");
        CHECK_FALSE(store.choose("m", {}, true));
        store.failure(a, "m2", "permission_temporary");
        CHECK_FALSE(store.choose("m2", {}, true));
        // The probe was not spent on the blocked models.
        REQUIRE(store.choose("other", {}, true));
        store.failure(a, "m", "login_expired");
        expire_cooldowns();
        store.failure(a, "m", "auth");
        CHECK_FALSE(store.choose("other", {}, true));
    }
    SECTION("an available account is preferred and keeps the probe unspent") {
        const auto b = string_or(store.import_accounts(credential("second"))[0].as_object(), "id");
        store.failure(a, "m", "auth");
        auto chosen = store.choose("m", {}, true);
        REQUIRE(chosen); CHECK(chosen->id == b);
        auto fallback = store.choose("m", {b}, true);
        REQUIRE(fallback); CHECK(fallback->id == a);
        CHECK_FALSE(store.choose("m", {b}, true));
    }
}

TEST_CASE("Alternating models stay on the current account until it cannot serve one", "[routing]") {
    Directory d;
    Store store(d.path);
    const auto a = string_or(store.import_accounts(credential("first"))[0].as_object(), "id");
    const auto b = string_or(store.import_accounts(credential("second"))[0].as_object(), "id");
    // Each model remembers a different account; the last success is current.
    store.success(a, "x");
    store.success(b, "y");
    for (int i = 0; i < 3; ++i) {
        CHECK(store.choose("x")->id == b);
        CHECK(store.choose("y")->id == b);
    }
    // Only a cooldown on the current account moves that model, preferring the
    // account that last served it; the new account then becomes current.
    store.failure(b, "x", "rate_limit_model");
    CHECK(store.choose("x")->id == a);
    CHECK(store.choose("y")->id == b);
    store.success(a, "x");
    CHECK(store.choose("y")->id == a);
    // An explicit selection takes effect immediately and becomes current.
    store.select_account(b);
    CHECK(store.choose("y")->id == b);
    CHECK(string_or(store.rotation_status(), "next_account_id") == b);
    CHECK(store.rotate_account() == a);
    CHECK(store.choose("y")->id == a);
    CHECK(string_or(store.rotation_status(), "next_account_id") == a);
}

TEST_CASE("account tiers persist, ignore unknown answers and leave with the account", "[tier][state]") {
    Directory d;
    Store store(d.path);
    const auto id = string_or(store.import_accounts(credential())[0].as_object(), "id");
    auto row = [&] { return store.account_status()[0].as_object(); };
    CHECK(store.benefit_tier(id).empty());
    CHECK(string_or(row(), "benefit_tier").empty());
    CHECK(row().at("benefit_tier_at").as_int64() == 0);
    store.set_benefit_tier(id, "pro");
    CHECK(store.benefit_tier(id) == "pro");
    CHECK(row().at("benefit_tier_at").as_int64() > 0);
    // A failed lookup never erases a known tier.
    store.set_benefit_tier(id, "unknown");
    store.set_benefit_tier(id, "");
    store.set_benefit_tier(id, "gold");
    CHECK(store.benefit_tier(id) == "pro");
    store.set_benefit_tier(id, "plus");
    CHECK(string_or(row(), "benefit_tier") == "plus");
    // Unknown accounts gain nothing; removed accounts take their tier along.
    store.set_benefit_tier("acc_missing", "ultra");
    CHECK(store.benefit_tier("acc_missing").empty());
    store.remove_account(id);
    CHECK(store.benefit_tier(id).empty());
}

namespace {
// m-pro: free refused; m-all: every tier; other models are unlisted.
TierPolicy test_tier_policy() {
    const auto catalog = json::parse(R"({"schema_version":1,"published_at":"2026-11-23T00:00:00Z",
      "tier_fallback":{"plus":"free"},
      "models":{"m-pro":{"free":null,"pro":{"requests":5,"tokens":500},"ultra":{"requests":9,"tokens":900}},
                "m-all":{"free":{"requests":2,"tokens":200},"pro":{"requests":5,"tokens":500},"ultra":{"requests":9,"tokens":900}}}})");
    return TierPolicy(parse_quota_catalog(catalog, 0), {});
}
} // namespace

TEST_CASE("tier policies filter accounts and prefer lower tiers when switching", "[tier][state]") {
    Directory d;
    Store store(d.path);
    const auto import = [&](std::string name) { return string_or(store.import_accounts(credential(name))[0].as_object(), "id"); };
    // Import order: unknown, ultra, pro, free.
    const auto unknown = import("unknown"), ultra = import("ultra"), pro = import("pro"), free = import("free");
    store.set_benefit_tier(ultra, "ultra");
    store.set_benefit_tier(pro, "pro");
    store.set_benefit_tier(free, "free");
    const auto policy = test_tier_policy();
    const auto chosen = [&](std::string_view model, const std::vector<std::string> &excluded = {}, const TierPolicy *p = nullptr) {
        auto account = store.choose(model, excluded, false, p);
        return account ? account->id : std::string();
    };
    // Without a policy the order is unchanged: import order.
    CHECK(chosen("m-all") == unknown);
    CHECK(chosen("m-pro") == unknown);
    // Lower tiers first; unknown tiers last; refused tiers never.
    CHECK(chosen("m-all", {}, &policy) == free);
    CHECK(chosen("m-pro", {}, &policy) == pro);
    CHECK(chosen("m-pro", {pro}, &policy) == ultra);
    CHECK(chosen("m-pro", {pro, ultra}, &policy) == unknown);
    CHECK(chosen("m-pro", {pro, ultra, unknown}, &policy).empty());
    // Unlisted models are never filtered.
    CHECK(chosen("other", {}, &policy) == free);
    // The resident account stays first while it can serve the model.
    store.success(ultra, "m-all");
    CHECK(chosen("m-all", {}, &policy) == ultra);
    CHECK(chosen("m-pro", {}, &policy) == ultra);
    store.success(free, "m-all");
    CHECK(chosen("m-pro", {}, &policy) == pro);
    // The preferred account outranks tiers; selecting also makes it current.
    store.select_account(unknown);
    CHECK(chosen("m-pro", {}, &policy) == unknown);
    CHECK(chosen("m-pro", {unknown}, &policy) == pro);
    // Cooldowns and auth probes respect the policy too.
    store.failure(pro, "m-pro", "rate_limit_minute");
    CHECK(chosen("m-pro", {unknown}, &policy) == ultra);

    CHECK_FALSE(store.tier_blocked("m-pro", policy));
    CHECK_FALSE(store.tier_blocked("m-all", policy));
    store.update_account_metadata(unknown, {{"disabled", true}});
    store.update_account_metadata(ultra, {{"disabled", true}});
    store.update_account_metadata(pro, {{"disabled", true}});
    CHECK(store.tier_blocked("m-pro", policy));
    CHECK_FALSE(store.tier_blocked("m-all", policy));
    CHECK_FALSE(store.tier_blocked("other", policy));
    store.update_account_metadata(free, {{"disabled", true}});
    CHECK_FALSE(store.tier_blocked("m-pro", policy));
}

TEST_CASE("daily use counts per Pacific quota day and keeps one week", "[quota][state]") {
    Directory d;
    Store store(d.path);
    const auto id = string_or(store.import_accounts(credential())[0].as_object(), "id");
    const auto now = unix_seconds();
    constexpr std::int64_t day = 86400;
    store.record_daily_use(id, "m-all", 1, 120);
    // Clients' spelling of a model id never splits its count.
    store.record_daily_use(id, "M-All", 1, 30);
    store.record_daily_use(id, "other", 1, 5);
    auto use = store.daily_use(id, "m-all");
    CHECK(use.requests == 2);
    CHECK(use.tokens == 150);
    CHECK_FALSE(use.exhausted);
    CHECK(store.daily_use(id, "M-ALL").requests == 2);
    // Use on another Pacific day is kept apart.
    store.record_daily_use(id, "m-all", 1, 7, now - day);
    CHECK(store.daily_use(id, "m-all").requests == 2);
    CHECK(store.daily_use(id, "m-all", now - day).requests == 1);
    // A daily 429 marks only today's row of that model.
    store.mark_daily_exhausted(id, "M-all");
    CHECK(store.daily_use(id, "m-all").exhausted);
    CHECK_FALSE(store.daily_use(id, "m-all", now - day).exhausted);
    CHECK_FALSE(store.daily_use(id, "other").exhausted);
    // The account list reports today's raw use.
    const auto usage = store.account_status()[0].at("daily_usage").as_array();
    REQUIRE(usage.size() == 2);
    CHECK(usage[0].at("model") == "m-all");
    CHECK(usage[0].at("requests").as_int64() == 2);
    CHECK(usage[0].at("tokens").as_int64() == 150);
    CHECK(usage[0].at("exhausted") == true);
    CHECK(usage[1].at("model") == "other");
    // Rows older than a week go with the next write.
    store.record_daily_use(id, "m-all", 1, 1, now - 9 * day);
    CHECK(store.daily_use(id, "m-all", now - 9 * day).requests == 1);
    store.record_daily_use(id, "other", 1, 1);
    CHECK(store.daily_use(id, "m-all", now - 9 * day).requests == 0);
    CHECK(store.daily_use(id, "m-all", now - day).requests == 1);
    // Clearing a cooldown keeps the estimate; resetting the account clears it.
    store.clear_cooldown(id);
    CHECK(store.daily_use(id, "m-all").requests == 2);
    store.reset_account(id);
    CHECK(store.daily_use(id, "m-all").requests == 0);
    CHECK_FALSE(store.daily_use(id, "m-all").exhausted);
    // Unknown accounts record nothing; removed accounts take their use along.
    store.record_daily_use("acc_missing", "m-all", 1, 1);
    store.mark_daily_exhausted("acc_missing", "m-all");
    CHECK(store.daily_use("acc_missing", "m-all").requests == 0);
    CHECK_FALSE(store.daily_use("acc_missing", "m-all").exhausted);
    store.record_daily_use(id, "m-all", 1, 1);
    store.remove_account(id);
    CHECK(store.daily_use(id, "m-all").requests == 0);
}

TEST_CASE("accounts whose daily allowance is spent come last without being refused", "[quota][tier][state]") {
    Directory d;
    Store store(d.path);
    const auto import = [&](std::string name) { return string_or(store.import_accounts(credential(name))[0].as_object(), "id"); };
    const auto first = import("first"), second = import("second");
    store.set_benefit_tier(first, "free");
    store.set_benefit_tier(second, "free");
    // m-all allows a free account 2 requests or 200 tokens a day.
    const auto policy = test_tier_policy();
    const auto chosen = [&](std::string_view model, const TierPolicy *p) {
        auto account = store.choose(model, {}, false, p);
        return account ? account->id : std::string();
    };
    CHECK(chosen("m-all", &policy) == first);
    store.record_daily_use(first, "M-ALL", 1, 5);
    store.record_daily_use(first, "m-all", 1, 5);
    CHECK(chosen("m-all", &policy) == second);
    CHECK(chosen("M-All", &policy) == second);
    // Other models keep their order.
    CHECK(chosen("other", &policy) == first);
    // A spent allowance outranks even the resident account.
    store.success(first, "m-all");
    CHECK(chosen("m-all", &policy) == second);
    // The token limit counts as well; with every allowance spent, the usual
    // order applies again, since the estimate refuses nothing.
    store.record_daily_use(second, "m-all", 1, 200);
    CHECK(chosen("m-all", &policy) == first);
    // Without a policy only a daily 429 mark moves an account back.
    CHECK(chosen("other", nullptr) == first);
    store.mark_daily_exhausted(first, "other");
    CHECK(chosen("other", nullptr) == second);
    CHECK(chosen("other", &policy) == second);
}

TEST_CASE("CooldownConfig controls disabling, custom durations, Retry-After, probes, and legacy DB migration",
          "[cooldown][state]") {
    Directory d;
    Store store(d.path);
    const auto a = string_or(store.import_accounts(credential("first"))[0].as_object(), "id");
    const auto b = string_or(store.import_accounts(credential("second"))[0].as_object(), "id");

    // 1. Custom durations, 0 disables a kind, and respect_retry_after toggle.
    CooldownConfig custom;
    custom.rate_limit_minute_seconds = 90;
    custom.rate_limit_model_seconds = 15;
    custom.permission_seconds = 0;
    custom.respect_retry_after = true;
    CHECK(store.failure(a, "m", "permission_temporary", 0, 0, custom) == 0);
    REQUIRE(store.choose("m", {}, false, nullptr, custom)->id == a);
    CHECK(store.failure(a, "m", "rate_limit_model", 0, 0, custom) == 15);
    CHECK(store.failure(a, "m", "rate_limit_model", 0, 0, custom) == 30);
    CHECK(store.failure(a, "m", "rate_limit_model", 0, 0, custom) == 60);
    // Short Retry-After shortens rate_limit_minute/model down to floor 5s when respect_retry_after is true.
    CHECK(store.failure(a, "m", "rate_limit_minute", 12, 0, custom) == 12);
    CHECK(store.failure(a, "m", "rate_limit_minute", 2, 0, custom) == 5);
    // respect_retry_after == false ignores upstream Retry-After.
    custom.respect_retry_after = false;
    CHECK(store.failure(a, "m", "rate_limit_minute", 12, 0, custom) == 90);

    // 2. cooldown.enabled = false skips writes and bypasses existing cooldowns, but keeps disabled/expired.
    CooldownConfig disabled_cd;
    disabled_cd.enabled = false;
    CHECK(store.failure(b, "m", "rate_limit_minute", 0, 0, disabled_cd) == 0);
    // Account a is still cooled under default policy, yet choose() picks a immediately when cooldown is disabled.
    CHECK(store.choose("m", {}, false, nullptr, CooldownConfig{})->id == b);
    CHECK(store.choose("m", {}, false, nullptr, disabled_cd)->id == a);
    // rotation_status & rotate_account respect disabled cooldowns.
    Config cfg_no_cd;
    cfg_no_cd.cooldown.enabled = false;
    store.failure(a, "*", "auth");
    store.failure(b, "*", "auth");
    CHECK(string_or(store.rotation_status(cfg_no_cd), "next_account_id") == a);
    CHECK_NOTHROW(store.rotate_account(false));
    // login_expired STILL marks expired even when cooldown.enabled == false.
    CHECK(store.failure(b, "m", "login_expired", 0, 0, disabled_cd) == 0);
    CHECK_FALSE(store.choose("m", {a}, false, nullptr, disabled_cd).has_value());

    // 3. Controlled temporary-cooldown probe admission when all accounts are cooling.
    store.reset_account(a);
    store.reset_account(b);
    CooldownConfig probe_cfg;
    probe_cfg.probe_interval_seconds = 20;
    store.failure(a, "m", "rate_limit_model", 100, 0, probe_cfg);
    store.failure(b, "m", "rate_limit_model", 40, 0, probe_cfg);
    std::string probed_kind;
    // Immediately after failure, probe_interval_seconds has not elapsed -> no probe admitted.
    CHECK_FALSE(store.choose("m", {}, true, nullptr, probe_cfg, &probed_kind).has_value());
    CHECK(probed_kind.empty());
    // Backdate updated_at by 25s -> soonest-expiring account (b, 40s < 100s) is admitted once.
    {
        sqlite3 *db = nullptr;
        REQUIRE(sqlite3_open((d.path / "state.sqlite3").string().c_str(), &db) == SQLITE_OK);
        struct Close { sqlite3 *p; ~Close() { sqlite3_close(p); } } close{db};
        REQUIRE(sqlite3_exec(db, "UPDATE failures SET updated_at=updated_at-25", nullptr, nullptr, nullptr) == SQLITE_OK);
    }
    auto probed = store.choose("m", {}, true, nullptr, probe_cfg, &probed_kind);
    REQUIRE(probed);
    CHECK(probed->id == b);
    CHECK(probed_kind == "rate_limit_model");
    // b was just probed (last_probe = now), so the next call admits a (not b again).
    auto probed2 = store.choose("m", {}, true, nullptr, probe_cfg, &probed_kind);
    REQUIRE(probed2);
    CHECK(probed2->id == a);
    // Both now have last_probe = now -> throttled until interval elapses.
    CHECK_FALSE(store.choose("m", {}, true, nullptr, probe_cfg, &probed_kind).has_value());
    // Success immediately self-heals b so it is chosen normally without probing.
    store.success(b, "M");
    probed_kind.clear();
    auto healed = store.choose("m", {}, true, nullptr, probe_cfg, &probed_kind);
    REQUIRE(healed);
    CHECK(healed->id == b);
    CHECK(probed_kind.empty());
    // rate_limit_day and terms_required are NEVER bypassed by temporary-cooldown probes.
    store.reset_account(a);
    store.reset_account(b);
    store.failure(a, "m", "rate_limit_day", 0, 0, probe_cfg);
    store.failure(b, "m", "terms_required", 0, 0, probe_cfg);
    {
        sqlite3 *db = nullptr;
        REQUIRE(sqlite3_open((d.path / "state.sqlite3").string().c_str(), &db) == SQLITE_OK);
        struct Close { sqlite3 *p; ~Close() { sqlite3_close(p); } } close{db};
        REQUIRE(sqlite3_exec(db, "UPDATE failures SET updated_at=updated_at-100", nullptr, nullptr, nullptr) == SQLITE_OK);
    }
    CHECK_FALSE(store.choose("m", {}, true, nullptr, probe_cfg, &probed_kind).has_value());

    // 4. Legacy v3 database without updated_at / last_probe migrates cleanly on reopen.
    Directory legacy_dir;
    std::string legacy_id;
    {
        Store legacy(legacy_dir.path);
        legacy_id = string_or(legacy.import_accounts(credential("legacy"))[0].as_object(), "id");
    }
    {
        sqlite3 *db = nullptr;
        REQUIRE(sqlite3_open((legacy_dir.path / "state.sqlite3").string().c_str(), &db) == SQLITE_OK);
        struct Close { sqlite3 *p; ~Close() { sqlite3_close(p); } } close{db};
        REQUIRE(sqlite3_exec(db,
                             "DROP TABLE failures; CREATE TABLE failures(account TEXT REFERENCES accounts(id) "
                             "ON DELETE CASCADE,model TEXT,until INTEGER,count INTEGER,kind TEXT NOT NULL DEFAULT '',"
                             "probed INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(account,model))",
                             nullptr, nullptr, nullptr) == SQLITE_OK);
    }
    Store reopened(legacy_dir.path);
    CHECK(reopened.failure(legacy_id, "m", "rate_limit_model") == 20);
}

TEST_CASE("Store honors tool_registry_size LRU cap and cooldown.terms_seconds",
          "[state][limits][cooldown]") {
    Directory d;
    Store store(d.path);
    store.set_tool_registry_size(64);
    CHECK(store.tool_registry_size() == 64);
    for (int i = 0; i < 70; ++i)
        store.put_tool("principal-a", "call_" + std::to_string(i), {{"idx", i}});
    // Oldest entries (0..5) were evicted, newest 64 entries (6..69) remain.
    CHECK_FALSE(store.get_tool("principal-a", "call_0").has_value());
    CHECK_FALSE(store.get_tool("principal-a", "call_5").has_value());
    CHECK(store.get_tool("principal-a", "call_6").has_value());
    CHECK(store.get_tool("principal-a", "call_69").has_value());

    const auto acc = string_or(store.import_accounts(credential("terms"))[0].as_object(), "id");
    CooldownConfig custom;
    custom.terms_seconds = 120;
    CHECK(store.failure(acc, "m", "terms_required", 0, 0, custom) == 120);
    store.reset_account(acc);
    custom.terms_seconds = 0;
    CHECK(store.failure(acc, "m", "terms_required", 0, 0, custom) == 0);
    REQUIRE(store.choose("m", {}, false, nullptr, custom)->id == acc);
}

TEST_CASE("account_proxies table persists bindings, cascades on account removal, and validates IDs",
          "[state][proxy-pool]") {
    Directory d;
    std::string a, b;
    {
        Store store(d.path);
        a = string_or(store.import_accounts(credential("proxy-a"))[0].as_object(), "id");
        b = string_or(store.import_accounts(credential("proxy-b"))[0].as_object(), "id");

        CHECK_FALSE(store.account_proxy(a).has_value());
        CHECK(store.all_account_proxies().empty());

        // Set sticky (unpinned) binding on a and pinned binding on b.
        CHECK(store.set_account_proxy(a, "jp-1", false));
        CHECK(store.set_account_proxy(b, "direct", true));

        const auto ba = store.account_proxy(a);
        REQUIRE(ba.has_value());
        CHECK(ba->proxy_id == "jp-1");
        CHECK_FALSE(ba->pinned);
        CHECK(ba->updated_at > 0);

        const auto bb = store.account_proxy(b);
        REQUIRE(bb.has_value());
        CHECK(bb->proxy_id == "direct");
        CHECK(bb->pinned);
        CHECK(bb->updated_at > 0);

        const auto all = store.all_account_proxies();
        REQUIRE(all.size() == 2);
        CHECK(all.at(a).proxy_id == "jp-1");
        CHECK_FALSE(all.at(a).pinned);
        CHECK(all.at(b).proxy_id == "direct");
        CHECK(all.at(b).pinned);

        // Pin precedence: sticky write overwrites sticky, pinned overwrites sticky,
        // sticky write NEVER overwrites an existing pin (returns false), while a new pin updates it.
        CHECK(store.set_account_proxy(a, "jp-2", false));
        REQUIRE(store.account_proxy(a).has_value());
        CHECK(store.account_proxy(a)->proxy_id == "jp-2");
        CHECK_FALSE(store.account_proxy(a)->pinned);

        CHECK(store.set_account_proxy(a, "jp-1", true));
        CHECK_FALSE(store.set_account_proxy(a, "us-2", false));
        const auto ba_kept = store.account_proxy(a);
        REQUIRE(ba_kept.has_value());
        CHECK(ba_kept->proxy_id == "jp-1");
        CHECK(ba_kept->pinned);

        CHECK(store.set_account_proxy(a, "us-2", true));
        const auto ba_pinned = store.account_proxy(a);
        REQUIRE(ba_pinned.has_value());
        CHECK(ba_pinned->proxy_id == "us-2");
        CHECK(ba_pinned->pinned);

        // Upsert updates existing pinned row in place.
        CHECK(store.set_account_proxy(a, "global", true));
        const auto ba2 = store.account_proxy(a);
        REQUIRE(ba2.has_value());
        CHECK(ba2->proxy_id == "global");
        CHECK(ba2->pinned);

        // Validation errors: bad proxy_id -> 400 invalid_account; unknown account -> 404 account_not_found.
        for (const auto *bad_id : {"auto", "AUTO", "DIRECT", "GLOBAL", "bad/id", "bad id"}) {
            try {
                store.set_account_proxy(a, bad_id, true);
                FAIL("Expected invalid proxy_id to throw");
            } catch (const Error &err) {
                CHECK(err.status == 400);
                CHECK(err.code == "invalid_account");
            }
        }
        try {
            store.set_account_proxy("missing-account", "jp-1", true);
            FAIL("Expected missing account to throw 404");
        } catch (const Error &err) {
            CHECK(err.status == 404);
            CHECK(err.code == "account_not_found");
        }
        try {
            store.set_account_proxy("missing-account", "", false);
            FAIL("Expected clearing missing account to throw 404");
        } catch (const Error &err) {
            CHECK(err.status == 404);
            CHECK(err.code == "account_not_found");
        }
    }

    // Reopen store to verify persistence across restarts.
    {
        Store reopened(d.path);
        const auto ba = reopened.account_proxy(a);
        REQUIRE(ba.has_value());
        CHECK(ba->proxy_id == "global");
        CHECK(ba->pinned);

        // Empty proxy_id deletes the row and returns true.
        CHECK(reopened.set_account_proxy(a, "", false));
        CHECK_FALSE(reopened.account_proxy(a).has_value());
        CHECK(reopened.all_account_proxies().size() == 1);

        // remove_account cascades to account_proxies via ON DELETE CASCADE.
        reopened.remove_account(b);
        CHECK_FALSE(reopened.account_proxy(b).has_value());
        CHECK(reopened.all_account_proxies().empty());
    }

    // Verify directly in SQLite that no orphaned rows remain in account_proxies.
    sqlite3 *db = nullptr;
    REQUIRE(sqlite3_open((d.path / "state.sqlite3").string().c_str(), &db) == SQLITE_OK);
    struct Close {
        sqlite3 *p;
        ~Close() { sqlite3_close(p); }
    } close{db};
    sqlite3_stmt *stmt = nullptr;
    REQUIRE(sqlite3_prepare_v2(db, "SELECT COUNT(*) FROM account_proxies", -1, &stmt, nullptr) == SQLITE_OK);
    REQUIRE(sqlite3_step(stmt) == SQLITE_ROW);
    CHECK(sqlite3_column_int(stmt, 0) == 0);
    sqlite3_finalize(stmt);
}
