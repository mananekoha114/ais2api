// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "../browser/firefox_http.hpp"
#include "browser_generation_fixture.hpp"
#include <boost/asio.hpp>
#include <catch2/catch_test_macros.hpp>
#include <catch2/matchers/catch_matchers_string.hpp>
#include <atomic>
#include <future>
#include <thread>

using namespace ais2api;
using namespace std::chrono_literals;
using browser_detail::cookie_header;
using browser_detail::header_value;
using browser_detail::HttpRequest;
using browser_detail::HttpSession;
using browser_detail::merge_set_cookie;
using Catch::Matchers::ContainsSubstring;
namespace {
namespace asio = boost::asio;
using tcp = asio::ip::tcp;

// A loopback HTTP/1.1 server that hands each request, as received, to a
// handler writing the response.
struct Server {
    struct Request {
        std::string head, body;
        // The header lines after the request line.
        std::vector<std::string> lines() const {
            std::vector<std::string> result;
            std::size_t at = head.find("\r\n");
            while (at != std::string::npos && at + 2 < head.size()) {
                const auto end = head.find("\r\n", at + 2);
                result.push_back(head.substr(at + 2, end - at - 2));
                at = end;
            }
            return result;
        }
        std::string request_line() const { return head.substr(0, head.find("\r\n")); }
    };
    using Handler = std::function<void(const Request &, tcp::socket &)>;

    asio::io_context io;
    tcp::acceptor acceptor{io, {asio::ip::address_v4::loopback(), 0}};
    unsigned short port = acceptor.local_endpoint().port();
    Handler handler;
    std::mutex mutex;
    std::vector<Request> requests;
    std::vector<std::jthread> connections;
    std::atomic<bool> stopping{false};
    std::jthread accepting;

    explicit Server(Handler given) : handler(std::move(given)) {
        accepting = std::jthread([this] {
            for (;;) {
                boost::system::error_code failed;
                tcp::socket socket(io);
                acceptor.accept(socket, failed);
                if (failed || stopping) return;
                std::lock_guard lock(mutex);
                connections.emplace_back([this, socket = std::move(socket)]() mutable { serve(socket); });
            }
        });
    }
    ~Server() {
        // A connection of its own wakes the accepting thread.
        stopping = true;
        boost::system::error_code ignored;
        tcp::socket wake(io);
        wake.connect({asio::ip::address_v4::loopback(), port}, ignored);
        accepting.join();
        acceptor.close(ignored);
        std::lock_guard lock(mutex);
        connections.clear();
    }
    void serve(tcp::socket &socket) {
        std::string buffer;
        for (;;) {
            boost::system::error_code failed;
            const auto head_size = asio::read_until(socket, asio::dynamic_buffer(buffer), "\r\n\r\n", failed);
            if (failed) return;
            Request request;
            request.head = buffer.substr(0, head_size - 2);
            buffer.erase(0, head_size);
            std::size_t length = 0;
            for (const auto &line : request.lines())
                if (line.starts_with("Content-Length: ")) length = std::stoul(line.substr(16));
            if (buffer.size() < length) asio::read(socket, asio::dynamic_buffer(buffer), asio::transfer_exactly(length - buffer.size()), failed);
            if (failed) return;
            request.body = buffer.substr(0, length);
            buffer.erase(0, length);
            {
                std::lock_guard lock(mutex);
                requests.push_back(request);
            }
            try {
                handler(request, socket);
            } catch (const boost::system::system_error &) {
                return;
            }
        }
    }
    std::string url(std::string_view path) const { return "http://127.0.0.1:" + std::to_string(port) + std::string(path); }
    Request request(std::size_t index) {
        std::lock_guard lock(mutex);
        REQUIRE(index < requests.size());
        return requests[index];
    }
    static void reply(tcp::socket &socket, std::string_view status, std::string_view headers, std::string_view body) {
        asio::write(socket, asio::buffer("HTTP/1.1 " + std::string(status) + "\r\n" + std::string(headers) +
                                         "Content-Length: " + std::to_string(body.size()) + "\r\n\r\n" + std::string(body)));
    }
    static void chunk(tcp::socket &socket, std::string_view bytes) {
        char size[20];
        std::snprintf(size, sizeof size, "%zx\r\n", bytes.size());
        asio::write(socket, asio::buffer(std::string(size) + std::string(bytes) + "\r\n"));
    }
};

HttpSession::Options options(json::array cookies = {}) {
    HttpSession::Options result;
    result.cookies = std::move(cookies);
    result.protocols = "http,https";
    return result;
}
std::string error_of(const std::function<void()> &body) {
    try {
        body();
    } catch (const Error &error) {
        UNSCOPED_INFO(error.what());
        return std::to_string(error.status) + " " + error.code;
    }
    return "no error";
}
json::object cookie(std::string_view name, std::string_view value, std::string_view domain, std::string_view path = "/") {
    return {{"name", name}, {"value", value}, {"domain", domain}, {"path", path}};
}
} // namespace

