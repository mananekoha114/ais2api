// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
#include "ais2api/backend.hpp"
#include "ais2api/backend_router.hpp"
#include "ais2api/console.hpp"
#include "ais2api/region.hpp"
#include "ais2api/runtime.hpp"
#include "ais2api/store.hpp"
#include <boost/asio.hpp>
#include <boost/beast.hpp>
#include <catch2/catch_test_macros.hpp>
#include <array>
#include <atomic>
#include <condition_variable>
#include <functional>
#include <mutex>
#include <thread>
#include <vector>
using namespace ais2api;
namespace net = boost::asio;
namespace http = boost::beast::http;
using tcp = net::ip::tcp;
using namespace std::chrono_literals;
namespace {
class AdminBackend final : public GenerationBackend {
 public:
    void generate(const Request&, const Account&, const EventSink&, std::stop_token) override {}
    json::array models(const Account &, std::stop_token = {}) override { return {}; }
    json::object probe(const Account&, std::stop_token = {}) override { return {{"ok", true}}; }
    json::object diagnostics() override { return {{"synthetic", true}}; }
    void close() override {}
};
struct AdminServer {
    fs::path directory = fs::temp_directory_path() / ("ais2api-admin-http-" + random_hex(8));
    Config config;
    std::string admin = "synthetic-admin-" + random_hex(12);
    std::string api = "synthetic-api-" + random_hex(12);
    std::string importer = "synthetic-import-" + random_hex(12);
    std::jthread thread;
    std::exception_ptr failure;
    explicit AdminServer(bool enabled = true, std::unique_ptr<GenerationBackend> custom_backend = {},
                         std::function<void(Config &)> customize = {}) {
        net::io_context io; tcp::acceptor port(io, {tcp::v4(), 0});
        config.port = port.local_endpoint().port(); port.close();
        config.data_dir = directory / "data"; config.config_file = directory / "config.json";
        config.api_key = api; config.admin_key = enabled ? admin : "";
        config.cookie_import_key = importer; config.configured_models = {"synthetic"};
        config.admin_origins = {"https://allowed.example"};
        config.catalogs.pricing_url.clear(); config.catalogs.quota_url.clear();
        if (customize) customize(config);
        fs::create_directories(directory);
        atomic_write(config.config_file, json::serialize(config.to_json(true)), true);
        auto backend_ptr = custom_backend ? std::move(custom_backend) : std::make_unique<AdminBackend>();
        thread = std::jthread([this, backend_ptr = std::move(backend_ptr)]() mutable {
            try { serve_with_backend(config, std::move(backend_ptr)); }
            catch (...) { failure = std::current_exception(); }
        });
        bool ready = false;
        // Sanitizer builds on shared runners can take seconds to start.
        for (const auto deadline = Clock::now() + 30s; Clock::now() < deadline;) {
            try { local_call(config, {{"command", "status"}}); ready = true; break; }
            catch (...) { std::this_thread::sleep_for(20ms); }
        }
        if (!ready) {
            // A late start would otherwise block the join forever.
            try { local_call(config, {{"command", "stop"}}); } catch (...) {}
            if (thread.joinable()) thread.join();
            if (failure) std::rethrow_exception(failure);
            throw std::runtime_error("Admin test server failed to start");
        }
    }
    ~AdminServer() {
        try { local_call(config, {{"command", "stop"}}); } catch (...) {}
        if (thread.joinable()) thread.join();
        std::error_code ec; fs::remove_all(directory, ec);
    }
    http::response<http::string_body> call(http::verb method, std::string path,
        std::string body = {}, std::string token = {}, std::string origin = {},
        std::string host = {}, std::initializer_list<std::pair<std::string, std::string>> extra = {}) {
        net::io_context io; tcp::socket socket(io);
        socket.connect({net::ip::make_address("127.0.0.1"), config.port});
        http::request<http::string_body> request(method, path, 11);
        request.set(http::field::host, host.empty() ? "127.0.0.1:" + std::to_string(config.port) : host);
        request.set(http::field::content_type, "application/json");
        if (!token.empty()) request.set(http::field::authorization, "Bearer " + token);
        if (!origin.empty()) request.set(http::field::origin, origin);
        for (const auto& [name, value] : extra) request.set(name, value);
        request.body() = std::move(body); request.prepare_payload(); http::write(socket, request);
        boost::beast::flat_buffer input; http::response<http::string_body> response;
        http::read(socket, input, response); return response;
    }
    http::response<http::string_body> get(std::string route) {
        return call(http::verb::get, "/api/admin/v1" + route, {}, admin);
    }
    http::response<http::string_body> send(http::verb method, std::string route, json::object body = {}) {
        return call(method, "/api/admin/v1" + route, json::serialize(body), admin);
    }
    bool drain_logs() {
        for (int i = 0; i < 200; ++i) {
            auto status = local_call(config, {{"command", "status"}});
            auto pending = status.if_contains("pending_logs");
            if (pending && ((pending->is_uint64() && pending->as_uint64() == 0) ||
                            (pending->is_int64() && pending->as_int64() == 0))) return true;
            std::this_thread::sleep_for(10ms);
        }
        return false;
    }
};
json::object object(const http::response<http::string_body>& response) { return json::parse(response.body()).as_object(); }
struct AdminStream {
    net::io_context io;
    tcp::socket socket{io};
    std::string received;
    bool ended = false;
    AdminStream(AdminServer& server, std::string query = {}, std::string resume = {}) {
        socket.connect({net::ip::make_address("127.0.0.1"), server.config.port});
        http::request<http::empty_body> request(http::verb::get, "/api/admin/v1/logs/stream" + query, 11);
        request.set(http::field::host, "127.0.0.1");
        request.set(http::field::authorization, "Bearer " + server.admin);
        if (!resume.empty()) request.set("Last-Event-ID", resume);
        http::write(socket, request); socket.non_blocking(true);
    }
    bool until(std::string_view marker, std::chrono::milliseconds timeout = 4s) {
        auto deadline = Clock::now() + timeout;
        while (Clock::now() < deadline) {
            if (received.find(marker) != std::string::npos) return true;
            std::array<char, 8192> bytes{}; boost::system::error_code ec;
            auto n = socket.read_some(net::buffer(bytes), ec); received.append(bytes.data(), n);
            if (ec == net::error::eof || ec == net::error::connection_reset) { ended = true; break; }
            if (ec && ec != net::error::would_block && ec != net::error::try_again) break;
            std::this_thread::sleep_for(10ms);
        }
        return received.find(marker) != std::string::npos;
    }
};
}
TEST_CASE("management HTTP authentication origins and disabled configuration", "[http][admin]") {
    AdminServer server;
    for (const auto& key : {std::string{}, server.api, server.importer})
        CHECK(server.call(http::verb::get, "/api/admin/v1/status", {}, key).result_int() == 401);
    CHECK(server.get("/status").result_int() == 200);
    auto diagnostics = server.get("/diagnostics");
    REQUIRE(diagnostics.result_int() == 200);
    const auto diag_obj = object(diagnostics);
    CHECK(diag_obj.at("browser").as_object().at("synthetic") == true);
    CHECK(diag_obj.at("events").as_object().contains("backends"));
    REQUIRE(diag_obj.contains("runtime"));
    const auto &rt = diag_obj.at("runtime").as_object();
    CHECK(rt.at("build_mode").is_string());
    CHECK(rt.at("browser_configured").is_bool());
    CHECK(rt.at("browser_exists").is_bool());
    CHECK(rt.at("backends_needed").is_array());
    REQUIRE(rt.contains("fpgen_model"));
    const auto &fpgen = rt.at("fpgen_model").as_object();
    CHECK_FALSE(string_or(fpgen, "tag").empty());
    CHECK_FALSE(fpgen.contains("directory"));
#ifdef AIS2API_EMBED_FPGEN
    CHECK(string_or(fpgen, "source") == "embedded");
    CHECK(string_or(fpgen, "state") == "installed");
#else
    CHECK(string_or(fpgen, "source") == "setup");
#endif
    REQUIRE(rt.contains("camoufox"));
    const auto &camoufox = rt.at("camoufox").as_object();
    CHECK(camoufox.contains("source"));
    CHECK(camoufox.contains("pinned"));
    CHECK(camoufox.at("state").is_string());
    CHECK(camoufox.at("setup_needed").is_bool());
    CHECK_FALSE(camoufox.contains("executable"));
    CHECK_FALSE(camoufox.contains("bundle"));
    REQUIRE(rt.contains("spidermonkey"));
    const auto &sm = rt.at("spidermonkey").as_object();
    CHECK(sm.at("available").is_bool());
    CHECK(sm.at("state").is_string());
    CHECK(sm.at("setup_needed").is_bool());
    // The export is the allowlisted report, not the administrator's snapshot.
    auto report = server.send(http::verb::post, "/diagnostics/export");
    REQUIRE(report.result_int() == 200);
    CHECK(object(report).at("report") == "ais2api-diagnostics");
    CHECK(object(report).at("service").at("running") == true);
    CHECK_FALSE(object(report).contains("config_file"));
    CHECK(object(report).at("format") == 2);
    CHECK(object(report).at("timeline").is_array());
    CHECK(report.body().find(server.admin) == std::string::npos);
    CHECK(server.call(http::verb::get, "/v1/models", {}, server.admin).result_int() == 401);
    CHECK(server.call(http::verb::get, "/api/admin/v1/status", {}, server.admin, "https://denied.example").result_int() == 403);
    auto allowed = server.call(http::verb::get, "/api/admin/v1/status", {}, server.admin, "https://allowed.example");
    CHECK(allowed.result_int() == 200);
    CHECK(allowed[http::field::access_control_allow_origin] == "https://allowed.example");
    auto options = server.call(http::verb::options, "/api/admin/v1/config", {}, {}, "https://allowed.example");
    CHECK(options.result_int() == 204);
    CHECK(options[http::field::access_control_allow_headers].find("Last-Event-ID") != std::string_view::npos);
    CHECK(server.call(http::verb::options, "/api/admin/v1/config", {}, {}, "https://denied.example").result_int() == 403);
    AdminServer disabled(false);
    CHECK(disabled.get("/status").result_int() == 403);
    CHECK(disabled.call(http::verb::options, "/api/admin/v1/status").result_int() == 403);
}
TEST_CASE("management HTTP config and keys validate redact apply and persist", "[http][admin]") {
    AdminServer server;
    auto shown = server.get("/config"); REQUIRE(shown.result_int() == 200);
    CHECK(shown.body().find(server.admin) == std::string::npos);
    CHECK(shown.body().find(server.api) == std::string::npos);
    CHECK(shown.body().find(server.importer) == std::string::npos);
    auto before = read_file(server.config.config_file);
    CHECK(server.send(http::verb::post, "/config/validate", {{"headless", false}}).result_int() == 200);
    CHECK(read_file(server.config.config_file) == before);
    CHECK(server.send(http::verb::patch, "/config", {{"unknown", true}}).result_int() == 400);
    CHECK(read_file(server.config.config_file) == before);
    REQUIRE(server.send(http::verb::patch, "/config", {{"limits", json::object{{"queue_size", 12}}}}).result_int() == 200);
    const auto saved_text = read_file(server.config.config_file);
    CHECK(saved_text.starts_with("{\n  \"version\": 1,\n"));
    CHECK(saved_text.find("\n    \"queue_size\": 12,") != std::string::npos);
    CHECK(Config::load(server.config.config_file).limits.queue_size == 12);
    const auto replacement = "synthetic-rotated-api-" + random_hex(12);
    REQUIRE(server.send(http::verb::put, "/keys/config", {{"api_key", replacement}}).result_int() == 200);
    CHECK(server.call(http::verb::get, "/v1/models", {}, server.api).result_int() == 401);
    CHECK(server.call(http::verb::get, "/v1/models", {}, replacement).result_int() == 200);
    CHECK(server.get("/keys").body().find(replacement) == std::string::npos);
    auto restart = object(server.send(http::verb::patch, "/config", {{"port", server.config.port == 19000 ? 19001 : 19000}}));
    CHECK(bool_or(restart, "saved")); CHECK_FALSE(bool_or(restart, "applied")); CHECK(bool_or(restart, "restart_required"));
    CHECK(server.get("/status").result_int() == 200);
    CHECK(server.send(http::verb::post, "/config/reload").result_int() == 409);
    auto second = server.send(http::verb::patch, "/config", {{"limits", json::object{{"queue_size", 13}}}});
    REQUIRE(second.result_int() == 200);
    CHECK_FALSE(bool_or(object(second), "applied"));
    auto saved = Config::load(server.config.config_file);
    CHECK(saved.port == (server.config.port == 19000 ? 19001 : 19000));
    CHECK(saved.limits.queue_size == 13);
    auto visible = object(server.get("/config"));
    REQUIRE(visible.at("saved_config").is_object());
    CHECK(visible.at("saved_config").as_object().at("port") == saved.port);
    CHECK(visible.at("saved_config").as_object().at("limits").as_object().at("queue_size") == 13);
    CHECK(visible.at("config").as_object().at("limits").as_object().at("queue_size") == 12);
}
TEST_CASE("management HTTP accounts expose summaries and queued probes", "[http][admin]") {
    AdminServer server;
    json::object state{{"cookies", json::array{json::object{{"name", "SID"}, {"value", "synthetic-cookie"}, {"domain", ".google.com"}, {"path", "/"}}}}, {"origins", json::array{}}};
    auto imported = server.send(http::verb::post, "/accounts/import", {{"input", state}, {"name", "Synthetic admin account"}});
    REQUIRE(imported.result_int() == 200);
    auto accounts = object(server.get("/accounts")).at("accounts").as_array(); REQUIRE(accounts.size() == 1);
    CHECK(json::serialize(accounts).find("synthetic-cookie") == std::string::npos);
    auto id = string_or(accounts[0].as_object(), "id"); REQUIRE_FALSE(id.empty());
    REQUIRE(server.send(http::verb::patch, "/accounts/" + id, {{"name", "Renamed"}, {"disabled", false}}).result_int() == 200);
    CHECK(server.send(http::verb::post, "/accounts/" + id + "/activate").result_int() == 200);
    auto probe = server.send(http::verb::post, "/accounts/" + id + "/probe"); REQUIRE(probe.result_int() == 202);
    auto operation = string_or(object(probe), "operation_id"); REQUIRE_FALSE(operation.empty());
    std::string status;
    for (int i = 0; i < 100; ++i) {
        status = string_or(object(server.get("/operations/" + operation)), "status");
        if (status != "queued") break;
        std::this_thread::sleep_for(20ms);
    }
    CHECK(status == "done");
    CHECK(server.send(http::verb::delete_, "/operations/" + operation).result_int() == 200);
    CHECK(server.get("/operations/" + operation).result_int() == 404);
    CHECK(server.get("/operations/missing").result_int() == 404);
    CHECK(server.send(http::verb::delete_, "/accounts/" + id).result_int() == 200);
    CHECK(object(server.get("/accounts")).at("accounts").as_array().empty());
}
TEST_CASE("management HTTP log pages SSE resumption raw sources and rotation", "[http][admin]") {
    AdminServer server;
    // Read-only GET <400 polls and health/ready stay out of management.log; mutations and >=400 are audited.
    CHECK(server.get("/status").result_int() == 200);
    CHECK(server.call(http::verb::get, "/health", {}, "").result_int() == 200);
    CHECK(server.send(http::verb::post, "/keys", {{"name", "log-page-key"}}).result_int() == 201);
    REQUIRE(server.drain_logs());
    auto page = object(server.get("/logs?limit=1"));
    REQUIRE(page.at("entries").as_array().size() == 1); CHECK(bool_or(page, "has_more"));
    auto cursor = string_or(page, "next_cursor");
    auto next = object(server.get("/logs?limit=1&cursor=" + cursor));
    REQUIRE(next.at("entries").as_array().size() == 1);
    CHECK(string_or(next.at("entries").as_array()[0].as_object(), "cursor") == cursor);
    CHECK(server.get("/logs?cursor=1").result_int() == 400);
    CHECK(server.get("/logs?limit=501").result_int() == 400);
    AdminStream history(server); REQUIRE(history.until("event: logs"));
    auto data = history.received.find("data: "); REQUIRE(data != std::string::npos);
    REQUIRE(history.until("\n\n"));
    auto end = history.received.find('\n', data);
    auto event = json::parse(history.received.substr(data + 6, end - data - 6)).as_object();
    auto resume = string_or(event, "next_cursor"); REQUIRE_FALSE(resume.empty());
    server.send(http::verb::patch, "/config", {{"limits", json::object{{"queue_size", 11}}}});
    REQUIRE(history.until("config_saved"));
    AdminStream resumed(server, {}, resume); REQUIRE(resumed.until("config_saved")); REQUIRE(resumed.until("\n\n"));
    auto resumed_data = resumed.received.find("data: "); REQUIRE(resumed_data != std::string::npos);
    auto resumed_end = resumed.received.find('\n', resumed_data);
    auto resumed_event = json::parse(resumed.received.substr(resumed_data + 6, resumed_end - resumed_data - 6)).as_object();
    CHECK(string_or(resumed_event.at("entries").as_array()[0].as_object(), "cursor") == resume);
    atomic_write(server.config.data_dir / "service.log", "", true);
    CHECK(server.get("/logs/sources").result_int() == 200);
    auto empty = object(server.get("/logs?source=service"));
    CHECK(string_or(empty, "data").empty()); CHECK(string_or(empty, "next_cursor") == "0");
    AdminStream raw(server, "?source=service"); REQUIRE(raw.until("text/event-stream"));
    atomic_write(server.config.data_dir / "service.log", "synthetic raw line\n", true);
    REQUIRE(raw.until("event: logs"));
    CHECK(string_or(object(server.get("/logs?source=service")), "data") == "c3ludGhldGljIHJhdyBsaW5lCg==");
    CHECK(server.get("/logs?source=..%2Fconfig.json").result_int() == 404);
    const auto rotated = "synthetic-rotated-admin-" + random_hex(12);
    REQUIRE(server.send(http::verb::patch, "/config", {{"admin_key", rotated}}).result_int() == 200);
    CHECK(server.get("/status").result_int() == 401);
    history.until("__never_present__", 2s); CHECK(history.ended);
    resumed.until("__never_present__", 2s); CHECK(resumed.ended);
    raw.until("__never_present__", 2s); CHECK(raw.ended);
    server.admin = rotated; CHECK(server.get("/status").result_int() == 200);
}
TEST_CASE("reading model lists does not consume maintenance operation slots", "[http][admin]") {
    AdminServer server;
    for (int i = 0; i < 40; ++i) {
        INFO("model request index " << i);
        REQUIRE(server.call(http::verb::get, "/v1/models", {}, server.api).result_int() == 200);
    }
    auto probe = server.send(http::verb::post, "/accounts/probe");
    CHECK(probe.result_int() == 202);
    CHECK_FALSE(string_or(object(probe), "operation_id").empty());
}
TEST_CASE("journal persistence failure preserves committed config changes", "[http][admin]") {
    AdminServer server;
    REQUIRE(server.drain_logs());
    fs::remove(server.config.data_dir / "management.log");
    fs::create_directory(server.config.data_dir / "management.log");
    auto patched = server.send(http::verb::patch, "/config", {{"limits", json::object{{"queue_size", 17}}}});
    REQUIRE(patched.result_int() == 200);
    CHECK(bool_or(object(patched), "saved"));
    CHECK(bool_or(object(patched), "applied"));
    CHECK(Config::load(server.config.config_file).limits.queue_size == 17);
    REQUIRE(server.drain_logs());
    auto status = object(server.get("/status"));
    CHECK_FALSE(bool_or(status, "logging_healthy", true));
    CHECK(object(server.get("/config")).at("config").as_object().at("limits").as_object().at("queue_size") == 17);
}
TEST_CASE("an unread management SSE stream does not block ordinary requests", "[http][admin]") {
    AdminServer server;
    REQUIRE(server.drain_logs());
    auto baseline = object(server.get("/status")).at("connections");
    {
        AdminStream unread(server);
        // Leave response bytes unread while the service continues accepting work.
        for (int i = 0; i < 10; ++i) CHECK(server.get("/status").result_int() == 200);
    }
    // The next heartbeat/write observes the disconnect and releases the slot.
    auto until = Clock::now() + 7s;
    bool reclaimed = false;
    while (Clock::now() < until) {
        auto connections = object(server.get("/status")).at("connections");
        if (connections == baseline) { reclaimed = true; break; }
        std::this_thread::sleep_for(50ms);
    }
    CHECK(reclaimed);
}
TEST_CASE("managed API keys support CRUD independent of management and configured keys", "[http][admin]") {
    AdminServer server;
    std::string legacy;
    { Store store(server.config.data_dir); legacy = string_or(store.create_key("Legacy synthetic"), "secret"); }
    REQUIRE_FALSE(legacy.empty());
    auto created = server.send(http::verb::post, "/keys", {{"name", "Synthetic first"}});
    REQUIRE(created.result_int() == 201);
    auto key = object(created);
    auto id = string_or(key, "id"), secret = string_or(key, "secret");
    REQUIRE_FALSE(id.empty()); REQUIRE_FALSE(secret.empty());
    CHECK(key.contains("created"));
    CHECK(server.call(http::verb::get, "/v1/models", {}, secret).result_int() == 200);
    CHECK(server.call(http::verb::get, "/api/admin/v1/status", {}, secret).result_int() == 401);
    CHECK(server.call(http::verb::post, "/api/admin/v1/accounts/probe-import", R"({"cookies":"SID=synthetic"})", secret).result_int() == 401);
    CHECK(server.call(http::verb::get, "/v1/models", {}, legacy).result_int() == 401);
    CHECK(server.send(http::verb::patch, "/keys/" + id, {{"name", "Synthetic renamed"}}).result_int() == 200);
    auto listed = server.get("/keys"); REQUIRE(listed.result_int() == 200);
    CHECK(listed.body().find(secret) == std::string::npos);
    CHECK(listed.body().find(legacy) == std::string::npos);
    CHECK(listed.body().find("Synthetic renamed") != std::string::npos);
    const auto listed_object = object(listed);
    for (const auto& item : listed_object.at("keys").as_array()) CHECK_FALSE(item.as_object().contains("secret"));
    auto second_response = server.send(http::verb::post, "/keys", {{"name", "Synthetic second"}});
    REQUIRE(second_response.result_int() == 201);
    auto second = object(second_response);
    auto second_id = string_or(second, "id"), second_secret = string_or(second, "secret");
    REQUIRE(server.send(http::verb::delete_, "/keys/config").result_int() == 200);
    CHECK(Config::load(server.config.config_file).api_key.empty());
    CHECK(server.call(http::verb::get, "/v1/models", {}, server.api).result_int() == 401);
    CHECK(server.call(http::verb::get, "/v1/models", {}, legacy).result_int() == 401);
    CHECK(server.call(http::verb::get, "/v1/models", {}, secret).result_int() == 200);
    CHECK(server.call(http::verb::get, "/v1/models", {}, second_secret).result_int() == 200);
    REQUIRE(server.send(http::verb::delete_, "/keys/" + id).result_int() == 200);
    CHECK(server.call(http::verb::get, "/v1/models", {}, secret).result_int() == 401);
    CHECK(server.call(http::verb::get, "/v1/models", {}, second_secret).result_int() == 200);
    CHECK(server.send(http::verb::patch, "/keys/missing", {{"name", "Missing"}}).result_int() == 404);
    CHECK(server.send(http::verb::delete_, "/keys/" + second_id).result_int() == 200);
    CHECK(server.call(http::verb::get, "/v1/models", {}, second_secret).result_int() == 401);
    CHECK(server.get("/status").result_int() == 200);
}
TEST_CASE("management key lists track configured and managed key availability", "[http][admin]") {
    AdminServer server;
    auto check_list = [&](bool config_key, std::size_t count) {
        auto response = server.get("/keys");
        REQUIRE(response.result_int() == 200);
        const auto listed = object(response);
        CHECK(string_or(listed, "source") == "config_and_managed");
        CHECK(listed.at("config_key_configured").as_bool() == config_key);
        CHECK(listed.at("configured").as_bool() == (count != 0));
        CHECK(listed.at("keys").as_array().size() == count);
        CHECK(response.body().find(server.api) == std::string::npos);
        for (const auto& key : listed.at("keys").as_array())
            CHECK_FALSE(key.as_object().contains("secret"));
    };
    check_list(true, 1);
    auto created = server.send(http::verb::post, "/keys", {{"name", "Synthetic list regression"}});
    REQUIRE(created.result_int() == 201);
    auto id = string_or(object(created), "id");
    REQUIRE_FALSE(id.empty());
    check_list(true, 2);
    REQUIRE(server.send(http::verb::delete_, "/keys/config").result_int() == 200);
    check_list(false, 1);
    REQUIRE(server.send(http::verb::delete_, "/keys/" + id).result_int() == 200);
    check_list(false, 0);
}
TEST_CASE("management probe import enforces admin authentication and verified identity", "[http][admin]") {
    AdminServer server;
    const std::string body = R"({"cookies":"SID=synthetic-unverified","auth_user":"0"})";
    for (const auto& key : {server.api, server.importer})
        CHECK(server.call(http::verb::post, "/api/admin/v1/accounts/probe-import", body, key).result_int() == 401);
    CHECK(server.call(http::verb::post, "/api/admin/v1/accounts/probe-import", body, server.admin, "https://denied.example").result_int() == 403);
    auto failure = server.call(http::verb::post, "/api/admin/v1/accounts/probe-import", body, server.admin, "https://allowed.example");
    CHECK(failure.result_int() == 409);
    CHECK(failure.body().find("synthetic-unverified") == std::string::npos);
    CHECK(object(server.get("/accounts")).at("accounts").as_array().empty());
}
TEST_CASE("the default management password only permits replacing itself", "[http][admin]") {
    AdminServer server;
    server.config.admin_key = std::string(default_admin_key);
    atomic_write(server.config.config_file, json::serialize(server.config.to_json(true)), true);
    local_call(server.config, {{"command", "config.reload"}});
    const std::string initial(default_admin_key);
    auto check = server.call(http::verb::get, "/api/admin/v1/auth/check", {}, initial);
    REQUIRE(check.result_int() == 200);
    CHECK(object(check).at("password_change_required") == true);
    for (const auto* route : {"/api/admin/v1/status", "/api/admin/v1/config", "/api/admin/v1/logs",
                              "/api/admin/v1/logs/stream", "/api/admin/v1/keys"}) {
        auto blocked = server.call(http::verb::get, route, {}, initial);
        CHECK(blocked.result_int() == 403);
        CHECK(blocked.body().find("admin_password_change_required") != std::string::npos);
    }
    CHECK(server.call(http::verb::patch, "/api/admin/v1/config", R"({"admin_key":"other-password"})", initial).result_int() == 403);
    CHECK(server.call(http::verb::post, "/api/admin/v1/accounts/probe-import",
                      R"({"cookies":"SID=synthetic","auth_user":"0"})", initial).result_int() == 403);
    CHECK(server.call(http::verb::get, "/api/admin/v1/auth/check", {}, "wrong-password").result_int() == 401);
    for (const auto* body : {R"({"password":"short"})", R"({"password":"admin"})", R"({"password":7})",
                             R"({"password":"long-enough-1","extra":true})", R"({})"})
        CHECK(server.call(http::verb::post, "/api/admin/v1/auth/password", body, initial).result_int() == 400);
    CHECK(Config::load(server.config.config_file).admin_key_is_default());

    const std::string replacement = "synthetic-replacement-" + random_hex(8);
    auto changed = server.call(http::verb::post, "/api/admin/v1/auth/password",
                               json::serialize(json::object{{"password", replacement}}), initial);
    REQUIRE(changed.result_int() == 200);
    CHECK(object(changed).at("changed") == true);
    CHECK(server.call(http::verb::get, "/api/admin/v1/auth/check", {}, initial).result_int() == 401);
    auto after = server.call(http::verb::get, "/api/admin/v1/auth/check", {}, replacement);
    REQUIRE(after.result_int() == 200);
    CHECK(object(after).at("password_change_required") == false);
    CHECK(server.call(http::verb::get, "/api/admin/v1/status", {}, replacement).result_int() == 200);
    CHECK(Config::load(server.config.config_file).admin_key == replacement);
    auto reuse = server.call(http::verb::patch, "/api/admin/v1/config", R"({"admin_key":"admin"})", replacement);
    CHECK(reuse.result_int() == 400);
    CHECK(reuse.body().find("admin_password_invalid") != std::string::npos);
}
TEST_CASE("management password changes apply while restart-only changes are pending", "[http][admin]") {
    AdminServer server;
    const auto port = server.config.port == 19000 ? 19001 : 19000;
    auto pending = object(server.send(http::verb::patch, "/config", {{"port", port}}));
    REQUIRE(bool_or(pending, "restart_required"));
    const std::string replacement = "synthetic-pending-" + random_hex(8);
    REQUIRE(server.send(http::verb::post, "/auth/password", {{"password", replacement}}).result_int() == 200);
    CHECK(server.call(http::verb::get, "/api/admin/v1/status", {}, server.admin).result_int() == 401);
    auto view = server.call(http::verb::get, "/api/admin/v1/config", {}, replacement);
    REQUIRE(view.result_int() == 200);
    CHECK(object(view).at("restart_required") == true);
    auto saved = Config::load(server.config.config_file);
    CHECK(saved.admin_key == replacement);
    CHECK(saved.port == port);
}
TEST_CASE("management HTTP exposes and edits per-account browser fingerprints", "[http][admin][fingerprint]") {
    AdminServer server;
    auto imported = server.send(http::verb::post, "/accounts/import", {{"input", "SAPISID=synthetic-fingerprint"}});
    REQUIRE(imported.result_int() == 200);
    const auto id = string_or(object(imported).at("accounts").as_array()[0].as_object(), "id");
    const auto route = "/accounts/" + id + "/fingerprint";

    auto shown = server.get(route);
    REQUIRE(shown.result_int() == 200);
    auto view = object(shown);
    const auto seed = view.at("seed").to_number<unsigned>();
    CHECK(seed >= 10000);
    CHECK(string_or(view, "platform") == fingerprint_platform());
    CHECK(string_or(view, "timezone").empty());
    CHECK(string_or(view, "effective_timezone") == host_timezone());
    CHECK(string_or(view, "effective_locale") == host_locale());
    auto listed = object(server.get("/accounts")).at("accounts").as_array()[0].as_object();
    CHECK(listed.at("fingerprint").as_object().at("seed").to_number<unsigned>() == seed);
    CHECK(string_or(listed, "backend") == "auto");
    CHECK(string_or(view, "backend") == "auto");
    CHECK(string_or(view, "identity") == "firefox");

    auto updated = server.send(http::verb::patch, route, {{"timezone", "America/New_York"}, {"locale", "en-US"}});
    REQUIRE(updated.result_int() == 200);
    CHECK(string_or(object(updated), "effective_timezone") == "America/New_York");
    CHECK(object(updated).at("seed").to_number<unsigned>() == seed);
    auto reset = object(server.send(http::verb::patch, route, {{"timezone", nullptr}}));
    CHECK(string_or(reset, "timezone").empty());
    CHECK(string_or(reset, "locale") == "en-US");
    for (const auto& body : std::vector<json::object>{{{"timezone", "Bad Zone"}}, {{"locale", "en_US"}},
                                                     {{"seed", 12345}}, {{"timezone", 7}},
                                                     {{"backend", "cloakbrowser"}},
                                                     {{"backend", "camoufox"}, {"confirm_identity_change", "yes"}}, {}})
        CHECK(server.send(http::verb::patch, route, body).result_int() == 400);

    // Firefox backend switches apply without an identity-change confirmation,
    // while boolean confirm_identity_change stays accepted as a deprecated no-op.
    CHECK(server.send(http::verb::patch, route, {{"backend", "spidermonkey"}}).result_int() == (spidermonkey_available() ? 200 : 400));
    auto moved = server.send(http::verb::patch, route, {{"backend", "camoufox"}, {"confirm_identity_change", true}});
    REQUIRE(moved.result_int() == 200);
    CHECK(string_or(object(moved), "identity") == "firefox");
    CHECK(object(moved).at("seed").to_number<unsigned>() == seed);

    auto regenerated = server.send(http::verb::post, route + "/regenerate");
    REQUIRE(regenerated.result_int() == 200);
    CHECK(object(regenerated).at("seed").to_number<unsigned>() != seed);
    CHECK(string_or(object(regenerated), "locale") == "en-US");
    CHECK(server.get("/accounts/acc_missing/fingerprint").result_int() == 404);
    CHECK(server.send(http::verb::post, "/accounts/acc_missing/fingerprint/regenerate").result_int() == 404);
}
TEST_CASE("management HTTP reports the CMake project version", "[http][admin]") {
    // AIS2API_EXPECTED_VERSION comes from project(VERSION) in CMakeLists.txt.
    const std::string expected = AIS2API_EXPECTED_VERSION;
    CHECK(version() == expected);
    AdminServer server;
    auto reported = server.get("/version");
    REQUIRE(reported.result_int() == 200);
    CHECK(string_or(object(reported), "version") == expected);
    auto status = server.get("/status");
    REQUIRE(status.result_int() == 200);
    CHECK(string_or(object(status), "version") == expected);
    auto diagnostics = server.get("/diagnostics");
    REQUIRE(diagnostics.result_int() == 200);
    CHECK(string_or(object(diagnostics), "version") == expected);
    auto report = server.send(http::verb::post, "/diagnostics/export");
    REQUIRE(report.result_int() == 200);
    CHECK(string_or(object(report), "version") == expected);
}
TEST_CASE("management origin allows same-origin deployments and blocks cross-origin or default-key rebinding",
          "[http][admin][security]") {
    AdminServer server;
    const auto port_str = std::to_string(server.config.port);

    for (const auto& bad_host : {std::string("localhost:99999"),
                                 std::string("[127.0.0.1]:") + port_str,
                                 std::string("[::1]junk")}) {
        auto res = server.call(http::verb::post, "/api/admin/v1/config/validate", "{}",
                               server.admin, "http://" + bad_host, bad_host);
        INFO(bad_host);
        CHECK(res.result_int() == 403);
        CHECK(res.body().find("admin_origin") != std::string::npos);
    }
    for (const auto& ok_host : {std::string("127.0.0.1:") + port_str,
                                std::string("LOCALHOST:") + port_str,
                                std::string("[::1]:") + port_str,
                                std::string("203.0.113.10:") + port_str,
                                std::string("100.88.1.2:") + port_str,
                                std::string("console.example:") + port_str}) {
        auto res = server.call(http::verb::post, "/api/admin/v1/config/validate", "{}",
                               server.admin, "http://" + ok_host, ok_host);
        INFO(ok_host);
        CHECK(res.result_int() == 200);
        CHECK(res[http::field::access_control_allow_origin].empty());
    }
    CHECK(server.call(http::verb::post, "/api/admin/v1/config/validate", "{}", server.admin,
                      "http://console.example:" + port_str, "CONSOLE.EXAMPLE:" + port_str)
              .result_int() == 200);
    CHECK(server.call(http::verb::post, "/api/admin/v1/config/validate", "{}", server.admin,
                      "https://console.example", "console.example")
              .result_int() == 200);
    CHECK(server.call(http::verb::post, "/api/admin/v1/config/validate", "{}", server.admin,
                      "https://console.example", "127.0.0.1:" + port_str,
                      {{"Sec-Fetch-Site", "same-origin"}})
              .result_int() == 200);
    CHECK(server.call(http::verb::post, "/api/admin/v1/config/validate", "{}", server.admin,
                      "http://console.example", "console.example",
                      {{"Sec-Fetch-Site", "cross-site"}})
              .result_int() == 403);
    CHECK(server.call(http::verb::post, "/api/admin/v1/config/validate", "{}", server.admin,
                      "http://console.example:8080", "127.0.0.1:" + port_str,
                      {{"Sec-Fetch-Site", "same-site"}})
              .result_int() == 403);
    auto cors_ok = server.call(http::verb::get, "/api/admin/v1/status", {}, server.admin,
                               "https://allowed.example", "console.example",
                               {{"Sec-Fetch-Site", "cross-site"}});
    CHECK(cors_ok.result_int() == 200);
    CHECK(cors_ok[http::field::access_control_allow_origin] == "https://allowed.example");

    const std::string short_patch = R"({"admin_key":"short"})";
    auto short_res = server.call(http::verb::patch, "/api/admin/v1/config", short_patch, server.admin);
    CHECK(short_res.result_int() == 400);
    CHECK(short_res.body().find("admin_password_invalid") != std::string::npos);

    server.config.admin_key = std::string(default_admin_key);
    atomic_write(server.config.config_file, json::serialize(server.config.to_json(true)), true);
    local_call(server.config, {{"command", "config.reload"}});
    const std::string initial(default_admin_key);
    const std::string pw_body = R"({"password":"new-strong-password"})";
    CHECK(server.call(http::verb::get, "/api/admin/v1/auth/check", {}, initial).result_int() == 200);
    for (const auto& rebind_host : {std::string("evil.example:") + port_str,
                                    std::string("evil.example"),
                                    std::string("203.0.113.10:") + port_str}) {
        auto get_rebind = server.call(http::verb::get, "/api/admin/v1/auth/check", {}, initial,
                                      {}, rebind_host);
        INFO(rebind_host);
        CHECK(get_rebind.result_int() == 403);
        CHECK(get_rebind.body().find("admin_default_password_remote") != std::string::npos);

        auto post_rebind = server.call(http::verb::post, "/api/admin/v1/auth/password", pw_body,
                                       initial, "http://" + rebind_host, rebind_host,
                                       {{"Sec-Fetch-Site", "same-origin"}});
        CHECK(post_rebind.result_int() == 403);
        CHECK(post_rebind.body().find("admin_origin") != std::string::npos);
    }
    for (const auto* header : {"X-Forwarded-For", "Forwarded", "X-Real-IP"}) {
        auto forwarded = server.call(http::verb::get, "/api/admin/v1/auth/check", {}, initial,
                                     {}, {}, {{header, "1.2.3.4"}});
        INFO(header);
        CHECK(forwarded.result_int() == 403);
        CHECK(forwarded.body().find("admin_default_password_remote") != std::string::npos);
    }
    auto forwarded_pw = server.call(http::verb::post, "/api/admin/v1/auth/password", pw_body, initial,
                                    {}, {}, {{"X-Forwarded-For", "127.0.0.1"}});
    CHECK(forwarded_pw.result_int() == 403);
    CHECK(forwarded_pw.body().find("admin_default_password_remote") != std::string::npos);
}

