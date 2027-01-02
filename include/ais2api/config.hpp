// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "common.hpp"
namespace ais2api {
// Management password written to newly created configurations. While it is in
// use, management sessions may only replace it, and only from loopback or
// private-network peers (see local_network_address).
inline constexpr std::string_view default_admin_key = "admin";
inline constexpr std::string_view default_pricing_catalog_url =
    "https://raw.githubusercontent.com/mananekoha114/ais2api/pricing-data/gemini.json";
inline constexpr std::string_view default_quota_catalog_url =
    "https://raw.githubusercontent.com/mananekoha114/ais2api/main/quotas/aistudio.json";
struct Limits {
    std::size_t request_bytes = 32 * 1024 * 1024;
    std::size_t object_bytes = 64 * 1024 * 1024;
    std::size_t relay_bytes = 1024 * 1024;
    std::size_t queue_size = 8;
    unsigned queue_seconds = 30;
    unsigned response_header_seconds = 120;
    unsigned generation_seconds = 240;
    unsigned stream_idle_seconds = 240;
    unsigned max_attempts = 3;
    unsigned max_continuation_retries = 1;
    unsigned max_connections = 32;
    unsigned http_read_seconds = 30;
    std::size_t admission_memory_bytes = 256ull * 1024 * 1024;
    unsigned tool_registry_size = 4096;
};
struct CooldownConfig {
    bool enabled = true;
    unsigned rate_limit_minute_seconds = 60;
    unsigned rate_limit_model_seconds = 20;
    unsigned rate_limit_day_seconds = 60;
    bool daily_reset_cooldown_enabled = true;
    unsigned permission_seconds = 300;
    unsigned auth_seconds = 300;
    unsigned terms_seconds = 3600;
    bool respect_retry_after = true;
    unsigned probe_interval_seconds = 20;
    unsigned congestion_window_seconds = 30;
};
struct DownloadsConfig {
    std::string github_mirror;
};
struct CatalogsConfig {
    std::string pricing_url = std::string(default_pricing_catalog_url);
    std::string quota_url = std::string(default_quota_catalog_url);
};
struct ProxyPoolEntry {
    std::string id;
    std::string name;
    std::string url;
    bool enabled = true;
    std::optional<bool> relay;
};
struct ProxyPoolConfig {
    bool enabled = false;
    std::string failover_policy = "strict";
    unsigned health_check_interval_seconds = 300;
    unsigned health_check_timeout_seconds = 10;
    std::string health_check_url = "https://www.gstatic.com/generate_204";
    unsigned failure_threshold = 3;
    unsigned recovery_seconds = 300;
    std::vector<ProxyPoolEntry> proxies;
};
struct LoggingConfig {
    std::string level = "info";
    std::string http_audit = "errors";
    unsigned rotate_mb = 8;
    unsigned keep_files = 2;
    bool mirror_to_service_log = false;
};
struct Config {
    int version = 1;
    std::string bind = "127.0.0.1";
    unsigned short port = 18451;
    std::string api_key;
    std::string admin_key;
    // Enable HTTP WebUI, /api/admin/v1/* and remote WebSocket /api/acp/v1.
    // Local owner IPC (ACP and CLI control) stays available when false.
    bool admin_http_enabled = true;
    json::array admin_origins;
    // Allowed browser origins for inference API routes ("*" or exact http(s)://host[:port]).
    json::array api_origins;
    std::string cookie_import_key;
    unsigned cookie_import_max_accounts = 8;
    unsigned cookie_import_timeout_seconds = 180;
    fs::path data_dir;
    fs::path config_file;
    fs::path browser_executable;
    // Default browser backend for accounts set to "auto" (or unsettled):
    // "auto" selects Camoufox on desktop/server and SpiderMonkey on Termux/Android
    // when compiled in; "camoufox" or "spidermonkey" forces that backend for "auto"
    // accounts (falling back to "camoufox" if SpiderMonkey is not compiled in).
    std::string default_account_backend = "auto";
    std::string proxy;
    // Route the browser through a local relay that authenticates to `proxy`
    // (http:// or socks5://, with or without credentials). Without it the
    // browser uses `proxy` directly and cannot use one with credentials.
    bool browser_proxy_relay = false;
    bool headless = true;
    bool ignore_unsupported_parameters = false;
    // A `*-search` model request carrying function declarations either drops
    // them to keep Google Search (true) or keeps the caller's tools unchanged
    // without injecting search (false); upstream rejects mixing the two.
    bool search_model_drop_functions = true;
    // Whether /v1/models and /v1beta/models expand synthetic `*-search` variants.
    // Direct calls to `*-search` models continue to work when false.
    bool expose_search_variants = true;
    // Default safety threshold injected into Gemini/Gemma non-image requests when
    // neither the caller nor model_defaults supplies safetySettings ("UNSET" skips injection).
    std::string default_safety_threshold = "OFF";
    // Duration in seconds for automatic temporary backend failover on repeated
    // post-recovery 403s (0 disables automatic failover).
    unsigned backend_failover_seconds = 21600;
    // Retry empty ordinary continuation HTTP denials within one answer.
    bool continuation_retry_enabled = true;
    // Optional memory saving: stop the browser after this many seconds without
    // work (0 = keep it running). The next request starts it again.
    unsigned browser_idle_seconds = 0;
    // Keep a non-streaming generation's connection alive behind reverse
    // proxies (0 = off): after this many seconds without a result, commit a
    // 200 JSON response and write one newline per interval until it is ready.
    unsigned nonstream_keepalive_seconds = 0;
    unsigned request_retention_days = 90;
    Limits limits;
    CooldownConfig cooldown;
    DownloadsConfig downloads;
    CatalogsConfig catalogs;
    ProxyPoolConfig proxy_pool;
    LoggingConfig logging;
    json::object model_aliases;
    json::array configured_models;
    json::object model_defaults;
    // Per-model replacements of the tier quota catalog (see tier_quota.hpp):
    // {model: {free|plus|pro|ultra: null | {requests, tokens}}}.
    json::object tier_quotas;
    static fs::path default_directory();
    static Config load(const fs::path& file, const json::object& overrides = {});
    json::object to_json(bool portable_paths = false) const;
    void save() const;
    std::optional<std::string> authenticate(std::string_view secret) const;
    std::optional<std::string> authenticate_cookie_import(std::string_view secret) const;
    Config patched(const json::object& patch) const;
    std::optional<std::string> authenticate_admin(std::string_view secret) const;
    void validate() const;
    bool admin_key_is_default() const { return admin_key == default_admin_key; }
};
bool restart_required(const Config& previous, const Config& next);
// Throws 400 admin_password_invalid unless `next` may replace `current` as the
// management password: 8..4096 visible ASCII, not the default, not unchanged.
void validate_admin_password(std::string_view next, std::string_view current);
// Loopback, private (RFC 1918, IPv6 ULA) and link-local addresses, including
// IPv4-mapped IPv6. Unparseable text is not local.
bool local_network_address(std::string_view address);
// Whether `url` is a validated HTTP(S) remote URL without credentials or
// fragments; plaintext `http://` is permitted only for localhost or
// local_network_address() hosts. When `allow_query` is false, `?` is rejected.
bool valid_remote_url(std::string_view url, bool allow_query = false);
// Whether `url` is a validated plaintext `http://` URL pointing to localhost or
// a private/loopback/link-local address (used by downloaders to permit local mirrors).
bool is_local_http_url(std::string_view url);
// Rewrites https://github.com/... and https://raw.githubusercontent.com/... URLs
// through `mirror` (either replacing `{url}` or prefixing `<mirror>/<url>`).
std::string rewrite_github_url(std::string_view url, std::string_view mirror);
}
