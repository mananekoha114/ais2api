// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include <boost/asio.hpp>
#include "ais2api/backend_router.hpp"
#include "ais2api/camoufox.hpp"
#include "ais2api/config.hpp"
#include "ais2api/proxy.hpp"
#include "ais2api/proxy_pool.hpp"
#include "ais2api/retry_policy.hpp"
#include "ais2api/store.hpp"
#include "../browser/proxy_relay.hpp"
#ifdef AIS2API_HAS_SPIDERMONKEY
#include "ais2api/spidermonkey.hpp"
#endif
#include <catch2/catch_test_macros.hpp>
#include <algorithm>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <fstream>
#include <map>
#include <mutex>
#include <optional>
#include <set>
#include <stdexcept>
#include <stop_token>
#include <string>
#include <string_view>
#include <thread>
#include <vector>

using namespace ais2api;

namespace {
struct TempDir {
    fs::path path = fs::temp_directory_path() / ("ais2api-proxy-pool-" + random_hex(8));
    TempDir() { fs::create_directories(path); }
    ~TempDir() {
        std::error_code ec;
        fs::remove_all(path, ec);
    }
};

void write_text(const fs::path &file, std::string_view content) {
    fs::create_directories(file.parent_path());
    std::ofstream out(file, std::ios::binary);
    out.write(content.data(), static_cast<std::streamsize>(content.size()));
    REQUIRE(static_cast<bool>(out));
}

Account make_account(std::string id, std::string email = {}) {
    Account account;
    account.id = std::move(id);
    account.name = account.id;
    account.email = email.empty() ? (account.id + "@example.com") : std::move(email);
    account.auth_user = "0";
    account.storage_state = {
        {"cookies",
         json::array{json::object{
             {"name", "SID"},
             {"value", "dummy-sid"},
             {"domain", ".google.com"},
             {"path", "/"},
         }}},
    };
    return account;
}

void save_minimal_firefox_identity(Store &store, std::string_view account_id) {
    store.save_firefox_identity(
        account_id,
        json::object{
            {"format", 1},
            {"seed", store.fingerprint(account_id).seed},
            {"salt", "0123456789abcdef"},
            {"os", "windows"},
            {"config",
             json::object{{"navigator.userAgent",
                           "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:140.0) Gecko/20100101 Firefox/140.0"}}},
            {"prefs", json::object{}},
        });
}

ProxyPoolEntry make_entry(std::string id, std::string url, bool enabled = true, std::string name = {},
                          std::optional<bool> relay = std::nullopt) {
    ProxyPoolEntry entry;
    entry.id = std::move(id);
    entry.name = name.empty() ? entry.id : std::move(name);
    entry.url = std::move(url);
    entry.enabled = enabled;
    entry.relay = relay;
    return entry;
}

Config make_pool_config(const fs::path &data_dir, std::vector<ProxyPoolEntry> entries, bool enabled = true,
                        std::string policy = "strict", unsigned failure_threshold = 3,
                        unsigned recovery_seconds = 300) {
    Config config;
    config.data_dir = data_dir;
    config.proxy_pool.enabled = enabled;
    config.proxy_pool.failover_policy = std::move(policy);
    config.proxy_pool.failure_threshold = failure_threshold;
    config.proxy_pool.recovery_seconds = recovery_seconds;
    config.proxy_pool.health_check_interval_seconds = 300;
    config.proxy_pool.health_check_timeout_seconds = 5;
    config.proxy_pool.health_check_url = "https://www.gstatic.com/generate_204";
    config.proxy_pool.proxies = std::move(entries);
    return config;
}

ProxyNodeSnapshot find_node(const std::vector<ProxyNodeSnapshot> &nodes, std::string_view id) {
    for (const auto &node : nodes) {
        if (node.id == id) return node;
    }
    FAIL("Expected proxy node not found: " + std::string(id));
    return {};
}

template <class Fn>
std::optional<Error> capture_error(Fn &&fn) {
    try {
        fn();
    } catch (const Error &error) {
        return error;
    }
    return std::nullopt;
}

class StubBackend final : public GenerationBackend {
  public:
    void generate(const Request &, const Account &, const EventSink &, std::stop_token) override {}
    json::array models(const Account &, std::stop_token) override { return {}; }
    json::object probe(const Account &account, std::stop_token) override {
        return {{"accountId", account.id}, {"ready", true}};
    }
    json::object diagnostics() override { return {{"status", "ready"}}; }
    void reconfigure(const Config &config) override {
        std::lock_guard lock(mutex_);
        last_config_ = config;
        ++reconfigure_calls_;
    }
    void close() override {}

    unsigned reconfigure_calls() const {
        std::lock_guard lock(mutex_);
        return reconfigure_calls_;
    }

    Config last_config() const {
        std::lock_guard lock(mutex_);
        return last_config_;
    }

  private:
    mutable std::mutex mutex_;
    Config last_config_;
    unsigned reconfigure_calls_ = 0;
};
class MockHttpProxyServer {
  public:
    explicit MockHttpProxyServer(std::string raw_response)
        : acceptor_(io_), socket_(io_), response_(std::move(raw_response)) {
        using tcp = boost::asio::ip::tcp;
        acceptor_.open(tcp::v4());
        acceptor_.set_option(tcp::acceptor::reuse_address(true));
        acceptor_.bind({boost::asio::ip::address_v4::loopback(), 0});
        acceptor_.listen();
        port_ = acceptor_.local_endpoint().port();
        acceptor_.async_accept(socket_, [this](boost::system::error_code ec) {
            if (ec) return;
            boost::asio::async_read_until(
                socket_, request_, "\r\n\r\n",
                [this](boost::system::error_code read_ec, std::size_t) {
                    if (read_ec) return;
                    boost::asio::async_write(
                        socket_, boost::asio::buffer(response_),
                        [this](boost::system::error_code, std::size_t) {
                            boost::system::error_code close_ec;
                            socket_.shutdown(tcp::socket::shutdown_both, close_ec);
                            socket_.close(close_ec);
                        });
                });
        });
        thread_ = std::jthread([this] { io_.run(); });
    }

    ~MockHttpProxyServer() {
        io_.stop();
        if (thread_.joinable()) thread_.join();
        boost::system::error_code ec;
        socket_.close(ec);
        acceptor_.close(ec);
    }

    unsigned short port() const noexcept { return port_; }

  private:
    boost::asio::io_context io_;
    boost::asio::ip::tcp::acceptor acceptor_;
    boost::asio::ip::tcp::socket socket_;
    boost::asio::streambuf request_;
    std::string response_;
    unsigned short port_ = 0;
    std::jthread thread_;
};
} // namespace

TEST_CASE("sanitize_proxy_error strictly accepts safe ASCII identifiers and rejects secrets or unsafe characters",
          "[proxy-pool][proxy_pool]") {
    CHECK(sanitize_proxy_error("proxy_timeout") == "proxy_timeout");
    CHECK(sanitize_proxy_error("Proxy-Auth-407") == "proxy_auth_407");
    CHECK(sanitize_proxy_error("") == "proxy_failed");
    CHECK(sanitize_proxy_error("ERR: bad/host@1:2\r\n!") == "proxy_failed");
    CHECK(sanitize_proxy_error("!@#$%^&*() /:\r\n") == "proxy_failed");
    CHECK(sanitize_proxy_error("proxy timeout") == "proxy_failed");
    CHECK(sanitize_proxy_error("Proxy-Connect!") == "proxy_failed");

    const std::string secret_http = "http://user:pass@host:8080";
    const std::string sanitized_secret = sanitize_proxy_error(secret_http);
    CHECK(sanitized_secret == "proxy_failed");
    CHECK(sanitized_secret.find("user") == std::string::npos);
    CHECK(sanitized_secret.find("pass") == std::string::npos);
    CHECK(sanitize_proxy_error("socks5://alice:hunter2@proxy.example.com:1080") == "proxy_failed");

    const std::string max_valid(64, 'A');
    const std::string max_expected(64, 'a');
    CHECK(sanitize_proxy_error(max_valid) == max_expected);

    const std::string too_long(65, 'A');
    CHECK(sanitize_proxy_error(too_long) == "proxy_failed");

    const std::string mixed_valid = "AbC_123-xyz";
    const std::string sanitized = sanitize_proxy_error(mixed_valid);
    CHECK(sanitized == "abc_123_xyz");
    for (char ch : sanitized) {
        const bool ok = (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '_';
        CHECK(ok);
    }
}

TEST_CASE("ProxyPool health state machine advances with virtual clock and emits redacted logs",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    store.put_account(make_account("acc-1"));
    store.set_account_proxy("acc-1", "jp-1", true);

    std::atomic<std::int64_t> now{1000};
    auto config = make_pool_config(
        dir.path,
        {make_entry("jp-1", "http://alice:hunter2@proxy.example.com:8080", true, "Tokyo")},
        true, "strict", 3, 300);

    ProxyPool pool(config, {}, [&] { return now.load(); });
    std::mutex log_mutex;
    std::vector<json::object> logs;
    pool.set_log_sink([&](json::object record) {
        std::lock_guard lock(log_mutex);
        logs.push_back(std::move(record));
    });

    // Initial state is unknown.
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "unknown");
        CHECK(node.consecutive_failures == 0);
        CHECK(node.unhealthy_until == 0);
        CHECK(node.last_error.empty());
    }

    // Failure 1: unknown -> degraded.
    pool.record_failure("jp-1", "Proxy-Connect");
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "degraded");
        CHECK(node.consecutive_failures == 1);
        CHECK(node.unhealthy_until == 0);
        CHECK(node.last_error == "proxy_connect");
        REQUIRE(logs.size() == 1);
        CHECK(string_or(logs[0], "event") == "proxy_health_changed");
        CHECK(string_or(logs[0], "level") == "warn");
        CHECK(string_or(logs[0], "proxy_id") == "jp-1");
        CHECK(string_or(logs[0], "from") == "unknown");
        CHECK(string_or(logs[0], "to") == "degraded");
        CHECK(string_or(logs[0], "code") == "proxy_connect");
        CHECK(logs[0].at("consecutive_failures").to_number<unsigned>() == 1);
    }

    // Failure 2: remains degraded, no duplicate transition event.
    now.store(1010);
    pool.record_failure("jp-1", "proxy_timeout");
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "degraded");
        CHECK(node.consecutive_failures == 2);
        CHECK(node.unhealthy_until == 0);
        CHECK(node.last_error == "proxy_timeout");
        CHECK(logs.size() == 1);
    }

    // Failure 3 (reaches failure_threshold=3): degraded -> unhealthy.
    now.store(1020);
    pool.record_failure("jp-1", "proxy_timeout");
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "unhealthy");
        CHECK(node.consecutive_failures == 3);
        CHECK(node.unhealthy_until == 1320);
        REQUIRE(logs.size() == 2);
        CHECK(string_or(logs[1], "from") == "degraded");
        CHECK(string_or(logs[1], "to") == "unhealthy");
        CHECK(logs[1].at("consecutive_failures").to_number<unsigned>() == 3);
    }

    // Blocked while now < unhealthy_until.
    now.store(1319);
    {
        const auto target = pool.resolve_for_account("acc-1", store);
        CHECK_FALSE(target.available);
        CHECK(target.unavailable_reason == "proxy_unhealthy");
    }

    // Half-open probe allowed once now >= unhealthy_until.
    now.store(1320);
    {
        const auto target = pool.resolve_for_account("acc-1", store);
        CHECK(target.available);
        CHECK(target.proxy_id == "jp-1");
        CHECK_FALSE(target.failover_active);
    }

    // A failed half-open probe extends unhealthy_until.
    pool.record_failure("jp-1", "proxy_failed");
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "unhealthy");
        CHECK(node.consecutive_failures == 4);
        CHECK(node.unhealthy_until == 1620);
    }
    now.store(1619);
    CHECK_FALSE(pool.resolve_for_account("acc-1", store).available);

    // Next half-open window succeeds -> healthy.
    now.store(1620);
    CHECK(pool.resolve_for_account("acc-1", store).available);
    pool.record_success("jp-1", 42, true);
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "healthy");
        CHECK(node.consecutive_failures == 0);
        CHECK(node.unhealthy_until == 0);
        CHECK(node.last_error.empty());
        CHECK(node.last_success_at == 1620);
        CHECK(node.last_checked_at == 1620);
        CHECK(node.last_latency_ms == 42);
        REQUIRE(logs.size() == 3);
        CHECK(string_or(logs[2], "event") == "proxy_health_changed");
        CHECK(string_or(logs[2], "level") == "info");
        CHECK(string_or(logs[2], "from") == "unhealthy");
        CHECK(string_or(logs[2], "to") == "healthy");
        CHECK(logs[2].at("consecutive_failures").to_number<unsigned>() == 0);
    }

    // Non-pool IDs and cancelled failures are ignored.
    pool.record_failure("", "proxy_failed");
    pool.record_failure("direct", "proxy_failed");
    pool.record_failure("global", "proxy_failed");
    pool.record_failure("missing-id", "proxy_failed");
    pool.record_failure("jp-1", "cancelled");
    pool.record_success("direct", 10, true);
    CHECK(find_node(pool.nodes(&store), "jp-1").status == "healthy");
    CHECK(logs.size() == 3);

    // Every emitted log record must never expose URLs, hostnames, or credentials.
    for (const auto &record : logs) {
        const std::string serialized = json::serialize(record);
        CHECK(serialized.find("alice") == std::string::npos);
        CHECK(serialized.find("hunter2") == std::string::npos);
        CHECK(serialized.find("proxy.example.com") == std::string::npos);
        CHECK(serialized.find("http://") == std::string::npos);
    }
}

