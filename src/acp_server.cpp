// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#include "ais2api/acp.hpp"
#include "ais2api/backend_router.hpp"
#include "ais2api/log_sources.hpp"
#include "ais2api/proxy_pool.hpp"
#include "ais2api/vault.hpp"
#include <boost/asio/buffer.hpp>
#include <boost/asio/post.hpp>
#include <boost/asio/steady_timer.hpp>
#include <boost/asio/thread_pool.hpp>
#include <boost/asio/write.hpp>
#include <boost/beast/core/buffers_to_string.hpp>
#include <boost/beast/core/flat_buffer.hpp>
#include <boost/beast/websocket.hpp>
#include <openssl/crypto.h>
#include <openssl/hmac.h>
#include <algorithm>
#include <atomic>
#include <charconv>
#include <chrono>
#include <cmath>
#include <cstring>
#include <deque>
#include <map>
#include <mutex>
#include <set>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#ifdef _WIN32
#include <boost/asio/windows/overlapped_ptr.hpp>
#include <boost/asio/windows/stream_handle.hpp>
#include <windows.h>
#include <sddl.h>
#else
#include <boost/asio/local/stream_protocol.hpp>
#include <cerrno>
#include <fcntl.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <unistd.h>
#endif

namespace ais2api::acp {
namespace net = boost::asio;
namespace beast = boost::beast;
namespace http = beast::http;
namespace ws = beast::websocket;
using namespace std::chrono_literals;

namespace {

std::int64_t unix_ms() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(
               std::chrono::system_clock::now().time_since_epoch())
        .count();
}

void write_u32_le(std::uint8_t *dst, std::uint32_t value) {
    dst[0] = static_cast<std::uint8_t>(value & 0xFFu);
    dst[1] = static_cast<std::uint8_t>((value >> 8) & 0xFFu);
    dst[2] = static_cast<std::uint8_t>((value >> 16) & 0xFFu);
    dst[3] = static_cast<std::uint8_t>((value >> 24) & 0xFFu);
}

std::uint32_t read_u32_le(const std::uint8_t *src) {
    return static_cast<std::uint32_t>(src[0]) |
           (static_cast<std::uint32_t>(src[1]) << 8) |
           (static_cast<std::uint32_t>(src[2]) << 16) |
           (static_cast<std::uint32_t>(src[3]) << 24);
}

std::string to_lower_hex(const unsigned char *bytes, std::size_t length) {
    static constexpr char kHex[] = "0123456789abcdef";
    std::string out;
    out.reserve(length * 2);
    for (std::size_t i = 0; i < length; ++i) {
        out.push_back(kHex[(bytes[i] >> 4) & 0x0Fu]);
        out.push_back(kHex[bytes[i] & 0x0Fu]);
    }
    return out;
}

json::object error_payload(const Error &err) {
    return json::object{
        {"ok", false},
        {"error",
         json::object{{"status", err.status}, {"code", err.code}, {"message", std::string(err.what())}}}};
}

json::object ok_payload(json::value data) {
    return json::object{{"ok", true}, {"data", std::move(data)}};
}

std::size_t parse_limit(const json::object &params, std::size_t fallback = 100) {
    const auto *val = params.if_contains("limit");
    if (!val || val->is_null()) return fallback;
    std::int64_t n = 0;
    if (val->is_int64()) {
        n = val->as_int64();
    } else if (val->is_uint64()) {
        if (val->as_uint64() > 500) throw Error(400, "invalid_limit", "limit must be 1..500");
        n = static_cast<std::int64_t>(val->as_uint64());
    } else {
        throw Error(400, "invalid_limit", "limit must be an integer in 1..500");
    }
    if (n < 1 || n > 500) throw Error(400, "invalid_limit", "limit must be 1..500");
    return static_cast<std::size_t>(n);
}

std::optional<std::size_t> parse_optional_positive_size(const json::object &params,
                                                        std::string_view key,
                                                        std::size_t max_value) {
    const auto *val = params.if_contains(key);
    if (!val || val->is_null()) return std::nullopt;
    std::uint64_t n = 0;
    if (val->is_int64()) {
        if (val->as_int64() < 1)
            throw Error(400, "invalid_limit",
                        std::string(key) + " must be 1.." + std::to_string(max_value));
        n = static_cast<std::uint64_t>(val->as_int64());
    } else if (val->is_uint64()) {
        n = val->as_uint64();
    } else {
        throw Error(400, "invalid_limit",
                    std::string(key) + " must be an integer in 1.." + std::to_string(max_value));
    }
    if (n < 1 || n > max_value)
        throw Error(400, "invalid_limit",
                    std::string(key) + " must be 1.." + std::to_string(max_value));
    return static_cast<std::size_t>(n);
}

struct ParsedLogQuery {
    std::string source;
    bool use_journal = true;
    std::string cursor = "0";
    std::size_t limit = 100;
    std::optional<std::size_t> tail;
    std::optional<std::size_t> tail_bytes;
    logs::LogFilter filter;
};

ParsedLogQuery parse_log_query(const json::object &params) {
    ParsedLogQuery q;
    q.source = string_or(params, "source");
    q.use_journal = q.source.empty() || q.source == "journal";
    q.limit = parse_limit(params, 100);
    bool has_explicit_cursor = false;
    if (const auto *cur = params.if_contains("cursor"); cur && !cur->is_null()) {
        if (!cur->is_string())
            throw Error(400, "invalid_cursor", "cursor must be a string");
        if (!cur->as_string().empty()) {
            has_explicit_cursor = true;
            q.cursor = std::string(cur->as_string());
        }
    }
    q.tail = parse_optional_positive_size(params, "tail", logs::Journal::max_tail_limit);
    if (q.tail) {
        if (!q.use_journal)
            throw Error(400, "invalid_filter", "tail is only supported for the structured journal");
        if (has_explicit_cursor)
            throw Error(400, "invalid_cursor", "tail cannot be combined with cursor");
    }
    q.tail_bytes = parse_optional_positive_size(params, "tail_bytes", 1048576);
    if (q.tail_bytes) {
        if (q.use_journal)
            throw Error(400, "invalid_filter", "tail_bytes is only supported for raw log sources");
        if (has_explicit_cursor)
            throw Error(400, "invalid_cursor", "tail_bytes cannot be combined with cursor");
    }
    q.filter.min_level = string_or(params, "min_level");
    if (const auto *ev = params.if_contains("events"); ev && !ev->is_null()) {
        if (ev->is_string()) {
            const auto text = std::string_view(ev->as_string());
            if (!text.empty()) {
                std::size_t pos = 0;
                while (pos <= text.size()) {
                    const auto comma = text.find(',', pos);
                    const auto part = text.substr(pos, comma == std::string_view::npos
                                                           ? text.size() - pos
                                                           : comma - pos);
                    if (part.empty())
                        throw Error(400, "invalid_filter",
                                    "events must be comma-separated non-empty names");
                    q.filter.events.emplace_back(part);
                    if (comma == std::string_view::npos) break;
                    pos = comma + 1;
                }
            }
        } else if (ev->is_array()) {
            for (const auto &item : ev->as_array()) {
                if (!item.is_string() || item.as_string().empty())
                    throw Error(400, "invalid_filter", "events must be non-empty strings");
                q.filter.events.emplace_back(item.as_string());
            }
        } else {
            throw Error(400, "invalid_filter", "events must be a comma-separated string or array");
        }
    }
    q.filter.request_id = string_or(params, "request_id");
    q.filter.account_id = string_or(params, "account_id");
    q.filter.query = string_or(params, "q");
    if (!q.filter.empty()) {
        if (!q.use_journal)
            throw Error(400, "invalid_filter", "Journal filters are not supported for raw log sources");
        logs::validate_filter(q.filter);
    }
    return q;
}

std::int64_t parse_nonneg_i64(const json::object &params, std::string_view key) {
    const auto *val = params.if_contains(key);
    if (!val || val->is_null()) return 0;
    if (val->is_int64() && val->as_int64() >= 0) return val->as_int64();
    if (val->is_uint64() && val->as_uint64() <= static_cast<std::uint64_t>(INT64_MAX))
        return static_cast<std::int64_t>(val->as_uint64());
    if (val->is_string()) {
        const auto s = val->as_string();
        std::int64_t out = 0;
        const auto res = std::from_chars(s.data(), s.data() + s.size(), out);
        if (res.ec == std::errc{} && res.ptr == s.data() + s.size() && out >= 0) return out;
    }
    throw Error(400, "invalid_request_query",
                "Request history timestamps and cursors must be nonnegative integers");
}

RequestQuery parse_request_query(const json::object &params, bool summary) {
    if (summary && (params.contains("before") || params.contains("cursor") ||
                    params.contains("snapshot") || params.contains("limit")))
        throw Error(400, "invalid_request_query", "Summary queries do not accept pagination");
    for (const auto &entry : params) {
        const auto k = entry.key();
        if (k != "from" && k != "from_ms" && k != "to" && k != "to_ms" && k != "before" &&
            k != "cursor" && k != "snapshot" && k != "limit" && k != "model" && k != "account" &&
            k != "status" && k != "id" && !(summary && k == "scope"))
            throw Error(400, "invalid_request_query", "Unknown request history filter");
    }
    RequestQuery q;
    const auto scope = string_or(params, "scope");
    if (!scope.empty() && scope != "lifetime" && scope != "filtered")
        throw Error(400, "invalid_request_query", "scope must be lifetime or filtered");
    q.cumulative = scope == "lifetime";
    const auto from_val = parse_nonneg_i64(params, "from");
    const auto from_ms_val = parse_nonneg_i64(params, "from_ms");
    q.from = (params.contains("from") && !params.at("from").is_null()) ? from_val : from_ms_val;
    const auto to_val = parse_nonneg_i64(params, "to");
    const auto to_ms_val = parse_nonneg_i64(params, "to_ms");
    q.to = (params.contains("to") && !params.at("to").is_null()) ? to_val : to_ms_val;
    const auto before_val = parse_nonneg_i64(params, "before");
    const auto cursor_val = parse_nonneg_i64(params, "cursor");
    q.before = (params.contains("before") && !params.at("before").is_null()) ? before_val : cursor_val;
    q.snapshot = parse_nonneg_i64(params, "snapshot");
    q.limit = static_cast<unsigned>(parse_limit(params, 50));
    q.model = string_or(params, "model");
    q.account = string_or(params, "account");
    q.status = string_or(params, "status");
    q.id = string_or(params, "id");
    return q;
}

// The filter and bucket width (seconds, default 3600) of domain.usage.timeseries.
std::pair<RequestQuery, std::int64_t> parse_timeseries_query(const json::object &params) {
    for (const auto &entry : params) {
        const auto k = entry.key();
        if (k != "from" && k != "from_ms" && k != "to" && k != "to_ms" && k != "model" && k != "account" &&
            k != "bucket_seconds")
            throw Error(400, "invalid_request_query", "Unknown time series filter");
    }
    RequestQuery q;
    const auto from_val = parse_nonneg_i64(params, "from");
    const auto from_ms_val = parse_nonneg_i64(params, "from_ms");
    q.from = (params.contains("from") && !params.at("from").is_null()) ? from_val : from_ms_val;
    const auto to_val = parse_nonneg_i64(params, "to");
    const auto to_ms_val = parse_nonneg_i64(params, "to_ms");
    q.to = (params.contains("to") && !params.at("to").is_null()) ? to_val : to_ms_val;
    q.model = string_or(params, "model");
    q.account = string_or(params, "account");
    const auto *bucket = params.if_contains("bucket_seconds");
    return {std::move(q), bucket && !bucket->is_null() ? parse_nonneg_i64(params, "bucket_seconds") : 3600};
}

#ifdef _WIN32

std::wstring utf8_to_wide(std::string_view input) {
    if (input.empty()) return {};
    const int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, input.data(),
                                      static_cast<int>(input.size()), nullptr, 0);
    if (n <= 0) throw Error(400, "invalid_utf8", "Invalid UTF-8 string");
    std::wstring out(static_cast<std::size_t>(n), L'\0');
    MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, input.data(),
                        static_cast<int>(input.size()), out.data(), n);
    return out;
}