TEST_CASE("management HTTP logs support tail, filters, tail_bytes, push SSE, capabilities, and http_request noise reduction",
          "[http][admin][logs]") {
    AdminServer server;
    // Capabilities advertise tail_mode, server_filter, and push.
    const auto caps = object(server.get("/capabilities"));
    const auto &logs_cap = caps.at("logs").as_object();
    CHECK(bool_or(logs_cap, "tail_mode"));
    CHECK(bool_or(logs_cap, "server_filter"));
    CHECK(bool_or(logs_cap, "push"));

    // Read-only GET polls and /health /ready do not emit http_request; mutations and >=400 do.
    CHECK(server.get("/status").result_int() == 200);
    CHECK(server.get("/accounts").result_int() == 200);
    CHECK(server.call(http::verb::get, "/health", {}, "").result_int() == 200);
    CHECK(server.call(http::verb::get, "/ready", {}, "").result_int() == 503);
    CHECK(server.get("/operations/op-secret-12345").result_int() == 404);
    CHECK(server.send(http::verb::post, "/keys", {{"name", "audit-key"}}).result_int() == 201);
    REQUIRE(server.drain_logs());

    const auto all_http = object(server.get("/logs?events=http_request&limit=50")).at("entries").as_array();
    REQUIRE(all_http.size() == 2);
    const auto &first_http = all_http[0].as_object().at("record").as_object();
    CHECK(string_or(first_http, "method") == "GET");
    CHECK(string_or(first_http, "route") == "/api/admin/v1/operations/:id");
    CHECK(first_http.at("status") == 404);
    CHECK(string_or(first_http, "level") == "warn");
    CHECK(first_http.contains("elapsed_ms"));
    const auto &second_http = all_http[1].as_object().at("record").as_object();
    CHECK(string_or(second_http, "method") == "POST");
    CHECK(string_or(second_http, "route") == "/api/admin/v1/keys");
    CHECK(second_http.at("status") == 201);
    CHECK(string_or(second_http, "level") == "info");

    // Tail + server-side filters.
    const auto warn_tail = object(server.get("/logs?tail=10&min_level=warn"));
    CHECK_FALSE(bool_or(warn_tail, "has_more"));
    CHECK(warn_tail.contains("oldest_cursor"));
    const auto &warn_entries = warn_tail.at("entries").as_array();
    REQUIRE(warn_entries.size() == 1);
    CHECK(warn_entries[0].as_object().at("record").as_object().at("status") == 404);

    // Search filter q (case-insensitive).
    const auto q_page = object(server.get("/logs?q=OPERATIONS/:ID&limit=50"));
    CHECK(q_page.at("entries").as_array().size() == 1);

    // Mutual exclusion and validation errors.
    CHECK(server.get("/logs?tail=10&cursor=0").result_int() == 400);
    CHECK(server.get("/logs?tail=0").result_int() == 400);
    CHECK(server.get("/logs?tail=2001").result_int() == 400);
    CHECK(server.get("/logs?min_level=fatal").result_int() == 400);
    CHECK(server.get("/logs?tail_bytes=1024").result_int() == 400);

    // Raw source kind + tail_bytes.
    atomic_write(server.config.data_dir / "service.log", "alpha\nbeta\ngamma\n", true);
    const auto sources = object(server.get("/logs/sources")).at("sources").as_array();
    bool saw_service_kind = false;
    for (const auto &s : sources)
        if (string_or(s.as_object(), "id") == "service")
            saw_service_kind = string_or(s.as_object(), "kind") == "service";
    CHECK(saw_service_kind);
    const auto raw_tail = object(server.get("/logs?source=service&tail_bytes=8"));
    CHECK(bool_or(raw_tail, "truncated_head"));
    CHECK(string_or(raw_tail, "data") == "Z2FtbWEK"); // "gamma\n"
    CHECK(server.get("/logs?source=service&tail=5").result_int() == 400);
    CHECK(server.get("/logs?source=service&tail_bytes=8&cursor=0").result_int() == 400);

    // SSE with tail + filter + immediate push wakeup on new write.
    AdminStream stream(server, "?tail=5&events=config_saved");
    REQUIRE(stream.until("text/event-stream"));
    const auto before = Clock::now();
    REQUIRE(server.send(http::verb::patch, "/config", {{"limits", json::object{{"queue_size", 12}}}}).result_int() == 200);
    REQUIRE(stream.until("config_saved", 2s));
    const auto latency_ms = std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now() - before).count();
    CHECK(latency_ms < 1500);
}