TEST_CASE("A request carries the cookies of its host, path and scheme", "[firefox-http]") {
    auto secure = cookie("secure", "s", ".google.com");
    secure["secure"] = true;
    auto expired = cookie("expired", "e", ".google.com");
    expired["expires"] = 1000;
    auto fresh = cookie("fresh", "f", ".google.com");
    fresh["expires"] = 3000.5;
    auto session = cookie("session", "x", ".google.com");
    session["expires"] = -1;
    auto partitioned = cookie("partitioned", "p", ".google.com");
    partitioned["partitionKey"] = "https://google.com";
    auto opaque = cookie("opaque", "o", ".google.com");
    opaque["partitionKeyOpaque"] = true;
    auto non_opaque = cookie("non_opaque", "n", ".google.com");
    non_opaque["partitionKeyOpaque"] = false;
    const json::array stored{cookie("root", "1", ".google.com"),
                             cookie("parent_host", "h", "google.com"),
                             cookie("host", "2", "aistudio.google.com"),
                             cookie("deep", "3", ".google.com", "/prompts/new"),
                             cookie("section", "4", ".google.com", "/prompts"),
                             cookie("other", "5", ".example.com"),
                             cookie("dot", "d", "."),
                             cookie("ddot", "dd", "..google.com"),
                             partitioned, opaque, non_opaque,
                             secure, expired, fresh, session, json::value("not a cookie")};
    CHECK(cookie_header(stored, "https://aistudio.google.com/prompts/new_chat?x=1", 2000) ==
          "section=4; root=1; host=2; non_opaque=n; secure=s; fresh=f; session=x");
    CHECK(cookie_header(stored, "https://aistudio.google.com/prompts/new/chat#top", 2000) ==
          "deep=3; section=4; root=1; host=2; non_opaque=n; secure=s; fresh=f; session=x");
    // Host-only cookies never match subdomains.
    CHECK(cookie_header(stored, "https://sub.aistudio.google.com/", 2000) ==
          "root=1; non_opaque=n; secure=s; fresh=f; session=x");
    // Not a parent domain's host cookie, nor a secure cookie over HTTP.
    CHECK(cookie_header(stored, "http://www.GOOGLE.com:8080", 2000) == "root=1; non_opaque=n; fresh=f; session=x");
    CHECK(cookie_header(stored, "https://notgoogle.com/", 2000).empty());
    CHECK(cookie_header(stored, "https://user:pass@accounts.google.com/", 4000) == "root=1; non_opaque=n; secure=s; session=x");
    CHECK(cookie_header(stored, "not a url", 2000).empty());
}