std::string wide_to_utf8(std::wstring_view input) {
    if (input.empty()) return {};
    const int n = WideCharToMultiByte(CP_UTF8, 0, input.data(), static_cast<int>(input.size()),
                                      nullptr, 0, nullptr, nullptr);
    if (n <= 0) throw Error(500, "encoding_error", "Failed to convert wide string to UTF-8");
    std::string out(static_cast<std::size_t>(n), '\0');
    WideCharToMultiByte(CP_UTF8, 0, input.data(), static_cast<int>(input.size()), out.data(), n,
                        nullptr, nullptr);
    return out;
}

std::vector<unsigned char> process_token_user(HANDLE process) {
    HANDLE token = nullptr;
    if (!OpenProcessToken(process, TOKEN_QUERY, &token))
        throw Error(500, "permissions", "Cannot inspect process token");
    DWORD n = 0;
    GetTokenInformation(token, TokenUser, nullptr, 0, &n);
    std::vector<unsigned char> bytes(n);
    const BOOL ok = GetTokenInformation(token, TokenUser, bytes.data(), n, &n);
    CloseHandle(token);
    if (!ok) throw Error(500, "permissions", "Cannot inspect process user SID");
    return bytes;
}

std::wstring current_sid_wide() {
    auto bytes = process_token_user(GetCurrentProcess());
    LPWSTR sid = nullptr;
    if (!ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER *>(bytes.data())->User.Sid, &sid))
        throw Error(500, "permissions", "Cannot format current SID");
    std::wstring out = sid;
    LocalFree(sid);
    return out;
}

bool verify_pipe_client_sid(HANDLE pipe) {
    ULONG pid = 0;
    if (!GetNamedPipeClientProcessId(pipe, &pid)) return false;
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!process) return false;
    try {
        auto client_user = process_token_user(process);
        CloseHandle(process);
        auto self_user = process_token_user(GetCurrentProcess());
        return EqualSid(reinterpret_cast<TOKEN_USER *>(client_user.data())->User.Sid,
                        reinterpret_cast<TOKEN_USER *>(self_user.data())->User.Sid) != FALSE;
    } catch (...) {
        CloseHandle(process);
        return false;
    }
}

HANDLE create_acp_pipe_instance(const std::wstring &pipe_name, const std::wstring &sid, bool first) {
    const std::wstring sddl = L"D:P(A;;GA;;;" + sid + L")";
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1,
                                                              &descriptor, nullptr))
        throw Error(500, "permissions", "Cannot build ACP named pipe ACL");
    SECURITY_ATTRIBUTES sa{sizeof(SECURITY_ATTRIBUTES), descriptor, FALSE};
    const DWORD open_mode = PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED |
                            (first ? FILE_FLAG_FIRST_PIPE_INSTANCE : 0u);
    const DWORD pipe_mode =
        PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS;
    HANDLE h = CreateNamedPipeW(pipe_name.c_str(), open_mode, pipe_mode,
                                static_cast<DWORD>(kMaxSessionsPerTransport), 65536, 65536, 0, &sa);
    LocalFree(descriptor);
    return h;
}

#else

struct UnixSocketAddress {
    sockaddr_un value{};
    int directory = -1;
    explicit UnixSocketAddress(const fs::path &data_dir, const fs::path &sock_path) {
        value.sun_family = AF_UNIX;
        std::string path = sock_path.string();
        if (path.size() >= sizeof(value.sun_path)) {
            directory = ::open(data_dir.c_str(), O_RDONLY | O_DIRECTORY | O_CLOEXEC | O_NOFOLLOW);
            if (directory < 0)
                throw Error(503, "acp_io", "Cannot open local ACP socket directory");
            struct stat st{};
            if (::fstat(directory, &st) != 0 || !S_ISDIR(st.st_mode) || st.st_uid != ::geteuid()) {
                ::close(directory);
                directory = -1;
                throw Error(403, "unsafe_acp_path",
                            "Local ACP directory has unexpected ownership or type");
            }
            path = "/proc/self/fd/" + std::to_string(directory) + "/" + sock_path.filename().string();
        }
        if (path.size() >= sizeof(value.sun_path)) {
            if (directory >= 0) ::close(directory);
            directory = -1;
            throw Error(400, "acp_path", "Cannot address local ACP socket");
        }
        std::memcpy(value.sun_path, path.c_str(), path.size() + 1);
    }
    ~UnixSocketAddress() {
        if (directory >= 0) ::close(directory);
    }
    UnixSocketAddress(const UnixSocketAddress &) = delete;
    UnixSocketAddress &operator=(const UnixSocketAddress &) = delete;
};

bool verify_unix_peer_uid(int fd) {
#if defined(__APPLE__) || defined(__FreeBSD__)
    uid_t euid = 0;
    gid_t egid = 0;
    return ::getpeereid(fd, &euid, &egid) == 0 && euid == ::geteuid();
#else
    struct ucred cred{};
    socklen_t len = sizeof(cred);
    return ::getsockopt(fd, SOL_SOCKET, SO_PEERCRED, &cred, &len) == 0 && cred.uid == ::geteuid();
#endif
}

#endif

} // namespace

bool valid_frame_type(std::uint8_t raw) {
    switch (static_cast<FrameType>(raw)) {
    case FrameType::hello:
    case FrameType::hello_ack:
    case FrameType::auth:
    case FrameType::auth_ack:
    case FrameType::rpc_request:
    case FrameType::rpc_response:
    case FrameType::stream_chunk:
    case FrameType::event_push:
    case FrameType::cancel_stream:
    case FrameType::ping:
    case FrameType::pong:
        return true;
    default:
        return false;
    }
}

bool valid_event_topic(std::string_view topic) {
    return topic == "service.state" || topic == "request.live" || topic == "account.state" ||
           topic == "operation.progress" || topic == "config.changed" ||
           topic == "diagnostics.debug_logging.changed";
}

std::array<std::uint8_t, kHeaderBytes> encode_header(const FrameHeader &header) {
    if (header.payload_length > kMaxPayloadBytes)
        throw Error(413, "acp_frame_too_large", "ACP frame payload exceeds 8 MiB limit");
    std::array<std::uint8_t, kHeaderBytes> bytes{};
    bytes[0] = kMagic0;
    bytes[1] = kMagic1;
    bytes[2] = kVersion;
    bytes[3] = static_cast<std::uint8_t>(header.type);
    write_u32_le(bytes.data() + 4, header.stream_id);
    write_u32_le(bytes.data() + 8, header.payload_length);
    return bytes;
}

FrameHeader decode_header(std::span<const std::uint8_t, kHeaderBytes> bytes) {
    if (bytes[0] != kMagic0 || bytes[1] != kMagic1)
        throw Error(400, "acp_invalid_magic", "Invalid ACP frame magic");
    if (bytes[2] != kVersion)
        throw Error(400, "acp_unsupported_version", "Unsupported ACP protocol version");
    if (!valid_frame_type(bytes[3]))
        throw Error(400, "acp_invalid_frame_type", "Unknown ACP frame type");
    const std::uint32_t stream_id = read_u32_le(bytes.data() + 4);
    const std::uint32_t payload_length = read_u32_le(bytes.data() + 8);
    if (payload_length > kMaxPayloadBytes)
        throw Error(413, "acp_frame_too_large", "ACP frame payload exceeds 8 MiB limit");
    return FrameHeader{static_cast<FrameType>(bytes[3]), stream_id, payload_length};
}

std::string encode_frame(FrameType type, std::uint32_t stream_id, std::string_view payload) {
    if (payload.size() > kMaxPayloadBytes)
        throw Error(413, "acp_frame_too_large", "ACP frame payload exceeds 8 MiB limit");
    const auto header =
        encode_header(FrameHeader{type, stream_id, static_cast<std::uint32_t>(payload.size())});
    std::string out;
    out.resize(kHeaderBytes + payload.size());
    std::memcpy(out.data(), header.data(), kHeaderBytes);
    if (!payload.empty()) std::memcpy(out.data() + kHeaderBytes, payload.data(), payload.size());
    return out;
}

std::string encode_json_frame(FrameType type, std::uint32_t stream_id, const json::value &payload) {
    return encode_frame(type, stream_id, json::serialize(payload));
}

std::string compute_auth_hmac(std::string_view admin_key, std::string_view server_nonce,
                              std::int64_t server_time, std::string_view client_nonce) {
    std::string message;
    message.reserve(server_nonce.size() + client_nonce.size() + 24);
    message.append(server_nonce);
    message.push_back(':');
    message.append(std::to_string(server_time));
    message.push_back(':');
    message.append(client_nonce);

    unsigned char digest[EVP_MAX_MD_SIZE]{};
    unsigned int digest_len = 0;
    if (!HMAC(EVP_sha256(), admin_key.data(), static_cast<int>(admin_key.size()),
              reinterpret_cast<const unsigned char *>(message.data()), message.size(), digest,
              &digest_len))
        throw Error(500, "acp_crypto_failed", "Cannot compute ACP authentication HMAC");
    return to_lower_hex(digest, digest_len);
}

bool verify_auth_hmac(std::string_view admin_key, std::string_view server_nonce,
                      std::int64_t server_time, std::string_view client_nonce,
                      std::string_view presented_hex) {
    if (admin_key.empty() || presented_hex.size() != 64) return false;
    const std::string expected =
        compute_auth_hmac(admin_key, server_nonce, server_time, client_nonce);
    if (expected.size() != presented_hex.size()) return false;
    return CRYPTO_memcmp(expected.data(), presented_hex.data(), expected.size()) == 0;
}

std::string local_endpoint_address(const Config &config) {
#ifdef _WIN32
    auto canonical = fs::weakly_canonical(config.data_dir).native();
    CharLowerBuffW(canonical.data(), static_cast<DWORD>(canonical.size()));
    auto path = fs::path(canonical).u8string();
    const auto hash =
        sha256(std::string(reinterpret_cast<const char *>(path.data()), path.size()));
    return "\\\\.\\pipe\\ais2api-acp-" + wide_to_utf8(current_sid_wide()) + "-" + hash;
#else
    return path_utf8(config.data_dir / "acp.sock");
#endif
}

fs::path endpoint_metadata_path(const Config &config) {
    return config.data_dir / "acp.endpoint.json";
}

// ---------- Session & Server Implementation ----------

struct AcpServer::Impl : std::enable_shared_from_this<AcpServer::Impl> {
    struct OutboundFrame {
        std::string bytes;
        bool is_event = false;
        bool close_after = false;
    };

    class Session : public std::enable_shared_from_this<Session> {
      public:
        Session(std::weak_ptr<Impl> owner, bool local_ipc, std::string peer_address,
                bool direct_local = false)
            : owner_(std::move(owner)), local_ipc_(local_ipc),
              peer_address_(std::move(peer_address)), direct_local_(direct_local) {}
        virtual ~Session() = default;

        virtual void start() = 0;
        virtual void close() = 0;

        bool is_local_ipc() const { return local_ipc_; }
        bool is_authenticated() const { return authenticated_; }

        bool is_remote_session_valid(const Config &cfg, std::string_view current_hash) const {
            if (local_ipc_) return true;
            if (!cfg.admin_http_enabled || current_hash.empty()) return false;
            if (authenticated_ && session_admin_key_hash_ != current_hash) return false;
            return true;
        }

        void revoke() {
            if (closed_ || revoked_) return;
            revoked_ = true;
            cancel_all_streams();
            if (!write_queue_.empty()) {
                close_after_flush_ = true;
            } else {
                close();
            }
        }

        bool is_subscribed(std::string_view topic) const {
            return authenticated_ && !revoked_ && subscriptions_.contains(std::string(topic));
        }

        void enqueue_event(std::string frame_bytes) {
            if (closed_ || revoked_) return;
            if (queued_events_ >= kSessionEventQueueLimit ||
                queued_bytes_ + frame_bytes.size() > kSessionMaxQueuedBytes) {
                resync_required_ = true;
                return;
            }
            ++queued_events_;
            queued_bytes_ += frame_bytes.size();
            enqueue_raw(OutboundFrame{std::move(frame_bytes), true, false});
        }

