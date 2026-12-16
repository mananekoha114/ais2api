// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/backend.hpp"
#include "ais2api/continuation.hpp"
#include "ais2api/diagnostics.hpp"
#include "ais2api/logs.hpp"
#include "ais2api/runtime.hpp"
#include "ais2api/pricing.hpp"
#include "browser_generation_fixture.hpp"
#include <boost/asio.hpp>
#include <boost/beast.hpp>
#include <catch2/catch_test_macros.hpp>
#include <sqlite3.h>
#include <array>
#include <algorithm>
#include <atomic>
#include <cstdlib>
#include <fstream>
#include <functional>
#include <iterator>
#include <memory>
#include <mutex>
#include <set>
#include <thread>
#include <tuple>

using namespace ais2api;
namespace net = boost::asio;
namespace http = boost::beast::http;
using tcp = net::ip::tcp;
using namespace std::chrono_literals;

namespace {
json::object text_event(std::string text) {
    json::array parts;
    parts.push_back(json::object{{"text", std::move(text)}});
    json::array candidates;
    candidates.push_back(json::object{
        {"index", 0}, {"content", json::object{{"role", "model"}, {"parts", parts}}}});
    return {{"candidates", candidates}, {"responseId", "synthetic-response"}};
}

json::object finish_event() {
    json::array candidates;
    candidates.push_back(json::object{{"index", 0}, {"finishReason", "STOP"}});
    return {{"candidates", candidates},
            {"usageMetadata", json::object{{"promptTokenCount", 4},
                                           {"candidatesTokenCount", 3},
                                           {"totalTokenCount", 7}}}};
}

struct BackendState {
    std::atomic<unsigned> calls{0};
    std::atomic<unsigned> rounds{0};
    std::atomic<bool> cancelled{false};
    std::atomic<bool> continue_stream{false};
    std::atomic<bool> stream_continued{false};
    std::atomic<bool> continuation_denied{false};
    std::mutex mutex;
    json::object request;
    json::array wire;
    std::string account_id;
    std::vector<std::string> attempted_accounts;
    std::vector<std::string> generation_bodies;
    std::vector<std::string> probed_accounts;
    std::atomic<unsigned> session_resets{0};
    std::atomic<unsigned> browser_closes{0};
    std::atomic<bool> browser_running{false};
    std::atomic<unsigned> idle_checks{0};
    std::atomic<unsigned> idle_releases{0};
    std::atomic<unsigned> template_clears{0};
    std::atomic<unsigned> stream_aborts{0};
    // synthetic-agent: the file its Read call names, and where to dump the
    // lowered requests (both empty unless the [.agent-server] case sets them).
    std::string agent_file;
    fs::path agent_dump;
};

// A scripted two-step agent for checking real clients end to end: with a Read
// tool declared and no tool result yet, it thinks and calls Read; otherwise it
// answers with every thought signature the request carried back.
void agent_reply(const Request &request, BackendState &state, const EventSink &emit) {
    const auto &contents = request.gemini.at("contents").as_array();
    std::vector<std::string> signatures;
    std::string result;
    for (const auto &turn : contents)
        for (const auto &part : turn.at("parts").as_array()) {
            auto &object = part.as_object();
            if (auto *signature = object.if_contains("thoughtSignature"))
                signatures.emplace_back(signature->as_string());
            if (auto *response = object.if_contains("functionResponse"))
                result = json::serialize(response->at("response")).substr(0, 60);
        }
    bool read = false;
    if (auto *tools = request.gemini.if_contains("tools"))
        for (const auto &tool : tools->as_array())
            if (auto *declarations = tool.as_object().if_contains("functionDeclarations"))
                for (const auto &declaration : declarations->as_array())
                    read = read || declaration.at("name") == "Read";
    const auto &last = contents.back().at("parts").as_array();
    const bool answered = std::any_of(last.begin(), last.end(), [](const json::value &part) {
        return part.as_object().contains("functionResponse");
    });
    const auto turn = std::to_string(contents.size());
    auto event = [](json::array parts) {
        json::array candidates;
        candidates.push_back(json::object{
            {"index", 0}, {"content", json::object{{"role", "model"}, {"parts", std::move(parts)}}}});
        return json::object{{"candidates", std::move(candidates)}, {"responseId", "synthetic-agent"}};
    };
    emit(event({json::object{{"text", "Planning turn " + turn}, {"thought", true}}}));
    if (read && !answered) {
        emit(event({json::object{{"functionCall", {{"name", "Read"}, {"args", {{"file_path", state.agent_file}}}}},
                                 {"thoughtSignature", "agent-call-" + turn}}}));
    } else {
        std::string seen;
        for (const auto &signature : signatures) seen += (seen.empty() ? "" : ", ") + signature;
        emit(event({json::object{{"text", "Signatures returned: [" + seen + "]."}}}));
        if (!result.empty()) emit(event({json::object{{"text", " Tool result: " + result}}}));
        emit(event({json::object{{"text", ""}, {"thoughtSignature", "agent-answer-" + turn}}}));
    }
    emit(finish_event());
}

class SyntheticBackend final : public GenerationBackend {
public:
    explicit SyntheticBackend(std::shared_ptr<BackendState> state) : state_(std::move(state)) {}

    void generate(const Request& request, const Account& account, const EventSink& emit,
                  std::stop_token cancel) override {
        const auto attempt = state_->calls.fetch_add(1) + 1;
        state_->browser_running = true;
        {
            std::lock_guard lock(state_->mutex);
            state_->request = request.gemini;
            state_->wire = encode_request(request, {}, "!synthetic");
            state_->account_id = account.id;
            state_->attempted_accounts.push_back(account.id);
            if (!state_->agent_dump.empty())
                atomic_write(state_->agent_dump / ("request-" + std::to_string(attempt) + ".json"),
                             json::serialize(request.gemini), false);
        }
        if (request.model == "synthetic-agent") return agent_reply(request, *state_, emit);
        if ((request.model == "synthetic-route-retry" && attempt < 3) || request.model == "synthetic-route-always")
            throw Error(404, "transient_rpc_route", "Synthetic upstream routing failure");
        if ((request.model == "synthetic-empty-once" && attempt == 1) || request.model == "synthetic-empty-always")
            throw Error(502, "upstream_no_content", "Synthetic empty response");
        if (request.model == "synthetic-ordinary-not-found")
            throw Error(404, "upstream_error", "Synthetic model missing");
        if (request.model == "synthetic-unknown-tier")
            throw Error(403, "benefit_tier_unconfirmed", "Synthetic unknown account benefit");
        // Failure modes for the account recovery policy (`-once` fails only the
        // first attempt; others fail every attempt).
        if ((request.model == "synthetic-permission-once" && attempt == 1) || request.model == "synthetic-permission-always")
            throw Error(403, "permission_denied", "Synthetic BotGuard rejection");
        if (request.model == "synthetic-upstream-auth")
            throw Error(401, "upstream_auth", "Synthetic RPC authentication failure");
        if (request.model == "synthetic-session-expired")
            throw Error(401, "session_expired", "Synthetic sign-in redirect");
        if (request.model == "synthetic-identity-mismatch")
            throw Error(401, "identity_mismatch", "Synthetic different Google account");
        if ((request.model == "synthetic-server-error-once" && attempt == 1) || request.model == "synthetic-server-error-always")
            throw Error(503, "upstream_error", "Synthetic overloaded upstream");
        if ((request.model == "synthetic-incompatible-once" && attempt == 1) || request.model == "synthetic-incompatible-always")
            throw Error(502, "browser_incompatible", "Synthetic page bridge failure");
        if (request.model == "synthetic-model-rate" && attempt == 1) {
            Error error(429, "rate_limit", "Synthetic model quota");
            error.quota_scope = "minute";
            throw error;
        }
        if (request.model.starts_with("gemini-4-synthetic-continuation")) {
            namespace gf = generation_fixture;
            std::stop_callback on_cancel(cancel, [state = state_] { state->cancelled = true; });
            gf::Script script;
            if (request.model.starts_with("gemini-4-synthetic-continuation-denied-")) {
                script.attempts = {gf::first(), {gf::denied()}, gf::last()};
                if (request.model.ends_with("-twice"))
                    script.attempts.insert(script.attempts.begin() + 2,
                                           std::vector<json::value>{gf::denied()});
                if (request.model.ends_with("-always"))
                    script.attempts[2] = {gf::denied()};
                else if (request.model.ends_with("-partial")) {
                    auto closed = gf::done();
                    closed["error"] = "ERR_CONNECTION_CLOSED";
                    script.attempts[2] = {
                        gf::pending(gf::stream(gf::reply("world", 1, 0, {}, 77744))), closed};
                }
            } else {
                if (request.model.ends_with("-retry") && attempt == 1)
                    throw Error(404, "transient_rpc_route", "Synthetic first attempt failed");
                const unsigned rounds = request.model.ends_with("-three") ? 3 : 2;
                for (unsigned round = 0; round < rounds; ++round) {
                    const auto prompt = 44976 + round * 32768;
                    const bool last = round + 1 == rounds;
                    auto terminal =
                        gf::reply("", last ? 11955 : 32768, last ? 1 : 2,
                                  !last && !request.model.ends_with("-missing")
                                      ? "private-synthetic-checkpoint-" + std::to_string(round)
                                      : "",
                                  prompt);
                    terminal.at(0).at(0).as_array()[0] = nullptr;
                    auto text = gf::reply(round ? round == 1 ? "world" : "!" : "hello ", 0, 0);
                    text[2] = nullptr;
                    text[7] = "synthetic-response";
                    // Split before usage/checkpoint delivery so disconnects can
                    // still interrupt an unfinished round after its text arrives.
                    auto prefix = ")]}'\n[[" + json::serialize(text) + ",";
                    auto suffix = json::serialize(json::array{
                                      nullptr, nullptr, json::array{prompt, 100, prompt + 100}}) +
                                  "," + json::serialize(terminal) + "]]";
                    script.attempts.push_back(
                        {gf::pending(prefix), gf::pending(suffix, 2), gf::done()});
                }
            }
            script.before_next = [&](std::size_t round, std::size_t position) {
                if (position != 1)
                    return;
                if (!round && request.model.ends_with("-gated")) {
                    const auto deadline = Clock::now() + 5s;
                    while (!state_->continue_stream.load()) {
                        check_cancel(cancel);
                        if (Clock::now() > deadline)
                            throw Error(504, "synthetic_gate_timeout", "Client gate timed out");
                        std::this_thread::sleep_for(5ms);
                    }
                    state_->stream_continued = true;
                }
                if (round && request.model.ends_with("-failed"))
                    throw Error(502, "synthetic_continuation_failure",
                                "Synthetic continuation failed");
            };
            auto io = script.io(request);
            auto start = io.start;
            io.start = [&, start](std::string_view body, const std::function<void()> &check) {
                start(body, check);
                ++state_->rounds;
                std::lock_guard lock(state_->mutex);
                state_->generation_bodies.emplace_back(body);
            };
            auto next = io.next;
            io.next = [&, next](std::uint64_t acknowledgment) {
                auto value = next(acknowledgment);
                if (value.at("status") == 403)
                    state_->continuation_denied = true;
                return value;
            };
            return browser_detail::run_generation(
                request, config_.limits, config_.continuation_retry_enabled, io, emit, cancel);
        }
        if (request.model == "synthetic-cancel") {
            // emit waits for downstream acknowledgment and may itself throw on
            // disconnect. Observe cancellation before publishing the first event
            // so both that race and cancellation during the wait are recorded.
            std::stop_callback on_cancel(cancel, [state = state_] { state->cancelled = true; });
            emit(text_event("hello "));
            const auto deadline = Clock::now() + 3s;
            while (!cancel.stop_requested() && Clock::now() < deadline)
                std::this_thread::sleep_for(5ms);
            check_cancel(cancel);
            throw Error(504, "synthetic_cancel_timeout", "Cancellation did not reach backend");
        }
        if (request.model == "synthetic-gated-stream") {
            emit(text_event("hello "));
            const auto deadline = Clock::now() + 10s;
            while (!state_->continue_stream.load()) {
                check_cancel(cancel);
                if (Clock::now() >= deadline)
                    throw Error(504, "synthetic_gate_timeout", "Client did not receive the first SSE event");
                std::this_thread::sleep_for(5ms);
            }
            state_->stream_continued = true;
            emit(text_event("world"));
            emit(finish_event());
            return;
        }
        if (request.model == "synthetic-native-parts") {
            auto thought = text_event("thinking");
            thought.at("candidates").as_array()[0].as_object().at("content").as_object()
                .at("parts").as_array()[0].as_object()["thought"] = true;
            emit(thought);
            emit(text_event("answer"));
            auto signature = text_event("");
            signature.at("candidates").as_array()[0].as_object().at("content").as_object()
                .at("parts").as_array()[0].as_object()["thoughtSignature"] = "synthetic-original-signature";
            emit(signature);
            emit(finish_event());
            return;
        }
        if (request.model == "synthetic-responses-tools") {
            auto calls = text_event("");
            calls.at("candidates").as_array()[0].as_object().at("content").as_object()["parts"] =
                json::array{json::object{{"functionCall", {{"name", "lookup"}, {"args", {{"q", "test"}}}}},
                                         {"thoughtSignature", "synthetic-tool-signature"}}};
            emit(calls);
            emit(finish_event());
            return;
        }
        if (request.model == "gemini-4-synthetic-overrun") {
            // The final round reports one token beyond the caller's total budget.
            namespace gf = generation_fixture;
            gf::Script script;
            script.attempts = {gf::response(gf::reply("hello", 1001, 1))};
            return browser_detail::run_generation(request, config_.limits, true,
                                                  script.io(request), emit, cancel);
        }
        if (request.model == "gemini-4-hang-blocked-complete" ||
            request.model == "gemini-4-hang-blocked-open") {
            namespace gf = generation_fixture;
            const bool close_outer = request.model == "gemini-4-hang-blocked-complete";
            const auto first_chunk = ")]}'\n[[" + json::serialize(gf::reply("partial ", 2, 0));
            const auto second_chunk =
                "," + json::serialize(gf::reply("", 4, 8)) + (close_outer ? "]]" : "");
            std::size_t step = 0;
            browser_detail::GenerationIO io;
            io.encode = [&request](std::string_view checkpoint) {
                return json::serialize(
                    encode_request(request, {}, "!synthetic-snapshot", "UTC", checkpoint));
            };
            io.start = [&step](std::string_view, const std::function<void()> &check) {
                step = 0;
                check();
            };
            io.next = [&step, &first_chunk, &second_chunk](std::uint64_t) -> json::value {
                if (step == 0) {
                    ++step;
                    return gf::pending(first_chunk, 1);
                }
                if (step == 1) {
                    ++step;
                    return gf::pending(second_chunk, 2);
                }
                std::this_thread::sleep_for(10ms);
                return json::object{{"pending", nullptr},
                                    {"done", false},
                                    {"status", 200},
                                    {"benefitTier", "pro"}};
            };
            io.abort = [state = state_] { ++state->stream_aborts; };
            io.completed = [] {};
            return browser_detail::run_generation(
                request, config_.limits, true, io, emit, cancel,
                browser_detail::StreamDrainPolicy{60ms, 100ms});
        }
        if (request.model.starts_with("gemini-4-synthetic-limit")) {
            // AI Studio's failure once output passes its per-request limit.
            emit(text_event("hello "));
            const auto output = request.model.ends_with("-early") ? 100 : 32000;
            emit(json::object{{"usageMetadata", json::object{{"promptTokenCount", 4},
                                                             {"candidatesTokenCount", output},
                                                             {"totalTokenCount", output + 4}}}});
            throw Error(500, "upstream_internal", "Internal error encountered.");
        }
        if (request.model == "synthetic-prompt-blocked-prohibited" ||
            request.model == "gemini-4-prompt-blocked-prohibited" ||
            request.model == "synthetic-prompt-blocked-other" ||
            request.model == "synthetic-prompt-blocked-unknown" ||
            request.model == "synthetic-prompt-blocked-midstream" ||
            request.model == "gemini-4-prompt-blocked-midstream" ||
            request.model == "synthetic-prompt-unblocked-incomplete") {
            NativeContinuation continuation(request, {}, cancel);
            const auto ratings = json::parse("[[7,1]]");
            if (request.model == "synthetic-prompt-blocked-prohibited" ||
                request.model == "gemini-4-prompt-blocked-prohibited") {
                continuation.push(
                    decode_chunk(json::array{
                        nullptr,
                        json::array{4, ratings, "Blocked by policy"},
                        json::array{10, 0, 10}, nullptr, nullptr, nullptr, nullptr, "resp-pb"}),
                    emit);
            } else if (request.model == "synthetic-prompt-blocked-other") {
                continuation.push(
                    decode_chunk(json::array{
                        nullptr, json::array{2, nullptr, "Blocked other"}, json::array{10, 0, 10}}),
                    emit);
            } else if (request.model == "synthetic-prompt-blocked-unknown") {
                continuation.push(
                    decode_chunk(json::array{nullptr, json::array{99}, json::array{10, 0, 10}}),
                    emit);
            } else if (request.model == "synthetic-prompt-blocked-midstream" ||
                       request.model == "gemini-4-prompt-blocked-midstream") {
                const auto thought_wire = json::parse(
                    "[[[[[[null,\"thinking\",null,null,null,null,null,null,null,null,null,null,1]],\"model\"]]]]");
                const auto text_wire = json::parse("[[[[[[null,\"partial\"]],\"model\"]]]]");
                continuation.push(decode_chunk(thought_wire), emit);
                continuation.push(decode_chunk(text_wire), emit);
                json::array usage(10);
                usage[0] = 10;
                usage[1] = 3;
                usage[2] = 15;
                usage[9] = 2;
                continuation.push(
                    decode_chunk(json::array{
                        nullptr, json::array{4, nullptr, "Mid-stream block"}, std::move(usage)}),
                    emit);
            } else {
                continuation.push(
                    decode_chunk(json::array{
                        nullptr, json::array{0, ratings}}),
                    emit);
            }
            (void)continuation.finish(emit);
            return;
        }
        if (request.model == "synthetic-slow" || request.model == "synthetic-slow-error") {
            // Longer than two 1-second keepalive intervals.
            std::stop_callback on_cancel(cancel, [state = state_] { state->cancelled = true; });
            emit(text_event("hello "));
            for (const auto until = Clock::now() + 2500ms; Clock::now() < until;) {
                check_cancel(cancel);
                std::this_thread::sleep_for(5ms);
            }
            if (request.model == "synthetic-slow-error")
                throw Error(502, "synthetic_upstream_failure", "Synthetic failure after a long wait");
            emit(text_event("world"));
            emit(finish_event());
            return;
        }
        emit(text_event("hello "));
        if (request.model == "synthetic-unfinished") return;
        if (request.model == "synthetic-after-content-error")
            throw Error(502, "synthetic_upstream_failure", "Synthetic failure after content");
        emit(text_event("world"));
        auto finished = finish_event();
        if (request.model == "synthetic-length")
            finished.at("candidates").as_array()[0].as_object()["finishReason"] = "MAX_TOKENS";
        if (request.model == "synthetic-blocked")
            finished.at("candidates").as_array()[0].as_object()["finishReason"] = "PROHIBITED_CONTENT";
        if (request.model == "synthetic-unspecified")
            finished.at("candidates").as_array()[0].as_object()["finishReason"] = "FINISH_REASON_UNSPECIFIED";
        emit(finished);
    }

