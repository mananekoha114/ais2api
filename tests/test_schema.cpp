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

TEST_CASE("management.openapi.json and acp-v2.schema.json stay in sync", "[schema][acp]") {
    const fs::path root(AIS2API_SOURCE_DIR);
    const auto openapi =
        json::parse(read_file(root / "schemas" / "management.openapi.json", 4 << 20)).as_object();
    const auto acp_schema =
        json::parse(read_file(root / "schemas" / "acp-v2.schema.json", 2 << 20)).as_object();

    // 1. Verify admin_http_enabled in management.openapi.json
    const auto &openapi_config_props = openapi.at("components")
                                           .at("schemas")
                                           .at("ConfigPatch")
                                           .at("properties")
                                           .as_object();
    REQUIRE(openapi_config_props.contains("admin_http_enabled"));
    const auto &ahe_openapi = openapi_config_props.at("admin_http_enabled").as_object();
    CHECK(ahe_openapi.at("type") == "boolean");
    CHECK(ahe_openapi.at("default") == true);

    // 2. Verify shared config properties between management.openapi.json and acp-v2.schema.json
    const auto &acp_config_props =
        acp_schema.at("$defs").at("ConfigPatchShared").at("properties").as_object();
    for (const auto &entry : openapi_config_props) {
        const std::string key(entry.key());
        CAPTURE(key);
        CHECK(acp_config_props.contains(key));
    }
    const auto &openapi_limits = openapi_config_props.at("limits").at("properties").as_object();
    const auto &acp_limits = acp_config_props.at("limits").at("properties").as_object();
    for (const auto &entry : openapi_limits) {
        const std::string key(entry.key());
        CAPTURE(key);
        CHECK(acp_limits.contains(key));
    }

    // 2b. Verify cooldown sub-properties stay in sync across config.schema.json, OpenAPI, and ACP v2
    const auto config_schema =
        json::parse(read_file(root / "schemas" / "config.schema.json", 1 << 20)).as_object();
    const auto &config_cooldown =
        config_schema.at("properties").at("cooldown").at("properties").as_object();
    const auto &openapi_cooldown = openapi_config_props.at("cooldown").at("properties").as_object();
    const auto &acp_cooldown = acp_config_props.at("cooldown").at("properties").as_object();
    CHECK(config_cooldown.size() == 10);
    CHECK(openapi_cooldown.size() == 10);
    CHECK(acp_cooldown.size() == 10);
    for (const auto &entry : config_cooldown) {
        const std::string key(entry.key());
        CAPTURE(key);
        REQUIRE(openapi_cooldown.contains(key));
        REQUIRE(acp_cooldown.contains(key));
        CHECK(openapi_cooldown.at(key).at("type") == entry.value().at("type"));
        CHECK(acp_cooldown.at(key).at("type") == entry.value().at("type"));
        CHECK(openapi_cooldown.at(key).at("default") == entry.value().at("default"));
    }

    // 3. Verify ACP wire constants match C++ header constants byte-for-byte
    const auto &wire = acp_schema.at("x-acp-wire").as_object();
    const auto &magic = wire.at("magic").as_array();
    REQUIRE(magic.size() == 2);
    CHECK(magic[0].as_int64() == acp::kMagic0);
    CHECK(magic[1].as_int64() == acp::kMagic1);
    CHECK(wire.at("version").as_int64() == acp::kVersion);
    CHECK(wire.at("header_bytes").as_int64() == static_cast<std::int64_t>(acp::kHeaderBytes));
    CHECK(wire.at("max_payload_bytes").as_int64() == static_cast<std::int64_t>(acp::kMaxPayloadBytes));
    CHECK(wire.at("max_vault_chunk_bytes").as_int64() ==
          static_cast<std::int64_t>(acp::kMaxVaultChunkBytes));
    CHECK(wire.at("max_sessions_per_transport").as_int64() ==
          static_cast<std::int64_t>(acp::kMaxSessionsPerTransport));
    CHECK(wire.at("session_event_queue_limit").as_int64() ==
          static_cast<std::int64_t>(acp::kSessionEventQueueLimit));
    CHECK(wire.at("auth_window_seconds").as_int64() == acp::kAuthWindowSeconds);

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