namespace {
class LoopbackHttpProxy {
  public:
    explicit LoopbackHttpProxy(int status_code)
        : acceptor_(io_, {net::ip::make_address("127.0.0.1"), 0}), status_code_(status_code) {
        accept_next();
        thread_ = std::jthread([this] { io_.run(); });
    }
    ~LoopbackHttpProxy() {
        set_hold(false);
        net::post(io_, [this] {
            boost::system::error_code ignored;
            acceptor_.close(ignored);
        });
        io_.stop();
        if (thread_.joinable()) thread_.join();
    }
    unsigned short port() const { return acceptor_.local_endpoint().port(); }
    void set_hold(bool hold) {
        std::vector<std::shared_ptr<tcp::socket>> to_reply;
        {
            std::lock_guard lock(mu_);
            hold_ = hold;
            if (!hold_) to_reply.swap(held_sockets_);
        }
        if (!to_reply.empty()) {
            net::post(io_, [this, sockets = std::move(to_reply)] {
                for (const auto &sock : sockets) write_reply(sock);
            });
        }
    }
    void reset_hits() {
        std::lock_guard lock(mu_);
        hits_ = 0;
    }
    bool wait_for_request(std::chrono::milliseconds timeout = 5000ms) {
        std::unique_lock lock(mu_);
        return cv_.wait_for(lock, timeout, [&] { return hits_ > 0; });
    }

