// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/proxy_pool.hpp"
#include "ais2api/console.hpp"
#include "ais2api/download.hpp"
#include "ais2api/proxy.hpp"
#include <curl/curl.h>
#include <algorithm>
#include <atomic>
#include <cctype>
#include <chrono>
#include <limits>
#include <thread>
#include <tuple>

namespace ais2api {
namespace {
constexpr std::size_t max_parallel_probes = 4;

std::string proxy_failure_code(CURLcode code, long connect_code) {
    if (connect_code == 407) return "proxy_auth";
    switch (code) {
    case CURLE_OPERATION_TIMEDOUT:
        return "proxy_timeout";
    case CURLE_COULDNT_RESOLVE_PROXY:
        return "proxy_dns_resolve";
    case CURLE_PROXY:
        return "proxy_failed";
    default:
        return "proxy_failed";
    }
}

bool is_https_url(std::string_view url) {
    constexpr std::string_view prefix = "https://";
    if (url.size() < prefix.size()) return false;
    for (std::size_t i = 0; i < prefix.size(); ++i) {
        const char ch = url[i];
        const char lower = (ch >= 'A' && ch <= 'Z') ? static_cast<char>(ch - 'A' + 'a') : ch;
        if (lower != prefix[i]) return false;
    }
    return true;
}
} // namespace

std::string sanitize_proxy_error(std::string_view error) {
    if (error.empty() || error.size() > 64) return "proxy_failed";
    std::string out;
    out.reserve(error.size());
    for (char ch : error) {
        if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '_') {
            out.push_back(ch);
        } else if (ch >= 'A' && ch <= 'Z') {
            out.push_back(static_cast<char>(ch - 'A' + 'a'));
        } else if (ch == '-') {
            out.push_back('_');
        } else {
            return "proxy_failed";
        }
    }
    return out;
}

ProxyProbeResult default_proxy_probe(const ProxyPoolEntry &entry, unsigned timeout_seconds, std::string_view url,
                                     std::stop_token token) {
    ProxyProbeResult result;
    if (token.stop_requested()) {
        result.error = "cancelled";
        return result;
    }
    const auto started = std::chrono::steady_clock::now();
    auto elapsed_ms = [&] {
        return std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - started).count();
    };
    try {
        ensure_curl_initialized();
    } catch (const std::exception &) {
        result.latency_ms = std::max<std::int64_t>(0, elapsed_ms());
        result.error = "network_init";
        result.inconclusive = true;
        return result;
    }
    std::unique_ptr<CURL, decltype(&curl_easy_cleanup)> curl(curl_easy_init(), curl_easy_cleanup);
    if (!curl) {
        result.latency_ms = std::max<std::int64_t>(0, elapsed_ms());
        result.error = "network_init";
        result.inconclusive = true;
        return result;
    }
    const std::string target_url(url);
    const long timeout = static_cast<long>(std::clamp<unsigned>(timeout_seconds, 1u, 60u));
    curl_easy_setopt(curl.get(), CURLOPT_URL, target_url.c_str());
    curl_easy_setopt(curl.get(), CURLOPT_USERAGENT, "ais2api-proxy-probe/1");
    curl_easy_setopt(curl.get(), CURLOPT_PROTOCOLS_STR, is_local_http_url(url) ? "http,https" : "https");
    curl_easy_setopt(curl.get(), CURLOPT_NOBODY, 1L);
    curl_easy_setopt(curl.get(), CURLOPT_FOLLOWLOCATION, 0L);
    curl_easy_setopt(curl.get(), CURLOPT_NOSIGNAL, 1L);
    curl_easy_setopt(curl.get(), CURLOPT_CONNECTTIMEOUT, timeout);
    curl_easy_setopt(curl.get(), CURLOPT_TIMEOUT, timeout);
    curl_easy_setopt(curl.get(), CURLOPT_PROXY, entry.url.c_str());
    curl_easy_setopt(curl.get(), CURLOPT_NOPROXY, "");
    if (auto env_ca = download_detail::resolve_env_ca_bundle(); !env_ca.empty())
        curl_easy_setopt(curl.get(), CURLOPT_CAINFO, env_ca.c_str());
    curl_easy_setopt(
        curl.get(), CURLOPT_WRITEFUNCTION,
        +[](char *, std::size_t size, std::size_t count, void *) -> std::size_t { return size * count; });
    curl_easy_setopt(curl.get(), CURLOPT_NOPROGRESS, 0L);
    curl_easy_setopt(
        curl.get(), CURLOPT_XFERINFOFUNCTION,
        +[](void *context, curl_off_t, curl_off_t, curl_off_t, curl_off_t) -> int {
            return static_cast<std::stop_token *>(context)->stop_requested() ? 1 : 0;
        });
    curl_easy_setopt(curl.get(), CURLOPT_XFERINFODATA, &token);

    const CURLcode code = curl_easy_perform(curl.get());
    result.latency_ms = std::max<std::int64_t>(0, elapsed_ms());
    if (token.stop_requested()) {
        result.error = "cancelled";
        return result;
    }
    long connect_code = 0;
    curl_easy_getinfo(curl.get(), CURLINFO_HTTP_CONNECTCODE, &connect_code);
    if (code != CURLE_OK) {
        if (code == CURLE_SSL_CACERT_BADFILE) {
            result.inconclusive = true;
            result.error = "ca_bundle_error";
            return result;
        }
        result.error = proxy_failure_code(code, connect_code);
        return result;
    }
    long status = 0;
    curl_easy_getinfo(curl.get(), CURLINFO_RESPONSE_CODE, &status);
    if (is_https_url(url)) {
        if (connect_code == 407 || status == 407) {
            result.error = "proxy_auth";
            return result;
        }
        if (status > 0) {
            result.ok = true;
            return result;
        }
        result.error = "proxy_failed";
        return result;
    }
    if (connect_code == 407 || status == 407) {
        result.error = "proxy_auth";
        return result;
    }
    if ((status >= 200 && status < 400) || status == 405) {
        result.ok = true;
        return result;
    }
    result.error = status > 0 ? ("http_" + std::to_string(status)) : std::string("proxy_failed");
    return result;
}

