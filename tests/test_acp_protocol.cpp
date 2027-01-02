// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/acp.hpp"
#include "ais2api/backend.hpp"
#include "ais2api/backend_router.hpp"
#include "ais2api/console.hpp"
#include "ais2api/runtime.hpp"
#include "ais2api/store.hpp"
#include "ais2api/vault.hpp"
#include <boost/asio.hpp>
#include <boost/beast.hpp>
#include <boost/beast/websocket.hpp>
#include <catch2/catch_test_macros.hpp>
#include <array>
#include <atomic>
#include <condition_variable>
#include <cstring>
#include <mutex>
#include <thread>
#include <vector>

#ifdef _WIN32
#include <windows.h>
#else
#include <sys/socket.h>
#include <sys/un.h>
#include <unistd.h>
#endif

using namespace ais2api;
namespace net = boost::asio;
namespace beast = boost::beast;
namespace http = beast::http;
namespace ws = beast::websocket;
using tcp = net::ip::tcp;
using namespace std::chrono_literals;

namespace {

class ControllableBackend final : public GenerationBackend {
  public:
    std::mutex mutex;
    std::condition_variable cv;
    bool hold_first = false;
    bool release_hold = false;
    std::atomic<int> started_count{0};
    std::atomic<int> completed_count{0};
    std::atomic<int> cancelled_count{0};
    std::atomic<int> close_count{0};
    std::atomic<int> release_idle_count{0};

    void generate(const Request &req, const Account &, const EventSink &sink,
                  std::stop_token token) override {
        const int idx = started_count.fetch_add(1);
        if (idx == 0) {
            std::unique_lock lock(mutex);
            if (hold_first) {
                while (!release_hold && !token.stop_requested())
                    cv.wait_for(lock, 10ms);
            }
        }
        if (token.stop_requested()) {
            cancelled_count.fetch_add(1);
            throw Error(499, "cancelled", "Request cancelled");
        }
        std::string text = "ok-" + std::to_string(idx);
        if (!req.model.empty()) text += "-" + req.model;
        json::object chunk{
            {"candidates",
             json::array{json::object{
                 {"content",
                  json::object{{"role", "model"},
                               {"parts", json::array{json::object{{"text", text}}}}}},
                 {"finishReason", "STOP"}}}},
            {"usageMetadata",
             json::object{{"promptTokenCount", 5},
                          {"candidatesTokenCount", 7},
                          {"totalTokenCount", 12}}}};
        sink(GenerationEvent{GenerationEvent::Kind::chunk, std::move(chunk)});
        completed_count.fetch_add(1);
    }

    json::array models(const Account &, std::stop_token = {}) override {
        return json::array{json::object{{"name", "models/gemini-2.5-flash"}}};
    }

    json::object probe(const Account &, std::stop_token = {}) override {
        return {{"ready", true}, {"email", "probe@example.com"}};
    }

    json::object probe_import(Account &account, std::stop_token = {}) override {
        if (account.auth_user == "0") {
            return {{"ready", true},
                    {"login", false},
                    {"identityAmbiguous", false},
                    {"email", "probe@example.com"}};
        }
        return {{"login", true}};
    }

    json::object diagnostics() override { return {{"synthetic", true}}; }

    bool release_idle() override {
        release_idle_count.fetch_add(1);
        return true;
    }

    void close() override { close_count.fetch_add(1); }
};

struct AcpTestServer {
    fs::path directory = fs::temp_directory_path() / ("ais2api-acp-test-" + random_hex(8));
    Config config;
    std::string admin = "synthetic-admin-" + random_hex(12);
    std::string api = "synthetic-api-" + random_hex(12);
    ControllableBackend *backend_ptr = nullptr;
    std::jthread thread;
    std::exception_ptr failure;

    explicit AcpTestServer(bool admin_http_enabled = true, std::string custom_admin_key = "__auto__") {
        net::io_context io;
        tcp::acceptor port_probe(io, {tcp::v4(), 0});
        config.port = port_probe.local_endpoint().port();
        port_probe.close();
        config.data_dir = directory / "data";
        config.config_file = directory / "config.json";
        config.api_key = api;
        config.admin_key = custom_admin_key == "__auto__" ? admin : custom_admin_key;
        config.admin_http_enabled = admin_http_enabled;
        config.configured_models = {"gemini-2.5-flash"};
        config.limits.queue_size = 8;
        config.catalogs.pricing_url.clear();
        config.catalogs.quota_url.clear();
        fs::create_directories(directory);
        atomic_write(config.config_file, json::serialize(config.to_json(true)), true);

        auto backend = std::make_unique<ControllableBackend>();
        backend_ptr = backend.get();
        thread = std::jthread([this, b = std::move(backend)]() mutable {
            try {
                serve_with_backend(config, std::move(b));
            } catch (...) {
                failure = std::current_exception();
            }
        });
        bool ready = false;
        for (const auto deadline = Clock::now() + 30s; Clock::now() < deadline;) {
            try {
                local_call(config, {{"command", "status"}});
                if (fs::is_regular_file(acp::endpoint_metadata_path(config))) {
                    ready = true;
                    break;
                }
            } catch (...) {
            }
            std::this_thread::sleep_for(20ms);
        }
        if (!ready) {
            try { local_call(config, {{"command", "stop"}}); } catch (...) {}
            if (thread.joinable()) thread.join();
            if (failure) std::rethrow_exception(failure);
            throw std::runtime_error("ACP test server failed to start");
        }
    }

    ~AcpTestServer() {
        if (backend_ptr) {
            std::lock_guard lock(backend_ptr->mutex);
            backend_ptr->release_hold = true;
            backend_ptr->cv.notify_all();
        }
        try { local_call(config, {{"command", "stop"}}); } catch (...) {}
        if (thread.joinable()) thread.join();
        std::error_code ec;
        fs::remove_all(directory, ec);
    }

    http::response<http::string_body> http_call(http::verb method, std::string path,
                                                std::string body = {}, std::string token = {}) {
        net::io_context io;
        tcp::socket socket(io);
        socket.connect({net::ip::make_address("127.0.0.1"), config.port});
        http::request<http::string_body> request(method, path, 11);
        request.set(http::field::host, "127.0.0.1:" + std::to_string(config.port));
        request.set(http::field::content_type, "application/json");
        if (!token.empty()) request.set(http::field::authorization, "Bearer " + token);
        request.body() = std::move(body);
        request.prepare_payload();
        http::write(socket, request);
        beast::flat_buffer input;
        http::response<http::string_body> response;
        http::read(socket, input, response);
        return response;
    }
};

struct DecodedFrame {
    acp::FrameHeader header;
    std::string payload;
};

class IpcClient {
  public:
    explicit IpcClient(const std::string &endpoint) {
#ifdef _WIN32
        std::wstring wide(endpoint.begin(), endpoint.end());
        for (int i = 0; i < 50; ++i) {
            handle_ = CreateFileW(wide.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                  OPEN_EXISTING, 0, nullptr);
            if (handle_ != INVALID_HANDLE_VALUE) break;
            if (GetLastError() == ERROR_PIPE_BUSY) {
                WaitNamedPipeW(wide.c_str(), 200);
                continue;
            }
            std::this_thread::sleep_for(20ms);
        }
        if (handle_ == INVALID_HANDLE_VALUE)
            throw std::runtime_error("Cannot open ACP named pipe");
#else
        fd_ = ::socket(AF_UNIX, SOCK_STREAM, 0);
        if (fd_ < 0) throw std::runtime_error("Cannot create Unix socket");
        sockaddr_un addr{};
        addr.sun_family = AF_UNIX;
        std::memcpy(addr.sun_path, endpoint.c_str(), endpoint.size() + 1);
        if (::connect(fd_, reinterpret_cast<sockaddr *>(&addr), sizeof(addr)) != 0) {
            ::close(fd_);
            fd_ = -1;
            throw std::runtime_error("Cannot connect ACP Unix socket");
        }
#endif
    }

    ~IpcClient() { close(); }

    void close() {
#ifdef _WIN32
        if (handle_ != INVALID_HANDLE_VALUE) {
            CloseHandle(handle_);
            handle_ = INVALID_HANDLE_VALUE;
        }
#else
        if (fd_ >= 0) {
            ::close(fd_);
            fd_ = -1;
        }
#endif
    }

    void write_raw(std::string_view data) {
        std::size_t off = 0;
        while (off < data.size()) {
#ifdef _WIN32
            DWORD written = 0;
            if (!WriteFile(handle_, data.data() + off, static_cast<DWORD>(data.size() - off),
                           &written, nullptr) ||
                written == 0)
                throw std::runtime_error("IPC write failed");
            off += written;
#else
            ssize_t n = ::send(fd_, data.data() + off, data.size() - off, 0);
            if (n <= 0) throw std::runtime_error("IPC write failed");
            off += static_cast<std::size_t>(n);
#endif
        }
    }

    bool read_exact(void *dst, std::size_t len) {
        auto *p = static_cast<std::uint8_t *>(dst);
        std::size_t off = 0;
        while (off < len) {
#ifdef _WIN32
            DWORD n = 0;
            if (!ReadFile(handle_, p + off, static_cast<DWORD>(len - off), &n, nullptr) || n == 0)
                return false;
            off += n;
#else
            ssize_t n = ::recv(fd_, p + off, len - off, 0);
            if (n <= 0) return false;
            off += static_cast<std::size_t>(n);
#endif
        }
        return true;
    }

    DecodedFrame read_frame() {
        std::array<std::uint8_t, acp::kHeaderBytes> hdr_bytes{};
        if (!read_exact(hdr_bytes.data(), hdr_bytes.size()))
            throw std::runtime_error("IPC closed while reading header");
        auto hdr = acp::decode_header(hdr_bytes);
        std::string payload(hdr.payload_length, '\0');
        if (hdr.payload_length > 0 && !read_exact(payload.data(), payload.size()))
            throw std::runtime_error("IPC closed while reading payload");
        return DecodedFrame{hdr, std::move(payload)};
    }

    json::object hello() {
        write_raw(acp::encode_json_frame(
            acp::FrameType::hello, 0,
            json::object{{"version", 2},
                         {"client", "ais2api-test"},
                         {"client_version", "0.2.0"},
                         {"client_nonce", random_hex(32)}}));
        auto f = read_frame();
        REQUIRE(f.header.type == acp::FrameType::hello_ack);
        REQUIRE(f.header.stream_id == 0);
        return json::parse(f.payload).as_object();
    }

    json::object rpc(std::uint32_t sid, std::string_view method, json::object params = {}) {
        write_raw(acp::encode_json_frame(
            acp::FrameType::rpc_request, sid,
            json::object{{"method", method}, {"params", std::move(params)}}));
        for (;;) {
            auto f = read_frame();
            if (f.header.type == acp::FrameType::event_push) continue;
            REQUIRE(f.header.type == acp::FrameType::rpc_response);
            REQUIRE(f.header.stream_id == sid);
            return json::parse(f.payload).as_object();
        }
    }

  private:
#ifdef _WIN32
    HANDLE handle_ = INVALID_HANDLE_VALUE;
#else
    int fd_ = -1;
#endif
};

class WsAcpClient {
  public:
    net::io_context io;
    ws::stream<tcp::socket> stream{io};

    explicit WsAcpClient(unsigned short port) {
        stream.next_layer().connect({net::ip::make_address("127.0.0.1"), port});
        stream.binary(true);
        stream.handshake("127.0.0.1:" + std::to_string(port), "/api/acp/v1");
    }