  private:
    void write_reply(const std::shared_ptr<tcp::socket> &sock) {
        const int code = status_code_.load();
        auto reply = std::make_shared<std::string>(
            code == 200
                ? "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        net::async_write(*sock, net::buffer(*reply),
            [sock, reply](const boost::system::error_code &, std::size_t) {
                boost::system::error_code ignored;
                sock->shutdown(tcp::socket::shutdown_both, ignored);
                sock->close(ignored);
            });
    }
    void accept_next() {
        auto sock = std::make_shared<tcp::socket>(io_);
        acceptor_.async_accept(*sock, [this, sock](const boost::system::error_code &ec) {
            if (ec) return;
            accept_next();
            auto req = std::make_shared<std::string>();
            net::async_read_until(*sock, net::dynamic_buffer(*req, 8192), "\r\n\r\n",
                [this, sock, req](const boost::system::error_code &rec, std::size_t) {
                    if (rec) return;
                    bool hold_now = false;
                    {
                        std::lock_guard lock(mu_);
                        ++hits_;
                        hold_now = hold_;
                        if (hold_now) held_sockets_.push_back(sock);
                    }
                    cv_.notify_all();
                    if (!hold_now) write_reply(sock);
                });
        });
    }
    net::io_context io_{1};
    tcp::acceptor acceptor_;
    std::atomic<int> status_code_{200};
    std::mutex mu_;
    std::condition_variable cv_;
    bool hold_ = false;
    std::size_t hits_ = 0;
    std::vector<std::shared_ptr<tcp::socket>> held_sockets_;
    std::jthread thread_;
};

class RecordingAdminBackend final : public GenerationBackend {
  public:
    explicit RecordingAdminBackend(std::shared_ptr<std::vector<std::string>> served,
                                   std::shared_ptr<std::mutex> mu)
        : served_(std::move(served)), mu_(std::move(mu)) {}
    void generate(const Request &, const Account &account, const EventSink &emit, std::stop_token) override {
        {
            std::lock_guard lock(*mu_);
            served_->push_back(account.id);
        }
        json::object chunk{
            {"candidates",
             json::array{json::object{
                 {"content",
                  json::object{{"role", "model"},
                               {"parts", json::array{json::object{{"text", "served-" + account.id}}}}}},
                 {"finishReason", "STOP"}}}}};
        emit(GenerationEvent{GenerationEvent::Kind::chunk, std::move(chunk)});
    }
    json::array models(const Account &, std::stop_token = {}) override { return {}; }
    json::object probe(const Account &, std::stop_token = {}) override { return {{"ok", true}}; }
    json::object diagnostics() override { return {{"synthetic", true}}; }
    void close() override {}