ProxyPool::ProxyPool(const Config &config, Prober prober, ClockFn clock)
    : prober_(prober ? std::move(prober) : Prober(default_proxy_probe)),
      clock_(clock ? std::move(clock) : ClockFn([] { return unix_seconds(); })) {
    reconfigure(config);
}

void ProxyPool::set_log_sink(LogSink sink) {
    std::lock_guard lock(log_sink_mutex_);
    log_sink_ = std::move(sink);
}

void ProxyPool::emit_log(json::object record) const {
    LogSink sink;
    {
        std::lock_guard lock(log_sink_mutex_);
        sink = log_sink_;
    }
    if (sink) sink(std::move(record));
    else console::emit_record(record);
}

bool ProxyPool::is_unhealthy(const NodeState &state, std::int64_t now) {
    return state.status == "unhealthy" && now < state.unhealthy_until;
}

const ProxyPoolEntry *ProxyPool::find_entry(const ProxyPoolConfig &pool, std::string_view id) {
    for (const auto &entry : pool.proxies) {
        if (entry.id == id) return &entry;
    }
    return nullptr;
}

std::uint64_t ProxyPool::tie_hash(std::string_view account_id, std::string_view proxy_id) {
    std::uint64_t h = 14695981039346656037ULL;
    auto mix = [&](std::string_view s) {
        for (unsigned char c : s) {
            h ^= c;
            h *= 1099511628211ULL;
        }
    };
    mix(account_id);
    h ^= 0xffU;
    h *= 1099511628211ULL;
    mix(proxy_id);
    return h;
}

std::string ProxyPool::effective_status(const ProxyPoolEntry &entry, const NodeState &state) {
    if (!entry.enabled) return "disabled";
    return state.status;
}

std::unordered_map<std::string, std::size_t> ProxyPool::count_bindings(
    const std::unordered_map<std::string, AccountProxyBinding> &bindings) {
    std::unordered_map<std::string, std::size_t> counts;
    for (const auto &[account_id, binding] : bindings) {
        (void)account_id;
        if (!binding.proxy_id.empty()) ++counts[binding.proxy_id];
    }
    return counts;
}

const ProxyPoolEntry *ProxyPool::active_failover_entry_locked(std::string_view account_id,
                                                              std::string_view exclude_id, std::int64_t now) const {
    if (account_id.empty()) return nullptr;
    const auto failover_it = active_failovers_.find(std::string(account_id));
    if (failover_it == active_failovers_.end()) return nullptr;
    if (failover_it->second.empty() || failover_it->second == exclude_id) return nullptr;
    const auto *entry = find_entry(config_.pool, failover_it->second);
    if (!entry || !entry->enabled) return nullptr;
    const auto state_it = states_.find(entry->id);
    const NodeState state = state_it == states_.end() ? NodeState{} : state_it->second;
    if (is_unhealthy(state, now)) return nullptr;
    return entry;
}

void ProxyPool::prune_active_failovers_for_proxy_locked(std::string_view proxy_id) {
    std::erase_if(active_failovers_, [&](const auto &kv) { return kv.second == proxy_id; });
}