    json::array models(const Account &, std::stop_token = {}) override { return {}; }
    json::object probe(const Account& account, std::stop_token cancel = {}) override {
        check_cancel(cancel);
        {
            std::lock_guard lock(state_->mutex);
            state_->probed_accounts.push_back(account.id);
        }
        if (account.name == "Synthetic first")
            throw Error(401, "session_expired", "Synthetic account session expired");
        return {{"ok", true}, {"status", "ok"}};
    }
    json::object diagnostics() override { return {{"synthetic", true}}; }
    void reconfigure(const Config& config) override { config_ = config; }
    void close() override { ++state_->browser_closes; }
    bool release_idle() override {
        ++state_->idle_checks;
        if (!state_->browser_running.exchange(false)) return false;
        ++state_->idle_releases;
        return true;
    }
    void reset_session() override { ++state_->session_resets; }
    void clear_template() override { ++state_->template_clears; }

private:
    std::shared_ptr<BackendState> state_;
    Config config_;
};

void receive_timeout(tcp::socket& socket) {
#ifdef _WIN32
    DWORD timeout = 5000;
#else
    timeval timeout{5, 0};
#endif
    if (::setsockopt(socket.native_handle(), SOL_SOCKET, SO_RCVTIMEO,
                     reinterpret_cast<const char*>(&timeout), sizeof(timeout)) != 0)
        throw std::runtime_error("Cannot configure integration-test receive timeout");
}

struct GenerationServer {
    fs::path directory = fs::temp_directory_path() / ("ais2api-generation-" + random_hex(10));
    Config config;
    std::string key;
    std::shared_ptr<BackendState> state = std::make_shared<BackendState>();
    std::jthread thread;
    std::atomic<bool> failed{false};

    explicit GenerationServer(bool browser_file_present = false, unsigned browser_idle_seconds = 0,
                              unsigned queue_size = 8, unsigned queue_seconds = 5,
                              unsigned generation_seconds = 5,
                              const std::function<void(Config &)> &customize = {}) {
        net::io_context io;
        tcp::acceptor available(io, {tcp::v4(), 0});
        config.port = available.local_endpoint().port();
        available.close();
        config.data_dir = directory / "data";
        config.config_file = directory / "config.json";
        // This is only a regular-file prerequisite for /ready. The injected
        // backend never launches this executable or prepares a real browser.
        if (browser_file_present) config.browser_executable = executable_path();
        config.limits.request_bytes = 16384;
        config.limits.object_bytes = 32768;
        config.limits.relay_bytes = 1024;
        config.limits.queue_seconds = queue_seconds;
        config.limits.queue_size = queue_size;
        config.limits.generation_seconds = generation_seconds;
        config.limits.stream_idle_seconds = generation_seconds;
        config.limits.max_attempts = 3;
        config.browser_idle_seconds = browser_idle_seconds;
        config.catalogs.pricing_url.clear();
        config.catalogs.quota_url.clear();
        if (customize) customize(config);
        fs::create_directories(directory);
        key = "generation-test-" + random_hex(24);
        config.api_key = key;
        config.admin_key = key;
        atomic_write(config.config_file, json::serialize(config.to_json()), true);
        {
            Store store(config.data_dir);
            // Two healthy accounts ensure an erroneous retry has somewhere to go.
            store.import_accounts(json::value("SAPISID=synthetic-first-account"), "Synthetic first");
            store.import_accounts(json::value("SAPISID=synthetic-second-account"), "Synthetic second");
        }
        auto backend = std::make_unique<SyntheticBackend>(state);
        thread = std::jthread([this, backend = std::move(backend)]() mutable {
            try { serve_with_backend(config, std::move(backend)); }
            catch (...) { failed = true; }
        });
        bool ready = false;
        // Sanitizer builds on shared runners can take seconds to start.
        for (const auto deadline = Clock::now() + 30s; Clock::now() < deadline && !failed;) {
            try { ready = bool_or(local_call(config, {{"command", "status"}}), "running"); }
            catch (const Error&) {}
            if (ready) break;
            std::this_thread::sleep_for(20ms);
        }
        if (!ready) {
            try { local_call(config, {{"command", "stop"}}); } catch (...) {}
            if (thread.joinable()) thread.join();
            throw std::runtime_error("Synthetic generation service did not become ready");
        }
    }

    ~GenerationServer() {
        try { local_call(config, {{"command", "stop"}}); } catch (...) {}
        if (thread.joinable()) thread.join();
        std::error_code error;
        fs::remove_all(directory, error);
    }

    http::request<http::string_body> request(std::string target, std::string body) const {
        http::request<http::string_body> result(http::verb::post, target, 11);
        result.set(http::field::host, "127.0.0.1");
        result.set(http::field::content_type, "application/json");
        result.set(http::field::authorization, "Bearer " + key);
        result.body() = std::move(body);
        result.prepare_payload();
        return result;
    }

    http::response<http::string_body> call(std::string target, std::string body,
                                         http::verb method = http::verb::post,
                                         std::string auth_header = "Authorization") {
        net::io_context io;
        tcp::socket socket(io);
        socket.connect({net::ip::make_address("127.0.0.1"), config.port});
        receive_timeout(socket);
        auto outgoing = request(std::move(target), std::move(body));
        outgoing.method(method);
        if (auth_header != "Authorization") {
            outgoing.erase(http::field::authorization);
            if (!auth_header.empty()) outgoing.set(auth_header, key);
        }
        http::write(socket, outgoing);
        boost::beast::flat_buffer input;
        http::response_parser<http::string_body> parser;
        parser.body_limit(65536);
        http::read(socket, input, parser);
        return parser.release();
    }
};

std::vector<std::string> sse_records(std::string_view body) {
    std::vector<std::string> records;
    std::size_t offset = 0;
    while (offset < body.size()) {
        auto end = body.find("\n\n", offset);
        if (end == std::string_view::npos) throw std::runtime_error("Truncated SSE record");
        auto record = body.substr(offset, end - offset);
        if (!record.starts_with("data: ")) throw std::runtime_error("Unexpected SSE record type");
        records.emplace_back(record.substr(6));
        offset = end + 2;
    }
    return records;
}
json::array finished_history(GenerationServer &server) {
    Store store(server.config.data_dir);
    auto deadline = Clock::now() + 3s;
    json::array rows;
    do {
        rows = store.requests({}).at("records").as_array();
        if (!rows.empty() && std::all_of(rows.begin(), rows.end(), [](const json::value &r) {
            auto state = string_or(r.as_object(), "status");
            return state == "succeeded" || state == "failed" || state == "cancelled" || state == "interrupted";
        })) return rows;
        std::this_thread::sleep_for(5ms);
    } while (Clock::now() < deadline);
    throw std::runtime_error("Synthetic requests did not reach terminal history states");
}

json::object await_operation(const Config& config, const json::object& queued) {
    const auto id = string_or(queued, "operation_id");
    if (id.empty()) throw std::runtime_error("Probe did not return an operation id");
    const auto deadline = Clock::now() + 3s;
    while (Clock::now() < deadline) {
        auto result = local_call(config, {{"command", "operation.status"}, {"id", id}});
        const auto status = string_or(result, "status");
        if (status == "done" || status == "failed") return result;
        std::this_thread::sleep_for(10ms);
    }
    throw std::runtime_error("Synthetic probe operation did not complete");
}
}

