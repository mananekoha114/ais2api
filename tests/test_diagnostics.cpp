// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/diagnostics.hpp"
#include "ais2api/log_sources.hpp"
#include "ais2api/store.hpp"
#include <catch2/catch_test_macros.hpp>
#include <fstream>

using namespace ais2api;
namespace {
struct Directory {
    fs::path path = fs::temp_directory_path() / ("ais2api-diagnostics-" + random_hex(8));
    ~Directory() { std::error_code error; fs::remove_all(path, error); }
};
// Every source carries values the report must never contain.
DiagnosticsSources planted() {
    DiagnosticsSources sources;
    sources.platform = "windows-x64";
    sources.status = {{"running", true}, {"version", "0.1.0"}, {"build_mode", "release"}, {"uptime_seconds", 42},
                      {"active", false}, {"queued", 0}, {"ready", true},
                      {"debug_logging_active", true}, {"debug_logging_remaining_seconds", 321},
                      {"active_generation_account_id", "acc_secretid0001"}};
    sources.browser = {{"backend", "camoufox"}, {"status", "account_ready"}, {"phase", "idle"}, {"running", true},
                       {"templateCaptured", true}, {"cookieRefresh", "saved"},
                       {"bridgeSource", std::string(200, 'p') + "C:/Users/PlantedUser/bridge.js"},
                       {"proxy", {{"mode", "relay"}, {"relayError", ""}, {"url", "http://planted-proxy-host:8080"}}},
                       {"fingerprint", {{"seed", 73519}, {"timezone", "Planted/Zone"}, {"locale", "xx-PLANTED"}}},
                       {"browser", {{"name", "camoufox"}, {"version", "158.0.1-beta.41"}, {"source", "setup"},
                                    {"executable", "C:/Users/PlantedUser/camoufox.exe"}}},
                       {"identity", {{"platform", "windows"}, {"userAgent", "Mozilla/5.0 PlantedAgent"},
                                     {"gpu", {{"vendor", "PlantedVendor"}, {"renderer", "PlantedRenderer 9000"}}},
                                     {"claimsHostGpu", true}, {"canvasCovered", false}, {"hostGpu", "unchanged"},
                                     {"droppedProperties", json::array{"a", "b", "c"}}}}};
    sources.runtime = {{"build_mode", "release"}, {"browser_backend", "camoufox"}, {"browser_exists", true},
                       {"config_file", "C:/Users/PlantedUser/config.json"},
                       {"deprecations", json::array{json::object{{"code", "planted_code"}}}},
                       {"data_directory", "C:/Users/PlantedUser/data"},
                       {"fpgen_model", {{"tag", "model-2/2026"}, {"source", "setup"}, {"state", "installed"},
                                        {"directory", "C:/Users/PlantedUser/data/runtime/fpgen"}}},
                       {"camoufox", {{"source", "setup"}, {"current", "158.0.1-beta.41-windows-x64"},
                                     {"executable", "C:/Users/PlantedUser/camoufox.exe"}, {"setup_needed", false},
                                     {"bundle", {{"directory", "C:/Users/PlantedUser/bin"}, {"state", "installed"}}}}}};
    sources.config.proxy = "socks5://planted-user:planted-pass@planted-proxy-host:1080";
    sources.config.proxy_pool.enabled = true;
    sources.config.proxy_pool.failover_policy = "strict";
    sources.config.proxy_pool.proxies = {
        ProxyPoolEntry{"planted-pool-node", "Planted Node", "http://planted-user:planted-pass@planted-pool-host:8080", true, true},
        ProxyPoolEntry{"planted-disabled-node", "Planted Disabled", "socks5://planted-disabled-host:1080", false, std::nullopt},
    };
    sources.proxy_pool = {{"enabled", true}, {"failover_policy", "strict"}, {"count", 2}, {"enabled_count", 1},
                          {"healthy_count", 1}, {"unhealthy_count", 0},
                          {"leaked_url", "http://planted-user:planted-pass@planted-pool-host:8080"}};
    sources.config.logging.level = "warn";
    sources.config.logging.http_audit = "all";
    sources.config.logging.rotate_mb = 16;
    sources.config.logging.keep_files = 4;
    sources.config.logging.mirror_to_service_log = true;
    sources.debug_logging = {
        {"active", true},
        {"started_at_ms", 1798800000000},
        {"expires_at_ms", 1798800600000},
        {"duration_seconds", 600},
        {"remaining_seconds", 321},
        {"effective_level", "debug"},
        {"configured_level", "warn"},
        {"effective_http_audit", "all"},
        {"configured_http_audit", "all"},
        {"leaked_secret", "sk-planted-debug-secret"},
        {"leaked_path", "C:/Users/PlantedUser/debug.log"},
    };
    sources.config.api_key = "sk-planted-api-key";
    sources.config.admin_key = "planted-admin-key";
    sources.config.data_dir = "C:/Users/PlantedUser/data";
    sources.config.browser_executable = "C:/Users/PlantedUser/camoufox.exe";
    sources.config.model_aliases = {{"planted-alias", "gemini-x"}};
    sources.accounts = {
        json::object{{"id", "acc_secretid0001"}, {"name", "Planted Name"}, {"email", "planted@example.com"},
                     {"disabled", false}, {"expired", false}, {"firefox_identity", true}, {"backend", "auto"},
                     {"fingerprint", {{"seed", 73519}}},
                     {"failures", json::array{json::object{{"model", "*"}, {"until", 1}, {"count", 2}, {"kind", "auth"}},
                                              json::object{{"model", "planted prompt text"}, {"until", 1}, {"kind", "permission_temporary"}}}}},
        json::object{{"id", "acc_secretid0002"}, {"email", "second@example.com"}, {"disabled", true}, {"expired", true}}};
    sources.events = {{"since", 1000}, {"backends", {{"camoufox", {{"permission_denied", {{"total", 3}, {"last_7_days", 2}, {"today", 1}, {"last_at", 5}}}}}}}};
    sources.journal = {
        json::object{{"event", "account_failure"}, {"timestamp", 10}, {"account_id", "acc_secretid0002"},
                     {"request_id", "req-planted"}, {"kind", "auth"}, {"code", "upstream_auth"}},
        json::object{{"event", "session_recovery"}, {"timestamp", 11}, {"account_id", "acc_gone00000001"},
                     {"code", "permission_denied"}, {"action", "rebuild_session"}},
        json::object{{"event", "generation"}, {"timestamp", 12}, {"model", "gemini-3.1-flash-lite"}, {"error", ""}},
        json::object{{"event", "generation"}, {"timestamp", 13}, {"model", "gemini-3.1-flash-lite"},
                     {"error", "generation_failed"}, {"attempts", 3}}};
    sources.logs = {{"sources", json::array{json::object{{"id", "service"}, {"bytes", 12}, {"modified", 1700000000}, {"path", "C:/Users/PlantedUser/service.log"}}}}};
    return sources;
}
}