const ProxyPoolEntry *ProxyPool::pick_candidate_locked(std::string_view account_id, std::string_view exclude_id,
                                                       const std::unordered_map<std::string, std::size_t> &counts,
                                                       std::int64_t now) const {
    const ProxyPoolEntry *best = nullptr;
    std::tuple<int, std::size_t, std::uint64_t, std::string_view> best_key;
    for (const auto &entry : config_.pool.proxies) {
        if (!entry.enabled || entry.id == exclude_id) continue;
        const auto it = states_.find(entry.id);
        const NodeState state = it == states_.end() ? NodeState{} : it->second;
        if (is_unhealthy(state, now)) continue;
        const int tier = (state.status == "unhealthy") ? 2 : (state.status == "degraded") ? 1 : 0;
        const auto count_it = counts.find(entry.id);
        const std::size_t bound = count_it == counts.end() ? 0 : count_it->second;
        const auto key = std::make_tuple(tier, bound, tie_hash(account_id, entry.id), std::string_view(entry.id));
        if (!best || key < best_key) {
            best = &entry;
            best_key = key;
        }
    }
    return best;
}

void ProxyPool::reconfigure(const Config &config) {
    std::vector<json::object> logs;
    {
        std::lock_guard lock(mutex_);
        const auto old_proxies = config_.pool.proxies;
        const bool old_global_relay = config_.global_relay;
        config_.global_proxy = config.proxy;
        config_.global_relay = config.browser_proxy_relay;
        config_.pool = config.proxy_pool;

        std::map<std::string, NodeState, std::less<>> next_states;
        const std::int64_t now = clock_();
        for (const auto &entry : config_.pool.proxies) {
            const ProxyPoolEntry *prev_entry = nullptr;
            for (const auto &old : old_proxies) {
                if (old.id == entry.id) {
                    prev_entry = &old;
                    break;
                }
            }
            NodeState next;
            if (prev_entry && prev_entry->url == entry.url && prev_entry->enabled == entry.enabled &&
                prev_entry->relay.value_or(old_global_relay) == entry.relay.value_or(config_.global_relay)) {
                if (const auto it = states_.find(entry.id); it != states_.end()) next = it->second;
            }
            if (!entry.enabled) {
                next.status = "disabled";
                next.consecutive_failures = 0;
                next.unhealthy_until = 0;
                next.last_error.clear();
            } else {
                if (next.status == "disabled") next.status = "unknown";
                if (next.consecutive_failures > 0) {
                    const std::string prev_status = next.status;
                    const unsigned threshold = std::max(1u, config_.pool.failure_threshold);
                    if (next.consecutive_failures >= threshold) {
                        next.status = "unhealthy";
                        const std::int64_t max_until =
                            now + static_cast<std::int64_t>(config_.pool.recovery_seconds);
                        if (next.unhealthy_until <= 0)
                            next.unhealthy_until = max_until;
                        else
                            next.unhealthy_until = std::min(next.unhealthy_until, max_until);
                    } else if (next.status == "unhealthy") {
                        next.status = "degraded";
                        next.unhealthy_until = 0;
                    }
                    if (next.status != prev_status) {
                        logs.push_back(json::object{
                            {"event", "proxy_health_changed"},
                            {"level", next.status == "unhealthy" ? "warn" : "info"},
                            {"proxy_id", entry.id},
                            {"from", prev_status},
                            {"to", next.status},
                            {"code", next.last_error},
                            {"consecutive_failures", next.consecutive_failures},
                        });
                    }
                }
            }
            next_states.emplace(entry.id, std::move(next));
        }
        states_ = std::move(next_states);
        if (!config_.pool.enabled || config_.pool.failover_policy != "sticky_failover") {
            active_failovers_.clear();
        } else {
            std::erase_if(active_failovers_, [&](const auto &kv) {
                const auto *entry = find_entry(config_.pool, kv.second);
                if (!entry || !entry->enabled) return true;
                const auto it = states_.find(entry->id);
                return it != states_.end() && (it->second.status == "unhealthy" || is_unhealthy(it->second, now));
            });
        }
    }
    for (auto &record : logs) emit_log(std::move(record));
}