    void write_raw(std::string_view data) {
        stream.binary(true);
        stream.write(net::buffer(data.data(), data.size()));
    }

    DecodedFrame read_frame() {
        beast::flat_buffer buf;
        stream.read(buf);
        const std::string raw = beast::buffers_to_string(buf.data());
        REQUIRE(raw.size() >= acp::kHeaderBytes);
        std::array<std::uint8_t, acp::kHeaderBytes> hdr_bytes{};
        std::memcpy(hdr_bytes.data(), raw.data(), acp::kHeaderBytes);
        auto hdr = acp::decode_header(hdr_bytes);
        REQUIRE(raw.size() == acp::kHeaderBytes + hdr.payload_length);
        return DecodedFrame{hdr, raw.substr(acp::kHeaderBytes)};
    }

    json::object rpc(std::uint32_t sid, std::string_view method, json::object params = {}) {
        write_raw(acp::encode_json_frame(
            acp::FrameType::rpc_request, sid,
            json::object{{"method", method}, {"params", std::move(params)}}));
        auto f = read_frame();
        REQUIRE(f.header.type == acp::FrameType::rpc_response);
        REQUIRE(f.header.stream_id == sid);
        return json::parse(f.payload).as_object();
    }
};

json::object sample_cookies() {
    return json::object{
        {"cookies",
         json::array{json::object{{"name", "SAPISID"},
                                  {"value", "synthetic-cookie-value"},
                                  {"domain", ".google.com"},
                                  {"path", "/"}}}}};
}

} // namespace

TEST_CASE("ACP v2 binary frame header codec and HMAC-SHA256 verification", "[acp][wire]") {
    const acp::FrameHeader orig{acp::FrameType::rpc_request, 0x01020305u, 0x00001234u};
    const auto raw = acp::encode_header(orig);
    CHECK(raw[0] == 0xA2);
    CHECK(raw[1] == 0x41);
    CHECK(raw[2] == 0x02);
    CHECK(raw[3] == 0x10);
    // Little-endian stream_id 0x01020305
    CHECK(raw[4] == 0x05);
    CHECK(raw[5] == 0x03);
    CHECK(raw[6] == 0x02);
    CHECK(raw[7] == 0x01);
    // Little-endian payload_length 0x00001234
    CHECK(raw[8] == 0x34);
    CHECK(raw[9] == 0x12);
    CHECK(raw[10] == 0x00);
    CHECK(raw[11] == 0x00);

    const auto decoded = acp::decode_header(raw);
    CHECK(decoded.type == orig.type);
    CHECK(decoded.stream_id == orig.stream_id);
    CHECK(decoded.payload_length == orig.payload_length);

    // Reject oversized frame (> 8 MiB)
    auto huge = raw;
    const std::uint32_t over = acp::kMaxPayloadBytes + 1;
    huge[8] = static_cast<std::uint8_t>(over & 0xFFu);
    huge[9] = static_cast<std::uint8_t>((over >> 8) & 0xFFu);
    huge[10] = static_cast<std::uint8_t>((over >> 16) & 0xFFu);
    huge[11] = static_cast<std::uint8_t>((over >> 24) & 0xFFu);
    CHECK_THROWS_AS(acp::decode_header(huge), Error);

    // Reject bad magic / version / type
    auto bad_magic = raw;
    bad_magic[0] = 0x00;
    CHECK_THROWS_AS(acp::decode_header(bad_magic), Error);
    auto bad_ver = raw;
    bad_ver[2] = 0x01;
    CHECK_THROWS_AS(acp::decode_header(bad_ver), Error);
    auto bad_type = raw;
    bad_type[3] = 0x99;
    CHECK_THROWS_AS(acp::decode_header(bad_type), Error);

    // Deterministic HMAC-SHA256 verification
    const std::string sig = acp::compute_auth_hmac("secret-key", "srv_nonce_hex", 1764345600, "cli_nonce_hex");
    CHECK(sig.size() == 64);
    CHECK(acp::verify_auth_hmac("secret-key", "srv_nonce_hex", 1764345600, "cli_nonce_hex", sig));
    CHECK_FALSE(acp::verify_auth_hmac("wrong-key", "srv_nonce_hex", 1764345600, "cli_nonce_hex", sig));
    CHECK_FALSE(acp::verify_auth_hmac("secret-key", "srv_nonce_hex", 1764345601, "cli_nonce_hex", sig));
}

TEST_CASE("Vault v1 deterministic crypto vector and Store round-trip", "[acp][vault]") {
    const std::array<std::uint8_t, 16> salt{0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07,
                                            0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F};
    const std::array<std::uint8_t, 12> nonce{0x10, 0x11, 0x12, 0x13, 0x14, 0x15,
                                             0x16, 0x17, 0x18, 0x19, 0x1A, 0x1B};
    const std::string plaintext = "{\"version\":1,\"accounts\":[]}";
    const std::string sealed = vault::seal_bytes(plaintext, "correct-horse-battery", 100000, salt, nonce);

    REQUIRE(sealed.size() == vault::kMinVaultBytes + plaintext.size());
    CHECK(std::memcmp(sealed.data(), "AIS2VLT\x01", 8) == 0);
    // Iterations 100000 = 0x000186A0 LE -> A0 86 01 00
    CHECK(static_cast<std::uint8_t>(sealed[8]) == 0xA0);
    CHECK(static_cast<std::uint8_t>(sealed[9]) == 0x86);
    CHECK(static_cast<std::uint8_t>(sealed[10]) == 0x01);
    CHECK(static_cast<std::uint8_t>(sealed[11]) == 0x00);
    CHECK(std::memcmp(sealed.data() + 12, salt.data(), 16) == 0);
    CHECK(std::memcmp(sealed.data() + 28, nonce.data(), 12) == 0);

    CHECK(vault::open_bytes(sealed, "correct-horse-battery") == plaintext);
    CHECK_THROWS_AS(vault::open_bytes(sealed, "wrong-passphrase-123"), Error);
    CHECK_THROWS_AS(vault::seal_bytes(plaintext, "short", 100000), Error);
    CHECK_THROWS_AS(vault::seal_bytes(plaintext, "valid-passphrase", 50000), Error);

    // Tampering with AAD header (byte 8..39) must fail GCM authentication
    std::string tampered_aad = sealed;
    tampered_aad[12] ^= 0x01;
    CHECK_THROWS_AS(vault::open_bytes(tampered_aad, "correct-horse-battery"), Error);

    // Tampering with ciphertext must fail GCM authentication
    std::string tampered_ct = sealed;
    tampered_ct.back() ^= 0xFF;
    CHECK_THROWS_AS(vault::open_bytes(tampered_ct, "correct-horse-battery"), Error);

    // Full Store export -> import round-trip preserving custom seed & firefox_identity
    const fs::path src_dir = fs::temp_directory_path() / ("ais2api-vault-src-" + random_hex(8));
    const fs::path dst_dir = fs::temp_directory_path() / ("ais2api-vault-dst-" + random_hex(8));
    struct Cleanup {
        fs::path a, b;
        ~Cleanup() {
            std::error_code ec;
            fs::remove_all(a, ec);
            fs::remove_all(b, ec);
        }
    } cleanup{src_dir, dst_dir};

    Config src_cfg;
    src_cfg.data_dir = src_dir;
    Store src_store(src_dir);
    Account acc;
    acc.id = "acc_vault_test_1";
    acc.name = "Vault Test";
    acc.email = "vault@example.com";
    acc.auth_user = "0";
    acc.storage_state = sample_cookies();
    src_store.put_account(acc);
    auto regenerated = src_store.regenerate_fingerprint(acc.id);
    src_store.set_fingerprint_region(acc.id, std::string("Asia/Tokyo"), std::string("en-US"));
    src_store.set_backend(acc.id, "camoufox");
    src_store.set_benefit_tier(acc.id, "pro");
    json::object ff_id{{"seed", regenerated.seed}, {"os", "win"}, {"ua", "Firefox/158.0"}};
    src_store.save_firefox_identity(acc.id, ff_id);
    src_store.save_models(acc.id, json::array{json::object{{"name", "models/gemini-2.5-flash"}}});

    vault::ExportOptions opts;
    opts.iterations = 100000;
    opts.include_models = true;
    auto exported = vault::export_store(src_store, src_cfg, "vault-pass-2026", opts);
    CHECK(exported.accounts_exported == 1);
    CHECK(exported.sha256_hex == sha256(exported.bytes));

    Config dst_cfg;
    dst_cfg.data_dir = dst_dir;
    Store dst_store(dst_dir);
    auto imported = vault::import_store(dst_store, dst_cfg, exported.bytes, "vault-pass-2026");
    CHECK(imported.at("imported") == 1);
    auto restored_fp = dst_store.fingerprint(acc.id);
    CHECK(restored_fp.seed == regenerated.seed);
    CHECK(restored_fp.timezone == "Asia/Tokyo");
    CHECK(restored_fp.locale == "en-US");
    CHECK(restored_fp.backend == "camoufox");
    CHECK(dst_store.benefit_tier(acc.id) == "pro");
    auto restored_ff = dst_store.firefox_identity(acc.id);
    REQUIRE(restored_ff.has_value());
    CHECK(restored_ff->at("ua") == "Firefox/158.0");
    CHECK(dst_store.model_catalog().models.size() == 1);
}

