// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/backend_router.hpp"
#include "ais2api/diagnostics.hpp"
#include "ais2api/management.hpp"
#include "ais2api/runtime.hpp"
#include "ais2api/tier_quota.hpp"
#include <boost/asio.hpp>
#include <boost/beast.hpp>
#include <catch2/catch_test_macros.hpp>
#include <algorithm>
#include <atomic>
#include <chrono>
#include <functional>
#include <memory>
#include <mutex>
#include <thread>
#include <vector>

using namespace ais2api;
namespace net = boost::asio;
namespace http = boost::beast::http;
using tcp = net::ip::tcp;
using namespace std::chrono_literals;

namespace {
struct Directory {
    fs::path path = fs::temp_directory_path() / ("ais2api-failover-" + random_hex(8));
    Directory() { fs::create_directories(path); }
    ~Directory() {
        std::error_code error;
        fs::remove_all(path, error);
    }
};

std::string import_account(Store &store, const std::string &cookie, const std::string &name = {}) {
    return string_or(store.import_accounts(json::value("SAPISID=synthetic-" + cookie), name)[0].as_object(), "id");
}

Account make_account(std::string id) {
    Account result;
    result.id = std::move(id);
    return result;
}

void stub_fpgen_model(const fs::path &data_dir) {
    const std::string content = "stub-fpgen";
    const auto digest = sha256(content);
    const FpgenModelPin pin{"model-2/2026", "https://example.com/model.zip", digest, content.size(),
                            {{"values.dat.zst", digest}}};
    const auto dir = fpgen_model_directory(data_dir, pin);
    fs::create_directories(dir);
    atomic_write(dir / "values.dat.zst", content);
    atomic_write(dir / ".ais2api-model.json",
                 json::serialize(json::object{{"version", 1}, {"tag", pin.tag}, {"sha256", pin.sha256}}));
    atomic_write(data_dir / "runtime-manifest.json",
                 json::serialize(json::object{
                     {"version", 1},
                     {"fpgen_model", json::object{{"tag", pin.tag},
                                                  {"url", pin.url},
                                                  {"size", pin.size},
                                                  {"sha256", pin.sha256},
                                                  {"file_sha256", json::object{{"values.dat.zst", digest}}}}}}));
}

json::object text_event(std::string text) {
    json::array parts{json::object{{"text", std::move(text)}}};
    json::array candidates{
        json::object{{"index", 0}, {"content", json::object{{"role", "model"}, {"parts", std::move(parts)}}}}};
    return {{"candidates", std::move(candidates)}, {"responseId", "synthetic-failover"}};
}

json::object finish_event() {
    json::array candidates{json::object{{"index", 0}, {"finishReason", "STOP"}}};
    return {{"candidates", std::move(candidates)},
            {"usageMetadata",
             json::object{{"promptTokenCount", 4}, {"candidatesTokenCount", 2}, {"totalTokenCount", 6}}}};
}

struct AttemptRecord {
    std::string backend;
    std::string account_id;
    std::string model;
};

struct FailoverState {
    std::mutex mutex;
    std::vector<AttemptRecord> attempts;
    std::vector<std::string> events;
    std::function<void(std::string_view backend, const Account &account, const Request &request, unsigned backend_call)>
        behavior;
    std::map<std::string, unsigned, std::less<>> backend_calls;
    // The benefit tier each account's page reports.
    std::map<std::string, std::string, std::less<>> tiers;
};

class ScriptedGateway final : public GenerationBackend {
  public:
    ScriptedGateway(std::string name, std::shared_ptr<FailoverState> state)
        : name_(std::move(name)), state_(std::move(state)) {}

    void generate(const Request &request, const Account &account, const EventSink &emit, std::stop_token) override {
        unsigned call_index = 0;
        std::function<void(std::string_view, const Account &, const Request &, unsigned)> behavior;
        {
            std::lock_guard lock(state_->mutex);
            call_index = ++state_->backend_calls[name_];
            state_->attempts.push_back({name_, account.id, request.model});
            behavior = state_->behavior;
        }
        if (behavior) behavior(name_, account, request, call_index);
        emit(text_event("ok:" + name_));
        emit(finish_event());
    }

    json::array models(const Account &, std::stop_token) override { return {}; }
    json::object probe(const Account &, std::stop_token) override { return {{"ok", true}, {"status", "ok"}}; }
    json::object diagnostics() override { return {{"status", name_ + "_ready"}}; }
    std::string benefit_tier(const Account &account) override {
        std::lock_guard lock(state_->mutex);
        const auto found = state_->tiers.find(account.id);
        return found == state_->tiers.end() ? std::string() : found->second;
    }
    void reconfigure(const Config &) override {}
    void close() override {
        std::lock_guard lock(state_->mutex);
        state_->events.push_back(name_ + ":close");
    }
    void reset_session() override {
        std::lock_guard lock(state_->mutex);
        state_->events.push_back(name_ + ":reset_session");
    }
    void clear_template() override {
        std::lock_guard lock(state_->mutex);
        state_->events.push_back(name_ + ":clear_template");
    }
    bool release_idle() override { return false; }

  private:
    std::string name_;
    std::shared_ptr<FailoverState> state_;
};

void receive_timeout(tcp::socket &socket) {
#ifdef _WIN32
    DWORD timeout = 5000;
#else
    timeval timeout{5, 0};
#endif
    if (::setsockopt(socket.native_handle(), SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char *>(&timeout),
                     sizeof(timeout)) != 0)
        throw std::runtime_error("Cannot configure failover test receive timeout");
}

struct FailoverServer {
    Directory directory;
    Config config;
    std::string key = "failover-test-" + random_hex(24);
    std::shared_ptr<FailoverState> state = std::make_shared<FailoverState>();
    std::unique_ptr<Store> router_store;
    std::string first_id;
    std::string second_id;
    std::jthread thread;
    std::atomic<bool> failed{false};

