// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/store.hpp"
#include "ais2api/tier_quota.hpp"
#include "ais2api/backend_router.hpp"
#include "ais2api/console.hpp"
#include "ais2api/pricing.hpp"
#include "ais2api/proxy.hpp"
#include "ais2api/region.hpp"
#include "ais2api/runtime.hpp"
#include "ais2api/usage.hpp"
#include "../browser/rate_policy.hpp"
#include <algorithm>
#include <tuple>
#include <condition_variable>
#include <deque>
#include <future>
#include <limits>
#include <map>
#include <set>
#include <sqlite3.h>
#include <sstream>
#include <thread>
namespace ais2api {
namespace {
void migrate_request_usage(sqlite3 *db);
void init_usage(sqlite3 *db);
void import_legacy_usage(sqlite3 *state, const fs::path &usage_path);
void correct_legacy_usage(sqlite3 *usage);
void drop_legacy_usage(sqlite3 *state);
void finish_usage_open(sqlite3 *usage, const std::vector<std::string> &account_ids);
BrowserFingerprint read_fingerprint(sqlite3 *db, std::string_view id);
std::string sqlite_path(const fs::path &path) {
    auto u = path.u8string();
    return std::string(reinterpret_cast<const char *>(u.data()), u.size());
}
struct Statement {
    sqlite3_stmt *p = nullptr;
    Statement(sqlite3 *db, const char *sql) {
        if (sqlite3_prepare_v2(db, sql, -1, &p, nullptr) != SQLITE_OK)
            throw Error(500, "database", sqlite3_errmsg(db));
    }
    ~Statement() { sqlite3_finalize(p); }
    void text(int i, std::string_view v) {
        if (sqlite3_bind_text(p, i, v.empty() ? "" : v.data(), static_cast<int>(v.size()), SQLITE_TRANSIENT) !=
            SQLITE_OK)
            throw Error(500, "database", "Cannot bind database value");
    }
    void integer(int i, std::int64_t v) { sqlite3_bind_int64(p, i, v); }
    bool row() {
        auto r = sqlite3_step(p);
        if (r == SQLITE_ROW)
            return true;
        if (r == SQLITE_DONE)
            return false;
        throw Error(500, "database", sqlite3_errmsg(sqlite3_db_handle(p)));
    }
    std::string str(int i) {
        auto v = sqlite3_column_text(p, i);
        return v ? reinterpret_cast<const char *>(v) : "";
    }
};
void exec(sqlite3 *db, const char *sql) {
    char *error = nullptr;
    if (sqlite3_exec(db, sql, nullptr, nullptr, &error) != SQLITE_OK) {
        std::string s = error ? error : "Database error";
        sqlite3_free(error);
        throw Error(500, "database", s);
    }
}
json::array discovered_models(json::array values) {
    auto invalid = [] {
        throw Error(502, "model_discovery_invalid",
                    "Model discovery returned an invalid or empty list");
    };
    if (values.empty() || json::serialize(values).size() > 1024 * 1024)
        invalid();
    std::set<std::string> ids;
    for (auto &value : values) {
        if (!value.is_object())
            invalid();
        auto &item = value.as_object();
        for (auto key : {"id", "name"})
            if (auto field = item.if_contains(key); field && !field->is_string())
                invalid();
        const auto name = string_or(item, "name");
        auto id = string_or(item, "id");
        if (id.empty() && name.starts_with("models/"))
            id = name.substr(7);
        if (id.empty() || id.size() > 512 ||
            id.find_first_not_of("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-") !=
                std::string::npos ||
            (!name.empty() && name != "models/" + id) || !ids.insert(id).second)
            invalid();
        if (auto source = item.if_contains("source");
            source && (!source->is_string() || source->as_string() != "live"))
            invalid();
        for (auto key : {"displayName", "description"})
            if (auto field = item.if_contains(key); field && !field->is_string())
                invalid();
        for (auto key : {"inputTokenLimit", "outputTokenLimit"})
            if (auto field = item.if_contains(key);
                field && !field->is_uint64() && !(field->is_int64() && field->as_int64() >= 0))
                invalid();
        if (auto methods = item.if_contains("supportedGenerationMethods")) {
            if (!methods->is_array())
                invalid();
            for (auto &method : methods->as_array())
                if (!method.is_string())
                    invalid();
        }
        item["id"] = id;
        item["name"] = "models/" + id;
        item["source"] = "saved";
    }
    return values;
}
Account decode(Statement &s) {
    Account a;
    a.id = s.str(0);
    a.name = s.str(1);
    a.email = s.str(2);
    a.auth_user = s.str(3);
    a.storage_state = json::parse(s.str(4)).as_object();
    a.disabled = sqlite3_column_int(s.p, 5) != 0;
    return a;
}
json::object summary(const Account &a) {
    return {{"id", a.id},
            {"name", a.name},
            {"email", a.email},
            {"auth_user", a.auth_user},
            {"disabled", a.disabled}};
}
std::string import_text(std::string text) {
    constexpr std::string_view whitespace = " \t\r\n\f\v";
    auto trim_front = [&] {
        auto first = text.find_first_not_of(whitespace);
        if (first == std::string::npos)
            text.clear();
        else
            text.erase(0, first);
    };
    trim_front();
    if (text.starts_with("\xEF\xBB\xBF")) {
        text.erase(0, 3);
        trim_front();
    }
    // Netscape's last tab can delimit an intentionally empty cookie value.
    // Preserve field whitespace there; remove only surrounding line endings.
    bool netscape = false;
    std::istringstream rows(text);
    std::string row;
    while (std::getline(rows, row))
        if (std::count(row.begin(), row.end(), '\t') >= 6) {
            netscape = true;
            break;
        }
    auto last = text.find_last_not_of(netscape ? std::string_view("\r\n") : whitespace);
    if (last == std::string::npos)
        text.clear();
    else
        text.erase(last + 1);
    return text;
}
void cookie_count(std::size_t count, std::size_t limit) {
    if (count > limit)
        throw Error(413, "cookie_import_limit", "Cookie import exceeds the credential count limit");
}
void cookie_count(const json::value &v, std::size_t limit) {
    const json::value *cookies = &v;
    if (v.is_object()) cookies = v.as_object().if_contains("cookies");
    if (cookies && cookies->is_array()) cookie_count(cookies->as_array().size(), limit);
    if (cookies && cookies->is_object()) cookie_count(cookies->as_object().size(), limit);
}
json::object state(const json::value &input, bool *raw_header = nullptr,
                   std::size_t max_cookies = std::numeric_limits<std::size_t>::max()) {
    cookie_count(input, max_cookies);
    auto v = input;
    if (raw_header) *raw_header = false;
    if (v.is_string()) {
        auto raw = import_text(std::string(v.as_string()));
        try {
            v = json::parse(raw);
        } catch (...) {
            json::array cs;
            if (raw.find('\t') != std::string::npos) {
                std::istringstream lines(raw);
                std::string line;
                while (std::getline(lines, line)) {
                    if (!line.empty() && line.back() == '\r')
                        line.pop_back();
                    bool http = false;
                    if (line.starts_with("#HttpOnly_")) {
                        http = true;
                        line.erase(0, 10);
                    } else if (line.find_first_not_of(" \t\r") == std::string::npos ||
                               line[0] == '#')
                        continue;
                    std::vector<std::string> columns;
                    std::size_t start = 0;
                    for (int n = 0; n < 6; ++n) {
                        auto end = line.find('\t', start);
                        if (end == std::string::npos)
                            break;
                        columns.push_back(line.substr(start, end - start));
                        start = end + 1;
                    }
                    if (columns.size() != 6)
                        throw Error(400, "invalid_credentials", "Invalid Netscape cookie row");
                    columns.push_back(line.substr(start));
                    json::object cookie{{"domain", columns[0]},
                                        {"path", columns[2]},
                                        {"secure", columns[3] == "TRUE"},
                                        {"httpOnly", http},
                                        {"name", columns[5]},
                                        {"value", columns[6]}};
                    if (columns[4] != "0") {
                        try {
                            std::size_t end = 0;
                            auto expires = std::stoll(columns[4], &end);
                            if (end != columns[4].size())
                                throw std::invalid_argument("expiry");
                            cookie["expires"] = expires;
                        } catch (...) {
                            throw Error(400, "invalid_credentials", "Invalid cookie expiry");
                        }
                    }
                    cookie_count(cs.size() + 1, max_cookies);
                    cs.push_back(cookie);
                }
                return state(json::object{{"cookies", cs}}, nullptr, max_cookies);
            }
            if (raw_header) *raw_header = true;
            if (raw.starts_with("Cookie:") || raw.starts_with("cookie:"))
                raw.erase(0, 7);
            if (raw.find_first_of("\r\n") != std::string::npos)
                throw Error(400, "invalid_credentials",
                            "Cookie header contains an internal line break");
            std::size_t pos = 0;
            while (pos < raw.size()) {
                auto end = raw.find(';', pos);
                auto part = raw.substr(pos, end == std::string::npos ? end : end - pos);
                auto eq = part.find('=');
                if (eq != std::string::npos) {
                    auto k = part.substr(0, eq);
                    k.erase(0, k.find_first_not_of(" \t"));
                    k.erase(k.find_last_not_of(" \t") + 1);
                    if (!k.empty()) {
                        cookie_count(cs.size() + 1, max_cookies);
                        cs.push_back(json::object{{"name", k},
                                                  {"value", part.substr(eq + 1)},
                                                  {"domain", ".google.com"},
                                                  {"path", "/"},
                                                  {"secure", true},
                                                  {"httpOnly", true}});
                    }
                }
                if (end == std::string::npos)
                    break;
                pos = end + 1;
            }
            v = json::object{{"cookies", cs}};
        }
    }
    cookie_count(v, max_cookies);
    if (v.is_array())
        v = json::object{{"cookies", v}};
    if (!v.is_object())
        throw Error(400, "invalid_credentials", "Expected cookie array or storage state");
    auto o = v.as_object();
    auto cookies = o.if_contains("cookies");
    if (!cookies)
        throw Error(400, "invalid_credentials", "Missing cookies");
    if (cookies->is_string()) {
        auto nested = state(*cookies, raw_header, max_cookies);
        o["cookies"] = nested.at("cookies");
        if (auto origins = nested.if_contains("origins")) {
            auto outer = o.if_contains("origins");
            if (!outer) o["origins"] = *origins;
            else if (outer->is_array())
                for (const auto &origin : origins->as_array()) outer->as_array().push_back(origin);
        }
        cookies = o.if_contains("cookies");
    }
    if (cookies->is_object()) {
        json::array mapped;
        for (auto &p : cookies->as_object()) {
            if (!p.value().is_string())
                throw Error(400, "invalid_credentials", "Cookie map values must be strings");
            mapped.push_back(json::object{{"name", p.key()},
                                          {"value", p.value()},
                                          {"domain", ".google.com"},
                                          {"path", "/"},
                                          {"secure", true}});
        }
        o["cookies"] = mapped;
        cookies = o.if_contains("cookies");
    }
    if (!cookies->is_array() || cookies->as_array().empty())
        throw Error(400, "invalid_credentials", "Cookie array is empty");
    for (auto &cv : cookies->as_array()) {
        if (!cv.is_object())
            throw Error(400, "invalid_credentials", "Invalid cookie");
        auto &c = cv.as_object();
        auto domain = string_or(c, "domain");
        if (domain.empty() || domain.find_first_of("/\\ \t\r\n") != std::string::npos ||
            string_or(c, "name").empty() || !c.if_contains("value") || !c.at("value").is_string())
            throw Error(400, "invalid_credentials",
                        "Cookie name, value and valid domain are required");
        bool domain_ok = true;
        for (unsigned char ch : domain)
            if (!((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                  (ch >= '0' && ch <= '9') || ch == '.' || ch == '-'))
                domain_ok = false;
        if (!domain_ok || domain == "." || domain.find("..") != std::string::npos ||
            domain.back() == '.')
            throw Error(400, "invalid_credentials", "Invalid cookie domain");
        auto cookie_name = string_or(c, "name");
        if (cookie_name.find_first_of("\r\n\t ;=") != std::string::npos ||
            string_or(c, "value").find_first_of("\r\n") != std::string::npos)
            throw Error(400, "invalid_credentials", "Invalid cookie name or value");
        for (auto flag : {"secure", "httpOnly"})
            if (auto p = c.if_contains(flag); p && !p->is_bool())
                throw Error(400, "invalid_credentials", "Cookie flags must be boolean");
        if (auto p = c.if_contains("sameSite");
            p && (!p->is_string() || (p->as_string() != "Strict" && p->as_string() != "Lax" &&
                                      p->as_string() != "None")))
            throw Error(400, "invalid_credentials", "Invalid sameSite metadata");
        if (auto p = c.if_contains("expires"); p && !p->is_number())
            throw Error(400, "invalid_credentials", "Cookie expiry must be numeric");
        if (!c.if_contains("path"))
            c["path"] = "/";
        if (!c.at("path").is_string() || !string_or(c, "path").starts_with('/'))
            throw Error(400, "invalid_credentials", "Invalid cookie path");
    }
    if (auto p = o.if_contains("origins"); p && !p->is_array())
        throw Error(400, "invalid_credentials", "Invalid storage origins");
    return o;
}
// One SQLite connection owned by a dedicated thread; run() executes there.
struct Database {
    sqlite3 *db = nullptr;
    std::mutex mutex;
    std::condition_variable cv;
    std::deque<std::function<void()>> queue;
    bool stopping = false;
    std::atomic<std::uint64_t> change_version{0};
    std::thread worker;
    Database(const fs::path &path, std::string_view name, void (*init)(sqlite3 *)) {
        if (fs::is_symlink(fs::symlink_status(path)))
            throw Error(400, "unsafe_path", "Database cannot be a symbolic link");
        std::promise<void> ready;
        auto f = ready.get_future();
        worker = std::thread([this, path, name, init, &ready] {
            try {
                if (sqlite3_open_v2(sqlite_path(path).c_str(), &db,
                                    SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE |
                                        SQLITE_OPEN_NOMUTEX,
                                    nullptr) != SQLITE_OK)
                    throw Error(500, "database", "Cannot open " + std::string(name) + " database");
                sqlite3_busy_timeout(db, 5000);
                init(db);
                ready.set_value();
            } catch (...) {
                ready.set_exception(std::current_exception());
                if (db)
                    sqlite3_close(db);
                db = nullptr;
                return;
            }
            for (;;) {
                std::function<void()> task;
                {
                    std::unique_lock lock(mutex);
                    cv.wait(lock, [&] { return stopping || !queue.empty(); });
                    if (stopping && queue.empty())
                        break;
                    task = std::move(queue.front());
                    queue.pop_front();
                }
                task();
            }
            sqlite3_close(db);
            db = nullptr;
        });
        try {
            f.get();
        } catch (...) {
            worker.join();
            throw;
        }
    }
    ~Database() {
        {
            std::lock_guard lock(mutex);
            stopping = true;
        }
        cv.notify_one();
        if (worker.joinable())
            worker.join();
    }
    template <class F> auto run(F f) -> decltype(f()) {
        using R = decltype(f());
        auto task = std::make_shared<std::packaged_task<R()>>(
            [this, f = std::move(f)]() mutable -> R {
                const int before = db ? sqlite3_total_changes(db) : 0;
                struct Bump {
                    Database *self;
                    int before;
                    ~Bump() {
                        if (self->db && sqlite3_total_changes(self->db) != before)
                            self->change_version.fetch_add(1, std::memory_order_release);
                    }
                } bump{this, before};
                return f();
            });
        auto future = task->get_future();
        {
            std::lock_guard lock(mutex);
            if (stopping)
                throw Error(503, "database", "Store is shutting down");
            queue.emplace_back([task] { (*task)(); });
        }
        cv.notify_one();
        return future.get();
    }
    // Queues `f` without waiting. Work runs in submission order, so a later
    // run() observes it. `failed` runs on the database thread, or here when
    // the database is already closing.
    void post(std::function<void()> f, std::function<void()> failed) {
        auto report = [failed = std::move(failed)] {
            if (failed) try { failed(); } catch (...) {}
        };
        {
            std::lock_guard lock(mutex);
            if (!stopping) {
                queue.emplace_back([f = std::move(f), report] {
                    try { f(); } catch (...) { report(); }
                });
                cv.notify_one();
                return;
            }
        }
        report();
    }
};
int schema_version(sqlite3 *db) {
    Statement version(db, "PRAGMA user_version");
    return version.row() ? sqlite3_column_int(version.p, 0) : 0;
}
bool has_table(sqlite3 *db, const char *name) {
    Statement s(db, "SELECT 1 FROM main.sqlite_master WHERE type='table' AND name=?");
    s.text(1, name);
    return s.row();
}
// state.sqlite3 keeps the schema (version 1) that earlier releases accept.
// Versions 2 and 3 are the interim layout that also held request history;
// opening such a database moves that data into usage.sqlite3 and returns it to
// version 1, so later state schema changes must start at version 4.
void init_state(sqlite3 *db) {
    const auto version = schema_version(db);
    if (version > 3)
        throw Error(500, "database_version", "Database was created by a newer ais2api version");
    exec(db, "PRAGMA foreign_keys=ON;PRAGMA journal_mode=WAL;PRAGMA synchronous=NORMAL;CREATE TABLE IF "
             "NOT EXISTS accounts(id TEXT PRIMARY KEY,name TEXT,email "
             "TEXT,auth_user TEXT,state TEXT,disabled INTEGER DEFAULT 0,expired "
             "INTEGER DEFAULT 0);CREATE TABLE IF NOT EXISTS settings(k TEXT "
             "PRIMARY KEY,v TEXT);CREATE TABLE IF NOT EXISTS failures(account "
             "TEXT REFERENCES accounts(id) ON DELETE CASCADE,model TEXT,until "
             "INTEGER,count INTEGER,PRIMARY KEY(account,model));CREATE TABLE IF NOT EXISTS "
             "quota_counters(account TEXT REFERENCES accounts(id) ON DELETE CASCADE,"
             "model TEXT,count INTEGER NOT NULL,day INTEGER NOT NULL,cooldown_until INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(account,model));CREATE TABLE IF "
             "NOT EXISTS sticky(model TEXT PRIMARY KEY,account TEXT REFERENCES "
             "accounts(id) ON DELETE CASCADE);CREATE TABLE IF NOT EXISTS "
             "stats(account TEXT,model TEXT,ok INTEGER DEFAULT 0,failed INTEGER "
             "DEFAULT 0,usage TEXT DEFAULT '{}',PRIMARY "
             "KEY(account,model));CREATE TABLE IF NOT EXISTS keys(id TEXT "
             "PRIMARY KEY,name TEXT,hash TEXT UNIQUE,created INTEGER);CREATE TABLE IF NOT EXISTS "
             "managed_keys(id TEXT PRIMARY KEY,name TEXT,hash TEXT UNIQUE,created INTEGER);CREATE "
             "TABLE IF NOT EXISTS tools(principal TEXT,call_id TEXT,metadata "
             "TEXT,created INTEGER,touched INTEGER,PRIMARY "
             "KEY(principal,call_id));CREATE INDEX IF NOT EXISTS tools_lru ON "
             "tools(touched);CREATE INDEX IF NOT EXISTS tools_expiry ON "
             "tools(created);");
    bool quota_deadline = false;
    { Statement columns(db, "PRAGMA table_info(quota_counters)");
      while (columns.row()) if (columns.str(1) == "cooldown_until") quota_deadline = true; }
    if (!quota_deadline) exec(db, "ALTER TABLE quota_counters ADD COLUMN cooldown_until INTEGER NOT NULL DEFAULT 0");
    // `kind` records the Store::failure kind; `probed` marks an auth
    // cooldown whose single probe attempt was already admitted; `updated_at`
    // and `last_probe` pace temporary-cooldown probes.
    bool failure_kind = false, failure_probed = false, failure_updated_at = false, failure_last_probe = false;
    { Statement columns(db, "PRAGMA table_info(failures)");
      while (columns.row()) {
          const auto name = columns.str(1);
          failure_kind |= name == "kind";
          failure_probed |= name == "probed";
          failure_updated_at |= name == "updated_at";
          failure_last_probe |= name == "last_probe";
      } }
    if (!failure_kind) exec(db, "ALTER TABLE failures ADD COLUMN kind TEXT NOT NULL DEFAULT ''");
    if (!failure_probed) exec(db, "ALTER TABLE failures ADD COLUMN probed INTEGER NOT NULL DEFAULT 0");
    if (!failure_updated_at) exec(db, "ALTER TABLE failures ADD COLUMN updated_at INTEGER NOT NULL DEFAULT 0");
    if (!failure_last_probe) exec(db, "ALTER TABLE failures ADD COLUMN last_probe INTEGER NOT NULL DEFAULT 0");
    // Every account owns a permanent browser fingerprint; accounts
    // from older stores receive one the first time the store opens.
    exec(db, "CREATE TABLE IF NOT EXISTS fingerprints(account TEXT PRIMARY KEY REFERENCES "
             "accounts(id) ON DELETE CASCADE,seed INTEGER NOT NULL,timezone TEXT NOT NULL "
             "DEFAULT '',locale TEXT NOT NULL DEFAULT '');INSERT OR IGNORE INTO "
             "fingerprints(account,seed) SELECT id,10000+abs(random()%90000) FROM accounts");
    // The account's Firefox identity (JSON), generated on first use.
    bool firefox_identity = false;
    { Statement columns(db, "PRAGMA table_info(fingerprints)");
      while (columns.row()) firefox_identity |= columns.str(1) == "firefox"; }
    if (!firefox_identity) exec(db, "ALTER TABLE fingerprints ADD COLUMN firefox TEXT NOT NULL DEFAULT ''");
    // The account's browser backend; empty until adopt_backends() settles it.
    bool account_backend = false;
    { Statement columns(db, "PRAGMA table_info(fingerprints)");
      while (columns.row()) account_backend |= columns.str(1) == "backend"; }
    if (!account_backend) exec(db, "ALTER TABLE fingerprints ADD COLUMN backend TEXT NOT NULL DEFAULT ''");
    // The benefit tier each account's page last confirmed.
    exec(db, "CREATE TABLE IF NOT EXISTS account_tiers(account TEXT PRIMARY KEY REFERENCES "
             "accounts(id) ON DELETE CASCADE,tier TEXT NOT NULL,checked_at INTEGER NOT NULL)");
    // Daily quota estimate: use per account, model and Pacific quota day.
    exec(db, "CREATE TABLE IF NOT EXISTS daily_usage(account TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,"
             "model TEXT NOT NULL,day INTEGER NOT NULL,requests INTEGER NOT NULL DEFAULT 0,"
             "tokens INTEGER NOT NULL DEFAULT 0,exhausted INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(account,model,day))");
    exec(db, "CREATE TABLE IF NOT EXISTS account_backend_switches("
             "account_id TEXT PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE,"
             "backend TEXT NOT NULL,until INTEGER NOT NULL)");
    exec(db, "CREATE TABLE IF NOT EXISTS account_proxies("
             "account TEXT PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE,"
             "proxy_id TEXT NOT NULL,pinned INTEGER NOT NULL DEFAULT 0,updated_at INTEGER NOT NULL)");
    if (version <= 1)
        exec(db, "PRAGMA user_version=1");
}
fs::path secured(const fs::path &directory) {
    secure_directory(directory);
    return directory;
}
} // namespace
struct Store::Impl : Database {
    fs::path directory;
    std::size_t migrated_cloakbrowser = 0;
    bool tool_touch_initialized = false;
    std::int64_t tool_touch_seq = 0;
    std::atomic<std::size_t> tool_registry_limit{4096};
    std::map<std::pair<std::string, std::string>, std::int64_t> pending_tool_touches;
    std::int64_t next_tool_touch() {
        if (!tool_touch_initialized) {
            Statement s(db, "SELECT COALESCE(MAX(touched),0) FROM tools");
            s.row();
            tool_touch_seq = static_cast<std::int64_t>(sqlite3_column_int64(s.p, 0));
            tool_touch_initialized = true;
        }
        return ++tool_touch_seq;
    }
    void flush_tool_touches() {
        if (pending_tool_touches.empty()) return;
        Statement touch(db, "UPDATE tools SET touched=? WHERE principal=? AND call_id=?");
        for (const auto &[key, seq] : pending_tool_touches) {
            sqlite3_reset(touch.p);
            sqlite3_clear_bindings(touch.p);
            touch.integer(1, seq);
            touch.text(2, key.first);
            touch.text(3, key.second);
            touch.row();
        }
        pending_tool_touches.clear();
    }
    // Request history, price caches and discovered model catalogs. Kept apart
    // from accounts and credentials; see init_usage().
    std::unique_ptr<Database> usage;
    explicit Impl(const fs::path &directory, std::function<void(json::object)> log_sink = {})
        : Database(secured(directory) / "state.sqlite3", "state", init_state),
          directory(directory),
          usage(std::make_unique<Database>(directory / "usage.sqlite3", "usage", init_usage)) {
        migrated_cloakbrowser = run([&] {
            Statement migrate(db, "UPDATE fingerprints SET backend='auto' WHERE backend='cloakbrowser'");
            migrate.row();
            return static_cast<std::size_t>(sqlite3_changes(db));
        });
        if (migrated_cloakbrowser > 0) {
            json::object record{{"event", "backend_migrated"},
                                {"from", "cloakbrowser"},
                                {"to", "auto"},
                                {"count", migrated_cloakbrowser}};
            if (log_sink) log_sink(std::move(record));
            else console::emit_record(record);
        }
        if (run([&] { return has_table(db, "request_history"); })) {
            // Each step commits on its own and is safe to repeat after a crash;
            // the state tables are dropped only after the copy is complete.
            run([&] { import_legacy_usage(db, directory / "usage.sqlite3"); });
            usage->run([&] { correct_legacy_usage(usage->db); });
            run([&] { drop_legacy_usage(db); });
        }
        auto ids = run([&] {
            std::vector<std::string> result;
            Statement s(db, "SELECT id FROM accounts");
            while (s.row()) result.push_back(s.str(0));
            return result;
        });
        usage->run([&] { finish_usage_open(usage->db, ids); });
    }
    void put(const Account &a) {
        Statement s(db, "INSERT INTO accounts(id,name,email,auth_user,state,disabled) "
                        "VALUES(?,?,?,?,?,?) ON CONFLICT(id) DO UPDATE SET "
                        "name=excluded.name,email=excluded.email,auth_user=excluded."
                        "auth_user,state=excluded.state,disabled=excluded.disabled");
        s.text(1, a.id);
        s.text(2, a.name);
        s.text(3, a.email);
        s.text(4, a.auth_user);
        s.text(5, json::serialize(a.storage_state));
        s.integer(6, a.disabled);
        s.row();
        // New accounts get their permanent fingerprint; updates keep it.
        Statement fingerprint(db, "INSERT OR IGNORE INTO fingerprints(account,seed) VALUES(?,?)");
        fingerprint.text(1, a.id);
        fingerprint.integer(2, default_fingerprint_seed(a.id));
        fingerprint.row();
    }
};
Store::Store(const fs::path &d, std::function<void(json::object)> log_sink)
    : impl_(std::make_unique<Impl>(d, std::move(log_sink))) {}
Store::~Store() = default;
std::vector<Account> Store::accounts() {
    return impl_->run([&] {
        std::vector<Account> out;
        Statement s(impl_->db, "SELECT id,name,email,auth_user,state,disabled FROM "
                               "accounts ORDER BY rowid");
        while (s.row())
            out.push_back(decode(s));
        return out;
    });
}
std::vector<std::string> Store::enabled_account_ids() {
    return impl_->run([&] {
        std::vector<std::string> out;
        Statement s(impl_->db, "SELECT id FROM accounts WHERE disabled=0 AND expired=0 ORDER BY rowid");
        while (s.row())
            out.push_back(s.str(0));
        return out;
    });
}
Account Store::account(std::string_view id) {
    return impl_->run([&] {
        Statement s(impl_->db, "SELECT id,name,email,auth_user,state,disabled FROM "
                               "accounts WHERE id=?");
        s.text(1, id);
        if (!s.row())
            throw Error(404, "account_not_found", "Account not found");
        return decode(s);
    });
}
json::object Store::normalize_storage_state(const json::value &input, bool *raw_header, std::size_t max_cookies) {
    return state(input, raw_header, max_cookies);
}
json::array Store::merge_verified_accounts(const std::vector<Account> &input) {
    auto parsed = input;
    for (auto &a : parsed) {
        if (a.email.empty() || a.email.size() > 320 || a.id.empty() ||
            a.email.find_first_of(" \t\r\n") != std::string::npos ||
            a.auth_user.empty() || a.auth_user.size() > 10 ||
            a.auth_user.find_first_not_of("0123456789") != std::string::npos)
            throw Error(400, "invalid_account", "Verified account identity required");
        a.storage_state = state(a.storage_state);
        a.disabled = false;
    }
    return impl_->run([&] {
        json::array out;
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            for (auto a : parsed) {
                Statement existing(impl_->db, "SELECT id,name FROM accounts WHERE email=? COLLATE NOCASE ORDER BY rowid LIMIT 1");
                existing.text(1, a.email);
                if (existing.row()) {
                    a.id = existing.str(0);
                    a.name = existing.str(1);
                } else {
                    // Candidate IDs must never overwrite an unrelated stored identity.
                    Statement collision(impl_->db, "SELECT 1 FROM accounts WHERE id=?");
                    collision.text(1, a.id);
                    if (collision.row())
                        a.id = "acc_" + random_hex(16);
                }
                impl_->put(a);
                Statement reset(impl_->db, "UPDATE accounts SET expired=0 WHERE id=?");
                reset.text(1, a.id); reset.row();
                // Credential replacement unlocks auth and terms gates while preserving quota windows and counters.
                Statement failures(impl_->db, "DELETE FROM failures WHERE account=? AND (model<>'*' OR kind IN ('auth','terms_required'))");
                failures.text(1, a.id); failures.row();
                Statement quota(impl_->db, "INSERT INTO failures(account,model,until,count) "
                                          "SELECT account,model,cooldown_until,0 FROM quota_counters "
                                          "WHERE account=? AND cooldown_until>? ON CONFLICT(account,model) "
                                          "DO UPDATE SET until=MAX(failures.until,excluded.until)");
                quota.text(1, a.id); quota.integer(2, unix_seconds()); quota.row();
                out.push_back(summary(a));
            }
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
        return out;
    });
}
void Store::put_account(const Account &a) {
    auto copy = a;
    if (copy.id.empty())
        throw Error(400, "invalid_account", "Account ID required");
    copy.storage_state = state(copy.storage_state);
    impl_->run([&] { impl_->put(copy); });
}
json::array Store::import_vault_accounts(const std::vector<VaultAccountRecord> &input,
                                         const Config &config) {
    std::vector<VaultAccountRecord> records = input;
    for (auto &rec : records) {
        if (rec.account.id.empty())
            throw Error(400, "invalid_vault_payload", "Vault account entry missing id");
        rec.account.storage_state = state(rec.account.storage_state);
        if (rec.seed && (*rec.seed < 10000 || *rec.seed > 99999))
            throw Error(400, "invalid_vault_payload", "Vault fingerprint seed must be in 10000..99999");
        if (rec.timezone && !rec.timezone->empty() && !valid_timezone(*rec.timezone))
            throw Error(400, "invalid_timezone", "Timezone must be an IANA name such as Asia/Shanghai");
        if (rec.locale && !rec.locale->empty() && !valid_locale(*rec.locale))
            throw Error(400, "invalid_locale", "Locale must be a language tag such as zh-CN");
        if (rec.backend && !rec.backend->empty()) {
            if (!valid_account_backend(*rec.backend))
                throw Error(400, "invalid_vault_payload", "Invalid vault account backend");
            if (*rec.backend == "spidermonkey" && !spidermonkey_available())
                *rec.backend = "auto";
        }
        if (!rec.benefit_tier.empty() && !known_tier(rec.benefit_tier))
            throw Error(400, "invalid_vault_payload", "Invalid vault benefit_tier");
        if (rec.proxy_id && !rec.proxy_id->empty() && !valid_account_proxy_id(*rec.proxy_id))
            throw Error(400, "invalid_vault_payload", "Invalid vault account proxy_id");
        if (rec.firefox_identity) {
            const auto *id_seed = rec.firefox_identity->if_contains("seed");
            if (!id_seed || !(id_seed->is_int64() || id_seed->is_uint64()))
                throw Error(400, "invalid_vault_payload", "Vault firefox_identity missing integer seed");
            const std::int64_t seed_num = id_seed->is_int64()
                ? id_seed->as_int64()
                : static_cast<std::int64_t>(std::min<std::uint64_t>(
                      id_seed->as_uint64(),
                      static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max())));
            if (seed_num < 10000 || seed_num > 99999)
                throw Error(400, "invalid_vault_payload", "Vault firefox_identity seed must be in 10000..99999");
        }
    }