  private:
    std::shared_ptr<std::vector<std::string>> served_;
    std::shared_ptr<std::mutex> mu_;
};
} // namespace

TEST_CASE("management HTTP proxy pool status, check, diagnostics export, and strict scheduler filtering",
          "[http][admin][proxy-pool]") {
    LoopbackHttpProxy bad_proxy(502);
    LoopbackHttpProxy good_proxy(200);
    auto served = std::make_shared<std::vector<std::string>>();
    auto served_mu = std::make_shared<std::mutex>();
    AdminServer server(true, std::make_unique<RecordingAdminBackend>(served, served_mu));

    // 1. Disabled/empty pool behavior & check payload validation.
    {
        auto status_res = server.get("/proxies");
        REQUIRE(status_res.result_int() == 200);
        const auto status_obj = object(status_res);
        CHECK(status_obj.at("enabled") == false);
        CHECK(status_obj.at("proxies").as_array().empty());

        auto check_empty = server.send(http::verb::post, "/proxies/check", {});
        REQUIRE(check_empty.result_int() == 200);
        CHECK(object(check_empty).at("proxies").as_array().empty());

        auto check_blank = server.send(http::verb::post, "/proxies/check", {{"proxy_id", ""}});
        CHECK(check_blank.result_int() == 200);

        auto check_missing = server.send(http::verb::post, "/proxies/check", {{"proxy_id", "missing"}});
        CHECK(check_missing.result_int() == 404);
        CHECK(check_missing.body().find("proxy_not_found") != std::string::npos);

        auto check_unknown_field = server.send(http::verb::post, "/proxies/check", {{"extra", true}});
        CHECK(check_unknown_field.result_int() == 400);
        CHECK(check_unknown_field.body().find("invalid_command") != std::string::npos);

        auto check_bad_type = server.send(http::verb::post, "/proxies/check", {{"proxy_id", 42}});
        CHECK(check_bad_type.result_int() == 400);
        CHECK(check_bad_type.body().find("invalid_command") != std::string::npos);
    }

    // 2. Hot-patch proxy_pool config (strict mode, threshold 1, loopback probe URL).
    const std::string bad_url = "http://proxyuser:supersecretpass@127.0.0.1:" + std::to_string(bad_proxy.port());
    const std::string good_url = "http://127.0.0.1:" + std::to_string(good_proxy.port());
    const json::object pool_patch{
        {"proxy_pool",
         json::object{
             {"enabled", true},
             {"failover_policy", "strict"},
             {"failure_threshold", 1},
             {"recovery_seconds", 300},
             {"health_check_interval_seconds", 0},
             {"health_check_timeout_seconds", 5},
             {"health_check_url", "http://127.0.0.1:80/probe"},
             {"proxies",
              json::array{
                  json::object{{"id", "p-bad"}, {"name", "Bad Loopback"}, {"url", bad_url}, {"enabled", true}},
                  json::object{{"id", "p-good"}, {"name", "Good Loopback"}, {"url", good_url}, {"enabled", true}},
              }},
         }}};
    auto patch_res = server.send(http::verb::patch, "/config", pool_patch);
    REQUIRE(patch_res.result_int() == 200);
    CHECK(object(patch_res).at("applied") == true);
    CHECK(object(patch_res).at("restart_required") == false);

    // 3. Import two accounts and pin them via PATCH /api/admin/v1/accounts/{id}.
    auto import_acc = [&](std::string name, std::string cookie_val) {
        auto res = server.send(http::verb::post, "/accounts/import",
                               {{"name", name}, {"input", "SAPISID=" + cookie_val}});
        REQUIRE(res.result_int() == 200);
        const auto body = object(res);
        const auto &acc = body.at("accounts").as_array().front().as_object();
        CHECK(acc.contains("proxy_id"));
        CHECK(acc.contains("proxy_pinned"));
        CHECK(acc.contains("effective_proxy_id"));
        CHECK(acc.contains("proxy_status"));
        return string_or(acc, "id");
    };
    const auto acc_bad = import_acc("bad-acct", "cookie-bad-1");
    const auto acc_good = import_acc("good-acct", "cookie-good-2");

    REQUIRE(server.send(http::verb::patch, "/accounts/" + acc_bad, {{"proxy_id", "p-bad"}}).result_int() == 200);
    REQUIRE(server.send(http::verb::patch, "/accounts/" + acc_good, {{"proxy_id", "p-good"}}).result_int() == 200);
    auto invalid_pin = server.send(http::verb::patch, "/accounts/" + acc_bad, {{"proxy_id", "no-such-proxy"}});
    CHECK(invalid_pin.result_int() == 400);
    CHECK(invalid_pin.body().find("invalid_proxy_id") != std::string::npos);

    // 4. Verify GET /api/admin/v1/proxies redaction, credentials flag, and bound_accounts.
    {
        auto res = server.get("/proxies");
        REQUIRE(res.result_int() == 200);
        CHECK(res.body().find("supersecretpass") == std::string::npos);
        CHECK(res.body().find("proxyuser") == std::string::npos);
        const auto body = object(res);
        CHECK(body.at("enabled") == true);
        CHECK(string_or(body, "failover_policy") == "strict");
        const auto &proxies = body.at("proxies").as_array();
        REQUIRE(proxies.size() == 2);
        const auto &p0 = proxies[0].as_object();
        CHECK(string_or(p0, "id") == "p-bad");
        CHECK(string_or(p0, "url_redacted") == "http://***@127.0.0.1:" + std::to_string(bad_proxy.port()));
        CHECK(bool_or(p0, "has_credentials") == true);
        CHECK(p0.at("bound_accounts") == 1);
        const auto &p1 = proxies[1].as_object();
        CHECK(string_or(p1, "id") == "p-good");
        CHECK(bool_or(p1, "has_credentials") == false);
        CHECK(p1.at("bound_accounts") == 1);
    }

    // 5. Verify GET /api/admin/v1/accounts exposes the 4 proxy fields.
    auto find_acc = [](const json::array &arr, std::string_view id) -> json::object {
        for (const auto &item : arr) {
            if (string_or(item.as_object(), "id") == id) return item.as_object();
        }
        return {};
    };
    {
        const auto accs = object(server.get("/accounts")).at("accounts").as_array();
        const auto bad_view = find_acc(accs, acc_bad);
        CHECK(string_or(bad_view, "proxy_id") == "p-bad");
        CHECK(bool_or(bad_view, "proxy_pinned") == true);
        CHECK(string_or(bad_view, "effective_proxy_id") == "p-bad");
        CHECK(string_or(bad_view, "proxy_status") == "unknown");
    }

    // 6. Active health check via POST /api/admin/v1/proxies/check.
    {
        auto check_res = server.send(http::verb::post, "/proxies/check", {});
        REQUIRE(check_res.result_int() == 200);
        const auto check_body = object(check_res);
        const auto &proxies = check_body.at("proxies").as_array();
        REQUIRE(proxies.size() == 2);
        CHECK(string_or(proxies[0].as_object(), "status") == "unhealthy");
        CHECK(string_or(proxies[1].as_object(), "status") == "healthy");

        auto single_check = server.send(http::verb::post, "/proxies/check", {{"proxy_id", "p-good"}});
        REQUIRE(single_check.result_int() == 200);
        CHECK(string_or(object(single_check).at("proxies").as_array()[1].as_object(), "status") == "healthy");
    }

    // 7. Diagnostics summary and export include safe 6-field proxy_pool with zero URL/credential leakage.
    {
        auto diag_res = server.get("/diagnostics");
        REQUIRE(diag_res.result_int() == 200);
        CHECK(diag_res.body().find("supersecretpass") == std::string::npos);
        CHECK(diag_res.body().find("proxyuser") == std::string::npos);
        const auto diag = object(diag_res);
        REQUIRE(diag.contains("proxy_pool"));
        const auto &dpp = diag.at("proxy_pool").as_object();
        CHECK(dpp.size() == 6);
        CHECK(dpp.at("enabled") == true);
        CHECK(string_or(dpp, "failover_policy") == "strict");
        CHECK(dpp.at("count") == 2);
        CHECK(dpp.at("enabled_count") == 2);
        CHECK(dpp.at("healthy_count") == 1);
        CHECK(dpp.at("unhealthy_count") == 1);
        const std::string dpp_raw = json::serialize(dpp);
        CHECK(dpp_raw.find("supersecretpass") == std::string::npos);
        CHECK(dpp_raw.find("proxyuser") == std::string::npos);
        CHECK(dpp_raw.find(std::to_string(bad_proxy.port())) == std::string::npos);
        CHECK(dpp_raw.find(std::to_string(good_proxy.port())) == std::string::npos);

        auto report_res = server.send(http::verb::post, "/diagnostics/export");
        REQUIRE(report_res.result_int() == 200);
        CHECK(report_res.body().find("supersecretpass") == std::string::npos);
        CHECK(report_res.body().find("proxyuser") == std::string::npos);
        CHECK(report_res.body().find(std::to_string(bad_proxy.port())) == std::string::npos);
        CHECK(report_res.body().find(std::to_string(good_proxy.port())) == std::string::npos);
        const auto report = object(report_res);
        REQUIRE(report.contains("proxy_pool"));
        const auto &pp = report.at("proxy_pool").as_object();
        CHECK(pp.size() == 6);
        CHECK(pp.at("enabled") == true);
        CHECK(string_or(pp, "failover_policy") == "strict");
        CHECK(pp.at("count") == 2);
        CHECK(pp.at("enabled_count") == 2);
        CHECK(pp.at("healthy_count") == 1);
        CHECK(pp.at("unhealthy_count") == 1);
    }

    // 8. Strict scheduler skips acc_bad (preferred, unhealthy p-bad) and serves via acc_good (healthy p-good).
    REQUIRE(server.send(http::verb::post, "/accounts/" + acc_bad + "/activate").result_int() == 200);
    const std::string chat_body = json::serialize(json::object{
        {"model", "synthetic"},
        {"messages", json::array{json::object{{"role", "user"}, {"content", "hello"}}}}});
    {
        auto gen = server.call(http::verb::post, "/v1/chat/completions", chat_body, server.api);
        REQUIRE(gen.result_int() == 200);
        CHECK(gen.body().find("served-" + acc_good) != std::string::npos);
        std::lock_guard lock(*served_mu);
        REQUIRE(served->size() == 1);
        CHECK((*served)[0] == acc_good);
    }
    // Verify acc_bad was never blamed or cooled down.
    {
        const auto accs = object(server.get("/accounts")).at("accounts").as_array();
        const auto bad_view = find_acc(accs, acc_bad);
        CHECK(bad_view.at("failures").as_array().empty());
        CHECK(string_or(bad_view, "proxy_status") == "unhealthy");
    }

    // 9. When all eligible accounts have unhealthy pool proxies, return 503 proxy_pool_exhausted.
    REQUIRE(server.send(http::verb::patch, "/accounts/" + acc_good, {{"proxy_id", "p-bad"}}).result_int() == 200);
    {
        auto gen = server.call(http::verb::post, "/v1/chat/completions", chat_body, server.api);
        CHECK(gen.result_int() == 503);
        CHECK(gen.body().find("proxy_pool_exhausted") != std::string::npos);
        std::lock_guard lock(*served_mu);
        CHECK(served->size() == 1);
    }
    {
        const auto accs = object(server.get("/accounts")).at("accounts").as_array();
        CHECK(find_acc(accs, acc_bad).at("failures").as_array().empty());
        CHECK(find_acc(accs, acc_good).at("failures").as_array().empty());
    }
}

