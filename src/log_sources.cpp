// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
#include "ais2api/log_sources.hpp"
#include <algorithm>
#include <charconv>
#include <chrono>
#include <fstream>
#include <limits>
#include <map>
#include <vector>
#include <openssl/evp.h>
namespace ais2api {
namespace {
std::map<std::string, fs::path> sources(const fs::path& directory) {
    std::map<std::string, fs::path> result;
    auto add = [&](std::string id, const fs::path& path) {
        std::error_code ec;
        const auto status = fs::symlink_status(path, ec);
        if (!ec && !fs::is_symlink(status) && fs::is_regular_file(status))
            result.emplace(std::move(id), path);
    };
    add("service", directory / "service.log");
    add("management", directory / "management.log");
    const auto browsers = directory / "logs";
    std::error_code ec;
    const auto bstatus = fs::symlink_status(browsers, ec);
    if (!ec && !fs::is_symlink(bstatus) && fs::is_directory(bstatus))
        for (fs::directory_iterator it(browsers, ec), end; !ec && it != end; it.increment(ec)) {
            auto name = path_utf8(it->path().filename());
            if ((name.starts_with("browser-") || name.starts_with("camoufox-")) && name.ends_with(".log"))
                add(name, it->path());
        }
    return result;
}
// Unix seconds of the last write. file_clock's epoch differs per library and
// clock_cast is not everywhere yet, so convert through the two clocks' now().
std::int64_t modified_seconds(const fs::path& path, std::error_code& ec) {
    const auto written = fs::last_write_time(path, ec);
    if (ec) return 0;
    const auto system = std::chrono::system_clock::now() +
        std::chrono::duration_cast<std::chrono::system_clock::duration>(written - fs::file_time_type::clock::now());
    return std::chrono::duration_cast<std::chrono::seconds>(system.time_since_epoch()).count();
}
}
json::object log_sources(const fs::path& directory) {
    struct Entry {
        std::string id;
        std::string kind;
        std::uint64_t bytes = 0;
        std::optional<std::int64_t> modified;
        int group = 2; // 0=service, 1=raw_journal, 2=browser
    };
    std::vector<Entry> entries;
    for (const auto& [id, path] : sources(directory)) {
        std::error_code ec;
        const auto bytes = fs::file_size(path, ec);
        if (ec) continue;
        Entry entry;
        entry.id = id;
        entry.bytes = bytes;
        if (id == "service") {
            entry.kind = "service";
            entry.group = 0;
        } else if (id == "management") {
            entry.kind = "raw_journal";
            entry.group = 1;
        } else {
            entry.kind = "browser";
            entry.group = 2;
        }
        if (const auto modified = modified_seconds(path, ec); !ec) entry.modified = modified;
        entries.push_back(std::move(entry));
    }
    std::sort(entries.begin(), entries.end(), [](const Entry& a, const Entry& b) {
        if (a.group != b.group) return a.group < b.group;
        if (a.group == 2) {
            const auto am = a.modified.value_or(0);
            const auto bm = b.modified.value_or(0);
            if (am != bm) return am > bm;
            return a.id < b.id;
        }
        return a.id < b.id;
    });
    json::array result;
    for (const auto& entry : entries) {
        json::object source{{"id", entry.id}, {"kind", entry.kind}, {"bytes", entry.bytes}};
        if (entry.modified) source["modified"] = *entry.modified;
        result.push_back(std::move(source));
    }
    return {{"sources", std::move(result)}};
}
json::object read_log_source(const fs::path& directory, std::string_view source,
                             std::string_view cursor, std::size_t bytes,
                             std::optional<std::size_t> tail_bytes) {
    if (!bytes || bytes > 49152)
        throw Error(400, "invalid_limit", "Log byte limit must be 1..49152");
    constexpr std::size_t max_tail_bytes = 1048576;
    std::uint64_t offset = 0;
    if (tail_bytes) {
        if (*tail_bytes == 0 || *tail_bytes > max_tail_bytes)
            throw Error(400, "invalid_limit", "tail_bytes must be 1..1048576");
    } else {
        const auto parsed = std::from_chars(cursor.data(), cursor.data() + cursor.size(), offset);
        if (cursor.empty() || parsed.ec != std::errc{} || parsed.ptr != cursor.data() + cursor.size() ||
            offset > static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max()))
            throw Error(400, "invalid_cursor", "Log cursor must be a decimal byte offset");
    }
    auto available = sources(directory);
    auto it = available.find(std::string(source));
    if (it == available.end()) throw Error(404, "log_missing", "Unknown log source");
    std::error_code ec;
    const auto size = fs::file_size(it->second, ec);
    if (ec) {
        if (ec == std::errc::no_such_file_or_directory)
            throw Error(404, "log_missing", "Unknown log source");
        throw Error(500, "log_read", "Cannot inspect log source");
    }
    std::ifstream input(it->second, std::ios::binary);
    if (!input) throw Error(500, "log_read", "Cannot open log source");
    bool truncated_head = false;
    if (tail_bytes) {
        if (size > *tail_bytes) {
            const auto start = size - *tail_bytes;
            truncated_head = true;
            input.seekg(static_cast<std::streamoff>(start - 1));
            if (!input) throw Error(500, "log_read", "Cannot seek log source");
            if (input.get() == '\n') {
                offset = start;
            } else {
                // Advance to the next line boundary unless no complete line follows.
                std::uint64_t scan = start;
                std::optional<std::uint64_t> aligned;
                std::string buf(std::min<std::size_t>(65536, static_cast<std::size_t>(size - start)), '\0');
                while (scan < size) {
                    const auto want = static_cast<std::size_t>(std::min<std::uint64_t>(buf.size(), size - scan));
                    input.read(buf.data(), static_cast<std::streamsize>(want));
                    const auto got = static_cast<std::size_t>(input.gcount());
                    if (input.bad()) throw Error(500, "log_read", "Cannot read log source");
                    if (!got) break;
                    const auto nl = std::string_view(buf.data(), got).find('\n');
                    if (nl != std::string_view::npos) {
                        if (scan + nl + 1 < size) aligned = scan + nl + 1;
                        break;
                    }
                    scan += got;
                }
                input.clear();
                offset = aligned.value_or(start);
            }
        } else {
            offset = 0;
        }
    } else if (offset > size) {
        throw Error(409, "log_truncated", "Log was truncated; resume from cursor 0");
    }
    input.seekg(static_cast<std::streamoff>(offset));
    if (!input) throw Error(500, "log_read", "Cannot seek log source");
    std::string data(static_cast<std::size_t>(std::min<std::uint64_t>(bytes, size - offset)), '\0');
    if (!data.empty()) {
        input.read(data.data(), static_cast<std::streamsize>(data.size()));
        const auto got = static_cast<std::size_t>(input.gcount());
        if (input.bad()) throw Error(500, "log_read", "Cannot read log source");
        if (got < data.size() || input.eof()) {
            std::error_code size_ec;
            const auto current_size = fs::file_size(it->second, size_ec);
            if (size_ec == std::errc::no_such_file_or_directory)
                throw Error(404, "log_missing", "Unknown log source");
            if ((!size_ec && (current_size < size || offset > current_size)) || input.eof())
                throw Error(409, "log_truncated", "Log was truncated; resume from cursor 0");
            throw Error(500, "log_read", "Cannot read log source");
        }
    }
    std::string encoded(4*((data.size()+2)/3), '\0');
    if (!data.empty()) EVP_EncodeBlock(reinterpret_cast<unsigned char*>(encoded.data()),
        reinterpret_cast<const unsigned char*>(data.data()), static_cast<int>(data.size()));
    auto next = offset + data.size();
    json::object result{{"source", source}, {"cursor", std::to_string(offset)},
                        {"next_cursor", std::to_string(next)}, {"has_more", next < size},
                        {"encoding", "base64"}, {"data", encoded}};
    if (tail_bytes) result["truncated_head"] = truncated_head;
    return result;
}
}