    FailoverServer(unsigned max_attempts = 3, BackendRouter::Readiness readiness = {}, std::string platform = {}) {
        net::io_context io;
        tcp::acceptor available(io, {tcp::v4(), 0});
        config.port = available.local_endpoint().port();
        available.close();
        config.data_dir = directory.path / "data";
        config.config_file = directory.path / "config.json";
        config.default_account_backend = "auto";
        const auto fake_camoufox = directory.path / "camoufox.exe";
        atomic_write(fake_camoufox, "stub");
        config.browser_executable = fake_camoufox;
        stub_fpgen_model(config.data_dir);
        config.limits.max_attempts = max_attempts;
        config.limits.queue_seconds = 5;
        config.limits.generation_seconds = 5;
        config.limits.stream_idle_seconds = 5;
        config.api_key = key;
        config.admin_key = key;
        config.catalogs.pricing_url.clear();
        config.catalogs.quota_url.clear();
        atomic_write(config.config_file, json::serialize(config.to_json()), true);

        router_store = std::make_unique<Store>(config.data_dir);
        first_id = import_account(*router_store, "first-account", "First");
        second_id = import_account(*router_store, "second-account", "Second");
        adopt_backends(*router_store, config);

        auto factory = [state = state](std::string_view backend, const Config &, Store &) {
            return std::make_unique<ScriptedGateway>(std::string(backend), state);
        };
        auto router = std::make_unique<BackendRouter>(config, *router_store, std::move(factory), std::move(readiness),
                                                      std::move(platform));
        thread = std::jthread([this, router = std::move(router)]() mutable {
            try {
                serve_with_backend(config, std::move(router));
            } catch (...) {
                failed = true;
            }
        });
        bool ready = false;
        for (const auto deadline = Clock::now() + 30s; Clock::now() < deadline && !failed;) {
            try {
                ready = bool_or(local_call(config, {{"command", "status"}}), "running");
            } catch (const Error &) {
            }
            if (ready) break;
            std::this_thread::sleep_for(20ms);
        }
        if (!ready) {
            try {
                local_call(config, {{"command", "stop"}});
            } catch (...) {
            }
            if (thread.joinable()) thread.join();
            throw std::runtime_error("Failover test service did not become ready");
        }
    }

    ~FailoverServer() {
        try {
            local_call(config, {{"command", "stop"}});
        } catch (...) {
        }
        if (thread.joinable()) thread.join();
        router_store.reset();
    }

    http::response<http::string_body> call(std::string target, std::string body = {},
                                           http::verb method = http::verb::post) {
        net::io_context io;
        tcp::socket socket(io);
        socket.connect({net::ip::make_address("127.0.0.1"), config.port});
        receive_timeout(socket);
        http::request<http::string_body> req(method, std::move(target), 11);
        req.set(http::field::host, "127.0.0.1");
        req.set(http::field::authorization, "Bearer " + key);
        if (!body.empty()) {
            req.set(http::field::content_type, "application/json");
            req.body() = std::move(body);
        }
        req.prepare_payload();
        http::write(socket, req);
        boost::beast::flat_buffer input;
        http::response_parser<http::string_body> parser;
        parser.body_limit(262144);
        http::read(socket, input, parser);
        return parser.release();
    }

    // The service writes its journal after responding; journal-backed views
    // such as the export's recent events lag until the writer catches up.
    bool drain_logs() {
        for (const auto deadline = Clock::now() + 10s; Clock::now() < deadline;) {
            const auto status = local_call(config, {{"command", "status"}});
            const auto pending = status.if_contains("pending_logs");
            if (pending && ((pending->is_uint64() && pending->as_uint64() == 0) ||
                            (pending->is_int64() && pending->as_int64() == 0)))
                return true;
            std::this_thread::sleep_for(10ms);
        }
        return false;
    }

    http::response<http::string_body> generate_chat(std::string model = "gemini-2.5-pro") {
        const json::object payload{
            {"model", std::move(model)},
            {"messages", json::array{json::object{{"role", "user"}, {"content", "hi"}}}},
            {"stream", false}};
        return call("/v1/chat/completions", json::serialize(payload), http::verb::post);
    }
};
} // namespace

TEST_CASE("Termux and desktop Firefox routing select the native default and needed runtimes",
          "[router][setup][failover]") {
    for (const auto *desktop : {"windows-x64", "linux-x64", "linux-arm64"}) {
        CHECK(default_firefox_backend(desktop) == "camoufox");
        CHECK(effective_backend("auto", "auto", desktop) == "camoufox");
        CHECK(effective_backend("", "auto", desktop) == "camoufox");
        CHECK(backends_needed("auto", {"auto"}, desktop) == std::vector<std::string>{"camoufox"});
    }

    const std::string expected_termux = spidermonkey_available() ? "spidermonkey" : "camoufox";
    CHECK(default_firefox_backend("termux-arm64") == expected_termux);
    CHECK(effective_backend("auto", "auto", "termux-arm64") == expected_termux);
    CHECK(effective_backend("", "auto", "termux-arm64") == expected_termux);
    CHECK(backends_needed("auto", {"auto"}, "termux-arm64") == std::vector<std::string>{expected_termux});

    if (spidermonkey_available()) {
        CHECK(backends_needed("auto", {"auto", "camoufox"}, "termux-arm64") ==
              std::vector<std::string>{"spidermonkey", "camoufox"});
        CHECK(backends_needed("auto", {"spidermonkey"}, "windows-x64") ==
              std::vector<std::string>{"camoufox", "spidermonkey"});
    } else {
        CHECK(backends_needed("auto", {"auto", "camoufox"}, "termux-arm64") ==
              std::vector<std::string>{"camoufox"});
        CHECK(backends_needed("auto", {"spidermonkey"}, "windows-x64") ==
              std::vector<std::string>{"camoufox"});
    }
}

