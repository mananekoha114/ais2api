// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#include "browser_generation_fixture.hpp"
#include <catch2/catch_test_macros.hpp>
#include <algorithm>
#include <condition_variable>
#include <mutex>
#include <thread>

using namespace ais2api;
using namespace std::chrono_literals;
namespace gf = generation_fixture;
namespace {
Request request(bool streaming = false) {
    return normalize_gemini(
        "gemini-4-synthetic",
        json::parse(
            R"({"contents":[{"parts":[{"text":"original context"}]}],"generationConfig":{"maxOutputTokens":65536}})")
            .as_object(),
        streaming, Config{});
}
std::string run(gf::Script &script, const Request &r, std::vector<GenerationEvent> &events,
                Limits limits = {}, std::stop_token cancel = {}, EventSink observe = {},
                bool retry_enabled = true, browser_detail::StreamDrainPolicy drain = {}) {
    try {
        browser_detail::run_generation(
            r, limits, retry_enabled, script.io(r),
            [&](GenerationEvent event) {
                if (observe)
                    observe(event);
                events.push_back(std::move(event));
            },
            cancel, drain);
    } catch (const Error &error) {
        return error.code;
    }
    return {};
}
std::size_t count(const std::vector<GenerationEvent> &events, GenerationEvent::Kind kind) {
    return std::count_if(events.begin(), events.end(),
                         [&](const auto &e) { return e.kind == kind; });
}
} // namespace

TEST_CASE("Browser continuation replays one empty HTTP denial with the identical body",
          "[browser][continuation][continuation-retry]") {
    gf::Script script;
    script.attempts = {gf::first(), {gf::denied()}, gf::last()};
    std::vector<GenerationEvent> events;
    REQUIRE(run(script, request(), events).empty());
    REQUIRE(script.bodies.size() == 3);
    REQUIRE(script.checkpoints == std::vector<std::string>{"", "private-synthetic-checkpoint"});
    CHECK(script.bodies[1] == script.bodies[2]);
    CHECK(script.bodies[0] != script.bodies[1]);
    CHECK(json::parse(script.bodies[2]).at(4) == "!synthetic-snapshot");
    CHECK(json::parse(script.bodies[2]).at(16) == "private-synthetic-checkpoint");
    REQUIRE(script.acknowledgments.size() == 3);
    CHECK(script.acknowledgments[0] == std::vector<std::uint64_t>{0, 1});
    CHECK(script.acknowledgments[1] == std::vector<std::uint64_t>{0});
    CHECK(script.acknowledgments[2] == std::vector<std::uint64_t>{0, 1});
    CHECK(script.completions == 2);
    CHECK(count(events, GenerationEvent::Kind::round_finished) == 1);
    CHECK(count(events, GenerationEvent::Kind::continuation_started) == 1);
    CHECK(count(events, GenerationEvent::Kind::continuation_failed) == 1);
    CHECK(count(events, GenerationEvent::Kind::continuation_retry_started) == 1);
    auto failure = std::find_if(events.begin(), events.end(), [](const auto &e) {
        return e.kind == GenerationEvent::Kind::continuation_failed;
    });
    REQUIRE(failure != events.end());
    CHECK(failure->data == json::object{{"error", "permission_denied"}});
    CHECK(script.sent_at[2] - script.sent_at[1] >= 1900ms);
    unsigned finishes = 0;
    std::string text;
    for (const auto &event : events) {
        CHECK(json::serialize(event.data).find("private-synthetic-checkpoint") ==
              std::string::npos);
        if (event.kind != GenerationEvent::Kind::chunk)
            continue;
        if (auto candidates = event.data.if_contains("candidates"))
            for (const auto &value : candidates->as_array()) {
                const auto &candidate = value.as_object();
                finishes += candidate.contains("finishReason");
                if (auto content = candidate.if_contains("content"))
                    for (const auto &part : content->at("parts").as_array())
                        text += string_or(part.as_object(), "text");
            }
    }
    CHECK(text == "hello world");
    CHECK(finishes == 1);
}

TEST_CASE("Browser relay preserves UTF-8 and acknowledges arbitrary byte splits",
          "[browser][continuation][continuation-retry]") {
    const auto bytes = gf::stream(gf::reply("雪 and \"quoted\"", 3, 1));
    for (std::size_t split = 1; split < bytes.size(); ++split) {
        INFO("split=" << split);
        gf::Script script;
        script.attempts = {{gf::pending(std::string_view(bytes).substr(0, split)),
                            gf::pending(std::string_view(bytes).substr(split), 2), gf::done()}};
        std::vector<GenerationEvent> events;
        REQUIRE(run(script, request(), events).empty());
        CHECK(script.acknowledgments.front() == std::vector<std::uint64_t>{0, 1, 2});
        std::string text;
        for (const auto &event : events)
            if (auto candidates = event.data.if_contains("candidates"))
                for (const auto &candidate : candidates->as_array())
                    if (auto content = candidate.as_object().if_contains("content"))
                        for (const auto &part : content->at("parts").as_array())
                            text += string_or(part.as_object(), "text");
        CHECK(text == "雪 and \"quoted\"");
        CHECK(script.bodies.size() == 1);
    }
}