TEST_CASE("Cherry style schemas reach the backend across Gemini Chat and Responses in unary and SSE", "[generation][http][schema]") {
    GenerationServer server;
    auto schema = json::parse(R"({"type":"object","title":"Search input","$defs":{"Query":{"type":"string","default":"hello"}},"properties":{"query":{"$ref":"#/$defs/Query"}},"required":["query"],"additionalProperties":false})");
    for (bool streaming : {false, true}) {
        for (auto protocol : {"gemini", "chat", "responses"}) {
            const std::string kind(protocol);
            json::object body;
            std::string route;
            if (kind == "gemini") {
                body = {{"contents", json::parse(R"([{"parts":[{"text":"hello"}]}])")},
                        {"tools", json::array{json::object{{"functionDeclarations", json::array{json::object{{"name", "search"}, {"parametersJsonSchema", schema}}}}}}},
                        {"generationConfig", json::object{{"responseMimeType", "application/json"}, {"responseJsonSchema", schema}}}};
                route = "/v1beta/models/synthetic-schema:" + std::string(streaming ? "streamGenerateContent?alt=sse" : "generateContent");
            } else if (kind == "chat") {
                body = {{"model", "synthetic-schema"}, {"stream", streaming},
                        {"messages", json::parse(R"([{"role":"user","content":"hello"}])")},
                        {"tools", json::array{json::object{{"type", "function"}, {"function", json::object{{"name", "search"}, {"parameters", schema}, {"strict", false}}}}}},
                        {"response_format", json::object{{"type", "json_schema"}, {"json_schema", json::object{{"name", "answer"}, {"strict", false}, {"schema", schema}}}}}};
                route = "/v1/chat/completions";
            } else {
                body = {{"model", "synthetic-schema"}, {"stream", streaming}, {"input", "hello"},
                        {"tools", json::array{json::object{{"type", "function"}, {"name", "search"}, {"parameters", schema}, {"strict", false}}}},
                        {"text", json::object{{"format", json::object{{"type", "json_schema"}, {"name", "answer"}, {"strict", false}, {"schema", schema}}}}}};
                route = "/v1/responses";
            }
            INFO(kind << ", stream=" << streaming);
            auto response = server.call(route, json::serialize(body));
            REQUIRE(response.result_int() == 200);
            REQUIRE(response[http::field::content_type].starts_with(streaming ? "text/event-stream" : "application/json"));
            std::lock_guard lock(server.state->mutex);
            const auto &wire = server.state->wire;
            const auto &parameters = wire[6].as_array()[0].as_array()[1].as_array()[0].as_array()[2];
            REQUIRE(parameters == wire[3].as_array()[8]);
            REQUIRE(parameters.as_array()[0] == 6);
            REQUIRE(parameters.as_array()[6].as_array()[0].as_array()[0] == "query");
            REQUIRE(parameters.as_array().size() <= 23);
        }
    }
    REQUIRE(server.state->calls == 6);
}

TEST_CASE("Compatibility config reload changes all data APIs without restarting", "[generation][http][compat]") {
    GenerationServer server;
    auto chat = json::parse(R"({"model":"synthetic-schema","messages":[{"role":"user","content":"hello"}],"parallel_tool_calls":false,"tool_choice":"required","response_format":{"type":"json_schema","json_schema":{"name":"reply","strict":true,"schema":{"type":"object","properties":{"n":{"type":"number","multipleOf":2}}}}}})").as_object();
    REQUIRE(server.call("/v1/chat/completions", json::serialize(chat)).result_int() == 400);
    REQUIRE(server.state->calls == 0);
    server.config.ignore_unsupported_parameters = true;
    atomic_write(server.config.config_file, json::serialize(server.config.to_json()), true);
    auto reload = local_call(server.config, {{"command", "config.reload"}});
    REQUIRE(reload.at("status") == "reloaded");
    for (bool streaming : {false, true}) {
        chat["stream"] = streaming;
        REQUIRE(server.call("/v1/chat/completions", json::serialize(chat)).result_int() == 200);
        auto responses = json::parse(R"({"model":"synthetic-schema","input":"hello","store":true,"background":true,"previous_response_id":"resp_old","parallel_tool_calls":false,"tools":[{"type":"web_search"}],"tool_choice":"required","text":{"format":{"type":"json_schema","name":"reply","strict":true,"schema":{"type":"string"}}}})").as_object();
        responses["stream"] = streaming;
        auto response = server.call("/v1/responses", json::serialize(responses));
        REQUIRE(response.result_int() == 200);
        REQUIRE(response.body().find("\"strict\":true") == std::string::npos);
        REQUIRE(response.body().find("\"background\":true") == std::string::npos);
        REQUIRE(server.call(std::string("/v1beta/models/synthetic-schema:") + (streaming ? "streamGenerateContent?alt=sse" : "generateContent"),
            R"({"contents":[{"parts":[{"text":"hello"}]}],"generationConfig":{"candidateCount":2},"toolConfig":{"functionCallingConfig":{"mode":"ANY"}},"tools":[{"urlContext":{}}]})").result_int() == 200);
    }
    REQUIRE(server.state->calls == 6);
    server.config.ignore_unsupported_parameters = false;
    atomic_write(server.config.config_file, json::serialize(server.config.to_json()), true);
    local_call(server.config, {{"command", "config.reload"}});
    REQUIRE(server.call("/v1/chat/completions", json::serialize(chat)).result_int() == 400);
    REQUIRE(server.state->calls == 6);
}

TEST_CASE("Gemini unary HTTP preserves multiple turns and aggregates synthetic events", "[generation][http]") {
    GenerationServer server;
    auto response = server.call("/v1beta/models/synthetic-unary:generateContent", R"({
      "contents": [
        {"role":"user","parts":[{"text":"first question"}]},
        {"role":"model","parts":[{"text":"earlier answer","thoughtSignature":"synthetic-signature"}]},
        {"role":"user","parts":[{"text":"follow-up"}]}
      ]
    })");
    REQUIRE(response.result_int() == 200);
    auto result = json::parse(response.body()).as_object();
    auto& candidate = result.at("candidates").as_array()[0].as_object();
    REQUIRE(candidate.at("content").as_object().at("parts").as_array()[0].as_object().at("text") == "hello world");
    REQUIRE(candidate.at("finishReason") == "STOP");
    REQUIRE(result.at("usageMetadata").as_object().at("totalTokenCount") == 7);
    REQUIRE(server.state->calls == 1);
    {
        std::lock_guard lock(server.state->mutex);
        auto& turns = server.state->request.at("contents").as_array();
        REQUIRE(turns.size() == 3);
        REQUIRE(turns[1].as_object().at("parts").as_array()[0].as_object().at("thoughtSignature") == "synthetic-signature");
        REQUIRE(turns[2].as_object().at("parts").as_array()[0].as_object().at("text") == "follow-up");
        REQUIRE_FALSE(server.state->account_id.empty());
    }
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("An idle browser is released once after the configured quiet period", "[generation][http][idle-release]") {
    GenerationServer server(false, 10);
    const auto body = R"({"contents":[{"role":"user","parts":[{"text":"hello"}]}]})";
    REQUIRE(server.call("/v1beta/models/synthetic-unary:generateContent", body).result_int() == 200);
    const auto finished = Clock::now();
    // Nothing is released while the period is still running.
    std::this_thread::sleep_for(5s);
    CHECK(server.state->idle_checks == 0);
    while (server.state->idle_releases == 0 && Clock::now() - finished < 15s) std::this_thread::sleep_for(50ms);
    CHECK(server.state->idle_releases == 1);
    // The period starts when the task ends, just before the client has its reply.
    CHECK(Clock::now() - finished >= 9s);
    CHECK_FALSE(server.state->browser_running);
    // The next request starts again on demand; without new work there is no
    // repeated release attempt.
    CHECK(server.state->idle_checks == 1);
    REQUIRE(server.call("/v1beta/models/synthetic-unary:generateContent", body).result_int() == 200);
    CHECK(server.state->browser_running);
    CHECK(server.state->calls == 2);
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("The browser is never released when idle release is off", "[generation][http][idle-release]") {
    GenerationServer server;
    REQUIRE(server.call("/v1beta/models/synthetic-unary:generateContent", R"({"contents":[{"role":"user","parts":[{"text":"hello"}]}]})").result_int() == 200);
    std::this_thread::sleep_for(1s);
    CHECK(server.state->idle_checks == 0);
    CHECK(server.state->browser_running);
}

TEST_CASE("Gemini SSE reaches the client before backend generation can finish", "[generation][http][stream-timing]") {
    GenerationServer server;
    net::io_context io;
    tcp::socket socket(io);
    socket.connect({net::ip::make_address("127.0.0.1"), server.config.port});
    receive_timeout(socket);
    auto request = server.request("/v1beta/models/synthetic-gated-stream:streamGenerateContent?alt=sse",
        R"({"contents":[{"parts":[{"text":"hello"}]}]})");
    http::write(socket, request);
    boost::beast::flat_buffer input;
    http::response_parser<http::buffer_body> parser;
    http::read_header(socket, input, parser);
    REQUIRE(parser.get().result_int() == 200);
    REQUIRE(parser.get()[http::field::content_type].starts_with("text/event-stream"));
    std::string body;
    auto read_body = [&] {
        std::array<char, 1024> bytes{};
        parser.get().body().data = bytes.data();
        parser.get().body().size = bytes.size();
        boost::system::error_code error;
        http::read_some(socket, input, parser, error);
        if (error && error != http::error::need_buffer)
            throw boost::system::system_error(error);
        body.append(bytes.data(), bytes.size() - parser.get().body().size);
    };
    // The producer cannot send the second event or finish until the client has
    // decoded a complete first SSE record. Buffering until completion deadlocks
    // here and fails within the socket receive timeout.
    while (body.find("\n\n") == std::string::npos && !parser.is_done()) read_body();
    auto first = sse_records(body);
    REQUIRE(first.size() == 1);
    REQUIRE(json::parse(first[0]) == text_event("hello "));
    REQUIRE_FALSE(parser.is_done());
    REQUIRE_FALSE(server.state->stream_continued.load());
    server.state->continue_stream = true;
    while (!parser.is_done()) read_body();
    auto records = sse_records(body);
    REQUIRE(records.size() == 3);
    REQUIRE(json::parse(records[1]) == text_event("world"));
    REQUIRE(json::parse(records[2]) == finish_event());
    REQUIRE(server.state->stream_continued.load());
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("RikkaHub and SillyTavern native request shapes work over HTTP", "[generation][http][gemini-clients]") {
    GenerationServer server;
    for (bool rikka : {true, false}) {
        for (bool streaming : {false, true}) {
            INFO("RikkaHub=" << rikka << ", streaming=" << streaming);
            auto body = json::parse(R"({"contents":[{"role":"user","parts":[{"text":"hello"}]}],
                "systemInstruction":{"parts":[{"text":"rules"}]},
                "safetySettings":[
                    {"category":"HARM_CATEGORY_HARASSMENT","threshold":"OFF"},
                    {"category":"HARM_CATEGORY_HATE_SPEECH","threshold":"OFF"},
                    {"category":"HARM_CATEGORY_SEXUALLY_EXPLICIT","threshold":"OFF"},
                    {"category":"HARM_CATEGORY_DANGEROUS_CONTENT","threshold":"OFF"},
                    {"category":"HARM_CATEGORY_CIVIC_INTEGRITY","threshold":"OFF"}]})").as_object();
            body["generationConfig"] = rikka
                ? json::parse(R"({"temperature":0.7,"thinkingConfig":{"includeThoughts":true,"thinkingLevel":"low","thinkingBudget":-1}})")
                : json::parse(R"({"candidateCount":1,"maxOutputTokens":128,"seed":42,"thinkingConfig":{"includeThoughts":false,"thinkingBudget":0},"responseModalities":["text","image"]})");
            if (!rikka)
                body["tools"] = json::parse(R"([{"function_declarations":[{"name":"lookup","parameters":{"type":"object","properties":{"query":{"type":"string"}}}}]},{"google_search":{}}])");
            auto target = std::string("/v1beta/models/gemini-synthetic-grounding:") +
                          (streaming ? "streamGenerateContent?alt=sse" : "generateContent");
            if (!rikka) target += (streaming ? "&key=" : "?key=") + server.key;
            auto response = server.call(target, json::serialize(body), http::verb::post,
                                        rikka ? "x-goog-api-key" : "");
            REQUIRE(response.result_int() == 200);
            json::object result;
            if (streaming) {
                REQUIRE(response[http::field::content_type].starts_with("text/event-stream"));
                for (const auto &record : sse_records(response.body())) {
                    REQUIRE(record != "[DONE]");
                    merge_event(result, json::parse(record).as_object(), 32768);
                }
            } else result = json::parse(response.body()).as_object();
            auto &candidate = result.at("candidates").as_array()[0].as_object();
            REQUIRE(candidate.at("content").as_object().at("parts").as_array()[0].as_object().at("text") == "hello world");
            REQUIRE(candidate.at("finishReason") == "STOP");
            std::lock_guard lock(server.state->mutex);
            REQUIRE(server.state->wire.at(2).as_array().size() == 4);
            if (!rikka) REQUIRE(server.state->wire.at(6).as_array().size() == 2);
        }
    }
    REQUIRE(server.state->calls == 4);
}

TEST_CASE("SillyTavern versioned proxy URLs generate native JSON and SSE", "[generation][http][gemini-clients]") {
    GenerationServer server;
    unsigned calls = 0;
    for (auto prefix : {"/v1beta/", "/v1beta/v1beta/", "/v1beta//v1beta/", "/v1beta//"}) {
        for (bool streaming : {false, true}) {
            INFO("prefix=" << prefix << ", streaming=" << streaming);
            // ST appends /v1beta/models/... even when the proxy URL already has /v1beta.
            // An encoded model id also checks extraction after prefix normalization.
            auto target = std::string(prefix) + "models/synthetic%2Dnative%2Dparts:" +
                (streaming ? "streamGenerateContent?alt=sse&key=" : "generateContent?key=") + server.key;
            auto response = server.call(target,
                R"({"contents":[{"parts":[{"text":"hello"}]}],"generationConfig":{"thinkingConfig":{"includeThoughts":false}}})",
                http::verb::post, "");
            REQUIRE(response.result_int() == 200);
            json::object result;
            if (streaming) {
                REQUIRE(response[http::field::content_type].starts_with("text/event-stream"));
                for (const auto& record : sse_records(response.body()))
                    merge_event(result, json::parse(record).as_object(), 32768);
            } else result = json::parse(response.body()).as_object();
            auto& candidate = result.at("candidates").as_array()[0].as_object();
            auto& parts = candidate.at("content").as_object().at("parts").as_array();
            REQUIRE(parts[0].as_object().at("text") == "answer");
            REQUIRE(parts.back().as_object().at("thoughtSignature") == "synthetic-original-signature");
            REQUIRE(candidate.at("finishReason") == "STOP");
            REQUIRE(server.state->calls == ++calls);
        }
    }
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Client grounding options reach AI Studio wire over unary and SSE HTTP", "[generation][http][grounding]") {
    GenerationServer server;
    const std::vector<std::string> options{
        R"("tools":[{"functionDeclarations":[{"name":"lookup","parameters":{"type":"object"}}]},{"googleSearch":{}},{"urlContext":{}}],"toolConfig":{"includeServerSideToolInvocations":true})",
        R"("tools":[{"google_search":{}},{"code_execution":{}},{"google_search":{}}],"toolConfig":{"functionCallingConfig":{"mode":"AUTO"}})",
        R"("tools":[{"google_search_retrieval":{"dynamic_retrieval_config":{"mode":"MODE_DYNAMIC","dynamic_threshold":0.3}}}])"
    };
    for (std::size_t client = 0; client < options.size(); ++client) {
        for (bool streaming : {false, true}) {
            INFO("client=" << client << ", streaming=" << streaming);
            auto body = std::string(R"({"contents":[{"parts":[{"text":"search the web"}]}],)") + options[client] + "}";
            auto target = std::string("/v1beta/models/gemini-synthetic-grounding:") +
                          (streaming ? "streamGenerateContent?alt=sse" : "generateContent");
            auto response = server.call(target, body);
            REQUIRE(response.result_int() == 200);
            if (streaming) REQUIRE_FALSE(sse_records(response.body()).empty());
            else REQUIRE(json::parse(response.body()).as_object().if_contains("candidates"));
            std::lock_guard lock(server.state->mutex);
            auto &wire = server.state->wire;
            REQUIRE(wire.at(13) == json::parse(R"([[null,null,"UTC"],null,1])"));
            auto &tools = wire.at(6).as_array();
            REQUIRE(tools.size() == (client == 0 ? 3 : client == 1 ? 2 : 1));
            REQUIRE(std::count(tools.begin(), tools.end(), json::parse("[null,null,null,[null,[[]]]]")) == 1);
        }
    }
    REQUIRE(server.state->calls == 6);
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("A reported Gemini 4 budget overrun is logged without failing the delivered answer",
          "[generation][http][continuation]") {
    GenerationServer server;
    auto response = server.call(
        "/v1beta/models/gemini-4-synthetic-overrun:generateContent",
        R"({"contents":[{"parts":[{"text":"question"}]}],"generationConfig":{"maxOutputTokens":1000}})");
    REQUIRE(response.result_int() == 200);
    auto result = json::parse(response.body()).as_object();
    CHECK(result.at("candidates").at(0).at("finishReason") == "STOP");
    CHECK(result.at("usageMetadata").at("candidatesTokenCount") == 1001);
    // Service logs are written asynchronously.
    std::string journal;
    for (const auto until = Clock::now() + 5s; Clock::now() < until;
         std::this_thread::sleep_for(20ms)) {
        std::ifstream in(server.config.data_dir / "management.log", std::ios::binary);
        journal.assign(std::istreambuf_iterator<char>(in), {});
        if (journal.find("output_budget_exceeded") != std::string::npos)
            break;
    }
    CHECK(journal.find(R"("event":"output_budget_exceeded")") != std::string::npos);
    CHECK(journal.find(R"("budget":1000)") != std::string::npos);
    CHECK(journal.find(R"("output":1001)") != std::string::npos);
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Internal errors at the Gemini 4 limit remain errors and preserve partial output",
          "[generation][http][gemini-clients][continuation]") {
    GenerationServer server;
    const std::string question = R"({"contents":[{"parts":[{"text":"question"}]}]})";
    auto unary = server.call("/v1beta/models/gemini-4-synthetic-limit:generateContent", question);
    REQUIRE(unary.result_int() == 500);
    auto result = json::parse(unary.body()).as_object();
    auto partial = result.at("ais2api").at("partial_response").as_object();
    auto candidate = partial.at("candidates").as_array()[0].as_object();
    CHECK_FALSE(candidate.contains("finishReason"));
    CHECK(json::serialize(candidate).find("hello ") != std::string::npos);
    CHECK(partial.at("usageMetadata").at("candidatesTokenCount") == 32000);
    auto stream = server.call("/v1beta/models/gemini-4-synthetic-limit:streamGenerateContent", question);
    REQUIRE(stream.result_int() == 200);
    auto records = sse_records(stream.body());
    REQUIRE_FALSE(records.empty());
    CHECK(records.back().find("upstream_internal") != std::string::npos);
    CHECK(stream.body().find("MAX_TOKENS") == std::string::npos);
    auto chat = server.call("/v1/chat/completions",
                            R"({"model":"gemini-4-synthetic-limit","messages":[{"role":"user","content":"question"}]})");
    REQUIRE(chat.result_int() == 500);
    CHECK(json::parse(chat.body())
              .at("ais2api")
              .at("partial_response")
              .at("choices")
              .at(0)
              .at("finish_reason")
              .is_null());
    CHECK(server.state->calls == 3);
    // Below the limit, or well before it, the same error stays an error.
    for (const auto &[model, body] : std::vector<std::pair<std::string, std::string>>{
             {"gemini-4-synthetic-limit", R"({"contents":[{"parts":[{"text":"q"}]}],"generationConfig":{"maxOutputTokens":1000}})"},
             {"gemini-4-synthetic-limit-early", question}}) {
        auto failed = server.call("/v1beta/models/" + model + ":streamGenerateContent", body);
        INFO(model);
        REQUIRE(failed.result_int() == 200);
        auto events = sse_records(failed.body());
        REQUIRE(events.size() >= 2);
        CHECK(json::parse(events.back()).at("error").at("reason") == "upstream_internal");
        CHECK(failed.body().find("MAX_TOKENS") == std::string::npos);
    }
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("A request history failure at start is reported as such", "[generation][http][usage]") {
    GenerationServer server;
    REQUIRE(server.call("/v1beta/models/synthetic-unary:generateContent",
                        R"({"contents":[{"parts":[{"text":"warm up"}]}]})").result_int() == 200);
    sqlite3 *connection = nullptr;
    const auto opened =
        sqlite3_open((server.config.data_dir / "usage.sqlite3").string().c_str(), &connection);
    std::unique_ptr<sqlite3, decltype(&sqlite3_close)> db(connection, sqlite3_close);
    REQUIRE(opened == SQLITE_OK);
    REQUIRE(sqlite3_busy_timeout(db.get(), 5000) == SQLITE_OK);
    const auto trigger = sqlite3_exec(
        db.get(),
        "CREATE TRIGGER fail_start BEFORE UPDATE ON request_history WHEN NEW.status='running' "
        "BEGIN SELECT RAISE(ABORT,'synthetic history failure'); END",
        nullptr, nullptr, nullptr);
    INFO(sqlite3_errmsg(db.get()));
    REQUIRE(trigger == SQLITE_OK);
    db.reset();
    auto response = server.call("/v1beta/models/synthetic-unary:generateContent",
                                R"({"contents":[{"parts":[{"text":"question"}]}]})");
    REQUIRE(response.result_int() == 503);
    REQUIRE(response.body().find("request_history_unavailable") != std::string::npos);
    REQUIRE(response.body().find("stopping") == std::string::npos);
}

TEST_CASE("includeThoughts filters text in unary and SSE while keeping signatures", "[generation][http][gemini-clients]") {
    GenerationServer server;
    for (bool streaming : {false, true}) {
        // 0 omits includeThoughts, which returns no thoughts like the official API.
        for (int mode : {0, 1, 2}) {
            const bool include = mode == 2;
            auto body = json::parse(R"({"contents":[{"parts":[{"text":"question"}]}]})").as_object();
            if (mode)
                body["generationConfig"] = json::object{{"thinkingConfig", json::object{{"includeThoughts", include}}}};
            auto target = std::string("/v1beta/models/synthetic-native-parts:") +
                          (streaming ? "streamGenerateContent?alt=sse" : "generateContent");
            auto response = server.call(target, json::serialize(body));
            REQUIRE(response.result_int() == 200);
            json::object result;
            if (streaming)
                for (const auto &record : sse_records(response.body()))
                    merge_event(result, json::parse(record).as_object(), 32768);
            else result = json::parse(response.body()).as_object();
            REQUIRE((json::serialize(result).find("thinking") != std::string::npos) == include);
            REQUIRE(json::serialize(result).find("answer") != std::string::npos);
            REQUIRE(json::serialize(result).find("synthetic-original-signature") != std::string::npos);
            REQUIRE(result.at("usageMetadata").as_object().at("totalTokenCount") == 7);
        }
    }
}

TEST_CASE("HTTP signatures survive streaming aggregation and next turn history", "[generation][http][true-role]") {
    GenerationServer server;
    for (bool streaming : {false, true}) {
        auto target = std::string("/v1beta/models/synthetic-native-parts:") +
                      (streaming ? "streamGenerateContent" : "generateContent");
        auto response = server.call(
            target, R"({"contents":[{"parts":[{"text":"question"}]}],"generationConfig":{"thinkingConfig":{"includeThoughts":true}}})");
        REQUIRE(response.result_int() == 200);
        json::object result;
        unsigned signatures = 0;
        if (streaming) {
            for (const auto &record : sse_records(response.body())) {
                auto chunk = json::parse(record).as_object();
                if (auto cs = chunk.if_contains("candidates"))
                    for (auto &candidate : cs->as_array())
                        if (auto content = candidate.as_object().if_contains("content"))
                            for (auto &part : content->as_object().at("parts").as_array())
                                if (part.as_object().if_contains("thoughtSignature")) ++signatures;
                merge_event(result, chunk, 32768);
            }
            REQUIRE(signatures == 1);
        } else result = json::parse(response.body()).as_object();
        auto content = result.at("candidates").as_array()[0].as_object().at("content").as_object();
        auto &parts = content.at("parts").as_array();
        REQUIRE(parts.size() == 3);
        REQUIRE(parts[0].as_object().at("thought") == true);
        REQUIRE(parts[1].as_object().at("text") == "answer");
        REQUIRE(parts[2].as_object().at("text") == "");
        REQUIRE(parts[2].as_object().at("thoughtSignature") == "synthetic-original-signature");
        auto next = json::parse(R"({"contents":[{}, {"role":"user","parts":[{"text":"continue"}]}]})").as_object();
        next.at("contents").as_array()[0] = content;
        REQUIRE(server.call("/v1beta/models/synthetic-unary:generateContent", json::serialize(next)).result_int() == 200);
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->request.at("contents").as_array()[0] == json::value(content));
    }
    auto response = server.call("/v1/chat/completions", R"({"model":"synthetic-native-parts","messages":[{"role":"user","content":"question"}]})");
    REQUIRE(response.result_int() == 200);
    auto result = json::parse(response.body()).as_object();
    auto msg = result.at("choices").as_array()[0].as_object().at("message").as_object();
    REQUIRE(msg.at("reasoning_content") == "thinking");
    REQUIRE(msg.at("thought_signature") == "synthetic-original-signature");
    REQUIRE(msg.at("content") == "answer");
    msg.erase("ais2api");
    json::object next{{"model", "synthetic-unary"}, {"messages", json::array{msg, json::object{{"role", "user"}, {"content", "continue"}}}}};
    REQUIRE(server.call("/v1/chat/completions", json::serialize(next)).result_int() == 200);
    std::lock_guard lock(server.state->mutex);
    auto &restored = server.state->request.at("contents").as_array()[0].as_object().at("parts").as_array();
    REQUIRE(restored.size() == 3);
    REQUIRE(restored[2].as_object().at("thoughtSignature") == "synthetic-original-signature");
}

TEST_CASE("OpenAI SSE emits content usage and one final DONE over real HTTP", "[generation][http]") {
    GenerationServer server;
    auto response = server.call("/v1/chat/completions", R"({"model":"synthetic-stream","messages":[{"role":"user","content":"question"}],"stream":true,"stream_options":{"include_usage":true}})");
    REQUIRE(response.result_int() == 200);
    REQUIRE(response[http::field::content_type].starts_with("text/event-stream"));
    auto records = sse_records(response.body());
    REQUIRE(records.size() == 5);
    REQUIRE(records.back() == "[DONE]");
    std::string content;
    bool usage_seen = false;
    std::string response_id;
    for (std::size_t i = 0; i + 1 < records.size(); ++i) {
        auto chunk = json::parse(records[i]).as_object();
        REQUIRE(chunk.at("object") == "chat.completion.chunk");
        if (response_id.empty()) response_id = string_or(chunk, "id");
        REQUIRE(string_or(chunk, "id") == response_id);
        auto& choices = chunk.at("choices").as_array();
        if (choices.empty()) {
            REQUIRE(i + 2 == records.size()); // Usage immediately precedes DONE.
            REQUIRE(chunk.at("usage").as_object().at("total_tokens") == 7);
            usage_seen = true;
        } else {
            REQUIRE(chunk.at("usage").is_null());
            auto& choice = choices[0].as_object();
            content += string_or(choice.at("delta").as_object(), "content");
        }
    }
    REQUIRE(content == "hello world");
    REQUIRE(usage_seen);
    REQUIRE(server.state->calls == 1);
    REQUIRE_FALSE(server.failed);
}

namespace {
json::array response_events(std::string_view body) {
    json::array events;
    while (!body.empty()) {
        auto end = body.find("\n\n");
        if (end == std::string_view::npos) throw std::runtime_error("Truncated Responses SSE record");
        auto record = body.substr(0, end);
        auto split = record.find("\ndata: ");
        if (!record.starts_with("event: ") || split == std::string_view::npos)
            throw std::runtime_error("Responses SSE requires event and data fields");
        auto event = json::parse(record.substr(split + 7)).as_object();
        REQUIRE(record.substr(7, split - 7) == string_or(event, "type"));
        REQUIRE(json::value_to<std::int64_t>(event.at("sequence_number")) ==
                static_cast<std::int64_t>(events.size()));
        events.push_back(std::move(event));
        body.remove_prefix(end + 2);
    }
    return events;
}
}

namespace {
std::pair<std::string, std::string>
continuation_request(int client, bool streaming,
                     std::string model = "gemini-4-synthetic-continuation", int limit = 65536) {
    json::object body;
    std::string target;
    if (client == 0) {
        body = {{"contents", json::array{json::object{
                                 {"parts", json::array{json::object{{"text", "question"}}}}}}},
                {"generationConfig", json::object{{"maxOutputTokens", limit}}}};
        target =
            "/v1beta/models/" + model + (streaming ? ":streamGenerateContent" : ":generateContent");
    } else {
        body = {{"model", model}, {"stream", streaming}};
        if (client == 1) {
            target = "/v1/chat/completions";
            body["messages"] = json::array{json::object{{"role", "user"}, {"content", "question"}}};
            body["max_completion_tokens"] = limit;
            if (streaming)
                body["stream_options"] = json::object{{"include_usage", true}};
        } else {
            target = "/v1/responses";
            body["input"] = "question";
            body["max_output_tokens"] = limit;
        }
    }
    return {target, json::serialize(body)};
}
} // namespace

TEST_CASE("Saved continuation retry settings affect subsequent HTTP generations", "[generation][http][continuation-retry]") {
    for (int client : {0, 1, 2})
        for (bool streaming : {false, true}) {
            INFO("client=" << client << " streaming=" << streaming);
            GenerationServer server(false, 0, 8, 5, 15);
            const auto patch = [&](bool enabled) {
                auto changed = server.call("/api/admin/v1/config",
                    json::serialize(json::object{{"continuation_retry_enabled", enabled},
                        {"limits", json::object{{"max_continuation_retries", 2}}}}), http::verb::patch);
                REQUIRE(changed.result_int() == 200);
                auto result = json::parse(changed.body()).as_object();
                REQUIRE(bool_or(result, "applied"));
                REQUIRE_FALSE(bool_or(result, "restart_required"));
            };
            auto [target, body] = continuation_request(client, streaming,
                "gemini-4-synthetic-continuation-denied-twice");
            patch(false);
            auto failed = server.call(target, body);
            CHECK(failed.body().find("permission_denied") != std::string::npos);
            CHECK(server.state->rounds == 2);
            patch(true);
            auto recovered = server.call(target, body);
            REQUIRE(recovered.result_int() == 200);
            CHECK(recovered.body().find("hello") != std::string::npos);
            CHECK(recovered.body().find("world") != std::string::npos);
            CHECK(recovered.body().find("permission_denied") == std::string::npos);
            CHECK(server.state->rounds == 6);
            auto rows = finished_history(server);
            Store store(server.config.data_dir);
            auto detail = store.request(string_or(rows.front().as_object(), "id"));
            const auto& attempts = detail.at("attempts").as_array();
            REQUIRE(attempts.size() == 4);
            CHECK(attempts[1].at("error") == "permission_denied");
            CHECK(attempts[2].at("kind") == "continuation_retry");
            CHECK(attempts[2].at("error") == "permission_denied");
            CHECK(attempts[3].at("kind") == "continuation_retry");
            CHECK(detail.at("initial_prompt_tokens") == 44976);
        }
}

TEST_CASE("Native continuation is one answer with summed usage across all HTTP protocols",
          "[generation][http][continuation][continuation-retry]") {
    GenerationServer server;
    Store store(server.config.data_dir);
    auto catalog = json::parse(
        R"({"schema_version":1,"published_at":"2026-01-01T00:00:00Z","currency":"USD","models":{"gemini-4-synthetic-continuation":{"periods":[{"from":null,"tiers":[{"above_tokens":0,"input":1,"output":2},{"above_tokens":50000,"input":10,"output":20}]}]}}})");
    auto price = catalog.at("models").at("gemini-4-synthetic-continuation");
    catalog.at("models").as_object()["gemini-4-synthetic-continuation-denied-once"] =
        std::move(price);
    store.save_price_source("google", parse_price_catalog(catalog, 1), 1);
    for (const std::string model :
         {"gemini-4-synthetic-continuation", "gemini-4-synthetic-continuation-denied-once"})
        for (bool streaming : {false, true})
            for (int client : {0, 1, 2}) {
                INFO(model << " client=" << client << " streaming=" << streaming);
                const bool replayed = model.ends_with("-denied-once");
                const auto calls_before = server.state->calls.load();
                auto [target, body] = continuation_request(client, streaming, model);
                auto response = server.call(target, body);
                REQUIRE(response.result_int() == 200);
                CHECK(response.body().find("private-synthetic-checkpoint") == std::string::npos);
                CHECK(response.body().find("ais2apiContinuationToken") == std::string::npos);
                CHECK(response.body().find("MAX_TOKENS") == std::string::npos);
                CHECK(response.body().find("permission_denied") == std::string::npos);
                CHECK(response.body().find("!synthetic-snapshot") == std::string::npos);
                json::object result;
                if (streaming && client != 2) {
                    std::string text;
                    unsigned finishes = 0;
                    std::set<std::string> ids;
                    for (auto &record : sse_records(response.body())) {
                        if (record == "[DONE]")
                            continue;
                        auto chunk = json::parse(record).as_object();
                        if (client == 0) {
                            auto id = string_or(chunk, "responseId");
                            if (!id.empty())
                                ids.insert(id);
                            if (auto candidates = chunk.if_contains("candidates"))
                                for (auto &value : candidates->as_array()) {
                                    auto &candidate = value.as_object();
                                    if (candidate.contains("finishReason"))
                                        ++finishes;
                                    if (auto content = candidate.if_contains("content"))
                                        for (auto &part : content->at("parts").as_array())
                                            text += string_or(part.as_object(), "text");
                                }
                        } else {
                            ids.insert(string_or(chunk, "id"));
                            for (auto &choice : chunk.at("choices").as_array()) {
                                if (!choice.at("finish_reason").is_null())
                                    ++finishes;
                                text += string_or(choice.at("delta").as_object(), "content");
                            }
                        }
                        result = chunk;
                    }
                    REQUIRE(text == "hello world");
                    REQUIRE(finishes == 1);
                    REQUIRE(ids.size() == 1);
                } else {
                    result =
                        streaming
                            ? response_events(response.body()).back().at("response").as_object()
                            : json::parse(response.body()).as_object();
                    if (client == 0)
                        REQUIRE(result.at("candidates")
                                    .at(0)
                                    .at("content")
                                    .at("parts")
                                    .at(0)
                                    .at("text") == "hello world");
                    else if (client == 1)
                        REQUIRE(result.at("choices").at(0).at("message").at("content") ==
                                "hello world");
                    else {
                        REQUIRE(result.at("status") == "completed");
                        REQUIRE(result.at("output").at(0).at("content").at(0).at("text") ==
                                "hello world");
                        if (streaming) {
                            unsigned finishes = 0;
                            for (auto &e : response_events(response.body()))
                                if (e.at("type") == "response.completed")
                                    ++finishes;
                            REQUIRE(finishes == 1);
                        }
                    }
                }
                auto usage = result.at(client == 0 ? "usageMetadata" : "usage").as_object();
                REQUIRE(usage.at(client == 0   ? "promptTokenCount"
                                 : client == 1 ? "prompt_tokens"
                                               : "input_tokens") == 122720);
                REQUIRE(usage.at(client == 0   ? "candidatesTokenCount"
                                 : client == 1 ? "completion_tokens"
                                               : "output_tokens") == 44723);
                REQUIRE(usage.at(client == 0 ? "totalTokenCount" : "total_tokens") == 167443);
                auto rows = finished_history(server);
                auto detail = store.request(string_or(rows.front().as_object(), "id"));
                REQUIRE(detail.at("status") == "succeeded");
                REQUIRE(detail.at("attempts").as_array().size() == (replayed ? 3 : 2));
                REQUIRE(detail.at("initial_prompt_tokens") == 44976);
                REQUIRE(detail.at("usage").at("promptTokenCount") == 122720);
                REQUIRE(detail.at("settings").at("maxOutputTokens") == 65536);
                const auto &attempts = detail.at("attempts").as_array();
                REQUIRE(attempts[0].at("kind") == "initial");
                REQUIRE(attempts[1].at("kind") == "continuation");
                REQUIRE(attempts[0].at("account") == attempts[1].at("account"));
                REQUIRE(attempts[0].at("cost").at("amount_nano") == 110512000);
                const auto &final = attempts[replayed ? 2 : 1];
                REQUIRE(final.at("cost").at("amount_nano") == 1016540000);
                REQUIRE(final.at("completed") == true);
                if (replayed) {
                    CHECK(attempts[1].at("error") == "permission_denied");
                    CHECK(attempts[1].at("usage").as_object().empty());
                    CHECK(attempts[1].at("cost").at("amount_nano").is_null());
                    CHECK(final.at("kind") == "continuation_retry");
                    CHECK(final.at("account") == attempts[0].at("account"));
                    CHECK(detail.at("error") == "");
                    CHECK(detail.at("cost").at("amount_nano").is_null());
                    CHECK(detail.at("cost").at("known_amount_nano") == 1127052000);
                    CHECK(detail.at("cost").at("unpriced_attempts") == 1);
                    std::lock_guard lock(server.state->mutex);
                    const auto size = server.state->generation_bodies.size();
                    REQUIRE(size >= 3);
                    CHECK(server.state->generation_bodies[size - 2] ==
                          server.state->generation_bodies[size - 1]);
                } else
                    REQUIRE(detail.at("cost").at("amount_nano") == 1127052000);
                CHECK(server.state->calls == calls_before + 1);
                CHECK(json::serialize(detail).find("private-synthetic-checkpoint") ==
                      std::string::npos);
            }
    REQUIRE(server.state->calls == 12);
    REQUIRE(server.state->rounds == 30);
    CHECK(server.state->session_resets == 0);
    CHECK(server.state->browser_closes == 0);
    REQUIRE(store.stats().at("totals").at("success") == 12);
}

TEST_CASE("Continuation failures preserve prefixes without retrying another account",
          "[generation][http][continuation][continuation-retry]") {
    GenerationServer server;
    struct Failure {
        const char *suffix, *error;
        int status, executions, total_tokens;
    };
    for (const auto test : {Failure{"-failed", "synthetic_continuation_failure", 502, 2, 77744},
                            Failure{"-missing", "continuation_missing_token", 502, 1, 77744},
                            Failure{"-denied-always", "permission_denied", 403, 3, 77744},
                            Failure{"-denied-partial", "upstream_error", 502, 3, 155489}})
        for (bool streaming : {false, true})
            for (int client : {0, 1, 2}) {
                INFO(test.suffix << " client=" << client << " streaming=" << streaming);
                const auto before = server.state->calls.load();
                const auto rounds_before = server.state->rounds.load();
                auto [target, body] = continuation_request(
                    client, streaming,
                    std::string("gemini-4-synthetic-continuation") + test.suffix);
                auto response = server.call(target, body);
                REQUIRE(response.result_int() == (streaming ? 200 : test.status));
                REQUIRE(response.body().find("hello ") != std::string::npos);
                if (std::string_view(test.suffix) == "-denied-partial")
                    CHECK(response.body().find("world") != std::string::npos);
                REQUIRE(response.body().find("MAX_TOKENS") == std::string::npos);
                REQUIRE(response.body().find("[DONE]") == std::string::npos);
                REQUIRE(response.body().find("response.completed") == std::string::npos);
                REQUIRE(response.body().find(test.error) != std::string::npos);
                REQUIRE(server.state->calls == before + 1);
                CHECK(server.state->rounds == rounds_before + test.executions);
                if (!streaming) {
                    auto partial = json::parse(response.body())
                                       .at("ais2api")
                                       .at("partial_response")
                                       .as_object();
                    if (client == 0)
                        REQUIRE_FALSE(
                            partial.at("candidates").at(0).as_object().contains("finishReason"));
                    else if (client == 1)
                        REQUIRE(partial.at("choices").at(0).at("finish_reason").is_null());
                    else {
                        REQUIRE(partial.at("status") == "failed");
                        REQUIRE(partial.at("output").at(0).at("status") == "incomplete");
                    }
                }
                auto rows = finished_history(server);
                REQUIRE(rows.front().at("status") == "failed");
                REQUIRE(rows.front().at("usage").at("totalTokenCount") == test.total_tokens);
                REQUIRE(rows.front().at("attempt_count") == test.executions);
                if (test.executions == 3) {
                    Store store(server.config.data_dir);
                    auto detail = store.request(string_or(rows.front().as_object(), "id"));
                    CHECK(detail.at("attempts").at(1).at("error") == "permission_denied");
                    CHECK(detail.at("attempts").at(2).at("kind") == "continuation_retry");
                    CHECK(detail.at("attempts").at(2).at("error").as_string() == test.error);
                    CHECK(detail.at("initial_prompt_tokens") == 44976);
                }
            }
}

TEST_CASE("Continuation supports three rounds and remains distinct from pre-output retries",
          "[generation][http][continuation]") {
    GenerationServer server;
    auto [target, body] =
        continuation_request(0, false, "gemini-4-synthetic-continuation-three", 100000);
    auto response = server.call(target, body);
    REQUIRE(response.result_int() == 200);
    auto result = json::parse(response.body());
    REQUIRE(result.at("candidates").at(0).at("content").at("parts").at(0).at("text") ==
            "hello world!");
    REQUIRE(result.at("usageMetadata").at("candidatesTokenCount") == 77491);
    REQUIRE(finished_history(server).front().at("attempt_count") == 3);
    {
        // Each upstream round counts toward the daily quota estimate with its
        // own tokens, which together make the answer's summed usage.
        std::string account;
        {
            std::lock_guard lock(server.state->mutex);
            account = server.state->account_id;
        }
        Store store(server.config.data_dir);
        const auto use = store.daily_use(account, "gemini-4-synthetic-continuation-three");
        CHECK(use.requests == 3);
        CHECK(use.tokens == result.at("usageMetadata").at("totalTokenCount").as_int64());
    }
    // A fresh service lets the synthetic first-attempt failure fire once.
    GenerationServer retry;
    std::tie(target, body) =
        continuation_request(1, false, "gemini-4-synthetic-continuation-retry");
    REQUIRE(retry.call(target, body).result_int() == 200);
    auto rows = finished_history(retry);
    Store store(retry.config.data_dir);
    auto attempts =
        store.request(string_or(rows.front().as_object(), "id")).at("attempts").as_array();
    REQUIRE(attempts.size() == 3);
    REQUIRE(attempts[0].at("kind") == "initial");
    REQUIRE(attempts[1].at("kind") == "retry");
    REQUIRE(attempts[2].at("kind") == "continuation");
    REQUIRE(retry.state->calls == 2);
    REQUIRE(retry.state->rounds == 2);
}

TEST_CASE("HTTP disconnect during continuation retry waiting records no unsent retry",
          "[generation][http][continuation][continuation-retry]") {
    GenerationServer server;
    net::io_context io;
    tcp::socket socket(io);
    socket.connect({net::ip::make_address("127.0.0.1"), server.config.port});
    receive_timeout(socket);
    auto [target, body] =
        continuation_request(0, true, "gemini-4-synthetic-continuation-denied-once");
    http::write(socket, server.request(target, body));
    boost::beast::flat_buffer input;
    http::response_parser<http::buffer_body> parser;
    http::read_header(socket, input, parser);
    REQUIRE(parser.get().result_int() == 200);
    const auto deadline = Clock::now() + 1s;
    while (!server.state->continuation_denied && Clock::now() < deadline)
        std::this_thread::sleep_for(5ms);
    REQUIRE(server.state->continuation_denied);
    boost::system::error_code ignored;
    socket.set_option(net::socket_base::linger(true, 0));
    socket.close(ignored);
    const auto cancelled_by = Clock::now() + 1s;
    while (!server.state->cancelled && Clock::now() < cancelled_by)
        std::this_thread::sleep_for(5ms);
    REQUIRE(server.state->cancelled);
    CHECK(server.state->rounds == 2);
    auto rows = finished_history(server);
    CHECK(rows.front().at("status") == "cancelled");
    Store store(server.config.data_dir);
    auto detail = store.request(string_or(rows.front().as_object(), "id"));
    REQUIRE(detail.at("attempts").as_array().size() == 2);
    CHECK(detail.at("attempts").at(1).at("error") == "permission_denied");
}

TEST_CASE("Disconnect before a continuation checkpoint prevents the next upstream round",
          "[generation][http][continuation]") {
    GenerationServer server;
    net::io_context io;
    tcp::socket socket(io);
    socket.connect({net::ip::make_address("127.0.0.1"), server.config.port});
    receive_timeout(socket);
    auto [target, body] = continuation_request(0, true, "gemini-4-synthetic-continuation-gated");
    http::write(socket, server.request(target, body));
    boost::beast::flat_buffer input;
    http::response_parser<http::buffer_body> parser;
    http::read_header(socket, input, parser);
    REQUIRE(parser.get().result_int() == 200);
    std::string received = boost::beast::buffers_to_string(input.data());
    std::array<char, 1024> buffer{};
    while (received.find("hello ") == std::string::npos)
        received.append(buffer.data(), socket.read_some(net::buffer(buffer)));
    REQUIRE(server.state->rounds == 1);
    boost::system::error_code ignored;
    socket.shutdown(tcp::socket::shutdown_both, ignored);
    socket.close(ignored);
    const auto deadline = Clock::now() + 2s;
    while (!server.state->cancelled && Clock::now() < deadline)
        std::this_thread::sleep_for(5ms);
    REQUIRE(server.state->cancelled);
    REQUIRE(server.state->rounds == 1);
    REQUIRE(finished_history(server).front().at("status") == "cancelled");
}

TEST_CASE("Responses JSON and named SSE expose consistent text and usage", "[generation][http][responses]") {
    GenerationServer server;
    for (bool streaming : {false, true}) {
        auto response = server.call("/v1/responses", json::serialize(json::object{
            {"model", "synthetic-stream"}, {"input", "question"},
            {"instructions", "Be concise"}, {"stream", streaming}, {"store", false}}));
        REQUIRE(response.result_int() == 200);
        json::object result;
        if (streaming) {
            REQUIRE(response[http::field::content_type].starts_with("text/event-stream"));
            auto events = response_events(response.body());
            REQUIRE(events.front().as_object().at("type") == "response.created");
            REQUIRE(events.back().as_object().at("type") == "response.completed");
            result = events.back().as_object().at("response").as_object();
            auto initial = events.front().as_object().at("response").as_object();
            REQUIRE(initial.at("id") == result.at("id"));
            REQUIRE(initial.at("created_at") == result.at("created_at"));
            std::string text;
            unsigned deltas = 0;
            for (const auto &value : events) {
                const auto &event = value.as_object();
                if (string_or(event, "type") == "response.output_text.delta") {
                    text += string_or(event, "delta");
                    ++deltas;
                }
            }
            REQUIRE(text == "hello world");
            REQUIRE(deltas == 2);
            REQUIRE(response.body().find("[DONE]") == std::string::npos);
        } else result = json::parse(response.body()).as_object();
        REQUIRE(result.at("object") == "response");
        REQUIRE(string_or(result, "id").starts_with("resp_"));
        REQUIRE(result.at("status") == "completed");
        REQUIRE(result.at("store") == false);
        const auto &message = result.at("output").as_array().back().as_object();
        REQUIRE(message.at("type") == "message");
        REQUIRE(message.at("role") == "assistant");
        REQUIRE(message.at("content").as_array()[0].as_object().at("text") == "hello world");
        REQUIRE(result.at("usage").as_object().at("input_tokens") == 4);
        REQUIRE(result.at("usage").as_object().at("output_tokens") == 3);
        REQUIRE(result.at("usage").as_object().at("total_tokens") == 7);
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->request.at("systemInstruction").as_object().at("parts")
                    .as_array()[0].as_object().at("text") == "Be concise");
    }
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Responses function output replays signed tool history through HTTP", "[generation][http][responses]") {
    GenerationServer server;
    for (bool streaming : {false, true}) {
        auto response = server.call("/v1/responses", json::serialize(json::object{
            {"model", "synthetic-responses-tools"}, {"input", "question"}, {"stream", streaming}}));
        REQUIRE(response.result_int() == 200);
        auto result = streaming ? response_events(response.body()).back().as_object().at("response").as_object()
                                : json::parse(response.body()).as_object();
        auto output = result.at("output").as_array();
        auto call = std::find_if(output.begin(), output.end(), [](const json::value &value) {
            return string_or(value.as_object(), "type") == "function_call";
        });
        REQUIRE(call != output.end());
        REQUIRE(call->as_object().at("name") == "lookup");
        REQUIRE(string_or(call->as_object(), "call_id").starts_with("call_gemini_"));
        auto call_id = call->as_object().at("call_id");
        output.push_back(json::object{{"type", "function_call_output"}, {"call_id", call_id}, {"output", "found"}});
        auto next = server.call("/v1/responses", json::serialize(json::object{
            {"model", "synthetic-stream"}, {"input", output}}));
        REQUIRE(next.result_int() == 200);
        std::lock_guard lock(server.state->mutex);
        const auto &history = server.state->request.at("contents").as_array();
        REQUIRE(history[0].as_object().at("parts").as_array()[0].as_object().at("thoughtSignature") ==
                "synthetic-tool-signature");
        REQUIRE(history.back().as_object().at("parts").as_array()[0].as_object()
                    .at("functionResponse").as_object().at("name") == "lookup");
    }
}

TEST_CASE("Responses terminal states distinguish token exhaustion and upstream failure", "[generation][http][responses]") {
    GenerationServer server;
    for (bool streaming : {false, true}) {
        auto limited = server.call("/v1/responses", json::serialize(json::object{
            {"model", "synthetic-length"}, {"input", "question"}, {"stream", streaming}}));
        REQUIRE(limited.result_int() == 200);
        auto result = streaming ? response_events(limited.body()).back().as_object().at("response").as_object()
                                : json::parse(limited.body()).as_object();
        REQUIRE(result.at("status") == "incomplete");
        REQUIRE(result.at("incomplete_details").as_object().at("reason") == "max_output_tokens");
        if (streaming)
            REQUIRE(response_events(limited.body()).back().as_object().at("type") == "response.incomplete");
    }
    const auto before = server.state->calls.load();
    auto failed = server.call("/v1/responses", R"({"model":"synthetic-after-content-error","input":"question","stream":true})");
    REQUIRE(failed.result_int() == 200);
    auto events = response_events(failed.body());
    REQUIRE(events.back().as_object().at("type") == "response.failed");
    auto result = events.back().as_object().at("response").as_object();
    REQUIRE(result.at("status") == "failed");
    REQUIRE(result.at("error").as_object().at("code") == "synthetic_upstream_failure");
    REQUIRE(result.at("output").as_array()[0].as_object().at("status") == "incomplete");
    REQUIRE(failed.body().find("response.completed") == std::string::npos);
    REQUIRE(server.state->calls == before + 1);
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Unsupported Responses state and tools fail before generation", "[generation][http][responses]") {
    GenerationServer server;
    for (const auto &extra : {R"("store":true)", R"("previous_response_id":"resp_other")",
                              R"("background":true)", R"("tools":[{"type":"file_search","vector_store_ids":["vs_1"]}])",
                              R"("stream":"true")"}) {
        auto response = server.call("/v1/responses", std::string(R"({"model":"synthetic-stream","input":"question",)") + extra + "}");
        INFO(response.body());
        REQUIRE(response.result_int() == 400);
        REQUIRE(json::parse(response.body()).as_object().at("error").is_object());
    }
    REQUIRE(server.state->calls == 0);
}

TEST_CASE("Disconnecting Responses SSE cancels active generation", "[generation][http][responses]") {
    GenerationServer server;
    net::io_context io;
    tcp::socket socket(io);
    socket.connect({net::ip::make_address("127.0.0.1"), server.config.port});
    receive_timeout(socket);
    auto request = server.request("/v1/responses", R"({"model":"synthetic-cancel","input":"cancel me","stream":true})");
    http::write(socket, request);
    boost::beast::flat_buffer input;
    http::response_parser<http::buffer_body> parser;
    http::read_header(socket, input, parser);
    REQUIRE(parser.get().result_int() == 200);
    std::string received = boost::beast::buffers_to_string(input.data());
    std::array<char, 1024> buffer{};
    while (received.find("hello ") == std::string::npos && received.size() < 32768)
        received.append(buffer.data(), socket.read_some(net::buffer(buffer)));
    REQUIRE(received.find("hello ") != std::string::npos);
    SECTION("orderly shutdown") {
        boost::system::error_code ignored;
        socket.shutdown(tcp::socket::shutdown_both, ignored);
    }
    SECTION("connection reset") { socket.set_option(net::socket_base::linger(true, 0)); }
    socket.close();
    const auto deadline = Clock::now() + 2s;
    while (!server.state->cancelled && Clock::now() < deadline)
        std::this_thread::sleep_for(10ms);
    REQUIRE(server.state->cancelled);
    REQUIRE(server.state->calls == 1);
}

TEST_CASE("OpenAI SSE omits standard usage when include_usage is not requested", "[generation][http]") {
    GenerationServer server;
    auto response = server.call("/v1/chat/completions", R"({"model":"synthetic-stream","messages":[{"role":"user","content":"question"}],"stream":true})");
    REQUIRE(response.result_int() == 200);
    auto records = sse_records(response.body());
    REQUIRE(records.back() == "[DONE]");
    for (std::size_t i = 0; i + 1 < records.size(); ++i) {
        auto chunk = json::parse(records[i]).as_object();
        REQUIRE_FALSE(chunk.if_contains("usage"));
    }
    REQUIRE(server.state->calls == 1);
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("An upstream 502 after first content is a terminal SSE error without retry", "[generation][http]") {
    GenerationServer server;
    auto response = server.call("/v1beta/models/synthetic-after-content-error:streamGenerateContent", R"({"contents":[{"role":"user","parts":[{"text":"question"}]}]})");
    REQUIRE(response.result_int() == 200); // Headers were already committed.
    auto records = sse_records(response.body());
    REQUIRE(records.size() == 2);
    REQUIRE(records[0].find("hello ") != std::string::npos);
    auto error = json::parse(records[1]).as_object().at("error").as_object();
    REQUIRE(error.at("code") == 502);
    REQUIRE(error.at("reason") == "synthetic_upstream_failure");
    REQUIRE(response.body().find("[DONE]") == std::string::npos);
    REQUIRE(server.state->calls == 1);
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Recoverable route and first empty responses retry the same account within the attempt budget", "[generation][http][upstream-policy]") {
    for (const auto& [model, calls, status] : std::vector<std::tuple<std::string, unsigned, unsigned>>{
             {"synthetic-route-retry", 3, 200}, {"synthetic-route-always", 3, 404},
             {"synthetic-empty-once", 2, 200}, {"synthetic-empty-always", 2, 502},
             {"synthetic-ordinary-not-found", 1, 404}, {"synthetic-unknown-tier", 2, 403}}) {
        GenerationServer server;
        auto response = server.call("/v1beta/models/" + model + ":generateContent", R"({"contents":[{"parts":[{"text":"question"}]}]})");
        INFO(model);
        REQUIRE(response.result_int() == status);
        REQUIRE(server.state->calls == calls);
        const auto& attempts = server.state->attempted_accounts;
        REQUIRE(attempts.size() == calls);
        for (const auto& account : attempts) CHECK(account == attempts.front());
        // Only an empty reply discards the template, once; nothing rebuilds the session.
        const bool empty = model.starts_with("synthetic-empty");
        CHECK(server.state->template_clears == (empty ? 1u : 0u));
        if (empty) CHECK(server.state->session_resets == 0);
        Store store(server.config.data_dir);
        auto available = store.choose(model);
        REQUIRE(available); CHECK(available->id == attempts.front());
        CHECK_FALSE(server.failed);
    }
}

TEST_CASE("Quota failover cools only the failed model on the actual attempt account", "[generation][http][upstream-policy]") {
    GenerationServer server;
    const std::string model = "synthetic-model-rate";
    auto response = server.call("/v1beta/models/" + model + ":generateContent", R"({"contents":[{"parts":[{"text":"question"}]}]})");
    REQUIRE(response.result_int() == 200); REQUIRE(server.state->calls == 2);
    const auto& attempts = server.state->attempted_accounts;
    REQUIRE(attempts.size() == 2); REQUIRE(attempts[0] != attempts[1]);
    Store store(server.config.data_dir);
    CHECK_FALSE(store.choose(model, {attempts[1]}));
    auto other = store.choose("different-model", {attempts[1]});
    REQUIRE(other); CHECK(other->id == attempts[0]);
}

TEST_CASE("An unfinished response cannot succeed or restart after visible content", "[generation][http][upstream-policy]") {
    for (const std::string model : {"synthetic-unfinished", "synthetic-unspecified"}) {
        for (bool stream : {false, true}) {
            GenerationServer server;
            auto response = server.call("/v1beta/models/" + model + (stream ? ":streamGenerateContent" : ":generateContent"),
                                        R"({"contents":[{"parts":[{"text":"question"}]}]})");
            INFO(model); INFO(stream);
            REQUIRE(server.state->calls == 1);
            if (stream) {
                REQUIRE(response.result_int() == 200);
                auto records = sse_records(response.body());
                REQUIRE_FALSE(records.empty());
                const auto error = json::parse(records.back()).as_object().at("error").as_object();
                CHECK(error.at("reason") == "incomplete_upstream");
                CHECK(response.body().find("[DONE]") == std::string::npos);
            } else {
                REQUIRE(response.result_int() == 502);
                CHECK(response.body().find("incomplete_upstream") != std::string::npos);
            }
        }
    }
}

TEST_CASE("Disconnecting an HTTP stream cancels the active generation backend", "[generation][http]") {
    GenerationServer server;
    net::io_context io;
    tcp::socket socket(io);
    socket.connect({net::ip::make_address("127.0.0.1"), server.config.port});
    receive_timeout(socket);
    auto request = server.request("/v1beta/models/synthetic-cancel:streamGenerateContent", R"({"contents":[{"parts":[{"text":"cancel me"}]}]})");
    http::write(socket, request);
    boost::beast::flat_buffer input;
    http::response_parser<http::buffer_body> parser;
    http::read_header(socket, input, parser);
    REQUIRE(parser.get().result_int() == 200);
    std::string received = boost::beast::buffers_to_string(input.data());
    std::array<char, 1024> buffer{};
    while (received.find("hello ") == std::string::npos && received.size() < 8192) {
        received.append(buffer.data(), socket.read_some(net::buffer(buffer)));
    }
    REQUIRE(received.find("hello ") != std::string::npos);
    boost::system::error_code ignored;
    SECTION("orderly shutdown") {
        socket.shutdown(tcp::socket::shutdown_both, ignored);
    }
    SECTION("connection reset") {
        // Force RST rather than relying on whether trailing SSE bytes remain
        // unread when the client closes its receive side.
        socket.set_option(net::socket_base::linger(true, 0));
    }
    socket.close(ignored);
    const auto deadline = Clock::now() + 2s;
    while (!server.state->cancelled && Clock::now() < deadline)
        std::this_thread::sleep_for(10ms);
    REQUIRE(server.state->cancelled);
    REQUIRE(server.state->calls == 1);
    REQUIRE_FALSE(server.failed);
    auto history = finished_history(server);
    REQUIRE(history.size() == 1);
    REQUIRE(history[0].at("status") == "cancelled");
    REQUIRE(history[0].at("cost").at("amount_nano").is_null());
}

TEST_CASE("HTTP request history covers all generation protocols and excludes authentication failures", "[generation][http][usage]") {
    GenerationServer server;
    for (bool streaming : {false, true}) {
        auto chat = server.call("/v1/chat/completions", json::serialize(json::object{
            {"model", "synthetic"}, {"stream", streaming}, {"messages", json::array{json::object{{"role", "user"}, {"content", "private-question"}}}}}));
        REQUIRE(chat.result_int() == 200);
        REQUIRE(server.call("/v1/responses", json::serialize(json::object{{"model", "synthetic"}, {"stream", streaming}, {"input", "private-question"}})).result_int() == 200);
        REQUIRE(server.call(streaming ? "/v1beta/models/synthetic:streamGenerateContent" : "/v1beta/models/synthetic:generateContent",
                            R"({"contents":[{"parts":[{"text":"private-question"}]}]})").result_int() == 200);
    }
    REQUIRE(server.call("/v1/chat/completions", "{}", http::verb::post, "").result_int() == 401);
    REQUIRE(server.call("/v1/chat/completions", "{").result_int() == 400);
    auto rows = finished_history(server);
    REQUIRE(rows.size() == 7);
    REQUIRE(json::serialize(rows).find("private-question") == std::string::npos);
    Store store(server.config.data_dir);
    REQUIRE(store.stats().at("totals").at("success") == 6);
    REQUIRE(store.stats().at("totals").at("failure") == 1);
    REQUIRE(store.stats().at("totals").at("usage").at("totalTokenCount") == 42);
    REQUIRE(server.call("/api/admin/v1/usage/requests", "", http::verb::get, "").result_int() == 401);
    auto list = server.call("/api/admin/v1/usage/requests?limit=1", "", http::verb::get);
    REQUIRE(list.result_int() == 200);
    auto page = json::parse(list.body());
    REQUIRE(page.at("total") == 7);
    auto id = string_or(page.at("records").as_array()[0].as_object(), "id");
    REQUIRE(server.call("/api/admin/v1/usage/requests/" + id, "", http::verb::get).result_int() == 200);
    REQUIRE(server.call("/api/admin/v1/usage/requests?limit=101", "", http::verb::get).result_int() == 400);
    REQUIRE(server.call("/api/admin/v1/usage/summary?from=no", "", http::verb::get).result_int() == 400);
    REQUIRE(server.call("/api/admin/v1/usage/summary?limit=1", "", http::verb::get).result_int() == 400);

    const auto range = "from=" + std::to_string((unix_seconds() - 3600) * 1000) +
                       "&to=" + std::to_string((unix_seconds() + 3600) * 1000);
    auto timeseries = server.call("/api/admin/v1/usage/timeseries?" + range + "&bucket_seconds=900", "", http::verb::get);
    REQUIRE(timeseries.result_int() == 200);
    auto series = json::parse(timeseries.body()).as_object();
    CHECK(series.at("bucket_seconds") == 900);
    std::int64_t success = 0, failure = 0;
    for (auto &bucket : series.at("buckets").as_array()) {
        CHECK(bucket.at("start").as_int64() % 900'000 == 0);
        success += bucket.at("success").as_int64();
        failure += bucket.at("failure").as_int64();
    }
    CHECK(success == 6);
    CHECK(failure == 1);
    auto hourly = server.call("/api/admin/v1/usage/timeseries?" + range, "", http::verb::get);
    REQUIRE(hourly.result_int() == 200);
    CHECK(json::parse(hourly.body()).at("bucket_seconds") == 3600);
    for (const auto &query : {std::string("from=1"), range + "&bucket_seconds=60", range + "&status=succeeded",
                              range + "&limit=10"}) {
        CAPTURE(query);
        CHECK(server.call("/api/admin/v1/usage/timeseries?" + query, "", http::verb::get).result_int() == 400);
    }
}

TEST_CASE("HTTP retries and streaming errors retain one truthful request outcome", "[generation][http][usage]") {
    GenerationServer server;
    REQUIRE(server.call("/v1/chat/completions", R"({"model":"synthetic-route-retry","messages":[{"role":"user","content":"hello"}]})").result_int() == 200);
    auto history = finished_history(server);
    REQUIRE(history.size() == 1);
    REQUIRE(history[0].at("attempt_count") == 3);
    REQUIRE(history[0].at("status") == "succeeded");
    REQUIRE(history[0].at("cost").at("amount_nano").is_null());
    REQUIRE(server.call("/v1/chat/completions", R"({"model":"synthetic-after-content-error","stream":true,"messages":[{"role":"user","content":"hello"}]})").result_int() == 200);
    history = finished_history(server);
    REQUIRE(history[0].at("status") == "failed");
    REQUIRE(history[0].at("http_status") == 200);
    REQUIRE(history[0].at("generation_completed") == false);
    Store store(server.config.data_dir);
    REQUIRE(store.stats().at("totals").at("success") == 1);
    REQUIRE(store.stats().at("totals").at("failure") == 1);
}
TEST_CASE("Content-filtered responses retain their text across all protocols",
          "[generation][http][usage-followup]") {
    GenerationServer server;
    Store store(server.config.data_dir);
    store.save_price_source(
        "google",
        parse_price_catalog(
            json::parse(
                R"({"schema_version":1,"published_at":"2026-01-01T00:00:00Z","currency":"USD","models":{"synthetic-blocked":{"periods":[{"from":null,"tiers":[{"above_tokens":0,"input":1,"output":2}]}]}}})"),
            1),
        1);
    for (bool streaming : {false, true})
        for (auto protocol : {"chat", "responses", "gemini"}) {
            INFO(protocol << " streaming=" << streaming);
            std::string target, body;
            if (std::string_view(protocol) == "gemini") {
                target = std::string("/v1beta/models/synthetic-blocked:") +
                         (streaming ? "streamGenerateContent" : "generateContent");
                body = R"({"contents":[{"parts":[{"text":"synthetic question"}]}]})";
            } else {
                target =
                    std::string_view(protocol) == "chat" ? "/v1/chat/completions" : "/v1/responses";
                json::object request{{"model", "synthetic-blocked"}, {"stream", streaming}};
                if (std::string_view(protocol) == "chat")
                    request["messages"] = json::array{
                        json::object{{"role", "user"}, {"content", "synthetic question"}}};
                else
                    request["input"] = "synthetic question";
                body = json::serialize(request);
            }
            auto response = server.call(target, body);
            REQUIRE(response.result_int() == 200);
            REQUIRE(response.body().find("hello ") != std::string::npos);
            REQUIRE(response.body().find("world") != std::string::npos);
            REQUIRE(response.body().find(std::string_view(protocol) == "gemini"
                                             ? "PROHIBITED_CONTENT"
                                             : "content_filter") != std::string::npos);
            if (std::string_view(protocol) == "responses")
                REQUIRE(response.body().find(streaming ? "response.incomplete"
                                                       : "\"incomplete\"") != std::string::npos);
            auto rows = finished_history(server);
            REQUIRE(rows[0].at("status") == "failed");
            REQUIRE(rows[0].at("http_status") == 200);
            REQUIRE(rows[0].at("delivery_completed") == true);
            REQUIRE(rows[0].at("usage").at("totalTokenCount") == 7);
            REQUIRE(rows[0].at("cost").at("amount_nano") == 10000);
        }
    REQUIRE(server.state->calls == 6);
    REQUIRE(store.stats().at("totals").at("known_amount_nano") == 60000);
    REQUIRE(store.stats().at("totals").at("failure") == 6);
}

TEST_CASE("Queue rejection and expiry create records without upstream attempts", "[generation][http][usage]") {
    GenerationServer server(false, 0, 1, 1);
    std::atomic<unsigned> first_status{0}, queued_status{0};
    std::jthread first([&] {
        try { first_status = server.call("/v1/chat/completions", R"({"model":"synthetic-gated-stream","stream":true,"messages":[{"role":"user","content":"hello"}]})").result_int(); }
        catch (...) { first_status = 999; }
    });
    auto deadline = Clock::now() + 2s;
    while (!server.state->calls && Clock::now() < deadline) std::this_thread::sleep_for(5ms);
    std::jthread queued([&] {
        try { queued_status = server.call("/v1/chat/completions", R"({"model":"synthetic","messages":[{"role":"user","content":"hello"}]})").result_int(); }
        catch (...) { queued_status = 999; }
    });
    deadline = Clock::now() + 2s;
    while (local_call(server.config, {{"command", "status"}}).at("queued").to_number<unsigned>() == 0 && Clock::now() < deadline)
        std::this_thread::sleep_for(5ms);
    auto full = server.call("/v1/chat/completions", R"({"model":"synthetic","messages":[{"role":"user","content":"hello"}]})");
    queued.join();
    server.state->continue_stream = true; first.join();
    REQUIRE(full.result_int() == 429);
    REQUIRE(queued_status == 504);
    REQUIRE(first_status == 200);
    auto history = finished_history(server);
    REQUIRE(history.size() == 3);
    REQUIRE(history[0].at("cost").at("amount_nano") == 0);
    REQUIRE(history[1].at("cost").at("amount_nano") == 0);
    REQUIRE(server.state->calls == 1);
}

TEST_CASE("Readiness requires a nonempty configured API key", "[generation][http][config]") {
    GenerationServer server(true);
    REQUIRE(server.call("/ready", {}, http::verb::get).result_int() == 200);
    server.config.api_key.clear();
    atomic_write(server.config.config_file, json::serialize(server.config.to_json()), true);
    local_call(server.config, {{"command", "config.reload"}});
    auto response = server.call("/ready", {}, http::verb::get);
    REQUIRE(response.result_int() == 503);
    REQUIRE_FALSE(bool_or(json::parse(response.body()).as_object(), "ready"));
    REQUIRE_FALSE(bool_or(local_call(server.config, {{"command", "status"}}), "ready"));
    REQUIRE(server.call("/v1/models", {}, http::verb::get).result_int() == 401);
    REQUIRE(server.state->calls == 0);
}

TEST_CASE("Probe-all records one expired session and continues probing healthy accounts", "[generation][management][http]") {
    GenerationServer server(true);
    REQUIRE(server.call("/ready", {}, http::verb::get).result_int() == 200);
    auto before = local_call(server.config, {{"command", "accounts.list"}});
    auto& accounts = before.at("accounts").as_array();
    REQUIRE(accounts.size() == 2);
    std::string first, second;
    for (auto& value : accounts) {
        auto& account = value.as_object();
        if (string_or(account, "name") == "Synthetic first") first = string_or(account, "id");
        if (string_or(account, "name") == "Synthetic second") second = string_or(account, "id");
    }
    REQUIRE_FALSE(first.empty());
    REQUIRE_FALSE(second.empty());
    auto queued = local_call(server.config, {{"command", "accounts.probe"}, {"all", true}});
    REQUIRE(string_or(queued, "status") == "queued");
    auto operation = await_operation(server.config, queued);
    REQUIRE(string_or(operation, "status") == "done");
    auto& results = operation.at("result").as_object().at("accounts").as_array();
    REQUIRE(results.size() == 2);
    unsigned failures = 0, successes = 0;
    for (auto& value : results) {
        auto& result = value.as_object();
        if (string_or(result, "account_id") == first) {
            REQUIRE(string_or(result, "status") == "failed");
            auto& error = result.at("error").as_object();
            REQUIRE(error.at("status") == 401);
            REQUIRE(error.at("code") == "session_expired");
            ++failures;
        } else if (string_or(result, "account_id") == second) {
            REQUIRE(bool_or(result, "ok"));
            REQUIRE_FALSE(result.if_contains("error"));
            ++successes;
        } else FAIL("Probe result refers to an unknown synthetic account");
    }
    REQUIRE(failures == 1);
    REQUIRE(successes == 1);
    {
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->probed_accounts.size() == 2);
        REQUIRE(server.state->probed_accounts[0] != server.state->probed_accounts[1]);
    }
    auto after = local_call(server.config, {{"command", "accounts.list"}});
    for (auto& value : after.at("accounts").as_array()) {
        auto& account = value.as_object();
        REQUIRE(account.at("expired").is_bool());
        REQUIRE(account.at("expired").as_bool() == (string_or(account, "id") == first));
    }
    auto single = await_operation(server.config, local_call(
        server.config, {{"command", "accounts.probe"}, {"id", first}}));
    REQUIRE(string_or(single, "status") == "failed");
    REQUIRE(single.at("error").as_object().at("status") == 401);
    REQUIRE(single.at("error").as_object().at("code") == "session_expired");
    auto generated = server.call("/v1beta/models/synthetic-unary:generateContent",
                                R"({"contents":[{"parts":[{"text":"healthy account remains usable"}]}]})");
    REQUIRE(generated.result_int() == 200);
    {
        std::lock_guard lock(server.state->mutex);
        REQUIRE(server.state->account_id == second);
    }
    local_call(server.config, {{"command", "accounts.remove"}, {"id", second}});
    auto not_ready = server.call("/ready", {}, http::verb::get);
    REQUIRE(not_ready.result_int() == 503);
    REQUIRE(json::parse(not_ready.body()).as_object().at("ready") == false);
    REQUIRE_FALSE(server.failed);
}

namespace {
json::object account_entry(Store& store, const std::string& id) {
    for (auto& value : store.account_status())
        if (string_or(value.as_object(), "id") == id) return value.as_object();
    FAIL("account missing: " << id);
    return {};
}
bool has_cooldown(const json::object& account, std::string_view model) {
    for (const auto& failure : account.at("failures").as_array())
        if (string_or(failure.as_object(), "model") == model &&
            failure.as_object().at("until").to_number<std::int64_t>() > unix_seconds())
            return true;
    return false;
}
http::response<http::string_body> generate_once(GenerationServer& server, const std::string& model) {
    return server.call("/v1beta/models/" + model + ":generateContent", R"({"contents":[{"parts":[{"text":"question"}]}]})");
}
}

TEST_CASE("A BotGuard 403 rebuilds the session in place before penalizing the account", "[generation][http][recovery]") {
    GenerationServer server;
    auto response = generate_once(server, "synthetic-permission-once");
    REQUIRE(response.result_int() == 200);
    const auto& attempts = server.state->attempted_accounts;
    REQUIRE(attempts.size() == 2);
    CHECK(attempts[0] == attempts[1]);
    CHECK(server.state->session_resets == 1);
    CHECK(server.state->browser_closes == 0);
    Store store(server.config.data_dir);
    CHECK_FALSE(has_cooldown(account_entry(store, attempts[0]), "synthetic-permission-once"));
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("A repeated 403 after rebuilding cools the model and switches without restarting the browser", "[generation][http][recovery]") {
    GenerationServer server;
    auto response = generate_once(server, "synthetic-permission-always");
    REQUIRE(response.result_int() == 403);
    const auto& attempts = server.state->attempted_accounts;
    REQUIRE(attempts.size() == 3);
    CHECK(attempts[0] == attempts[1]);
    CHECK(attempts[2] != attempts[0]);
    CHECK(server.state->session_resets == 1);
    CHECK(server.state->browser_closes == 0);
    Store store(server.config.data_dir);
    for (const auto& id : {attempts[0], attempts[2]}) {
        auto account = account_entry(store, id);
        CHECK(has_cooldown(account, "synthetic-permission-always"));
        CHECK_FALSE(account.at("expired").as_bool());
    }
    // A different model on the same accounts is unaffected.
    CHECK(store.choose("another-model"));
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Backend counters record Code 7 denials, recoveries, cooldowns and sign-in redirects", "[generation][http][recovery][diagnostics]") {
    const auto total = [](const json::object& events, std::string_view event) -> std::int64_t {
        const auto& backend = events.at("backends").at("custom").as_object();
        auto found = backend.if_contains(event);
        return found ? found->at("total").to_number<std::int64_t>() : 0;
    };
    {
        GenerationServer server;
        REQUIRE(generate_once(server, "synthetic-permission-always").result_int() == 403);
        Store store(server.config.data_dir);
        const auto events = store.backend_events();
        CHECK(total(events, "permission_denied") == static_cast<std::int64_t>(server.state->attempted_accounts.size()));
        CHECK(total(events, "session_rebuild") == 1);
        CHECK(total(events, "permission_cooldown") == 2);
        CHECK(total(events, "login_redirect") == 0);
        REQUIRE_FALSE(server.failed);
    }
    {
        GenerationServer server;
        REQUIRE(generate_once(server, "synthetic-session-expired").result_int() == 401);
        Store store(server.config.data_dir);
        const auto events = store.backend_events();
        CHECK(total(events, "login_redirect") == 3);
        CHECK(total(events, "login_expired") == 2);
        CHECK(total(events, "permission_denied") == 0);
        REQUIRE_FALSE(server.failed);
    }
}

TEST_CASE("RPC authentication failures cool accounts briefly instead of expiring them", "[generation][http][recovery]") {
    for (const std::string model : {"synthetic-upstream-auth", "synthetic-identity-mismatch"}) {
        GenerationServer server;
        INFO(model);
        auto response = generate_once(server, model);
        REQUIRE(response.result_int() == 401);
        Store store(server.config.data_dir);
        for (const auto& id : server.state->attempted_accounts) {
            auto account = account_entry(store, id);
            CHECK_FALSE(account.at("expired").as_bool());
            CHECK(has_cooldown(account, "*"));
        }
        // Identity confusion is deterministic: it switches without a rebuild.
        CHECK(server.state->session_resets == (model == "synthetic-upstream-auth" ? 1u : 0u));
        CHECK(server.state->browser_closes == 0);
        REQUIRE_FALSE(server.failed);
    }
}

TEST_CASE("A sign-in redirect expires an account only after a fresh session also redirects", "[generation][http][recovery]") {
    GenerationServer server;
    auto response = generate_once(server, "synthetic-session-expired");
    REQUIRE(response.result_int() == 401);
    const auto& attempts = server.state->attempted_accounts;
    REQUIRE(attempts.size() == 3);
    CHECK(attempts[0] == attempts[1]);
    CHECK(server.state->session_resets == 1);
    Store store(server.config.data_dir);
    // Both accounts redirected on a fresh session (the second account's session
    // is new by construction), so both are reported expired.
    CHECK(account_entry(store, attempts[0]).at("expired").as_bool());
    CHECK(account_entry(store, attempts[2]).at("expired").as_bool());
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Upstream server errors retry the same account without cooldown", "[generation][http][recovery]") {
    {
        GenerationServer server;
        auto response = generate_once(server, "synthetic-server-error-once");
        REQUIRE(response.result_int() == 200);
        const auto& attempts = server.state->attempted_accounts;
        REQUIRE(attempts.size() == 2);
        CHECK(attempts[0] == attempts[1]);
        CHECK(server.state->session_resets == 0);
        CHECK(server.state->browser_closes == 0);
        REQUIRE_FALSE(server.failed);
    }
    GenerationServer server;
    auto response = generate_once(server, "synthetic-server-error-always");
    REQUIRE(response.result_int() == 503);
    const auto& attempts = server.state->attempted_accounts;
    REQUIRE(attempts.size() == 3);
    for (const auto& id : attempts) CHECK(id == attempts.front());
    Store store(server.config.data_dir);
    auto account = account_entry(store, attempts.front());
    CHECK_FALSE(has_cooldown(account, "synthetic-server-error-always"));
    CHECK_FALSE(account.at("expired").as_bool());
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("A browser failure restarts the browser once and keeps the account", "[generation][http][recovery]") {
    {
        GenerationServer server;
        auto response = generate_once(server, "synthetic-incompatible-once");
        REQUIRE(response.result_int() == 200);
        const auto& attempts = server.state->attempted_accounts;
        REQUIRE(attempts.size() == 2);
        CHECK(attempts[0] == attempts[1]);
        CHECK(server.state->browser_closes == 1);
        REQUIRE_FALSE(server.failed);
        // Verify P1 enriched journal records on retry + success (no http_request 200 noise).
        const auto read_journal_lines = [&](const fs::path &dir) {
            std::vector<json::object> out;
            std::ifstream in(dir / "management.log", std::ios::binary);
            std::string line;
            while (std::getline(in, line)) {
                boost::system::error_code ec;
                auto val = json::parse(line, ec);
                if (!ec && val.is_object()) out.push_back(std::move(val.as_object()));
            }
            return out;
        };
        bool saw_attempt = false, saw_attempt_failed = false, saw_generation = false, saw_http_200 = false;
        for (int wait = 0; wait < 40 && !saw_generation; ++wait) {
            for (const auto &rec : read_journal_lines(server.config.data_dir)) {
                const auto ev = string_or(rec, "event");
                if (ev == "generation_attempt" && rec.contains("model") && rec.contains("backend"))
                    saw_attempt = true;
                if (ev == "generation_attempt_failed" && string_or(rec, "code") == "browser_incompatible" &&
                    string_or(rec, "action") == "restart_browser" && rec.contains("elapsed_ms"))
                    saw_attempt_failed = true;
                if (ev == "generation" && string_or(rec, "error").empty()) {
                    saw_generation = true;
                    CHECK(string_or(rec, "level") == "info");
                    CHECK_FALSE(string_or(rec, "account_id").empty());
                    CHECK_FALSE(string_or(rec, "backend").empty());
                    CHECK_FALSE(string_or(rec, "endpoint").empty());
                    CHECK(rec.contains("rounds"));
                    CHECK(rec.contains("ttft_ms"));
                }
                if (ev == "http_request" && rec.at("status").as_int64() < 400)
                    saw_http_200 = true;
            }
            if (!saw_generation) std::this_thread::sleep_for(25ms);
        }
        CHECK(saw_attempt);
        CHECK(saw_attempt_failed);
        CHECK(saw_generation);
        CHECK_FALSE(saw_http_200);
    }
    GenerationServer server;
    auto response = generate_once(server, "synthetic-incompatible-always");
    REQUIRE(response.result_int() == 502);
    REQUIRE(server.state->attempted_accounts.size() == 2);
    CHECK(server.state->browser_closes == 1);
    Store store(server.config.data_dir);
    CHECK_FALSE(has_cooldown(account_entry(store, server.state->attempted_accounts.front()), "synthetic-incompatible-always"));
    REQUIRE_FALSE(server.failed);
    // Terminal browser failure emits browser_failure with account_id/backend and error-level generation + http_request 502.
    const auto read_journal_lines = [&](const fs::path &dir) {
        std::vector<json::object> out;
        std::ifstream in(dir / "management.log", std::ios::binary);
        std::string line;
        while (std::getline(in, line)) {
            boost::system::error_code ec;
            auto val = json::parse(line, ec);
            if (!ec && val.is_object()) out.push_back(std::move(val.as_object()));
        }
        return out;
    };
    bool saw_browser_failure = false, saw_failed_gen = false, saw_http_502 = false;
    for (int wait = 0; wait < 40 && !(saw_browser_failure && saw_failed_gen && saw_http_502); ++wait) {
        for (const auto &rec : read_journal_lines(server.config.data_dir)) {
            const auto ev = string_or(rec, "event");
            if (ev == "browser_failure" && string_or(rec, "code") == "browser_incompatible") {
                saw_browser_failure = true;
                CHECK(string_or(rec, "level") == "error");
                CHECK_FALSE(string_or(rec, "account_id").empty());
                CHECK_FALSE(string_or(rec, "backend").empty());
            }
            if (ev == "generation" && string_or(rec, "error") == "browser_incompatible") {
                saw_failed_gen = true;
                CHECK(string_or(rec, "level") == "error");
                CHECK(rec.at("http_status") == 502);
            }
            if (ev == "http_request" && rec.at("status") == 502) {
                saw_http_502 = true;
                CHECK(string_or(rec, "level") == "error");
                CHECK(string_or(rec, "method") == "POST");
                CHECK(rec.contains("request_id"));
            }
        }
        if (!(saw_browser_failure && saw_failed_gen && saw_http_502)) std::this_thread::sleep_for(25ms);
    }
    CHECK(saw_browser_failure);
    CHECK(saw_failed_gen);
    CHECK(saw_http_502);
}

TEST_CASE("Quota failover switches accounts without restarting the browser", "[generation][http][recovery]") {
    GenerationServer server;
    auto response = generate_once(server, "synthetic-model-rate");
    REQUIRE(response.result_int() == 200);
    REQUIRE(server.state->attempted_accounts.size() == 2);
    CHECK(server.state->browser_closes == 0);
    CHECK(server.state->session_resets == 0);
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Accounts that are only in auth cooldown get one probe attempt, not one per request", "[generation][http][recovery][auth-probe]") {
    GenerationServer server;
    // Both accounts fail authentication and enter the auth cooldown.
    REQUIRE(generate_once(server, "synthetic-upstream-auth").result_int() == 401);
    REQUIRE(server.state->attempted_accounts.size() == 3);
    // The next request still tries them instead of failing without an attempt.
    REQUIRE(generate_once(server, "synthetic-upstream-auth").result_int() == 401);
    const auto probed = server.state->attempted_accounts.size();
    CHECK(probed > 3);
    // The probes failed: further requests fail fast until the cooldown ends.
    auto response = generate_once(server, "synthetic-upstream-auth");
    REQUIRE(response.result_int() == 503);
    CHECK(response.body().find("no_account") != std::string::npos);
    CHECK(server.state->attempted_accounts.size() == probed);
    REQUIRE_FALSE(server.failed);
}

namespace {
void set_keepalive(GenerationServer &server, unsigned seconds) {
    server.config.nonstream_keepalive_seconds = seconds;
    atomic_write(server.config.config_file, json::serialize(server.config.to_json()), true);
    REQUIRE(local_call(server.config, {{"command", "config.reload"}}).at("status") == "reloaded");
}
struct KeepaliveCase {
    std::string target, body;
};
std::vector<KeepaliveCase> keepalive_cases(const std::string &model) {
    return {{"/v1/chat/completions",
             R"({"model":")" + model + R"(","messages":[{"role":"user","content":"hello"}]})"},
            {"/v1/responses", R"({"model":")" + model + R"(","input":"hello"})"},
            {"/v1beta/models/" + model + ":generateContent", R"({"contents":[{"parts":[{"text":"hello"}]}]})"},
            {"/v1/messages",
             R"({"model":")" + model + R"(","max_tokens":64,"messages":[{"role":"user","content":"hello"}]})"}};
}
std::size_t leading_newlines(std::string_view body) {
    std::size_t count = 0;
    while (count < body.size() && body[count] == '\n') ++count;
    return count;
}
}

TEST_CASE("Non-streaming keepalive commits 200 and writes newlines before the JSON body", "[generation][http][keepalive]") {
    GenerationServer server;
    // Off by default: a slow answer keeps the ordinary Content-Length response.
    auto plain = server.call("/v1/chat/completions", keepalive_cases("synthetic-slow")[0].body);
    REQUIRE(plain.result_int() == 200);
    REQUIRE_FALSE(plain.chunked());
    REQUIRE(leading_newlines(plain.body()) == 0);
    set_keepalive(server, 1);
    for (const auto &item : keepalive_cases("synthetic-slow")) {
        INFO(item.target);
        auto response = server.call(item.target, item.body);
        REQUIRE(response.result_int() == 200);
        REQUIRE(response.chunked());
        REQUIRE(response[http::field::content_type] == "application/json; charset=utf-8");
        REQUIRE(response["X-Accel-Buffering"] == "no");
        REQUIRE(leading_newlines(response.body()) >= 2);
        REQUIRE(response.body().find("hello world") != std::string::npos);
        REQUIRE(json::parse(response.body()).is_object());
    }
    // An answer within the interval is unchanged.
    for (const auto &item : keepalive_cases("synthetic")) {
        INFO(item.target);
        auto response = server.call(item.target, item.body);
        REQUIRE(response.result_int() == 200);
        REQUIRE_FALSE(response.chunked());
        REQUIRE(leading_newlines(response.body()) == 0);
    }
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("An error after a keepalive commit is the JSON body and keeps its real status in history", "[generation][http][keepalive]") {
    GenerationServer server;
    set_keepalive(server, 1);
    auto chat = server.call("/v1/chat/completions", keepalive_cases("synthetic-slow-error")[0].body);
    REQUIRE(chat.result_int() == 200);
    REQUIRE(leading_newlines(chat.body()) >= 2);
    auto error = json::parse(chat.body()).as_object();
    REQUIRE(error.at("error").at("code") == "synthetic_upstream_failure");
    auto &partial = error.at("ais2api").at("partial_response").as_object();
    REQUIRE(partial.at("choices").as_array()[0].at("message").at("content") == "hello ");
    REQUIRE(partial.at("choices").as_array()[0].at("finish_reason").is_null());
    auto history = finished_history(server);
    REQUIRE(history.size() == 1);
    REQUIRE(history[0].at("status") == "failed");
    REQUIRE(history[0].at("http_status") == 502);
    REQUIRE(history[0].at("error") == "synthetic_upstream_failure");
    auto gemini = server.call(keepalive_cases("synthetic-slow-error")[2].target,
                              keepalive_cases("synthetic-slow-error")[2].body);
    REQUIRE(gemini.result_int() == 200);
    auto native = json::parse(gemini.body()).as_object();
    REQUIRE(native.at("error").at("code") == 502);
    REQUIRE(native.at("error").at("reason") == "synthetic_upstream_failure");
    REQUIRE(server.state->calls == 2);
}

TEST_CASE("Disconnecting during keepalive cancels the generation", "[generation][http][keepalive]") {
    GenerationServer server;
    set_keepalive(server, 1);
    {
        net::io_context io;
        tcp::socket socket(io);
        socket.connect({net::ip::make_address("127.0.0.1"), server.config.port});
        receive_timeout(socket);
        http::write(socket, server.request("/v1/chat/completions", keepalive_cases("synthetic-slow")[0].body));
        boost::beast::flat_buffer input;
        http::response_parser<http::string_body> parser;
        http::read_header(socket, input, parser);
        REQUIRE(parser.get().result_int() == 200);
        REQUIRE(parser.chunked());
    }
    const auto deadline = Clock::now() + 3s;
    while (!server.state->cancelled && Clock::now() < deadline)
        std::this_thread::sleep_for(5ms);
    REQUIRE(server.state->cancelled);
    auto history = finished_history(server);
    REQUIRE(history[0].at("status") == "cancelled");
}

namespace {
// Named SSE records as (event, data).
std::vector<std::pair<std::string, json::object>> named_sse(std::string_view body) {
    std::vector<std::pair<std::string, json::object>> records;
    std::size_t offset = 0;
    while (offset < body.size()) {
        auto end = body.find("\n\n", offset);
        if (end == std::string_view::npos) throw std::runtime_error("Truncated SSE record");
        auto record = body.substr(offset, end - offset);
        auto newline = record.find('\n');
        if (!record.starts_with("event: ") || newline == std::string_view::npos ||
            record.substr(newline + 1, 6) != "data: ")
            throw std::runtime_error("Unexpected SSE record");
        records.emplace_back(std::string(record.substr(7, newline - 7)),
                             json::parse(record.substr(newline + 7)).as_object());
        offset = end + 2;
    }
    return records;
}
http::response<http::string_body> get_models(GenerationServer &server, bool anthropic) {
    net::io_context io;
    tcp::socket socket(io);
    socket.connect({net::ip::make_address("127.0.0.1"), server.config.port});
    receive_timeout(socket);
    http::request<http::string_body> request(http::verb::get, "/v1/models", 11);
    request.set(http::field::host, "127.0.0.1");
    request.set("x-api-key", server.key);
    if (anthropic) request.set("anthropic-version", "2023-06-01");
    http::write(socket, request);
    boost::beast::flat_buffer input;
    http::response<http::string_body> response;
    http::read(socket, input, response);
    return response;
}
}

TEST_CASE("Anthropic Messages works over HTTP in unary and SSE", "[generation][http][anthropic]") {
    GenerationServer server;
    const std::string question =
        R"({"model":"synthetic-native-parts","max_tokens":64,"thinking":{"type":"adaptive"},"messages":[{"role":"user","content":"question"}]})";
    auto unary = server.call("/v1/messages", question, http::verb::post, "x-api-key");
    REQUIRE(unary.result_int() == 200);
    auto message = json::parse(unary.body()).as_object();
    REQUIRE(message.at("type") == "message");
    REQUIRE(message.at("stop_reason") == "end_turn");
    const auto &content = message.at("content").as_array();
    // The answer's late signature is dropped: the text stays the last block.
    REQUIRE(content.size() == 2);
    REQUIRE(content[0].at("thinking") == "thinking");
    REQUIRE(content[1].at("text") == "answer");

    auto streaming = question;
    streaming.insert(1, R"("stream":true,)");
    auto stream = server.call("/v1/messages", streaming, http::verb::post, "x-api-key");
    REQUIRE(stream.result_int() == 200);
    REQUIRE(stream[http::field::content_type] == "text/event-stream");
    auto records = named_sse(stream.body());
    REQUIRE(records.front().first == "message_start");
    REQUIRE(records.back().first == "message_stop");
    std::string thinking, text;
    for (const auto &[name, data] : records) {
        REQUIRE(data.at("type").as_string() == name);
        if (name != "content_block_delta") continue;
        auto &delta = data.at("delta").as_object();
        REQUIRE(delta.at("type") != "signature_delta");
        if (delta.at("type") == "thinking_delta") thinking += std::string(delta.at("thinking").as_string());
        if (delta.at("type") == "text_delta") text += std::string(delta.at("text").as_string());
    }
    REQUIRE(thinking == "thinking");
    REQUIRE(text == "answer");

    // A tool call, then its result with the thought signature restored upstream.
    const std::string find = R"({"model":"synthetic-responses-tools","max_tokens":64,
        "tools":[{"name":"lookup","input_schema":{"type":"object","properties":{"q":{"type":"string"}}}}],
        "messages":[{"role":"user","content":"find"}]})";
    auto called = server.call("/v1/messages", find, http::verb::post, "x-api-key");
    REQUIRE(called.result_int() == 200);
    auto call = json::parse(called.body()).as_object();
    REQUIRE(call.at("stop_reason") == "tool_use");
    const auto &use = call.at("content").as_array()[0].as_object();
    REQUIRE(use.at("type") == "tool_use");
    REQUIRE(use.at("input") == json::object{{"q", "test"}});
    auto next = json::parse(find).as_object();
    next["model"] = "synthetic-unary";
    next.at("messages").as_array().push_back(json::object{{"role", "assistant"}, {"content", call.at("content")}});
    next.at("messages").as_array().push_back(json::object{
        {"role", "user"},
        {"content", json::array{json::object{{"type", "tool_result"}, {"tool_use_id", use.at("id")}, {"content", "found"}}}}});
    REQUIRE(server.call("/v1/messages", json::serialize(next), http::verb::post, "x-api-key").result_int() == 200);
    {
        std::lock_guard lock(server.state->mutex);
        auto &turns = server.state->request.at("contents").as_array();
        REQUIRE(turns[1].at("parts").as_array()[0].at("thoughtSignature") == "synthetic-tool-signature");
        REQUIRE(turns[2].at("parts").as_array()[0].at("functionResponse").at("name") == "lookup");
    }
    for (const auto &row : finished_history(server))
        REQUIRE(row.at("endpoint") == "messages");
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Anthropic errors, count_tokens and the model list use Anthropic shapes", "[generation][http][anthropic]") {
    GenerationServer server;
    auto missing = server.call("/v1/messages", R"({"model":"synthetic-unary","messages":[{"role":"user","content":"q"}]})");
    REQUIRE(missing.result_int() == 400);
    auto error = json::parse(missing.body()).as_object();
    REQUIRE(error.at("type") == "error");
    REQUIRE(error.at("error").at("type") == "invalid_request_error");
    auto denied = server.call("/v1/messages", R"({"model":"synthetic-unary","max_tokens":8,"messages":[]})",
                              http::verb::post, "");
    REQUIRE(denied.result_int() == 401);
    REQUIRE(json::parse(denied.body()).at("error").at("type") == "authentication_error");

    // Counting runs locally: no generation and no request record.
    const auto history = finished_history(server).size();
    const auto calls = server.state->calls.load();
    auto counted = server.call("/v1/messages/count_tokens",
                               R"({"model":"synthetic-unary","messages":[{"role":"user","content":"Hello, world!"}]})",
                               http::verb::post, "x-api-key");
    REQUIRE(counted.result_int() == 200);
    REQUIRE(json::parse(counted.body()) == json::object{{"input_tokens", 4}});
    auto rejected = server.call("/v1/messages/count_tokens", R"({"model":"synthetic-unary","messages":[{"role":"user","content":[{"type":"bogus"}]}]})");
    REQUIRE(rejected.result_int() == 400);
    REQUIRE(json::parse(rejected.body()).at("error").at("type") == "invalid_request_error");
    REQUIRE(server.state->calls == calls);
    std::this_thread::sleep_for(100ms);
    REQUIRE(finished_history(server).size() == history);

    auto anthropic = json::parse(get_models(server, true).body()).as_object();
    REQUIRE(anthropic.at("data").is_array());
    REQUIRE(anthropic.at("has_more") == false);
    for (const auto &model : anthropic.at("data").as_array())
        REQUIRE(model.at("type") == "model");
    auto openai = json::parse(get_models(server, false).body()).as_object();
    REQUIRE(openai.at("object") == "list");
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("PromptFeedback blocks return structured HTTP 200 filter states without retries across all four protocols",
          "[generation][http][prompt-feedback]") {
    GenerationServer server;
    auto send_protocol = [&](std::string_view protocol, const std::string &model, bool streaming,
                             bool include_thoughts = false) {
        std::string target, body;
        std::string auth = "Authorization";
        if (protocol == "gemini") {
            target = std::string("/v1beta/models/") + model + ":" +
                     (streaming ? "streamGenerateContent" : "generateContent");
            json::object req{{"contents", json::array{json::object{{"parts", json::array{json::object{{"text", "synthetic"}}}}}}}};
            if (include_thoughts)
                req["generationConfig"] = json::object{{"thinkingConfig", json::object{{"includeThoughts", true}}}};
            body = json::serialize(req);
        } else if (protocol == "chat") {
            target = "/v1/chat/completions";
            json::object req{{"model", model},
                             {"stream", streaming},
                             {"messages", json::array{json::object{{"role", "user"}, {"content", "synthetic"}}}}};
            body = json::serialize(req);
        } else if (protocol == "responses") {
            target = "/v1/responses";
            json::object req{{"model", model}, {"stream", streaming}, {"input", "synthetic"}};
            body = json::serialize(req);
        } else {
            target = "/v1/messages";
            auth = "x-api-key";
            json::object req{{"model", model},
                             {"max_tokens", 64},
                             {"stream", streaming},
                             {"messages", json::array{json::object{{"role", "user"}, {"content", "synthetic"}}}}};
            if (include_thoughts)
                req["thinking"] = json::object{{"type", "adaptive"}};
            body = json::serialize(req);
        }
        return server.call(target, body, http::verb::post, auth);
    };

    auto expected_calls = server.state->calls.load();
    for (auto [model, expected_reason] :
         {std::pair{"synthetic-prompt-blocked-prohibited", "PROHIBITED_CONTENT"},
          {"gemini-4-prompt-blocked-prohibited", "PROHIBITED_CONTENT"},
          {"synthetic-prompt-blocked-other", "OTHER"},
          {"synthetic-prompt-blocked-unknown", "OTHER"}}) {
        for (bool streaming : {false, true}) {
            for (std::string_view protocol : {"gemini", "chat", "responses", "anthropic"}) {
                INFO(model << " " << protocol << " streaming=" << streaming);
                auto response = send_protocol(protocol, model, streaming);
                ++expected_calls;
                REQUIRE(response.result_int() == 200);
                REQUIRE(server.state->calls == expected_calls);

                if (protocol == "gemini") {
                    if (!streaming) {
                        auto parsed = json::parse(response.body()).as_object();
                        CHECK_FALSE(parsed.contains("candidates"));
                        CHECK(parsed.at("promptFeedback").as_object().at("blockReason") == expected_reason);
                    } else {
                        CHECK(response.body().find(expected_reason) != std::string::npos);
                        CHECK(response.body().find("\"candidates\"") == std::string::npos);
                    }
                } else if (protocol == "chat") {
                    if (!streaming) {
                        auto parsed = json::parse(response.body()).as_object();
                        REQUIRE(parsed.at("choices").as_array().size() == 1);
                        CHECK(parsed.at("choices").as_array()[0].as_object().at("finish_reason") == "content_filter");
                    } else {
                        CHECK(response.body().find("content_filter") != std::string::npos);
                        CHECK(response.body().find("data: [DONE]") != std::string::npos);
                    }
                } else if (protocol == "responses") {
                    if (!streaming) {
                        auto parsed = json::parse(response.body()).as_object();
                        CHECK(parsed.at("status") == "incomplete");
                        CHECK(parsed.at("incomplete_details").as_object().at("reason") == "content_filter");
                        CHECK(parsed.at("output").as_array().empty());
                    } else {
                        auto records = named_sse(response.body());
                        REQUIRE_FALSE(records.empty());
                        CHECK(records.back().first == "response.incomplete");
                        const auto &resp = records.back().second.at("response").as_object();
                        CHECK(resp.at("status") == "incomplete");
                        CHECK(resp.at("incomplete_details").as_object().at("reason") == "content_filter");
                        CHECK(resp.at("output").as_array().empty());
                    }
                } else {
                    if (!streaming) {
                        auto parsed = json::parse(response.body()).as_object();
                        CHECK(parsed.at("stop_reason") == "refusal");
                        CHECK(parsed.at("content").as_array().empty());
                    } else {
                        auto records = named_sse(response.body());
                        REQUIRE(records.size() >= 3);
                        CHECK(records.front().first == "message_start");
                        CHECK(records[records.size() - 2].first == "message_delta");
                        CHECK(records[records.size() - 2].second.at("delta").as_object().at("stop_reason") == "refusal");
                        CHECK(records.back().first == "message_stop");
                    }
                }

                auto rows = finished_history(server);
                REQUIRE_FALSE(rows.empty());
                CHECK(rows[0].at("status") == "failed");
                CHECK(rows[0].at("error") == "content_filter");
                CHECK(rows[0].at("finish_reason") == expected_reason);
                CHECK(rows[0].at("http_status") == 200);
                CHECK(rows[0].at("attempt_count") == 1);
            }
        }
    }

    // Mid-stream block after thinking + text preserves content and terminal filter state
    // in both zero-budget and budgeted (Gemini 4) continuation modes.
    for (const std::string &model :
         {std::string("synthetic-prompt-blocked-midstream"), std::string("gemini-4-prompt-blocked-midstream")}) {
        for (bool streaming : {false, true}) {
            for (std::string_view protocol : {"gemini", "chat", "responses", "anthropic"}) {
                INFO(model << " " << protocol << " streaming=" << streaming);
                auto response = send_protocol(protocol, model, streaming, true);
                ++expected_calls;
                REQUIRE(response.result_int() == 200);
                REQUIRE(server.state->calls == expected_calls);
                CHECK(response.body().find("partial") != std::string::npos);
                CHECK(response.body().find("thinking") != std::string::npos);
                if (protocol == "gemini") {
                    CHECK(response.body().find("PROHIBITED_CONTENT") != std::string::npos);
                    CHECK(response.body().find("Mid-stream block") != std::string::npos);
                } else if (protocol == "anthropic") {
                    CHECK(response.body().find("refusal") != std::string::npos);
                } else {
                    CHECK(response.body().find("content_filter") != std::string::npos);
                    if (protocol == "responses")
                        CHECK(response.body().find(streaming ? "response.incomplete" : "\"incomplete\"") !=
                              std::string::npos);
                }
                auto rows = finished_history(server);
                CHECK(rows[0].at("status") == "failed");
                CHECK(rows[0].at("error") == "content_filter");
                CHECK(rows[0].at("finish_reason") == "PROHIBITED_CONTENT");
                CHECK(rows[0].at("attempt_count") == 1);
            }
        }
    }

    // Unblocked chunk[1] ([0, ratings]) without a candidate finish still fails with 502 incomplete_upstream.
    {
        auto response = send_protocol("gemini", "synthetic-prompt-unblocked-incomplete", false);
        REQUIRE(response.result_int() == 502);
        CHECK(response.body().find("incomplete_upstream") != std::string::npos);
    }
    REQUIRE_FALSE(server.failed);
}

TEST_CASE("Gemini 4 content-filter streams close promptly across all four protocols when upstream hangs without EOF",
          "[generation][http][continuation][diagnostics]") {
    GenerationServer server;
    auto send_stream = [&](std::string_view protocol, const std::string &model) {
        std::string target, body, auth = "Authorization";
        if (protocol == "gemini") {
            target = "/v1beta/models/" + model + ":streamGenerateContent?alt=sse";
            body = json::serialize(json::object{
                {"contents", json::array{json::object{{"parts", json::array{json::object{{"text", "synthetic"}}}}}}}});
        } else if (protocol == "chat") {
            target = "/v1/chat/completions";
            body = json::serialize(json::object{
                {"model", model},
                {"stream", true},
                {"messages", json::array{json::object{{"role", "user"}, {"content", "synthetic"}}}}});
        } else if (protocol == "responses") {
            target = "/v1/responses";
            body = json::serialize(json::object{{"model", model}, {"stream", true}, {"input", "synthetic"}});
        } else {
            target = "/v1/messages";
            auth = "x-api-key";
            body = json::serialize(json::object{
                {"model", model},
                {"max_tokens", 64},
                {"stream", true},
                {"messages", json::array{json::object{{"role", "user"}, {"content", "synthetic"}}}}});
        }
        return server.call(target, body, http::verb::post, auth);
    };

    auto expected_calls = server.state->calls.load();
    auto expected_aborts = server.state->stream_aborts.load();
    for (auto [model, expect_complete] :
         {std::pair{"gemini-4-hang-blocked-complete", true},
          {"gemini-4-hang-blocked-open", false}}) {
        for (std::string_view protocol : {"gemini", "chat", "responses", "anthropic"}) {
            INFO(model << " " << protocol << " parser_complete=" << expect_complete);
            const auto started = Clock::now();
            auto response = send_stream(protocol, model);
            const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now() - started);
            ++expected_calls;
            ++expected_aborts;
            REQUIRE(response.result_int() == 200);
            CHECK(elapsed < 2000ms);
            CHECK(server.state->calls == expected_calls);
            CHECK(server.state->stream_aborts == expected_aborts);
            CHECK(response.body().find("partial ") != std::string::npos);

            if (protocol == "gemini") {
                CHECK(response.body().find("PROHIBITED_CONTENT") != std::string::npos);
            } else if (protocol == "chat") {
                CHECK(response.body().find("content_filter") != std::string::npos);
                CHECK(response.body().find("data: [DONE]") != std::string::npos);
            } else if (protocol == "responses") {
                auto records = named_sse(response.body());
                REQUIRE_FALSE(records.empty());
                CHECK(records.back().first == "response.incomplete");
                const auto &resp = records.back().second.at("response").as_object();
                CHECK(resp.at("status") == "incomplete");
                CHECK(resp.at("incomplete_details").as_object().at("reason") == "content_filter");
            } else {
                auto records = named_sse(response.body());
                REQUIRE(records.size() >= 3);
                CHECK(records.front().first == "message_start");
                CHECK(records[records.size() - 2].first == "message_delta");
                CHECK(records[records.size() - 2].second.at("delta").as_object().at("stop_reason") == "refusal");
                CHECK(records.back().first == "message_stop");
            }

            auto rows = finished_history(server);
            REQUIRE_FALSE(rows.empty());
            CHECK(rows[0].at("status") == "failed");
            CHECK(rows[0].at("error") == "content_filter");
            CHECK(rows[0].at("finish_reason") == "PROHIBITED_CONTENT");
            CHECK(rows[0].at("http_status") == 200);
            CHECK(rows[0].at("attempt_count") == 1);
        }
    }

    // Service logs are written asynchronously; wait until all 8 terminal records flush.
    logs::Journal journal(server.config.data_dir);
    JournalExcerpt excerpt;
    std::vector<json::object> terminal_records;
    for (const auto until = Clock::now() + 5s; Clock::now() < until; std::this_thread::sleep_for(20ms)) {
        excerpt = recent_journal_records(journal, 50, 300);
        terminal_records.clear();
        for (const auto &item : excerpt.timeline)
            if (item.is_object() && string_or(item.as_object(), "event") == "generation_stream_terminal")
                terminal_records.push_back(item.as_object());
        if (terminal_records.size() == 8)
            break;
    }
    REQUIRE(terminal_records.size() == 8);
    std::size_t complete_count = 0, open_count = 0;
    for (const auto &record : terminal_records) {
        CHECK(string_or(record, "reason") == "PROHIBITED_CONTENT");
        CHECK(bool_or(record, "early_closed"));
        CHECK(record.at("round").to_number<std::int64_t>() == 1);
        CHECK(record.at("idle_before_terminal_ms").to_number<std::int64_t>() >= 0);
        CHECK(record.at("terminal_to_done_ms").to_number<std::int64_t>() >= 50);
        if (bool_or(record, "parser_complete")) ++complete_count;
        else ++open_count;
    }
    CHECK(complete_count == 4);
    CHECK(open_count == 4);

    DiagnosticsSources sources;
    sources.platform = "windows-x64";
    sources.accounts = Store(server.config.data_dir).account_status();
    sources.journal = excerpt.failures;
    sources.timeline = excerpt.timeline;
    const auto report = safe_report(sources);
    const auto serialized = json::serialize(report);
    for (auto private_text : {"partial ", "acc_", "synthetic-wire-response", "chatcmpl-", "resp_", "msg_"}) {
        INFO(private_text);
        CHECK(serialized.find(private_text) == std::string::npos);
    }
    std::size_t safe_terminal_count = 0;
    for (const auto &item : report.at("timeline").as_array()) {
        const auto &entry = item.as_object();
        if (string_or(entry, "event") != "generation_stream_terminal")
            continue;
        ++safe_terminal_count;
        CHECK(string_or(entry, "reason") == "PROHIBITED_CONTENT");
        CHECK(bool_or(entry, "early_closed"));
        CHECK(entry.contains("backend"));
        CHECK(entry.at("round").to_number<std::int64_t>() == 1);
        CHECK(entry.contains("parser_complete"));
        CHECK(entry.contains("idle_before_terminal_ms"));
        CHECK(entry.contains("terminal_to_done_ms"));
        CHECK(entry.contains("account"));
        CHECK(entry.contains("request"));
        CHECK_FALSE(entry.contains("account_id"));
        CHECK_FALSE(entry.contains("request_id"));
    }
    CHECK(safe_terminal_count == 8);
    REQUIRE_FALSE(server.failed);
}

// Manual end-to-end check with a real client (for example Claude Code) and no
// account: serves synthetic-agent until the stop file appears. Set
// AIS2API_AGENT_SERVER to a directory; this case writes server.json there
// (port and key), the file the agent reads, and every lowered request.
TEST_CASE("Scripted agent server for manual client checks", "[.agent-server]") {
    const char *root = std::getenv("AIS2API_AGENT_SERVER");
    if (!root) SKIP("AIS2API_AGENT_SERVER is not set");
    const fs::path directory(root);
    GenerationServer server(false, 0, 64, 600, 120, [](Config &config) {
        config.limits.request_bytes = 32 * 1024 * 1024;
        config.limits.object_bytes = 64 * 1024 * 1024;
        config.limits.relay_bytes = 1024 * 1024;
    });
    fs::create_directories(directory / "requests");
    atomic_write(directory / "agent-file.txt", "The scripted agent read this file.\n", false);
    server.state->agent_file = fs::absolute(directory / "agent-file.txt").generic_string();
    server.state->agent_dump = directory / "requests";
    atomic_write(directory / "server.json",
                 json::serialize(json::object{{"port", server.config.port}, {"key", server.key}}), true);
    for (const auto deadline = Clock::now() + 30min; !fs::exists(directory / "stop") && Clock::now() < deadline;)
        std::this_thread::sleep_for(200ms);
    REQUIRE_FALSE(server.failed);
}