TEST_CASE("doctor, setup and safe diagnostics report SpiderMonkey and fpgen readiness",
          "[setup][diagnostics][failover]") {
    Directory dir;
    Config config;
    config.data_dir = dir.path / "data";
    config.config_file = dir.path / "config.json";
    config.default_account_backend = "auto";

    const auto termux_doc = doctor(config, dir.path, std::vector<std::string>{"auto"}, "termux-arm64");
    CHECK(termux_doc.contains("fpgen_model"));
    if (spidermonkey_available()) {
        CHECK(termux_doc.at("backends_needed").as_array() == json::array{"spidermonkey"});
        CHECK_FALSE(termux_doc.contains("camoufox"));
        REQUIRE(termux_doc.contains("spidermonkey"));
        const auto &sm = termux_doc.at("spidermonkey").as_object();
        CHECK(sm.at("available") == true);
        CHECK(termux_doc.at("browser_configured") == true);
#ifdef AIS2API_EMBED_FPGEN
        CHECK(string_or(sm, "state") == "ready");
        CHECK(sm.at("setup_needed") == false);
        CHECK(termux_doc.at("browser_exists") == true);
#else
        CHECK(string_or(sm, "state") == "missing");
        CHECK(sm.at("setup_needed") == true);
        CHECK(termux_doc.at("browser_exists") == false);
#endif
    } else {
        CHECK(termux_doc.at("backends_needed").as_array() == json::array{"camoufox"});
    }

    DiagnosticsSources sources;
    sources.config = config;
    sources.runtime = termux_doc;
    sources.platform = "termux-arm64";
    const auto report = safe_report(sources);
    const auto &runtime = report.at("runtime").as_object();
    if (spidermonkey_available()) {
        CHECK(runtime.at("backends_needed").as_array() == json::array{"spidermonkey"});
        REQUIRE(runtime.contains("spidermonkey"));
        CHECK(runtime.at("spidermonkey").as_object().at("available") == true);
    } else {
        CHECK(runtime.at("backends_needed").as_array() == json::array{"camoufox"});
    }

    try {
        rollback_runtime(config, dir.path, "spidermonkey");
        FAIL("expected rollback_missing for spidermonkey");
    } catch (const Error &error) {
        CHECK(error.status == 409);
        CHECK(error.code == "rollback_missing");
    }

    try {
        setup_runtime(config, false, "firefox");
        FAIL("expected invalid_backend");
    } catch (const Error &error) {
        CHECK(error.status == 400);
        CHECK(error.code == "invalid_backend");
    }

    if (!spidermonkey_available()) {
        try {
            setup_runtime(config, false, "spidermonkey");
            FAIL("expected backend_unavailable");
        } catch (const Error &error) {
            CHECK(error.status == 400);
            CHECK(error.code == "backend_unavailable");
        }
    }

#ifdef AIS2API_EMBED_FPGEN
    CHECK(firefox_backend_ready("spidermonkey", config, dir.path) == spidermonkey_available());
#else
    CHECK_FALSE(firefox_backend_ready("spidermonkey", config, dir.path));
    Config damaged_sm = config;
    damaged_sm.data_dir = dir.path / "damaged-sm";
    const auto pin = fpgen_model_pin();
    const auto model_dir = fpgen_model_directory(damaged_sm.data_dir, pin);
    fs::create_directories(model_dir);
    atomic_write(model_dir / ".ais2api-model.json",
                 json::serialize(json::object{{"version", 1}, {"tag", pin.tag}, {"sha256", pin.sha256}}));
    CHECK_FALSE(firefox_backend_ready("spidermonkey", damaged_sm, dir.path));
    Config ready_sm = config;
    ready_sm.data_dir = dir.path / "ready-sm";
    stub_fpgen_model(ready_sm.data_dir);
    CHECK(firefox_backend_ready("spidermonkey", ready_sm, dir.path) == spidermonkey_available());
#endif
    CHECK_FALSE(firefox_backend_ready("camoufox", config, dir.path));
    const auto fake_camoufox = dir.path / "camoufox.exe";
    atomic_write(fake_camoufox, "stub");
    config.browser_executable = fake_camoufox;
    if (runtime_platform() != "termux-arm64") {
        CHECK(firefox_backend_ready("camoufox", config, dir.path));
    }
}

TEST_CASE("Store persists 6-hour auto backend switches and clears them on manual actions",
          "[store][admin][diagnostics][failover]") {
    CHECK(backend_switch_seconds == 21600);
    Directory dir;
    Config config;
    config.data_dir = dir.path / "data";
    config.config_file = dir.path / "config.json";
    config.default_account_backend = "auto";
    const auto fake_camoufox = dir.path / "camoufox.exe";
    atomic_write(fake_camoufox, "stub");
    config.browser_executable = fake_camoufox;
    stub_fpgen_model(config.data_dir);

    std::string auto_id, pinned_id;
    std::int64_t before = 0;
    {
        Store store(config.data_dir);
        auto_id = import_account(store, "auto-acc", "Auto");
        pinned_id = import_account(store, "pinned-acc", "Pinned");
        adopt_backends(store, config);
        store.set_backend(pinned_id, "camoufox");

        before = unix_seconds();
        store.switch_backend(auto_id, "spidermonkey");
        const auto sw = store.backend_switch(auto_id);
        REQUIRE(sw.has_value());
        CHECK(sw->backend == "spidermonkey");
        CHECK(sw->until >= before + backend_switch_seconds - 2);
        CHECK(sw->until <= unix_seconds() + backend_switch_seconds + 2);
    }

    // Reopen Store to verify SQLite persistence across restarts.
    Store store(config.data_dir);
    const auto persisted = store.backend_switch(auto_id);
    REQUIRE(persisted.has_value());
    CHECK(persisted->backend == "spidermonkey");

    const auto statuses = store.account_status(config);
    REQUIRE(statuses.size() == 2);
    const auto &auto_status = statuses[0].as_object();
    const auto fp_view = manage(store, config, {{"command", "accounts.fingerprint"}, {"id", auto_id}});
    const auto listed = manage(store, config, {{"command", "accounts.list"}}).at("accounts").as_array();
    const auto diag = manage(store, config, {{"command", "diagnostics.report"}});
    const auto &diag_acc = diag.at("accounts").as_array()[0].as_object();

    if (spidermonkey_available()) {
        CHECK(string_or(auto_status, "effective_backend") == "spidermonkey");
        CHECK(auto_status.at("backend_switched_until").to_number<std::int64_t>() == persisted->until);
        CHECK(string_or(fp_view, "effective_backend") == "spidermonkey");
        CHECK(fp_view.at("backend_switched_until").to_number<std::int64_t>() == persisted->until);
        CHECK(string_or(listed[0].as_object(), "effective_backend") == "spidermonkey");
        CHECK(listed[0].as_object().at("backend_switched_until").to_number<std::int64_t>() == persisted->until);
        CHECK(string_or(diag_acc, "label") == "account-1");
        CHECK(string_or(diag_acc, "effective_backend") == "spidermonkey");
        CHECK(diag_acc.at("backend_switched_until").to_number<std::int64_t>() == persisted->until);
    } else {
        CHECK(string_or(auto_status, "effective_backend") == std::string(default_firefox_backend()));
        CHECK_FALSE(auto_status.contains("backend_switched_until"));
        CHECK(string_or(fp_view, "effective_backend") == std::string(default_firefox_backend()));
        CHECK_FALSE(fp_view.contains("backend_switched_until"));
        CHECK_FALSE(diag_acc.contains("backend_switched_until"));
    }

    // Switching to Camoufox reports backend_switched_until only when Camoufox is configured.
    store.switch_backend(auto_id, "camoufox", 1200);
    if (runtime_platform() != "termux-arm64") {
        const auto with_camoufox = store.account_status(config)[0].as_object();
        CHECK(string_or(with_camoufox, "effective_backend") == "camoufox");
        CHECK(with_camoufox.contains("backend_switched_until"));
    }
    Config unconfigured = config;
    unconfigured.browser_executable.clear();
    const auto without_camoufox = store.account_status(unconfigured)[0].as_object();
    CHECK_FALSE(without_camoufox.contains("backend_switched_until"));

    // Expired switches are ignored.
    store.switch_backend(auto_id, "camoufox", -5);
    CHECK_FALSE(store.backend_switch(auto_id).has_value());
    CHECK_FALSE(store.account_status(config)[0].as_object().contains("backend_switched_until"));

    // Manual set_backend clears active switches.
    store.switch_backend(auto_id, "camoufox", 3600);
    REQUIRE(store.backend_switch(auto_id).has_value());
    store.set_backend(auto_id, "auto");
    CHECK_FALSE(store.backend_switch(auto_id).has_value());

    // reset_account clears active switches.
    store.switch_backend(auto_id, "camoufox", 3600);
    REQUIRE(store.backend_switch(auto_id).has_value());
    store.reset_account(auto_id);
    CHECK_FALSE(store.backend_switch(auto_id).has_value());

    // clear_cooldown (both full and model-scoped) clears active switches.
    store.switch_backend(auto_id, "camoufox", 3600);
    REQUIRE(store.backend_switch(auto_id).has_value());
    store.clear_cooldown(auto_id, "gemini-2.5-pro");
    CHECK_FALSE(store.backend_switch(auto_id).has_value());

    store.switch_backend(auto_id, "camoufox", 3600);
    REQUIRE(store.backend_switch(auto_id).has_value());
    store.clear_cooldown(auto_id);
    CHECK_FALSE(store.backend_switch(auto_id).has_value());
}