TEST_CASE("The continuation retry budget belongs to the whole generation",
          "[browser][continuation][continuation-retry]") {
    gf::Script script;
    auto r = request();
    SECTION("a second denial ends the answer") {
        script.attempts = {gf::first(), {gf::denied()}, {gf::denied()}};
    }
    SECTION("a later checkpoint cannot allocate another retry") {
        r.output_budget = 100000;
        script.attempts = {gf::first(),
                           {gf::denied()},
                           gf::response(gf::reply("world", 32768, 2, "second-checkpoint", 77744)),
                           {gf::denied()}};
    }
    std::vector<GenerationEvent> events;
    CHECK(run(script, r, events) == "permission_denied");
    CHECK(script.bodies.size() == script.attempts.size());
    CHECK(count(events, GenerationEvent::Kind::continuation_retry_started) == 1);
}

TEST_CASE("Disabling continuation retries preserves normal continuation", "[browser][continuation][continuation-retry]") {
    gf::Script script;
    std::vector<GenerationEvent> events;
    SECTION("an empty denial is returned without another attempt") {
        script.attempts = {gf::first(), {gf::denied()}};
        CHECK(run(script, request(), events, {}, {}, {}, false) == "permission_denied");
    }
    SECTION("a successful continuation still finishes") {
        script.attempts = {gf::first(), gf::last()};
        CHECK(run(script, request(), events, {}, {}, {}, false).empty());
    }
    CHECK(script.bodies.size() == 2);
    CHECK(count(events, GenerationEvent::Kind::continuation_retry_started) == 0);
}

TEST_CASE("Configured continuation retries share an exact whole-answer budget", "[browser][continuation][continuation-retry]") {
    gf::Script script;
    auto r = request();
    Limits limits;
    limits.max_continuation_retries = 2;
    std::string expected = "permission_denied";
    SECTION("two denials can recover at the same checkpoint") {
        script.attempts = {gf::first(), {gf::denied()}, {gf::denied()}, gf::last()};
        expected.clear();
    }
    SECTION("a third denial cannot allocate another attempt") {
        script.attempts = {gf::first(), {gf::denied()}, {gf::denied()}, {gf::denied()}};
    }
    SECTION("a later checkpoint shares the remaining budget") {
        r.output_budget = 100000;
        script.attempts = {gf::first(), {gf::denied()},
                           gf::response(gf::reply("world", 32768, 2, "next-checkpoint", 77744)),
                           {gf::denied()}, {gf::denied()}};
    }
    std::vector<GenerationEvent> events;
    CHECK(run(script, r, events, limits) == expected);
    REQUIRE(script.bodies.size() == script.attempts.size());
    CHECK(script.bodies[1] == script.bodies[2]);
    CHECK(script.bodies[script.bodies.size() - 2] == script.bodies.back());
    CHECK(count(events, GenerationEvent::Kind::continuation_retry_started) == 2);
    CHECK(count(events, GenerationEvent::Kind::continuation_failed) == 2);
}

TEST_CASE("Only an unambiguous empty ordinary continuation HTTP 403 can retry",
          "[browser][continuation][continuation-retry]") {
    for (int status : {401, 403, 429, 500, 503})
        for (const auto &tier : {"unknown", "invalid", "pro"}) {
            INFO("status=" << status << " tier=" << tier);
            if (status == 403 && std::string_view(tier) == "pro")
                continue;
            gf::Script script;
            script.attempts = {gf::first(), {gf::denied(status, tier)}};
            std::vector<GenerationEvent> events;
            CHECK_FALSE(run(script, request(), events).empty());
            CHECK(script.bodies.size() == 2);
            CHECK(count(events, GenerationEvent::Kind::continuation_retry_started) == 0);
        }
    SECTION("ordinary first-round denial") {
        gf::Script script;
        script.attempts = {{gf::denied()}};
        std::vector<GenerationEvent> events;
        CHECK(run(script, request(), events) == "permission_denied");
        CHECK(script.bodies.size() == 1);
    }
    SECTION("HTTP 200 RPC denial") {
        gf::Script script;
        script.attempts = {gf::first(),
                           {gf::pending(")]}'\n[[7,\"Permission denied\",[]]]"), gf::done()}};
        std::vector<GenerationEvent> events;
        CHECK(run(script, request(), events) == "permission_denied");
        CHECK(script.bodies.size() == 2);
    }
    SECTION("missing pending-state proof") {
        auto denial = gf::denied();
        denial.erase("pending");
        gf::Script script;
        script.attempts = {gf::first(), {denial}};
        std::vector<GenerationEvent> events;
        CHECK(run(script, request(), events) == "permission_denied");
        CHECK(script.bodies.size() == 2);
    }
    SECTION("transport failure without an HTTP response") {
        auto lost = gf::denied(0);
        lost["errorBody"] = "";
        gf::Script script;
        script.attempts = {gf::first(), {lost}};
        std::vector<GenerationEvent> events;
        CHECK(run(script, request(), events) == "upstream_error");
        CHECK(script.bodies.size() == 2);
    }
}