TEST_CASE("the diagnostics report holds allowlisted fields only", "[diagnostics]") {
    const auto report = safe_report(planted());
    const auto text = json::serialize(report);
    for (auto secret : {"Planted", "planted", "acc_secretid", "example.com", "73519", "req-planted",
                        "sk-", "admin-key", "Users", "PlantedAgent", "Renderer", "Zone", "alias"}) {
        INFO(secret);
        CHECK(text.find(secret) == std::string::npos);
    }
    CHECK(report.at("platform") == "windows-x64");
    CHECK(report.at("service").at("running") == true);
    CHECK(report.at("service").at("debug_logging_active") == true);
    CHECK(report.at("service").at("debug_logging_remaining_seconds") == 321);
    CHECK(report.at("config").at("proxy") == "socks5");
    const auto &cfg_log = report.at("config").at("logging").as_object();
    CHECK(cfg_log.size() == 5);
    CHECK(cfg_log.at("level") == "warn");
    CHECK(cfg_log.at("http_audit") == "all");
    CHECK(cfg_log.at("rotate_mb") == 16);
    CHECK(cfg_log.at("keep_files") == 4);
    CHECK(cfg_log.at("mirror_to_service_log") == true);
    const auto &dbg = report.at("debug_logging").as_object();
    CHECK(dbg.size() == 9);
    CHECK(dbg.at("active") == true);
    CHECK(dbg.at("started_at_ms") == 1798800000000);
    CHECK(dbg.at("expires_at_ms") == 1798800600000);
    CHECK(dbg.at("duration_seconds") == 600);
    CHECK(dbg.at("remaining_seconds") == 321);
    CHECK(dbg.at("effective_level") == "debug");
    CHECK(dbg.at("configured_level") == "warn");
    CHECK(dbg.at("effective_http_audit") == "all");
    CHECK(dbg.at("configured_http_audit") == "all");
    CHECK_FALSE(dbg.contains("leaked_secret"));
    CHECK_FALSE(dbg.contains("leaked_path"));
    CHECK(report.at("proxy_pool").at("enabled") == true);
    CHECK(report.at("proxy_pool").at("failover_policy") == "strict");
    CHECK(report.at("proxy_pool").at("count") == 2);
    CHECK(report.at("proxy_pool").at("enabled_count") == 1);
    CHECK(report.at("proxy_pool").at("healthy_count") == 1);
    CHECK(report.at("proxy_pool").at("unhealthy_count") == 0);
    CHECK_FALSE(report.at("proxy_pool").as_object().contains("leaked_url"));
    CHECK(report.at("runtime").at("camoufox").at("bundle_state") == "installed");
    CHECK(report.at("runtime").at("fpgen_model").at("state") == "installed");
    CHECK(report.at("runtime").at("deprecations").as_array().empty());
    CHECK(report.at("browser").at("identity").at("droppedProperties") == 3);
    CHECK(report.at("browser").at("browser").at("version") == "158.0.1-beta.41");
    CHECK(report.at("events").at("backends").at("camoufox").at("permission_denied").at("total") == 3);
    const auto &accounts = report.at("accounts").as_array();
    REQUIRE(accounts.size() == 2);
    CHECK(accounts[0].at("label") == "account-1");
    CHECK(accounts[0].at("backend") == "auto");
    CHECK(accounts[0].at("cooldowns").as_array()[0].at("scope") == "account");
    CHECK(accounts[0].at("cooldowns").as_array()[1].at("model") == "other");
    CHECK(accounts[1].at("expired") == true);
    const auto &recent = report.at("recent").as_array();
    REQUIRE(recent.size() == 3);
    CHECK(recent[0].at("account") == "account-2");
    CHECK(recent[1].at("account") == "removed");
    CHECK(recent[2].at("error") == "generation_failed");
    CHECK(report.at("logs").as_array()[0].as_object().size() == 3);
    CHECK(report.at("logs").as_array()[0].at("modified") == 1700000000);
    CHECK(report.at("format") == 2);
}