TEST_CASE("BackendRouter routes auto accounts to ready switch targets and never moves pinned accounts",
          "[router][failover]") {
    Directory dir;
    Store store(dir.path);
    Config config;
    config.data_dir = dir.path;
    config.default_account_backend = "auto";

    const auto auto_id = import_account(store, "auto");
    const auto cam_id = import_account(store, "cam");
    const auto sm_id = import_account(store, "sm");
    store.set_backend(auto_id, "auto");
    store.set_backend(cam_id, "camoufox");
    store.set_backend(sm_id, "spidermonkey");

    auto state = std::make_shared<FailoverState>();
    auto factory = [state](std::string_view backend, const Config &, Store &) {
        return std::make_unique<ScriptedGateway>(std::string(backend), state);
    };

    bool camoufox_ready = true;
    bool spidermonkey_ready = true;
    auto readiness = [&](std::string_view backend, const Config &) {
        if (backend == "camoufox") return camoufox_ready;
        if (backend == "spidermonkey") return spidermonkey_ready;
        return false;
    };

    BackendRouter desktop_router(config, store, factory, readiness, "windows-x64");
    CHECK(desktop_router.backend_for(make_account(auto_id)) == "camoufox");
    if (spidermonkey_available()) {
        REQUIRE(desktop_router.alternate_firefox_backend(make_account(auto_id)) == "spidermonkey");
        spidermonkey_ready = false;
        CHECK_FALSE(desktop_router.alternate_firefox_backend(make_account(auto_id)).has_value());
        spidermonkey_ready = true;
    } else {
        CHECK_FALSE(desktop_router.alternate_firefox_backend(make_account(auto_id)).has_value());
    }

    // Pinned accounts ignore switches and never offer an alternate Firefox backend.
    for (const auto &id : {cam_id, sm_id}) {
        store.switch_backend(id, "camoufox", 3600);
        CHECK_FALSE(desktop_router.alternate_firefox_backend(make_account(id)).has_value());
    }
    CHECK(desktop_router.backend_for(make_account(cam_id)) == "camoufox");
    CHECK(desktop_router.backend_for(make_account(sm_id)) == (spidermonkey_available() ? "spidermonkey" : "camoufox"));

    // Simulated Termux: falls back safely when Camoufox is not installed in proot.
    BackendRouter termux_router(config, store, factory, readiness, "termux-arm64");
    store.switch_backend(auto_id, "camoufox", 3600);
    camoufox_ready = true;
    CHECK(termux_router.backend_for(make_account(auto_id)) == "camoufox");
    camoufox_ready = false;
    CHECK(termux_router.backend_for(make_account(auto_id)) ==
          (spidermonkey_available() ? "spidermonkey" : "camoufox"));
    if (spidermonkey_available()) {
        store.clear_backend_switch(auto_id);
        CHECK(termux_router.backend_for(make_account(auto_id)) == "spidermonkey");
        CHECK_FALSE(termux_router.alternate_firefox_backend(make_account(auto_id)).has_value());
        camoufox_ready = true;
        CHECK(termux_router.alternate_firefox_backend(make_account(auto_id)) == "camoufox");
    }
}