TEST_CASE("Any upstream bytes prevent continuation replay even without visible text",
          "[browser][continuation][continuation-retry]") {
    for (const auto &bytes :
         {std::string("[[[null,"), std::string(" \n"), gf::stream(gf::reply("partial", 1, 0))}) {
        INFO("bytes=" << bytes);
        gf::Script script;
        script.attempts = {gf::first(), {gf::pending(bytes), gf::denied()}};
        std::vector<GenerationEvent> events;
        CHECK(run(script, request(), events) == "permission_denied");
        CHECK(script.bodies.size() == 2);
        CHECK(count(events, GenerationEvent::Kind::continuation_retry_started) == 0);
    }
    SECTION("a pending block cannot be discarded for a terminal denial") {
        auto pending = gf::pending("[[[null,");
        pending["done"] = true;
        pending["status"] = 403;
        pending["error"] = "upstream_http_403";
        gf::Script script;
        script.attempts = {gf::first(), {pending, gf::denied()}};
        std::vector<GenerationEvent> events;
        CHECK(run(script, request(), events) == "permission_denied");
        CHECK(script.acknowledgments.back() == std::vector<std::uint64_t>{0, 1});
        CHECK(script.bodies.size() == 2);
    }
}

TEST_CASE("Hidden thoughts and nontext model actions also prevent continuation replay",
          "[browser][continuation][continuation-retry]") {
    const auto inputs =
        json::parse(
            R"([{"text":"hidden","thought":true},{"functionCall":{"name":"f","args":{}}},{"inlineData":{"mimeType":"image/png","data":"AA=="}}])")
            .as_array();
    for (const auto &part : inputs) {
        auto encoded = encode_contents(
            json::array{json::object{{"role", "model"}, {"parts", json::array{part}}}});
        auto parts = encoded.at(0).at(0).as_array();
        if (part.as_object().contains("functionCall")) {
            auto &call = parts[0].as_array();
            call[3] = call[10];
            call[10] = nullptr;
        }
        auto chunk = gf::reply("", 1, 0, {}, 77744);
        chunk.at(0).at(0).at(0).at(0) = parts;
        REQUIRE(has_content(decode_chunk(chunk)));
        gf::Script script;
        script.attempts = {gf::first(), {gf::pending(gf::stream(chunk)), gf::denied()}};
        std::vector<GenerationEvent> events;
        unsigned visible = 0;
        auto r = request();
        r.include_thoughts = false;
        CHECK(run(script, r, events, {}, {}, [&](GenerationEvent event) {
                  filter_thoughts(event.data);
                  visible += has_content(event.data);
              }) == "permission_denied");
        if (bool_or(part.as_object(), "thought"))
            CHECK(visible == 1);
        CHECK(script.bodies.size() == 2);
        CHECK(count(events, GenerationEvent::Kind::continuation_retry_started) == 0);
    }
}

TEST_CASE("Cancellation during retry waiting does not create a new attempt",
          "[browser][continuation][continuation-retry]") {
    gf::Script script;
    script.attempts = {gf::first(), {gf::denied()}};
    std::stop_source stop;
    std::vector<GenerationEvent> events;
    const auto started = Clock::now();
    CHECK(run(script, request(), events, {}, stop.get_token(), [&](const auto &e) {
              if (e.kind == GenerationEvent::Kind::continuation_failed)
                  stop.request_stop();
          }) == "cancelled");
    CHECK(Clock::now() - started < 1s);
    CHECK(script.bodies.size() == 2);
    CHECK(count(events, GenerationEvent::Kind::continuation_failed) == 1);
    CHECK(count(events, GenerationEvent::Kind::continuation_retry_started) == 0);
}

TEST_CASE("Retry waiting and preparation keep the original generation deadlines",
          "[browser][continuation][continuation-retry]") {
    gf::Script script;
    script.attempts = {gf::first(), {gf::denied()}, gf::last()};
    auto r = request();
    Limits limits;
    SECTION("unary deadline cannot accommodate the wait") { limits.generation_seconds = 1; }
    SECTION("stream idle deadline cannot accommodate the wait") {
        r.stream = true;
        limits.stream_idle_seconds = 1;
    }
    SECTION("long Retry-After cannot extend the unary deadline") {
        limits.generation_seconds = 10;
        script.attempts[1][0].as_object()["retryAfter"] = 30;
    }
    std::vector<GenerationEvent> events;
    CHECK(run(script, r, events, limits) == "permission_denied");
    CHECK(script.bodies.size() == 2);
    CHECK(count(events, GenerationEvent::Kind::continuation_failed) == 0);
}

TEST_CASE("A retry rechecks the unchanged deadline after preparing its upload",
          "[browser][continuation][continuation-retry]") {
    gf::Script script;
    script.attempts = {gf::first(), {gf::denied()}, gf::last()};
    script.before_send = [](std::size_t attempt, const auto &check) {
        if (attempt == 2) {
            std::this_thread::sleep_for(1100ms);
            check();
        }
    };
    auto r = request(true);
    std::string expected = "stream_idle_timeout";
    Limits limits;
    SECTION("stream idle deadline") { limits.stream_idle_seconds = 3; }
    SECTION("unary total deadline") {
        r.stream = false;
        limits.generation_seconds = 3;
        expected = "generation_timeout";
    }
    std::vector<GenerationEvent> events;
    CHECK(run(script, r, events, limits) == expected);
    CHECK(script.starts == 3);
    CHECK(script.bodies.size() == 2);
}

TEST_CASE("The unary deadline starts once the first round has been sent",
          "[browser][continuation]") {
    gf::Script script;
    script.attempts = {gf::first(), gf::last()};
    Limits limits;
    limits.generation_seconds = 1;
    std::size_t slow = 0;
    std::string expected;
    SECTION("first authorization and upload are not counted") {}
    SECTION("later rounds keep that deadline") {
        slow = 1;
        expected = "generation_timeout";
    }
    script.before_send = [&](std::size_t attempt, const auto &check) {
        if (attempt == slow) {
            std::this_thread::sleep_for(1100ms);
            check();
        }
    };
    std::vector<GenerationEvent> events;
    CHECK(run(script, request(), events, limits) == expected);
}