TEST_CASE("ACP v2 IPC fragmentation, zero-HTTP-admin lockout guard, and Android routing", "[acp][ipc]") {
    if (spidermonkey_available()) {
        CHECK(default_firefox_backend("android-arm64") == "spidermonkey");
    }

    AcpTestServer server(true);

    // Endpoint metadata file exists and matches deterministic local address
    const auto meta_path = acp::endpoint_metadata_path(server.config);
    REQUIRE(fs::is_regular_file(meta_path));
    const auto meta = json::parse(read_file(meta_path)).as_object();
    CHECK(meta.at("version") == 2);
    CHECK(std::string(meta.at("endpoint").as_string()) == acp::local_endpoint_address(server.config));

    IpcClient ipc(std::string(meta.at("endpoint").as_string()));

    // Test half-packet (1-byte fragmented write) + coalesced (2 frames in 1 write)
    const std::string hello_frame = acp::encode_json_frame(
        acp::FrameType::hello, 0,
        json::object{{"version", 2},
                     {"client", "ais2api-test"},
                     {"client_version", "0.2.0"},
                     {"client_nonce", random_hex(32)}});
    for (char ch : hello_frame) ipc.write_raw(std::string_view(&ch, 1));
    auto hello_ack = ipc.read_frame();
    REQUIRE(hello_ack.header.type == acp::FrameType::hello_ack);
    const auto ack_obj = json::parse(hello_ack.payload).as_object();
    CHECK(ack_obj.at("transport") == "ipc");
    CHECK(ack_obj.at("auth_required") == false);
    CHECK(ack_obj.at("authenticated") == true);
    CHECK(ack_obj.at("local_owner") == true);

    // Coalesce Ping + domain.status in a single write
    const std::string coalesced =
        acp::encode_frame(acp::FrameType::ping, 0, "hello-ping") +
        acp::encode_json_frame(acp::FrameType::rpc_request, 1,
                               json::object{{"method", "domain.status"}, {"params", json::object{}}});
    ipc.write_raw(coalesced);
    auto pong = ipc.read_frame();
    CHECK(pong.header.type == acp::FrameType::pong);
    CHECK(pong.payload == "hello-ping");
    auto status_frame = ipc.read_frame();
    CHECK(status_frame.header.type == acp::FrameType::rpc_response);
    CHECK(status_frame.header.stream_id == 1);
    const auto status_json = json::parse(status_frame.payload).as_object();
    CHECK(status_json.at("ok") == true);
    CHECK(status_json.at("data").as_object().at("running") == true);

    // Remote HTTP PATCH disabling admin_http_enabled without confirm_remote_lockout -> 409
    auto lockout_res = server.http_call(http::verb::patch, "/api/admin/v1/config",
                                        json::serialize(json::object{{"admin_http_enabled", false}}),
                                        server.admin);
    CHECK(lockout_res.result_int() == 409);
    CHECK(json::parse(lockout_res.body()).as_object().at("error").as_object().at("reason") ==
          "remote_admin_lockout");

    // Local IPC disables admin_http_enabled without confirmation (hot-reload, no restart!)
    auto disable_res = ipc.rpc(3, "domain.config.patch",
                               json::object{{"patch", json::object{{"admin_http_enabled", false}}}});
    CHECK(disable_res.at("ok") == true);
    CHECK(disable_res.at("data").as_object().at("applied") == true);
    CHECK(disable_res.at("data").as_object().at("restart_required") == false);

    // Verify HTTP WebUI (404), /api/admin/v1/* (403 admin_http_disabled), /api/acp/v1 (403)
    CHECK(server.http_call(http::verb::get, "/").result_int() == 404);
    auto adm_blocked = server.http_call(http::verb::get, "/api/admin/v1/status", {}, server.admin);
    CHECK(adm_blocked.result_int() == 403);
    CHECK(json::parse(adm_blocked.body()).as_object().at("error").as_object().at("reason") ==
          "admin_http_disabled");
    auto ws_blocked = server.http_call(http::verb::get, "/api/acp/v1");
    CHECK(ws_blocked.result_int() == 403);
    // /health stays open
    CHECK(server.http_call(http::verb::get, "/health").result_int() == 200);
    // Local IPC still has full access even with admin_http_enabled=false and admin_key=""
    auto clear_key = ipc.rpc(5, "domain.config.patch",
                             json::object{{"patch", json::object{{"admin_key", ""}}}});
    CHECK(clear_key.at("ok") == true);
    auto still_ok = ipc.rpc(7, "domain.version");
    CHECK(still_ok.at("ok") == true);

    // Oversized frame on a separate IPC client causes immediate disconnect
    IpcClient bad_client(std::string(meta.at("endpoint").as_string()));
    std::array<std::uint8_t, 12> bad_hdr{0xA2, 0x41, 0x02, 0x10, 1, 0, 0, 0, 0x01, 0x00, 0x80, 0x00};
    bad_client.write_raw(std::string_view(reinterpret_cast<const char *>(bad_hdr.data()), 12));
    std::uint8_t dummy = 0;
    CHECK_FALSE(bad_client.read_exact(&dummy, 1));
}

TEST_CASE("ACP v2 remote WebSocket HMAC handshake, replay defense, and default password policy",
          "[acp][ws]") {
    AcpTestServer server(true, std::string(default_admin_key));

    // 1. Bad HMAC rejected
    {
        WsAcpClient client(server.config.port);
        const std::string cnonce = random_hex(32);
        client.write_raw(acp::encode_json_frame(
            acp::FrameType::hello, 0,
            json::object{{"version", 2}, {"client", "test"}, {"client_nonce", cnonce}}));
        auto hack = client.read_frame();
        REQUIRE(hack.header.type == acp::FrameType::hello_ack);
        const auto hobj = json::parse(hack.payload).as_object();
        CHECK(hobj.at("transport") == "ws");
        CHECK(hobj.at("auth_required") == true);

        client.write_raw(acp::encode_json_frame(
            acp::FrameType::auth, 0, json::object{{"hmac", std::string(64, '0')}}));
        auto aack = client.read_frame();
        REQUIRE(aack.header.type == acp::FrameType::auth_ack);
        const auto aobj = json::parse(aack.payload).as_object();
        CHECK(aobj.at("ok") == false);
        CHECK(aobj.at("error").as_object().at("code") == "acp_auth_failed");
    }

    // 2. Valid HMAC with default password "admin" -> restricted until auth.change_password
    {
        WsAcpClient client(server.config.port);
        const std::string cnonce = random_hex(32);
        client.write_raw(acp::encode_json_frame(
            acp::FrameType::hello, 0,
            json::object{{"version", 2}, {"client", "test"}, {"client_nonce", cnonce}}));
        auto hack = client.read_frame();
        const auto hobj = json::parse(hack.payload).as_object();
        const std::string snonce(hobj.at("server_nonce").as_string());
        const std::int64_t stime = hobj.at("server_time").as_int64();
        const std::string hmac = acp::compute_auth_hmac("admin", snonce, stime, cnonce);

        client.write_raw(acp::encode_json_frame(acp::FrameType::auth, 0, json::object{{"hmac", hmac}}));
        auto aack = client.read_frame();
        REQUIRE(aack.header.type == acp::FrameType::auth_ack);
        const auto aobj = json::parse(aack.payload).as_object();
        CHECK(aobj.at("ok") == true);
        CHECK(aobj.at("authenticated") == true);
        CHECK(aobj.at("password_change_required") == true);

        // domain.version allowed, domain.status blocked until password changed
        CHECK(client.rpc(1, "domain.version").at("ok") == true);
        auto blocked = client.rpc(3, "domain.status");
        CHECK(blocked.at("ok") == false);
        CHECK(blocked.at("error").as_object().at("code") == "admin_password_change_required");

        // Change password and verify domain.status now works
        auto changed = client.rpc(5, "auth.change_password",
                                  json::object{{"password", "new-strong-password-123"}});
        CHECK(changed.at("ok") == true);
        CHECK(client.rpc(7, "domain.status").at("ok") == true);

        // Remote WSS lockout guard returns 409 without confirm_remote_lockout
        auto lockout = client.rpc(9, "domain.config.patch",
                                  json::object{{"patch", json::object{{"admin_http_enabled", false}}}});
        CHECK(lockout.at("ok") == false);
        CHECK(lockout.at("error").as_object().at("code") == "remote_admin_lockout");

        // Duplicate Auth frame on same connection is rejected (replay defense)
        client.write_raw(acp::encode_json_frame(acp::FrameType::auth, 0, json::object{{"hmac", hmac}}));
        auto replay = client.read_frame();
        CHECK(replay.header.type == acp::FrameType::auth_ack);
        CHECK(json::parse(replay.payload).as_object().at("ok") == false);
    }
}