TEST_CASE("Service generate fails over auto Firefox accounts for 6 hours after repeated 403",
          "[server][failover]") {
    SECTION("a single 403 recovered by session rebuild stays on the initial backend") {
        FailoverServer server(3, [](std::string_view, const Config &) { return true; }, "windows-x64");
        server.state->behavior = [](std::string_view backend, const Account &, const Request &, unsigned call_index) {
            if (backend == "camoufox" && call_index == 1)
                throw Error(403, "permission_denied", "Transient BotGuard failure");
        };
        const auto response = server.generate_chat();
        CHECK(response.result_int() == 200);
        CHECK_FALSE(server.router_store->backend_switch(server.first_id).has_value());
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 2);
        CHECK(server.state->attempts[0].backend == "camoufox");
        CHECK(server.state->attempts[1].backend == "camoufox");
        CHECK(server.state->attempts[0].account_id == server.first_id);
        CHECK(server.state->attempts[1].account_id == server.first_id);
    }

    SECTION("backend_failover_seconds = 0 disables automatic backend switching") {
        FailoverServer server(2, [](std::string_view, const Config &) { return true; }, "windows-x64");
        const auto patch_res = server.call("/api/admin/v1/config",
                                           R"({"backend_failover_seconds":0})", http::verb::patch);
        REQUIRE(patch_res.result_int() == 200);
        server.state->behavior = [](std::string_view backend, const Account &, const Request &, unsigned) {
            if (backend == "camoufox")
                throw Error(403, "permission_denied", "Repeated BotGuard rejection on Camoufox");
        };
        const auto response = server.generate_chat();
        CHECK(response.result_int() == 403);
        CHECK_FALSE(server.router_store->backend_switch(server.first_id).has_value());
        std::lock_guard lock(server.state->mutex);
        for (const auto &attempt : server.state->attempts)
            CHECK(attempt.backend == "camoufox");
    }

#ifdef AIS2API_HAS_SPIDERMONKEY
    SECTION("repeated 403 after session rebuild switches auto account for 6 hours even at max_attempts=2") {
        FailoverServer server(2, [](std::string_view, const Config &) { return true; }, "windows-x64");
        server.state->behavior = [](std::string_view backend, const Account &, const Request &, unsigned) {
            if (backend == "camoufox")
                throw Error(403, "permission_denied", "Repeated BotGuard rejection on Camoufox");
        };

        const auto first_response = server.generate_chat();
        REQUIRE(first_response.result_int() == 200);
        CHECK(first_response.body().find("ok:spidermonkey") != std::string::npos);

        const auto switched = server.router_store->backend_switch(server.first_id);
        REQUIRE(switched.has_value());
        CHECK(switched->backend == "spidermonkey");
        CHECK(switched->until >= unix_seconds() + backend_switch_seconds - 30);

        {
            std::lock_guard lock(server.state->mutex);
            REQUIRE(server.state->attempts.size() == 3);
            CHECK(server.state->attempts[0].backend == "camoufox");
            CHECK(server.state->attempts[1].backend == "camoufox");
            CHECK(server.state->attempts[2].backend == "spidermonkey");
            for (const auto &attempt : server.state->attempts)
                CHECK(attempt.account_id == server.first_id);
        }

        // Next request within the 6-hour window goes straight to SpiderMonkey.
        const auto second_response = server.generate_chat();
        REQUIRE(second_response.result_int() == 200);
        {
            std::lock_guard lock(server.state->mutex);
            REQUIRE(server.state->attempts.size() == 4);
            CHECK(server.state->attempts[3].backend == "spidermonkey");
            CHECK(server.state->attempts[3].account_id == server.first_id);
        }

        // Management accounts endpoint, diagnostics counters and safe export expose the switch.
        const auto accounts_res = server.call("/api/admin/v1/accounts", {}, http::verb::get);
        REQUIRE(accounts_res.result_int() == 200);
        const auto accounts_json = json::parse(accounts_res.body()).as_object().at("accounts").as_array();
        CHECK(string_or(accounts_json[0].as_object(), "effective_backend") == "spidermonkey");
        CHECK(accounts_json[0].as_object().contains("backend_switched_until"));

        const auto diag_res = server.call("/api/admin/v1/diagnostics", {}, http::verb::get);
        REQUIRE(diag_res.result_int() == 200);
        const auto diag_json = json::parse(diag_res.body()).as_object();
        const auto &cam_events =
            diag_json.at("events").as_object().at("backends").as_object().at("camoufox").as_object();
        CHECK(cam_events.at("backend_switch").as_object().at("total") == 1);

        REQUIRE(server.drain_logs());
        const auto export_res = server.call("/api/admin/v1/diagnostics/export", "{}", http::verb::post);
        REQUIRE(export_res.result_int() == 200);
        const auto export_json = json::parse(export_res.body()).as_object();
        const auto &export_acc = export_json.at("accounts").as_array()[0].as_object();
        CHECK(string_or(export_acc, "effective_backend") == "spidermonkey");
        CHECK(export_acc.contains("backend_switched_until"));
        const auto &recent = export_json.at("recent").as_array();
        const bool found_switch_event = std::any_of(recent.begin(), recent.end(), [](const json::value &item) {
            const auto &obj = item.as_object();
            return string_or(obj, "event") == "backend_switch" &&
                   string_or(obj, "from_backend") == "camoufox" &&
                   string_or(obj, "to_backend") == "spidermonkey" &&
                   string_or(obj, "code") == "permission_denied" &&
                   string_or(obj, "account") == "account-1";
        });
        CHECK(found_switch_event);
        // The timeline holds the same switch with the request's label, which
        // the attempt before it shares.
        const auto &timeline = export_json.at("timeline").as_array();
        const auto timeline_switch = std::find_if(timeline.begin(), timeline.end(), [](const json::value &item) {
            const auto &obj = item.as_object();
            return string_or(obj, "event") == "backend_switch" && string_or(obj, "account") == "account-1" &&
                   string_or(obj, "to_backend") == "spidermonkey";
        });
        REQUIRE(timeline_switch != timeline.end());
        const auto request_label = string_or(timeline_switch->as_object(), "request");
        CHECK(request_label.starts_with("r"));
        const bool attempt_shares_label = std::any_of(timeline.begin(), timeline_switch, [&](const json::value &item) {
            return string_or(item.as_object(), "event") == "generation_attempt" &&
                   string_or(item.as_object(), "request") == request_label;
        });
        CHECK(attempt_shares_label);
        CHECK(export_res.body().find("acc_") == std::string::npos);
    }

    SECTION("Termux SpiderMonkey fails over to Camoufox only when Camoufox is ready") {
        std::atomic<bool> camoufox_ready{false};
        FailoverServer native_termux(
            3, [&](std::string_view backend, const Config &) { return backend == "spidermonkey" || camoufox_ready.load(); },
            "termux-arm64");
        const auto first = native_termux.first_id;
        native_termux.state->behavior = [first](std::string_view backend, const Account &account, const Request &, unsigned) {
            if (backend == "spidermonkey" && account.id == first)
                throw Error(403, "permission_denied", "BotGuard rejection on SpiderMonkey");
        };

        // Without Camoufox installed in proot, native Termux cools down account 1 and rotates to account 2.
        const auto rotated_res = native_termux.generate_chat();
        REQUIRE(rotated_res.result_int() == 200);
        CHECK_FALSE(native_termux.router_store->backend_switch(first).has_value());
        {
            std::lock_guard lock(native_termux.state->mutex);
            REQUIRE(native_termux.state->attempts.size() == 3);
            CHECK(native_termux.state->attempts[0].account_id == first);
            CHECK(native_termux.state->attempts[1].account_id == first);
            CHECK(native_termux.state->attempts[2].account_id == native_termux.second_id);
            CHECK(native_termux.state->attempts[2].backend == "spidermonkey");
        }

        // Clear cooldown and mark Camoufox ready: repeated 403 now switches account 1 to Camoufox.
        native_termux.router_store->clear_cooldown(first);
        native_termux.router_store->select_account(first);
        {
            std::lock_guard lock(native_termux.state->mutex);
            native_termux.state->attempts.clear();
        }
        camoufox_ready = true;
        const auto switched_res = native_termux.generate_chat();
        REQUIRE(switched_res.result_int() == 200);
        CHECK(switched_res.body().find("ok:camoufox") != std::string::npos);
        const auto sw = native_termux.router_store->backend_switch(first);
        REQUIRE(sw.has_value());
        CHECK(sw->backend == "camoufox");
    }

    SECTION("pinned accounts never auto-switch backends on repeated 403") {
        FailoverServer server(3, [](std::string_view, const Config &) { return true; }, "windows-x64");
        server.router_store->set_backend(server.first_id, "camoufox");
        const auto first = server.first_id;
        server.state->behavior = [first](std::string_view, const Account &account, const Request &, unsigned) {
            if (account.id == first)
                throw Error(403, "permission_denied", "Pinned Camoufox 403");
        };
        const auto response = server.generate_chat();
        REQUIRE(response.result_int() == 200);
        CHECK_FALSE(server.router_store->backend_switch(first).has_value());
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 3);
        CHECK(server.state->attempts[0].backend == "camoufox");
        CHECK(server.state->attempts[1].backend == "camoufox");
        CHECK(server.state->attempts[2].account_id == server.second_id);
    }

    SECTION("when both Firefox backends return 403, cools down account and rotates to next account") {
        FailoverServer server(3, [](std::string_view, const Config &) { return true; }, "windows-x64");
        const auto first = server.first_id;
        server.state->behavior = [first](std::string_view, const Account &account, const Request &, unsigned) {
            if (account.id == first)
                throw Error(403, "permission_denied", "403 on both Firefox backends");
        };

        const auto response = server.generate_chat();
        REQUIRE(response.result_int() == 200);
        {
            std::lock_guard lock(server.state->mutex);
            REQUIRE(server.state->attempts.size() == 4);
            CHECK(server.state->attempts[0].account_id == first);
            CHECK(server.state->attempts[0].backend == "camoufox");
            CHECK(server.state->attempts[1].account_id == first);
            CHECK(server.state->attempts[1].backend == "camoufox");
            CHECK(server.state->attempts[2].account_id == first);
            CHECK(server.state->attempts[2].backend == "spidermonkey");
            CHECK(server.state->attempts[3].account_id == server.second_id);
            CHECK(server.state->attempts[3].backend == "camoufox");
        }
        const auto statuses = server.router_store->account_status(server.config);
        const auto &failures = statuses[0].as_object().at("failures").as_array();
        REQUIRE_FALSE(failures.empty());
        CHECK(string_or(failures[0].as_object(), "kind") == "permission_temporary");
    }