TEST_CASE("Page cleanup runs after each round's events were delivered",
          "[browser][continuation]") {
    gf::Script script;
    script.attempts = {gf::first(), gf::last()};
    const auto r = request();
    std::vector<GenerationEvent> events;
    std::vector<GenerationEvent::Kind> last_before_cleanup;
    auto io = script.io(r);
    io.completed = [&] { last_before_cleanup.push_back(events.back().kind); };
    browser_detail::run_generation(
        r, {}, true, io, [&](GenerationEvent event) { events.push_back(std::move(event)); }, {});
    REQUIRE(last_before_cleanup.size() == 2);
    CHECK(last_before_cleanup[0] == GenerationEvent::Kind::round_finished);
    CHECK(last_before_cleanup[1] == GenerationEvent::Kind::chunk);
    CHECK(events.back().data.at("candidates").at(0).at("finishReason") == "STOP");
}

TEST_CASE("Continuation retry honors a longer Retry-After without changing the body",
          "[browser][continuation][continuation-retry]") {
    gf::Script script;
    script.attempts = {gf::first(), {gf::denied()}, gf::last()};
    script.attempts[1][0].as_object()["retryAfter"] = 3;
    std::vector<GenerationEvent> events;
    REQUIRE(run(script, request(), events).empty());
    REQUIRE(script.sent_at.size() == 3);
    CHECK(script.sent_at[2] - script.sent_at[1] >= 2900ms);
    CHECK(script.bodies[1] == script.bodies[2]);
}