        void send_frame(std::string frame_bytes, bool close_after = false) {
            if (closed_ || revoked_) return;
            if (queued_control_frames_ >= kSessionControlQueueLimit ||
                queued_bytes_ + frame_bytes.size() > kSessionMaxQueuedBytes) {
                if (auto server = owner_.lock()) {
                    if (server->host_.log) {
                        server->host_.log(json::object{
                            {"event", "acp_slow_consumer_closed"},
                            {"local_ipc", local_ipc_},
                            {"queued_control_frames", queued_control_frames_},
                            {"queued_bytes", queued_bytes_}});
                    }
                }
                close();
                return;
            }
            ++queued_control_frames_;
            queued_bytes_ += frame_bytes.size();
            enqueue_raw(OutboundFrame{std::move(frame_bytes), false, close_after});
        }

      protected:
        struct TailStream {
            std::uint32_t stream_id = 0;
            std::string source;
            bool use_journal = true;
            std::string cursor;
            std::size_t limit = 100;
            logs::LogFilter filter;
            std::shared_ptr<net::steady_timer> timer;
            logs::Journal::NotifyId notify_id = 0;
            std::atomic<bool> dirty{false};
            bool waiting = false;
            bool cancelled = false;
        };

        void stop_tail_stream(Impl *server, const std::shared_ptr<TailStream> &tail) {
            tail->cancelled = true;
            tail->waiting = false;
            if (tail->timer) tail->timer->cancel();
            if (tail->notify_id && server) {
                server->host_.journal().unsubscribe_notify(tail->notify_id);
                tail->notify_id = 0;
            }
        }

        virtual void do_write() = 0;
        virtual void on_authenticated() {}

        void enqueue_raw(OutboundFrame frame) {
            if (closed_) return;
            const bool idle = write_queue_.empty();
            write_queue_.push_back(std::move(frame));
            if (idle) do_write();
        }

        void on_write_done(const boost::system::error_code &ec) {
            if (closed_) return;
            bool was_event = false;
            bool close_after = false;
            std::size_t frame_bytes = 0;
            if (!write_queue_.empty()) {
                was_event = write_queue_.front().is_event;
                close_after = write_queue_.front().close_after;
                frame_bytes = write_queue_.front().bytes.size();
                write_queue_.pop_front();
            }
            if (was_event) {
                if (queued_events_ > 0) --queued_events_;
            } else if (queued_control_frames_ > 0) {
                --queued_control_frames_;
            }
            queued_bytes_ = queued_bytes_ >= frame_bytes ? queued_bytes_ - frame_bytes : 0;
            if (ec || close_after || (close_after_flush_ && write_queue_.empty())) {
                close();
                return;
            }
            if (!revoked_ && !close_after_flush_ && resync_required_ &&
                queued_events_ < kSessionEventQueueLimit / 2) {
                if (auto server = owner_.lock()) {
                    resync_required_ = false;
                    const auto seq = server->next_event_seq();
                    json::object push{{"topic", "service.state"},
                                      {"seq", seq},
                                      {"timestamp_ms", unix_ms()},
                                      {"data", json::object{{"resync_required", true}}}};
                    auto frame = encode_json_frame(FrameType::event_push, 0, push);
                    if (queued_bytes_ + frame.size() <= kSessionMaxQueuedBytes) {
                        ++queued_events_;
                        queued_bytes_ += frame.size();
                        write_queue_.push_front(OutboundFrame{std::move(frame), true, false});
                    } else {
                        resync_required_ = true;
                    }
                }
            }
            if (!write_queue_.empty()) do_write();
        }

        void cancel_all_streams() {
            auto server = owner_.lock();
            for (auto &[id, tail] : tail_streams_) {
                stop_tail_stream(server.get(), tail);
            }
            tail_streams_.clear();
        }

        void consume_incoming_bytes(const std::uint8_t *data, std::size_t length) {
            if (closed_) return;
            read_buffer_.insert(read_buffer_.end(), data, data + length);
            while (!closed_ && read_buffer_.size() >= kHeaderBytes) {
                FrameHeader header;
                try {
                    std::span<const std::uint8_t, kHeaderBytes> span(read_buffer_.data(),
                                                                     kHeaderBytes);
                    header = decode_header(span);
                } catch (...) {
                    close();
                    return;
                }
                const std::size_t total = kHeaderBytes + static_cast<std::size_t>(header.payload_length);
                if (!local_ipc_ && !authenticated_ && total > kPreAuthMaxFrameBytes) {
                    close();
                    return;
                }
                if (read_buffer_.size() < total) break;
                std::string payload(reinterpret_cast<const char *>(read_buffer_.data() + kHeaderBytes),
                                    header.payload_length);
                read_buffer_.erase(read_buffer_.begin(),
                                   read_buffer_.begin() + static_cast<std::ptrdiff_t>(total));
                handle_frame(header, std::move(payload));
            }
        }

        void handle_frame(const FrameHeader &header, std::string payload) {
            auto server = owner_.lock();
            if (!server || closed_ || revoked_) return;

            if (header.type == FrameType::ping || header.type == FrameType::pong) {
                if (!authenticated_) {
                    send_frame(encode_json_frame(
                                   FrameType::rpc_response, 0,
                                   error_payload(Error(401, "acp_unauthenticated",
                                                       "Authenticate before sending ping/pong"))),
                               true);
                    return;
                }
                if (header.stream_id != 0 || payload.size() > kMaxPingPayloadBytes) {
                    close();
                    return;
                }
                if (header.type == FrameType::ping)
                    send_frame(encode_frame(FrameType::pong, 0, payload));
                return;
            }

            if (header.type == FrameType::hello) {
                handle_hello(*server, header, payload);
                return;
            }
            if (!hello_received_) {
                close();
                return;
            }
            if (header.type == FrameType::auth) {
                handle_auth(*server, header, payload);
                return;
            }
            if (!authenticated_) {
                if (header.type == FrameType::rpc_request) {
                    send_frame(encode_json_frame(
                                   FrameType::rpc_response, header.stream_id,
                                   error_payload(Error(401, "acp_unauthenticated",
                                                       "Authenticate before sending RPC requests"))),
                               true);
                } else {
                    close();
                }
                return;
            }
            if (header.type == FrameType::cancel_stream) {
                auto it = tail_streams_.find(header.stream_id);
                if (it != tail_streams_.end()) {
                    auto tail = it->second;
                    stop_tail_stream(server.get(), tail);
                    tail_streams_.erase(it);
                    send_frame(encode_json_frame(FrameType::rpc_response, header.stream_id,
                                                 ok_payload(json::object{{"cancelled", true}})));
                }
                return;
            }
            if (header.type == FrameType::rpc_request) {
                handle_rpc(*server, header, payload);
                return;
            }
            close();
        }

        void handle_hello(Impl &, const FrameHeader &header, std::string_view payload) {
            if (header.stream_id != 0 || hello_received_) {
                close();
                return;
            }
            boost::system::error_code ec;
            auto parsed = json::parse(payload, ec);
            if (ec || !parsed.is_object()) {
                close();
                return;
            }
            const auto &obj = parsed.as_object();
            const auto *ver = obj.if_contains("version");
            if (!ver || !(ver->is_int64() || ver->is_uint64()) ||
                ver->to_number<std::int64_t>() != kVersion) {
                close();
                return;
            }
            client_nonce_ = string_or(obj, "client_nonce");
            hello_received_ = true;

            if (local_ipc_) {
                authenticated_ = true;
                json::object ack{
                    {"version", 2},
                    {"server_version", version()},
                    {"transport", "ipc"},
                    {"auth_required", false},
                    {"authenticated", true},
                    {"local_owner", true},
                    {"password_change_required", false},
                    {"capabilities",
                     json::array{"domain", "events", "logs.tail", "queue", "vault",
                                 "browser.recycle", "zero_http_admin"}}};
                send_frame(encode_json_frame(FrameType::hello_ack, 0, ack));
            } else {
                if (client_nonce_.empty() || client_nonce_.size() > 128) {
                    close();
                    return;
                }
                server_nonce_ = random_hex(32);
                server_time_ = unix_seconds();
                json::object ack{
                    {"version", 2},
                    {"server_version", version()},
                    {"transport", "ws"},
                    {"auth_required", true},
                    {"authenticated", false},
                    {"local_owner", false},
                    {"server_nonce", server_nonce_},
                    {"server_time", server_time_},
                    {"password_change_required", false},
                    {"capabilities",
                     json::array{"domain", "events", "logs.tail", "queue", "vault",
                                 "browser.recycle"}}};
                send_frame(encode_json_frame(FrameType::hello_ack, 0, ack));
            }
        }

        void handle_auth(Impl &server, const FrameHeader &header, std::string_view payload) {
            if (header.stream_id != 0 || local_ipc_ || auth_attempted_) {
                send_frame(
                    encode_json_frame(
                        FrameType::auth_ack, 0,
                        error_payload(Error(401, "acp_auth_failed", "Authentication replay or duplicate"))),
                    true);
                return;
            }
            auth_attempted_ = true;
            boost::system::error_code ec;
            auto parsed = json::parse(payload, ec);
            if (ec || !parsed.is_object()) {
                send_frame(
                    encode_json_frame(FrameType::auth_ack, 0,
                                      error_payload(Error(401, "acp_auth_failed",
                                                          "Auth frame must be a JSON object"))),
                    true);
                return;
            }
            const auto presented = string_or(parsed.as_object(), "hmac");
            const auto now = unix_seconds();
            if (std::abs(now - server_time_) > kAuthWindowSeconds) {
                send_frame(
                    encode_json_frame(FrameType::auth_ack, 0,
                                      error_payload(Error(401, "acp_auth_failed",
                                                          "Authentication challenge expired"))),
                    true);
                return;
            }
            const auto cfg = server.host_.config();
            if (!cfg.admin_http_enabled) {
                send_frame(
                    encode_json_frame(FrameType::auth_ack, 0,
                                      error_payload(Error(403, "admin_http_disabled",
                                                          "HTTP management is disabled"))),
                    true);
                return;
            }
            if (cfg.admin_key.empty() ||
                !verify_auth_hmac(cfg.admin_key, server_nonce_, server_time_, client_nonce_,
                                  presented)) {
                send_frame(
                    encode_json_frame(FrameType::auth_ack, 0,
                                      error_payload(Error(401, "acp_auth_failed",
                                                          "Invalid ACP authentication signature"))),
                    true);
                return;
            }
            if (cfg.admin_key_is_default() &&
                (!direct_local_ || !local_network_address(peer_address_))) {
                send_frame(
                    encode_json_frame(
                        FrameType::auth_ack, 0,
                        error_payload(Error(
                            403, "admin_default_password_remote",
                            "The default management password only works from this machine or a local network"))),
                    true);
                return;
            }
            if (!server.consume_auth_nonce(server_nonce_, client_nonce_, now)) {
                send_frame(
                    encode_json_frame(FrameType::auth_ack, 0,
                                      error_payload(Error(401, "acp_auth_failed",
                                                          "Authentication nonce already used"))),
                    true);
                return;
            }
            authenticated_ = true;
            on_authenticated();
            session_admin_key_hash_ = sha256(cfg.admin_key);
            json::object ack{{"ok", true},
                             {"authenticated", true},
                             {"password_change_required", cfg.admin_key_is_default()}};
            send_frame(encode_json_frame(FrameType::auth_ack, 0, ack));
        }

