// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
#include "ais2api/logs.hpp"
#include "ais2api/console.hpp"
#include <algorithm>
#include <cctype>
#include <cerrno>
#include <charconv>
#include <chrono>
#include <fstream>
#include <iostream>
#include <limits>
#include <sstream>
#include <thread>
#ifdef _WIN32
#include <windows.h>
#include <aclapi.h>
#else
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace ais2api::logs {
namespace {
void inspect(const fs::path &file) {
    const auto parent = file.parent_path();
    if (!parent.empty() && fs::is_symlink(fs::symlink_status(parent)))
        throw Error(500, "log_path", "Journal directory cannot be a symbolic link");
    const auto status = fs::symlink_status(file);
    if (fs::is_symlink(status) || (fs::exists(status) && !fs::is_regular_file(status)))
        throw Error(500, "log_path", "Journal must be a regular file");
}
// The journal opened for one batch of appends: checked and protected once.
class Writer {
  public:
    explicit Writer(const fs::path &file) {
        inspect(file);
#ifdef _WIN32
        for (int attempt = 0;; ++attempt) {
            handle_ = CreateFileW(file.c_str(), GENERIC_READ | GENERIC_WRITE | WRITE_DAC, FILE_SHARE_READ,
                                  nullptr, OPEN_ALWAYS, FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
            if (handle_ != INVALID_HANDLE_VALUE) break;
            if (GetLastError() != ERROR_SHARING_VIOLATION || attempt >= 50)
                throw Error(500, "log_write", "Cannot open journal");
            std::this_thread::sleep_for(std::chrono::milliseconds(10));
        }
        BY_HANDLE_FILE_INFORMATION info{};
        if (!GetFileInformationByHandle(handle_, &info) ||
            (info.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)))
            throw Error(500, "log_path", "Journal must be a regular file");
        PACL acl = nullptr;
        PSECURITY_DESCRIPTOR descriptor = nullptr;
        auto parent = file.parent_path();
        auto result = GetNamedSecurityInfoW(const_cast<LPWSTR>(parent.c_str()), SE_FILE_OBJECT, DACL_SECURITY_INFORMATION,
                                           nullptr, nullptr, &acl, nullptr, &descriptor);
        if (result == ERROR_SUCCESS)
            result = SetSecurityInfo(handle_, SE_FILE_OBJECT,
                                     DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION,
                                     nullptr, nullptr, acl, nullptr);
        if (descriptor) LocalFree(descriptor);
        if (result != ERROR_SUCCESS)
            throw Error(500, "log_write", "Cannot protect journal");
        LARGE_INTEGER size{};
        if (!GetFileSizeEx(handle_, &size))
            throw Error(500, "log_read", "Cannot inspect journal before appending");
        size_ = static_cast<std::uint64_t>(size.QuadPart);
#else
        fd_ = ::open(file.c_str(), O_RDWR | O_CREAT | O_APPEND | O_NOFOLLOW, 0600);
        if (fd_ < 0) throw Error(500, "log_write", "Cannot open journal");
        struct stat status{};
        if (::fstat(fd_, &status) || !S_ISREG(status.st_mode) || ::fchmod(fd_, 0600))
            throw Error(500, "log_write", "Cannot protect journal");
        size_ = static_cast<std::uint64_t>(status.st_size);
#endif
    }
    Writer(const Writer &) = delete;
    Writer &operator=(const Writer &) = delete;
    ~Writer() {
#ifdef _WIN32
        if (handle_ != INVALID_HANDLE_VALUE) CloseHandle(handle_);
#else
        if (fd_ >= 0) ::close(fd_);
#endif
    }
    std::uint64_t size() const { return size_; }
    // Reads up to `bytes` from `offset`; returns what was read.
    std::string read(std::uint64_t offset, std::size_t bytes) const {
        std::string data(bytes, '\0');
#ifdef _WIN32
        OVERLAPPED at{};
        at.Offset = static_cast<DWORD>(offset);
        at.OffsetHigh = static_cast<DWORD>(offset >> 32);
        DWORD count = 0;
        if (!ReadFile(handle_, data.data(), static_cast<DWORD>(bytes), &count, &at))
            throw Error(500, "log_read", "Cannot inspect journal before appending");
        data.resize(count);
#else
        auto count = ::pread(fd_, data.data(), bytes, static_cast<off_t>(offset));
        if (count < 0) throw Error(500, "log_read", "Cannot inspect journal before appending");
        data.resize(static_cast<std::size_t>(count));
#endif
        return data;
    }
    bool complete() const { return !size_ || read(size_ - 1, 1) == "\n"; }
    // Truncates any incomplete trailing line back to the last newline (or 0) so
    // crashes or ENOSPC mid-write cannot wedge future logging.
    void repair_incomplete() {
        if (complete()) return;
        std::uint64_t new_size = 0;
        std::uint64_t pos = size_;
        while (pos > 0) {
            const auto chunk = static_cast<std::size_t>(std::min<std::uint64_t>(pos, 65536));
            pos -= chunk;
            const auto buf = read(pos, chunk);
            if (buf.empty()) break;
            const auto nl = buf.rfind('\n');
            if (nl != std::string::npos) {
                new_size = pos + nl + 1;
                break;
            }
        }
#ifdef _WIN32
        LARGE_INTEGER offset{};
        offset.QuadPart = static_cast<LONGLONG>(new_size);
        if (!SetFilePointerEx(handle_, offset, nullptr, FILE_BEGIN) || !SetEndOfFile(handle_))
            throw Error(500, "log_write", "Cannot truncate incomplete journal entry");
#else
        int trunc_rc = 0;
        do {
            trunc_rc = ::ftruncate(fd_, static_cast<off_t>(new_size));
        } while (trunc_rc < 0 && errno == EINTR);
        if (trunc_rc != 0)
            throw Error(500, "log_write", "Cannot truncate incomplete journal entry");
#endif
        size_ = new_size;
        flush();
    }
    void write(std::string_view data) {
#ifdef _WIN32
        LARGE_INTEGER end{};
        if (!SetFilePointerEx(handle_, end, nullptr, FILE_END))
            throw Error(500, "log_write", "Cannot seek journal");
        while (!data.empty()) {
            DWORD written = 0;
            const auto part = static_cast<DWORD>(std::min<std::size_t>(data.size(), 1u << 30));
            if (!WriteFile(handle_, data.data(), part, &written, nullptr) || !written)
                throw Error(500, "log_write", "Cannot persist journal entry");
            data.remove_prefix(written);
            size_ += written;
        }
#else
        while (!data.empty()) {
            auto count = ::write(fd_, data.data(), data.size());
            if (count < 0 && errno == EINTR) continue;
            if (count <= 0) throw Error(500, "log_write", "Cannot persist journal entry");
            data.remove_prefix(static_cast<std::size_t>(count));
            size_ += static_cast<std::uint64_t>(count);
        }
#endif
    }
    void flush() {
#ifdef _WIN32
        if (!FlushFileBuffers(handle_)) throw Error(500, "log_write", "Cannot persist journal entry");
#else
        int sync_rc = 0;
        do {
            sync_rc = ::fsync(fd_);
        } while (sync_rc < 0 && errno == EINTR);
        if (sync_rc != 0) throw Error(500, "log_write", "Cannot flush journal");
#endif
    }
  private:
#ifdef _WIN32
    HANDLE handle_ = INVALID_HANDLE_VALUE;
#else
    int fd_ = -1;
#endif
    std::uint64_t size_ = 0;
};
// Offset of a file's first byte: zero unless it starts with a rotation record.
std::uint64_t base_of(std::string_view first_line) {
    if (!first_line.starts_with("{\"event\":\"journal_rotated\"")) return 0;
    boost::system::error_code error;
    auto record = json::parse(first_line, error);
    if (error || !record.is_object()) return 0;
    const auto *base = record.as_object().if_contains("base");
    if (base && base->is_uint64()) return base->as_uint64();
    if (base && base->is_int64() && base->as_int64() >= 0) return static_cast<std::uint64_t>(base->as_int64());
    return 0;
}
// The first line when it is a rotation record, else empty.
std::string first_line(std::istream &in) {
    constexpr std::string_view prefix = "{\"event\":\"journal_rotated\"";
    std::string line;
    char c = 0;
    in.seekg(0);
    while (line.size() < Journal::max_record_bytes && in.get(c) && c != '\n') {
        line += c;
        if (line.size() <= prefix.size() && !prefix.starts_with(line)) { line.clear(); break; }
    }
    in.clear();
    return line;
}
std::string rotation_record(std::uint64_t base) {
    return json::serialize(json::object{{"event", "journal_rotated"}, {"level", "info"}, {"base", base},
                                        {"timestamp", unix_seconds()}, {"id", random_hex(12)}}) + '\n';
}
fs::path generation_path(const fs::path &file, unsigned generation) {
    if (generation == 0) return file;
    auto name = file.stem();
    name += ".";
    name += std::to_string(generation);
    name += file.extension();
    return file.parent_path() / name;
}
fs::path previous(const fs::path &file) { return generation_path(file, 1); }
std::optional<unsigned> parse_generation_number(std::string_view filename,
                                                std::string_view stem,
                                                std::string_view ext) {
    if (filename.size() <= stem.size() + ext.size() + 1) return std::nullopt;
    if (!filename.starts_with(stem) || filename[stem.size()] != '.' || !filename.ends_with(ext))
        return std::nullopt;
    const auto digits =
        filename.substr(stem.size() + 1, filename.size() - stem.size() - 1 - ext.size());
    if (digits.empty() || digits.front() < '1' || digits.front() > '9') return std::nullopt;
    unsigned gen = 0;
    const auto parsed = std::from_chars(digits.data(), digits.data() + digits.size(), gen);
    if (parsed.ec != std::errc{} || parsed.ptr != digits.data() + digits.size() || gen == 0)
        return std::nullopt;
    return gen;
}
std::vector<std::pair<unsigned, fs::path>> find_generation_files(const fs::path &file) {
    std::vector<std::pair<unsigned, fs::path>> result;
    const auto parent = file.parent_path();
    const auto stem = path_utf8(file.stem());
    const auto ext = path_utf8(file.extension());
    std::error_code ec;
    for (fs::directory_iterator it(parent, ec), end; !ec && it != end; it.increment(ec)) {
        const auto name = path_utf8(it->path().filename());
        const auto gen = parse_generation_number(name, stem, ext);
        if (!gen) continue;
        std::error_code st_ec;
        const auto status = fs::symlink_status(it->path(), st_ec);
        if (st_ec || fs::is_symlink(status) || !fs::is_regular_file(status)) continue;
        result.emplace_back(*gen, it->path());
    }
    std::sort(result.begin(), result.end(),
              [](const auto &a, const auto &b) { return a.first < b.first; });
    return result;
}
void prune_excess_generations(const fs::path &file, unsigned keep_files,
                              bool prune_stale_evicts = false) {
    for (const auto &[gen, path] : find_generation_files(file)) {
        if (gen <= keep_files) continue;
        std::error_code ignored;
        fs::remove(path, ignored);
    }
    if (prune_stale_evicts) {
        const auto parent = file.parent_path();
        const auto evict_prefix = path_utf8(file.filename()) + ".evict-";
        std::error_code ec;
        for (fs::directory_iterator it(parent, ec), end; !ec && it != end; it.increment(ec)) {
            const auto name = path_utf8(it->path().filename());
            if (!name.starts_with(evict_prefix)) continue;
            std::error_code st_ec;
            const auto st = fs::symlink_status(it->path(), st_ec);
            if (st_ec || fs::is_symlink(st) || !fs::is_regular_file(st)) continue;
            std::error_code rm_ec;
            fs::remove(it->path(), rm_ec);
        }
    }
}
struct GenerationInfo {
    fs::path path;
    std::uint64_t base = 0;
    std::uint64_t size = 0;
};
struct GenerationScan {
    std::vector<GenerationInfo> chain;
    bool raced = false;
};
// Returns continuous rotated generations strictly chained before `current_base`,
// ordered newest-first (management.1.log, management.2.log, ...).
// Only marks `raced` when the active file's base changes or a listed generation
// disappears mid-scan (never for a persistent 0-byte or unreadable file).
GenerationScan collect_continuous_generations(const fs::path &file, std::uint64_t current_base) {
    GenerationScan scan;
    if (current_base == 0) return scan;
    std::uint64_t expected_end = current_base;
    for (const auto &[gen, path] : find_generation_files(file)) {
        (void)gen;
        std::ifstream in(path, std::ios::binary);
        if (!in) {
            // Disappeared between directory listing and open => renamed during rotation.
            // Still present but unreadable (e.g. permissions) => stop at chain end.
            std::error_code ex_ec;
            const auto st = fs::symlink_status(path, ex_ec);
            if (st.type() == fs::file_type::not_found) scan.raced = true;
            break;
        }
        in.seekg(0, std::ios::end);
        const auto pos = in.tellg();
        if (pos <= 0) {
            // An empty generation file cannot extend the continuous chain; if a rotation
            // raced it will be caught by the active-base recheck below.
            break;
        }
        const auto sz = static_cast<std::uint64_t>(pos);
        const auto b = base_of(first_line(in));
        if (b > expected_end || expected_end - b != sz) {
            break;
        }
        scan.chain.push_back(GenerationInfo{path, b, sz});
        expected_end = b;
        if (expected_end == 0) break;
    }
    std::ifstream recheck(file, std::ios::binary);
    if (!recheck || base_of(first_line(recheck)) != current_base) scan.raced = true;
    return scan;
}
std::uint64_t wait_rotation_idle(const std::atomic<std::uint64_t> &rotation_seq) {
    const auto deadline = Clock::now() + std::chrono::seconds(1);
    while (true) {
        const auto seq = rotation_seq.load(std::memory_order_acquire);
        if ((seq & 1u) == 0) return seq;
        if (Clock::now() >= deadline)
            throw Error(500, "log_read", "Journal rotation did not complete in time");
        std::this_thread::sleep_for(std::chrono::milliseconds(5));
    }
}
std::int64_t integer_field(const json::object &record, std::string_view key) {
    const auto *value = record.if_contains(key);
    if (!value) return 0;
    if (value->is_int64()) return value->as_int64();
    if (value->is_uint64()) return static_cast<std::int64_t>(value->as_uint64());
    if (value->is_double()) return static_cast<std::int64_t>(value->as_double());
    return 0;
}
bool icontains(std::string_view haystack, std::string_view needle) {
    if (needle.empty()) return true;
    if (needle.size() > haystack.size()) return false;
    auto eq = [](char a, char b) {
        return std::tolower(static_cast<unsigned char>(a)) == std::tolower(static_cast<unsigned char>(b));
    };
    return std::search(haystack.begin(), haystack.end(), needle.begin(), needle.end(), eq) != haystack.end();
}
bool matches_filter(const json::object &record, std::string_view raw_line, const LogFilter &filter) {
    if (filter.empty()) return true;
    if (!filter.min_level.empty()) {
        const auto rec_level = infer_log_level(record);
        if (log_level_rank(rec_level) < log_level_rank(filter.min_level)) return false;
    }
    if (!filter.events.empty()) {
        const auto ev = string_or(record, "event");
        if (std::find(filter.events.begin(), filter.events.end(), ev) == filter.events.end())
            return false;
    }
    if (!filter.request_id.empty()) {
        if (string_or(record, "request_id") != filter.request_id) return false;
    }
    if (!filter.account_id.empty()) {
        if (string_or(record, "account_id") != filter.account_id) return false;
    }
    if (!filter.query.empty()) {
        if (!icontains(raw_line, filter.query)) return false;
    }
    return true;
}
// Appends complete matching records from `local` (a line boundary) of a file starting at `base`.
struct Page { std::uint64_t next; bool more; };
Page page(std::istream &in, std::uint64_t base, std::uint64_t local, std::size_t limit,
          const LogFilter &filter, json::array &entries) {
    in.seekg(static_cast<std::streamoff>(local));
    auto next = base + local;
    std::size_t batch_bytes = 0;
    while (in.peek() != std::char_traits<char>::eof()) {
        std::string line;
        char c = 0;
        bool complete = false;
        while (in.get(c)) {
            if (c == '\n') { complete = true; break; }
            if (line.size() >= Journal::max_record_bytes - 1)
                throw Error(500, "log_record", "Journal entry exceeds size limit");
            line += c;
        }
        if (!complete) break;
        boost::system::error_code error;
        auto record = json::parse(line, error);
        if (error || !record.is_object())
            throw Error(500, "log_record", "Journal contains an invalid entry");
        if (!matches_filter(record.as_object(), line, filter)) {
            next += line.size() + 1;
            continue;
        }
        if (entries.size() == limit ||
            (!entries.empty() && batch_bytes + line.size() + 1 > 256 * 1024))
            return {next, true};
        entries.emplace_back(json::object{{"cursor", std::to_string(next)}, {"record", std::move(record)}});
        next += line.size() + 1;
        batch_bytes += line.size() + 1;
    }
    if (in.bad()) throw Error(500, "log_read", "Cannot read journal");
    return {next, false};
}
std::uint64_t find_complete_end(std::istream &in, std::uint64_t size) {
    std::uint64_t pos = size;
    while (pos > 0) {
        const auto chunk = static_cast<std::size_t>(std::min<std::uint64_t>(pos, 65536));
        pos -= chunk;
        std::string buf(chunk, '\0');
        in.seekg(static_cast<std::streamoff>(pos));
        in.read(buf.data(), static_cast<std::streamsize>(chunk));
        const auto got = static_cast<std::size_t>(in.gcount());
        if (in.bad() || got != chunk) throw Error(500, "log_read", "Cannot read journal");
        const auto nl = buf.rfind('\n');
        if (nl != std::string::npos) return pos + nl + 1;
    }
    return 0;
}
// Scans [0, seg_end) backwards in 64 KiB chunks, collecting matching entries
// newest-first into `reversed`. `seg_end` must be 0 or right after '\n'.
// Returns true when stopped specifically by `max_bytes` so callers do not skip
// over records into older generations and create a gap.
bool scan_tail_segment(std::istream &in, std::uint64_t seg_base, std::uint64_t seg_end,
                       std::size_t limit, std::size_t max_bytes, const LogFilter &filter,
                       std::vector<json::object> &reversed, std::size_t &batch_bytes) {
    if (seg_end == 0 || reversed.size() >= limit) return false;
    std::uint64_t pos = seg_end;
    std::string carry;
    while (pos > 0 && reversed.size() < limit) {
        const auto chunk_len = static_cast<std::size_t>(std::min<std::uint64_t>(pos, 65536));
        const auto chunk_start = pos - chunk_len;
        std::string buf(chunk_len + carry.size(), '\0');
        in.seekg(static_cast<std::streamoff>(chunk_start));
        in.read(buf.data(), static_cast<std::streamsize>(chunk_len));
        const auto got = static_cast<std::size_t>(in.gcount());
        if (in.bad() || got != chunk_len) throw Error(500, "log_read", "Cannot read journal");
        if (!carry.empty()) {
            std::copy(carry.begin(), carry.end(), buf.begin() + static_cast<std::ptrdiff_t>(chunk_len));
            carry.clear();
        }
        std::size_t line_end = buf.size();
        while (line_end > 0) {
            const auto prev_nl = line_end >= 2 ? buf.rfind('\n', line_end - 2) : std::string::npos;
            std::size_t line_start = 0;
            if (prev_nl == std::string::npos) {
                if (chunk_start > 0) {
                    if (line_end > Journal::max_record_bytes)
                        throw Error(500, "log_record", "Journal entry exceeds size limit");
                    carry.assign(buf.data(), line_end);
                    break;
                }
                line_start = 0;
            } else {
                line_start = prev_nl + 1;
            }
            const auto line_len = line_end - 1 - line_start;
            if (line_len >= Journal::max_record_bytes)
                throw Error(500, "log_record", "Journal entry exceeds size limit");
            const std::string_view line(buf.data() + line_start, line_len);
            boost::system::error_code error;
            auto record = json::parse(line, error);
            if (error || !record.is_object())
                throw Error(500, "log_record", "Journal contains an invalid entry");
            if (matches_filter(record.as_object(), line, filter)) {
                if (!reversed.empty() && batch_bytes + line.size() + 1 > max_bytes)
                    return true;
                const auto global_offset = seg_base + chunk_start + line_start;
                reversed.emplace_back(json::object{{"cursor", std::to_string(global_offset)},
                                                   {"record", std::move(record)}});
                batch_bytes += line.size() + 1;
                if (reversed.size() >= limit) return false;
            }
            line_end = prev_nl == std::string::npos ? 0 : prev_nl + 1;
        }
        pos = chunk_start;
    }
    return false;
}
std::uint64_t file_size(std::istream &in) {
    in.seekg(0, std::ios::end);
    auto size = in.tellg();
    if (size < 0) throw Error(500, "log_read", "Cannot inspect journal");
    return static_cast<std::uint64_t>(size);
}
void check_boundary(std::istream &in, std::uint64_t local) {
    if (!local) return;
    in.seekg(static_cast<std::streamoff>(local - 1));
    if (in.get() != '\n')
        throw Error(400, "invalid_cursor", "Journal cursor is not a line boundary");
}
// True when this process's stderr is `file`.
bool is_stderr(const fs::path &file) {
#ifdef _WIN32
    HANDLE error = GetStdHandle(STD_ERROR_HANDLE);
    if (!error || error == INVALID_HANDLE_VALUE || GetFileType(error) != FILE_TYPE_DISK) return false;
    BY_HANDLE_FILE_INFORMATION a{}, b{};
    if (!GetFileInformationByHandle(error, &a)) return false;
    HANDLE handle = CreateFileW(file.c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (handle == INVALID_HANDLE_VALUE) return false;
    const bool same = GetFileInformationByHandle(handle, &b) &&
                      !(b.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) &&
                      a.dwVolumeSerialNumber == b.dwVolumeSerialNumber &&
                      a.nFileIndexHigh == b.nFileIndexHigh && a.nFileIndexLow == b.nFileIndexLow;
    CloseHandle(handle);
    return same;
#else
    struct stat a{}, b{};
    return !::fstat(STDERR_FILENO, &a) && S_ISREG(a.st_mode) && !::lstat(file.c_str(), &b) &&
           S_ISREG(b.st_mode) && a.st_dev == b.st_dev && a.st_ino == b.st_ino;
#endif
}
bool truncate_file(const fs::path &file) {
#ifdef _WIN32
    // Other handles append (FILE_APPEND_DATA), so they continue at the new end.
    HANDLE handle = CreateFileW(file.c_str(), GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (handle == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER start{};
    const bool ok = SetFilePointerEx(handle, start, nullptr, FILE_BEGIN) && SetEndOfFile(handle);
    CloseHandle(handle);
    return ok;
#else
    const int fd = ::open(file.c_str(), O_WRONLY | O_NOFOLLOW);
    if (fd < 0) return false;
    const bool ok = !::ftruncate(fd, 0);
    ::close(fd);
    return ok;
#endif
}
}
bool valid_log_level(std::string_view level) {
    return level == "debug" || level == "info" || level == "warn" || level == "error";
}
int log_level_rank(std::string_view level) {
    if (level == "debug") return 0;
    if (level == "info") return 1;
    if (level == "warn") return 2;
    if (level == "error") return 3;
    return -1;
}
std::string_view infer_log_level(const json::object &record) {
    if (const auto *lvl = record.if_contains("level"); lvl && lvl->is_string()) {
        const auto s = std::string_view(lvl->as_string());
        if (s == "debug") return "debug";
        if (s == "info") return "info";
        if (s == "warn") return "warn";
        if (s == "error") return "error";
    }
    const auto event = string_or(record, "event");
    if (event == "generation") {
        const auto err = string_or(record, "error");
        if (err.empty()) return "info";
        return err == "cancelled" ? "warn" : "error";
    }
    if (event == "http_request") {
        const auto status = integer_field(record, "status");
        if (status >= 500) return "error";
        if (status >= 400) return "warn";
        return "info";
    }
    if (event == "generation_attempt")
        return integer_field(record, "attempt") > 1 ? "warn" : "info";
    if (event == "generation_attempt_failed") {
        if (string_or(record, "code") == "cancelled") return "warn";
        if (string_or(record, "action") == "fail" || integer_field(record, "status") >= 500)
            return "error";
        return "warn";
    }
    if (event == "generation_stream_terminal")
        return bool_or(record, "early_closed") ? "warn" : "info";
    if (event == "browser_failure" || event == "cookie_import_failed" ||
        event == "maintenance_failed" || event == "request_history_error")
        return "error";
    if (event == "account_failure" || event == "upstream_congestion" ||
        event == "upstream_retry" || event == "template_refresh" ||
        event == "session_recovery" || event == "backend_switch" ||
        event == "tier_skip" || event == "generation_continuation_retry" ||
        event == "output_budget_exceeded" || event == "model_discovery_not_scheduled" ||
        event == "spidermonkey_vm_refresh_timeout" || event == "camoufox_properties_dropped" ||
        event == "setup_download_interrupted")
        return "warn";
    if (event == "spidermonkey_redirect")
        return "debug";
    return "info";
}
void validate_filter(const LogFilter &filter) {
    if (!filter.min_level.empty() && !valid_log_level(filter.min_level))
        throw Error(400, "invalid_filter", "min_level must be debug, info, warn, or error");
    if (filter.events.size() > 64)
        throw Error(400, "invalid_filter", "Too many event names in filter");
    for (const auto &ev : filter.events)
        if (ev.empty() || ev.size() > 64)
            throw Error(400, "invalid_filter", "Invalid event name in filter");
    if (filter.request_id.size() > 128 || filter.account_id.size() > 128 || filter.query.size() > 256)
        throw Error(400, "invalid_filter", "Filter parameter exceeds length limit");
}
Journal::Journal(fs::path data_dir, std::uint64_t rotate_bytes, unsigned keep_files,
                 bool mirror_to_service_log)
    : file_(fs::absolute(data_dir) / "management.log"),
      rotate_bytes_(rotate_bytes),
      keep_files_(std::clamp(keep_files, min_keep_files, max_keep_files)),
      mirror_to_service_log_(mirror_to_service_log) {
    inspect(file_);
    secure_directory(file_.parent_path());
    // Only create (and protect) a missing file. An existing one may be in the
    // middle of another Journal's append, as when tests or offline tools open a
    // live data directory: repairing could truncate that record on POSIX, and
    // on Windows the writer holds the file exclusively. append() protects and
    // repairs before it writes; readers stop at the last complete line.
    if (std::error_code error; !fs::exists(fs::symlink_status(file_, error))) {
        Writer created{file_};
    }
    if (const auto service = file_.parent_path() / "service.log"; is_stderr(service)) mirror_ = service;
}
Journal::Journal(read_only_t, fs::path data_dir)
    : file_(fs::absolute(data_dir) / "management.log"),
      rotate_bytes_(0),
      keep_files_(default_keep_files),
      mirror_to_service_log_(false),
      read_only_(true) {
    inspect(file_);
}
void Journal::reconfigure(std::uint64_t rotate_bytes, unsigned keep_files,
                          bool mirror_to_service_log) {
    if (read_only_) throw Error(500, "log_write", "Journal is read-only");
    std::lock_guard lock(mutex_);
    rotate_bytes_ = rotate_bytes;
    keep_files_ = std::clamp(keep_files, min_keep_files, max_keep_files);
    mirror_to_service_log_ = mirror_to_service_log;
    rotate_retry_ = 0;
    mirror_retry_ = 0;
    prune_excess_generations(file_, keep_files_);
}
void Journal::append(json::object record) {
    std::vector<json::object> records;
    records.push_back(std::move(record));
    append(std::move(records));
}
void Journal::append(std::vector<json::object> records) {
    if (read_only_) throw Error(500, "log_write", "Journal is read-only");
    std::string data;
    std::vector<json::object> written;
    bool oversized = false;
    for (auto &record : records) {
        if (!record.contains("timestamp")) record["timestamp"] = unix_seconds();
        if (!record.contains("id")) record["id"] = random_hex(12);
        if (const auto *lvl = record.if_contains("level");
            !lvl || !lvl->is_string() || !valid_log_level(std::string_view(lvl->as_string())))
            record["level"] = infer_log_level(record);
        auto line = json::serialize(record) + '\n';
        if (line.size() > max_record_bytes) oversized = true;
        else {
            data += line;
            written.push_back(record);
        }
    }
    if (!data.empty()) {
        {
            std::lock_guard lock(mutex_);
            // Avoid duplicating structured JSON lines into service.log when stderr
            // is redirected there unless mirror_to_service_log_ is explicitly enabled;
            // interactive consoles, pipes and Docker always keep stderr output.
            if (mirror_.empty() || mirror_to_service_log_)
                console::emit_records(written, data);
            std::optional<Writer> writer(std::in_place, file_);
            writer->repair_incomplete();
            const auto size = writer->size();
            if (rotate_bytes_ && size && size + data.size() > rotate_bytes_ && size >= rotate_retry_) {
                auto head = writer->read(0, max_record_bytes);
                const auto base = base_of(std::string_view(head).substr(0, head.find('\n'))) + size;
                const auto rotation = rotation_record(base);
                fs::path staged = file_;
                staged += ".rot-" + random_hex(8);
                struct RemoveStaged {
                    fs::path path;
                    ~RemoveStaged() {
                        if (!path.empty()) {
                            std::error_code ignored;
                            fs::remove(path, ignored);
                        }
                    }
                } staged_cleanup{staged};
                atomic_write(staged, rotation, true);
                writer.reset();
                const unsigned keep = std::clamp(keep_files_, min_keep_files, max_keep_files);
                struct RotationSeqGuard {
                    std::atomic<std::uint64_t> &seq;
                    explicit RotationSeqGuard(std::atomic<std::uint64_t> &s) : seq(s) {
                        seq.fetch_add(1, std::memory_order_acq_rel);
                    }
                    ~RotationSeqGuard() { seq.fetch_add(1, std::memory_order_acq_rel); }
                } seq_guard{rotation_seq_};

                // Find the lowest free slot in 1..keep; only evict generation `keep`
                // when all slots 1..keep are occupied.
                unsigned top_dst = keep;
                bool slot_free = false;
                bool shift_ok = true;
                for (unsigned g = 1; g <= keep; ++g) {
                    const auto candidate = generation_path(file_, g);
                    std::error_code st_ec;
                    const auto st = fs::symlink_status(candidate, st_ec);
                    if (st_ec && st_ec != std::errc::no_such_file_or_directory) {
                        shift_ok = false;
                        break;
                    }
                    if (!fs::exists(st)) {
                        top_dst = g;
                        slot_free = true;
                        break;
                    }
                    if (fs::is_symlink(st) || !fs::is_regular_file(st)) {
                        shift_ok = false;
                        break;
                    }
                }

                // When all slots are full, preserve generation `keep` in a sidecar backup
                // and only delete it once rotation succeeds.
                fs::path evict_backup;
                if (shift_ok && !slot_free) {
                    const auto oldest = generation_path(file_, keep);
                    fs::path backup = file_;
                    backup += ".evict-" + random_hex(8);
                    std::error_code mv_ec;
                    fs::rename(oldest, backup, mv_ec);
                    if (mv_ec) {
                        shift_ok = false;
                    } else {
                        evict_backup = backup;
                    }
                }
                std::vector<unsigned> shifted_dests;
                // Shift generations top_dst-1..1 up by 1 into the empty/evicted slot.
                for (unsigned dst = top_dst; shift_ok && dst >= 2; --dst) {
                    const auto from = generation_path(file_, dst - 1);
                    std::error_code exist_ec;
                    const auto st = fs::symlink_status(from, exist_ec);
                    if (exist_ec || !fs::exists(st)) continue;
                    if (fs::is_symlink(st) || !fs::is_regular_file(st)) {
                        shift_ok = false;
                        break;
                    }
                    const auto to = generation_path(file_, dst);
                    std::error_code mv_ec;
                    fs::rename(from, to, mv_ec);
                    if (mv_ec) {
                        shift_ok = false;
                        break;
                    }
                    shifted_dests.push_back(dst);
                }
                auto rename_with_retry = [](const fs::path &from, const fs::path &to) -> bool {
                    for (int attempt = 0; attempt < 5; ++attempt) {
                        std::error_code ec;
                        fs::rename(from, to, ec);
                        if (!ec) return true;
                        if (attempt + 1 < 5)
                            std::this_thread::sleep_for(std::chrono::milliseconds(10));
                    }
                    return false;
                };
                auto rollback_shifts = [&]() {
                    bool rollback_ok = true;
                    for (auto it = shifted_dests.rbegin(); it != shifted_dests.rend(); ++it) {
                        if (!rename_with_retry(generation_path(file_, *it),
                                               generation_path(file_, *it - 1))) {
                            // Stop immediately rather than risk overwriting a newer generation.
                            rollback_ok = false;
                            break;
                        }
                    }
                    if (rollback_ok && !evict_backup.empty()) {
                        if (rename_with_retry(evict_backup, generation_path(file_, keep)))
                            evict_backup.clear();
                    }
                    // If rollback failed, deliberately preserve evict_backup on disk rather
                    // than deleting the sole copy of the oldest generation.
                };
                std::error_code error;
                bool rotated = false;
                if (shift_ok) {
#ifndef _WIN32
                    // Publish generation 1 via a temporary hard link first so file_
                    // is replaced atomically by rename(staged, file_) with zero ENOENT window.
                    fs::path prev_link = file_;
                    prev_link += ".prev-" + random_hex(8);
                    RemoveStaged prev_cleanup{prev_link};
                    std::error_code link_error;
                    fs::create_hard_link(file_, prev_link, link_error);
                    if (!link_error) {
                        std::error_code prev_error;
                        fs::rename(prev_link, generation_path(file_, 1), prev_error);
                        if (!prev_error) {
                            prev_cleanup.path.clear();
                            std::error_code stage_error;
                            fs::rename(staged, file_, stage_error);
                            if (!stage_error) {
                                staged_cleanup.path.clear();
                                rotate_retry_ = 0;
                                writer.emplace(file_);
                                rotated = true;
                            } else {
                                std::error_code unlink_prev;
                                fs::remove(generation_path(file_, 1), unlink_prev);
                                error = stage_error;
                            }
                        } else {
                            error = prev_error;
                        }
                    }
#endif
                    if (!rotated && !error) {
                        fs::rename(file_, generation_path(file_, 1), error);
                        if (!error) {
                            rotate_retry_ = 0;
                            std::error_code stage_error;
                            fs::rename(staged, file_, stage_error);
                            if (!stage_error) {
                                staged_cleanup.path.clear();
                                writer.emplace(file_);
                            } else {
                                writer.emplace(file_);
                                writer->write(rotation);
                            }
                            rotated = true;
                        }
                    }
                }
                if (rotated) {
                    if (!evict_backup.empty()) {
                        std::error_code rm_ec;
                        fs::remove(evict_backup, rm_ec);
                    }
                    prune_excess_generations(file_, keep, /*prune_stale_evicts=*/true);
                } else {
                    // Restore shifted generations and oldest backup so continuity stays intact.
                    rollback_shifts();
                    rotate_retry_ = size + rotate_bytes_ / 8;
                    writer.emplace(file_);
                }
            }
            writer->write(data);
            writer->flush();
            writer.reset();
            trim_mirror();
        }
        notify_waiters();
    }
    if (oversized) throw Error(413, "log_limit", "Journal entry exceeds size limit");
}
Journal::NotifyId Journal::subscribe_notify(std::function<void()> callback) const {
    if (!callback) return 0;
    std::lock_guard lock(notify_mutex_);
    const auto id = next_notify_id_++;
    subscribers_.emplace(id, std::move(callback));
    return id;
}
void Journal::unsubscribe_notify(NotifyId id) const {
    if (!id) return;
    std::lock_guard lock(notify_mutex_);
    subscribers_.erase(id);
}
void Journal::notify_waiters() const {
    std::vector<std::function<void()>> callbacks;
    {
        std::lock_guard lock(notify_mutex_);
        if (subscribers_.empty()) return;
        callbacks.reserve(subscribers_.size());
        for (const auto &[id, cb] : subscribers_) callbacks.push_back(cb);
    }
    for (const auto &cb : callbacks) {
        try { cb(); } catch (...) {}
    }
}
void Journal::trim_mirror() {
    // Keep one previous generation if stderr grows service.log; stream in 64 KiB
    // chunks so large rotate_mb settings do not spike memory.
    if (mirror_.empty() || !rotate_bytes_) return;
    std::error_code error;
    const auto size = fs::file_size(mirror_, error);
    if (error || size <= rotate_bytes_ || size < mirror_retry_) return;
    mirror_retry_ = size + rotate_bytes_ / 8;
    if (fs::is_symlink(fs::symlink_status(mirror_, error)) || error) return;
    std::ifstream in(mirror_, std::ios::binary);
    if (!in) return;
    fs::path tmp = previous(mirror_);
    tmp += ".tmp-" + random_hex(8);
    struct RemoveTmp {
        fs::path path;
        ~RemoveTmp() {
            if (!path.empty()) {
                std::error_code ignored;
                fs::remove(path, ignored);
            }
        }
    } tmp_cleanup{tmp};
    try {
        {
            Writer out(tmp);
            std::string chunk(65536, '\0');
            while (in) {
                in.read(chunk.data(), static_cast<std::streamsize>(chunk.size()));
                const auto got = static_cast<std::size_t>(in.gcount());
                if (in.bad()) return;
                if (got) out.write(std::string_view(chunk.data(), got));
            }
            out.flush();
        }
        std::error_code mv_ec;
        fs::rename(tmp, previous(mirror_), mv_ec);
        if (mv_ec) return;
        tmp_cleanup.path.clear();
    } catch (...) {
        return;
    }
    if (truncate_file(mirror_)) mirror_retry_ = 0;
}
json::object Journal::read(std::string_view cursor, std::size_t limit,
                           const LogFilter &filter) const {
    std::uint64_t offset = 0;
    const auto parsed = std::from_chars(cursor.data(), cursor.data() + cursor.size(), offset);
    if (cursor.empty() || parsed.ec != std::errc{} || parsed.ptr != cursor.data() + cursor.size() ||
        offset > static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max()) ||
        limit == 0 || limit > 500)
        throw Error(400, "invalid_cursor", "Invalid journal cursor or limit");
    validate_filter(filter);
    constexpr int max_read_retries = 12;
    for (int read_retry = 0; read_retry < max_read_retries; ++read_retry) {
        const auto seq_before = wait_rotation_idle(rotation_seq_);
        std::uint64_t cur_offset = offset;
        std::ifstream in;
        std::uint64_t size = 0;
        constexpr int max_open_attempts = 50;
        for (int attempt = 0; attempt < max_open_attempts; ++attempt) {
            inspect(file_);
            in = std::ifstream(file_, std::ios::binary);
            if (in) {
                size = file_size(in);
                std::error_code prev_ec;
                if (size > 0 || (cur_offset == 0 && !fs::exists(previous(file_), prev_ec))) break;
            }
            if (attempt + 1 < max_open_attempts)
                std::this_thread::sleep_for(std::chrono::milliseconds(5));
        }
        if (!in) throw Error(500, "log_read", "Cannot read journal");
        const auto base = base_of(first_line(in));
        json::array entries;
        if (cur_offset < base) {
            const auto scan = collect_continuous_generations(file_, base);
            bool generation_raced = scan.raced ||
                                    (rotation_seq_.load(std::memory_order_acquire) != seq_before);
            if (!generation_raced && !scan.chain.empty()) {
                const auto oldest_base = scan.chain.back().base;
                if (cur_offset < oldest_base) cur_offset = oldest_base;
                for (auto it = scan.chain.rbegin(); it != scan.chain.rend(); ++it) {
                    const auto &gen = *it;
                    const auto gen_end = gen.base + gen.size;
                    if (cur_offset >= gen_end) continue;
                    std::ifstream old(gen.path, std::ios::binary);
                    if (!old) {
                        generation_raced = true;
                        break;
                    }
                    const auto actual_size = file_size(old);
                    const auto actual_base = base_of(first_line(old));
                    if (actual_base != gen.base || actual_size != gen.size ||
                        rotation_seq_.load(std::memory_order_acquire) != seq_before) {
                        generation_raced = true;
                        break;
                    }
                    check_boundary(old, cur_offset - gen.base);
                    auto result = page(old, gen.base, cur_offset - gen.base, limit, filter, entries);
                    if (result.more)
                        return {{"entries", std::move(entries)},
                                {"next_cursor", std::to_string(result.next)},
                                {"has_more", true}};
                    cur_offset = gen_end;
                    if (!entries.empty()) {
                        const bool has_more_data = (cur_offset < base) || (size > 0);
                        return {{"entries", std::move(entries)},
                                {"next_cursor", std::to_string(cur_offset)},
                                {"has_more", has_more_data}};
                    }
                }
            }
            if (generation_raced) {
                if (read_retry + 1 < max_read_retries) {
                    std::this_thread::sleep_for(std::chrono::milliseconds(5));
                    continue;
                }
                throw Error(500, "log_read", "Journal rotated concurrently during read");
            }
            cur_offset = base;
        }
        const auto local = cur_offset - base;
        if (local > size)
            throw Error(400, "invalid_cursor", "Journal cursor is beyond end of file");
        check_boundary(in, local);
        auto result = page(in, base, local, limit, filter, entries);
        return {{"entries", std::move(entries)},
                {"next_cursor", std::to_string(result.next)},
                {"has_more", result.more}};
    }
    throw Error(500, "log_read", "Journal rotated concurrently during read");
}
json::object Journal::read_tail(std::size_t limit, const LogFilter &filter) const {
    if (limit == 0 || limit > max_tail_limit)
        throw Error(400, "invalid_limit", "tail must be 1..2000");
    validate_filter(filter);
    constexpr int max_read_retries = 12;
    for (int read_retry = 0; read_retry < max_read_retries; ++read_retry) {
        const auto seq_before = wait_rotation_idle(rotation_seq_);
        std::ifstream in;
        std::uint64_t size = 0;
        constexpr int max_open_attempts = 50;
        for (int attempt = 0; attempt < max_open_attempts; ++attempt) {
            inspect(file_);
            in = std::ifstream(file_, std::ios::binary);
            if (in) {
                size = file_size(in);
                std::error_code prev_ec;
                if (size > 0 || !fs::exists(previous(file_), prev_ec)) break;
            }
            if (attempt + 1 < max_open_attempts)
                std::this_thread::sleep_for(std::chrono::milliseconds(5));
        }
        if (!in) throw Error(500, "log_read", "Cannot read journal");
        const auto cur_base = base_of(first_line(in));
        const auto cur_end = find_complete_end(in, size);
        const auto next_cursor = cur_base + cur_end;
        constexpr std::size_t max_tail_bytes = 2 * 1024 * 1024;
        std::vector<json::object> reversed;
        std::size_t batch_bytes = 0;
        bool hit_byte_limit = scan_tail_segment(in, cur_base, cur_end, limit, max_tail_bytes,
                                                filter, reversed, batch_bytes);
        std::uint64_t oldest_available = cur_base;
        bool generation_raced = false;
        // Only open rotated generations (and check rotation seqlock) when active file
        // did not already satisfy limit/bytes (or when empty so oldest_cursor stays exact).
        if ((!hit_byte_limit && reversed.size() < limit) || reversed.empty()) {
            const auto scan = collect_continuous_generations(file_, cur_base);
            generation_raced = scan.raced ||
                               (rotation_seq_.load(std::memory_order_acquire) != seq_before);
            if (!generation_raced && !scan.chain.empty()) {
                oldest_available = scan.chain.back().base;
                for (const auto &gen : scan.chain) {
                    if (hit_byte_limit || reversed.size() >= limit) break;
                    std::ifstream old(gen.path, std::ios::binary);
                    if (!old) {
                        generation_raced = true;
                        break;
                    }
                    const auto actual_size = file_size(old);
                    const auto actual_base = base_of(first_line(old));
                    if (actual_base != gen.base || actual_size != gen.size ||
                        rotation_seq_.load(std::memory_order_acquire) != seq_before) {
                        generation_raced = true;
                        break;
                    }
                    const auto old_end = find_complete_end(old, actual_size);
                    hit_byte_limit = scan_tail_segment(old, actual_base, old_end, limit,
                                                       max_tail_bytes, filter, reversed,
                                                       batch_bytes);
                }
            }
        }
        if (generation_raced) {
            if (read_retry + 1 < max_read_retries) {
                std::this_thread::sleep_for(std::chrono::milliseconds(5));
                continue;
            }
            throw Error(500, "log_read", "Journal rotated concurrently during read_tail");
        }
        json::array entries;
        entries.reserve(reversed.size());
        for (auto it = reversed.rbegin(); it != reversed.rend(); ++it)
            entries.emplace_back(std::move(*it));
        const std::string oldest_cursor =
            entries.empty() ? std::to_string(oldest_available)
                            : string_or(entries[0].as_object(), "cursor");
        return {{"entries", std::move(entries)},
                {"next_cursor", std::to_string(next_cursor)},
                {"has_more", false},
                {"oldest_cursor", oldest_cursor}};
    }
    throw Error(500, "log_read", "Journal rotated concurrently during read_tail");
}
} // namespace ais2api::logs
