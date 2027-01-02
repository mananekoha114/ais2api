// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/acp.hpp"
#include "ais2api/backend_router.hpp"
#include "ais2api/congestion.hpp"
#include "ais2api/console.hpp"
#include "ais2api/diagnostics.hpp"
#include "ais2api/download.hpp"
#include "ais2api/runtime.hpp"
#include "ais2api/flow.hpp"
#include "ais2api/retry_policy.hpp"
#include "ais2api/management.hpp"
#include "ais2api/cookie_import.hpp"
#include "ais2api/logs.hpp"
#include "ais2api/log_sources.hpp"
#include "ais2api/anthropic.hpp"
#include "ais2api/responses.hpp"
#include "ais2api/webui.hpp"
#include "ais2api/usage.hpp"
#include "ais2api/price_service.hpp"
#include "ais2api/proxy_pool.hpp"
#include "ais2api/quota_service.hpp"
#include <charconv>
#include <boost/asio.hpp>
#include <boost/beast.hpp>
#include <boost/beast/websocket.hpp>
#include <openssl/crypto.h>
#include <algorithm>
#include <cctype>
#include <cmath>
#include <csignal>
#include <deque>
#include <future>
#include <iostream>
#include <limits>
#include <map>
#include <mutex>
#include <optional>
#include <random>
#include <set>
#include <thread>
#include <utility>
namespace ais2api {
namespace {
namespace net = boost::asio;
namespace beast = boost::beast;
namespace http = beast::http;
using tcp = net::ip::tcp;
using namespace std::chrono_literals;
std::atomic<unsigned> live_connections{0};
std::atomic<std::int64_t> debug_logging_test_timeout_ms{0};
std::int64_t unix_millis() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(
               std::chrono::system_clock::now().time_since_epoch())
        .count();
}
int initial_log_rank(const Config &cfg) {
    const int rank = logs::log_level_rank(cfg.logging.level);
    return rank >= 0 ? rank : 1;
}
unsigned parse_strict_unsigned(const json::value &value, unsigned min_v, unsigned max_v,
                               std::string_view name) {
    std::uint64_t raw = 0;
    if (value.is_uint64()) {
        raw = value.as_uint64();
    } else if (value.is_int64()) {
        if (value.as_int64() < 0)
            throw Error(400, "invalid_request",
                        std::string(name) + " must be an integer between " +
                            std::to_string(min_v) + " and " + std::to_string(max_v));
        raw = static_cast<std::uint64_t>(value.as_int64());
    } else {
        throw Error(400, "invalid_request",
                    std::string(name) + " must be an integer between " +
                        std::to_string(min_v) + " and " + std::to_string(max_v));
    }
    if (raw < min_v || raw > max_v)
        throw Error(400, "invalid_request",
                    std::string(name) + " must be between " + std::to_string(min_v) + " and " +
                        std::to_string(max_v));
    return static_cast<unsigned>(raw);
}
struct ConnectionSlot {
    ~ConnectionSlot() { live_connections.fetch_sub(1); }
};
struct PendingAmbiguousCooldown {
    std::string account_id;
    std::string backend;
    std::string code;
    int upstream_status = 0;
    int rpc_code = 0;
    std::string quota_scope;
    unsigned retry_after = 0;
};
std::chrono::milliseconds jittered_delay(std::chrono::milliseconds base) {
    if (base.count() <= 0)
        return base;
    thread_local std::mt19937_64 rng{std::random_device{}()};
    std::uniform_real_distribution<double> dist(0.8, 1.2);
    const auto ms = static_cast<std::int64_t>(std::llround(static_cast<double>(base.count()) * dist(rng)));
    return std::chrono::milliseconds(std::max<std::int64_t>(1, ms));
}
struct Work {
    Protocol protocol = Protocol::gemini;
    std::string model, principal, endpoint;
    bool stream = false, include_usage = false, responses = false;
    // An Anthropic Messages request, lowered to Gemini in the worker.
    bool anthropic = false;
    std::size_t input_bytes = 0;
    json::object body, response_options;
    std::shared_ptr<EventPipe> pipe;
    std::shared_ptr<RequestUsage> usage;
    std::shared_ptr<net::steady_timer> wakeup;
    Clock::time_point queued = Clock::now();
};
struct TaskMeta {
    std::string request_id;
    std::string kind;
    std::string endpoint;
    std::string model;
    bool stream = false;
    Clock::time_point queued = Clock::now();
};
struct Task {
    TaskMeta meta;
    std::function<void()> execute;
    std::function<void()> cancel;
    std::function<void()> cancel_one;
};
struct ActiveTaskState {
    TaskMeta meta;
    Clock::time_point started = Clock::now();
    std::string account_id;
    std::string backend;
    unsigned attempt = 0;
    unsigned round = 1;
    std::optional<std::int64_t> first_token_ms;
    std::int64_t produced_tokens = 0;
    std::size_t produced_bytes = 0;
    std::function<void()> cancel;
};
// An upstream round's own token total (usageMetadata.totalTokenCount), 0 when
// absent or invalid.
std::int64_t round_total_tokens(const json::object &usage) {
    const auto value = usage.if_contains("totalTokenCount");
    if (value && value->is_int64()) return std::max<std::int64_t>(value->as_int64(), 0);
    if (value && value->is_uint64()) return static_cast<std::int64_t>(std::min<std::uint64_t>(value->as_uint64(), INT64_MAX));
    return 0;
}
// Time reserved after the account scan for persisting accounts and replying.
constexpr auto cookie_import_commit_margin = 5s;
struct CookieImportJob {
    using DoneCallback = std::function<void(std::optional<json::object>, std::optional<Error>)>;
    Config config;
    json::object input;
    std::string principal, request_id = "cookie-" + random_hex(12);
    Clock::time_point queued = Clock::now(), started_at;
    std::stop_source cancellation;
    std::atomic<bool> started{false}, finished{false};
    bool admin = false;
    DoneCallback on_done;
    std::promise<json::object> completion;
    std::future<json::object> result = completion.get_future();
    CookieImportJob(Config cfg, json::object body, std::string owner, DoneCallback done = {})
        : config(std::move(cfg)), input(std::move(body)), principal(std::move(owner)), on_done(std::move(done)) {}
    void resolve(json::object value) {
        if (!finished.exchange(true)) {
            auto cb = std::move(on_done);
            if (cb) {
                try { cb(value, std::nullopt); } catch (...) {}
            }
            completion.set_value(std::move(value));
        }
    }
    void reject(const Error &error) {
        if (!finished.exchange(true)) {
            auto cb = std::move(on_done);
            if (cb) {
                try { cb(std::nullopt, error); } catch (...) {}
            }
            completion.set_exception(std::make_exception_ptr(error));
        }
    }
};
struct ConfigSnapshot {
    Config cfg;
    std::string api_key_hash;
    std::string admin_key_hash;
    std::string cookie_import_key_hash;
    explicit ConfigSnapshot(Config c)
        : cfg(std::move(c)),
          api_key_hash(cfg.api_key.empty() ? std::string{} : sha256(cfg.api_key)),
          admin_key_hash(cfg.admin_key.empty() ? std::string{} : sha256(cfg.admin_key)),
          cookie_import_key_hash(cfg.cookie_import_key.empty() ? std::string{}
                                                               : sha256(cfg.cookie_import_key)) {}
    std::optional<std::string> authenticate(std::string_view secret) const {
        if (api_key_hash.empty() || secret.empty() || secret.size() > 4096) return std::nullopt;
        const auto presented = sha256(secret);
        if (CRYPTO_memcmp(api_key_hash.data(), presented.data(), api_key_hash.size()) != 0)
            return std::nullopt;
        return "config-key-" + api_key_hash;
    }
    std::optional<std::string> authenticate_admin(std::string_view secret) const {
        if (admin_key_hash.empty() || secret.empty() || secret.size() > 4096) return std::nullopt;
        const auto presented = sha256(secret);
        if (CRYPTO_memcmp(admin_key_hash.data(), presented.data(), admin_key_hash.size()) != 0)
            return std::nullopt;
        return "admin-key-" + admin_key_hash;
    }
    std::optional<std::string> authenticate_cookie_import(std::string_view secret) const {
        if (cookie_import_key_hash.empty() || secret.empty() || secret.size() > 4096)
            return std::nullopt;
        const auto presented = sha256(secret);
        if (CRYPTO_memcmp(cookie_import_key_hash.data(), presented.data(),
                          cookie_import_key_hash.size()) != 0)
            return std::nullopt;
        return "cookie-import-key-" + cookie_import_key_hash;
    }
};
class Service {
  public:
    explicit Service(Config config, std::unique_ptr<GenerationBackend> backend)
        : config_snapshot_(std::make_shared<const ConfigSnapshot>(std::move(config))),
          effective_log_rank_(initial_log_rank(config_snapshot_->cfg)),
          journal_(config_snapshot_->cfg.data_dir,
                   static_cast<std::uint64_t>(config_snapshot_->cfg.logging.rotate_mb) * 1024ull *
                       1024ull,
                   config_snapshot_->cfg.logging.keep_files,
                   config_snapshot_->cfg.logging.mirror_to_service_log),
          token_counter_(std::in_place, 1),
          bg_pool_(std::in_place, 2),
          proxy_probe_pool_(std::in_place, 1),
          store_(config_snapshot_->cfg.data_dir,
                 [this](json::object record) { log(std::move(record)); }),
          proxy_pool_(config_snapshot_->cfg),
          prices_(store_, [this] { return this->config(); }, !backend),
          quotas_(store_, [this] { return this->config(); }, !backend),
          custom_backend_(bool(backend)),
          gateway_(backend ? std::move(backend)
                           : std::make_unique<BackendRouter>(config_snapshot_->cfg, store_,
                                                             BackendRouter::Factory{},
                                                             BackendRouter::Readiness{},
                                                             std::string{}, &proxy_pool_)),
          worker_([this](std::stop_token token) { work_loop(token); }) {
        sync_logging_runtime(config_snapshot_->cfg);
        proxy_pool_.set_log_sink([this](json::object record) { log(std::move(record)); });
        gateway_->set_log_sink([this](json::object record) { log(std::move(record)); });
        store_.set_tool_registry_size(config_snapshot_->cfg.limits.tool_registry_size);
        store_.recover_requests();
        // Unsettled accounts settle onto "auto".
        adopt_backends(store_, config_snapshot_->cfg);
        // serve() holds the instance lock, so no other process uses them.
        try {
            if (const auto removed = remove_profile_leftovers(config_snapshot_->cfg.data_dir))
                log({{"event", "runtime_leftovers_removed"}, {"count", removed}});
        } catch (...) {}
    }
    ~Service() { shutdown(); log_writer_.join(); }
    void shutdown() {
        if (shut_down_.exchange(true)) return;
        stop();
        {
            std::lock_guard lock(debug_logging_mutex_);
            const auto cfg = config();
            ++debug_logging_epoch_;
            debug_logging_active_state_ = false;
            debug_logging_started_at_ms_ = 0;
            debug_logging_expires_at_ms_ = 0;
            debug_logging_expires_steady_ = Clock::time_point{};
            debug_logging_duration_seconds_ = 0;
            debug_logging_active_.store(false, std::memory_order_release);
            const int rank = logs::log_level_rank(cfg.logging.level);
            effective_log_rank_.store(rank >= 0 ? rank : 1, std::memory_order_release);
            console::set_min_level(cfg.logging.level);
        }
        proxy_probe_stop_.request_stop();
        worker_.request_stop();
        available_.notify_all();
        if (worker_.joinable())
            worker_.join();
        if (token_counter_) {
            token_counter_->stop();
            token_counter_->join();
            // Destroy queued co_spawn operations before io_context leaves scope;
            // thread_pool::stop()+join() leaves unexecuted handlers until ~thread_pool().
            token_counter_.reset();
        }
        if (bg_pool_) {
            bg_pool_->stop();
            bg_pool_->join();
            bg_pool_.reset();
        }
        if (proxy_probe_pool_) {
            proxy_probe_pool_->stop();
            proxy_probe_pool_->join();
            proxy_probe_pool_.reset();
        }
        gateway_->close();
        gateway_->set_log_sink({});
        proxy_pool_.set_log_sink({});
        prices_.stop();
        quotas_.stop();
        // Queued request history reaches the database while logging still works.
        try { store_.flush_requests(); } catch (...) {}
    }
    std::shared_ptr<const ConfigSnapshot> config_snapshot() {
        std::lock_guard lock(config_mutex_);
        return config_snapshot_;
    }
    Config config() {
        return config_snapshot()->cfg;
    }
    Store &store() { return store_; }
    PriceService &prices() { return prices_; }
    QuotaService &quotas() { return quotas_; }
    json::object proxies_status() { return proxy_pool_.snapshot(&store_); }
    struct ManualFullCheckGuard {
        std::atomic<bool> *flag = nullptr;
        explicit ManualFullCheckGuard(std::atomic<bool> *f) : flag(f) {}
        ~ManualFullCheckGuard() {
            if (flag) flag->store(false, std::memory_order_release);
        }
    };
    std::shared_ptr<ManualFullCheckGuard> acquire_manual_full_check(
        std::optional<std::string_view> proxy_id) {
        if (proxy_id && !proxy_id->empty()) return {};
        if (manual_full_check_running_.exchange(true, std::memory_order_acq_rel)) {
            throw Error(429, "proxy_check_in_progress",
                        "A full proxy pool health check is already in progress");
        }
        try {
            return std::make_shared<ManualFullCheckGuard>(&manual_full_check_running_);
        } catch (...) {
            manual_full_check_running_.store(false, std::memory_order_release);
            throw;
        }
    }
    json::object proxies_check(std::optional<std::string_view> proxy_id, std::stop_token token) {
        return proxy_pool_.check_now(proxy_id, &store_, token);
    }
    json::object proxies_check_manual(std::optional<std::string_view> proxy_id, std::stop_token token) {
        auto lease = acquire_manual_full_check(proxy_id);
        return proxy_pool_.check_now(proxy_id, &store_, token);
    }
    std::stop_token probe_stop_token() const { return proxy_probe_stop_.get_token(); }
    void cancel_proxy_probes() { proxy_probe_stop_.request_stop(); }
    void set_proxy_reschedule_callback(std::function<void()> cb) {
        std::lock_guard lock(proxy_reschedule_mutex_);
        proxy_reschedule_callback_ = std::move(cb);
    }
    void notify_proxy_reschedule() {
        std::function<void()> cb;
        {
            std::lock_guard lock(proxy_reschedule_mutex_);
            cb = proxy_reschedule_callback_;
        }
        if (cb) {
            try { cb(); } catch (...) {}
        }
    }
    // An account list with each account's daily quota view and the next reset.
    json::object with_quota(json::object result) {
        if (auto accounts = result.if_contains("accounts"); accounts && accounts->is_array())
            annotate_quota(accounts->as_array(), *quotas_.policy(config_snapshot()->cfg));
        result["quota_resets_at"] = next_quota_reset(unix_seconds());
        return result;
    }
    // Local token counting runs here, off the HTTP thread and outside the
    // generation queue.
    net::thread_pool::executor_type count_executor() { return token_counter_->get_executor(); }
    // Blocking admin/SQLite/disk work runs here instead of stalling io_context(1).
    net::thread_pool::executor_type bg_executor() { return bg_pool_->get_executor(); }
    // Active proxy health probes run on an isolated worker thread so slow/stalled
    // proxies never starve admin HTTP or ACP background RPCs.
    net::thread_pool::executor_type proxy_probe_executor() { return proxy_probe_pool_->get_executor(); }
    // Readiness cache (2s TTL + instant invalidation on any config or state.sqlite3 mutation).
    std::optional<bool> cached_ready() {
        const auto cfg_epoch = config_epoch_.load(std::memory_order_acquire);
        const auto store_ver = store_.state_version();
        std::lock_guard lock(ready_cache_mutex_);
        if (ready_cache_.valid && ready_cache_.config_epoch == cfg_epoch &&
            ready_cache_.store_version == store_ver &&
            Clock::now() - ready_cache_.computed_at < 2s)
            return ready_cache_.ready;
        return std::nullopt;
    }
    bool compute_and_cache_ready() {
        const auto cfg_epoch = config_epoch_.load(std::memory_order_acquire);
        const auto store_ver = store_.state_version();
        const auto snap = config_snapshot();
        const auto &cfg = snap->cfg;
        const auto runtime = doctor(cfg, Config::default_directory(), store_.stored_backends());
        const bool ready = compute_ready(cfg, runtime);
        if (config_epoch_.load(std::memory_order_acquire) == cfg_epoch &&
            store_.state_version() == store_ver) {
            std::lock_guard lock(ready_cache_mutex_);
            ready_cache_ = {true, ready, cfg_epoch, store_ver, Clock::now()};
        }
        return ready;
    }
    // Diagnostic counters per browser backend; they never fail the work.
    void count_event(std::string_view backend, std::string_view event) {
        try { store_.record_backend_event(backend, event); } catch (...) {}
    }
    // The events an error code itself proves.
    void count_error(std::string_view backend, std::string_view code) {
        if (code == "permission_denied") count_event(backend, "permission_denied");
        else if (code == "session_expired") count_event(backend, "login_redirect");
        else if (code == "terms_required") count_event(backend, "terms_required");
    }
    void count_cooldown(std::string_view backend, std::string_view kind) {
        if (kind == "auth") count_event(backend, "auth_cooldown");
        else if (kind == "permission_temporary") count_event(backend, "permission_cooldown");
        else if (kind == "login_expired") count_event(backend, "login_expired");
    }
    void usage_failure(std::string_view id) {
        usage_healthy_ = false;
        log({{"event", "request_history_error"}, {"request_id", id}, {"code", "request_history_write_failed"}});
    }
    std::optional<std::string> authenticate_generation(std::string_view token) {
        if (auto principal = config_snapshot()->authenticate(token)) return principal;
        return store_.authenticate_managed(token);
    }
    logs::Journal& journal() { return journal_; }
    bool debug_logging_active() const {
        return debug_logging_active_.load(std::memory_order_acquire);
    }
    void sync_logging_runtime(const Config &cfg) {
        {
            std::lock_guard lock(debug_logging_mutex_);
            const std::string_view effective_level =
                debug_logging_active_state_ ? std::string_view("debug")
                                            : std::string_view(cfg.logging.level);
            const int rank = logs::log_level_rank(effective_level);
            effective_log_rank_.store(rank >= 0 ? rank : 1, std::memory_order_release);
            console::set_min_level(effective_level);
        }
        journal_.reconfigure(static_cast<std::uint64_t>(cfg.logging.rotate_mb) * 1024ull * 1024ull,
                             cfg.logging.keep_files, cfg.logging.mirror_to_service_log);
    }
    json::object debug_logging_snapshot(const Config &cfg) const {
        std::lock_guard lock(debug_logging_mutex_);
        return build_debug_logging_snapshot_locked(cfg, unix_millis());
    }
    std::pair<bool, std::uint64_t> debug_logging_status_summary() const {
        std::lock_guard lock(debug_logging_mutex_);
        if (!debug_logging_active_state_) return {false, 0};
        const auto rem_ms =
            debug_logging_expires_steady_ > Clock::now()
                ? std::chrono::duration_cast<std::chrono::milliseconds>(
                      debug_logging_expires_steady_ - Clock::now())
                      .count()
                : 0;
        const std::uint64_t rem_sec =
            rem_ms > 0 ? static_cast<std::uint64_t>((rem_ms + 999) / 1000) : 0;
        return {true, rem_sec};
    }
    void set_debug_logging_callbacks(
        std::function<void(std::uint64_t, std::int64_t)> arm_cb,
        std::function<void(std::uint64_t)> cancel_cb) {
        std::lock_guard lock(debug_logging_scheduler_mutex_);
        debug_logging_arm_cb_ = std::move(arm_cb);
        debug_logging_cancel_cb_ = std::move(cancel_cb);
    }
    void on_debug_logging_expired(std::uint64_t epoch) {
        if (stopping_.load() || shut_down_.load()) return;
        std::lock_guard transition_lock(debug_logging_transition_mutex_);
        json::object snapshot;
        {
            std::lock_guard lock(debug_logging_mutex_);
            if (epoch != debug_logging_epoch_ || !debug_logging_active_state_) return;
            const auto cfg = config();
            ++debug_logging_epoch_;
            debug_logging_active_state_ = false;
            debug_logging_started_at_ms_ = 0;
            debug_logging_expires_at_ms_ = 0;
            debug_logging_expires_steady_ = Clock::time_point{};
            debug_logging_duration_seconds_ = 0;
            debug_logging_active_.store(false, std::memory_order_release);
            enqueue_log({{"event", "debug_logging_changed"},
                         {"level", "info"},
                         {"active", false},
                         {"reason", "expired"}});
            const int rank = logs::log_level_rank(cfg.logging.level);
            effective_log_rank_.store(rank >= 0 ? rank : 1, std::memory_order_release);
            console::set_min_level(cfg.logging.level);
            snapshot = build_debug_logging_snapshot_locked(cfg, unix_millis());
        }
        json::object event_data = snapshot;
        event_data["reason"] = "expired";
        emit_event("diagnostics.debug_logging.changed", std::move(event_data));
    }
    bool log_backlogged() const { return pending_logs_.load() >= 256; }
    void log(json::object record) {
        const auto rec_level = logs::infer_log_level(record);
        if (logs::log_level_rank(rec_level) < effective_log_rank_.load(std::memory_order_relaxed))
            return;
        enqueue_log(std::move(record));
    }
    void enqueue_log(json::object record) {
        // Keep fsync and stderr backpressure off the single HTTP reactor.
        // Admission pauses on backlog; all already admitted work keeps its logs.
        // Records queued while the writer is busy share one open and one flush.
        pending_logs_.fetch_add(1);
        bool idle = false;
        {
            std::lock_guard lock(log_queue_mutex_);
            idle = log_queue_.empty();
            log_queue_.push_back(std::move(record));
        }
        if (idle) net::post(log_writer_, [this] { drain_logs(); });
    }
    void drain_logs() {
        std::vector<json::object> batch;
        {
            std::lock_guard lock(log_queue_mutex_);
            batch.swap(log_queue_);
        }
        const auto count = static_cast<unsigned>(batch.size());
        if (!count) return;
        try { journal_.append(std::move(batch)); }
        catch (...) { logging_healthy_ = false; }
        pending_logs_.fetch_sub(count);
    }
    void forget_operation(const std::string& id) {
        std::lock_guard lock(operations_mutex_);
        operations_.erase(id);
    }
    void set_event_sink(std::function<void(std::string, json::object)> sink) {
        std::lock_guard lock(event_sink_mutex_);
        event_sink_ = std::move(sink);
    }
    void emit_event(std::string topic, json::object data) {
        std::function<void(std::string, json::object)> sink;
        {
            std::lock_guard lock(event_sink_mutex_);
            sink = event_sink_;
        }
        if (sink) {
            try { sink(std::move(topic), std::move(data)); } catch (...) {}
        }
    }
    void set_stop_callback(std::function<void()> cb) {
        std::function<void()> fire_now;
        {
            std::lock_guard lock(stop_callback_mutex_);
            if (stopping_ && cb) {
                fire_now = std::move(cb);
                stop_callback_ = {};
            } else {
                stop_callback_ = std::move(cb);
            }
        }
        if (fire_now) {
            try { fire_now(); } catch (...) {}
        }
    }
    bool stopping() const { return stopping_; }
    void stop() {
        stopping_ = true;
        shutdown_.request_stop();
        proxy_probe_stop_.request_stop();
        std::function<void()> on_stop;
        {
            std::lock_guard lock(stop_callback_mutex_);
            on_stop = std::move(stop_callback_);
            stop_callback_ = {};
        }
        if (on_stop) {
            try { on_stop(); } catch (...) {}
        }
        emit_event("service.state", {{"stopping", true}});
        std::shared_ptr<EventPipe> active_pipe;
        std::optional<ActiveTaskState> active_state;
        std::deque<Task> pending;
        {
            std::lock_guard lock(queue_mutex_);
            active_pipe = std::move(active_);
            active_state = std::move(active_state_);
            active_state_.reset();
            pending = std::move(queue_);
            queue_.clear();
        }
        if (active_pipe) {
            try { active_pipe->cancel(); } catch (...) {}
        }
        if (active_state && active_state->cancel) {
            try { active_state->cancel(); } catch (...) {}
        }
        for (auto &task : pending) {
            if (task.cancel) {
                try { task.cancel(); } catch (...) {}
            }
        }
        available_.notify_all();
        journal_.notify_waiters();
    }
    json::object queue_snapshot() {
        const auto now = Clock::now();
        auto ms_since = [&](Clock::time_point t) -> std::int64_t {
            return std::max<std::int64_t>(
                0, std::chrono::duration_cast<std::chrono::milliseconds>(now - t).count());
        };
        std::lock_guard lock(queue_mutex_);
        json::value active_val(nullptr);
        if (active_state_ && active_state_->meta.kind != "recycle") {
            const auto &a = *active_state_;
            const auto queued_ms = std::max<std::int64_t>(
                0, std::chrono::duration_cast<std::chrono::milliseconds>(a.started - a.meta.queued)
                       .count());
            const auto elapsed_ms = ms_since(a.started);
            double tps = 0.0;
            if (a.produced_tokens > 0 && elapsed_ms > 0) {
                const auto gen_ms = a.first_token_ms ? std::max<std::int64_t>(1, elapsed_ms - *a.first_token_ms) : elapsed_ms;
                tps = static_cast<double>(a.produced_tokens) * 1000.0 / static_cast<double>(gen_ms);
            }
            active_val = json::object{
                {"request_id", a.meta.request_id},
                {"kind", a.meta.kind},
                {"endpoint", a.meta.endpoint},
                {"model", a.meta.model},
                {"stream", a.meta.stream},
                {"account_id", a.account_id},
                {"backend", a.backend},
                {"attempt", a.attempt},
                {"round", a.round},
                {"queued_ms", queued_ms},
                {"elapsed_ms", elapsed_ms},
                {"first_token_ms", a.first_token_ms ? json::value(*a.first_token_ms) : json::value(nullptr)},
                {"produced_tokens", a.produced_tokens},
                {"tokens_per_second", tps},
                {"produced_bytes", a.produced_bytes}};
        }
        json::array queued_arr;
        for (const auto &task : queue_) {
            if (task.meta.kind == "recycle") continue;
            queued_arr.push_back(json::object{
                {"request_id", task.meta.request_id},
                {"kind", task.meta.kind},
                {"endpoint", task.meta.endpoint},
                {"model", task.meta.model},
                {"stream", task.meta.stream},
                {"wait_ms", ms_since(task.meta.queued)}});
        }
        return json::object{{"active", std::move(active_val)}, {"queued", std::move(queued_arr)}};
    }
    json::object cancel_request(std::string_view request_id) {
        std::function<void()> cancel_fn;
        std::string state = "not_found";
        {
            std::lock_guard lock(queue_mutex_);
            if (active_state_ && active_state_->meta.request_id == request_id) {
                cancel_fn = active_state_->cancel;
                state = "active";
            } else {
                for (auto it = queue_.begin(); it != queue_.end(); ++it) {
                    if (it->meta.request_id == request_id) {
                        cancel_fn = it->cancel_one ? std::move(it->cancel_one) : std::move(it->cancel);
                        queue_.erase(it);
                        state = "queued";
                        break;
                    }
                }
            }
        }
        if (cancel_fn) {
            try { cancel_fn(); } catch (...) {}
            emit_event("request.live", {{"phase", "cancelled"}, {"request_id", request_id}, {"state", state}});
            return {{"cancelled", true}, {"state", state}};
        }
        return {{"cancelled", false}, {"state", "not_found"}};
    }
    json::object drain_queue(bool include_active) {
        std::vector<std::function<void()>> to_cancel;
        std::function<void()> active_cancel;
        {
            std::lock_guard lock(queue_mutex_);
            for (auto it = queue_.begin(); it != queue_.end();) {
                if (it->meta.kind == "recycle") {
                    ++it;
                    continue;
                }
                to_cancel.push_back(it->cancel_one ? std::move(it->cancel_one) : std::move(it->cancel));
                it = queue_.erase(it);
            }
            if (include_active && active_state_ && active_state_->meta.kind != "recycle" &&
                active_state_->cancel) {
                active_cancel = active_state_->cancel;
            }
        }
        for (auto &fn : to_cancel) {
            try { fn(); } catch (...) {}
        }
        bool cancelled_active = false;
        if (active_cancel) {
            try { active_cancel(); } catch (...) {}
            cancelled_active = true;
        }
        return {{"cancelled_queued", to_cancel.size()}, {"cancelled_active", cancelled_active}};
    }
    json::object recycle_browser(bool force) {
        auto done = std::make_shared<std::promise<bool>>();
        auto future = done->get_future();
        std::function<void()> active_cancel;
        {
            std::lock_guard lock(queue_mutex_);
            if (stopping_) return {{"recycled", false}, {"busy", false}};
            const bool busy = active_state_.has_value() && active_state_->meta.kind != "recycle";
            if (busy && !force) return {{"recycled", false}, {"busy", true}};
            if (busy && force && active_state_->cancel) active_cancel = active_state_->cancel;
            queue_.push_front(Task{
                TaskMeta{"recycle-" + random_hex(6), "recycle", "", "", false, Clock::now()},
                [this, force, done] {
                    bool recycled = false;
                    try {
                        if (force) {
                            gateway_->close();
                            recycled = true;
                        } else {
                            recycled = gateway_->release_idle();
                        }
                        if (recycled) log({{"event", "browser_recycled"}, {"force", force}});
                    } catch (...) {
                    }
                    try { done->set_value(recycled); } catch (...) {}
                },
                [done] {
                    try { done->set_value(false); } catch (...) {}
                },
                [done] {
                    try { done->set_value(false); } catch (...) {}
                }});
            available_.notify_one();
        }
        if (active_cancel) {
            try { active_cancel(); } catch (...) {}
        }
        if (future.wait_for(15s) != std::future_status::ready)
            return {{"recycled", false}, {"busy", true}};
        return {{"recycled", future.get()}, {"busy", false}};
    }
    bool enqueue(const std::shared_ptr<Work> &work) {
        auto cfg = config();
        std::lock_guard lock(queue_mutex_);
        if (stopping_ || queue_.size() >= cfg.limits.queue_size)
            return false;
        auto weak = std::weak_ptr<Work>(work);
        TaskMeta meta{work->usage->id(), "generation", work->endpoint, work->model, work->stream,
                      work->queued};
        queue_.push_back(Task{
            meta,
            [this, weak] {
                if (auto pending = weak.lock())
                    generate(pending);
            },
            [this, weak] {
                auto work = weak.lock();
                if (!work)
                    return;
                work->pipe->cancel();
                work->pipe->finish(Error(503, "stopping", "Service is stopping"));
                try { work->usage->producer_done("stopping"); }
                catch (const std::exception &) { usage_failure(work->usage->id()); }
            },
            [this, weak] {
                auto work = weak.lock();
                if (!work)
                    return;
                work->pipe->cancel();
                work->pipe->finish(Error(499, "cancelled", "Request cancelled"));
                try { work->usage->producer_done("cancelled"); }
                catch (const std::exception &) { usage_failure(work->usage->id()); }
            }});
        available_.notify_one();
        emit_event("request.live", {{"phase", "queued"},
                                    {"request_id", meta.request_id},
                                    {"endpoint", meta.endpoint},
                                    {"model", meta.model},
                                    {"stream", meta.stream}});
        return true;
    }
    json::object model_catalog() {
        auto saved = store_.model_catalog();
        auto out = std::move(saved.models);
        const bool persisted = !out.empty();
        if (out.empty()) {
            auto cfg = config();
            for (auto &item : cfg.configured_models) {
                if (item.is_string())
                    out.push_back(json::object{{"name", "models/" + std::string(item.as_string())},
                                               {"source", "configured"}});
                else if (item.is_object()) {
                    auto o = item.as_object();
                    o["source"] = "configured";
                    out.push_back(std::move(o));
                }
            }
        }
        const auto source = persisted ? "saved" : out.empty() ? "none" : "configured";
        return {{"models", std::move(out)}, {"source", source},
                {"account_id", saved.account_id.empty() ? json::value(nullptr) : json::value(saved.account_id)},
                {"saved_at", saved.saved_at ? json::value(saved.saved_at) : json::value(nullptr)}};
    }
    json::object control(const json::object &command) {
        auto action = string_or(command, "command");
        if (action == "status") {
            // Every backend the accounts need must be installed.
            const auto snap = config_snapshot();
            const auto runtime = doctor(snap->cfg, Config::default_directory(), store_.stored_backends());
            return status_with_runtime(snap->cfg, runtime);
        }
        if (action == "stop") {
            stop();
            return {{"status", "stopping"}};
        }
        if (action == "operation.status") {
            std::lock_guard lock(operations_mutex_);
            auto it = operations_.find(string_or(command, "id"));
            if (it == operations_.end())
                throw Error(404, "operation_missing", "Unknown or expired operation");
            return it->second.result;
        }
        if (action == "config.reload") {
            {
                std::lock_guard update_lock(config_update_mutex_);
                auto previous = config();
                auto next = Config::load(previous.config_file);
                if (restart_required(previous, next))
                    throw Error(
                        409, "restart_required",
                        "Browser, listener, storage and transport-limit changes require a restart");
                const auto tool_limit = next.limits.tool_registry_size;
                auto next_snap = std::make_shared<const ConfigSnapshot>(std::move(next));
                {
                    std::lock_guard lock(config_mutex_);
                    config_snapshot_ = next_snap;
                    pending_config_.reset();
                }
                store_.set_tool_registry_size(tool_limit);
                proxy_pool_.reconfigure(next_snap->cfg);
                sync_logging_runtime(next_snap->cfg);
                config_epoch_.fetch_add(1, std::memory_order_release);
            }
            notify_proxy_reschedule();
            emit_event("config.changed", {{"action", "reload"}, {"restart_required", false}});
            return {{"status", "reloaded"}};
        }
        if (action == "config.patch") {
            bool restart = false;
            {
                std::lock_guard update_lock(config_update_mutex_);
                auto value = command.if_contains("patch");
                if (!value || !value->is_object())
                    throw Error(400, "invalid_config", "patch must be an object");
                const auto &patch_obj = value->as_object();
                if (bool_or(command, "remote", false)) {
                    if (const auto *ahe = patch_obj.if_contains("admin_http_enabled");
                        ahe && ahe->is_bool() && !ahe->as_bool() &&
                        !bool_or(command, "confirm_remote_lockout", false)) {
                        throw Error(
                            409, "remote_admin_lockout",
                            "Disabling admin_http_enabled over HTTP or remote WSS requires confirm_remote_lockout: true");
                    }
                }
                const auto previous = config();
                const auto next = (pending_config_ ? *pending_config_ : previous).patched(patch_obj);
                restart = restart_required(previous, next);
                next.save();
                if (!restart) {
                    auto next_snap = std::make_shared<const ConfigSnapshot>(next);
                    {
                        std::lock_guard lock(config_mutex_);
                        config_snapshot_ = std::move(next_snap);
                        pending_config_.reset();
                    }
                    store_.set_tool_registry_size(next.limits.tool_registry_size);
                    proxy_pool_.reconfigure(next);
                    sync_logging_runtime(next);
                    config_epoch_.fetch_add(1, std::memory_order_release);
                } else {
                    pending_config_ = next;
                }
            }
            if (!restart) notify_proxy_reschedule();
            log({{"event", "config_saved"}, {"restart_required", restart}});
            emit_event("config.changed",
                       {{"action", "patch"}, {"applied", !restart}, {"restart_required", restart}});
            return {{"saved", true}, {"applied", !restart}, {"restart_required", restart}};
        }
        if (action == "admin.password") {
            // Applies immediately even while restart-only changes are pending:
            // the new password goes into both the running configuration and the
            // saved file, without applying anything else that awaits a restart.
            {
                std::lock_guard update_lock(config_update_mutex_);
                const auto password = string_or(command, "password");
                auto running = config();
                validate_admin_password(password, running.admin_key);
                running.admin_key = password;
                if (pending_config_) {
                    auto pending = *pending_config_;
                    pending.admin_key = password;
                    pending.save();
                    pending_config_ = std::move(pending);
                } else {
                    running.save();
                }
                auto next_snap = std::make_shared<const ConfigSnapshot>(std::move(running));
                {
                    std::lock_guard lock(config_mutex_);
                    config_snapshot_ = std::move(next_snap);
                }
                config_epoch_.fetch_add(1, std::memory_order_release);
            }
            log({{"event", "admin_password_changed"}});
            emit_event("config.changed", {{"action", "admin_password"}});
            return {{"changed", true}};
        }
        if (action == "config.validate_patch") {
            std::lock_guard update_lock(config_update_mutex_);
            auto current = config();
            auto patch = command.if_contains("patch");
            if (!patch || !patch->is_object()) throw Error(400, "invalid_config", "patch must be an object");
            auto next = (pending_config_ ? *pending_config_ : current).patched(patch->as_object());
            return {{"valid", true}, {"restart_required", restart_required(current, next)}};
        }
        if (action == "config.show") {
            std::lock_guard update_lock(config_update_mutex_);
            auto current = config();
            auto result = manage(store_, current, command, &proxy_pool_);
            result["restart_required"] = pending_config_.has_value();
            if (pending_config_) {
                auto pending = *pending_config_;
                result["saved_config"] = manage(store_, pending, command, &proxy_pool_).at("config");
            }
            return result;
        }
        if (action == "rotation.status") return with_quota(store_.rotation_status(config()));
        if (action == "browser.diagnostics") return gateway_->diagnostics();
        if (action == "proxy_pool.summary") return proxy_pool_.summary_json();
        if (action == "runtime.summary") {
            // Sanitized runtime inventory for management clients (no filesystem paths).
            const auto cfg = config();
            const auto program_dir = Config::default_directory();
            const auto doc = doctor(cfg, program_dir, store_.stored_backends());
            const auto model = fpgen_model_pin();
            const bool model_embedded = fpgen_model_embedded(model);
            const std::string model_state =
                model_embedded ? std::string("installed")
                               : fpgen_model_state(fpgen_model_directory(cfg.data_dir, model), model);
            json::object fpgen{{"tag", model.tag},
                               {"source", model_embedded ? "embedded" : "setup"},
                               {"state", model_state}};

            const auto executable = camoufox_executable(cfg, program_dir);
            const auto selection = camoufox_selection(cfg.data_dir);
            std::optional<CamoufoxPin> pin;
            try {
                pin = camoufox_pin();
            } catch (const std::exception &) {
            }
            std::string camoufox_st;
            bool camoufox_setup_needed = false;
            if (executable.source == "bundle") {
                camoufox_st = "installed";
                camoufox_setup_needed = false;
            } else if (executable.source == "browser_executable") {
                std::error_code ec;
                camoufox_st = (!executable.path.empty() && fs::is_regular_file(executable.path, ec))
                                  ? "installed"
                                  : "missing";
                camoufox_setup_needed = false;
            } else if (!pin) {
                camoufox_st = "unpinned";
                camoufox_setup_needed = false;
            } else {
                const auto pinned_dir = camoufox_directory(cfg.data_dir, *pin);
                camoufox_st = camoufox_state(pinned_dir, *pin);
                camoufox_setup_needed = executable.source.empty() ||
                                        selection.current != path_utf8(pinned_dir.filename()) ||
                                        camoufox_st != "installed";
            }
            json::object camoufox{{"source", executable.source},
                                  {"pinned", pin ? json::value(pin->version) : json::value(nullptr)},
                                  {"state", camoufox_st},
                                  {"setup_needed", camoufox_setup_needed}};

            const bool sm_available = spidermonkey_available();
            const std::string sm_state =
                !sm_available ? "unavailable" : (model_state == "installed" ? "ready" : model_state);
            json::object spidermonkey{{"available", sm_available},
                                      {"state", sm_state},
                                      {"setup_needed", sm_available && model_state != "installed"}};

            json::array needed;
            if (const auto *arr = doc.if_contains("backends_needed"); arr && arr->is_array()) {
                for (const auto &item : arr->as_array()) {
                    if (item.is_string()) needed.emplace_back(item.as_string());
                }
            }
            return {{"build_mode", string_or(doc, "build_mode", std::string(build_mode()))},
                    {"browser_configured", bool_or(doc, "browser_configured")},
                    {"browser_exists", bool_or(doc, "browser_exists")},
                    {"backends_needed", std::move(needed)},
                    {"fpgen_model", std::move(fpgen)},
                    {"camoufox", std::move(camoufox)},
                    {"spidermonkey", std::move(spidermonkey)}};
        }
        if (action == "rotation.next") return {{"preferred_account_id", store_.rotate_account(config().cooldown.enabled)},
            {"browser_prepared", false}};
        if (action == "rotation.clear") {
            store_.clear_cooldown(string_or(command, "id"), string_or(command, "model"));
            return {{"ok", true}};
        }
        if (action == "stats.reset") { store_.reset_stats(); return {{"ok", true}}; }
        if (action == "models.list" || action == "accounts.probe")
            return maintenance(command);
        if (action == "diagnostics.debug_logging") return handle_debug_logging(command);
        if (action == "diagnostics.report") return diagnostics_report();
        // HTTP may reach only the explicitly allowlisted management routes,
        // behind the separate admin credential. IPC remains owner-only.
        auto cfg = config();
        auto result = manage(store_, cfg, command, &proxy_pool_);
        if (action == "accounts.import")
            discover_models_after_import(result.at("accounts").as_array());
        return result;
    }
    json::object diagnostics_report() {
        const auto snap = config_snapshot();
        const auto &cfg = snap->cfg;
        DiagnosticsSources sources;
        sources.runtime = doctor(cfg, Config::default_directory(), store_.stored_backends());
        sources.status = status_with_runtime(cfg, sources.runtime);
        try { sources.browser = gateway_->diagnostics(); }
        catch (...) { sources.browser = {{"status", "unavailable"}}; }
        sources.config = cfg;
        sources.accounts = store_.account_status(cfg);
        sources.events = store_.backend_events();
        auto excerpt = recent_journal_records(journal_);
        sources.journal = std::move(excerpt.failures);
        sources.timeline = std::move(excerpt.timeline);
        sources.logs = log_sources(cfg.data_dir);
        sources.proxy_pool = proxy_pool_.summary_json();
        sources.debug_logging = debug_logging_snapshot(cfg);
        sources.platform = runtime_platform();
        return safe_report(sources);
    }
    // Model reads stay local, so an imported account without a saved catalog
    // gets one background discovery. Best effort: the import already succeeded.
    void discover_models_after_import(const json::array &accounts) {
        try {
            for (const auto &item : accounts) {
                const auto id = string_or(item.as_object(), "id");
                if (id.empty() || bool_or(item.as_object(), "disabled") || store_.has_model_catalog(id))
                    continue;
                auto operation = maintenance({{"command", "models.list"}, {"id", id}});
                log({{"event", "model_discovery_scheduled"}, {"account_id", id},
                     {"operation_id", operation.at("operation_id")}});
                return;
            }
        } catch (const std::exception &error) {
            log({{"event", "model_discovery_not_scheduled"}, {"reason", error.what()}});
        }
    }