        void handle_rpc(Impl &server, const FrameHeader &header, std::string_view payload) {
            const std::uint32_t sid = header.stream_id;
            if (sid == 0 || (sid % 2) == 0) {
                send_frame(encode_json_frame(
                    FrameType::rpc_response, sid,
                    error_payload(Error(400, "acp_invalid_stream_id",
                                        "RpcRequest stream_id must be a positive odd integer"))));
                return;
            }
            try {
                boost::system::error_code ec;
                auto parsed = json::parse(payload, ec);
                if (ec || !parsed.is_object())
                    throw Error(400, "invalid_json", "RpcRequest payload must be a JSON object");
                const auto &req = parsed.as_object();
                const auto method = string_or(req, "method");
                if (method.empty())
                    throw Error(400, "invalid_rpc", "RpcRequest method is required");
                json::object params;
                if (const auto *p = req.if_contains("params")) {
                    if (!p->is_object())
                        throw Error(400, "invalid_rpc", "RpcRequest params must be an object");
                    params = p->as_object();
                }

                // Re-check remote access policy on every WS RPC.
                const auto cfg = server.host_.config();
                if (!local_ipc_) {
                    if (!cfg.admin_http_enabled)
                        throw Error(403, "admin_http_disabled", "HTTP management is disabled");
                    if (cfg.admin_key.empty())
                        throw Error(403, "admin_disabled",
                                    "Set admin_key to enable management API");
                    if (sha256(cfg.admin_key) != session_admin_key_hash_)
                        throw Error(401, "acp_session_revoked",
                                    "Management key changed; reconnect and re-authenticate");
                    if (cfg.admin_key_is_default() && method != "auth.change_password" &&
                        method != "domain.version")
                        throw Error(
                            403, "admin_password_change_required",
                            "Change the default management password before using the management API");
                }

                // Async methods that post their own RpcResponse / StreamChunks.
                if (method == "logs.tail") {
                    start_logs_tail(server, sid, params);
                    return;
                }
                if (method == "vault.export") {
                    start_vault_export(server, sid, params);
                    return;
                }
                if (method == "vault.import") {
                    start_vault_import(server, sid, params);
                    return;
                }
                if (method == "browser.recycle") {
                    start_browser_recycle(server, sid, params);
                    return;
                }
                if (method == "domain.accounts.probe_import") {
                    start_probe_import(server, sid, params);
                    return;
                }
                if (method == "domain.proxies.check") {
                    start_proxies_check(server, sid, params);
                    return;
                }
                if (method == "service.stop") {
                    send_frame(encode_json_frame(FrameType::rpc_response, sid,
                                                 ok_payload(json::object{{"status", "stopping"}})));
                    server.host_.stop_service();
                    return;
                }
                if (try_dispatch_bg_rpc(server, cfg, sid, method, params)) {
                    return;
                }

                auto data = dispatch_sync_rpc(server, cfg, method, params);
                send_frame(encode_json_frame(FrameType::rpc_response, sid, ok_payload(std::move(data))));
            } catch (const Error &err) {
                send_frame(encode_json_frame(FrameType::rpc_response, sid, error_payload(err)));
            } catch (const std::exception &) {
                send_frame(encode_json_frame(
                    FrameType::rpc_response, sid,
                    error_payload(Error(500, "internal", "ACP request failed internally"))));
            }
        }

        void dispatch_bg_rpc(Impl &server, std::uint32_t sid, std::function<json::value()> fn) {
            std::weak_ptr<Session> weak_self = shared_from_this();
            std::weak_ptr<Impl> weak_srv = owner_;
            net::post(server.bg_pool_, [weak_self, weak_srv, sid, fn = std::move(fn)]() mutable {
                auto srv = weak_srv.lock();
                if (!srv || srv->stopped_) return;
                std::optional<json::value> result;
                std::optional<Error> err;
                try {
                    result = fn();
                } catch (const Error &e) {
                    err = e;
                } catch (const std::exception &) {
                    err = Error(500, "internal", "ACP request failed internally");
                }
                net::post(srv->io_, [weak_self, sid, result = std::move(result),
                                     err = std::move(err)]() mutable {
                    auto self = weak_self.lock();
                    if (!self || self->closed_ || self->revoked_) return;
                    if (err) {
                        self->send_frame(
                            encode_json_frame(FrameType::rpc_response, sid, error_payload(*err)));
                    } else {
                        self->send_frame(encode_json_frame(FrameType::rpc_response, sid,
                                                           ok_payload(std::move(*result))));
                    }
                });
            });
        }

        bool try_dispatch_bg_rpc(Impl &server, const Config &cfg, std::uint32_t sid,
                                 std::string_view method, const json::object &params) {
            if (method == "domain.status") {
                dispatch_bg_rpc(server, sid, [&server] {
                    return server.host_.control({{"command", "status"}});
                });
                return true;
            }
            if (method == "domain.usage.summary") {
                std::optional<RequestQuery> filter;
                if (!params.empty()) filter = parse_request_query(params, true);
                dispatch_bg_rpc(server, sid, [&server, filter = std::move(filter)] {
                    return server.host_.store().stats(filter);
                });
                return true;
            }
            if (method == "domain.usage.requests") {
                auto filter = parse_request_query(params, false);
                dispatch_bg_rpc(server, sid, [&server, filter = std::move(filter)] {
                    return server.host_.store().requests(filter);
                });
                return true;
            }
            if (method == "domain.usage.timeseries") {
                auto parsed = parse_timeseries_query(params);
                dispatch_bg_rpc(server, sid, [&server, query = std::move(parsed.first),
                                              bucket = parsed.second] {
                    return server.host_.store().usage_timeseries(query, bucket);
                });
                return true;
            }
            if (method == "domain.usage.request") {
                const auto id = string_or(params, "id");
                if (id.empty()) throw Error(400, "invalid_command", "Request id is required");
                dispatch_bg_rpc(server, sid, [&server, id] {
                    return server.host_.store().request(id);
                });
                return true;
            }
            if (method == "domain.pricing.refresh") {
                dispatch_bg_rpc(server, sid, [&server] { return server.host_.pricing_refresh(); });
                return true;
            }
            if (method == "domain.quotas.refresh") {
                dispatch_bg_rpc(server, sid, [&server] { return server.host_.quotas_refresh(); });
                return true;
            }
            if (method == "domain.proxies.status") {
                dispatch_bg_rpc(server, sid, [&server] {
                    if (server.host_.proxies_status) return server.host_.proxies_status();
                    return ProxyPool(server.host_.config()).snapshot(&server.host_.store());
                });
                return true;
            }
            if (method == "domain.logs.sources") {
                auto data_dir = cfg.data_dir;
                dispatch_bg_rpc(server, sid,
                                [data_dir = std::move(data_dir)] { return log_sources(data_dir); });
                return true;
            }
            if (method == "domain.logs.read") {
                auto q = parse_log_query(params);
                auto data_dir = cfg.data_dir;
                dispatch_bg_rpc(server, sid, [&server, q = std::move(q),
                                              data_dir = std::move(data_dir)] {
                    if (q.use_journal)
                        return q.tail ? server.host_.journal().read_tail(*q.tail, q.filter)
                                      : server.host_.journal().read(q.cursor, q.limit, q.filter);
                    return read_log_source(data_dir, q.source, q.cursor, 49152, q.tail_bytes);
                });
                return true;
            }
            if (method == "domain.diagnostics.summary") {
                auto data_dir = cfg.data_dir;
                dispatch_bg_rpc(server, sid, [&server, data_dir = std::move(data_dir)] {
                    json::object proxy_pool;
                    try {
                        proxy_pool = server.host_.control({{"command", "proxy_pool.summary"}});
                    } catch (const Error &e) {
                        if (e.code != "unknown_command") throw;
                        proxy_pool = ProxyPool(server.host_.config()).summary_json();
                    }
                    json::object debug_logging;
                    try {
                        debug_logging =
                            server.host_.control({{"command", "diagnostics.debug_logging"}});
                    } catch (const Error &e) {
                        if (e.code != "unknown_command") throw;
                        const auto live_cfg = server.host_.config();
                        debug_logging = json::object{
                            {"active", false},
                            {"started_at_ms", static_cast<std::int64_t>(0)},
                            {"expires_at_ms", static_cast<std::int64_t>(0)},
                            {"duration_seconds", static_cast<std::uint64_t>(0)},
                            {"remaining_seconds", static_cast<std::uint64_t>(0)},
                            {"effective_level", live_cfg.logging.level},
                            {"configured_level", live_cfg.logging.level},
                            {"effective_http_audit", live_cfg.logging.http_audit},
                            {"configured_http_audit", live_cfg.logging.http_audit},
                        };
                    }
                    return json::object{
                        {"version", version()},
                        {"build_mode", build_mode()},
                        {"status", server.host_.control({{"command", "status"}})},
                        {"browser", server.host_.control({{"command", "browser.diagnostics"}})},
                        {"runtime", server.host_.control({{"command", "runtime.summary"}})},
                        {"config", server.host_.control({{"command", "config.show"}})},
                        {"stats", server.host_.control({{"command", "stats"}})},
                        {"events", server.host_.control({{"command", "diagnostics.events"}})},
                        {"proxy_pool", std::move(proxy_pool)},
                        {"debug_logging", std::move(debug_logging)},
                        {"logs", log_sources(data_dir)},
                        {"google_verified", false}};
                });
                return true;
            }
            if (method == "domain.diagnostics.export") {
                dispatch_bg_rpc(server, sid, [&server] {
                    return server.host_.control({{"command", "diagnostics.report"}});
                });
                return true;
            }
            return false;
        }