#else
    SECTION("without SpiderMonkey compiled in, repeated 403 rotates accounts without backend switch") {
        FailoverServer server(3, [](std::string_view, const Config &) { return true; }, "windows-x64");
        const auto first = server.first_id;
        server.state->behavior = [first](std::string_view, const Account &account, const Request &, unsigned) {
            if (account.id == first)
                throw Error(403, "permission_denied", "Camoufox 403 without SpiderMonkey");
        };
        const auto response = server.generate_chat();
        REQUIRE(response.result_int() == 200);
        CHECK_FALSE(server.router_store->backend_switch(first).has_value());
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 3);
        CHECK(server.state->attempts[0].account_id == first);
        CHECK(server.state->attempts[1].account_id == first);
        CHECK(server.state->attempts[2].account_id == server.second_id);
    }
#endif
}

TEST_CASE("Service skips accounts whose confirmed tier refuses the model without penalties", "[tier][failover]") {
    FailoverServer server(3, [](std::string_view, const Config &) { return true; }, "windows-x64");
    {
        std::lock_guard lock(server.state->mutex);
        server.state->tiers[server.first_id] = "free";
        server.state->tiers[server.second_id] = "pro";
    }
    const auto first = server.first_id;
    server.state->behavior = [first](std::string_view, const Account &account, const Request &, unsigned) {
        if (account.id == first) throw Error(403, "permission_denied", "Model needs a paid tier");
    };
    auto response = server.generate_chat("gemini-4-argon");
    REQUIRE(response.result_int() == 200);
    {
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 2);
        CHECK(server.state->attempts[0].account_id == server.first_id);
        CHECK(server.state->attempts[1].account_id == server.second_id);
        // No session rebuild or browser restart for a tier refusal.
        CHECK(server.state->events.empty());
    }
    CHECK(server.router_store->benefit_tier(server.first_id) == "free");
    CHECK(server.router_store->benefit_tier(server.second_id) == "pro");
    CHECK_FALSE(server.router_store->backend_switch(server.first_id).has_value());
    for (const auto &row : server.router_store->account_status())
        CHECK(row.at("failures").as_array().empty());

    // Known tiers route the next request straight to the account that can serve.
    response = server.generate_chat("gemini-4-argon");
    REQUIRE(response.result_int() == 200);
    {
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 3);
        CHECK(server.state->attempts[2].account_id == server.second_id);
    }

    // When no account's tier can use the model, nothing is attempted.
    server.router_store->set_benefit_tier(server.second_id, "plus");
    response = server.generate_chat("gemini-4-carbon");
    CHECK(response.result_int() == 403);
    CHECK(response.body().find("tier_insufficient") != std::string::npos);
    std::lock_guard lock(server.state->mutex);
    CHECK(server.state->attempts.size() == 3);
}