TEST_CASE("ACP v2 queue cancel isolation, events, logs.tail, vault streaming, and browser.recycle",
          "[acp][queue][stream]") {
    AcpTestServer server(true);
    const auto meta = json::parse(read_file(acp::endpoint_metadata_path(server.config))).as_object();
    IpcClient ipc(std::string(meta.at("endpoint").as_string()));
    (void)ipc.hello();

    // Seed one account via ACP domain.accounts.import
    auto imp = ipc.rpc(1, "domain.accounts.import",
                       json::object{{"input", sample_cookies()}, {"name", "QueueAcc"}});
    REQUIRE(imp.at("ok") == true);
    CHECK(imp.at("data").as_object().at("imported") == 1);

    // Subscribe to request.live events
    auto sub = ipc.rpc(3, "events.subscribe",
                       json::object{{"topics", json::array{"request.live", "account.state"}}});
    REQUIRE(sub.at("ok") == true);

    // Hold first generation request so a second & third enter the queue
    {
        std::lock_guard lock(server.backend_ptr->mutex);
        server.backend_ptr->hold_first = true;
    }

    const std::string gen_body = json::serialize(json::object{
        {"model", "gemini-2.5-flash"},
        {"messages", json::array{json::object{{"role", "user"}, {"content", "hi"}}}}});

    std::atomic<int> status1{0}, status2{0}, status3{0};
    std::jthread req1([&] {
        try {
            status1 = server.http_call(http::verb::post, "/v1/chat/completions", gen_body, server.api)
                          .result_int();
        } catch (...) {
            status1 = -1;
        }
    });
    // Wait until req1 is active on backend
    for (int i = 0; i < 200 && server.backend_ptr->started_count.load() == 0; ++i)
        std::this_thread::sleep_for(10ms);
    REQUIRE(server.backend_ptr->started_count.load() == 1);

    // Enqueue req2 and req3 while req1 is active
    std::jthread req2([&] {
        try {
            status2 = server.http_call(http::verb::post, "/v1/chat/completions", gen_body, server.api)
                          .result_int();
        } catch (...) {
            status2 = -1;
        }
    });
    std::jthread req3([&] {
        try {
            status3 = server.http_call(http::verb::post, "/v1/chat/completions", gen_body, server.api)
                          .result_int();
        } catch (...) {
            status3 = -1;
        }
    });

    // Poll queue.snapshot until 1 active and 2 queued
    json::object snap;
    for (int i = 0; i < 200; ++i) {
        auto r = ipc.rpc(5 + static_cast<std::uint32_t>(i * 2), "queue.snapshot");
        REQUIRE(r.at("ok") == true);
        snap = r.at("data").as_object();
        if (!snap.at("active").is_null() && snap.at("queued").as_array().size() == 2) break;
        std::this_thread::sleep_for(15ms);
    }
    REQUIRE(!snap.at("active").is_null());
    REQUIRE(snap.at("queued").as_array().size() == 2);

    // browser.recycle with force=false reports busy=true while active
    auto busy_recycle = ipc.rpc(501, "browser.recycle", json::object{{"force", false}});
    CHECK(busy_recycle.at("ok") == true);
    CHECK(busy_recycle.at("data").as_object().at("busy") == true);
    CHECK(busy_recycle.at("data").as_object().at("recycled") == false);

    // Surgically cancel ONLY the first queued request; req1 and the other queued request must finish!
    const std::string victim_id(
        snap.at("queued").as_array()[0].as_object().at("request_id").as_string());
    auto cancel_res = ipc.rpc(503, "queue.cancel", json::object{{"request_id", victim_id}});
    CHECK(cancel_res.at("ok") == true);
    CHECK(cancel_res.at("data").as_object().at("cancelled") == true);
    CHECK(cancel_res.at("data").as_object().at("state") == "queued");

    // Release req1 so active + surviving queued request both complete with 200
    {
        std::lock_guard lock(server.backend_ptr->mutex);
        server.backend_ptr->release_hold = true;
        server.backend_ptr->cv.notify_all();
    }
    req1.join();
    req2.join();
    req3.join();
    CHECK(status1.load() == 200);
    const int ok_queued = (status2.load() == 200 ? 1 : 0) + (status3.load() == 200 ? 1 : 0);
    CHECK(ok_queued == 1);
    CHECK(server.backend_ptr->completed_count.load() == 2);

    // browser.recycle when idle succeeds
    auto idle_recycle = ipc.rpc(505, "browser.recycle", json::object{{"force", false}});
    CHECK(idle_recycle.at("ok") == true);
    CHECK(idle_recycle.at("data").as_object().at("busy") == false);
    CHECK(idle_recycle.at("data").as_object().at("recycled") == true);
    CHECK(server.backend_ptr->release_idle_count.load() >= 1);

    // logs.tail streaming + CancelStream
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 507,
        json::object{{"method", "logs.tail"},
                     {"params", json::object{{"cursor", "0"}, {"limit", 50}}}}));
    bool got_log_chunk = false;
    bool got_live_event = false;
    for (int i = 0; i < 40 && !got_log_chunk; ++i) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::event_push) {
            got_live_event = true;
            continue;
        }
        if (f.header.type == acp::FrameType::stream_chunk && f.header.stream_id == 507) {
            got_log_chunk = true;
            break;
        }
    }
    CHECK(got_log_chunk);
    (void)got_live_event;

    ipc.write_raw(acp::encode_frame(acp::FrameType::cancel_stream, 507, "{}"));
    bool tail_cancelled = false;
    for (int i = 0; i < 40; ++i) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 507) {
            auto obj = json::parse(f.payload).as_object();
            CHECK(obj.at("ok") == true);
            CHECK(obj.at("data").as_object().at("cancelled") == true);
            tail_cancelled = true;
            break;
        }
    }
    CHECK(tail_cancelled);

    // vault.export streaming binary chunks + sha256 verification + vault.import
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 509,
        json::object{{"method", "vault.export"},
                     {"params",
                      json::object{{"passphrase", "stream-vault-pass"},
                                   {"iterations", 100000},
                                   {"inline", false}}}}));
    std::string streamed_vault;
    json::object export_summary;
    for (;;) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::event_push) continue;
        if (f.header.type == acp::FrameType::stream_chunk && f.header.stream_id == 509) {
            streamed_vault.append(f.payload);
            continue;
        }
        if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 509) {
            export_summary = json::parse(f.payload).as_object();
            break;
        }
    }
    REQUIRE(export_summary.at("ok") == true);
    const auto &edata = export_summary.at("data").as_object();
    CHECK(edata.at("accounts_exported") == 1);
    CHECK(edata.at("total_bytes") == streamed_vault.size());
    CHECK(std::string(edata.at("sha256").as_string()) == sha256(streamed_vault));

    // Re-import the streamed vault via vault.import
    auto reimport = ipc.rpc(511, "vault.import",
                            json::object{{"passphrase", "stream-vault-pass"},
                                         {"vault_base64", vault::base64_encode(streamed_vault)}});
    CHECK(reimport.at("ok") == true);
    CHECK(reimport.at("data").as_object().at("imported") == 1);

    // Usage query aliases (from_ms, to_ms, cursor) for C# Ais2Api.Acp interop
    auto usage_sum = ipc.rpc(513, "domain.usage.summary",
                             json::object{{"from_ms", 0}, {"to_ms", 9999999999999LL}});
    CHECK(usage_sum.at("ok") == true);
    auto usage_sum_bad = ipc.rpc(515, "domain.usage.summary", json::object{{"cursor", 10}});
    CHECK(usage_sum_bad.at("ok") == false);
    CHECK(usage_sum_bad.at("error").as_object().at("code") == "invalid_request_query");
    auto usage_reqs = ipc.rpc(517, "domain.usage.requests",
                              json::object{{"from_ms", 0},
                                           {"to_ms", 9999999999999LL},
                                           {"cursor", 0},
                                           {"limit", 25}});
    CHECK(usage_reqs.at("ok") == true);
    CHECK(usage_reqs.at("data").as_object().contains("records"));
    auto usage_series = ipc.rpc(521, "domain.usage.timeseries",
                                json::object{{"from_ms", 1},
                                             {"to_ms", 86'400'000LL},
                                             {"bucket_seconds", 1800}});
    REQUIRE(usage_series.at("ok") == true);
    CHECK(usage_series.at("data").as_object().at("bucket_seconds") == 1800);
    CHECK(usage_series.at("data").as_object().at("buckets").as_array().empty());
    auto usage_series_bad = ipc.rpc(523, "domain.usage.timeseries",
                                    json::object{{"from_ms", 1}, {"to_ms", 86'400'000LL}, {"cursor", 10}});
    CHECK(usage_series_bad.at("ok") == false);
    CHECK(usage_series_bad.at("error").as_object().at("code") == "invalid_request_query");

    // Sanitized runtime summary in domain.diagnostics.summary (no filesystem paths)
    auto diag_sum = ipc.rpc(519, "domain.diagnostics.summary");
    REQUIRE(diag_sum.at("ok") == true);
    const auto &diag_data = diag_sum.at("data").as_object();
    REQUIRE(diag_data.contains("runtime"));
    const auto &rt = diag_data.at("runtime").as_object();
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

    // P2 ACP logs: kind on sources, tail/filter/tail_bytes on domain.logs.read, and filtered logs.tail push.
    atomic_write(server.config.data_dir / "service.log", "first\nsecond\nthird\n", true);
    auto src_resp = ipc.rpc(525, "domain.logs.sources");
    REQUIRE(src_resp.at("ok") == true);
    bool found_service_kind = false;
    for (const auto &s : src_resp.at("data").as_object().at("sources").as_array())
        if (string_or(s.as_object(), "id") == "service")
            found_service_kind = string_or(s.as_object(), "kind") == "service";
    CHECK(found_service_kind);

    auto raw_tail_resp = ipc.rpc(527, "domain.logs.read",
                                 json::object{{"source", "service"}, {"tail_bytes", 8}});
    REQUIRE(raw_tail_resp.at("ok") == true);
    CHECK(bool_or(raw_tail_resp.at("data").as_object(), "truncated_head"));
    CHECK(string_or(raw_tail_resp.at("data").as_object(), "data") == "dGhpcmQK"); // "third\n"

    auto bad_combo = ipc.rpc(529, "domain.logs.read",
                             json::object{{"tail", 10}, {"cursor", "0"}});
    CHECK(bad_combo.at("ok") == false);
    CHECK(bad_combo.at("error").as_object().at("code") == "invalid_cursor");

    auto tail_read = ipc.rpc(531, "domain.logs.read",
                             json::object{{"tail", 20}, {"min_level", "info"}});
    REQUIRE(tail_read.at("ok") == true);
    CHECK(tail_read.at("data").as_object().contains("oldest_cursor"));
    CHECK_FALSE(bool_or(tail_read.at("data").as_object(), "has_more"));

    // Filtered logs.tail with tail + events woken immediately by journal push.
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 533,
        json::object{{"method", "logs.tail"},
                     {"params", json::object{{"tail", 10}, {"events", "config_saved"}}}}));
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 535,
        json::object{{"method", "domain.config.patch"},
                     {"params", json::object{{"patch", json::object{{"limits", json::object{{"queue_size", 9}}}}}}}}));
    bool got_patch_ok = false;
    bool got_filtered_push = false;
    for (int i = 0; i < 60 && !(got_patch_ok && got_filtered_push); ++i) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 535) {
            auto resp = json::parse(f.payload).as_object();
            got_patch_ok = resp.at("ok") == true;
        } else if (f.header.type == acp::FrameType::stream_chunk && f.header.stream_id == 533) {
            auto chunk = json::parse(f.payload).as_object();
            for (const auto &entry : chunk.at("entries").as_array())
                if (string_or(entry.as_object().at("record").as_object(), "event") == "config_saved")
                    got_filtered_push = true;
        }
    }
    CHECK(got_patch_ok);
    CHECK(got_filtered_push);
    ipc.write_raw(acp::encode_frame(acp::FrameType::cancel_stream, 533, "{}"));
    bool filtered_cancelled = false;
    for (int i = 0; i < 40; ++i) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 533) {
            filtered_cancelled = true;
            break;
        }
    }
    CHECK(filtered_cancelled);
}

TEST_CASE("ACP probe_import retains job, handles queue_full cleanly, and config.reload does not deadlock",
          "[acp][cookie_import][config]") {
    AcpTestServer server(true);
    IpcClient ipc(acp::local_endpoint_address(server.config));
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::hello, 0,
        json::object{{"version", 2},
                     {"client_name", "probe-test"},
                     {"client_version", "1.0.0"},
                     {"client_nonce", random_hex(32)}}));
    REQUIRE(ipc.read_frame().header.type == acp::FrameType::hello_ack);

    // 1. Subscribe to config.changed and trigger config.reload (must not deadlock on config_mutex_).
    auto sub = ipc.rpc(1, "events.subscribe", json::object{{"topics", json::array{"config.changed"}}});
    REQUIRE(sub.at("ok") == true);
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 3,
        json::object{{"method", "domain.config.reload"}, {"params", json::object{}}}));
    bool got_reload_ok = false;
    bool got_config_event = false;
    for (int i = 0; i < 20 && !(got_reload_ok && got_config_event); ++i) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 3) {
            got_reload_ok = json::parse(f.payload).as_object().at("ok") == true;
        } else if (f.header.type == acp::FrameType::event_push) {
            auto ev = json::parse(f.payload).as_object();
            if (string_or(ev, "topic") == "config.changed") got_config_event = true;
        }
    }
    CHECK(got_reload_ok);
    CHECK(got_config_event);

    auto rpc_skip_events = [&](std::uint32_t sid, std::string_view method, json::object params = {}) {
        ipc.write_raw(acp::encode_json_frame(
            acp::FrameType::rpc_request, sid,
            json::object{{"method", method}, {"params", std::move(params)}}));
        for (int i = 0; i < 40; ++i) {
            auto f = ipc.read_frame();
            if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == sid)
                return json::parse(f.payload).as_object();
        }
        FAIL("Timed out waiting for RPC response");
        return json::object{};
    };

    // 2. domain.accounts.probe_import must complete even though acp_host discards shared_ptr return.
    json::object probe_resp = rpc_skip_events(5, "domain.accounts.probe_import", sample_cookies());
    REQUIRE(probe_resp.contains("ok"));
    CHECK(probe_resp.at("ok") == true);
    CHECK(probe_resp.at("data").as_object().at("imported_count") == 1);

    // 3. Fill queue (queue_size=1) and call domain.accounts.probe_import -> 429 queue_full without bad_function_call.
    auto shrink = rpc_skip_events(
        7, "domain.config.patch",
        json::object{{"patch", json::object{{"limits", json::object{{"queue_size", 1}}}}}});
    REQUIRE(shrink.at("ok") == true);

    {
        std::lock_guard lock(server.backend_ptr->mutex);
        server.backend_ptr->hold_first = true;
    }
    const std::string gen_body = json::serialize(json::object{
        {"model", "gemini-2.5-flash"},
        {"messages", json::array{json::object{{"role", "user"}, {"content", "hold"}}}}});
    std::jthread req1([&] {
        try { (void)server.http_call(http::verb::post, "/v1/chat/completions", gen_body, server.api); }
        catch (...) {}
    });
    for (const auto deadline = Clock::now() + 5s; Clock::now() < deadline;) {
        if (server.backend_ptr->started_count.load() >= 1) break;
        std::this_thread::sleep_for(10ms);
    }
    std::jthread req2([&] {
        try { (void)server.http_call(http::verb::post, "/v1/chat/completions", gen_body, server.api); }
        catch (...) {}
    });
    std::uint32_t snap_sid = 9;
    for (const auto deadline = Clock::now() + 5s; Clock::now() < deadline;) {
        auto q = server.http_call(http::verb::get, "/api/admin/v1/status", "", server.admin);
        if (q.result_int() == 200) {
            auto snap = rpc_skip_events(snap_sid, "queue.snapshot");
            snap_sid += 2;
            if (snap.at("ok") == true && !snap.at("data").as_object().at("queued").as_array().empty()) break;
        }
        std::this_thread::sleep_for(15ms);
    }

    json::object full_resp = rpc_skip_events(snap_sid, "domain.accounts.probe_import", sample_cookies());
    REQUIRE(full_resp.contains("ok"));
    CHECK(full_resp.at("ok") == false);
    CHECK(string_or(full_resp.at("error").as_object(), "code") == "queue_full");

    {
        std::lock_guard lock(server.backend_ptr->mutex);
        server.backend_ptr->release_hold = true;
    }
    server.backend_ptr->cv.notify_all();
    req1.join();
    req2.join();
}

