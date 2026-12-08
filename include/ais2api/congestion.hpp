// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "common.hpp"
#include <algorithm>
#include <cctype>
#include <chrono>
#include <cstddef>
#include <deque>
#include <string>
#include <string_view>
#include <unordered_map>

namespace ais2api {

enum class CongestionReason {
    none,
    mixed_503_429,
    multi_account_429,
};

inline std::string_view congestion_reason_name(CongestionReason reason) {
    switch (reason) {
    case CongestionReason::mixed_503_429:
        return "mixed_503_429";
    case CongestionReason::multi_account_429:
        return "multi_account_429";
    case CongestionReason::none:
        return {};
    }
    return {};
}

// Tracks recent upstream overload (503 / capacity) and opaque ambiguous 429
// events per model (case-insensitive) over a bounded sliding window so the
// scheduler can distinguish model-wide upstream congestion from per-account
// quota exhaustion.
class ModelCongestionTracker {
  public:
    static constexpr std::size_t max_models = 128;
    static constexpr std::size_t max_entries = 16;

    void record_upstream_overload(std::string_view model, Clock::time_point now) {
        auto &state = touch(model, now);
        state.consecutive_successes = 0;
        state.overloads.push_back(now);
        while (state.overloads.size() > max_entries)
            state.overloads.pop_front();
    }

    void record_ambiguous_429(std::string_view model, std::string_view account_id,
                              Clock::time_point now) {
        auto &state = touch(model, now);
        state.consecutive_successes = 0;
        state.ambiguous_429s.push_back({std::string(account_id), now});
        while (state.ambiguous_429s.size() > max_entries)
            state.ambiguous_429s.pop_front();
    }

    void record_success(std::string_view model, Clock::time_point now) {
        const auto key = normalize(model);
        auto it = models_.find(key);
        if (it == models_.end())
            return;
        auto &state = it->second;
        state.last_activity = now;
        if (++state.consecutive_successes >= 2) {
            state.overloads.clear();
            state.ambiguous_429s.clear();
            state.consecutive_successes = 0;
        }
    }

    CongestionReason classify(std::string_view model, std::string_view account_id,
                              Clock::time_point now, std::chrono::seconds window) {
        if (window <= std::chrono::seconds::zero())
            return CongestionReason::none;
        const auto key = normalize(model);
        auto it = models_.find(key);
        if (it == models_.end())
            return CongestionReason::none;
        auto &state = it->second;
        prune(state, now, window);
        if (!state.overloads.empty())
            return CongestionReason::mixed_503_429;
        for (const auto &entry : state.ambiguous_429s) {
            if (entry.account_id != account_id)
                return CongestionReason::multi_account_429;
        }
        return CongestionReason::none;
    }

    std::size_t tracked_models() const { return models_.size(); }

    void clear() { models_.clear(); }

  private:
    struct AmbiguousEntry {
        std::string account_id;
        Clock::time_point at;
    };

    struct ModelState {
        std::deque<Clock::time_point> overloads;
        std::deque<AmbiguousEntry> ambiguous_429s;
        unsigned consecutive_successes = 0;
        Clock::time_point last_activity{};
    };

    static std::string normalize(std::string_view model) {
        std::string out(model);
        std::transform(out.begin(), out.end(), out.begin(),
                       [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
        return out;
    }

    static bool expired(Clock::time_point at, Clock::time_point now, std::chrono::seconds window) {
        return at < now && (now - at) >= window;
    }

    static void prune(ModelState &state, Clock::time_point now, std::chrono::seconds window) {
        while (!state.overloads.empty() && expired(state.overloads.front(), now, window))
            state.overloads.pop_front();
        while (!state.ambiguous_429s.empty() && expired(state.ambiguous_429s.front().at, now, window))
            state.ambiguous_429s.pop_front();
    }

    ModelState &touch(std::string_view model, Clock::time_point now) {
        const auto key = normalize(model);
        auto it = models_.find(key);
        if (it == models_.end()) {
            if (models_.size() >= max_models) {
                auto oldest = models_.begin();
                for (auto cur = models_.begin(); cur != models_.end(); ++cur) {
                    if (cur->second.last_activity < oldest->second.last_activity)
                        oldest = cur;
                }
                models_.erase(oldest);
            }
            it = models_.emplace(key, ModelState{}).first;
        }
        it->second.last_activity = now;
        return it->second;
    }

    std::unordered_map<std::string, ModelState> models_;
};

} // namespace ais2api