ProxyTarget ProxyPool::resolve_for_account(std::string_view account_id, Store &store, bool persist_auto) {
    struct ResolveStep {
        bool done = false;
        ProxyTarget target;
        std::string assign_id;
    };

    for (int attempt = 0; attempt < 2; ++attempt) {
        const auto binding = account_id.empty() ? std::nullopt : store.account_proxy(account_id);

        auto evaluate_locked = [&](const std::unordered_map<std::string, std::size_t> *counts) -> ResolveStep {
            auto clear_failover = [&] {
                if (!account_id.empty()) active_failovers_.erase(std::string(account_id));
            };
            ProxyTarget target;
            if (binding && binding->pinned && binding->proxy_id == "direct") {
                clear_failover();
                target.proxy_id = "direct";
                target.url.clear();
                target.relay = false;
                target.from_pool = false;
                target.available = true;
                return {true, std::move(target), {}};
            }
            if (binding && binding->pinned && binding->proxy_id == "global") {
                clear_failover();
                target.proxy_id = "global";
                target.url = config_.global_proxy;
                target.relay = config_.global_relay;
                target.from_pool = false;
                target.available = true;
                return {true, std::move(target), {}};
            }
            if (!config_.pool.enabled) {
                clear_failover();
                target.proxy_id = "global";
                target.url = config_.global_proxy;
                target.relay = config_.global_relay;
                target.from_pool = false;
                target.available = true;
                return {true, std::move(target), {}};
            }

            const std::int64_t now = clock_();
            const bool strict = config_.pool.failover_policy != "sticky_failover";
            auto make_entry_target = [&](const ProxyPoolEntry &entry, bool failover) {
                ProxyTarget out;
                out.proxy_id = entry.id;
                out.url = entry.url;
                out.relay = entry.relay.value_or(config_.global_relay);
                out.from_pool = true;
                out.available = true;
                out.failover_active = failover;
                return out;
            };
            auto select_failover = [&](std::string_view exclude_id) -> std::optional<ResolveStep> {
                if (const auto *remembered = active_failover_entry_locked(account_id, exclude_id, now))
                    return ResolveStep{true, make_entry_target(*remembered, true), {}};
                if (!counts) return ResolveStep{};
                if (const auto *alt = pick_candidate_locked(account_id, exclude_id, *counts, now)) {
                    if (!account_id.empty()) active_failovers_[std::string(account_id)] = alt->id;
                    return ResolveStep{true, make_entry_target(*alt, true), {}};
                }
                clear_failover();
                return std::nullopt;
            };

            if (binding && !binding->proxy_id.empty()) {
                const auto *entry = find_entry(config_.pool, binding->proxy_id);
                if (binding->pinned) {
                    if (!entry || !entry->enabled) {
                        if (!strict) {
                            if (auto step = select_failover(binding->proxy_id)) return std::move(*step);
                        } else {
                            clear_failover();
                        }
                        target.proxy_id = binding->proxy_id;
                        target.from_pool = true;
                        target.available = false;
                        target.unavailable_reason = entry ? "proxy_disabled" : "proxy_missing";
                        return {true, std::move(target), {}};
                    }
                    const auto it = states_.find(entry->id);
                    const NodeState state = it == states_.end() ? NodeState{} : it->second;
                    if (!is_unhealthy(state, now)) {
                        clear_failover();
                        return {true, make_entry_target(*entry, false), {}};
                    }
                    if (!strict) {
                        if (auto step = select_failover(entry->id)) return std::move(*step);
                        target.proxy_id = entry->id;
                        target.from_pool = true;
                        target.available = false;
                        target.unavailable_reason = "proxy_pool_exhausted";
                        return {true, std::move(target), {}};
                    }
                    clear_failover();
                    target.proxy_id = entry->id;
                    target.from_pool = true;
                    target.available = false;
                    target.unavailable_reason = "proxy_unhealthy";
                    return {true, std::move(target), {}};
                }

                // Automatic sticky binding.
                if (entry && entry->enabled) {
                    const auto it = states_.find(entry->id);
                    const NodeState state = it == states_.end() ? NodeState{} : it->second;
                    if (!is_unhealthy(state, now)) {
                        clear_failover();
                        return {true, make_entry_target(*entry, false), {}};
                    }
                    if (!strict) {
                        if (auto step = select_failover(entry->id)) return std::move(*step);
                        target.proxy_id = entry->id;
                        target.from_pool = true;
                        target.available = false;
                        target.unavailable_reason = "proxy_pool_exhausted";
                        return {true, std::move(target), {}};
                    }
                    clear_failover();
                    target.proxy_id = entry->id;
                    target.from_pool = true;
                    target.available = false;
                    target.unavailable_reason = "proxy_unhealthy";
                    return {true, std::move(target), {}};
                }
                // Stale automatic binding (removed or disabled): fall through to fresh assignment
                // without ever clearing via set_account_proxy(id, "", false).
            }

            if (!counts) return {};
            if (const auto *chosen = pick_candidate_locked(account_id, {}, *counts, now)) {
                clear_failover();
                return {true, make_entry_target(*chosen, false), chosen->id};
            }
            clear_failover();
            target.from_pool = true;
            target.available = false;
            target.unavailable_reason = "proxy_pool_exhausted";
            return {true, std::move(target), {}};
        };

        // Fast path: resolve without scanning all account bindings when an existing
        // binding is already valid and no candidate selection is needed.
        ResolveStep step;
        {
            std::lock_guard lock(mutex_);
            step = evaluate_locked(nullptr);
        }
        if (!step.done) {
            const auto counts = count_bindings(store.all_account_proxies());
            std::lock_guard lock(mutex_);
            step = evaluate_locked(&counts);
        }

        if (persist_auto && !account_id.empty() && !step.assign_id.empty()) {
            try {
                if (!store.set_account_proxy(account_id, step.assign_id, false)) {
                    // An administrator concurrently pinned this account: re-read and honor the pin.
                    continue;
                }
            } catch (const Error &error) {
                if (error.code != "account_not_found") throw;
            }
        }
        return step.target;
    }

    // Defensive fallback if a concurrent pin raced twice in a row.
    return resolve_for_account(account_id, store, false);
}

