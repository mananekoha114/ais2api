// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "ais2api/config.hpp"
#include "ais2api/store.hpp"
#include <cstdint>
#include <functional>
#include <future>
#include <map>
#include <memory>
#include <mutex>
#include <optional>
#include <stop_token>
#include <string>
#include <string_view>
#include <unordered_map>
#include <vector>

namespace ais2api {
struct ProxyTarget {
    std::string proxy_id;
    std::string url;
    bool relay = false;
    bool from_pool = false;
    bool available = true;
    bool failover_active = false;
    std::string unavailable_reason;
};

struct ProxyProbeResult {
    bool ok = false;
    std::int64_t latency_ms = 0;
    std::string error;
    bool inconclusive = false;
};

struct ProxyNodeSnapshot {
    std::string id;
    std::string name;
    std::string url_redacted;
    bool has_credentials = false;
    bool enabled = true;
    std::optional<bool> relay;
    std::string status = "unknown";
    unsigned consecutive_failures = 0;
    std::int64_t last_checked_at = 0;
    std::int64_t last_success_at = 0;
    std::int64_t last_latency_ms = 0;
    std::int64_t unhealthy_until = 0;
    std::string last_error;
    std::size_t bound_accounts = 0;
};

struct ProxyPoolSummary {
    bool enabled = false;
    std::string failover_policy = "strict";
    std::size_t count = 0;
    std::size_t enabled_count = 0;
    std::size_t healthy_count = 0;
    std::size_t degraded_count = 0;
    std::size_t unhealthy_count = 0;
    std::size_t unknown_count = 0;
};

struct AccountProxyView {
    std::string proxy_id;
    bool proxy_pinned = false;
    std::string effective_proxy_id;
    std::string proxy_status;
};

// Default lightweight HTTP health probe using libcurl directly through `entry.url`
// (ignoring environment proxy variables). Never returns raw URLs or credentials.
ProxyProbeResult default_proxy_probe(const ProxyPoolEntry &entry, unsigned timeout_seconds, std::string_view url,
                                     std::stop_token token = {});

// Sanitizes a proxy error code to a safe ASCII identifier ([a-z0-9_], 1..64 chars).
// Rejects any string outside [A-Za-z0-9_-] or exceeding 64 chars by returning "proxy_failed".
std::string sanitize_proxy_error(std::string_view error);

// Manages per-account sticky/pinned proxy routing, passive backend health
// feedback, active health probes with in-flight deduplication, and redacted
// status snapshots. Safe for concurrent use from scheduler, backend, and HTTP
// threads; never holds internal locks across Store I/O, probes, or log callbacks.
class ProxyPool {
  public:
    using Prober = std::function<ProxyProbeResult(const ProxyPoolEntry &, unsigned timeout_seconds,
                                                  std::string_view url, std::stop_token)>;
    using ClockFn = std::function<std::int64_t()>;
    using LogSink = std::function<void(json::object)>;

    explicit ProxyPool(const Config &config, Prober prober = {}, ClockFn clock = {});
    ~ProxyPool() = default;

    ProxyPool(const ProxyPool &) = delete;
    ProxyPool &operator=(const ProxyPool &) = delete;

    void set_log_sink(LogSink sink);
    void reconfigure(const Config &config);

    // Resolves the effective upstream proxy for `account_id`.
    // When `persist_auto` is true and the account receives a new automatic sticky
    // assignment, writes it to `store` with `pinned=false` (never overwriting an
    // existing pin and never calling `set_account_proxy(id, "", false)`).
    ProxyTarget resolve_for_account(std::string_view account_id, Store &store, bool persist_auto = true);

    // Batch read-only availability check matching `resolve_for_account(..., false).available`,
    // querying `Store::all_account_proxies()` once outside `mutex_` and acquiring `mutex_` once.
    std::vector<std::string> unavailable_accounts(const std::vector<std::string> &account_ids, Store &store) const;

    // Counts bound accounts per proxy_id from Store::all_account_proxies().
    static std::unordered_map<std::string, std::size_t> count_bindings(
        const std::unordered_map<std::string, AccountProxyBinding> &bindings);

