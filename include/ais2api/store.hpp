// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "config.hpp"
#include <functional>
#include <memory>
#include <limits>
#include <unordered_map>
namespace ais2api {
class TierPolicy;
struct Account {
    std::string id, name, email;
    std::string auth_user = "0";
    json::object storage_state;
    bool disabled = false;
};
// Permanent per-account browser identity. The seed is assigned when the
// account is first stored and only changes on explicit regeneration; the
// Firefox identity derives from it. Empty timezone or locale follow the host's
// region settings. `backend` is the account's browser backend (see
// backend_router.hpp); empty until settled.
struct BrowserFingerprint {
    unsigned seed = 0;
    std::string timezone, locale, backend;
};
struct VaultAccountRecord {
    Account account;
    std::optional<unsigned> seed;
    std::optional<std::string> timezone;
    std::optional<std::string> locale;
    std::optional<std::string> backend;
    std::optional<json::object> firefox_identity;
    std::string benefit_tier;
    std::optional<std::string> proxy_id;
};
struct AccountProxyBinding {
    std::string proxy_id;
    bool pinned = false;
    std::int64_t updated_at = 0;
};
// Duration for automatic "auto" backend failover after repeated 403.
inline constexpr std::int64_t backend_switch_seconds = 6 * 3600;
struct BackendSwitch {
    std::string backend;
    std::int64_t until = 0;
};
// Store::stored_backends() of the state database in `directory`, read
// without opening a Store, so it works while the service runs. Empty when
// there is no database or it cannot be read.
std::vector<std::string> stored_backends(const fs::path& directory);
// Initial seed for an account id (10000..99999). Deterministic so an account
// verified before it is stored (Cookie import) keeps the identity it was
// verified with.
unsigned default_fingerprint_seed(std::string_view account_id);
// Where Store::backup writes the usage database: "<stem>-usage<extension>"
// next to the state backup.
fs::path usage_backup_path(const fs::path& target);
struct ModelCatalog {
    std::string account_id;
    json::array models;
    std::int64_t saved_at = 0;
};
// An account's use of one model during a Pacific quota day.
struct DailyUse {
    std::int64_t requests = 0, tokens = 0;
    // A daily-quota 429 reported the allowance spent.
    bool exhausted = false;
};
struct RequestQuery {
    bool cumulative = false;
    std::int64_t from = 0, to = 0, before = 0, snapshot = 0;
    unsigned limit = 50;
    std::string model, account, status, id;
};
class Store {
public:
    explicit Store(const fs::path& directory, std::function<void(json::object)> log_sink = {});
    ~Store();
    Store(const Store&) = delete;
    Store& operator=(const Store&) = delete;
    std::vector<Account> accounts();
    std::vector<std::string> enabled_account_ids();
    Account account(std::string_view id);
    json::array import_accounts(const json::value& input, std::string name = {});
    // Reports raw Cookie header leaves, which have no browser metadata.
    static json::object normalize_storage_state(const json::value& input, bool* raw_header = nullptr,
        std::size_t max_cookies = std::numeric_limits<std::size_t>::max());
    json::array merge_verified_accounts(const std::vector<Account>& accounts);
    json::array import_vault_accounts(const std::vector<VaultAccountRecord>& records,
                                      const Config& config);
    void put_account(const Account& account);
    // Replaces the cookies of an account whose stored credentials still equal
    // `expected` (the state a browser session was built from); identity, expiry,
    // cooldowns and quota counters are untouched. Returns the stored state, or
    // nothing when the credentials were replaced meanwhile or are unchanged.
    std::optional<json::object> refresh_cookies(std::string_view id, const json::object& expected,
                                                const json::array& cookies);
    void update_email(std::string_view id, std::string_view email);
    // Records the benefit tier a page confirmed for the account; anything but
    // "free", "plus", "pro" or "ultra" (such as "unknown") is ignored, so a
    // failed lookup never erases a known tier.
    void set_benefit_tier(std::string_view id, std::string_view tier);
    // The account's last recorded tier, empty when none was confirmed.
    std::string benefit_tier(std::string_view id);
    void update_account_metadata(std::string_view id, const json::object& patch);
    void remove_account(std::string_view id);
    void select_account(std::string_view id);
    void reset_account(std::string_view id);
    // The most recently saved catalog of any stored account, so switching or
    // rotating accounts does not change the list. Saved information remains
    // readable during expiry and cooldowns.
    ModelCatalog model_catalog();
    bool has_model_catalog(std::string_view account_id);
    ModelCatalog save_models(std::string_view account_id, json::array models);
    json::object rotation_status(const std::optional<Config>& config = std::nullopt);
    std::string rotate_account(bool respect_cooldown = true);
    void clear_cooldown(std::string_view id, std::string_view model = {});
    void reset_stats();
    BrowserFingerprint fingerprint(std::string_view id);
    BrowserFingerprint regenerate_fingerprint(std::string_view id);
    // nullopt leaves a field unchanged; an empty string restores the host default.
    BrowserFingerprint set_fingerprint_region(std::string_view id, std::optional<std::string> timezone,
                                              std::optional<std::string> locale);
    // The account's Firefox identity, kept while its fingerprint seed is the
    // one the identity records as "seed": regenerating the fingerprint, in
    // this or an older build, retires it.
    std::optional<json::object> firefox_identity(std::string_view id);
    // Stores `identity` unless the account's seed changed since its "seed".
    void save_firefox_identity(std::string_view id, const json::object &identity);
    // The account's stored backend ("" while unsettled); nothing for an
    // account the store does not know.
    std::optional<std::string> account_backend(std::string_view id);
    void set_backend(std::string_view id, std::string_view backend);
    // Temporary 6-hour backend override for an "auto" account after repeated 403.
    std::optional<BackendSwitch> backend_switch(std::string_view id);
    void switch_backend(std::string_view id, std::string_view backend,
                        std::int64_t duration_seconds = backend_switch_seconds);
    void clear_backend_switch(std::string_view id);
    // Per-account proxy pool binding (pinned explicit assignment or sticky auto-assignment).
    // When `pinned` is false, an existing pinned binding is never overwritten and
    // set_account_proxy returns false. An empty `proxy_id` clears any binding and
    // returns true after confirming the account exists.
    std::optional<AccountProxyBinding> account_proxy(std::string_view account_id);
    std::unordered_map<std::string, AccountProxyBinding> all_account_proxies();
    bool set_account_proxy(std::string_view account_id, std::string_view proxy_id, bool pinned);
    // Stores `backend` for every account whose backend is not settled yet.
    // Returns how many changed.
    std::size_t adopt_backends(std::string_view backend);
    // Count of legacy CloakBrowser accounts migrated to "auto" when opening
    // this store (0 on subsequent opens).
    std::size_t migrated_cloakbrowser_backends() const;
    // The distinct backends the stored accounts name, "" for unsettled ones.
    std::vector<std::string> stored_backends();
    // A random secret of this installation, created on first use, that keeps
    // identities drawn from the same seed apart between installations.
    std::string identity_secret();
    // With `auth_probe`, when no account is available, one account blocked only
    // by an `auth` cooldown is admitted for a single attempt per cooldown period,
    // and when `cooldown.probe_interval_seconds > 0` one account blocked only by
    // a temporary model cooldown is admitted periodically. When
    // `!cooldown.enabled`, active cooldowns are ignored (while disabled,
    // expired, and tier filters still apply).
    std::optional<Account> choose(std::string_view model, const std::vector<std::string>& excluded = {},
                                  bool auth_probe = false, const TierPolicy* policy = nullptr,
                                  const CooldownConfig& cooldown = {}, std::string* probed_kind = nullptr);
    // Every enabled, unexpired account has a recorded tier that `policy`
    // refuses for `model` (and there is at least one such account).
    bool tier_blocked(std::string_view model, const TierPolicy& policy);
    // Records an account failure according to `policy` and returns the cooldown
    // duration applied in seconds (0 when no cooldown was written).
    // `retry_seconds` (an upstream Retry-After / RetryInfo) is honored when
    // `policy.respect_retry_after` is true; `until` (Unix seconds) is a deadline
    // the cooldown lasts at least until, such as the next daily quota reset.
    unsigned failure(std::string_view account, std::string_view model, std::string_view kind,
                     unsigned retry_seconds = 0, std::int64_t until = 0,
                     const CooldownConfig& policy = {});
    // Daily quota estimate per account and model (ignoring case, stored
    // lowercase), kept for the Pacific quota day of `at` (0: now) and pruned
    // after a week. reset_account() clears it;
    // clearing a cooldown does not, since the upstream allowance stays spent.
    void record_daily_use(std::string_view account, std::string_view model, std::int64_t requests,
                          std::int64_t tokens, std::int64_t at = 0);
    void mark_daily_exhausted(std::string_view account, std::string_view model);
    DailyUse daily_use(std::string_view account, std::string_view model, std::int64_t at = 0);
    // Diagnostic counters per browser backend, kept per UTC day and cleared
    // with the request statistics: {since (Unix seconds), backends: {<backend>:
    // {<event>: {total, last_7_days, today, last_at}}}}.
    void record_backend_event(std::string_view backend, std::string_view event);
    json::object backend_events();
    void success(std::string_view account, std::string_view model);
    json::object stats(const std::optional<RequestQuery> &query = std::nullopt);
    // Totals of the terminal requests created in [query.from, query.to), in
    // buckets of `bucket_seconds` (900, 1800 or 3600) aligned to the Unix
    // epoch: {bucket_seconds, from, to, since, detail_since, buckets: [{start,
    // ...}]}, times in Unix milliseconds, non-empty buckets only, oldest
    // first. Accounts are attributed as by a filtered stats(); only the model
    // and account filters apply, and the range must be set and span at most
    // 367 days.
    json::object usage_timeseries(const RequestQuery &query, std::int64_t bucket_seconds);
    void begin_request(const json::object &record);
    // Terminal updates and lifetime aggregates commit together, exactly once.
    void save_request(const json::object &record, bool terminal);
    // Asynchronous forms: queued behind earlier usage database work without
    // waiting, so later reads still observe them. `failed` is called on the
    // database thread when the write fails or the store is closing.
    void begin_request(json::object record, std::function<void()> failed);
    void save_request(json::object record, bool terminal, std::function<void()> failed);
    // Waits until every queued request write has finished.
    void flush_requests();
    json::object requests(const RequestQuery &query);
    json::object request(std::string_view id);
    void recover_requests();
    void prune_requests(std::int64_t before);
    json::object price_sources();
    void save_price_source(std::string_view source, const json::object &catalog,
                           std::int64_t fetched_at, std::string_view error = {});
    // Stores a catalog that was not downloaded (fetched_at 0), keeping the
    // download schedule and last error.
    void seed_price_source(std::string_view source, const json::object &catalog);
    json::object price_quote(std::string_view model);
    // Each account also carries "daily_usage": today's raw use per model as
    // [{model, requests, tokens, exhausted}] (see annotate_quota).
    json::array account_status(const std::optional<Config>& config = std::nullopt);
    json::object create_key(std::string name);
    json::array keys();
    void revoke_key(std::string_view id);
    std::optional<std::string> authenticate(std::string_view secret);
    json::object create_managed_key(std::string name);
    json::array managed_keys();
    void rename_managed_key(std::string_view id, std::string name);
    void revoke_managed_key(std::string_view id);
    std::optional<std::string> authenticate_managed(std::string_view secret);
    void set_tool_registry_size(std::size_t limit);
    std::size_t tool_registry_size() const;
    void put_tool(std::string_view principal, std::string_view call_id, const json::object& metadata);
    std::optional<json::object> get_tool(std::string_view principal, std::string_view call_id);
    // Copies state.sqlite3 to `target` and usage.sqlite3 to usage_backup_path(target).
    void backup(const fs::path& target);
    // Monotonic counter incremented whenever state.sqlite3 commits row changes.
    std::uint64_t state_version() const;
private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};
}