TEST_CASE("Set-Cookie headers update the stored cookies", "[firefox-http]") {
    json::array stored{cookie("keep", "1", ".google.com")};
    const std::string url = "https://aistudio.google.com/app/prompts/new_chat";

    REQUIRE(merge_set_cookie(stored, "SID=abc; Domain=.Google.com; Path=/; Secure; HttpOnly; SameSite=none; Max-Age=600", url, 1000));
    REQUIRE(stored.size() == 2);
    CHECK(stored[1].as_object() == json::object{{"name", "SID"}, {"value", "abc"}, {"domain", ".google.com"}, {"path", "/"}, {"secure", true},
                                                {"httpOnly", true}, {"sameSite", "None"}, {"expires", 1600}});
    // The same cookie again changes nothing; a new value replaces it in place.
    CHECK_FALSE(merge_set_cookie(stored, "SID=abc; Domain=google.com; Path=/; Secure; HttpOnly; SameSite=None; Max-Age=600", url, 1000));
    CHECK(merge_set_cookie(stored, "SID=def; Domain=google.com; Path=/", url, 1000));
    REQUIRE(stored.size() == 2);
    CHECK(string_or(stored[1].as_object(), "value") == "def");
    CHECK_FALSE(stored[1].as_object().contains("expires"));

    SECTION("a cookie without Domain belongs to the host, under the request's directory") {
        REQUIRE(merge_set_cookie(stored, "local = v ; Expires=Wed, 21 Oct 2037 07:28:00 GMT", url, 1000));
        const auto &local = stored[2].as_object();
        CHECK(string_or(local, "name") == "local");
        CHECK(string_or(local, "value") == "v");
        CHECK(string_or(local, "domain") == "aistudio.google.com");
        CHECK(string_or(local, "path") == "/app/prompts");
        CHECK(local.at("expires").as_int64() == 2139722880);
        CHECK(cookie_header(stored, "https://aistudio.google.com/app/prompts/x", 1000) == "local=v; keep=1; SID=def");
        CHECK(cookie_header(stored, "https://aistudio.google.com/app", 1000) == "keep=1; SID=def");
    }
    SECTION("an expiry in the past deletes") {
        CHECK(merge_set_cookie(stored, "SID=; Domain=google.com; Path=/; Max-Age=0", url, 1000));
        CHECK(stored.size() == 1);
        CHECK(merge_set_cookie(stored, "keep=gone; Domain=google.com; Expires=Thu, 01 Jan 1970 00:00:10 GMT", "https://aistudio.google.com/", 1000));
        CHECK(stored.empty());
        // Nothing to delete.
        CHECK_FALSE(merge_set_cookie(stored, "keep=gone; Max-Age=-1", url, 1000));
    }
    SECTION("what a host may not set is ignored") {
        CHECK_FALSE(merge_set_cookie(stored, "evil=1; Domain=example.com", url, 1000));
        CHECK_FALSE(merge_set_cookie(stored, "evil=1; Domain=studio.google.com", url, 1000));
        CHECK_FALSE(merge_set_cookie(stored, "no pair", url, 1000));
        CHECK_FALSE(merge_set_cookie(stored, "=value", url, 1000));
        CHECK_FALSE(merge_set_cookie(stored, "a=b", "nonsense", 1000));
        CHECK(stored.size() == 2);
    }
    SECTION("host-only and domain cookies with the same name do not collide") {
        json::array jar;
        REQUIRE(merge_set_cookie(jar, "SID=host; Path=/", "https://aistudio.google.com/", 1000));
        REQUIRE(merge_set_cookie(jar, "SID=dom; Domain=aistudio.google.com; Path=/", "https://aistudio.google.com/", 1000));
        REQUIRE(jar.size() == 2);
        CHECK(string_or(jar[0].as_object(), "domain") == "aistudio.google.com");
        CHECK(string_or(jar[1].as_object(), "domain") == ".aistudio.google.com");
        CHECK(merge_set_cookie(jar, "SID=host2; Path=/", "https://aistudio.google.com/", 1000));
        REQUIRE(jar.size() == 2);
        CHECK(string_or(jar[0].as_object(), "value") == "host2");
        CHECK(string_or(jar[1].as_object(), "value") == "dom");
        CHECK(merge_set_cookie(jar, "SID=; Domain=aistudio.google.com; Path=/; Max-Age=0", "https://aistudio.google.com/", 1000));
        REQUIRE(jar.size() == 1);
        CHECK(string_or(jar[0].as_object(), "domain") == "aistudio.google.com");
    }
}