    std::shared_ptr<CookieImportJob> enqueue_cookie_import(json::object input,
                                                         std::string principal, bool admin = false,
                                                         bool local_owner = false,
                                                         CookieImportJob::DoneCallback on_done = {}) {
        auto cfg = config();
        if (!local_owner &&
            (admin ? cfg.authenticate_admin(cfg.admin_key) : cfg.authenticate_cookie_import(cfg.cookie_import_key)) != principal)
            throw Error(401, "cookie_import_authentication", "A valid Cookie import key is required");
        auto job = std::make_shared<CookieImportJob>(std::move(cfg), std::move(input), std::move(principal), std::move(on_done));
        job->admin = admin;
        std::lock_guard lock(queue_mutex_);
        if (stopping_ || queue_.size() >= job->config.limits.queue_size)
            throw Error(429, "queue_full", "Work queue is full");
        TaskMeta meta{job->request_id, "cookie_import", "", "", false, job->queued};
        queue_.push_back(Task{
            meta,
            [this, job, local_owner] {
            job->started_at = Clock::now();
            job->started.store(true, std::memory_order_release);
            std::stop_callback shutdown(shutdown_.get_token(), [&] { job->cancellation.request_stop(); });
            try {
                check_cancel(job->cancellation.get_token());
                if (job->started_at - job->queued > std::chrono::seconds(job->config.limits.queue_seconds))
                    throw Error(504, "queue_timeout", "Cookie import queue wait exceeded limit");
                gateway_->reconfigure(config());
                // Stop scanning early enough to save verified accounts and
                // answer before the HTTP handler's timeout discards them.
                const auto scan_deadline = job->started_at +
                    std::chrono::seconds(job->config.cookie_import_timeout_seconds) - cookie_import_commit_margin;
                const std::string backend(gateway_->backend_for(Account{}));
                auto verified = probe_cookie_import(job->input, job->config.cookie_import_max_accounts,
                                                    *gateway_, job->cancellation.get_token(), scan_deadline,
                                                    [&](std::string_view event) { count_event(backend, event); });
                check_cancel(job->cancellation.get_token());
                json::array accounts;
                {
                    // Rotation cannot authorize a queued upload with a revoked
                    // import key, including the final credentials transaction.
                    // Hold config_update_mutex_ (never config_mutex_) across SQLite
                    // writes so readers of Service::config() are never blocked.
                    std::lock_guard update_lock(config_update_mutex_);
                    const auto live = config();
                    if (!local_owner) {
                        if ((job->admin ? live.admin_key : live.cookie_import_key).empty())
                            throw Error(403, "cookie_import_disabled", "Cookie import was disabled before verification completed");
                        if ((job->admin ? live.authenticate_admin(job->config.admin_key)
                                       : live.authenticate_cookie_import(job->config.cookie_import_key)) != job->principal)
                            throw Error(401, "cookie_import_authentication", "Cookie import key changed; submit again");
                    }
                    check_cancel(job->cancellation.get_token());
                    accounts = store_.merge_verified_accounts(verified.accounts);
                    // New accounts keep the backend they were verified with.
                    adopt_backends(store_, job->config);
                }
                try { gateway_->close(); } catch (...) {}
                log(json::object{{"event", "cookie_import"},
                    {"request_id", job->request_id}, {"imported_count", accounts.size()},
                    {"elapsed_ms", std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now()-job->queued).count()}});
                const auto count = accounts.size();
                discover_models_after_import(accounts);
                json::object res{{"imported_count", count}, {"accounts", std::move(accounts)},
                                 {"verification", "browser_identity_only"}, {"generation_verified", false},
                                 {"details", std::move(verified.details)}};
                job->resolve(std::move(res));
            } catch (const Error &error) {
                try { gateway_->close(); } catch (...) {}
                log(json::object{{"event", "cookie_import_failed"},
                    {"request_id", job->request_id}, {"reason", error.code}, {"status", error.status},
                    {"elapsed_ms", std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now()-job->queued).count()}});
                job->reject(error);
            } catch (...) {
                try { gateway_->close(); } catch (...) {}
                Error err(500, "cookie_import_failed", "Cookie import failed internally");
                job->reject(err);
            }
        }, [job] {
            job->cancellation.request_stop();
            Error err(503, "stopping", "Service stopped");
            job->reject(err);
        }, [job] {
            job->cancellation.request_stop();
            Error err(499, "cancelled", "Request cancelled");
            job->reject(err);
        }});
        available_.notify_one();
        return job;
    }

  private:
    struct Operation {
        json::object result;
        Clock::time_point created;
    };
    struct ReadyCache {
        bool valid = false;
        bool ready = false;
        std::uint64_t config_epoch = 0;
        std::uint64_t store_version = 0;
        Clock::time_point computed_at{};
    };
    bool compute_ready(const Config &cfg, const json::object &runtime) {
        bool browser_exists = bool_or(runtime, "browser_exists");
        // Injected test backends supply only a regular-file placeholder for /ready.
        if (!browser_exists && custom_backend_ && !cfg.browser_executable.empty()) {
            std::error_code ec;
            browser_exists = fs::is_regular_file(cfg.browser_executable, ec);
        }
        return (!cfg.api_key.empty() || !store_.managed_keys().empty()) &&
               store_.choose("readiness", {}, false, nullptr, cfg.cooldown).has_value() &&
               browser_exists;
    }
    json::object build_debug_logging_snapshot_locked(const Config &cfg, std::int64_t now_ms) const {
        if (!debug_logging_active_state_) {
            return json::object{
                {"active", false},
                {"started_at_ms", static_cast<std::int64_t>(0)},
                {"expires_at_ms", static_cast<std::int64_t>(0)},
                {"duration_seconds", static_cast<std::uint64_t>(0)},
                {"remaining_seconds", static_cast<std::uint64_t>(0)},
                {"effective_level", cfg.logging.level},
                {"configured_level", cfg.logging.level},
                {"effective_http_audit", cfg.logging.http_audit},
                {"configured_http_audit", cfg.logging.http_audit},
            };
        }
        const auto now_steady = Clock::now();
        const std::int64_t rem_ms =
            debug_logging_expires_steady_ > now_steady
                ? std::chrono::duration_cast<std::chrono::milliseconds>(
                      debug_logging_expires_steady_ - now_steady)
                      .count()
                : 0;
        const std::uint64_t rem_sec =
            rem_ms > 0 ? static_cast<std::uint64_t>((rem_ms + 999) / 1000) : 0;
        (void)now_ms;
        return json::object{
            {"active", true},
            {"started_at_ms", debug_logging_started_at_ms_},
            {"expires_at_ms", debug_logging_expires_at_ms_},
            {"duration_seconds", static_cast<std::uint64_t>(debug_logging_duration_seconds_)},
            {"remaining_seconds", rem_sec},
            {"effective_level", "debug"},
            {"configured_level", cfg.logging.level},
            {"effective_http_audit", "all"},
            {"configured_http_audit", cfg.logging.http_audit},
        };
    }
    json::object handle_debug_logging(const json::object &command) {
        for (const auto &entry : command) {
            const auto key = entry.key();
            if (key != "command" && key != "enabled" && key != "duration_minutes" &&
                key != "duration_seconds") {
                throw Error(400, "invalid_request",
                            "Unknown field in diagnostics.debug_logging request");
            }
        }
        const auto *enabled_val = command.if_contains("enabled");
        const auto *mins_val = command.if_contains("duration_minutes");
        const auto *secs_val = command.if_contains("duration_seconds");
        const bool has_mins = mins_val != nullptr;
        const bool has_secs = secs_val != nullptr;

        if (!enabled_val) {
            if (has_mins || has_secs)
                throw Error(400, "invalid_request",
                            "enabled boolean is required when specifying duration");
            return debug_logging_snapshot(config());
        }
        if (!enabled_val->is_bool())
            throw Error(400, "invalid_request", "enabled must be a boolean");
        const bool enable = enabled_val->as_bool();

        if (enable) {
            if (has_mins && has_secs)
                throw Error(400, "invalid_request",
                            "Specify either duration_minutes or duration_seconds, not both");
            unsigned duration_seconds = 600;
            if (has_mins) {
                duration_seconds = parse_strict_unsigned(*mins_val, 1, 60, "duration_minutes") * 60u;
            } else if (has_secs) {
                duration_seconds = parse_strict_unsigned(*secs_val, 60, 3600, "duration_seconds");
            }
            std::lock_guard transition_lock(debug_logging_transition_mutex_);
            std::function<void(std::uint64_t, std::int64_t)> arm_cb;
            {
                std::lock_guard lock(debug_logging_scheduler_mutex_);
                arm_cb = debug_logging_arm_cb_;
            }
            if (!arm_cb)
                throw Error(503, "service_unavailable",
                            "Debug logging timer scheduler is not ready");
            const std::int64_t override_ms =
                debug_logging_test_timeout_ms.load(std::memory_order_acquire);
            const std::int64_t wait_ms =
                override_ms > 0 ? override_ms : static_cast<std::int64_t>(duration_seconds) * 1000;
            json::object snapshot;
            {
                std::lock_guard lock(debug_logging_mutex_);
                const auto cfg = config();
                const bool prev_active = debug_logging_active_state_;
                const auto prev_started = debug_logging_started_at_ms_;
                const auto prev_expires = debug_logging_expires_at_ms_;
                const auto prev_steady = debug_logging_expires_steady_;
                const auto prev_duration = debug_logging_duration_seconds_;
                const auto prev_epoch = debug_logging_epoch_;
                const auto epoch = ++debug_logging_epoch_;
                const std::int64_t now_ms = unix_millis();
                debug_logging_active_state_ = true;
                debug_logging_started_at_ms_ = now_ms;
                debug_logging_expires_at_ms_ =
                    now_ms + static_cast<std::int64_t>(duration_seconds) * 1000;
                debug_logging_expires_steady_ =
                    Clock::now() + std::chrono::seconds(duration_seconds);
                debug_logging_duration_seconds_ = duration_seconds;
                try {
                    arm_cb(epoch, wait_ms);
                } catch (...) {
                    debug_logging_epoch_ = prev_epoch;
                    debug_logging_active_state_ = prev_active;
                    debug_logging_started_at_ms_ = prev_started;
                    debug_logging_expires_at_ms_ = prev_expires;
                    debug_logging_expires_steady_ = prev_steady;
                    debug_logging_duration_seconds_ = prev_duration;
                    throw Error(503, "service_unavailable",
                                "Failed to arm debug logging timer");
                }
                debug_logging_active_.store(true, std::memory_order_release);
                effective_log_rank_.store(0, std::memory_order_release);
                console::set_min_level("debug");
                snapshot = build_debug_logging_snapshot_locked(cfg, now_ms);
                enqueue_log({{"event", "debug_logging_changed"},
                             {"level", "info"},
                             {"active", true},
                             {"duration_seconds", duration_seconds},
                             {"reason", "manual"}});
            }
            json::object event_data = snapshot;
            event_data["reason"] = "manual";
            emit_event("diagnostics.debug_logging.changed", std::move(event_data));
            return snapshot;
        }

        if (has_mins || has_secs)
            throw Error(400, "invalid_request",
                        "duration_minutes and duration_seconds are not allowed when enabled is false");
        std::lock_guard transition_lock(debug_logging_transition_mutex_);
        json::object snapshot;
        bool was_active = false;
        std::uint64_t epoch = 0;
        {
            std::lock_guard lock(debug_logging_mutex_);
            const auto cfg = config();
            was_active = debug_logging_active_state_;
            epoch = ++debug_logging_epoch_;
            debug_logging_active_state_ = false;
            debug_logging_started_at_ms_ = 0;
            debug_logging_expires_at_ms_ = 0;
            debug_logging_expires_steady_ = Clock::time_point{};
            debug_logging_duration_seconds_ = 0;
            debug_logging_active_.store(false, std::memory_order_release);
            if (was_active) {
                enqueue_log({{"event", "debug_logging_changed"},
                             {"level", "info"},
                             {"active", false},
                             {"reason", "manual"}});
                const int rank = logs::log_level_rank(cfg.logging.level);
                effective_log_rank_.store(rank >= 0 ? rank : 1, std::memory_order_release);
                console::set_min_level(cfg.logging.level);
            }
            snapshot = build_debug_logging_snapshot_locked(cfg, unix_millis());
        }
        if (was_active) {
            std::function<void(std::uint64_t)> cancel_cb;
            {
                std::lock_guard lock(debug_logging_scheduler_mutex_);
                cancel_cb = debug_logging_cancel_cb_;
            }
            if (cancel_cb) {
                try { cancel_cb(epoch); } catch (...) {}
            }
            json::object event_data = snapshot;
            event_data["reason"] = "manual";
            emit_event("diagnostics.debug_logging.changed", std::move(event_data));
        }
        return snapshot;
    }
    json::object status_with_runtime(const Config &cfg, const json::object &runtime) {
        const bool ready = compute_ready(cfg, runtime);
        const auto dbg = debug_logging_status_summary();
        std::lock_guard lock(queue_mutex_);
        return {{"running", true},
                {"version", version()},
                {"build_mode", build_mode()},
                {"logging_healthy", logging_healthy_.load()},
                {"usage_healthy", usage_healthy_.load()},
                {"pending_logs", pending_logs_.load()},
                {"debug_logging_active", dbg.first},
                {"debug_logging_remaining_seconds", dbg.second},
                {"uptime_seconds",
                 std::chrono::duration_cast<std::chrono::seconds>(Clock::now() - started_).count()},
                {"active", bool(active_)},
                {"active_generation_account_id",
                 active_account_id_.empty() ? json::value(nullptr) : json::value(active_account_id_)},
                {"queued", queue_.size()},
                {"connections", live_connections.load()},
                {"ready", ready},
                {"browser_backend", runtime.at("browser_backend")},
                {"default_account_backend", cfg.default_account_backend},
                {"deprecations", runtime.at("deprecations")},
                {"verification", "not_a_generation_check"}};
    }
    std::shared_ptr<const ConfigSnapshot> config_snapshot_;
    std::mutex config_mutex_, config_update_mutex_;
    std::atomic<std::uint64_t> config_epoch_{0};
    std::mutex ready_cache_mutex_;
    ReadyCache ready_cache_;
    std::optional<Config> pending_config_;
    std::mutex debug_logging_transition_mutex_;
    mutable std::mutex debug_logging_mutex_;
    bool debug_logging_active_state_ = false;
    std::int64_t debug_logging_started_at_ms_ = 0;
    std::int64_t debug_logging_expires_at_ms_ = 0;
    Clock::time_point debug_logging_expires_steady_{};
    unsigned debug_logging_duration_seconds_ = 0;
    std::uint64_t debug_logging_epoch_ = 0;
    std::mutex debug_logging_scheduler_mutex_;
    std::function<void(std::uint64_t, std::int64_t)> debug_logging_arm_cb_;
    std::function<void(std::uint64_t)> debug_logging_cancel_cb_;
    std::atomic<bool> debug_logging_active_{false};
    std::atomic<int> effective_log_rank_{1};
    logs::Journal journal_;
    net::thread_pool log_writer_{1};
    std::optional<net::thread_pool> token_counter_;
    std::optional<net::thread_pool> bg_pool_;
    std::optional<net::thread_pool> proxy_probe_pool_;
    std::mutex stop_callback_mutex_;
    std::function<void()> stop_callback_;
    std::mutex proxy_reschedule_mutex_;
    std::function<void()> proxy_reschedule_callback_;
    std::atomic<unsigned> pending_logs_{0};
    std::mutex log_queue_mutex_;
    std::vector<json::object> log_queue_;
    std::atomic<bool> logging_healthy_{true};
    Store store_;
    ProxyPool proxy_pool_;
    PriceService prices_;
    QuotaService quotas_;
    ModelCongestionTracker congestion_;
    std::atomic<bool> usage_healthy_{true};
    const bool custom_backend_;
    std::unique_ptr<GenerationBackend> gateway_;
    std::mutex queue_mutex_, operations_mutex_, event_sink_mutex_;
    std::function<void(std::string, json::object)> event_sink_;
    std::condition_variable available_;
    std::deque<Task> queue_;
    std::optional<ActiveTaskState> active_state_;
    std::shared_ptr<EventPipe> active_;
    std::string active_account_id_;
    Clock::time_point started_ = Clock::now();
    std::map<std::string, Operation> operations_;
    std::atomic<bool> stopping_{false}, shut_down_{false};
    std::stop_source shutdown_;
    std::stop_source proxy_probe_stop_;
    std::atomic<bool> manual_full_check_running_{false};
    std::jthread worker_;
    void work_loop(std::stop_token token) {
        // All browser work runs on this thread, so its idle time is the
        // browser's. `used`: a task ran since the browser was last released.
        auto last_work = Clock::now();
        bool used = false;
        while (!token.stop_requested()) {
            Task task;
            const auto idle = std::chrono::seconds(config().browser_idle_seconds);
            {
                std::unique_lock lock(queue_mutex_);
                // Wake at least every 30 s so a reloaded setting takes effect.
                auto wake = Clock::now() + 30s;
                if (used && idle.count()) wake = std::min(wake, last_work + idle);
                if (!available_.wait_until(lock, wake, [&] { return token.stop_requested() || stopping_ || !queue_.empty(); })) {
                    lock.unlock();
                    if (used && idle.count() && Clock::now() >= last_work + idle) {
                        used = false;
                        release_idle_browser(idle);
                    }
                    continue;
                }
                if (token.stop_requested() || stopping_)
                    break;
                task = std::move(queue_.front());
                queue_.pop_front();
                ActiveTaskState state;
                state.meta = task.meta;
                state.started = Clock::now();
                state.cancel = task.cancel_one ? task.cancel_one : task.cancel;
                active_state_ = std::move(state);
            }
            struct ClearActive {
                Service *s;
                ~ClearActive() {
                    std::lock_guard lock(s->queue_mutex_);
                    s->active_state_.reset();
                }
            } clear_active{this};
            try {
                task.execute();
            } catch (...) {
                task.cancel();
            }
            last_work = Clock::now();
            used = task.meta.kind != "recycle";
        }
    }
    void release_idle_browser(std::chrono::seconds idle) {
        try {
            if (gateway_->release_idle())
                log({{"event", "browser_idle_released"}, {"idle_seconds", idle.count()}});
        } catch (...) {}
    }
    json::object maintenance(const json::object &command) {
        auto cfg = config();
        auto id = random_hex(12);
        {
            std::lock_guard lock(operations_mutex_);
            for (auto i = operations_.begin(); i != operations_.end();)
                if (Clock::now() - i->second.created > 15min)
                    i = operations_.erase(i);
                else
                    ++i;
            if (operations_.size() >= 32)
                throw Error(429, "operations_full", "Too many retained control operations");
            operations_[id] = {{{"status", "queued"}, {"operation_id", id}}, Clock::now()};
        }
        auto finish = [this, id](json::object result) {
            {
                std::lock_guard lock(operations_mutex_);
                auto it = operations_.find(id);
                if (it != operations_.end())
                    it->second.result = result;
            }
            emit_event("operation.progress",
                       {{"operation_id", id}, {"status", string_or(result, "status")}});
        };
        std::lock_guard lock(queue_mutex_);
        if (stopping_ || queue_.size() >= cfg.limits.queue_size) {
            std::lock_guard operation_lock(operations_mutex_);
            operations_.erase(id);
            throw Error(429, "queue_full", "Work queue is full");
        }
        auto op_cancel = std::make_shared<std::stop_source>();
        TaskMeta meta{id, "maintenance", "", string_or(command, "command"), false, Clock::now()};
        queue_.push_back(Task{
             meta,
             [this, command, finish, id, op_cancel] {
                 try {
                     check_cancel(op_cancel->get_token());
                     emit_event("operation.progress",
                                {{"operation_id", id},
                                 {"status", "running"},
                                 {"action", string_or(command, "command")}});
                     log({{"event", "maintenance_started"}, {"operation_id", id},
                         {"action", string_or(command, "command")}});
                     json::object result;
                     gateway_->reconfigure(config());
                     if (string_or(command, "command") == "models.list") {
                         // Disabled, expired and cooled-down accounts are skipped;
                         // an explicit id restricts discovery to that account.
                         std::vector<std::string> excluded;
                         if (auto only = string_or(command, "id"); !only.empty()) {
                             (void)store_.account(only);
                             for (auto &a : store_.accounts())
                                 if (a.id != only) excluded.push_back(a.id);
                         } else if (proxy_pool_.enabled()) {
                             excluded = proxy_pool_.unavailable_accounts(store_.enabled_account_ids(), store_);
                         }
                         auto account = store_.choose("model_discovery", excluded, false, nullptr, config().cooldown);
                         if (!account)
                             throw Error(503, "no_available_account", "No available account for model discovery");
                         auto values = gateway_->models(*account, shutdown_.get_token());
                         check_cancel(shutdown_.get_token());
                         auto saved = store_.save_models(account->id, std::move(values));
                         result = {{"models", std::move(saved.models)}, {"source", "saved"},
                                   {"account_id", saved.account_id}, {"saved_at", saved.saved_at}};
                     } else {
                         json::array results;
                         auto id = string_or(command, "id");
                         auto accounts = id.empty() ? store_.accounts()
                                                    : std::vector<Account>{store_.account(id)};
                         for (auto &a : accounts) {
                             check_cancel(shutdown_.get_token());
                             try {
                                 auto value = gateway_->probe(a, shutdown_.get_token());
                                 const auto email = string_or(value, "email");
                                 if (!email.empty() && bool_or(value, "ready") && !bool_or(value, "identityAmbiguous"))
                                     store_.update_email(a.id, email);
                                 if (bool_or(value, "ready") && !bool_or(value, "identityAmbiguous"))
                                     store_.set_benefit_tier(a.id, string_or(value, "benefitTier"));
                                 value["account_id"] = a.id;
                                 results.push_back(std::move(value));
                             } catch (const Error &e) {
                                 // Only a sign-in redirect or missing credentials
                                 // prove expiry; other auth failures cool down.
                                 const std::string backend(gateway_->backend_for(a));
                                 count_error(backend, e.code);
                                 std::string_view kind;
                                 if (e.code == "session_expired" || e.code == "missing_cookies")
                                     kind = "login_expired";
                                 else if (e.code == "terms_required")
                                     kind = "terms_required";
                                 else if (e.status == 401)
                                     kind = "auth";
                                 if (!kind.empty()) {
                                     const unsigned applied = store_.failure(a.id, "probe", kind, 0, 0, config().cooldown);
                                     if (applied > 0 || kind == "login_expired")
                                         count_cooldown(backend, kind);
                                 }
                                 if (!id.empty() || e.code == "cancelled")
                                     throw;
                                 results.push_back(
                                     json::object{{"account_id", a.id},
                                                  {"status", "failed"},
                                                  {"error", json::object{{"status", e.status},
                                                                         {"code", e.code},
                                                                         {"message", e.what()}}}});
                             }
                         }
                         result = {{"accounts", std::move(results)}};
                     }
                     finish({{"status", "done"}, {"result", std::move(result)}});
                     log({{"event", "maintenance_done"}, {"operation_id", id}});
                 } catch (const Error &e) {
                     log({{"event", "maintenance_failed"}, {"operation_id", id}, {"code", e.code}});
                     finish({{"status", "failed"},
                             {"error",
                              {{"status", e.status}, {"code", e.code}, {"message", e.what()}}}});
                 } catch (...) {
                     finish({{"status", "failed"},
                             {"error",
                              {{"status", 500},
                               {"code", "control_failed"},
                               {"message", "Control operation failed"}}}});
                 }
             },
             [finish, op_cancel] {
                 op_cancel->request_stop();
                 finish(
                     {{"status", "failed"},
                      {"error",
                       {{"status", 503}, {"code", "stopping"}, {"message", "Service stopped"}}}});
             },
             [finish, op_cancel] {
                 op_cancel->request_stop();
                 finish(
                     {{"status", "failed"},
                      {"error",
                       {{"status", 499}, {"code", "cancelled"}, {"message", "Operation cancelled"}}}});
             }});
        available_.notify_one();
        return {{"operation_id", id}, {"status", "queued"}};
    }
    void prepare_media(json::object &body, const Config &cfg, std::stop_token token) {
        auto messages = body.if_contains("messages");
        if (!messages || !messages->is_array())
            return;
        bool has_remote_image = false;
        for (const auto &message : messages->as_array()) {
            if (!message.is_object()) continue;
            auto content = message.as_object().if_contains("content");
            if (!content || !content->is_array()) continue;
            for (const auto &part : content->as_array()) {
                if (part.is_object() && string_or(part.as_object(), "type") == "image_url") {
                    auto image = part.as_object().if_contains("image_url");
                    if (image && image->is_object() &&
                        string_or(image->as_object(), "url").starts_with("https://")) {
                        has_remote_image = true;
                        break;
                    }
                }
            }
            if (has_remote_image) break;
        }
        if (!has_remote_image)
            return;
        auto size = json::serialize(body).size();
        if (size > cfg.limits.request_bytes)
            throw Error(413, "media_limit", "Normalized media request exceeds the request budget");
        for (auto &message : messages->as_array())
            if (message.is_object()) {
                auto content = message.as_object().if_contains("content");
                if (!content || !content->is_array())
                    continue;
                for (auto &part : content->as_array())
                    if (part.is_object() && string_or(part.as_object(), "type") == "image_url") {
                        check_cancel(token);
                        auto image = part.as_object().if_contains("image_url");
                        if (!image || !image->is_object())
                            continue;
                        auto url = string_or(image->as_object(), "url");
                        if (url.starts_with("https://")) {
                            auto remaining = cfg.limits.request_bytes - size + url.size();
                            if (remaining <= 128)
                                throw Error(413, "media_limit",
                                            "Remote images exceed the cumulative request budget");
                            auto uri = fetch_public_media(url, (remaining - 128) / 4 * 3, cfg.proxy,
                                                          token);
                            if (uri.size() > remaining)
                                throw Error(413, "media_limit",
                                            "Remote images exceed the cumulative request budget");
                            size = size - url.size() + uri.size();
                            image->as_object()["url"] = std::move(uri);
                        }
                    }
            }
    }
    void generate(const std::shared_ptr<Work> &work) {
        try {
            if (!work->usage->start()) return;
        } catch (const std::exception &) {
            // Report the real cause instead of letting the worker cancel the
            // task as if the service were stopping.
            usage_failure(work->usage->id());
            work->pipe->finish(Error(503, "request_history_unavailable", "Request history could not be written"));
            return;
        }
        auto cfg = config();
        auto token = work->pipe->cancellation.get_token();
        struct Trace {
            const Work &work;
            Service& service;
            Clock::time_point start = Clock::now(), normalized = start;
            std::string error;
            std::string account_id, backend, endpoint, finish_reason, phase, network_detail;
            unsigned attempts = 0;
            unsigned rounds = 0;
            std::optional<std::int64_t> ttft_ms, input_tokens, output_tokens, thought_tokens;
            int http_status = 0, upstream_status = 0, rpc_code = 0;
            // Upstream wire locations skipped while decoding, across attempts.
            json::array upstream_ignored;
            ~Trace() {
                try {
                    // Only wire locations are logged, never their content.
                    if (!upstream_ignored.empty())
                        service.log({{"event", "upstream_fields_ignored"}, {"request_id", work.usage->id()},
                                     {"locations", upstream_ignored}});
                    auto elapsed = [](auto begin, auto end) {
                        return std::chrono::duration_cast<std::chrono::milliseconds>(end - begin)
                            .count();
                    };
                    json::object record{
                        {"event", "generation"},
                        {"request_id", work.usage->id()},
                        {"model", work.model},
                        {"stream", work.stream},
                        {"queue_ms", elapsed(work.queued, start)},
                        {"normalize_ms", elapsed(start, normalized)},
                        {"generation_ms", elapsed(normalized, Clock::now())},
                        {"input_bytes", work.input_bytes},
                        {"event_bytes", work.pipe->produced_bytes.load()},
                        {"attempts", attempts},
                        {"rounds", rounds},
                        {"error", error}};
                    if (!account_id.empty()) record["account_id"] = account_id;
                    if (!backend.empty()) record["backend"] = backend;
                    if (!endpoint.empty()) record["endpoint"] = endpoint;
                    if (ttft_ms) record["ttft_ms"] = *ttft_ms;
                    if (input_tokens) record["input_tokens"] = *input_tokens;
                    if (output_tokens) record["output_tokens"] = *output_tokens;
                    if (thought_tokens) record["thought_tokens"] = *thought_tokens;
                    if (!finish_reason.empty()) record["finish_reason"] = finish_reason;
                    if (!error.empty()) {
                        if (http_status > 0) record["http_status"] = http_status;
                        if (upstream_status > 0) record["upstream_status"] = upstream_status;
                        if (rpc_code != 0) record["rpc_code"] = rpc_code;
                        if (!phase.empty()) record["phase"] = phase;
                        if (!network_detail.empty()) record["network_detail"] = network_detail;
                    }
                    service.log(std::move(record));
                } catch (...) {
                }
            }
        } trace{*work, *this};
        trace.endpoint = work->endpoint;
        {
            std::lock_guard lock(queue_mutex_);
            active_ = work->pipe;
        }
        struct Clear {
            Service *s;
            ~Clear() {
                std::lock_guard lock(s->queue_mutex_);
                s->active_.reset();
                s->active_account_id_.clear();
            }
        } clear{this};
        work->pipe->started = true;
        try {
            check_cancel(token);
            gateway_->reconfigure(cfg);
            if (Clock::now() - work->queued > std::chrono::seconds(cfg.limits.queue_seconds))
                throw Error(504, "queue_timeout", "Queue wait exceeded limit");
            json::array ignored_responses;
            if (work->anthropic) {
                auto lowered = anthropic_to_gemini(work->body, cfg.ignore_unsupported_parameters, false, cfg);
                work->body = std::move(lowered.gemini);
                ignored_responses = std::move(lowered.ignored);
            }
            if (work->responses) {
                if (cfg.ignore_unsupported_parameters)
                    discard_unsupported_responses(work->body, ignored_responses, cfg);
                work->response_options = responses_options(work->body);
                work->body = responses_to_chat(work->body);
            }
            if (work->protocol == Protocol::openai)
                prepare_media(work->body, cfg, token);
            auto request = work->protocol == Protocol::gemini
                               ? normalize_gemini(work->model, work->body, work->stream, cfg)
                               : normalize_openai(work->body, cfg, &store_, work->principal);
            for (auto &parameter : ignored_responses)
                request.ignored_parameters.push_back(parameter);
            request.principal = work->principal;
            work->model = request.model;
            work->include_usage = request.include_usage;
            work->usage->normalized(request.model, request.gemini);
            if (!request.ignored_parameters.empty())
                log({{"event", "generation_parameters_ignored"}, {"request_id", work->usage->id()},
                     {"parameters", request.ignored_parameters},
                     {"reason", "No verified private upstream mapping"}});
            trace.normalized = Clock::now();
            json::object().swap(work->body);
            std::vector<std::string> excluded;
            std::vector<std::string> proxy_excluded;
            bool proxy_excluded_any = false;
            const auto add_unique = [](std::vector<std::string> &list, const std::string &id) {
                if (std::find(list.begin(), list.end(), id) == list.end())
                    list.push_back(id);
            };
            const auto refresh_proxy_exclusions = [&] {
                if (!proxy_pool_.enabled()) return;
                for (const auto &id : proxy_pool_.unavailable_accounts(store_.enabled_account_ids(), store_)) {
                    add_unique(excluded, id);
                    add_unique(proxy_excluded, id);
                    proxy_excluded_any = true;
                }
            };
            std::optional<Error> previous;
            std::optional<Account> retry_account;
            bool delivered = false;
            // One in-place session rebuild or browser restart per request.
            bool recovered = false;
            // One automatic 6-hour Firefox backend switch per request.
            bool switched_backend = false;
            // One stale request-template discard per request.
            bool template_refreshed = false;
            // One same-account short retry per account on opaque ambiguous 429.
            bool ambiguous_429_retried = false;
            std::vector<PendingAmbiguousCooldown> pending_ambiguous_cooldowns;
            unsigned max_attempts = cfg.limits.max_attempts;
            // Which tiers can use the model, and their daily allowances.
            const auto tiers = quotas_.policy(cfg);
            const auto commit_pending_cooldowns = [&] {
                for (const auto &item : pending_ambiguous_cooldowns) {
                    const unsigned applied = store_.failure(
                        item.account_id, request.model, "rate_limit_model", item.retry_after, 0, cfg.cooldown);
                    if (applied > 0) {
                        count_cooldown(item.backend, "rate_limit_model");
                        emit_event("account.state",
                                   {{"action", "cooldown"},
                                    {"account_id", item.account_id},
                                    {"model", request.model},
                                    {"kind", "rate_limit_model"},
                                    {"code", item.code}});
                    }
                    log({{"event", "account_failure"},
                         {"request_id", work->usage->id()},
                         {"account_id", item.account_id},
                         {"kind", "rate_limit_model"},
                         {"code", item.code},
                         {"upstream_status", item.upstream_status},
                         {"rpc_code", item.rpc_code},
                         {"quota_scope", item.quota_scope},
                         {"retry_after", item.retry_after},
                         {"cooldown_seconds", applied},
                         {"daily_exhausted_estimate", false},
                         {"cooldown_disabled", !cfg.cooldown.enabled}});
                }
                pending_ambiguous_cooldowns.clear();
            };
            const auto discard_pending_cooldowns = [&](std::string_view reason, std::string_view code) {
                const auto reverted = pending_ambiguous_cooldowns.size();
                pending_ambiguous_cooldowns.clear();
                log({{"event", "upstream_congestion"},
                     {"request_id", work->usage->id()},
                     {"reason", reason},
                     {"code", code},
                     {"reverted_accounts", reverted},
                     {"window_seconds", cfg.cooldown.congestion_window_seconds}});
            };
            // Why no account can take the request: the last real failure of
            // another account; otherwise a tier refusal when every usable
            // account's tier refuses the model; otherwise no usable account.
            const auto unavailable = [&]() -> Error {
                if (previous) return *previous;
                if (proxy_excluded_any) {
                    std::vector<std::string> non_proxy_excluded;
                    non_proxy_excluded.reserve(excluded.size());
                    for (const auto &id : excluded) {
                        if (std::find(proxy_excluded.begin(), proxy_excluded.end(), id) ==
                            proxy_excluded.end())
                            non_proxy_excluded.push_back(id);
                    }
                    if (store_.choose(request.model, non_proxy_excluded, false, tiers.get(), cfg.cooldown)
                            .has_value()) {
                        return Error(503, "proxy_pool_exhausted",
                                     "All eligible accounts have unhealthy or unavailable pool proxies");
                    }
                }
                if (store_.tier_blocked(request.model, *tiers))
                    return Error(403, "tier_insufficient",
                                 "No account has a subscription tier that can use " + request.model);
                return Error(503, "no_account",
                             "No usable account for this model; import or reset credentials with the CLI");
            };
            for (unsigned attempt = 0; attempt < max_attempts; ++attempt) {
                ++trace.attempts;
                check_cancel(token);
                refresh_proxy_exclusions();
                if (retry_account &&
                    std::find(proxy_excluded.begin(), proxy_excluded.end(), retry_account->id) !=
                        proxy_excluded.end()) {
                    retry_account.reset();
                    ambiguous_429_retried = false;
                }
                std::string probed_kind;
                auto account = retry_account
                                   ? std::exchange(retry_account, std::nullopt)
                                   : store_.choose(request.model, excluded, true, tiers.get(), cfg.cooldown,
                                                   &probed_kind);
                if (!account) {
                    commit_pending_cooldowns();
                    throw unavailable();
                }
                if (!probed_kind.empty()) {
                    log({{"event", "cooldown_probe"},
                         {"request_id", work->usage->id()},
                         {"account_id", account->id},
                         {"kind", probed_kind}});
                }
                work->usage->begin_attempt(account->id);
                const std::string backend(gateway_->backend_for(*account));
                // The tier the page confirmed for this attempt, kept for
                // scheduling and the account list.
                const auto remember_tier = [&]() -> std::string {
                    try {
                        auto tier = gateway_->benefit_tier(*account);
                        store_.set_benefit_tier(account->id, tier);
                        return tier;
                    } catch (const std::exception &) {
                        return {};
                    }
                };
                {
                    std::lock_guard lock(queue_mutex_);
                    active_account_id_ = account->id;
                    if (active_state_) {
                        active_state_->meta.model = request.model;
                        active_state_->account_id = account->id;
                        active_state_->backend = backend;
                        active_state_->attempt = attempt + 1;
                        active_state_->round = 1;
                    }
                }
                emit_event("request.live", {{"phase", "attempt"},
                                            {"request_id", work->usage->id()},
                                            {"model", request.model},
                                            {"account_id", account->id},
                                            {"backend", backend},
                                            {"attempt", attempt + 1},
                                            {"round", 1}});
                trace.account_id = account->id;
                trace.backend = backend;
                trace.rounds = std::max(trace.rounds, 1u);
                const auto attempt_started = Clock::now();
                {
                    json::object attempt_record{{"event", "generation_attempt"},
                                                {"request_id", work->usage->id()},
                                                {"account_id", account->id},
                                                {"model", request.model},
                                                {"backend", backend},
                                                {"attempt", attempt + 1}};
                    if (!probed_kind.empty()) attempt_record["probed"] = probed_kind;
                    log(std::move(attempt_record));
                }
                json::object completed_usage;
                bool continuing = false, over_budget = false;
                unsigned round = 1;
                auto last_live_emit = Clock::time_point{};
                // Daily quota estimate: each upstream round that produced
                // content counts as one request with that round's own tokens.
                bool round_content = false;
                std::int64_t round_tokens = 0;
                const auto count_round = [&] {
                    const bool counted = std::exchange(round_content, false);
                    const auto tokens = std::exchange(round_tokens, std::int64_t{0});
                    if (!counted) return;
                    try { store_.record_daily_use(account->id, request.model, 1, tokens); }
                    catch (const std::exception &) {}
                };
                try {
                    bool received = false;
                    bool completed = false;
                    gateway_->generate(
                        request, *account,
                        [&](GenerationEvent next) {
                            check_cancel(token);
                            if (next.kind == GenerationEvent::Kind::stream_diagnostic) {
                                auto record = std::move(next.data);
                                record["event"] = "generation_stream_terminal";
                                record["request_id"] = work->usage->id();
                                record["account_id"] = account->id;
                                record["backend"] = backend;
                                record["round"] = round;
                                log(std::move(record));
                                return;
                            }
                            if (next.kind == GenerationEvent::Kind::continuation_failed) {
                                count_round();
                                count_error(backend, string_or(next.data, "error"));
                                work->usage->end_attempt(string_or(next.data, "error"));
                                return;
                            }
                            if (next.kind == GenerationEvent::Kind::continuation_started ||
                                next.kind == GenerationEvent::Kind::continuation_retry_started) {
                                continuing = true;
                                ++trace.attempts;
                                const bool retry = next.kind == GenerationEvent::Kind::continuation_retry_started;
                                if (!retry)
                                    ++round;
                                trace.rounds = std::max(trace.rounds, round);
                                work->usage->begin_attempt(account->id, retry ? "continuation_retry" : "continuation");
                                {
                                    std::lock_guard lock(queue_mutex_);
                                    if (active_state_) {
                                        active_state_->attempt = trace.attempts;
                                        active_state_->round = round;
                                    }
                                }
                                emit_event("request.live",
                                           {{"phase", retry ? "continuation_retry" : "continuation"},
                                            {"request_id", work->usage->id()},
                                            {"account_id", account->id},
                                            {"attempt", trace.attempts},
                                            {"round", round}});
                                log({{"event", retry ? "generation_continuation_retry" : "generation_continuation"},
                                     {"request_id", work->usage->id()},
                                     {"account_id", account->id},
                                     {"attempt", trace.attempts},
                                     {"round", round}});
                                return;
                            }
                            auto event = std::move(next.data);
                            const bool content = has_content(event);
                            work->usage->event(event, content);
                            round_content = round_content || content;
                            if (auto usage = event.if_contains("usageMetadata"); usage && usage->is_object())
                                round_tokens = round_total_tokens(usage->as_object());
                            if (next.kind == GenerationEvent::Kind::round_finished) {
                                continuing = true;
                                work->usage->end_attempt();
                                // The completed round carries its latest usage snapshot.
                                if (auto usage = event.if_contains("usageMetadata");
                                    usage && usage->is_object())
                                    completed_usage =
                                        add_usage(completed_usage, usage->as_object());
                                count_round();
                                return;
                            }
                            check_cancel(token);
                            for (auto &location : take_upstream_ignored(event))
                                if (std::find(trace.upstream_ignored.begin(), trace.upstream_ignored.end(), location) ==
                                    trace.upstream_ignored.end())
                                    trace.upstream_ignored.push_back(location);
                            if (event.empty())
                                return;
                            received = true;
                            const bool first_content = content && !delivered;
                            if (content)
                                delivered = true;
                            if (auto candidates = event.if_contains("candidates"); candidates && candidates->is_array())
                                for (auto &candidate : candidates->as_array())
                                    if (candidate.is_object()) {
                                        const auto reason = string_or(candidate.as_object(), "finishReason");
                                        if (!reason.empty() && reason != "FINISH_REASON_UNSPECIFIED") {
                                            completed = true;
                                            trace.finish_reason = reason;
                                        }
                                    }
                            if (const auto blocked = prompt_block_reason(event); !blocked.empty()) {
                                completed = true;
                                trace.finish_reason = blocked;
                            }
                            if (!request.include_thoughts)
                                filter_thoughts(event);
                            decode_json_text_args(event, request.json_text_args);
                            std::int64_t live_tokens = 0;
                            if (auto usage = event.if_contains("usageMetadata");
                                usage && usage->is_object()) {
                                *usage = add_usage(completed_usage, usage->as_object());
                                auto token_val = [&](std::string_view key) -> std::optional<std::int64_t> {
                                    if (auto *v = usage->as_object().if_contains(key)) {
                                        if (v->is_int64()) return v->as_int64();
                                        if (v->is_uint64())
                                            return static_cast<std::int64_t>(std::min<std::uint64_t>(
                                                v->as_uint64(),
                                                static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max())));
                                    }
                                    return std::nullopt;
                                };
                                if (auto v = token_val("promptTokenCount")) trace.input_tokens = *v;
                                bool has_live_tokens = false;
                                if (auto v = token_val("candidatesTokenCount")) {
                                    trace.output_tokens = *v;
                                    live_tokens = *v;
                                    has_live_tokens = true;
                                }
                                if (auto v = token_val("thoughtsTokenCount")) trace.thought_tokens = *v;
                                // Output was already delivered, so an overrun is
                                // recorded once instead of failing the answer.
                                if (!over_budget && request.output_budget && *request.output_budget > 0 &&
                                    has_live_tokens && live_tokens > *request.output_budget) {
                                    over_budget = true;
                                    log({{"event", "output_budget_exceeded"},
                                         {"request_id", work->usage->id()},
                                         {"account_id", account->id},
                                         {"budget", *request.output_budget},
                                         {"output", live_tokens}});
                                }
                            }
                            work->pipe->push(
                                std::move(event),
                                Clock::now() + std::chrono::seconds(
                                                   request.stream ? cfg.limits.stream_idle_seconds
                                                                  : cfg.limits.generation_seconds));
                            const auto now = Clock::now();
                            const auto bytes_now = work->pipe->produced_bytes.load();
                            std::optional<std::int64_t> ttft_ms;
                            std::int64_t elapsed_ms = 0;
                            {
                                std::lock_guard lock(queue_mutex_);
                                if (active_state_) {
                                    elapsed_ms = std::max<std::int64_t>(
                                        0, std::chrono::duration_cast<std::chrono::milliseconds>(
                                               now - active_state_->started)
                                               .count());
                                    if (first_content && !active_state_->first_token_ms)
                                        active_state_->first_token_ms = elapsed_ms;
                                    if (live_tokens > active_state_->produced_tokens)
                                        active_state_->produced_tokens = live_tokens;
                                    active_state_->produced_bytes = bytes_now;
                                    ttft_ms = active_state_->first_token_ms;
                                    live_tokens = active_state_->produced_tokens;
                                }
                            }
                            if (first_content && !trace.ttft_ms) {
                                trace.ttft_ms = ttft_ms
                                    ? *ttft_ms
                                    : std::max<std::int64_t>(
                                          0, std::chrono::duration_cast<std::chrono::milliseconds>(
                                                 now - trace.normalized)
                                                 .count());
                            }
                            if (first_content || last_live_emit == Clock::time_point{} ||
                                now - last_live_emit >= 250ms) {
                                last_live_emit = now;
                                emit_event("request.live",
                                           {{"phase", first_content ? "first_token" : "streaming"},
                                            {"request_id", work->usage->id()},
                                            {"account_id", account->id},
                                            {"backend", backend},
                                            {"model", request.model},
                                            {"attempt", trace.attempts},
                                            {"round", round},
                                            {"elapsed_ms", elapsed_ms},
                                            {"first_token_ms",
                                             ttft_ms ? json::value(*ttft_ms) : json::value(nullptr)},
                                            {"produced_tokens", live_tokens},
                                            {"produced_bytes", bytes_now}});
                            }
                        },
                        token);
                    if (!received)
                        throw Error(502, "empty_upstream",
                                    "Upstream returned no generation events");
                    if (!completed)
                        throw Error(502, "incomplete_upstream", "Upstream response ended without a finish reason");
                    count_round();
                    store_.success(account->id, request.model);
                    congestion_.record_success(request.model, Clock::now());
                    commit_pending_cooldowns();
                    remember_tier();
                    work->usage->end_attempt();
                    work->usage->producer_done();
                    work->pipe->finish();
                    emit_event("request.live", {{"phase", "finished"},
                                                {"request_id", work->usage->id()},
                                                {"account_id", account->id},
                                                {"model", request.model},
                                                {"status", "succeeded"}});
                    return;
                } catch (const Error &e) {
                    work->usage->end_attempt(e.code);
                    // Content already produced used the allowance.
                    count_round();
                    count_error(backend, e.code);
                    const auto tier = remember_tier();
                    const auto emit_attempt_failed = [&](std::string_view action) {
                        const auto attempt_ms = std::max<std::int64_t>(
                            0, std::chrono::duration_cast<std::chrono::milliseconds>(
                                   Clock::now() - attempt_started)
                                   .count());
                        log({{"event", "generation_attempt_failed"},
                             {"request_id", work->usage->id()},
                             {"account_id", account->id},
                             {"model", request.model},
                             {"backend", backend},
                             {"attempt", attempt + 1},
                             {"round", round},
                             {"elapsed_ms", attempt_ms},
                             {"status", e.status},
                             {"code", e.code},
                             {"upstream_status", e.upstream_status},
                             {"rpc_code", e.rpc_code},
                             {"quota_scope", e.quota_scope},
                             {"phase", e.phase},
                             {"network_detail", e.network_detail},
                             {"action", action},
                             {"delivered", delivered}});
                    };
                    if (token.stop_requested()) {
                        emit_attempt_failed("cancelled");
                        pending_ambiguous_cooldowns.clear();
                        throw;
                    }
                    if (delivered || continuing) {
                        emit_attempt_failed("fail");
                        commit_pending_cooldowns();
                        throw;
                    }
                    const bool last = attempt + 1 >= max_attempts;
                    // A page confirming a tier the model refuses explains the
                    // 403: leave the account out of this request without a
                    // session rebuild, cooldown or backend switch. The tier is
                    // recorded, so it never hides another account's failure.
                    if (e.status == 403 && !tier.empty() && tiers->excludes(request.model, tier)) {
                        emit_attempt_failed(last ? "fail" : "tier_skip");
                        log({{"event", "tier_skip"}, {"request_id", work->usage->id()},
                             {"account_id", account->id}, {"tier", tier}, {"code", e.code}});
                        excluded.push_back(account->id);
                        ambiguous_429_retried = false;
                        if (last) {
                            commit_pending_cooldowns();
                            throw unavailable();
                        }
                        continue;
                    }
                    const auto now = Clock::now();
                    const auto congestion_window = std::chrono::seconds(cfg.cooldown.congestion_window_seconds);
                    if (e.code == "upstream_capacity" || (e.status == 503 && e.code == "upstream_error")) {
                        congestion_.record_upstream_overload(request.model, now);
                        if (cfg.cooldown.congestion_window_seconds > 0 && !pending_ambiguous_cooldowns.empty())
                            discard_pending_cooldowns("mixed_503_429", e.code);
                    }
                    RetryContext retry_ctx;
                    retry_ctx.respect_retry_after = cfg.cooldown.respect_retry_after;
                    retry_ctx.ambiguous_429_retried = ambiguous_429_retried;
                    bool is_ambiguous_429 = false;
                    bool congestion_hit = false;
                    if (e.status == 429 && e.quota_scope == "unknown" && !e.explicit_quota_failure) {
                        const auto known = tier.empty() ? store_.benefit_tier(account->id) : tier;
                        const auto used = store_.daily_use(account->id, request.model);
                        const bool local_daily_exhausted =
                            used.exhausted || tiers->exhausted(request.model, known, used.requests, used.tokens);
                        if (!local_daily_exhausted) {
                            is_ambiguous_429 = true;
                            const auto reason =
                                congestion_.classify(request.model, account->id, now, congestion_window);
                            if (reason == CongestionReason::mixed_503_429) {
                                congestion_hit = true;
                                discard_pending_cooldowns("mixed_503_429", e.code);
                                retry_ctx.model_congested = true;
                            } else if (reason == CongestionReason::multi_account_429) {
                                emit_attempt_failed("fail");
                                congestion_.record_ambiguous_429(request.model, account->id, now);
                                discard_pending_cooldowns("multi_account_429", e.code);
                                throw;
                            } else {
                                congestion_.record_ambiguous_429(request.model, account->id, now);
                                auto probe_excluded = excluded;
                                probe_excluded.push_back(account->id);
                                const bool has_other_candidate =
                                    store_.choose(request.model, probe_excluded, false, tiers.get(), cfg.cooldown)
                                        .has_value();
                                retry_ctx.allow_same_account_429_retry =
                                    !last && ((attempt + 2 < max_attempts) || !has_other_candidate);
                            }
                        }
                    }
                    const bool was_recovered = recovered;
                    auto decision = classify_failure(e, attempt, recovered, template_refreshed, retry_ctx);
                    // Without an attempt left a recovery cannot run; judge the
                    // failure as if the recovery had already failed.
                    if (last && (decision.action == FailureAction::rebuild_session ||
                                 decision.action == FailureAction::restart_browser))
                        decision = classify_failure(e, attempt, true, template_refreshed, retry_ctx);
                    switch (decision.action) {
                    case FailureAction::fail:
                        emit_attempt_failed("fail");
                        commit_pending_cooldowns();
                        throw;
                    case FailureAction::retry_same: {
                        if (is_ambiguous_429 && !retry_ctx.model_congested)
                            ambiguous_429_retried = true;
                        if (last) {
                            emit_attempt_failed("fail");
                            commit_pending_cooldowns();
                            throw;
                        }
                        emit_attempt_failed("retry_same");
                        // generate() re-encodes the body and obtains a new snapshot.
                        retry_account = account;
                        const auto wait_delay = jittered_delay(decision.delay);
                        log({{"event", "upstream_retry"},
                             {"request_id", work->usage->id()},
                             {"account_id", account->id},
                             {"code", e.code},
                             {"upstream_status", e.upstream_status},
                             {"rpc_code", e.rpc_code},
                             {"quota_scope", e.quota_scope},
                             {"retry_after", e.retry_after},
                             {"delay_ms", wait_delay.count()},
                             {"congestion", congestion_hit}});
                        if (wait_delay.count()) {
                            std::mutex wait_mutex;
                            std::condition_variable_any wake;
                            std::unique_lock wait_lock(wait_mutex);
                            wake.wait_for(wait_lock, token, wait_delay, [] { return false; });
                            check_cancel(token);
                        }
                        continue;
                    }
                    case FailureAction::refresh_template:
                        if (last) {
                            emit_attempt_failed("fail");
                            commit_pending_cooldowns();
                            throw;
                        }
                        emit_attempt_failed("refresh_template");
                        template_refreshed = true;
                        // The page captures a new template on the next attempt;
                        // the request keeps its single session recovery.
                        log({{"event", "template_refresh"}, {"request_id", work->usage->id()},
                             {"account_id", account->id}, {"code", e.code}});
                        gateway_->clear_template();
                        retry_account = account;
                        continue;
                    case FailureAction::rebuild_session:
                    case FailureAction::restart_browser: {
                        recovered = true;
                        const bool rebuild = decision.action == FailureAction::rebuild_session;
                        emit_attempt_failed(rebuild ? "rebuild_session" : "restart_browser");
                        count_event(backend, rebuild ? "session_rebuild" : "browser_restart");
                        log({{"event", "session_recovery"}, {"request_id", work->usage->id()},
                             {"account_id", account->id}, {"code", e.code},
                             {"action", rebuild ? "rebuild_session" : "restart_browser"}});
                        if (rebuild) gateway_->reset_session();
                        else gateway_->close();
                        retry_account = account;
                        continue;
                    }
                    case FailureAction::cool_and_switch: {
                        if (cfg.backend_failover_seconds > 0 && was_recovered && !switched_backend &&
                            (decision.cooldown == "permission_temporary" || decision.cooldown == "permission")) {
                            if (auto *router = dynamic_cast<BackendRouter *>(gateway_.get())) {
                                if (const auto next_backend = router->alternate_firefox_backend(*account)) {
                                    emit_attempt_failed("backend_switch");
                                    switched_backend = true;
                                    store_.switch_backend(account->id, *next_backend,
                                                          cfg.backend_failover_seconds);
                                    count_event(backend, "backend_switch");
                                    emit_event("account.state",
                                               {{"action", "backend_switch"},
                                                {"account_id", account->id},
                                                {"from_backend", backend},
                                                {"to_backend", *next_backend}});
                                    log({{"event", "backend_switch"},
                                         {"request_id", work->usage->id()},
                                         {"account_id", account->id},
                                         {"from_backend", backend},
                                         {"to_backend", *next_backend},
                                         {"code", e.code}});
                                    retry_account = account;
                                    ++max_attempts;
                                    continue;
                                }
                            }
                        }
                        if (is_ambiguous_429 && decision.cooldown == "rate_limit_model" &&
                            cfg.cooldown.congestion_window_seconds > 0) {
                            emit_attempt_failed(last ? "fail" : "cool_and_switch");
                            pending_ambiguous_cooldowns.push_back(
                                {account->id, backend, e.code, e.upstream_status, e.rpc_code, e.quota_scope,
                                 e.retry_after});
                            previous = e;
                            excluded.push_back(account->id);
                            ambiguous_429_retried = false;
                            if (last) {
                                commit_pending_cooldowns();
                                throw;
                            }
                            continue;
                        }
                        emit_attempt_failed(last ? "fail" : "cool_and_switch");
                        std::int64_t until_reset = 0;
                        bool daily_exhausted_estimate = false;
                        if (decision.cooldown == "rate_limit_day") {
                            // When the local estimate agrees that the day's
                            // allowance is spent, wait for the reset instead of
                            // retrying every few minutes; either way the account
                            // comes last for the model until the reset.
                            const auto known = tier.empty() ? store_.benefit_tier(account->id) : tier;
                            const auto used = store_.daily_use(account->id, request.model);
                            daily_exhausted_estimate =
                                tiers->exhausted(request.model, known, used.requests, used.tokens);
                            if (cfg.cooldown.daily_reset_cooldown_enabled && daily_exhausted_estimate)
                                until_reset = next_quota_reset(unix_seconds());
                            store_.mark_daily_exhausted(account->id, request.model);
                        }
                        const unsigned applied = store_.failure(
                            account->id, request.model, decision.cooldown, e.retry_after, until_reset, cfg.cooldown);
                        if (applied > 0 || decision.cooldown == "login_expired") {
                            count_cooldown(backend, decision.cooldown);
                            emit_event("account.state",
                                       {{"action", "cooldown"},
                                        {"account_id", account->id},
                                        {"model", request.model},
                                        {"kind", decision.cooldown},
                                        {"code", e.code}});
                        }
                        log({{"event", "account_failure"},
                             {"request_id", work->usage->id()},
                             {"account_id", account->id},
                             {"kind", decision.cooldown},
                             {"code", e.code},
                             {"upstream_status", e.upstream_status},
                             {"rpc_code", e.rpc_code},
                             {"quota_scope", e.quota_scope},
                             {"retry_after", e.retry_after},
                             {"cooldown_seconds", applied},
                             {"daily_exhausted_estimate", daily_exhausted_estimate},
                             {"cooldown_disabled", !cfg.cooldown.enabled}});
                        previous = e;
                        excluded.push_back(account->id);
                        ambiguous_429_retried = false;
                        if (last) {
                            commit_pending_cooldowns();
                            throw;
                        }
                        // The next account's session replaces this context; the
                        // browser process itself stays up.
                        continue;
                    }
                    }
                }
            }
            commit_pending_cooldowns();
            throw Error(502, "generation_failed", "Generation failed");
        } catch (const Error &e) {
            trace.error = e.code;
            trace.http_status = e.status;
            trace.upstream_status = e.upstream_status;
            trace.rpc_code = e.rpc_code;
            trace.phase = e.phase;
            trace.network_detail = e.network_detail;
            const bool is_browser_failure =
                e.code == "browser_incompatible" || e.code == "waa_timeout" ||
                e.code == "upstream_timeout" || e.code == "stream_idle_timeout" ||
                e.code == "network_failed" || e.code.starts_with("proxy_");
            if (is_browser_failure) {
                // Only stable diagnostics, never raw exceptions, URLs, or page data.
                try {
                    auto diagnostics = gateway_->diagnostics();
                    json::object record{{"event", "browser_failure"},
                                        {"request_id", work->usage->id()},
                                        {"code", e.code}};
                    if (!trace.account_id.empty()) record["account_id"] = trace.account_id;
                    if (!trace.backend.empty()) record["backend"] = trace.backend;
                    for (auto key : {"phase", "bridgeSource", "bridgeSha256", "status", "templateCaptured"})
                        if (auto value = diagnostics.if_contains(key)) record[key] = *value;
                    if (!e.phase.empty()) record["phase"] = e.phase;
                    if (!e.network_detail.empty()) record["network_detail"] = e.network_detail;
                    if (trace.phase.empty()) trace.phase = string_or(record, "phase");
                    log(std::move(record));
                } catch (...) {}
            }
            work->pipe->finish(e);
            emit_event("request.live", {{"phase", "finished"},
                                        {"request_id", work->usage->id()},
                                        {"model", work->model},
                                        {"status", e.code == "cancelled" ? "cancelled" : "failed"},
                                        {"code", e.code}});
            try { work->usage->producer_done(e.code); }
            catch (const std::exception &) { usage_failure(work->usage->id()); }
        } catch (const std::exception &) {
            trace.error = "internal";
            trace.http_status = 500;
            work->pipe->finish(Error(500, "internal", "Generation failed internally"));
            emit_event("request.live", {{"phase", "finished"},
                                        {"request_id", work->usage->id()},
                                        {"model", work->model},
                                        {"status", "failed"},
                                        {"code", "internal"}});
            try { work->usage->producer_done("internal"); }
            catch (const std::exception &) { usage_failure(work->usage->id()); }
        }
    }
};
std::string decode_url(std::string_view source) {
    std::string out;
    for (std::size_t i = 0; i < source.size(); ++i) {
        if (source[i] == '%' && i + 2 < source.size()) {
            unsigned value = 0;
            auto hex = [](char c) -> int {
                if (c >= '0' && c <= '9')
                    return c - '0';
                if (c >= 'a' && c <= 'f')
                    return c - 'a' + 10;
                if (c >= 'A' && c <= 'F')
                    return c - 'A' + 10;
                return -1;
            };
            auto a = hex(source[i + 1]), b = hex(source[i + 2]);
            if (a < 0 || b < 0)
                throw Error(400, "bad_url", "Invalid URL encoding");
            value = static_cast<unsigned>(a * 16 + b);
            if (!value)
                throw Error(400, "bad_url", "NUL in URL");
            out += static_cast<char>(value);
            i += 2;
        } else
            out += source[i] == '+' ? ' ' : source[i];
    }
    return out;
}
bool ascii_equal(std::string_view a, std::string_view b) {
    if (a.size() != b.size()) return false;
    auto lower = [](unsigned char c) { return c >= 'A' && c <= 'Z' ? c + ('a' - 'A') : c; };
    return std::equal(a.begin(), a.end(), b.begin(),
                      [&](unsigned char x, unsigned char y) { return lower(x) == lower(y); });
}
std::string_view bearer_token(std::string_view value) {
    auto space = value.find(' ');
    if (space == std::string_view::npos || !ascii_equal(value.substr(0, space), "Bearer"))
        return {};
    value.remove_prefix(space);
    while (!value.empty() && value.front() == ' ') value.remove_prefix(1);
    return value;
}
bool json_content_type(std::string_view value) {
    value = value.substr(0, value.find(';'));
    while (!value.empty() && (value.front() == ' ' || value.front() == '\t')) value.remove_prefix(1);
    while (!value.empty() && (value.back() == ' ' || value.back() == '\t')) value.remove_suffix(1);
    return ascii_equal(value, "application/json");
}
std::string normalize_gemini_path(std::string_view path) {
    // SillyTavern appends /v1beta even to an already versioned proxy URL.
    // Only normalize the version prefix; resource ids and other routes stay literal.
    auto resource = path;
    while (resource.starts_with("/v1beta/")) {
        resource.remove_prefix(std::string_view("/v1beta").size());
        while (resource.starts_with("//")) resource.remove_prefix(1);
    }
    if (resource != path && (resource == "/models" || resource.starts_with("/models/")))
        return "/v1beta" + std::string(resource);
    return std::string(path);
}
std::string token_from(const http::request_header<> &request) {
    std::string_view target(request.target().data(), request.target().size());
    auto query = target.find('?');
    if (query != std::string_view::npos) {
        auto tail = target.substr(query + 1);
        while (!tail.empty()) {
            auto end = tail.find('&');
            auto pair = tail.substr(0, end);
            auto eq = pair.find('=');
            if (pair.substr(0, eq) == "key" && eq != std::string_view::npos)
                return decode_url(pair.substr(eq + 1));
            if (end == std::string_view::npos)
                break;
            tail.remove_prefix(end + 1);
        }
    }
    for (auto header : {"x-goog-api-key", "x-api-key"}) {
        auto it = request.find(header);
        if (it != request.end())
            return std::string(it->value());
    }
    return std::string(bearer_token(request[http::field::authorization]));
}
net::awaitable<void> send_json(beast::tcp_stream &stream, unsigned status,
                               const json::object &object, std::string_view origin = {}) {
    http::response<http::string_body> response(static_cast<http::status>(status), 11);
    response.set(http::field::server, "ais2api");
    response.set(http::field::content_type, "application/json; charset=utf-8");
    response.set(http::field::cache_control, "no-store");
    if (!origin.empty()) {
        response.set(http::field::access_control_allow_origin, origin);
        response.set(http::field::vary, "Origin");
    }
    response.keep_alive(false);
    response.body() = json::serialize(object);
    response.prepare_payload();
    stream.expires_after(15s);
    co_await http::async_write(stream, response, net::use_awaitable);
}
net::awaitable<void> write_chunk(beast::tcp_stream &stream, std::string_view part,
                                 std::chrono::seconds timeout = 30s) {
    stream.expires_after(timeout);
    co_await net::async_write(stream, http::make_chunk(net::buffer(part.data(), part.size())),
                              net::use_awaitable);
}
net::awaitable<void> write_chunk_last(beast::tcp_stream &stream,
                                      std::chrono::seconds timeout = 30s) {
    stream.expires_after(timeout);
    co_await net::async_write(stream, http::make_chunk_last(), net::use_awaitable);
}
struct SseBuffer {
    std::string pending;
    std::vector<char> block;
};
net::awaitable<void> json_sse(beast::tcp_stream &stream, const json::object &object,
                              std::size_t window, SseBuffer &buf, bool named = false) {
    // One HTTP chunk per event (more only for events larger than the relay
    // window), so a client never waits on a partial event.
    buf.pending.clear();
    if (named) {
        buf.pending += "event: ";
        buf.pending += string_or(object, "type");
        buf.pending += "\ndata: ";
    } else {
        buf.pending += "data: ";
    }
    json::serializer serializer;
    serializer.reset(&object);
    const std::size_t block_size = std::max<std::size_t>(1, std::min<std::size_t>(16384, window));
    if (buf.block.size() != block_size)
        buf.block.resize(block_size);
    while (!serializer.done()) {
        buf.pending.append(serializer.read(buf.block.data(), buf.block.size()));
        if (buf.pending.size() >= buf.block.size()) {
            co_await write_chunk(stream, buf.pending);
            buf.pending.clear();
        }
    }
    buf.pending += "\n\n";
    co_await write_chunk(stream, buf.pending);
}
net::awaitable<void> json_sse(beast::tcp_stream &stream, const json::object &object,
                              std::size_t window, bool named = false) {
    SseBuffer buf;
    co_await json_sse(stream, object, window, buf, named);
}
net::awaitable<void> run_bg_void(Service &service, std::function<void()> fn) {
    auto ex = co_await net::this_coro::executor;
    auto timer = std::make_shared<net::steady_timer>(ex, Clock::time_point::max());
    auto err = std::make_shared<std::exception_ptr>();
    net::post(service.bg_executor(), [ex, timer, err, fn = std::move(fn)]() mutable {
        try {
            fn();
        } catch (...) {
            *err = std::current_exception();
        }
        net::post(ex, [timer] { timer->cancel(); });
    });
    boost::system::error_code ec;
    co_await timer->async_wait(net::redirect_error(net::use_awaitable, ec));
    if (*err) std::rethrow_exception(*err);
}
net::awaitable<json::object> run_bg_json(Service &service, std::function<json::object()> fn) {
    auto out = std::make_shared<json::object>();
    co_await run_bg_void(service, [out, fn = std::move(fn)]() mutable { *out = fn(); });
    co_return std::move(*out);
}
net::awaitable<bool> run_bg_bool(Service &service, std::function<bool()> fn) {
    auto out = std::make_shared<bool>(false);
    co_await run_bg_void(service, [out, fn = std::move(fn)]() mutable { *out = fn(); });
    co_return *out;
}
net::awaitable<void> run_proxy_probe_void(Service &service, std::function<void()> fn) {
    auto ex = co_await net::this_coro::executor;
    auto timer = std::make_shared<net::steady_timer>(ex, Clock::time_point::max());
    auto err = std::make_shared<std::exception_ptr>();
    net::post(service.proxy_probe_executor(), [ex, timer, err, fn = std::move(fn)]() mutable {
        try {
            fn();
        } catch (...) {
            *err = std::current_exception();
        }
        fn = {};
        net::post(ex, [timer] { timer->cancel(); });
    });
    boost::system::error_code ec;
    co_await timer->async_wait(net::redirect_error(net::use_awaitable, ec));
    if (*err) std::rethrow_exception(*err);
}
net::awaitable<json::object> run_proxy_probe_json(Service &service, std::function<json::object()> fn) {
    auto out = std::make_shared<json::object>();
    co_await run_proxy_probe_void(service, [out, fn = std::move(fn)]() mutable { *out = fn(); });
    co_return std::move(*out);
}
bool accepts_gzip(std::string_view header) {
    auto trim = [](std::string_view s) {
        while (!s.empty() && (s.front() == ' ' || s.front() == '\t')) s.remove_prefix(1);
        while (!s.empty() && (s.back() == ' ' || s.back() == '\t')) s.remove_suffix(1);
        return s;
    };
    auto eq_ci = [](std::string_view a, std::string_view b) {
        if (a.size() != b.size()) return false;
        for (std::size_t i = 0; i < a.size(); ++i)
            if (std::tolower(static_cast<unsigned char>(a[i])) !=
                std::tolower(static_cast<unsigned char>(b[i])))
                return false;
        return true;
    };
    auto parse_q = [&](std::string_view params) -> double {
        while (!params.empty()) {
            const auto semi = params.find(';');
            auto part = trim(semi == std::string_view::npos ? params : params.substr(0, semi));
            params = semi == std::string_view::npos ? std::string_view{} : params.substr(semi + 1);
            const auto eq = part.find('=');
            if (eq == std::string_view::npos) continue;
            auto k = trim(part.substr(0, eq));
            if (!eq_ci(k, "q")) continue;
            auto v = trim(part.substr(eq + 1));
            if (v.empty()) return 0.0;
            // RFC 9110 qvalue: 0(.000..999) or 1(.000)
            bool ok = true;
            bool dot = false;
            for (char c : v) {
                if (c == '.') {
                    if (dot) { ok = false; break; }
                    dot = true;
                } else if (c < '0' || c > '9') {
                    ok = false; break;
                }
            }
            if (!ok) return 0.0;
            try {
                return std::stod(std::string(v));
            } catch (...) {
                return 0.0;
            }
        }
        return 1.0;
    };
    std::optional<double> gzip_q;
    std::optional<double> star_q;
    while (!header.empty()) {
        const auto comma = header.find(',');
        auto item = trim(comma == std::string_view::npos ? header : header.substr(0, comma));
        header = comma == std::string_view::npos ? std::string_view{} : header.substr(comma + 1);
        if (item.empty()) continue;
        const auto semi = item.find(';');
        const auto coding = trim(semi == std::string_view::npos ? item : item.substr(0, semi));
        const auto params = semi == std::string_view::npos ? std::string_view{} : item.substr(semi + 1);
        const double q = parse_q(params);
        if (eq_ci(coding, "gzip") || eq_ci(coding, "x-gzip"))
            gzip_q = gzip_q ? std::max(*gzip_q, q) : q;
        else if (coding == "*")
            star_q = star_q ? std::max(*star_q, q) : q;
    }
    if (gzip_q) return *gzip_q > 0.0;
    if (star_q) return *star_q > 0.0;
    return false;
}
struct NextEvent {
    // Empty with `due` unset once generation has finished.
    std::optional<json::object> event;
    // `wake_at` passed before an event or the end arrived.
    bool due = false;
};
net::awaitable<NextEvent> next_event_until(const std::shared_ptr<Work> &work, unsigned queue_seconds,
                                           Clock::time_point wake_at) {
    while (true) {
        // Arm before inspecting the pipe. Producer notifications are posted to
        // this executor, so no notification can be lost before async_wait starts.
        work->wakeup->expires_at(std::min(wake_at, work->pipe->started
                                                       ? Clock::time_point::max()
                                                       : work->queued + std::chrono::seconds(queue_seconds)));
        check_cancel(work->pipe->cancellation.get_token());
        if (auto event = work->pipe->take())
            co_return NextEvent{std::move(event)};
        if (work->pipe->done()) {
            if (auto error = work->pipe->error())
                throw *error;
            co_return NextEvent{};
        }
        if (!work->pipe->started &&
            Clock::now() - work->queued > std::chrono::seconds(queue_seconds)) {
            work->pipe->cancel();
            throw Error(504, "queue_timeout", "Queue wait exceeded limit");
        }
        if (Clock::now() >= wake_at)
            co_return NextEvent{std::nullopt, true};
        boost::system::error_code ec;
        co_await work->wakeup->async_wait(net::redirect_error(net::use_awaitable, ec));
        if (ec && ec != net::error::operation_aborted)
            throw boost::system::system_error(ec);
    }
}
net::awaitable<std::optional<json::object>> next_event(const std::shared_ptr<Work> &work,
                                                       unsigned queue_seconds) {
    co_return (co_await next_event_until(work, queue_seconds, Clock::time_point::max())).event;
}
// Commits a non-streaming response whose JSON body follows in chunks, so a
// keepalive newline can precede it.
net::awaitable<void> write_json_header(beast::tcp_stream &stream, std::string_view origin = {}) {
    http::response<http::empty_body> response(http::status::ok, 11);
    response.set(http::field::server, "ais2api");
    response.set(http::field::content_type, "application/json; charset=utf-8");
    response.set(http::field::cache_control, "no-store");
    response.set("X-Accel-Buffering", "no");
    if (!origin.empty()) {
        response.set(http::field::access_control_allow_origin, origin);
        response.set(http::field::vary, "Origin");
    }
    response.keep_alive(false);
    response.chunked(true);
    http::response_serializer<http::empty_body> header(response);
    stream.expires_after(15s);
    co_await http::async_write_header(stream, header, net::use_awaitable);
    stream.expires_never();
}
net::awaitable<void> write_json_body(beast::tcp_stream &stream, const json::object &object) {
    const auto body = json::serialize(object);
    co_await write_chunk(stream, body, 15s);
    co_await write_chunk_last(stream, 15s);
}
// Which API shape errors and model listings take.
enum class ApiFlavor { gemini, openai, anthropic };
struct ConnectionState {
    Clock::time_point started = Clock::now();
    // SSE headers were sent; errors become stream events.
    bool committed = false;
    // A keepalive JSON response was committed as 200; an error becomes its body.
    bool keepalive_committed = false;
    ApiFlavor flavor = ApiFlavor::gemini;
    bool audit = true;
    bool is_generation = false;
    bool ws_upgraded = false;
    bool keep_alive = false;
    unsigned response_status = 200;
    std::string origin, category = "http", method, route;
    std::unique_ptr<ResponsesStream> responses_stream;
    std::unique_ptr<AnthropicStream> anthropic_stream;
    std::shared_ptr<RequestUsage> usage;
    std::optional<json::object> partial_response;
};
std::string normalize_http_route(std::string_view path) {
    if (path == "/health" || path == "/ready" || path == "/api/acp/v1" ||
        path == "/v1/chat/completions" || path == "/v1/responses" ||
        path == "/v1/messages" || path == "/v1/messages/count_tokens" ||
        path == "/v1/models" || path == "/v1beta/models" ||
        path == "/api/accounts/probe-import" ||
        path == "/userscript/ais2api-cookie.user.js")
        return std::string(path);
    if (path.starts_with("/v1/models/")) return "/v1/models/:model";
    if (path.starts_with("/v1beta/models/")) {
        if (path.ends_with(":generateContent")) return "/v1beta/models/:model:generateContent";
        if (path.ends_with(":streamGenerateContent")) return "/v1beta/models/:model:streamGenerateContent";
        return "/v1beta/models/:model";
    }
    if (path.starts_with("/api/admin/v1/")) {
        const auto sub = path.substr(13);
        static constexpr std::string_view exact_admin[] = {
            "/auth/check", "/auth/password", "/version", "/capabilities", "/status", "/stats",
            "/usage/requests", "/usage/summary", "/usage/timeseries",
            "/pricing", "/pricing/refresh", "/quotas", "/quotas/refresh",
            "/proxies", "/proxies/check",
            "/accounts", "/accounts/active", "/accounts/probe", "/accounts/probe-import", "/accounts/import",
            "/rotation", "/rotation/next", "/rotation/clear-cooldown",
            "/config", "/config/validate", "/config/reload",
            "/keys", "/keys/config", "/models", "/models/refresh",
            "/logs", "/logs/stream", "/logs/sources",
            "/diagnostics", "/diagnostics/export", "/diagnostics/debug-logging", "/service/stop"};
        for (auto known : exact_admin)
            if (sub == known) return "/api/admin/v1" + std::string(known);
        if (sub.starts_with("/usage/requests/")) return "/api/admin/v1/usage/requests/:id";
        if (sub.starts_with("/operations/")) return "/api/admin/v1/operations/:id";
        if (sub.starts_with("/keys/")) return "/api/admin/v1/keys/:id";
        if (sub.starts_with("/accounts/")) {
            const auto tail = sub.substr(10);
            const auto slash = tail.find('/');
            if (slash == std::string_view::npos) return "/api/admin/v1/accounts/:id";
            const auto action = tail.substr(slash + 1);
            if (action == "activate" || action == "fingerprint" ||
                action == "fingerprint/regenerate" || action == "reset" ||
                action == "probe" || action == "detect-email")
                return "/api/admin/v1/accounts/:id/" + std::string(action);
            return "/api/admin/v1/accounts/:id/*";
        }
        return "/api/admin/v1/*";
    }
    return "/*";
}
std::vector<std::string> parse_csv_events(std::string_view text) {
    std::vector<std::string> out;
    if (text.empty()) return out;
    std::size_t pos = 0;
    while (pos <= text.size()) {
        const auto comma = text.find(',', pos);
        const auto part = text.substr(pos, comma == std::string_view::npos ? text.size() - pos : comma - pos);
        if (part.empty()) throw Error(400, "invalid_filter", "events must be comma-separated non-empty names");
        out.emplace_back(part);
        if (comma == std::string_view::npos) break;
        pos = comma + 1;
    }
    return out;
}
std::size_t parse_positive_query_size(std::string_view text, std::size_t max_value, const char *name) {
    std::size_t value = 0;
    const auto parsed = std::from_chars(text.data(), text.data() + text.size(), value);
    if (text.empty() || parsed.ec != std::errc{} || parsed.ptr != text.data() + text.size() ||
        value == 0 || value > max_value)
        throw Error(400, "invalid_limit", std::string(name) + " must be 1.." + std::to_string(max_value));
    return value;
}
json::object client_error(const Error &error, ApiFlavor flavor) {
    return flavor == ApiFlavor::anthropic ? anthropic_error(error) : error_json(error, flavor == ApiFlavor::openai);
}
std::map<std::string, std::string> query_parameters(std::string_view target) {
    std::map<std::string, std::string> result;
    auto begin = target.find('?');
    if (begin == std::string_view::npos) return result;
    auto tail = target.substr(begin + 1);
    while (!tail.empty()) {
        auto end = tail.find('&');
        auto pair = tail.substr(0, end);
        auto eq = pair.find('=');
        auto name = decode_url(pair.substr(0, eq));
        if (!result.emplace(name, eq == std::string_view::npos ? "" : decode_url(pair.substr(eq+1))).second)
            throw Error(400, "bad_query", "Duplicate query parameter");
        if (end == std::string_view::npos) break;
        tail.remove_prefix(end+1);
    }
    return result;
}
// A usage query timestamp, cursor or bucket width.
std::int64_t nonnegative_query_integer(std::string_view text) {
    std::int64_t value = 0;
    auto parsed = std::from_chars(text.data(), text.data() + text.size(), value);
    if (parsed.ec != std::errc{} || parsed.ptr != text.data() + text.size() || value < 0)
        throw Error(400, "invalid_request_query", "Request history timestamps and cursors must be nonnegative integers");
    return value;
}
json::object admin_body(const http::request<http::string_body>& request) {
    if (request.body().empty()) return {};
    auto type = std::string_view(request[http::field::content_type]);
    if (!json_content_type(type))
        throw Error(415, "content_type", "Content-Type must be application/json");
    boost::system::error_code ec;
    auto parsed = json::parse(request.body(), ec);
    if (ec || !parsed.is_object()) throw Error(400, "invalid_json", "Expected a JSON object");
    return std::move(parsed.as_object());
}
std::string admin_token(const http::request_header<>& request) {
    return std::string(bearer_token(request[http::field::authorization]));
}
bool valid_host_port(std::string_view port) {
    if (port.empty() || port.size() > 5) return false;
    unsigned value = 0;
    for (unsigned char ch : port) {
        if (ch < '0' || ch > '9') return false;
        value = value * 10 + (ch - '0');
    }
    return value >= 1 && value <= 65535;
}
std::optional<std::string_view> parse_host_hostname(std::string_view host) {
    if (host.empty() || host.find_first_of("/?#@\\ \t\r\n") != std::string_view::npos)
        return std::nullopt;
    for (unsigned char ch : host)
        if (ch <= 32 || ch >= 127) return std::nullopt;
    if (host.front() == '[') {
        const auto end = host.find(']');
        if (end == std::string_view::npos || end <= 1) return std::nullopt;
        const auto hostname = host.substr(1, end - 1);
        boost::system::error_code ec;
        const auto addr = net::ip::make_address(std::string(hostname), ec);
        if (ec || !addr.is_v6() || hostname.find('%') != std::string_view::npos)
            return std::nullopt;
        const auto rest = host.substr(end + 1);
        if (!rest.empty() && (rest.front() != ':' || !valid_host_port(rest.substr(1))))
            return std::nullopt;
        return hostname;
    }
    if (host.find('[') != std::string_view::npos || host.find(']') != std::string_view::npos)
        return std::nullopt;
    const auto colon = host.find(':');
    const auto hostname = host.substr(0, colon);
    if (colon != std::string_view::npos &&
        (host.find(':', colon + 1) != std::string_view::npos ||
         !valid_host_port(host.substr(colon + 1))))
        return std::nullopt;
    if (hostname.empty()) return std::nullopt;
    return hostname;
}
bool valid_http_origin(std::string_view origin) {
    if (origin.size() > 8 && ascii_equal(origin.substr(0, 8), "https://"))
        return parse_host_hostname(origin.substr(8)).has_value();
    if (origin.size() > 7 && ascii_equal(origin.substr(0, 7), "http://"))
        return parse_host_hostname(origin.substr(7)).has_value();
    return false;
}
bool same_host_origin(std::string_view origin, std::string_view host, bool allow_https) {
    if (!parse_host_hostname(host)) return false;
    if (origin.size() == 7 + host.size() && ascii_equal(origin.substr(0, 7), "http://") &&
        ascii_equal(origin.substr(7), host))
        return true;
    if (allow_https && origin.size() == 8 + host.size() &&
        ascii_equal(origin.substr(0, 8), "https://") && ascii_equal(origin.substr(8), host))
        return true;
    return false;
}
bool allowed_self_host(const Config& config, std::string_view host) {
    const auto parsed = parse_host_hostname(host);
    if (!parsed) return false;
    const auto hostname = *parsed;
    if (ascii_equal(hostname, "localhost") || local_network_address(hostname))
        return true;
    boost::system::error_code bind_ec;
    const auto bind_addr = net::ip::make_address(config.bind, bind_ec);
    if (!bind_ec) {
        if (bind_addr.is_unspecified()) return false;
        boost::system::error_code host_ec;
        const auto host_addr = net::ip::make_address(std::string(hostname), host_ec);
        return !host_ec && host_addr == bind_addr;
    }
    return !config.bind.empty() && ascii_equal(hostname, config.bind);
}
void admin_origin(const Config& config, const http::request_header<>& request,
                  ConnectionState& state) {
    auto origin = std::string(request[http::field::origin]);
    if (origin.empty()) return;
    bool configured = false;
    for (const auto& value : config.admin_origins)
        configured = configured || (value.is_string() && value.as_string() == origin);
    if (configured) {
        state.origin = std::move(origin);
        return;
    }
    const bool single_host = request.count(http::field::host) == 1;
    const auto host = single_host
        ? std::string_view(request[http::field::host].data(), request[http::field::host].size())
        : std::string_view{};
    bool same_origin = false;
    if (config.admin_key_is_default()) {
        same_origin = single_host && allowed_self_host(config, host) &&
                      same_host_origin(origin, host, false);
    } else if (const auto fetch_site = request["Sec-Fetch-Site"]; !fetch_site.empty()) {
        same_origin = request.count("Sec-Fetch-Site") == 1 &&
                      ascii_equal(std::string_view(fetch_site.data(), fetch_site.size()),
                                  "same-origin") &&
                      valid_http_origin(origin);
    } else {
        same_origin = single_host && same_host_origin(origin, host, true);
    }
    if (!same_origin) throw Error(403, "admin_origin", "Management origin is not allowed");
}
bool is_inference_path(std::string_view path) {
    return path == "/v1/models" || path.starts_with("/v1/models/") ||
           path == "/v1/chat/completions" || path == "/v1/responses" ||
           path == "/v1/messages" || path == "/v1/messages/count_tokens" ||
           path == "/v1beta/models" || path.starts_with("/v1beta/models/");
}
void api_origin(const Config &config, const http::request_header<> &request,
                ConnectionState &state) {
    const auto raw = request[http::field::origin];
    if (raw.empty())
        return;
    const std::string_view origin(raw.data(), raw.size());
    bool wildcard = false;
    for (const auto &value : config.api_origins) {
        if (!value.is_string())
            continue;
        const std::string_view entry(value.as_string().data(), value.as_string().size());
        if (entry == "*")
            wildcard = true;
        else if (entry == origin) {
            state.origin = std::string(origin);
            return;
        }
    }
    if (wildcard)
        state.origin = "*";
}
// Admission limits total live request bytes before reading bodies. Browser/JSON
// objects have separate bounds, and the scheduler admits one generation at once.
std::atomic<std::size_t> admitted_bytes{0};
struct Admission {
    std::size_t bytes = 0;
    Admission() = default;
    Admission(const Admission &) = delete;
    Admission &operator=(const Admission &) = delete;
    ~Admission() { release(); }
    bool reserve(std::size_t n, std::size_t budget) {
        if (n <= bytes) {
            shrink(n);
            return true;
        }
        const std::size_t delta = n - bytes;
        const std::size_t ceiling = budget <= std::numeric_limits<std::size_t>::max() - 65536
                                        ? budget + 65536
                                        : std::numeric_limits<std::size_t>::max();
        auto current = admitted_bytes.load(std::memory_order_relaxed);
        do {
            if (current >= ceiling || delta > ceiling - current)
                return false;
        } while (!admitted_bytes.compare_exchange_weak(
            current, current + delta, std::memory_order_acq_rel, std::memory_order_relaxed));
        bytes += delta;
        return true;
    }
    void shrink(std::size_t new_bytes) {
        if (new_bytes >= bytes) return;
        const std::size_t delta = bytes - new_bytes;
        admitted_bytes.fetch_sub(delta);
        bytes = new_bytes;
    }
    void release() {
        if (!bytes) return;
        admitted_bytes.fetch_sub(bytes);
        bytes = 0;
    }
};
bool is_direct_local_admin_request(const Config &config, std::string_view peer_ip,
                                   const http::request_header<> &request) {
    const auto host = request[http::field::host];
    return !peer_ip.empty() && local_network_address(peer_ip) &&
           request.count(http::field::host) == 1 &&
           allowed_self_host(config, std::string_view(host.data(), host.size())) &&
           request.find("X-Forwarded-For") == request.end() &&
           request.find("Forwarded") == request.end() &&
           request.find("X-Real-IP") == request.end();
}
void check_default_admin_access(const Config &config, const beast::tcp_stream &stream,
                                const http::request_header<> &request,
                                std::string_view admin_path) {
    boost::system::error_code peer_error;
    const auto peer = stream.socket().remote_endpoint(peer_error);
    const std::string peer_ip = peer_error ? std::string{} : peer.address().to_string();
    if (peer_error || !is_direct_local_admin_request(config, peer_ip, request))
        throw Error(403, "admin_default_password_remote",
                    "The default management password only works from this machine or a local network");
    if (!(request.method() == http::verb::get && admin_path == "/auth/check") &&
        !(request.method() == http::verb::post && admin_path == "/auth/password"))
        throw Error(403, "admin_password_change_required",
                    "Change the default management password before using the management API");
}
net::awaitable<void> handle_admin(beast::tcp_stream& stream, Service& service,
    ConnectionState& state, const http::request<http::string_body>& request, std::string path) {
    state.category = "management";
    const auto snap = service.config_snapshot();
    const auto &cfg = snap->cfg;
    if (!cfg.admin_http_enabled) throw Error(403, "admin_http_disabled", "HTTP management is disabled");
    if (cfg.admin_key.empty()) throw Error(403, "admin_disabled", "Set admin_key to enable management API");
    admin_origin(cfg, request, state);
    if (request.method() == http::verb::options) {
        state.response_status = 204;
        http::response<http::empty_body> response(http::status::no_content, 11);
        if (!state.origin.empty()) response.set(http::field::access_control_allow_origin, state.origin);
        response.set(http::field::vary, "Origin");
        response.set(http::field::access_control_allow_methods, "GET, POST, PATCH, PUT, DELETE, OPTIONS");
        response.set(http::field::access_control_allow_headers, "Authorization, Content-Type, Last-Event-ID");
        response.set(http::field::cache_control, "no-store");
        response.keep_alive(false);
        stream.expires_after(15s);
        co_await http::async_write(stream, response, net::use_awaitable);
        co_return;
    }
    const auto token = admin_token(request);
    if (!snap->authenticate_admin(token)) throw Error(401, "admin_authentication", "A valid management Bearer key is required");
    auto method = request.method();
    const bool get = method == http::verb::get, post = method == http::verb::post;
    if (cfg.admin_key_is_default())
        check_default_admin_access(cfg, stream, request, path);
    auto query = query_parameters(std::string_view(request.target()));
    auto parameter = [&](const char* key, std::string fallback = {}) {
        auto it = query.find(key); return it == query.end() ? fallback : it->second;
    };
    auto limit_value = parameter("limit", "100");
    std::size_t limit = 0;
    auto parsed = std::from_chars(limit_value.data(), limit_value.data()+limit_value.size(), limit);
    if (parsed.ec != std::errc{} || parsed.ptr != limit_value.data()+limit_value.size() || !limit || limit > 500)
        throw Error(400, "invalid_limit", "limit must be 1..500");
    json::object result, command;
    unsigned status = 200;
    if (get && (path == "/logs" || path == "/logs/stream")) {
        state.audit = false; // Reading logs must never generate an endless stream of read logs.
        const bool has_explicit_cursor =
            query.contains("cursor") || request.find("Last-Event-ID") != request.end();
        auto cursor = parameter("cursor", "0");
        if (!query.contains("cursor") && request.find("Last-Event-ID") != request.end())
            cursor = std::string(request["Last-Event-ID"]);
        auto source = parameter("source");
        const bool use_journal = source.empty() || source == "journal";

        std::optional<std::size_t> tail;
        if (query.contains("tail")) {
            if (!use_journal)
                throw Error(400, "invalid_filter", "tail is only supported for the structured journal");
            if (has_explicit_cursor)
                throw Error(400, "invalid_cursor", "tail cannot be combined with cursor");
            tail = parse_positive_query_size(parameter("tail"), logs::Journal::max_tail_limit, "tail");
        }
        std::optional<std::size_t> tail_bytes;
        if (query.contains("tail_bytes")) {
            if (use_journal)
                throw Error(400, "invalid_filter", "tail_bytes is only supported for raw log sources");
            if (has_explicit_cursor)
                throw Error(400, "invalid_cursor", "tail_bytes cannot be combined with cursor");
            tail_bytes = parse_positive_query_size(parameter("tail_bytes"), 1048576, "tail_bytes");
        }
        logs::LogFilter filter;
        filter.min_level = parameter("min_level");
        filter.events = parse_csv_events(parameter("events"));
        filter.request_id = parameter("request_id");
        filter.account_id = parameter("account_id");
        filter.query = parameter("q");
        if (!filter.empty()) {
            if (!use_journal)
                throw Error(400, "invalid_filter", "Journal filters are not supported for raw log sources");
            logs::validate_filter(filter);
        }

        auto data_dir = cfg.data_dir;
        auto batch = co_await run_bg_json(
            service, [&service, use_journal, tail, cursor, limit, filter, data_dir, source, tail_bytes] {
                if (use_journal)
                    return tail ? service.journal().read_tail(*tail, filter)
                                : service.journal().read(cursor, limit, filter);
                return read_log_source(data_dir, source, cursor, 49152, tail_bytes);
            }); // Validate cursor/source/filter before committing SSE headers.
        if (path == "/logs") {
            co_await send_json(stream, 200, batch, state.origin);
            co_return;
        }
        http::response<http::empty_body> response(http::status::ok, 11);
        response.set(http::field::content_type, "text/event-stream; charset=utf-8");
        response.set(http::field::cache_control, "no-store");
        response.set("X-Accel-Buffering", "no");
        if (!state.origin.empty()) response.set(http::field::access_control_allow_origin, state.origin);
        response.set(http::field::vary, "Origin");
        response.chunked(true); response.keep_alive(false);
        http::response_serializer<http::empty_body> serializer(response);
        stream.expires_after(15s);
        co_await http::async_write_header(stream, serializer, net::use_awaitable);
        stream.expires_never();
        state.committed = true;
        auto executor = co_await net::this_coro::executor;
        auto wait_timer = std::make_shared<net::steady_timer>(executor);
        auto dirty = std::make_shared<std::atomic<bool>>(false);
        struct Unsubscribe {
            logs::Journal &journal;
            logs::Journal::NotifyId id = 0;
            ~Unsubscribe() {
                if (id) journal.unsubscribe_notify(id);
            }
        } unsub{service.journal()};
        if (use_journal) {
            std::weak_ptr<net::steady_timer> weak_timer = wait_timer;
            unsub.id = service.journal().subscribe_notify([executor, weak_timer, dirty] {
                dirty->store(true, std::memory_order_release);
                net::post(executor, [weak_timer] {
                    if (auto timer = weak_timer.lock()) timer->cancel();
                });
            });
        }
        auto heartbeat = Clock::now();
        while (!service.stopping()) {
            if (!service.config_snapshot()->authenticate_admin(token)) break;
            const auto next = string_or(batch, "next_cursor");
            const bool has_data = use_journal
                ? (batch.if_contains("entries") && batch.at("entries").is_array() &&
                   !batch.at("entries").as_array().empty())
                : !string_or(batch, "data").empty();
            if (has_data || Clock::now() - heartbeat >= 5s) {
                auto message = has_data
                                   ? "id: " + next + "\nevent: logs\ndata: " + json::serialize(batch) + "\n\n"
                                   : ": heartbeat\n\n";
                co_await write_chunk(stream, message, 15s);
                stream.expires_never();
                heartbeat = Clock::now();
            }
            if (!next.empty()) cursor = next;
            if (!bool_or(batch, "has_more")) {
                if (use_journal) {
                    if (!dirty->exchange(false, std::memory_order_acquire)) {
                        const auto elapsed_hb = Clock::now() - heartbeat;
                        const auto wait_for = elapsed_hb >= 5s ? 1ms : (5s - elapsed_hb);
                        wait_timer->expires_after(wait_for);
                        boost::system::error_code wait_ec;
                        co_await wait_timer->async_wait(net::redirect_error(net::use_awaitable, wait_ec));
                        if (wait_ec && wait_ec != net::error::operation_aborted) break;
                    }
                    dirty->store(false, std::memory_order_release);
                } else {
                    wait_timer->expires_after(200ms);
                    boost::system::error_code wait_ec;
                    co_await wait_timer->async_wait(net::redirect_error(net::use_awaitable, wait_ec));
                    if (wait_ec && wait_ec != net::error::operation_aborted) break;
                }
            }
            if (service.stopping() || !service.config_snapshot()->authenticate_admin(token)) break;
            batch = co_await run_bg_json(service, [&service, use_journal, cursor, limit, filter, data_dir, source] {
                return use_journal ? service.journal().read(cursor, limit, filter)
                                   : read_log_source(data_dir, source, cursor);
            });
        }
        co_await write_chunk_last(stream, 15s);
        co_return;
    }
    if (get && path == "/auth/check") result = {{"authenticated", true}, {"api_version", "v1"},
        {"password_change_required", cfg.admin_key_is_default()}};
    else if (post && path == "/auth/password") {
        const auto body = admin_body(request);
        if (body.size() != 1 || !body.contains("password") || !body.at("password").is_string())
            throw Error(400, "invalid_password", "Expected only a string password");
        command = {{"command", "admin.password"}, {"password", body.at("password")}};
    }
    else if (get && path == "/version")
        result = {{"version", version()}, {"build_mode", build_mode()}, {"management_api", "v1"},
                  {"backends", json::object{{"spidermonkey", spidermonkey_available()}}}};
    else if (get && path == "/capabilities") result = {
        {"api_version", "v1"}, {"accounts", true}, {"rotation", true}, {"stats", true},
        {"config", true}, {"keys", "config_and_managed"}, {"diagnostics", true},
        {"logs", json::object{{"history", true}, {"sse", true}, {"resume", true},
            {"tail_mode", true}, {"server_filter", true}, {"push", true},
            {"retention", "until_explicit_local_deletion"}, {"poll_ms", 200}}}};
    else if (get && path == "/status")
        result = co_await run_bg_json(service, [&service] { return service.control({{"command", "status"}}); });
    else if (get && path == "/stats")
        result = co_await run_bg_json(service, [&service] { return service.control({{"command", "stats"}}); });
    else if (get && (path == "/usage/requests" || path == "/usage/summary")) {
        if (path == "/usage/summary" && (query.contains("before") || query.contains("snapshot") || query.contains("limit")))
            throw Error(400, "invalid_request_query", "Summary queries do not accept pagination");
        for (auto &[key, value] : query)
            if (key != "from" && key != "to" && key != "before" && key != "snapshot" && key != "limit" &&
                key != "model" && key != "account" && key != "status" && key != "id" && !(path == "/usage/summary" && key == "scope"))
                throw Error(400, "invalid_request_query", "Unknown request history filter");
        auto number = [&](const char *key) { return nonnegative_query_integer(parameter(key, "0")); };
        RequestQuery filter;
        auto scope = parameter("scope");
        if (!scope.empty() && scope != "lifetime" && scope != "filtered")
            throw Error(400, "invalid_request_query", "scope must be lifetime or filtered");
        filter.cumulative = scope == "lifetime";
        filter.from = number("from"); filter.to = number("to"); filter.before = number("before"); filter.snapshot = number("snapshot");
        filter.limit = static_cast<unsigned>(limit); filter.model = parameter("model"); filter.account = parameter("account");
        filter.status = parameter("status"); filter.id = parameter("id");
        const bool is_requests = path == "/usage/requests";
        const bool empty_query = query.empty();
        result = co_await run_bg_json(service, [&service, is_requests, empty_query, filter = std::move(filter)] {
            return is_requests ? service.store().requests(filter)
                               : service.store().stats(empty_query ? std::nullopt
                                                                   : std::optional<RequestQuery>(filter));
        });
    }
    else if (get && path == "/usage/timeseries") {
        for (auto &[key, value] : query)
            if (key != "from" && key != "to" && key != "model" && key != "account" && key != "bucket_seconds")
                throw Error(400, "invalid_request_query", "Unknown time series filter");
        RequestQuery filter;
        filter.from = nonnegative_query_integer(parameter("from", "0"));
        filter.to = nonnegative_query_integer(parameter("to", "0"));
        filter.model = parameter("model"); filter.account = parameter("account");
        const auto bucket_seconds = nonnegative_query_integer(parameter("bucket_seconds", "3600"));
        result = co_await run_bg_json(service, [&service, filter = std::move(filter), bucket_seconds] {
            return service.store().usage_timeseries(filter, bucket_seconds);
        });
    }
    else if (get && path.starts_with("/usage/requests/")) {
        auto request_id = decode_url(path.substr(16));
        result = co_await run_bg_json(service, [&service, request_id = std::move(request_id)] {
            return service.store().request(request_id);
        });
    }
    else if (get && path == "/pricing") result = service.prices().status();
    else if (post && path == "/pricing/refresh") {
        if (!admin_body(request).empty()) throw Error(400, "invalid_price_refresh", "Price refresh takes an empty object");
        result = co_await run_bg_json(service, [&service] {
            service.prices().refresh();
            return service.prices().status();
        });
        status = 202;
    }
    else if (get && path == "/quotas") result = service.quotas().status();
    else if (post && path == "/quotas/refresh") {
        if (!admin_body(request).empty()) throw Error(400, "invalid_quota_refresh", "Quota refresh takes an empty object");
        result = co_await run_bg_json(service, [&service] {
            service.quotas().refresh();
            return service.quotas().status();
        });
        status = 202;
    }
    else if (get && path == "/proxies") {
        result = co_await run_bg_json(service, [&service] { return service.proxies_status(); });
    }
    else if (post && path == "/proxies/check") {
        const auto body = admin_body(request);
        std::optional<std::string> proxy_id;
        for (const auto &field : body) {
            if (field.key() != "proxy_id")
                throw Error(400, "invalid_command", "Unknown proxy check field");
            if (!field.value().is_string())
                throw Error(400, "invalid_command", "proxy_id must be a string");
            if (!field.value().as_string().empty())
                proxy_id = std::string(field.value().as_string().data(),
                                       field.value().as_string().size());
        }
        const auto id_view = proxy_id ? std::optional<std::string_view>(*proxy_id) : std::nullopt;
        auto lease = service.acquire_manual_full_check(id_view);
        result = co_await run_proxy_probe_json(
            service, [&service, proxy_id = std::move(proxy_id), lease = std::move(lease)]() mutable {
                auto guard = std::move(lease);
                return service.proxies_check(
                    proxy_id ? std::optional<std::string_view>(*proxy_id) : std::nullopt,
                    service.probe_stop_token());
            });
    }
    else if (method == http::verb::delete_ && path == "/stats") command = {{"command", "stats.reset"}};
    else if (get && path == "/accounts") command = {{"command", "accounts.list"}};
    else if (get && path == "/accounts/active") {
        result = service.control({{"command", "rotation.status"}});
        result["active_generation_account_id"] = service.control({{"command", "status"}}).at("active_generation_account_id");
    }
    else if (get && path == "/rotation") command = {{"command", "rotation.status"}};
    else if (post && path == "/rotation/next") command = {{"command", "rotation.next"}};
    else if (post && path == "/rotation/clear-cooldown") {
        command = admin_body(request); command["command"] = "rotation.clear";
    }
    else if (get && path == "/config") command = {{"command", "config.show"}};
    else if (method == http::verb::patch && path == "/config") {
        auto body = admin_body(request);
        bool confirm_lockout = parameter("confirm_remote_lockout") == "true";
        if (const auto *c = body.if_contains("confirm_remote_lockout")) {
            if (!c->is_bool())
                throw Error(400, "invalid_config", "confirm_remote_lockout must be boolean");
            confirm_lockout = confirm_lockout || c->as_bool();
            body.erase("confirm_remote_lockout");
        }
        command = {{"command", "config.patch"},
                   {"patch", std::move(body)},
                   {"remote", true},
                   {"confirm_remote_lockout", confirm_lockout}};
    }
    else if (post && path == "/config/validate") {
        auto body = admin_body(request);
        if (const auto *c = body.if_contains("confirm_remote_lockout")) {
            if (!c->is_bool())
                throw Error(400, "invalid_config", "confirm_remote_lockout must be boolean");
            body.erase("confirm_remote_lockout");
        }
        command = {{"command", "config.validate_patch"}, {"patch", std::move(body)}};
    }
    else if (post && path == "/config/reload") command = {{"command", "config.reload"}};
    else if (get && path == "/keys") {
        result = service.control({{"command", "keys.list"}});
        auto& keys = result.at("keys").as_array();
        for (auto& key : service.store().managed_keys()) {
            key.as_object()["source"] = "managed"; keys.push_back(std::move(key));
        }
        // Adding object fields can relocate the keys value and invalidate this reference.
        const bool configured = !keys.empty();
        result["source"] = "config_and_managed";
        result["config_key_configured"] = !cfg.api_key.empty();
        result["configured"] = configured;
    }
    else if (post && path == "/keys") {
        const auto body = admin_body(request);
        if (body.size() != 1 || !body.contains("name") || !body.at("name").is_string())
            throw Error(400, "invalid_key", "Expected a string name");
        result = service.store().create_managed_key(string_or(body, "name")); status = 201;
    }
    else if ((method == http::verb::put || method == http::verb::delete_) && path == "/keys/config") {
        auto body = method == http::verb::delete_ ? json::object{{"api_key", ""}} : admin_body(request);
        if (body.size() != 1 || !body.contains("api_key")) throw Error(400, "invalid_key", "Expected only api_key");
        command = {{"command", "config.patch"}, {"patch", body}};
    }
    else if (path.starts_with("/keys/") && (method == http::verb::patch || method == http::verb::delete_)) {
        auto id = decode_url(path.substr(6));
        if (method == http::verb::patch) {
            const auto body = admin_body(request);
            if (body.size()!=1 || !body.contains("name") || !body.at("name").is_string())
                throw Error(400, "invalid_key", "Expected a string name");
            service.store().rename_managed_key(id, string_or(body, "name"));
        } else service.store().revoke_managed_key(id);
        result = {{"ok", true}};
    }
    else if (get && path == "/models") result = service.model_catalog();
    else if (post && path == "/models/refresh") command = {{"command", "models.list"}};
    else if (post && path == "/accounts/probe") { command = {{"command", "accounts.probe"}}; }
    else if (post && path == "/accounts/import") {
        command = admin_body(request); command["command"] = "accounts.import";
    }
    else if (get && path.starts_with("/operations/")) command = {{"command", "operation.status"}, {"id", path.substr(12)}};
    else if (method == http::verb::delete_ && path.starts_with("/operations/")) {
        (void)service.control({{"command", "operation.status"}, {"id", path.substr(12)}});
        service.forget_operation(path.substr(12)); result = {{"ok", true}};
    }
    else if (path.starts_with("/accounts/")) {
        auto tail = path.substr(10); auto slash = tail.find('/');
        auto id = decode_url(tail.substr(0, slash));
        auto action = slash == std::string::npos ? "" : tail.substr(slash+1);
        command = {{"id", id}};
        if (method == http::verb::delete_ && action.empty()) command["command"] = "accounts.remove";
        else if (method == http::verb::patch && action.empty()) {
            command = admin_body(request); command["id"] = id; command["command"] = "accounts.update";
        }
        else if (post && action == "activate") command["command"] = "accounts.select";
        else if (get && action == "fingerprint") command["command"] = "accounts.fingerprint";
        else if (method == http::verb::patch && action == "fingerprint") {
            command = admin_body(request); command["id"] = id; command["command"] = "accounts.fingerprint.update";
        }
        else if (post && action == "fingerprint/regenerate") command["command"] = "accounts.fingerprint.regenerate";
        else if (post && action == "reset") command["command"] = "accounts.reset";
        else if (post && (action == "probe" || action == "detect-email")) command["command"] = "accounts.probe";
        else throw Error(404, "route_not_found", "Unknown management route or method");
    }
    else if (get && path == "/logs/sources") {
        state.audit = false;
        auto data_dir = cfg.data_dir;
        result = co_await run_bg_json(service, [data_dir = std::move(data_dir)] { return log_sources(data_dir); });
    }
    else if (get && path == "/diagnostics") {
        auto data_dir = cfg.data_dir;
        result = co_await run_bg_json(service, [&service, data_dir = std::move(data_dir)] {
            return json::object{
                {"version", version()},
                {"build_mode", build_mode()},
                {"status", service.control({{"command", "status"}})},
                {"browser", service.control({{"command", "browser.diagnostics"}})},
                {"runtime", service.control({{"command", "runtime.summary"}})},
                {"config", service.control({{"command", "config.show"}})},
                {"stats", service.control({{"command", "stats"}})},
                {"events", service.control({{"command", "diagnostics.events"}})},
                {"proxy_pool", service.control({{"command", "proxy_pool.summary"}})},
                {"debug_logging", service.control({{"command", "diagnostics.debug_logging"}})},
                {"logs", log_sources(data_dir)},
                {"google_verified", false}};
        });
    }
    // The report users attach to bug reports holds allowlisted fields only.
    else if (post && path == "/diagnostics/export")
        result = co_await run_bg_json(service, [&service] { return service.control({{"command", "diagnostics.report"}}); });
    else if (post && path == "/diagnostics/debug-logging") {
        const auto body = admin_body(request);
        if (body.contains("command"))
            throw Error(400, "invalid_request", "Unknown field: command");
        if (!body.contains("enabled") || !body.at("enabled").is_bool())
            throw Error(400, "invalid_request", "enabled boolean is required");
        command = body;
        command["command"] = "diagnostics.debug_logging";
    }
    else if (post && path == "/service/stop") {
        state.response_status = 202;
        co_await send_json(stream, 202, {{"status", "stopping"}}, state.origin);
        service.stop(); co_return;
    }
    else throw Error(404, "route_not_found", "Unknown management route or method");
    if (!command.empty()) {
        result = service.control(command);
        if (result.contains("operation_id")) status = 202;
    }
    state.response_status = status;
    co_await send_json(stream, status, result, state.origin);
}
void set_flavor(const http::request_header<> &head, std::string_view path, ConnectionState &state) {
    // Anthropic clients send anthropic-version, which also selects the
    // Anthropic model list on the shared /v1/models route.
    if (path.starts_with("/v1/messages") ||
        (path.starts_with("/v1/models") && head.find("anthropic-version") != head.end()))
        state.flavor = ApiFlavor::anthropic;
    else if (path.starts_with("/v1/"))
        state.flavor = ApiFlavor::openai;
}
bool is_admin_body_route(http::verb method, std::string_view path) {
    if (method == http::verb::post) {
        if (path == "/auth/password" || path == "/pricing/refresh" || path == "/quotas/refresh" ||
            path == "/proxies/check" ||
            path == "/rotation/next" || path == "/rotation/clear-cooldown" ||
            path == "/config/validate" || path == "/config/reload" ||
            path == "/keys" || path == "/models/refresh" ||
            path == "/accounts/probe" || path == "/accounts/import" ||
            path == "/diagnostics/export" || path == "/diagnostics/debug-logging" ||
            path == "/service/stop")
            return true;
        if (path.starts_with("/accounts/")) {
            auto tail = path.substr(10);
            auto slash = tail.find('/');
            if (slash != std::string_view::npos) {
                auto action = tail.substr(slash + 1);
                return action == "activate" || action == "fingerprint/regenerate" ||
                       action == "reset" || action == "probe" || action == "detect-email";
            }
        }
        return false;
    }
    if (method == http::verb::patch) {
        if (path == "/config" || path.starts_with("/keys/"))
            return true;
        if (path.starts_with("/accounts/")) {
            auto tail = path.substr(10);
            auto slash = tail.find('/');
            return slash == std::string_view::npos || tail.substr(slash + 1) == "fingerprint";
        }
        return false;
    }
    if (method == http::verb::put)
        return path == "/keys/config";
    return false;
}
void preflight_large_request(const beast::tcp_stream &stream, Service &service, const Config &cfg,
                             ConnectionState &state, const http::request_header<> &head,
                             std::optional<std::uint64_t> claimed) {
    const std::string target(head.target().data(), head.target().size());
    const auto path = normalize_gemini_path(std::string_view(target).substr(0, target.find('?')));
    set_flavor(head, path, state);
    const auto method = head.method();
    if (path == "/api/accounts/probe-import" || path == "/api/admin/v1/accounts/probe-import") {
        if (method != http::verb::post) {
            if (path == "/api/admin/v1/accounts/probe-import" && method == http::verb::options)
                throw Error(413, "request_limit", "This route does not accept a large request body");
            throw Error(404, "route_not_found", "Route is not implemented");
        }
        const bool admin = path.starts_with("/api/admin/");
        if (admin) {
            if (!cfg.admin_http_enabled)
                throw Error(403, "admin_http_disabled", "HTTP management is disabled");
            admin_origin(cfg, head, state);
            state.category = "management";
        }
        if ((admin ? cfg.admin_key : cfg.cookie_import_key).empty())
            throw Error(403, admin ? "admin_disabled" : "cookie_import_disabled",
                        admin ? "Set admin_key in config.json to enable management API"
                              : "Set cookie_import_key in config.json to enable userscript import");
        const auto provided = bearer_token(head[http::field::authorization]);
        const auto principal =
            admin ? cfg.authenticate_admin(provided) : cfg.authenticate_cookie_import(provided);
        if (!principal)
            throw Error(401, admin ? "admin_authentication" : "cookie_import_authentication",
                        admin ? "A valid management key is required"
                              : "A valid Cookie import key is required");
        if (admin && cfg.admin_key_is_default())
            throw Error(403, "admin_password_change_required",
                        "Change the default management password before using the management API");
        const auto origin = head[http::field::origin];
        if (!admin && !origin.empty() && origin != "https://aistudio.google.com")
            throw Error(403, "cookie_import_origin",
                        "Cookie import requires the AI Studio userscript");
        if (!json_content_type(std::string_view(head[http::field::content_type])))
            throw Error(415, "content_type", "Content-Type must be application/json");
        return;
    }
    if (path == "/api/acp/v1") {
        state.category = "management";
        if (!cfg.admin_http_enabled)
            throw Error(403, "admin_http_disabled", "HTTP management is disabled");
        if (cfg.admin_key.empty())
            throw Error(403, "admin_disabled", "Set admin_key to enable management API");
        throw Error(413, "request_limit", "This route does not accept a large request body");
    }
    if (path.starts_with("/api/admin/v1/")) {
        state.category = "management";
        if (!cfg.admin_http_enabled)
            throw Error(403, "admin_http_disabled", "HTTP management is disabled");
        if (cfg.admin_key.empty())
            throw Error(403, "admin_disabled", "Set admin_key to enable management API");
        admin_origin(cfg, head, state);
        if (!cfg.authenticate_admin(admin_token(head)))
            throw Error(401, "admin_authentication", "A valid management Bearer key is required");
        const auto admin_path = std::string_view(path).substr(13);
        if (cfg.admin_key_is_default())
            check_default_admin_access(cfg, stream, head, admin_path);
        if (!is_admin_body_route(method, admin_path)) {
            if (method == http::verb::get || method == http::verb::head ||
                method == http::verb::delete_ || method == http::verb::options)
                throw Error(413, "request_limit", "This route does not accept a large request body");
            throw Error(404, "route_not_found", "Unknown management route or method");
        }
        return;
    }
    if (is_inference_path(path))
        api_origin(cfg, head, state);
    const bool generation =
        method == http::verb::post &&
        (path == "/v1/chat/completions" || path == "/v1/responses" || path == "/v1/messages" ||
         path == "/v1/messages/count_tokens" ||
         (path.starts_with("/v1beta/models/") &&
          (path.ends_with(":generateContent") || path.ends_with(":streamGenerateContent"))));
    if (!generation) {
        if (method == http::verb::get || method == http::verb::head || method == http::verb::options)
            throw Error(413, "request_limit", "This route does not accept a large request body");
        throw Error(404, "route_not_found", "Route is not implemented");
    }
    if (!service.authenticate_generation(token_from(head)))
        throw Error(401, "authentication", "A valid API key is required");
    if (!json_content_type(std::string_view(head[http::field::content_type])))
        throw Error(415, "content_type", "Content-Type must be application/json");
}
net::awaitable<void> handle(beast::tcp_stream &stream, beast::flat_buffer &input,
                            Service &service, ConnectionState &state, acp::AcpServer *acp_server,
                            std::shared_ptr<ConnectionSlot> &slot,
                            std::chrono::seconds header_timeout, bool can_keep_alive) {
    const auto snap = service.config_snapshot();
    const auto &cfg = snap->cfg;
    http::request_parser<http::string_body> parser;
    parser.header_limit(16384);
    parser.body_limit(cfg.limits.request_bytes);
    stream.expires_after(header_timeout);
    co_await http::async_read_header(stream, input, parser, net::use_awaitable);
    stream.expires_after(std::chrono::seconds(cfg.limits.http_read_seconds));
    state.method = std::string(parser.get().method_string());
    {
        std::string_view raw_target(parser.get().target());
        auto raw_path = normalize_gemini_path(raw_target.substr(0, raw_target.find('?')));
        state.route = normalize_http_route(raw_path);
    }
    auto claimed = parser.content_length();
    if (claimed && *claimed > cfg.limits.request_bytes)
        throw Error(413, "request_limit", "Request exceeds configured size limit");
    if (parser.get().find(http::field::content_encoding) != parser.get().end())
        throw Error(415, "content_encoding", "Compressed request bodies are not supported");
    const std::size_t reservation = claimed
        ? static_cast<std::size_t>(*claimed)
        : (parser.chunked() ? std::min<std::size_t>(cfg.limits.request_bytes, 4 * 1024 * 1024) : 0);
    if (reservation > 65536)
        preflight_large_request(stream, service, cfg, state, parser.get(),
                                claimed ? std::optional<std::uint64_t>(*claimed) : std::nullopt);
    Admission admission;
    if (!admission.reserve(reservation * 4 + 65536, cfg.limits.admission_memory_bytes))
        throw Error(429, "memory_budget", "Request admission memory budget is exhausted");
    co_await http::async_read(stream, input, parser, net::use_awaitable);
    stream.expires_never();
    auto request = parser.release();
    if (request.body().empty() &&
        (request.method() == http::verb::get || request.method() == http::verb::head ||
         request.method() == http::verb::options)) {
        admission.release();
    } else {
        const std::size_t actual_budget = request.body().size() * 4 + 65536;
        if (!admission.reserve(actual_budget, cfg.limits.admission_memory_bytes))
            throw Error(429, "memory_budget", "Request admission memory budget is exhausted");
    }
    std::string target(request.target());
    auto path = normalize_gemini_path(std::string_view(target).substr(0, target.find('?')));
    set_flavor(request, path, state);
    if (path == "/api/acp/v1") {
        state.category = "management";
        const auto live_cfg = service.config();
        if (!live_cfg.admin_http_enabled)
            throw Error(403, "admin_http_disabled", "HTTP management is disabled");
        if (live_cfg.admin_key.empty())
            throw Error(403, "admin_disabled", "Set admin_key to enable management API");
        if (request.find(http::field::origin) != request.end())
            admin_origin(live_cfg, request, state);
        boost::system::error_code peer_ec;
        const auto peer = stream.socket().remote_endpoint(peer_ec);
        const std::string peer_ip = peer_ec ? std::string{} : peer.address().to_string();
        const bool direct_local =
            !peer_ec && is_direct_local_admin_request(live_cfg, peer_ip, request);
        if (live_cfg.admin_key_is_default() && !direct_local)
            throw Error(403, "admin_default_password_remote",
                        "The default management password only works from this machine or a local network");
        if (!beast::websocket::is_upgrade(request))
            throw Error(426, "upgrade_required", "ACP v2 requires a WebSocket upgrade");
        if (!acp_server || !acp_server->can_accept_websocket())
            throw Error(429, "acp_too_many_sessions",
                        "Maximum concurrent ACP WebSocket sessions reached");
        admission.release();
        slot.reset();
        state.ws_upgraded = true;
        state.audit = false;
        acp_server->accept_websocket(std::move(stream), std::move(request), peer_ip, direct_local);
        co_return;
    }
    if (request.method() == http::verb::get || request.method() == http::verb::head) {
        if (cfg.admin_http_enabled) {
            if (auto asset = webui::find(path)) {
                state.route = "/webui/*";
                state.audit = false;
                const bool has_gzip = !asset->gzip_body.empty();
                const bool use_gzip =
                    has_gzip && accepts_gzip(std::string_view(request[http::field::accept_encoding]));
                const std::string_view payload = use_gzip ? asset->gzip_body : asset->body;
                http::response<http::empty_body> response(http::status::ok, request.version());
                response.set(http::field::server, "ais2api");
                response.set(http::field::content_type, asset->content_type);
                response.set(http::field::cache_control, asset->immutable ? "public, max-age=31536000, immutable" : "no-cache");
                response.set("X-Content-Type-Options", "nosniff");
                response.set("X-Frame-Options", "DENY");
                response.set("Referrer-Policy", "no-referrer");
                response.set("Content-Security-Policy",
                    "default-src 'self'; connect-src 'self' http: https:; img-src 'self' data:; "
                    "style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'");
                if (has_gzip) response.set(http::field::vary, "Accept-Encoding");
                if (use_gzip) response.set(http::field::content_encoding, "gzip");
                const bool keep = can_keep_alive && request.keep_alive();
                response.keep_alive(keep);
                response.content_length(payload.size());
                http::response_serializer<http::empty_body> serializer(response);
                stream.expires_after(15s);
                co_await http::async_write_header(stream, serializer, net::use_awaitable);
                if (request.method() == http::verb::get && !payload.empty())
                    co_await net::async_write(stream, net::buffer(payload.data(), payload.size()),
                                              net::use_awaitable);
                state.keep_alive = keep;
                co_return;
            }
        }
    }
    if (path.starts_with("/api/admin/v1/") && path != "/api/admin/v1/accounts/probe-import") {
        co_await handle_admin(stream, service, state, request, path.substr(13));
        co_return;
    }
    if (request.method() == http::verb::get && path == "/userscript/ais2api-cookie.user.js") {
        const auto script = Config::default_directory() / "userscript/ais2api-cookie.user.js";
        if (!fs::is_regular_file(script))
            throw Error(404, "userscript_missing", "Userscript asset is missing; reinstall the runtime package");
        http::response<http::string_body> response(http::status::ok, 11);
        response.set(http::field::content_type, "application/javascript; charset=utf-8");
        response.set(http::field::cache_control, "no-store");
        response.keep_alive(false);
        response.body() = read_file(script, 1024 * 1024);
        response.prepare_payload();
        stream.expires_after(15s);
        co_await http::async_write(stream, response, net::use_awaitable);
        co_return;
    }
    if (path == "/api/admin/v1/accounts/probe-import" && request.method() == http::verb::options) {
        co_await handle_admin(stream, service, state, request, "/accounts/probe-import"); co_return;
    }
    if (request.method() == http::verb::post && (path == "/api/accounts/probe-import" || path == "/api/admin/v1/accounts/probe-import")) {
        auto import_cfg = service.config();
        const bool admin = path.starts_with("/api/admin/");
        if (admin) {
            if (!import_cfg.admin_http_enabled)
                throw Error(403, "admin_http_disabled", "HTTP management is disabled");
            admin_origin(import_cfg, request, state);
            state.category = "management";
        }
        if ((admin ? import_cfg.admin_key : import_cfg.cookie_import_key).empty())
            throw Error(403, admin ? "admin_disabled" : "cookie_import_disabled",
                admin ? "Set admin_key in config.json to enable management API" :
                        "Set cookie_import_key in config.json to enable userscript import");
        const auto provided = bearer_token(request[http::field::authorization]);
        const auto principal = admin ? import_cfg.authenticate_admin(provided) : import_cfg.authenticate_cookie_import(provided);
        if (!principal)
            throw Error(401, admin ? "admin_authentication" : "cookie_import_authentication",
                admin ? "A valid management key is required" : "A valid Cookie import key is required");
        if (admin && import_cfg.admin_key_is_default())
            throw Error(403, "admin_password_change_required",
                        "Change the default management password before using the management API");
        const auto origin = request[http::field::origin];
        if (!admin && !origin.empty() && origin != "https://aistudio.google.com")
            throw Error(403, "cookie_import_origin", "Cookie import requires the AI Studio userscript");
        auto content_type = std::string_view(request[http::field::content_type]);
        if (!json_content_type(content_type))
            throw Error(415, "content_type", "Content-Type must be application/json");
        if (request.body().size() > 1024 * 1024)
            throw Error(413, "cookie_import_limit", "Cookie import exceeds one MiB");
        boost::system::error_code parse_error;
        auto value = json::parse(request.body(), parse_error);
        if (parse_error || !value.is_object())
            throw Error(400, "invalid_json", "Cookie import body must be a JSON object");
        std::string().swap(request.body());
        admission.release();
        auto job = service.enqueue_cookie_import(std::move(value.as_object()), *principal, admin);
        struct CancelImport {
            std::shared_ptr<CookieImportJob> job;
            ~CancelImport() { job->cancellation.request_stop(); }
        } release{job};
        stream.expires_never();
        stream.socket().async_wait(tcp::socket::wait_read,
            [weak = std::weak_ptr<CookieImportJob>(job)](boost::system::error_code error) {
                if (error != net::error::operation_aborted)
                    if (auto pending = weak.lock()) pending->cancellation.request_stop();
            });
        auto executor = co_await net::this_coro::executor;
        net::steady_timer polling(executor);
        while (job->result.wait_for(0ms) != std::future_status::ready) {
            check_cancel(job->cancellation.get_token());
            const auto started = job->started.load(std::memory_order_acquire);
            const auto limit = started
                ? job->started_at + std::chrono::seconds(job->config.cookie_import_timeout_seconds)
                : job->queued + std::chrono::seconds(job->config.limits.queue_seconds);
            if (Clock::now() >= limit) {
                job->cancellation.request_stop();
                throw Error(504, started ? "cookie_import_timeout" : "queue_timeout",
                            started ? "Cookie identity verification timed out" : "Cookie import queue wait exceeded limit");
            }
            polling.expires_after(50ms);
            co_await polling.async_wait(net::use_awaitable);
        }
        auto result = job->result.get();
        co_await send_json(stream, 200, result, state.origin);
        co_return;
    }
    if (request.method() == http::verb::get && path == "/health") {
        state.audit = false;
        co_await send_json(stream, 200, {{"status", "alive"}});
        co_return;
    }
    if (request.method() == http::verb::get && path == "/ready") {
        state.audit = false;
        bool ready = false;
        if (auto cached = service.cached_ready()) {
            ready = *cached;
        } else {
            ready = co_await run_bg_bool(service, [&service] { return service.compute_and_cache_ready(); });
        }
        state.response_status = ready ? 200 : 503;
        co_await send_json(
            stream, ready ? 200 : 503,
            {{"ready", ready}, {"scope", "local_prerequisites"}, {"google_verified", false}});
        co_return;
    }
    if (request.method() == http::verb::options && is_inference_path(path)) {
        api_origin(cfg, request, state);
        state.response_status = 204;
        state.audit = false;
        http::response<http::empty_body> response(http::status::no_content, 11);
        if (!state.origin.empty())
            response.set(http::field::access_control_allow_origin, state.origin);
        response.set(http::field::vary, "Origin");
        response.set(http::field::access_control_allow_methods, "GET, POST, OPTIONS");
        response.set(
            http::field::access_control_allow_headers,
            "Authorization, Content-Type, X-API-Key, x-api-key, x-goog-api-key, "
            "anthropic-version, anthropic-beta, anthropic-dangerous-direct-browser-access");
        response.set(http::field::access_control_max_age, "600");
        response.set(http::field::cache_control, "no-store");
        response.keep_alive(false);
        stream.expires_after(15s);
        co_await http::async_write(stream, response, net::use_awaitable);
        co_return;
    }
    bool models = request.method() == http::verb::get &&
                  (path == "/v1/models" || path.starts_with("/v1/models/") ||
                   path == "/v1beta/models" || path.starts_with("/v1beta/models/"));
    bool openai = request.method() == http::verb::post && path == "/v1/chat/completions";
    bool responses = request.method() == http::verb::post && path == "/v1/responses";
    bool anthropic = request.method() == http::verb::post && path == "/v1/messages";
    bool count_tokens = request.method() == http::verb::post && path == "/v1/messages/count_tokens";
    bool gemini = request.method() == http::verb::post && path.starts_with("/v1beta/models/") &&
                  (path.ends_with(":generateContent") || path.ends_with(":streamGenerateContent"));
    if (!models && !openai && !responses && !anthropic && !count_tokens && !gemini)
        throw Error(404, "route_not_found", "Route is not implemented");
    api_origin(cfg, request, state);
    auto principal = service.authenticate_generation(token_from(request));
    if (!principal)
        throw Error(401, "authentication", "A valid API key is required");
    if (models) {
        json::array list;
        auto available = service.model_catalog().at("models").as_array();
        // Each eligible model is followed by its "<id>-search" variant, which
        // enables Google Search by default; real ids are never shadowed.
        std::set<std::string> listed;
        for (auto &value : available)
            if (value.is_object()) {
                auto id = string_or(value.as_object(), "id", string_or(value.as_object(), "name"));
                listed.insert(id.starts_with("models/") ? id.substr(7) : id);
            }
        json::array expanded;
        for (auto &value : available) {
            expanded.push_back(value);
            if (!cfg.expose_search_variants || !value.is_object())
                continue;
            auto object = value.as_object();
            auto id = string_or(object, "id", string_or(object, "name"));
            if (id.starts_with("models/"))
                id.erase(0, 7);
            if (id.empty() || !lists_search_variant(id, object) || listed.contains(id + "-search"))
                continue;
            object.erase("id");
            object["name"] = "models/" + id + "-search";
            auto display = string_or(object, "displayName");
            object["displayName"] = (display.empty() ? id : display) + " (Search)";
            object["source"] = "search_variant";
            expanded.push_back(std::move(object));
        }
        // Aliases follow with their target's fields. An alias named like a
        // listed model replaces that entry; one whose target is not listed
        // still works but is not shown.
        std::map<std::string, std::size_t, std::less<>> position;
        for (std::size_t i = 0; i < expanded.size(); ++i)
            if (expanded[i].is_object()) {
                auto id = string_or(expanded[i].as_object(), "id", string_or(expanded[i].as_object(), "name"));
                position.emplace(id.starts_with("models/") ? id.substr(7) : id, i);
            }
        for (auto &alias : cfg.model_aliases) {
            // Keys that are not plain model names (a suffix, a slash) stay unlisted.
            std::string name, listed_target;
            try {
                auto self = resolve_model(alias.key(), Config{});
                if (!self.thinking.empty() || !alias.value().is_string())
                    continue;
                name = std::move(self.model);
                listed_target = resolve_model(alias.value().as_string(), Config{}).model;
            } catch (const Error &) {
                continue;
            }
            auto found = position.find(listed_target);
            if (found == position.end())
                continue;
            auto object = expanded[found->second].as_object();
            object.erase("id");
            object["name"] = "models/" + name;
            object["displayName"] = name;
            object["source"] = "alias";
            if (auto existing = position.find(name); existing != position.end())
                expanded[existing->second] = std::move(object);
            else {
                position.emplace(name, expanded.size());
                expanded.push_back(std::move(object));
            }
        }
        for (auto &value : expanded) {
            if (!value.is_object())
                continue;
            auto object = value.as_object();
            auto id = string_or(object, "id", string_or(object, "name"));
            if (id.starts_with("models/"))
                id.erase(0, 7);
            if (id.empty())
                continue;
            if (state.flavor == ApiFlavor::anthropic) {
                auto display = string_or(object, "displayName");
                json::object model{{"type", "model"},
                                   {"id", id},
                                   {"display_name", display.empty() ? id : display},
                                   {"created_at", "1970-01-01T00:00:00Z"}};
                for (auto [from, to] : {std::pair{"inputTokenLimit", "max_input_tokens"},
                                        std::pair{"outputTokenLimit", "max_tokens"}})
                    if (auto limit = object.if_contains(from); limit && (limit->is_int64() || limit->is_uint64()))
                        model[to] = *limit;
                list.push_back(std::move(model));
            } else if (state.flavor == ApiFlavor::openai)
                list.push_back(
                    json::object{{"id", id},
                                 {"object", "model"},
                                 {"created", 0},
                                 {"owned_by", "google"},
                                 {"ais2api", {{"source", string_or(object, "source", "cache")}}}});
            else {
                object.erase("id");
                object["name"] = "models/" + id;
                auto display_name = object.if_contains("displayName");
                if (!display_name || display_name->is_null() ||
                    (display_name->is_string() && display_name->as_string().empty()))
                    object["displayName"] = id;
                object["supportedGenerationMethods"] =
                    json::array{"generateContent", "streamGenerateContent"};
                list.push_back(std::move(object));
            }
        }
        auto prefix = state.flavor != ApiFlavor::gemini ? std::string("/v1/models/") : std::string("/v1beta/models/");
        if (path.starts_with(prefix)) {
            auto id = decode_url(path.substr(prefix.size()));
            for (auto &item : list) {
                auto &object = item.as_object();
                auto name = string_or(object, state.flavor != ApiFlavor::gemini ? "id" : "name");
                if (name == id || name == "models/" + id) {
                    co_await send_json(stream, 200, object, state.origin);
                    co_return;
                }
            }
            throw Error(404, "model_not_found",
                        "Model not found in discovered or configured models");
        }
        if (state.flavor == ApiFlavor::anthropic) {
            json::object page{{"data", list}, {"has_more", false}, {"first_id", nullptr}, {"last_id", nullptr}};
            if (!list.empty()) {
                page["first_id"] = list.front().as_object().at("id");
                page["last_id"] = list.back().as_object().at("id");
            }
            co_await send_json(stream, 200, page, state.origin);
        } else
            co_await send_json(stream, 200,
                               state.flavor == ApiFlavor::openai
                                   ? json::object{{"object", "list"}, {"data", std::move(list)}}
                                   : json::object{{"models", std::move(list)}},
                               state.origin);
        co_return;
    }
    if (!count_tokens) {
        state.is_generation = true;
        // History writes from this coroutine are queued so the reactor never
        // waits for SQLite; a failed write is logged from the database thread.
        auto id = responses ? "resp_" + random_hex(16)
                  : anthropic ? "msg_" + random_hex(12)
                              : "chatcmpl-" + random_hex(12);
        state.usage = std::make_shared<RequestUsage>(service.store(), id,
            responses ? "responses" : anthropic ? "messages" : openai ? "chat_completions" : "gemini",
            [&service, id] { service.usage_failure(id); });
    }
    auto content_type = request[http::field::content_type];
    if (!json_content_type(content_type))
        throw Error(415, "content_type", "Content-Type must be application/json");
    auto input_bytes = request.body().size();
    boost::system::error_code ec;
    auto value = json::parse(request.body(), ec);
    if (ec || !value.is_object())
        throw Error(400, "invalid_json", "Request body must be a JSON object");
    std::string().swap(request.body());
    admission.release();
    if (count_tokens) {
        if (service.stopping())
            throw Error(503, "stopping", "Service is stopping");
        // Counted locally with the Gemma 4 tokenizer: no queue, no upstream
        // and no request record.
        auto body = std::make_shared<json::object>(std::move(value.as_object()));
        auto tokens = co_await net::co_spawn(
            service.count_executor(),
            [body, cfg]() -> net::awaitable<std::size_t> {
                co_return anthropic_input_tokens(
                    anthropic_to_gemini(*body, cfg.ignore_unsupported_parameters, true, cfg).gemini);
            },
            net::use_awaitable);
        co_await send_json(stream, 200, {{"input_tokens", tokens}}, state.origin);
        co_return;
    }
    auto work = std::make_shared<Work>();
    work->usage = state.usage;
    work->input_bytes = input_bytes;
    work->protocol = (openai || responses) ? Protocol::openai : Protocol::gemini;
    work->endpoint = openai ? "chat_completions" : responses ? "responses" : anthropic ? "messages" : "gemini";
    work->responses = responses;
    work->anthropic = anthropic;
    const bool thinking = anthropic && anthropic_thinking(value.as_object());
    work->principal = *principal;
    work->body = std::move(value.as_object());
    work->stream = (openai || responses || anthropic) ? bool_or(work->body, "stream")
                                                      : path.ends_with(":streamGenerateContent");
    work->model = (openai || responses || anthropic) ? string_or(work->body, "model")
                                                     : decode_url(path.substr(15, path.rfind(':') - 15));
    work->usage->configure(work->model, work->stream);
    work->pipe = std::make_shared<EventPipe>(cfg.limits.object_bytes);
    auto executor = co_await net::this_coro::executor;
    work->wakeup = std::make_shared<net::steady_timer>(executor);
    work->pipe->set_wakeup([executor, weak = std::weak_ptr<net::steady_timer>(work->wakeup)] {
        net::post(executor, [weak] {
            if (auto timer = weak.lock())
                timer->cancel();
        });
    });
    if (!service.enqueue(work))
        throw Error(429, "queue_full", "Generation queue is full");
    struct Cancel {
        std::shared_ptr<EventPipe> pipe;
        ~Cancel() {
            pipe->disable_wakeup();
            pipe->cancel();
        }
    } cancel{work->pipe};
    // Connections are deliberately not reused: readability after the complete
    // request detects FIN/RST (or unsupported pipelining) and cancels generation.
    stream.socket().async_wait(
        tcp::socket::wait_read,
        [weak = std::weak_ptr<EventPipe>(work->pipe)](boost::system::error_code error) {
            // Windows IOCP reports a reset as an error from wait_read. It is
            // still a disconnected consumer; only local cancellation of this
            // monitor should be ignored.
            if (error != net::error::operation_aborted)
                if (auto pipe = weak.lock())
                    pipe->cancel();
        });
    if (!work->stream) {
        json::object aggregate;
        std::size_t aggregate_bound = 2;
        std::size_t dropped = 0;
        auto adapt = [&](const json::object &value) {
            auto output = responses ? responses_response(value, work->model, work->usage->id(),
                                                         work->response_options, &service.store(),
                                                         work->principal)
                          : openai  ? openai_response(value, work->model, work->usage->id(),
                                                      &service.store(), work->principal)
                          : anthropic ? anthropic_response(value, work->model, work->usage->id(), thinking, &dropped)
                                    : value;
            if (!responses && !openai && !anthropic)
                official_usage(output);
            return output;
        };
        // Behind a reverse proxy a long silent wait can be cut off; once the
        // interval passes, commit 200 and write a newline per interval.
        const auto keepalive = std::chrono::seconds(cfg.nonstream_keepalive_seconds);
        auto wake_at = keepalive.count() ? Clock::now() + keepalive : Clock::time_point::max();
        try {
            while (true) {
                stream.expires_never();
                auto next = co_await next_event_until(work, cfg.limits.queue_seconds, wake_at);
                if (next.due) {
                    if (!state.keepalive_committed) {
                        co_await write_json_header(stream, state.origin);
                        state.keepalive_committed = true;
                    }
                    co_await write_chunk(stream, "\n");
                    stream.expires_never();
                    wake_at = Clock::now() + keepalive;
                    continue;
                }
                if (!next.event)
                    break;
                merge_event(aggregate, *next.event, cfg.limits.object_bytes, &aggregate_bound);
                work->pipe->acknowledge();
            }
        } catch (const Error &error) {
            if (has_content(aggregate)) {
                // A transport failure must not inherit an earlier normal finish.
                if (auto candidates = aggregate.if_contains("candidates"))
                    for (auto &candidate : candidates->as_array()) {
                        candidate.as_object().erase("finishReason");
                        candidate.as_object().erase("finishMessage");
                    }
                auto partial = adapt(aggregate);
                if (responses) {
                    partial["status"] = "failed";
                    partial["error"] =
                        json::object{{"code", error.code}, {"message", error.what()}};
                    for (auto &item : partial.at("output").as_array())
                        item.as_object()["status"] = "incomplete";
                } else if (openai) {
                    for (auto &choice : partial.at("choices").as_array())
                        choice.as_object()["finish_reason"] = nullptr;
                } else if (anthropic)
                    partial["stop_reason"] = nullptr;
                state.partial_response = std::move(partial);
            }
            throw;
        }
        auto output = adapt(aggregate);
        if (dropped)
            service.log({{"event", "anthropic_parts_dropped"}, {"request_id", work->usage->id()}, {"parts", dropped}});
        if (state.keepalive_committed)
            co_await write_json_body(stream, output);
        else
            co_await send_json(stream, 200, output, state.origin);
        co_return;
    }
    stream.expires_never();
    auto event = co_await next_event(work, cfg.limits.queue_seconds);
    if (!event)
        throw Error(502, "empty_upstream", "Upstream returned no content");
    if (responses)
        state.responses_stream = std::make_unique<ResponsesStream>(
            work->model, work->usage->id(), work->response_options, cfg.limits.object_bytes,
            &service.store(), work->principal);
    if (anthropic)
        state.anthropic_stream = std::make_unique<AnthropicStream>(work->model, work->usage->id(), thinking);
    http::response<http::empty_body> response(http::status::ok, 11);
    response.set(http::field::content_type, "text/event-stream");
    response.set(http::field::cache_control, "no-cache");
    response.set("X-Accel-Buffering", "no");
    if (!state.origin.empty()) {
        response.set(http::field::access_control_allow_origin, state.origin);
        response.set(http::field::vary, "Origin");
    }
    response.keep_alive(false);
    response.chunked(true);
    http::response_serializer<http::empty_body> header(response);
    stream.expires_after(15s);
    co_await http::async_write_header(stream, header, net::use_awaitable);
    stream.expires_never();
    state.committed = true;
    SseBuffer sse_buf;
    if (responses) {
        for (const auto &response_event : state.responses_stream->start())
            co_await json_sse(stream, response_event.as_object(), cfg.limits.relay_bytes, sse_buf, true);
        while (event) {
            for (const auto &response_event : state.responses_stream->push(*event))
                co_await json_sse(stream, response_event.as_object(), cfg.limits.relay_bytes, sse_buf, true);
            work->pipe->acknowledge();
            stream.expires_never();
            event = co_await next_event(work, cfg.limits.queue_seconds);
        }
        for (const auto &response_event : state.responses_stream->finish())
            co_await json_sse(stream, response_event.as_object(), cfg.limits.relay_bytes, sse_buf, true);
        co_await write_chunk_last(stream);
        co_return;
    }
    if (anthropic) {
        while (event) {
            for (const auto &message_event : state.anthropic_stream->push(*event))
                co_await json_sse(stream, message_event.as_object(), cfg.limits.relay_bytes, sse_buf, true);
            work->pipe->acknowledge();
            stream.expires_never();
            event = co_await next_event(work, cfg.limits.queue_seconds);
        }
        for (const auto &message_event : state.anthropic_stream->finish())
            co_await json_sse(stream, message_event.as_object(), cfg.limits.relay_bytes, sse_buf, true);
        co_await write_chunk_last(stream);
        if (auto dropped = state.anthropic_stream->dropped())
            service.log({{"event", "anthropic_parts_dropped"}, {"request_id", work->usage->id()}, {"parts", dropped}});
        co_return;
    }
    const auto created = unix_seconds();
    std::optional<json::value> final_usage;
    std::set<std::int64_t> roles_sent;
    OpenAIStreamState openai_stream;
    while (event) {
        auto output =
            openai ? openai_delta(*event, work->model, work->usage->id(), &service.store(), work->principal,
                                  &openai_stream)
                   : *event;
        if (!openai) official_usage(output);
        else {
            output["created"] = created;
            if (auto usage = output.if_contains("usage"))
                final_usage = *usage;
            output.erase("usage");
            if (work->include_usage)
                output["usage"] = nullptr;
            for (auto &choice : output.at("choices").as_array()) {
                auto &item = choice.as_object();
                auto index = json::value_to<std::int64_t>(item.at("index"));
                if (!roles_sent.insert(index).second)
                    item.at("delta").as_object().erase("role");
            }
        }
        co_await json_sse(stream, output, cfg.limits.relay_bytes, sse_buf);
        work->pipe->acknowledge();
        stream.expires_never();
        event = co_await next_event(work, cfg.limits.queue_seconds);
    }
    if (openai && work->include_usage && final_usage) {
        json::object usage_chunk{{"id", work->usage->id()},           {"object", "chat.completion.chunk"},
                                 {"created", created},       {"model", work->model},
                                 {"choices", json::array{}}, {"usage", std::move(*final_usage)}};
        co_await json_sse(stream, usage_chunk, cfg.limits.relay_bytes, sse_buf);
    }
    if (openai)
        co_await write_chunk(stream, "data: [DONE]\n\n");
    co_await write_chunk_last(stream);
}
net::awaitable<void> connection(tcp::socket socket, Service &service, acp::AcpServer *acp_server,
                                std::shared_ptr<ConnectionSlot> slot) {
    beast::tcp_stream stream(std::move(socket));
    beast::flat_buffer input(64 * 1024);
    constexpr unsigned max_keepalive_requests = 64;
    for (unsigned req_idx = 0; req_idx < max_keepalive_requests; ++req_idx) {
        ConnectionState state;
        std::optional<Error> error;
        bool delivered = true;
        bool idle_closed = false;
        const bool can_keep_alive = (req_idx + 1) < max_keepalive_requests;
        const auto read_timeout =
            std::chrono::seconds(service.config_snapshot()->cfg.limits.http_read_seconds);
        const auto header_timeout = req_idx == 0 ? read_timeout : std::min(read_timeout, 10s);
        try {
            co_await handle(stream, input, service, state, acp_server, slot, header_timeout, can_keep_alive);
        } catch (const Error &e) {
            error = e;
        } catch (const boost::system::system_error &e) {
            delivered = false;
            if (req_idx > 0 && state.method.empty() &&
                (e.code() == http::error::end_of_stream || e.code() == beast::error::timeout ||
                 e.code() == net::error::eof || e.code() == net::error::connection_reset ||
                 e.code() == net::error::operation_aborted)) {
                idle_closed = true;
            } else if (e.code() == http::error::body_limit)
                error = Error(413, "request_limit", "Request exceeds configured size limit");
            else if (e.code() == beast::error::timeout)
                error = Error(504, "network_timeout", "HTTP I/O timed out");
            else if (state.usage)
                error = Error(499, "client_disconnected", "Client disconnected");
        } catch (const std::exception &) {
            error = Error(500, "internal", "Request failed internally");
        }
        if (state.ws_upgraded) co_return;
        if (idle_closed) break;
        if (error) {
            try {
                if (state.committed) {
                    if (state.responses_stream) {
                        for (const auto &value : state.responses_stream->fail(*error))
                            co_await json_sse(stream, value.as_object(), 16384, true);
                    } else if (state.anthropic_stream) {
                        for (const auto &value : state.anthropic_stream->fail(*error))
                            co_await json_sse(stream, value.as_object(), 16384, true);
                    } else
                        co_await json_sse(stream, client_error(*error, state.flavor), 16384);
                    co_await write_chunk_last(stream);
                } else if (state.keepalive_committed) {
                    // The status line already said 200; the error is the body and
                    // request history keeps the real status.
                    if (error->status != 499) {
                        auto body = client_error(*error, state.flavor);
                        if (state.partial_response)
                            body["ais2api"] =
                                json::object{{"partial_response", std::move(*state.partial_response)}};
                        co_await write_json_body(stream, body);
                    }
                } else if (error->status != 499) {
                    auto body = client_error(*error, state.flavor);
                    if (state.partial_response)
                        body["ais2api"] =
                            json::object{{"partial_response", std::move(*state.partial_response)}};
                    co_await send_json(stream, static_cast<unsigned>(error->status), body,
                                       state.origin);
                }
            } catch (...) { delivered = false; }
        }
        if (state.usage) {
            try { state.usage->http_done(error && !state.committed ? error->status : state.response_status,
                                       error ? error->code : "", delivered && (!error || error->status != 499)); }
            catch (const std::exception &) { service.usage_failure(state.usage->id()); }
        }
        if (state.audit) {
            const auto audit_cfg = service.config_snapshot();
            const std::string_view audit_mode =
                service.debug_logging_active()
                    ? std::string_view("all")
                    : std::string_view(audit_cfg->cfg.logging.http_audit);
            const int http_status = error ? error->status : static_cast<int>(state.response_status);
            const bool is_mutation = state.method == "POST" || state.method == "PUT" ||
                                     state.method == "PATCH" || state.method == "DELETE";
            bool should_log = false;
            if (audit_mode == "all") {
                should_log = true;
            } else if (audit_mode == "errors") {
                should_log = http_status >= 400 || (!state.is_generation && is_mutation);
            }
            if (should_log) {
                const auto elapsed_ms = std::max<std::int64_t>(
                    0, std::chrono::duration_cast<std::chrono::milliseconds>(
                           Clock::now() - state.started)
                           .count());
                json::object rec{{"event", "http_request"},
                                 {"category", state.category},
                                 {"method", state.method.empty() ? "UNKNOWN" : state.method},
                                 {"route", state.route.empty() ? "/*" : state.route},
                                 {"status", http_status},
                                 {"elapsed_ms", elapsed_ms},
                                 {"error", error ? error->code : ""}};
                if (state.usage && !state.usage->id().empty())
                    rec["request_id"] = state.usage->id();
                try { service.log(std::move(rec)); }
                catch (...) {}
            }
        }
        if (!error && state.keep_alive && !service.stopping())
            continue;
        break;
    }
    boost::system::error_code ignored;
    stream.socket().cancel(ignored);
    stream.socket().shutdown(tcp::socket::shutdown_both, ignored);
    stream.socket().close(ignored);
}
net::awaitable<void> accept_loop(tcp::acceptor &acceptor, Service &service,
                                 acp::AcpServer *acp_server) {
    while (!service.stopping()) {
        boost::system::error_code ec;
        auto socket = co_await acceptor.async_accept(net::redirect_error(net::use_awaitable, ec));
        if (ec)
            co_return;
        // Streamed events are small writes; do not let Nagle hold them back
        // waiting for the client's delayed ACK.
        socket.set_option(tcp::no_delay(true), ec);
        const auto max_conn = service.config_snapshot()->cfg.limits.max_connections;
        if (live_connections.fetch_add(1) >= max_conn || service.log_backlogged()) {
            live_connections.fetch_sub(1);
            socket.close(ec);
            continue;
        }
        auto slot = std::make_shared<ConnectionSlot>();
        net::co_spawn(acceptor.get_executor(),
                      connection(std::move(socket), service, acp_server, std::move(slot)),
                      net::detached);
    }
}
struct ProxyHealthScheduler : std::enable_shared_from_this<ProxyHealthScheduler> {
    net::io_context &io;
    Service &service;
    net::steady_timer timer;
    std::atomic<bool> stopped{false};
    bool running_check = false;
    std::uint64_t generation = 0;