TEST_CASE("management HTTP POST /proxies/check returns 429 on concurrent manual full check without blocking /ready",
          "[http][admin][proxy-pool]") {
    LoopbackHttpProxy slow_proxy(200);
    AdminServer server(true, {}, [](Config &cfg) {
        fs::create_directories(cfg.data_dir);
        const auto fake_browser = cfg.data_dir / "fake-browser";
        atomic_write(fake_browser, "placeholder", true);
        cfg.browser_executable = fake_browser;
    });

    REQUIRE(server.send(http::verb::post, "/accounts/import",
                        {{"name", "ready-acct"}, {"input", "SAPISID=cookie-ready-1"}})
                .result_int() == 200);

    const std::string slow_url = "http://127.0.0.1:" + std::to_string(slow_proxy.port());
    const json::object pool_patch{
        {"proxy_pool",
         json::object{
             {"enabled", true},
             {"failover_policy", "strict"},
             {"failure_threshold", 1},
             {"recovery_seconds", 300},
             {"health_check_interval_seconds", 0},
             {"health_check_timeout_seconds", 5},
             {"health_check_url", "http://127.0.0.1:80/probe"},
             {"proxies",
              json::array{
                  json::object{{"id", "p-slow"}, {"name", "Slow Loopback"}, {"url", slow_url}, {"enabled", true}},
              }},
         }}};
    REQUIRE(server.send(http::verb::patch, "/config", pool_patch).result_int() == 200);

    slow_proxy.reset_hits();
    slow_proxy.set_hold(true);

    http::response<http::string_body> first_res;
    std::jthread first_check([&] {
        first_res = server.send(http::verb::post, "/proxies/check", {});
    });
    struct ReleaseOnExit {
        LoopbackHttpProxy &proxy;
        ~ReleaseOnExit() { proxy.set_hold(false); }
    } release_guard{slow_proxy};

    REQUIRE(slow_proxy.wait_for_request(5000ms));

    // Second manual full check must immediately return 429 instead of queueing behind the first probe.
    auto second_res = server.send(http::verb::post, "/proxies/check", {});
    CHECK(second_res.result_int() == 429);
    CHECK(second_res.body().find("proxy_check_in_progress") != std::string::npos);

    // /ready (cold after config patch, runs on bg_pool_) and GET /proxies stay responsive.
    auto ready_res = server.call(http::verb::get, "/ready");
    CHECK(ready_res.result_int() == 200);
    CHECK(object(ready_res).at("ready") == true);

    auto status_res = server.get("/proxies");
    CHECK(status_res.result_int() == 200);

    slow_proxy.set_hold(false);
    first_check.join();
    REQUIRE(first_res.result_int() == 200);
    const auto first_body = object(first_res);
    const auto &first_proxies = first_body.at("proxies").as_array();
    REQUIRE(first_proxies.size() == 1);
    CHECK(string_or(first_proxies[0].as_object(), "status") == "healthy");

    // Once the first check finishes, the manual full check slot is released for subsequent checks.
    auto after_res = server.send(http::verb::post, "/proxies/check", {});
    CHECK(after_res.result_int() == 200);
}

namespace {
struct RetryProxyFailState {
    std::mutex mu;
    std::condition_variable cv;
    std::string fail_account_id;
    bool entered_first_attempt = false;
    bool release_first_attempt = false;
    bool failed_once = false;
    std::vector<std::string> served;
};

class RetryProxyFailBackend final : public GenerationBackend {
  public:
    explicit RetryProxyFailBackend(std::shared_ptr<RetryProxyFailState> state) : state_(std::move(state)) {}
    void generate(const Request &, const Account &account, const EventSink &emit, std::stop_token) override {
        bool should_fail = false;
        {
            std::unique_lock lock(state_->mu);
            state_->served.push_back(account.id);
            if (!state_->failed_once && account.id == state_->fail_account_id) {
                state_->failed_once = true;
                state_->entered_first_attempt = true;
                state_->cv.notify_all();
                state_->cv.wait_for(lock, 5000ms, [&] { return state_->release_first_attempt; });
                should_fail = true;
            }
        }
        if (should_fail) {
            throw Error(502, "upstream_error", "simulated transport failure on unhealthy proxy");
        }
        json::object chunk{
            {"candidates",
             json::array{json::object{
                 {"content",
                  json::object{{"role", "model"},
                               {"parts", json::array{json::object{{"text", "served-" + account.id}}}}}},
                 {"finishReason", "STOP"}}}}};
        emit(GenerationEvent{GenerationEvent::Kind::chunk, std::move(chunk)});
    }
    json::array models(const Account &, std::stop_token = {}) override { return {}; }
    json::object probe(const Account &, std::stop_token = {}) override { return {{"ok", true}}; }
    json::object diagnostics() override { return {{"synthetic", true}}; }
    void close() override {}

  private:
    std::shared_ptr<RetryProxyFailState> state_;
};
} // namespace