TEST_CASE("the SpiderMonkey backend's state is reported without its identity", "[diagnostics]") {
    auto sources = planted();
    sources.browser = {{"backend", "spidermonkey"}, {"status", "gateway_ready"}, {"phase", "ready"}, {"running", true},
                       {"pageLoaded", true}, {"vmsStarted", 2}, {"claimedFirefox", "152"}, {"network", "curl-impersonate"},
                       {"networkStack", "libcurl/8.23.0-IMPERSONATE BoringSSL nghttp2/1.63.0"}, {"benefitTier", "free"}, {"vm", {{"ageSeconds", 30}, {"interpreter", "abcdefABCDEF"}, {"program", "planted program"}}},
                       {"host", {{"dom", "d1"}, {"host", "h1"}, {"shape", "s1"}, {"spidermonkey", "152.0.4"}, {"path", "C:/Users/PlantedUser"}}},
                       {"identity", {{"platform", "linux"}, {"userAgent", "Mozilla/5.0 PlantedAgent"}}}};
    const auto report = safe_report(sources);
    const auto text = json::serialize(report);
    for (auto secret : {"Planted", "planted", "Users"}) {
        INFO(secret);
        CHECK(text.find(secret) == std::string::npos);
    }
    const auto &browser = report.at("browser");
    CHECK(browser.at("network") == "curl-impersonate");
    CHECK(browser.at("networkStack") == "libcurl/8.23.0-IMPERSONATE BoringSSL nghttp2/1.63.0");
    CHECK(browser.at("claimedFirefox") == "152");
    CHECK(browser.at("vmsStarted") == 2);
    CHECK(browser.at("vm").as_object() == json::object{{"ageSeconds", 30}, {"interpreter", "abcdefABCDEF"}});
    CHECK(browser.at("host").at("spidermonkey") == "152.0.4");
    CHECK(browser.at("identity").at("platform") == "linux");
}

TEST_CASE("a report without a running service says so", "[diagnostics]") {
    DiagnosticsSources sources;
    const auto report = safe_report(sources);
    CHECK(report.at("service").at("running") == false);
    CHECK(report.at("browser").at("status") == "not_running");
    CHECK(report.at("config").at("proxy") == "none");
    CHECK(report.at("platform") == "unsupported");
}

TEST_CASE("recent failure records keep the newest failures in order", "[diagnostics]") {
    Directory dir;
    logs::Journal journal(dir.path);
    for (int i = 0; i < 700; ++i) {
        journal.append({{"event", "generation_attempt"}, {"sequence", i}});
        journal.append({{"event", i % 2 ? "account_failure" : "generation"}, {"sequence", i},
                        {"error", i % 4 == 0 ? "" : "upstream_auth"}});
    }
    const auto records = recent_failure_records(journal, 50);
    REQUIRE(records.size() == 50);
    CHECK(records.back().at("sequence") == 699);
    for (const auto &record : records) CHECK(string_or(record.as_object(), "event") != "generation_attempt");
    CHECK(recent_failure_records(journal, 50).size() == 50);
}