std::vector<std::string> ProxyPool::unavailable_accounts(const std::vector<std::string> &account_ids,
                                                         Store &store) const {
    if (account_ids.empty() || !enabled()) return {};
    const auto all_bindings = store.all_account_proxies();
    const auto counts = count_bindings(all_bindings);

    std::lock_guard lock(mutex_);
    if (!config_.pool.enabled) return {};
    const std::int64_t now = clock_();
    const bool strict = config_.pool.failover_policy != "sticky_failover";
    auto has_failover = [&](std::string_view account_id, std::string_view exclude_id) -> bool {
        return active_failover_entry_locked(account_id, exclude_id, now) != nullptr ||
               pick_candidate_locked(account_id, exclude_id, counts, now) != nullptr;
    };

    std::vector<std::string> unavailable;
    for (const auto &account_id : account_ids) {
        const auto bind_it = account_id.empty() ? all_bindings.end() : all_bindings.find(account_id);
        const AccountProxyBinding *binding = bind_it == all_bindings.end() ? nullptr : &bind_it->second;

        if (binding && binding->pinned && (binding->proxy_id == "direct" || binding->proxy_id == "global")) {
            continue;
        }

        if (binding && !binding->proxy_id.empty()) {
            const auto *entry = find_entry(config_.pool, binding->proxy_id);
            if (binding->pinned) {
                if (!entry || !entry->enabled) {
                    if (!strict && has_failover(account_id, binding->proxy_id)) continue;
                    unavailable.push_back(account_id);
                    continue;
                }
                const auto it = states_.find(entry->id);
                const NodeState state = it == states_.end() ? NodeState{} : it->second;
                if (!is_unhealthy(state, now)) continue;
                if (!strict && has_failover(account_id, entry->id)) continue;
                unavailable.push_back(account_id);
                continue;
            }

            // Automatic sticky binding.
            if (entry && entry->enabled) {
                const auto it = states_.find(entry->id);
                const NodeState state = it == states_.end() ? NodeState{} : it->second;
                if (!is_unhealthy(state, now)) continue;
                if (!strict && has_failover(account_id, entry->id)) continue;
                unavailable.push_back(account_id);
                continue;
            }
            // Stale automatic binding (removed or disabled): falls through to fresh candidate check.
        }

        if (!pick_candidate_locked(account_id, {}, counts, now)) {
            unavailable.push_back(account_id);
        }
    }
    return unavailable;
}

AccountProxyView ProxyPool::inspect_account(
    std::string_view account_id, const std::optional<AccountProxyBinding> &binding,
    const std::unordered_map<std::string, std::size_t> *binding_counts) const {
    std::lock_guard lock(mutex_);
    AccountProxyView view;
    if (binding) {
        view.proxy_id = binding->proxy_id;
        view.proxy_pinned = binding->pinned;
    }
    if (binding && binding->pinned && binding->proxy_id == "direct") {
        view.effective_proxy_id = "direct";
        view.proxy_status = "direct";
        return view;
    }
    if (binding && binding->pinned && binding->proxy_id == "global") {
        view.effective_proxy_id = "global";
        view.proxy_status = "global";
        return view;
    }
    if (!config_.pool.enabled) {
        view.effective_proxy_id = "global";
        view.proxy_status = "global";
        return view;
    }

    static const std::unordered_map<std::string, std::size_t> empty_counts;
    const auto &counts = binding_counts ? *binding_counts : empty_counts;
    const std::int64_t now = clock_();
    const bool strict = config_.pool.failover_policy != "sticky_failover";
    auto preview_alt = [&](std::string_view exclude_id,
                           bool allow_remembered) -> std::pair<const ProxyPoolEntry *, std::string> {
        if (allow_remembered) {
            if (const auto *remembered = active_failover_entry_locked(account_id, exclude_id, now)) {
                const auto it = states_.find(remembered->id);
                const NodeState state = it == states_.end() ? NodeState{} : it->second;
                return {remembered, effective_status(*remembered, state)};
            }
        }
        const auto *alt = pick_candidate_locked(account_id, exclude_id, counts, now);
        if (!alt) return {nullptr, {}};
        const auto it = states_.find(alt->id);
        const NodeState state = it == states_.end() ? NodeState{} : it->second;
        return {alt, effective_status(*alt, state)};
    };

    if (binding && !binding->proxy_id.empty()) {
        const auto *entry = find_entry(config_.pool, binding->proxy_id);
        if (!entry) {
            if (!strict) {
                if (auto [alt, st] = preview_alt(binding->proxy_id, binding->pinned); alt) {
                    view.effective_proxy_id = alt->id;
                    view.proxy_status = std::move(st);
                    return view;
                }
            }
            view.effective_proxy_id = binding->pinned ? binding->proxy_id : std::string();
            view.proxy_status = binding->pinned ? "missing" : "unassigned";
            return view;
        }
        if (!entry->enabled) {
            if (!strict) {
                if (auto [alt, st] = preview_alt(entry->id, binding->pinned); alt) {
                    view.effective_proxy_id = alt->id;
                    view.proxy_status = std::move(st);
                    return view;
                }
            }
            view.effective_proxy_id = binding->pinned ? entry->id : std::string();
            view.proxy_status = binding->pinned ? "disabled" : "unassigned";
            return view;
        }
        const auto it = states_.find(entry->id);
        const NodeState state = it == states_.end() ? NodeState{} : it->second;
        if (is_unhealthy(state, now) && !strict) {
            if (auto [alt, st] = preview_alt(entry->id, true); alt) {
                view.effective_proxy_id = alt->id;
                view.proxy_status = std::move(st);
                return view;
            }
        }
        view.effective_proxy_id = entry->id;
        view.proxy_status = effective_status(*entry, state);
        return view;
    }

    view.effective_proxy_id.clear();
    view.proxy_status = "unassigned";
    return view;
}