TEST_CASE("ACP WS default password blocks reverse-proxy headers and non-self Host", "[acp][ws][security]") {
    AcpTestServer server(true, "admin");

    auto raw_upgrade = [&](std::string host_header,
                           std::vector<std::pair<std::string, std::string>> extra_headers) {
        net::io_context io;
        tcp::socket sock(io);
        sock.connect({net::ip::make_address("127.0.0.1"), server.config.port});
        http::request<http::string_body> req(http::verb::get, "/api/acp/v1", 11);
        req.set(http::field::host, host_header);
        req.set(http::field::upgrade, "websocket");
        req.set(http::field::connection, "Upgrade");
        req.set(http::field::sec_websocket_version, "13");
        req.set(http::field::sec_websocket_key, "dGhlIHNhbXBsZSBub25jZQ==");
        for (const auto &[k, v] : extra_headers) req.set(k, v);
        http::write(sock, req);
        beast::flat_buffer buf;
        http::response<http::string_body> res;
        http::read(sock, buf, res);
        return res;
    };

    const std::string self_host = "127.0.0.1:" + std::to_string(server.config.port);
    auto xff = raw_upgrade(self_host, {{"X-Forwarded-For", "203.0.113.5"}});
    CHECK(xff.result_int() == 403);
    CHECK(xff.body().find("admin_default_password_remote") != std::string::npos);

    auto fwd = raw_upgrade(self_host, {{"Forwarded", "for=203.0.113.5"}});
    CHECK(fwd.result_int() == 403);
    CHECK(fwd.body().find("admin_default_password_remote") != std::string::npos);

    auto xri = raw_upgrade(self_host, {{"X-Real-IP", "203.0.113.5"}});
    CHECK(xri.result_int() == 403);
    CHECK(xri.body().find("admin_default_password_remote") != std::string::npos);

    auto bad_host = raw_upgrade("evil.example.com", {});
    CHECK(bad_host.result_int() == 403);
    CHECK(bad_host.body().find("admin_default_password_remote") != std::string::npos);

    // Direct local upgrade without forwarding headers succeeds with default password.
    WsAcpClient ws_client(server.config.port);
    const std::string cnonce = random_hex(32);
    ws_client.write_raw(acp::encode_json_frame(
        acp::FrameType::hello, 0,
        json::object{{"version", 2}, {"client_name", "direct"}, {"client_version", "1.0"}, {"client_nonce", cnonce}}));
    auto hack = ws_client.read_frame();
    REQUIRE(hack.header.type == acp::FrameType::hello_ack);
    const auto hobj = json::parse(hack.payload).as_object();
    const auto hmac = acp::compute_auth_hmac("admin", string_or(hobj, "server_nonce"),
                                             hobj.at("server_time").as_int64(), cnonce);
    ws_client.write_raw(acp::encode_json_frame(acp::FrameType::auth, 0, json::object{{"hmac", hmac}}));
    auto aack = ws_client.read_frame();
    REQUIRE(aack.header.type == acp::FrameType::auth_ack);
    const auto aobj = json::parse(aack.payload).as_object();
    CHECK(aobj.at("ok") == true);
    CHECK(aobj.at("password_change_required") == true);
}

TEST_CASE("ACP WS password change and admin_http_enabled disablement revoke remote sessions live",
          "[acp][ws][security]") {
    AcpTestServer server(true);

    auto auth_ws = [&](WsAcpClient &client, std::string_view key) {
        const std::string cnonce = random_hex(32);
        client.write_raw(acp::encode_json_frame(
            acp::FrameType::hello, 0,
            json::object{{"version", 2}, {"client_name", "ws"}, {"client_version", "1.0"}, {"client_nonce", cnonce}}));
        auto hack = client.read_frame();
        REQUIRE(hack.header.type == acp::FrameType::hello_ack);
        const auto hobj = json::parse(hack.payload).as_object();
        const auto hmac = acp::compute_auth_hmac(key, string_or(hobj, "server_nonce"),
                                                 hobj.at("server_time").as_int64(), cnonce);
        client.write_raw(acp::encode_json_frame(acp::FrameType::auth, 0, json::object{{"hmac", hmac}}));
        auto aack = client.read_frame();
        REQUIRE(aack.header.type == acp::FrameType::auth_ack);
        REQUIRE(json::parse(aack.payload).as_object().at("ok") == true);
    };

    WsAcpClient ws_a(server.config.port);
    WsAcpClient ws_b(server.config.port);
    auth_ws(ws_a, server.admin);
    auth_ws(ws_b, server.admin);

    IpcClient ipc(acp::local_endpoint_address(server.config));
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::hello, 0,
        json::object{{"version", 2}, {"client_name", "ipc"}, {"client_version", "1.0"}, {"client_nonce", random_hex(32)}}));
    REQUIRE(ipc.read_frame().header.type == acp::FrameType::hello_ack);

    // 1. Session A changes password -> A stays alive, IPC stays alive, B is revoked & closed.
    const std::string next_pw = "RotatedAdminPass-2026-" + random_hex(6);
    auto chpw = ws_a.rpc(1, "auth.change_password", json::object{{"password", next_pw}});
    REQUIRE(chpw.at("ok") == true);

    // Wait briefly for async publish_event("config.changed") to run on server io_context.
    bool b_closed = false;
    try {
        (void)ws_b.read_frame();
    } catch (...) {
        b_closed = true;
    }
    CHECK(b_closed);
    CHECK(ws_a.rpc(3, "domain.status").at("ok") == true);
    CHECK(ipc.rpc(1, "domain.status").at("ok") == true);

    // 2. Session A disables admin_http_enabled with confirm_remote_lockout: true ->
    // A receives its RpcResponse FIRST, then is disconnected, while IPC stays alive.
    auto lockout = ws_a.rpc(5, "domain.config.patch",
                            json::object{{"patch", json::object{{"admin_http_enabled", false}}},
                                         {"confirm_remote_lockout", true}});
    REQUIRE(lockout.at("ok") == true);

    bool a_closed = false;
    try {
        (void)ws_a.read_frame();
    } catch (...) {
        a_closed = true;
    }
    CHECK(a_closed);
    CHECK(ipc.rpc(3, "domain.status").at("ok") == true);
}

TEST_CASE("ACP WS rejects pre-auth ping, enforces auth deadline, isolates invalid HMAC nonces, and caps slow consumers",
          "[acp][ws][security]") {
    fs::path dir = fs::temp_directory_path() / ("ais2api-acp-dos-" + random_hex(8));
    fs::create_directories(dir);
    struct Cleanup {
        fs::path p;
        ~Cleanup() { std::error_code ec; fs::remove_all(p, ec); }
    } cleanup{dir};

    Config cfg;
    cfg.data_dir = dir / "data";
    cfg.config_file = dir / "config.json";
    cfg.admin_key = "dos-test-admin-" + random_hex(12);
    cfg.admin_http_enabled = true;
    Store store(cfg.data_dir);
    logs::Journal journal(cfg.data_dir);

    std::atomic<int> slow_closed_logs{0};
    acp::Host host;
    host.config = [&] { return cfg; };
    host.stopping = [] { return false; };
    host.stop_service = [] {};
    host.control = [](const json::object &) { return json::object{{"running", true}}; };
    host.model_catalog = [] { return json::object{{"models", json::array{}}}; };
    host.store = [&]() -> Store & { return store; };
    host.journal = [&]() -> logs::Journal & { return journal; };
    host.pricing_status = [] { return json::object{}; };
    host.pricing_refresh = [] { return json::object{}; };
    host.quotas_status = [] { return json::object{}; };
    host.quotas_refresh = [] { return json::object{}; };
    host.queue_snapshot = [] { return json::object{{"active", nullptr}, {"queued", json::array{}}}; };
    host.queue_cancel = [](std::string_view) { return json::object{{"cancelled", false}}; };
    host.queue_drain = [](bool) { return json::object{{"cancelled_queued", 0}, {"cancelled_active", false}}; };
    host.browser_recycle = [](bool) { return json::object{{"recycled", false}}; };
    host.log = [&](json::object record) {
        if (string_or(record, "event") == "acp_slow_consumer_closed")
            slow_closed_logs.fetch_add(1);
    };

    net::io_context io;
    tcp::acceptor acceptor(io, {net::ip::make_address("127.0.0.1"), 0});
    const unsigned short port = acceptor.local_endpoint().port();
    acp::AcpServer server(io, cfg, std::move(host));
    server.set_auth_timeout_ms(5000);
    server.start();

    std::function<void()> accept_loop;
    accept_loop = [&] {
        acceptor.async_accept([&](boost::system::error_code ec, tcp::socket sock) {
            if (ec) return;
            auto stream = std::make_shared<beast::tcp_stream>(std::move(sock));
            auto buf = std::make_shared<beast::flat_buffer>();
            auto req = std::make_shared<http::request<http::string_body>>();
            http::async_read(*stream, *buf, *req, [&, stream, buf, req](boost::system::error_code rec, std::size_t) {
                if (!rec) server.accept_websocket(std::move(*stream), std::move(*req), "127.0.0.1", true);
            });
            accept_loop();
        });
    };
    accept_loop();
    std::jthread io_thread([&] { io.run(); });
    struct StopIo {
        acp::AcpServer &srv;
        tcp::acceptor &acc;
        net::io_context &ioc;
        std::jthread &th;
        ~StopIo() {
            ioc.stop();
            if (th.joinable()) th.join();
            boost::system::error_code ec;
            acc.close(ec);
            srv.stop();
        }
    } stop_io{server, acceptor, io, io_thread};

    // 1. Pre-auth ping is rejected with 401 and disconnects.
    {
        WsAcpClient client(port);
        client.write_raw(acp::encode_frame(acp::FrameType::ping, 0, "sneaky"));
        auto resp = client.read_frame();
        CHECK(resp.header.type == acp::FrameType::rpc_response);
        const auto obj = json::parse(resp.payload).as_object();
        CHECK(obj.at("ok") == false);
        CHECK(string_or(obj.at("error").as_object(), "code") == "acp_unauthenticated");
        bool closed = false;
        try { (void)client.read_frame(); } catch (...) { closed = true; }
        CHECK(closed);
    }

    // 2. Idle unauthenticated WS session is closed by auth deadline timer.
    server.set_auth_timeout_ms(200);
    {
        WsAcpClient idle(port);
        bool closed = false;
        try { (void)idle.read_frame(); } catch (...) { closed = true; }
        CHECK(closed);
    }

    // 3. Invalid HMAC auth attempts do NOT consume used_nonces_.
    server.set_auth_timeout_ms(5000);
    for (int i = 0; i < 3; ++i) {
        WsAcpClient bad(port);
        bad.write_raw(acp::encode_json_frame(
            acp::FrameType::hello, 0,
            json::object{{"version", 2}, {"client_name", "bad"}, {"client_version", "1.0"}, {"client_nonce", random_hex(32)}}));
        REQUIRE(bad.read_frame().header.type == acp::FrameType::hello_ack);
        bad.write_raw(acp::encode_json_frame(
            acp::FrameType::auth, 0, json::object{{"hmac", std::string(64, '0')}}));
        auto aack = bad.read_frame();
        CHECK(aack.header.type == acp::FrameType::auth_ack);
        CHECK(json::parse(aack.payload).as_object().at("ok") == false);
    }
    CHECK(server.used_auth_nonce_count() == 0);

    // 4. Valid HMAC inserts exactly one nonce and authenticated slow consumer exceeding 512 control frames is closed.
    server.set_auth_timeout_ms(5000);
    {
        WsAcpClient slow(port);
        const std::string cnonce = random_hex(32);
        slow.write_raw(acp::encode_json_frame(
            acp::FrameType::hello, 0,
            json::object{{"version", 2}, {"client_name", "slow"}, {"client_version", "1.0"}, {"client_nonce", cnonce}}));
        auto hack = slow.read_frame();
        REQUIRE(hack.header.type == acp::FrameType::hello_ack);
        const auto hobj = json::parse(hack.payload).as_object();
        const auto hmac = acp::compute_auth_hmac(cfg.admin_key, string_or(hobj, "server_nonce"),
                                                 hobj.at("server_time").as_int64(), cnonce);
        slow.write_raw(acp::encode_json_frame(acp::FrameType::auth, 0, json::object{{"hmac", hmac}}));
        auto aack = slow.read_frame();
        REQUIRE(json::parse(aack.payload).as_object().at("ok") == true);
        CHECK(server.used_auth_nonce_count() == 1);

        // Coalesce 600 ping frames in a single WebSocket message so server enqueues > 512 pong frames
        // in one consume_incoming_bytes() loop before any async_write completes.
        std::string burst;
        const std::string one_ping = acp::encode_frame(acp::FrameType::ping, 0, "p");
        burst.reserve(one_ping.size() * 600);
        for (int i = 0; i < 600; ++i) burst.append(one_ping);
        slow.write_raw(burst);

        for (const auto deadline = Clock::now() + 5s; Clock::now() < deadline;) {
            if (slow_closed_logs.load() > 0 && server.active_ws_sessions() == 0) break;
            std::this_thread::sleep_for(15ms);
        }
        CHECK(slow_closed_logs.load() >= 1);
        CHECK(server.active_ws_sessions() == 0);
    }
}