    // Read-only account proxy inspection for management APIs (no Store writes).
    // When `binding_counts` is provided, sticky_failover candidate ranking uses the
    // exact same load-balanced ordering as `resolve_for_account`.
    AccountProxyView inspect_account(
        std::string_view account_id, const std::optional<AccountProxyBinding> &binding,
        const std::unordered_map<std::string, std::size_t> *binding_counts = nullptr) const;

    // Removes any in-memory failover memory for a deleted account.
    void forget_account(std::string_view account_id);

    // Passive and active health feedback. Ignored for non-pool IDs, disabled nodes,
    // or when `expected_url` is non-empty and does not match the entry's current URL.
    void record_success(std::string_view proxy_id, std::int64_t latency_ms = 0, bool from_probe = false,
                        std::string_view expected_url = {});
    void record_failure(std::string_view proxy_id, std::string_view error_code, std::int64_t latency_ms = 0,
                        bool from_probe = false, std::string_view expected_url = {});

    // Executes an active health check for a single pool entry (`proxy_id` set) or
    // all enabled entries (`proxy_id` empty/nullopt), coalescing concurrent probes
    // for the same entry. Throws 404 proxy_not_found when an explicit `proxy_id`
    // does not exist in the current configuration.
    json::object check_now(std::optional<std::string_view> proxy_id = std::nullopt, Store *store = nullptr,
                           std::stop_token token = {});

    // Full redacted status payload matching GET /api/admin/v1/proxies and
    // ACP domain.proxies.status.
    json::object snapshot(Store *store = nullptr) const;
    std::vector<ProxyNodeSnapshot> nodes(Store *store = nullptr) const;

    // Privacy-safe aggregate summary for diagnostics export (no hosts/ports/creds).
    ProxyPoolSummary summary() const;
    json::object summary_json() const;

    // Current pool configuration helpers.
    bool enabled() const;
    unsigned health_check_interval_seconds() const;
    std::string failover_policy() const;

  private:
    struct NodeState {
        std::string status = "unknown";
        unsigned consecutive_failures = 0;
        std::int64_t last_checked_at = 0;
        std::int64_t last_success_at = 0;
        std::int64_t last_latency_ms = 0;
        std::int64_t unhealthy_until = 0;
        std::string last_error;
    };

    struct ConfigSnapshot {
        std::string global_proxy;
        bool global_relay = false;
        ProxyPoolConfig pool;
    };

    void emit_log(json::object record) const;
    static bool is_unhealthy(const NodeState &state, std::int64_t now);
    static const ProxyPoolEntry *find_entry(const ProxyPoolConfig &pool, std::string_view id);
    static std::uint64_t tie_hash(std::string_view account_id, std::string_view proxy_id);
    static std::string effective_status(const ProxyPoolEntry &entry, const NodeState &state);
    const ProxyPoolEntry *active_failover_entry_locked(std::string_view account_id, std::string_view exclude_id,
                                                       std::int64_t now) const;
    void prune_active_failovers_for_proxy_locked(std::string_view proxy_id);
    const ProxyPoolEntry *pick_candidate_locked(std::string_view account_id, std::string_view exclude_id,
                                                const std::unordered_map<std::string, std::size_t> &counts,
                                                std::int64_t now) const;
    void probe_entry_deduped(const ProxyPoolEntry &entry, unsigned timeout_seconds, const std::string &url,
                             std::stop_token token);
    void apply_probe_result(const std::string &proxy_id, const std::string &probed_url,
                            const ProxyProbeResult &result);

    mutable std::mutex mutex_;
    ConfigSnapshot config_;
    std::map<std::string, NodeState, std::less<>> states_;
    std::unordered_map<std::string, std::string> active_failovers_;
    std::unordered_map<std::string, std::shared_future<ProxyProbeResult>> in_flight_checks_;
    Prober prober_;
    ClockFn clock_;

    mutable std::mutex log_sink_mutex_;
    LogSink log_sink_;
};
} // namespace ais2api