void ProxyPool::record_success(std::string_view proxy_id, std::int64_t latency_ms, bool from_probe,
                               std::string_view expected_url) {
    if (proxy_id.empty() || proxy_id == "direct" || proxy_id == "global") return;
    std::optional<json::object> log_record;
    {
        std::lock_guard lock(mutex_);
        const auto *entry = find_entry(config_.pool, proxy_id);
        if (!entry || !entry->enabled) return;
        if (!expected_url.empty() && entry->url != expected_url) return;
        auto &state = states_[entry->id];
        const std::int64_t now = clock_();
        const std::string prev = state.status;
        state.consecutive_failures = 0;
        state.unhealthy_until = 0;
        state.last_error.clear();
        state.last_success_at = now;
        if (from_probe) {
            state.last_checked_at = now;
            state.last_latency_ms = std::max<std::int64_t>(0, latency_ms);
        }
        state.status = "healthy";
        if (prev != "healthy") {
            log_record = json::object{
                {"event", "proxy_health_changed"},
                {"level", "info"},
                {"proxy_id", entry->id},
                {"from", prev},
                {"to", "healthy"},
                {"consecutive_failures", 0},
            };
        }
    }
    if (log_record) emit_log(std::move(*log_record));
}

void ProxyPool::record_failure(std::string_view proxy_id, std::string_view error_code, std::int64_t latency_ms,
                               bool from_probe, std::string_view expected_url) {
    if (proxy_id.empty() || proxy_id == "direct" || proxy_id == "global" || error_code == "cancelled") return;
    std::optional<json::object> log_record;
    {
        std::lock_guard lock(mutex_);
        const auto *entry = find_entry(config_.pool, proxy_id);
        if (!entry || !entry->enabled) return;
        if (!expected_url.empty() && entry->url != expected_url) return;
        auto &state = states_[entry->id];
        const std::int64_t now = clock_();
        const std::string prev = state.status;
        if (state.consecutive_failures < std::numeric_limits<unsigned>::max()) ++state.consecutive_failures;
        state.last_error = sanitize_proxy_error(error_code);
        if (from_probe) {
            state.last_checked_at = now;
            state.last_latency_ms = std::max<std::int64_t>(0, latency_ms);
        }
        const unsigned threshold = std::max(1u, config_.pool.failure_threshold);
        if (state.consecutive_failures >= threshold) {
            state.status = "unhealthy";
            state.unhealthy_until = now + static_cast<std::int64_t>(config_.pool.recovery_seconds);
            prune_active_failovers_for_proxy_locked(entry->id);
        } else {
            state.status = "degraded";
        }
        if (state.status != prev) {
            log_record = json::object{
                {"event", "proxy_health_changed"},
                {"level", "warn"},
                {"proxy_id", entry->id},
                {"from", prev},
                {"to", state.status},
                {"code", state.last_error},
                {"consecutive_failures", state.consecutive_failures},
            };
        }
    }
    if (log_record) emit_log(std::move(*log_record));
}