TEST_CASE("Response header timeout bounds header wait independently of body deadlines",
          "[browser][timeout]") {
    const auto waiting = [] {
        return json::object{{"pending", nullptr},
                            {"done", false},
                            {"status", 0},
                            {"error", ""},
                            {"benefitTier", "pro"}};
    };
    const auto headers_only = [] {
        return json::object{{"pending", nullptr},
                            {"done", false},
                            {"status", 200},
                            {"error", ""},
                            {"benefitTier", "pro"}};
    };
    const auto finished_chunk = gf::stream(gf::reply("ok", 2, 1));

    SECTION("delayed headers within response_header_seconds succeed") {
        for (bool streaming : {false, true}) {
            INFO("streaming=" << streaming);
            gf::Script script;
            script.attempts = {{waiting(), waiting(), gf::pending(finished_chunk), gf::done()}};
            script.before_next = [](std::size_t, std::size_t pos) {
                if (pos < 2)
                    std::this_thread::sleep_for(150ms);
            };
            Limits limits;
            limits.response_header_seconds = 2;
            std::vector<GenerationEvent> events;
            CHECK(run(script, request(streaming), events, limits).empty());
        }
    }

    SECTION("delayed headers exceeding response_header_seconds fail with upstream_timeout") {
        for (bool streaming : {false, true}) {
            INFO("streaming=" << streaming);
            const auto r = request(streaming);
            Limits limits;
            limits.response_header_seconds = 1;
            limits.generation_seconds = 10;
            limits.stream_idle_seconds = 10;
            browser_detail::GenerationIO io;
            io.encode = [&](std::string_view checkpoint) {
                return json::serialize(
                    encode_request(r, {}, "!synthetic-snapshot", "UTC", checkpoint));
            };
            io.start = [](std::string_view, const std::function<void()> &check) { check(); };
            io.next = [&](std::uint64_t) -> json::value {
                std::this_thread::sleep_for(250ms);
                return waiting();
            };
            int status = 0;
            std::string code;
            try {
                browser_detail::run_generation(r, limits, true, io, [](GenerationEvent) {}, {});
            } catch (const Error &error) {
                status = error.status;
                code = error.code;
            }
            CHECK(status == 504);
            CHECK(code == "upstream_timeout");
        }
    }

    SECTION("body duration exceeding response_header_seconds succeeds for unary and stream") {
        for (bool streaming : {false, true}) {
            INFO("streaming=" << streaming);
            const auto part1 =
                std::string(")]}'\n[[") + json::serialize(gf::reply("part1 ", 2, 0)) + ",";
            const auto part2 = json::serialize(gf::reply("part2", 2, 1)) + "]]";
            gf::Script script;
            script.attempts = {{headers_only(), gf::pending(part1, 1), gf::pending(part2, 2),
                                gf::done()}};
            script.before_next = [](std::size_t, std::size_t pos) {
                if (pos == 1 || pos == 2)
                    std::this_thread::sleep_for(700ms);
            };
            Limits limits;
            limits.response_header_seconds = 1;
            limits.generation_seconds = 5;
            limits.stream_idle_seconds = 5;
            std::vector<GenerationEvent> events;
            CHECK(run(script, request(streaming), events, limits).empty());
        }
    }

    SECTION("unary requests are governed by generation_seconds and ignore smaller stream_idle_seconds") {
        gf::Script script;
        script.attempts = {{headers_only(), gf::pending(finished_chunk, 1), gf::done()}};
        script.before_next = [](std::size_t, std::size_t pos) {
            if (pos == 1)
                std::this_thread::sleep_for(1300ms);
        };
        Limits limits;
        limits.response_header_seconds = 5;
        limits.stream_idle_seconds = 1;
        limits.generation_seconds = 5;
        std::vector<GenerationEvent> events;
        CHECK(run(script, request(false), events, limits).empty());

        gf::Script too_slow;
        too_slow.attempts = {{headers_only(), headers_only(), headers_only(), headers_only(),
                              headers_only(), headers_only(), gf::pending(finished_chunk, 1),
                              gf::done()}};
        too_slow.before_next = [](std::size_t, std::size_t pos) {
            if (pos > 0)
                std::this_thread::sleep_for(250ms);
        };
        limits.generation_seconds = 1;
        limits.stream_idle_seconds = 10;
        events.clear();
        CHECK(run(too_slow, request(false), events, limits) == "generation_timeout");
    }

    SECTION("streaming requests still enforce stream_idle_seconds after headers arrive") {
        const auto r = request(true);
        Limits limits;
        limits.response_header_seconds = 5;
        limits.stream_idle_seconds = 1;
        limits.generation_seconds = 10;
        bool sent_headers = false;
        browser_detail::GenerationIO io;
        io.encode = [&](std::string_view checkpoint) {
            return json::serialize(
                encode_request(r, {}, "!synthetic-snapshot", "UTC", checkpoint));
        };
        io.start = [](std::string_view, const std::function<void()> &check) { check(); };
        io.next = [&](std::uint64_t) -> json::value {
            if (!sent_headers) {
                sent_headers = true;
                return headers_only();
            }
            std::this_thread::sleep_for(250ms);
            return headers_only();
        };
        int status = 0;
        std::string code;
        try {
            browser_detail::run_generation(r, limits, true, io, [](GenerationEvent) {}, {});
        } catch (const Error &error) {
            status = error.status;
            code = error.code;
        }
        CHECK(status == 504);
        CHECK(code == "stream_idle_timeout");
    }

    SECTION("cancellation during header wait ends promptly with 499 cancelled") {
        for (bool streaming : {false, true}) {
            INFO("streaming=" << streaming);
            const auto r = request(streaming);
            Limits limits;
            limits.response_header_seconds = 10;
            std::stop_source stop;
            browser_detail::GenerationIO io;
            io.encode = [&](std::string_view checkpoint) {
                return json::serialize(
                    encode_request(r, {}, "!synthetic-snapshot", "UTC", checkpoint));
            };
            io.start = [](std::string_view, const std::function<void()> &check) { check(); };
            io.next = [&](std::uint64_t) -> json::value {
                std::mutex wait_mutex;
                std::condition_variable_any wake;
                std::unique_lock lock(wait_mutex);
                wake.wait_for(lock, stop.get_token(), 250ms, [] { return false; });
                return waiting();
            };
            std::jthread canceller([&] {
                std::this_thread::sleep_for(100ms);
                stop.request_stop();
            });
            const auto started = Clock::now();
            int status = 0;
            std::string code;
            try {
                browser_detail::run_generation(r, limits, true, io, [](GenerationEvent) {},
                                               stop.get_token());
            } catch (const Error &error) {
                status = error.status;
                code = error.code;
            }
            CHECK(status == 499);
            CHECK(code == "cancelled");
            CHECK(Clock::now() - started < 1s);
        }
    }

    SECTION("later round header wait still enforces an already-started unary generation deadline") {
        const auto r = request(false);
        Limits limits;
        limits.response_header_seconds = 5;
        limits.generation_seconds = 1;
        std::size_t round = 0;
        std::size_t pos = 0;
        const auto first_round = gf::first();
        browser_detail::GenerationIO io;
        io.encode = [&](std::string_view checkpoint) {
            return json::serialize(
                encode_request(r, {}, "!synthetic-snapshot", "UTC", checkpoint));
        };
        io.start = [&](std::string_view, const std::function<void()> &check) {
            check();
            ++round;
            pos = 0;
        };
        io.next = [&](std::uint64_t) -> json::value {
            if (round == 1)
                return first_round.at(pos++);
            std::this_thread::sleep_for(250ms);
            return waiting();
        };
        int status = 0;
        std::string code;
        try {
            browser_detail::run_generation(r, limits, true, io, [](GenerationEvent) {}, {});
        } catch (const Error &error) {
            status = error.status;
            code = error.code;
        }
        CHECK(status == 504);
        CHECK(code == "generation_timeout");
    }
}