TEST_CASE("A session sends exactly the headers it was given", "[firefox-http]") {
    Server server([](const Server::Request &request, tcp::socket &socket) {
        if (request.request_line().starts_with("GET /moved"))
            Server::reply(socket, "302 Found", "Location: https://accounts.google.com/ServiceLogin\r\n", "");
        else
            Server::reply(socket, "200 OK", "Set-Cookie: fresh=new; Path=/\r\nSet-Cookie: other=2; Path=/; Max-Age=60\r\nX-Reply: yes\r\n",
                          "echo:" + request.body);
    });
    HttpSession session(options({cookie("sid", "abc", "127.0.0.1"), cookie("elsewhere", "no", ".example.com")}));

    HttpRequest get;
    get.url = server.url("/page?x=1");
    get.headers = {{"User-Agent", "Mozilla/5.0 Firefox/152.0"}, {"Accept", "text/html"}, {"Accept-Language", "en-US,en;q=0.5"},
                   {"Accept-Encoding", "gzip, deflate"}, {"Cookie", ""}, {"Sec-Fetch-Dest", "document"}};
    auto response = session.send(get);
    CHECK(response.status == 200);
    CHECK(response.body == "echo:");
    CHECK(header_value(response.headers, "x-reply") == "yes");
    CHECK(header_value(response.headers, "missing").empty());
    auto seen = server.request(0);
    CHECK(seen.request_line() == "GET /page?x=1 HTTP/1.1");
    CHECK(seen.lines() == std::vector<std::string>{"Host: 127.0.0.1:" + std::to_string(server.port), "User-Agent: Mozilla/5.0 Firefox/152.0",
                                                   "Accept: text/html", "Accept-Language: en-US,en;q=0.5", "Accept-Encoding: gzip, deflate",
                                                   "Cookie: sid=abc", "Sec-Fetch-Dest: document"});
    // The response's cookies are in the jar for the next request.
    CHECK(session.take_cookie_change());
    CHECK_FALSE(session.take_cookie_change());
    CHECK(session.cookies().size() == 4);

    HttpRequest post;
    post.method = "POST";
    post.url = server.url("/rpc");
    post.headers = {{"Content-Type", "application/json+protobuf"}, {"X-Goog-AuthUser", "0"}, {"Cookie", ""}};
    post.body = "[1,2,3]";
    response = session.send(post);
    CHECK(response.body == "echo:[1,2,3]");
    seen = server.request(1);
    CHECK(seen.request_line() == "POST /rpc HTTP/1.1");
    CHECK(seen.lines() == std::vector<std::string>{"Host: 127.0.0.1:" + std::to_string(server.port), "Content-Type: application/json+protobuf",
                                                   "X-Goog-AuthUser: 0", "Cookie: sid=abc; fresh=new; other=2", "Content-Length: 7"});
    // Setting the same cookies again is no change.
    CHECK_FALSE(session.take_cookie_change());

    SECTION("an empty Content-Length header stands for the body's length, where it is placed") {
        HttpRequest placed;
        placed.method = "POST";
        placed.url = server.url("/placed");
        placed.headers = {{"Content-Type", "application/json+protobuf"}, {"Content-Length", ""}, {"Origin", "https://aistudio.google.com"}};
        placed.body = "[4,5]";
        CHECK(session.send(placed).body == "echo:[4,5]");
        CHECK(server.request(2).lines() == std::vector<std::string>{"Host: 127.0.0.1:" + std::to_string(server.port),
                                                                    "Content-Type: application/json+protobuf", "Content-Length: 5",
                                                                    "Origin: https://aistudio.google.com"});
    }
    SECTION("without cookies for the host the Cookie header is left out, and a bare POST has no content type") {
        HttpSession empty(options());
        HttpRequest bare;
        bare.method = "POST";
        bare.url = server.url("/bare");
        bare.headers = {{"Cookie", ""}};
        bare.body = "";
        CHECK(empty.send(bare).status == 200);
        CHECK(server.request(2).lines() == std::vector<std::string>{"Host: 127.0.0.1:" + std::to_string(server.port), "Content-Length: 0"});
    }
    SECTION("a redirect is returned, not followed") {
        HttpRequest moved;
        moved.url = server.url("/moved");
        response = session.send(moved);
        CHECK(response.status == 302);
        CHECK(header_value(response.headers, "Location") == "https://accounts.google.com/ServiceLogin");
    }
    SECTION("requests from several threads share the session") {
        std::vector<std::future<std::string>> replies;
        for (int index = 0; index < 8; ++index)
            replies.push_back(std::async(std::launch::async, [&, index] {
                HttpRequest request;
                request.method = "POST";
                request.url = server.url("/rpc");
                request.body = std::to_string(index);
                return session.send(request).body;
            }));
        for (int index = 0; index < 8; ++index) CHECK(replies[index].get() == "echo:" + std::to_string(index));
    }
}