TEST_CASE("the timeline keeps allowlisted fields and labels accounts and requests", "[diagnostics]") {
    auto sources = planted();
    sources.timeline = {
        json::object{{"event", "listening"}, {"timestamp", 1}, {"bind", "203.0.113.7"}, {"port", 18461}},
        json::object{{"event", "http_request"}, {"timestamp", 2}, {"category", "openai"}, {"status", 200},
                     {"error", ""}, {"path", "/v1/chat/completions?key=planted-query"}},
        json::object{{"event", "generation_attempt"}, {"timestamp", 3}, {"request_id", "req-planted-a"},
                     {"account_id", "acc_secretid0002"}, {"attempt", 1}},
        json::object{{"event", "account_failure"}, {"timestamp", 4}, {"request_id", "req-planted-a"},
                     {"account_id", "acc_secretid0002"}, {"kind", "auth"}, {"code", "upstream_auth"},
                     {"detail", "planted@example.com was refused"}},
        json::object{{"event", "generation"}, {"timestamp", 5}, {"request_id", "req-planted-a"},
                     {"model", "gemini-3.1-flash-lite"}, {"stream", true}, {"queue_ms", 3}, {"generation_ms", 900},
                     {"attempts", 2}, {"error", "upstream_auth"}},
        json::object{{"event", "generation"}, {"timestamp", 6}, {"request_id", "req-planted-b"},
                     {"model", "planted prompt text"}, {"error", ""}},
        json::object{{"event", "generation_parameters_ignored"}, {"timestamp", 7}, {"request_id", "req-planted-b"},
                     {"parameters", json::array{"planted_parameter", "logit_bias"}},
                     {"reason", "No verified private upstream mapping"}},
        json::object{{"event", "model_discovery_not_scheduled"}, {"timestamp", 8},
                     {"reason", "C:/Users/PlantedUser/data is locked"}},
        json::object{{"event", "cookie_import"}, {"timestamp", 9}, {"request_id", "req-planted-c"},
                     {"imported_count", 2}, {"elapsed_ms", 40}, {"emails", json::array{"planted@example.com"}}},
        json::object{{"event", "future_private_event"}, {"timestamp", 10}, {"account_id", "acc_secretid0001"},
                     {"secret", "sk-planted-api-key"}},
        json::object{{"event", "Planted Event!"}, {"timestamp", 11}},
        json::object{{"event", "session_recovery"}, {"timestamp", 12}, {"account_id", "acc_gone00000001"},
                     {"code", "permission_denied"}, {"action", "rebuild_session"}}};
    sources.journal = {
        json::object{{"event", "account_failure"}, {"timestamp", 4}, {"request_id", "req-planted-a"},
                     {"account_id", "acc_secretid0002"}, {"kind", "auth"}, {"code", "upstream_auth"}},
        json::object{{"event", "browser_failure"}, {"timestamp", 0}, {"request_id", "req-planted-old"},
                     {"code", "browser_start"}}};
    const auto report = safe_report(sources);
    const auto text = json::serialize(report);
    for (auto secret : {"Planted", "planted", "acc_secretid", "acc_gone", "example.com", "req-", "sk-", "203.0.113",
                        "18461", "Users", "key=", "logit_bias", "No verified"}) {
        INFO(secret);
        CHECK(text.find(secret) == std::string::npos);
    }
    const auto &timeline = report.at("timeline").as_array();
    REQUIRE(timeline.size() == 12);
    CHECK(timeline[0].as_object() == json::object{{"event", "listening"}, {"timestamp", 1}});
    CHECK(timeline[1].at("category") == "openai");
    CHECK(timeline[1].at("status") == 200);
    CHECK_FALSE(timeline[1].as_object().contains("path"));
    CHECK(timeline[2].at("account") == "account-2");
    CHECK(timeline[2].at("request") == "r1");
    CHECK(timeline[3].at("code") == "upstream_auth");
    CHECK(timeline[3].at("request") == "r1");
    CHECK_FALSE(timeline[3].as_object().contains("detail"));
    CHECK(timeline[4].at("request") == "r1");
    CHECK(timeline[4].at("model") == "gemini-3.1-flash-lite");
    CHECK(timeline[4].at("generation_ms") == 900);
    CHECK(timeline[4].at("stream") == true);
    CHECK(timeline[5].at("request") == "r2");
    CHECK(timeline[5].at("model") == "other");
    CHECK(timeline[6].at("parameters") == 2);
    CHECK(timeline[6].at("request") == "r2");
    CHECK(timeline[7].as_object() == json::object{{"event", "model_discovery_not_scheduled"}, {"timestamp", 8}});
    CHECK(timeline[8].at("imported_count") == 2);
    CHECK_FALSE(timeline[8].as_object().contains("emails"));
    CHECK(timeline[9].as_object() == json::object{{"event", "future_private_event"}, {"timestamp", 10}});
    CHECK(timeline[10].as_object() == json::object{{"event", "other"}, {"timestamp", 11}});
    CHECK(timeline[11].at("account") == "removed");
    // A failure shares its request's label with the timeline; one older than
    // the timeline gets the next label.
    const auto &recent = report.at("recent").as_array();
    REQUIRE(recent.size() == 2);
    CHECK(recent[0].at("request") == "r1");
    CHECK(recent[1].at("request") == "r4");
}