TEST_CASE("Vault import_store is atomic on invalid account and normalizes valid accounts", "[acp][vault]") {
    fs::path dir = fs::temp_directory_path() / ("ais2api-vault-atomic-" + random_hex(8));
    fs::create_directories(dir);
    struct Cleanup {
        fs::path p;
        ~Cleanup() { std::error_code ec; fs::remove_all(p, ec); }
    } cleanup{dir};

    Config cfg;
    cfg.data_dir = dir / "dst";
    Store dst_store(cfg.data_dir);

    // 1. Account 1 valid, Account 2 has invalid fingerprint seed -> entire import rejected, Account 1 not persisted.
    json::object bad_payload{
        {"version", 1},
        {"exported_at", unix_seconds()},
        {"accounts",
         json::array{
             json::object{
                 {"id", "acc_valid_1"},
                 {"name", "Valid One"},
                 {"email", "valid1@example.com"},
                 {"auth_user", "0"},
                 {"disabled", false},
                 {"benefit_tier", "pro"},
                 {"storage_state", sample_cookies()},
                 {"fingerprint",
                  json::object{{"seed", 54321}, {"timezone", "Asia/Tokyo"}, {"locale", "ja-JP"}, {"backend", "camoufox"}}}},
             json::object{
                 {"id", "acc_bad_2"},
                 {"name", "Bad Seed"},
                 {"email", "bad2@example.com"},
                 {"auth_user", "0"},
                 {"disabled", false},
                 {"storage_state", sample_cookies()},
                 {"fingerprint", json::object{{"seed", 999}}}}}}};
    const std::string bad_sealed = vault::seal_bytes(json::serialize(bad_payload), "vault-pass-2026", 100000);
    CHECK_THROWS_AS(vault::import_store(dst_store, cfg, bad_sealed, "vault-pass-2026"), Error);
    CHECK(dst_store.accounts().empty());

    // 2. Account 1 valid, Account 2 has invalid storage_state (no cookies) -> rejected, Account 1 still not persisted.
    json::object bad_cookies_payload = bad_payload;
    bad_cookies_payload["accounts"].as_array()[1].as_object()["fingerprint"] =
        json::object{{"seed", 65432}};
    bad_cookies_payload["accounts"].as_array()[1].as_object()["storage_state"] =
        json::object{{"cookies", json::array{}}};
    const std::string bad_cookies_sealed =
        vault::seal_bytes(json::serialize(bad_cookies_payload), "vault-pass-2026", 100000);
    CHECK_THROWS_AS(vault::import_store(dst_store, cfg, bad_cookies_sealed, "vault-pass-2026"), Error);
    CHECK(dst_store.accounts().empty());

    // 3. Valid 2-account vault with custom seed, region, tier, and matching firefox_identity imports atomically.
    json::object good_payload{
        {"version", 1},
        {"exported_at", unix_seconds()},
        {"accounts",
         json::array{
             json::object{
                 {"id", "acc_valid_1"},
                 {"name", "Valid One"},
                 {"email", "valid1@example.com"},
                 {"auth_user", "0"},
                 {"disabled", false},
                 {"benefit_tier", "pro"},
                 {"storage_state", sample_cookies()},
                 {"fingerprint",
                  json::object{{"seed", 54321}, {"timezone", "Asia/Tokyo"}, {"locale", "ja-JP"}, {"backend", "camoufox"}}},
                 {"firefox_identity", json::object{{"seed", 54321}, {"ua", "Firefox/158"}}}},
             json::object{
                 {"id", "acc_valid_2"},
                 {"name", "Valid Two"},
                 {"email", "valid2@example.com"},
                 {"auth_user", "1"},
                 {"disabled", true},
                 {"benefit_tier", "ultra"},
                 {"storage_state", sample_cookies()},
                 {"fingerprint",
                  json::object{{"seed", 67890}, {"timezone", "UTC"}, {"locale", "en-US"}, {"backend", "auto"}}}}}}};
    const std::string good_sealed = vault::seal_bytes(json::serialize(good_payload), "vault-pass-2026", 100000);
    auto imported = vault::import_store(dst_store, cfg, good_sealed, "vault-pass-2026");
    CHECK(imported.at("imported") == 2);
    CHECK(dst_store.accounts().size() == 2);
    const auto fp1 = dst_store.fingerprint("acc_valid_1");
    CHECK(fp1.seed == 54321);
    CHECK(fp1.timezone == "Asia/Tokyo");
    CHECK(fp1.locale == "ja-JP");
    CHECK(fp1.backend == "camoufox");
    CHECK(dst_store.benefit_tier("acc_valid_1") == "pro");
    auto ff1 = dst_store.firefox_identity("acc_valid_1");
    REQUIRE(ff1.has_value());
    CHECK(string_or(*ff1, "ua") == "Firefox/158");
    const auto fp2 = dst_store.fingerprint("acc_valid_2");
    CHECK(fp2.seed == 67890);
    CHECK(dst_store.benefit_tier("acc_valid_2") == "ultra");
}

TEST_CASE("ACP logs.tail handles concurrent cancel, stream ID reuse, and live remote revocation",
          "[acp][logs][ws]") {
    AcpTestServer server(true);

    IpcClient ipc(acp::local_endpoint_address(server.config));
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::hello, 0,
        json::object{{"version", 2},
                     {"client_name", "ipc-tail"},
                     {"client_version", "1.0"},
                     {"client_nonce", random_hex(32)}}));
    REQUIRE(ipc.read_frame().header.type == acp::FrameType::hello_ack);

    // Seed several journal entries so limit=1 keeps background tail reads active.
    for (int i = 0; i < 6; ++i) {
        auto patch = ipc.rpc(static_cast<std::uint32_t>(681 + 2 * i), "domain.config.patch",
                             json::object{{"patch", json::object{{"limits", json::object{{"queue_size", 8 + i}}}}}});
        REQUIRE(patch.at("ok") == true);
    }

    // 1. Start logs.tail with limit=1 (immediate bg_pool_ follow-up reads) and cancel while active.
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 701,
        json::object{{"method", "logs.tail"},
                     {"params", json::object{{"cursor", "0"}, {"limit", 1}}}}));
    // Trigger another journal write and cancel right away while bg reads are in flight.
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 703,
        json::object{{"method", "domain.config.patch"},
                     {"params", json::object{{"patch", json::object{{"limits", json::object{{"queue_size", 15}}}}}}}}));
    ipc.write_raw(acp::encode_frame(acp::FrameType::cancel_stream, 701, "{}"));

    bool cancelled_701 = false;
    bool patch_703 = false;
    for (int i = 0; i < 80 && !(cancelled_701 && patch_703); ++i) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 701) {
            auto obj = json::parse(f.payload).as_object();
            CHECK(obj.at("ok") == true);
            CHECK(obj.at("data").as_object().at("cancelled") == true);
            cancelled_701 = true;
        } else if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 703) {
            CHECK(json::parse(f.payload).as_object().at("ok") == true);
            patch_703 = true;
        }
    }
    CHECK(cancelled_701);
    CHECK(patch_703);

    // Give any in-flight background read a moment to post back, then verify no stale
    // stream_chunk for 701 arrives before an unrelated RPC response.
    std::this_thread::sleep_for(std::chrono::milliseconds(30));
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 705,
        json::object{{"method", "domain.status"}, {"params", json::object{}}}));
    bool got_705 = false;
    bool stale_chunk_701 = false;
    for (int i = 0; i < 40 && !got_705; ++i) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::stream_chunk && f.header.stream_id == 701)
            stale_chunk_701 = true;
        if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 705) {
            CHECK(json::parse(f.payload).as_object().at("ok") == true);
            got_705 = true;
        }
    }
    CHECK(got_705);
    CHECK_FALSE(stale_chunk_701);

    // Reuse stream_id 701 immediately for a new logs.tail and verify it still streams & cancels cleanly.
    ipc.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 701,
        json::object{{"method", "logs.tail"},
                     {"params", json::object{{"cursor", "0"}, {"limit", 50}}}}));
    bool got_reused_chunk = false;
    for (int i = 0; i < 40 && !got_reused_chunk; ++i) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::stream_chunk && f.header.stream_id == 701)
            got_reused_chunk = true;
    }
    CHECK(got_reused_chunk);
    ipc.write_raw(acp::encode_frame(acp::FrameType::cancel_stream, 701, "{}"));
    bool reused_cancelled = false;
    for (int i = 0; i < 40 && !reused_cancelled; ++i) {
        auto f = ipc.read_frame();
        if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 701) {
            CHECK(json::parse(f.payload).as_object().at("data").as_object().at("cancelled") == true);
            reused_cancelled = true;
        }
    }
    CHECK(reused_cancelled);

    // 2. Remote WS session with active bg logs.tail is revoked cleanly when admin_key rotates.
    WsAcpClient ws_tail(server.config.port);
    const std::string cnonce = random_hex(32);
    ws_tail.write_raw(acp::encode_json_frame(
        acp::FrameType::hello, 0,
        json::object{{"version", 2},
                     {"client_name", "ws-tail"},
                     {"client_version", "1.0"},
                     {"client_nonce", cnonce}}));
    auto hack = ws_tail.read_frame();
    REQUIRE(hack.header.type == acp::FrameType::hello_ack);
    const auto hobj = json::parse(hack.payload).as_object();
    const auto hmac = acp::compute_auth_hmac(server.admin, string_or(hobj, "server_nonce"),
                                             hobj.at("server_time").as_int64(), cnonce);
    ws_tail.write_raw(acp::encode_json_frame(acp::FrameType::auth, 0, json::object{{"hmac", hmac}}));
    auto aack = ws_tail.read_frame();
    REQUIRE(aack.header.type == acp::FrameType::auth_ack);
    REQUIRE(json::parse(aack.payload).as_object().at("ok") == true);

    ws_tail.write_raw(acp::encode_json_frame(
        acp::FrameType::rpc_request, 711,
        json::object{{"method", "logs.tail"},
                     {"params", json::object{{"cursor", "0"}, {"limit", 1}}}}));

    // Rotate admin_key over IPC while ws_tail has active background reads.
    auto rotate = ipc.rpc(713, "domain.config.patch",
                          json::object{{"patch", json::object{{"admin_key", "RotatedTailPass-" + random_hex(8)}}}});
    REQUIRE(rotate.at("ok") == true);

    bool ws_terminated = false;
    try {
        for (int i = 0; i < 64; ++i) {
            auto f = ws_tail.read_frame();
            if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == 711) {
                auto obj = json::parse(f.payload).as_object();
                if (obj.at("ok") == false) {
                    CHECK(string_or(obj.at("error").as_object(), "code") == "admin_http_disabled");
                    ws_terminated = true;
                    break;
                }
            }
        }
    } catch (...) {
        ws_terminated = true;
    }
    CHECK(ws_terminated);
    CHECK(ipc.rpc(715, "domain.status").at("ok") == true);
}