TEST_CASE("ProxyPool strict failover never switches exit IP on unhealthy, disabled, or missing nodes",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    store.put_account(make_account("acc-pin-unhealthy"));
    store.put_account(make_account("acc-auto-unhealthy"));
    store.put_account(make_account("acc-pin-disabled"));
    store.put_account(make_account("acc-pin-missing"));

    store.set_account_proxy("acc-pin-unhealthy", "jp-1", true);
    store.set_account_proxy("acc-auto-unhealthy", "jp-1", false);
    store.set_account_proxy("acc-pin-disabled", "eu-off", true);
    store.set_account_proxy("acc-pin-missing", "ghost-1", true);

    std::atomic<std::int64_t> now{5000};
    auto config = make_pool_config(
        dir.path,
        {make_entry("jp-1", "http://jp.example.com:8080", true),
         make_entry("us-1", "http://us.example.com:8080", true),
         make_entry("eu-off", "http://eu.example.com:8080", false)},
        true, "strict", 2, 300);

    ProxyPool pool(config, {}, [&] { return now.load(); });
    pool.record_success("us-1");
    pool.record_failure("jp-1", "proxy_timeout");
    pool.record_failure("jp-1", "proxy_timeout");

    // Pinned unhealthy node fails closed without changing exit IP.
    {
        const auto target = pool.resolve_for_account("acc-pin-unhealthy", store);
        CHECK_FALSE(target.available);
        CHECK(target.from_pool);
        CHECK_FALSE(target.failover_active);
        CHECK(target.proxy_id == "jp-1");
        CHECK(target.unavailable_reason == "proxy_unhealthy");
        const auto binding = store.account_proxy("acc-pin-unhealthy");
        REQUIRE(binding);
        CHECK(binding->proxy_id == "jp-1");
        CHECK(binding->pinned);
    }

    // Sticky-auto unhealthy node also fails closed under strict policy.
    {
        const auto target = pool.resolve_for_account("acc-auto-unhealthy", store);
        CHECK_FALSE(target.available);
        CHECK(target.from_pool);
        CHECK_FALSE(target.failover_active);
        CHECK(target.proxy_id == "jp-1");
        CHECK(target.unavailable_reason == "proxy_unhealthy");
        const auto binding = store.account_proxy("acc-auto-unhealthy");
        REQUIRE(binding);
        CHECK(binding->proxy_id == "jp-1");
        CHECK_FALSE(binding->pinned);
    }

    // Disabled pinned node returns proxy_disabled.
    {
        const auto target = pool.resolve_for_account("acc-pin-disabled", store);
        CHECK_FALSE(target.available);
        CHECK(target.proxy_id == "eu-off");
        CHECK(target.unavailable_reason == "proxy_disabled");
    }

    // Missing pinned node returns proxy_missing.
    {
        const auto target = pool.resolve_for_account("acc-pin-missing", store);
        CHECK_FALSE(target.available);
        CHECK(target.proxy_id == "ghost-1");
        CHECK(target.unavailable_reason == "proxy_missing");
    }
}

TEST_CASE("ProxyPool sticky_failover fails over without overwriting bindings and returns after recovery",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    store.put_account(make_account("acc-pin"));
    store.put_account(make_account("acc-auto"));
    store.put_account(make_account("acc-tier"));
    store.put_account(make_account("acc-load-1"));
    store.put_account(make_account("acc-load-2"));

    store.set_account_proxy("acc-pin", "jp-1", true);
    store.set_account_proxy("acc-auto", "jp-1", false);
    store.set_account_proxy("acc-tier", "jp-1", true);
    // Give sg-1 heavier load so us-1 is the least-bound healthy alternate.
    store.set_account_proxy("acc-load-1", "sg-1", true);
    store.set_account_proxy("acc-load-2", "sg-1", true);

    std::atomic<std::int64_t> now{2000};
    auto config = make_pool_config(
        dir.path,
        {make_entry("jp-1", "http://jp.example.com:8080", true),
         make_entry("us-1", "http://us.example.com:8080", true),
         make_entry("sg-1", "http://sg.example.com:8080", true)},
        true, "sticky_failover", 2, 100);

    ProxyPool pool(config, {}, [&] { return now.load(); });
    pool.record_success("us-1");
    pool.record_success("sg-1");
    pool.record_failure("jp-1", "proxy_timeout");
    pool.record_failure("jp-1", "proxy_timeout");

    // Healthiest least-bound alternate (us-1) is chosen without mutating stored bindings.
    {
        const auto pin_target = pool.resolve_for_account("acc-pin", store);
        CHECK(pin_target.available);
        CHECK(pin_target.from_pool);
        CHECK(pin_target.failover_active);
        CHECK(pin_target.proxy_id == "us-1");

        const auto pin_binding = store.account_proxy("acc-pin");
        REQUIRE(pin_binding);
        CHECK(pin_binding->proxy_id == "jp-1");
        CHECK(pin_binding->pinned);

        const auto auto_target = pool.resolve_for_account("acc-auto", store);
        CHECK(auto_target.available);
        CHECK(auto_target.from_pool);
        CHECK(auto_target.failover_active);
        CHECK(auto_target.proxy_id == "us-1");

        const auto auto_binding = store.account_proxy("acc-auto");
        REQUIRE(auto_binding);
        CHECK(auto_binding->proxy_id == "jp-1");
        CHECK_FALSE(auto_binding->pinned);
    }

    // Healthy node beats degraded node for a fresh failover even when the healthy node has more bound accounts,
    // while an account already failed over to us-1 stays put on a single transient failure.
    pool.record_failure("us-1", "proxy_timeout");
    {
        const auto stayed = pool.resolve_for_account("acc-pin", store);
        CHECK(stayed.available);
        CHECK(stayed.failover_active);
        CHECK(stayed.proxy_id == "us-1");

        const auto target = pool.resolve_for_account("acc-tier", store);
        CHECK(target.available);
        CHECK(target.failover_active);
        CHECK(target.proxy_id == "sg-1");
    }

    // Degraded node beats a half-open unhealthy alternate when selecting a failover target.
    pool.record_failure("sg-1", "proxy_timeout");
    pool.record_failure("sg-1", "proxy_timeout"); // sg-1 unhealthy until 2100 (prunes active failover to sg-1)
    now.store(2050);
    pool.record_failure("jp-1", "proxy_timeout"); // jp-1 unhealthy until 2150
    now.store(2100);                              // sg-1 is now half-open unhealthy; us-1 is degraded; jp-1 still unhealthy
    {
        const auto target = pool.resolve_for_account("acc-tier", store);
        CHECK(target.available);
        CHECK(target.failover_active);
        CHECK(target.proxy_id == "us-1");
    }

    // If all alternates are unhealthy, sticky_failover reports proxy_pool_exhausted.
    pool.record_failure("us-1", "proxy_timeout"); // us-1 unhealthy until 2200
    pool.record_failure("sg-1", "proxy_timeout"); // sg-1 unhealthy until 2200
    {
        const auto target = pool.resolve_for_account("acc-pin", store);
        CHECK_FALSE(target.available);
        CHECK(target.unavailable_reason == "proxy_pool_exhausted");
    }

    // Once the original node recovers, accounts automatically return with failover_active=false.
    pool.record_success("jp-1");
    {
        const auto pin_target = pool.resolve_for_account("acc-pin", store);
        CHECK(pin_target.available);
        CHECK_FALSE(pin_target.failover_active);
        CHECK(pin_target.proxy_id == "jp-1");

        const auto auto_target = pool.resolve_for_account("acc-auto", store);
        CHECK(auto_target.available);
        CHECK_FALSE(auto_target.failover_active);
        CHECK(auto_target.proxy_id == "jp-1");
    }
}

TEST_CASE("ProxyPool load balances by least bound accounts with deterministic tie-breaker and relay inheritance",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);

    auto config = make_pool_config(
        dir.path,
        {make_entry("n1", "http://n1.example.com:8080", true, "N1", std::nullopt),
         make_entry("n2", "http://n2.example.com:8080", true, "N2", false),
         make_entry("n3", "http://n3.example.com:8080", true, "N3", true)},
        true, "strict");
    config.browser_proxy_relay = true;

    ProxyPool pool(config);

    // Deterministic tie-breaker when all nodes have equal bound counts (0).
    const auto first_pick = pool.resolve_for_account("tie-account", store, false);
    REQUIRE(first_pick.available);
    for (int i = 0; i < 5; ++i) {
        const auto repeat = pool.resolve_for_account("tie-account", store, false);
        CHECK(repeat.proxy_id == first_pick.proxy_id);
    }

    // Persisting automatic assignments spreads 6 accounts evenly: 2 per node.
    std::map<std::string, int> counts;
    for (int i = 1; i <= 6; ++i) {
        const std::string id = "acc-" + std::to_string(i);
        store.put_account(make_account(id));
        const auto target = pool.resolve_for_account(id, store, true);
        REQUIRE(target.available);
        CHECK(target.from_pool);
        ++counts[target.proxy_id];
    }
    CHECK(counts["n1"] == 2);
    CHECK(counts["n2"] == 2);
    CHECK(counts["n3"] == 2);

    // Relay override vs global inheritance.
    store.put_account(make_account("relay-inherit"));
    store.put_account(make_account("relay-off"));
    store.put_account(make_account("relay-on"));
    store.set_account_proxy("relay-inherit", "n1", true);
    store.set_account_proxy("relay-off", "n2", true);
    store.set_account_proxy("relay-on", "n3", true);

    CHECK(pool.resolve_for_account("relay-inherit", store).relay == true);
    CHECK(pool.resolve_for_account("relay-off", store).relay == false);
    CHECK(pool.resolve_for_account("relay-on", store).relay == true);
}