TEST_CASE("one pass over the journal keeps the newest failures and timeline", "[diagnostics]") {
    Directory dir;
    logs::Journal journal(dir.path);
    for (int i = 0; i < 400; ++i) {
        journal.append({{"event", "generation_attempt"}, {"sequence", i}});
        journal.append({{"event", "account_failure"}, {"sequence", i}});
    }
    const auto excerpt = recent_journal_records(journal);
    REQUIRE(excerpt.timeline.size() == 300);
    REQUIRE(excerpt.failures.size() == 50);
    CHECK(excerpt.timeline.front().at("sequence") == 250);
    CHECK(excerpt.timeline.back().at("sequence") == 399);
    CHECK(string_or(excerpt.timeline.back().as_object(), "event") == "account_failure");
    CHECK(excerpt.failures.front().at("sequence") == 350);
    for (const auto &record : excerpt.failures) CHECK(string_or(record.as_object(), "event") == "account_failure");
    CHECK(recent_journal_records(journal, 0, 10).failures.empty());
    CHECK(recent_journal_records(journal, 10, 0).timeline.empty());
}

TEST_CASE("log sources report when each was last written", "[diagnostics]") {
    Directory dir;
    fs::create_directories(dir.path / "logs");
    for (auto name : {"service.log", "logs/camoufox-0123456789ab.log"}) {
        std::ofstream out(dir.path / name);
        out << "line\n";
    }
    const auto before = static_cast<std::int64_t>(unix_seconds());
    const auto listed = log_sources(dir.path);
    const auto &sources = listed.at("sources").as_array();
    REQUIRE(sources.size() == 2);
    for (const auto &source : sources) {
        INFO(json::serialize(source));
        const auto modified = source.at("modified").to_number<std::int64_t>();
        CHECK(modified >= before - 60);
        CHECK(modified <= before + 60);
    }
}

TEST_CASE("backend events count per day and reset with the statistics", "[diagnostics]") {
    Directory dir;
    {
        Store store(dir.path);
        store.record_backend_event("camoufox", "permission_denied");
        store.record_backend_event("camoufox", "permission_denied");
        store.record_backend_event("spidermonkey", "login_redirect");
    }
    Store store(dir.path);
    auto events = store.backend_events();
    const auto &camoufox = events.at("backends").at("camoufox").at("permission_denied").as_object();
    CHECK(camoufox.at("total") == 2);
    CHECK(camoufox.at("today") == 2);
    CHECK(camoufox.at("last_7_days") == 2);
    CHECK(events.at("backends").at("spidermonkey").at("login_redirect").at("total") == 1);
    store.reset_stats();
    CHECK(store.backend_events().at("backends").as_object().empty());
}

TEST_CASE("generation_stream_terminal keeps only allowlisted timing fields in timeline", "[diagnostics]") {
    auto sources = planted();
    sources.timeline = {
        json::object{{"event", "generation_stream_terminal"},
                     {"timestamp", 20},
                     {"request_id", "req-planted-stream"},
                     {"account_id", "acc_secretid0001"},
                     {"backend", "camoufox"},
                     {"round", 1},
                     {"reason", "PROHIBITED_CONTENT"},
                     {"parser_complete", false},
                     {"early_closed", true},
                     {"idle_before_terminal_ms", 420},
                     {"terminal_to_done_ms", 105},
                     {"text", "planted private content"},
                     {"detail", "C:/Users/PlantedUser/secret"}}};
    const auto report = safe_report(sources);
    const auto text = json::serialize(report);
    for (auto secret : {"Planted", "planted", "acc_secretid", "req-planted", "Users"}) {
        INFO(secret);
        CHECK(text.find(secret) == std::string::npos);
    }
    const auto &timeline = report.at("timeline").as_array();
    REQUIRE(timeline.size() == 1);
    const auto &entry = timeline[0].as_object();
    CHECK(entry.at("event") == "generation_stream_terminal");
    CHECK(entry.at("timestamp") == 20);
    CHECK(entry.at("account") == "account-1");
    CHECK(entry.at("request") == "r1");
    CHECK(entry.at("backend") == "camoufox");
    CHECK(entry.at("round") == 1);
    CHECK(entry.at("reason") == "PROHIBITED_CONTENT");
    CHECK(entry.at("parser_complete") == false);
    CHECK(entry.at("early_closed") == true);
    CHECK(entry.at("idle_before_terminal_ms") == 420);
    CHECK(entry.at("terminal_to_done_ms") == 105);
    CHECK_FALSE(entry.contains("text"));
    CHECK_FALSE(entry.contains("detail"));
    CHECK_FALSE(entry.contains("account_id"));
    CHECK_FALSE(entry.contains("request_id"));
}