TEST_CASE("strict scheduler refreshes proxy exclusions before same-account retry and switches to healthy account",
          "[http][admin][proxy-pool]") {
    LoopbackHttpProxy bad_proxy(502);
    LoopbackHttpProxy good_proxy(200);
    auto state = std::make_shared<RetryProxyFailState>();
    AdminServer server(true, std::make_unique<RetryProxyFailBackend>(state));

    const std::string bad_url = "http://127.0.0.1:" + std::to_string(bad_proxy.port());
    const std::string good_url = "http://127.0.0.1:" + std::to_string(good_proxy.port());
    const json::object pool_patch{
        {"proxy_pool",
         json::object{
             {"enabled", true},
             {"failover_policy", "strict"},
             {"failure_threshold", 1},
             {"recovery_seconds", 300},
             {"health_check_interval_seconds", 0},
             {"health_check_timeout_seconds", 5},
             {"health_check_url", "http://127.0.0.1:80/probe"},
             {"proxies",
              json::array{
                  json::object{{"id", "p-bad"}, {"name", "Bad Loopback"}, {"url", bad_url}, {"enabled", true}},
                  json::object{{"id", "p-good"}, {"name", "Good Loopback"}, {"url", good_url}, {"enabled", true}},
              }},
         }}};
    REQUIRE(server.send(http::verb::patch, "/config", pool_patch).result_int() == 200);

    auto import_acc = [&](std::string name, std::string cookie_val) {
        auto res = server.send(http::verb::post, "/accounts/import",
                               {{"name", name}, {"input", "SAPISID=" + cookie_val}});
        REQUIRE(res.result_int() == 200);
        return string_or(object(res).at("accounts").as_array().front().as_object(), "id");
    };
    const auto acc_1 = import_acc("retry-bad-acct", "cookie-retry-1");
    const auto acc_2 = import_acc("retry-good-acct", "cookie-retry-2");
    REQUIRE(server.send(http::verb::patch, "/accounts/" + acc_1, {{"proxy_id", "p-bad"}}).result_int() == 200);
    REQUIRE(server.send(http::verb::patch, "/accounts/" + acc_2, {{"proxy_id", "p-good"}}).result_int() == 200);
    REQUIRE(server.send(http::verb::post, "/accounts/" + acc_1 + "/activate").result_int() == 200);

    {
        std::lock_guard lock(state->mu);
        state->fail_account_id = acc_1;
    }

    const std::string chat_body = json::serialize(json::object{
        {"model", "synthetic"},
        {"messages", json::array{json::object{{"role", "user"}, {"content", "hello"}}}}});

    http::response<http::string_body> gen_res;
    std::jthread gen_thread([&] {
        gen_res = server.call(http::verb::post, "/v1/chat/completions", chat_body, server.api);
    });
    struct ReleaseBackend {
        std::shared_ptr<RetryProxyFailState> state;
        ~ReleaseBackend() {
            std::lock_guard lock(state->mu);
            state->release_first_attempt = true;
            state->cv.notify_all();
        }
    } release_backend{state};

    {
        std::unique_lock lock(state->mu);
        REQUIRE(state->cv.wait_for(lock, 5000ms, [&] { return state->entered_first_attempt; }));
    }

    // While acc_1's first attempt is in flight, mark p-bad unhealthy and p-good healthy.
    auto check_res = server.send(http::verb::post, "/proxies/check", {});
    REQUIRE(check_res.result_int() == 200);
    const auto check_body = object(check_res);
    const auto &checked = check_body.at("proxies").as_array();
    REQUIRE(checked.size() == 2);
    CHECK(string_or(checked[0].as_object(), "status") == "unhealthy");
    CHECK(string_or(checked[1].as_object(), "status") == "healthy");

    // Release acc_1 so it throws 502 upstream_error -> retry_same.
    {
        std::lock_guard lock(state->mu);
        state->release_first_attempt = true;
        state->cv.notify_all();
    }

    gen_thread.join();
    REQUIRE(gen_res.result_int() == 200);
    CHECK(gen_res.body().find("served-" + acc_2) != std::string::npos);

    {
        std::lock_guard lock(state->mu);
        REQUIRE(state->served.size() == 2);
        CHECK(state->served[0] == acc_1);
        CHECK(state->served[1] == acc_2);
    }

    const auto accs = object(server.get("/accounts")).at("accounts").as_array();
    for (const auto &item : accs) {
        if (string_or(item.as_object(), "id") == acc_1) {
            CHECK(item.as_object().at("failures").as_array().empty());
            CHECK(string_or(item.as_object(), "proxy_status") == "unhealthy");
        }
    }
}

TEST_CASE("hot-reloading logging.level and logging.http_audit enforces journal filtering and HTTP audit modes",
          "[http][admin][logging]") {
    const std::string saved_console_level(console::min_level());
    struct ConsoleLevelGuard {
        std::string level;
        ~ConsoleLevelGuard() { console::set_min_level(level); }
    } console_guard{saved_console_level};

    AdminServer server;

    auto read_entries = [&](std::string_view cursor, std::string_view extra_query = {}) {
        REQUIRE(server.drain_logs());
        std::string path = "/logs?cursor=" + std::string(cursor) + "&limit=500";
        if (!extra_query.empty()) {
            path += "&";
            path += extra_query;
        }
        auto res = server.get(path);
        REQUIRE(res.result_int() == 200);
        return object(res);
    };

    // 1. Hot-reload logging.level -> warn suppresses info entries while keeping warn entries.
    {
        auto patch = server.send(http::verb::patch, "/config",
                                 {{"logging", json::object{{"level", "warn"}}}});
        REQUIRE(patch.result_int() == 200);
        CHECK(object(patch).at("applied") == true);
        CHECK(object(patch).at("restart_required") == false);
        CHECK(console::min_level() == "warn");

        const auto cursor = string_or(read_entries("0"), "next_cursor");
        REQUIRE(server.send(http::verb::post, "/config/reload", {}).result_int() == 200);
        CHECK(server.call(http::verb::get, "/api/admin/v1/status", {}, "").result_int() == 401);

        const auto page = read_entries(cursor);
        const auto &entries = page.at("entries").as_array();
        bool saw_401 = false;
        for (const auto &item : entries) {
            const auto &rec = item.as_object().at("record").as_object();
            CHECK(string_or(rec, "level") != "info");
            CHECK(string_or(rec, "level") != "debug");
            if (string_or(rec, "event") == "http_request" && rec.at("status") == 401)
                saw_401 = true;
        }
        CHECK(saw_401);
    }

    // 2. Hot-reload logging.level -> debug allows info/debug records again.
    {
        const auto cursor = string_or(read_entries("0"), "next_cursor");
        auto patch = server.send(http::verb::patch, "/config",
                                 {{"logging", json::object{{"level", "debug"}}}});
        REQUIRE(patch.result_int() == 200);
        CHECK(object(patch).at("applied") == true);
        CHECK(console::min_level() == "debug");

        const auto page = read_entries(cursor);
        bool saw_config_saved = false;
        for (const auto &item : page.at("entries").as_array()) {
            const auto &rec = item.as_object().at("record").as_object();
            if (string_or(rec, "event") == "config_saved") saw_config_saved = true;
        }
        CHECK(saw_config_saved);
    }

    // 3. Hot-reload logging.http_audit -> off suppresses even 401 and POST mutations.
    {
        auto patch = server.send(
            http::verb::patch, "/config",
            {{"logging", json::object{{"level", "info"}, {"http_audit", "off"}}}});
        REQUIRE(patch.result_int() == 200);
        CHECK(object(patch).at("applied") == true);

        const auto cursor = string_or(read_entries("0"), "next_cursor");
        CHECK(server.call(http::verb::get, "/api/admin/v1/status", {}, "").result_int() == 401);
        REQUIRE(server.send(http::verb::post, "/config/reload", {}).result_int() == 200);

        const auto page = read_entries(cursor, "events=http_request");
        CHECK(page.at("entries").as_array().empty());
    }

    // 4. Hot-reload logging.http_audit -> errors logs 401 and POST mutations, but not GET 200.
    {
        auto patch = server.send(http::verb::patch, "/config",
                                 {{"logging", json::object{{"http_audit", "errors"}}}});
        REQUIRE(patch.result_int() == 200);

        const auto cursor = string_or(read_entries("0"), "next_cursor");
        REQUIRE(server.get("/status").result_int() == 200);
        CHECK(server.call(http::verb::get, "/api/admin/v1/status", {}, "").result_int() == 401);
        REQUIRE(server.send(http::verb::post, "/config/reload", {}).result_int() == 200);

        const auto page = read_entries(cursor, "events=http_request");
        bool saw_get_200 = false;
        bool saw_get_401 = false;
        bool saw_post_reload = false;
        for (const auto &item : page.at("entries").as_array()) {
            const auto &rec = item.as_object().at("record").as_object();
            const auto method = string_or(rec, "method");
            const auto route = string_or(rec, "route");
            const auto status = rec.at("status").as_int64();
            if (method == "GET" && route == "/api/admin/v1/status" && status == 200)
                saw_get_200 = true;
            if (method == "GET" && route == "/api/admin/v1/status" && status == 401)
                saw_get_401 = true;
            if (method == "POST" && route == "/api/admin/v1/config/reload" && status == 200)
                saw_post_reload = true;
        }
        CHECK_FALSE(saw_get_200);
        CHECK(saw_get_401);
        CHECK(saw_post_reload);
    }

    // 5. Hot-reload logging.http_audit -> all logs GET 200 /status without logging /logs or /logs/sources.
    {
        auto patch = server.send(http::verb::patch, "/config",
                                 {{"logging", json::object{{"http_audit", "all"}}}});
        REQUIRE(patch.result_int() == 200);

        const auto cursor = string_or(read_entries("0"), "next_cursor");
        REQUIRE(server.get("/status").result_int() == 200);
        REQUIRE(server.get("/logs?limit=1").result_int() == 200);
        REQUIRE(server.get("/logs/sources").result_int() == 200);

        const auto page = read_entries(cursor, "events=http_request");
        bool saw_get_status_200 = false;
        bool saw_logs_route = false;
        for (const auto &item : page.at("entries").as_array()) {
            const auto &rec = item.as_object().at("record").as_object();
            const auto method = string_or(rec, "method");
            const auto route = string_or(rec, "route");
            const auto status = rec.at("status").as_int64();
            if (method == "GET" && route == "/api/admin/v1/status" && status == 200)
                saw_get_status_200 = true;
            if (route == "/api/admin/v1/logs" || route == "/api/admin/v1/logs/sources")
                saw_logs_route = true;
        }
        CHECK(saw_get_status_200);
        CHECK_FALSE(saw_logs_route);
    }
}