TEST_CASE("A streamed response is read as it arrives", "[firefox-http]") {
    std::promise<void> second;
    const auto second_sent = second.get_future().share();
    Server server([&](const Server::Request &request, tcp::socket &socket) {
        asio::write(socket, asio::buffer(std::string("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nContent-Type: text/plain\r\n\r\n")));
        if (request.request_line().starts_with("GET /large")) {
            // More than a stalled reader is allowed to hold.
            const std::string block(64 * 1024, 'x');
            for (int index = 0; index < 32; ++index) Server::chunk(socket, block);
        } else {
            Server::chunk(socket, "first");
            second_sent.wait();
            Server::chunk(socket, "second");
        }
        Server::chunk(socket, "");
    });
    HttpSession session(options());
    HttpRequest request;

    SECTION("piece by piece") {
        request.url = server.url("/stream");
        const auto exchange = session.open(request);
        CHECK(exchange->status() == 200);
        CHECK(header_value(exchange->headers(), "content-type") == "text/plain");
        CHECK_FALSE(exchange->read(0, 5s));
        CHECK(exchange->read(4, 5s) == std::string("firs"));
        CHECK(exchange->read(100, 5s) == std::string("t"));
        CHECK_FALSE(exchange->read(100, 50ms));
        second.set_value();
        CHECK(exchange->read(100, 5s) == std::string("second"));
        CHECK(exchange->read(100, 5s) == std::string());
        CHECK(exchange->read(0, 5s) == std::string());
        CHECK(exchange->read(100, 5s) == std::string());
    }
    SECTION("with a reader slower than the server") {
        second.set_value();
        request.url = server.url("/large");
        const auto exchange = session.open(request);
        std::this_thread::sleep_for(300ms);
        std::size_t total = 0;
        for (;;) {
            const auto bytes = exchange->read(32768, 5s);
            REQUIRE(bytes);
            if (bytes->empty()) break;
            REQUIRE(bytes->find_first_not_of('x') == std::string::npos);
            total += bytes->size();
        }
        CHECK(total == 32u * 64 * 1024);
    }
    SECTION("until its reader gives up") {
        request.url = server.url("/stream");
        std::stop_source source;
        const auto exchange = session.open(request);
        CHECK(exchange->read(100, 5s) == std::string("first"));
        std::jthread canceller([&] {
            std::this_thread::sleep_for(100ms);
            source.request_stop();
        });
        CHECK(error_of([&] { exchange->read(100, 10s, source.get_token()); }) == "499 cancelled");
        second.set_value();
    }
}