TEST_CASE("ProxyPool handles disabled pool mode, stale auto bindings, concurrent pins, unstored accounts, and exhaustion",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);

    // A. proxy_pool.enabled = false: only pinned "direct" takes effect; everything else falls back to "global".
    {
        store.put_account(make_account("acc-direct"));
        store.put_account(make_account("acc-global"));
        store.put_account(make_account("acc-pool-pin"));
        store.put_account(make_account("acc-unpinned"));

        store.set_account_proxy("acc-direct", "direct", true);
        store.set_account_proxy("acc-global", "global", true);
        store.set_account_proxy("acc-pool-pin", "jp-1", true);

        auto disabled_cfg = make_pool_config(
            dir.path, {make_entry("jp-1", "http://jp.example.com:8080", true)}, false, "strict");
        disabled_cfg.proxy = "http://global.example.com:8080";
        disabled_cfg.browser_proxy_relay = true;
        ProxyPool pool(disabled_cfg);

        const auto direct = pool.resolve_for_account("acc-direct", store);
        CHECK(direct.available);
        CHECK(direct.proxy_id == "direct");
        CHECK(direct.url.empty());
        CHECK_FALSE(direct.relay);
        CHECK_FALSE(direct.from_pool);

        for (const char *id : {"acc-global", "acc-pool-pin", "acc-unpinned"}) {
            const auto target = pool.resolve_for_account(id, store);
            CHECK(target.available);
            CHECK(target.proxy_id == "global");
            CHECK(target.url == "http://global.example.com:8080");
            CHECK(target.relay == true);
            CHECK_FALSE(target.from_pool);
        }
    }

    // B. Stale automatic binding (removed or disabled) reassigns cleanly without clearing pins.
    {
        store.put_account(make_account("acc-stale-removed"));
        store.put_account(make_account("acc-stale-disabled"));
        store.put_account(make_account("acc-pinned-keep"));

        store.set_account_proxy("acc-stale-removed", "removed-node", false);
        store.set_account_proxy("acc-stale-disabled", "off-node", false);
        store.set_account_proxy("acc-pinned-keep", "off-node", true);

        auto cfg = make_pool_config(
            dir.path,
            {make_entry("good-1", "http://good.example.com:8080", true),
             make_entry("off-node", "http://off.example.com:8080", false)},
            true, "strict");
        ProxyPool pool(cfg);

        const auto r1 = pool.resolve_for_account("acc-stale-removed", store);
        CHECK(r1.available);
        CHECK(r1.proxy_id == "good-1");
        const auto b1 = store.account_proxy("acc-stale-removed");
        REQUIRE(b1);
        CHECK(b1->proxy_id == "good-1");
        CHECK_FALSE(b1->pinned);

        const auto r2 = pool.resolve_for_account("acc-stale-disabled", store);
        CHECK(r2.available);
        CHECK(r2.proxy_id == "good-1");
        const auto b2 = store.account_proxy("acc-stale-disabled");
        REQUIRE(b2);
        CHECK(b2->proxy_id == "good-1");
        CHECK_FALSE(b2->pinned);

        // Pinned account is never overwritten or reassigned automatically under strict policy.
        const auto r3 = pool.resolve_for_account("acc-pinned-keep", store);
        CHECK_FALSE(r3.available);
        CHECK(r3.unavailable_reason == "proxy_disabled");
        const auto b3 = store.account_proxy("acc-pinned-keep");
        REQUIRE(b3);
        CHECK(b3->proxy_id == "off-node");
        CHECK(b3->pinned);
    }

    // C. Concurrent admin pin always takes precedence over automatic assignment.
    {
        auto cfg = make_pool_config(
            dir.path,
            {make_entry("p1", "http://p1.example.com:8080", true),
             make_entry("p2", "http://p2.example.com:8080", true)},
            true, "strict");
        ProxyPool pool(cfg);

        constexpr int total = 24;
        std::vector<std::string> ids;
        ids.reserve(total);
        for (int i = 0; i < total; ++i) {
            std::string id = "race-acc-" + std::to_string(i);
            store.put_account(make_account(id));
            ids.push_back(std::move(id));
        }

        std::mutex gate_mutex;
        std::condition_variable gate_cv;
        int ready = 0;
        auto wait_start = [&] {
            std::unique_lock lock(gate_mutex);
            if (++ready == 2) gate_cv.notify_all();
            else gate_cv.wait_for(lock, std::chrono::seconds(5), [&] { return ready == 2; });
        };

        std::atomic<bool> all_pins_ok{true};
        std::atomic<bool> all_resolves_ok{true};
        std::jthread pin_thread([&] {
            wait_start();
            for (const auto &id : ids) {
                if (!store.set_account_proxy(id, "p2", true)) all_pins_ok.store(false, std::memory_order_relaxed);
            }
        });
        std::jthread resolve_thread([&] {
            wait_start();
            for (const auto &id : ids) {
                const auto target = pool.resolve_for_account(id, store, true);
                if (!target.available) all_resolves_ok.store(false, std::memory_order_relaxed);
            }
        });
        pin_thread.join();
        resolve_thread.join();
        CHECK(all_pins_ok.load());
        CHECK(all_resolves_ok.load());

        for (const auto &id : ids) {
            const auto binding = store.account_proxy(id);
            REQUIRE(binding);
            CHECK(binding->proxy_id == "p2");
            CHECK(binding->pinned);
        }
    }

    // D. Unstored account ID (e.g., probe_import) never throws account_not_found.
    {
        auto cfg = make_pool_config(
            dir.path, {make_entry("p1", "http://p1.example.com:8080", true)}, true, "strict");
        ProxyPool pool(cfg);

        const auto target = pool.resolve_for_account("unstored-probe-import", store, true);
        CHECK(target.available);
        CHECK(target.from_pool);
        CHECK(target.proxy_id == "p1");
        CHECK_FALSE(store.account_proxy("unstored-probe-import").has_value());
    }

    // E. Pool enabled with zero enabled entries returns proxy_pool_exhausted and never falls back to direct.
    {
        store.put_account(make_account("acc-empty-pool"));
        auto empty_cfg = make_pool_config(dir.path, {}, true, "strict");
        empty_cfg.proxy = "http://global.example.com:8080";
        ProxyPool empty_pool(empty_cfg);

        const auto t1 = empty_pool.resolve_for_account("acc-empty-pool", store);
        CHECK_FALSE(t1.available);
        CHECK(t1.from_pool);
        CHECK(t1.url.empty());
        CHECK(t1.unavailable_reason == "proxy_pool_exhausted");

        auto all_disabled_cfg = make_pool_config(
            dir.path,
            {make_entry("d1", "http://d1.example.com:8080", false),
             make_entry("d2", "http://d2.example.com:8080", false)},
            true, "sticky_failover");
        ProxyPool disabled_entries_pool(all_disabled_cfg);

        const auto t2 = disabled_entries_pool.resolve_for_account("acc-empty-pool", store);
        CHECK_FALSE(t2.available);
        CHECK(t2.from_pool);
        CHECK(t2.url.empty());
        CHECK(t2.unavailable_reason == "proxy_pool_exhausted");
    }
}

TEST_CASE("ProxyPool check_now handles single-node, parallel full-pool, unknown 404, and disabled skip",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    std::atomic<std::int64_t> now{7000};

    std::mutex mutex;
    std::condition_variable cv;
    bool hold_for_parallel = false;
    int active = 0;
    int max_active = 0;
    std::vector<std::string> probed;

    std::atomic<bool> probe_args_ok{true};
    auto prober = [&](const ProxyPoolEntry &entry, unsigned timeout, std::string_view url,
                      std::stop_token) -> ProxyProbeResult {
        if (timeout != 5 || url != "https://www.gstatic.com/generate_204")
            probe_args_ok.store(false, std::memory_order_relaxed);
        {
            std::unique_lock lock(mutex);
            probed.push_back(entry.id);
            if (hold_for_parallel) {
                ++active;
                max_active = std::max(max_active, active);
                cv.notify_all();
                cv.wait_for(lock, std::chrono::seconds(5), [&] { return max_active >= 2; });
                --active;
            }
        }
        return ProxyProbeResult{true, 37, ""};
    };

    auto cfg = make_pool_config(
        dir.path,
        {make_entry("p1", "http://p1.example.com:8080", true),
         make_entry("p2", "http://p2.example.com:8080", true),
         make_entry("p3", "http://p3.example.com:8080", true),
         make_entry("p4", "http://p4.example.com:8080", true),
         make_entry("p5", "http://p5.example.com:8080", true),
         make_entry("p_off", "http://off.example.com:8080", false)},
        true, "strict");

    ProxyPool pool(cfg, prober, [&] { return now.load(); });

    // Single-node check probes only p2.
    const auto single_snap = pool.check_now("p2", &store);
    REQUIRE(single_snap.at("proxies").as_array().size() == 6);
    CHECK(probed == std::vector<std::string>{"p2"});
    {
        const auto nodes = pool.nodes(&store);
        CHECK(find_node(nodes, "p2").status == "healthy");
        CHECK(find_node(nodes, "p2").last_checked_at == 7000);
        CHECK(find_node(nodes, "p2").last_latency_ms == 37);
        CHECK(find_node(nodes, "p1").status == "unknown");
        CHECK(find_node(nodes, "p_off").status == "disabled");
    }

    // Unknown explicit proxy_id throws 404 proxy_not_found.
    const auto err = capture_error([&] { (void)pool.check_now("unknown-node", &store); });
    REQUIRE(err);
    CHECK(err->status == 404);
    CHECK(err->code == "proxy_not_found");

    // Disabled explicit proxy_id is skipped without invoking the prober.
    probed.clear();
    (void)pool.check_now("p_off", &store);
    CHECK(probed.empty());
    CHECK(find_node(pool.nodes(&store), "p_off").last_checked_at == 0);

    // Full-pool check probes all 5 enabled entries in parallel and skips p_off.
    now.store(7100);
    hold_for_parallel = true;
    (void)pool.check_now(std::nullopt, &store);
    CHECK(probe_args_ok.load());
    CHECK(max_active >= 2);
    const std::set<std::string> probed_set(probed.begin(), probed.end());
    CHECK(probed_set == std::set<std::string>{"p1", "p2", "p3", "p4", "p5"});
    CHECK(probed.size() == 5);
    for (const char *id : {"p1", "p2", "p3", "p4", "p5"}) {
        const auto node = find_node(pool.nodes(&store), id);
        CHECK(node.status == "healthy");
        CHECK(node.last_checked_at == 7100);
    }
    CHECK(find_node(pool.nodes(&store), "p_off").status == "disabled");
}

TEST_CASE("ProxyPool check_now deduplicates concurrent probes for the same node", "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);

    std::mutex mutex;
    std::condition_variable cv;
    bool leader_in_prober = false;
    bool follower_launched = false;
    bool release = false;
    std::atomic<int> invocations{0};
    std::atomic<bool> leader_released{false};

    auto prober = [&](const ProxyPoolEntry &, unsigned, std::string_view, std::stop_token) -> ProxyProbeResult {
        invocations.fetch_add(1, std::memory_order_relaxed);
        std::unique_lock lock(mutex);
        leader_in_prober = true;
        cv.notify_all();
        const bool released = cv.wait_for(lock, std::chrono::seconds(5), [&] { return release; });
        leader_released.store(released, std::memory_order_relaxed);
        return ProxyProbeResult{true, 19, ""};
    };

    auto cfg = make_pool_config(dir.path, {make_entry("jp-1", "http://jp.example.com:8080", true)});
    ProxyPool pool(cfg, prober, [] { return 8000; });

    json::object snap1, snap2;
    std::jthread t1([&] { snap1 = pool.check_now("jp-1", &store); });

    {
        std::unique_lock lock(mutex);
        REQUIRE(cv.wait_for(lock, std::chrono::seconds(5), [&] { return leader_in_prober; }));
    }

    std::jthread t2([&] {
        {
            std::lock_guard lock(mutex);
            follower_launched = true;
        }
        cv.notify_all();
        snap2 = pool.check_now("jp-1", &store);
    });

    {
        std::unique_lock lock(mutex);
        REQUIRE(cv.wait_for(lock, std::chrono::seconds(5), [&] { return follower_launched; }));
        // Allow follower thread to enter check_now and coalesce onto the in-flight future;
        // wakes immediately if deduplication ever fails.
        (void)cv.wait_for(lock, std::chrono::milliseconds(80),
                          [&] { return invocations.load(std::memory_order_relaxed) > 1; });
        release = true;
    }
    cv.notify_all();

    t1.join();
    t2.join();

    CHECK(leader_released.load());
    CHECK(invocations.load() == 1);
    const auto &p1 = snap1.at("proxies").as_array().at(0).as_object();
    const auto &p2 = snap2.at("proxies").as_array().at(0).as_object();
    CHECK(string_or(p1, "status") == "healthy");
    CHECK(string_or(p2, "status") == "healthy");
    CHECK(p1.at("last_latency_ms").to_number<std::int64_t>() == 19);
    CHECK(p2.at("last_latency_ms").to_number<std::int64_t>() == 19);
}