        json::value dispatch_sync_rpc(Impl &server, const Config &cfg, std::string_view method,
                                      const json::object &params) {
            if (method == "domain.version") {
                return json::object{
                    {"version", version()},
                    {"build_mode", build_mode()},
                    {"management_api", "v1"},
                    {"acp_version", 2},
                    {"backends", json::object{{"spidermonkey", spidermonkey_available()}}}};
            }
            if (method == "domain.capabilities") {
                return json::object{
                    {"api_version", "v1"},
                    {"acp_version", 2},
                    {"accounts", true},
                    {"rotation", true},
                    {"stats", true},
                    {"config", true},
                    {"keys", "config_and_managed"},
                    {"diagnostics", true},
                    {"events", true},
                    {"queue", true},
                    {"vault", true},
                    {"browser_recycle", true},
                    {"logs",
                     json::object{{"history", true},
                                  {"sse", true},
                                  {"tail", true},
                                  {"resume", true},
                                  {"retention", "until_explicit_local_deletion"},
                                  {"poll_ms", 200}}}};
            }
            if (method == "auth.change_password") {
                const auto *pw = params.if_contains("password");
                if (!pw || !pw->is_string())
                    throw Error(400, "invalid_password", "Expected a string password");
                const std::string new_pw(pw->as_string());
                auto res = server.host_.control(
                    {{"command", "admin.password"}, {"password", new_pw}});
                if (!local_ipc_) session_admin_key_hash_ = sha256(new_pw);
                return res;
            }
            if (method == "domain.accounts.list")
                return server.host_.control({{"command", "accounts.list"}});
            if (method == "domain.accounts.active") {
                auto res = server.host_.control({{"command", "rotation.status"}});
                res["active_generation_account_id"] =
                    server.host_.control({{"command", "status"}}).at("active_generation_account_id");
                return res;
            }
            if (method == "domain.accounts.import") {
                json::object cmd = params;
                cmd["command"] = "accounts.import";
                auto res = server.host_.control(cmd);
                server.publish_event("account.state", {{"action", "import"}});
                return res;
            }
            if (method == "domain.accounts.update") {
                json::object cmd = params;
                cmd["command"] = "accounts.update";
                auto res = server.host_.control(cmd);
                server.publish_event("account.state",
                                     {{"action", "update"}, {"id", string_or(params, "id")}});
                return res;
            }
            if (method == "domain.accounts.select") {
                auto id = string_or(params, "id");
                auto res = server.host_.control({{"command", "accounts.select"}, {"id", id}});
                server.publish_event("account.state", {{"action", "select"}, {"id", id}});
                return res;
            }
            if (method == "domain.accounts.reset") {
                auto id = string_or(params, "id");
                auto res = server.host_.control({{"command", "accounts.reset"}, {"id", id}});
                server.publish_event("account.state", {{"action", "reset"}, {"id", id}});
                return res;
            }
            if (method == "domain.accounts.delete") {
                auto id = string_or(params, "id");
                auto res = server.host_.control({{"command", "accounts.remove"}, {"id", id}});
                server.publish_event("account.state", {{"action", "delete"}, {"id", id}});
                return res;
            }
            if (method == "domain.accounts.probe") {
                json::object cmd{{"command", "accounts.probe"}};
                if (const auto id = string_or(params, "id"); !id.empty()) cmd["id"] = id;
                return server.host_.control(cmd);
            }
            if (method == "domain.accounts.fingerprint") {
                return server.host_.control(
                    {{"command", "accounts.fingerprint"}, {"id", string_or(params, "id")}});
            }
            if (method == "domain.accounts.fingerprint.update") {
                json::object cmd = params;
                cmd["command"] = "accounts.fingerprint.update";
                auto res = server.host_.control(cmd);
                server.publish_event("account.state",
                                     {{"action", "fingerprint_update"},
                                      {"id", string_or(params, "id")}});
                return res;
            }
            if (method == "domain.accounts.fingerprint.regenerate") {
                auto id = string_or(params, "id");
                auto res = server.host_.control(
                    {{"command", "accounts.fingerprint.regenerate"}, {"id", id}});
                server.publish_event("account.state",
                                     {{"action", "fingerprint_regenerate"}, {"id", id}});
                return res;
            }
            if (method == "domain.accounts.backend.all") {
                json::object cmd = params;
                cmd["command"] = "accounts.backend.all";
                auto res = server.host_.control(cmd);
                server.publish_event("account.state",
                                     {{"action", "backend_all"},
                                      {"backend", string_or(params, "backend")}});
                return res;
            }
            if (method == "domain.rotation.next") {
                auto res = server.host_.control({{"command", "rotation.next"}});
                server.publish_event("account.state", {{"action", "rotation_next"}});
                return res;
            }
            if (method == "domain.rotation.clear") {
                json::object cmd = params;
                cmd["command"] = "rotation.clear";
                auto res = server.host_.control(cmd);
                server.publish_event("account.state", {{"action", "rotation_clear"}});
                return res;
            }
            if (method == "domain.models.catalog") return server.host_.model_catalog();
            if (method == "domain.models.discover") {
                json::object cmd{{"command", "models.list"}};
                if (const auto id = string_or(params, "id"); !id.empty()) cmd["id"] = id;
                return server.host_.control(cmd);
            }
            if (method == "domain.operations.get") {
                return server.host_.control(
                    {{"command", "operation.status"}, {"id", string_or(params, "id")}});
            }
            if (method == "domain.keys.list") {
                auto res = server.host_.control({{"command", "keys.list"}});
                auto &keys = res.at("keys").as_array();
                for (auto &key : server.host_.store().managed_keys()) {
                    key.as_object()["source"] = "managed";
                    keys.push_back(std::move(key));
                }
                const bool configured = !keys.empty();
                res["source"] = "config_and_managed";
                res["config_key_configured"] = !cfg.api_key.empty();
                res["configured"] = configured;
                return res;
            }
            if (method == "domain.keys.create") {
                const auto *name = params.if_contains("name");
                if (!name || !name->is_string())
                    throw Error(400, "invalid_key", "Expected a string name");
                return server.host_.store().create_managed_key(std::string(name->as_string()));
            }
            if (method == "domain.keys.rename") {
                const auto id = string_or(params, "id");
                const auto *name = params.if_contains("name");
                if (id.empty() || !name || !name->is_string())
                    throw Error(400, "invalid_key", "Expected string id and name");
                server.host_.store().rename_managed_key(id, std::string(name->as_string()));
                return json::object{{"ok", true}};
            }
            if (method == "domain.keys.revoke") {
                const auto id = string_or(params, "id");
                if (id.empty()) throw Error(400, "invalid_key", "Expected string id");
                server.host_.store().revoke_managed_key(id);
                return json::object{{"ok", true}};
            }
            if (method == "domain.stats.reset")
                return server.host_.control({{"command", "stats.reset"}});
            if (method == "domain.pricing.status") return server.host_.pricing_status();
            if (method == "domain.quotas.status") return server.host_.quotas_status();
            if (method == "domain.config.get")
                return server.host_.control({{"command", "config.show"}});
            if (method == "domain.config.validate") {
                const auto *patch = params.if_contains("patch");
                if (!patch || !patch->is_object())
                    throw Error(400, "invalid_config", "patch must be an object");
                return server.host_.control(
                    {{"command", "config.validate_patch"}, {"patch", *patch}});
            }
            if (method == "domain.config.patch") {
                const auto *patch = params.if_contains("patch");
                if (!patch || !patch->is_object())
                    throw Error(400, "invalid_config", "patch must be an object");
                json::object cmd{{"command", "config.patch"},
                                 {"patch", *patch},
                                 {"remote", !local_ipc_},
                                 {"confirm_remote_lockout",
                                  bool_or(params, "confirm_remote_lockout", false)}};
                auto res = server.host_.control(cmd);
                // If this WS session updated admin_key and it was applied, keep hash synced.
                if (!local_ipc_ && bool_or(res, "applied", false)) {
                    if (const auto *ak = patch->as_object().if_contains("admin_key");
                        ak && ak->is_string() && !ak->as_string().empty()) {
                        session_admin_key_hash_ = sha256(ak->as_string());
                    }
                }
                return res;
            }
            if (method == "domain.config.reload")
                return server.host_.control({{"command", "config.reload"}});
            if (method == "domain.diagnostics.debug_logging") {
                if (params.empty())
                    return server.host_.control({{"command", "diagnostics.debug_logging"}});
                for (const auto &entry : params) {
                    const auto key = entry.key();
                    if (key != "enabled" && key != "duration_minutes" && key != "duration_seconds")
                        throw Error(400, "invalid_request",
                                    "Unknown field in diagnostics.debug_logging params");
                }
                const auto *enabled = params.if_contains("enabled");
                if (!enabled || !enabled->is_bool())
                    throw Error(400, "invalid_request", "enabled boolean is required");
                json::object cmd{{"command", "diagnostics.debug_logging"},
                                 {"enabled", enabled->as_bool()}};
                if (const auto *mins = params.if_contains("duration_minutes"))
                    cmd["duration_minutes"] = *mins;
                if (const auto *secs = params.if_contains("duration_seconds"))
                    cmd["duration_seconds"] = *secs;
                return server.host_.control(cmd);
            }
            if (method == "events.subscribe") {
                const auto *topics = params.if_contains("topics");
                if (!topics || !topics->is_array())
                    throw Error(400, "invalid_topics", "topics must be an array of strings");
                for (const auto &t : topics->as_array()) {
                    if (!t.is_string() || !valid_event_topic(t.as_string()))
                        throw Error(400, "invalid_topic", "Unknown event topic");
                    subscriptions_.insert(std::string(t.as_string()));
                }
                json::array out;
                for (const auto &s : subscriptions_) out.emplace_back(s);
                return json::object{{"subscribed", std::move(out)}};
            }
            if (method == "events.unsubscribe") {
                if (const auto *topics = params.if_contains("topics")) {
                    if (!topics->is_array())
                        throw Error(400, "invalid_topics", "topics must be an array of strings");
                    for (const auto &t : topics->as_array()) {
                        if (!t.is_string())
                            throw Error(400, "invalid_topics", "topics must be strings");
                        subscriptions_.erase(std::string(t.as_string()));
                    }
                } else {
                    subscriptions_.clear();
                }
                json::array out;
                for (const auto &s : subscriptions_) out.emplace_back(s);
                return json::object{{"subscribed", std::move(out)}};
            }
            if (method == "queue.snapshot") return server.host_.queue_snapshot();
            if (method == "queue.cancel") {
                const auto id = string_or(params, "request_id");
                if (id.empty()) throw Error(400, "invalid_command", "request_id is required");
                return server.host_.queue_cancel(id);
            }
            if (method == "queue.drain") {
                return server.host_.queue_drain(bool_or(params, "include_active", false));
            }
            throw Error(404, "acp_method_not_found",
                        "Unknown ACP method: " + std::string(method));
        }

        void start_logs_tail(Impl &server, std::uint32_t sid, const json::object &params) {
            if (tail_streams_.contains(sid))
                throw Error(409, "acp_stream_exists", "Stream ID already in use");
            const auto q = parse_log_query(params);
            auto tail = std::make_shared<TailStream>();
            tail->stream_id = sid;
            tail->source = q.source;
            tail->use_journal = q.use_journal;
            tail->cursor = q.cursor;
            tail->limit = q.limit;
            tail->filter = q.filter;
            tail->timer = std::make_shared<net::steady_timer>(server.io_);

            const auto cfg = server.host_.config();
            auto initial = tail->use_journal
                               ? (q.tail ? server.host_.journal().read_tail(*q.tail, tail->filter)
                                         : server.host_.journal().read(tail->cursor, tail->limit, tail->filter))
                               : read_log_source(cfg.data_dir, tail->source, tail->cursor, 49152, q.tail_bytes);
            if (tail->use_journal) {
                auto exec = server.io_.get_executor();
                std::weak_ptr<TailStream> weak_tail = tail;
                tail->notify_id = server.host_.journal().subscribe_notify([exec, weak_tail] {
                    if (auto t = weak_tail.lock()) {
                        t->dirty.store(true, std::memory_order_release);
                        net::post(exec, [weak_tail] {
                            if (auto active = weak_tail.lock()) {
                                if (!active->cancelled && active->waiting && active->timer)
                                    active->timer->cancel();
                            }
                        });
                    }
                });
            }
            tail_streams_[sid] = tail;

            const auto next = string_or(initial, "next_cursor");
            const bool has_data = tail->use_journal
                ? (initial.if_contains("entries") && initial.at("entries").is_array() &&
                   !initial.at("entries").as_array().empty())
                : !string_or(initial, "data").empty();
            if (has_data) {
                send_frame(encode_json_frame(FrameType::stream_chunk, sid, initial));
            }
            if (!next.empty()) tail->cursor = next;
            schedule_logs_tail(tail, bool_or(initial, "has_more", false));
        }