TEST_CASE("cooldown, retry, congestion, and probe events keep only safe allowlisted diagnostic fields",
          "[diagnostics][cooldown]") {
    auto sources = planted();
    sources.timeline = {
        json::object{{"event", "account_failure"},
                     {"timestamp", 30},
                     {"request_id", "req-planted-cd"},
                     {"account_id", "acc_secretid0001"},
                     {"kind", "rate_limit_model"},
                     {"code", "rate_limit"},
                     {"upstream_status", 429},
                     {"rpc_code", 8},
                     {"quota_scope", "unknown"},
                     {"retry_after", 12},
                     {"cooldown_seconds", 12},
                     {"daily_exhausted_estimate", false},
                     {"cooldown_disabled", false},
                     {"raw_body", "planted secret upstream body"}},
        json::object{{"event", "upstream_retry"},
                     {"timestamp", 31},
                     {"request_id", "req-planted-cd"},
                     {"account_id", "acc_secretid0001"},
                     {"code", "upstream_capacity"},
                     {"upstream_status", 429},
                     {"rpc_code", 8},
                     {"quota_scope", "capacity"},
                     {"retry_after", 3},
                     {"delay_ms", 2950},
                     {"congestion", true},
                     {"detail", "planted raw detail"}},
        json::object{{"event", "upstream_congestion"},
                     {"timestamp", 32},
                     {"request_id", "req-planted-cd"},
                     {"reason", "mixed_503_429"},
                     {"code", "upstream_error"},
                     {"reverted_accounts", 1},
                     {"window_seconds", 30},
                     {"message", "planted upstream error text"}},
        json::object{{"event", "cooldown_probe"},
                     {"timestamp", 33},
                     {"request_id", "req-planted-cd"},
                     {"account_id", "acc_secretid0001"},
                     {"kind", "rate_limit_model"},
                     {"cookie", "planted-cookie"}}};
    const auto report = safe_report(sources);
    const auto text = json::serialize(report);
    for (auto secret : {"planted", "Planted", "acc_secretid", "req-planted"}) {
        INFO(secret);
        CHECK(text.find(secret) == std::string::npos);
    }
    const auto &timeline = report.at("timeline").as_array();
    REQUIRE(timeline.size() == 4);
    CHECK(timeline[0].as_object().at("upstream_status") == 429);
    CHECK(timeline[0].as_object().at("rpc_code") == 8);
    CHECK(timeline[0].as_object().at("cooldown_seconds") == 12);
    CHECK(timeline[0].as_object().at("cooldown_disabled") == false);
    CHECK_FALSE(timeline[0].as_object().contains("raw_body"));

    CHECK(timeline[1].as_object().at("event") == "upstream_retry");
    CHECK(timeline[1].as_object().at("delay_ms") == 2950);
    CHECK(timeline[1].as_object().at("congestion") == true);
    CHECK_FALSE(timeline[1].as_object().contains("detail"));

    CHECK(timeline[2].as_object().at("event") == "upstream_congestion");
    CHECK(timeline[2].as_object().at("reason") == "mixed_503_429");
    CHECK(timeline[2].as_object().at("reverted_accounts") == 1);
    CHECK(timeline[2].as_object().at("window_seconds") == 30);
    CHECK_FALSE(timeline[2].as_object().contains("message"));

    CHECK(timeline[3].as_object().at("event") == "cooldown_probe");
    CHECK(timeline[3].as_object().at("kind") == "rate_limit_model");
    CHECK_FALSE(timeline[3].as_object().contains("cookie"));

    // upstream_congestion is also included in recent_failure_records.
    Directory dir;
    logs::Journal journal(dir.path);
    journal.append(json::object{{"event", "upstream_congestion"},
                                {"timestamp", 40},
                                {"reason", "multi_account_429"},
                                {"code", "rate_limit"},
                                {"reverted_accounts", 1},
                                {"window_seconds", 30}});
    const auto failures = recent_failure_records(journal, 10);
    REQUIRE(failures.size() == 1);
    CHECK(failures[0].as_object().at("event") == "upstream_congestion");
}