TEST_CASE("ProxyPool check_now stop_token cancellation returns cleanly without mutating node state",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);

    // Pre-cancelled default_proxy_probe returns cancelled offline without touching the network.
    {
        std::stop_source pre;
        pre.request_stop();
        const auto res = default_proxy_probe(make_entry("jp-1", "http://127.0.0.1:1"), 5,
                                             "https://www.gstatic.com/generate_204", pre.get_token());
        CHECK_FALSE(res.ok);
        CHECK(res.error == "cancelled");
    }

    std::mutex mutex;
    std::condition_variable cv;
    bool entered = false;
    std::atomic<int> invocations{0};

    auto prober = [&](const ProxyPoolEntry &, unsigned, std::string_view, std::stop_token token) -> ProxyProbeResult {
        invocations.fetch_add(1, std::memory_order_relaxed);
        std::stop_callback on_stop(token, [&] {
            std::lock_guard lock(mutex);
            cv.notify_all();
        });
        std::unique_lock lock(mutex);
        entered = true;
        cv.notify_all();
        cv.wait_for(lock, std::chrono::seconds(5), [&] { return token.stop_requested(); });
        if (token.stop_requested()) return ProxyProbeResult{false, 0, "cancelled"};
        return ProxyProbeResult{true, 10, ""};
    };

    auto cfg = make_pool_config(dir.path, {make_entry("jp-1", "http://jp.example.com:8080", true)}, true, "strict", 3);
    ProxyPool pool(cfg, prober, [] { return 9000; });

    // Seed prior degraded state to confirm cancellation never mutates it.
    pool.record_failure("jp-1", "prior_err");

    // Pre-cancelled stop token does not invoke prober at all.
    {
        std::stop_source pre;
        pre.request_stop();
        (void)pool.check_now("jp-1", &store, pre.get_token());
        CHECK(invocations.load() == 0);
    }

    // Mid-probe cancellation leaves state completely untouched.
    {
        std::stop_source source;
        std::jthread worker([&] { (void)pool.check_now("jp-1", &store, source.get_token()); });
        {
            std::unique_lock lock(mutex);
            REQUIRE(cv.wait_for(lock, std::chrono::seconds(5), [&] { return entered; }));
        }
        source.request_stop();
        worker.join();

        CHECK(invocations.load() == 1);
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "degraded");
        CHECK(node.consecutive_failures == 1);
        CHECK(node.last_error == "prior_err");
        CHECK(node.last_checked_at == 0);
    }
}

TEST_CASE("ProxyPool reconfigure ignores stale mid-probe URL results and updates failure_threshold transitions",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    std::atomic<std::int64_t> now{3000};

    std::mutex mutex;
    std::condition_variable cv;
    bool old_probe_entered = false;
    bool release_old_probe = false;
    bool hold_second_old = false;
    bool second_old_entered = false;
    bool release_second_old = false;
    std::atomic<bool> old_probe_released{false};
    std::atomic<bool> second_old_released{false};

    auto prober = [&](const ProxyPoolEntry &entry, unsigned, std::string_view, std::stop_token) -> ProxyProbeResult {
        if (entry.url == "http://old.example.com:8080") {
            std::unique_lock lock(mutex);
            old_probe_entered = true;
            cv.notify_all();
            const bool released = cv.wait_for(lock, std::chrono::seconds(5), [&] { return release_old_probe; });
            old_probe_released.store(released, std::memory_order_relaxed);
            return ProxyProbeResult{false, 50, "stale_timeout"};
        }
        if (entry.url == "http://new.example.com:8080" && hold_second_old) {
            std::unique_lock lock(mutex);
            second_old_entered = true;
            cv.notify_all();
            const bool released = cv.wait_for(lock, std::chrono::seconds(5), [&] { return release_second_old; });
            second_old_released.store(released, std::memory_order_relaxed);
            return ProxyProbeResult{false, 60, "stale_timeout_2"};
        }
        return ProxyProbeResult{true, 11, ""};
    };

    auto cfg = make_pool_config(dir.path, {make_entry("jp-1", "http://old.example.com:8080", true)}, true, "strict", 3,
                                300);
    ProxyPool pool(cfg, prober, [&] { return now.load(); });
    pool.record_failure("jp-1", "old_err");
    CHECK(find_node(pool.nodes(&store), "jp-1").status == "degraded");

    // Start probing the old URL.
    std::jthread stale_thread([&] { (void)pool.check_now("jp-1", &store); });
    {
        std::unique_lock lock(mutex);
        REQUIRE(cv.wait_for(lock, std::chrono::seconds(5), [&] { return old_probe_entered; }));
    }

    // Reconfigure changes the URL mid-probe -> resets state to unknown immediately.
    auto updated_url_cfg = cfg;
    updated_url_cfg.proxy_pool.proxies[0].url = "http://new.example.com:8080";
    pool.reconfigure(updated_url_cfg);
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "unknown");
        CHECK(node.consecutive_failures == 0);
        CHECK(node.last_error.empty());
    }

    // Release the stale probe -> its failure result must be ignored.
    {
        std::lock_guard lock(mutex);
        release_old_probe = true;
    }
    cv.notify_all();
    stale_thread.join();
    CHECK(old_probe_released.load());

    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "unknown");
        CHECK(node.consecutive_failures == 0);
        CHECK(node.last_checked_at == 0);
        CHECK(node.last_error.empty());
    }

    // A fresh check_now after a mid-probe URL change does not coalesce onto the stale in-flight probe.
    hold_second_old = true;
    std::jthread stale_thread2([&] { (void)pool.check_now("jp-1", &store); });
    {
        std::unique_lock lock(mutex);
        REQUIRE(cv.wait_for(lock, std::chrono::seconds(5), [&] { return second_old_entered; }));
    }
    auto newer_url_cfg = updated_url_cfg;
    newer_url_cfg.proxy_pool.proxies[0].url = "http://newer.example.com:8080";
    pool.reconfigure(newer_url_cfg);
    (void)pool.check_now("jp-1", &store);
    CHECK(find_node(pool.nodes(&store), "jp-1").status == "healthy");
    {
        std::lock_guard lock(mutex);
        release_second_old = true;
    }
    cv.notify_all();
    stale_thread2.join();
    CHECK(second_old_released.load());
    CHECK(find_node(pool.nodes(&store), "jp-1").status == "healthy");

    // Reconfigure adjusting failure_threshold down/up transitions degraded <-> unhealthy cleanly.
    std::vector<json::object> logs;
    pool.set_log_sink([&](json::object record) { logs.push_back(std::move(record)); });

    pool.record_failure("jp-1", "proxy_timeout");
    pool.record_failure("jp-1", "proxy_timeout");
    CHECK(find_node(pool.nodes(&store), "jp-1").status == "degraded");
    CHECK(find_node(pool.nodes(&store), "jp-1").unhealthy_until == 0);

    // Lower failure_threshold from 3 to 2 -> degraded immediately becomes unhealthy.
    now.store(3100);
    auto lower_cfg = newer_url_cfg;
    lower_cfg.proxy_pool.failure_threshold = 2;
    pool.reconfigure(lower_cfg);
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "unhealthy");
        CHECK(node.consecutive_failures == 2);
        CHECK(node.unhealthy_until == 3400);
        REQUIRE(!logs.empty());
        CHECK(string_or(logs.back(), "from") == "degraded");
        CHECK(string_or(logs.back(), "to") == "unhealthy");
    }

    // Raise failure_threshold from 2 to 4 -> unhealthy immediately returns to degraded.
    auto higher_cfg = lower_cfg;
    higher_cfg.proxy_pool.failure_threshold = 4;
    pool.reconfigure(higher_cfg);
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "degraded");
        CHECK(node.consecutive_failures == 2);
        CHECK(node.unhealthy_until == 0);
        REQUIRE(!logs.empty());
        CHECK(string_or(logs.back(), "from") == "unhealthy");
        CHECK(string_or(logs.back(), "to") == "degraded");
    }
}

TEST_CASE("ProxyPool reconfigure resets state on effective relay changes and clamps unhealthy_until on lower recovery_seconds",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    store.put_account(make_account("acc-relay"));
    store.set_account_proxy("acc-relay", "inherit-node", true);
    std::atomic<std::int64_t> now{5000};

    auto cfg = make_pool_config(
        dir.path,
        {make_entry("inherit-node", "http://u:p@inherit.example.com:8080", true, "Inherit", std::nullopt),
         make_entry("explicit-node", "http://u:p@explicit.example.com:8080", true, "Explicit", false)},
        true, "strict", 2, 300);
    cfg.browser_proxy_relay = false;

    ProxyPool pool(cfg, {}, [&] { return now.load(); });
    pool.record_failure("inherit-node", "proxy_auth_unsupported");
    pool.record_failure("inherit-node", "proxy_auth_unsupported");
    pool.record_failure("explicit-node", "proxy_auth_unsupported");
    pool.record_failure("explicit-node", "proxy_auth_unsupported");
    CHECK(find_node(pool.nodes(&store), "inherit-node").status == "unhealthy");
    CHECK(find_node(pool.nodes(&store), "inherit-node").unhealthy_until == 5300);
    CHECK(find_node(pool.nodes(&store), "explicit-node").status == "unhealthy");
    CHECK(find_node(pool.nodes(&store), "explicit-node").unhealthy_until == 5300);

    // Lowering recovery_seconds clamps existing unhealthy_until immediately.
    now.store(5050);
    auto lower_recovery = cfg;
    lower_recovery.proxy_pool.recovery_seconds = 60;
    pool.reconfigure(lower_recovery);
    CHECK(find_node(pool.nodes(&store), "inherit-node").status == "unhealthy");
    CHECK(find_node(pool.nodes(&store), "inherit-node").unhealthy_until == 5110);
    CHECK(find_node(pool.nodes(&store), "explicit-node").unhealthy_until == 5110);

    // Raising recovery_seconds does not extend an existing unhealthy_until.
    now.store(5070);
    auto higher_recovery = lower_recovery;
    higher_recovery.proxy_pool.recovery_seconds = 600;
    pool.reconfigure(higher_recovery);
    CHECK(find_node(pool.nodes(&store), "inherit-node").unhealthy_until == 5110);
    CHECK(find_node(pool.nodes(&store), "explicit-node").unhealthy_until == 5110);

    // Enabling global browser_proxy_relay resets the inheriting node immediately,
    // while leaving explicit relay=false untouched.
    auto global_relay_on = higher_recovery;
    global_relay_on.browser_proxy_relay = true;
    pool.reconfigure(global_relay_on);
    {
        const auto inherited = find_node(pool.nodes(&store), "inherit-node");
        CHECK(inherited.status == "unknown");
        CHECK(inherited.consecutive_failures == 0);
        CHECK(inherited.unhealthy_until == 0);
        CHECK(inherited.last_error.empty());
        CHECK(pool.resolve_for_account("acc-relay", store).available);

        const auto explicit_node = find_node(pool.nodes(&store), "explicit-node");
        CHECK(explicit_node.status == "unhealthy");
        CHECK(explicit_node.consecutive_failures == 2);
        CHECK(explicit_node.unhealthy_until == 5110);
    }

    // Changing entry-level relay from false to true resets the explicit node immediately.
    auto entry_relay_on = global_relay_on;
    entry_relay_on.proxy_pool.proxies[1].relay = true;
    pool.reconfigure(entry_relay_on);
    {
        const auto explicit_node = find_node(pool.nodes(&store), "explicit-node");
        CHECK(explicit_node.status == "unknown");
        CHECK(explicit_node.consecutive_failures == 0);
        CHECK(explicit_node.unhealthy_until == 0);
        CHECK(explicit_node.last_error.empty());
    }
}