namespace {
class AcpLoopbackProxy {
  public:
    explicit AcpLoopbackProxy(int status_code)
        : acceptor_(io_, {net::ip::make_address("127.0.0.1"), 0}), status_code_(status_code) {
        accept_next();
        thread_ = std::jthread([this] { io_.run(); });
    }
    ~AcpLoopbackProxy() {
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
} // namespace

TEST_CASE("ACP v2 domain.proxies status/check and account proxy_id RPCs", "[acp][ipc][proxy-pool]") {
    AcpLoopbackProxy ok_proxy(200);
    AcpLoopbackProxy fail_proxy(502);
    AcpTestServer server(true);

    IpcClient ipc(acp::local_endpoint_address(server.config));
    ipc.hello();

    // 1. Initial disabled/empty proxy pool status & check validation.
    {
        auto st = ipc.rpc(1, "domain.proxies.status");
        REQUIRE(st.at("ok") == true);
        const auto &data = st.at("data").as_object();
        CHECK(data.at("enabled") == false);
        CHECK(data.at("proxies").as_array().empty());

        auto check_empty = ipc.rpc(3, "domain.proxies.check", {});
        REQUIRE(check_empty.at("ok") == true);
        CHECK(check_empty.at("data").as_object().at("proxies").as_array().empty());

        auto check_blank = ipc.rpc(5, "domain.proxies.check", {{"proxy_id", ""}});
        CHECK(check_blank.at("ok") == true);

        auto check_unknown_id = ipc.rpc(7, "domain.proxies.check", {{"proxy_id", "missing"}});
        REQUIRE(check_unknown_id.at("ok") == false);
        CHECK(check_unknown_id.at("error").as_object().at("status") == 404);
        CHECK(string_or(check_unknown_id.at("error").as_object(), "code") == "proxy_not_found");

        auto check_bad_field = ipc.rpc(9, "domain.proxies.check", {{"unknown", 1}});
        REQUIRE(check_bad_field.at("ok") == false);
        CHECK(check_bad_field.at("error").as_object().at("status") == 400);
        CHECK(string_or(check_bad_field.at("error").as_object(), "code") == "invalid_command");

        auto check_bad_type = ipc.rpc(11, "domain.proxies.check", {{"proxy_id", 123}});
        REQUIRE(check_bad_type.at("ok") == false);
        CHECK(check_bad_type.at("error").as_object().at("status") == 400);
        CHECK(string_or(check_bad_type.at("error").as_object(), "code") == "invalid_command");

        auto check_null_id = ipc.rpc(13, "domain.proxies.check", {{"proxy_id", nullptr}});
        REQUIRE(check_null_id.at("ok") == false);
        CHECK(check_null_id.at("error").as_object().at("status") == 400);
        CHECK(string_or(check_null_id.at("error").as_object(), "code") == "invalid_command");
    }

    // 2. Hot-patch proxy_pool config with loopback mock proxies.
    const std::string ok_url = "http://acpuser:acpsecretpw@127.0.0.1:" + std::to_string(ok_proxy.port());
    const std::string fail_url = "http://127.0.0.1:" + std::to_string(fail_proxy.port());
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
                  json::object{{"id", "p-ok"}, {"name", "OK Node"}, {"url", ok_url}, {"enabled", true}},
                  json::object{{"id", "p-fail"}, {"name", "Fail Node"}, {"url", fail_url}, {"enabled", true}},
              }},
         }}};
    auto patched = ipc.rpc(15, "domain.config.patch", {{"patch", pool_patch}});
    REQUIRE(patched.at("ok") == true);
    CHECK(patched.at("data").as_object().at("applied") == true);

    // 3. Import account and test domain.accounts.list + domain.accounts.update with proxy_id.
    auto imported = ipc.rpc(17, "domain.accounts.import",
                            {{"name", "acp-acct"}, {"input", "SAPISID=acp-proxy-cookie"}});
    REQUIRE(imported.at("ok") == true);
    const auto &imp_acc = imported.at("data").as_object().at("accounts").as_array().front().as_object();
    const auto acc_id = string_or(imp_acc, "id");
    CHECK(imp_acc.contains("proxy_id"));
    CHECK(imp_acc.contains("proxy_pinned"));
    CHECK(imp_acc.contains("effective_proxy_id"));
    CHECK(imp_acc.contains("proxy_status"));

    auto pin_ok = ipc.rpc(19, "domain.accounts.update", {{"id", acc_id}, {"proxy_id", "p-ok"}});
    REQUIRE(pin_ok.at("ok") == true);
    {
        auto listed = ipc.rpc(21, "domain.accounts.list");
        REQUIRE(listed.at("ok") == true);
        const auto &acc = listed.at("data").as_object().at("accounts").as_array().front().as_object();
        CHECK(string_or(acc, "proxy_id") == "p-ok");
        CHECK(bool_or(acc, "proxy_pinned") == true);
        CHECK(string_or(acc, "effective_proxy_id") == "p-ok");
        CHECK(string_or(acc, "proxy_status") == "unknown");
    }

    auto pin_direct = ipc.rpc(23, "domain.accounts.update", {{"id", acc_id}, {"proxy_id", "direct"}});
    REQUIRE(pin_direct.at("ok") == true);
    {
        auto listed = ipc.rpc(25, "domain.accounts.list");
        const auto &acc = listed.at("data").as_object().at("accounts").as_array().front().as_object();
        CHECK(string_or(acc, "effective_proxy_id") == "direct");
        CHECK(string_or(acc, "proxy_status") == "direct");
    }

    auto pin_null = ipc.rpc(27, "domain.accounts.update", {{"id", acc_id}, {"proxy_id", nullptr}});
    REQUIRE(pin_null.at("ok") == true);
    {
        auto listed = ipc.rpc(29, "domain.accounts.list");
        const auto &acc = listed.at("data").as_object().at("accounts").as_array().front().as_object();
        CHECK(string_or(acc, "proxy_id").empty());
        CHECK_FALSE(bool_or(acc, "proxy_pinned"));
    }

    auto pin_bad = ipc.rpc(31, "domain.accounts.update", {{"id", acc_id}, {"proxy_id", "no-such-node"}});
    REQUIRE(pin_bad.at("ok") == false);
    CHECK(pin_bad.at("error").as_object().at("status") == 400);
    CHECK(string_or(pin_bad.at("error").as_object(), "code") == "invalid_proxy_id");

    // Re-pin to p-ok for bound_accounts & status verification.
    REQUIRE(ipc.rpc(33, "domain.accounts.update", {{"id", acc_id}, {"proxy_id", "p-ok"}}).at("ok") == true);

    // 4. Verify domain.proxies.status redaction and bound_accounts.
    {
        auto st = ipc.rpc(35, "domain.proxies.status");
        REQUIRE(st.at("ok") == true);
        const std::string raw = json::serialize(st);
        CHECK(raw.find("acpsecretpw") == std::string::npos);
        CHECK(raw.find("acpuser") == std::string::npos);
        const auto &proxies = st.at("data").as_object().at("proxies").as_array();
        REQUIRE(proxies.size() == 2);
        CHECK(string_or(proxies[0].as_object(), "id") == "p-ok");
        CHECK(bool_or(proxies[0].as_object(), "has_credentials") == true);
        CHECK(proxies[0].as_object().at("bound_accounts") == 1);
    }

    // 5. Run domain.proxies.check (full pool + targeted + 404).
    {
        auto chk = ipc.rpc(37, "domain.proxies.check", {});
        REQUIRE(chk.at("ok") == true);
        const auto &proxies = chk.at("data").as_object().at("proxies").as_array();
        REQUIRE(proxies.size() == 2);
        CHECK(string_or(proxies[0].as_object(), "status") == "healthy");
        CHECK(string_or(proxies[1].as_object(), "status") == "unhealthy");

        auto single = ipc.rpc(39, "domain.proxies.check", {{"proxy_id", "p-ok"}});
        REQUIRE(single.at("ok") == true);
        CHECK(string_or(single.at("data").as_object().at("proxies").as_array()[0].as_object(), "status") == "healthy");

        auto missing = ipc.rpc(41, "domain.proxies.check", {{"proxy_id", "nope"}});
        REQUIRE(missing.at("ok") == false);
        CHECK(missing.at("error").as_object().at("status") == 404);
        CHECK(string_or(missing.at("error").as_object(), "code") == "proxy_not_found");
    }

    // 6. Verify domain.diagnostics.export and domain.diagnostics.summary carry safe 6-field proxy_pool without secrets.
    {
        auto diag = ipc.rpc(43, "domain.diagnostics.export");
        REQUIRE(diag.at("ok") == true);
        const std::string raw = json::serialize(diag);
        CHECK(raw.find("acpsecretpw") == std::string::npos);
        CHECK(raw.find("acpuser") == std::string::npos);
        const auto &pp = diag.at("data").as_object().at("proxy_pool").as_object();
        CHECK(pp.size() == 6);
        CHECK(pp.at("enabled") == true);
        CHECK(pp.at("healthy_count") == 1);
        CHECK(pp.at("unhealthy_count") == 1);

        auto diag_summary = ipc.rpc(45, "domain.diagnostics.summary");
        REQUIRE(diag_summary.at("ok") == true);
        const std::string summary_raw = json::serialize(diag_summary);
        CHECK(summary_raw.find("acpsecretpw") == std::string::npos);
        CHECK(summary_raw.find("acpuser") == std::string::npos);
        const auto &summary_data = diag_summary.at("data").as_object();
        REQUIRE(summary_data.contains("proxy_pool"));
        const auto &spp = summary_data.at("proxy_pool").as_object();
        CHECK(spp.size() == 6);
        CHECK(spp.at("enabled") == true);
        CHECK(string_or(spp, "failover_policy") == "strict");
        CHECK(spp.at("count") == 2);
        CHECK(spp.at("enabled_count") == 2);
        CHECK(spp.at("healthy_count") == 1);
        CHECK(spp.at("unhealthy_count") == 1);
        const std::string spp_raw = json::serialize(spp);
        CHECK(spp_raw.find("acpsecretpw") == std::string::npos);
        CHECK(spp_raw.find("acpuser") == std::string::npos);
        CHECK(spp_raw.find(std::to_string(ok_proxy.port())) == std::string::npos);
        CHECK(spp_raw.find(std::to_string(fail_proxy.port())) == std::string::npos);
    }

    // 7. Concurrent ACP full proxy check returns 429 immediately while other ACP bg_pool RPCs stay responsive.
    {
        ok_proxy.reset_hits();
        ok_proxy.set_hold(true);

        json::object first_reply;
        std::jthread first_check([&] {
            IpcClient ipc_slow(acp::local_endpoint_address(server.config));
            ipc_slow.hello();
            first_reply = ipc_slow.rpc(47, "domain.proxies.check", {});
        });
        struct ReleaseOnExit {
            AcpLoopbackProxy &proxy;
            ~ReleaseOnExit() { proxy.set_hold(false); }
        } release_guard{ok_proxy};

        REQUIRE(ok_proxy.wait_for_request(5000ms));

        auto concurrent = ipc.rpc(49, "domain.proxies.check", {});
        REQUIRE(concurrent.at("ok") == false);
        CHECK(concurrent.at("error").as_object().at("status") == 429);
        CHECK(string_or(concurrent.at("error").as_object(), "code") == "proxy_check_in_progress");

        auto bg_status = ipc.rpc(51, "domain.status");
        CHECK(bg_status.at("ok") == true);

        ok_proxy.set_hold(false);
        first_check.join();
        REQUIRE(first_reply.at("ok") == true);
        CHECK(string_or(first_reply.at("data").as_object().at("proxies").as_array()[0].as_object(), "status") ==
              "healthy");
    }
}

