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
    CHECK(runtime_top_keys.size() == 34);
    CHECK_FALSE(runtime_top_keys.contains("browser_backend"));
    CHECK(runtime_top_keys.contains("default_account_backend"));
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

    // 5. Verify all 5 event topics and key RPC methods
    const auto &topics = acp_schema.at("x-event-topics").as_array();
    CHECK(topics.size() == 5);
    for (const auto &t : topics) CHECK(acp::valid_event_topic(t.as_string()));

    std::set<std::string> methods;
    for (const auto &m : acp_schema.at("x-rpc-methods").as_array())
        methods.insert(std::string(m.as_string()));
    for (const char *required : {"domain.status", "domain.config.patch", "auth.change_password",
                                 "service.stop", "events.subscribe", "logs.tail", "queue.snapshot",
                                 "queue.cancel", "queue.drain", "vault.export", "vault.import",
                                 "browser.recycle", "domain.usage.timeseries"}) {
        CAPTURE(required);
        CHECK(methods.contains(required));
    }

    // 6. Verify Config::admin_http_enabled defaults & hot-reload behavior
    Config prev;
    prev.data_dir = fs::absolute("data").lexically_normal();
    CHECK(prev.admin_http_enabled == true);
    Config next = prev.patched({{"admin_http_enabled", false}});
    CHECK(next.admin_http_enabled == false);
    CHECK_FALSE(restart_required(prev, next));

    // 7. Verify RuntimeSummary schema is identical across OpenAPI and ACP v2
    const auto &openapi_runtime = openapi.at("components").at("schemas").at("RuntimeSummary");
    const auto &acp_runtime = acp_schema.at("$defs").at("RuntimeSummary");
    CHECK(openapi_runtime == acp_runtime);
    const auto &openapi_diag_props = openapi.at("paths")
                                         .at("/diagnostics")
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
    const auto &acp_diag_props =
        acp_schema.at("$defs").at("DiagnosticsSummary").at("properties").as_object();
    CHECK(acp_diag_props.at("runtime").as_object().at("$ref") == "#/$defs/RuntimeSummary");
}