TEST_CASE("A session reports what kept a response from arriving", "[firefox-http]") {
    std::promise<void> release;
    const auto released = release.get_future().share();
    Server silent([&](const Server::Request &, tcp::socket &) { released.wait(); });
    HttpRequest request;
    request.url = silent.url("/");

    SECTION("no answer in time") {
        HttpSession session(options());
        CHECK(error_of([&] { session.open(request, {}, 200ms); }) == "504 upstream_timeout");
        CHECK(error_of([&] { session.send(request, {}, 200ms); }) == "504 upstream_timeout");
    }
    SECTION("a caller that cancels") {
        HttpSession session(options());
        std::stop_source source;
        std::jthread canceller([&] {
            std::this_thread::sleep_for(100ms);
            source.request_stop();
        });
        CHECK(error_of([&] { session.send(request, source.get_token()); }) == "499 cancelled");
        CHECK(error_of([&] { session.send(request, source.get_token()); }) == "499 cancelled");
    }
    SECTION("nothing listening") {
        unsigned short closed_port = 0;
        {
            asio::io_context io;
            tcp::acceptor acceptor(io, {asio::ip::address_v4::loopback(), 0});
            closed_port = acceptor.local_endpoint().port();
        }
        HttpSession direct(options());
        request.url = "http://127.0.0.1:" + std::to_string(closed_port) + "/";
        CHECK(error_of([&] { direct.send(request); }) == "502 network_failed");
        auto proxied_options = options();
        proxied_options.proxy = "http://127.0.0.1:" + std::to_string(closed_port);
        HttpSession proxied(std::move(proxied_options));
        request.url = silent.url("/");
        CHECK(error_of([&] { proxied.send(request); }) == "502 proxy_failed");
    }
    SECTION("proxy drops connection before tunnel") {
        Server dropping([](const Server::Request &, tcp::socket &socket) {
            boost::system::error_code ignored;
            socket.set_option(tcp::socket::linger(true, 0), ignored);
            socket.close(ignored);
        });
        auto proxied_options = options();
        proxied_options.proxy = dropping.url("");
        HttpSession proxied(std::move(proxied_options));
        request.url = "https://127.0.0.1:443/";
        CHECK(error_of([&] { proxied.send(request); }) == "502 proxy_failed");
    }
    SECTION("proxy drops after tunnel opens") {
        Server failing_after_connect([](const Server::Request &, tcp::socket &socket) {
            asio::write(socket, asio::buffer("HTTP/1.1 200 Connection established\r\n\r\n"));
            boost::system::error_code ignored;
            // Wait for the client's TLS ClientHello so curl has processed the 200 before RST arrives.
            std::array<char, 1> hello{};
            socket.read_some(asio::buffer(hello), ignored);
            socket.set_option(tcp::socket::linger(true, 0), ignored);
            socket.close(ignored);
        });
        auto proxied_options = options();
        proxied_options.proxy = failing_after_connect.url("");
        HttpSession proxied(std::move(proxied_options));
        request.url = "https://127.0.0.1:443/";
        CHECK(error_of([&] { proxied.send(request); }) == "502 network_failed");
    }
    SECTION("a scheme the session does not speak") {
        HttpSession session{HttpSession::Options{}};
        CHECK(error_of([&] { session.send(request); }) == "502 network_failed");
    }
    release.set_value();
}

TEST_CASE("Encoded responses are decoded", "[firefox-http]") {
    const auto codings = HttpSession::accept_encoding();
    REQUIRE_THAT(codings, ContainsSubstring("gzip, deflate"));
    // gzip of "hello".
    static constexpr unsigned char gzip[] = {0x1f, 0x8b, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0xcb, 0x48, 0xcd,
                                             0xc9, 0xc9, 0x07, 0x00, 0x86, 0xa6, 0x10, 0x36, 0x05, 0x00, 0x00, 0x00};
    Server server([](const Server::Request &, tcp::socket &socket) {
        Server::reply(socket, "200 OK", "Content-Encoding: gzip\r\n", std::string_view(reinterpret_cast<const char *>(gzip), sizeof gzip));
    });
    HttpSession session(options());
    HttpRequest request;
    request.url = server.url("/");
    request.headers = {{"Accept-Encoding", codings}};
    CHECK(session.send(request).body == "hello");
    CHECK(server.request(0).lines().back() == "Accept-Encoding: " + codings);

    SECTION("split across header-only write callbacks") {
        Server split([](const Server::Request &, tcp::socket &socket) {
            const std::string head = "HTTP/1.1 200 OK\r\nContent-Encoding: gzip\r\nContent-Length: " + std::to_string(sizeof gzip) + "\r\n\r\n";
            asio::write(socket, asio::buffer(head));
            // Writing just the 10-byte gzip header first can trigger a 0-byte decode callback.
            asio::write(socket, asio::buffer(gzip, 10));
            std::this_thread::sleep_for(30ms);
            asio::write(socket, asio::buffer(gzip + 10, sizeof gzip - 10));
        });
        HttpSession split_session(options());
        HttpRequest split_request;
        split_request.url = split.url("/");
        split_request.headers = {{"Accept-Encoding", codings}};
        CHECK(split_session.send(split_request).body == "hello");
    }
}

