// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/management.hpp"
#include "ais2api/backend_router.hpp"
#include "ais2api/diagnostics.hpp"
#include "ais2api/log_sources.hpp"
#include "ais2api/proxy.hpp"
#include "ais2api/proxy_pool.hpp"
#include "ais2api/quota_service.hpp"
#include "ais2api/region.hpp"
#include "ais2api/runtime.hpp"
#include <algorithm>
#include <cctype>
#include <optional>

namespace ais2api {
namespace {
std::string identifier(const json::object& command) {
    auto id = string_or(command, "id");
    if (id.empty()) throw Error(400, "invalid_command", "An id is required");
    return id;
}

json::object account_summary(const json::object& input) {
    json::object output;
    for (auto key : {"id", "name", "email", "auth_user", "disabled", "expired", "failures", "fingerprint",
                     "firefox_identity", "backend", "effective_backend", "backend_switched_until",
                     "benefit_tier", "benefit_tier_at", "daily_usage",
                     "proxy_id", "proxy_pinned", "effective_proxy_id", "proxy_status"}) {
        if (auto value = input.if_contains(key)) output[key] = *value;
    }
    return output;
}

void attach_account_proxies(Store& store, const Config& config, ProxyPool* proxy_pool, json::array& accounts) {
    const auto all_bindings = store.all_account_proxies();
    const auto counts = ProxyPool::count_bindings(all_bindings);
    std::optional<ProxyPool> offline_pool;
    ProxyPool* active_pool = proxy_pool;
    if (!active_pool) {
        offline_pool.emplace(config);
        active_pool = &*offline_pool;
    }
    for (auto& item : accounts) {
        if (!item.is_object()) continue;
        auto& obj = item.as_object();
        const auto id = string_or(obj, "id");
        std::optional<AccountProxyBinding> opt_binding;
        if (const auto it = all_bindings.find(id); it != all_bindings.end())
            opt_binding = it->second;
        const auto view = active_pool->inspect_account(id, opt_binding, &counts);
        obj["proxy_id"] = view.proxy_id;
        obj["proxy_pinned"] = view.proxy_pinned;
        obj["effective_proxy_id"] = view.effective_proxy_id;
        obj["proxy_status"] = view.proxy_status;
    }
}

bool sensitive_key(std::string key) {
    if (key == "cookie_import_max_accounts" || key == "cookie_import_timeout_seconds") return false;
    std::transform(key.begin(), key.end(), key.begin(),
                   [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    if (key == "admin_key") return true;
    if (key == "token" || key.ends_with("_token") || key == "accesstoken" || key == "refreshtoken") return true;
    for (auto fragment : {"password", "secret", "cookie", "authorization", "api_key", "apikey", "thoughtsignature"})
        if (key.find(fragment) != std::string::npos) return true;
    return false;
}

void redact(json::value& value) {
    if (value.is_array()) {
        for (auto& item : value.as_array()) redact(item);
    } else if (value.is_object()) {
        for (auto& entry : value.as_object()) {
            if (sensitive_key(std::string(entry.key()))) entry.value() = "***";
            else if (entry.key() == "proxy" && entry.value().is_string())
                entry.value() = redact_proxy_url(std::string_view(entry.value().as_string().data(),
                                                                  entry.value().as_string().size()));
            else if (entry.key() == "proxy_pool" && entry.value().is_object()) {
                auto& pool = entry.value().as_object();
                if (auto* proxies = pool.if_contains("proxies"); proxies && proxies->is_array()) {
                    for (auto& item : proxies->as_array()) {
                        if (item.is_object()) {
                            auto& proxy_obj = item.as_object();
                            if (auto* url = proxy_obj.if_contains("url"); url && url->is_string()) {
                                *url = redact_proxy_url(std::string_view(url->as_string().data(),
                                                                         url->as_string().size()));
                            }
                        }
                    }
                }
                redact(entry.value());
            } else redact(entry.value());
        }
    }
}

// Stored values plus what the browser will actually present; empty stored
// timezone/locale follow this computer's region settings.
json::object fingerprint_view(Store& store, const Config& config, std::string_view id, const BrowserFingerprint& fingerprint) {
    const auto timezone = host_timezone(), locale = host_locale();
    const std::string backend = fingerprint.backend.empty() ? std::string(adopted_backend(config.default_account_backend)) : fingerprint.backend;
    std::string effective(effective_backend(backend, config.default_account_backend));
    std::optional<std::int64_t> switched_until;
    if (backend == "auto") {
        if (const auto switched = store.backend_switch(id)) {
            if (firefox_backend_ready(switched->backend, config)) {
                effective = switched->backend;
                switched_until = switched->until;
            }
        }
    }
    const auto firefox = store.firefox_identity(id);
    // Firefox identities present the host OS they were generated on.
    std::string platform(fingerprint_platform());
    if (firefox && !string_or(*firefox, "os").empty()) platform = string_or(*firefox, "os");
    json::object result{{"seed", fingerprint.seed}, {"platform", platform},
                        {"timezone", fingerprint.timezone}, {"locale", fingerprint.locale},
                        {"effective_timezone", fingerprint.timezone.empty() ? timezone : fingerprint.timezone},
                        {"effective_locale", fingerprint.locale.empty() ? locale : fingerprint.locale},
                        {"host_timezone", timezone}, {"host_locale", locale},
                        {"backend", backend}, {"effective_backend", effective}, {"identity", identity_family(effective)},
                        {"firefox_identity_saved", firefox.has_value()}, {"spidermonkey_available", spidermonkey_available()}};
    if (switched_until) result["backend_switched_until"] = *switched_until;
    return result;
}
json::object fingerprint_view(Store& store, const Config& config, std::string_view id) {
    return fingerprint_view(store, config, id, store.fingerprint(id));
}
std::string backend_value(const json::object& command) {
    const auto value = command.if_contains("backend");
    if (!value || !value->is_string() || !valid_account_backend(value->as_string()))
        throw Error(400, "invalid_backend", "backend must be auto, camoufox or spidermonkey");
    if (value->as_string() == "spidermonkey" && !spidermonkey_available())
        throw Error(400, "backend_unavailable", "This build does not include the SpiderMonkey backend");
    return std::string(value->as_string());
}
void validate_legacy_confirmation(const json::object& command) {
    const auto value = command.if_contains("confirm_identity_change");
    if (value && !value->is_bool())
        throw Error(400, "invalid_command", "confirm_identity_change must be a boolean");
}
}

json::object manage(Store& store, Config& config, const json::object& command, ProxyPool* proxy_pool) {
    auto name = string_or(command, "command");
    // Accounts stored since the last command settle on the default backend.
    if (name.starts_with("accounts.")) adopt_backends(store, config);
    if (name == "accounts.fingerprint") return fingerprint_view(store, config, identifier(command));
    if (name == "accounts.fingerprint.regenerate") {
        const auto id = identifier(command);
        return fingerprint_view(store, config, id, store.regenerate_fingerprint(id));
    }
    if (name == "accounts.fingerprint.update") {
        std::optional<std::string> timezone, locale, backend;
        bool any = false;
        for (const auto& field : command) {
            const auto key = field.key();
            if (key == "command" || key == "id" || key == "confirm_identity_change") continue;
            if (key == "backend") {
                backend = backend_value(command);
                any = true;
                continue;
            }
            if (key != "timezone" && key != "locale")
                throw Error(400, "invalid_command", "Unknown fingerprint field");
            // null or "" restores the host default.
            if (!field.value().is_null() && !field.value().is_string())
                throw Error(400, "invalid_command", "Fingerprint timezone and locale must be strings or null");
            std::string value = field.value().is_string() ? std::string(field.value().as_string()) : std::string{};
            (key == "timezone" ? timezone : locale) = std::move(value);
            any = true;
        }
        if (!any) throw Error(400, "invalid_command", "Fingerprint update requires timezone, locale or backend");
        const auto id = identifier(command);
        validate_legacy_confirmation(command);
        if (timezone || locale) store.set_fingerprint_region(id, timezone, locale);
        if (backend) store.set_backend(id, *backend);
        return fingerprint_view(store, config, id);
    }
    // Moves every account to one backend (all Firefox-family backends share
    // the same identity family).
    if (name == "accounts.backend.all") {
        for (const auto& field : command)
            if (field.key() != "command" && field.key() != "backend" && field.key() != "confirm_identity_change")
                throw Error(400, "invalid_command", "Unknown account backend field");
        const auto backend = backend_value(command);
        validate_legacy_confirmation(command);
        std::size_t updated = 0;
        const auto accounts = store.accounts();
        for (const auto& account : accounts)
            if (store.fingerprint(account.id).backend != backend) {
                store.set_backend(account.id, backend);
                ++updated;
            }
        return {{"backend", backend}, {"updated", updated}, {"identity_changed", 0}};
    }
    if (name == "accounts.list") {
        json::array accounts;
        for (auto& item : store.account_status(config)) accounts.push_back(account_summary(item.as_object()));
        // The same quota view whether the service answers or the command runs
        // offline (see annotate_quota).
        annotate_quota(accounts, stored_tier_policy(store, config));
        attach_account_proxies(store, config, proxy_pool, accounts);
        return {{"accounts", accounts}, {"quota_resets_at", next_quota_reset(unix_seconds())}};
    }
    if (name == "accounts.import") {
        auto input = command.if_contains("input");
        if (!input) throw Error(400, "invalid_command", "Account import input is required");
        auto imported = store.import_accounts(*input, string_or(command, "name"));
        adopt_backends(store, config);
        json::array accounts;
        for (auto& item : imported) {
            auto summary = account_summary(item.as_object());
            const auto id = string_or(summary, "id");
            if (auto backend = store.account_backend(id)) {
                summary["backend"] = *backend;
                summary["effective_backend"] = effective_backend(*backend, config.default_account_backend);
            }
            accounts.push_back(std::move(summary));
        }
        attach_account_proxies(store, config, proxy_pool, accounts);
        return {{"imported", accounts.size()}, {"accounts", accounts}};
    }
    if (name == "accounts.update") {
        for (const auto& field : command)
            if (field.key() != "command" && field.key() != "id" && field.key() != "name" &&
                field.key() != "disabled" && field.key() != "proxy_id")
                throw Error(400, "invalid_command", "Unknown account update field");
        auto id_value = command.if_contains("id");
        if (!id_value || !id_value->is_string()) throw Error(400, "invalid_command", "Account id must be a string");
        auto id = identifier(command);
        auto name_value = command.if_contains("name");
        auto disabled_value = command.if_contains("disabled");
        auto proxy_id_value = command.if_contains("proxy_id");
        if ((!name_value && !disabled_value && !proxy_id_value) ||
            (name_value && !name_value->is_string()) ||
            (disabled_value && !disabled_value->is_bool()))
            throw Error(400, "invalid_command", "Account update requires a string name, boolean disabled or proxy_id");
        json::object patch;
        if (name_value) patch["name"] = *name_value;
        if (disabled_value) patch["disabled"] = *disabled_value;
        if (proxy_id_value) {
            if (!proxy_id_value->is_null() && !proxy_id_value->is_string())
                throw Error(400, "invalid_proxy_id", "proxy_id must be a string or null");
            std::string proxy_id = proxy_id_value->is_string()
                                       ? std::string(proxy_id_value->as_string().data(),
                                                     proxy_id_value->as_string().size())
                                       : std::string{};
            if (!valid_account_proxy_id(proxy_id))
                throw Error(400, "invalid_proxy_id", "Invalid account proxy_id");
            if (!proxy_id.empty() && proxy_id != "direct" && proxy_id != "global") {
                const bool found = std::any_of(
                    config.proxy_pool.proxies.begin(), config.proxy_pool.proxies.end(),
                    [&](const ProxyPoolEntry& entry) { return entry.id == proxy_id; });
                if (!found)
                    throw Error(400, "invalid_proxy_id", "Unknown proxy pool entry");
            }
            patch["proxy_id"] = std::move(proxy_id);
        }
        store.update_account_metadata(id, patch);
        if (proxy_id_value && proxy_pool != nullptr) proxy_pool->forget_account(id);
        return {{"ok", true}, {"id", id}};
    }
    if (name == "accounts.select" || name == "accounts.remove" || name == "accounts.reset") {
        auto id = identifier(command);
        // Resolve first so removal/reset of an unknown id cannot claim success.
        (void)store.account(id);
        if (name == "accounts.select") store.select_account(id);
        else if (name == "accounts.remove") {
            store.remove_account(id);
            if (proxy_pool != nullptr) proxy_pool->forget_account(id);
        } else store.reset_account(id);
        return {{"ok", true}, {"id", id}};
    }
    if (name == "keys.list") {
        json::array keys;
        if (!config.api_key.empty())
            keys.push_back(json::object{{"id", "config"}, {"name", "Configured API key"},
                                        {"source", "config"}});
        return {{"source", "config"}, {"configured", !config.api_key.empty()}, {"keys", keys}};
    }
    if (name == "keys.create" || name == "keys.revoke")
        throw Error(409, "keys_managed_in_config",
                    "Edit api_key in config.json, then run config reload or restart; clear it to revoke access");
    if (name == "stats") return store.stats();
    if (name == "diagnostics.events") return store.backend_events();
    if (name == "diagnostics.report") {
        // The service is not running: no service status or browser state.
        DiagnosticsSources sources;
        sources.runtime = doctor(config, Config::default_directory(), store.stored_backends());
        sources.config = config;
        sources.accounts = store.account_status(config);
        sources.events = store.backend_events();
        auto excerpt = recent_journal_records(logs::Journal(
            config.data_dir,
            static_cast<std::uint64_t>(config.logging.rotate_mb) * 1024ull * 1024ull,
            config.logging.keep_files, config.logging.mirror_to_service_log));
        sources.journal = std::move(excerpt.failures);
        sources.timeline = std::move(excerpt.timeline);
        sources.logs = log_sources(config.data_dir);
        sources.debug_logging = json::object{
            {"active", false},
            {"started_at_ms", static_cast<std::int64_t>(0)},
            {"expires_at_ms", static_cast<std::int64_t>(0)},
            {"duration_seconds", static_cast<std::uint64_t>(0)},
            {"remaining_seconds", static_cast<std::uint64_t>(0)},
            {"effective_level", config.logging.level},
            {"configured_level", config.logging.level},
            {"effective_http_audit", config.logging.http_audit},
            {"configured_http_audit", config.logging.http_audit},
        };
        sources.platform = runtime_platform();
        return safe_report(sources);
    }
    if (name == "config.show") {
        json::value value(config.to_json());
        redact(value);
        return {{"config", value}, {"config_file", config.config_file.string()}};
    }
    if (name == "config.validate") {
        config.validate();
        return {{"valid", true}, {"config_file", config.config_file.string()}};
    }
    throw Error(400, "invalid_command", "Unknown management command");
}
}
