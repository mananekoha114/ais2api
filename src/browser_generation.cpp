// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#include "../browser/generation.hpp"
#include "../browser/rpc_error.hpp"
#include "ais2api/continuation.hpp"
#include <algorithm>
#include <condition_variable>
#include <mutex>

namespace ais2api::browser_detail {
namespace {
using namespace std::chrono_literals;
[[noreturn]] void incompatible(std::string message) {
    throw Error(502, "browser_incompatible", std::move(message));
}
std::string decode64(std::string_view encoded) {
    if (encoded.size() > 4 * ((32768 + 2) / 3) || encoded.size() % 4)
        incompatible("Invalid browser relay chunk");
    auto decoded = base64_decode(encoded, false);
    if (!decoded)
        incompatible("Invalid base64 browser chunk");
    if (decoded->size() > 32768)
        incompatible("Browser exceeded byte credit");
    return std::move(*decoded);
}
bool known_benefit_tier(std::string_view tier) {
    return tier == "free" || tier == "plus" || tier == "pro" || tier == "ultra";
}
std::int64_t elapsed_ms(Clock::time_point from, Clock::time_point to) {
    if (to <= from)
        return 0;
    return std::chrono::duration_cast<std::chrono::milliseconds>(to - from).count();
}
} // namespace

void run_generation(const Request &request, const Limits &limits, bool retry_enabled,
                    const GenerationIO &io, const EventSink &sink, std::stop_token cancel,
                    StreamDrainPolicy drain) {
    std::optional<Clock::time_point> deadline;
    NativeContinuation continuation(request, {}, cancel);
    unsigned retries = 0;
    for (;;) {
        continuation.check();
        if (!continuation.token().empty())
            sink(GenerationEvent(GenerationEvent::Kind::continuation_started));
        // Encode once per checkpoint: an empty denial reuses these exact bytes.
        auto body = io.encode(continuation.token());
        std::optional<Clock::time_point> activity, complete_at, blocked_at;
        const auto idle = std::chrono::seconds(limits.stream_idle_seconds);
        const auto header_timeout = std::chrono::seconds(limits.response_header_seconds);
        const auto check = [&] {
            continuation.check();
            if (request.stream && activity && !complete_at && !blocked_at &&
                Clock::now() - *activity > idle) {
                Error err(504, "stream_idle_timeout",
                          "No upstream stream bytes before idle deadline");
                err.phase = "stream_read";
                err.network_detail = "stream_idle";
                throw err;
            }
        };
        for (;;) {
            check();
            bool empty_http_denial = false;
            try {
                complete_at.reset();
                blocked_at.reset();
                WireStreamParser parser(limits.object_bytes);
                std::uint64_t sequence = 0, unacknowledged = 0;
                bool received_bytes = false, parsed_any_chunk = false, early_closed = false;
                std::optional<Clock::time_point> headers_at, last_chunk_at;
                std::int64_t idle_before_terminal_ms = 0;
                std::string error_prefix;
                constexpr std::size_t error_prefix_limit = 16384;
                std::optional<Error> parse_failure;
                io.start(body, check);
                const auto header_deadline = Clock::now() + header_timeout;
                bool headers_received = false;
                for (;;) {
                    if (headers_received) {
                        check();
                    } else {
                        continuation.check();
                        if (Clock::now() > header_deadline) {
                            Error err(504, "upstream_timeout", "Google did not answer in time");
                            err.phase = "response_headers";
                            err.network_detail = "read_timeout";
                            throw err;
                        }
                    }
                    RelayStep step;
                    bool pending_explicit_null = true;
                    if (io.next_step) {
                        step = io.next_step(unacknowledged);
                        unacknowledged = 0;
                        check_cancel(cancel);
                        pending_explicit_null = !step.sequence.has_value();
                    } else {
                        auto value = io.next(unacknowledged);
                        unacknowledged = 0;
                        check_cancel(cancel);
                        if (!value.is_object())
                            incompatible("Browser relay state was lost");
                        const auto &state = value.as_object();
                        const auto status_value = state.if_contains("status");
                        step.status =
                            status_value && status_value->is_int64() ? status_value->as_int64() : 0;
                        const auto pending = state.if_contains("pending");
                        pending_explicit_null = pending && pending->is_null();
                        step.done = bool_or(state, "done");
                        step.benefit_tier = string_or(state, "benefitTier");
                        const auto retry_value = state.if_contains("retryAfter");
                        if (retry_value && retry_value->is_int64() && retry_value->as_int64() > 0) {
                            step.retry_after = static_cast<unsigned>(
                                std::min<std::int64_t>(86400, retry_value->as_int64()));
                        }
                        if (pending && pending->is_object()) {
                            auto number = pending->as_object().if_contains("sequence");
                            if (!number || !number->is_int64() || number->as_int64() < 0)
                                incompatible("Browser relay sequence mismatch");
                            step.sequence = static_cast<std::uint64_t>(number->as_int64());
                            step.bytes = decode64(string_or(pending->as_object(), "bytes"));
                        } else if (step.done) {
                            step.error = string_or(state, "error");
                            step.error_body = string_or(state, "errorBody");
                        }
                    }
                    const auto status = step.status;
                    const bool has_pending = step.sequence.has_value();
                    const bool is_done = step.done;
                    const bool has_known_benefit = known_benefit_tier(step.benefit_tier);
                    if (!headers_received && (status > 0 || has_pending || is_done)) {
                        const auto now = Clock::now();
                        headers_received = true;
                        headers_at = now;
                        // Authorization, upload and waiting for response headers
                        // do not consume the unary total; later rounds and
                        // retries keep this one deadline.
                        if (!request.stream && !deadline) {
                            deadline = now + std::chrono::seconds(limits.generation_seconds);
                            continuation.start_deadline(*deadline);
                        }
                        if (request.stream)
                            activity = now;
                    }
                    auto classified = [&](Error error) {
                        if (status > 0 && error.upstream_status == 0)
                            error.upstream_status = static_cast<int>(status);
                        if (error.status == 403 && !has_known_benefit)
                            error.code = "benefit_tier_unconfirmed";
                        return error;
                    };
                    const unsigned retry_after = std::min<unsigned>(86400u, step.retry_after);
                    if (has_pending) {
                        // Any stream bytes forbid replay, so a large input no
                        // longer needs to stay resident for the rest of the round.
                        if (!received_bytes)
                            std::string().swap(body);
                        received_bytes = true;
                        if (*step.sequence != sequence + 1)
                            incompatible("Browser relay sequence mismatch");
                        if (step.bytes.empty())
                            incompatible("Empty browser relay credit");
                        if (step.bytes.size() > 32768)
                            incompatible("Browser exceeded byte credit");
                        const auto &bytes = step.bytes;
                        if (!parsed_any_chunk && error_prefix.size() < error_prefix_limit) {
                            const std::size_t take =
                                std::min(bytes.size(), error_prefix_limit - error_prefix.size());
                            error_prefix.append(bytes.data(), take);
                            if (auto error = rpc_text_error(error_prefix, retry_after))
                                throw classified(*error);
                        }
                        try {
                            if (!parse_failure)
                                parser.feed(
                                    bytes,
                                    [&](json::value chunk) {
                                        check_cancel(cancel);
                                        if (auto error = rpc_error(chunk, retry_after))
                                            throw classified(*error);
                                        auto event = decode_chunk(chunk);
                                        parsed_any_chunk = true;
                                        if (!event.empty()) {
                                            const bool was_blocked = continuation.content_blocked();
                                            continuation.push(std::move(event), sink);
                                            const auto now = Clock::now();
                                            if (!was_blocked && continuation.content_blocked()) {
                                                blocked_at = now;
                                                const auto baseline =
                                                    last_chunk_at
                                                        ? *last_chunk_at
                                                        : (headers_at ? *headers_at : now);
                                                idle_before_terminal_ms =
                                                    elapsed_ms(baseline, now);
                                            } else if (!continuation.content_blocked()) {
                                                last_chunk_at = now;
                                            }
                                        }
                                        check_cancel(cancel);
                                    },
                                    [&](json::value status_tuple) {
                                        check_cancel(cancel);
                                        if (auto error = rpc_error(status_tuple, retry_after))
                                            throw classified(*error);
                                        if (status_tuple.as_array()[0].as_int64() != 0)
                                            throw Error(
                                                502, "invalid_upstream",
                                                "Upstream returned unrecognized RPC status trailer");
                                        check_cancel(cancel);
                                    });
                        } catch (const Error &error) {
                            if (parsed_any_chunk ||
                                (error.code != "invalid_upstream" &&
                                 error.code != "truncated_upstream"))
                                throw;
                            parse_failure = error;
                        }
                        if (parse_failure && error_prefix.size() >= error_prefix_limit)
                            throw *parse_failure;
                        if (!parse_failure && parser.complete() && !complete_at)
                            complete_at = Clock::now();
                        continuation.check();
                        // The sink has consumed the event before the next read
                        // acknowledges this credit and permits another chunk.
                        unacknowledged = ++sequence;
                        if (request.stream)
                            activity = Clock::now();
                    } else if (is_done) {
                        if (status == 204)
                            throw Error(502, "upstream_no_content",
                                        "Google returned an empty response");
                        if (!step.error.empty()) {
                            empty_http_denial = status == 403 && !received_bytes &&
                                                pending_explicit_null && has_known_benefit;
                            if (auto rpc = rpc_text_error(step.error_body, retry_after))
                                throw classified(*rpc);
                            if (auto http = rpc_status_error(status, retry_after, step.error_body))
                                throw classified(*http);
                            throw Error(502,
                                        step.error.starts_with("browser_incompatible")
                                            ? "browser_incompatible"
                                            : "upstream_error",
                                        "Browser generation transport failed");
                        }
                        if (!parsed_any_chunk)
                            if (auto rpc = rpc_text_error(error_prefix, retry_after))
                                throw classified(*rpc);
                        if (parse_failure)
                            throw *parse_failure;
                        if (!(continuation.content_blocked() && !parser.complete()))
                            parser.finish();
                        check_cancel(cancel);
                        break;
                    } else {
                        const auto now = Clock::now();
                        const bool complete_expired =
                            complete_at && !parse_failure &&
                            now - *complete_at >= drain.complete_eof_grace;
                        const bool blocked_expired =
                            blocked_at && !parse_failure &&
                            now - *blocked_at >= drain.blocked_eof_grace;
                        if (complete_expired || blocked_expired) {
                            early_closed = true;
                            if (io.abort)
                                io.abort();
                            if (complete_expired)
                                parser.finish();
                            check_cancel(cancel);
                            break;
                        }
                    }
                }
                if (continuation.content_blocked() || early_closed) {
                    const auto done_at = Clock::now();
                    const auto terminal_at =
                        blocked_at ? *blocked_at : (complete_at ? *complete_at : done_at);
                    const std::string reason = continuation.block_reason().empty()
                                                   ? "complete"
                                                   : continuation.block_reason();
                    sink(GenerationEvent(
                        GenerationEvent::Kind::stream_diagnostic,
                        {{"reason", reason},
                         {"parser_complete", parser.complete()},
                         {"early_closed", early_closed},
                         {"idle_before_terminal_ms", idle_before_terminal_ms},
                         {"terminal_to_done_ms", elapsed_ms(terminal_at, done_at)}}));
                }
            } catch (const Error &error) {
                if (!retry_enabled || !empty_http_denial ||
                    retries >= limits.max_continuation_retries || continuation.token().empty() ||
                    error.status != 403 || error.code != "permission_denied")
                    throw;
                continuation.check();
                const auto delay = std::max(2s, std::chrono::seconds(error.retry_after));
                const auto ready = Clock::now() + delay;
                if ((request.stream && activity && ready >= *activity + idle) ||
                    (!request.stream && deadline && ready >= *deadline))
                    throw;
                ++retries;
                sink(GenerationEvent(GenerationEvent::Kind::continuation_failed,
                                     {{"error", error.code}}));
                std::mutex wait_mutex;
                std::condition_variable_any wake;
                std::unique_lock lock(wait_mutex);
                wake.wait_for(lock, cancel, delay, [] { return false; });
                check();
                sink(GenerationEvent(GenerationEvent::Kind::continuation_retry_started));
                continue;
            }
            break;
        }
        // Deliver the round's final event before page cleanup and cookie saving.
        const bool resume = continuation.finish(sink);
        if (io.completed)
            io.completed();
        if (!resume)
            return;
    }
}
} // namespace ais2api::browser_detail