TEST_CASE("Mid-stream RPC status trailer fails immediately without waiting for EOF",
          "[browser][protocol]") {
    SECTION("internal error trailer after >16 KiB chunk throws upstream_internal before EOF") {
        const auto r = request(true);
        const std::string large_text(20000, 'a');
        const auto chunk = gf::reply(large_text, 100, 0);
        const std::string part1 = ")]}'\n[[" + json::serialize(chunk) + "]";
        const std::string part2 = R"(,[13,"Internal error encountered."])";

        std::size_t next_calls = 0;
        browser_detail::GenerationIO io;
        io.encode = [&](std::string_view checkpoint) {
            return json::serialize(
                encode_request(r, {}, "!synthetic-snapshot", "UTC", checkpoint));
        };
        io.start = [](std::string_view, const std::function<void()> &check) { check(); };
        io.next = [&](std::uint64_t) -> json::value {
            ++next_calls;
            if (next_calls == 1)
                return gf::pending(part1, 1);
            if (next_calls == 2)
                return gf::pending(part2, 2);
            FAIL("run_generation waited for EOF after receiving mid-stream RPC status trailer");
            return gf::done();
        };

        std::vector<GenerationEvent> events;
        int status = 0;
        std::string code;
        try {
            browser_detail::run_generation(
                r, Limits{}, true, io,
                [&](GenerationEvent event) { events.push_back(std::move(event)); }, {});
        } catch (const Error &error) {
            status = error.status;
            code = error.code;
        }
        CHECK(status == 500);
        CHECK(code == "upstream_internal");
        CHECK(next_calls == 2);
        CHECK(events.size() == 1);
    }

    SECTION("gRPC code 0 trailer is ignored while unrecognized non-zero trailer fails immediately") {
        const auto r = request(true);
        const auto chunk = gf::reply("hello", 5, 1);
        const std::string ok_stream =
            ")]}'\n[[" + json::serialize(chunk) + R"(],[0,"OK"]])";
        gf::Script ok_script;
        ok_script.attempts.push_back({gf::pending(ok_stream, 1), gf::done()});
        std::vector<GenerationEvent> ok_events;
        CHECK(run(ok_script, r, ok_events).empty());
        CHECK(ok_events.size() >= 1);

        const std::string unknown_part1 = ")]}'\n[[" + json::serialize(chunk) + "]";
        const std::string unknown_part2 = R"(,[99,"Unknown status"])";
        std::size_t next_calls = 0;
        browser_detail::GenerationIO io;
        io.encode = [&](std::string_view checkpoint) {
            return json::serialize(
                encode_request(r, {}, "!synthetic-snapshot", "UTC", checkpoint));
        };
        io.start = [](std::string_view, const std::function<void()> &check) { check(); };
        io.next = [&](std::uint64_t) -> json::value {
            ++next_calls;
            if (next_calls == 1)
                return gf::pending(unknown_part1, 1);
            if (next_calls == 2)
                return gf::pending(unknown_part2, 2);
            FAIL("run_generation waited for EOF after unrecognized mid-stream RPC status trailer");
            return gf::done();
        };
        int status = 0;
        std::string code;
        try {
            browser_detail::run_generation(r, Limits{}, true, io, [](GenerationEvent) {}, {});
        } catch (const Error &error) {
            status = error.status;
            code = error.code;
        }
        CHECK(status == 502);
        CHECK(code == "invalid_upstream");
        CHECK(next_calls == 2);
    }

    SECTION("malformed stream bytes after a parsed chunk throw invalid_upstream before EOF") {
        const auto r = request(true);
        const auto chunk = gf::reply("hello", 5, 0);
        const std::string part1 = ")]}'\n[[" + json::serialize(chunk) + "]";
        const std::string part2 = ",[1,2]";
        std::size_t next_calls = 0;
        browser_detail::GenerationIO io;
        io.encode = [&](std::string_view checkpoint) {
            return json::serialize(
                encode_request(r, {}, "!synthetic-snapshot", "UTC", checkpoint));
        };
        io.start = [](std::string_view, const std::function<void()> &check) { check(); };
        io.next = [&](std::uint64_t) -> json::value {
            ++next_calls;
            if (next_calls == 1)
                return gf::pending(part1, 1);
            if (next_calls == 2)
                return gf::pending(part2, 2);
            FAIL("run_generation deferred mid-stream parse_failure until EOF");
            return gf::done();
        };
        int status = 0;
        std::string code;
        try {
            browser_detail::run_generation(r, Limits{}, true, io, [](GenerationEvent) {}, {});
        } catch (const Error &error) {
            status = error.status;
            code = error.code;
        }
        CHECK(status == 502);
        CHECK(code == "invalid_upstream");
        CHECK(next_calls == 2);
    }
}