    ProxyHealthScheduler(net::io_context &io_ctx, Service &svc)
        : io(io_ctx), service(svc), timer(io_ctx) {}

    void stop() {
        stopped.store(true, std::memory_order_release);
        try { timer.cancel(); } catch (...) {}
    }

    void request_reschedule() {
        std::weak_ptr<ProxyHealthScheduler> weak_self = shared_from_this();
        net::post(io, [weak_self] {
            auto self = weak_self.lock();
            if (!self || self->stopped.load(std::memory_order_acquire)) return;
            if (self->running_check) return;
            self->arm_on_io();
        });
    }

    void arm_on_io() {
        if (stopped.load(std::memory_order_acquire) || service.stopping()) return;
        const auto gen = ++generation;
        try { timer.cancel(); } catch (...) {}
        const auto cfg = service.config();
        const bool any_enabled = std::any_of(cfg.proxy_pool.proxies.begin(), cfg.proxy_pool.proxies.end(),
                                             [](const ProxyPoolEntry &e) { return e.enabled; });
        if (!cfg.proxy_pool.enabled || cfg.proxy_pool.health_check_interval_seconds == 0 ||
            cfg.proxy_pool.proxies.empty() || !any_enabled) {
            return;
        }
        timer.expires_after(std::chrono::seconds(cfg.proxy_pool.health_check_interval_seconds));
        std::weak_ptr<ProxyHealthScheduler> weak_self = shared_from_this();
        timer.async_wait([weak_self, gen](const boost::system::error_code &ec) {
            auto self = weak_self.lock();
            if (!self || ec || self->stopped.load(std::memory_order_acquire) || self->service.stopping()) return;
            if (gen != self->generation || self->running_check) return;
            self->running_check = true;
            const auto token = self->service.probe_stop_token();
            try {
                net::post(self->service.proxy_probe_executor(),
                          [weak_self, &service = self->service, &io = self->io, token] {
                    try {
                        if (!token.stop_requested() && !service.stopping()) {
                            (void)service.proxies_check(std::nullopt, token);
                        }
                    } catch (...) {
                    }
                    if (!token.stop_requested() && !service.stopping()) {
                        net::post(io, [weak_self] {
                            auto s = weak_self.lock();
                            if (!s) return;
                            s->running_check = false;
                            if (s->stopped.load(std::memory_order_acquire) || s->service.stopping()) return;
                            s->arm_on_io();
                        });
                    }
                });
            } catch (...) {
                self->running_check = false;
            }
        });
    }
};
struct DebugLoggingScheduler : std::enable_shared_from_this<DebugLoggingScheduler> {
    net::io_context &io;
    Service &service;
    net::steady_timer timer;
    std::atomic<bool> stopped{false};
    std::uint64_t armed_epoch = 0;