TEST_CASE("P1 enriched generation, attempt_failed, backend events keep safe fields and pass planted privacy checks",
          "[diagnostics]") {
    auto sources = planted();
    sources.timeline = {
        json::object{{"event", "generation_attempt"},
                     {"level", "info"},
                     {"timestamp", 50},
                     {"request_id", "req-planted-p1"},
                     {"account_id", "acc_secretid0001"},
                     {"model", "gemini-3.1-flash-lite"},
                     {"backend", "spidermonkey"},
                     {"attempt", 1},
                     {"probed", "rate_limit_model"},
                     {"hostGpu", "Planted RTX 9999"}},
        json::object{{"event", "generation_attempt_failed"},
                     {"level", "warn"},
                     {"timestamp", 51},
                     {"request_id", "req-planted-p1"},
                     {"account_id", "acc_secretid0001"},
                     {"model", "gemini-3.1-flash-lite"},
                     {"backend", "spidermonkey"},
                     {"attempt", 1},
                     {"round", 1},
                     {"elapsed_ms", 410},
                     {"status", 502},
                     {"code", "proxy_failed"},
                     {"upstream_status", 0},
                     {"rpc_code", 0},
                     {"quota_scope", "unknown"},
                     {"phase", "proxy_connect"},
                     {"network_detail", "proxy_auth"},
                     {"action", "fail"},
                     {"delivered", false},
                     {"proxy_url", "http://planted-user:planted-pass@planted-proxy:8080"}},
        json::object{{"event", "generation"},
                     {"level", "error"},
                     {"timestamp", 52},
                     {"request_id", "req-planted-p1"},
                     {"account_id", "acc_secretid0001"},
                     {"model", "gemini-3.1-flash-lite"},
                     {"backend", "spidermonkey"},
                     {"endpoint", "chat_completions"},
                     {"stream", true},
                     {"ttft_ms", 120},
                     {"input_tokens", 50},
                     {"output_tokens", 20},
                     {"thought_tokens", 5},
                     {"finish_reason", "STOP"},
                     {"attempts", 1},
                     {"rounds", 1},
                     {"error", "proxy_failed"},
                     {"http_status", 502},
                     {"upstream_status", 0},
                     {"rpc_code", 0},
                     {"phase", "proxy_connect"},
                     {"network_detail", "proxy_auth"},
                     {"prompt", "planted private prompt"}},
        json::object{{"event", "http_request"},
                     {"level", "warn"},
                     {"timestamp", 53},
                     {"category", "management"},
                     {"method", "GET"},
                     {"route", "/api/admin/v1/accounts/:id"},
                     {"status", 404},
                     {"elapsed_ms", 4},
                     {"error", "not_found"}},
        json::object{{"event", "http_request"},
                     {"level", "warn"},
                     {"timestamp", 54},
                     {"category", "http"},
                     {"method", "GET"},
                     {"route", "/v1/models?key=planted-secret"},
                     {"status", 401},
                     {"elapsed_ms", 1},
                     {"error", "authentication"}},
        json::object{{"event", "spidermonkey_redirect"},
                     {"level", "debug"},
                     {"timestamp", 55},
                     {"status", 302},
                     {"to", "accounts.google.com/auth/planted-path"}},
        json::object{{"event", "camoufox_identity"},
                     {"level", "info"},
                     {"timestamp", 56},
                     {"account_id", "acc_secretid0001"},
                     {"stored", true},
                     {"claims_host_gpu", false},
                     {"canvas_covered", true},
                     {"hostGpu", "Planted GPU String"}},
        json::object{{"event", "camoufox_properties_dropped"},
                     {"level", "warn"},
                     {"timestamp", 57},
                     {"properties", json::array{"planted.prop.a", "planted.prop.b"}}},
        json::object{{"event", "backend_migrated"},
                     {"level", "info"},
                     {"timestamp", 58},
                     {"from", "cloakbrowser"},
                     {"to", "auto"},
                     {"count", 2}}};
    sources.journal = sources.timeline;

    const auto report = safe_report(sources);
    const auto text = json::serialize(report);
    for (auto secret : {"Planted", "planted", "acc_secretid", "req-planted", "example.com"}) {
        INFO(secret);
        CHECK(text.find(secret) == std::string::npos);
    }
    const auto &tl = report.at("timeline").as_array();
    REQUIRE(tl.size() == 9);
    CHECK(tl[0].as_object().at("backend") == "spidermonkey");
    CHECK(tl[0].as_object().at("probed") == "rate_limit_model");
    CHECK(tl[1].as_object().at("event") == "generation_attempt_failed");
    CHECK(tl[1].as_object().at("network_detail") == "proxy_auth");
    CHECK(tl[1].as_object().at("action") == "fail");
    CHECK(tl[2].as_object().at("ttft_ms") == 120);
    CHECK(tl[2].as_object().at("thought_tokens") == 5);
    CHECK(tl[2].as_object().at("http_status") == 502);
    CHECK(tl[3].as_object().at("route") == "/api/admin/v1/accounts/:id");
    CHECK_FALSE(tl[4].as_object().contains("route")); // Unsafe query string rejected.
    CHECK_FALSE(tl[5].as_object().contains("to"));    // Redirect target omitted from safe report.
    CHECK(tl[7].as_object().at("properties") == 2);   // Counted only, never property names.
    CHECK(tl[8].as_object().at("count") == 2);

    const auto &recent = report.at("recent").as_array();
    REQUIRE(recent.size() == 2); // generation_attempt_failed + failed generation
    CHECK(recent[0].as_object().at("event") == "generation_attempt_failed");
    CHECK(recent[0].as_object().at("network_detail") == "proxy_auth");

    // Verify recent_journal_records reverse-tail across rotation.
    Directory dir;
    logs::Journal journal(dir.path, 2048);
    for (int i = 0; i < 30; ++i) {
        journal.append({{"event", "generation"}, {"error", ""}, {"seq", i}, {"pad", std::string(30, 'z')}});
        if (i == 25 || i == 29)
            journal.append({{"event", "generation_attempt_failed"},
                            {"action", "fail"},
                            {"code", "network_failed"},
                            {"seq", i}});
    }
    REQUIRE(fs::exists(dir.path / "management.1.log"));
    const auto excerpt = recent_journal_records(journal, 5, 10);
    REQUIRE(excerpt.timeline.size() == 10);
    REQUIRE(excerpt.failures.size() == 2);
    CHECK(excerpt.failures[0].as_object().at("seq") == 25);
    CHECK(excerpt.failures[1].as_object().at("seq") == 29);
}