TEST_CASE("timed in-memory debug_logging validates payloads, updates status/diagnostics, survives error level on close, and auto-expires",
          "[http][admin][logging]") {
    const std::string saved_console_level(console::min_level());
    struct Guard {
        std::string level;
        ~Guard() {
            set_debug_logging_test_timeout_ms(0);
            console::set_min_level(level);
        }
    } guard{saved_console_level};

    AdminServer server(true, {}, [](Config &cfg) {
        cfg.logging.level = "error";
        cfg.logging.http_audit = "off";
    });

    // Initial inactive state on /status and /diagnostics.
    {
        auto st = object(server.get("/status"));
        CHECK(st.at("debug_logging_active") == false);
        CHECK(st.at("debug_logging_remaining_seconds") == 0);

        auto diag = object(server.get("/diagnostics"));
        REQUIRE(diag.contains("debug_logging"));
        const auto &dbg = diag.at("debug_logging").as_object();
        CHECK(dbg.size() == 9);
        CHECK(dbg.at("active") == false);
        CHECK(dbg.at("started_at_ms") == 0);
        CHECK(dbg.at("expires_at_ms") == 0);
        CHECK(dbg.at("duration_seconds") == 0);
        CHECK(dbg.at("remaining_seconds") == 0);
        CHECK(dbg.at("effective_level") == "error");
        CHECK(dbg.at("configured_level") == "error");
        CHECK(dbg.at("effective_http_audit") == "off");
        CHECK(dbg.at("configured_http_audit") == "off");
    }

    // Invalid payloads are rejected with 400 invalid_request.
    const std::vector<json::object> bad_payloads = {
        json::object{},
        json::object{{"enabled", "true"}},
        json::object{{"enabled", true}, {"duration_minutes", 5}, {"duration_seconds", 120}},
        json::object{{"enabled", true}, {"duration_minutes", 0}},
        json::object{{"enabled", true}, {"duration_minutes", 61}},
        json::object{{"enabled", true}, {"duration_seconds", 59}},
        json::object{{"enabled", true}, {"duration_seconds", 3601}},
        json::object{{"enabled", false}, {"duration_minutes", 5}},
        json::object{{"enabled", false}, {"duration_seconds", 120}},
        json::object{{"enabled", true}, {"duration_minutes", nullptr}},
        json::object{{"enabled", true}, {"duration_seconds", nullptr}},
        json::object{{"enabled", false}, {"duration_minutes", nullptr}},
        json::object{{"enabled", false}, {"duration_seconds", nullptr}},
        json::object{{"enabled", true}, {"unknown_key", 1}},
        json::object{{"enabled", true}, {"command", "stop"}},
    };
    for (const auto &bad : bad_payloads) {
        auto res = server.send(http::verb::post, "/diagnostics/debug-logging", bad);
        INFO(json::serialize(bad));
        CHECK(res.result_int() == 400);
        CHECK(string_or(object(res).at("error").as_object(), "reason") == "invalid_request");
    }

    // Enable with duration_minutes: 5.
    {
        auto res = server.send(http::verb::post, "/diagnostics/debug-logging",
                               {{"enabled", true}, {"duration_minutes", 5}});
        REQUIRE(res.result_int() == 200);
        const auto dbg = object(res);
        CHECK(dbg.size() == 9);
        CHECK(dbg.at("active") == true);
        CHECK(dbg.at("duration_seconds") == 300);
        CHECK(dbg.at("started_at_ms").as_int64() > 0);
        CHECK(dbg.at("expires_at_ms").as_int64() == dbg.at("started_at_ms").as_int64() + 300000);
        CHECK(dbg.at("remaining_seconds").to_number<std::uint64_t>() > 0);
        CHECK(dbg.at("remaining_seconds").to_number<std::uint64_t>() <= 300);
        CHECK(dbg.at("effective_level") == "debug");
        CHECK(dbg.at("configured_level") == "error");
        CHECK(dbg.at("effective_http_audit") == "all");
        CHECK(dbg.at("configured_http_audit") == "off");
        CHECK(console::min_level() == "debug");

        // /status, /diagnostics, and /diagnostics/export all reflect the active window.
        auto st = object(server.get("/status"));
        CHECK(st.at("debug_logging_active") == true);
        CHECK(st.at("debug_logging_remaining_seconds").to_number<std::uint64_t>() > 0);

        auto diag = object(server.get("/diagnostics"));
        CHECK(diag.at("debug_logging").as_object().at("active") == true);
        CHECK(diag.at("debug_logging").as_object().at("duration_seconds") == 300);

        auto exp = object(server.send(http::verb::post, "/diagnostics/export", {}));
        CHECK(exp.at("debug_logging").as_object().at("active") == true);
        CHECK(exp.at("config").as_object().at("logging").as_object().at("level") == "error");

        // Must never persist debug_logging into config.json on disk.
        const auto on_disk = json::parse(read_file(server.config.config_file)).as_object();
        CHECK_FALSE(on_disk.contains("debug_logging"));
        CHECK(on_disk.at("logging").as_object().at("level") == "error");
        CHECK(on_disk.at("logging").as_object().at("http_audit") == "off");

        // Because effective_http_audit is "all" and effective_level is "debug", GET /status was audited.
        REQUIRE(server.drain_logs());
        const auto http_logs =
            object(server.get("/logs?events=http_request&limit=100")).at("entries").as_array();
        bool saw_status_200 = false;
        for (const auto &item : http_logs) {
            const auto &rec = item.as_object().at("record").as_object();
            if (string_or(rec, "route") == "/api/admin/v1/status" && rec.at("status") == 200)
                saw_status_200 = true;
        }
        CHECK(saw_status_200);
    }

    // Re-enable with duration_seconds: 120.
    {
        auto res = server.send(http::verb::post, "/diagnostics/debug-logging",
                               {{"enabled", true}, {"duration_seconds", 120}});
        REQUIRE(res.result_int() == 200);
        const auto dbg = object(res);
        CHECK(dbg.at("active") == true);
        CHECK(dbg.at("duration_seconds") == 120);
        CHECK(dbg.at("expires_at_ms").as_int64() == dbg.at("started_at_ms").as_int64() + 120000);
    }

    // Manual disable must persist debug_logging_changed(active=false, reason="manual") even when configured_level == "error".
    {
        REQUIRE(server.drain_logs());
        const auto before_cursor = string_or(object(server.get("/logs?limit=500")), "next_cursor");
        auto res = server.send(http::verb::post, "/diagnostics/debug-logging", {{"enabled", false}});
        REQUIRE(res.result_int() == 200);
        const auto dbg = object(res);
        CHECK(dbg.at("active") == false);
        CHECK(dbg.at("started_at_ms") == 0);
        CHECK(dbg.at("expires_at_ms") == 0);
        CHECK(dbg.at("duration_seconds") == 0);
        CHECK(dbg.at("remaining_seconds") == 0);
        CHECK(dbg.at("effective_level") == "error");
        CHECK(dbg.at("effective_http_audit") == "off");
        CHECK(console::min_level() == "error");

        REQUIRE(server.drain_logs());
        const auto entries =
            object(server.get("/logs?cursor=" + before_cursor + "&events=debug_logging_changed&limit=50"))
                .at("entries")
                .as_array();
        bool saw_manual_close = false;
        for (const auto &item : entries) {
            const auto &rec = item.as_object().at("record").as_object();
            if (rec.at("active") == false && string_or(rec, "reason") == "manual")
                saw_manual_close = true;
        }
        CHECK(saw_manual_close);

        // Configured error/off filtering is restored.
        const auto after_cursor = string_or(object(server.get("/logs?limit=500")), "next_cursor");
        REQUIRE(server.get("/status").result_int() == 200);
        REQUIRE(server.drain_logs());
        CHECK(object(server.get("/logs?cursor=" + after_cursor + "&events=http_request&limit=50"))
                  .at("entries")
                  .as_array()
                  .empty());
    }

    // Real steady_timer expiration restores configured level/http_audit and logs reason="expired".
    {
        set_debug_logging_test_timeout_ms(120);
        REQUIRE(server.drain_logs());
        const auto before_cursor = string_or(object(server.get("/logs?limit=500")), "next_cursor");
        auto res = server.send(http::verb::post, "/diagnostics/debug-logging",
                               {{"enabled", true}, {"duration_seconds", 60}});
        REQUIRE(res.result_int() == 200);
        CHECK(object(res).at("active") == true);

        bool expired = false;
        for (const auto deadline = Clock::now() + 4s; Clock::now() < deadline;) {
            auto st = object(server.get("/status"));
            if (st.at("debug_logging_active") == false) {
                expired = true;
                break;
            }
            std::this_thread::sleep_for(20ms);
        }
        REQUIRE(expired);
        CHECK(console::min_level() == "error");

        auto diag = object(server.get("/diagnostics"));
        CHECK(diag.at("debug_logging").as_object().at("active") == false);
        CHECK(diag.at("debug_logging").as_object().at("effective_level") == "error");
        CHECK(diag.at("debug_logging").as_object().at("effective_http_audit") == "off");

        REQUIRE(server.drain_logs());
        const auto entries =
            object(server.get("/logs?cursor=" + before_cursor + "&events=debug_logging_changed&limit=50"))
                .at("entries")
                .as_array();
        bool saw_expired_close = false;
        for (const auto &item : entries) {
            const auto &rec = item.as_object().at("record").as_object();
            if (rec.at("active") == false && string_or(rec, "reason") == "expired")
                saw_expired_close = true;
        }
        CHECK(saw_expired_close);

        const auto on_disk = json::parse(read_file(server.config.config_file)).as_object();
        CHECK_FALSE(on_disk.contains("debug_logging"));
    }

    // Hot-reloading logging config while debug_logging is active: expiry must restore the NEW config,
    // and re-arming must prevent an older timer from expiring the newer window early.
    {
        set_debug_logging_test_timeout_ms(180);
        REQUIRE(server.send(http::verb::post, "/diagnostics/debug-logging",
                            {{"enabled", true}, {"duration_seconds", 60}})
                    .result_int() == 200);
        // Re-enable with a longer timeout; old 180ms timer must not close the new window.
        set_debug_logging_test_timeout_ms(1200);
        REQUIRE(server.send(http::verb::post, "/diagnostics/debug-logging",
                            {{"enabled", true}, {"duration_seconds", 120}})
                    .result_int() == 200);
        // Hot-reload logging.level from "error" to "warn" and http_audit from "off" to "errors" while active.
        REQUIRE(server.send(http::verb::patch, "/config",
                            {{"logging", json::object{{"level", "warn"}, {"http_audit", "errors"}}}})
                    .result_int() == 200);
        std::this_thread::sleep_for(260ms);
        // Old 180ms timer has passed, new 1200ms window must still be active.
        CHECK(object(server.get("/status")).at("debug_logging_active") == true);

        bool expired = false;
        for (const auto deadline = Clock::now() + 4s; Clock::now() < deadline;) {
            if (object(server.get("/status")).at("debug_logging_active") == false) {
                expired = true;
                break;
            }
            std::this_thread::sleep_for(20ms);
        }
        REQUIRE(expired);
        CHECK(console::min_level() == "warn");
        const auto diag = object(server.get("/diagnostics"));
        CHECK(diag.at("debug_logging").as_object().at("effective_level") == "warn");
        CHECK(diag.at("debug_logging").as_object().at("configured_level") == "warn");
        CHECK(diag.at("debug_logging").as_object().at("effective_http_audit") == "errors");
        CHECK(diag.at("debug_logging").as_object().at("configured_http_audit") == "errors");
    }
}