        void schedule_logs_tail(std::shared_ptr<TailStream> tail, bool immediate) {
            auto server = owner_.lock();
            if (!server || closed_ || revoked_ || tail->cancelled) return;
            const bool wake_now =
                immediate || (tail->use_journal && tail->dirty.exchange(false, std::memory_order_acquire));
            tail->timer->expires_after(wake_now ? 1ms : (tail->use_journal ? 5s : 200ms));
            tail->waiting = true;
            std::weak_ptr<Session> weak_self = shared_from_this();
            tail->timer->async_wait([weak_self, tail](const boost::system::error_code &ec) {
                tail->waiting = false;
                if (tail->cancelled) return;
                if (ec && ec != net::error::operation_aborted) return;
                auto self = weak_self.lock();
                if (!self || self->closed_ || self->revoked_) return;
                auto srv = self->owner_.lock();
                if (!srv || srv->stopped_ || srv->host_.stopping()) {
                    self->stop_tail_stream(srv.get(), tail);
                    self->tail_streams_.erase(tail->stream_id);
                    self->send_frame(encode_json_frame(
                        FrameType::rpc_response, tail->stream_id,
                        ok_payload(json::object{{"cancelled", true}})));
                    return;
                }
                const auto cfg = srv->host_.config();
                if (!self->local_ipc_ &&
                    (!cfg.admin_http_enabled || cfg.admin_key.empty() ||
                     sha256(cfg.admin_key) != self->session_admin_key_hash_)) {
                    self->stop_tail_stream(srv.get(), tail);
                    self->tail_streams_.erase(tail->stream_id);
                    self->send_frame(encode_json_frame(
                        FrameType::rpc_response, tail->stream_id,
                        error_payload(Error(403, "admin_http_disabled",
                                            "Remote management session ended"))));
                    return;
                }
                // Clear dirty before offloading the read so any journal write
                // arriving during the background read sets dirty again and
                // triggers an immediate follow-up read when rescheduling.
                if (tail->use_journal)
                    tail->dirty.store(false, std::memory_order_release);
                const bool use_journal = tail->use_journal;
                auto cursor = tail->cursor;
                const auto limit = tail->limit;
                auto filter = tail->filter;
                auto data_dir = cfg.data_dir;
                auto source = tail->source;
                std::weak_ptr<Impl> weak_srv = self->owner_;
                std::weak_ptr<TailStream> weak_tail = tail;
                net::post(srv->bg_pool_, [weak_self, weak_srv, weak_tail, use_journal,
                                          cursor = std::move(cursor), limit,
                                          filter = std::move(filter),
                                          data_dir = std::move(data_dir),
                                          source = std::move(source)]() mutable {
                    auto bg_srv = weak_srv.lock();
                    if (!bg_srv || bg_srv->stopped_) return;
                    std::optional<json::object> batch;
                    std::optional<Error> err;
                    try {
                        batch = use_journal
                                    ? bg_srv->host_.journal().read(cursor, limit, filter)
                                    : read_log_source(data_dir, source, cursor);
                    } catch (const Error &e) {
                        err = e;
                    } catch (...) {
                        err = Error(500, "internal", "Log tail failed");
                    }
                    net::post(bg_srv->io_, [weak_self, weak_tail, batch = std::move(batch),
                                            err = std::move(err)]() mutable {
                        auto io_self = weak_self.lock();
                        if (!io_self || io_self->closed_ || io_self->revoked_) return;
                        auto active_tail = weak_tail.lock();
                        if (!active_tail || active_tail->cancelled) return;
                        auto io_srv = io_self->owner_.lock();
                        if (!io_srv || io_srv->stopped_ || io_srv->host_.stopping()) {
                            io_self->stop_tail_stream(io_srv.get(), active_tail);
                            io_self->tail_streams_.erase(active_tail->stream_id);
                            io_self->send_frame(encode_json_frame(
                                FrameType::rpc_response, active_tail->stream_id,
                                ok_payload(json::object{{"cancelled", true}})));
                            return;
                        }
                        if (!io_self->local_ipc_) {
                            const auto current_cfg = io_srv->host_.config();
                            if (!current_cfg.admin_http_enabled || current_cfg.admin_key.empty() ||
                                sha256(current_cfg.admin_key) != io_self->session_admin_key_hash_) {
                                io_self->stop_tail_stream(io_srv.get(), active_tail);
                                io_self->tail_streams_.erase(active_tail->stream_id);
                                io_self->send_frame(encode_json_frame(
                                    FrameType::rpc_response, active_tail->stream_id,
                                    error_payload(Error(403, "admin_http_disabled",
                                                        "Remote management session ended"))));
                                return;
                            }
                        }
                        if (err) {
                            io_self->stop_tail_stream(io_srv.get(), active_tail);
                            io_self->tail_streams_.erase(active_tail->stream_id);
                            io_self->send_frame(encode_json_frame(
                                FrameType::rpc_response, active_tail->stream_id,
                                error_payload(*err)));
                            return;
                        }
                        const auto next = string_or(*batch, "next_cursor");
                        const bool has_data = active_tail->use_journal
                            ? (batch->if_contains("entries") && batch->at("entries").is_array() &&
                               !batch->at("entries").as_array().empty())
                            : !string_or(*batch, "data").empty();
                        if (has_data) {
                            io_self->send_frame(encode_json_frame(
                                FrameType::stream_chunk, active_tail->stream_id, *batch));
                        }
                        if (!next.empty()) active_tail->cursor = next;
                        io_self->schedule_logs_tail(active_tail, bool_or(*batch, "has_more", false));
                    });
                });
            });
        }

        static std::shared_ptr<std::string> make_secret_string(const json::object &params,
                                                               std::string_view key) {
            std::string_view sv;
            if (const auto *v = params.if_contains(key); v && v->is_string()) {
                sv = std::string_view(v->as_string().data(), v->as_string().size());
            }
            return std::shared_ptr<std::string>(
                new std::string(sv),
                [](std::string *p) {
                    if (p) {
                        if (!p->empty()) OPENSSL_cleanse(p->data(), p->size());
                        delete p;
                    }
                });
        }

        void start_vault_export(Impl &server, std::uint32_t sid, const json::object &params) {
            auto passphrase = make_secret_string(params, "passphrase");
            if (passphrase->size() < vault::kMinPassphraseBytes || passphrase->size() > 4096)
                throw Error(400, "invalid_passphrase", "Vault passphrase must be 8..4096 bytes");
            vault::ExportOptions opts;
            opts.include_models = bool_or(params, "include_models", true);
            if (const auto *it_val = params.if_contains("iterations")) {
                if (!(it_val->is_int64() || it_val->is_uint64()))
                    throw Error(400, "invalid_vault_iterations",
                                "iterations must be an integer in 100000..5000000");
                const auto v = it_val->to_number<std::int64_t>();
                if (v < static_cast<std::int64_t>(vault::kMinIterations) ||
                    v > static_cast<std::int64_t>(vault::kMaxIterations))
                    throw Error(400, "invalid_vault_iterations",
                                "iterations must be in 100000..5000000");
                opts.iterations = static_cast<std::uint32_t>(v);
            }
            if (const auto *ids = params.if_contains("account_ids")) {
                if (!ids->is_array())
                    throw Error(400, "invalid_command", "account_ids must be an array of strings");
                for (const auto &v : ids->as_array()) {
                    if (!v.is_string())
                        throw Error(400, "invalid_command", "account_ids entries must be strings");
                    opts.account_ids.emplace_back(v.as_string());
                }
            }
            const bool inline_b64 = bool_or(params, "inline", false);
            const auto cfg = server.host_.config();
            std::weak_ptr<Session> weak_self = shared_from_this();
            std::weak_ptr<Impl> weak_srv = owner_;
            net::post(server.bg_pool_, [weak_self, weak_srv, sid, passphrase = std::move(passphrase),
                                        opts, inline_b64, cfg]() mutable {
                auto srv = weak_srv.lock();
                if (!srv || srv->stopped_) return;
                std::optional<vault::ExportResult> result;
                std::optional<Error> err;
                try {
                    result = vault::export_store(srv->host_.store(), cfg, *passphrase, opts);
                } catch (const Error &e) {
                    err = e;
                } catch (...) {
                    err = Error(500, "vault_export_failed", "Vault export failed internally");
                }
                passphrase.reset();
                net::post(srv->io_, [weak_self, sid, inline_b64, result = std::move(result),
                                     err = std::move(err)]() mutable {
                    auto self = weak_self.lock();
                    if (!self || self->closed_) return;
                    if (err) {
                        self->send_frame(
                            encode_json_frame(FrameType::rpc_response, sid, error_payload(*err)));
                        return;
                    }
                    if (inline_b64) {
                        json::object data{
                            {"accounts_exported", result->accounts_exported},
                            {"total_bytes", result->bytes.size()},
                            {"sha256", result->sha256_hex},
                            {"vault_base64", vault::base64_encode(result->bytes)}};
                        self->send_frame(encode_json_frame(FrameType::rpc_response, sid,
                                                           ok_payload(std::move(data))));
                    } else {
                        std::size_t offset = 0;
                        while (offset < result->bytes.size()) {
                            const std::size_t n =
                                std::min(kMaxVaultChunkBytes, result->bytes.size() - offset);
                            self->send_frame(encode_frame(
                                FrameType::stream_chunk, sid,
                                std::string_view(result->bytes.data() + offset, n)));
                            offset += n;
                        }
                        json::object data{{"accounts_exported", result->accounts_exported},
                                          {"total_bytes", result->bytes.size()},
                                          {"sha256", result->sha256_hex}};
                        self->send_frame(encode_json_frame(FrameType::rpc_response, sid,
                                                           ok_payload(std::move(data))));
                    }
                });
            });
        }

        void start_vault_import(Impl &server, std::uint32_t sid, const json::object &params) {
            auto passphrase = make_secret_string(params, "passphrase");
            const auto b64 = string_or(params, "vault_base64");
            if (passphrase->size() < vault::kMinPassphraseBytes || passphrase->size() > 4096)
                throw Error(400, "invalid_passphrase", "Vault passphrase must be 8..4096 bytes");
            if (b64.empty())
                throw Error(400, "invalid_vault", "vault_base64 is required");
            std::string raw_bytes = vault::base64_decode(b64);
            const auto cfg = server.host_.config();
            std::weak_ptr<Session> weak_self = shared_from_this();
            std::weak_ptr<Impl> weak_srv = owner_;
            net::post(server.bg_pool_, [weak_self, weak_srv, sid, passphrase = std::move(passphrase),
                                        raw_bytes = std::move(raw_bytes), cfg]() mutable {
                auto srv = weak_srv.lock();
                if (!srv || srv->stopped_) return;
                std::optional<json::object> result;
                std::optional<Error> err;
                try {
                    result = vault::import_store(srv->host_.store(), cfg, raw_bytes, *passphrase);
                } catch (const Error &e) {
                    err = e;
                } catch (...) {
                    err = Error(500, "vault_import_failed", "Vault import failed internally");
                }
                passphrase.reset();
                net::post(srv->io_, [weak_self, weak_srv, sid, result = std::move(result),
                                     err = std::move(err)]() mutable {
                    auto self = weak_self.lock();
                    if (!self || self->closed_) return;
                    if (err) {
                        self->send_frame(
                            encode_json_frame(FrameType::rpc_response, sid, error_payload(*err)));
                        return;
                    }
                    if (auto s = weak_srv.lock()) {
                        s->publish_event("account.state",
                                         {{"action", "vault_import"},
                                          {"imported", result->at("imported")}});
                    }
                    self->send_frame(encode_json_frame(FrameType::rpc_response, sid,
                                                       ok_payload(std::move(*result))));
                });
            });
        }

        void start_browser_recycle(Impl &server, std::uint32_t sid, const json::object &params) {
            const bool force = bool_or(params, "force", false);
            std::weak_ptr<Session> weak_self = shared_from_this();
            std::weak_ptr<Impl> weak_srv = owner_;
            net::post(server.bg_pool_, [weak_self, weak_srv, sid, force]() {
                auto srv = weak_srv.lock();
                if (!srv || srv->stopped_) return;
                std::optional<json::object> result;
                std::optional<Error> err;
                try {
                    result = srv->host_.browser_recycle(force);
                } catch (const Error &e) {
                    err = e;
                } catch (...) {
                    err = Error(500, "browser_recycle_failed", "Browser recycle failed internally");
                }
                net::post(srv->io_, [weak_self, sid, result = std::move(result),
                                     err = std::move(err)]() mutable {
                    auto self = weak_self.lock();
                    if (!self || self->closed_) return;
                    if (err) {
                        self->send_frame(
                            encode_json_frame(FrameType::rpc_response, sid, error_payload(*err)));
                        return;
                    }
                    self->send_frame(encode_json_frame(FrameType::rpc_response, sid,
                                                       ok_payload(std::move(*result))));
                });
            });
        }

        void start_probe_import(Impl &server, std::uint32_t sid, const json::object &params) {
            if (!server.host_.probe_import)
                throw Error(501, "not_implemented", "probe_import is not available");
            std::weak_ptr<Session> weak_self = shared_from_this();
            std::weak_ptr<Impl> weak_srv = owner_;
            server.host_.probe_import(
                params, local_ipc_,
                [weak_self, weak_srv, sid](std::optional<json::object> result,
                                           std::optional<Error> err) mutable {
                    auto srv = weak_srv.lock();
                    if (!srv || srv->stopped_) return;
                    net::post(srv->io_, [weak_self, weak_srv, sid, result = std::move(result),
                                         err = std::move(err)]() mutable {
                        auto self = weak_self.lock();
                        if (!self || self->closed_) return;
                        if (err) {
                            self->send_frame(encode_json_frame(FrameType::rpc_response, sid,
                                                               error_payload(*err)));
                            return;
                        }
                        if (auto s = weak_srv.lock()) {
                            s->publish_event("account.state", {{"action", "probe_import"}});
                        }
                        self->send_frame(encode_json_frame(
                            FrameType::rpc_response, sid,
                            ok_payload(result ? std::move(*result) : json::object{})));
                    });
                });
        }