TEST_CASE("diagnostics report sanitizes logging config, debug_logging state, and debug_logging_changed timeline events",
          "[diagnostics]") {
    auto sources = planted();
    sources.config.logging.level = "planted-bad-level";
    sources.config.logging.http_audit = "planted-bad-audit";
    sources.debug_logging = {
        {"active", true},
        {"started_at_ms", 1798800000000},
        {"expires_at_ms", 1798800300000},
        {"duration_seconds", 300},
        {"remaining_seconds", 120},
        {"effective_level", "planted-eff-level"},
        {"configured_level", "planted-cfg-level"},
        {"effective_http_audit", "planted-eff-audit"},
        {"configured_http_audit", "planted-cfg-audit"},
        {"secret", "sk-planted-leak"},
    };
    sources.timeline = {
        json::object{{"event", "debug_logging_changed"},
                     {"level", "info"},
                     {"timestamp", 100},
                     {"active", true},
                     {"duration_seconds", 600},
                     {"reason", "manual"},
                     {"cookie", "planted-cookie-secret"}},
        json::object{{"event", "debug_logging_changed"},
                     {"level", "info"},
                     {"timestamp", 101},
                     {"active", false},
                     {"reason", "expired"}},
        json::object{{"event", "debug_logging_changed"},
                     {"level", "info"},
                     {"timestamp", 102},
                     {"active", false},
                     {"reason", "planted-free-text-reason"}},
    };

    const auto report = safe_report(sources);
    const auto text = json::serialize(report);
    for (auto secret : {"Planted", "planted", "sk-", "Users"}) {
        INFO(secret);
        CHECK(text.find(secret) == std::string::npos);
    }

    const auto &cfg_log = report.at("config").at("logging").as_object();
    CHECK(cfg_log.at("level") == "info");
    CHECK(cfg_log.at("http_audit") == "errors");

    const auto &dbg = report.at("debug_logging").as_object();
    CHECK(dbg.size() == 9);
    CHECK(dbg.at("active") == true);
    CHECK(dbg.at("effective_level") == "debug");
    CHECK(dbg.at("configured_level") == "info");
    CHECK(dbg.at("effective_http_audit") == "all");
    CHECK(dbg.at("configured_http_audit") == "errors");
    CHECK_FALSE(dbg.contains("secret"));

    const auto &tl = report.at("timeline").as_array();
    REQUIRE(tl.size() == 3);
    CHECK(tl[0].as_object().at("event") == "debug_logging_changed");
    CHECK(tl[0].as_object().at("active") == true);
    CHECK(tl[0].as_object().at("duration_seconds") == 600);
    CHECK(tl[0].as_object().at("reason") == "manual");
    CHECK_FALSE(tl[0].as_object().contains("cookie"));
    CHECK(tl[1].as_object().at("active") == false);
    CHECK(tl[1].as_object().at("reason") == "expired");
    CHECK_FALSE(tl[2].as_object().contains("reason"));

    // Offline default report includes an inactive 9-field debug_logging block.
    DiagnosticsSources offline;
    offline.config.logging.level = "error";
    offline.config.logging.http_audit = "off";
    const auto offline_report = safe_report(offline);
    const auto &offline_dbg = offline_report.at("debug_logging").as_object();
    CHECK(offline_dbg.size() == 9);
    CHECK(offline_dbg.at("active") == false);
    CHECK(offline_dbg.at("started_at_ms") == 0);
    CHECK(offline_dbg.at("expires_at_ms") == 0);
    CHECK(offline_dbg.at("duration_seconds") == 0);
    CHECK(offline_dbg.at("remaining_seconds") == 0);
    CHECK(offline_dbg.at("effective_level") == "error");
    CHECK(offline_dbg.at("configured_level") == "error");
    CHECK(offline_dbg.at("effective_http_audit") == "off");
    CHECK(offline_dbg.at("configured_http_audit") == "off");
}