    const std::string fallback_backend(adopted_backend(config.default_account_backend));
    return impl_->run([&] {
        json::array summaries;
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            const auto now = unix_seconds();
            for (const auto &rec : records) {
                impl_->put(rec.account);
                auto fp = read_fingerprint(impl_->db, rec.account.id);
                if (rec.seed && *rec.seed != fp.seed) {
                    Statement s(impl_->db, "UPDATE fingerprints SET seed=?,firefox='' WHERE account=?");
                    s.integer(1, *rec.seed);
                    s.text(2, rec.account.id);
                    s.row();
                    fp.seed = *rec.seed;
                }
                if (rec.timezone || rec.locale) {
                    if (rec.timezone) fp.timezone = *rec.timezone;
                    if (rec.locale) fp.locale = *rec.locale;
                    Statement s(impl_->db, "UPDATE fingerprints SET timezone=?,locale=? WHERE account=?");
                    s.text(1, fp.timezone);
                    s.text(2, fp.locale);
                    s.text(3, rec.account.id);
                    s.row();
                }
                if (rec.backend && !rec.backend->empty()) {
                    Statement s(impl_->db, "UPDATE fingerprints SET backend=? WHERE account=?");
                    s.text(1, *rec.backend);
                    s.text(2, rec.account.id);
                    s.row();
                    Statement switched(impl_->db, "DELETE FROM account_backend_switches WHERE account_id=?");
                    switched.text(1, rec.account.id);
                    switched.row();
                }
                if (!rec.benefit_tier.empty()) {
                    Statement s(impl_->db,
                                "INSERT INTO account_tiers(account,tier,checked_at) "
                                "SELECT id,?,? FROM accounts WHERE id=? "
                                "ON CONFLICT(account) DO UPDATE SET tier=excluded.tier,checked_at=excluded.checked_at");
                    s.text(1, rec.benefit_tier);
                    s.integer(2, now);
                    s.text(3, rec.account.id);
                    s.row();
                }
                if (rec.firefox_identity) {
                    const auto *id_seed = rec.firefox_identity->if_contains("seed");
                    const std::int64_t seed_num = id_seed->is_int64()
                        ? id_seed->as_int64()
                        : static_cast<std::int64_t>(id_seed->as_uint64());
                    Statement s(impl_->db, "UPDATE fingerprints SET firefox=? WHERE account=? AND seed=?");
                    s.text(1, json::serialize(*rec.firefox_identity));
                    s.text(2, rec.account.id);
                    s.integer(3, seed_num);
                    s.row();
                }
                if (rec.proxy_id && !rec.proxy_id->empty()) {
                    Statement s(impl_->db,
                                "INSERT INTO account_proxies(account,proxy_id,pinned,updated_at) "
                                "VALUES(?,?,1,?) ON CONFLICT(account) DO UPDATE SET "
                                "proxy_id=excluded.proxy_id,pinned=1,updated_at=excluded.updated_at");
                    s.text(1, rec.account.id);
                    s.text(2, *rec.proxy_id);
                    s.integer(3, now);
                    s.row();
                }
            }
            {
                Statement adopt(impl_->db, "UPDATE fingerprints SET backend=? WHERE backend=''");
                adopt.text(1, fallback_backend);
                adopt.row();
            }
            for (const auto &rec : records) {
                const auto final_fp = read_fingerprint(impl_->db, rec.account.id);
                const std::string final_backend =
                    final_fp.backend.empty() ? fallback_backend : final_fp.backend;
                std::string tier;
                {
                    Statement ts(impl_->db, "SELECT tier FROM account_tiers WHERE account=?");
                    ts.text(1, rec.account.id);
                    if (ts.row()) tier = ts.str(0);
                }
                summaries.push_back(json::object{
                    {"id", rec.account.id},
                    {"name", rec.account.name},
                    {"email", rec.account.email},
                    {"auth_user", rec.account.auth_user},
                    {"disabled", rec.account.disabled},
                    {"benefit_tier", std::move(tier)},
                    {"backend", final_backend},
                    {"effective_backend", effective_backend(final_backend, config.default_account_backend)}});
            }
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
        return summaries;
    });
}
std::optional<json::object> Store::refresh_cookies(std::string_view id, const json::object &expected,
                                                   const json::array &cookies) {
    auto next = expected;
    next["cookies"] = cookies;
    next = state(next);
    return impl_->run([&]() -> std::optional<json::object> {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            Statement current(impl_->db, "SELECT state FROM accounts WHERE id=?");
            current.text(1, id);
            // A concurrent import or deletion wins over a browser write-back.
            if (!current.row() || json::parse(current.str(0)) != json::value(expected) ||
                json::value(next) == json::value(expected)) {
                exec(impl_->db, "ROLLBACK");
                return std::nullopt;
            }
            Statement update(impl_->db, "UPDATE accounts SET state=? WHERE id=?");
            update.text(1, json::serialize(next));
            update.text(2, id);
            update.row();
            exec(impl_->db, "COMMIT");
            return next;
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
void Store::update_email(std::string_view id, std::string_view email) {
    if (email.size() > 320) throw Error(400, "invalid_account", "Email is too long");
    impl_->run([&] {
        Statement s(impl_->db, "UPDATE accounts SET email=? WHERE id=?");
        s.text(1, email); s.text(2, id); s.row();
        if (!sqlite3_changes(impl_->db)) throw Error(404, "account_not_found", "Account not found");
    });
}
void Store::update_account_metadata(std::string_view id, const json::object& patch) {
    for (const auto& item : patch) {
        if (item.key() == "name") {
            if (!item.value().is_string() || item.value().as_string().empty() || item.value().as_string().size() > 200)
                throw Error(400, "invalid_account", "Name must contain 1 to 200 bytes");
        } else if (item.key() == "disabled") {
            if (!item.value().is_bool()) throw Error(400, "invalid_account", "Disabled must be boolean");
        } else if (item.key() == "proxy_id") {
            if (!item.value().is_string() ||
                !valid_account_proxy_id(std::string_view(item.value().as_string().data(),
                                                         item.value().as_string().size())))
                throw Error(400, "invalid_account", "Invalid account proxy_id");
        } else throw Error(400, "invalid_account", "Unknown account metadata field");
    }
    impl_->run([&] {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            auto name = patch.if_contains("name");
            auto disabled = patch.if_contains("disabled");
            auto proxy_id = patch.if_contains("proxy_id");
            if (name || disabled) {
                Statement s(impl_->db,
                            "UPDATE accounts SET name=CASE WHEN ? THEN ? ELSE name END,"
                            "disabled=CASE WHEN ? THEN ? ELSE disabled END WHERE id=?");
                s.integer(1, name != nullptr);
                s.text(2, name ? std::string_view(name->as_string()) : std::string_view{});
                s.integer(3, disabled != nullptr);
                s.integer(4, disabled && disabled->as_bool());
                s.text(5, id);
                s.row();
                if (!sqlite3_changes(impl_->db))
                    throw Error(404, "account_not_found", "Account not found");
            } else {
                Statement exists(impl_->db, "SELECT 1 FROM accounts WHERE id=?");
                exists.text(1, id);
                if (!exists.row())
                    throw Error(404, "account_not_found", "Account not found");
            }
            if (proxy_id) {
                const std::string_view value(proxy_id->as_string().data(),
                                             proxy_id->as_string().size());
                if (value.empty()) {
                    Statement del(impl_->db, "DELETE FROM account_proxies WHERE account=?");
                    del.text(1, id);
                    del.row();
                } else {
                    Statement upsert(impl_->db,
                                     "INSERT INTO account_proxies(account,proxy_id,pinned,updated_at) "
                                     "VALUES(?,?,1,?) ON CONFLICT(account) DO UPDATE SET "
                                     "proxy_id=excluded.proxy_id,pinned=1,updated_at=excluded.updated_at");
                    upsert.text(1, id);
                    upsert.text(2, value);
                    upsert.integer(3, unix_seconds());
                    upsert.row();
                }
            }
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
json::array Store::import_accounts(const json::value &input, std::string name) {
    json::value v = input;
    if (v.is_string()) {
        v = json::string(import_text(std::string(v.as_string())));
        try {
            v = json::parse(v.as_string());
        } catch (...) {
        }
    }
    json::array entries;
    if (v.is_object() &&
        (v.as_object().if_contains("accounts") || v.as_object().if_contains("profiles"))) {
        auto &o = v.as_object();
        auto p = o.if_contains("accounts");
        if (!p)
            p = o.if_contains("profiles");
        if (!p->is_array())
            throw Error(400, "invalid_credentials", "Bundle must contain account array");
        entries = p->as_array();
    } else if (v.is_array() && !v.as_array().empty() && v.as_array()[0].is_object() &&
               (v.as_array()[0].as_object().if_contains("cookies") ||
                v.as_array()[0].as_object().if_contains("storage_state")))
        entries = v.as_array();
    else
        entries.push_back(v);
    std::vector<Account> parsed;
    for (auto &entry : entries) {
        Account a;
        a.id = "acc_" + random_hex(8);
        a.name = name.empty() ? "Imported account" : name;
        if (entry.is_object()) {
            auto &o = entry.as_object();
            a.name = string_or(o, "name", a.name);
            a.email = string_or(o, "email");
            a.auth_user = string_or(o, "auth_user", "0");
            if (auto p = o.if_contains("storage_state"))
                a.storage_state = state(*p);
            else
                a.storage_state = state(entry);
        } else
            a.storage_state = state(entry);
        if (a.auth_user.empty() || a.auth_user.size() > 10 ||
            a.auth_user.find_first_not_of("0123456789") != std::string::npos)
            throw Error(400, "invalid_credentials", "auth_user must be a decimal account index");
        parsed.push_back(std::move(a));
    }
    if (parsed.empty())
        throw Error(400, "invalid_credentials", "No accounts supplied");
    return impl_->run([&] {
        json::array out;
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            for (auto &a : parsed) {
                impl_->put(a);
                out.push_back(summary(a));
            }
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
        return out;
    });
}
void Store::remove_account(std::string_view id) {
    // The catalog goes first: a leftover one could be shown for a later
    // account with the same id. Opening the store also removes orphans.
    impl_->usage->run([&] {
        Statement s(impl_->usage->db, "DELETE FROM model_catalog WHERE account=?");
        s.text(1, id);
        s.row();
    });
    impl_->run([&] {
        Statement s(impl_->db, "DELETE FROM accounts WHERE id=?");
        s.text(1, id);
        s.row();
    });
}
void Store::select_account(std::string_view id) {
    impl_->run([&] {
        Statement exists(impl_->db, "SELECT 1 FROM accounts WHERE id=?");
        exists.text(1, id);
        if (!exists.row())
            throw Error(404, "account_not_found", "Account not found");
        // An explicit choice also becomes the current account immediately.
        Statement s(impl_->db, "INSERT INTO settings(k,v) VALUES('selected',?1),('current',?1) ON "
                               "CONFLICT(k) DO UPDATE SET v=excluded.v");
        s.text(1, id);
        s.row();
        exec(impl_->db, "DELETE FROM sticky");
    });
}
void Store::reset_account(std::string_view id) {
    impl_->run([&] {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            Statement a(impl_->db, "UPDATE accounts SET expired=0,disabled=0 WHERE id=?");
            a.text(1, id);
            a.row();
            Statement f(impl_->db, "DELETE FROM failures WHERE account=?");
            f.text(1, id);
            f.row();
            Statement quota(impl_->db, "DELETE FROM quota_counters WHERE account=?");
            quota.text(1, id); quota.row();
            Statement daily(impl_->db, "DELETE FROM daily_usage WHERE account=?");
            daily.text(1, id); daily.row();
            Statement switched(impl_->db, "DELETE FROM account_backend_switches WHERE account_id=?");
            switched.text(1, id); switched.row();
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
std::optional<Account> Store::choose(std::string_view model, const std::vector<std::string> &excluded,
                                     bool auth_probe, const TierPolicy *policy,
                                     const CooldownConfig &cooldown, std::string *probed_kind) {
    if (probed_kind)
        probed_kind->clear();
    return impl_->run([&]() -> std::optional<Account> {
        const auto now = unix_seconds();
        // Accounts whose daily allowance for the model is spent come last.
        // Otherwise stay on the account that last completed a generation (the
        // browser's resident session) while it can serve the model; switching
        // rebuilds the page and may restart the browser for another
        // fingerprint. Then the preferred account. With a tier policy, lower
        // tiers come next, keeping higher tiers' allowance for the models only
        // they can use; then the account that last served the model, then
        // import order. A policy also leaves out accounts whose known tier
        // cannot use the model.
        struct Candidate {
            Account account;
            bool exhausted, current, selected, sticky;
            int rank;
        };
        auto pick = [&](std::string_view filter) -> std::optional<Account> {
            Statement s(impl_->db,
                        ("SELECT a.id,a.name,a.email,a.auth_user,a.state,a.disabled,"
                         "a.id=(SELECT v FROM settings WHERE k='current'),a.id=(SELECT v FROM settings WHERE k='selected'),"
                         "a.id=(SELECT account FROM sticky WHERE lower(model)=lower(?3)),"
                         "COALESCE((SELECT tier FROM account_tiers t WHERE t.account=a.id),''),"
                         "COALESCE(u.requests,0),COALESCE(u.tokens,0),COALESCE(u.exhausted,0) FROM accounts a "
                         "LEFT JOIN daily_usage u ON u.account=a.id AND u.model=lower(?3) AND u.day=?4 WHERE " +
                         std::string(filter) + " ORDER BY a.rowid")
                            .c_str());
            s.text(1, model);
            s.integer(2, now);
            s.text(3, model);
            s.integer(4, browser_detail::pacific_quota_day(now));
            std::vector<Candidate> candidates;
            while (s.row()) {
                auto a = decode(s);
                if (std::find(excluded.begin(), excluded.end(), a.id) != excluded.end())
                    continue;
                const auto tier = s.str(9);
                if (policy && policy->excludes(model, tier))
                    continue;
                const bool exhausted =
                    sqlite3_column_int(s.p, 12) != 0 ||
                    (policy && policy->exhausted(model, tier, sqlite3_column_int64(s.p, 10), sqlite3_column_int64(s.p, 11)));
                candidates.push_back({std::move(a), exhausted, sqlite3_column_int(s.p, 6) != 0,
                                      sqlite3_column_int(s.p, 7) != 0, sqlite3_column_int(s.p, 8) != 0,
                                      policy ? tier_rank(tier) : 0});
            }
            // The first of the best keeps import order among equals.
            const auto key = [](const Candidate &c) {
                return std::tuple(c.exhausted, !c.current, !c.selected, c.rank, !c.sticky);
            };
            const auto best = std::min_element(candidates.begin(), candidates.end(),
                                               [&](const Candidate &x, const Candidate &y) { return key(x) < key(y); });
            if (best == candidates.end()) return {};
            return std::move(best->account);
        };
        if (!cooldown.enabled) {
            return pick("a.disabled=0 AND a.expired=0");
        }
        if (auto a = pick("a.disabled=0 AND a.expired=0 AND NOT EXISTS(SELECT 1 FROM failures f WHERE f.account=a.id AND "
                          "(lower(f.model)=lower(?1) OR f.model='*') AND f.until>?2)"))
            return a;
        if (!auth_probe) return {};
        // Every account is cooling down. An auth cooldown alone may be stale
        // (the session problem resolved itself), so admit one account blocked
        // only by it for a single attempt per cooldown.
        if (auto a = pick("a.disabled=0 AND a.expired=0 AND EXISTS(SELECT 1 FROM failures f WHERE f.account=a.id AND "
                          "f.model='*' AND f.kind='auth' AND f.probed=0 AND f.until>?2) AND NOT EXISTS(SELECT 1 FROM failures f "
                          "WHERE f.account=a.id AND (lower(f.model)=lower(?1) OR f.model='*') AND f.until>?2 AND NOT "
                          "(f.model='*' AND f.kind='auth' AND f.probed=0))")) {
            Statement probed(impl_->db, "UPDATE failures SET probed=1 WHERE account=? AND model='*' AND kind='auth'");
            probed.text(1, a->id);
            probed.row();
            if (probed_kind)
                *probed_kind = "auth";
            return a;
        }
        if (cooldown.probe_interval_seconds == 0) return {};
        // Controlled temporary-cooldown probe: admit one account blocked only by
        // a temporary model cooldown whose probe interval has elapsed, preferring
        // the soonest-expiring cooldown. Daily quota, terms, permanent permission,
        // expiry and disabled states are never bypassed.
        Statement probe_stmt(
            impl_->db,
            "SELECT a.id,a.name,a.email,a.auth_user,a.state,a.disabled,"
            "COALESCE((SELECT tier FROM account_tiers t WHERE t.account=a.id),''),"
            "f.kind,f.until "
            "FROM accounts a "
            "JOIN failures f ON f.account=a.id AND lower(f.model)=lower(?1) AND f.until>?2 "
            "WHERE a.disabled=0 AND a.expired=0 "
            "AND f.kind IN ('rate_limit_model','rate_limit_minute','permission_temporary') "
            "AND (?2 - MAX(f.updated_at, f.last_probe)) >= ?3 "
            "AND NOT EXISTS(SELECT 1 FROM failures g WHERE g.account=a.id AND g.model='*' AND g.until>?2) "
            "AND NOT EXISTS(SELECT 1 FROM failures b WHERE b.account=a.id AND lower(b.model)=lower(?1) AND b.until>?2 "
            "  AND b.kind NOT IN ('rate_limit_model','rate_limit_minute','permission_temporary')) "
            "ORDER BY f.until ASC, a.rowid ASC");
        probe_stmt.text(1, model);
        probe_stmt.integer(2, now);
        probe_stmt.integer(3, static_cast<std::int64_t>(cooldown.probe_interval_seconds));
        while (probe_stmt.row()) {
            auto a = decode(probe_stmt);
            if (std::find(excluded.begin(), excluded.end(), a.id) != excluded.end())
                continue;
            const auto tier = probe_stmt.str(6);
            if (policy && policy->excludes(model, tier))
                continue;
            const auto kind = probe_stmt.str(7);
            Statement mark(impl_->db,
                           "UPDATE failures SET last_probe=?1 WHERE account=?2 AND lower(model)=lower(?3) AND until>?1");
            mark.integer(1, now);
            mark.text(2, a.id);
            mark.text(3, model);
            mark.row();
            if (probed_kind)
                *probed_kind = kind;
            return a;
        }
        return {};
    });
}
bool Store::tier_blocked(std::string_view model, const TierPolicy &policy) {
    return impl_->run([&] {
        Statement s(impl_->db, "SELECT COALESCE(t.tier,'') FROM accounts a LEFT JOIN account_tiers t ON t.account=a.id "
                               "WHERE a.disabled=0 AND a.expired=0");
        bool any = false;
        while (s.row()) {
            any = true;
            if (!policy.excludes(model, s.str(0))) return false;
        }
        return any;
    });
}
ModelCatalog Store::model_catalog() {
    const auto accounts = impl_->run([&] {
        std::set<std::string, std::less<>> ids;
        Statement row(impl_->db, "SELECT id FROM accounts");
        while (row.row()) ids.insert(row.str(0));
        return ids;
    });
    return impl_->usage->run([&] {
        ModelCatalog result;
        // Account removal deletes its catalog first; skipping unknown accounts
        // only matters if a removal was interrupted between the databases.
        Statement row(impl_->usage->db, "SELECT account,models,saved_at FROM model_catalog "
                                        "ORDER BY saved_at DESC,rowid DESC");
        while (row.row()) {
            auto account = row.str(0);
            if (!accounts.contains(account)) continue;
            result.account_id = std::move(account);
            result.models = json::parse(row.str(1)).as_array();
            result.saved_at = sqlite3_column_int64(row.p, 2);
            break;
        }
        return result;
    });
}
bool Store::has_model_catalog(std::string_view account_id) {
    return impl_->usage->run([&] {
        Statement row(impl_->usage->db, "SELECT 1 FROM model_catalog WHERE account=?");
        row.text(1, account_id);
        return row.row();
    });
}
ModelCatalog Store::save_models(std::string_view account_id, json::array models) {
    auto values = discovered_models(std::move(models));
    const bool exists = impl_->run([&] {
        Statement s(impl_->db, "SELECT 1 FROM accounts WHERE id=?");
        s.text(1, account_id);
        return s.row();
    });
    if (!exists)
        throw Error(404, "account_not_found", "Account not found");
    return impl_->usage->run([&] {
        const auto saved_at = unix_seconds();
        // One statement replaces the entire snapshot in an implicit transaction.
        // REPLACE inserts a new row, so the rowid orders saves within a second.
        Statement save(impl_->usage->db, "INSERT OR REPLACE INTO model_catalog(account,models,saved_at) VALUES(?,?,?)");
        save.text(1, account_id);
        save.text(2, json::serialize(values));
        save.integer(3, saved_at);
        save.row();
        return ModelCatalog{std::string(account_id), std::move(values), saved_at};
    });
}
json::object Store::rotation_status(const std::optional<Config> &config) {
    auto result = impl_->run([&] {
        json::object out{{"preferred_account_id", nullptr}, {"next_account_id", nullptr}};
        Statement selected(impl_->db, "SELECT a.id FROM accounts a JOIN settings s ON s.v=a.id WHERE s.k='selected'");
        if (selected.row()) out["preferred_account_id"] = selected.str(0);
        const bool respect_cooldown = !config || config->cooldown.enabled;
        Statement next(
            impl_->db,
            respect_cooldown
                ? "SELECT a.id FROM accounts a WHERE a.disabled=0 AND a.expired=0 AND NOT EXISTS(SELECT 1 FROM failures f WHERE f.account=a.id AND f.model='*' AND f.until>?) ORDER BY (a.id=(SELECT v FROM settings WHERE k='current')) DESC,(a.id=(SELECT v FROM settings WHERE k='selected')) DESC,a.rowid LIMIT 1"
                : "SELECT a.id FROM accounts a WHERE a.disabled=0 AND a.expired=0 ORDER BY (a.id=(SELECT v FROM settings WHERE k='current')) DESC,(a.id=(SELECT v FROM settings WHERE k='selected')) DESC,a.rowid LIMIT 1");
        if (respect_cooldown) next.integer(1, unix_seconds());
        if (next.row()) out["next_account_id"] = next.str(0);
        return out;
    });
    result["accounts"] = account_status(config);
    return result;
}
std::string Store::rotate_account(bool respect_cooldown) {
    return impl_->run([&] {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            Statement next(
                impl_->db,
                respect_cooldown
                    ? "SELECT a.id FROM accounts a WHERE a.disabled=0 AND a.expired=0 AND NOT EXISTS(SELECT 1 FROM failures f WHERE f.account=a.id AND f.model='*' AND f.until>?) ORDER BY (a.rowid<=COALESCE((SELECT p.rowid FROM accounts p JOIN settings s ON s.v=p.id WHERE s.k='selected'),0)),a.rowid LIMIT 1"
                    : "SELECT a.id FROM accounts a WHERE a.disabled=0 AND a.expired=0 ORDER BY (a.rowid<=COALESCE((SELECT p.rowid FROM accounts p JOIN settings s ON s.v=p.id WHERE s.k='selected'),0)),a.rowid LIMIT 1");
            if (respect_cooldown) next.integer(1, unix_seconds());
            if (!next.row()) throw Error(503, "no_available_account", "No globally available account");
            auto id = next.str(0);
            Statement selected(impl_->db, "INSERT INTO settings(k,v) VALUES('selected',?1),('current',?1) ON CONFLICT(k) DO UPDATE SET v=excluded.v");
            selected.text(1, id);
            selected.row();
            exec(impl_->db, "DELETE FROM sticky");
            exec(impl_->db, "COMMIT");
            return id;
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
void Store::clear_cooldown(std::string_view id, std::string_view model) {
    impl_->run([&] {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            Statement exists(impl_->db, "SELECT 1 FROM accounts WHERE id=?");
            exists.text(1, id);
            if (!exists.row()) throw Error(404, "account_not_found", "Account not found");
            Statement clear(impl_->db, model.empty() ? "DELETE FROM failures WHERE account=?" : "DELETE FROM failures WHERE account=? AND lower(model)=lower(?)");
            clear.text(1, id);
            if (!model.empty()) clear.text(2, model);
            clear.row();
            Statement quota(impl_->db, model.empty() ? "DELETE FROM quota_counters WHERE account=?" : "DELETE FROM quota_counters WHERE account=? AND lower(model)=lower(?)");
            quota.text(1, id);
            if (!model.empty()) quota.text(2, model);
            quota.row();
            Statement switched(impl_->db, "DELETE FROM account_backend_switches WHERE account_id=?");
            switched.text(1, id);
            switched.row();
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
void Store::reset_stats() {
    auto &usage = *impl_->usage;
    usage.run([&] {
        exec(usage.db, "BEGIN IMMEDIATE");
        try {
            Statement active(usage.db, "SELECT 1 FROM request_history WHERE terminal=0 LIMIT 1");
            if (active.row()) throw Error(409, "requests_active", "Wait for active requests before resetting statistics");
            exec(usage.db, "DELETE FROM request_history;DELETE FROM request_totals;DELETE FROM backend_events;"
                           "UPDATE meta SET v=CAST(unixepoch()*1000 AS TEXT) WHERE k IN ('usage_since','usage_detail_since');COMMIT");
        } catch (...) { exec(usage.db, "ROLLBACK"); throw; }
    });
    impl_->run([&] { exec(impl_->db, "DELETE FROM stats"); });
}
void Store::record_backend_event(std::string_view backend, std::string_view event) {
    auto &usage = *impl_->usage;
    usage.run([&] {
        const auto now = unix_seconds();
        Statement s(usage.db, "INSERT INTO backend_events(day,backend,event,count,last_at) VALUES(?,?,?,1,?) "
                              "ON CONFLICT(day,backend,event) DO UPDATE SET count=count+1,last_at=excluded.last_at");
        s.integer(1, now / 86400);
        s.text(2, backend);
        s.text(3, event);
        s.integer(4, now);
        s.row();
    });
}
json::object Store::backend_events() {
    auto &usage = *impl_->usage;
    return usage.run([&] {
        const auto today = unix_seconds() / 86400;
        json::object backends;
        Statement s(usage.db, "SELECT backend,event,SUM(count),SUM(CASE WHEN day>=? THEN count ELSE 0 END),"
                              "SUM(CASE WHEN day=? THEN count ELSE 0 END),MAX(last_at) FROM backend_events "
                              "GROUP BY backend,event ORDER BY backend,event");
        s.integer(1, today - 6);
        s.integer(2, today);
        while (s.row()) {
            auto &events = backends[s.str(0)];
            if (!events.is_object()) events = json::object{};
            events.as_object()[s.str(1)] = json::object{
                {"total", sqlite3_column_int64(s.p, 2)}, {"last_7_days", sqlite3_column_int64(s.p, 3)},
                {"today", sqlite3_column_int64(s.p, 4)}, {"last_at", sqlite3_column_int64(s.p, 5)}};
        }
        // usage_since is stored in milliseconds; report Unix seconds like last_at.
        Statement since(usage.db, "SELECT CAST(v AS INTEGER) FROM meta WHERE k='usage_since'");
        return json::object{{"since", since.row() ? sqlite3_column_int64(since.p, 0) / 1000 : 0},
                            {"backends", std::move(backends)}};
    });
}
unsigned Store::failure(std::string_view id, std::string_view model, std::string_view kind,
                        unsigned retry, std::int64_t until_at, const CooldownConfig &policy) {
    return impl_->run([&]() -> unsigned {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            unsigned applied = 0;
            if (kind == "login" || kind == "expired" || kind == "login_expired" ||
                kind == "authentication") {
                Statement s(impl_->db, "UPDATE accounts SET expired=1 WHERE id=?");
                s.text(1, id);
                s.row();
            } else if (policy.enabled) {
                // Authentication trouble and pending AI Studio terms affect
                // every model of the account.
                std::string m = (kind == "429" || kind == "rate_limit" || kind == "auth" || kind == "terms_required")
                    ? "*" : std::string(model);
                Statement prior(impl_->db,
                                "SELECT count,until,kind FROM failures WHERE account=? AND model=?");
                prior.text(1, id);
                prior.text(2, m);
                const bool has_prior = prior.row();
                int count = has_prior ? sqlite3_column_int(prior.p, 0) : 0;
                const std::int64_t prior_until = has_prior ? sqlite3_column_int64(prior.p, 1) : 0;
                const std::string prior_kind = has_prior ? prior.str(2) : std::string{};
                const bool is_minute = kind == "rate_limit_minute";
                const bool is_model = kind == "rate_limit_model";
                const bool is_day = kind == "rate_limit_day";
                const bool is_perm_temp = kind == "permission_temporary";
                const bool is_auth = kind == "auth";
                const bool is_terms = kind == "terms_required";
                const bool is_perm_forever = kind == "permission" || kind == "403";
                const auto current_time = unix_seconds();
                const auto day = browser_detail::pacific_quota_day(current_time);
                unsigned base_delay = 0;
                int next_count = count;
                int quota_count = 0;
                std::int64_t quota_deadline = 0;
                bool skip_cooldown = false;
                if (is_day) {
                    if (policy.rate_limit_day_seconds == 0) {
                        skip_cooldown = true;
                    } else {
                        Statement prior_quota(impl_->db,
                                              "SELECT count,day,cooldown_until FROM quota_counters WHERE account=? AND model=?");
                        prior_quota.text(1, id);
                        prior_quota.text(2, m);
                        if (prior_quota.row()) {
                            quota_deadline = sqlite3_column_int64(prior_quota.p, 2);
                            if (sqlite3_column_int64(prior_quota.p, 1) == day)
                                quota_count = sqlite3_column_int(prior_quota.p, 0);
                        }
                        quota_count = std::min(quota_count, 4) + 1;
                        const unsigned mult = quota_count <= 2 ? 1u : quota_count <= 4 ? 5u : 10u;
                        base_delay = static_cast<unsigned>(std::min<std::uint64_t>(
                            86400, static_cast<std::uint64_t>(policy.rate_limit_day_seconds) * mult));
                        next_count = count;
                    }
                } else if (is_model) {
                    if (policy.rate_limit_model_seconds == 0) {
                        skip_cooldown = true;
                    } else {
                        if (!has_prior || prior_kind != "rate_limit_model" ||
                            (prior_until > 0 && prior_until < INT64_MAX && current_time - prior_until > 600))
                            count = 0;
                        const unsigned mult = 1u << std::clamp(count, 0, 2);
                        base_delay = static_cast<unsigned>(std::min<std::uint64_t>(
                            86400, static_cast<std::uint64_t>(policy.rate_limit_model_seconds) * mult));
                        next_count = std::min(count, 1000000) + 1;
                    }
                } else if (is_minute) {
                    if (policy.rate_limit_minute_seconds == 0) {
                        skip_cooldown = true;
                    } else {
                        base_delay = policy.rate_limit_minute_seconds;
                        next_count = count;
                    }
                } else if (is_perm_temp) {
                    if (policy.permission_seconds == 0) {
                        skip_cooldown = true;
                    } else {
                        base_delay = policy.permission_seconds;
                        next_count = std::min(count, 1000000) + 1;
                    }
                } else if (is_auth) {
                    if (policy.auth_seconds == 0) {
                        skip_cooldown = true;
                    } else {
                        base_delay = policy.auth_seconds;
                        next_count = std::min(count, 1000000) + 1;
                    }
                } else if (is_terms) {
                    if (policy.terms_seconds == 0) {
                        skip_cooldown = true;
                    } else {
                        // Only the account's owner can accept the terms; retrying
                        // sooner just reopens the dialog.
                        base_delay = policy.terms_seconds;
                        next_count = std::min(count, 1000000) + 1;
                    }
                } else {
                    base_delay = std::min<unsigned>(600, 60u << std::clamp(count, 0, 4));
                    next_count = std::min(count, 1000000) + 1;
                }
                if (!skip_cooldown) {
                    if (!is_day && !is_model && !is_minute) {
                        Statement active_quota(impl_->db,
                                               "SELECT cooldown_until FROM quota_counters WHERE account=? AND model=?");
                        active_quota.text(1, id);
                        active_quota.text(2, m);
                        if (active_quota.row())
                            quota_deadline = sqlite3_column_int64(active_quota.p, 0);
                    }
                    unsigned delay = base_delay;
                    if (policy.respect_retry_after && retry > 0) {
                        if (is_minute || is_model)
                            delay = std::clamp(retry, 5u, 86400u);
                        else
                            delay = std::max(base_delay, std::min(retry, 86400u));
                    }
                    auto until = is_perm_forever ? INT64_MAX
                                                 : current_time + static_cast<std::int64_t>(delay);
                    until = std::max({until, quota_deadline, until_at});
                    if (is_day) {
                        Statement save_quota(
                            impl_->db,
                            "INSERT INTO quota_counters(account,model,count,day,cooldown_until) VALUES(?,?,?,?,?) "
                            "ON CONFLICT(account,model) DO UPDATE SET count=excluded.count,day=excluded.day,"
                            "cooldown_until=excluded.cooldown_until");
                        save_quota.text(1, id);
                        save_quota.text(2, m);
                        save_quota.integer(3, quota_count);
                        save_quota.integer(4, day);
                        save_quota.integer(5, until);
                        save_quota.row();
                    }
                    // A failure during an admitted auth probe extends the cooldown
                    // without granting another probe; an expired cooldown starts over.
                    // New or extended cooldowns reset `last_probe` and record `updated_at`.
                    Statement s(impl_->db,
                                "INSERT INTO failures(account,model,until,count,kind,updated_at,last_probe) "
                                "VALUES(?,?,?,?,?,?,0) "
                                "ON CONFLICT(account,model) DO UPDATE SET until=excluded.until,"
                                "count=excluded.count,kind=excluded.kind,probed=CASE WHEN "
                                "failures.until>? THEN failures.probed ELSE 0 END,"
                                "updated_at=excluded.updated_at,last_probe=0");
                    s.text(1, id);
                    s.text(2, m);
                    s.integer(3, until);
                    s.integer(4, next_count);
                    s.text(5, kind);
                    s.integer(6, current_time);
                    s.integer(7, current_time);
                    s.row();
                    if (until == INT64_MAX)
                        applied = delay;
                    else if (until > current_time)
                        applied = static_cast<unsigned>(
                            std::min<std::int64_t>(until - current_time, std::numeric_limits<unsigned>::max()));
                }
            }
            exec(impl_->db, "COMMIT");
            return applied;
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
void Store::success(std::string_view id, std::string_view model) {
    impl_->run([&] {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            Statement sticky(impl_->db, "INSERT INTO sticky VALUES(?,?) ON CONFLICT(model) DO "
                                        "UPDATE SET account=excluded.account");
            sticky.text(1, model);
            sticky.text(2, id);
            sticky.row();
            Statement current(impl_->db, "INSERT INTO settings(k,v) VALUES('current',?) ON CONFLICT(k) "
                                         "DO UPDATE SET v=excluded.v");
            current.text(1, id);
            current.row();
            // A completed generation clears finite model cooldowns (resetting
            // rate_limit_model escalation immediately on recovery) and proves
            // an auth cooldown stale.
            const auto now = unix_seconds();
            Statement reset(impl_->db, "DELETE FROM failures WHERE account=? AND "
                                       "((lower(model)=lower(?) AND until<?) OR "
                                       "(model='*' AND (until<=? OR kind='auth')))");
            reset.text(1, id);
            reset.text(2, model);
            reset.integer(3, INT64_MAX);
            reset.integer(4, now);
            reset.row();
            Statement quota(impl_->db, "DELETE FROM quota_counters WHERE account=? AND lower(model)=lower(?) AND (count<3 OR day<>?)");
            quota.text(1, id); quota.text(2, model);
            quota.integer(3, browser_detail::pacific_quota_day(now)); quota.row();
            Statement quota_success(impl_->db, "UPDATE quota_counters SET cooldown_until=0 WHERE account=? AND lower(model)=lower(?)");
            quota_success.text(1, id); quota_success.text(2, model); quota_success.row();
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
namespace {
// Days of daily_usage kept before the current one. Its model ids are stored
// lowercase, since quota matching ignores case and clients' spelling varies.
constexpr std::int64_t daily_usage_days = 7;
} // namespace
void Store::record_daily_use(std::string_view id, std::string_view model, std::int64_t requests,
                             std::int64_t tokens, std::int64_t at) {
    const auto day = browser_detail::pacific_quota_day(at ? at : unix_seconds());
    impl_->run([&] {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            // An account removed meanwhile has nothing to record.
            Statement add(impl_->db, "INSERT INTO daily_usage(account,model,day,requests,tokens) SELECT id,lower(?),?,?,? "
                                     "FROM accounts WHERE id=? ON CONFLICT(account,model,day) DO UPDATE SET "
                                     "requests=requests+excluded.requests,tokens=tokens+excluded.tokens");
            add.text(1, model);
            add.integer(2, day);
            add.integer(3, std::max<std::int64_t>(requests, 0));
            add.integer(4, std::max<std::int64_t>(tokens, 0));
            add.text(5, id);
            add.row();
            Statement prune(impl_->db, "DELETE FROM daily_usage WHERE day<?");
            prune.integer(1, day - daily_usage_days);
            prune.row();
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
void Store::mark_daily_exhausted(std::string_view id, std::string_view model) {
    const auto day = browser_detail::pacific_quota_day(unix_seconds());
    impl_->run([&] {
        Statement s(impl_->db, "INSERT INTO daily_usage(account,model,day,exhausted) SELECT id,lower(?),?,1 FROM accounts "
                               "WHERE id=? ON CONFLICT(account,model,day) DO UPDATE SET exhausted=1");
        s.text(1, model);
        s.integer(2, day);
        s.text(3, id);
        s.row();
    });
}
DailyUse Store::daily_use(std::string_view id, std::string_view model, std::int64_t at) {
    const auto day = browser_detail::pacific_quota_day(at ? at : unix_seconds());
    return impl_->run([&] {
        Statement s(impl_->db, "SELECT requests,tokens,exhausted FROM daily_usage WHERE account=? AND model=lower(?) AND day=?");
        s.text(1, id);
        s.text(2, model);
        s.integer(3, day);
        DailyUse use;
        if (s.row()) {
            use.requests = sqlite3_column_int64(s.p, 0);
            use.tokens = sqlite3_column_int64(s.p, 1);
            use.exhausted = sqlite3_column_int(s.p, 2) != 0;
        }
        return use;
    });
}
namespace {
using UsageGroups = std::map<std::pair<std::string, std::string>, json::object>;
std::int64_t integer(const json::object &o, std::string_view key) {
    auto p = o.if_contains(key);
    if (!p) return 0;
    if (p->is_int64() && p->as_int64() >= 0) return p->as_int64();
    if (p->is_uint64() && p->as_uint64() <= 9007199254740991ULL) return static_cast<std::int64_t>(p->as_uint64());
    throw Error(500, "usage_invalid", "Stored usage counter is invalid");
}
json::object empty_total() {
    return {{"success", 0},          {"failure", 0},           {"priced", 0},
            {"unpriced", 0},         {"amount_nano", 0},       {"known_amount_nano", 0},
            {"partially_priced", 0}, {"usage", json::object{}}};
}
void add_counter(json::object &target, std::string_view key, std::int64_t n) {
    auto prior = integer(target, key);
    if (n < 0 || n > 9007199254740991LL - prior)
        throw Error(500, "usage_overflow", "Usage totals exceed supported precision");
    target[key] = prior + n;
}
void merge_total(json::object &target, const json::object &value) {
    for (auto key : {"success", "failure", "priced", "unpriced", "amount_nano", "known_amount_nano",
                     "partially_priced"})
        add_counter(target, key, integer(value, key));
    auto &usage = target.at("usage").as_object();
    for (auto &p : value.at("usage").as_object())
        add_counter(usage, p.key(), integer(value.at("usage").as_object(), p.key()));
}
UsageGroups request_contributions(const json::object &record) {
    UsageGroups groups;
    auto model = string_or(record, "model");
    auto &main = groups[{string_or(record, "account"), model}];
    main = empty_total();
    main[string_or(record, "status") == "succeeded" ? "success" : "failure"] = 1;
    bool priced = string_or(record.at("cost").as_object(), "status") == "priced";
    main[priced ? "priced" : "unpriced"] = 1;
    const bool known = !record.at("cost").at("known_amount_nano").is_null();
    if (!priced && known)
        main["partially_priced"] = 1;
    for (auto &a : record.at("attempts").as_array()) {
        auto &attempt = a.as_object();
        auto &group = groups[{string_or(attempt, "account"), model}];
        if (group.empty())
            group = empty_total();
        auto &usage = group.at("usage").as_object();
        for (auto &p : attempt.at("usage").as_object())
            if (p.value().is_int64() || p.value().is_uint64())
                add_counter(usage, p.key(), integer(attempt.at("usage").as_object(), p.key()));
        if (priced)
            add_counter(group, "amount_nano",
                        integer(attempt.at("cost").as_object(), "amount_nano"));
        if (known && string_or(attempt.at("cost").as_object(), "status") == "priced")
            add_counter(group, "known_amount_nano",
                        integer(attempt.at("cost").as_object(), "amount_nano"));
    }
    return groups;
}
void migrate_request_usage(sqlite3 *db) {
    exec(db, "BEGIN IMMEDIATE");
    try {
        // Older cumulative rows include history whose details may have expired.
        // Seed the known subtotal with the already complete subtotal, then apply
        // only each retained row's changed contribution; never rebuild all totals.
        Statement totals(db, "SELECT account,model,detail FROM request_totals");
        while (totals.row()) {
            auto total = json::parse(totals.str(2)).as_object();
            total["known_amount_nano"] = integer(total, "amount_nano");
            total["partially_priced"] = 0;
            Statement put(db, "UPDATE request_totals SET detail=? WHERE account=? AND model=?");
            put.text(1, json::serialize(total));
            put.text(2, totals.str(0));
            put.text(3, totals.str(1));
            put.row();
        }
        Statement rows(db, "SELECT detail,terminal FROM request_history ORDER BY seq");
        while (rows.row()) {
            auto original = json::parse(rows.str(0)).as_object();
            auto corrected = original;
            const bool terminal = sqlite3_column_int(rows.p, 1);
            summarize_request(corrected, terminal);
            if (terminal) {
                // Represent the old contract explicitly for contribution removal.
                auto before = original;
                auto old_amount = before.at("cost").at("amount_nano");
                before.at("cost").as_object()["known_amount_nano"] = std::move(old_amount);
                auto previous = request_contributions(before);
                auto next = request_contributions(corrected);
                for (auto &[key, old] : previous) {
                    Statement get(db,
                                  "SELECT detail FROM request_totals WHERE account=? AND model=?");
                    get.text(1, key.first);
                    get.text(2, key.second);
                    if (!get.row())
                        throw Error(500, "usage_migration",
                                    "Missing cumulative request contribution");
                    auto total = json::parse(get.str(0)).as_object();
                    auto subtract = [&](json::object &target, const json::object &source) {
                        for (auto &entry : source) {
                            auto value = integer(source, entry.key()),
                                 prior = integer(target, entry.key());
                            if (value > prior)
                                throw Error(500, "usage_migration",
                                            "Cumulative request contribution is inconsistent");
                            target[entry.key()] = prior - value;
                        }
                    };
                    auto counters = old;
                    counters.erase("usage");
                    subtract(total, counters);
                    subtract(total.at("usage").as_object(), old.at("usage").as_object());
                    merge_total(total, next.at(key));
                    Statement put(db,
                                  "UPDATE request_totals SET detail=? WHERE account=? AND model=?");
                    put.text(1, json::serialize(total));
                    put.text(2, key.first);
                    put.text(3, key.second);
                    put.row();
                }
            }
            Statement put(db, "UPDATE request_history SET status=?,detail=? WHERE id=?");
            put.text(1, string_or(corrected, "status"));
            put.text(2, json::serialize(corrected));
            put.text(3, string_or(corrected, "id"));
            put.row();
        }
        exec(db, "DELETE FROM meta WHERE k='legacy_correction';COMMIT");
    } catch (...) {
        exec(db, "ROLLBACK");
        throw;
    }
}
// usage.sqlite3 holds request history and totals, price catalogs, discovered
// model catalogs and the history time range. Unlike accounts it can be deleted
// to start over, so it trades a little durability for fewer disk syncs.
void init_usage(sqlite3 *db) {
    if (schema_version(db) > 1)
        throw Error(500, "database_version", "Usage database was created by a newer ais2api version");
    exec(db, "PRAGMA journal_mode=WAL;PRAGMA synchronous=NORMAL;BEGIN IMMEDIATE;"
             "CREATE TABLE IF NOT EXISTS request_history(seq INTEGER PRIMARY KEY AUTOINCREMENT,"
             "id TEXT NOT NULL UNIQUE,created_at INTEGER NOT NULL,model TEXT NOT NULL DEFAULT '',"
             "account TEXT NOT NULL DEFAULT '',status TEXT NOT NULL,terminal INTEGER NOT NULL DEFAULT 0,"
             "detail TEXT NOT NULL);"
             "CREATE INDEX IF NOT EXISTS request_history_time ON request_history(created_at);"
             "CREATE INDEX IF NOT EXISTS request_history_model ON request_history(model,seq);"
             "CREATE INDEX IF NOT EXISTS request_history_account ON request_history(account,seq);"
             "CREATE INDEX IF NOT EXISTS request_history_status ON request_history(status,seq);"
             "CREATE INDEX IF NOT EXISTS request_history_terminal_time ON request_history(terminal,created_at);"
             "CREATE TABLE IF NOT EXISTS request_totals(account TEXT NOT NULL,model TEXT NOT NULL,"
             "detail TEXT NOT NULL,PRIMARY KEY(account,model));"
             "CREATE TABLE IF NOT EXISTS price_sources(source TEXT PRIMARY KEY,catalog TEXT NOT NULL,"
             "fetched_at INTEGER NOT NULL,attempted_at INTEGER NOT NULL,error TEXT NOT NULL);"
             // Third-party catalogs used before the official-page catalog.
             "DELETE FROM price_sources WHERE source IN ('litellm','models.dev');"
             "CREATE TABLE IF NOT EXISTS model_catalog(account TEXT PRIMARY KEY,models TEXT NOT NULL,"
             "saved_at INTEGER NOT NULL);"
             "CREATE TABLE IF NOT EXISTS meta(k TEXT PRIMARY KEY,v TEXT NOT NULL);"
             // Diagnostic counters per browser backend and UTC day.
             "CREATE TABLE IF NOT EXISTS backend_events(day INTEGER NOT NULL,backend TEXT NOT NULL,"
             "event TEXT NOT NULL,count INTEGER NOT NULL,last_at INTEGER NOT NULL,PRIMARY KEY(day,backend,event));"
             "INSERT OR IGNORE INTO meta(k,v) VALUES('usage_since',CAST(unixepoch()*1000 AS TEXT));"
             "INSERT OR IGNORE INTO meta(k,v) SELECT 'usage_detail_since',v FROM meta WHERE k='usage_since';"
             "PRAGMA user_version=1;COMMIT;");
}
// Copies the interim state.sqlite3 tables into usage.sqlite3 in one usage
// transaction. `legacy_imported` makes a repeat after a crash a no-op; rows
// already in usage.sqlite3 (a later downgrade and upgrade) are merged.
void import_legacy_usage(sqlite3 *db, const fs::path &usage_path) {
    const auto version = schema_version(db);
    {
        Statement attach(db, "ATTACH DATABASE ? AS target");
        attach.text(1, sqlite_path(usage_path));
        attach.row();
    }
    struct Detach {
        sqlite3 *db;
        ~Detach() { sqlite3_exec(db, "DETACH DATABASE target", nullptr, nullptr, nullptr); }
    } detach{db};
    exec(db, "BEGIN IMMEDIATE");
    try {
        bool imported = false;
        {
            Statement done(db, "SELECT 1 FROM target.meta WHERE k='legacy_imported'");
            imported = done.row();
        }
        if (!imported) {
            exec(db, "INSERT OR IGNORE INTO target.request_history(id,created_at,model,account,status,terminal,detail) "
                     "SELECT id,created_at,model,account,status,terminal,detail FROM main.request_history ORDER BY seq");
            if (has_table(db, "request_totals")) {
                Statement rows(db, "SELECT account,model,detail FROM main.request_totals");
                while (rows.row()) {
                    auto total = json::parse(rows.str(2)).as_object();
                    Statement existing(db, "SELECT detail FROM target.request_totals WHERE account=? AND model=?");
                    existing.text(1, rows.str(0));
                    existing.text(2, rows.str(1));
                    if (existing.row()) {
                        auto merged = json::parse(existing.str(0)).as_object();
                        merge_total(merged, total);
                        total = std::move(merged);
                    }
                    Statement put(db, "INSERT INTO target.request_totals VALUES(?,?,?) ON CONFLICT(account,model) "
                                      "DO UPDATE SET detail=excluded.detail");
                    put.text(1, rows.str(0));
                    put.text(2, rows.str(1));
                    put.text(3, json::serialize(total));
                    put.row();
                }
            }
            if (has_table(db, "price_sources"))
                exec(db, "INSERT INTO target.price_sources(source,catalog,fetched_at,attempted_at,error) "
                         "SELECT source,catalog,fetched_at,attempted_at,error FROM main.price_sources WHERE 1 "
                         "ON CONFLICT(source) DO UPDATE SET catalog=excluded.catalog,fetched_at=excluded.fetched_at,"
                         "attempted_at=excluded.attempted_at,error=excluded.error WHERE excluded.fetched_at>fetched_at");
            if (has_table(db, "model_catalog"))
                exec(db, "INSERT INTO target.model_catalog(account,models,saved_at) "
                         "SELECT account,models,saved_at FROM main.model_catalog WHERE 1 "
                         "ON CONFLICT(account) DO UPDATE SET models=excluded.models,saved_at=excluded.saved_at "
                         "WHERE excluded.saved_at>saved_at");
            exec(db, "INSERT INTO target.meta(k,v) SELECT k,v FROM main.settings "
                     "WHERE k IN ('usage_since','usage_detail_since') ON CONFLICT(k) DO UPDATE SET "
                     "v=CASE WHEN CAST(excluded.v AS INTEGER)<CAST(v AS INTEGER) THEN excluded.v ELSE v END");
            exec(db, "INSERT OR REPLACE INTO target.meta(k,v) VALUES('legacy_imported','1')");
            // Version 2 records predate the version 3 summary correction.
            if (version == 2)
                exec(db, "INSERT OR REPLACE INTO target.meta(k,v) VALUES('legacy_correction','1')");
        }
        exec(db, "COMMIT");
    } catch (...) {
        exec(db, "ROLLBACK");
        throw;
    }
}
void correct_legacy_usage(sqlite3 *db) {
    {
        Statement pending(db, "SELECT 1 FROM meta WHERE k='legacy_correction'");
        if (!pending.row())
            return;
    }
    migrate_request_usage(db);
}
// Returns state.sqlite3 to the version 1 schema once the data is in usage.sqlite3.
void drop_legacy_usage(sqlite3 *db) {
    exec(db, "BEGIN IMMEDIATE");
    try {
        exec(db, "DROP TABLE IF EXISTS request_history;DROP TABLE IF EXISTS request_totals;"
                 "DROP TABLE IF EXISTS price_sources;DROP TABLE IF EXISTS model_catalog;"
                 "DELETE FROM settings WHERE k IN ('usage_since','usage_detail_since')");
        if (has_table(db, "sqlite_sequence"))
            exec(db, "DELETE FROM sqlite_sequence WHERE name='request_history'");
        exec(db, "PRAGMA user_version=1;COMMIT");
    } catch (...) {
        exec(db, "ROLLBACK");
        throw;
    }
}
// Clears the finished import marker and catalogs of accounts that no longer
// exist; usage.sqlite3 cannot reference accounts with foreign keys.
void finish_usage_open(sqlite3 *db, const std::vector<std::string> &account_ids) {
    exec(db, "BEGIN IMMEDIATE");
    try {
        exec(db, "DELETE FROM meta WHERE k='legacy_imported'");
        std::vector<std::string> orphans;
        {
            Statement catalogs(db, "SELECT account FROM model_catalog");
            while (catalogs.row())
                if (std::find(account_ids.begin(), account_ids.end(), catalogs.str(0)) == account_ids.end())
                    orphans.push_back(catalogs.str(0));
        }
        for (auto &account : orphans) {
            Statement remove(db, "DELETE FROM model_catalog WHERE account=?");
            remove.text(1, account);
            remove.row();
        }
        exec(db, "COMMIT");
    } catch (...) {
        exec(db, "ROLLBACK");
        throw;
    }
}
void save_request_row(sqlite3 *db, const json::object &record, bool terminal) {
    Statement update(db, "UPDATE request_history SET model=?,account=?,status=?,terminal=?,detail=? WHERE id=? AND terminal=0");
    update.text(1, string_or(record, "model")); update.text(2, string_or(record, "account"));
    update.text(3, string_or(record, "status")); update.integer(4, terminal);
    update.text(5, json::serialize(record)); update.text(6, string_or(record, "id")); update.row();
    if (!terminal || !sqlite3_changes(db)) return;
    for (auto &[key, value] : request_contributions(record)) {
        json::object total = empty_total();
        Statement previous(db, "SELECT detail FROM request_totals WHERE account=? AND model=?");
        previous.text(1, key.first); previous.text(2, key.second);
        if (previous.row()) total = json::parse(previous.str(0)).as_object();
        merge_total(total, value);
        Statement put(db, "INSERT INTO request_totals VALUES(?,?,?) ON CONFLICT(account,model) DO UPDATE SET detail=excluded.detail");
        put.text(1, key.first); put.text(2, key.second); put.text(3, json::serialize(total)); put.row();
    }
}
struct BoundParam {
    bool is_int = false;
    std::int64_t i = 0;
    std::string s;
};
struct WhereBuilder {
    std::vector<std::string> clauses;
    std::vector<BoundParam> params;
    void add_int(std::string clause, std::int64_t v) {
        clauses.push_back(std::move(clause));
        params.push_back(BoundParam{true, v, {}});
    }
    void add_text(std::string clause, std::string v) {
        clauses.push_back(std::move(clause));
        params.push_back(BoundParam{false, 0, std::move(v)});
    }
    void add_raw(std::string clause) {
        clauses.push_back(std::move(clause));
    }
    std::string sql() const {
        if (clauses.empty()) return {};
        std::string out = " WHERE ";
        for (std::size_t i = 0; i < clauses.size(); ++i) {
            if (i) out += " AND ";
            out += clauses[i];
        }
        return out;
    }
    int bind(Statement &s, int start = 1) const {
        int idx = start;
        for (const auto &p : params) {
            if (p.is_int) s.integer(idx++, p.i);
            else s.text(idx++, p.s);
        }
        return idx;
    }
};
void validate_query(const RequestQuery &q) {
    if (q.from < 0 || q.to < 0 || (q.to && q.to <= q.from) || q.before < 0 || q.snapshot < 0 || q.limit < 1 || q.limit > 100 ||
        q.model.size() > 256 || q.account.size() > 256 || q.id.size() > 128 ||
        (!q.status.empty() && q.status != "queued" && q.status != "running" && q.status != "finishing" &&
         q.status != "succeeded" && q.status != "failed" && q.status != "cancelled" && q.status != "interrupted"))
        throw Error(400, "invalid_request_query", "Invalid request history filter");
}
WhereBuilder build_request_where(const RequestQuery &q) {
    WhereBuilder w;
    if (q.from) w.add_int("created_at>=?", q.from);
    if (q.to) w.add_int("created_at<?", q.to);
    if (!q.model.empty()) w.add_text("model=?", q.model);
    if (!q.account.empty()) w.add_text("account=?", q.account == ":unassigned" ? "" : q.account);
    if (!q.status.empty()) w.add_text("status=?", q.status);
    if (!q.id.empty()) w.add_text("id=?", q.id);
    return w;
}
json::object usage_metadata(sqlite3 *db) {
    json::object result;
    Statement s(db, "SELECT k,CAST(v AS INTEGER) FROM meta WHERE k IN ('usage_since','usage_detail_since')");
    while (s.row()) result[s.str(0) == "usage_since" ? "since" : "detail_since"] = sqlite3_column_int64(s.p, 1);
    return result;
}
}
void insert_request_row(sqlite3 *db, const json::object &record) {
    Statement s(db, "INSERT INTO request_history(id,created_at,status,detail) VALUES(?,?,'queued',?)");
    s.text(1, string_or(record, "id")); s.integer(2, integer(record, "created_at"));
    s.text(3, json::serialize(record)); s.row();
}
void save_request_transaction(sqlite3 *db, const json::object &record, bool terminal) {
    exec(db, "BEGIN IMMEDIATE");
    try { save_request_row(db, record, terminal); exec(db, "COMMIT"); }
    catch (...) { exec(db, "ROLLBACK"); throw; }
}
void Store::begin_request(const json::object &record) {
    impl_->usage->run([&] { insert_request_row(impl_->usage->db, record); });
}
void Store::begin_request(json::object record, std::function<void()> failed) {
    auto *usage = impl_->usage.get();
    usage->post([usage, record = std::move(record)] { insert_request_row(usage->db, record); }, std::move(failed));
}
void Store::save_request(const json::object &record, bool terminal) {
    impl_->usage->run([&] { save_request_transaction(impl_->usage->db, record, terminal); });
}
void Store::save_request(json::object record, bool terminal, std::function<void()> failed) {
    auto *usage = impl_->usage.get();
    usage->post([usage, record = std::move(record), terminal] { save_request_transaction(usage->db, record, terminal); },
                std::move(failed));
}
void Store::flush_requests() {
    impl_->usage->run([] {});
}
json::object Store::request(std::string_view id) {
    return impl_->usage->run([&] {
        Statement s(impl_->usage->db, "SELECT detail FROM request_history WHERE id=?"); s.text(1, id);
        if (!s.row()) throw Error(404, "request_not_found", "Request record not found or expired");
        return json::parse(s.str(0)).as_object();
    });
}
json::object Store::requests(const RequestQuery &query) {
    return impl_->usage->run([&] {
        auto result = usage_metadata(impl_->usage->db);
        validate_query(query);
        auto snapshot = query.snapshot;
        if (!snapshot) {
            Statement last(impl_->usage->db, "SELECT COALESCE(MAX(seq),0) FROM request_history"); last.row();
            snapshot = sqlite3_column_int64(last.p, 0);
        }
        auto w = build_request_where(query);
        w.add_int("seq<=?", snapshot);
        if (query.before) w.add_int("seq<?", query.before);
        auto sql = "SELECT seq,detail FROM request_history" + w.sql() + " ORDER BY seq DESC LIMIT ?";
        Statement s(impl_->usage->db, sql.c_str());
        const int next = w.bind(s);
        s.integer(next, query.limit + 1);
        json::array rows;
        std::int64_t last = 0;
        bool more = false;
        while (s.row()) {
            if (rows.size() == query.limit) { more = true; break; }
            last = static_cast<std::int64_t>(sqlite3_column_int64(s.p, 0));
            auto row = json::parse(s.str(1)).as_object();
            row["attempt_count"] = row.at("attempts").as_array().size();
            row.erase("attempts"); row.erase("settings");
            rows.push_back(std::move(row));
        }
        auto cw = build_request_where(query);
        cw.add_int("seq<=?", snapshot);
        auto count_sql = "SELECT COUNT(*) FROM request_history" + cw.sql();
        Statement count(impl_->usage->db, count_sql.c_str());
        cw.bind(count);
        count.row();
        result["total"] = static_cast<std::int64_t>(sqlite3_column_int64(count.p, 0)); result["snapshot"] = snapshot;
        result["next_cursor"] = more ? json::value(last) : json::value(nullptr);
        result["records"] = std::move(rows);
        return result;
    });
}
json::object Store::stats(const std::optional<RequestQuery> &query) {
    auto result = impl_->usage->run([&] {
        auto result = usage_metadata(impl_->usage->db);
        const bool cumulative = !query || query->cumulative;
        if (query) validate_query(*query);
        if (query && cumulative && (query->from || query->to || !query->id.empty() || !query->status.empty()))
            throw Error(400, "invalid_request_query", "Lifetime statistics only support model and account filters");
        result["scope"] = cumulative ? "lifetime" : "filtered";
        UsageGroups groups;
        if (!cumulative) {
            auto selection = *query;
            selection.account.clear();
            auto w = build_request_where(selection);
            w.add_raw("terminal=1");
            auto sql = "SELECT detail FROM request_history" + w.sql();
            Statement s(impl_->usage->db, sql.c_str());
            w.bind(s);
            while (s.row()) for (auto &[key, value] : request_contributions(json::parse(s.str(0)).as_object())) {
                if (!query->account.empty() && key.first != (query->account == ":unassigned" ? "" : query->account)) continue;
                auto &total = groups[key]; if (total.empty()) total = empty_total(); merge_total(total, value);
            }
        } else {
            WhereBuilder tw;
            if (query && !query->model.empty()) tw.add_text("model=?", query->model);
            if (query && !query->account.empty())
                tw.add_text("account=?", query->account == ":unassigned" ? "" : query->account);
            auto sql = "SELECT account,model,detail FROM request_totals" + tw.sql() + " ORDER BY account,model";
            Statement s(impl_->usage->db, sql.c_str());
            tw.bind(s);
            while (s.row()) groups[{s.str(0), s.str(1)}] = json::parse(s.str(2)).as_object();
        }
        json::array rows;
        auto totals = empty_total();
        for (auto &[key, value] : groups) {
            merge_total(totals, value); value["account"] = key.first; value["model"] = key.second; rows.push_back(std::move(value));
        }
        result["records"] = std::move(rows); result["totals"] = std::move(totals);
        return result;
    });
    // Counters from releases before request history stay in state.sqlite3.
    result["legacy_records"] = impl_->run([&] {
        json::array legacy;
        Statement s(impl_->db, "SELECT account,model,ok,failed,usage FROM stats ORDER BY account,model");
        while (s.row())
            legacy.push_back(json::object{{"account", s.str(0)},
                                          {"model", s.str(1)},
                                          {"success", sqlite3_column_int64(s.p, 2)},
                                          {"failure", sqlite3_column_int64(s.p, 3)},
                                          {"usage", json::parse(s.str(4))}});
        return legacy;
    });
    return result;
}
json::object Store::usage_timeseries(const RequestQuery &query, std::int64_t bucket_seconds) {
    return impl_->usage->run([&] {
        validate_query(query);
        constexpr std::int64_t max_span_ms = 367LL * 24 * 60 * 60 * 1000;
        if (query.from <= 0 || query.to <= query.from || query.to - query.from > max_span_ms)
            throw Error(400, "invalid_request_query", "Time series need from and to at most 367 days apart");
        if (bucket_seconds != 900 && bucket_seconds != 1800 && bucket_seconds != 3600)
            throw Error(400, "invalid_request_query", "bucket_seconds must be 900, 1800 or 3600");
        const std::int64_t bucket_ms = bucket_seconds * 1000;
        if (!query.status.empty() || !query.id.empty())
            throw Error(400, "invalid_request_query", "Time series only support model and account filters");
        auto result = usage_metadata(impl_->usage->db);
        // As in a filtered stats(): attempts count toward the account that made them.
        auto selection = query;
        selection.account.clear();
        auto w = build_request_where(selection);
        w.add_raw("terminal=1");
        auto sql = "SELECT created_at,detail FROM request_history" + w.sql();
        const auto account = query.account == ":unassigned" ? std::string{} : query.account;
        std::map<std::int64_t, json::object> buckets;
        Statement s(impl_->usage->db, sql.c_str());
        w.bind(s);
        while (s.row()) {
            // created_at >= from > 0, so the remainder rounds down to the bucket start.
            const auto created_at = sqlite3_column_int64(s.p, 0);
            const auto start = created_at - created_at % bucket_ms;
            for (auto &[key, value] : request_contributions(json::parse(s.str(1)).as_object())) {
                if (!query.account.empty() && key.first != account) continue;
                auto &total = buckets[start]; if (total.empty()) total = empty_total(); merge_total(total, value);
            }
        }
        json::array rows;
        for (auto &[start, total] : buckets) {
            json::object row{{"start", start}};
            for (auto &entry : total) row.emplace(entry.key(), std::move(entry.value()));
            rows.push_back(std::move(row));
        }
        result["bucket_seconds"] = bucket_seconds; result["from"] = query.from; result["to"] = query.to;
        result["buckets"] = std::move(rows);
        return result;
    });
}
void Store::recover_requests() {
    impl_->usage->run([&] {
        exec(impl_->usage->db, "BEGIN IMMEDIATE");
        try {
            Statement s(impl_->usage->db, "SELECT detail FROM request_history WHERE terminal=0");
            std::vector<json::object> records;
            while (s.row()) records.push_back(json::parse(s.str(0)).as_object());
            for (auto &record : records) {
                record["status"] = "interrupted"; record["error"] = "service_interrupted";
                record["ended_at"] = unix_seconds() * 1000;
                summarize_request(record, true);
                save_request_row(impl_->usage->db, record, true);
            }
            exec(impl_->usage->db, "COMMIT");
        } catch (...) { exec(impl_->usage->db, "ROLLBACK"); throw; }
    });
}
void Store::prune_requests(std::int64_t before) {
    impl_->usage->run([&] {
        constexpr int batch_limit = 1000;
        constexpr int max_batches = 100;
        exec(impl_->usage->db, "BEGIN IMMEDIATE");
        try {
            bool deleted_any = false;
            bool drained = false;
            std::int64_t max_deleted_created_at = 0;
            for (int batch = 0; batch < max_batches; ++batch) {
                std::int64_t batch_max = 0;
                {
                    Statement q(impl_->usage->db,
                                "SELECT MAX(created_at) FROM ("
                                "SELECT created_at FROM request_history WHERE terminal=1 AND created_at<? "
                                "ORDER BY created_at ASC, seq ASC LIMIT 1000)");
                    q.integer(1, before);
                    if (q.row() && sqlite3_column_type(q.p, 0) != SQLITE_NULL)
                        batch_max = static_cast<std::int64_t>(sqlite3_column_int64(q.p, 0));
                }
                Statement s(impl_->usage->db,
                            "DELETE FROM request_history WHERE seq IN ("
                            "SELECT seq FROM request_history WHERE terminal=1 AND created_at<? "
                            "ORDER BY created_at ASC, seq ASC LIMIT 1000)");
                s.integer(1, before);
                s.row();
                const int deleted = sqlite3_changes(impl_->usage->db);
                if (deleted > 0) {
                    deleted_any = true;
                    max_deleted_created_at = std::max(max_deleted_created_at, batch_max);
                }
                if (deleted < batch_limit) {
                    drained = true;
                    break;
                }
            }
            if (deleted_any) {
                std::int64_t next_since = before;
                if (!drained) {
                    Statement rem(impl_->usage->db,
                                  "SELECT MIN(created_at) FROM request_history WHERE terminal=1 AND created_at<?");
                    rem.integer(1, before);
                    if (rem.row() && sqlite3_column_type(rem.p, 0) != SQLITE_NULL) {
                        const auto oldest_remaining =
                            static_cast<std::int64_t>(sqlite3_column_int64(rem.p, 0));
                        next_since = std::min(max_deleted_created_at, oldest_remaining);
                    }
                }
                Statement m(impl_->usage->db,
                            "UPDATE meta SET v=CAST(MAX(CAST(v AS INTEGER),?) AS TEXT) WHERE k='usage_detail_since'");
                m.integer(1, next_since);
                m.row();
            }
            exec(impl_->usage->db, "COMMIT");
        } catch (...) { exec(impl_->usage->db, "ROLLBACK"); throw; }
    });
}
json::object Store::price_sources() {
    return impl_->usage->run([&] {
        json::object result;
        Statement s(impl_->usage->db, "SELECT source,catalog,fetched_at,attempted_at,error FROM price_sources");
        while (s.row()) result[s.str(0)] = json::object{{"catalog", json::parse(s.str(1))},
            {"fetched_at", sqlite3_column_int64(s.p, 2)}, {"attempted_at", sqlite3_column_int64(s.p, 3)}, {"error", s.str(4)}};
        return result;
    });
}
void Store::save_price_source(std::string_view source, const json::object &catalog, std::int64_t fetched_at, std::string_view error) {
    impl_->usage->run([&] {
        Statement s(impl_->usage->db, "INSERT INTO price_sources VALUES(?,?,?,?,?) ON CONFLICT(source) DO UPDATE SET "
            "catalog=CASE WHEN excluded.error='' THEN excluded.catalog ELSE price_sources.catalog END,"
            "fetched_at=CASE WHEN excluded.error='' THEN excluded.fetched_at ELSE price_sources.fetched_at END,"
            "attempted_at=excluded.attempted_at,error=excluded.error");
        s.text(1, source); s.text(2, json::serialize(catalog)); s.integer(3, fetched_at);
        s.integer(4, unix_seconds()); s.text(5, error); s.row();
    });
}
void Store::seed_price_source(std::string_view source, const json::object &catalog) {
    impl_->usage->run([&] {
        Statement s(impl_->usage->db, "INSERT INTO price_sources VALUES(?,?,0,0,'') ON CONFLICT(source) DO UPDATE SET "
            "catalog=excluded.catalog,fetched_at=0");
        s.text(1, source); s.text(2, json::serialize(catalog)); s.row();
    });
}
json::object Store::price_quote(std::string_view model) {
    const auto today = utc_date();
    return impl_->usage->run([&] {
        Statement s(impl_->usage->db, "SELECT catalog FROM price_sources WHERE source=?");
        s.text(1, price_source);
        if (s.row()) {
            auto catalog = json::parse(s.str(0)).as_object();
            if (auto entry = catalog.if_contains(model); entry && entry->is_object())
                return effective_quote(entry->as_object(), today);
        }
        return json::object{};
    });
}
unsigned default_fingerprint_seed(std::string_view account_id) {
    return 10000 + static_cast<unsigned>(std::stoul(sha256(account_id).substr(0, 8), nullptr, 16) % 90000);
}
namespace {
BrowserFingerprint read_fingerprint(sqlite3 *db, std::string_view id) {
    Statement exists(db, "SELECT 1 FROM accounts WHERE id=?");
    exists.text(1, id);
    if (!exists.row()) throw Error(404, "account_not_found", "Account not found");
    // Accounts written by an older build in this process may still lack a row.
    Statement create(db, "INSERT OR IGNORE INTO fingerprints(account,seed) VALUES(?,?)");
    create.text(1, id);
    create.integer(2, default_fingerprint_seed(id));
    create.row();
    Statement s(db, "SELECT seed,timezone,locale,backend FROM fingerprints WHERE account=?");
    s.text(1, id);
    s.row();
    return {static_cast<unsigned>(sqlite3_column_int64(s.p, 0)), s.str(1), s.str(2), s.str(3)};
}
// An account without a fingerprint row (written by an older build) is unsettled.
constexpr auto stored_backends_query =
    "SELECT DISTINCT COALESCE(f.backend,'') FROM accounts a LEFT JOIN fingerprints f ON f.account=a.id";
} // namespace
BrowserFingerprint Store::fingerprint(std::string_view id) {
    return impl_->run([&] { return read_fingerprint(impl_->db, id); });
}
BrowserFingerprint Store::regenerate_fingerprint(std::string_view id) {
    return impl_->run([&] {
        const auto previous = read_fingerprint(impl_->db, id);
        auto next = previous;
        // Random 5-digit seed (10000..99999) for per-account browser identity generation.
        while (next.seed == previous.seed)
            next.seed = 10000 + static_cast<unsigned>(std::stoul(random_hex(4), nullptr, 16) % 90000);
        Statement s(impl_->db, "UPDATE fingerprints SET seed=?,firefox='' WHERE account=?");
        s.integer(1, next.seed);
        s.text(2, id);
        s.row();
        return next;
    });
}
BrowserFingerprint Store::set_fingerprint_region(std::string_view id, std::optional<std::string> timezone,
                                                 std::optional<std::string> locale) {
    if (timezone && !timezone->empty() && !valid_timezone(*timezone))
        throw Error(400, "invalid_timezone", "Timezone must be an IANA name such as Asia/Shanghai");
    if (locale && !locale->empty() && !valid_locale(*locale))
        throw Error(400, "invalid_locale", "Locale must be a language tag such as zh-CN");
    return impl_->run([&] {
        auto result = read_fingerprint(impl_->db, id);
        if (timezone) result.timezone = *timezone;
        if (locale) result.locale = *locale;
        Statement s(impl_->db, "UPDATE fingerprints SET timezone=?,locale=? WHERE account=?");
        s.text(1, result.timezone);
        s.text(2, result.locale);
        s.text(3, id);
        s.row();
        return result;
    });
}
std::optional<json::object> Store::firefox_identity(std::string_view id) {
    return impl_->run([&]() -> std::optional<json::object> {
        const auto current = read_fingerprint(impl_->db, id);
        Statement s(impl_->db, "SELECT firefox FROM fingerprints WHERE account=?");
        s.text(1, id);
        if (!s.row()) return std::nullopt;
        boost::system::error_code error;
        auto value = json::parse(s.str(0), error);
        if (error || !value.is_object()) return std::nullopt;
        const auto *seed = value.as_object().if_contains("seed");
        if (!seed || !(seed->is_int64() || seed->is_uint64()) || seed->to_number<std::int64_t>() != current.seed) return std::nullopt;
        return std::move(value.as_object());
    });
}
void Store::save_firefox_identity(std::string_view id, const json::object &identity) {
    const auto *seed = identity.if_contains("seed");
    if (!seed || !(seed->is_int64() || seed->is_uint64())) throw std::invalid_argument("Firefox identity without a seed");
    impl_->run([&] {
        read_fingerprint(impl_->db, id);
        Statement s(impl_->db, "UPDATE fingerprints SET firefox=? WHERE account=? AND seed=?");
        s.text(1, json::serialize(identity));
        s.text(2, id);
        s.integer(3, seed->to_number<std::int64_t>());
        s.row();
    });
}
std::optional<std::string> Store::account_backend(std::string_view id) {
    return impl_->run([&]() -> std::optional<std::string> {
        Statement s(impl_->db, "SELECT COALESCE(f.backend,'') FROM accounts a LEFT JOIN fingerprints f "
                               "ON f.account=a.id WHERE a.id=?");
        s.text(1, id);
        if (!s.row()) return std::nullopt;
        return s.str(0);
    });
}
void Store::set_backend(std::string_view id, std::string_view backend) {
    impl_->run([&] {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            read_fingerprint(impl_->db, id);
            Statement s(impl_->db, "UPDATE fingerprints SET backend=? WHERE account=?");
            s.text(1, backend);
            s.text(2, id);
            s.row();
            Statement switched(impl_->db, "DELETE FROM account_backend_switches WHERE account_id=?");
            switched.text(1, id);
            switched.row();
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
std::optional<BackendSwitch> Store::backend_switch(std::string_view id) {
    return impl_->run([&]() -> std::optional<BackendSwitch> {
        Statement s(impl_->db,
                    "SELECT backend,until FROM account_backend_switches WHERE account_id=? AND until>?");
        s.text(1, id);
        s.integer(2, unix_seconds());
        if (!s.row()) return std::nullopt;
        return BackendSwitch{s.str(0), sqlite3_column_int64(s.p, 1)};
    });
}
void Store::switch_backend(std::string_view id, std::string_view backend, std::int64_t duration_seconds) {
    if (backend != "camoufox" && backend != "spidermonkey")
        throw Error(400, "invalid_backend", "Automatic switch target must be camoufox or spidermonkey");
    impl_->run([&] {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            Statement exists(impl_->db, "SELECT 1 FROM accounts WHERE id=?");
            exists.text(1, id);
            if (!exists.row()) throw Error(404, "account_not_found", "Account not found");
            const auto now = unix_seconds();
            Statement prune(impl_->db, "DELETE FROM account_backend_switches WHERE until<=? AND account_id<>?");
            prune.integer(1, now);
            prune.text(2, id);
            prune.row();
            Statement upsert(impl_->db,
                             "INSERT INTO account_backend_switches(account_id,backend,until) VALUES(?,?,?) "
                             "ON CONFLICT(account_id) DO UPDATE SET backend=excluded.backend,until=excluded.until");
            upsert.text(1, id);
            upsert.text(2, backend);
            upsert.integer(3, duration_seconds > INT64_MAX - now ? INT64_MAX : now + duration_seconds);
            upsert.row();
            exec(impl_->db, "COMMIT");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
void Store::clear_backend_switch(std::string_view id) {
    impl_->run([&] {
        Statement exists(impl_->db, "SELECT 1 FROM accounts WHERE id=?");
        exists.text(1, id);
        if (!exists.row()) throw Error(404, "account_not_found", "Account not found");
        Statement del(impl_->db, "DELETE FROM account_backend_switches WHERE account_id=?");
        del.text(1, id);
        del.row();
    });
}
std::optional<AccountProxyBinding> Store::account_proxy(std::string_view account_id) {
    return impl_->run([&]() -> std::optional<AccountProxyBinding> {
        Statement s(impl_->db,
                    "SELECT proxy_id,pinned,updated_at FROM account_proxies WHERE account=?");
        s.text(1, account_id);
        if (!s.row()) return std::nullopt;
        return AccountProxyBinding{s.str(0), sqlite3_column_int(s.p, 1) != 0,
                                   sqlite3_column_int64(s.p, 2)};
    });
}
std::unordered_map<std::string, AccountProxyBinding> Store::all_account_proxies() {
    return impl_->run([&] {
        std::unordered_map<std::string, AccountProxyBinding> result;
        Statement s(impl_->db, "SELECT account,proxy_id,pinned,updated_at FROM account_proxies");
        while (s.row()) {
            result.emplace(s.str(0),
                           AccountProxyBinding{s.str(1), sqlite3_column_int(s.p, 2) != 0,
                                               sqlite3_column_int64(s.p, 3)});
        }
        return result;
    });
}
bool Store::set_account_proxy(std::string_view account_id, std::string_view proxy_id, bool pinned) {
    if (!valid_account_proxy_id(proxy_id))
        throw Error(400, "invalid_account", "Invalid account proxy_id");
    return impl_->run([&]() -> bool {
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            Statement exists(impl_->db, "SELECT 1 FROM accounts WHERE id=?");
            exists.text(1, account_id);
            if (!exists.row())
                throw Error(404, "account_not_found", "Account not found");
            bool changed = false;
            if (proxy_id.empty()) {
                Statement del(impl_->db, "DELETE FROM account_proxies WHERE account=?");
                del.text(1, account_id);
                del.row();
                changed = true;
            } else {
                Statement upsert(impl_->db,
                                 "INSERT INTO account_proxies(account,proxy_id,pinned,updated_at) "
                                 "VALUES(?,?,?,?) ON CONFLICT(account) DO UPDATE SET "
                                 "proxy_id=excluded.proxy_id,pinned=excluded.pinned,updated_at=excluded.updated_at "
                                 "WHERE excluded.pinned=1 OR account_proxies.pinned=0");
                upsert.text(1, account_id);
                upsert.text(2, proxy_id);
                upsert.integer(3, pinned ? 1 : 0);
                upsert.integer(4, unix_seconds());
                const int before_changes = sqlite3_total_changes(impl_->db);
                upsert.row();
                changed = sqlite3_total_changes(impl_->db) > before_changes;
            }
            exec(impl_->db, "COMMIT");
            return changed;
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
std::size_t Store::adopt_backends(std::string_view backend) {
    return impl_->run([&] {
        Statement s(impl_->db, "UPDATE fingerprints SET backend=? WHERE backend=''");
        s.text(1, backend);
        s.row();
        return static_cast<std::size_t>(sqlite3_changes(impl_->db));
    });
}
std::size_t Store::migrated_cloakbrowser_backends() const { return impl_->migrated_cloakbrowser; }
std::vector<std::string> Store::stored_backends() {
    return impl_->run([&] {
        std::vector<std::string> result;
        Statement s(impl_->db, stored_backends_query);
        while (s.row()) result.push_back(s.str(0));
        return result;
    });
}
std::vector<std::string> stored_backends(const fs::path &directory) {
    const auto path = directory / "state.sqlite3";
    std::error_code error;
    if (!fs::is_regular_file(path, error)) return {};
    sqlite3 *db = nullptr;
    std::vector<std::string> result;
    if (sqlite3_open_v2(sqlite_path(path).c_str(), &db, SQLITE_OPEN_READONLY | SQLITE_OPEN_NOMUTEX, nullptr) == SQLITE_OK) {
        sqlite3_busy_timeout(db, 5000);
        try {
            Statement s(db, stored_backends_query);
            while (s.row()) {
                auto backend = s.str(0);
                if (backend == "cloakbrowser") backend = "auto";
                if (std::find(result.begin(), result.end(), backend) == result.end())
                    result.push_back(std::move(backend));
            }
        } catch (const Error &) {
            // A database from before per-account backends: every account is unsettled.
            result = {""};
        }
    }
    sqlite3_close(db);
    return result;
}
std::string Store::identity_secret() {
    return impl_->run([&] {
        Statement create(impl_->db, "INSERT OR IGNORE INTO settings(k,v) VALUES('identity_secret',?)");
        create.text(1, random_hex(32));
        create.row();
        Statement s(impl_->db, "SELECT v FROM settings WHERE k='identity_secret'");
        s.row();
        return s.str(0);
    });
}
json::array Store::account_status(const std::optional<Config> &config) {
    Config effective_cfg;
    if (config) effective_cfg = *config;
    else effective_cfg.data_dir = impl_->directory;
    const bool camoufox_ready = firefox_backend_ready("camoufox", effective_cfg);
    const bool spidermonkey_ready = firefox_backend_ready("spidermonkey", effective_cfg);
    return impl_->run([&] {
        const auto now = unix_seconds();
        std::map<std::string, BackendSwitch, std::less<>> switches;
        {
            Statement sw(impl_->db, "SELECT account_id,backend,until FROM account_backend_switches WHERE until>?");
            sw.integer(1, now);
            while (sw.row()) switches.emplace(sw.str(0), BackendSwitch{sw.str(1), sqlite3_column_int64(sw.p, 2)});
        }
        std::map<std::string, std::pair<std::string, std::int64_t>, std::less<>> tiers;
        {
            Statement t(impl_->db, "SELECT account,tier,checked_at FROM account_tiers");
            while (t.row()) tiers.emplace(t.str(0), std::pair{t.str(1), sqlite3_column_int64(t.p, 2)});
        }
        std::map<std::string, json::array, std::less<>> usage;
        {
            Statement u(impl_->db, "SELECT account,model,requests,tokens,exhausted FROM daily_usage WHERE day=? "
                                   "ORDER BY account,model");
            u.integer(1, browser_detail::pacific_quota_day(now));
            while (u.row())
                usage[u.str(0)].push_back(json::object{{"model", u.str(1)},
                                                       {"requests", sqlite3_column_int64(u.p, 2)},
                                                       {"tokens", sqlite3_column_int64(u.p, 3)},
                                                       {"exhausted", sqlite3_column_int(u.p, 4) != 0}});
        }
        json::array rows;
        Statement s(impl_->db, "SELECT id,name,email,auth_user,state,disabled,expired FROM "
                               "accounts ORDER BY rowid");
        while (s.row()) {
            const auto id = s.str(0);
            auto o = summary(decode(s));
            o["expired"] = sqlite3_column_int(s.p, 6) != 0;
            if (const auto tier = tiers.find(id); tier != tiers.end()) {
                o["benefit_tier"] = tier->second.first;
                o["benefit_tier_at"] = tier->second.second;
            } else {
                o["benefit_tier"] = "";
                o["benefit_tier_at"] = 0;
            }
            const auto used = usage.find(id);
            o["daily_usage"] = used != usage.end() ? used->second : json::array{};
            json::array failures;
            Statement f(impl_->db, "SELECT model,until,count,kind FROM failures WHERE account=?");
            f.text(1, id);
            while (f.row())
                failures.push_back(json::object{{"model", f.str(0)},
                                                {"until", sqlite3_column_int64(f.p, 1)},
                                                {"count", sqlite3_column_int(f.p, 2)},
                                                {"kind", f.str(3)}});
            o["failures"] = failures;
            Statement fp(impl_->db, "SELECT seed,timezone,locale,firefox,backend FROM fingerprints WHERE account=?");
            fp.text(1, id);
            if (fp.row()) {
                o["fingerprint"] = json::object{{"seed", sqlite3_column_int64(fp.p, 0)},
                                                {"timezone", fp.str(1)}, {"locale", fp.str(2)}};
                // As firefox_identity(): an identity drawn for an older seed is retired.
                boost::system::error_code error;
                const auto identity = fp.str(3).empty() ? json::value() : json::parse(fp.str(3), error);
                const auto seed = identity.is_object() ? identity.as_object().if_contains("seed") : nullptr;
                o["firefox_identity"] = !error && seed && (seed->is_int64() || seed->is_uint64()) &&
                                        seed->to_number<std::int64_t>() == sqlite3_column_int64(fp.p, 0);
                const auto stored = fp.str(4);
                o["backend"] = stored;
                if (stored == "auto") {
                    const auto found = switches.find(id);
                    if (found != switches.end() &&
                        ((found->second.backend == "camoufox" && camoufox_ready) ||
                         (found->second.backend == "spidermonkey" && spidermonkey_ready))) {
                        o["effective_backend"] = found->second.backend;
                        o["backend_switched_until"] = found->second.until;
                    } else {
                        o["effective_backend"] =
                            std::string(effective_backend({}, effective_cfg.default_account_backend));
                    }
                } else if (!stored.empty()) {
                    o["effective_backend"] =
                        std::string(effective_backend(stored, effective_cfg.default_account_backend));
                } else {
                    o["effective_backend"] =
                        config ? std::string(effective_backend("", config->default_account_backend))
                               : std::string{};
                }
            }
            rows.push_back(o);
        }
        return rows;
    });
}
void Store::set_benefit_tier(std::string_view id, std::string_view tier) {
    if (!known_tier(tier)) return;
    impl_->run([&] {
        // An account removed meanwhile has nothing to record.
        Statement s(impl_->db, "INSERT INTO account_tiers(account,tier,checked_at) SELECT id,?,? FROM accounts WHERE id=? "
                               "ON CONFLICT(account) DO UPDATE SET tier=excluded.tier,checked_at=excluded.checked_at");
        s.text(1, tier);
        s.integer(2, unix_seconds());
        s.text(3, id);
        s.row();
    });
}
std::string Store::benefit_tier(std::string_view id) {
    return impl_->run([&] {
        Statement s(impl_->db, "SELECT tier FROM account_tiers WHERE account=?");
        s.text(1, id);
        return s.row() ? s.str(0) : std::string();
    });
}
json::object Store::create_key(std::string name) {
    auto secret = "sk-ais2api-" + random_hex(32);
    auto id = "key_" + random_hex(8);
    impl_->run([&] {
        Statement s(impl_->db, "INSERT INTO keys VALUES(?,?,?,?)");
        s.text(1, id);
        s.text(2, name);
        s.text(3, sha256(secret));
        s.integer(4, unix_seconds());
        s.row();
    });
    return {{"id", id}, {"name", name}, {"secret", secret}};
}
json::array Store::keys() {
    return impl_->run([&] {
        json::array rows;
        Statement s(impl_->db, "SELECT id,name,created FROM keys ORDER BY created,id");
        while (s.row())
            rows.push_back(json::object{
                {"id", s.str(0)}, {"name", s.str(1)}, {"created", sqlite3_column_int64(s.p, 2)}});
        return rows;
    });
}
void Store::revoke_key(std::string_view id) {
    impl_->run([&] {
        Statement s(impl_->db, "DELETE FROM keys WHERE id=?");
        s.text(1, id);
        s.row();
    });
}
std::optional<std::string> Store::authenticate(std::string_view secret) {
    return impl_->run([&]() -> std::optional<std::string> {
        Statement s(impl_->db, "SELECT id FROM keys WHERE hash=?");
        s.text(1, sha256(secret));
        if (s.row())
            return s.str(0);
        return {};
    });
}
json::object Store::create_managed_key(std::string name) {
    if (name.empty()) name = "API key";
    if (name.size() > 200) throw Error(400, "invalid_key", "Key name must contain at most 200 bytes");
    auto secret = "sk-ais2api-" + random_hex(32);
    auto id = "managed_" + random_hex(8);
    auto created = unix_seconds();
    impl_->run([&] {
        Statement s(impl_->db, "INSERT INTO managed_keys(id,name,hash,created) VALUES(?,?,?,?)");
        s.text(1, id); s.text(2, name); s.text(3, sha256(secret)); s.integer(4, created); s.row();
    });
    return {{"id", id}, {"name", name}, {"secret", secret}, {"created", created}};
}
json::array Store::managed_keys() {
    return impl_->run([&] {
        json::array out;
        Statement s(impl_->db, "SELECT id,name,created FROM managed_keys ORDER BY rowid");
        while (s.row()) out.push_back(json::object{{"id", s.str(0)}, {"name", s.str(1)}, {"created", sqlite3_column_int64(s.p, 2)}});
        return out;
    });
}
void Store::rename_managed_key(std::string_view id, std::string name) {
    if (name.empty() || name.size() > 200) throw Error(400, "invalid_key", "Key name must contain 1 to 200 bytes");
    impl_->run([&] {
        Statement s(impl_->db, "UPDATE managed_keys SET name=? WHERE id=?");
        s.text(1, name); s.text(2, id); s.row();
        if (!sqlite3_changes(impl_->db)) throw Error(404, "key_not_found", "Key not found");
    });
}
void Store::revoke_managed_key(std::string_view id) {
    impl_->run([&] {
        Statement s(impl_->db, "DELETE FROM managed_keys WHERE id=?");
        s.text(1, id); s.row();
        if (!sqlite3_changes(impl_->db)) throw Error(404, "key_not_found", "Key not found");
    });
}
std::optional<std::string> Store::authenticate_managed(std::string_view secret) {
    if (secret.empty() || secret.size() > 4096) return {};
    return impl_->run([&]() -> std::optional<std::string> {
        Statement s(impl_->db, "SELECT id FROM managed_keys WHERE hash=?");
        s.text(1, sha256(secret));
        if (s.row()) return s.str(0);
        return {};
    });
}
void Store::set_tool_registry_size(std::size_t limit) {
    impl_->tool_registry_limit.store(std::clamp<std::size_t>(limit, 64u, 65536u),
                                     std::memory_order_relaxed);
}
std::size_t Store::tool_registry_size() const {
    return impl_->tool_registry_limit.load(std::memory_order_relaxed);
}
void Store::put_tool(std::string_view principal, std::string_view call,
                     const json::object &metadata) {
    impl_->run([&] {
        if (principal.empty() || call.empty())
            throw Error(400, "invalid_tool", "Principal and call ID required");
        const auto limit = static_cast<std::int64_t>(
            impl_->tool_registry_limit.load(std::memory_order_relaxed));
        exec(impl_->db, "BEGIN IMMEDIATE");
        try {
            Statement clean(impl_->db, "DELETE FROM tools WHERE created<=?");
            clean.integer(1, unix_seconds() - 86400);
            clean.row();
            impl_->flush_tool_touches();
            Statement s(impl_->db, "INSERT INTO tools VALUES(?,?,?,?,?) ON "
                                   "CONFLICT(principal,call_id) DO UPDATE SET "
                                   "metadata=excluded.metadata,created=excluded."
                                   "created,touched=excluded.touched");
            s.text(1, principal);
            s.text(2, call);
            s.text(3, json::serialize(metadata));
            s.integer(4, unix_seconds());
            s.integer(5, impl_->next_tool_touch());
            s.row();
            Statement prune(impl_->db,
                            "DELETE FROM tools WHERE rowid IN(SELECT rowid FROM tools ORDER BY "
                            "touched DESC,rowid DESC LIMIT -1 OFFSET ?)");
            prune.integer(1, limit);
            prune.row();
            exec(impl_->db, "COMMIT;");
        } catch (...) {
            exec(impl_->db, "ROLLBACK");
            throw;
        }
    });
}
std::optional<json::object> Store::get_tool(std::string_view principal, std::string_view call) {
    return impl_->run([&]() -> std::optional<json::object> {
        Statement s(impl_->db, "SELECT metadata FROM tools WHERE principal=? AND "
                               "call_id=? AND created>?");
        s.text(1, principal);
        s.text(2, call);
        s.integer(3, unix_seconds() - 86400);
        if (!s.row())
            return {};
        auto result = json::parse(s.str(0)).as_object();
        // Record read-path LRU refresh in memory without writing to SQLite;
        // flushed inside the next put_tool() transaction before eviction.
        const auto limit = impl_->tool_registry_limit.load(std::memory_order_relaxed);
        if (impl_->pending_tool_touches.size() < limit) {
            impl_->pending_tool_touches[{std::string(principal), std::string(call)}] =
                impl_->next_tool_touch();
        }
        return result;
    });
}
fs::path usage_backup_path(const fs::path &target) {
    auto name = target.stem();
    name += "-usage";
    name += target.extension();
    return target.parent_path() / name;
}
namespace {
void backup_database(sqlite3 *source, const fs::path &target) {
    create_secret_file(target);
    sqlite3 *dest = nullptr;
    if (sqlite3_open(sqlite_path(target).c_str(), &dest) != SQLITE_OK) {
        if (dest)
            sqlite3_close(dest);
        std::error_code ignored;
        fs::remove(target, ignored);
        throw Error(500, "backup", "Cannot open backup target");
    }
    auto b = sqlite3_backup_init(dest, "main", source, "main");
    if (!b) {
        sqlite3_close(dest);
        std::error_code ignored;
        fs::remove(target, ignored);
        throw Error(500, "backup", "Cannot initialize database backup");
    }
    auto rc = sqlite3_backup_step(b, -1);
    auto end = sqlite3_backup_finish(b);
    sqlite3_close(dest);
    if (rc != SQLITE_DONE || end != SQLITE_OK) {
        std::error_code ignored;
        fs::remove(target, ignored);
        throw Error(500, "backup", "Database backup failed");
    }
}
} // namespace
std::uint64_t Store::state_version() const {
    return impl_->change_version.load(std::memory_order_acquire);
}
void Store::backup(const fs::path &target) {
    const auto usage_target = usage_backup_path(target);
    for (auto &path : {target, usage_target})
        if (fs::exists(path) || fs::is_symlink(fs::symlink_status(path)))
            throw Error(409, "backup_exists", "Backup target already exists");
    if (const auto parent = target.parent_path(); !parent.empty() && !fs::exists(parent))
        fs::create_directories(parent);
    impl_->run([&] { backup_database(impl_->db, target); });
    try {
        impl_->usage->run([&] { backup_database(impl_->usage->db, usage_target); });
    } catch (...) {
        std::error_code ignored;
        fs::remove(target, ignored);
        throw;
    }
}
} // namespace ais2api