TEST_CASE("A response tells how its connection came about", "[firefox-http]") {
    Server server([](const Server::Request &, tcp::socket &socket) { Server::reply(socket, "200 OK", "", "ok"); });
    HttpSession session(options());
    HttpRequest request;
    request.url = server.url("/");
    // Without a proxy there is no tunnel to trace.
    request.trace_tunnel = true;
    const auto first = session.send(request);
    CHECK(first.protocol == "http/1.1");
    CHECK(first.timing.new_connection);
    CHECK(first.timing.connected >= first.timing.resolved);
    CHECK(first.timing.tunneled.count() == 0);
    // The connection is kept and used again.
    const auto second = session.send(request);
    CHECK(second.body == "ok");
    CHECK_FALSE(second.timing.new_connection);
}

TEST_CASE("HttpSession::start polls headers without a fixed timeout and integrates with run_generation",
          "[firefox-http][timeout]") {
    SECTION("poll_headers returns false until headers arrive, then populates status, headers and body") {
        std::promise<void> release_headers;
        const auto headers_gate = release_headers.get_future().share();
        Server server([&](const Server::Request &, tcp::socket &socket) {
            headers_gate.wait();
            Server::reply(socket, "200 OK", "Content-Type: text/plain\r\n", "hello");
        });
        HttpSession session(options());
        HttpRequest request;
        request.url = server.url("/delayed");
        auto exchange = session.start(request);
        CHECK_FALSE(exchange->poll_headers(80ms));
        release_headers.set_value();
        bool ready = false;
        for (int attempt = 0; attempt < 20 && !ready; ++attempt)
            ready = exchange->poll_headers(200ms);
        REQUIRE(ready);
        CHECK(exchange->poll_headers(0ms));
        CHECK(exchange->status() == 200);
        CHECK(header_value(exchange->headers(), "content-type") == "text/plain");
        CHECK(exchange->read(100, 5s) == std::string("hello"));
        CHECK(exchange->read(100, 5s) == std::string());
    }

    SECTION("poll_headers cancels promptly while headers are pending") {
        std::promise<void> release;
        const auto released = release.get_future().share();
        Server silent([&](const Server::Request &, tcp::socket &) { released.wait(); });
        HttpSession session(options());
        HttpRequest request;
        request.url = silent.url("/hang");
        std::stop_source stop;
        auto exchange = session.start(request, stop.get_token());
        std::jthread canceller([&] {
            std::this_thread::sleep_for(80ms);
            stop.request_stop();
        });
        const auto started = Clock::now();
        CHECK(error_of([&] { (void)exchange->poll_headers(5s, stop.get_token()); }) == "499 cancelled");
        CHECK(Clock::now() - started < 1s);
        release.set_value();
    }

    SECTION("run_generation enforces response_header_seconds over live HTTP and respects updated limits") {
        const auto payload = generation_fixture::stream(generation_fixture::reply("live-ok", 2, 1));
        Server server([&](const Server::Request &req, tcp::socket &socket) {
            if (req.request_line().starts_with("POST /slow-headers")) {
                std::this_thread::sleep_for(1300ms);
                Server::reply(socket, "200 OK", "Content-Type: application/json\r\n", payload);
                return;
            }
            asio::write(socket, asio::buffer(std::string(
                                    "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nContent-Type: application/json\r\n\r\n")));
            const auto half = payload.size() / 2;
            Server::chunk(socket, std::string_view(payload).substr(0, half));
            std::this_thread::sleep_for(1300ms);
            Server::chunk(socket, std::string_view(payload).substr(half));
            Server::chunk(socket, "");
        });
        HttpSession session(options());
        const auto prompt_json = json::parse(
            R"({"contents":[{"parts":[{"text":"hi"}]}]})");
        const auto run_http = [&](std::string path, const Limits &limits, bool streaming) {
            const auto req = normalize_gemini("gemini-3.1-flash-lite-preview", prompt_json.as_object(),
                                              streaming, Config{});
            std::unique_ptr<browser_detail::HttpExchange> exchange;
            bool headers_ready = false;
            bool done = false;
            long status = 0;
            std::uint64_t seq = 0;
            browser_detail::GenerationIO io;
            io.encode = [&](std::string_view) { return std::string("[]"); };
            io.start = [&](std::string_view body, const std::function<void()> &check) {
                check();
                headers_ready = false;
                done = false;
                status = 0;
                seq = 0;
                HttpRequest upload;
                upload.method = "POST";
                upload.url = server.url(path);
                upload.body = std::string(body);
                exchange = session.start(std::move(upload));
            };
            io.next = [&](std::uint64_t) -> json::value {
                if (!done && exchange && !headers_ready) {
                    if (!exchange->poll_headers(200ms)) {
                        return json::object{{"pending", nullptr}, {"done", false}, {"status", 0},
                                            {"error", ""}, {"benefitTier", "pro"}};
                    }
                    headers_ready = true;
                    status = exchange->status();
                }
                json::object state{{"pending", nullptr}, {"done", done}, {"status", status},
                                   {"error", ""}, {"benefitTier", "pro"}};
                if (done || !exchange) {
                    state["done"] = true;
                    return state;
                }
                const auto bytes = exchange->read(32768, 200ms);
                if (!bytes) return state;
                if (bytes->empty()) {
                    exchange.reset();
                    done = true;
                    state["done"] = true;
                    return state;
                }
                state["pending"] = json::object{{"sequence", static_cast<std::int64_t>(++seq)},
                                                {"bytes", generation_fixture::base64(*bytes)}};
                return state;
            };
            std::vector<GenerationEvent> events;
            browser_detail::run_generation(
                req, limits, false, io, [&](GenerationEvent event) { events.push_back(std::move(event)); },
                {});
            return events;
        };

        Limits tight;
        tight.response_header_seconds = 1;
        tight.generation_seconds = 10;
        tight.stream_idle_seconds = 10;
        CHECK(error_of([&] { (void)run_http("/slow-headers", tight, false); }) == "504 upstream_timeout");

        Limits relaxed = tight;
        relaxed.response_header_seconds = 4;
        CHECK_FALSE(run_http("/slow-headers", relaxed, false).empty());

        // Headers arrive promptly, while the body takes longer than response_header_seconds.
        CHECK_FALSE(run_http("/slow-body", tight, false).empty());
        CHECK_FALSE(run_http("/slow-body", tight, true).empty());
    }
}