        void start_proxies_check(Impl &server, std::uint32_t sid, const json::object &params) {
            std::optional<std::string> proxy_id;
            for (const auto &field : params) {
                if (field.key() != "proxy_id")
                    throw Error(400, "invalid_command", "Unknown proxy check field");
                if (!field.value().is_string())
                    throw Error(400, "invalid_command", "proxy_id must be a string");
                if (!field.value().as_string().empty())
                    proxy_id = std::string(field.value().as_string().data(),
                                           field.value().as_string().size());
            }
            if (server.host_.proxies_check_async) {
                std::weak_ptr<Session> weak_self = shared_from_this();
                std::weak_ptr<Impl> weak_srv = owner_;
                server.host_.proxies_check_async(
                    std::move(proxy_id),
                    [weak_self, weak_srv, sid](std::optional<json::object> result,
                                               std::optional<Error> err) mutable {
                        auto srv = weak_srv.lock();
                        if (!srv || srv->stopped_) return;
                        net::post(srv->io_, [weak_self, sid, result = std::move(result),
                                             err = std::move(err)]() mutable {
                            auto self = weak_self.lock();
                            if (!self || self->closed_ || self->revoked_) return;
                            if (err) {
                                self->send_frame(encode_json_frame(FrameType::rpc_response, sid,
                                                                   error_payload(*err)));
                                return;
                            }
                            self->send_frame(encode_json_frame(
                                FrameType::rpc_response, sid,
                                ok_payload(result ? std::move(*result) : json::object{})));
                        });
                    });
                return;
            }
            dispatch_bg_rpc(server, sid, [&server, proxy_id = std::move(proxy_id)] {
                const auto id_view =
                    proxy_id ? std::optional<std::string_view>(*proxy_id) : std::nullopt;
                if (server.host_.proxies_check) return server.host_.proxies_check(id_view);
                return ProxyPool(server.host_.config()).check_now(id_view, &server.host_.store());
            });
        }

        std::weak_ptr<Impl> owner_;
        bool local_ipc_ = false;
        std::string peer_address_;
        bool direct_local_ = false;
        bool hello_received_ = false;
        bool auth_attempted_ = false;
        bool authenticated_ = false;
        bool revoked_ = false;
        bool close_after_flush_ = false;
        bool closed_ = false;
        std::string client_nonce_;
        std::string server_nonce_;
        std::int64_t server_time_ = 0;
        std::string session_admin_key_hash_;
        std::set<std::string> subscriptions_;
        std::vector<std::uint8_t> read_buffer_;
        std::deque<OutboundFrame> write_queue_;
        std::size_t queued_events_ = 0;
        std::size_t queued_control_frames_ = 0;
        std::size_t queued_bytes_ = 0;
        bool resync_required_ = false;
        std::unordered_map<std::uint32_t, std::shared_ptr<TailStream>> tail_streams_;
    };

#ifdef _WIN32
    class PipeSession final : public Session {
      public:
        PipeSession(std::weak_ptr<Impl> owner, net::windows::stream_handle pipe)
            : Session(std::move(owner), true, "127.0.0.1"), pipe_(std::move(pipe)) {}

        void start() override { do_read(); }

        void close() override {
            if (closed_) return;
            closed_ = true;
            cancel_all_streams();
            boost::system::error_code ec;
            if (pipe_.is_open()) {
                CancelIoEx(pipe_.native_handle(), nullptr);
                DisconnectNamedPipe(pipe_.native_handle());
                pipe_.close(ec);
            }
            if (auto srv = owner_.lock()) srv->remove_session(this, true);
        }

      private:
        void do_read() {
            if (closed_) return;
            auto self = std::static_pointer_cast<PipeSession>(shared_from_this());
            pipe_.async_read_some(
                net::buffer(chunk_),
                [self](const boost::system::error_code &ec, std::size_t bytes) {
                    if (self->closed_) return;
                    if (ec || bytes == 0) {
                        self->close();
                        return;
                    }
                    self->consume_incoming_bytes(self->chunk_.data(), bytes);
                    if (!self->closed_) self->do_read();
                });
        }

        void do_write() override {
            if (closed_ || write_queue_.empty()) return;
            auto self = std::static_pointer_cast<PipeSession>(shared_from_this());
            net::async_write(pipe_, net::buffer(write_queue_.front().bytes),
                             [self](const boost::system::error_code &ec, std::size_t) {
                                 self->on_write_done(ec);
                             });
        }

        net::windows::stream_handle pipe_;
        std::array<std::uint8_t, 16384> chunk_{};
    };
#else
    class UnixSession final : public Session {
      public:
        UnixSession(std::weak_ptr<Impl> owner, net::local::stream_protocol::socket sock)
            : Session(std::move(owner), true, "127.0.0.1"), socket_(std::move(sock)) {}

        void start() override { do_read(); }

        void close() override {
            if (closed_) return;
            closed_ = true;
            cancel_all_streams();
            boost::system::error_code ec;
            if (socket_.is_open()) {
                socket_.shutdown(net::local::stream_protocol::socket::shutdown_both, ec);
                socket_.close(ec);
            }
            if (auto srv = owner_.lock()) srv->remove_session(this, true);
        }

      private:
        void do_read() {
            if (closed_) return;
            auto self = std::static_pointer_cast<UnixSession>(shared_from_this());
            socket_.async_read_some(
                net::buffer(chunk_),
                [self](const boost::system::error_code &ec, std::size_t bytes) {
                    if (self->closed_) return;
                    if (ec || bytes == 0) {
                        self->close();
                        return;
                    }
                    self->consume_incoming_bytes(self->chunk_.data(), bytes);
                    if (!self->closed_) self->do_read();
                });
        }

        void do_write() override {
            if (closed_ || write_queue_.empty()) return;
            auto self = std::static_pointer_cast<UnixSession>(shared_from_this());
            net::async_write(socket_, net::buffer(write_queue_.front().bytes),
                             [self](const boost::system::error_code &ec, std::size_t) {
                                 self->on_write_done(ec);
                             });
        }

        net::local::stream_protocol::socket socket_;
        std::array<std::uint8_t, 16384> chunk_{};
    };
#endif

    class WebSocketSession final : public Session {
      public:
        WebSocketSession(std::weak_ptr<Impl> owner, beast::tcp_stream stream,
                         http::request<http::string_body> request, std::string peer_address,
                         bool direct_local)
            : Session(std::move(owner), false, std::move(peer_address), direct_local),
              ws_(std::move(stream)), auth_timer_(ws_.get_executor()),
              request_(std::move(request)) {}

        void start() override {
            ws_.binary(true);
            ws_.read_message_max(kPreAuthMaxFrameBytes);
            ws_.set_option(ws::stream_base::timeout::suggested(beast::role_type::server));
            ws_.set_option(ws::stream_base::decorator([](ws::response_type &res) {
                res.set(http::field::server, "ais2api");
            }));
            auto self = std::static_pointer_cast<WebSocketSession>(shared_from_this());
            std::weak_ptr<WebSocketSession> weak_self = self;
            std::int64_t timeout_ms = kDefaultPreAuthTimeoutMs;
            if (auto srv = owner_.lock()) timeout_ms = srv->auth_timeout_ms();
            auth_timer_.expires_after(std::chrono::milliseconds(timeout_ms));
            auth_timer_.async_wait([weak_self](const boost::system::error_code &ec) {
                if (ec) return;
                if (auto s = weak_self.lock()) {
                    if (!s->closed_ && !s->authenticated_) s->close();
                }
            });
            ws_.async_accept(request_, [self](const boost::system::error_code &ec) {
                if (ec || self->closed_) {
                    self->close();
                    return;
                }
                self->do_read();
            });
        }

        void close() override {
            if (closed_) return;
            closed_ = true;
            auth_timer_.cancel();
            cancel_all_streams();
            boost::system::error_code ec;
            auto &sock = beast::get_lowest_layer(ws_).socket();
            if (sock.is_open()) {
                sock.cancel(ec);
                sock.shutdown(net::ip::tcp::socket::shutdown_both, ec);
                sock.close(ec);
            }
            if (auto srv = owner_.lock()) srv->remove_session(this, false);
        }

      protected:
        void on_authenticated() override {
            auth_timer_.cancel();
            ws_.read_message_max(kMaxPayloadBytes + kHeaderBytes);
        }

      private:
        void do_read() {
            if (closed_) return;
            auto self = std::static_pointer_cast<WebSocketSession>(shared_from_this());
            ws_.async_read(ws_buf_, [self](const boost::system::error_code &ec, std::size_t) {
                if (self->closed_) return;
                if (ec || !self->ws_.got_binary()) {
                    self->close();
                    return;
                }
                const std::string data = beast::buffers_to_string(self->ws_buf_.data());
                self->ws_buf_.consume(self->ws_buf_.size());
                self->consume_incoming_bytes(
                    reinterpret_cast<const std::uint8_t *>(data.data()), data.size());
                if (!self->closed_) self->do_read();
            });
        }

        void do_write() override {
            if (closed_ || write_queue_.empty()) return;
            auto self = std::static_pointer_cast<WebSocketSession>(shared_from_this());
            ws_.binary(true);
            ws_.async_write(net::buffer(write_queue_.front().bytes),
                            [self](const boost::system::error_code &ec, std::size_t) {
                                self->on_write_done(ec);
                            });
        }

        ws::stream<beast::tcp_stream> ws_;
        net::steady_timer auth_timer_;
        http::request<http::string_body> request_;
        beast::flat_buffer ws_buf_;
    };

    Impl(net::io_context &io, const Config &initial_config, Host host)
        : io_(io), initial_config_(initial_config), host_(std::move(host)) {}

    std::uint64_t next_event_seq() { return event_seq_.fetch_add(1) + 1; }

    std::int64_t auth_timeout_ms() const { return auth_timeout_ms_.load(); }
    void set_auth_timeout_ms(std::int64_t timeout_ms) {
        auth_timeout_ms_.store(std::max<std::int64_t>(1, timeout_ms));
    }

    std::size_t used_auth_nonce_count() {
        std::lock_guard lock(nonce_mutex_);
        return used_nonces_.size();
    }

    bool consume_auth_nonce(std::string_view server_nonce, std::string_view client_nonce,
                            std::int64_t now) {
        std::lock_guard lock(nonce_mutex_);
        while (!used_nonce_order_.empty() &&
               now - used_nonce_order_.front().first > kAuthWindowSeconds * 2) {
            used_nonces_.erase(used_nonce_order_.front().second);
            used_nonce_order_.pop_front();
        }
        std::string key;
        key.reserve(server_nonce.size() + client_nonce.size() + 1);
        key.append(server_nonce);
        key.push_back(':');
        key.append(client_nonce);
        if (used_nonces_.contains(key)) return false;
        while (used_nonces_.size() >= kMaxUsedAuthNonces && !used_nonce_order_.empty()) {
            used_nonces_.erase(used_nonce_order_.front().second);
            used_nonce_order_.pop_front();
        }
        used_nonces_.insert(key);
        used_nonce_order_.emplace_back(now, std::move(key));
        return true;
    }

