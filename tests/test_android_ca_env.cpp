// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/download.hpp"
#include "ais2api/runtime.hpp"
#include "tls_fixture.hpp"
#include <catch2/catch_test_macros.hpp>
#include <boost/asio.hpp>
#include <boost/asio/ssl.hpp>
#include <cstdlib>
#include <optional>
#include <string>
#include <thread>

using namespace ais2api;

namespace {
class ScopedEnvVar {
public:
    explicit ScopedEnvVar(const char *name) : name_(name) {
        if (const char *existing = std::getenv(name_))
            previous_ = std::string(existing);
    }
    ~ScopedEnvVar() {
        if (previous_)
            set(previous_->c_str());
        else
            unset();
    }
    ScopedEnvVar(const ScopedEnvVar &) = delete;
    ScopedEnvVar &operator=(const ScopedEnvVar &) = delete;

    void set(const char *value) const {
#ifdef _WIN32
        _putenv_s(name_, value);
#else
        setenv(name_, value, 1);
#endif
    }
    void unset() const {
#ifdef _WIN32
        _putenv_s(name_, "");
#else
        unsetenv(name_);
#endif
    }

private:
    const char *name_;
    std::optional<std::string> previous_;
};

struct SmallHttpsFixture {
    fs::path root = fs::temp_directory_path() / ("ais2api-ca-env-" + random_hex(8));
    boost::asio::io_context io;
    boost::asio::ssl::context tls{boost::asio::ssl::context::tls_server};
    boost::asio::ip::tcp::acceptor acceptor{io, {boost::asio::ip::make_address("127.0.0.1"), 0}};
    std::jthread accept_thread;
    std::vector<std::jthread> clients;

    SmallHttpsFixture() {
        fs::create_directories(root);
        const auto [certpem, keypem] = test::self_signed_localhost();
        atomic_write(root / "ca.pem", certpem);
        tls.use_certificate_chain(boost::asio::buffer(certpem));
        tls.use_private_key(boost::asio::buffer(keypem), boost::asio::ssl::context::pem);
        acceptor.non_blocking(true);
        accept_thread = std::jthread([this](std::stop_token stop) {
            while (!stop.stop_requested()) {
                boost::asio::ip::tcp::socket socket(io);
                boost::system::error_code ec;
                acceptor.accept(socket, ec);
                if (ec) {
                    std::this_thread::sleep_for(std::chrono::milliseconds(2));
                    continue;
                }
                clients.emplace_back([this, s = std::move(socket)]() mutable {
                    try {
                        boost::asio::ssl::stream<boost::asio::ip::tcp::socket> stream(std::move(s), tls);
                        stream.handshake(boost::asio::ssl::stream_base::server);
                        boost::asio::streambuf req;
                        boost::asio::read_until(stream, req, "\r\n\r\n");
                        const std::string reply =
                            "HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: 2\r\n\r\nok";
                        boost::asio::write(stream, boost::asio::buffer(reply));
                    } catch (const std::exception &) {
                        // TLS verification failure on the client side closes the connection early.
                    }
                });
            }
        });
    }

    ~SmallHttpsFixture() {
        accept_thread.request_stop();
        accept_thread.join();
        clients.clear();
        std::error_code ec;
        fs::remove_all(root, ec);
    }

    std::string url() const {
        return "https://127.0.0.1:" + std::to_string(acceptor.local_endpoint().port()) + "/catalog";
    }
};
} // namespace

TEST_CASE("CA bundle env resolution enforces priority and empty-string handling", "[download][android][ca]") {
    ScopedEnvVar ais_ca("AIS2API_CA_BUNDLE");
    ScopedEnvVar ssl_ca("SSL_CERT_FILE");
    ScopedEnvVar curl_ca("CURL_CA_BUNDLE");

    ais_ca.unset();
    ssl_ca.unset();
    curl_ca.unset();
    REQUIRE(download_detail::resolve_env_ca_bundle(false).empty());
    REQUIRE(download_detail::resolve_env_ca_bundle(true).empty());

    // Desktop default ignores SSL_CERT_FILE and CURL_CA_BUNDLE; Android fallback honors them in order.
    curl_ca.set("/ca/curl.pem");
    REQUIRE(download_detail::resolve_env_ca_bundle(false).empty());
    REQUIRE(download_detail::resolve_env_ca_bundle(true) == "/ca/curl.pem");

    ssl_ca.set("/ca/ssl.pem");
    REQUIRE(download_detail::resolve_env_ca_bundle(false).empty());
    REQUIRE(download_detail::resolve_env_ca_bundle(true) == "/ca/ssl.pem");

    // Empty AIS2API_CA_BUNDLE falls through on Android and resolves empty on desktop.
    ais_ca.set("");
    REQUIRE(download_detail::resolve_env_ca_bundle(false).empty());
    REQUIRE(download_detail::resolve_env_ca_bundle(true) == "/ca/ssl.pem");

    // Non-empty AIS2API_CA_BUNDLE always takes top priority.
    ais_ca.set("/ca/ais2api.pem");
    REQUIRE(download_detail::resolve_env_ca_bundle(false) == "/ca/ais2api.pem");
    REQUIRE(download_detail::resolve_env_ca_bundle(true) == "/ca/ais2api.pem");

    // Empty SSL_CERT_FILE falls through to CURL_CA_BUNDLE on Android.
    ais_ca.unset();
    ssl_ca.set("");
    REQUIRE(download_detail::resolve_env_ca_bundle(true) == "/ca/curl.pem");
}

TEST_CASE("fetch_small_https honors AIS2API_CA_BUNDLE offline", "[download][android][ca]") {
    ScopedEnvVar ais_ca("AIS2API_CA_BUNDLE");
    SmallHttpsFixture server;

    // Positive: trusting the fixture's self-signed CA via AIS2API_CA_BUNDLE succeeds.
    const auto ca_path = (server.root / "ca.pem").string();
    ais_ca.set(ca_path.c_str());
    REQUIRE(fetch_small_https(server.url(), "", {}, 65536, "probe") == "ok");

    // Negative: pointing AIS2API_CA_BUNDLE to a nonexistent file fails TLS verification offline.
    const auto missing_path = (server.root / "nonexistent-ca.pem").string();
    ais_ca.set(missing_path.c_str());
    try {
        (void)fetch_small_https(server.url(), "", {}, 65536, "probe");
        FAIL("expected fetch_small_https to fail when AIS2API_CA_BUNDLE points to a missing file");
    } catch (const Error &err) {
        REQUIRE(err.status == 502);
        REQUIRE(err.code == "probe_download_failed");
    }
}