TEST_CASE("ACP v2 domain.diagnostics.debug_logging, summary/status fields, and diagnostics.debug_logging.changed event push",
          "[acp][logging]") {
    const std::string saved_console_level(console::min_level());
    struct Guard {
        std::string level;
        ~Guard() {
            set_debug_logging_test_timeout_ms(0);
            console::set_min_level(level);
        }
    } guard{saved_console_level};

    AcpTestServer server(true);
    IpcClient ipc(acp::local_endpoint_address(server.config));
    ipc.hello();

    // Subscribe to diagnostics.debug_logging.changed.
    auto sub = ipc.rpc(1, "events.subscribe",
                       json::object{{"topics", json::array{"diagnostics.debug_logging.changed"}}});
    REQUIRE(sub.at("ok") == true);
    bool subscribed = false;
    for (const auto &t : sub.at("data").as_object().at("subscribed").as_array()) {
        if (t.is_string() && t.as_string() == "diagnostics.debug_logging.changed") subscribed = true;
    }
    CHECK(subscribed);

    // 1. Read-only query + domain.status + domain.diagnostics.summary initial inactive state.
    {
        auto q = ipc.rpc(3, "domain.diagnostics.debug_logging", {});
        REQUIRE(q.at("ok") == true);
        const auto &dbg = q.at("data").as_object();
        CHECK(dbg.size() == 9);
        CHECK(dbg.at("active") == false);
        CHECK(dbg.at("started_at_ms") == 0);
        CHECK(dbg.at("expires_at_ms") == 0);
        CHECK(dbg.at("duration_seconds") == 0);
        CHECK(dbg.at("remaining_seconds") == 0);
        CHECK(dbg.at("effective_level") == "info");
        CHECK(dbg.at("configured_level") == "info");
        CHECK(dbg.at("effective_http_audit") == "errors");
        CHECK(dbg.at("configured_http_audit") == "errors");

        auto st = ipc.rpc(5, "domain.status");
        REQUIRE(st.at("ok") == true);
        CHECK(st.at("data").as_object().at("debug_logging_active") == false);
        CHECK(st.at("data").as_object().at("debug_logging_remaining_seconds") == 0);

        auto sum = ipc.rpc(7, "domain.diagnostics.summary");
        REQUIRE(sum.at("ok") == true);
        const auto &sum_dbg = sum.at("data").as_object().at("debug_logging").as_object();
        CHECK(sum_dbg.size() == 9);
        CHECK(sum_dbg.at("active") == false);
    }

    // 2. Validation errors.
    const std::vector<json::object> bad_params = {
        json::object{{"duration_minutes", 5}},
        json::object{{"enabled", "yes"}},
        json::object{{"enabled", true}, {"duration_minutes", 5}, {"duration_seconds", 120}},
        json::object{{"enabled", true}, {"duration_minutes", 0}},
        json::object{{"enabled", true}, {"duration_minutes", 61}},
        json::object{{"enabled", true}, {"duration_seconds", 59}},
        json::object{{"enabled", true}, {"duration_seconds", 3601}},
        json::object{{"enabled", false}, {"duration_seconds", 120}},
        json::object{{"enabled", true}, {"duration_minutes", nullptr}},
        json::object{{"enabled", true}, {"duration_seconds", nullptr}},
        json::object{{"enabled", false}, {"duration_minutes", nullptr}},
        json::object{{"enabled", false}, {"duration_seconds", nullptr}},
        json::object{{"enabled", true}, {"unknown_field", true}},
        json::object{{"command", "stop"}},
    };
    std::uint32_t next_sid = 11;
    for (const auto &bad : bad_params) {
        auto resp = ipc.rpc(next_sid, "domain.diagnostics.debug_logging", bad);
        next_sid += 2;
        INFO(json::serialize(bad));
        CHECK(resp.at("ok") == false);
        CHECK(resp.at("error").as_object().at("status") == 400);
        CHECK(string_or(resp.at("error").as_object(), "code") == "invalid_request");
    }

    auto rpc_and_expect_event = [&](std::uint32_t sid, json::object params) {
        ipc.write_raw(acp::encode_json_frame(
            acp::FrameType::rpc_request, sid,
            json::object{{"method", "domain.diagnostics.debug_logging"},
                         {"params", std::move(params)}}));
        std::optional<json::object> rpc_resp;
        std::optional<json::object> ev_data;
        for (int i = 0; i < 20 && !(rpc_resp && ev_data); ++i) {
            auto f = ipc.read_frame();
            if (f.header.type == acp::FrameType::rpc_response && f.header.stream_id == sid) {
                rpc_resp = json::parse(f.payload).as_object();
            } else if (f.header.type == acp::FrameType::event_push) {
                auto ev = json::parse(f.payload).as_object();
                if (string_or(ev, "topic") == "diagnostics.debug_logging.changed")
                    ev_data = ev.at("data").as_object();
            }
        }
        REQUIRE(rpc_resp.has_value());
        REQUIRE(ev_data.has_value());
        return std::pair<json::object, json::object>{std::move(*rpc_resp), std::move(*ev_data)};
    };

    // 3. Enable receives RPC response + manual push event, and updates status & summary.
    {
        auto [resp, ev] =
            rpc_and_expect_event(next_sid, {{"enabled", true}, {"duration_minutes", 5}});
        next_sid += 2;
        REQUIRE(resp.at("ok") == true);
        const auto &dbg = resp.at("data").as_object();
        CHECK(dbg.at("active") == true);
        CHECK(dbg.at("duration_seconds") == 300);
        CHECK(dbg.at("effective_level") == "debug");
        CHECK(dbg.at("effective_http_audit") == "all");

        CHECK(ev.at("active") == true);
        CHECK(ev.at("duration_seconds") == 300);
        CHECK(ev.at("effective_level") == "debug");
        CHECK(ev.at("effective_http_audit") == "all");
        CHECK(string_or(ev, "reason") == "manual");

        auto st = ipc.rpc(next_sid, "domain.status");
        next_sid += 2;
        REQUIRE(st.at("ok") == true);
        CHECK(st.at("data").as_object().at("debug_logging_active") == true);
        CHECK(st.at("data").as_object().at("debug_logging_remaining_seconds").to_number<std::uint64_t>() > 0);

        auto sum = ipc.rpc(next_sid, "domain.diagnostics.summary");
        next_sid += 2;
        REQUIRE(sum.at("ok") == true);
        CHECK(sum.at("data").as_object().at("debug_logging").as_object().at("active") == true);
        CHECK(sum.at("data").as_object().at("debug_logging").as_object().at("duration_seconds") == 300);
    }

    // 4. Manual disable receives RPC response + manual push event.
    {
        auto [resp, ev] = rpc_and_expect_event(next_sid, {{"enabled", false}});
        next_sid += 2;
        REQUIRE(resp.at("ok") == true);
        CHECK(resp.at("data").as_object().at("active") == false);
        CHECK(resp.at("data").as_object().at("effective_level") == "info");
        CHECK(resp.at("data").as_object().at("effective_http_audit") == "errors");

        CHECK(ev.at("active") == false);
        CHECK(ev.at("remaining_seconds") == 0);
        CHECK(ev.at("effective_level") == "info");
        CHECK(ev.at("effective_http_audit") == "errors");
        CHECK(string_or(ev, "reason") == "manual");
    }

    // 5. Real timer expiration pushes diagnostics.debug_logging.changed with reason="expired".
    {
        set_debug_logging_test_timeout_ms(120);
        auto [resp, enable_ev] =
            rpc_and_expect_event(next_sid, {{"enabled", true}, {"duration_seconds", 60}});
        next_sid += 2;
        REQUIRE(resp.at("ok") == true);
        CHECK(resp.at("data").as_object().at("active") == true);
        CHECK(enable_ev.at("active") == true);
        CHECK(string_or(enable_ev, "reason") == "manual");

        std::optional<json::object> expired_ev;
        for (int i = 0; i < 20 && !expired_ev; ++i) {
            auto f = ipc.read_frame();
            if (f.header.type == acp::FrameType::event_push) {
                auto ev = json::parse(f.payload).as_object();
                if (string_or(ev, "topic") == "diagnostics.debug_logging.changed") {
                    const auto &data = ev.at("data").as_object();
                    if (data.at("active") == false && string_or(data, "reason") == "expired")
                        expired_ev = data;
                }
            }
        }
        REQUIRE(expired_ev.has_value());
        CHECK(expired_ev->at("active") == false);
        CHECK(expired_ev->at("started_at_ms") == 0);
        CHECK(expired_ev->at("expires_at_ms") == 0);
        CHECK(expired_ev->at("duration_seconds") == 0);
        CHECK(expired_ev->at("remaining_seconds") == 0);
        CHECK(expired_ev->at("effective_level") == "info");
        CHECK(expired_ev->at("configured_level") == "info");
        CHECK(expired_ev->at("effective_http_audit") == "errors");
        CHECK(expired_ev->at("configured_http_audit") == "errors");

        auto st = ipc.rpc(next_sid, "domain.status");
        REQUIRE(st.at("ok") == true);
        CHECK(st.at("data").as_object().at("debug_logging_active") == false);
        CHECK(st.at("data").as_object().at("debug_logging_remaining_seconds") == 0);
    }
}