TEST_CASE("Post-terminal EOF drain bounds hung streams while preserving fast-EOF behavior",
          "[browser][continuation][content-filter]") {
    const auto make_partial = [] {
        json::array parts;
        parts.push_back(json::array{nullptr, "partial "});
        json::array candidate(9);
        candidate[0] = json::array{std::move(parts), "model"};
        json::array candidates;
        candidates.push_back(std::move(candidate));
        return json::array{std::move(candidates), nullptr, nullptr, nullptr,
                           nullptr, nullptr, nullptr, "wire-filter-id"};
    };
    const auto make_blocked = [] { return gf::reply("", 5, 8); };
    const auto find_diagnostic = [](const std::vector<GenerationEvent> &events) {
        return std::find_if(events.begin(), events.end(), [](const auto &e) {
            return e.kind == GenerationEvent::Kind::stream_diagnostic;
        });
    };

    SECTION("Case A: PROHIBITED_CONTENT with closing ]] aborts hung EOF within complete grace") {
        const auto r = request(true);
        const std::string wire = ")]}'\n[[" + json::serialize(make_partial()) + "," +
                                 json::serialize(make_blocked()) + "]]";
        gf::Script script;
        std::vector<json::value> attempt;
        attempt.push_back(gf::pending(wire, 1));
        for (int i = 0; i < 40; ++i)
            attempt.push_back(gf::idle());
        script.attempts.push_back(std::move(attempt));
        script.before_next = [](std::size_t, std::size_t pos) {
            if (pos > 0)
                std::this_thread::sleep_for(15ms);
        };

        std::optional<Clock::time_point> blocked_delivered_at;
        std::size_t blocked_at_pos = 0;
        std::vector<GenerationEvent> events;
        const auto started = Clock::now();
        const browser_detail::StreamDrainPolicy drain{60ms, 200ms};
        const auto err = run(
            script, r, events, Limits{}, {},
            [&](const GenerationEvent &event) {
                if (event.kind != GenerationEvent::Kind::chunk)
                    return;
                if (auto cands = event.data.if_contains("candidates"))
                    for (const auto &c : cands->as_array())
                        if (string_or(c.as_object(), "finishReason") == "PROHIBITED_CONTENT") {
                            blocked_delivered_at = Clock::now();
                            blocked_at_pos = script.position;
                        }
            },
            true, drain);
        const auto finished = Clock::now();

        REQUIRE(err.empty());
        REQUIRE(blocked_delivered_at.has_value());
        CHECK(blocked_at_pos == 1);
        CHECK(script.position > 1);
        CHECK(finished - *blocked_delivered_at >= 50ms);
        CHECK(finished - started < 2s);
        CHECK(script.aborts == 1);
        CHECK(script.completions == 1);

        const auto diag = find_diagnostic(events);
        REQUIRE(diag != events.end());
        CHECK(diag->data.at("reason") == "PROHIBITED_CONTENT");
        CHECK(diag->data.at("parser_complete") == true);
        CHECK(diag->data.at("early_closed") == true);
        CHECK(diag->data.at("idle_before_terminal_ms").as_int64() >= 0);
        CHECK(diag->data.at("terminal_to_done_ms").as_int64() >= 50);
    }

    SECTION("Case B: PROHIBITED_CONTENT without ]] aborts hung EOF without truncated or idle error") {
        const auto r = request(true);
        const std::string wire = ")]}'\n[[" + json::serialize(make_partial()) + "," +
                                 json::serialize(make_blocked());
        gf::Script script;
        std::vector<json::value> attempt;
        attempt.push_back(gf::pending(wire, 1));
        for (int i = 0; i < 40; ++i)
            attempt.push_back(gf::idle());
        script.attempts.push_back(std::move(attempt));
        script.before_next = [](std::size_t, std::size_t pos) {
            if (pos > 0)
                std::this_thread::sleep_for(15ms);
        };

        Limits limits;
        limits.stream_idle_seconds = 1;
        std::vector<GenerationEvent> events;
        const auto started = Clock::now();
        const browser_detail::StreamDrainPolicy drain{50ms, 100ms};
        const auto err = run(script, r, events, limits, {}, {}, true, drain);
        const auto finished = Clock::now();

        REQUIRE(err.empty());
        CHECK(finished - started >= 90ms);
        CHECK(finished - started < 1s);
        CHECK(script.aborts == 1);
        CHECK(script.completions == 1);

        const auto diag = find_diagnostic(events);
        REQUIRE(diag != events.end());
        CHECK(diag->data.at("reason") == "PROHIBITED_CONTENT");
        CHECK(diag->data.at("parser_complete") == false);
        CHECK(diag->data.at("early_closed") == true);
        CHECK(diag->data.at("terminal_to_done_ms").as_int64() >= 90);
    }

    SECTION("Case B2: abrupt EOF after PROHIBITED_CONTENT without ]] preserves content filter") {
        const auto r = request(true);
        const std::string wire = ")]}'\n[[" + json::serialize(make_blocked());
        gf::Script script;
        script.attempts.push_back({gf::pending(wire, 1), gf::done()});

        std::vector<GenerationEvent> events;
        REQUIRE(run(script, r, events).empty());
        CHECK(script.aborts == 0);
        const auto diag = find_diagnostic(events);
        REQUIRE(diag != events.end());
        CHECK(diag->data.at("reason") == "PROHIBITED_CONTENT");
        CHECK(diag->data.at("parser_complete") == false);
        CHECK(diag->data.at("early_closed") == false);
    }

    SECTION("Case C: PROHIBITED_CONTENT followed by usageMetadata + ]] + done never aborts") {
        const auto r = request(true);
        const json::array usage_chunk{nullptr, nullptr, json::array{120, 15, 135}};
        const std::string part1 = ")]}'\n[[" + json::serialize(make_blocked());
        const std::string part2 = "," + json::serialize(usage_chunk) + "]]";
        gf::Script script;
        script.attempts.push_back({gf::pending(part1, 1), gf::pending(part2, 2), gf::done()});

        std::vector<GenerationEvent> events;
        const browser_detail::StreamDrainPolicy drain{60ms, 100ms};
        REQUIRE(run(script, r, events, Limits{}, {}, {}, true, drain).empty());
        CHECK(script.aborts == 0);
        CHECK(script.completions == 1);

        bool saw_blocked = false, saw_usage = false;
        for (const auto &event : events) {
            if (event.kind != GenerationEvent::Kind::chunk)
                continue;
            if (auto cands = event.data.if_contains("candidates"))
                for (const auto &c : cands->as_array())
                    if (string_or(c.as_object(), "finishReason") == "PROHIBITED_CONTENT")
                        saw_blocked = true;
            if (auto usage = event.data.if_contains("usageMetadata"))
                if (usage->as_object().at("promptTokenCount") == 120 &&
                    usage->as_object().at("candidatesTokenCount") == 15)
                    saw_usage = true;
        }
        CHECK(saw_blocked);
        CHECK(saw_usage);

        const auto diag = find_diagnostic(events);
        REQUIRE(diag != events.end());
        CHECK(diag->data.at("reason") == "PROHIBITED_CONTENT");
        CHECK(diag->data.at("parser_complete") == true);
        CHECK(diag->data.at("early_closed") == false);
    }

    SECTION("Normal fast STOP emits no stream_diagnostic and never aborts") {
        const auto r = request(true);
        gf::Script script;
        script.attempts.push_back(gf::response(gf::reply("normal reply", 10, 1)));
        std::vector<GenerationEvent> events;
        REQUIRE(run(script, r, events).empty());
        CHECK(script.aborts == 0);
        CHECK(find_diagnostic(events) == events.end());
    }
}

