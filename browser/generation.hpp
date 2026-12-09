// Copyright (c) 2026 ais2api contributors
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#pragma once
#include "ais2api/protocol.hpp"
#include <chrono>

namespace ais2api::browser_detail {
struct RelayStep {
    bool done = false;
    std::int64_t status = 0;
    unsigned retry_after = 0;
    std::string error;
    std::string error_body;
    std::string benefit_tier;
    std::optional<std::uint64_t> sequence;
    std::string bytes;
};
// The account, page and snapshot belong to the caller for this entire call.
// start consumes body before returning and must check again after preparing the
// upload, before sending it. completed runs after each completed round's events
// have been delivered.
struct GenerationIO {
    std::function<std::string(std::string_view checkpoint)> encode;
    std::function<void(std::string_view body, const std::function<void()> &check)> start;
    std::function<json::value(std::uint64_t acknowledgment)> next;
    std::function<RelayStep(std::uint64_t acknowledgment)> next_step;
    std::function<void()> abort;
    std::function<void()> completed;
};
// Bounds how long run_generation waits for an upstream HTTP EOF after the outer
// JSON stream has already closed or a non-continuable content-filter terminal
// has arrived. Normal fast-EOF streams finish before either grace expires.
struct StreamDrainPolicy {
    std::chrono::milliseconds complete_eof_grace{1000};
    std::chrono::milliseconds blocked_eof_grace{2000};
};
// Production and controlled transports share parsing, backpressure, continuation
// and bounded empty-403 retries. Only completed rounds advance the checkpoint.
void run_generation(const Request &request, const Limits &limits, bool retry_enabled,
                    const GenerationIO &io, const EventSink &sink, std::stop_token cancel,
                    StreamDrainPolicy drain = {});
} // namespace ais2api::browser_detail