    void start() {
        secure_directory(initial_config_.data_dir);
        endpoint_addr_ = local_endpoint_address(initial_config_);
        metadata_file_ = endpoint_metadata_path(initial_config_);

#ifdef _WIN32
        sid_wide_ = current_sid_wide();
        pipe_name_wide_ = utf8_to_wide(endpoint_addr_);
        begin_pipe_accept(true);
        json::object meta{{"version", 2},
                          {"transport", "pipe"},
                          {"endpoint", endpoint_addr_},
                          {"pid", static_cast<std::uint64_t>(GetCurrentProcessId())}};
#else
        unix_sock_path_ = initial_config_.data_dir / "acp.sock";
        UnixSocketAddress addr(initial_config_.data_dir, unix_sock_path_);
        struct stat st{};
        if (::lstat(unix_sock_path_.c_str(), &st) == 0) {
            if (!S_ISSOCK(st.st_mode) || st.st_uid != ::geteuid())
                throw Error(409, "unsafe_acp_path",
                            "Existing ACP socket has unexpected ownership or type");
            int probe = ::socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC | SOCK_NONBLOCK, 0);
            if (probe < 0) throw Error(500, "acp_io", "Cannot probe existing ACP socket");
            const int rc = ::connect(probe, reinterpret_cast<sockaddr *>(&addr.value),
                                     sizeof(addr.value));
            const int err = errno;
            ::close(probe);
            if (rc == 0 || err == EINPROGRESS || err == EAGAIN)
                throw Error(409, "acp_already_running", "ACP socket is already in use");
            if (err != ECONNREFUSED && err != ENOENT)
                throw Error(500, "acp_io", "Cannot inspect existing ACP socket");
            if (::unlink(unix_sock_path_.c_str()) != 0)
                throw Error(500, "acp_io", "Cannot remove stale ACP socket");
        }
        int fd = ::socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
        if (fd < 0) throw Error(500, "acp_io", "Cannot create ACP Unix socket");
        if (::bind(fd, reinterpret_cast<sockaddr *>(&addr.value), sizeof(addr.value)) != 0 ||
            ::chmod(unix_sock_path_.c_str(), 0600) != 0 || ::listen(fd, 8) != 0) {
            ::close(fd);
            throw Error(500, "acp_io", "Cannot bind ACP Unix socket");
        }
        unix_acceptor_.emplace(io_);
        unix_acceptor_->assign(net::local::stream_protocol(), fd);
        begin_unix_accept();
        json::object meta{{"version", 2},
                          {"transport", "unix"},
                          {"endpoint", endpoint_addr_},
                          {"pid", static_cast<std::int64_t>(::getpid())}};
#endif
        atomic_write(metadata_file_, json::serialize(meta), true);
        started_ = true;
    }

    void stop() {
        if (stopped_.exchange(true)) return;
#ifdef _WIN32
        if (pending_pipe_ && pending_pipe_->is_open()) {
            CancelIoEx(pending_pipe_->native_handle(), nullptr);
            boost::system::error_code ec;
            pending_pipe_->close(ec);
        }
        pending_pipe_.reset();
#else
        if (unix_acceptor_ && unix_acceptor_->is_open()) {
            boost::system::error_code ec;
            unix_acceptor_->close(ec);
        }
        unix_acceptor_.reset();
        if (!unix_sock_path_.empty()) {
            std::error_code ec;
            fs::remove(unix_sock_path_, ec);
        }
#endif
        std::vector<std::shared_ptr<Session>> snapshot;
        snapshot.reserve(sessions_.size());
        for (auto &[ptr, s] : sessions_) snapshot.push_back(s);
        for (auto &s : snapshot) s->close();
        sessions_.clear();

        bg_pool_.stop();
        bg_pool_.join();

        if (!metadata_file_.empty()) {
            std::error_code ec;
            fs::remove(metadata_file_, ec);
        }
    }

    void publish_event(std::string topic, json::object data) {
        if (stopped_) return;
        const auto seq = next_event_seq();
        const auto ts = unix_ms();
        std::weak_ptr<Impl> weak_self = shared_from_this();
        net::post(io_, [weak_self, topic = std::move(topic), data = std::move(data), seq, ts]() mutable {
            auto self = weak_self.lock();
            if (!self || self->stopped_) return;
            const auto cfg = self->host_.config();
            const std::string current_hash =
                cfg.admin_key.empty() ? std::string{} : sha256(cfg.admin_key);
            std::vector<std::shared_ptr<Session>> to_revoke;
            std::string encoded;
            for (auto &[ptr, session] : self->sessions_) {
                if (!session->is_remote_session_valid(cfg, current_hash)) {
                    to_revoke.push_back(session);
                    continue;
                }
                if (!session->is_subscribed(topic)) continue;
                if (encoded.empty()) {
                    json::object envelope{{"topic", topic},
                                          {"seq", seq},
                                          {"timestamp_ms", ts},
                                          {"data", std::move(data)}};
                    encoded = encode_json_frame(FrameType::event_push, 0, envelope);
                }
                session->enqueue_event(encoded);
            }
            for (auto &session : to_revoke) {
                session->revoke();
            }
        });
    }

    bool can_accept_websocket() const {
        return !stopped_ && ws_sessions_.load() < kMaxSessionsPerTransport;
    }

    void accept_websocket(beast::tcp_stream stream, http::request<http::string_body> request,
                          std::string peer_address, bool direct_local) {
        if (stopped_) return;
        if (ws_sessions_.fetch_add(1) >= kMaxSessionsPerTransport) {
            ws_sessions_.fetch_sub(1);
            boost::system::error_code ec;
            stream.socket().close(ec);
            return;
        }
        auto session = std::make_shared<WebSocketSession>(
            shared_from_this(), std::move(stream), std::move(request), std::move(peer_address),
            direct_local);
        sessions_[session.get()] = session;
        session->start();
    }

    void remove_session(Session *raw, bool local_ipc) {
        if (sessions_.erase(raw) > 0) {
            if (local_ipc) {
                ipc_sessions_.fetch_sub(1);
            } else {
                ws_sessions_.fetch_sub(1);
            }
        }
    }

#ifdef _WIN32
    void begin_pipe_accept(bool first) {
        if (stopped_) return;
        HANDLE raw = create_acp_pipe_instance(pipe_name_wide_, sid_wide_, first);
        if (raw == INVALID_HANDLE_VALUE) {
            if (first) throw Error(409, "acp_pipe_in_use", "Cannot create ACP named pipe");
            // When at max instances or transient error, retry shortly.
            auto timer = std::make_shared<net::steady_timer>(io_, 50ms);
            std::weak_ptr<Impl> weak_self = shared_from_this();
            timer->async_wait([weak_self, timer](const boost::system::error_code &ec) {
                if (ec) return;
                if (auto self = weak_self.lock(); self && !self->stopped_)
                    self->begin_pipe_accept(false);
            });
            return;
        }
        auto pipe = std::make_shared<net::windows::stream_handle>(io_, raw);
        pending_pipe_ = pipe;
        std::weak_ptr<Impl> weak_self = shared_from_this();
        net::windows::overlapped_ptr overlapped(
            io_, [weak_self, pipe](const boost::system::error_code &ec, std::size_t) {
                auto self = weak_self.lock();
                if (!self || self->stopped_) {
                    boost::system::error_code ignored;
                    if (pipe->is_open()) pipe->close(ignored);
                    return;
                }
                if (self->pending_pipe_.get() == pipe.get()) self->pending_pipe_.reset();
                if (ec) {
                    boost::system::error_code ignored;
                    if (pipe->is_open()) pipe->close(ignored);
                    self->begin_pipe_accept(false);
                    return;
                }
                const bool sid_ok = verify_pipe_client_sid(pipe->native_handle());
                if (!sid_ok || self->ipc_sessions_.fetch_add(1) >= kMaxSessionsPerTransport) {
                    if (sid_ok) self->ipc_sessions_.fetch_sub(1);
                    DisconnectNamedPipe(pipe->native_handle());
                    boost::system::error_code ignored;
                    pipe->close(ignored);
                } else {
                    auto session = std::make_shared<PipeSession>(self, std::move(*pipe));
                    self->sessions_[session.get()] = session;
                    session->start();
                }
                self->begin_pipe_accept(false);
            });
        const BOOL ok = ConnectNamedPipe(pipe->native_handle(), overlapped.get());
        const DWORD last_err = GetLastError();
        if (!ok && last_err != ERROR_IO_PENDING) {
            if (last_err == ERROR_PIPE_CONNECTED) {
                overlapped.complete(boost::system::error_code{}, 0);
            } else {
                overlapped.complete(
                    boost::system::error_code(static_cast<int>(last_err),
                                              boost::system::system_category()),
                    0);
            }
        } else {
            overlapped.release();
        }
    }
#else
    void begin_unix_accept() {
        if (stopped_ || !unix_acceptor_ || !unix_acceptor_->is_open()) return;
        std::weak_ptr<Impl> weak_self = shared_from_this();
        unix_acceptor_->async_accept(
            [weak_self](const boost::system::error_code &ec,
                        net::local::stream_protocol::socket sock) {
                auto self = weak_self.lock();
                if (!self || self->stopped_) return;
                if (ec) {
                    if (ec == net::error::operation_aborted ||
                        !self->unix_acceptor_ || !self->unix_acceptor_->is_open() ||
                        ec == net::error::bad_descriptor ||
                        ec == net::error::invalid_argument ||
                        ec == net::error::not_socket) {
                        return;
                    }
                    // Transient accept failure (e.g. EMFILE/ENFILE): back off
                    // before retrying so the single-threaded io_context never spins.
                    auto timer = std::make_shared<net::steady_timer>(self->io_, 50ms);
                    timer->async_wait([weak_self, timer](const boost::system::error_code &wait_ec) {
                        if (wait_ec) return;
                        if (auto again = weak_self.lock(); again && !again->stopped_)
                            again->begin_unix_accept();
                    });
                    return;
                }
                const bool uid_ok = verify_unix_peer_uid(sock.native_handle());
                if (!uid_ok || self->ipc_sessions_.fetch_add(1) >= kMaxSessionsPerTransport) {
                    if (uid_ok) self->ipc_sessions_.fetch_sub(1);
                    boost::system::error_code ignored;
                    sock.close(ignored);
                } else {
                    auto session = std::make_shared<UnixSession>(self, std::move(sock));
                    self->sessions_[session.get()] = session;
                    session->start();
                }
                self->begin_unix_accept();
            });
    }
#endif

    net::io_context &io_;
    Config initial_config_;
    Host host_;
    net::thread_pool bg_pool_{2};
    std::string endpoint_addr_;
    fs::path metadata_file_;
    bool started_ = false;
    std::atomic<bool> stopped_{false};
    std::atomic<std::size_t> ipc_sessions_{0};
    std::atomic<std::size_t> ws_sessions_{0};
    std::atomic<std::uint64_t> event_seq_{0};
    std::atomic<std::int64_t> auth_timeout_ms_{kDefaultPreAuthTimeoutMs};
    std::unordered_map<Session *, std::shared_ptr<Session>> sessions_;
    std::mutex nonce_mutex_;
    std::unordered_set<std::string> used_nonces_;
    std::deque<std::pair<std::int64_t, std::string>> used_nonce_order_;
#ifdef _WIN32
    std::wstring sid_wide_;
    std::wstring pipe_name_wide_;
    std::shared_ptr<net::windows::stream_handle> pending_pipe_;
#else
    fs::path unix_sock_path_;
    std::optional<net::local::stream_protocol::acceptor> unix_acceptor_;
#endif
};

AcpServer::AcpServer(net::io_context &io, const Config &initial_config, Host host)
    : impl_(std::make_shared<Impl>(io, initial_config, std::move(host))) {}

AcpServer::~AcpServer() { stop(); }

void AcpServer::start() { impl_->start(); }

void AcpServer::stop() {
    if (impl_) impl_->stop();
}

void AcpServer::publish_event(std::string topic, json::object data) {
    if (impl_) impl_->publish_event(std::move(topic), std::move(data));
}

bool AcpServer::can_accept_websocket() const {
    return impl_ && impl_->can_accept_websocket();
}

void AcpServer::accept_websocket(beast::tcp_stream stream, http::request<http::string_body> request,
                                 std::string peer_address, bool direct_local) {
    if (impl_)
        impl_->accept_websocket(std::move(stream), std::move(request), std::move(peer_address),
                                direct_local);
}

void AcpServer::set_auth_timeout_ms(std::int64_t timeout_ms) {
    if (impl_) impl_->set_auth_timeout_ms(timeout_ms);
}

std::size_t AcpServer::active_ipc_sessions() const {
    return impl_ ? impl_->ipc_sessions_.load() : 0;
}

std::size_t AcpServer::active_ws_sessions() const {
    return impl_ ? impl_->ws_sessions_.load() : 0;
}

std::size_t AcpServer::used_auth_nonce_count() const {
    return impl_ ? impl_->used_auth_nonce_count() : 0;
}

} // namespace ais2api::acp
