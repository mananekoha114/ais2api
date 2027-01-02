// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/diagnostics.hpp"
#include "ais2api/backend_router.hpp"
#include <algorithm>
#include <cctype>
#include <deque>
#include <map>
#include <vector>

namespace ais2api {
namespace {
// Codes, states, counts and flags. A longer string is no code and may be
// anything, so it is left out.
bool safe_scalar(const json::value &value) {
    if (value.is_bool() || value.is_int64() || value.is_uint64() || value.is_double()) return true;
    return value.is_string() && value.as_string().size() <= 96;
}
void copy(json::object &to, const json::object &from, std::initializer_list<std::string_view> keys) {
    for (auto key : keys)
        if (auto value = from.if_contains(key); value && safe_scalar(*value)) to[key] = *value;
}
const json::object *object_at(const json::object &from, std::string_view key) {
    auto value = from.if_contains(key);
    return value && value->is_object() ? &value->as_object() : nullptr;
}
// Gemini model names; anything else a client sent is reported as "other".
std::string model_name(std::string_view model) {
    const bool plain = !model.empty() && model.size() <= 64 && std::all_of(model.begin(), model.end(), [](unsigned char c) {
        return std::isalnum(c) || c == '.' || c == '-' || c == '_' || c == '/';
    });
    return plain ? std::string(model) : "other";
}
std::string proxy_scheme(std::string_view proxy) {
    if (proxy.empty()) return "none";
    const auto end = proxy.find("://");
    if (end == std::string_view::npos) return "other";
    std::string scheme(proxy.substr(0, end));
    std::transform(scheme.begin(), scheme.end(), scheme.begin(), [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    for (auto known : {"http", "https", "socks4", "socks4a", "socks5", "socks5h"})
        if (scheme == known) return scheme;
    return "other";
}
std::string safe_route(std::string_view route) {
    if (route.empty() || route.size() > 96 || route.front() != '/') return {};
    const bool ok = std::all_of(route.begin(), route.end(), [](unsigned char c) {
        return std::isalnum(c) || c == '/' || c == ':' || c == '-' || c == '_' || c == '*' || c == '.';
    });
    return ok ? std::string(route) : std::string{};
}
// The timeline's fields per journal event, beside "timestamp", "event" and
// the account and request labels. Each is a code, flag, count or duration;
// free text (model_discovery_not_scheduled's "reason" is an exception
// message) and wire locations or parameter names are never copied. An event
// missing here keeps its name and time only.
const std::map<std::string, std::vector<std::string_view>, std::less<>> &timeline_fields() {
    static const std::map<std::string, std::vector<std::string_view>, std::less<>> fields{
        {"generation", {"stream", "backend", "endpoint", "queue_ms", "normalize_ms", "generation_ms",
                        "ttft_ms", "input_bytes", "event_bytes", "input_tokens", "output_tokens",
                        "thought_tokens", "finish_reason", "attempts", "rounds", "error",
                        "http_status", "upstream_status", "rpc_code", "phase", "network_detail"}},
        {"generation_attempt", {"attempt", "backend", "probed"}},
        {"generation_attempt_failed", {"backend", "attempt", "round", "elapsed_ms", "status", "code",
                                       "upstream_status", "rpc_code", "quota_scope", "phase",
                                       "network_detail", "action", "delivered"}},
        {"generation_continuation", {"attempt", "round"}},
        {"generation_continuation_retry", {"attempt", "round"}},
        {"generation_stream_terminal",
         {"backend", "round", "reason", "parser_complete", "early_closed",
          "idle_before_terminal_ms", "terminal_to_done_ms"}},
        {"output_budget_exceeded", {"budget", "output"}},
        {"tier_skip", {"tier", "code"}},
        {"template_refresh", {"code"}},
        {"session_recovery", {"code", "action"}},
        {"backend_switch", {"from_backend", "to_backend", "code"}},
        {"proxy_health_changed", {"from", "to", "code", "consecutive_failures"}},
        {"account_failure", {"kind", "code", "upstream_status", "rpc_code", "quota_scope",
                             "retry_after", "cooldown_seconds", "daily_exhausted_estimate", "cooldown_disabled"}},
        {"upstream_retry", {"code", "upstream_status", "rpc_code", "quota_scope",
                            "retry_after", "delay_ms", "congestion"}},
        {"upstream_congestion", {"reason", "code", "reverted_accounts", "window_seconds"}},
        {"cooldown_probe", {"kind"}},
        {"browser_failure", {"backend", "code", "phase", "network_detail", "status",
                             "templateCaptured", "bridgeSource", "bridgeSha256"}},
        {"http_request", {"category", "method", "status", "elapsed_ms", "error"}},
        {"cookie_import", {"imported_count", "elapsed_ms"}},
        {"cookie_import_failed", {"reason", "status", "elapsed_ms"}},
        {"maintenance_started", {"action"}},
        {"maintenance_failed", {"code"}},
        {"config_saved", {"restart_required"}},
        {"browser_recycled", {"force"}},
        {"browser_idle_released", {"idle_seconds"}},
        {"runtime_leftovers_removed", {"count"}},
        {"request_history_error", {"code"}},
        {"spidermonkey_vm", {"elapsed_ms"}},
        {"spidermonkey_vm_refresh_timeout", {}},
        {"spidermonkey_redirect", {"status"}},
        {"spidermonkey_interpreter", {"hash"}},
        {"spidermonkey_identity", {"stored", "claims_host_gpu", "canvas_covered"}},
        {"camoufox_identity", {"stored", "claims_host_gpu", "canvas_covered"}},
        {"camoufox_properties_dropped", {}},
        {"backend_migrated", {"from", "to", "count"}},
        {"generation_parameters_ignored", {}},
        {"upstream_fields_ignored", {}},
        {"anthropic_parts_dropped", {}},
        {"model_discovery_scheduled", {}},
        {"model_discovery_not_scheduled", {}},
        {"maintenance_done", {}},
        {"admin_password_changed", {}},
        {"debug_logging_changed", {"active", "duration_seconds", "reason"}},
        {"journal_rotated", {}},
        {"listening", {}},
        {"stopped", {}},
    };
    return fields;
}
// Lists whose entries name client parameters or wire locations: only how
// many there were.
constexpr std::string_view counted_timeline_fields[] = {"parameters", "locations", "parts", "properties"};
std::string event_name(std::string_view event) {
    const bool plain = !event.empty() && event.size() <= 48 &&
                       std::all_of(event.begin(), event.end(), [](unsigned char c) { return std::islower(c) || c == '_'; });
    return plain ? std::string(event) : "other";
}
bool failure_record(const json::object &record) {
    const auto event = string_or(record, "event");
    if (event == "generation") return !string_or(record, "error").empty();
    for (auto name : {"generation_attempt_failed", "account_failure", "upstream_congestion", "backend_switch",
                      "session_recovery", "template_refresh", "browser_failure", "cookie_import_failed",
                      "maintenance_failed", "spidermonkey_vm_refresh_timeout"})
        if (event == name) return true;
    return false;
}
json::object service_part(const json::object &status) {
    json::object out{{"running", !status.empty()}};
    copy(out, status, {"uptime_seconds", "active", "queued", "connections", "pending_logs", "logging_healthy",
                       "usage_healthy", "ready", "debug_logging_active", "debug_logging_remaining_seconds"});
    return out;
}
json::object runtime_part(const json::object &doctor) {
    json::object out;
    copy(out, doctor, {"config_version", "browser_backend", "default_account_backend",
                       "browser_configured", "browser_exists", "manifest_available"});
    if (auto needed = doctor.if_contains("backends_needed"); needed && needed->is_array()) {
        json::array backends;
        for (const auto &backend : needed->as_array())
            if (backend == "camoufox" || backend == "spidermonkey")
                backends.push_back(backend);
        out["backends_needed"] = std::move(backends);
    }
    if (auto deprecations = doctor.if_contains("deprecations"); deprecations && deprecations->is_array()) {
        out["deprecations"] = json::array{};
    }
    if (auto model = object_at(doctor, "fpgen_model")) {
        json::object fpgen;
        copy(fpgen, *model, {"tag", "source", "state"});
        out["fpgen_model"] = std::move(fpgen);
    }
    if (auto source = object_at(doctor, "camoufox")) {
        json::object camoufox;
        copy(camoufox, *source, {"source", "current", "previous", "held", "pinned", "state", "setup_needed"});
        if (auto bundle = object_at(*source, "bundle"))
            if (auto state = bundle->if_contains("state"); state && safe_scalar(*state)) camoufox["bundle_state"] = *state;
        out["camoufox"] = std::move(camoufox);
    }
    if (auto source = object_at(doctor, "spidermonkey")) {
        json::object spidermonkey;
        copy(spidermonkey, *source, {"available", "state", "setup_needed"});
        out["spidermonkey"] = std::move(spidermonkey);
    }
    return out;
}
json::object browser_part(const json::object &diagnostics) {
    if (diagnostics.empty()) return {{"status", "not_running"}};
    json::object out;
    copy(out, diagnostics, {"backend", "default_backend", "status", "phase", "running", "isolatedContext", "templateCaptured",
                            "modelDiscovery", "chunkBytes", "cookieRefresh", "bridgeSource", "bridgeSha256"});
    // The SpiderMonkey backend: its page and program, the host files' and
    // the interpreter's digests (Google's public file), and its network marker.
    copy(out, diagnostics, {"pageLoaded", "vmsStarted", "claimedFirefox", "network", "networkStack", "benefitTier"});
    if (auto vm = object_at(diagnostics, "vm")) {
        json::object part;
        copy(part, *vm, {"ageSeconds", "interpreter"});
        out["vm"] = std::move(part);
    }
    if (auto host = object_at(diagnostics, "host")) {
        json::object part;
        copy(part, *host, {"dom", "host", "shape", "spidermonkey"});
        out["host"] = std::move(part);
    }
    if (auto proxy = object_at(diagnostics, "proxy")) {
        json::object part;
        copy(part, *proxy, {"mode", "relayError"});
        out["proxy"] = std::move(part);
    }
    if (auto browser = object_at(diagnostics, "browser")) {
        json::object part;
        copy(part, *browser, {"name", "version", "source", "pinned"});
        out["browser"] = std::move(part);
    }
    // The user agent and GPU strings describe this computer; only how the
    // identity relates to it is reported.
    if (auto identity = object_at(diagnostics, "identity")) {
        json::object part;
        copy(part, *identity, {"platform", "claimsHostGpu", "canvasCovered", "hostGpu", "model", "catalog", "generatedFor"});
        if (auto dropped = identity->if_contains("droppedProperties"); dropped && dropped->is_array())
            part["droppedProperties"] = dropped->as_array().size();
        out["identity"] = std::move(part);
    }
    return out;
}
std::string safe_log_level(std::string_view level, std::string_view fallback) {
    return logs::valid_log_level(level) ? std::string(level) : std::string(fallback);
}
std::string safe_http_audit(std::string_view mode, std::string_view fallback) {
    if (mode == "off" || mode == "errors" || mode == "all") return std::string(mode);
    return std::string(fallback);
}
json::object config_part(const Config &config) {
    const auto source = config.to_json();
    json::object out;
    out["browser_backend"] = std::string(effective_backend({}, config.default_account_backend));
    copy(out, source, {"default_account_backend", "headless", "browser_proxy_relay",
                       "browser_idle_seconds", "continuation_retry_enabled", "ignore_unsupported_parameters",
                       "nonstream_keepalive_seconds",
                       "search_model_drop_functions", "expose_search_variants",
                       "default_safety_threshold", "backend_failover_seconds",
                       "request_retention_days", "cookie_import_max_accounts",
                       "cookie_import_timeout_seconds"});
    out["proxy"] = proxy_scheme(config.proxy);
    if (auto limits = object_at(source, "limits")) {
        json::object part;
        for (const auto &entry : *limits)
            if (entry.value().is_number()) part[entry.key()] = entry.value();
        out["limits"] = std::move(part);
    }
    out["logging"] = json::object{
        {"level", safe_log_level(config.logging.level, "info")},
        {"http_audit", safe_http_audit(config.logging.http_audit, "errors")},
        {"rotate_mb", static_cast<std::uint64_t>(config.logging.rotate_mb)},
        {"keep_files", static_cast<std::uint64_t>(config.logging.keep_files)},
        {"mirror_to_service_log", config.logging.mirror_to_service_log},
    };
    return out;
}
json::object debug_logging_part(const Config &config, const json::object &live) {
    auto nonneg = [](const json::object &obj, std::string_view key, std::uint64_t fallback) -> std::uint64_t {
        if (auto value = obj.if_contains(key)) {
            if (value->is_uint64()) return value->as_uint64();
            if (value->is_int64() && value->as_int64() >= 0) return static_cast<std::uint64_t>(value->as_int64());
        }
        return fallback;
    };
    const std::string cfg_level = safe_log_level(config.logging.level, "info");
    const std::string cfg_audit = safe_http_audit(config.logging.http_audit, "errors");
    bool active = false;
    if (auto value = live.if_contains("active"); value && value->is_bool()) active = value->as_bool();
    std::string configured_level = cfg_level;
    if (auto value = live.if_contains("configured_level"); value && value->is_string())
        configured_level = safe_log_level(std::string_view(value->as_string()), cfg_level);
    std::string configured_audit = cfg_audit;
    if (auto value = live.if_contains("configured_http_audit"); value && value->is_string())
        configured_audit = safe_http_audit(std::string_view(value->as_string()), cfg_audit);
    std::string effective_level = active ? std::string("debug") : configured_level;
    if (auto value = live.if_contains("effective_level"); value && value->is_string())
        effective_level = safe_log_level(std::string_view(value->as_string()), effective_level);
    std::string effective_audit = active ? std::string("all") : configured_audit;
    if (auto value = live.if_contains("effective_http_audit"); value && value->is_string())
        effective_audit = safe_http_audit(std::string_view(value->as_string()), effective_audit);
    return {
        {"active", active},
        {"started_at_ms", active ? nonneg(live, "started_at_ms", 0) : static_cast<std::uint64_t>(0)},
        {"expires_at_ms", active ? nonneg(live, "expires_at_ms", 0) : static_cast<std::uint64_t>(0)},
        {"duration_seconds", active ? nonneg(live, "duration_seconds", 0) : static_cast<std::uint64_t>(0)},
        {"remaining_seconds", active ? nonneg(live, "remaining_seconds", 0) : static_cast<std::uint64_t>(0)},
        {"effective_level", std::move(effective_level)},
        {"configured_level", std::move(configured_level)},
        {"effective_http_audit", std::move(effective_audit)},
        {"configured_http_audit", std::move(configured_audit)},
    };
}
json::object proxy_pool_part(const Config &config, const json::object &live) {
    auto nonneg = [](const json::object &obj, std::string_view key, std::uint64_t fallback) -> std::uint64_t {
        if (auto value = obj.if_contains(key)) {
            if (value->is_uint64()) return value->as_uint64();
            if (value->is_int64() && value->as_int64() >= 0) return static_cast<std::uint64_t>(value->as_int64());
        }
        return fallback;
    };
    std::uint64_t enabled_count = 0;
    for (const auto &entry : config.proxy_pool.proxies)
        if (entry.enabled) ++enabled_count;
    bool enabled = config.proxy_pool.enabled;
    if (auto value = live.if_contains("enabled"); value && value->is_bool()) enabled = value->as_bool();
    std::string policy = config.proxy_pool.failover_policy == "sticky_failover" ? "sticky_failover" : "strict";
    if (auto value = live.if_contains("failover_policy");
        value && value->is_string() && (value->as_string() == "strict" || value->as_string() == "sticky_failover"))
        policy = std::string(value->as_string());
    return {{"enabled", enabled},
            {"failover_policy", std::move(policy)},
            {"count", nonneg(live, "count", config.proxy_pool.proxies.size())},
            {"enabled_count", nonneg(live, "enabled_count", enabled_count)},
            {"healthy_count", nonneg(live, "healthy_count", 0)},
            {"unhealthy_count", nonneg(live, "unhealthy_count", 0)}};
}
json::object events_part(const json::object &events) {
    json::object out;
    copy(out, events, {"since"});
    json::object backends;
    if (auto source = object_at(events, "backends"))
        for (const auto &backend : *source) {
            if (backend.key().size() > 32 || !backend.value().is_object()) continue;
            json::object counted;
            for (const auto &event : backend.value().as_object()) {
                if (event.key().size() > 32 || !event.value().is_object()) continue;
                json::object counts;
                copy(counts, event.value().as_object(), {"total", "last_7_days", "today", "last_at"});
                counted[event.key()] = std::move(counts);
            }
            backends[backend.key()] = std::move(counted);
        }
    out["backends"] = std::move(backends);
    return out;
}
} // namespace

json::object safe_report(const DiagnosticsSources &sources) {
    std::map<std::string, std::string, std::less<>> labels;
    json::array accounts;
    for (const auto &value : sources.accounts) {
        if (!value.is_object()) continue;
        const auto &account = value.as_object();
        auto label = "account-" + std::to_string(accounts.size() + 1);
        labels.emplace(string_or(account, "id"), label);
        json::object out{{"label", label}};
        copy(out, account, {"disabled", "expired", "firefox_identity", "backend_switched_until"});
        if (auto backend = account.if_contains("backend"); backend && backend->is_string() && valid_account_backend(backend->as_string()))
            out["backend"] = *backend;
        if (auto effective = account.if_contains("effective_backend");
            effective && effective->is_string() &&
            (effective->as_string() == "camoufox" || effective->as_string() == "spidermonkey"))
            out["effective_backend"] = *effective;
        json::array cooldowns;
        if (auto failures = account.if_contains("failures"); failures && failures->is_array())
            for (const auto &item : failures->as_array()) {
                if (!item.is_object()) continue;
                const auto &failure = item.as_object();
                const auto model = string_or(failure, "model");
                json::object cooldown{{"scope", model == "*" ? "account" : "model"}};
                if (model != "*") cooldown["model"] = model_name(model);
                copy(cooldown, failure, {"kind", "until", "count"});
                cooldowns.push_back(std::move(cooldown));
            }
        out["cooldowns"] = std::move(cooldowns);
        accounts.push_back(std::move(out));
    }
    // Request ids become "r1", "r2", ... so one request's attempts, failures
    // and result still line up across the timeline and the failures.
    std::map<std::string, std::string, std::less<>> requests;
    auto label_ids = [&](json::object &out, const json::object &record) {
        if (auto id = record.if_contains("account_id"); id && id->is_string()) {
            const auto found = labels.find(std::string_view(id->as_string()));
            out["account"] = found == labels.end() ? "removed" : found->second;
        }
        if (auto id = record.if_contains("request_id"); id && id->is_string() && !id->as_string().empty()) {
            auto [it, added] = requests.try_emplace(std::string(id->as_string()), "");
            if (added) it->second = "r" + std::to_string(requests.size());
            out["request"] = it->second;
        }
    };
    json::array timeline;
    for (const auto &value : sources.timeline) {
        if (!value.is_object()) continue;
        const auto &record = value.as_object();
        const auto event = event_name(string_or(record, "event"));
        json::object out{{"event", event}};
        copy(out, record, {"timestamp"});
        const auto &known = timeline_fields();
        if (auto fields = known.find(event); fields != known.end()) {
            if (auto lvl = record.if_contains("level");
                lvl && lvl->is_string() && logs::valid_log_level(std::string_view(lvl->as_string())))
                out["level"] = *lvl;
            for (auto key : fields->second)
                if (auto field = record.if_contains(key); field && safe_scalar(*field)) out[key] = *field;
            if (event == "http_request") {
                if (auto r = record.if_contains("route"); r && r->is_string()) {
                    if (auto clean = safe_route(std::string_view(r->as_string())); !clean.empty())
                        out["route"] = std::move(clean);
                }
            }
            if (event == "debug_logging_changed") {
                if (auto reason = out.if_contains("reason");
                    reason && (!reason->is_string() ||
                               (reason->as_string() != "manual" && reason->as_string() != "expired"))) {
                    out.erase("reason");
                }
            }
            for (auto key : counted_timeline_fields)
                if (auto field = record.if_contains(key)) {
                    if (field->is_array()) out[key] = field->as_array().size();
                    else if (field->is_int64() || field->is_uint64()) out[key] = *field;
                }
            if (auto model = record.if_contains("model"); model && model->is_string())
                out["model"] = model_name(model->as_string());
            label_ids(out, record);
        }
        timeline.push_back(std::move(out));
    }
    json::array recent;
    for (const auto &value : sources.journal) {
        if (!value.is_object() || !failure_record(value.as_object())) continue;
        const auto &record = value.as_object();
        json::object out;
        copy(out, record, {"timestamp", "event", "code", "kind", "action", "attempt", "attempts", "round",
                           "error", "reason", "status", "http_status", "upstream_status", "rpc_code",
                           "phase", "network_detail", "backend", "from_backend", "to_backend"});
        if (auto model = record.if_contains("model"); model && model->is_string())
            out["model"] = model_name(model->as_string());
        label_ids(out, record);
        recent.push_back(std::move(out));
    }
    json::array logs;
    if (auto list = sources.logs.if_contains("sources"); list && list->is_array())
        for (const auto &item : list->as_array())
            if (item.is_object()) {
                json::object out;
                copy(out, item.as_object(), {"id", "kind", "bytes", "modified"});
                logs.push_back(std::move(out));
            }
    json::object build;
    copy(build, sources.status, {"version", "build_mode"});
    copy(build, sources.runtime, {"build_mode"});
    return {{"report", "ais2api-diagnostics"}, {"format", 2}, {"generated_at", unix_seconds()},
            {"version", build.if_contains("version") ? build.at("version") : json::value(version())},
            {"build_mode", build.if_contains("build_mode") ? build.at("build_mode") : json::value(build_mode())},
            {"platform", sources.platform.empty() ? "unsupported" : sources.platform},
            {"service", service_part(sources.status)},
            {"runtime", runtime_part(sources.runtime)},
            {"browser", browser_part(sources.browser)},
            {"config", config_part(sources.config)},
            {"proxy_pool", proxy_pool_part(sources.config, sources.proxy_pool)},
            {"debug_logging", debug_logging_part(sources.config, sources.debug_logging)},
            {"events", events_part(sources.events)},
            {"accounts", std::move(accounts)},
            {"recent", std::move(recent)},
            {"timeline", std::move(timeline)},
            {"logs", std::move(logs)}};
}

JournalExcerpt recent_journal_records(const logs::Journal &journal, std::size_t failure_limit,
                                      std::size_t timeline_limit) {
    json::array failures, timeline;
    if (timeline_limit > 0 && timeline_limit <= logs::Journal::max_tail_limit) {
        const auto page = journal.read_tail(timeline_limit);
        if (auto entries = page.if_contains("entries"); entries && entries->is_array())
            for (const auto &entry : entries->as_array())
                if (auto record = entry.as_object().if_contains("record"); record && record->is_object())
                    timeline.push_back(*record);
    }
    if (failure_limit > 0 && failure_limit <= logs::Journal::max_tail_limit) {
        logs::LogFilter filter;
        filter.min_level = "warn";
        filter.events = {"generation", "generation_attempt_failed", "account_failure",
                         "upstream_congestion", "backend_switch", "session_recovery",
                         "template_refresh", "browser_failure", "cookie_import_failed",
                         "maintenance_failed", "spidermonkey_vm_refresh_timeout"};
        const auto page = journal.read_tail(failure_limit, filter);
        if (auto entries = page.if_contains("entries"); entries && entries->is_array())
            for (const auto &entry : entries->as_array())
                if (auto record = entry.as_object().if_contains("record");
                    record && record->is_object() && failure_record(record->as_object()))
                    failures.push_back(*record);
    }
    if (timeline_limit > logs::Journal::max_tail_limit || failure_limit > logs::Journal::max_tail_limit) {
        std::deque<json::object> f_dq, t_dq;
        std::string cursor = "0";
        for (;;) {
            const auto page = journal.read(cursor, 500);
            if (auto entries = page.if_contains("entries"); entries && entries->is_array())
                for (const auto &entry : entries->as_array()) {
                    auto record = entry.as_object().if_contains("record");
                    if (!record || !record->is_object()) continue;
                    if (timeline_limit > logs::Journal::max_tail_limit) {
                        t_dq.push_back(record->as_object());
                        if (t_dq.size() > timeline_limit) t_dq.pop_front();
                    }
                    if (failure_limit > logs::Journal::max_tail_limit && failure_record(record->as_object())) {
                        f_dq.push_back(record->as_object());
                        if (f_dq.size() > failure_limit) f_dq.pop_front();
                    }
                }
            if (!bool_or(page, "has_more")) break;
            const auto next = string_or(page, "next_cursor");
            if (next.empty() || next == cursor) break;
            cursor = next;
        }
        if (timeline_limit > logs::Journal::max_tail_limit)
            timeline = json::array(t_dq.begin(), t_dq.end());
        if (failure_limit > logs::Journal::max_tail_limit)
            failures = json::array(f_dq.begin(), f_dq.end());
    }
    return {std::move(failures), std::move(timeline)};
}

json::array recent_failure_records(const logs::Journal &journal, std::size_t limit) {
    return recent_journal_records(journal, limit, 0).failures;
}
} // namespace ais2api
