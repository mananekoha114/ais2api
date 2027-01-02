// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "config.hpp"
#include "logs.hpp"
#include "store.hpp"
#include <boost/asio/io_context.hpp>
#include <boost/beast/core/tcp_stream.hpp>
#include <boost/beast/http/message.hpp>
#include <boost/beast/http/string_body.hpp>
#include <array>
#include <cstdint>
#include <functional>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>

namespace ais2api::acp {

// ACP v2 binary frame header (12 bytes, Little-Endian):
//   Bytes  0..1 : Magic 0xA2, 0x41 ('A')
//   Byte   2    : Version 0x02
//   Byte   3    : FrameType (uint8)
//   Bytes  4..7 : stream_id (uint32_le)
//   Bytes  8..11: payload_length (uint32_le, <= 8 MiB)
inline constexpr std::uint8_t kMagic0 = 0xA2;
inline constexpr std::uint8_t kMagic1 = 0x41;
inline constexpr std::uint8_t kVersion = 0x02;
inline constexpr std::size_t kHeaderBytes = 12;
inline constexpr std::uint32_t kMaxPayloadBytes = 8u * 1024u * 1024u;
inline constexpr std::size_t kMaxVaultChunkBytes = 262144u;
inline constexpr std::size_t kMaxPingPayloadBytes = 64u;
inline constexpr std::size_t kMaxSessionsPerTransport = 8u;
inline constexpr std::size_t kSessionEventQueueLimit = 256u;
inline constexpr std::size_t kSessionControlQueueLimit = 512u;
inline constexpr std::size_t kSessionMaxQueuedBytes = 32u * 1024u * 1024u;
inline constexpr std::size_t kPreAuthMaxFrameBytes = 16u * 1024u;
inline constexpr std::size_t kMaxUsedAuthNonces = 4096u;
inline constexpr std::int64_t kAuthWindowSeconds = 60;
inline constexpr std::int64_t kDefaultPreAuthTimeoutMs = 10000;

enum class FrameType : std::uint8_t {
    hello = 0x01,
    hello_ack = 0x02,
    auth = 0x03,
    auth_ack = 0x04,
    rpc_request = 0x10,
    rpc_response = 0x11,
    stream_chunk = 0x12,
    event_push = 0x20,
    cancel_stream = 0x30,
    ping = 0xFE,
    pong = 0xFF,
};

struct FrameHeader {
    FrameType type = FrameType::ping;
    std::uint32_t stream_id = 0;
    std::uint32_t payload_length = 0;
};

bool valid_frame_type(std::uint8_t raw);
bool valid_event_topic(std::string_view topic);

std::array<std::uint8_t, kHeaderBytes> encode_header(const FrameHeader &header);
FrameHeader decode_header(std::span<const std::uint8_t, kHeaderBytes> bytes);

std::string encode_frame(FrameType type, std::uint32_t stream_id, std::string_view payload);
std::string encode_json_frame(FrameType type, std::uint32_t stream_id, const json::value &payload);

// Remote WSS challenge-response HMAC-SHA256:
//   lower_hex(HMAC_SHA256(utf8(admin_key), server_nonce + ":" + server_time_decimal + ":" + client_nonce))
std::string compute_auth_hmac(std::string_view admin_key, std::string_view server_nonce,
                              std::int64_t server_time, std::string_view client_nonce);
bool verify_auth_hmac(std::string_view admin_key, std::string_view server_nonce,
                      std::int64_t server_time, std::string_view client_nonce,
                      std::string_view presented_hex);

// Deterministic local IPC endpoint address and metadata file path.
std::string local_endpoint_address(const Config &config);
fs::path endpoint_metadata_path(const Config &config);

struct Host {
    std::function<Config()> config;
    std::function<bool()> stopping;
    std::function<void()> stop_service;
    std::function<json::object(const json::object &command)> control;
    std::function<json::object()> model_catalog;
    std::function<Store &()> store;
    std::function<logs::Journal &()> journal;
    std::function<json::object()> pricing_status;
    std::function<json::object()> pricing_refresh;
    std::function<json::object()> quotas_status;
    std::function<json::object()> quotas_refresh;
    std::function<json::object()> proxies_status;
    std::function<json::object(std::optional<std::string_view> proxy_id)> proxies_check;
    std::function<void(std::optional<std::string> proxy_id,
                       std::function<void(std::optional<json::object>, std::optional<Error>)> done)>
        proxies_check_async;
    std::function<json::object()> queue_snapshot;
    std::function<json::object(std::string_view request_id)> queue_cancel;
    std::function<json::object(bool include_active)> queue_drain;
    std::function<json::object(bool force)> browser_recycle;
    std::function<void(json::object input, bool local_owner,
                       std::function<void(std::optional<json::object>, std::optional<Error>)> done)>
        probe_import;
    std::function<void(json::object record)> log;
};

class AcpServer {
  public:
    AcpServer(boost::asio::io_context &io, const Config &initial_config, Host host);
    ~AcpServer();

    AcpServer(const AcpServer &) = delete;
    AcpServer &operator=(const AcpServer &) = delete;

    // Starts the owner-only local IPC listener and writes <data_dir>/acp.endpoint.json.
    void start();
    // Stops accepting, closes active sessions, and cleans up endpoint metadata / socket.
    void stop();

    // Thread-safe event publication onto subscribed ACP sessions.
    void publish_event(std::string topic, json::object data);

    // Returns false when the 8-session WebSocket cap is reached.
    bool can_accept_websocket() const;

    // Adopts an upgraded HTTP connection for remote /api/acp/v1 WebSocket framing.
    void accept_websocket(boost::beast::tcp_stream stream,
                          boost::beast::http::request<boost::beast::http::string_body> request,
                          std::string peer_address, bool direct_local = false);

    // Overrides the pre-auth WebSocket handshake deadline (defaults to 10s).
    void set_auth_timeout_ms(std::int64_t timeout_ms);

    std::size_t active_ipc_sessions() const;
    std::size_t active_ws_sessions() const;
    std::size_t used_auth_nonce_count() const;

  private:
    struct Impl;
    std::shared_ptr<Impl> impl_;
};

} // namespace ais2api::acp