TEST_CASE("ProxyPool record_success and record_failure ignore feedback with mismatched expected_url",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    std::atomic<std::int64_t> now{4200};

    auto cfg = make_pool_config(dir.path, {make_entry("jp-1", "http://old.example.com:8080", true)}, true, "strict", 2,
                                300);
    ProxyPool pool(cfg, {}, [&] { return now.load(); });

    // Repoint jp-1 to a new URL.
    auto updated = cfg;
    updated.proxy_pool.proxies[0].url = "http://new.example.com:8080";
    pool.reconfigure(updated);

    // Stale in-flight failure/success carrying the old URL must be ignored.
    pool.record_failure("jp-1", "proxy_timeout", 0, false, "http://old.example.com:8080");
    pool.record_success("jp-1", 15, false, "http://old.example.com:8080");
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "unknown");
        CHECK(node.consecutive_failures == 0);
        CHECK(node.last_error.empty());
        CHECK(node.last_success_at == 0);
    }

    // Feedback matching the current URL applies normally.
    pool.record_failure("jp-1", "proxy_timeout", 0, false, "http://new.example.com:8080");
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "degraded");
        CHECK(node.consecutive_failures == 1);
        CHECK(node.last_error == "proxy_timeout");
    }
    pool.record_success("jp-1", 12, false, "http://new.example.com:8080");
    {
        const auto node = find_node(pool.nodes(&store), "jp-1");
        CHECK(node.status == "healthy");
        CHECK(node.consecutive_failures == 0);
        CHECK(node.last_error.empty());
        CHECK(node.last_success_at == 4200);
    }
}

TEST_CASE("ProxyPool skips inconclusive probe results and isolates non-standard prober/log-sink exceptions",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);

    // 1. Inconclusive probe results never mutate node health state.
    {
        auto prober = [](const ProxyPoolEntry &entry, unsigned, std::string_view, std::stop_token) -> ProxyProbeResult {
            if (entry.id == "jp-1") return ProxyProbeResult{false, 25, "network_init", true};
            if (entry.id == "us-1") return ProxyProbeResult{false, 30, "ca_bundle_error", true};
            return ProxyProbeResult{true, 10, "", true};
        };
        auto cfg = make_pool_config(
            dir.path,
            {make_entry("jp-1", "http://jp.example.com:8080", true),
             make_entry("us-1", "http://us.example.com:8080", true),
             make_entry("sg-1", "http://sg.example.com:8080", true)},
            true, "strict", 2, 300);
        ProxyPool pool(cfg, prober, [] { return 9500; });
        pool.record_failure("jp-1", "prior_err");

        (void)pool.check_now(std::nullopt, &store);

        const auto jp = find_node(pool.nodes(&store), "jp-1");
        CHECK(jp.status == "degraded");
        CHECK(jp.consecutive_failures == 1);
        CHECK(jp.last_error == "prior_err");
        CHECK(jp.last_checked_at == 0);
        CHECK(jp.last_latency_ms == 0);

        const auto us = find_node(pool.nodes(&store), "us-1");
        CHECK(us.status == "unknown");
        CHECK(us.consecutive_failures == 0);
        CHECK(us.last_error.empty());
        CHECK(us.last_checked_at == 0);

        const auto sg = find_node(pool.nodes(&store), "sg-1");
        CHECK(sg.status == "unknown");
        CHECK(sg.last_checked_at == 0);
    }

    // 2. Non-std::exception from prober and throwing log sink inside worker threads never terminate.
    {
        auto throwing_prober = [](const ProxyPoolEntry &entry, unsigned, std::string_view,
                                  std::stop_token) -> ProxyProbeResult {
            if (entry.id == "p1") throw 42;
            return ProxyProbeResult{true, 5, ""};
        };
        auto cfg = make_pool_config(
            dir.path,
            {make_entry("p1", "http://p1.example.com:8080", true),
             make_entry("p2", "http://p2.example.com:8080", true),
             make_entry("p3", "http://p3.example.com:8080", true)},
            true, "strict", 2, 300);
        ProxyPool pool(cfg, throwing_prober, [] { return 9600; });
        pool.set_log_sink([](json::object) { throw std::runtime_error("sink failure"); });

        REQUIRE_NOTHROW((void)pool.check_now(std::nullopt, &store));
        CHECK(find_node(pool.nodes(&store), "p1").status == "degraded");
        CHECK(find_node(pool.nodes(&store), "p1").last_error == "proxy_failed");
        CHECK(find_node(pool.nodes(&store), "p2").status == "healthy");
        CHECK(find_node(pool.nodes(&store), "p3").status == "healthy");
    }
}

