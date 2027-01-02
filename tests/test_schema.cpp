// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/acp.hpp"
#include "ais2api/config.hpp"
#include "ais2api/vault.hpp"
#include <catch2/catch_test_macros.hpp>
#include <set>
#include <string>

using namespace ais2api;

namespace {

std::set<std::string> object_keys(const json::object &obj) {
    std::set<std::string> keys;
    for (const auto &entry : obj) keys.emplace(entry.key());
    return keys;
}

std::set<std::string> query_param_names(const json::array &params) {
    std::set<std::string> names;
    for (const auto &item : params) {
        const auto &obj = item.as_object();
        if (obj.at("in").as_string() == "query") {
            names.emplace(obj.at("name").as_string());
        }
    }
    return names;
}

bool has_header_param(const json::array &params, std::string_view name) {
    for (const auto &item : params) {
        const auto &obj = item.as_object();
        if (obj.at("in").as_string() == "header" && obj.at("name").as_string() == name) {
            return true;
        }
    }
    return false;
}

void check_log_schemas(const json::object &log_page, const json::object &raw_log_page) {
    const auto &log_props = log_page.at("properties").as_object();
    REQUIRE(log_props.contains("oldest_cursor"));
    CHECK(log_props.at("oldest_cursor").as_object().at("type") == "string");
    CHECK(log_props.at("oldest_cursor").as_object().at("pattern") == "^[0-9]+$");

    const auto &record_schema = log_props.at("entries")
                                    .as_object()
                                    .at("items")
                                    .as_object()
                                    .at("properties")
                                    .as_object()
                                    .at("record")
                                    .as_object();
    CHECK(record_schema.at("additionalProperties") == true);
    const auto &record_props = record_schema.at("properties").as_object();
    CHECK(record_props.contains("timestamp"));
    CHECK(record_props.contains("id"));
    CHECK(record_props.contains("event"));
    REQUIRE(record_props.contains("level"));
    const auto &level_enum = record_props.at("level").as_object().at("enum").as_array();
    const json::array expected_levels = {"debug", "info", "warn", "error"};
    CHECK(level_enum == expected_levels);

    const auto &raw_props = raw_log_page.at("properties").as_object();
    REQUIRE(raw_props.contains("truncated_head"));
    CHECK(raw_props.at("truncated_head").as_object().at("type") == "boolean");
}

} // namespace