void ProxyPool::apply_probe_result(const std::string &proxy_id, const std::string &probed_url,
                                   const ProxyProbeResult &result) {
    if (result.inconclusive || result.error == "cancelled") return;
    std::optional<json::object> log_record;
    {
        std::lock_guard lock(mutex_);
        const auto *entry = find_entry(config_.pool, proxy_id);
        // Ignore stale probe results if the entry was removed, disabled, or repointed mid-probe.
        if (!entry || !entry->enabled || entry->url != probed_url) return;
        auto &state = states_[entry->id];
        const std::int64_t now = clock_();
        const std::string prev = state.status;
        state.last_checked_at = now;
        state.last_latency_ms = std::max<std::int64_t>(0, result.latency_ms);
        if (result.ok) {
            state.consecutive_failures = 0;
            state.unhealthy_until = 0;
            state.last_error.clear();
            state.last_success_at = now;
            state.status = "healthy";
            if (prev != "healthy") {
                log_record = json::object{
                    {"event", "proxy_health_changed"},
                    {"level", "info"},
                    {"proxy_id", entry->id},
                    {"from", prev},
                    {"to", "healthy"},
                    {"consecutive_failures", 0},
                };
            }
        } else {
            if (state.consecutive_failures < std::numeric_limits<unsigned>::max()) ++state.consecutive_failures;
            state.last_error = sanitize_proxy_error(result.error);
            const unsigned threshold = std::max(1u, config_.pool.failure_threshold);
            if (state.consecutive_failures >= threshold) {
                state.status = "unhealthy";
                state.unhealthy_until = now + static_cast<std::int64_t>(config_.pool.recovery_seconds);
                prune_active_failovers_for_proxy_locked(entry->id);
            } else {
                state.status = "degraded";
            }
            if (state.status != prev) {
                log_record = json::object{
                    {"event", "proxy_health_changed"},
                    {"level", "warn"},
                    {"proxy_id", entry->id},
                    {"from", prev},
                    {"to", state.status},
                    {"code", state.last_error},
                    {"consecutive_failures", state.consecutive_failures},
                };
            }
        }
    }
    if (log_record) emit_log(std::move(*log_record));
}

void ProxyPool::probe_entry_deduped(const ProxyPoolEntry &entry, unsigned timeout_seconds, const std::string &url,
                                    std::stop_token token) {
    std::string check_key;
    check_key.reserve(entry.id.size() + 1 + entry.url.size());
    check_key.append(entry.id);
    check_key.push_back('\0');
    check_key.append(entry.url);

    for (int attempt = 0; attempt < 2; ++attempt) {
        if (token.stop_requested()) return;
        std::shared_future<ProxyProbeResult> shared;
        std::shared_ptr<std::promise<ProxyProbeResult>> promise;
        Prober prober;
        bool leader = false;
        {
            std::lock_guard lock(mutex_);
            if (const auto it = in_flight_checks_.find(check_key); it != in_flight_checks_.end()) {
                shared = it->second;
            } else {
                promise = std::make_shared<std::promise<ProxyProbeResult>>();
                shared = promise->get_future().share();
                in_flight_checks_.emplace(check_key, shared);
                prober = prober_;
                leader = true;
            }
        }

        if (!leader) {
            while (!token.stop_requested()) {
                if (shared.wait_for(std::chrono::milliseconds(50)) == std::future_status::ready) {
                    if (shared.get().error == "cancelled" && !token.stop_requested()) break;
                    return;
                }
            }
            if (token.stop_requested()) return;
            continue;
        }

        struct InFlightCleanup {
            ProxyPool &pool;
            std::string key;
            std::shared_ptr<std::promise<ProxyProbeResult>> promise;
            bool settled = false;
            ~InFlightCleanup() {
                if (settled) return;
                {
                    std::lock_guard lock(pool.mutex_);
                    pool.in_flight_checks_.erase(key);
                }
                if (promise) {
                    try {
                        promise->set_value(ProxyProbeResult{false, 0, "proxy_failed"});
                    } catch (...) {
                    }
                }
            }
        } cleanup{*this, check_key, promise, false};

        ProxyProbeResult result;
        try {
            result = prober(entry, timeout_seconds, url, token);
        } catch (...) {
            result = ProxyProbeResult{false, 0, "proxy_failed"};
        }
        apply_probe_result(entry.id, entry.url, result);
        {
            std::lock_guard lock(mutex_);
            in_flight_checks_.erase(check_key);
        }
        cleanup.settled = true;
        promise->set_value(std::move(result));
        return;
    }
}

json::object ProxyPool::check_now(std::optional<std::string_view> proxy_id, Store *store, std::stop_token token) {
    std::vector<ProxyPoolEntry> targets;
    unsigned timeout_seconds = 10;
    std::string check_url;
    {
        std::lock_guard lock(mutex_);
        timeout_seconds = config_.pool.health_check_timeout_seconds;
        check_url = config_.pool.health_check_url;
        if (proxy_id && !proxy_id->empty()) {
            const auto *entry = find_entry(config_.pool, *proxy_id);
            if (!entry) throw Error(404, "proxy_not_found", "Proxy pool entry not found");
            if (entry->enabled) targets.push_back(*entry);
        } else {
            for (const auto &entry : config_.pool.proxies) {
                if (entry.enabled) targets.push_back(entry);
            }
        }
    }

    if (targets.size() == 1) {
        probe_entry_deduped(targets.front(), timeout_seconds, check_url, token);
    } else if (targets.size() > 1) {
        const std::size_t workers = std::min<std::size_t>(targets.size(), max_parallel_probes);
        std::atomic<std::size_t> next_index{0};
        std::vector<std::jthread> threads;
        threads.reserve(workers);
        for (std::size_t i = 0; i < workers; ++i) {
            threads.emplace_back([&, token] {
                try {
                    for (;;) {
                        if (token.stop_requested()) return;
                        const std::size_t idx = next_index.fetch_add(1, std::memory_order_relaxed);
                        if (idx >= targets.size()) return;
                        try {
                            probe_entry_deduped(targets[idx], timeout_seconds, check_url, token);
                        } catch (...) {
                        }
                    }
                } catch (...) {
                }
            });
        }
    }

    return snapshot(store);
}