    DebugLoggingScheduler(net::io_context &io_ctx, Service &svc)
        : io(io_ctx), service(svc), timer(io_ctx) {}

    void stop() {
        stopped.store(true, std::memory_order_release);
        try { timer.cancel(); } catch (...) {}
    }

    void arm(std::uint64_t epoch, std::int64_t wait_ms) {
        std::weak_ptr<DebugLoggingScheduler> weak_self = shared_from_this();
        net::post(io, [weak_self, epoch, wait_ms] {
            auto self = weak_self.lock();
            if (!self || self->stopped.load(std::memory_order_acquire) || self->service.stopping())
                return;
            if (epoch < self->armed_epoch) return;
            self->armed_epoch = epoch;
            self->timer.expires_after(std::chrono::milliseconds(wait_ms));
            self->timer.async_wait([weak_self, epoch](const boost::system::error_code &ec) {
                auto s = weak_self.lock();
                if (!s || ec || s->stopped.load(std::memory_order_acquire) || s->service.stopping())
                    return;
                if (epoch != s->armed_epoch) return;
                s->service.on_debug_logging_expired(epoch);
            });
        });
    }

    void cancel(std::uint64_t epoch) {
        std::weak_ptr<DebugLoggingScheduler> weak_self = shared_from_this();
        net::post(io, [weak_self, epoch] {
            auto self = weak_self.lock();
            if (!self || self->stopped.load(std::memory_order_acquire)) return;
            if (epoch < self->armed_epoch) return;
            self->armed_epoch = epoch;
            try { self->timer.cancel(); } catch (...) {}
        });
    }
};
} // namespace
void set_debug_logging_test_timeout_ms(std::int64_t timeout_ms) {
    debug_logging_test_timeout_ms.store(timeout_ms > 0 ? timeout_ms : 0, std::memory_order_release);
}
int serve(Config config) { return serve_with_backend(std::move(config), {}); }
int serve_with_backend(Config config, std::unique_ptr<GenerationBackend> backend) {
    config.validate();
    ensure_curl_initialized();
    InstanceLock owner(config.data_dir);
    // Service MUST outlive io_context so coroutine frames destroyed in ~io_context()
    // (e.g. SSE NotifyGuard unsubscribing from Journal) never observe a destroyed Service.
    Service service(config, std::move(backend));
    net::io_context io(1);
    tcp::endpoint endpoint(net::ip::make_address(config.bind), config.port);
    tcp::acceptor acceptor(io);
    auto check_listener = [&](std::string_view stage, const boost::system::error_code &ec) {
        if (!ec)
            return;
        const std::string reason = ec == net::error::access_denied ? "permission_denied"
                                   : ec == net::error::address_in_use ? "address_in_use"
                                                                     : "listener_error";
        throw Error(503, "http_" + reason,
                    "HTTP listener " + std::string(stage) + " failed for bind=" + config.bind +
                        " port=" + std::to_string(config.port) + " reason=" + reason +
                        " os_error=" + std::to_string(ec.value()) +
                        "; configure a different available port and restart");
    };
    boost::system::error_code listener_error;
    acceptor.open(endpoint.protocol(), listener_error);
    check_listener("open", listener_error);
    acceptor.set_option(net::socket_base::reuse_address(true), listener_error);
    check_listener("set_option", listener_error);
    acceptor.bind(endpoint, listener_error);
    check_listener("bind", listener_error);
    acceptor.listen(std::max<int>(32, static_cast<int>(config.limits.max_connections)),
                    listener_error);
    check_listener("listen", listener_error);
    // Register DebugLoggingScheduler BEFORE ControlServer / AcpServer start accepting
    // commands so early debug_logging requests always arm a real expiration timer.
    auto debug_logging_scheduler = std::make_shared<DebugLoggingScheduler>(io, service);
    service.set_debug_logging_callbacks(
        [weak = std::weak_ptr<DebugLoggingScheduler>(debug_logging_scheduler)](
            std::uint64_t epoch, std::int64_t wait_ms) {
            if (auto scheduler = weak.lock()) scheduler->arm(epoch, wait_ms);
        },
        [weak = std::weak_ptr<DebugLoggingScheduler>(debug_logging_scheduler)](
            std::uint64_t epoch) {
            if (auto scheduler = weak.lock()) scheduler->cancel(epoch);
        });
    std::optional<ControlServer> control;
    control.emplace(config,
                    [&](const json::object &command) { return service.control(command); });
    acp::Host acp_host;
    acp_host.config = [&] { return service.config(); };
    acp_host.stopping = [&] { return service.stopping(); };
    acp_host.stop_service = [&] { service.stop(); };
    acp_host.control = [&](const json::object &command) { return service.control(command); };
    acp_host.model_catalog = [&] { return service.model_catalog(); };
    acp_host.store = [&]() -> Store & { return service.store(); };
    acp_host.journal = [&]() -> logs::Journal & { return service.journal(); };
    acp_host.pricing_status = [&] { return service.prices().status(); };
    acp_host.pricing_refresh = [&] {
        service.prices().refresh();
        return service.prices().status();
    };
    acp_host.quotas_status = [&] { return service.quotas().status(); };
    acp_host.quotas_refresh = [&] {
        service.quotas().refresh();
        return service.quotas().status();
    };
    acp_host.proxies_status = [&] { return service.proxies_status(); };
    acp_host.proxies_check = [&](std::optional<std::string_view> proxy_id) {
        return service.proxies_check_manual(proxy_id, service.probe_stop_token());
    };
    acp_host.proxies_check_async = [&](std::optional<std::string> proxy_id,
                                       std::function<void(std::optional<json::object>, std::optional<Error>)> done) {
        using DoneFn = std::function<void(std::optional<json::object>, std::optional<Error>)>;
        auto done_ptr = std::make_shared<DoneFn>(std::move(done));
        std::shared_ptr<Service::ManualFullCheckGuard> lease;
        try {
            const auto id_view = proxy_id ? std::optional<std::string_view>(*proxy_id) : std::nullopt;
            lease = service.acquire_manual_full_check(id_view);
        } catch (const Error &e) {
            if (*done_ptr) (*done_ptr)(std::nullopt, e);
            return;
        } catch (...) {
            if (*done_ptr) (*done_ptr)(std::nullopt, Error(500, "internal", "Proxy check failed internally"));
            return;
        }
        const auto token = service.probe_stop_token();
        try {
            net::post(service.proxy_probe_executor(),
                      [&service, proxy_id = std::move(proxy_id), lease = std::move(lease), token,
                       done_ptr]() mutable {
                          std::optional<json::object> res;
                          std::optional<Error> err;
                          try {
                              auto guard = std::move(lease);
                              const auto id_view =
                                  proxy_id ? std::optional<std::string_view>(*proxy_id) : std::nullopt;
                              res = service.proxies_check(id_view, token);
                          } catch (const Error &e) {
                              err = e;
                          } catch (...) {
                              err = Error(500, "internal", "Proxy check failed internally");
                          }
                          if (done_ptr && *done_ptr) (*done_ptr)(std::move(res), std::move(err));
                      });
        } catch (...) {
            lease.reset();
            if (done_ptr && *done_ptr)
                (*done_ptr)(std::nullopt, Error(500, "internal", "Proxy check failed internally"));
        }
    };
    acp_host.queue_snapshot = [&] { return service.queue_snapshot(); };
    acp_host.queue_cancel = [&](std::string_view id) { return service.cancel_request(id); };
    acp_host.queue_drain = [&](bool include_active) { return service.drain_queue(include_active); };
    acp_host.browser_recycle = [&](bool force) { return service.recycle_browser(force); };
    acp_host.probe_import = [&](json::object input, bool local_owner,
                                std::function<void(std::optional<json::object>, std::optional<Error>)> done) {
        auto done_ptr = std::make_shared<CookieImportJob::DoneCallback>(std::move(done));
        auto finish_once = [done_ptr, fired = std::make_shared<std::atomic<bool>>(false)](
                               std::optional<json::object> res, std::optional<Error> err) {
            if (!fired->exchange(true) && done_ptr && *done_ptr) {
                auto cb = std::move(*done_ptr);
                cb(std::move(res), std::move(err));
            }
        };
        const auto cfg_now = service.config();
        std::string principal;
        if (!local_owner) {
            auto auth = cfg_now.authenticate_admin(cfg_now.admin_key);
            if (!auth) {
                finish_once(std::nullopt, Error(403, "admin_disabled", "Set admin_key to enable management API"));
                return;
            }
            principal = *auth;
        } else {
            principal = "acp-local-owner";
        }
        try {
            (void)service.enqueue_cookie_import(std::move(input), std::move(principal), true,
                                                local_owner, finish_once);
        } catch (const Error &e) {
            finish_once(std::nullopt, e);
        } catch (...) {
            finish_once(std::nullopt, Error(500, "cookie_import_failed", "Cookie import failed internally"));
        }
    };
    acp_host.log = [&](json::object record) { service.log(std::move(record)); };
    std::optional<acp::AcpServer> acp_server;
    acp_server.emplace(io, config, std::move(acp_host));
    acp_server->start();
    service.set_event_sink([&](std::string topic, json::object data) {
        if (acp_server) acp_server->publish_event(std::move(topic), std::move(data));
    });
    auto proxy_scheduler = std::make_shared<ProxyHealthScheduler>(io, service);
    service.set_proxy_reschedule_callback([weak = std::weak_ptr<ProxyHealthScheduler>(proxy_scheduler)] {
        if (auto scheduler = weak.lock()) scheduler->request_reschedule();
    });
    struct ShutdownGuard {
        std::shared_ptr<ProxyHealthScheduler> &proxy_scheduler;
        std::shared_ptr<DebugLoggingScheduler> &debug_logging_scheduler;
        std::optional<acp::AcpServer> &acp_server;
        std::optional<ControlServer> &control;
        Service &service;
        ~ShutdownGuard() {
            service.set_stop_callback({});
            service.set_event_sink({});
            service.set_proxy_reschedule_callback({});
            service.set_debug_logging_callbacks({}, {});
            if (proxy_scheduler) proxy_scheduler->stop();
            if (debug_logging_scheduler) debug_logging_scheduler->stop();
            service.cancel_proxy_probes();
            acp_server.reset();
            control.reset();
            service.shutdown();
            debug_logging_scheduler.reset();
            proxy_scheduler.reset();
        }
    } shutdown_guard{proxy_scheduler, debug_logging_scheduler, acp_server, control, service};
    net::signal_set signals(io, SIGINT, SIGTERM);
    signals.async_wait([&](auto, int) {
        service.stop();
        if (proxy_scheduler) proxy_scheduler->stop();
        if (debug_logging_scheduler) debug_logging_scheduler->stop();
        boost::system::error_code ec;
        acceptor.close(ec);
        io.stop();
    });
    service.set_stop_callback([&] {
        net::post(io, [&] {
            if (proxy_scheduler) proxy_scheduler->stop();
            if (debug_logging_scheduler) debug_logging_scheduler->stop();
            boost::system::error_code ignored;
            acceptor.close(ignored);
            io.stop();
        });
    });
    proxy_scheduler->arm_on_io();
    service.log({{"event", "listening"}, {"bind", config.bind}, {"port", config.port}});
    net::co_spawn(io, accept_loop(acceptor, service, &*acp_server), net::detached);
    io.run();
    service.set_stop_callback({});
    service.set_event_sink({});
    service.set_proxy_reschedule_callback({});
    service.set_debug_logging_callbacks({}, {});
    if (proxy_scheduler) proxy_scheduler->stop();
    if (debug_logging_scheduler) debug_logging_scheduler->stop();
    service.cancel_proxy_probes();
    acp_server.reset();
    control.reset();
    service.shutdown();
    debug_logging_scheduler.reset();
    proxy_scheduler.reset();
    service.log({{"event", "stopped"}});
    return 0;
}
} // namespace ais2api