TEST_CASE("firefox_http 502 error messages redact raw proxy address details and public_only blocks private targets",
          "[firefox-http][security]") {
    unsigned short closed_port = 0;
    {
        asio::io_context io;
        tcp::acceptor acceptor(io, {asio::ip::address_v4::loopback(), 0});
        closed_port = acceptor.local_endpoint().port();
    }
    const std::string port_str = std::to_string(closed_port);

    auto proxied_options = options();
    proxied_options.proxy = "http://127.0.0.1:" + port_str;
    HttpSession proxied(std::move(proxied_options));
    HttpRequest req;
    req.url = "https://example.invalid/";
    try {
        (void)proxied.send(req, {}, 5s);
        FAIL("Expected proxy_failed error");
    } catch (const Error &error) {
        CHECK(error.status == 502);
        CHECK(error.code == "proxy_failed");
        CHECK(error.phase == "proxy_connect");
        CHECK(error.network_detail == "proxy_connect");
        const std::string msg(error.what());
        CHECK(msg.find(port_str) == std::string::npos);
        CHECK(msg.find("127.0.0.1") == std::string::npos);
    }

    // public_only blocks non-HTTPS and non-public/loopback/private URLs in both direct & proxied sessions.
    HttpSession direct(options());
    for (const auto *blocked_url : {"http://example.com/a.png",
                                    "https://127.0.0.1/a.png",
                                    "https://10.0.0.1/a.png",
                                    "https://169.254.169.254/latest/meta-data/",
                                    "https://[::1]/a.png",
                                    "https://localhost/a.png",
                                    "https://sub.localhost/a.png",
                                    "https://2130706433/a.png",
                                    "https://0x7f000001/a.png"}) {
        HttpRequest pub;
        pub.url = blocked_url;
        pub.public_only = true;
        CHECK(error_of([&] { (void)direct.send(pub, {}, 2s); }) == "502 network_failed");
        CHECK(error_of([&] { (void)proxied.send(pub, {}, 2s); }) == "502 network_failed");
    }
}