std::vector<ProxyNodeSnapshot> ProxyPool::nodes(Store *store) const {
    const auto counts = store ? count_bindings(store->all_account_proxies())
                              : std::unordered_map<std::string, std::size_t>{};
    std::lock_guard lock(mutex_);
    std::vector<ProxyNodeSnapshot> out;
    out.reserve(config_.pool.proxies.size());
    for (const auto &entry : config_.pool.proxies) {
        const auto it = states_.find(entry.id);
        const NodeState state = it == states_.end() ? NodeState{} : it->second;
        const auto parsed = parse_proxy(entry.url);
        ProxyNodeSnapshot item;
        item.id = entry.id;
        item.name = entry.name;
        item.url_redacted = redact_proxy_url(entry.url);
        item.has_credentials = parsed && parsed->credentials;
        item.enabled = entry.enabled;
        item.relay = entry.relay;
        item.status = effective_status(entry, state);
        item.consecutive_failures = state.consecutive_failures;
        item.last_checked_at = state.last_checked_at;
        item.last_success_at = state.last_success_at;
        item.last_latency_ms = state.last_latency_ms;
        item.unhealthy_until = state.unhealthy_until;
        item.last_error = state.last_error;
        if (const auto count_it = counts.find(entry.id); count_it != counts.end())
            item.bound_accounts = count_it->second;
        out.push_back(std::move(item));
    }
    return out;
}

json::object ProxyPool::snapshot(Store *store) const {
    const auto items = nodes(store);
    bool pool_enabled = false;
    std::string policy;
    unsigned interval = 0;
    {
        std::lock_guard lock(mutex_);
        pool_enabled = config_.pool.enabled;
        policy = config_.pool.failover_policy;
        interval = config_.pool.health_check_interval_seconds;
    }
    json::array proxies;
    proxies.reserve(items.size());
    for (const auto &item : items) {
        proxies.push_back(json::object{
            {"id", item.id},
            {"name", item.name},
            {"url_redacted", item.url_redacted},
            {"has_credentials", item.has_credentials},
            {"enabled", item.enabled},
            {"relay", item.relay ? json::value(*item.relay) : json::value(nullptr)},
            {"status", item.status},
            {"consecutive_failures", item.consecutive_failures},
            {"last_checked_at", item.last_checked_at},
            {"last_success_at", item.last_success_at},
            {"last_latency_ms", item.last_latency_ms},
            {"unhealthy_until", item.unhealthy_until},
            {"last_error", item.last_error},
            {"bound_accounts", item.bound_accounts},
        });
    }
    return {
        {"enabled", pool_enabled},
        {"failover_policy", std::move(policy)},
        {"health_check_interval_seconds", interval},
        {"proxies", std::move(proxies)},
    };
}

ProxyPoolSummary ProxyPool::summary() const {
    std::lock_guard lock(mutex_);
    ProxyPoolSummary out;
    out.enabled = config_.pool.enabled;
    out.failover_policy = config_.pool.failover_policy;
    out.count = config_.pool.proxies.size();
    for (const auto &entry : config_.pool.proxies) {
        if (!entry.enabled) continue;
        ++out.enabled_count;
        const auto it = states_.find(entry.id);
        const std::string status = it == states_.end() ? std::string("unknown") : it->second.status;
        if (status == "healthy") ++out.healthy_count;
        else if (status == "degraded") ++out.degraded_count;
        else if (status == "unhealthy") ++out.unhealthy_count;
        else ++out.unknown_count;
    }
    return out;
}

json::object ProxyPool::summary_json() const {
    const auto s = summary();
    return {
        {"enabled", s.enabled},
        {"failover_policy", s.failover_policy},
        {"count", s.count},
        {"enabled_count", s.enabled_count},
        {"healthy_count", s.healthy_count},
        {"unhealthy_count", s.unhealthy_count},
    };
}

bool ProxyPool::enabled() const {
    std::lock_guard lock(mutex_);
    return config_.pool.enabled;
}

unsigned ProxyPool::health_check_interval_seconds() const {
    std::lock_guard lock(mutex_);
    return config_.pool.health_check_interval_seconds;
}

std::string ProxyPool::failover_policy() const {
    std::lock_guard lock(mutex_);
    return config_.pool.failover_policy;
}

void ProxyPool::forget_account(std::string_view account_id) {
    if (account_id.empty()) return;
    std::lock_guard lock(mutex_);
    active_failovers_.erase(std::string(account_id));
}
} // namespace ais2api
