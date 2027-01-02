// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
#pragma once
#include "ais2api/common.hpp"
#include <atomic>
#include <cstdint>
#include <functional>
#include <map>
#include <mutex>
#include <string>
#include <string_view>
#include <vector>

namespace ais2api::logs {
// Returns whether `level` is one of "debug", "info", "warn", or "error".
bool valid_log_level(std::string_view level);
// Numeric severity rank: debug=0, info=1, warn=2, error=3, invalid=-1.
int log_level_rank(std::string_view level);
// Derives a canonical level ("debug"|"info"|"warn"|"error") for records that
// do not carry an explicit valid "level" field.
std::string_view infer_log_level(const json::object &record);

struct LogFilter {
    std::string min_level;
    std::vector<std::string> events;
    std::string request_id;
    std::string account_id;
    std::string query;
    bool empty() const {
        return min_level.empty() && events.empty() && request_id.empty() &&
               account_id.empty() && query.empty();
    }
};
// Validates filter fields, throwing 400 invalid_filter on bad input.
void validate_filter(const LogFilter &filter);

struct read_only_t {
    explicit read_only_t() = default;
};
inline constexpr read_only_t read_only{};

// Only pass deliberately selected, non-secret fields to this journal.
// Cursors are byte offsets across rotations: a rotated file starts with a
// journal_rotated record whose base is the offset of its first byte.
class Journal {
  public:
    using NotifyId = std::uint64_t;
    static constexpr std::size_t max_record_bytes = 64 * 1024;
    static constexpr std::size_t max_tail_limit = 2000;
    static constexpr std::uint64_t default_rotate_bytes = 8 * 1024 * 1024;
    static constexpr unsigned min_keep_files = 1;
    static constexpr unsigned max_keep_files = 10;
    static constexpr unsigned default_keep_files = 2;
    explicit Journal(fs::path data_dir, std::uint64_t rotate_bytes = default_rotate_bytes,
                     unsigned keep_files = default_keep_files,
                     bool mirror_to_service_log = false);
    // Read-only view for offline/live CLI inspection: validates paths without
    // modifying directory ACLs/mode, creating files, or inspecting stderr.
    Journal(read_only_t, fs::path data_dir);
    // Updates rotation thresholds and service.log mirroring at runtime and prunes
    // rotated generations above keep_files.
    void reconfigure(std::uint64_t rotate_bytes, unsigned keep_files,
                     bool mirror_to_service_log);
    void append(json::object record);
    // Writes the records with one flush; oversized records are skipped and
    // reported by throwing after the others were persisted.
    void append(std::vector<json::object> records);
    json::object read(std::string_view cursor = "0", std::size_t limit = 100,
                      const LogFilter &filter = {}) const;
    // Reads up to `limit` (1..2000) newest matching entries in chronological
    // order, scanning backwards across management.log and continuous rotated
    // management.<k>.log generations. Returns entries, next_cursor,
    // has_more (false), and oldest_cursor.
    json::object read_tail(std::size_t limit = 100, const LogFilter &filter = {}) const;
    // Registers a callback invoked after writes are flushed to disk (outside
    // internal locks). Callbacks must be fast and non-blocking.
    NotifyId subscribe_notify(std::function<void()> callback) const;
    void unsubscribe_notify(NotifyId id) const;
    // Wakes all subscribers immediately (e.g. during service shutdown).
    void notify_waiters() const;
  private:
    fs::path file_;
    std::uint64_t rotate_bytes_;
    unsigned keep_files_;
    bool mirror_to_service_log_;
    bool read_only_ = false;
    // Size at which a failed rotation is attempted again.
    std::uint64_t rotate_retry_ = 0, mirror_retry_ = 0;
    // service.log when it receives this process's stderr, else empty.
    fs::path mirror_;
    mutable std::atomic<std::uint64_t> rotation_seq_{0};
    mutable std::mutex mutex_;
    mutable std::mutex notify_mutex_;
    mutable NotifyId next_notify_id_ = 1;
    mutable std::map<NotifyId, std::function<void()>> subscribers_;
    void trim_mirror();
};
} // namespace ais2api::logs