TEST_CASE("default_proxy_probe handles HTTP 204, HTTP 405, HTTP 407, HTTP 502, and closed loopback port offline",
          "[proxy-pool][proxy_pool]") {
    const std::string target_url = "http://127.0.0.1:80/generate_204";

    // (a) HTTP 204 success.
    {
        MockHttpProxyServer server("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n");
        const auto entry = make_entry("ok-204", "http://127.0.0.1:" + std::to_string(server.port()));
        const auto res = default_proxy_probe(entry, 5, target_url);
        CHECK(res.ok);
        CHECK_FALSE(res.inconclusive);
        CHECK(res.error.empty());
        CHECK(res.latency_ms >= 0);
    }

    // Plain HTTP 405 Method Not Allowed also indicates a working proxy.
    {
        MockHttpProxyServer server("HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        const auto entry = make_entry("ok-405", "http://127.0.0.1:" + std::to_string(server.port()));
        const auto res = default_proxy_probe(entry, 5, target_url);
        CHECK(res.ok);
        CHECK_FALSE(res.inconclusive);
        CHECK(res.error.empty());
        CHECK(res.latency_ms >= 0);
    }

    // (b) HTTP 407 Proxy Authentication Required -> proxy_auth.
    {
        const std::string reply_407 =
            "HTTP/1.1 407 Proxy Authentication Required\r\n"
            "Proxy-Authenticate: Basic realm=test\r\n"
            "Content-Length: 0\r\n"
            "Connection: close\r\n\r\n";
        MockHttpProxyServer server(reply_407);
        const auto entry = make_entry("auth-407", "http://127.0.0.1:" + std::to_string(server.port()));
        const auto res = default_proxy_probe(entry, 5, target_url);
        CHECK_FALSE(res.ok);
        CHECK_FALSE(res.inconclusive);
        CHECK(res.error == "proxy_auth");
    }

    // Plain HTTP 502 Bad Gateway -> http_502.
    {
        MockHttpProxyServer server("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        const auto entry = make_entry("bad-502", "http://127.0.0.1:" + std::to_string(server.port()));
        const auto res = default_proxy_probe(entry, 5, target_url);
        CHECK_FALSE(res.ok);
        CHECK_FALSE(res.inconclusive);
        CHECK(res.error == "http_502");
    }

    // (c) Closed loopback port -> proxy_failed.
    {
        namespace asio = boost::asio;
        using tcp = asio::ip::tcp;
        asio::io_context io;
        tcp::socket reserved(io);
        reserved.open(tcp::v4());
        reserved.bind({asio::ip::address_v4::loopback(), 0});
        const auto closed_port = reserved.local_endpoint().port();

        const auto entry = make_entry("closed", "http://127.0.0.1:" + std::to_string(closed_port));
        const auto res = default_proxy_probe(entry, 5, target_url);
        CHECK_FALSE(res.ok);
        CHECK_FALSE(res.inconclusive);
        CHECK(res.error == "proxy_failed");
    }
}

TEST_CASE("ProxyPool snapshot redacts credentials and summary_json contains only the 6 aggregate fields",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    store.put_account(make_account("a1"));
    store.put_account(make_account("a2"));
    store.put_account(make_account("a3"));
    store.set_account_proxy("a1", "jp-1", true);
    store.set_account_proxy("a2", "jp-1", false);
    store.set_account_proxy("a3", "us-1", true);

    auto cfg = make_pool_config(
        dir.path,
        {make_entry("jp-1", "http://alice:hunter2@jp.example.com:8080", true, "Tokyo", true),
         make_entry("us-1", "socks5://us.example.com:1080", true, "Virginia", std::nullopt),
         make_entry("eu-1", "http://bob:secretpw@eu.example.com:3128", false, "Frankfurt", false),
         make_entry("sg-1", "http://sg.example.com:8080", true, "Singapore", std::nullopt)},
        true, "strict", 2, 300);

    ProxyPool pool(cfg, {}, [] { return 4000; });
    pool.record_success("jp-1", 25, true);
    pool.record_failure("us-1", "proxy_timeout");
    pool.record_failure("us-1", "proxy_timeout");
    pool.record_failure("sg-1", "proxy_connect");

    const auto snap = pool.snapshot(&store);
    CHECK(bool_or(snap, "enabled"));
    CHECK(string_or(snap, "failover_policy") == "strict");
    CHECK(snap.at("health_check_interval_seconds").to_number<unsigned>() == 300);
    const auto &proxies = snap.at("proxies").as_array();
    REQUIRE(proxies.size() == 4);

    const auto &jp = proxies[0].as_object();
    CHECK(string_or(jp, "id") == "jp-1");
    CHECK(string_or(jp, "url_redacted") == "http://***@jp.example.com:8080");
    CHECK(bool_or(jp, "has_credentials") == true);
    CHECK(jp.at("relay").is_bool());
    CHECK(jp.at("relay").as_bool() == true);
    CHECK(jp.at("bound_accounts").to_number<std::size_t>() == 2);
    CHECK(string_or(jp, "status") == "healthy");

    const auto &us = proxies[1].as_object();
    CHECK(string_or(us, "url_redacted") == "socks5://us.example.com:1080");
    CHECK(bool_or(us, "has_credentials") == false);
    CHECK(us.at("relay").is_null());
    CHECK(us.at("bound_accounts").to_number<std::size_t>() == 1);
    CHECK(string_or(us, "status") == "unhealthy");

    const auto &eu = proxies[2].as_object();
    CHECK(string_or(eu, "url_redacted") == "http://***@eu.example.com:3128");
    CHECK(bool_or(eu, "has_credentials") == true);
    CHECK(eu.at("relay").is_bool());
    CHECK(eu.at("relay").as_bool() == false);
    CHECK(eu.at("bound_accounts").to_number<std::size_t>() == 0);
    CHECK(string_or(eu, "status") == "disabled");

    const std::string snap_text = json::serialize(snap);
    CHECK(snap_text.find("alice") == std::string::npos);
    CHECK(snap_text.find("hunter2") == std::string::npos);
    CHECK(snap_text.find("bob") == std::string::npos);
    CHECK(snap_text.find("secretpw") == std::string::npos);

    const auto summary = pool.summary_json();
    CHECK(summary.size() == 6);
    CHECK(bool_or(summary, "enabled") == true);
    CHECK(string_or(summary, "failover_policy") == "strict");
    CHECK(summary.at("count").to_number<std::size_t>() == 4);
    CHECK(summary.at("enabled_count").to_number<std::size_t>() == 3);
    CHECK(summary.at("healthy_count").to_number<std::size_t>() == 1);
    CHECK(summary.at("unhealthy_count").to_number<std::size_t>() == 1);

    const std::string summary_text = json::serialize(summary);
    CHECK(summary_text.find("example.com") == std::string::npos);
    CHECK(summary_text.find("http://") == std::string::npos);
    CHECK(summary_text.find("socks5://") == std::string::npos);
    CHECK(summary_text.find("alice") == std::string::npos);
    CHECK(summary_text.find("hunter2") == std::string::npos);
}

TEST_CASE("ProxyPool inspect_account is read-only and accurate across all routing modes",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    store.put_account(make_account("acc-1"));
    const auto before_bindings = store.all_account_proxies();

    // Disabled pool mode.
    {
        auto cfg = make_pool_config(dir.path, {make_entry("jp-1", "http://jp.example.com:8080", true)}, false);
        ProxyPool pool(cfg);

        const auto direct = pool.inspect_account("acc-1", AccountProxyBinding{"direct", true, 0});
        CHECK(direct.effective_proxy_id == "direct");
        CHECK(direct.proxy_status == "direct");

        const auto global = pool.inspect_account("acc-1", AccountProxyBinding{"global", true, 0});
        CHECK(global.effective_proxy_id == "global");
        CHECK(global.proxy_status == "global");

        const auto pool_pin = pool.inspect_account("acc-1", AccountProxyBinding{"jp-1", true, 0});
        CHECK(pool_pin.effective_proxy_id == "global");
        CHECK(pool_pin.proxy_status == "global");

        const auto unbound = pool.inspect_account("acc-1", std::nullopt);
        CHECK(unbound.effective_proxy_id == "global");
        CHECK(unbound.proxy_status == "global");
    }

    // Enabled pool: strict vs sticky_failover.
    std::atomic<std::int64_t> now{6000};
    auto cfg = make_pool_config(
        dir.path,
        {make_entry("jp-1", "http://jp.example.com:8080", true),
         make_entry("us-1", "http://us.example.com:8080", true),
         make_entry("eu-off", "http://eu.example.com:8080", false)},
        true, "strict", 2, 300);
    ProxyPool pool(cfg, {}, [&] { return now.load(); });
    pool.record_success("us-1");
    pool.record_failure("jp-1", "proxy_timeout");
    pool.record_failure("jp-1", "proxy_timeout");

    // Strict mode checks.
    {
        const auto direct = pool.inspect_account("acc-1", AccountProxyBinding{"direct", true, 0});
        CHECK(direct.effective_proxy_id == "direct");
        CHECK(direct.proxy_status == "direct");

        const auto global = pool.inspect_account("acc-1", AccountProxyBinding{"global", true, 0});
        CHECK(global.effective_proxy_id == "global");
        CHECK(global.proxy_status == "global");

        const auto unassigned = pool.inspect_account("acc-1", std::nullopt);
        CHECK(unassigned.effective_proxy_id.empty());
        CHECK(unassigned.proxy_status == "unassigned");

        const auto healthy = pool.inspect_account("acc-1", AccountProxyBinding{"us-1", true, 0});
        CHECK(healthy.effective_proxy_id == "us-1");
        CHECK(healthy.proxy_status == "healthy");

        const auto unhealthy = pool.inspect_account("acc-1", AccountProxyBinding{"jp-1", true, 0});
        CHECK(unhealthy.effective_proxy_id == "jp-1");
        CHECK(unhealthy.proxy_status == "unhealthy");

        const auto disabled = pool.inspect_account("acc-1", AccountProxyBinding{"eu-off", true, 0});
        CHECK(disabled.effective_proxy_id == "eu-off");
        CHECK(disabled.proxy_status == "disabled");

        const auto missing = pool.inspect_account("acc-1", AccountProxyBinding{"ghost", true, 0});
        CHECK(missing.effective_proxy_id == "ghost");
        CHECK(missing.proxy_status == "missing");

        const auto stale_auto = pool.inspect_account("acc-1", AccountProxyBinding{"ghost", false, 0});
        CHECK(stale_auto.effective_proxy_id.empty());
        CHECK(stale_auto.proxy_status == "unassigned");
    }

    // Sticky failover mode previews healthy alternate without mutating binding metadata.
    auto failover_cfg = cfg;
    failover_cfg.proxy_pool.failover_policy = "sticky_failover";
    pool.reconfigure(failover_cfg);
    {
        const auto view = pool.inspect_account("acc-1", AccountProxyBinding{"jp-1", true, 0});
        CHECK(view.proxy_id == "jp-1");
        CHECK(view.proxy_pinned);
        CHECK(view.effective_proxy_id == "us-1");
        CHECK(view.proxy_status == "healthy");

        const auto view_disabled = pool.inspect_account("acc-1", AccountProxyBinding{"eu-off", true, 0});
        CHECK(view_disabled.effective_proxy_id == "us-1");
        CHECK(view_disabled.proxy_status == "healthy");

        const auto view_missing = pool.inspect_account("acc-1", AccountProxyBinding{"ghost", true, 0});
        CHECK(view_missing.effective_proxy_id == "us-1");
        CHECK(view_missing.proxy_status == "healthy");
    }

    CHECK(store.all_account_proxies().size() == before_bindings.size());

    // With binding counts under uneven load, inspect_account matches resolve_for_account in both directions.
    {
        store.put_account(make_account("acc-failover"));
        store.set_account_proxy("acc-failover", "jp-1", true);
        for (int i = 0; i < 3; ++i) {
            const std::string id = "load-us-" + std::to_string(i);
            store.put_account(make_account(id));
            store.set_account_proxy(id, "us-1", true);
        }

        auto load_cfg = make_pool_config(
            dir.path,
            {make_entry("jp-1", "http://jp.example.com:8080", true),
             make_entry("us-1", "http://us.example.com:8080", true),
             make_entry("sg-1", "http://sg.example.com:8080", true)},
            true, "sticky_failover", 2, 300);
        ProxyPool load_pool(load_cfg, {}, [&] { return now.load(); });
        load_pool.record_success("us-1");
        load_pool.record_success("sg-1");
        load_pool.record_failure("jp-1", "proxy_timeout");
        load_pool.record_failure("jp-1", "proxy_timeout");

        // us-1 has 3 accounts, sg-1 has 0 -> both resolve_for_account and inspect_account pick sg-1.
        auto counts = ProxyPool::count_bindings(store.all_account_proxies());
        const auto resolved1 = load_pool.resolve_for_account("acc-failover", store);
        const auto inspected1 = load_pool.inspect_account("acc-failover", store.account_proxy("acc-failover"), &counts);
        CHECK(resolved1.available);
        CHECK(resolved1.failover_active);
        CHECK(resolved1.proxy_id == "sg-1");
        CHECK(inspected1.effective_proxy_id == resolved1.proxy_id);
        CHECK(inspected1.proxy_status == "healthy");

        // Now give sg-1 5 accounts (heavier than us-1's 3): acc-failover stays on its remembered sg-1
        // in both resolve_for_account and inspect_account, while a fresh account picks us-1 in both.
        store.put_account(make_account("acc-failover-2"));
        store.set_account_proxy("acc-failover-2", "jp-1", true);
        for (int i = 0; i < 5; ++i) {
            const std::string id = "load-sg-" + std::to_string(i);
            store.put_account(make_account(id));
            store.set_account_proxy(id, "sg-1", true);
        }
        counts = ProxyPool::count_bindings(store.all_account_proxies());
        const auto resolved_sticky = load_pool.resolve_for_account("acc-failover", store);
        const auto inspected_sticky =
            load_pool.inspect_account("acc-failover", store.account_proxy("acc-failover"), &counts);
        CHECK(resolved_sticky.available);
        CHECK(resolved_sticky.failover_active);
        CHECK(resolved_sticky.proxy_id == "sg-1");
        CHECK(inspected_sticky.effective_proxy_id == "sg-1");
        CHECK(inspected_sticky.proxy_status == "healthy");

        const auto inspected2 =
            load_pool.inspect_account("acc-failover-2", store.account_proxy("acc-failover-2"), &counts);
        const auto resolved2 = load_pool.resolve_for_account("acc-failover-2", store);
        CHECK(resolved2.available);
        CHECK(resolved2.failover_active);
        CHECK(resolved2.proxy_id == "us-1");
        CHECK(inspected2.effective_proxy_id == resolved2.proxy_id);
        CHECK(inspected2.proxy_status == "healthy");
    }
}

TEST_CASE("classify_failure treats proxy_pool_exhausted as non-retryable terminal failure",
          "[proxy-pool][proxy_pool]") {
    CHECK(classify_failure(Error(503, "proxy_pool_exhausted", "x"), 0, false).action == FailureAction::fail);
    CHECK(classify_failure(Error(503, "proxy_pool_exhausted", "x"), 0, true).action == FailureAction::fail);
    CHECK(classify_failure(Error(502, "proxy_failed", "x"), 0, false).action == FailureAction::fail);
    CHECK(classify_failure(Error(503, "proxy_auth_unsupported", "x"), 0, false).action == FailureAction::fail);
}

TEST_CASE("BackendRouter forwards ProxyPool without overwriting borrowed pool on reconfigure",
          "[proxy-pool][proxy_pool][backend]") {
    TempDir dir;
    Store store(dir.path);
    const auto account = make_account("acc-router");
    store.put_account(account);
    store.set_backend(account.id, "camoufox");

    auto live_cfg = make_pool_config(
        dir.path, {make_entry("jp-1", "http://jp.example.com:8080", true)}, true, "sticky_failover", 2, 120);
    live_cfg.proxy_pool.health_check_interval_seconds = 180;
    ProxyPool pool(live_cfg);

    StubBackend *created_stub = nullptr;
    BackendRouter stub_router(
        live_cfg, store,
        [&](std::string_view, const Config &, Store &) {
            auto backend = std::make_unique<StubBackend>();
            created_stub = backend.get();
            return backend;
        },
        {}, "windows-x64", &pool);

    CHECK(stub_router.proxy_pool() == &pool);
    CHECK(pool.enabled());
    (void)stub_router.probe(account);
    REQUIRE(created_stub != nullptr);

    // Reconfiguring the router with a stale snapshot updates owned gateways
    // without rolling back the borrowed ProxyPool's live configuration.
    auto stale_cfg = make_pool_config(dir.path, {}, false, "strict", 3, 300);
    stale_cfg.proxy_pool.health_check_interval_seconds = 300;
    stub_router.reconfigure(stale_cfg);

    CHECK(created_stub->reconfigure_calls() == 1);
    CHECK_FALSE(created_stub->last_config().proxy_pool.enabled);
    CHECK(pool.enabled());
    CHECK(pool.failover_policy() == "sticky_failover");
    CHECK(pool.health_check_interval_seconds() == 180);
    CHECK(pool.nodes().size() == 1);

    // Default BackendRouter factory forwards ProxyPool* into real gateways.
    auto strict_cfg = make_pool_config(
        dir.path, {make_entry("jp-1", "http://127.0.0.1:8080", true)}, true, "strict", 1, 300);
    ProxyPool real_pool(strict_cfg, {}, [] { return 1000; });
    real_pool.record_failure("jp-1", "proxy_timeout");
    store.set_account_proxy(account.id, "jp-1", true);

    BackendRouter real_router(strict_cfg, store, {}, {}, "windows-x64", &real_pool);
    CHECK(real_router.proxy_pool() == &real_pool);
    const auto err = capture_error([&] { (void)real_router.probe(account); });
    REQUIRE(err);
    CHECK(err->status == 503);
    CHECK(err->code == "proxy_pool_exhausted");
}

TEST_CASE("CamoufoxGateway enforces ProxyPool strict exhaustion and records passive proxy_auth_unsupported failures",
          "[proxy-pool][proxy_pool][camoufox]") {
    TempDir dir;
    Store store(dir.path);
    const auto account = make_account("acc-camoufox");
    store.put_account(account);
    save_minimal_firefox_identity(store, account.id);

    const fs::path fake_dir = dir.path / "fake-camoufox";
    const fs::path fake_exe = fake_dir / "camoufox.exe";
    write_text(fake_exe, "");
    write_text(fake_dir / "application.ini", "[App]\nVendor=Mozilla\nVersion=158.0.1\n");
    write_text(fake_dir / "properties.json", "[]");

    // 1. Strict unhealthy node throws 503 proxy_pool_exhausted before launching browser.
    {
        auto cfg = make_pool_config(
            dir.path, {make_entry("jp-1", "http://127.0.0.1:8080", true)}, true, "strict", 2, 300);
        cfg.browser_executable = fake_exe;
        ProxyPool pool(cfg, {}, [] { return 1000; });
        store.set_account_proxy(account.id, "jp-1", true);
        pool.record_failure("jp-1", "proxy_timeout");
        pool.record_failure("jp-1", "proxy_timeout");

        CamoufoxGateway gateway(cfg, store, &pool);
        const auto err = capture_error([&] { (void)gateway.probe(account); });
        REQUIRE(err);
        CHECK(err->status == 503);
        CHECK(err->code == "proxy_pool_exhausted");
        CHECK_FALSE(bool_or(gateway.diagnostics(), "running"));
    }

    // 2. Pinned credentialed proxy with relay=false throws 503 proxy_auth_unsupported and records passive failure.
    {
        auto cfg = make_pool_config(
            dir.path,
            {make_entry("auth-node", "http://alice:hunter2@127.0.0.1:8080", true, "Auth", false)},
            true, "strict", 2, 300);
        cfg.browser_executable = fake_exe;
        cfg.browser_proxy_relay = false;
        ProxyPool pool(cfg, {}, [] { return 1000; });
        store.set_account_proxy(account.id, "auth-node", true);

        CamoufoxGateway gateway(cfg, store, &pool);
        const auto err1 = capture_error([&] { (void)gateway.probe(account); });
        REQUIRE(err1);
        CHECK(err1->status == 503);
        CHECK(err1->code == "proxy_auth_unsupported");
        CHECK_FALSE(bool_or(gateway.diagnostics(), "running"));

        const auto after1 = find_node(pool.nodes(&store), "auth-node");
        CHECK(after1.consecutive_failures == 1);
        CHECK(after1.status == "degraded");
        CHECK(after1.last_error == "proxy_auth_unsupported");

        // Second passive failure reaches failure_threshold=2 -> unhealthy; third attempt fails fast with 503.
        const auto err2 = capture_error([&] { (void)gateway.probe(account); });
        REQUIRE(err2);
        CHECK(err2->code == "proxy_auth_unsupported");
        CHECK(find_node(pool.nodes(&store), "auth-node").status == "unhealthy");

        const auto err3 = capture_error([&] { (void)gateway.probe(account); });
        REQUIRE(err3);
        CHECK(err3->status == 503);
        CHECK(err3->code == "proxy_pool_exhausted");
    }
}

#ifdef AIS2API_HAS_SPIDERMONKEY
TEST_CASE("SpiderMonkeyGateway enforces ProxyPool strict exhaustion and records passive failure on closed loopback port",
          "[proxy-pool][proxy_pool][spidermonkey]") {
    TempDir dir;
    Store store(dir.path);
    const auto account = make_account("acc-sm");
    store.put_account(account);
    save_minimal_firefox_identity(store, account.id);

    // 1. Strict unhealthy node throws 503 proxy_pool_exhausted.
    {
        auto cfg = make_pool_config(
            dir.path, {make_entry("jp-1", "http://127.0.0.1:8080", true)}, true, "strict", 2, 300);
        ProxyPool pool(cfg, {}, [] { return 1000; });
        store.set_account_proxy(account.id, "jp-1", true);
        pool.record_failure("jp-1", "proxy_timeout");
        pool.record_failure("jp-1", "proxy_timeout");

        SpiderMonkeyGateway gateway(cfg, store, &pool);
        const auto err = capture_error([&] { (void)gateway.probe(account); });
        REQUIRE(err);
        CHECK(err->status == 503);
        CHECK(err->code == "proxy_pool_exhausted");
    }

    // 2. Enabled pool node pointing at a closed loopback port fails with proxy_failed and records passive failure.
    {
        namespace asio = boost::asio;
        using tcp = asio::ip::tcp;
        asio::io_context io;
        tcp::socket reserved(io);
        reserved.open(tcp::v4());
        reserved.bind({asio::ip::address_v4::loopback(), 0});
        const auto closed_port = reserved.local_endpoint().port();

        auto cfg = make_pool_config(
            dir.path,
            {make_entry("dead-local", "http://127.0.0.1:" + std::to_string(closed_port), true, "DeadLocal")},
            true, "strict", 2, 300);
        ProxyPool pool(cfg, {}, [] { return 1000; });
        store.set_account_proxy(account.id, "dead-local", true);

        SpiderMonkeyGateway gateway(cfg, store, &pool);
        const auto err = capture_error([&] { (void)gateway.probe(account); });
        REQUIRE(err);
        CHECK(err->status == 502);
        CHECK(err->code == "proxy_failed");

        const auto node = find_node(pool.nodes(&store), "dead-local");
        CHECK(node.consecutive_failures == 1);
        CHECK(node.status == "degraded");
        const bool expected_error = (node.last_error == "proxy_connect" || node.last_error == "proxy_failed");
        CHECK(expected_error);
    }
}
#endif

TEST_CASE("ProxyPool sticky_failover stays on remembered alternate across load changes and returns on recovery",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    store.put_account(make_account("acc-sticky"));
    store.put_account(make_account("acc-auto"));
    store.put_account(make_account("acc-new"));
    store.set_account_proxy("acc-sticky", "jp-1", true);
    store.set_account_proxy("acc-auto", "jp-1", false);
    store.set_account_proxy("acc-new", "jp-1", true);

    // Load sg-1 first so us-1 is the least-bound healthy alternate.
    for (int i = 0; i < 2; ++i) {
        const std::string id = "load-sg-init-" + std::to_string(i);
        store.put_account(make_account(id));
        store.set_account_proxy(id, "sg-1", true);
    }

    std::atomic<std::int64_t> now{7000};
    auto cfg = make_pool_config(
        dir.path,
        {make_entry("jp-1", "http://jp.example.com:8080", true),
         make_entry("us-1", "http://us.example.com:8080", true),
         make_entry("sg-1", "http://sg.example.com:8080", true)},
        true, "sticky_failover", 2, 300);
    ProxyPool pool(cfg, {}, [&] { return now.load(); });
    pool.record_success("us-1");
    pool.record_success("sg-1");
    pool.record_failure("jp-1", "proxy_timeout");
    pool.record_failure("jp-1", "proxy_timeout");

    const auto first_pin = pool.resolve_for_account("acc-sticky", store);
    const auto first_auto = pool.resolve_for_account("acc-auto", store);
    CHECK(first_pin.available);
    CHECK(first_pin.failover_active);
    CHECK(first_pin.proxy_id == "us-1");
    CHECK(first_auto.available);
    CHECK(first_auto.failover_active);
    CHECK(first_auto.proxy_id == "us-1");

    // Shift load heavily onto us-1 (5 bound vs sg-1's 2): existing failovers must NOT hop to sg-1.
    for (int i = 0; i < 5; ++i) {
        const std::string id = "load-us-shift-" + std::to_string(i);
        store.put_account(make_account(id));
        store.set_account_proxy(id, "us-1", true);
    }
    const auto shifted_counts = ProxyPool::count_bindings(store.all_account_proxies());

    const auto stayed_pin = pool.resolve_for_account("acc-sticky", store);
    const auto stayed_auto = pool.resolve_for_account("acc-auto", store);
    CHECK(stayed_pin.available);
    CHECK(stayed_pin.failover_active);
    CHECK(stayed_pin.proxy_id == "us-1");
    CHECK(stayed_auto.available);
    CHECK(stayed_auto.failover_active);
    CHECK(stayed_auto.proxy_id == "us-1");

    const auto inspected_pin =
        pool.inspect_account("acc-sticky", store.account_proxy("acc-sticky"), &shifted_counts);
    CHECK(inspected_pin.effective_proxy_id == "us-1");
    CHECK(inspected_pin.proxy_status == "healthy");

    // A fresh account with no remembered failover uses the current least-bound healthy alternate (sg-1).
    const auto fresh_new = pool.resolve_for_account("acc-new", store);
    CHECK(fresh_new.available);
    CHECK(fresh_new.failover_active);
    CHECK(fresh_new.proxy_id == "sg-1");

    // Reconfiguring to disable the remembered alternate prunes it and moves acc-sticky to sg-1.
    auto disabled_us_cfg = cfg;
    disabled_us_cfg.proxy_pool.proxies[1].enabled = false;
    pool.reconfigure(disabled_us_cfg);
    const auto after_disable = pool.resolve_for_account("acc-sticky", store);
    CHECK(after_disable.available);
    CHECK(after_disable.failover_active);
    CHECK(after_disable.proxy_id == "sg-1");

    // Re-enabling us-1 does not yank acc-sticky back from sg-1 while sg-1 is healthy, and
    // once primary jp-1 recovers, acc-sticky and acc-auto return to jp-1 and clear remembered failover.
    pool.reconfigure(cfg);
    pool.record_success("us-1");
    CHECK(pool.resolve_for_account("acc-sticky", store).proxy_id == "sg-1");

    pool.record_success("jp-1");
    const auto recovered_pin = pool.resolve_for_account("acc-sticky", store);
    const auto recovered_auto = pool.resolve_for_account("acc-auto", store);
    CHECK(recovered_pin.available);
    CHECK_FALSE(recovered_pin.failover_active);
    CHECK(recovered_pin.proxy_id == "jp-1");
    CHECK(recovered_auto.available);
    CHECK_FALSE(recovered_auto.failover_active);
    CHECK(recovered_auto.proxy_id == "jp-1");
}

TEST_CASE("camoufox_navigation_proxy_error classifies timeout, proxy, relay network, and non-proxy errors",
          "[proxy-pool][proxy_pool][camoufox]") {
    {
        const Error timeout(504, "browser_timeout", "Navigation timed out");
        CHECK(browser_detail::camoufox_navigation_proxy_error(timeout, false, false) == std::optional<std::string>("proxy_timeout"));
        CHECK(browser_detail::camoufox_navigation_proxy_error(timeout, true, false) == std::optional<std::string>("proxy_timeout"));
        CHECK(browser_detail::camoufox_navigation_proxy_error(timeout, true, true) == std::optional<std::string>("proxy_timeout"));
    }
    {
        Error proxy_connect(502, "proxy_failed", "Proxy refused connection");
        proxy_connect.network_detail = "proxy_connect";
        CHECK(browser_detail::camoufox_navigation_proxy_error(proxy_connect, false, false) ==
              std::optional<std::string>("proxy_connect"));

        const Error proxy_generic(502, "proxy_failed", "Proxy failed");
        CHECK(browser_detail::camoufox_navigation_proxy_error(proxy_generic, true, false) ==
              std::optional<std::string>("proxy_failed"));
    }
    {
        const Error auth_unsupported(503, "proxy_auth_unsupported", "Proxy auth requires relay");
        CHECK(browser_detail::camoufox_navigation_proxy_error(auth_unsupported, false, false) ==
              std::optional<std::string>("proxy_auth_unsupported"));

        Error auth_detailed(503, "proxy_auth_unsupported", "Proxy auth rejected");
        auth_detailed.network_detail = "proxy_auth";
        CHECK(browser_detail::camoufox_navigation_proxy_error(auth_detailed, false, false) ==
              std::optional<std::string>("proxy_auth"));
    }
    {
        Error net(502, "network_failed", "Connection reset");
        net.network_detail = "connection_reset";
        CHECK(browser_detail::camoufox_navigation_proxy_error(net, true, true) ==
              std::optional<std::string>("proxy_failed"));
        CHECK_FALSE(browser_detail::camoufox_navigation_proxy_error(net, true, false).has_value());
        CHECK_FALSE(browser_detail::camoufox_navigation_proxy_error(net, false, true).has_value());
        CHECK_FALSE(browser_detail::camoufox_navigation_proxy_error(net, false, false).has_value());
    }
    {
        const Error disconnected(502, "browser_disconnected", "Browser closed");
        const Error cancelled(499, "cancelled", "Cancelled");
        const Error region(403, "region_blocked", "Blocked");
        CHECK_FALSE(browser_detail::camoufox_navigation_proxy_error(disconnected, true, true).has_value());
        CHECK_FALSE(browser_detail::camoufox_navigation_proxy_error(cancelled, true, true).has_value());
        CHECK_FALSE(browser_detail::camoufox_navigation_proxy_error(region, true, true).has_value());
    }
}

TEST_CASE("ProxyRelay failures counter increments twice on repeated identical upstream connect failures",
          "[proxy-pool][proxy_pool][relay]") {
    namespace asio = boost::asio;
    using tcp = asio::ip::tcp;

    asio::io_context io;
    tcp::socket reserved(io);
    reserved.open(tcp::v4());
    reserved.bind({asio::ip::address_v4::loopback(), 0});
    const auto closed_port = reserved.local_endpoint().port();

    const auto parsed = parse_proxy("http://127.0.0.1:" + std::to_string(closed_port));
    REQUIRE(parsed);

    browser_detail::ProxyRelay relay;
    const auto relay_port = relay.start(*parsed);
    CHECK(relay.failures() == 0);
    CHECK(relay.last_error().empty());

    auto attempt_connect = [&] {
        asio::io_context client_io;
        tcp::socket client(client_io);
        client.connect({asio::ip::address_v4::loopback(), relay_port});
        const std::string request =
            "CONNECT aistudio.google.com:443 HTTP/1.1\r\nHost: aistudio.google.com:443\r\n\r\n";
        asio::write(client, asio::buffer(request));
        std::string response;
        auto buffer = asio::dynamic_buffer(response, 4096);
        const auto size = asio::read_until(client, buffer, "\r\n\r\n");
        response.resize(size);
        return response;
    };

    const auto reply1 = attempt_connect();
    CHECK(reply1.starts_with("HTTP/1.1 502"));
    const auto err1 = relay.last_error();
    CHECK_FALSE(err1.empty());
    CHECK(relay.failures() == 1);

    const auto reply2 = attempt_connect();
    CHECK(reply2.starts_with("HTTP/1.1 502"));
    const auto err2 = relay.last_error();
    CHECK(err2 == err1);
    CHECK(relay.failures() == 2);
}

TEST_CASE("Camoufox resident-page proxy reaction gates relay failures behind transport errors",
          "[proxy-pool][proxy_pool][camoufox]") {
    {
        Error err(502, "upstream_error", "fetch failed");
        err.upstream_status = 0;
        const auto no_relay = browser_detail::camoufox_page_proxy_reaction(err, true, false, false);
        CHECK(no_relay.recheck);
        CHECK_FALSE(no_relay.failure_code.has_value());

        const auto with_relay = browser_detail::camoufox_page_proxy_reaction(err, true, false, true);
        CHECK(with_relay.recheck);
        CHECK(with_relay.failure_code == std::optional<std::string>("proxy_failed"));

        const auto non_pool = browser_detail::camoufox_page_proxy_reaction(err, false, false, true);
        CHECK_FALSE(non_pool.recheck);
        CHECK_FALSE(non_pool.failure_code.has_value());
    }
    {
        Error timeout(504, "upstream_timeout", "header timeout");
        timeout.upstream_status = 0;
        const auto r = browser_detail::camoufox_page_proxy_reaction(timeout, true, false, true);
        CHECK(r.recheck);
        CHECK(r.failure_code == std::optional<std::string>("proxy_failed"));
    }
    {
        // Even if an unrelated background host incremented relay->failures(), real Google HTTP errors
        // and cancellations must neither blame the proxy nor drop the resident page.
        Error real_502(502, "upstream_error", "upstream 502");
        real_502.upstream_status = 502;
        const auto r502 = browser_detail::camoufox_page_proxy_reaction(real_502, true, false, true);
        CHECK_FALSE(r502.recheck);
        CHECK_FALSE(r502.failure_code.has_value());

        Error rate_limit(429, "rate_limit", "429");
        rate_limit.upstream_status = 429;
        const auto r429 = browser_detail::camoufox_page_proxy_reaction(rate_limit, true, false, true);
        CHECK_FALSE(r429.recheck);
        CHECK_FALSE(r429.failure_code.has_value());

        Error forbidden(403, "permission_denied", "403");
        forbidden.upstream_status = 403;
        const auto r403 = browser_detail::camoufox_page_proxy_reaction(forbidden, true, false, true);
        CHECK_FALSE(r403.recheck);
        CHECK_FALSE(r403.failure_code.has_value());

        const Error cancelled(499, "cancelled", "cancelled");
        const auto rc = browser_detail::camoufox_page_proxy_reaction(cancelled, true, false, true);
        CHECK_FALSE(rc.recheck);
        CHECK_FALSE(rc.failure_code.has_value());
        const auto rcm = browser_detail::camoufox_page_proxy_reaction(cancelled, true, true, true);
        CHECK_FALSE(rcm.recheck);
        CHECK_FALSE(rcm.failure_code.has_value());
    }
    {
        const Error incompat(502, "browser_incompatible", "ListModels failed");
        const Error btimeout(504, "browser_timeout", "ListModels timed out");
        const auto ri = browser_detail::camoufox_page_proxy_reaction(incompat, true, true, true);
        CHECK(ri.recheck);
        CHECK(ri.failure_code == std::optional<std::string>("proxy_failed"));
        const auto rt = browser_detail::camoufox_page_proxy_reaction(btimeout, true, true, false);
        CHECK(rt.recheck);
        CHECK_FALSE(rt.failure_code.has_value());
        CHECK_FALSE(browser_detail::camoufox_page_proxy_reaction(incompat, false, true, true).recheck);
        CHECK_FALSE(browser_detail::camoufox_page_proxy_reaction(incompat, true, false, true).recheck);

        Error models_http_429(502, "browser_incompatible", "ListModels returned an HTTP error");
        models_http_429.upstream_status = 429;
        const auto rm429 = browser_detail::camoufox_page_proxy_reaction(models_http_429, true, true, true);
        CHECK_FALSE(rm429.recheck);
        CHECK_FALSE(rm429.failure_code.has_value());
    }
    {
        Error direct_proxy(502, "proxy_failed", "proxy failed");
        direct_proxy.network_detail = "proxy_auth";
        const auto rp = browser_detail::camoufox_page_proxy_reaction(direct_proxy, true, false, false);
        CHECK_FALSE(rp.recheck);
        CHECK(rp.failure_code == std::optional<std::string>("proxy_auth"));
    }
}

TEST_CASE("ProxyPool forget_account clears remembered failover state", "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);
    const auto a1 = make_account("acc_forget_1");
    store.put_account(a1);
    store.set_account_proxy(a1.id, "p1", true);

    std::int64_t now = 1000;
    Config cfg = make_pool_config(dir.path, {
        make_entry("p1", "http://127.0.0.1:18101"),
        make_entry("p2", "http://127.0.0.1:18102"),
        make_entry("p3", "http://127.0.0.1:18103"),
    }, true, "sticky_failover", 1, 300);
    ProxyPool pool(cfg, {}, [&] { return now; });
    pool.record_failure("p1", "proxy_timeout");

    const auto first = pool.resolve_for_account(a1.id, store);
    REQUIRE(first.available);
    REQUIRE(first.failover_active);

    // Load up the chosen failover node so a fresh pick without memory chooses the other alternate.
    const std::string other = first.proxy_id == "p2" ? "p3" : "p2";
    for (int i = 0; i < 4; ++i) {
        const auto filler = make_account("acc_forget_fill_" + std::to_string(i));
        store.put_account(filler);
        store.set_account_proxy(filler.id, first.proxy_id, true);
    }
    CHECK(pool.resolve_for_account(a1.id, store).proxy_id == first.proxy_id);

    pool.forget_account(a1.id);
    CHECK(pool.resolve_for_account(a1.id, store).proxy_id == other);
}

TEST_CASE("ProxyPool unavailable_accounts matches resolve_for_account across policies and Store::enabled_account_ids",
          "[proxy-pool][proxy_pool]") {
    TempDir dir;
    Store store(dir.path);

    const std::vector<std::string> enabled_ids = {
        "acc_direct",
        "acc_global",
        "acc_pin_ok",
        "acc_pin_bad",
        "acc_pin_disabled",
        "acc_pin_missing",
        "acc_auto_ok",
        "acc_auto_bad",
        "acc_auto_disabled",
        "acc_auto_missing",
        "acc_unbound",
    };
    for (const auto &id : enabled_ids) store.put_account(make_account(id));

    Account disabled_acc = make_account("acc_disabled");
    disabled_acc.disabled = true;
    store.put_account(disabled_acc);

    store.put_account(make_account("acc_expired"));
    store.failure("acc_expired", "*", "login_expired");

    CHECK(store.enabled_account_ids() == enabled_ids);

    store.set_account_proxy("acc_direct", "direct", true);
    store.set_account_proxy("acc_global", "global", true);
    store.set_account_proxy("acc_pin_ok", "p_ok", true);
    store.set_account_proxy("acc_pin_bad", "p_bad", true);
    store.set_account_proxy("acc_pin_disabled", "p_off", true);
    store.set_account_proxy("acc_pin_missing", "p_missing", true);
    store.set_account_proxy("acc_auto_ok", "p_ok", false);
    store.set_account_proxy("acc_auto_bad", "p_bad", false);
    store.set_account_proxy("acc_auto_disabled", "p_off", false);
    store.set_account_proxy("acc_auto_missing", "p_missing", false);

    auto verify_matches = [&](ProxyPool &pool) {
        const auto ids = store.enabled_account_ids();
        const auto got = pool.unavailable_accounts(ids, store);
        std::vector<std::string> expected;
        for (const auto &id : ids) {
            if (!pool.resolve_for_account(id, store, false).available) expected.push_back(id);
        }
        CHECK(got == expected);
        return got;
    };

    const std::vector<ProxyPoolEntry> entries = {
        make_entry("p_ok", "http://127.0.0.1:18201", true),
        make_entry("p_bad", "http://127.0.0.1:18202", true),
        make_entry("p_off", "http://127.0.0.1:18203", false),
    };

    // 1. Strict mode with one healthy node, one unhealthy node, and one disabled node.
    {
        std::int64_t now = 2000;
        ProxyPool pool(make_pool_config(dir.path, entries, true, "strict", 1, 300), {}, [&] { return now; });
        pool.record_success("p_ok", 10);
        pool.record_failure("p_bad", "proxy_timeout");

        const auto unavail = verify_matches(pool);
        const std::vector<std::string> expected = {
            "acc_pin_bad",
            "acc_pin_disabled",
            "acc_pin_missing",
            "acc_auto_bad",
        };
        CHECK(unavail == expected);

        // Pool exhaustion in strict mode leaves only direct & global available.
        pool.record_failure("p_ok", "proxy_timeout");
        const auto exhausted = verify_matches(pool);
        const std::vector<std::string> expected_exhausted = {
            "acc_pin_ok",
            "acc_pin_bad",
            "acc_pin_disabled",
            "acc_pin_missing",
            "acc_auto_ok",
            "acc_auto_bad",
            "acc_auto_disabled",
            "acc_auto_missing",
            "acc_unbound",
        };
        CHECK(exhausted == expected_exhausted);

        // After recovery_seconds elapse, unhealthy nodes become eligible again while disabled/missing pins stay blocked.
        now += 301;
        const auto recovered = verify_matches(pool);
        const std::vector<std::string> expected_recovered = {
            "acc_pin_disabled",
            "acc_pin_missing",
        };
        CHECK(recovered == expected_recovered);
    }

    // 2. Sticky failover mode: failover covers unhealthy/disabled/missing nodes while an alternate is healthy.
    {
        std::int64_t now = 4000;
        ProxyPool pool(make_pool_config(dir.path, entries, true, "sticky_failover", 1, 300), {}, [&] { return now; });
        pool.record_success("p_ok", 10);
        pool.record_failure("p_bad", "proxy_timeout");
        // Seed remembered active failover for acc_pin_bad.
        REQUIRE(pool.resolve_for_account("acc_pin_bad", store, false).failover_active);

        const auto unavail = verify_matches(pool);
        CHECK(unavail.empty());

        // When every enabled pool node is unhealthy, only direct & global stay available.
        pool.record_failure("p_ok", "proxy_timeout");
        const auto exhausted = verify_matches(pool);
        const std::vector<std::string> expected_exhausted = {
            "acc_pin_ok",
            "acc_pin_bad",
            "acc_pin_disabled",
            "acc_pin_missing",
            "acc_auto_ok",
            "acc_auto_bad",
            "acc_auto_disabled",
            "acc_auto_missing",
            "acc_unbound",
        };
        CHECK(exhausted == expected_exhausted);
    }

    // 3. Disabled pool always reports zero unavailable accounts.
    {
        ProxyPool pool(make_pool_config(dir.path, entries, false, "strict", 1, 300), {}, [] { return 5000; });
        const auto unavail = verify_matches(pool);
        CHECK(unavail.empty());
    }
}