TEST_CASE("management.openapi.json and acp-v2.schema.json stay in sync", "[schema][acp]") {
    const fs::path root(AIS2API_SOURCE_DIR);
    const auto config_schema =
        json::parse(read_file(root / "schemas" / "config.schema.json", 1 << 20)).as_object();
    const auto openapi =
        json::parse(read_file(root / "schemas" / "management.openapi.json", 4 << 20)).as_object();
    const auto acp_schema =
        json::parse(read_file(root / "schemas" / "acp-v2.schema.json", 2 << 20)).as_object();

    const auto &config_schema_props = config_schema.at("properties").as_object();
    const auto &openapi_config_props = openapi.at("components")
                                           .at("schemas")
                                           .at("ConfigPatch")
                                           .at("properties")
                                           .as_object();
    const auto &acp_config_props =
        acp_schema.at("$defs").at("ConfigPatchShared").at("properties").as_object();

    // 1. Verify admin_http_enabled across all three config schemas
    for (const auto *props : {&config_schema_props, &openapi_config_props, &acp_config_props}) {
        REQUIRE(props->contains("admin_http_enabled"));
        const auto &ahe = props->at("admin_http_enabled").as_object();
        CHECK(ahe.at("type") == "boolean");
        CHECK(ahe.at("default") == true);
    }

    // 2. Enforce strict bidirectional key-set equality across Config::to_json() and all 3 schemas
    const json::object runtime_config = Config{}.to_json();
    const std::set<std::string> runtime_top_keys = object_keys(runtime_config);
    CHECK(runtime_top_keys.size() == 36);
    CHECK_FALSE(runtime_top_keys.contains("browser_backend"));
    CHECK(runtime_top_keys.contains("default_account_backend"));
    CHECK(runtime_top_keys.contains("proxy_pool"));
    CHECK(runtime_top_keys.contains("logging"));
    CHECK(object_keys(config_schema_props) == runtime_top_keys);
    CHECK(object_keys(openapi_config_props) == runtime_top_keys);
    CHECK(object_keys(acp_config_props) == runtime_top_keys);

    const auto &runtime_limits = runtime_config.at("limits").as_object();
    const auto &config_limits = config_schema_props.at("limits").at("properties").as_object();
    const auto &openapi_limits = openapi_config_props.at("limits").at("properties").as_object();
    const auto &acp_limits = acp_config_props.at("limits").at("properties").as_object();
    const std::set<std::string> runtime_limit_keys = object_keys(runtime_limits);
    CHECK(runtime_limit_keys.size() == 14);
    CHECK(object_keys(config_limits) == runtime_limit_keys);
    CHECK(object_keys(openapi_limits) == runtime_limit_keys);
    CHECK(object_keys(acp_limits) == runtime_limit_keys);
    CHECK(config_limits.at("max_continuation_retries").as_object().at("minimum").as_int64() == 0);
    CHECK(openapi_limits.at("max_continuation_retries").as_object().at("minimum").as_int64() == 0);
    CHECK(acp_limits.at("max_continuation_retries").as_object().at("minimum").as_int64() == 0);

    // 2a. Verify limits.request_bytes upper bound matches Config::validate() (64 MiB)
    constexpr std::int64_t kMaxRequestBytes = 67108864;
    CHECK(config_limits.at("request_bytes").as_object().at("maximum").as_int64() ==
          kMaxRequestBytes);
    CHECK(openapi_limits.at("request_bytes").as_object().at("maximum").as_int64() ==
          kMaxRequestBytes);
    CHECK(acp_limits.at("request_bytes").as_object().at("maximum").as_int64() == kMaxRequestBytes);

    Config valid_limit_cfg;
    valid_limit_cfg.data_dir = fs::absolute("data").lexically_normal();
    valid_limit_cfg.limits.request_bytes = static_cast<std::size_t>(kMaxRequestBytes);
    CHECK_NOTHROW(valid_limit_cfg.validate());

    Config over_limit_cfg = valid_limit_cfg;
    over_limit_cfg.limits.request_bytes = static_cast<std::size_t>(kMaxRequestBytes) + 1u;
    bool rejected_over_limit = false;
    try {
        over_limit_cfg.validate();
    } catch (const Error &err) {
        rejected_over_limit = (err.code == "invalid_config");
    }
    CHECK(rejected_over_limit);

    // 2b. Verify cooldown, downloads, and catalogs sub-properties stay in sync across Config::to_json() and all 3 schemas
    const auto &runtime_cooldown = runtime_config.at("cooldown").as_object();
    const auto &config_cooldown = config_schema_props.at("cooldown").at("properties").as_object();
    const auto &openapi_cooldown = openapi_config_props.at("cooldown").at("properties").as_object();
    const auto &acp_cooldown = acp_config_props.at("cooldown").at("properties").as_object();
    const std::set<std::string> runtime_cooldown_keys = object_keys(runtime_cooldown);
    CHECK(runtime_cooldown_keys.size() == 11);
    CHECK(object_keys(config_cooldown) == runtime_cooldown_keys);
    CHECK(object_keys(openapi_cooldown) == runtime_cooldown_keys);
    CHECK(object_keys(acp_cooldown) == runtime_cooldown_keys);
    for (const auto &entry : config_cooldown) {
        const std::string key(entry.key());
        CAPTURE(key);
        REQUIRE(openapi_cooldown.contains(key));
        REQUIRE(acp_cooldown.contains(key));
        CHECK(openapi_cooldown.at(key).at("type") == entry.value().at("type"));
        CHECK(acp_cooldown.at(key).at("type") == entry.value().at("type"));
        CHECK(openapi_cooldown.at(key).at("default") == entry.value().at("default"));
    }

    const auto &runtime_downloads = runtime_config.at("downloads").as_object();
    const auto &config_downloads = config_schema_props.at("downloads").at("properties").as_object();
    const auto &openapi_downloads = openapi_config_props.at("downloads").at("properties").as_object();
    const auto &acp_downloads = acp_config_props.at("downloads").at("properties").as_object();
    const std::set<std::string> runtime_downloads_keys = object_keys(runtime_downloads);
    CHECK(runtime_downloads_keys.size() == 1);
    CHECK(object_keys(config_downloads) == runtime_downloads_keys);
    CHECK(object_keys(openapi_downloads) == runtime_downloads_keys);
    CHECK(object_keys(acp_downloads) == runtime_downloads_keys);
    for (const auto &entry : config_downloads) {
        const std::string key(entry.key());
        CAPTURE(key);
        REQUIRE(openapi_downloads.contains(key));
        REQUIRE(acp_downloads.contains(key));
        CHECK(openapi_downloads.at(key).at("type") == entry.value().at("type"));
        CHECK(acp_downloads.at(key).at("type") == entry.value().at("type"));
        CHECK(openapi_downloads.at(key).at("default") == entry.value().at("default"));
    }

    const auto &runtime_catalogs = runtime_config.at("catalogs").as_object();
    const auto &config_catalogs = config_schema_props.at("catalogs").at("properties").as_object();
    const auto &openapi_catalogs = openapi_config_props.at("catalogs").at("properties").as_object();
    const auto &acp_catalogs = acp_config_props.at("catalogs").at("properties").as_object();
    const std::set<std::string> runtime_catalogs_keys = object_keys(runtime_catalogs);
    CHECK(runtime_catalogs_keys.size() == 2);
    CHECK(object_keys(config_catalogs) == runtime_catalogs_keys);
    CHECK(object_keys(openapi_catalogs) == runtime_catalogs_keys);
    CHECK(object_keys(acp_catalogs) == runtime_catalogs_keys);
    for (const auto &entry : config_catalogs) {
        const std::string key(entry.key());
        CAPTURE(key);
        REQUIRE(openapi_catalogs.contains(key));
        REQUIRE(acp_catalogs.contains(key));
        CHECK(openapi_catalogs.at(key).at("type") == entry.value().at("type"));
        CHECK(acp_catalogs.at(key).at("type") == entry.value().at("type"));
        CHECK(openapi_catalogs.at(key).at("default") == entry.value().at("default"));
    }

    // 2b (cont.). Verify proxy_pool sub-properties and ProxyPoolEntry stay in sync across Config::to_json() and all 3 schemas
    const auto &runtime_proxy_pool = runtime_config.at("proxy_pool").as_object();
    const auto &config_proxy_pool =
        config_schema_props.at("proxy_pool").at("properties").as_object();
    const auto &openapi_proxy_pool =
        openapi_config_props.at("proxy_pool").at("properties").as_object();
    const auto &acp_proxy_pool = acp_config_props.at("proxy_pool").at("properties").as_object();
    const std::set<std::string> runtime_proxy_pool_keys = object_keys(runtime_proxy_pool);
    CHECK(runtime_proxy_pool_keys.size() == 8);
    CHECK(object_keys(config_proxy_pool) == runtime_proxy_pool_keys);
    CHECK(object_keys(openapi_proxy_pool) == runtime_proxy_pool_keys);
    CHECK(object_keys(acp_proxy_pool) == runtime_proxy_pool_keys);
    for (const auto &entry : config_proxy_pool) {
        const std::string key(entry.key());
        CAPTURE(key);
        REQUIRE(openapi_proxy_pool.contains(key));
        REQUIRE(acp_proxy_pool.contains(key));
        CHECK(openapi_proxy_pool.at(key).at("type") == entry.value().at("type"));
        CHECK(acp_proxy_pool.at(key).at("type") == entry.value().at("type"));
        CHECK(openapi_proxy_pool.at(key).at("default") == entry.value().at("default"));
        CHECK(acp_proxy_pool.at(key).at("default") == entry.value().at("default"));
    }
    const json::array expected_failover_policies = {"strict", "sticky_failover"};
    const std::set<std::string> expected_proxy_entry_keys = {"id", "name", "url", "enabled",
                                                             "relay"};
    const json::array expected_proxy_entry_required = {"id", "url"};
    const json::array expected_nullable_bool = {"boolean", "null"};
    for (const auto *pp_props : {&config_proxy_pool, &openapi_proxy_pool, &acp_proxy_pool}) {
        CHECK(pp_props->at("failover_policy").as_object().at("enum").as_array() ==
              expected_failover_policies);
        CHECK(pp_props->at("health_check_interval_seconds")
                  .as_object()
                  .at("minimum")
                  .as_int64() == 0);
        CHECK(pp_props->at("health_check_interval_seconds")
                  .as_object()
                  .at("maximum")
                  .as_int64() == 86400);
        CHECK(pp_props->at("health_check_timeout_seconds").as_object().at("minimum").as_int64() ==
              1);
        CHECK(pp_props->at("health_check_timeout_seconds").as_object().at("maximum").as_int64() ==
              60);
        CHECK(pp_props->at("failure_threshold").as_object().at("minimum").as_int64() == 1);
        CHECK(pp_props->at("failure_threshold").as_object().at("maximum").as_int64() == 20);
        CHECK(pp_props->at("recovery_seconds").as_object().at("minimum").as_int64() == 10);
        CHECK(pp_props->at("recovery_seconds").as_object().at("maximum").as_int64() == 86400);

        const auto &proxies_schema = pp_props->at("proxies").as_object();
        CHECK(proxies_schema.at("maxItems").as_int64() == 64);
        const auto &entry_schema = proxies_schema.at("items").as_object();
        CHECK(entry_schema.at("additionalProperties") == false);
        CHECK(entry_schema.at("required").as_array() == expected_proxy_entry_required);
        const auto &entry_props = entry_schema.at("properties").as_object();
        CHECK(object_keys(entry_props) == expected_proxy_entry_keys);
        CHECK(entry_props.at("id").as_object().at("type") == "string");
        CHECK(entry_props.at("id").as_object().at("minLength").as_int64() == 1);
        CHECK(entry_props.at("id").as_object().at("maxLength").as_int64() == 64);
        CHECK(entry_props.at("id").as_object().at("pattern") == "^[A-Za-z0-9._-]+$");
        CHECK(entry_props.at("name").as_object().at("type") == "string");
        CHECK(entry_props.at("name").as_object().at("maxLength").as_int64() == 128);
        CHECK(entry_props.at("name").as_object().at("default") == "");
        CHECK(entry_props.at("url").as_object().at("type") == "string");
        CHECK(entry_props.at("url").as_object().at("minLength").as_int64() == 1);
        CHECK(entry_props.at("url").as_object().at("maxLength").as_int64() == 2048);
        CHECK(entry_props.at("enabled").as_object().at("type") == "boolean");
        CHECK(entry_props.at("enabled").as_object().at("default") == true);
        CHECK(entry_props.at("relay").as_object().at("type").as_array() == expected_nullable_bool);
        CHECK(entry_props.at("relay").as_object().at("default").is_null());
    }

    // 2b (cont.). Verify logging sub-properties stay in sync across Config::to_json() and all 3 schemas
    const auto &runtime_logging = runtime_config.at("logging").as_object();
    const auto &config_logging = config_schema_props.at("logging").at("properties").as_object();
    const auto &openapi_logging = openapi_config_props.at("logging").at("properties").as_object();
    const auto &acp_logging = acp_config_props.at("logging").at("properties").as_object();
    const std::set<std::string> runtime_logging_keys = object_keys(runtime_logging);
    CHECK(runtime_logging_keys.size() == 5);
    CHECK(object_keys(config_logging) == runtime_logging_keys);
    CHECK(object_keys(openapi_logging) == runtime_logging_keys);
    CHECK(object_keys(acp_logging) == runtime_logging_keys);
    for (const auto &entry : config_logging) {
        const std::string key(entry.key());
        CAPTURE(key);
        REQUIRE(openapi_logging.contains(key));
        REQUIRE(acp_logging.contains(key));
        CHECK(openapi_logging.at(key).at("type") == entry.value().at("type"));
        CHECK(acp_logging.at(key).at("type") == entry.value().at("type"));
        CHECK(openapi_logging.at(key).at("default") == entry.value().at("default"));
        CHECK(acp_logging.at(key).at("default") == entry.value().at("default"));
        CHECK(runtime_logging.at(key) == entry.value().at("default"));
    }
    const json::array expected_log_levels = {"debug", "info", "warn", "error"};
    const json::array expected_http_audits = {"off", "errors", "all"};
    for (const auto *lg_schema : {&config_schema_props.at("logging").as_object(),
                                  &openapi_config_props.at("logging").as_object(),
                                  &acp_config_props.at("logging").as_object()}) {
        CHECK(lg_schema->at("type") == "object");
        CHECK(lg_schema->at("additionalProperties") == false);
        const auto &lg_props = lg_schema->at("properties").as_object();
        CHECK(lg_props.at("level").as_object().at("enum").as_array() == expected_log_levels);
        CHECK(lg_props.at("http_audit").as_object().at("enum").as_array() == expected_http_audits);
        CHECK(lg_props.at("rotate_mb").as_object().at("minimum").as_int64() == 1);
        CHECK(lg_props.at("rotate_mb").as_object().at("maximum").as_int64() == 128);
        CHECK(lg_props.at("keep_files").as_object().at("minimum").as_int64() == 1);
        CHECK(lg_props.at("keep_files").as_object().at("maximum").as_int64() == 10);
        CHECK(lg_props.at("mirror_to_service_log").as_object().at("type") == "boolean");
    }

    // 2c. Verify /logs, /logs/stream, and ACP LogsReadParams / LogPage / RawLogPage stay in sync
    const std::set<std::string> expected_log_params = {
        "cursor", "limit",      "source",     "tail", "tail_bytes",
        "min_level", "events",  "request_id", "account_id", "q",
    };
    const auto &logs_get_params =
        openapi.at("paths").at("/logs").at("get").at("parameters").as_array();
    const auto &logs_stream_params =
        openapi.at("paths").at("/logs/stream").at("get").at("parameters").as_array();
    const auto &acp_logs_read_props =
        acp_schema.at("$defs").at("LogsReadParams").at("properties").as_object();
    CHECK(query_param_names(logs_get_params) == expected_log_params);
    CHECK(query_param_names(logs_stream_params) == expected_log_params);
    CHECK(has_header_param(logs_stream_params, "Last-Event-ID"));
    CHECK(object_keys(acp_logs_read_props) == expected_log_params);

    const auto &openapi_schemas = openapi.at("components").at("schemas").as_object();
    check_log_schemas(openapi_schemas.at("LogPage").as_object(),
                      openapi_schemas.at("RawLogPage").as_object());
    check_log_schemas(acp_schema.at("$defs").at("LogPage").as_object(),
                      acp_schema.at("$defs").at("RawLogPage").as_object());

    // 3. Verify ACP wire constants match C++ header constants byte-for-byte
    const auto &wire = acp_schema.at("x-acp-wire").as_object();
    const auto &magic = wire.at("magic").as_array();
    REQUIRE(magic.size() == 2);
    CHECK(magic[0].as_int64() == acp::kMagic0);
    CHECK(magic[1].as_int64() == acp::kMagic1);
    CHECK(wire.at("version").as_int64() == acp::kVersion);
    CHECK(wire.at("header_bytes").as_int64() == static_cast<std::int64_t>(acp::kHeaderBytes));
    CHECK(wire.at("max_payload_bytes").as_int64() == static_cast<std::int64_t>(acp::kMaxPayloadBytes));
    CHECK(wire.at("max_ping_payload_bytes").as_int64() ==
          static_cast<std::int64_t>(acp::kMaxPingPayloadBytes));
    CHECK(wire.at("max_vault_chunk_bytes").as_int64() ==
          static_cast<std::int64_t>(acp::kMaxVaultChunkBytes));
    CHECK(wire.at("max_sessions_per_transport").as_int64() ==
          static_cast<std::int64_t>(acp::kMaxSessionsPerTransport));
    CHECK(wire.at("session_event_queue_limit").as_int64() ==
          static_cast<std::int64_t>(acp::kSessionEventQueueLimit));
    CHECK(wire.at("session_control_queue_limit").as_int64() ==
          static_cast<std::int64_t>(acp::kSessionControlQueueLimit));
    CHECK(wire.at("session_max_queued_bytes").as_int64() ==
          static_cast<std::int64_t>(acp::kSessionMaxQueuedBytes));
    CHECK(wire.at("pre_auth_max_frame_bytes").as_int64() ==
          static_cast<std::int64_t>(acp::kPreAuthMaxFrameBytes));
    CHECK(wire.at("max_used_auth_nonces").as_int64() ==
          static_cast<std::int64_t>(acp::kMaxUsedAuthNonces));
    CHECK(wire.at("auth_window_seconds").as_int64() == acp::kAuthWindowSeconds);
    CHECK(wire.at("default_pre_auth_timeout_ms").as_int64() == acp::kDefaultPreAuthTimeoutMs);

    const auto &ft = wire.at("frame_types").as_object();
    CHECK(ft.at("Hello").as_int64() == static_cast<std::int64_t>(acp::FrameType::hello));
    CHECK(ft.at("HelloAck").as_int64() == static_cast<std::int64_t>(acp::FrameType::hello_ack));
    CHECK(ft.at("Auth").as_int64() == static_cast<std::int64_t>(acp::FrameType::auth));
    CHECK(ft.at("AuthAck").as_int64() == static_cast<std::int64_t>(acp::FrameType::auth_ack));
    CHECK(ft.at("RpcRequest").as_int64() == static_cast<std::int64_t>(acp::FrameType::rpc_request));
    CHECK(ft.at("RpcResponse").as_int64() == static_cast<std::int64_t>(acp::FrameType::rpc_response));
    CHECK(ft.at("StreamChunk").as_int64() == static_cast<std::int64_t>(acp::FrameType::stream_chunk));
    CHECK(ft.at("EventPush").as_int64() == static_cast<std::int64_t>(acp::FrameType::event_push));
    CHECK(ft.at("CancelStream").as_int64() == static_cast<std::int64_t>(acp::FrameType::cancel_stream));
    CHECK(ft.at("Ping").as_int64() == static_cast<std::int64_t>(acp::FrameType::ping));
    CHECK(ft.at("Pong").as_int64() == static_cast<std::int64_t>(acp::FrameType::pong));

    // 4. Verify Vault v1 constants match C++ vault.hpp
    const auto &vmeta = acp_schema.at("x-vault-v1").as_object();
    CHECK(vmeta.at("header_aad_bytes").as_int64() == static_cast<std::int64_t>(vault::kHeaderAadBytes));
    CHECK(vmeta.at("salt_bytes").as_int64() == static_cast<std::int64_t>(vault::kSaltBytes));
    CHECK(vmeta.at("nonce_bytes").as_int64() == static_cast<std::int64_t>(vault::kNonceBytes));
    CHECK(vmeta.at("tag_bytes").as_int64() == static_cast<std::int64_t>(vault::kTagBytes));
    CHECK(vmeta.at("default_iterations").as_int64() ==
          static_cast<std::int64_t>(vault::kDefaultIterations));
    CHECK(vmeta.at("min_iterations").as_int64() == static_cast<std::int64_t>(vault::kMinIterations));
    CHECK(vmeta.at("max_iterations").as_int64() == static_cast<std::int64_t>(vault::kMaxIterations));
    CHECK(vmeta.at("min_passphrase_bytes").as_int64() ==
          static_cast<std::int64_t>(vault::kMinPassphraseBytes));

    // 5. Verify all 6 event topics and key RPC methods
    const auto &topics = acp_schema.at("x-event-topics").as_array();
    CHECK(topics.size() == 6);
    for (const auto &t : topics) CHECK(acp::valid_event_topic(t.as_string()));
    CHECK(acp::valid_event_topic("diagnostics.debug_logging.changed"));
    CHECK(acp_schema.at("$defs")
              .at("EventPush")
              .at("properties")
              .at("topic")
              .at("enum")
              .as_array() == topics);

    std::set<std::string> methods;
    for (const auto &m : acp_schema.at("x-rpc-methods").as_array())
        methods.insert(std::string(m.as_string()));
    for (const char *required : {"domain.status", "domain.config.patch", "auth.change_password",
                                 "service.stop", "events.subscribe", "logs.tail", "queue.snapshot",
                                 "queue.cancel", "queue.drain", "vault.export", "vault.import",
                                 "browser.recycle", "domain.usage.timeseries",
                                 "domain.proxies.status", "domain.proxies.check",
                                 "domain.diagnostics.debug_logging"}) {
        CAPTURE(required);
        CHECK(methods.contains(required));
    }

    // 6. Verify Config::admin_http_enabled and Config::proxy_pool defaults & hot-reload behavior
    Config prev;
    prev.data_dir = fs::absolute("data").lexically_normal();
    CHECK(prev.admin_http_enabled == true);
    Config next = prev.patched({{"admin_http_enabled", false}});
    CHECK(next.admin_http_enabled == false);
    CHECK_FALSE(restart_required(prev, next));

    CHECK(prev.proxy_pool.enabled == false);
    CHECK(prev.proxy_pool.failover_policy == "strict");
    CHECK(prev.proxy_pool.health_check_interval_seconds == 300u);
    CHECK(prev.proxy_pool.health_check_timeout_seconds == 10u);
    CHECK(prev.proxy_pool.health_check_url == "https://www.gstatic.com/generate_204");
    CHECK(prev.proxy_pool.failure_threshold == 3u);
    CHECK(prev.proxy_pool.recovery_seconds == 300u);
    CHECK(prev.proxy_pool.proxies.empty());
    const json::object proxy_pool_patch{
        {"proxy_pool",
         json::object{{"enabled", true},
                      {"failover_policy", "sticky_failover"},
                      {"proxies", json::array{json::object{{"id", "node-1"},
                                                           {"name", "Local Test Node"},
                                                           {"url", "http://127.0.0.1:8080"},
                                                           {"enabled", true},
                                                           {"relay", nullptr}}}}}}};
    Config next_pp = prev.patched(proxy_pool_patch);
    CHECK(next_pp.proxy_pool.enabled == true);
    CHECK(next_pp.proxy_pool.failover_policy == "sticky_failover");
    CHECK(next_pp.proxy_pool.proxies.size() == 1u);
    CHECK_FALSE(restart_required(prev, next_pp));

    CHECK(prev.logging.level == "info");
    CHECK(prev.logging.http_audit == "errors");
    CHECK(prev.logging.rotate_mb == 8u);
    CHECK(prev.logging.keep_files == 2u);
    CHECK(prev.logging.mirror_to_service_log == false);
    const json::object logging_patch{
        {"logging",
         json::object{{"level", "debug"},
                      {"http_audit", "all"},
                      {"rotate_mb", 16},
                      {"keep_files", 4},
                      {"mirror_to_service_log", true}}}};
    Config next_lg = prev.patched(logging_patch);
    CHECK(next_lg.logging.level == "debug");
    CHECK(next_lg.logging.http_audit == "all");
    CHECK(next_lg.logging.rotate_mb == 16u);
    CHECK(next_lg.logging.keep_files == 4u);
    CHECK(next_lg.logging.mirror_to_service_log == true);
    CHECK_FALSE(restart_required(prev, next_lg));

    // 7. Verify RuntimeSummary schema is identical across OpenAPI and ACP v2
    const auto &acp_defs = acp_schema.at("$defs").as_object();
    const auto &openapi_runtime = openapi_schemas.at("RuntimeSummary");
    const auto &acp_runtime = acp_defs.at("RuntimeSummary");
    CHECK(openapi_runtime == acp_runtime);
    const auto &openapi_paths = openapi.at("paths").as_object();
    const auto &openapi_diag_props = openapi_paths.at("/diagnostics")
                                         .at("get")
                                         .at("responses")
                                         .at("200")
                                         .at("content")
                                         .at("application/json")
                                         .at("schema")
                                         .at("properties")
                                         .as_object();
    CHECK(openapi_diag_props.at("runtime").as_object().at("$ref") ==
          "#/components/schemas/RuntimeSummary");
    const auto &acp_diag_props = acp_defs.at("DiagnosticsSummary").at("properties").as_object();
    CHECK(acp_diag_props.at("runtime").as_object().at("$ref") == "#/$defs/RuntimeSummary");

    // 8. Verify Proxy Pool REST endpoints, ACP RPC definitions, and status schemas stay in sync
    REQUIRE(openapi_paths.contains("/proxies"));
    const auto &proxies_get = openapi_paths.at("/proxies").at("get").as_object();
    CHECK(proxies_get.at("responses")
              .at("200")
              .at("content")
              .at("application/json")
              .at("schema")
              .at("$ref") == "#/components/schemas/ProxyPoolStatus");

    REQUIRE(openapi_paths.contains("/proxies/check"));
    const auto &proxies_check_post = openapi_paths.at("/proxies/check").at("post").as_object();
    CHECK(proxies_check_post.at("requestBody").at("required") == false);
    CHECK(proxies_check_post.at("requestBody")
              .at("content")
              .at("application/json")
              .at("schema")
              .at("$ref") == "#/components/schemas/ProxyCheckRequest");
    const auto &proxies_check_responses = proxies_check_post.at("responses").as_object();
    CHECK(proxies_check_responses.at("200")
              .at("content")
              .at("application/json")
              .at("schema")
              .at("$ref") == "#/components/schemas/ProxyPoolStatus");
    CHECK(proxies_check_responses.contains("400"));
    CHECK(proxies_check_responses.contains("404"));

    REQUIRE(openapi_schemas.contains("ProxyNodeStatus"));
    REQUIRE(acp_defs.contains("ProxyNodeStatus"));
    CHECK(openapi_schemas.at("ProxyNodeStatus") == acp_defs.at("ProxyNodeStatus"));
    const auto &node_status_props =
        openapi_schemas.at("ProxyNodeStatus").as_object().at("properties").as_object();
    const std::set<std::string> expected_node_status_keys = {
        "id",
        "name",
        "url_redacted",
        "has_credentials",
        "enabled",
        "relay",
        "status",
        "consecutive_failures",
        "last_checked_at",
        "last_success_at",
        "last_latency_ms",
        "unhealthy_until",
        "last_error",
        "bound_accounts",
    };
    CHECK(object_keys(node_status_props) == expected_node_status_keys);
    const json::array expected_node_statuses = {"unknown", "healthy", "degraded", "unhealthy",
                                                "disabled"};
    CHECK(node_status_props.at("status").as_object().at("enum").as_array() ==
          expected_node_statuses);
    CHECK(node_status_props.at("relay").as_object().at("type").as_array() ==
          expected_nullable_bool);

    REQUIRE(openapi_schemas.contains("ProxyPoolStatus"));
    REQUIRE(acp_defs.contains("ProxyPoolStatus"));
    const auto &openapi_pool_status = openapi_schemas.at("ProxyPoolStatus").as_object();
    const auto &acp_pool_status = acp_defs.at("ProxyPoolStatus").as_object();
    const std::set<std::string> expected_pool_status_keys = {
        "enabled",
        "failover_policy",
        "health_check_interval_seconds",
        "proxies",
    };
    CHECK(openapi_pool_status.at("additionalProperties") == false);
    CHECK(acp_pool_status.at("additionalProperties") == false);
    CHECK(openapi_pool_status.at("required") == acp_pool_status.at("required"));
    const auto &openapi_pool_props = openapi_pool_status.at("properties").as_object();
    const auto &acp_pool_props = acp_pool_status.at("properties").as_object();
    CHECK(object_keys(openapi_pool_props) == expected_pool_status_keys);
    CHECK(object_keys(acp_pool_props) == expected_pool_status_keys);
    for (const char *scalar_key :
         {"enabled", "failover_policy", "health_check_interval_seconds"}) {
        CAPTURE(scalar_key);
        CHECK(openapi_pool_props.at(scalar_key) == acp_pool_props.at(scalar_key));
    }
    CHECK(openapi_pool_props.at("failover_policy").as_object().at("enum").as_array() ==
          expected_failover_policies);
    CHECK(openapi_pool_props.at("proxies").as_object().at("items").as_object().at("$ref") ==
          "#/components/schemas/ProxyNodeStatus");
    CHECK(acp_pool_props.at("proxies").as_object().at("items").as_object().at("$ref") ==
          "#/$defs/ProxyNodeStatus");

    REQUIRE(openapi_schemas.contains("ProxyCheckRequest"));
    REQUIRE(acp_defs.contains("ProxyCheckParams"));
    CHECK(openapi_schemas.at("ProxyCheckRequest") == acp_defs.at("ProxyCheckParams"));
    CHECK(openapi_schemas.at("ProxyCheckRequest").as_object().at("additionalProperties") == false);
    CHECK(openapi_schemas.at("ProxyCheckRequest")
              .as_object()
              .at("properties")
              .as_object()
              .at("proxy_id")
              .as_object()
              .at("type") == "string");

    REQUIRE(openapi_schemas.contains("ProxyPoolDiagnosticsSummary"));
    REQUIRE(acp_defs.contains("ProxyPoolDiagnosticsSummary"));
    CHECK(openapi_schemas.at("ProxyPoolDiagnosticsSummary") ==
          acp_defs.at("ProxyPoolDiagnosticsSummary"));
    const std::set<std::string> expected_diag_pool_keys = {
        "enabled", "failover_policy", "count", "enabled_count", "healthy_count", "unhealthy_count",
    };
    CHECK(object_keys(openapi_schemas.at("ProxyPoolDiagnosticsSummary")
                          .as_object()
                          .at("properties")
                          .as_object()) == expected_diag_pool_keys);
    CHECK(openapi_diag_props.at("proxy_pool").as_object().at("$ref") ==
          "#/components/schemas/ProxyPoolDiagnosticsSummary");
    CHECK(openapi_paths.at("/diagnostics/export")
              .at("post")
              .at("responses")
              .at("200")
              .at("content")
              .at("application/json")
              .at("schema")
              .at("properties")
              .at("proxy_pool")
              .at("$ref") == "#/components/schemas/ProxyPoolDiagnosticsSummary");
    CHECK(acp_diag_props.at("proxy_pool").as_object().at("$ref") ==
          "#/$defs/ProxyPoolDiagnosticsSummary");

    // 9. Verify account PATCH/update schemas accept proxy_id and account summary schemas expose proxy fields
    auto any_of_requires = [](const json::array &any_of, std::string_view field) {
        for (const auto &branch : any_of) {
            if (!branch.is_object()) continue;
            const auto *req = branch.as_object().if_contains("required");
            if (!req || !req->is_array()) continue;
            for (const auto &item : req->as_array()) {
                if (item.is_string() && item.as_string() == field) return true;
            }
        }
        return false;
    };
    const json::array expected_nullable_string = {"string", "null"};

    const auto &patch_account_schema = openapi_paths.at("/accounts/{id}")
                                           .at("patch")
                                           .at("requestBody")
                                           .at("content")
                                           .at("application/json")
                                           .at("schema")
                                           .as_object();
    const auto &patch_account_props = patch_account_schema.at("properties").as_object();
    REQUIRE(patch_account_props.contains("proxy_id"));
    CHECK(patch_account_props.at("proxy_id").as_object().at("type").as_array() ==
          expected_nullable_string);
    CHECK(patch_account_props.at("proxy_id").as_object().at("maxLength").as_int64() == 64);
    CHECK(any_of_requires(patch_account_schema.at("anyOf").as_array(), "proxy_id"));

    REQUIRE(acp_defs.contains("AccountUpdateParams"));
    const auto &acp_account_update = acp_defs.at("AccountUpdateParams").as_object();
    const auto &acp_account_update_props = acp_account_update.at("properties").as_object();
    REQUIRE(acp_account_update_props.contains("proxy_id"));
    CHECK(acp_account_update_props.at("proxy_id").as_object().at("type").as_array() ==
          expected_nullable_string);
    CHECK(acp_account_update_props.at("proxy_id").as_object().at("maxLength").as_int64() == 64);
    CHECK(any_of_requires(acp_account_update.at("anyOf").as_array(), "proxy_id"));

    const json::array expected_account_proxy_statuses = {
        "direct",   "global",    "unassigned", "unknown", "healthy",
        "degraded", "unhealthy", "disabled",   "missing",
    };
    const auto &openapi_account_props =
        openapi_schemas.at("Account").as_object().at("properties").as_object();
    REQUIRE(acp_defs.contains("AccountSummary"));
    const auto &acp_account_props =
        acp_defs.at("AccountSummary").as_object().at("properties").as_object();
    for (const auto *account_props : {&openapi_account_props, &acp_account_props}) {
        REQUIRE(account_props->contains("proxy_id"));
        REQUIRE(account_props->contains("proxy_pinned"));
        REQUIRE(account_props->contains("effective_proxy_id"));
        REQUIRE(account_props->contains("proxy_status"));
        CHECK(account_props->at("proxy_id").as_object().at("type") == "string");
        CHECK(account_props->at("proxy_id").as_object().at("readOnly") == true);
        CHECK(account_props->at("proxy_pinned").as_object().at("type") == "boolean");
        CHECK(account_props->at("proxy_pinned").as_object().at("readOnly") == true);
        CHECK(account_props->at("effective_proxy_id").as_object().at("type") == "string");
        CHECK(account_props->at("effective_proxy_id").as_object().at("readOnly") == true);
        CHECK(account_props->at("proxy_status").as_object().at("type") == "string");
        CHECK(account_props->at("proxy_status").as_object().at("readOnly") == true);
        CHECK(account_props->at("proxy_status").as_object().at("enum").as_array() ==
              expected_account_proxy_statuses);
    }

    // 10. Verify debug_logging REST endpoint, ACP RPC/event schemas, diagnostics & status fields stay in sync
    REQUIRE(openapi_paths.contains("/diagnostics/debug-logging"));
    const auto &debug_log_post =
        openapi_paths.at("/diagnostics/debug-logging").at("post").as_object();
    CHECK(debug_log_post.at("requestBody").at("required") == true);
    CHECK(debug_log_post.at("requestBody")
              .at("content")
              .at("application/json")
              .at("schema")
              .at("$ref") == "#/components/schemas/DebugLoggingRequest");
    CHECK(debug_log_post.at("responses")
              .at("200")
              .at("content")
              .at("application/json")
              .at("schema")
              .at("$ref") == "#/components/schemas/DebugLoggingState");
    CHECK(debug_log_post.at("responses").as_object().contains("400"));

    REQUIRE(openapi_schemas.contains("DebugLoggingState"));
    REQUIRE(acp_defs.contains("DebugLoggingState"));
    CHECK(openapi_schemas.at("DebugLoggingState") == acp_defs.at("DebugLoggingState"));
    const std::set<std::string> expected_debug_state_keys = {
        "active",           "started_at_ms",         "expires_at_ms",
        "duration_seconds", "remaining_seconds",     "effective_level",
        "configured_level", "effective_http_audit",  "configured_http_audit",
    };
    const auto &debug_state_obj = openapi_schemas.at("DebugLoggingState").as_object();
    CHECK(debug_state_obj.at("additionalProperties") == false);
    CHECK(object_keys(debug_state_obj.at("properties").as_object()) == expected_debug_state_keys);
    CHECK(debug_state_obj.at("required").as_array().size() == expected_debug_state_keys.size());

    REQUIRE(openapi_schemas.contains("DebugLoggingRequest"));
    REQUIRE(acp_defs.contains("DebugLoggingParams"));
    const auto &openapi_dbg_req = openapi_schemas.at("DebugLoggingRequest").as_object();
    const auto &acp_dbg_params = acp_defs.at("DebugLoggingParams").as_object();
    CHECK(openapi_dbg_req.at("additionalProperties") == false);
    CHECK(acp_dbg_params.at("additionalProperties") == false);
    const std::set<std::string> expected_dbg_req_keys = {"enabled", "duration_minutes",
                                                         "duration_seconds"};
    CHECK(object_keys(openapi_dbg_req.at("properties").as_object()) == expected_dbg_req_keys);
    CHECK(object_keys(acp_dbg_params.at("properties").as_object()) == expected_dbg_req_keys);
    for (const auto *req_props : {&openapi_dbg_req.at("properties").as_object(),
                                  &acp_dbg_params.at("properties").as_object()}) {
        CHECK(req_props->at("enabled").as_object().at("type") == "boolean");
        CHECK(req_props->at("duration_minutes").as_object().at("minimum").as_int64() == 1);
        CHECK(req_props->at("duration_minutes").as_object().at("maximum").as_int64() == 60);
        CHECK(req_props->at("duration_seconds").as_object().at("minimum").as_int64() == 60);
        CHECK(req_props->at("duration_seconds").as_object().at("maximum").as_int64() == 3600);
    }

    REQUIRE(acp_defs.contains("DebugLoggingChangedEvent"));
    const auto &dbg_event_obj = acp_defs.at("DebugLoggingChangedEvent").as_object();
    CHECK(dbg_event_obj.at("additionalProperties") == false);
    const auto &dbg_event_props = dbg_event_obj.at("properties").as_object();
    REQUIRE(dbg_event_props.contains("reason"));
    const json::array expected_dbg_reasons = {"manual", "expired"};
    CHECK(dbg_event_props.at("reason").as_object().at("enum").as_array() == expected_dbg_reasons);
    CHECK(dbg_event_props.size() == expected_debug_state_keys.size() + 1);

    CHECK(openapi_diag_props.at("debug_logging").as_object().at("$ref") ==
          "#/components/schemas/DebugLoggingState");
    CHECK(openapi_paths.at("/diagnostics/export")
              .at("post")
              .at("responses")
              .at("200")
              .at("content")
              .at("application/json")
              .at("schema")
              .at("properties")
              .at("debug_logging")
              .at("$ref") == "#/components/schemas/DebugLoggingState");
    CHECK(acp_diag_props.at("debug_logging").as_object().at("$ref") == "#/$defs/DebugLoggingState");

    const auto &openapi_status_props =
        openapi_schemas.at("Status").as_object().at("properties").as_object();
    REQUIRE(acp_defs.contains("ServiceStatus"));
    const auto &acp_status_props =
        acp_defs.at("ServiceStatus").as_object().at("properties").as_object();
    for (const auto *status_props : {&openapi_status_props, &acp_status_props}) {
        REQUIRE(status_props->contains("debug_logging_active"));
        REQUIRE(status_props->contains("debug_logging_remaining_seconds"));
        CHECK(status_props->at("debug_logging_active").as_object().at("type") == "boolean");
        CHECK(status_props->at("debug_logging_remaining_seconds").as_object().at("type") ==
              "integer");
        CHECK(status_props->at("debug_logging_remaining_seconds")
                  .as_object()
                  .at("minimum")
                  .as_int64() == 0);
    }
}