TEST_CASE("Daily quota 429s wait for the Pacific reset only when the estimate agrees", "[quota][failover]") {
    FailoverServer server(3, [](std::string_view, const Config &) { return true; }, "windows-x64");
    {
        std::lock_guard lock(server.state->mutex);
        server.state->tiers[server.first_id] = "free";
        server.state->tiers[server.second_id] = "free";
    }
    const auto first = server.first_id, second = server.second_id;
    server.state->behavior = [first](std::string_view, const Account &account, const Request &, unsigned) {
        if (account.id != first) return;
        Error error(429, "rate_limit", "Daily quota spent");
        error.quota_scope = "day";
        throw error;
    };
    const std::string model = "gemini-3.1-flash-lite";
    auto &store = *server.router_store;
    const auto cooldown_until = [&] {
        for (const auto &row : store.account_status())
            if (string_or(row.as_object(), "id") == first)
                for (const auto &failure : row.at("failures").as_array())
                    if (string_or(failure.as_object(), "kind") == "rate_limit_day")
                        return failure.at("until").as_int64();
        return std::int64_t{0};
    };

    // Below the estimate: the usual short cooldown, and the account comes
    // last for the model until the reset.
    auto response = server.generate_chat(model);
    REQUIRE(response.result_int() == 200);
    auto after = unix_seconds();
    CHECK(cooldown_until() > 0);
    CHECK(cooldown_until() <= after + 61);
    CHECK(store.daily_use(first, model).exhausted);
    CHECK(store.daily_use(first, model).requests == 0);
    // The answering account's round counts with its own tokens.
    CHECK(store.daily_use(second, model).requests == 1);
    CHECK(store.daily_use(second, model).tokens == 6);
    // Both account lists carry the tier and today's quota view.
    for (const auto *target : {"/api/admin/v1/accounts", "/api/admin/v1/accounts/active"}) {
        INFO(target);
        const auto listed = server.call(target, {}, http::verb::get);
        REQUIRE(listed.result_int() == 200);
        const auto body = json::parse(listed.body()).as_object();
        CHECK(body.at("quota_resets_at").as_int64() > after);
        bool found = false;
        for (const auto &row : body.at("accounts").as_array()) {
            if (string_or(row.as_object(), "id") != second) continue;
            CHECK(string_or(row.as_object(), "benefit_tier") == "free");
            for (const auto &use : row.at("daily_usage").as_array())
                if (use.at("model").as_string() == model) {
                    found = true;
                    CHECK(use.at("requests").as_int64() == 1);
                    CHECK(use.at("request_limit").is_int64());
                }
        }
        CHECK(found);
    }

    // With the estimate spent, the cooldown lasts until the Pacific midnight.
    store.clear_cooldown(first);
    store.record_daily_use(first, model, 1000000, 0);
    store.update_account_metadata(second, {{"disabled", true}});
    const auto before = unix_seconds();
    response = server.generate_chat(model);
    CHECK(response.result_int() == 429);
    const auto reset = next_quota_reset(before);
    CHECK(cooldown_until() >= reset - 2);
    CHECK(cooldown_until() <= std::max(reset, unix_seconds() + 60) + 2);
}

TEST_CASE("Tier skips never hide another account's failure or a cooling account that could serve",
          "[tier][failover]") {
    // Two attempts per request keep each scenario to the accounts it names.
    FailoverServer server(2, [](std::string_view, const Config &) { return true; }, "windows-x64");
    auto &store = *server.router_store;
    const auto pro = server.first_id, fresh = server.second_id;
    const auto third = import_account(store, "third-account", "Third");
    adopt_backends(store, server.config);
    // The Pro account is known; the other two are free accounts whose tier
    // the page confirms only when they are tried.
    store.set_benefit_tier(pro, "pro");
    {
        std::lock_guard lock(server.state->mutex);
        server.state->tiers[pro] = "pro";
        server.state->tiers[fresh] = "free";
        server.state->tiers[third] = "free";
    }
    server.state->behavior = [pro](std::string_view, const Account &account, const Request &, unsigned) {
        if (account.id == pro) throw Error(429, "rate_limit", "Model quota");
        throw Error(403, "permission_denied", "Model needs a paid tier");
    };

    // The Pro account's 429 is the answer, not a tier refusal.
    auto response = server.generate_chat("gemini-4-argon");
    CHECK(response.result_int() == 429);
    CHECK(response.body().find("tier_insufficient") == std::string::npos);
    CHECK(store.benefit_tier(fresh) == "free");
    {
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 2);
        CHECK(server.state->attempts[0].account_id == pro);
        CHECK(server.state->attempts[1].account_id == fresh);
    }

    // With the Pro account cooling, a newly confirmed free account leaves no
    // account to try, which is not a tier refusal either.
    response = server.generate_chat("gemini-4-argon");
    CHECK(response.result_int() == 503);
    CHECK(response.body().find("no_account") != std::string::npos);
    CHECK(store.benefit_tier(third) == "free");
    {
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 3);
        CHECK(server.state->attempts[2].account_id == third);
    }

    // Once no usable account's tier can serve, the refusal is reported.
    store.update_account_metadata(pro, {{"disabled", true}});
    response = server.generate_chat("gemini-4-argon");
    CHECK(response.result_int() == 403);
    CHECK(response.body().find("tier_insufficient") != std::string::npos);
}