TEST_CASE("GenerationIO::next_step delivers raw RelayStep bytes and enforces relay invariants",
          "[browser][relay-step]") {
    const auto r = request(true);
    const std::string wire = gf::stream(gf::reply("direct-step-ok", 10, 1));

    SECTION("delivers multi-chunk raw bytes without Base64 or io.next") {
        const std::size_t mid = wire.size() / 2;
        std::vector<browser_detail::RelayStep> steps;
        browser_detail::RelayStep s1;
        s1.status = 200;
        s1.benefit_tier = "pro";
        s1.sequence = 1;
        s1.bytes = wire.substr(0, mid);
        steps.push_back(std::move(s1));

        browser_detail::RelayStep s2;
        s2.status = 200;
        s2.benefit_tier = "pro";
        s2.sequence = 2;
        s2.bytes = wire.substr(mid);
        steps.push_back(std::move(s2));

        browser_detail::RelayStep done;
        done.done = true;
        done.status = 200;
        done.benefit_tier = "pro";
        steps.push_back(std::move(done));

        std::size_t cursor = 0;
        browser_detail::GenerationIO io;
        io.encode = [](std::string_view) { return std::string("[]"); };
        io.start = [](std::string_view, const std::function<void()> &check) { check(); };
        io.next_step = [&](std::uint64_t) {
            return cursor < steps.size() ? steps[cursor++] : steps.back();
        };
        std::vector<GenerationEvent> events;
        browser_detail::run_generation(
            r, {}, true, io, [&](GenerationEvent e) { events.push_back(std::move(e)); }, {});
        bool saw_text = false;
        for (const auto &e : events) {
            if (e.kind == GenerationEvent::Kind::chunk &&
                json::serialize(e.data).find("direct-step-ok") != std::string::npos)
                saw_text = true;
        }
        CHECK(saw_text);
    }

    SECTION("rejects sequence mismatch, empty bytes, and oversized (>32768) chunks") {
        auto run_bad = [&](browser_detail::RelayStep bad) -> std::string {
            browser_detail::GenerationIO io;
            io.encode = [](std::string_view) { return std::string("[]"); };
            io.start = [](std::string_view, const std::function<void()> &check) { check(); };
            io.next_step = [&](std::uint64_t) { return bad; };
            try {
                browser_detail::run_generation(r, {}, true, io, [](GenerationEvent) {}, {});
                return {};
            } catch (const Error &e) {
                return e.code;
            }
        };
        browser_detail::RelayStep wrong_seq;
        wrong_seq.status = 200;
        wrong_seq.sequence = 2;
        wrong_seq.bytes = "x";
        CHECK(run_bad(wrong_seq) == "browser_incompatible");

        browser_detail::RelayStep empty_bytes;
        empty_bytes.status = 200;
        empty_bytes.sequence = 1;
        empty_bytes.bytes = "";
        CHECK(run_bad(empty_bytes) == "browser_incompatible");

        browser_detail::RelayStep oversized;
        oversized.status = 200;
        oversized.sequence = 1;
        oversized.bytes = std::string(32769, 'a');
        CHECK(run_bad(oversized) == "browser_incompatible");
    }

    SECTION("retries empty 403 denial during continuation when benefit_tier is known") {
        const std::string round1 = gf::stream(gf::reply("first-part", 10, 2, "ckpt-1"));
        const std::string round2 = gf::stream(gf::reply("second-part", 10, 1));
        std::size_t attempt = 0, step_idx = 0;
        browser_detail::GenerationIO io;
        io.encode = [](std::string_view checkpoint) { return std::string(checkpoint); };
        io.start = [&](std::string_view, const std::function<void()> &check) {
            check();
            ++attempt;
            step_idx = 0;
        };
        io.next_step = [&](std::uint64_t) -> browser_detail::RelayStep {
            browser_detail::RelayStep s;
            s.benefit_tier = "pro";
            if (attempt == 1) {
                if (step_idx++ == 0) {
                    s.status = 200;
                    s.sequence = 1;
                    s.bytes = round1;
                } else {
                    s.status = 200;
                    s.done = true;
                }
                return s;
            }
            if (attempt == 2) {
                s.done = true;
                s.status = 403;
                s.error = "upstream_http_403";
                return s;
            }
            if (step_idx++ == 0) {
                s.status = 200;
                s.sequence = 1;
                s.bytes = round2;
            } else {
                s.status = 200;
                s.done = true;
            }
            return s;
        };
        std::vector<GenerationEvent> events;
        browser_detail::run_generation(
            request(false), {}, true, io, [&](GenerationEvent e) { events.push_back(std::move(e)); },
            {});
        CHECK(attempt == 3);
    }
}