TEST_CASE("Congestion correlation protects accounts from mixed 503/429 and multi-account opaque 429",
          "[cooldown][congestion][failover]") {
    auto has_active_cooldown = [](Store &store, const std::string &id, std::string_view model) {
        const auto now = unix_seconds();
        for (const auto &account : store.account_status()) {
            if (string_or(account.as_object(), "id") != id) continue;
            for (const auto &failure : account.as_object().at("failures").as_array()) {
                const auto &f = failure.as_object();
                if (string_or(f, "model") == model && f.at("until").as_int64() > now)
                    return true;
            }
        }
        return false;
    };

    SECTION("503 followed by opaque 429 retries same account without cooling") {
        FailoverServer server(3, [](std::string_view, const Config &) { return true; }, "windows-x64");
        auto &store = *server.router_store;
        const auto first = server.first_id;
        server.state->behavior = [](std::string_view, const Account &, const Request &, unsigned call) {
            if (call == 1) throw Error(503, "upstream_error", "Service unavailable");
            if (call == 2) throw Error(429, "rate_limit", "Resource exhausted");
            // 3rd call succeeds on the same account.
        };
        auto response = server.generate_chat("gemini-2.5-pro");
        CHECK(response.result_int() == 200);
        CHECK_FALSE(has_active_cooldown(store, first, "gemini-2.5-pro"));
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 3);
        CHECK(server.state->attempts[0].account_id == first);
        CHECK(server.state->attempts[1].account_id == first);
        CHECK(server.state->attempts[2].account_id == first);
    }

    SECTION("Account A opaque 429 then Account B 503 discards pending cooldown on A") {
        FailoverServer server(2, [](std::string_view, const Config &) { return true; }, "windows-x64");
        auto &store = *server.router_store;
        const auto first = server.first_id, second = server.second_id;
        server.state->behavior = [first](std::string_view, const Account &account, const Request &, unsigned) {
            if (account.id == first) throw Error(429, "rate_limit", "Resource exhausted");
            throw Error(503, "upstream_error", "Service overloaded");
        };
        auto response = server.generate_chat("gemini-2.5-pro");
        CHECK(response.result_int() == 503);
        CHECK_FALSE(has_active_cooldown(store, first, "gemini-2.5-pro"));
        CHECK_FALSE(has_active_cooldown(store, second, "gemini-2.5-pro"));
    }

    SECTION("Account A opaque 429 then Account B opaque 429 short-circuits and cools neither") {
        FailoverServer server(4, [](std::string_view, const Config &) { return true; }, "windows-x64");
        auto &store = *server.router_store;
        const auto first = server.first_id, second = server.second_id;
        const auto third = import_account(store, "third-account", "Third");
        adopt_backends(store, server.config);
        server.state->behavior = [](std::string_view, const Account &, const Request &, unsigned) {
            throw Error(429, "rate_limit", "Resource exhausted");
        };
        auto response = server.generate_chat("gemini-2.5-pro");
        CHECK(response.result_int() == 429);
        CHECK_FALSE(has_active_cooldown(store, first, "gemini-2.5-pro"));
        CHECK_FALSE(has_active_cooldown(store, second, "gemini-2.5-pro"));
        CHECK_FALSE(has_active_cooldown(store, third, "gemini-2.5-pro"));
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 3);
        CHECK(server.state->attempts[0].account_id == first);
        CHECK(server.state->attempts[1].account_id == first);
        CHECK(server.state->attempts[2].account_id == second);
    }

    SECTION("Single account with max_attempts=1 still commits rate_limit_model on opaque 429") {
        FailoverServer server(1, [](std::string_view, const Config &) { return true; }, "windows-x64");
        auto &store = *server.router_store;
        const auto first = server.first_id, second = server.second_id;
        store.remove_account(second);
        server.state->behavior = [](std::string_view, const Account &, const Request &, unsigned) {
            throw Error(429, "rate_limit", "Resource exhausted");
        };
        auto response = server.generate_chat("gemini-2.5-pro");
        CHECK(response.result_int() == 429);
        CHECK(has_active_cooldown(store, first, "gemini-2.5-pro"));
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->attempts.size() == 1);
        CHECK(server.state->attempts[0].account_id == first);
    }

    SECTION("Account A opaque 429 then Account B 200 commits lightweight cooldown on A") {
        FailoverServer server(2, [](std::string_view, const Config &) { return true; }, "windows-x64");
        auto &store = *server.router_store;
        const auto first = server.first_id, second = server.second_id;
        server.state->behavior = [first](std::string_view, const Account &account, const Request &, unsigned) {
            if (account.id == first) throw Error(429, "rate_limit", "Resource exhausted");
        };
        auto response = server.generate_chat("gemini-2.5-pro");
        CHECK(response.result_int() == 200);
        CHECK(has_active_cooldown(store, first, "gemini-2.5-pro"));
        CHECK_FALSE(has_active_cooldown(store, second, "gemini-2.5-pro"));
    }
}

TEST_CASE("Cooldown disable hot-reload and temporary-cooldown probe self-healing work end-to-end",
          "[cooldown][failover]") {
    FailoverServer server(2, [](std::string_view, const Config &) { return true; }, "windows-x64");
    auto &store = *server.router_store;
    const auto first = server.first_id, second = server.second_id;

    // Put both accounts into temporary model cooldown.
    store.failure(first, "gemini-2.5-pro", "rate_limit_model", 120);
    store.failure(second, "gemini-2.5-pro", "rate_limit_model", 60);

    // Hot-reload cooldown.enabled = false: immediate bypass without restarting or clearing cooldowns.
    const auto disable_res = local_call(
        server.config,
        {{"command", "config.patch"}, {"patch", json::object{{"cooldown", json::object{{"enabled", false}}}}}});
    CHECK_FALSE(bool_or(disable_res, "restart_required"));
    server.state->behavior = [](std::string_view, const Account &, const Request &, unsigned) {
        Error e(429, "rate_limit", "Per minute limit");
        e.quota_scope = "minute";
        e.explicit_quota_failure = true;
        throw e;
    };
    auto r1 = server.generate_chat("gemini-2.5-pro");
    CHECK(r1.result_int() == 429);
    // Re-enable cooldown with 1-second probe interval; both accounts are still cooling -> wait 1.1s -> probe admits
    // soonest-expiring account (second) and 200 self-heals it.
    (void)local_call(
        server.config,
        {{"command", "config.patch"},
         {"patch", json::object{{"cooldown", json::object{{"enabled", true}, {"probe_interval_seconds", 1}}}}}});
    std::this_thread::sleep_for(1200ms);
    server.state->behavior = [](std::string_view, const Account &, const Request &, unsigned) {};
    auto r2 = server.generate_chat("gemini-2.5-pro");
    CHECK(r2.result_int() == 200);
    // After self-healing, second is immediately selectable without probing.
    std::string probed_kind;
    auto chosen = store.choose("gemini-2.5-pro", {}, true, nullptr, CooldownConfig{}, &probed_kind);
    REQUIRE(chosen);
    CHECK(chosen->id == second);
    CHECK(probed_kind.empty());
}
